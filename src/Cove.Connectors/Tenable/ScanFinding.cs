using System.Globalization;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>One allowlisted scanner result, already read from its source but not yet tied to a scan identity.</summary>
internal sealed record ScanFinding
{
    public required string PluginId { get; init; }
    public string? PluginName { get; init; }
    public string? PluginVersion { get; init; }
    public string? PluginModified { get; init; }
    public string? Severity { get; init; }
    public string? Hostname { get; init; }
    public string? Address { get; init; }
    public required int Port { get; init; }
    public required string Transport { get; init; }
    public string? Service { get; init; }
    /// <summary>Output text of a post-quantum plugin. Parsed here and never stored.</summary>
    public string? Output { get; init; }
    public bool OutputTooLong { get; init; }
    public DateTimeOffset? ObservedAt { get; init; }
    public string? OriginalOffset { get; init; }
    /// <summary>What the source says about when and where it tested. Built by COVE from permitted fields only.</summary>
    public IReadOnlyList<string> Context { get; init; } = [];
    public string? ScanName { get; init; }
    public string? Repository { get; init; }
    public string? State { get; init; }
    public long? RevisionOrder { get; init; }
    public string? AttachmentName { get; init; }
    public string? AttachmentId { get; init; }
    public bool? AttachmentPresent { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>Builds the record. The result kind and evidence state come from the plugin ID alone, never from the text.</summary>
    public ScanResultRecord ToRecord(string scanId, string locator)
    {
        var kind = TenablePlugins.KindOf(PluginId) ?? throw RowRejectedException.Invalid("pluginID", "is not on the allowlist");
        var detailed = kind != ScanResultKinds.Other;
        var reasons = new List<string>(Reasons);
        if (ObservedAt is null) reasons.Add("observedAt: the source does not state a scan time with a time zone for this host");
        if (Port == 0) reasons.Add("port: the scanner reported a host-level result without a port");

        IReadOnlyList<string> groups = [];
        if (TenablePlugins.ReadsOutput(PluginId)) groups = ReadGroups(reasons);

        List<string> context = [];
        if (detailed)
        {
            context.Add($"Scanner plugin {PluginId} tested {(Port == 0 ? "the host" : string.Create(CultureInfo.InvariantCulture, $"{Transport}/{Port}"))} on {Hostname ?? Address}.");
            context.AddRange(Context);
            if (PluginModified is not null) context.Add($"Plugin last modified {PluginModified}.");
        }
        if (kind == ScanResultKinds.PqcNotOffered)
        {
            context.Add("The negative result covers only the tested service, network path and time.");
            reasons.Add("result: a scanner negative is limited to the tested path and time. It does not show that post-quantum key exchange is unsupported elsewhere");
        }
        if (kind == ScanResultKinds.PqcOffered)
            reasons.Add("result: an offer is not evidence that any client negotiated it");

        var record = new ScanResultRecord
        {
            NativeKey = TenableIdentity.NativeKey(scanId, Hostname, Address, Port, Transport, PluginId),
            SourceRevision = "",
            RevisionMethod = "digest",
            RevisionOrder = RevisionOrder,
            ObservedAt = ObservedAt,
            OriginalOffset = OriginalOffset,
            ContentDigest = "",
            RowLocator = locator,
            ScanId = scanId,
            ScanName = ScanName,
            Repository = Repository,
            TargetHostname = Hostname,
            TargetAddress = Address,
            Port = Port == 0 ? null : Port,
            Transport = Transport,
            Service = detailed ? Service : null,
            PluginId = PluginId,
            PluginName = detailed ? PluginName : null,
            PluginVersion = detailed ? PluginVersion : null,
            Severity = Severity,
            ResultKind = kind,
            OfferedGroups = groups,
            TestContext = detailed ? string.Join(' ', context) : null,
            State = State,
            AttachmentName = AttachmentName,
            AttachmentId = AttachmentId,
            AttachmentPresent = AttachmentPresent,
            EvidenceState = kind == ScanResultKinds.PqcOffered ? EvidenceState.Offered : EvidenceState.Tested,
            Method = ObservationMethod.Scanner,
            Uncertainty = reasons,
        };
        var digest = TenableDigest.ScanResult(record);
        return record with { SourceRevision = digest, ContentDigest = digest };
    }

    private IReadOnlyList<string> ReadGroups(List<string> reasons)
    {
        if (OutputTooLong)
        {
            reasons.Add("offeredGroups: the plugin output is longer than permitted and was not read");
            return [];
        }
        if (string.IsNullOrWhiteSpace(Output))
        {
            reasons.Add("offeredGroups: the source has no plugin output for this result");
            return [];
        }
        foreach (var layout in PluginOutputLayouts.Known)
        {
            if (layout.ReadGroups(Output) is not { } groups) continue;
            if (layout.FormatStatus != TenableFormat.Verified)
                reasons.Add($"offeredGroups: read with the {layout.FormatStatus} layout {layout.Name}, which is not verified against real scanner output");
            return groups;
        }
        reasons.Add("offeredGroups: the plugin output is in a layout that is not verified, so no names were read from it");
        return [];
    }
}

/// <summary>Limits for optional source text. Unusable text is withheld with a reason that never repeats it.</summary>
internal static class OptionalText
{
    /// <summary>Column width of ordinary text in the COVE database.</summary>
    public const int MaxLength = 400;

