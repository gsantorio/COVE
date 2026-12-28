using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record ChangeItemDto(Guid? Id, string Name, string? Detail, DateTimeOffset? At);
/// <param name="Kind">systems, serverAddresses, worseServers, outsideDestinations, programs, certificates, quietConnections or quietDivers.</param>
/// <param name="Total">All that changed; the list holds the newest twenty.</param>
public sealed record ChangeGroupDto(string Kind, int Total, IReadOnlyList<ChangeItemDto> Items);
/// <param name="NotShown">Kinds the reader's role may not see. They were not looked up, which is not the same as nothing changed.</param>
public sealed record ChangesDto(DateTimeOffset Since, DateTimeOffset Until, IReadOnlyList<ChangeGroupDto> Groups, IReadOnlyList<string> NotShown);

/// <summary>What is different in the site since a moment: first seen, got worse, or went quiet.</summary>
public sealed class ChangeQueries(CoveDbContext db, ScopeQueries scope)
{
    public const int Limit = 20;

    public async Task<ChangesDto> ChangesAsync(DateTimeOffset since, DateTimeOffset until, DateTimeOffset asOf, bool detail, bool connectors, CancellationToken ct)
    {
        var groups = new List<ChangeGroupDto> { await SystemsAsync(since, until, ct), await AddressesAsync(since, until, detail, ct), await WorseAsync(since, until, asOf, detail, ct) };
        var notShown = new List<string>();
        if (detail) groups.AddRange([await DestinationsAsync(since, until, asOf, ct), await ProgramsAsync(since, until, asOf, ct), await CertificatesAsync(since, until, ct)]);
        else notShown.AddRange(["outsideDestinations", "programs", "certificates"]);
        if (connectors) groups.AddRange([await QuietConnectionsAsync(since, until, ct), await QuietDiversAsync(since, until, ct)]);
        else notShown.AddRange(["quietConnections", "quietDivers"]);
        return new ChangesDto(since, until, groups, notShown);
    }

    private static async Task<ChangeGroupDto> CutAsync(string kind, IQueryable<ChangeItemDto> newestFirst, CancellationToken ct)
    {
        var total = await newestFirst.CountAsync(ct);
        return new ChangeGroupDto(kind, total, total == 0 ? [] : await newestFirst.Take(Limit).ToListAsync(ct));
    }

    private static ChangeGroupDto Cut(string kind, IReadOnlyCollection<ChangeItemDto> items) =>
        new(kind, items.Count, [.. items.OrderByDescending(i => i.At).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(Limit)]);

    private Task<ChangeGroupDto> SystemsAsync(DateTimeOffset since, DateTimeOffset until, CancellationToken ct) => CutAsync("systems",
        from y in db.Systems.AsNoTracking()
        where y.RetiredAt == null && y.FirstKnownAt > since && y.FirstKnownAt <= until && y.SystemClass != Pipeline.TrafficDiscovery.OutsideClass
        orderby y.FirstKnownAt descending, y.Name
        select new ChangeItemDto(y.Id, y.Name, y.SystemClass, y.FirstKnownAt), ct);

    /// <summary>Without <paramref name="detail"/> no machine is named: all are counted, and the list holds the addresses clients connect to, which the Systems page shows too.</summary>
    private async Task<ChangeGroupDto> AddressesAsync(DateTimeOffset since, DateTimeOffset until, bool detail, CancellationToken ct)
    {
        var all = await CutAsync("serverAddresses", Addresses(since, until, false), ct);
        return detail ? all : all with { Items = await Addresses(since, until, true).Take(Limit).ToListAsync(ct) };
    }

