using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record CapabilityDayDto(DateOnly Day, DateTimeOffset RecordedAt, CapabilityCountsDto All, CapabilityCountsDto Tls, CapabilityCountsDto Ssh);
/// <param name="RecordedSince">The first day this site has a record of, in or before the window. Null when there is none.</param>
public sealed record CapabilityHistoryDto(WindowDto Window, DateOnly? RecordedSince, IReadOnlyList<CapabilityDayDto> Days, string Definition);

/// <summary>
/// The headline server figure day by day. A row holds what GET /capability answered when COVE last asked it that UTC day:
/// after an import that changed servers or scan results, every hour, and one minute before midnight.
/// Earlier days are not worked out afterwards. A repeated scan overwrites its previous result, and inventory keeps no
/// dated population, so asking today about a day in the past would give an invented answer. Those days stay absent.
/// </summary>
public sealed class CapabilityHistory(CoveDbContext db, ScopeQueries scope, IdentityReconciler identities, TimeProvider clock)
{
    public const int DefaultDays = 30;

    /// <summary>Writes today's row for the site in scope in a transaction of its own.</summary>
    public Task RecordTodayAsync(CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await identities.LockAsync(ct);
        await RecordAsync(ct);
        await tx.CommitAsync(ct);
    });

    /// <summary>
    /// Writes today's row inside the caller's transaction, which must hold the site's inventory lock: one writer at a time
    /// means an older count can never replace a newer one.
    /// </summary>
    public async Task RecordAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (_, _, _, tls, ssh) = await MeasureAsync(now, ct);
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var row = await db.CapabilityDays.FirstOrDefaultAsync(d => d.Day == day, ct);
        if (row is null) db.CapabilityDays.Add(row = new CapabilityDay { Day = day });
        row.RecordedAt = now;
        (row.TlsOffered, row.TlsNist, row.TlsNegative, row.TlsConflicting, row.TlsUntested, row.TlsStale) = tls;
        (row.SshOffered, row.SshNist, row.SshNegative, row.SshConflicting, row.SshUntested, row.SshStale) = ssh;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The recorded days in the window, by default the last 30. Today is worked out now, so it agrees with the dial.</summary>
    public async Task<CapabilityHistoryDto> ReadAsync(QueryWindow w, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var end = w.To ?? w.AsOf;
        // The window ends before its last instant: one that ends at midnight does not contain the day that starts there.
        var last = DateOnly.FromDateTime(end.UtcDateTime.AddTicks(-1));
        var first = w.From is { } from ? DateOnly.FromDateTime(from.UtcDateTime) : last.AddDays(1 - DefaultDays);
        // A row written after the knowledge cutoff says something COVE did not know then.
        var known = db.CapabilityDays.AsNoTracking().Where(d => d.RecordedAt <= w.AsOf && d.Day <= last);
        var days = (await known.Where(d => d.Day >= first).OrderBy(d => d.Day).ToListAsync(ct)).Select(Dto).ToList();
        var since = await known.MinAsync(d => (DateOnly?)d.Day, ct);
        if (today >= first && today <= last && w.AsOf > now.AddMinutes(-1))
        {
            days.RemoveAll(d => d.Day == today);
            days.Add(await MeasureAsync(now, ct));
            since ??= today;
        }
        return new CapabilityHistoryDto(new WindowDto(w.From, w.To, w.AsOf), since, days,
            "Server addresses by result at the end of each UTC day, from the scan results that were current then. Today is the state now. A day with no record is left out: the server was not running, or this figure was not kept yet.");
    }

    private async Task<CapabilityDayDto> MeasureAsync(DateTimeOffset now, CancellationToken ct)
    {
        var endpoints = (await scope.CapabilityAsync(new QueryWindow(null, null, now), ct)).Endpoints;
        var kinds = endpoints.ToLookup(e => e.Protocol == "SSH");
        var (tls, ssh) = (CapabilityCountsDto.Of([.. kinds[false]]), CapabilityCountsDto.Of([.. kinds[true]]));
        return new CapabilityDayDto(DateOnly.FromDateTime(now.UtcDateTime), now, tls + ssh, tls, ssh);
    }

    private static CapabilityDayDto Dto(CapabilityDay d)
    {
        var tls = new CapabilityCountsDto(d.TlsOffered, d.TlsNist, d.TlsNegative, d.TlsConflicting, d.TlsUntested, d.TlsStale);
        var ssh = new CapabilityCountsDto(d.SshOffered, d.SshNist, d.SshNegative, d.SshConflicting, d.SshUntested, d.SshStale);
        return new CapabilityDayDto(d.Day, d.RecordedAt, tls + ssh, tls, ssh);
    }
}
