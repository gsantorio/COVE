using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>The scan result an attachment belongs to. It comes from the upload manifest or the API, never from the attachment.</summary>
public sealed record AttachmentAssociation
{
    public required string ScanId { get; init; }
    public string? Hostname { get; init; }
    public string? Address { get; init; }
    /// <summary>0 for a host-level inventory.</summary>
    public required int Port { get; init; }
    public string Transport { get; init; } = "tcp";
    public string? PluginVersion { get; init; }
    public DateTimeOffset? ObservedAt { get; init; }
    public string? OriginalOffset { get; init; }
    public long? RevisionOrder { get; init; }
}

/// <summary>
/// One known JSON layout of the plugin 277652 attachment. The document names its layout in its first property,
/// <c>layout</c>. A document that names none, or an unknown one, stays pending.
/// </summary>
internal interface ICipherInventoryLayout
{
    string Identifier { get; }
    string ParserVersion { get; }
    string FormatStatus { get; }
    /// <summary>Reads the rest of the root object. The pump stands on the value of <c>layout</c>.</summary>
    ValueTask<CipherInventoryContent> ReadAsync(JsonTokenPump json, AttachmentAssociation association, AdapterLimits limits, CancellationToken cancellationToken);
}

internal sealed record CipherInventoryContent(IReadOnlyList<InventoryItem> Items, string? PluginVersion, DateTimeOffset? ObservedAt, IReadOnlyList<string> Reasons);

internal static class CipherInventoryReader
{
    public const string PendingParserVersion = "none";

    /// <summary>No real Tenable layout is here, because no sanitized sample has been verified.</summary>
    public static IReadOnlyList<ICipherInventoryLayout> Known { get; } = [new SyntheticCipherInventoryLayout1()];

    /// <summary>Reads one attachment to its end and returns exactly one record.</summary>
    public static async Task<CipherInventoryRecord> ReadAsync(BoundedByteSource source, AttachmentAssociation association,
        AdapterLimits limits, string locator, CancellationToken cancellationToken)
    {
        var json = new JsonTokenPump(source, limits);
        ICipherInventoryLayout? layout = null;
        CipherInventoryContent? content = null;
        if (await json.NextAsync(cancellationToken).ConfigureAwait(false) && json.Type == JsonTokenType.StartObject &&
            await json.NextAsync(cancellationToken).ConfigureAwait(false) && json is { Type: JsonTokenType.PropertyName, Text: "layout" } &&
            await json.NextAsync(cancellationToken).ConfigureAwait(false) && json.Type == JsonTokenType.String)
        {
            layout = Known.FirstOrDefault(l => l.Identifier == json.Text);
            if (layout is not null) content = await layout.ReadAsync(json, association, limits, cancellationToken).ConfigureAwait(false);
        }
        // An unknown layout is still checked to be complete, bounded JSON.
        while (await json.NextAsync(cancellationToken).ConfigureAwait(false)) { }

        List<string> reasons = [.. content?.Reasons ?? []];
        if (layout is null)
            reasons.Add("items: the attachment is in a layout that is not verified, so nothing was read from it");
        else if (layout.FormatStatus != TenableFormat.Verified)
            reasons.Add($"items: read with the {layout.FormatStatus} layout {layout.ParserVersion}, which is not verified against a real attachment");
        var observedAt = content?.ObservedAt ?? association.ObservedAt;
        if (observedAt is null) reasons.Add("observedAt: neither the attachment nor its manifest states the scan time");
        if (association.Port == 0) reasons.Add("port: the inventory describes the host, not one service");

        var record = new CipherInventoryRecord
        {
            // The suffix keeps the attachment apart from the scan result it belongs to.
            NativeKey = TenableIdentity.NativeKey(association.ScanId, association.Hostname, association.Address, association.Port,
                association.Transport, TenablePlugins.CipherInventory + "/attachment"),
            SourceRevision = "",
            RevisionMethod = "digest",
            RevisionOrder = association.RevisionOrder,
            ObservedAt = observedAt,
            OriginalOffset = content?.ObservedAt is null ? association.OriginalOffset : null,
            ContentDigest = "",
            RowLocator = locator,
            ScanId = association.ScanId,
            TargetHostname = association.Hostname,
            TargetAddress = association.Address,
            Port = association.Port == 0 ? null : association.Port,
            Transport = association.Transport,
            PluginId = TenablePlugins.CipherInventory,
            PluginVersion = content?.PluginVersion ?? association.PluginVersion,
            ParserVersion = layout?.ParserVersion ?? PendingParserVersion,
            FormatStatus = layout?.FormatStatus ?? TenableFormat.Pending,
            Items = content?.Items ?? [],
            // A scanner's inventory says what the target offered to it. Without readable items it says only that a test ran.
            EvidenceState = content is { Items.Count: > 0 } ? EvidenceState.Offered : EvidenceState.Tested,
            Method = ObservationMethod.Scanner,
            Uncertainty = reasons,
        };
        var digest = TenableDigest.CipherInventory(record);
        return record with { SourceRevision = digest, ContentDigest = digest };
    }
}

