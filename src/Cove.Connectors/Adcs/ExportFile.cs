using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Adcs;

/// <param name="Required">A CSV header without this column is refused. In JSON the row is refused.</param>
/// <param name="IsList">A JSON array of text, or semicolon-separated text in one CSV cell.</param>
internal sealed record ExportColumn(string Name, bool Required = false, bool IsList = false);

/// <summary>A versioned export layout owned by COVE: envelope fields, then one or more tables of flat rows.</summary>
internal sealed record ExportLayout(string Schema, IReadOnlyList<string> EnvelopeFields, IReadOnlyDictionary<string, IReadOnlyList<ExportColumn>> Tables)
{
    public IReadOnlyList<string> FieldAllowlist => [.. EnvelopeFields, .. Tables.SelectMany(t => t.Value.Select(c => $"{t.Key}[].{c.Name}"))];
}

/// <summary>Turns the rows of one file into records. Created after the envelope has been read, so it can hold per-file state.</summary>
internal interface IExportMapper
{
    /// <summary>Sees every readable row, including rows skipped by a resume, before it is mapped.</summary>
    void Inspect(string table, JsonElement row);
    NormalizedRecord Map(string table, FieldReader row, string locator);
    /// <summary>Gaps that only the whole file can show. Each one becomes a rejected row with its own locator.</summary>
    IEnumerable<(string Locator, RowRejection Rejection)> Gaps();
}

/// <summary>
/// Strict reader shared by the AD CS and Configuration Manager exports. JSON carries its envelope in the document;
/// CSV carries the same fields in the manifest options. A field that announces a secret refuses the whole file.
/// </summary>
internal static class ExportFile
{
    /// <summary>Names of key, certificate or request material, compared in lower case without punctuation.</summary>
    private static readonly string[] MaterialNames = ["der", "key", "body", "raw", "content", "value", "pin", "pwd"];
    private static readonly string[] MaterialNameParts =
        ["pem", "privatekey", "publickey", "keymaterial", "keyblob", "archivedkey", "keyrecovery", "pkcs", "pfx", "p12", "base64", "encoded", "certificatebody", "certificatedata", "rawcertificate", "rawrequest", "requestbody", "productkey", "licensekey"];

    public static async IAsyncEnumerable<AdapterRow> ReadAsync(ExportLayout layout, Func<ExportEnvelope, IExportMapper> open, Stream content, FileManifest manifest,
        AdapterLimits limits, long? resumeAfterOffset, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var csv = string.Equals(manifest.Format, "csv", StringComparison.OrdinalIgnoreCase) ||
            (manifest.Format is null && (manifest.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) ?? false));
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var file = new OpenFile(layout, open, limits, run);
        await foreach (var row in (csv ? ReadCsvAsync(file, source, manifest, cancellationToken) : ReadJsonAsync(file, source, cancellationToken)).ConfigureAwait(false))
            yield return row;
        run.Complete(source);

