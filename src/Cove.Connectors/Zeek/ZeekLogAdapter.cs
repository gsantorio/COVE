using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Zeek;

/// <summary>
/// Reads Zeek <c>ssl.log</c> and <c>x509.log</c>, as tab-separated text with its <c>#fields</c> header or as JSON lines.
/// A handshake becomes a flow seen by a network sensor; a certificate entry becomes public certificate metadata.
/// See docs/connectors/zeek.md.
/// </summary>
public sealed class ZeekLogAdapter : IFileAdapter
{
    public const string Kind = "zeek.ssl-log";
    /// <summary>A handshake entry is well under 4 KiB. A certificate entry with many names is the largest line.</summary>
    public const int MaxLineBytes = 64 * 1024;
    private const int MaxColumns = 500;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["Zeek ssl.log and x509.log, tab-separated with #fields", "Zeek ssl.log and x509.log, JSON lines"],
        AcceptedContentTypes = ["text/plain", "text/tab-separated-values", "application/x-ndjson", "application/jsonl", "application/json", "application/octet-stream"],
        RecordKinds = [RecordKinds.Flow, RecordKinds.Certificate],
        EvidenceStates = [EvidenceState.Observed],
        IdStrategy = "Connection key from the source code and Zeek's connection uid, certificate key from the SHA-256 fingerprint. Revision is a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported log file only. No access to the sensor or its network tap is needed.",
        HealthCheck = "Layout validation of every file. The logs do not say whether the sensor lost packets.",
        FieldAllowlist = ZeekRowMapper.FieldAllowlist,
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var mapper = new ZeekRowMapper(limits, manifest.SourceCode);
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var lines = new BoundedLineReader(source, Math.Min(limits.MaxLineBytes, MaxLineBytes));
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        TsvLayout? layout = null;
        var supported = false;

