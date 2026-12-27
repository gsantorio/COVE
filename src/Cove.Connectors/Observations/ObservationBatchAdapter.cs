using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Observations;

/// <summary>Reads COVE's own <c>cove.observations/1</c> batch (COVE-Build.md §8). See docs/connectors/observations.md.</summary>
public sealed class ObservationBatchAdapter : IFileAdapter
{
    public const string Kind = "cove.observations";
    public const string Schema = "cove.observations/1";

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.Flow],
        EvidenceStates = EvidenceState.All,
        IdStrategy = "Native key from sourceId and recordId. Revision supplied by the sender. The batch ID is not part of the identity.",
        DeletionSemantics = "none",
        MinimumPrivileges = "A machine principal limited to observation ingest for its registered source.",
        HealthCheck = "Batch schema validation. Freshness follows from the newest accepted observation.",
        FieldAllowlist =
        [
            "schema", "sourceId", "batchId", "records[].recordId", "records[].revision", "records[].observedAt",
            "records[].evidenceState", "records[].method", "records[].client.assetRef", "records[].client.process",
            "records[].server.name", "records[].server.port", "records[].transport", "records[].protocol",
            "records[].version", "records[].function", "records[].selectedGroup", "records[].handshakeCompletion",
            "records[].peerVerification",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var cursor = new JsonStreamCursor(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var header = new EnvelopeText(limits);
        var recordsSeen = false;

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (property != "records")
            {
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                if (property is "schema" or "sourceId" or "batchId") header.Set(property, value!.RootElement);
                if (property == "schema") header.RequireSchema(Schema);
                continue;
            }
            if (recordsSeen) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The batch repeats its records.");
            recordsSeen = true;
            header.RequireSchema(Schema);
            var sourceId = header.Require("sourceId");
            header.Require("batchId");
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            while (await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item)
            {
                using (item)
                {
                    if (!run.Begin(out var offset)) continue;
                    var locator = $"$.records[{offset}]";
                    yield return DocumentRun.Map(offset, locator, () => Map(new FieldReader(item.RootElement, limits), sourceId, locator));
                }
            }
        }
        header.RequireSchema(Schema);
        if (!recordsSeen) throw new AdapterDocumentException(ErrorCodes.MissingField, "The batch has no records list.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    private static FlowRecord Map(FieldReader row, string sourceId, string locator)
    {
        var recordId = row.RequiredText("recordId", 256);
        var revision = row.RequiredInteger("revision");
        if (!SourceTime.TryParseIso(row.RequiredText("observedAt"), out var observedAt, out var originalOffset))
            throw RowRejectedException.Invalid("observedAt", "is not an ISO 8601 time with a zone and at most seven fractional digits");
        var evidenceState = OneOf(row, "evidenceState", EvidenceState.All, null);
        var method = OneOf(row, "method", ObservationMethod.All, null);
        var function = row.RequiredText("function");
        if (function != CryptoFunction.KeyEstablishment)
            throw new RowRejectedException(ErrorCodes.InvalidValue,
                "Only function keyEstablishment is supported in this version. G2 adds the other functions.", "function");

        var client = row.RequiredObject("client");
        var server = row.RequiredObject("server");
        var assetRef = client.RequiredText("assetRef", 256);
        var process = client.Text("process");
        var group = row.Text("selectedGroup");
        var completion = OneOf(row, "handshakeCompletion", HandshakeCompletion.All, HandshakeCompletion.Unknown);
        var peer = OneOf(row, "peerVerification", PeerVerification.All, PeerVerification.Unknown);

        var reasons = row.Uncertainty;
        if (group is null) reasons.Add("selectedGroup: not reported by the source");
        if (completion == HandshakeCompletion.Unknown) reasons.Add("handshakeCompletion: the source does not know whether the handshake completed");
        if (peer == PeerVerification.Unknown) reasons.Add("peerVerification: the source does not know whether the peer was verified");
        reasons.Add("handshakeSignature: not part of a key exchange observation");

        var flow = new FlowRecord
        {
            NativeKey = $"{sourceId}/{recordId}",
            SourceRevision = revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            RevisionMethod = "source",
            RevisionOrder = revision,
            ObservedAt = observedAt,
            OriginalOffset = originalOffset,
            ContentDigest = "",
            RowLocator = locator,
            Lineage = $"cove:{sourceId}",
            RunId = "-",
            FlowId = recordId,
            Computer = assetRef,
            DestinationPort = (int)server.RequiredInteger("port", 1, 65535),
            Transport = row.Text("transport"),
            Protocol = row.Text("protocol"),
            ProtocolVersion = row.Text("version"),
            Sni = server.RequiredText("name"),
            SelectedGroup = group,
            SourceProcess = process is null ? null : new ProcessRef(process, null, null),
            HandshakeCompletion = completion,
            PeerVerification = peer,
            // The batch names the client asset, so the observation is stated from the client's side.
            ObservedRole = ObservedRole.Client,
            CaptureQuality = process is null ? [] : [CaptureQualityFlag.ProcessBestEffort],
            EvidenceState = evidenceState,
            Method = method,
            Uncertainty = reasons,
        };
        return flow with { ContentDigest = RecordDigest.Flow(flow) };
    }

    private static string OneOf(FieldReader row, string name, IReadOnlyList<string> allowed, string? whenAbsent)
    {
        var value = whenAbsent is null || row.Has(name) ? row.RequiredText(name) : whenAbsent;
        return allowed.Contains(value, StringComparer.Ordinal) ? value
            : throw RowRejectedException.Invalid(row.PathOf(name), "is not a known value");
    }
}