        // Gaps follow the last row, so that they never count towards the expected number of records.
        var next = run.Count;
        foreach (var (locator, rejection) in file.Mapper!.Gaps())
        {
            var offset = next++;
            if (resumeAfterOffset is not { } last || offset > last)
                yield return new AdapterRow { Offset = offset, RowLocator = locator, Rejection = rejection };
        }
    }

    private sealed class OpenFile(ExportLayout layout, Func<ExportEnvelope, IExportMapper> open, AdapterLimits limits, DocumentRun run)
    {
        public ExportLayout Layout => layout;
        public AdapterLimits Limits => limits;
        public DocumentRun Run => run;
        public IExportMapper? Mapper { get; private set; }
        public void Open(ExportEnvelope envelope) => Mapper ??= open(envelope);

        public AdapterRow? Row(string table, JsonElement item, string locator)
        {
            var wanted = run.Begin(out var offset);
            try
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    if (item.EnumerateObject().Any(p => !IsColumn(table, p.Name) && NamesMaterial(p.Name))) throw Material();
                    Mapper!.Inspect(table, item);
                }
            }
            catch (InvalidOperationException)
            {
                // Text that is not valid Unicode. Mapping the row reports it.
            }
            return wanted ? DocumentRun.Map(offset, locator, () => Mapper!.Map(table, Check(table, item), locator)) : null;
        }

        private bool IsColumn(string table, string name) => layout.Tables[table].Any(c => c.Name == name);

        private FieldReader Check(string table, JsonElement item)
        {
            var reader = new FieldReader(item, limits);
            foreach (var property in item.EnumerateObject())
            {
                var known = IsColumn(table, property.Name);
                if (HoldsMaterial(property.Value))
                    throw new RowRejectedException(ErrorCodes.ProhibitedContent, "The row contains what looks like a secret, or encoded key or certificate material.", known ? property.Name : null);
                if (!known) throw new RowRejectedException(ErrorCodes.InvalidValue, $"The row has a field that {layout.Schema} does not define.");
            }
            return layout.Tables[table].FirstOrDefault(c => c.Required && !reader.Has(c.Name)) is { } missing ? throw RowRejectedException.Missing(missing.Name) : reader;
        }
    }

    private static async IAsyncEnumerable<AdapterRow> ReadJsonAsync(OpenFile file, BoundedByteSource source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var layout = file.Layout;
        var cursor = new JsonStreamCursor(source, file.Limits);
        var envelope = new ExportEnvelope(file.Limits);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (!layout.Tables.ContainsKey(property))
            {
                RequireEnvelopeField(layout, property);
                if (tables.Count > 0) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"Document field '{property}' must precede the rows.");
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                envelope.Set(property, value!.RootElement);
                if (property == "schema") envelope.RequireSchema(layout.Schema);
                continue;
            }
            if (!tables.Add(property)) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The document repeats its {property}.");
            envelope.RequireSchema(layout.Schema);
            file.Open(envelope);
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            for (var index = 0; await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item; index++)
                using (item)
                    if (file.Row(property, item.RootElement, $"$.{property}[{index}]") is { } row) yield return row;
        }
        envelope.RequireSchema(layout.Schema);
        if (tables.Count == 0) throw new AdapterDocumentException(ErrorCodes.MissingField, "The document has no rows section.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async IAsyncEnumerable<AdapterRow> ReadCsvAsync(OpenFile file, BoundedByteSource source, FileManifest manifest, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var layout = file.Layout;
        var envelope = new ExportEnvelope(file.Limits);
        string? table = null;
        if (manifest.Options is { ValueKind: JsonValueKind.Object } options)
            foreach (var option in options.EnumerateObject())
                if (option.Name == "table") table = option.Value.ValueKind == JsonValueKind.String ? option.Value.GetString() : "";
                else
                {
                    RequireEnvelopeField(layout, option.Name);
                    envelope.Set(option.Name, option.Value);
                }
        envelope.RequireSchema(layout.Schema);
        table ??= layout.Tables.Count == 1 ? layout.Tables.Keys.First() : throw new AdapterDocumentException(ErrorCodes.MissingField, "CSV files need the option 'table'.");
        if (!layout.Tables.TryGetValue(table, out var columns)) throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Option 'table' names a table that the layout does not define.");
        file.Open(envelope);

        var reader = new BoundedCsvReader(source, file.Limits);
        var header = await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false);
        if (header is null || header.ErrorCode is not null || header.IsBlank)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV file has no readable header row.");
        var names = header.Fields.Select(f => f.Trim()).ToList();
        var used = names.Select(n => columns.FirstOrDefault(c => c.Name == n)).ToList();
        // Material is looked for first, so a file that carries a key is never reported as merely malformed.
        if (names.Where((_, i) => used[i] is null).Any(NamesMaterial)) throw Material();
        if (used.Contains(null)) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The CSV header has a column that {layout.Schema} does not define.");
        if (used.Distinct().Count() != used.Count) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV header repeats a column.");
        if (columns.FirstOrDefault(c => c.Required && !used.Contains(c)) is { } missing)
            throw new AdapterDocumentException(ErrorCodes.MissingField, $"The CSV header lacks required column '{missing.Name}'.");

        while (await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false) is { } record)
        {
            if (record.IsBlank) continue;
            var locator = $"line:{record.Line}";
            if (record.ErrorCode is null && record.Fields.Count == names.Count)
            {
                using var item = ToRow(used, record.Fields);
                if (file.Row(table, item.RootElement, locator) is { } row) yield return row;
                continue;
            }
            if (record.ErrorCode is null && !record.Terminated)
                throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final CSV record is incomplete. The transfer was interrupted.");
            if (file.Run.Begin(out var offset))
                yield return AdapterRow.Reject(offset, locator, record.ErrorCode ?? ErrorCodes.MalformedRow, record.ErrorCode switch
                {
                    null => "The CSV record does not have the same number of columns as the header.",
                    ErrorCodes.LimitExceeded => "The CSV record exceeds a size limit.",
                    _ => "The CSV record is not valid RFC 4180.",
                });
        }
    }

    /// <summary>Rebuilds the JSON row shape, so both formats share one validated mapping. An empty cell is not stated.</summary>
    private static JsonDocument ToRow(IReadOnlyList<ExportColumn?> columns, IReadOnlyList<string> cells)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i].Trim() is not { Length: > 0 } text) continue;
                if (!columns[i]!.IsList) json.WriteString(columns[i]!.Name, text);
                else
                {
                    json.WriteStartArray(columns[i]!.Name);
                    foreach (var part in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) json.WriteStringValue(part);
                    json.WriteEndArray();
                }
            }
            json.WriteEndObject();
        }
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    private static void RequireEnvelopeField(ExportLayout layout, string name)
    {
        if (layout.EnvelopeFields.Contains(name, StringComparer.Ordinal)) return;
        throw NamesMaterial(name) ? Material() : new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The document has a field that {layout.Schema} does not define.");
    }

    private static AdapterDocumentException Material() =>
        new(ErrorCodes.ProhibitedContent, "The file has a field for a secret, or for key, certificate or request material. Only public metadata is accepted.");

    private static bool NamesMaterial(string name)
    {
        if (SensitiveText.NamesSecret(name) || FactKinds.LooksSecret(name)) return true;
        var plain = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return MaterialNames.Contains(plain, StringComparer.Ordinal) || MaterialNameParts.Any(p => plain.Contains(p, StringComparison.Ordinal));
    }

    private static bool HoldsMaterial(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => SensitiveText.IsSensitive(value.GetString()!),
        JsonValueKind.Array => value.EnumerateArray().Any(HoldsMaterial),
        JsonValueKind.Object => value.EnumerateObject().Any(p => NamesMaterial(p.Name) || HoldsMaterial(p.Value)),
        _ => false,
    };

    // Field conversions shared by both mappers.

    public static string? Text(FieldReader row, string name, int maxLength) => row.Has(name) && row.Text(name) is not null ? row.RequiredText(name, maxLength) : null;

    public static string? OneOf(FieldReader row, string name, IReadOnlyList<string> allowed)
    {
        if (Text(row, name, 100) is not { } value) return null;
        return allowed.Contains(value, StringComparer.Ordinal) ? value : throw RowRejectedException.Invalid(name, $"is not one of: {string.Join(", ", allowed)}");
    }

    public static (DateTimeOffset Utc, string? Offset)? Time(FieldReader row, string name)
    {
        if (Text(row, name, 64) is not { } text) return null;
        return SourceTime.TryParseIso(text, out var utc, out var offset) ? (utc, offset) : throw RowRejectedException.Invalid(name, "is not an ISO 8601 time with a zone");
    }

    /// <summary>UTC text with exactly the fractional digits the source stated.</summary>
    public static string UtcText(DateTimeOffset utc, string stated)
    {
        var digits = stated.Length > 19 && stated[19] == '.' ? stated.Skip(20).TakeWhile(char.IsAsciiDigit).Count() : 0;
        return utc.UtcDateTime.ToString(digits == 0 ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : $"yyyy-MM-dd'T'HH:mm:ss.{new string('f', digits)}'Z'", CultureInfo.InvariantCulture);
    }
}

