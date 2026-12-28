using System.Text.Json;
using Cove.Data.Pipeline;
using Cove.Connectors.Abstractions;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>
/// The single read layer behind the console, API totals and exports. Every number is computed from logical flows
/// as known at the <c>asOf</c> cutoff, so a dated view is reproducible after later imports.
/// </summary>
public sealed partial class ReadQueries(CoveDbContext db, IAdapterRegistry adapters, TimeProvider clock)
{
    private sealed class FlowRow
    {
        public required Flow Flow { get; init; }
        public required FlowRevision Rev { get; init; }
    }

    /// <summary>Each logical flow joined to its newest revision known at the cutoff. A flow is counted once.</summary>
    private IQueryable<FlowRow> FlowsAsOf(QueryWindow w)
    {
        var q = from f in db.Flows
                where f.FirstIngestedAt <= w.AsOf
                from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf)
                    .OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                select new FlowRow { Flow = f, Rev = r };
        if (w.From is { } from) q = q.Where(x => x.Rev.ObservedAt >= from);
        if (w.To is { } to) q = q.Where(x => x.Rev.ObservedAt < to);
        return q;
    }

    /// <summary>
    /// The same for one service or a few clients: only the connections of the window are opened, by the index on their time. The second mention
    /// of the first import keeps the revision a look-up for each of them. Without it EF numbers the revisions of the whole site first.
    /// </summary>
    private IQueryable<FlowRow> FlowsInTime(QueryWindow w, Guid? serviceId = null)
    {
        var flows = db.Flows.Where(f => f.FirstIngestedAt <= w.AsOf);
        if (serviceId is { } id) flows = flows.Where(f => f.ServiceId == id);
        if (w.From is { } start) flows = flows.Where(f => f.ObservedAt >= start);
        var q = from f in flows
                from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf && f.FirstIngestedAt <= w.AsOf)
                    .OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                select new FlowRow { Flow = f, Rev = r };
        if (w.From is { } from) q = q.Where(x => x.Rev.ObservedAt >= from);
        if (w.To is { } to) q = q.Where(x => x.Rev.ObservedAt < to);
        return q;
    }

    private sealed record Bucket(Guid? ServiceId, Guid? SegmentId, string Classification, string Completion, string? Release, bool HasSignature, bool Inbound, int Count, DateTimeOffset? Latest);

    /// <param name="detail">Without it, a release that names the program becomes <see cref="ClientRelease.NotShown"/>.</param>
    private async Task<List<Bucket>> BucketsAsync(QueryWindow w, Guid? serviceId, CancellationToken ct, bool detail = true)
    {
        // A name lookup or plain HTTP has no key exchange, so it is not part of any adoption figure.
        var plain = Protection.Plain;
        var q = FlowsAsOf(w).Where(x => x.Flow.ServiceId != null && (x.Rev.Protocol == null || !plain.Contains(x.Rev.Protocol)
            || x.Rev.Classification == CryptoClass.Hybrid || x.Rev.Classification == CryptoClass.PostQuantum || x.Rev.Classification == CryptoClass.Classical));
        if (serviceId is { } id) q = q.Where(x => x.Flow.ServiceId == id);
        // OpenSSH's log holds only the clients that are not quantum-safe, so a share that counted it would be wrong.
        q = q.Where(x => !x.Flow.Computer.StartsWith(LoggedBy.Sshd));
        var rows = await q.GroupBy(x => new { x.Flow.ServiceId, x.Flow.SegmentId, x.Rev.Classification, x.Rev.HandshakeCompletion, x.Flow.ClientRelease, Program = detail ? null : x.Rev.ProcessName, HasSig = x.Rev.HandshakeSignature != null, Inbound = x.Rev.ObservedRole == ObservedRole.Server })
            .Select(g => new { g.Key.ServiceId, g.Key.SegmentId, g.Key.Classification, g.Key.HandshakeCompletion, g.Key.ClientRelease, g.Key.Program, g.Key.HasSig, g.Key.Inbound, Count = g.Count(), Latest = g.Max(x => x.Rev.ObservedAt) })
            .ToListAsync(ct);
        return [.. rows.Select(r => new Bucket(r.ServiceId, r.SegmentId, r.Classification, r.HandshakeCompletion, detail ? r.ClientRelease : ClientRelease.For(r.ClientRelease, r.Program, ClientRelease.NotShown), r.HasSig, r.Inbound, r.Count, r.Latest))];
    }

    private static IQueryable<FlowRow> ApplyRelease(IQueryable<FlowRow> q, string? clientRelease) => clientRelease switch
    {
        null or "" => q,
        "unknown" => q.Where(x => x.Flow.ClientRelease == null),
        _ => q.Where(x => x.Flow.ClientRelease == clientRelease),
    };

    private static KeySelectionCounts KeySelection(IEnumerable<Bucket> b)
    {
        var list = b as IReadOnlyCollection<Bucket> ?? [.. b];
        int Sum(string c) => list.Where(x => x.Classification == c).Sum(x => x.Count);
        int hybrid = Sum(CryptoClass.Hybrid), pq = Sum(CryptoClass.PostQuantum), classical = Sum(CryptoClass.Classical);
        var total = list.Sum(x => x.Count);
        // Anything that is not an evidenced hybrid, PQ or classical selection is unknown and stays in the denominator.
        return new KeySelectionCounts(hybrid, pq, classical, total - hybrid - pq - classical, total, Rate.Of(hybrid + pq, total));
    }

    private static ConfirmedCounts Confirmed(IEnumerable<Bucket> b)
    {
        var all = b as IReadOnlyCollection<Bucket> ?? [.. b];
        var confirmed = all.Where(x => x.Completion == HandshakeCompletion.EndpointConfirmed).ToList();
        var k = KeySelection(confirmed);
        var failed = all.Where(x => x.Completion == HandshakeCompletion.Failed).Sum(x => x.Count);
        return new ConfirmedCounts(k.Hybrid, k.PostQuantum, k.Classical, k.Unknown, k.Total, k.PqRate, all.Sum(x => x.Count) - k.Total - failed, failed);
    }

    private async Task<Dictionary<Guid, OwnerDto>> OwnersAsync(string kind, IReadOnlyCollection<Guid> ids, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await db.OwnerAssignments.AsNoTracking()
            .Where(o => o.SubjectKind == kind && ids.Contains(o.SubjectId) && o.Responsibility == "service" && o.KnownAt <= at && (o.EffectiveTo == null || o.EffectiveTo > at))
            .OrderByDescending(o => o.EffectiveFrom).ToListAsync(ct);
        return rows.GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.First() is var o ? new OwnerDto(o.OwnerName ?? o.OwnerReference ?? "Unnamed owner", o.OwnerReference, o.SupportGroup, o.EffectiveFrom == DateTimeOffset.MinValue ? null : o.EffectiveFrom) : null!);
    }

    public async Task<FreshnessDto> FreshnessAsync(QueryWindow w, CancellationToken ct)
    {
        var latestObs = await db.FlowRevisions.Where(r => r.IngestedAt <= w.AsOf && db.Flows.Any(f => f.Id == r.FlowId)).MaxAsync(r => (DateTimeOffset?)r.ObservedAt, ct);
        var latestIngest = await db.SourceRecordRevisions.Where(r => r.IngestedAt <= w.AsOf).MaxAsync(r => (DateTimeOffset?)r.IngestedAt, ct);
        return new FreshnessDto(latestObs, latestIngest, await SourcesAsync(ct));
    }

    public async Task<IReadOnlyList<SourceStatusDto>> SourcesAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var sources = await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null).OrderBy(s => s.Code).ToListAsync(ct);
        var runs = await db.ImportRuns.AsNoTracking().Where(r => r.Mode == "commit").GroupBy(r => r.SourceInstanceId)
            .Select(g => new
            {
                SourceId = g.Key,
                LastAttempt = g.Max(r => (DateTimeOffset?)r.CreatedAt),
                LastSuccess = g.Where(r => r.Status == ImportStatus.Succeeded || r.Status == ImportStatus.Partial).Max(r => r.FinishedAt),
            }).ToListAsync(ct);
        var result = new List<SourceStatusDto>();
        foreach (var s in sources)
        {
            var agg = runs.FirstOrDefault(r => r.SourceId == s.Id);
            var last = await db.ImportRuns.AsNoTracking().Where(r => r.SourceInstanceId == s.Id && r.Mode == "commit").OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
            // A failed or skipped feed must never look like a successful empty feed.
            var status = s.Paused ? "paused"
                : last is null ? "neverRun"
                : last.Status == ImportStatus.Failed ? "failed"
                : agg?.LastSuccess is { } ok && s.FreshnessLimitMinutes is { } limit && now - ok > TimeSpan.FromMinutes(limit) ? "stale"
                : agg?.LastSuccess is null ? "neverRun" : "fresh";
            result.Add(new SourceStatusDto(s.Code, s.Name, s.AdapterKind, adapters.Find(s.AdapterKind)?.Describe().AdapterVersion ?? "unregistered", status, s.Verification,
                agg?.LastSuccess, agg?.LastAttempt, last?.Status == ImportStatus.Failed ? last.FailureCode : null, s.FreshnessLimitMinutes,
                last is null ? null : new ImportCountsDto(last.Total, last.Accepted, last.Rejected, last.Duplicate, last.Unresolved)));
        }
        return result;
    }

    private async Task<List<ServiceSummaryDto>> SummariesAsync(List<BusinessService> services, QueryWindow w, CancellationToken ct)
    {
        var ids = services.Select(s => s.Id).ToList();
        var buckets = (await BucketsAsync(w, null, ct)).Where(b => b.ServiceId != null).ToLookup(b => b.ServiceId!.Value);
        var segments = (await db.ServiceSegments.AsNoTracking().Where(g => g.ServiceId != null && ids.Contains(g.ServiceId.Value) && g.RetiredAt == null).Select(g => new { g.Id, ServiceId = g.ServiceId!.Value }).ToListAsync(ct)).ToLookup(g => g.ServiceId, g => g.Id);
        var owners = await OwnersAsync("service", ids, w.AsOf, ct);
        var list = new List<ServiceSummaryDto>();
        foreach (var s in services)
        {
            var mine = buckets[s.Id].ToList();
            var segs = segments[s.Id].ToList();
            var unobserved = segs.Count(g => !mine.Any(b => b.SegmentId == g));
            var k = KeySelection(mine);
            list.Add(new ServiceSummaryDto(s.Id, s.Name, owners.GetValueOrDefault(s.Id), s.BusinessImpact, s.Environment, segs.Count, unobserved, k, mine.Max(b => b.Latest), []));
        }
        return list;
    }

    public async Task<Page<ServiceSummaryDto>> ListServicesAsync(QueryWindow w, string? search, string? owner, Keyset? after, string? afterName, int limit, Func<BusinessService, string> cursorOf, CancellationToken ct)
    {
        var q = db.Services.AsNoTracking().Where(s => s.RetiredAt == null && s.FirstKnownAt <= w.AsOf);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(s => Search.Has(s.Name, search));
        if (!string.IsNullOrWhiteSpace(owner))
            q = q.Where(s => db.OwnerAssignments.Any(o => o.SubjectKind == "service" && o.SubjectId == s.Id && o.EffectiveTo == null && (Search.Has(o.OwnerName, owner) || Search.Has(o.SupportGroup, owner))));
        if (after is not null && afterName is not null)
            q = q.Where(s => string.Compare(s.Name, afterName) > 0 || (s.Name == afterName && s.Id.CompareTo(after.Id) > 0));
        var rows = await q.OrderBy(s => s.Name).ThenBy(s => s.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        return new Page<ServiceSummaryDto>(await SummariesAsync(page, w, ct), rows.Count > limit ? cursorOf(page[^1]) : null);
    }

    public async Task<ReadinessDto> ReadinessAsync(QueryWindow w, CancellationToken ct)
    {
        // The site's share is worked out exactly as on the Traffic page: every encrypted connection sent to a known system or
        // service, those whose key exchange could not be read included. One that came in is the other end of one sent by
        // somebody else, so it is not in the site's figure; a service's own rows keep it as evidence.
        var buckets = (await BucketsAsync(w, null, ct)).Where(b => !b.Inbound).ToList();
        var services = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null && s.FirstKnownAt <= w.AsOf).OrderBy(s => s.Name).ToListAsync(ct);
        // Every service, so that the one with the most to do is in the answer whatever its name. Its length is also read as the count.
        var summaries = await SummariesAsync(services, w, ct);
        var unresolved = await FlowsAsOf(w).CountAsync(x => x.Flow.ServiceId == null, ct);
        // Each of these counts is a reason by itself, and each reader words it: the console, a report and COVE AI.
        // Published ordering for G1: most classical selections first, then unknown, then unobserved segments, then name.
        var needing = summaries.Where(s => s.KeySelection.Classical > 0 || s.KeySelection.Unknown > 0 || s.UnobservedSegments > 0 || s.SegmentCount == 0)
            .OrderByDescending(s => s.KeySelection.Classical).ThenByDescending(s => s.KeySelection.Unknown).ThenByDescending(s => s.UnobservedSegments).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
        return new ReadinessDto(new WindowDto(w.From, w.To, w.AsOf), await FreshnessAsync(w, ct), KeySelection(buckets), Confirmed(buckets), needing, unresolved);
    }

    public async Task<ServiceDetailDto?> ServiceAsync(Guid id, QueryWindow w, string? clientRelease, bool detail, CancellationToken ct)
    {
        var s = await db.Services.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return null;
        var system = s.SystemId is { } sid ? await db.Systems.AsNoTracking().Where(y => y.Id == sid).Select(y => new SystemRefDto(y.Id, y.Name)).FirstOrDefaultAsync(ct) : null;
        var owner = (await OwnersAsync("service", [id], w.AsOf, ct)).GetValueOrDefault(id);
        var allReleases = await BucketsAsync(w, id, ct, detail);
        var buckets = string.IsNullOrEmpty(clientRelease) ? allReleases : [.. allReleases.Where(b => string.Equals(b.Release ?? "unknown", clientRelease, StringComparison.OrdinalIgnoreCase))];
        var segments = await SegmentsAsync(id, buckets, ct);

        var gaps = new List<EvidenceGapDto>();
        foreach (var g in segments)
        {
            if (g.Status == "unobserved") gaps.Add(new EvidenceGapDto("segment_unobserved", $"No traffic seen on path step '{g.Name}' in this time window, so its encryption is not known.", g.Id));
            else
            {
                if (g.Authentication.Status == "unknown") gaps.Add(new EvidenceGapDto("authentication_unknown", $"Path step '{g.Name}': {g.Authentication.Reason}", g.Id));
                if (g.KeyEstablishment.Unknown > 0) gaps.Add(new EvidenceGapDto("key_establishment_unknown", $"Path step '{g.Name}': the key exchange of {g.KeyEstablishment.Unknown} connection{(g.KeyEstablishment.Unknown == 1 ? "" : "s")} could not be read.", g.Id));
                if (g.Confirmed.Unconfirmed > 0) gaps.Add(new EvidenceGapDto("completion_unconfirmed", $"Path step '{g.Name}': {g.Confirmed.Unconfirmed} connection{(g.Confirmed.Unconfirmed == 1 ? "" : "s")} not confirmed as completed by the computer or the server.", g.Id));
            }
        }
        if (segments.Count == 0) gaps.Add(new EvidenceGapDto("no_service_path", "No service path is recorded for this service.", null));

        var releases = allReleases.GroupBy(b => b.Release).Select(g =>
        {
            var k = KeySelection(g);
            var parts = g.Key == ClientRelease.NotShown ? null : g.Key?.Split('|', 2);
            return new ClientReleaseDto(g.Key ?? "unknown", parts?[0], parts is { Length: 2 } ? parts[1] : null, k.Total, k.Hybrid, k.PostQuantum, k.Classical, k.Unknown);
        }).OrderByDescending(r => r.Classical).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();

        return new ServiceDetailDto(s.Id, s.Name, system, owner, s.BusinessImpact, s.Environment, s.Lifecycle, new WindowDto(w.From, w.To, w.AsOf),
            await FreshnessAsync(w, ct), segments, releases, gaps, KeySelection(buckets), Confirmed(buckets),
            // Added by COVE from traffic, not described by a source. One of its assets is the handle for removing it.
            s.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix, StringComparison.Ordinal),
            s.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix, StringComparison.Ordinal) && s.SystemId is { } discoveredSystem
                ? await db.Assets.AsNoTracking().Where(a => a.SystemId == discoveredSystem && a.RetiredAt == null && a.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix)).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct)
                : null);
    }

    private async Task<List<SegmentDto>> SegmentsAsync(Guid serviceId, List<Bucket> buckets, CancellationToken ct)
    {
        var segs = await db.ServiceSegments.AsNoTracking().Where(g => g.ServiceId == serviceId && g.RetiredAt == null).OrderBy(g => g.Sequence).ThenBy(g => g.Id).ToListAsync(ct);
        var assetIds = segs.SelectMany(g => new[] { g.TargetAssetId, g.InitiatorAssetId }).Where(a => a != null).Select(a => a!.Value).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var result = new List<SegmentDto>();
        foreach (var g in segs)
        {
            var mine = buckets.Where(b => b.SegmentId == g.Id).ToList();
            var k = KeySelection(mine);
            var signed = mine.Where(b => b.HasSignature).Sum(b => b.Count);
            var target = g.TargetAssetId is { } tid && assets.TryGetValue(tid, out var ta) ? ta : null;
            var initiator = g.InitiatorAssetId is { } iid && assets.TryGetValue(iid, out var ia)
                ? new SegmentInitiatorDto("asset", ia.Name, ia.Id)
                : new SegmentInitiatorDto("clientGroup", g.InitiatorClientGroup ?? "Unspecified initiator", null);
            var auth = k.Total == 0 ? new AuthenticationDto("unknown", "No connection seen on this step in this time window.", 0)
                : signed == 0 ? new AuthenticationDto("unknown", "Whether the server proved who it is was not reported for any connection.", 0)
                : new AuthenticationDto("observed", $"The server proved who it is on {signed} of {k.Total} connections.", signed);
            result.Add(new SegmentDto(g.Id, g.Sequence, g.Name, initiator,
                new SegmentTargetDto(target?.Id ?? Guid.Empty, target?.Name ?? g.TargetAssetNativeKey, target?.AssetClass, g.TargetHostname, g.TargetPort, g.TargetTransport, g.TargetProtocol),
                k.Total == 0 ? "unobserved" : "observed", k, Confirmed(mine), auth));
        }
        return result;
    }

    public async Task<DependencyGraphDto?> DependenciesAsync(Guid serviceId, QueryWindow w, CancellationToken ct)
    {
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct)) return null;
        var segments = await SegmentsAsync(serviceId, await BucketsAsync(w, serviceId, ct), ct);
        var nodes = new Dictionary<string, GraphNodeDto>(StringComparer.Ordinal);
        var edges = new List<GraphEdgeDto>();
        foreach (var g in segments)
        {
            var from = g.Initiator.AssetId is { } a ? "asset:" + a : "group:" + g.Initiator.Label;
            var to = g.Target.AssetId == Guid.Empty ? "unknown:" + g.Id : "asset:" + g.Target.AssetId;
            nodes.TryAdd(from, new GraphNodeDto(from, g.Initiator.Kind, g.Initiator.Label, null));
            nodes.TryAdd(to, new GraphNodeDto(to, g.Target.AssetId == Guid.Empty ? "unknown" : "asset", g.Target.AssetName, g.Target.AssetClass));
            edges.Add(new GraphEdgeDto(g.Id.ToString(), from, to, g.Name, g.Target.Port, g.Target.Protocol, g.Status, g.KeyEstablishment.Total));
        }
        return new DependencyGraphDto(serviceId, [.. nodes.Values], edges);
    }

    private IQueryable<FlowRow> Filtered(QueryWindow w, ObservationFilter f)
    {
        var q = FlowsAsOf(w);
        if (f.ServiceId is { } sid) q = q.Where(x => x.Flow.ServiceId == sid);
        if (f.SegmentId is { } gid) q = q.Where(x => x.Flow.SegmentId == gid);
        if (!string.IsNullOrEmpty(f.Classification)) q = q.Where(x => x.Rev.Classification == f.Classification);
        if (!string.IsNullOrEmpty(f.Completion)) q = q.Where(x => x.Rev.HandshakeCompletion == f.Completion);
        if (!string.IsNullOrEmpty(f.Process)) { var p = f.Process.ToLowerInvariant(); q = q.Where(x => x.Rev.ProcessName == p); }
        if (!string.IsNullOrEmpty(f.SelectedGroup)) q = q.Where(x => x.Rev.SelectedGroup == f.SelectedGroup);
        if (!string.IsNullOrEmpty(f.MatchStatus)) q = q.Where(x => x.Flow.MatchStatus == f.MatchStatus);
        if (f.Direction == "inbound") q = q.Where(x => x.Rev.ObservedRole == ObservedRole.Server);
        if (f.Direction == "outbound") q = q.Where(x => x.Rev.ObservedRole != ObservedRole.Server);
        string[] unencrypted = Protection.Unencrypted, plain = Protection.Plain;
        q = f.Protection switch
        {
            Protection.QuantumSafe => q.Where(x => x.Rev.Classification == CryptoClass.Hybrid || x.Rev.Classification == CryptoClass.PostQuantum),
            Protection.NotQuantumSafe => q.Where(x => x.Rev.Classification == CryptoClass.Classical),
            Protection.NotEncrypted => q.Where(x => x.Rev.Classification != CryptoClass.Hybrid && x.Rev.Classification != CryptoClass.PostQuantum && x.Rev.Classification != CryptoClass.Classical && x.Rev.Protocol != null && unencrypted.Contains(x.Rev.Protocol)),
            Protection.None => q.Where(x => x.Rev.Classification != CryptoClass.Hybrid && x.Rev.Classification != CryptoClass.PostQuantum && x.Rev.Classification != CryptoClass.Classical && x.Rev.Protocol != null && plain.Contains(x.Rev.Protocol) && !unencrypted.Contains(x.Rev.Protocol)),
            Protection.Unreadable => q.Where(x => x.Rev.Classification != CryptoClass.Hybrid && x.Rev.Classification != CryptoClass.PostQuantum && x.Rev.Classification != CryptoClass.Classical && (x.Rev.Protocol == null || !plain.Contains(x.Rev.Protocol))),
            _ => q,
        };
        return ApplyRelease(q, f.ClientRelease);
    }

    /// <summary>Rows whose client, server name, address or program contains the text. The database's collation ignores case.</summary>
    private IQueryable<FlowRow> Containing(IQueryable<FlowRow> q, string? text) => string.IsNullOrEmpty(text) ? q : q.Where(x =>
        Search.Has(x.Flow.Computer, text) || db.Assets.Any(a => a.Id == x.Flow.ClientAssetId && Search.Has(a.Name, text)) || Search.Has(x.Rev.SourceAddress, text)
        || Search.Has(x.Rev.Sni, text) || Search.Has(x.Rev.DestinationAddress, text) || Search.Has(x.Rev.ProcessName, text));

    /// <summary>The newest rows the filters select, up to the limit, for the downloaded list.</summary>
    public async Task<(IReadOnlyList<ObservationSummaryDto> Rows, int Total)> ObservationListAsync(QueryWindow w, ObservationFilter f, string? contains, int limit, CancellationToken ct)
    {
        var q = Containing(Filtered(w, f), contains);
        var total = await q.CountAsync(ct);
        var items = new List<ObservationSummaryDto>();
        foreach (var chunk in (await q.OrderByDescending(x => x.Rev.ObservedAt).ThenByDescending(x => x.Flow.Id).Take(limit).ToListAsync(ct)).Chunk(1000))
            items.AddRange(await ToSummariesAsync([.. chunk], w, ct));
        return (items, total);
    }

    /// <summary>
    /// The window's connections folded two ways: by where they went and by the program that made them. A connection
    /// matched to a service counts under that service, so many host names of one system are one line.
    /// With <paramref name="fromService"/>, only the connections made by the machines that service's path steps lead to.
    /// </summary>
    public async Task<TrafficGroupsDto> TrafficGroupsAsync(QueryWindow w, CancellationToken ct, Guid? fromService = null)
    {
        const int Top = 50;
        var q = FlowsAsOf(w);
        if (fromService is { } service)
            q = q.Where(x => x.Flow.ClientAssetId != null && db.ServiceSegments.Any(g => g.ServiceId == service && g.RetiredAt == null && g.TargetAssetId == x.Flow.ClientAssetId));
        var rows = await q.GroupBy(x => new { x.Flow.ServiceId, Host = x.Flow.ServiceId != null ? null : x.Rev.Sni ?? x.Rev.DestinationAddress, x.Rev.ProcessName, x.Rev.Classification, x.Rev.Protocol, Inbound = x.Rev.ObservedRole == ObservedRole.Server })
            .Select(g => new { g.Key.ServiceId, g.Key.Host, g.Key.ProcessName, g.Key.Classification, g.Key.Protocol, g.Key.Inbound, N = g.Count() }).ToListAsync(ct);
        var serviceIds = rows.Where(x => x.ServiceId != null).Select(x => x.ServiceId!.Value).Distinct().ToList();
        var services = await (from s in db.Services.AsNoTracking()
                              where serviceIds.Contains(s.Id)
                              join y in db.Systems.AsNoTracking() on s.SystemId equals y.Id into jy
                              from y in jy.DefaultIfEmpty()
                              select new { s.Id, s.Name, SystemName = y == null ? null : y.Name, Outside = y != null && y.SystemClass == Pipeline.TrafficDiscovery.OutsideClass }).ToDictionaryAsync(s => s.Id, ct);

        // A connection that came in to the reporting computer went nowhere and no program of ours sent it: it is counted apart.
        var outgoing = rows.Where(r => !r.Inbound).Select(r => (r.ServiceId, r.Host, r.ProcessName, Kind: Protection.Of(r.Classification, r.Protocol), r.N)).ToList();
        bool Outside(Guid? id) => id is { } known && services.TryGetValue(known, out var s) && s.Outside;
        static List<TrafficGroupDto> Fold(IEnumerable<(string Name, Guid? ServiceId, string? SystemName, bool Outside, string Kind, int N)> of) =>
            [.. of.GroupBy(r => (r.Name, r.ServiceId, r.SystemName, r.Outside)).Select(g => new TrafficGroupDto(g.Key.Name, g.Key.ServiceId, g.Key.SystemName, g.Key.Outside, g.Sum(r => r.N),
                    g.Where(r => r.Kind == Protection.QuantumSafe).Sum(r => r.N), g.Where(r => r.Kind == Protection.NotQuantumSafe).Sum(r => r.N), g.Where(r => r.Kind == Protection.Unreadable).Sum(r => r.N), g.Where(r => r.Kind == Protection.NotEncrypted).Sum(r => r.N)))
                .OrderByDescending(g => g.Connections).ThenBy(g => g.Name, StringComparer.Ordinal)];
        var destinations = Fold(outgoing.Select(x => x.ServiceId is { } id && services.TryGetValue(id, out var s)
            ? (s.Name, x.ServiceId, s.SystemName, s.Outside, x.Kind, x.N)
            : (x.Host is null ? "No destination recorded" : Pipeline.TrafficDiscovery.Nowhere(x.Host.ToLowerInvariant()) ? "The computer itself, or its local link" : x.Host, (Guid?)null, (string?)null, false, x.Kind, x.N)));
        var programs = Fold(outgoing.Select(x => (x.ProcessName ?? "Program not known", (Guid?)null, (string?)null, false, x.Kind, x.N)));
        // Per day, only what the headline counts: outgoing connections to a known system or outside service whose key
        // exchange was read. A day with none has no entry.
        var daily = await q.Where(x => x.Flow.ServiceId != null && x.Rev.ObservedRole != ObservedRole.Server && x.Rev.ObservedAt != null && (x.Rev.Classification == CryptoClass.Hybrid || x.Rev.Classification == CryptoClass.PostQuantum || x.Rev.Classification == CryptoClass.Classical))
            .GroupBy(x => new { x.Rev.ObservedAt!.Value.Date, Safe = x.Rev.Classification != CryptoClass.Classical })
            .Select(g => new { g.Key.Date, g.Key.Safe, N = g.Count() }).ToListAsync(ct);
        var byDay = daily.GroupBy(d => d.Date).OrderBy(g => g.Key)
            .Select(g => new TrafficDayDto(DateOnly.FromDateTime(g.Key), g.Where(d => d.Safe).Sum(d => d.N), g.Where(d => !d.Safe).Sum(d => d.N))).ToList();
        return new TrafficGroupsDto(
            Counts(outgoing.Where(x => x.ServiceId != null && !Outside(x.ServiceId)).Select(x => (x.Kind, x.N))),
            Counts(outgoing.Where(x => Outside(x.ServiceId)).Select(x => (x.Kind, x.N))),
            Counts(outgoing.Where(x => x.ServiceId == null).Select(x => (x.Kind, x.N))),
            rows.Where(r => r.Inbound).Sum(r => r.N),
            [.. destinations.Take(Top)], Math.Max(0, destinations.Count - Top), [.. programs.Take(Top)], Math.Max(0, programs.Count - Top), byDay);
    }

    private static TrafficCountsDto Counts(IEnumerable<(string Kind, int N)> of)
    {
        var by = of.GroupBy(x => x.Kind).ToDictionary(g => g.Key, g => g.Sum(x => x.N));
        return new TrafficCountsDto(by.GetValueOrDefault(Protection.QuantumSafe), by.GetValueOrDefault(Protection.NotQuantumSafe), by.GetValueOrDefault(Protection.Unreadable), by.GetValueOrDefault(Protection.NotEncrypted), by.GetValueOrDefault(Protection.None));
    }

    public async Task<ObservationPageDto> ObservationsAsync(QueryWindow w, ObservationFilter f, Keyset? after, int limit, Func<DateTimeOffset?, Guid, string> cursorOf, CancellationToken ct, string? contains = null)
    {
        var q = Containing(Filtered(w, f), contains);
        var total = await q.CountAsync(ct);
        if (after is not null)
        {
            var t = new DateTimeOffset(after.Ticks, TimeSpan.Zero);
            q = q.Where(x => x.Rev.ObservedAt < t || (x.Rev.ObservedAt == t && x.Flow.Id.CompareTo(after.Id) < 0));
        }
        var rows = await q.OrderByDescending(x => x.Rev.ObservedAt).ThenByDescending(x => x.Flow.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var items = await ToSummariesAsync(page, w, ct);
        return new ObservationPageDto(items, total, rows.Count > limit ? cursorOf(page[^1].Rev.ObservedAt, page[^1].Flow.Id) : null);
    }

    private async Task<List<ObservationSummaryDto>> ToSummariesAsync(List<FlowRow> rows, QueryWindow w, CancellationToken ct)
    {
        var assetIds = rows.Where(r => r.Flow.ClientAssetId != null).Select(r => r.Flow.ClientAssetId!.Value).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var sourceIds = rows.Select(r => r.Flow.SourceInstanceId).Distinct().ToList();
        var sources = await db.SourceInstances.AsNoTracking().Where(s => sourceIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var flowIds = rows.Select(r => r.Flow.Id).ToList();
        var counts = await db.FlowRevisions.Where(r => flowIds.Contains(r.FlowId) && r.IngestedAt <= w.AsOf).GroupBy(r => r.FlowId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return [.. rows.Select(r => Summary(r, assets, sources, counts))];
    }

    private static ObservationSummaryDto Summary(FlowRow r, Dictionary<Guid, Asset> assets, Dictionary<Guid, SourceInstance> sources, Dictionary<Guid, int> counts)
    {
        var asset = r.Flow.ClientAssetId is { } a ? assets.GetValueOrDefault(a) : null;
        var src = sources.GetValueOrDefault(r.Flow.SourceInstanceId);
        return new ObservationSummaryDto
        {
            Id = r.Flow.Id,
            ObservedAt = r.Rev.ObservedAt,
            IngestedAt = r.Rev.IngestedAt,
            Client = new ObsClientDto(asset?.Id, asset?.Name, r.Flow.Computer, r.Rev.ProcessName, r.Flow.ClientRelease, asset?.ClientGroup, r.Rev.SourceAddress),
            Server = new ObsServerDto(r.Rev.Sni, r.Rev.DestinationAddress, r.Rev.DestinationPort),
            Transport = r.Rev.Transport,
            Protocol = ProtocolFamily(r.Rev.Protocol, r.Rev.ProtocolVersion),
            Version = r.Rev.ProtocolVersion,
            SelectedGroup = r.Rev.SelectedGroup,
            Classification = r.Rev.Classification,
            Protection = Protection.Of(r.Rev.Classification, r.Rev.Protocol),
            Direction = r.Rev.ObservedRole == ObservedRole.Server ? "inbound" : "outbound",
            HandshakeCompletion = r.Rev.HandshakeCompletion,
            PeerVerification = r.Rev.PeerVerification,
            CaptureQuality = r.Rev.CaptureQuality?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [],
            Source = new SourceRefDto(src?.Code ?? "unknown", src?.Name ?? "Unknown source"),
            MatchStatus = r.Flow.MatchStatus,
            ServiceId = r.Flow.ServiceId,
            SegmentId = r.Flow.SegmentId,
            RevisionCount = counts.GetValueOrDefault(r.Flow.Id, 1),
            EvidenceId = r.Rev.SourceRevisionId,
        };
    }

    public async Task<ObservationDetailDto?> ObservationAsync(Guid id, QueryWindow w, CancellationToken ct)
    {
        // A record that is counted under another connection's, or whose connection was removed, still opens as evidence.
        var row = await FlowsAsOf(new QueryWindow(null, null, w.AsOf)).IgnoreQueryFilters(CoveDbContext.Uncounted).FirstOrDefaultAsync(x => x.Flow.Id == id, ct);
        if (row is null) return null;
        var s = (await ToSummariesAsync([row], w, ct))[0];
        var revs = await (from r in db.FlowRevisions.AsNoTracking()
                          join e in db.SourceRecordRevisions.AsNoTracking() on r.SourceRevisionId equals e.Id
                          where r.FlowId == id && r.IngestedAt <= w.AsOf
                          orderby r.RevisionOrder, r.IngestedAt
                          select new { Rev = r, e.SourceRevision }).ToListAsync(ct);
        var history = new List<RevisionDto>();
        FlowRevision? prev = null;
        foreach (var x in revs)
        {
            history.Add(new RevisionDto(x.Rev.SourceRevisionId, x.SourceRevision, x.Rev.ObservedAt, x.Rev.IngestedAt, prev is null ? ["first revision"] : Changed(prev, x.Rev)));
            prev = x.Rev;
        }
        var rev = row.Rev;
        var role = rev.ObservedRole;
        var group = AlgorithmRegistry.ClassifyKeyExchange(rev.SelectedGroup, rev.SelectedGroupId, rev.CipherSuiteName);
        var groupReported = rev.SelectedGroup is not null || rev.SelectedGroupId is not null;
        var resumed = s.CaptureQuality.Contains(CaptureQualityFlag.ResumedSession);
        // Cipherazzi sets the same flag for any pre-shared key, because it cannot tell a resumed session from a key set by hand.
        var sharedKey = resumed && rev.Uncertainty?.Contains("a pre-shared key was selected", StringComparison.Ordinal) == true;
        var suite = AlgorithmRegistry.ClassifyCipherSuite(rev.CipherSuiteName);
        // Up to TLS 1.2 the cipher suite names the kind of server certificate that proved who the server is.
        var suiteSigner = suite.FirstOrDefault(p => p.Function == CryptoFunction.HandshakeAuthentication)?.Algorithm;
        var sig = rev.HandshakeSignature is null && suiteSigner is not null ? suiteSigner : AlgorithmRegistry.ClassifySignature(rev.HandshakeSignature);
        var cert = AlgorithmRegistry.ClassifySignature(rev.Authentication);
        FactDto Fact(string function, string? value, AlgorithmClass alg, string? reason) =>
            new(function, value, alg.NumericId, alg.Classification, alg.Family == "unknown" ? null : alg.Family, alg.Components, rev.EvidenceState, rev.Method, role, reason, AlgorithmRegistry.Version, alg.Standing, alg.Weakness, alg.WeaknessReason);
        var facts = new List<FactDto>
        {
            Fact(CryptoFunction.KeyEstablishment, rev.SelectedGroup ?? (groupReported ? group.Identity : group.ParameterSet), group,
                groupReported ? group.UnknownReason
                : group.Classification == CryptoClass.Classical ? "No group was reported. The cipher suite shows how the key was agreed." + (resumed ? " This session was resumed: it reuses the key from an earlier connection made this way." : "")
                : sharedKey ? "A key both sides already had was used, so there was no new key exchange to read. This is most often a resumed session."
                : resumed ? "This session was resumed: it reuses the key from an earlier connection, so there was no new key exchange to read." : group.UnknownReason),
            Fact(CryptoFunction.HandshakeAuthentication, rev.HandshakeSignature is null ? suiteSigner?.Components.FirstOrDefault() : sig.Identity ?? rev.HandshakeSignature, sig with { NumericId = rev.HandshakeSignature?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true ? rev.HandshakeSignature : null },
                rev.HandshakeSignature is not null ? sig.UnknownReason
                : suiteSigner is { UnknownReason: null } ? "Read from the cipher suite, which names the kind of key only. The exact signature was not reported."
                : suiteSigner?.UnknownReason ?? "The handshake signature was not visible (encrypted or not reported). It is not inferred from the certificate."),
            Fact(CryptoFunction.CertificateSubjectKey, rev.Authentication, cert, rev.Authentication is null ? "The kind of certificate key was not reported." : cert.UnknownReason ?? "This is the kind of key the source reported. It does not show the handshake signature."),
            Fact(CryptoFunction.DataProtection, rev.CipherSuiteName, suite[0].Algorithm,
                suite[0].Algorithm.UnknownReason ?? (suite.Count > 2 ? "This is the cipher suite. Up to TLS 1.2 it also names the key exchange and the kind of server key." : "A cipher suite records protection and hash only; it does not show the key exchange or who the server is.")),
        };
        var asset = row.Flow.ClientAssetId is { } aid ? await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid, ct) : null;
        var segment = row.Flow.SegmentId is { } gid ? await db.ServiceSegments.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gid, ct) : null;
        var service = row.Flow.ServiceId is { } vid ? await db.Services.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vid, ct) : null;
        var endpoint = row.Flow.EndpointId is { } eid ? await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eid, ct) : null;
        var lead = row.Flow.SupersededById ?? id;
        var others = await (from f in db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted).AsNoTracking()
                            where f.Id != id && (f.Id == lead || f.SupersededById == lead)
                            join x in db.SourceInstances.AsNoTracking() on f.SourceInstanceId equals x.Id
                            orderby x.Name
                            select new OtherReportDto(f.Id, x.Name)).ToListAsync(ct);
        return new ObservationDetailDto
        {
            AlsoReportedBy = others,
            Counting = row.Flow.RetiredAt is null ? "counted" : row.Flow.SupersededById is null ? "connectionRemoved" : "countedElsewhere",
            Id = s.Id,
            ObservedAt = s.ObservedAt,
            IngestedAt = s.IngestedAt,
            Client = s.Client,
            Server = s.Server,
            Transport = s.Transport,
            Protocol = s.Protocol,
            Version = s.Version,
            SelectedGroup = s.SelectedGroup,
            Classification = s.Classification,
            Protection = s.Protection,
            Direction = s.Direction,
            HandshakeCompletion = s.HandshakeCompletion,
            PeerVerification = s.PeerVerification,
            CaptureQuality = s.CaptureQuality,
            Source = s.Source,
            MatchStatus = s.MatchStatus,
            ServiceId = s.ServiceId,
            SegmentId = s.SegmentId,
            RevisionCount = s.RevisionCount,
            EvidenceId = s.EvidenceId,
            FirstSeen = rev.FirstSeen,
            LastSeen = rev.LastSeen,
            Facts = facts,
            Revisions = history,
            Matched = new MatchedDto(asset?.Name, endpoint is null ? null : $"{endpoint.Hostname}:{endpoint.Port}/{endpoint.Transport}", segment?.Name, service?.Name, ParseList(row.Flow.MatchReasons)),
            Uncertainty = ParseList(rev.Uncertainty),
        };
    }

    /// <summary>Some sources name the protocol with its version ("TLS 1.3"). The stored value stays verbatim; the summary separates family and version.</summary>
    private static string? ProtocolFamily(string? protocol, string? version) =>
        protocol is not null && version is { Length: > 0 } && protocol.EndsWith(" " + version, StringComparison.Ordinal) ? protocol[..^(version.Length + 1)] : protocol;

    private static IReadOnlyList<string> ParseList(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<string>>(json, Canonical.Json) ?? [];

    private static IReadOnlyList<string> Changed(FlowRevision a, FlowRevision b)
    {
        var changed = new List<string>();
        void C(string name, object? x, object? y) { if (!Equals(x, y)) changed.Add(name); }
        C("observedAt", a.ObservedAt, b.ObservedAt); C("lastSeen", a.LastSeen, b.LastSeen); C("selectedGroup", a.SelectedGroup, b.SelectedGroup);
        C("classification", a.Classification, b.Classification); C("handshakeCompletion", a.HandshakeCompletion, b.HandshakeCompletion);
        C("peerVerification", a.PeerVerification, b.PeerVerification); C("handshakeSignature", a.HandshakeSignature, b.HandshakeSignature);
        C("authentication", a.Authentication, b.Authentication); C("cipherSuite", a.CipherSuiteName, b.CipherSuiteName); C("certificateSha256", a.CertificateSha256, b.CertificateSha256);
        C("captureQuality", a.CaptureQuality, b.CaptureQuality); C("protocolVersion", a.ProtocolVersion, b.ProtocolVersion); C("serverName", a.Sni, b.Sni);
        return changed.Count == 0 ? ["no tracked field changed"] : changed;
    }

    public async Task<EvidenceDto?> EvidenceAsync(Guid id, CancellationToken ct)
    {
        var e = await db.SourceRecordRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (e is null) return null;
        var src = await db.SourceInstances.AsNoTracking().FirstAsync(s => s.Id == e.SourceInstanceId, ct);
        var run = await db.ImportRuns.AsNoTracking().FirstAsync(r => r.Id == e.ImportRunId, ct);
        using var doc = JsonDocument.Parse(e.ExtractJson);
        return new EvidenceDto(e.Id, e.RecordKind, e.NativeKey, e.SourceRevision, e.RevisionMethod,
            new EvidenceSourceDto(src.Code, src.Name, run.AdapterKind, run.AdapterVersion, run.SchemaVersion), new EvidenceImportDto(run.PublicId, run.CreatedAt),
            e.ObservedAt, e.IngestedAt, e.ContentDigest, e.RowLocator, e.Retained, doc.RootElement.Clone());
    }

    public static ImportRunDto ToDto(ImportRun r, SourceInstance s)
    {
        var failed = r.Status == ImportStatus.Failed;
        return new ImportRunDto(r.PublicId, r.Status, r.Mode, new SourceRefDto(s.Code, s.Name), r.AdapterKind, r.AdapterVersion, r.SchemaVersion, r.ContentDigest,
            new ImportCountsDto(r.Total, r.Accepted, r.Rejected, r.Duplicate, r.Unresolved), r.LastSafeOffset, 0,
            new RetryDto(failed || r.Status == ImportStatus.Partial,
                failed ? ["Correct the document and upload it again. Rows that were accepted before are not added twice."] : r.Status == ImportStatus.Partial ? ["Correct the rejected rows and upload them again. Rows that were accepted before count as duplicates."] : []),
            failed ? new FailureDto(r.FailureCode ?? "failed", r.FailureMessage ?? "The import failed.") : null, r.CreatedAt, r.StartedAt, r.FinishedAt, "/api/v1/imports/" + r.PublicId);
    }

    public async Task<ImportRun?> FindImportAsync(string publicId, CancellationToken ct)
    {
        if (!publicId.StartsWith("imp-", StringComparison.Ordinal) || !long.TryParse(publicId.AsSpan(4), out var n)) return null;
        return await db.ImportRuns.FirstOrDefaultAsync(r => r.Number == n, ct);
    }

    public async Task<Page<ImportRunDto>> ImportsAsync(long? beforeNumber, int limit, CancellationToken ct)
    {
        var q = db.ImportRuns.AsNoTracking();
        if (beforeNumber is { } b) q = q.Where(r => r.Number < b);
        var rows = await q.OrderByDescending(r => r.Number).Take(limit + 1).ToListAsync(ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var page = rows.Take(limit).ToList();
        return new Page<ImportRunDto>([.. page.Select(r => ToDto(r, sources[r.SourceInstanceId]))], rows.Count > limit ? page[^1].Number.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The first records a check found, by name. The caller decides who may see them.</summary>
    public async Task<List<ImportSampleDto>> ImportSampleAsync(Guid runId, CancellationToken ct) =>
        await db.ImportRowOutcomes.AsNoTracking().Where(o => o.ImportRunId == runId && o.Code == RecordNames.Code).OrderBy(o => o.Offset).ThenBy(o => o.Id)
            .Select(o => new ImportSampleDto(o.RecordKind ?? "", o.Message ?? "")).ToListAsync(ct);

    public async Task<Page<RowDiagnosticDto>> ImportErrorsAsync(Guid runId, long? afterOffset, int limit, CancellationToken ct)
    {
        var q = db.ImportRowOutcomes.AsNoTracking().Where(o => o.ImportRunId == runId && o.Code != RecordNames.Code);
        if (afterOffset is { } a) q = q.Where(o => o.Offset > a);
        var rows = await q.OrderBy(o => o.Offset).ThenBy(o => o.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        return new Page<RowDiagnosticDto>([.. page.Select(o => new RowDiagnosticDto(o.RowLocator, o.Outcome, o.Code ?? "", o.Message ?? "", o.Field))],
            rows.Count > limit ? page[^1].Offset.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }
}
