using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>
/// One line for a SIEM or a data lake. Every line has every field, so a collector needs one mapping; what does not apply is null.
/// Fields may be added and are never renamed or removed under the same <see cref="Schema"/>.
/// </summary>
/// <param name="Id">The same when a line is read twice, so a collector can drop the second one.</param>
/// <param name="Type">finding or change.</param>
/// <param name="Event">For a finding what its history calls it: detected, assessed, statusChanged, verified, reopened… For a change: systemFirstSeen, serverAddressFirstSeen, certificateFirstSeen or serverGotWorse.</param>
/// <param name="RecordId">The finding, system, server address or certificate it is about.</param>
/// <param name="Status">The status the event led to. <paramref name="CurrentResult"/> is that of the moment of reading.</param>
public sealed record EventLine(string Id, DateTimeOffset At, string Site, string Type, string Event, Guid RecordId, string Name, string? Detail,
    string? FindingId = null, string? Status = null, string? PreviousStatus = null, string? CurrentResult = null, string? Purpose = null, string? Policy = null, string? Rule = null,
    string? Service = null, string? PathStep = null, string? ClientGroup = null, string? By = null)
{
    public string Schema => "cove.event/1";
}

/// <summary>Where a reader is: in the span after <paramref name="From"/> up to <paramref name="Until"/>, behind the line at <paramref name="Last"/>.</summary>
public sealed record EventPosition(DateTimeOffset? From, DateTimeOffset? Until, Keyset? Last)
{
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{From?.UtcTicks ?? 0}|{Until?.UtcTicks ?? 0}|{Last?.Ticks ?? 0}|{Last?.Id ?? Guid.Empty}");

    public static EventPosition Parse(string text)
    {
        var parts = text.Split('|');
        static DateTimeOffset? Time(string ticks) => long.Parse(ticks, System.Globalization.CultureInfo.InvariantCulture) is > 0 and var t ? new DateTimeOffset(t, TimeSpan.Zero) : null;
        return new(Time(parts[0]), Time(parts[1]), Time(parts[2]) is { } last ? new Keyset(last.UtcTicks, Guid.Parse(parts[3])) : null);
    }
}

public sealed record EventPage(IReadOnlyList<EventLine> Lines, EventPosition Next, bool More);

/// <summary>
/// Findings and changes in the order in which this site recorded them, for a program that comes back for the rest. Only what carries
/// the time it was recorded is here: a connection that arrives late carries an old time, and a reader who has passed it would miss it.
/// </summary>
public sealed class EventQueries(CoveDbContext db, ISiteContext site, ChangeQueries changes, TimeProvider clock)
{
    public const int Limit = 1000;

    /// <summary>Decisions of people are recorded without the inventory lock, each in one request. After this long they can be read.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromMinutes(2);

    public async Task<EventPage> ReadAsync(EventPosition at, int limit, string siteCode, CancellationToken ct)
    {
        var until = at.Until ?? await SettledAsync(ct);
        if (at.From >= until) return new([], at with { Until = null, Last = null }, false);

        var (from, last, lastId) = (at.From ?? DateTimeOffset.MinValue, at.Last is { } l ? new DateTimeOffset(l.Ticks, TimeSpan.Zero) : DateTimeOffset.MinValue, at.Last?.Id ?? Guid.Empty);
        var take = limit + 1;
        var findings = await (from e in db.FindingEvents.AsNoTracking()
                              where e.At > @from && e.At <= until && (e.At > last || (e.At == last && e.Id.CompareTo(lastId) > 0))
                              join f in WorkQueries.Listed(db) on e.FindingId equals f.Id
                              join p in db.PolicyProfiles.AsNoTracking() on f.ProfileId equals p.Id
                              join s in db.Services.AsNoTracking() on f.ServiceId equals s.Id into js
                              from s in js.DefaultIfEmpty()
                              join g in db.ServiceSegments.AsNoTracking() on f.SegmentId equals g.Id into jg
                              from g in jg.DefaultIfEmpty()
                              orderby e.At, e.Id
                              select new { Event = e, Finding = f, Policy = p.Key, Service = s.Name, PathStep = g.Name }).Take(take).ToListAsync(ct);
        var systems = await (from y in db.Systems.AsNoTracking()
                             where y.FirstKnownAt > @from && y.FirstKnownAt <= until && (y.FirstKnownAt > last || (y.FirstKnownAt == last && y.Id.CompareTo(lastId) > 0))
                                 && y.RetiredAt == null && y.SystemClass != TrafficDiscovery.OutsideClass
                             orderby y.FirstKnownAt, y.Id
                             select new { y.Id, At = y.FirstKnownAt, y.Name, Detail = y.SystemClass }).Take(take).ToListAsync(ct);
        var addresses = await (from e in db.Endpoints.AsNoTracking()
                               where e.FirstKnownAt > @from && e.FirstKnownAt <= until && (e.FirstKnownAt > last || (e.FirstKnownAt == last && e.Id.CompareTo(lastId) > 0)) && e.RetiredAt == null
                               join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                               join y in db.Systems.AsNoTracking() on a.SystemId equals y.Id into jy
                               from y in jy.DefaultIfEmpty()
                               where y == null || y.SystemClass != TrafficDiscovery.OutsideClass
                               orderby e.FirstKnownAt, e.Id
                               select new { e.Id, At = e.FirstKnownAt, Name = (e.Hostname ?? a.Name) + ":" + e.Port, Detail = y.Name ?? a.Name }).Take(take).ToListAsync(ct);
        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.FirstKnownAt > from && c.FirstKnownAt <= until && (c.FirstKnownAt > last || (c.FirstKnownAt == last && c.Id.CompareTo(lastId) > 0)))
            .OrderBy(c => c.FirstKnownAt).ThenBy(c => c.Id)
            .Select(c => new { c.Id, At = c.FirstKnownAt, Name = c.SubjectCommonName ?? "No name", Detail = c.IssuerCommonName == null ? null : "Issued by " + c.IssuerCommonName }).Take(take).ToListAsync(ct);

