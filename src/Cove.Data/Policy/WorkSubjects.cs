using System.Globalization;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

/// <param name="Kind">system, or asset for a machine that belongs to no system.</param>
public sealed record WorkSubject(string Kind, Guid Id)
{
    /// <summary>What the request key of its work items starts with.</summary>
    public string Prefix => string.Create(CultureInfo.InvariantCulture, $"{Kind}:{Id:N}:");
}

/// <summary>
/// What a work item without a finding is about. Its request key says so, which only the server writes in this form, and the
/// unique index on that key is what allows one such item at a time.
/// </summary>
public static class WorkSubjects
{
    private const string System = "system", Asset = "asset";

    public static WorkSubject Of(EndpointCapabilityDto server) => Of(server.SystemId, server.AssetId);
    public static WorkSubject Of(CapabilityPlace place) => Of(place.SystemId, place.AssetId);
    private static WorkSubject Of(Guid? system, Guid asset) => system is { } id ? new(System, id) : new(Asset, asset);

    /// <summary>Null for the key of any other work item.</summary>
    public static WorkSubject? Parse(string? requestKey) =>
        requestKey?.Split(':') is [System or Asset, var id, var round] parts && Guid.TryParseExact(id, "N", out var subject) && int.TryParse(round, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? new(parts[0], subject) : null;

    /// <summary>The record that stands for it now, when somebody said that two records are one.</summary>
    public static async Task<WorkSubject> CurrentAsync(CoveDbContext db, WorkSubject subject, CancellationToken ct) =>
        await (subject.Kind == System ? db.Systems.AsNoTracking().Where(s => s.Id == subject.Id).Select(s => s.SupersededById) : db.Assets.AsNoTracking().Where(a => a.Id == subject.Id).Select(a => a.SupersededById)).FirstOrDefaultAsync(ct) is { } by
            ? subject with { Id = by } : subject;

    /// <summary>The name of what each of these work items was started from, as the Systems page shows it.</summary>
    public static async Task<Dictionary<Guid, string>> NamesAsync(CoveDbContext db, IReadOnlyCollection<WorkItem> items, CancellationToken ct)
    {
        var subjects = items.Select(w => (w.Id, Subject: Parse(w.RequestKey))).Where(x => x.Subject is not null).ToList();
        if (subjects.Count == 0) return [];
        var ids = subjects.Select(x => x.Subject!.Id).Distinct().ToList();
        // A record that another one stands for goes by the other one's name.
        var systems = await (from s in db.Systems.AsNoTracking() where ids.Contains(s.Id) from o in db.Systems.AsNoTracking().Where(o => o.Id == s.SupersededById).DefaultIfEmpty() select new { s.Id, Name = o.Name ?? s.Name }).ToListAsync(ct);
        var assets = await (from a in db.Assets.AsNoTracking() where ids.Contains(a.Id) from o in db.Assets.AsNoTracking().Where(o => o.Id == a.SupersededById).DefaultIfEmpty() select new { a.Id, Name = o.Name ?? a.Name }).ToListAsync(ct);
        var names = systems.Concat(assets).ToDictionary(x => x.Id, x => x.Name);
        return subjects.Where(x => names.ContainsKey(x.Subject!.Id)).ToDictionary(x => x.Id, x => names[x.Subject!.Id]);
    }
}