    public static string? Keep(string field, string? value, List<string> reasons)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length <= MaxLength && !text.Any(char.IsControl)) return text;
        reasons.Add($"{field}: withheld because the source value is too long or contains control characters");
        return null;
    }
}

/// <summary>Content digests in a fixed field order. Locator and uncertainty wording are left out. Append new fields at the end.</summary>
internal static class TenableDigest
{
    public static string ScanResult(ScanResultRecord r) => Canonical.Digest(
        ("kind", RecordKinds.ScanResult), ("nativeKey", r.NativeKey), ("observedAt", r.ObservedAt), ("scanId", r.ScanId),
        ("scanName", r.ScanName), ("repository", r.Repository), ("scanner", r.Scanner), ("targetHostname", r.TargetHostname),
        ("targetAddress", r.TargetAddress), ("port", r.Port), ("transport", r.Transport), ("service", r.Service),
        ("pluginId", r.PluginId), ("pluginName", r.PluginName), ("pluginVersion", r.PluginVersion), ("severity", r.Severity),
        ("resultKind", r.ResultKind), ("offeredGroups", r.OfferedGroups), ("testContext", r.TestContext), ("state", r.State),
        ("attachmentName", r.AttachmentName), ("attachmentId", r.AttachmentId), ("attachmentPresent", r.AttachmentPresent),
        ("evidenceState", r.EvidenceState), ("method", r.Method),
        // Left out when empty, so a source without them keeps its digests.
        ("items", r.Items.Count == 0 ? null : r.Items.Select(i => $"{i.Function}|{i.Name}|{i.RawId}|{i.ProtocolVersion}")));

    public static string CipherInventory(CipherInventoryRecord r) => Canonical.Digest(
        ("kind", RecordKinds.CipherInventory), ("nativeKey", r.NativeKey), ("observedAt", r.ObservedAt), ("scanId", r.ScanId),
        ("targetHostname", r.TargetHostname), ("targetAddress", r.TargetAddress), ("port", r.Port), ("transport", r.Transport),
        ("pluginId", r.PluginId), ("pluginVersion", r.PluginVersion), ("parserVersion", r.ParserVersion),
        ("formatStatus", r.FormatStatus), ("items", r.Items.Select(i => $"{i.Function}|{i.Name}|{i.RawId}|{i.ProtocolVersion}")),
        ("evidenceState", r.EvidenceState), ("method", r.Method));
}
