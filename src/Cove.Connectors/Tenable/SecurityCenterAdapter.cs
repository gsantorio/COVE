using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Reads existing scan results from Tenable Security Center through <c>POST /rest/analysis</c>. It never launches a scan.
/// Field names follow Tenable's public API documentation and are NOT verified against a live instance.
/// See docs/connectors/tenable.md.
/// </summary>
public sealed partial class SecurityCenterAdapter : IPullAdapter, IDisposable
{
    public const string Kind = "tenable.security-center";
    private const int MaxPageSize = 1000;
    private const int MaxRestarts = 3;
    private const long DaySeconds = 86_400;
    /// <summary>A scan result can be created well before or after the times it covers.</summary>
    private const long ScanSearchMargin = 7 * DaySeconds;
    private static readonly string[] SourceTypes = ["cumulative", "patched"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["tenable.sc.analysis.vuln.vulndetails (public documentation, not verified live)"],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.ScanResult, RecordKinds.CipherInventory],
        EvidenceStates = [EvidenceState.Offered, EvidenceState.Tested],
        IdStrategy = "scanId/host/port/protocol/pluginId, the same key as a Nessus export of the scan. Revision is a content digest.",
        DeletionSemantics = "none",
        MinimumPrivileges = "A dedicated account with read access to the listed repositories and their scan results only. No scan, credential, policy or administration rights.",
        HealthCheck = "Analysis query against every listed repository, scan result list, and one attachment request when a reference exists.",
        FieldAllowlist =
        [
            "results[].pluginID", "results[].pluginName", "results[].pluginModDate", "results[].pluginText (277650 and 277653 only)",
            "results[].severity.name", "results[].ip", "results[].dnsName", "results[].hostUUID", "results[].port", "results[].protocol",
            "results[].lastSeen", "results[].attachment (277652 only)", "results[].repository.id", "results[].repository.name",
            "scanResult.id", "scanResult.name", "scanResult.repository.id", "scanResult.startTime", "scanResult.finishTime",
        ],
    };

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;

    /// <summary>No redirects (they could carry the API key elsewhere), no cookies.</summary>
    private static void Shape(SocketsHttpHandler handler) => (handler.AllowAutoRedirect, handler.UseCookies, handler.PooledConnectionLifetime) = (false, false, TimeSpan.FromMinutes(10));

    /// <summary>As COVE runs: certificates are checked against the authorities COVE trusts.</summary>
    public SecurityCenterAdapter(IOutgoingHttp http) : this(http.Handler(Shape))
    {
    }

    /// <summary>Without a host, for its description: the machine's own authorities only.</summary>
    public SecurityCenterAdapter() : this(Direct())
    {
    }

    private static SocketsHttpHandler Direct()
    {
        var handler = new SocketsHttpHandler();
        Shape(handler);
        return handler;
    }

    /// <summary>For tests and hosts with their own transport. The handler must validate certificates and must not follow redirects.</summary>
    public SecurityCenterAdapter(HttpMessageHandler handler, TimeProvider? clock = null)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        _clock = clock ?? TimeProvider.System;
    }

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => SecurityCenterConfig.Validate(config);

    public async Task<ConnectionTestResult> TestConnectionAsync(SourceConnection connection, CancellationToken cancellationToken = default)
    {
        try
        {
            var config = SecurityCenterConfig.Parse(connection.Config);
            var client = await SecurityCenterClient.CreateAsync(_http, config, connection, cancellationToken).ConfigureAwait(false);
            var attachments = "noInventoryResults";
            foreach (var repository in config.RepositoryIds)
            {
                using var page = await client.AnalysisAsync("cumulative", repository, TenablePlugins.CipherInventory, null, 0, 1, cancellationToken).ConfigureAwait(false);
                if (attachments is "available" || Results(page) is not [var row, ..]) continue;
                var (reference, _) = Attachment(row);
                if (reference is null)
                {
                    attachments = "noAttachmentReference";
                    continue;
                }
                var scans = await ScansAsync(client, [row], cancellationToken).ConfigureAwait(false);
                var (status, _) = await DownloadAsync(client, scans.Match(repository, Epoch(row, "lastSeen")).Scan?.Id, repository, reference,
                    _ => Task.FromResult(true), cancellationToken).ConfigureAwait(false);
                attachments = status == HttpStatusCode.OK ? "available" : "unavailable";
            }
            var now = _clock.GetUtcNow().ToUnixTimeSeconds();
            var scanAccess = "available";
            try
            {
                using var scans = await client.ScanResultsAsync(now - 30 * DaySeconds, now, cancellationToken).ConfigureAwait(false);
            }
            catch (AdapterDocumentException refused) when (refused.Code == SecurityCenterErrors.Unauthorized)
            {
                scanAccess = "refused";
            }
            var message = "Security Center accepted the account and every listed repository answered." +
                (scanAccess == "refused" ? " Scan results are not readable, so original scan identities cannot be kept." : "") +
                (attachments switch
                {
                    "available" => " An inventory attachment could be downloaded.",
                    "unavailable" => " An inventory attachment is referenced but could not be downloaded. Check the attachment collection setting and permissions, or upload attachments.",
                    "noAttachmentReference" => " Inventory results carry no attachment reference. Check the attachment collection setting, or upload attachments.",
                    _ => " There is no plugin 277652 result yet, so attachment collection could not be checked.",
                });
            return new ConnectionTestResult(true, "ok", message, new Dictionary<string, string>
            {
                ["repositories"] = config.RepositoryIds.Count.ToString(CultureInfo.InvariantCulture),
                ["scanResults"] = scanAccess,
                ["attachmentCollection"] = attachments,
                ["pluginAllowlist"] = TenablePlugins.AllowlistVersion,
            });
        }
        catch (AdapterDocumentException refused)
        {
            return new ConnectionTestResult(false, refused.Code, refused.Message);
        }
    }

    /// <summary>
    /// The first call of a run returns no rows. It only fixes the time window in the checkpoint, so that every page
    /// with rows can be replayed. Page boundaries use record offsets; the window is read again when they move.
    /// </summary>
    public async Task<SourcePage> ReadPageAsync(SourceConnection connection, Checkpoint? checkpoint, int pageSize, bool fullReconciliation,
        CancellationToken cancellationToken = default)
    {
        var config = SecurityCenterConfig.Parse(connection.Config);
        var queries = config.RepositoryIds.Count * SourceTypes.Length;
        var position = SecurityCenterCheckpoint.Read(checkpoint, config.Scope, queries);
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        if (position?.To is null || (fullReconciliation && !position.Full))
        {
            var opened = new SecurityCenterCheckpoint
            {
                Scope = config.Scope,
                Watermark = position?.Watermark,
                Full = fullReconciliation,
                From = fullReconciliation || position?.Watermark is null ? null : position.Watermark - config.OverlapHours * 3600L,
                To = now,
            };
            return new SourcePage([], opened.ToCheckpoint(), More: true, WindowComplete: false);
        }

        var client = await SecurityCenterClient.CreateAsync(_http, config, connection, cancellationToken).ConfigureAwait(false);
        var repository = config.RepositoryIds[position.Query / SourceTypes.Length];
        var sourceType = SourceTypes[position.Query % SourceTypes.Length];
        // The API filters by whole days before today. One day more than needed covers partial days.
        int? days = position.From is { } from ? (int)Math.Clamp((now - from + DaySeconds - 1) / DaySeconds + 1, 1, 100_000) : null;
        var end = position.Offset + Math.Clamp(pageSize, 1, MaxPageSize);
        using var page = await client.AnalysisAsync(sourceType, repository, string.Join(',', TenablePlugins.All), days, position.Offset, end, cancellationToken).ConfigureAwait(false);

        var results = Results(page);
        long total;
        try
        {
            total = new FieldReader(page.RootElement.GetProperty("response"), AdapterLimits.Default).RequiredInteger("totalRecords", allowText: true);
        }
        catch (RowRejectedException)
        {
            throw SecurityCenterClient.Unexpected();
        }
        if (results.Count == 0 && position.Offset < total)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "Security Center returned fewer records than it announced.");
        if (results.Count > end - position.Offset) throw SecurityCenterClient.Unexpected();

        var rows = await MapAsync(client, results, position, repository, sourceType, cancellationToken).ConfigureAwait(false);
        return Next(position, rows, total, position.Offset + results.Count, queries);
    }

    private static SourcePage Next(SecurityCenterCheckpoint position, IReadOnlyList<AdapterRow> rows, long total, long nextOffset, int queries)
    {
        if (position.Total is { } before && before != total)
        {
            // Records were added or removed while paging, so some may have moved past the cursor. Read this pass again.
            if (position.Restarts < MaxRestarts)
                return new SourcePage(rows, (position with { Offset = 0, Total = null, Restarts = position.Restarts + 1 }).ToCheckpoint(), true, false);
            position = position with { Unstable = true };
        }
        if (nextOffset < total) return new SourcePage(rows, (position with { Offset = nextOffset, Total = total }).ToCheckpoint(), true, false);
        if (position.Query + 1 < queries)
            return new SourcePage(rows, (position with { Query = position.Query + 1, Offset = 0, Total = null, Restarts = 0 }).ToCheckpoint(), true, false);
        var done = new SecurityCenterCheckpoint { Scope = position.Scope, Watermark = position.Unstable ? position.Watermark : position.To };
        return new SourcePage(rows, done.ToCheckpoint(), false, !position.Unstable);
    }

    private static async Task<List<AdapterRow>> MapAsync(SecurityCenterClient client, IReadOnlyList<JsonElement> results,
        SecurityCenterCheckpoint position, long repository, string sourceType, CancellationToken cancellationToken)
    {
        var scans = await ScansAsync(client, results, cancellationToken).ConfigureAwait(false);
        var rows = new List<AdapterRow>();
        for (var i = 0; i < results.Count; i++)
        {
            var row = results[i];
            var lastSeen = Epoch(row, "lastSeen");
            // The day filter is wider than the window. Mitigated records are kept: they are selected by mitigation time.
            if (sourceType == "cumulative" && lastSeen is { } seen && (seen > position.To || seen < position.From)) continue;
            var locator = string.Create(CultureInfo.InvariantCulture, $"analysis/{sourceType}/repository/{repository}/{position.Offset + i}");
            ScanFinding finding;
            string scanId;
            List<AdapterRow> extra = [];
            try
            {
                var read = new FieldReader(row, AdapterLimits.Default);
                if (Number(read, "pluginID") is not { } plugin) throw RowRejectedException.Missing("pluginID");
                var pluginId = plugin.ToString(CultureInfo.InvariantCulture);
                if (TenablePlugins.KindOf(pluginId) is null) continue;
                (finding, scanId, var scan) = Finding(read, row, pluginId, repository, sourceType, lastSeen, scans);
                if (pluginId == TenablePlugins.CipherInventory)
                    finding = await WithAttachmentAsync(client, finding, row, scanId, scan?.Id, repository, locator, extra, cancellationToken).ConfigureAwait(false);
            }
            catch (RowRejectedException refused)
            {
                rows.Add(AdapterRow.Reject(rows.Count, locator, refused.Code, refused.Message, refused.Field));
                continue;
            }
            rows.Add(DocumentRun.Map(rows.Count, locator, () => finding.ToRecord(scanId, locator)));
            foreach (var item in extra) rows.Add(item with { Offset = rows.Count });
        }
        return rows;
    }

    private static (ScanFinding, string ScanId, ScanResultInfo? Scan) Finding(FieldReader read, JsonElement row, string pluginId, long repository,
        string sourceType, long? lastSeen, ScanIndex scans)
    {
        var reasons = read.Uncertainty;
        var stated = read.Object("repository");
        if (stated is not null && Number(stated, "id") is { } statedId && statedId != repository)
            throw RowRejectedException.Invalid("repository.id", "is not the repository that was asked for");
        var address = TenableIdentity.Address(read.Text("ip"));
        if (address is null && read.Text("ip") is not null) throw RowRejectedException.Invalid("ip", "is not an IP address");
        var hostname = TenableIdentity.Hostname(read.Text("dnsName"));
        if (hostname is null && read.Text("dnsName") is not null) reasons.Add("targetHostname: dnsName is not a DNS name and was not used");
        if (hostname is null && address is null) throw RowRejectedException.Missing("ip");
        if (lastSeen is not { } seen) throw RowRejectedException.Missing("lastSeen");
        var observedAt = DateTimeOffset.FromUnixTimeSeconds(seen);

        var (scan, problem) = scans.Match(repository, seen);
        var scanId = scan is null ? null : TenableIdentity.ScanId(scan.Name, scan.Start);
        if (scanId is null)
        {
            scanId = string.Create(CultureInfo.InvariantCulture, $"security-center:repository-{repository}@{observedAt:yyyy-MM-dd'T'HH:mm:ss'Z'}");
            reasons.Add($"scanId: {problem ?? "the scan result has no usable name"}, so the original scan identity is unknown. The value names the repository and time seen");
        }
        else reasons.Add("scanId: Security Center does not state the scan of a cumulative result. It was derived from the only scan result of this repository whose run covers the time seen");

        List<string> context = [$"Last seen by Security Center at {observedAt:yyyy-MM-dd'T'HH:mm:ss'Z'}."];
        if (scan is not null) context.Add(string.Create(CultureInfo.InvariantCulture, $"Security Center scan result {scan.Id}."));
        if (read.Text("hostUUID") is { } uuid && Guid.TryParse(uuid, out var host)) context.Add($"Security Center host {host:D}.");
        var modified = Number(read, "pluginModDate", -1);

        return (new ScanFinding
        {
            PluginId = pluginId,
            PluginName = OptionalText.Keep("pluginName", read.Text("pluginName"), reasons),
            PluginModified = modified is > 0 and < 253_402_300_800
                ? DateTimeOffset.FromUnixTimeSeconds(modified.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            Severity = Severity(read, reasons),
            Hostname = hostname,
            Address = address,
            Port = (int)(Number(read, "port", 0, 65535) ?? throw RowRejectedException.Missing("port")),
            Transport = TenableIdentity.Transport(read.RequiredText("protocol")) ?? throw RowRejectedException.Invalid("protocol", "is not tcp, udp or icmp"),
            Output = TenablePlugins.ReadsOutput(pluginId) ? Output(row, out var tooLong) : NoOutput(out tooLong),
            OutputTooLong = tooLong,
            ObservedAt = observedAt,
            Context = context,
            ScanName = OptionalText.Keep("scanName", scan?.Name, reasons),
            Repository = OptionalText.Keep("repository", stated?.Text("name"), reasons) ?? repository.ToString(CultureInfo.InvariantCulture),
            State = sourceType == "patched" ? "mitigated" : "current",
            RevisionOrder = Order(seen, sourceType == "patched", false),
            Reasons = reasons,
        }, scanId, scan);
    }

    /// <summary>
    /// Orders revisions of one result by the source's own time seen. For the same time, mitigation follows the
    /// sighting it closes, and a received attachment follows its absence.
    /// </summary>
    private static long Order(long lastSeen, bool mitigated, bool attachment) =>
        lastSeen * 1_000_000 + (mitigated ? 2 : 0) + (attachment ? 1 : 0);

    /// <summary>Tries to fetch the inventory attachment. Whatever goes wrong becomes a stated gap, never a failed page.</summary>
    private static async Task<ScanFinding> WithAttachmentAsync(SecurityCenterClient client, ScanFinding finding, JsonElement row, string scanId,
        string? scanResultId, long repository, string locator, List<AdapterRow> extra, CancellationToken cancellationToken)
    {
        var (reference, name) = Attachment(row);
        var reasons = new List<string>(finding.Reasons);
        bool? present = null;
        if (reference is null)
            reasons.Add("attachment: evidence gap. Security Center returned no usable attachment reference. Check attachment collection, or upload the attachment");
        else
        {
            var association = new AttachmentAssociation
            {
                ScanId = scanId,
                Hostname = finding.Hostname,
                Address = finding.Address,
                Port = finding.Port,
                Transport = finding.Transport,
                PluginVersion = finding.PluginVersion,
                ObservedAt = finding.ObservedAt,
                RevisionOrder = finding.RevisionOrder,
            };
            try
            {
                var (status, record) = await DownloadAsync(client, scanResultId, repository, reference, async stream =>
                {
                    using var source = new BoundedByteSource(stream, SecurityCenterClient.AttachmentLimits);
                    return await CipherInventoryReader.ReadAsync(source, association, SecurityCenterClient.AttachmentLimits,
                        locator + "/attachment", cancellationToken).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
                if (record is not null)
                {
                    present = true;
                    extra.Add(AdapterRow.Accept(0, record));
                }
                else
                {
                    present = status == HttpStatusCode.NotFound ? false : null;
                    reasons.Add(string.Create(CultureInfo.InvariantCulture,
                        $"attachment: evidence gap. Security Center answered the attachment request with HTTP status {(int)status}"));
                }
            }
            catch (AdapterDocumentException refused) when (refused.Code is SecurityCenterErrors.Unavailable or SecurityCenterErrors.UntrustedCertificate or ErrorCodes.InterruptedTransfer)
            {
                reasons.Add("attachment: evidence gap. The attachment could not be downloaded completely");
            }
            catch (Exception refused) when (refused is AdapterDocumentException or RowRejectedException)
            {
                present = true;
                reasons.Add("attachment: evidence gap. The attachment was received but could not be read safely");
            }
            catch (Exception failure) when (failure is HttpRequestException or IOException || (failure is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                reasons.Add("attachment: evidence gap. The attachment could not be downloaded completely");
            }
        }
        return finding with
        {
            AttachmentId = reference,
            AttachmentName = OptionalText.Keep("attachmentName", name, reasons),
            AttachmentPresent = present,
            RevisionOrder = finding.RevisionOrder + (present == true ? 1 : 0),
            Reasons = reasons,
        };
    }

    /// <summary>Uses the scan result route when the scan is known, then the documented repository route.</summary>
    private static async Task<(HttpStatusCode Status, T? Content)> DownloadAsync<T>(SecurityCenterClient client, string? scanResultId, long repository,
        string attachmentId, Func<Stream, Task<T>> read, CancellationToken cancellationToken)
    {
        if (scanResultId is not null)
        {
            var first = await client.AttachmentAsync($"rest/scanResult/{scanResultId}/attachment/{attachmentId}", read, cancellationToken).ConfigureAwait(false);
            if (first.Status == HttpStatusCode.OK) return first;
        }
        return await client.AttachmentAsync(string.Create(CultureInfo.InvariantCulture, $"rest/repository/{repository}/attachment/{attachmentId}"),
            read, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The public documentation shows an empty <c>attachment</c> string and no populated example. COVE accepts a bare
    /// numeric ID, or an object (or list of objects) with <c>id</c> and optional <c>name</c>. Anything else is a gap.
    /// </summary>
    private static (string? Id, string? Name) Attachment(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("attachment", out var value)) return (null, null);
        if (value.ValueKind == JsonValueKind.Array) value = value.GetArrayLength() == 1 ? value[0] : default;
        try
        {
            if (value.ValueKind == JsonValueKind.Object)
                return (value.TryGetProperty("id", out var id) ? Id(id) : null,
                    value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null);
            return (Id(value), null);
        }
        catch (InvalidOperationException)
        {
            return (null, null);
        }

        static string? Id(JsonElement value) => (value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        }) is { } text && NumericId().IsMatch(text) ? text : null;
    }

    private static string? NoOutput(out bool tooLong)
    {
        tooLong = false;
        return null;
    }

    /// <summary>pluginText without its <c>plugin_output</c> wrapper. Its text goes to a layout parser and is not stored.</summary>
    private static string? Output(JsonElement row, out bool tooLong)
    {
        tooLong = false;
        string? text;
        try
        {
            text = row.TryGetProperty("pluginText", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        if (text is null) return null;
        if (text.Length > 16 * AdapterLimits.Default.MaxStringLength)
        {
            tooLong = true;
            return null;
        }
        text = text.Trim();
        const string open = "<plugin_output>", close = "</plugin_output>";
        return text.Length >= open.Length + close.Length && text.StartsWith(open, StringComparison.Ordinal) && text.EndsWith(close, StringComparison.Ordinal)
            ? text[open.Length..^close.Length] : text;
    }

    private static string? Severity(FieldReader read, List<string> reasons)
    {
        var name = read.Object("severity")?.Text("name")?.ToLowerInvariant();
        if (name is "info" or "low" or "medium" or "high" or "critical") return name;
        reasons.Add("severity: missing, or not a known severity name");
        return null;
    }

    private static long? Number(FieldReader read, string name, long min = 0, long max = long.MaxValue) => read.Integer(name, min, max, allowText: true);

    /// <summary>A positive epoch value, or null. Used before a row is mapped, so it never throws.</summary>
    private static long? Epoch(JsonElement row, string name)
    {
        try
        {
            return new FieldReader(row, AdapterLimits.Default).Integer(name, -1, 253_402_300_799, allowText: true) is { } value and > 0 ? value : null;
        }
        catch (RowRejectedException)
        {
            return null;
        }
    }

    private static IReadOnlyList<JsonElement> Results(JsonDocument page) =>
        page.RootElement.GetProperty("response").TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
            ? [.. results.EnumerateArray()] : throw SecurityCenterClient.Unexpected();

    /// <summary>Loads the scan results that could have produced these rows. Refused access leaves scan identities unknown.</summary>
    private static async Task<ScanIndex> ScansAsync(SecurityCenterClient client, IReadOnlyList<JsonElement> rows, CancellationToken cancellationToken)
    {
        var times = rows.Select(r => Epoch(r, "lastSeen")).OfType<long>().ToList();
        if (times.Count == 0) return new ScanIndex([], null);
        try
        {
            using var document = await client.ScanResultsAsync(Math.Max(0, times.Min() - ScanSearchMargin), times.Max() + ScanSearchMargin, cancellationToken).ConfigureAwait(false);
            var response = document.RootElement.GetProperty("response");
            var scans = new Dictionary<string, ScanResultInfo>(StringComparer.Ordinal);
            // The same scan is listed as usable and as manageable.
            foreach (var list in (string[])["usable", "manageable"])
                if (response.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var item in items.EnumerateArray())
                        if (Scan(item) is { } scan) scans[scan.Id] = scan;
            return new ScanIndex([.. scans.Values], null);
        }
        catch (AdapterDocumentException refused) when (refused.Code == SecurityCenterErrors.Unauthorized)
        {
            return new ScanIndex([], "the account may not read scan results");
        }
    }

    private static ScanResultInfo? Scan(JsonElement item)
    {
        try
        {
            var read = new FieldReader(item, AdapterLimits.Default);
            return Number(read, "id", 1) is { } id && read.Object("repository") is { } repository && Number(repository, "id") is { } repositoryId &&
                Epoch(item, "startTime") is { } start && Epoch(item, "finishTime") is { } finish
                ? new ScanResultInfo(id.ToString(CultureInfo.InvariantCulture), read.Text("name"), repositoryId, DateTimeOffset.FromUnixTimeSeconds(start), DateTimeOffset.FromUnixTimeSeconds(finish))
                : null;
        }
        catch (RowRejectedException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"\A[0-9]{1,18}\z")]
    private static partial Regex NumericId();

    private sealed record ScanResultInfo(string Id, string? Name, long RepositoryId, DateTimeOffset Start, DateTimeOffset Finish);

    private sealed class ScanIndex(IReadOnlyList<ScanResultInfo> scans, string? problem)
    {
        /// <summary>The one scan of the repository that was running at that time. Two candidates are no answer.</summary>
        public (ScanResultInfo? Scan, string? Problem) Match(long repository, long? seen)
        {
            if (problem is not null) return (null, problem);
            if (seen is not { } epoch) return (null, "the result has no time seen");
            var time = DateTimeOffset.FromUnixTimeSeconds(epoch);
            var found = scans.Where(s => s.RepositoryId == repository && s.Start <= time && time <= s.Finish).Take(2).ToList();
            return found.Count switch
            {
                1 => (found[0], null),
                0 => (null, "no scan result of this repository covers the time seen"),
                _ => (null, "more than one scan result of this repository covers the time seen"),
            };
        }
    }
}
