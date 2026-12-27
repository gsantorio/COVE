using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Cmdb;

/// <summary>
/// Reads <c>cove.cmdb-snapshot/1</c>: a COVE-owned envelope around ServiceNow-native rows, as one JSON document
/// or as one CSV file per table. See docs/connectors/cmdb.md.
/// </summary>
public sealed class CmdbSnapshotAdapter : IFileAdapter
{
    public const string Kind = "cmdb.snapshot";
    public const string Schema = "cove.cmdb-snapshot/1";

    private static readonly string[] OptionNames = ["table", "mapping", "site"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema, CmdbCsvMapping.Version],
        AcceptedContentTypes = ["application/json", "text/csv"],
        RecordKinds =
        [
            RecordKinds.System, RecordKinds.Service, RecordKinds.Asset, RecordKinds.Deployment,
            RecordKinds.Relationship, RecordKinds.ServiceSegment,
        ],
        EvidenceStates = [EvidenceState.Installed],
        IdStrategy = "ServiceNow sys_id (service sys_id and sequence for service segments). Revision from sys_mod_count, otherwise a digest of the mapped fields.",
        DeletionSemantics = "fullSnapshotTombstone",
        MinimumPrivileges = "Read-only export of the listed tables and fields. Row-level ACLs must cover the declared scope, or the snapshot is not complete.",
        HealthCheck = "Schema, completeness statement and manifest checks for every file.",
        FieldAllowlist = CmdbRowMapper.FieldAllowlist,
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>
    /// Settings for CSV files, passed as <see cref="FileManifest.Options"/>: <c>table</c> names the exported table,
    /// <c>mapping</c> the column mapping version and <c>site</c> the site code stated by the export.
    /// </summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) =>
        ConfigCheck.Object(config, OptionNames, (name, value) =>
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : null;
            var valid = name switch
            {
                "table" => text is not null && CmdbCsvMapping.Tables.ContainsKey(text),
                "mapping" => text == CmdbCsvMapping.Version,
                _ => text is { Length: > 0 and <= 64 } && !text.Any(char.IsControl),
            };
            return valid ? null : new ConfigIssue(name, ErrorCodes.InvalidValue, $"Setting '{name}' has an unsupported value.");
        });

    public IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..])
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, issue.SafeMessage);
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
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var tablesSeen = false;

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (property != "tables")
            {
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                if (property is "schema" or "instance" or "exportedAt" or "complete" or "site") header.Set(property, value!.RootElement);
                if (property == "schema") header.RequireSchema(Schema);
                if (property == "site" && tablesSeen)
                    throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "Document field 'site' must precede the tables.");
                continue;
            }
            if (tablesSeen) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document repeats its tables.");
            tablesSeen = true;
            RequireEnvelope(header, manifest);
            var mapper = new CmdbRowMapper(header.Get("site"));
            await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
            while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } table)
            {
                // An unmapped table is refused, not skipped: a skipped feed must not look like an empty one.
                if (!CmdbCsvMapping.Tables.ContainsKey(table))
                    throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The document contains a table that schema cove.cmdb-snapshot/1 does not define.");
                if (!tables.Add(table)) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document repeats a table.");
                await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
                var index = 0;
                while (await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item)
                {
                    using (item)
                    {
                        var locator = $"$.tables.{table}[{index++}]";
                        if (!run.Begin(out var offset)) continue;
                        yield return DocumentRun.Map(offset, locator, () => mapper.Map(table, new FieldReader(item.RootElement, limits), locator));
                    }
                }
            }
        }
        header.RequireSchema(Schema);
        if (!tablesSeen) throw new AdapterDocumentException(ErrorCodes.MissingField, "The document has no tables.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    private static void RequireEnvelope(EnvelopeText header, FileManifest manifest)
    {
        header.RequireSchema(Schema);
        header.Require("instance");
        if (!SourceTime.TryParseIso(header.Require("exportedAt"), out _, out _))
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Document field 'exportedAt' is not an ISO 8601 time with a zone.");
        var complete = header.Require("complete");
        if (complete is not ("true" or "false"))
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Document field 'complete' is not true or false.");
        // A partial export must never be able to retire records that it merely omits.
        if (manifest.CompleteSnapshot && complete != "true")
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, "The manifest declares a complete snapshot, but the export states that it is incomplete.");
    }

    private static async IAsyncEnumerable<AdapterRow> ReadCsvAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var table = Option(manifest, "table") ??
            throw new AdapterDocumentException(ErrorCodes.MissingField, "CSV files need the option 'table'.");
        var columns = CmdbCsvMapping.Tables[table];
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var reader = new BoundedCsvReader(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var mapper = new CmdbRowMapper(Option(manifest, "site"));

        var header = await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false);
        if (header is null || header.ErrorCode is not null || header.IsBlank)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV file has no readable header row.");
        var names = header.Fields.Select(f => f.Trim()).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV header repeats a column.");
        if (columns.FirstOrDefault(c => c.Required && !names.Contains(c.Column, StringComparer.Ordinal)) is { } missing)
            throw new AdapterDocumentException(ErrorCodes.MissingField, $"The CSV header lacks required column '{missing.Column}'.");
        var positions = columns.Select(c => (Column: c, Index: names.IndexOf(c.Column))).Where(p => p.Index >= 0).ToList();

        while (await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false) is { } record)
        {
            if (record.IsBlank) continue;
            if (!run.Begin(out var offset)) continue;
            var locator = $"line:{record.Line}";
            if (record.ErrorCode is { } code)
            {
                yield return AdapterRow.Reject(offset, locator, code, code == ErrorCodes.LimitExceeded
                    ? "The CSV record exceeds a size limit." : "The CSV record is not valid RFC 4180.");
                continue;
            }
            if (record.Fields.Count != names.Count)
            {
                if (!record.Terminated)
                    throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final CSV record is incomplete. The transfer was interrupted.");
                yield return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The CSV record does not have the same number of columns as the header.");
                continue;
            }
            yield return DocumentRun.Map(offset, locator, () =>
            {
                using var row = CmdbCsvMapping.ToRow(positions, record.Fields);
                return mapper.Map(table, new FieldReader(row.RootElement, limits), locator);
            });
        }
        run.Complete(source);
    }

    private static string? Option(FileManifest manifest, string name) =>
        manifest.Options is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty(name, out var value) ? value.GetString() : null;
}