        (Guid Id, EventLine Line) First(Guid id, DateTimeOffset when, string name, string? detail, string kind) => (id, new($"{kind}:{id}", when, siteCode, "change", kind, id, name, detail));
        // Equal times are ordered by ID here and in the database alike.
        var all = findings.Select(x => (x.Event.Id, Line: new EventLine($"finding:{x.Event.Id}", x.Event.At, siteCode, "finding", x.Event.Kind, x.Finding.Id, x.Finding.Title, x.Event.Note, x.Finding.PublicId,
                x.Event.ToStatus, x.Event.FromStatus, x.Finding.CurrentResult, x.Finding.Purpose, x.Policy, x.Finding.RuleKey, x.Service, x.PathStep, x.Finding.ClientGroup, x.Event.Actor)))
            .Concat(systems.Select(x => First(x.Id, x.At, x.Name, x.Detail, "systemFirstSeen")))
            .Concat(addresses.Select(x => First(x.Id, x.At, x.Name, x.Detail, "serverAddressFirstSeen")))
            .Concat(certificates.Select(x => First(x.Id, x.At, x.Name, x.Detail, "certificateFirstSeen")))
            .OrderBy(x => x.Line.At).ThenBy(x => x.Id).Take(take).ToList();
        if (all.Count > limit)
        {
            var end = all[limit - 1];
            return new([.. all.Take(limit).Select(x => x.Line)], new(at.From, until, new(end.Line.At.UtcTicks, end.Id)), true);
        }
        // Two states are compared, so this is no list to go through: it comes whole, behind the last line of the span.
        var worse = at.From is { } since && await db.ScanResults.AnyAsync(r => r.UpdatedAt > since && r.UpdatedAt <= until, ct) ? await changes.WorseBetweenAsync(since, until, ct) : [];
        return new([.. all.Select(x => x.Line), .. worse.Select(w => new EventLine($"serverGotWorse:{w.Id}:{w.At?.UtcTicks}", w.At ?? until, siteCode, "change", "serverGotWorse", w.Id!.Value, w.Name, w.Detail))],
            new(until, null, null), false);
    }

    /// <summary>
    /// A moment after which nothing older appears. An import shows its rows when it ends, with the time it began, so this waits for the
    /// one being published. A policy run takes the time of its lines when it writes them, and this waits for that too. The time is a whole microsecond, as the database keeps it.
    /// </summary>
    private Task<DateTimeOffset> SettledAsync(CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.LockInventoryAsync(site.SiteId, TimeSpan.FromSeconds(20), "An import is being published.", ct);
            await db.LockFindingsAsync(site.SiteId, TimeSpan.FromSeconds(20), "A policy run is being saved.", ct);
        }
        catch (InvalidOperationException) { throw Policy.WorkflowException.Conflict("import_running", "An import or a policy run is being saved, and its lines come with it. Try again in a few minutes."); }
        await tx.CommitAsync(ct);
        var ticks = (clock.GetUtcNow() - Settled).UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    });
}