    private IQueryable<ChangeItemDto> Addresses(DateTimeOffset since, DateTimeOffset until, bool facing) =>
        from e in db.Endpoints.AsNoTracking()
        where e.RetiredAt == null && e.FirstKnownAt > since && e.FirstKnownAt <= until
        join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
        join y in db.Systems.AsNoTracking() on a.SystemId equals y.Id into jy
        from y in jy.DefaultIfEmpty()
        where y == null || y.SystemClass != Pipeline.TrafficDiscovery.OutsideClass
        where !facing || (e.Hostname != null && db.ServiceSegments.Any(g => g.TargetEndpointId == e.Id && g.RetiredAt == null && g.InitiatorClientGroup != null))
        orderby e.FirstKnownAt descending, e.Hostname, e.Port
        select new ChangeItemDto(e.Id, (e.Hostname ?? a.Name) + ":" + e.Port, y == null ? (facing ? null : a.Name) : y.Name, e.FirstKnownAt);

    /// <summary>The newest test then and now, by the same rule as the Systems page. An address nobody tested, or whose test aged out, did not get worse.</summary>
    private async Task<ChangeGroupDto> WorseAsync(DateTimeOffset since, DateTimeOffset until, DateTimeOffset asOf, bool detail, CancellationToken ct) =>
        Cut("worseServers", await WorseAsync(new QueryWindow(null, since, asOf), new QueryWindow(null, until, asOf), detail, ct));

    /// <summary>What was known at the one moment against what was known at the other, so a scan that arrived late counts when it arrived. For a reader of details.</summary>
    internal Task<IReadOnlyCollection<ChangeItemDto>> WorseBetweenAsync(DateTimeOffset since, DateTimeOffset until, CancellationToken ct) =>
        WorseAsync(new QueryWindow(null, since, since), new QueryWindow(null, until, until), detail: true, ct);

    private async Task<IReadOnlyCollection<ChangeItemDto>> WorseAsync(QueryWindow then, QueryWindow later, bool detail, CancellationToken ct)
    {
        static int Rank(string status) => status switch { "offered" => 2, "conflicting" => 1, "negative" => 0, _ => -1 };
        var before = (await scope.CapabilityAsync(then, ct)).Endpoints.ToDictionary(e => e.EndpointId, e => Rank(e.Status));
        var now = (await scope.CapabilityAsync(later, ct)).Endpoints;
        return [.. now.Where(e => Rank(e.Status) >= 0 && before.GetValueOrDefault(e.EndpointId, -1) > Rank(e.Status))
            .Select(e => new ChangeItemDto(e.EndpointId, (e.Hostname ?? (detail ? e.AssetName : "An address without a name, port")) + (e.Hostname is null && !detail ? " " : ":") + e.Port, e.Status == "negative" ? "The newest test found no quantum-safe key exchange. The one before did." : "The newest tests disagree. The one before found quantum-safe key exchange.", e.LastTestedAt))];
    }

    /// <summary>Every revision of a connection sent by a computer of the site, as known at the cutoff and observed before the end. One of a removed connection is not counted anywhere.</summary>
    private IQueryable<FlowRevision> Sent(DateTimeOffset until, DateTimeOffset asOf) =>
        db.FlowRevisions.AsNoTracking().Where(r => r.IngestedAt <= asOf && r.ObservedAt < until && r.ObservedRole != ObservedRole.Server && db.Flows.Any(f => f.Id == r.FlowId));

    /// <summary>Outside services, and names no system accounts for. What a system of this site answers for is not outside.</summary>
    private async Task<ChangeGroupDto> DestinationsAsync(DateTimeOffset since, DateTimeOffset until, DateTimeOffset asOf, CancellationToken ct)
    {
        var rows = await (from r in Sent(until, asOf)
                          join f in db.Flows.AsNoTracking() on r.FlowId equals f.Id
                          join s in db.Services.AsNoTracking() on f.ServiceId equals s.Id into js
                          from s in js.DefaultIfEmpty()
                          join y in db.Systems.AsNoTracking() on s.SystemId equals y.Id into jy
                          from y in jy.DefaultIfEmpty()
                          where f.ServiceId == null || y.SystemClass == Pipeline.TrafficDiscovery.OutsideClass
                          group r by new { Id = (Guid?)y.Id, y.Name, Host = f.ServiceId == null ? r.Sni ?? r.DestinationAddress : null } into g
                          where g.Min(r => r.ObservedAt) > since
                          select new { g.Key.Id, g.Key.Name, g.Key.Host, At = g.Min(r => r.ObservedAt) }).ToListAsync(ct);
        return Cut("outsideDestinations", [.. rows.Where(r => r.Name is not null || (r.Host is not null && !Pipeline.TrafficDiscovery.Nowhere(r.Host.ToLowerInvariant())))
            .Select(r => new ChangeItemDto(r.Id, r.Name ?? r.Host!, r.Name is null ? "Not matched to a system" : "Outside service", r.At))]);
    }

