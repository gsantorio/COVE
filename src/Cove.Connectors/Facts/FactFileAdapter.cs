using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Facts;

/// <summary>
/// Reads owner-supplied templates: one <c>cove.facts/1</c> JSON document of any kinds, or one CSV file per fact kind.
/// Everything here is somebody's statement, never an observation. See docs/connectors/owner-templates.md.
/// </summary>
public sealed class FactFileAdapter : IFileAdapter
{
    public const string Kind = "cove.facts";
    public const string Schema = "cove.facts/1";
    public const string CsvSchema = "cove.facts-csv/1";

    private const string GeneratedAt = "generatedAt";

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema, CsvSchema],
        AcceptedContentTypes = ["application/json", "text/csv"],
        RecordKinds = [RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Claimed, EvidenceState.Declared, EvidenceState.Tested],
        IdStrategy = "sourceId, fact kind and id. Without an id: a digest of subject, product, release and the kind's discriminating attributes. Revision is a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the prepared template file only. Key references and labels, never key material.",
        HealthCheck = "Header or schema validation of every file. Freshness follows from generatedAt.",
        FieldAllowlist =
        [
            "schema", "sourceId", GeneratedAt,
            .. FactTemplates.FixedColumns.Select(f => $"facts[].{f}"),
            .. FactKinds.Attributes.Values.SelectMany(a => a).Distinct(StringComparer.Ordinal).Select(a => $"facts[].attributes.{a}"),
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>One setting, for CSV files only: <c>generatedAt</c>, the UTC time at which the file was prepared.</summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [GeneratedAt], (name, value) =>
        value.ValueKind == JsonValueKind.String && Utc(value.GetString()!) is not null ? null
            : new ConfigIssue(name, ErrorCodes.InvalidValue, $"Setting '{name}' is not a UTC time ending in Z."));

    public IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..]) throw new AdapterDocumentException(ErrorCodes.InvalidValue, issue.SafeMessage);
        var csv = string.Equals(manifest.Format, "csv", StringComparison.OrdinalIgnoreCase) ||
            (manifest.Format is null && (manifest.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) ?? false));
        return csv
            ? ReadCsvAsync(content, manifest, limits, resumeAfterOffset, cancellationToken)
            : ReadJsonAsync(content, manifest, limits, resumeAfterOffset, cancellationToken);
    }

    private static async IAsyncEnumerable<AdapterRow> ReadJsonAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var cursor = new JsonStreamCursor(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var header = new EnvelopeText(limits);
        var factsSeen = false;

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (property is "schema" or "sourceId" or GeneratedAt)
            {
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                header.Set(property, value!.RootElement);
                if (property == "schema") header.RequireSchema(Schema);
                continue;
            }
            if (property != "facts")
                throw FactMapper.NamesSecret(property) ? FactMapper.SecretField("The document")
                    : new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The document has a field that {Schema} does not define.");
            if (factsSeen) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document repeats its facts.");
            factsSeen = true;
            var mapper = Mapper(header, limits);
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            for (var index = 0; await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item; index++)
            {
                using (item)
                {
                    var wanted = run.Begin(out var offset);
                    var locator = $"$.facts[{index}]";
                    // Skipped rows are mapped too: a later row can contradict one of them.
                    var row = DocumentRun.Map(offset, locator, () => mapper.Map(item.RootElement, locator));
                    if (wanted) yield return row;
                }
            }
        }
        header.RequireSchema(Schema);
        if (!factsSeen) throw new AdapterDocumentException(ErrorCodes.MissingField, "The document has no facts.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    private static FactMapper Mapper(EnvelopeText header, AdapterLimits limits)
    {
        header.RequireSchema(Schema);
        var sourceId = header.Require("sourceId");
        if (sourceId.Length > 64) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "Document field 'sourceId' is too long.");
        if (SensitiveText.IsSensitive(sourceId)) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, "Document field 'sourceId' looks like a secret.");
        return new FactMapper(sourceId, Utc(header.Require(GeneratedAt)) ??
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Document field 'generatedAt' is not a UTC time ending in Z."), limits);
    }

    /// <summary>
    /// A CSV file has no envelope. Its source is the registered one it was submitted to, and its preparation time is a manifest option.
    /// Without that time a correction could not be told from the statement it corrects, so it is required and never guessed.
    /// </summary>
    private static async IAsyncEnumerable<AdapterRow> ReadCsvAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var generatedAt = manifest.Options is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty(GeneratedAt, out var stated) ? Utc(stated.GetString()!) : null;
        var mapper = new FactMapper(manifest.SourceCode, generatedAt ??
            throw new AdapterDocumentException(ErrorCodes.MissingField, "CSV files need the option 'generatedAt', the UTC time at which the file was prepared."), limits);
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var reader = new BoundedCsvReader(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);

        var header = await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false);
        if (header is null || header.ErrorCode is not null || header.IsBlank)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV file has no readable header row.");
        var columns = header.Fields.Select(f => f.Trim()).ToList();
        if (columns.Any(FactMapper.NamesSecret)) throw FactMapper.SecretField("The CSV header");
        var kind = FactKinds.Attributes.Keys.FirstOrDefault(k => FactTemplates.Columns(k).SequenceEqual(columns, StringComparer.Ordinal)) ??
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV header is not the header of a fact template. Use a file from contracts/templates/facts and keep its columns unchanged.");

        while (await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false) is { } record)
        {
            // Spreadsheets append rows of empty cells. They state nothing.
            if (record.ErrorCode is null && record.Fields.All(string.IsNullOrWhiteSpace)) continue;
            var wanted = run.Begin(out var offset);
            var locator = $"line:{record.Line}";
            AdapterRow row;
            if (record.ErrorCode is { } code)
                row = AdapterRow.Reject(offset, locator, code, code == ErrorCodes.LimitExceeded
                    ? "The CSV record exceeds a size limit." : "The CSV record is not valid RFC 4180.");
            else if (record.Fields.Count != columns.Count)
            {
                if (!record.Terminated)
                    throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final CSV record is incomplete. The transfer was interrupted.");
                row = AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The CSV record does not have the same number of columns as the header.");
            }
            else if (record.Fields[0].Trim() is var statedKind && statedKind != kind)
                row = statedKind.Length == 0
                    ? AdapterRow.Reject(offset, locator, ErrorCodes.MissingField, "Required field 'kind' is missing or empty.", "kind")
                    : AdapterRow.Reject(offset, locator, ErrorCodes.InvalidValue, $"Field 'kind' is not '{kind}', the kind of this template.", "kind");
            else
                row = DocumentRun.Map(offset, locator, () =>
                {
                    using var fact = ToFact(columns, record.Fields);
                    return mapper.Map(fact.RootElement, locator);
                });
            if (wanted) yield return row;
        }
        run.Complete(source);
    }

    /// <summary>Gives a CSV record the shape of a JSON fact, so that both forms are validated by the same code.</summary>
    private static JsonDocument ToFact(List<string> columns, IReadOnlyList<string> fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            for (var i = 0; i < columns.Count; i++)
            {
                if (i == FactTemplates.FixedColumns.Count) json.WriteStartObject("attributes");
                json.WriteString(columns[i], fields[i]);
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    private static DateTimeOffset? Utc(string text) => text.EndsWith('Z') && SourceTime.TryParseIso(text, out var time, out _) ? time : null;
}