/// <summary>The fields that describe a whole export. They come from the document (JSON) or the manifest options (CSV).</summary>
internal sealed class ExportEnvelope(AdapterLimits limits)
{
    private readonly EnvelopeText _text = new(limits);
    private readonly Dictionary<string, IReadOnlyList<string>> _lists = new(StringComparer.Ordinal);

    public void Set(string name, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            _text.Set(name, value);
            return;
        }
        if (value.GetArrayLength() > 64) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, $"Document field '{name}' has too many items.");
        // Raw JSON text is enough to compare with the allowed names, and cannot fail on invalid Unicode.
        if (!_lists.TryAdd(name, [.. value.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetRawText().Trim('"') : "")]))
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"Document field '{name}' is repeated.");
    }

    public void RequireSchema(string schema) => _text.RequireSchema(schema);

    /// <summary>A list whose items must all come from <paramref name="allowed"/>. Absent is empty.</summary>
    public IReadOnlyList<string> List(string name, IReadOnlyList<string> allowed)
    {
        if (_text.Get(name) is not null) throw new AdapterDocumentException(ErrorCodes.InvalidValue, $"Document field '{name}' is not a list of text.");
        var items = _lists.GetValueOrDefault(name) ?? [];
        return items.All(i => allowed.Contains(i, StringComparer.Ordinal)) ? items
            : throw new AdapterDocumentException(ErrorCodes.InvalidValue, $"Document field '{name}' has an item that the layout does not define.");
    }

    public DateTimeOffset RequireUtc(string name)
    {
        var stated = _text.Require(name);
        return stated.EndsWith('Z') && SourceTime.TryParseIso(stated, out var utc, out _) ? utc
            : throw new AdapterDocumentException(ErrorCodes.InvalidValue, $"Document field '{name}' is not a UTC time ending in Z.");
    }

    /// <summary>Checks the settings of a CSV upload, or an empty configuration.</summary>
    public static IReadOnlyList<ConfigIssue> Validate(ExportLayout layout, JsonElement? config, Func<string, JsonElement, bool> valid) =>
        ConfigCheck.Object(config, [.. layout.EnvelopeFields, "table"], (name, value) => (name switch
        {
            "schema" => value.ValueKind == JsonValueKind.String && value.GetString() == layout.Schema,
            "table" => value.ValueKind == JsonValueKind.String && layout.Tables.ContainsKey(value.GetString()!),
            "exportedAt" => value.ValueKind == JsonValueKind.String && value.GetString()!.EndsWith('Z') && SourceTime.TryParseIso(value.GetString()!, out _, out _),
            _ => valid(name, value),
        }) ? null : new ConfigIssue(name, ErrorCodes.InvalidValue, $"Setting '{name}' has an unsupported value."));
}