/// <summary>
/// COVE's own example layout, NOT Tenable's. Schema: contracts/schemas/cove.tenable-cipher-inventory.synthetic-1.schema.json.
/// </summary>
internal sealed partial class SyntheticCipherInventoryLayout1 : ICipherInventoryLayout
{
    public const string Layout = "cove.tenable-cipher-inventory/synthetic-1";
    private const int MaxItems = 4096;
    private const int MaxListedProblems = 10;

    public string Identifier => Layout;
    public string ParserVersion => "synthetic-1";
    public string FormatStatus => TenableFormat.Synthetic;

    public async ValueTask<CipherInventoryContent> ReadAsync(JsonTokenPump json, AttachmentAssociation association,
        AdapterLimits limits, CancellationToken cancellationToken)
    {
        var items = new List<InventoryItem>();
        var reasons = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { "layout" };
        string? pluginVersion = null;
        DateTimeOffset? observedAt = null;
        while (await json.NextAsync(cancellationToken).ConfigureAwait(false) && json.Type == JsonTokenType.PropertyName)
        {
            var name = json.Text;
            if (name is "layout" or "pluginId" or "pluginVersion" or "observedAt" or "target" or "entries" && !seen.Add(name))
                throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"Attachment field '{name}' is repeated.");
            await json.NextAsync(cancellationToken).ConfigureAwait(false);
            switch (name)
            {
                case "pluginId":
                    if (json.Text != TenablePlugins.CipherInventory) throw Mismatch("pluginId");
                    break;
                case "pluginVersion":
                    pluginVersion = OptionalText.Keep("pluginVersion", json.Type == JsonTokenType.String ? json.Text : null, reasons);
                    break;
                case "observedAt":
                    if (json.Type != JsonTokenType.String || json.Text is null || !SourceTime.TryParseIso(json.Text, out var time, out _))
                        throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Attachment field 'observedAt' is not an ISO 8601 time with a zone.");
                    observedAt = time;
                    break;
                case "target":
                    CheckTarget(await ReadScalarsAsync(json, "target", cancellationToken).ConfigureAwait(false), association);
                    break;
                case "entries":
                    await ReadEntriesAsync(json, items, reasons, limits, cancellationToken).ConfigureAwait(false);
                    break;
            }
            await json.SkipAsync(cancellationToken).ConfigureAwait(false);
        }
        if (!seen.Contains("entries")) throw new AdapterDocumentException(ErrorCodes.MissingField, "Attachment field 'entries' is missing.");
        return new CipherInventoryContent(items, pluginVersion, observedAt, reasons);
    }

    private static async ValueTask ReadEntriesAsync(JsonTokenPump json, List<InventoryItem> items, List<string> reasons,
        AdapterLimits limits, CancellationToken cancellationToken)
    {
        if (json.Type != JsonTokenType.StartArray) throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Attachment field 'entries' is not a list.");
        int index = 0, unusable = 0;
        while (await json.NextAsync(cancellationToken).ConfigureAwait(false) && json.Type != JsonTokenType.EndArray)
        {
            if (index >= Math.Min(MaxItems, limits.MaxRecords))
                throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The attachment lists more items than permitted.");
            var entry = json.Type == JsonTokenType.StartObject ? await ReadScalarsAsync(json, "entries", cancellationToken).ConfigureAwait(false) : null;
            await json.SkipAsync(cancellationToken).ConfigureAwait(false);
            if (Item(entry) is { } item) items.Add(item);
            else if (++unusable <= MaxListedProblems) reasons.Add($"entries[{index}]: skipped because its function or a name is not usable");
            index++;
        }
        if (unusable > MaxListedProblems) reasons.Add($"entries: {unusable} items were skipped in total");
    }

    private static InventoryItem? Item(Dictionary<string, string?>? entry)
    {
        if (entry is null) return null;
        var function = entry.GetValueOrDefault("function");
        if (function != "protocolVersion" && !CryptoFunction.All.Contains(function)) return null;
        if (entry.GetValueOrDefault("name") is not { } name || !Token().IsMatch(name)) return null;
        var (rawId, version) = (entry.GetValueOrDefault("rawId"), entry.GetValueOrDefault("protocolVersion"));
        if (rawId is not null && !Token().IsMatch(rawId) || version is not null && !Token().IsMatch(version)) return null;
        return new InventoryItem(function!, name, rawId, version);
    }

    /// <summary>Reads the string and number properties of one object. Nested values are passed over.</summary>
    private static async ValueTask<Dictionary<string, string?>> ReadScalarsAsync(JsonTokenPump json, string field, CancellationToken cancellationToken)
    {
        if (json.Type != JsonTokenType.StartObject) throw new AdapterDocumentException(ErrorCodes.InvalidValue, $"Attachment field '{field}' is not an object.");
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (await json.NextAsync(cancellationToken).ConfigureAwait(false) && json.Type == JsonTokenType.PropertyName)
        {
            var name = json.Text;
            await json.NextAsync(cancellationToken).ConfigureAwait(false);
            if (name is "function" or "name" or "rawId" or "protocolVersion" or "hostname" or "address" or "port" or "transport" &&
                !values.TryAdd(name, json.Type is JsonTokenType.String or JsonTokenType.Number ? json.Text ?? "" : null))
                throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The attachment repeats a field inside one object.");
            await json.SkipAsync(cancellationToken).ConfigureAwait(false);
        }
        return values;
    }

    /// <summary>A target stated inside the attachment must agree with the association, otherwise the upload went to the wrong place.</summary>
    private static void CheckTarget(Dictionary<string, string?> target, AttachmentAssociation association)
    {
        if (target.GetValueOrDefault("hostname") is { } hostname && association.Hostname is not null &&
            !association.Hostname.Equals(TenableIdentity.Hostname(hostname), StringComparison.OrdinalIgnoreCase)) throw Mismatch("target.hostname");
        if (target.GetValueOrDefault("address") is { } address && association.Address is not null &&
            association.Address != TenableIdentity.Address(address)) throw Mismatch("target.address");
        if (target.GetValueOrDefault("port") is { } port &&
            port != association.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)) throw Mismatch("target.port");
        if (target.GetValueOrDefault("transport") is { } transport && transport != association.Transport) throw Mismatch("target.transport");
    }

    private static AdapterDocumentException Mismatch(string field) =>
        new(ErrorCodes.InvalidValue, $"Attachment field '{field}' does not match the scan result it was submitted for.");

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9 _.,+/:()-]{0,127}\z")]
    private static partial Regex Token();
}