    private async Task<ChangeGroupDto> ProgramsAsync(DateTimeOffset since, DateTimeOffset until, DateTimeOffset asOf, CancellationToken ct) => Cut("programs",
        [.. (await Sent(until, asOf).Where(r => r.ProcessName != null).GroupBy(r => r.ProcessName!).Where(g => g.Min(r => r.ObservedAt) > since).Select(g => new { g.Key, At = g.Min(r => r.ObservedAt) }).ToListAsync(ct))
            .Select(r => new ChangeItemDto(null, r.Key, null, r.At))]);

    private Task<ChangeGroupDto> CertificatesAsync(DateTimeOffset since, DateTimeOffset until, CancellationToken ct) => CutAsync("certificates",
        db.Certificates.AsNoTracking().Where(c => c.FirstKnownAt > since && c.FirstKnownAt <= until).OrderByDescending(c => c.FirstKnownAt).ThenBy(c => c.Sha256)
            .Select(c => new ChangeItemDto(c.Id, c.SubjectCommonName ?? "No name", c.IssuerCommonName == null ? null : "Issued by " + c.IssuerCommonName, c.FirstKnownAt)), ct);

    /// <summary>Data feeds that passed their own time limit between the two moments. One a person paused did not go quiet.</summary>
    private async Task<ChangeGroupDto> QuietConnectionsAsync(DateTimeOffset since, DateTimeOffset until, CancellationToken ct)
    {
        var sources = await db.SourceInstances.AsNoTracking().Where(s => s.FreshnessLimitMinutes != null && !s.Paused && s.CreatedAt <= until)
            .Select(s => new
            {
                s.Id,
                s.Name,
                Limit = s.FreshnessLimitMinutes!.Value,
                Last = db.ImportRuns.Where(r => r.SourceInstanceId == s.Id && r.Mode == "commit" && (r.Status == ImportStatus.Succeeded || r.Status == ImportStatus.Partial) && r.FinishedAt <= until).Max(r => r.FinishedAt),
            }).ToListAsync(ct);
        return Cut("quietConnections", [.. sources.Where(s => s.Last != null).Select(s => (s.Id, s.Name, Last: s.Last!.Value, Quiet: s.Last!.Value.AddMinutes(s.Limit))).Where(s => s.Quiet > since && s.Quiet <= until)
            .Select(s => new ChangeItemDto(s.Id, s.Name, $"Last delivery {s.Last.UtcDateTime:yyyy-MM-dd HH:mm} UTC", s.Quiet))]);
    }

    private async Task<ChangeGroupDto> QuietDiversAsync(DateTimeOffset since, DateTimeOffset until, CancellationToken ct) => Cut("quietDivers",
        [.. (await db.Divers.AsNoTracking().Where(d => d.Status == DiverStatus.Connected).Select(d => new { d.Id, d.Name, d.Kind, Last = d.LastSeenAt ?? d.EnrolledAt }).ToListAsync(ct))
            .Where(d => DiverSchedule.Overdue(d.Kind, d.Last, until) && !DiverSchedule.Overdue(d.Kind, d.Last, since))
            .Select(d => new ChangeItemDto(d.Id, d.Name, $"Last heard from {d.Last!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC", d.Last))]);
}
