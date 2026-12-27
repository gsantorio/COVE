using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>Document-level counts that <see cref="IFileAdapter"/> has no place for.</summary>
public sealed class NessusReadCounts
{
    public long Hosts { get; internal set; }
    public long ReportItems { get; internal set; }
    /// <summary>Report items from plugins that are not on the allowlist. They are neither rows nor rejections.</summary>
    public long SkippedPlugins { get; internal set; }
}

/// <summary>Streams <c>NessusClientData_v2</c> exports. See docs/connectors/tenable.md.</summary>
public sealed class NessusXmlAdapter : IFileAdapter
{
    public const string Kind = "tenable.nessus-xml";
    public const string Root = "NessusClientData_v2";

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Root],
        AcceptedContentTypes = ["application/xml", "text/xml", "application/octet-stream"],
        RecordKinds = [RecordKinds.ScanResult],
        EvidenceStates = [EvidenceState.Offered, EvidenceState.Tested],
        IdStrategy = "scanId/host/port/protocol/pluginId. The scan ID is the report name and earliest host start, unless the manifest supplies one. Revision is a content digest.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Upload access for the registered source. The adapter reads only the supplied file.",
        HealthCheck = "Root element, encoding and completeness. Freshness follows from the newest accepted host scan time.",
        FieldAllowlist =
        [
            "Report@name", "ReportHost@name", "HostProperties/tag[host-ip]", "HostProperties/tag[host-fqdn]",
            "HostProperties/tag[HOST_START]", "HostProperties/tag[HOST_START_TIMESTAMP]",
            "HostProperties/tag[HOST_END]", "HostProperties/tag[HOST_END_TIMESTAMP]",
            "ReportItem@port", "ReportItem@svc_name", "ReportItem@protocol", "ReportItem@severity", "ReportItem@pluginID",
            "ReportItem@pluginName", "ReportItem@pluginFamily", "ReportItem/script_version",
            "ReportItem/plugin_modification_date", "ReportItem/plugin_output (277650 and 277653 only)",
            "ReportItem/attachment@name (277652 only)",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, ["scanId"], (name, value) =>
        value.ValueKind == JsonValueKind.String && TenableIdentity.IsScanId(value.GetString()) ? null
            : new ConfigIssue(name, ErrorCodes.InvalidValue, "The scan ID must be plain text of at most 200 characters."));

    public IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default) =>
        ReadAsync(content, manifest, limits, new NessusReadCounts(), resumeAfterOffset, cancellationToken);

    /// <summary>As the interface method, and fills <paramref name="counts"/> while reading.</summary>
    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        NessusReadCounts counts, long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..])
            throw new AdapterDocumentException(issue.Code, issue.SafeMessage);
        var scanId = manifest.Options is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty("scanId", out var supplied)
            ? supplied.GetString() : null;

        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        using var xml = new NessusXmlCursor(source, limits, Root);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        // Without a supplied scan ID the scan start is known only once every host has been seen, so the small
        // mapped rows wait here. The document itself is never held.
        var waiting = new List<Draft>();
        DateTimeOffset? scanStart = null;
        string? reportName = null;
        var reportSeen = false;

        await xml.OpenAsync(cancellationToken).ConfigureAwait(false);
        while (await xml.NextChildAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // The Policy element can hold scan credentials. Nothing in it is ever looked at.
            if (xml.Name != "Report") continue;
            if (reportSeen) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document contains more than one report.");
            reportSeen = true;
            reportName = OptionalText.Keep("scanName", xml.Attribute("name"), []);
            while (await xml.NextChildAsync(1, cancellationToken).ConfigureAwait(false))
            {
                if (xml.Name != "ReportHost") continue;
                var host = new Host((int)counts.Hosts++, xml.Attribute("name"));
                var item = -1;
                while (await xml.NextChildAsync(2, cancellationToken).ConfigureAwait(false))
                {
                    if (xml.Name == "HostProperties")
                    {
                        await ReadPropertiesAsync(xml, host, limits, cancellationToken).ConfigureAwait(false);
                        if (host.Start is { } start && (scanStart is null || start < scanStart)) scanStart = start;
                        continue;
                    }
                    if (xml.Name != "ReportItem") continue;
                    item++;
                    counts.ReportItems++;
                    var pluginId = xml.Attribute("pluginID")?.Trim();
                    if (!string.IsNullOrEmpty(pluginId) && TenablePlugins.KindOf(pluginId) is null)
                    {
                        counts.SkippedPlugins++;
                        continue;
                    }
                    var locator = $"Report/ReportHost[{host.Index}]/ReportItem[{item}]";
                    if (!run.Begin(out var offset)) continue;
                    var draft = await ReadItemAsync(xml, host, pluginId, reportName, offset, locator, limits, cancellationToken).ConfigureAwait(false);
                    if (scanId is null) waiting.Add(draft);
                    else yield return draft.Finish(scanId);
                }
            }
        }
        await xml.EndAsync(cancellationToken).ConfigureAwait(false);
        if (!reportSeen) throw new AdapterDocumentException(ErrorCodes.MissingField, "The document has no Report element.");
        run.Complete(source);

        scanId ??= TenableIdentity.ScanId(reportName, scanStart);
        if (scanId is null && waiting.Exists(d => d.Refused is null))
            throw new AdapterDocumentException(ErrorCodes.MissingField,
                "The report does not state a usable name and a host start time with a time zone. Supply scanId with the file.");
        foreach (var draft in waiting) yield return draft.Finish(scanId ?? "");
    }

    private static async ValueTask ReadPropertiesAsync(NessusXmlCursor xml, Host host, AdapterLimits limits, CancellationToken cancellationToken)
    {
        while (await xml.NextChildAsync(3, cancellationToken).ConfigureAwait(false))
        {
            if (xml.Name != "tag" || xml.Attribute("name") is not { } name ||
                name is not ("host-ip" or "host-fqdn" or "HOST_START" or "HOST_START_TIMESTAMP" or "HOST_END" or "HOST_END_TIMESTAMP")) continue;
            var text = await xml.ReadTextAsync(limits.MaxStringLength, cancellationToken).ConfigureAwait(false);
            if (text is null) host.Problem ??= new RowRejectedException(ErrorCodes.LimitExceeded, $"Host property '{name}' is too long.", name);
            else host.Properties.TryAdd(name, text.Trim());
        }
        host.Resolve();
    }

    private static async ValueTask<Draft> ReadItemAsync(NessusXmlCursor xml, Host host, string? pluginId, string? reportName,
        long offset, string locator, AdapterLimits limits, CancellationToken cancellationToken)
    {
        // Attributes disappear once the reader moves on to the child elements.
        var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in (string[])["port", "svc_name", "protocol", "severity", "pluginName", "pluginFamily"])
            attributes[name] = xml.Attribute(name);

        string? version = null, modified = null, output = null, attachmentName = null;
        bool outputTooLong = false, attachmentSeen = false, attachmentBytes = false;
        if (!string.IsNullOrEmpty(pluginId))
            while (await xml.NextChildAsync(3, cancellationToken).ConfigureAwait(false))
                switch (xml.Name)
                {
                    case "script_version":
                        version ??= await xml.ReadTextAsync(OptionalText.MaxLength, cancellationToken).ConfigureAwait(false);
                        break;
                    case "plugin_modification_date":
                        modified ??= await xml.ReadTextAsync(OptionalText.MaxLength, cancellationToken).ConfigureAwait(false);
                        break;
                    case "plugin_output" when TenablePlugins.ReadsOutput(pluginId) && output is null && !outputTooLong:
                        output = await xml.ReadTextAsync(MaxOutput(limits), cancellationToken).ConfigureAwait(false);
                        outputTooLong = output is null;
                        break;
                    case "attachment" when pluginId == TenablePlugins.CipherInventory && !attachmentSeen:
                        attachmentSeen = true;
                        attachmentName = xml.Attribute("name");
                        // One character is enough to know that bytes are there. They are not kept.
                        attachmentBytes = await xml.ReadTextAsync(0, cancellationToken).ConfigureAwait(false) is null;
                        break;
                }

        try
        {
            if (string.IsNullOrEmpty(pluginId)) throw RowRejectedException.Missing("pluginID");
            foreach (var (name, value) in attributes)
                if (value?.Length > limits.MaxStringLength)
                    throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{name}' is too long.", name);
            if (host.Problem is not null) throw host.Problem;
            if (host.Hostname is null && host.Address is null) throw RowRejectedException.Missing("host");

            var reasons = new List<string>(host.Reasons);
            if (pluginId == TenablePlugins.CipherInventory) reasons.Add(AttachmentReason(attachmentSeen, attachmentBytes));
            return new Draft(offset, locator, null, new ScanFinding
            {
                PluginId = pluginId,
                PluginName = OptionalText.Keep("pluginName", attributes["pluginName"], reasons),
                PluginVersion = OptionalText.Keep("pluginVersion", version, reasons),
                PluginModified = PluginDate(modified, reasons),
                Severity = Severity(attributes["severity"], reasons),
                Hostname = host.Hostname,
                Address = host.Address,
                Port = Port(attributes["port"]),
                Transport = string.IsNullOrWhiteSpace(attributes["protocol"]) ? throw RowRejectedException.Missing("protocol")
                    : TenableIdentity.Transport(attributes["protocol"]) ?? throw RowRejectedException.Invalid("protocol", "is not tcp, udp or icmp"),
                Service = OptionalText.Keep("service", attributes["svc_name"], reasons),
                Output = output,
                OutputTooLong = outputTooLong,
                ObservedAt = host.Start,
                OriginalOffset = host.OriginalOffset,
                Context = host.Context(),
                ScanName = reportName,
                AttachmentName = OptionalText.Keep("attachmentName", attachmentName, reasons),
                AttachmentPresent = attachmentSeen ? attachmentBytes : null,
                Reasons = reasons,
            });
        }
        catch (RowRejectedException refused)
        {
            return new Draft(offset, locator, refused, null);
        }
    }

    /// <summary>Plugin output is legitimately longer than other fields.</summary>
    private static int MaxOutput(AdapterLimits limits) => (int)Math.Min(16L * limits.MaxStringLength, 1 << 20);

    private static string AttachmentReason(bool seen, bool bytes) => (seen, bytes) switch
    {
        (false, _) => "attachment: evidence gap. The export does not mention the inventory attachment, so its content is unknown",
        (true, false) => "attachment: evidence gap. The export names the inventory attachment but does not contain it. Upload it separately",
        _ => "attachment: the export contains attachment bytes, which this adapter does not read. Upload the attachment separately",
    };

    private static int Port(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw RowRejectedException.Missing("port");
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port <= 65535 ? port
            : throw RowRejectedException.Invalid("port", "is not a port number");
    }

    private static string? Severity(string? text, List<string> reasons)
    {
        string? name = text?.Trim() switch { "0" => "info", "1" => "low", "2" => "medium", "3" => "high", "4" => "critical", _ => null };
        if (name is null) reasons.Add("severity: missing, or not a value from 0 to 4");
        return name;
    }

    private static string? PluginDate(string? text, List<string> reasons)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateOnly.TryParseExact(text.Trim(), "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.ToString("O", CultureInfo.InvariantCulture);
        reasons.Add("pluginModified: withheld because it is not a date in the form yyyy/MM/dd");
        return null;
    }

    private sealed record Draft(long Offset, string Locator, RowRejectedException? Refused, ScanFinding? Finding)
    {
        public AdapterRow Finish(string scanId) => DocumentRun.Map(Offset, Locator, () => Refused is null ? Finding!.ToRecord(scanId, Locator) : throw Refused);
    }

    private sealed class Host
    {
        private readonly string? _name;

        public Host(int index, string? name)
        {
            (Index, _name) = (index, name);
            Resolve();
        }

        public int Index { get; }
        public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);
        public RowRejectedException? Problem { get; set; }
        public string? Hostname { get; private set; }
        public string? Address { get; private set; }
        public DateTimeOffset? Start { get; private set; }
        public DateTimeOffset? End { get; private set; }
        public string? OriginalOffset { get; private set; }
        public List<string> Reasons { get; } = [];

        public void Resolve()
        {
            Reasons.Clear();
            if (Properties.TryGetValue("host-ip", out var ip) && ip.Length > 0)
            {
                Address = TenableIdentity.Address(ip);
                if (Address is null) Problem ??= RowRejectedException.Invalid("host-ip", "is not an IP address");
            }
            else Address = TenableIdentity.Address(_name);
            var fqdn = Properties.GetValueOrDefault("host-fqdn");
            Hostname = TenableIdentity.Hostname(fqdn) ?? TenableIdentity.Hostname(_name);
            if (!string.IsNullOrEmpty(fqdn) && TenableIdentity.Hostname(fqdn) is null)
                Reasons.Add("targetHostname: host-fqdn is not a DNS name and was not used");
            (Start, OriginalOffset) = Time("HOST_START");
            (End, _) = Time("HOST_END");
        }

        public IReadOnlyList<string> Context()
        {
            if (Start is null) return [];
            var until = End is null ? "at an unstated time" : $"at {Format(End.Value)}";
            return [$"Host scan started at {Format(Start.Value)} and ended {until}."];
        }

        /// <summary>The epoch form is exact. The text form counts only with a stated zone; scanner-local text is never guessed.</summary>
        private (DateTimeOffset?, string?) Time(string name)
        {
            if (Properties.TryGetValue(name + "_TIMESTAMP", out var epoch) &&
                long.TryParse(epoch, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 253_402_300_800)
                return (DateTimeOffset.FromUnixTimeSeconds(seconds), null);
            return Properties.TryGetValue(name, out var text) && SourceTime.TryParseIso(text, out var utc, out var offset) ? (utc, offset) : (null, null);
        }

        private static string Format(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }
}