        while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.IsBlank) continue;
            var start = line.Oversized ? (byte)0 : line.Bytes.Span[0];
            if (layout is null && run.Count == 0 && start is not ((byte)'#' or (byte)'{'))
                throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not a Zeek log: it starts with neither a # header line nor a JSON object.");
            if (start == '#' && (layout is not null || run.Count == 0))
            {
                (layout ??= new TsvLayout()).Header(Encoding.UTF8.GetString(line.Bytes.Span));
                continue;
            }
            var selected = run.Begin(out var offset);
            if (!selected)
            {
                // Accounted for by the earlier run.
                supported = true;
                continue;
            }
            var row = layout is null ? MapJson(line, offset, mapper, limits) : MapTsv(line, offset, layout, mapper, limits);
            supported |= row.Rejection?.Code != ErrorCodes.UnsupportedSchema;
            yield return row;
        }
        layout?.RequireFields();
        if (run.Count > 0 && !supported)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "No line is an entry of Zeek's ssl.log or x509.log.");
        run.Complete(source);
    }

    private static AdapterRow TooLong(long offset, string locator) =>
        AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The line exceeds the maximum length.");

    private static AdapterRow MapJson(BoundedLine line, long offset, ZeekRowMapper mapper, AdapterLimits limits)
    {
        var locator = $"line:{line.Number}";
        if (line.Oversized) return TooLong(offset, locator);
        if (!SafeJson.TryParse(line.Bytes, limits.MaxJsonDepth, out var document, out var tooDeep))
        {
            if (tooDeep) return AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The entry is nested too deeply.");
            if (!line.Terminated) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final line is incomplete. The transfer was interrupted.");
            return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The line is not a valid JSON object.");
        }
        using (document)
        {
            var root = document!.RootElement;
            return DocumentRun.Map(offset, locator, () => root.ValueKind != JsonValueKind.Object
                ? throw new RowRejectedException(ErrorCodes.MalformedRow, "The line is not a valid JSON object.")
                : mapper.Map(root, ZeekRowMapper.LogOf(name => root.TryGetProperty(name, out _)), locator));
        }
    }

    private static AdapterRow MapTsv(BoundedLine line, long offset, TsvLayout layout, ZeekRowMapper mapper, AdapterLimits limits)
    {
        var locator = $"line:{line.Number}";
        layout.RequireFields();
        if (line.Oversized) return TooLong(offset, locator);
        if (layout.Row(Encoding.UTF8.GetString(line.Bytes.Span)) is { } row)
            return DocumentRun.Map(offset, locator, () => mapper.Map(row, layout.Log, locator));
        if (!line.Terminated) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final line is incomplete. The transfer was interrupted.");
        return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The line does not have the number of columns that its #fields header names.");
    }

    /// <summary>The header lines of a tab-separated Zeek log. Joined logs repeat them, and the newest header applies.</summary>
    private sealed class TsvLayout
    {
        private char _separator = '\t';
        private string _setSeparator = ",";
        private string _empty = "(empty)";
        private string _unset = "-";
        private string[] _fields = [];

        public ZeekLog Log { get; private set; }

        public void Header(string line)
        {
            // #separator is itself written with a space, because the separator is not known before it.
            if (line.StartsWith("#separator ", StringComparison.Ordinal))
            {
                var separator = Unescape(line[11..]);
                _separator = separator.Length == 1 ? separator[0] : throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The #separator header does not name one character.");
                return;
            }
            var parts = line.Split(_separator);
            string Value() => parts.Length == 2 && parts[1].Length > 0 ? Unescape(parts[1])
                : throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "A Zeek header line does not have one value.");
            switch (parts[0])
            {
                case "#set_separator": _setSeparator = Value(); break;
                case "#empty_field": _empty = Value(); break;
                case "#unset_field": _unset = Value(); break;
                case "#fields":
                    _fields = parts[1..];
                    if (_fields.Length is 0 or > MaxColumns || _fields.Distinct(StringComparer.Ordinal).Count() != _fields.Length)
                        throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The #fields header has no columns, too many, or repeats one.");
                    Log = ZeekRowMapper.LogOf(name => _fields.Contains(name, StringComparer.Ordinal));
                    if (Log == ZeekLog.Other)
                        throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The #fields header is not that of Zeek's ssl.log or x509.log.");
                    break;
            }
        }

        public void RequireFields()
        {
            if (_fields.Length == 0) throw new AdapterDocumentException(ErrorCodes.MissingField, "The log has no #fields header before its entries, so its columns are unknown.");
        }

        /// <summary>The allowlisted columns of one line as named fields, or null when the column count is wrong.</summary>
        public JsonElement? Row(string line)
        {
            var values = line.Split(_separator);
            if (values.Length != _fields.Length) return null;
            var row = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var i = 0; i < values.Length; i++)
            {
                var (name, value) = (_fields[i], values[i]);
                if (value == _unset || !ZeekRowMapper.FieldAllowlist.Contains(name)) continue;
                var empty = value == _empty;
                row[name] = ZeekRowMapper.Lists.Contains(name) ? (empty ? [] : value.Split(_setSeparator).Where(v => v != _unset).Select(Unescape).ToArray())
                    : ZeekRowMapper.Flags.Contains(name) && value is "T" or "F" ? value == "T"
                    : empty ? "" : Unescape(value);
            }
            return JsonSerializer.SerializeToElement(row);
        }

        /// <summary>Zeek writes a byte that would break the layout as \xHH, and a backslash as two.</summary>
        private static string Unescape(string text)
        {
            if (!text.Contains('\\')) return text;
            var source = Encoding.UTF8.GetBytes(text);
            var bytes = new List<byte>(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] == '\\' && i + 3 < source.Length && source[i + 1] == 'x' &&
                    byte.TryParse(source.AsSpan(i + 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                {
                    bytes.Add(value);
                    i += 3;
                }
                else
                {
                    bytes.Add(source[i]);
                    if (source[i] == '\\' && i + 1 < source.Length && source[i + 1] == '\\') i++;
                }
            }
            return Encoding.UTF8.GetString([.. bytes]);
        }
    }
}
