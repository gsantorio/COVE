using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Cipherazzi;

/// <summary>
/// Reads Cipherazzi Publisher events (<c>cipherazzi.event/1</c>) from UTF-8 JSONL. The mapping, and the
/// upstream v1.4 files its field semantics were read from, are listed in docs/connectors/cipherazzi.md.
/// </summary>
public sealed class PublisherJsonlAdapter : IFileAdapter
{
    public const string Kind = "cipherazzi.publisher-jsonl";
    public const string Schema = "cipherazzi.event/1";
    private const string SchemaFamily = "cipherazzi.event/";

    /// <summary>
    /// The Publisher bounds each event to 16 KiB. Twice that leaves room for a forwarder that re-serializes with
    /// white space, and still refuses lines that cannot be Publisher events.
    /// </summary>
    public const int MaxEventBytes = 32 * 1024;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema, "Cipherazzi v1.4 (a22ef216d0a091ac294f5dede2505ce275d8b127)", "journal schema 6"],
        AcceptedContentTypes = ["application/x-ndjson", "application/jsonl", "application/octet-stream", "text/plain"],
        RecordKinds = [RecordKinds.Flow, RecordKinds.EndpointReport, RecordKinds.CaptureHealth, RecordKinds.UpstreamPolicy],
        EvidenceStates = [EvidenceState.Observed],
        IdStrategy = "Native key from database_id, run_id and flow_id or event id. Revision from the journal revision, which is only comparable within one database_id.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported file only. No access to the capture journal, host or Relay is needed.",
        HealthCheck = "File schema and manifest checks, plus capture health events in the feed. An export without health events leaves capture loss unknown.",
        FieldAllowlist = PublisherEventMapper.FieldAllowlist,
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>
    /// Optional setting <c>databaseIds</c>: the capture journals this source may deliver. The same object can be
    /// passed as <see cref="FileManifest.Options"/>, which is where it takes effect.
    /// </summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) =>
        ConfigCheck.Object(config, ["databaseIds"], (name, value) =>
            value.ValueKind == JsonValueKind.Array && value.GetArrayLength() is > 0 and <= 10_000 &&
            value.EnumerateArray().All(id => id.ValueKind == JsonValueKind.String && PublisherEventMapper.IsDatabaseId(id.GetString()!))
                ? null
                : new ConfigIssue(name, ErrorCodes.InvalidValue, "databaseIds must be a non-empty list of journal database identifiers."));

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..])
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, issue.SafeMessage);
        var mapper = new PublisherEventMapper(limits, ExpectedDatabases(manifest.Options));
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var lines = new BoundedLineReader(source, Math.Min(limits.MaxLineBytes, MaxEventBytes));
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var supported = false;

        while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.IsBlank) continue;
            var selected = run.Begin(out var offset);
            // A skipped row was accounted for by the earlier run. Only the first line is looked at again.
            if (!selected && offset > 0)
            {
                supported = true;
                continue;
            }
            var row = MapLine(line, offset, mapper, limits);
            supported |= row.Rejection?.Code != ErrorCodes.UnsupportedSchema;
            if (selected) yield return row;
        }
        if (run.Count > 0 && !supported)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "No row uses a supported event schema (cipherazzi.event/1).");
        run.Complete(source);
    }

    private static AdapterRow MapLine(BoundedLine line, long offset, PublisherEventMapper mapper, AdapterLimits limits)
    {
        var locator = $"line:{line.Number}";
        var first = offset == 0;
        if (line.Oversized)
            return AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The line exceeds the maximum event size.");
        if (!SafeJson.TryParse(line.Bytes, limits.MaxJsonDepth, out var document, out var tooDeep))
        {
            if (tooDeep) return AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The event is nested too deeply.");
            if (first) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file does not start with a JSON event.");
            if (!line.Terminated)
                throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final line is incomplete. The transfer was interrupted.");
            return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The line is not a valid JSON object.");
        }
        using (document)
        {
            var root = document!.RootElement;
            if (first) RequireEventFile(root);
            return DocumentRun.Map(offset, locator, () => mapper.Map(root, locator));
        }
    }

    private static void RequireEventFile(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file does not start with a JSON event.");
        var familiar = false;
        try
        {
            familiar = root.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.String &&
                schema.GetString()!.StartsWith(SchemaFamily, StringComparison.Ordinal);
        }
        catch (InvalidOperationException)
        {
            // Not valid Unicode, so not a schema name this adapter knows.
        }
        if (!familiar)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The file does not contain Cipherazzi Publisher events.");
    }

    private static HashSet<string>? ExpectedDatabases(JsonElement? options) =>
        options is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("databaseIds", out var ids)
            ? [.. ids.EnumerateArray().Select(id => id.GetString()!)]
            : null;
}
