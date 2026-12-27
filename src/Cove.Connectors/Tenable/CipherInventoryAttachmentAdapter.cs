using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Reads one manually supplied plugin 277652 attachment. The manifest must say which scan, host and port it belongs to.
/// See docs/connectors/tenable.md.
/// </summary>
public sealed class CipherInventoryAttachmentAdapter : IFileAdapter
{
    public const string Kind = "tenable.cipher-inventory-attachment";

    private static readonly string[] Options = ["scanId", "targetHostname", "targetAddress", "port", "transport", "pluginVersion", "observedAt"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [SyntheticCipherInventoryLayout1.Layout],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.CipherInventory],
        EvidenceStates = [EvidenceState.Offered, EvidenceState.Tested],
        IdStrategy = "scanId/host/port/protocol/277652/attachment, from the manifest. Revision is a content digest.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Upload access for the registered source. The adapter reads only the supplied file.",
        HealthCheck = "Complete, bounded JSON and a stated scan association. An unknown layout is accepted as pending.",
        FieldAllowlist =
        [
            "layout", "pluginId", "pluginVersion", "observedAt", "target.hostname", "target.address", "target.port", "target.transport",
            "entries[].function", "entries[].name", "entries[].rawId", "entries[].protocolVersion",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, Options, (name, value) =>
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var ok = name switch
        {
            "scanId" => TenableIdentity.IsScanId(text),
            "targetHostname" => TenableIdentity.Hostname(text) is not null,
            "targetAddress" => TenableIdentity.Address(text) is not null,
            "port" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var port) && port is >= 0 and <= 65535,
            "transport" => TenableIdentity.Transport(text) is not null,
            "pluginVersion" => text is { Length: > 0 and <= 64 } && !text.Any(char.IsControl),
            _ => text is not null && SourceTime.TryParseIso(text, out _, out _),
        };
        return ok ? null : new ConfigIssue(name, ErrorCodes.InvalidValue, $"Option '{name}' is not usable.");
    });

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var association = Associate(manifest);
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        CipherInventoryRecord? record = null;
        RowRejectedException? refused = null;
        try
        {
            record = await CipherInventoryReader.ReadAsync(source, association, limits, "$", cancellationToken).ConfigureAwait(false);
        }
        catch (RowRejectedException error)
        {
            refused = error;
        }
        var wanted = run.Begin(out var offset);
        run.Complete(source);
        if (wanted) yield return DocumentRun.Map(offset, "$", () => record ?? throw refused!);
    }

    private AttachmentAssociation Associate(FileManifest manifest)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..]) throw new AdapterDocumentException(issue.Code, issue.SafeMessage);
        if (manifest.Options is not { ValueKind: JsonValueKind.Object } options || !options.TryGetProperty("scanId", out var scanId) ||
            !options.TryGetProperty("port", out var port) || (Text("targetHostname") ?? Text("targetAddress")) is null)
            throw new AdapterDocumentException(ErrorCodes.MissingField,
                "An attachment needs scanId, port, and targetHostname or targetAddress, so that it can be tied to its scan result.");
        DateTimeOffset? observedAt = null;
        string? offset = null;
        if (Text("observedAt") is { } time && SourceTime.TryParseIso(time, out var utc, out offset)) observedAt = utc;
        return new AttachmentAssociation
        {
            ScanId = scanId.GetString()!,
            Hostname = TenableIdentity.Hostname(Text("targetHostname")),
            Address = TenableIdentity.Address(Text("targetAddress")),
            Port = port.GetInt32(),
            Transport = TenableIdentity.Transport(Text("transport")) ?? "tcp",
            PluginVersion = Text("pluginVersion"),
            ObservedAt = observedAt,
            OriginalOffset = offset,
        };

        string? Text(string name) => options.TryGetProperty(name, out var value) ? value.GetString() : null;
    }
}
