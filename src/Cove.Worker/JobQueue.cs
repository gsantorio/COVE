using Cove.Data;
using Cove.Data.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <param name="Token">Proves the lease. Every change of the job names it, so a worker whose lease ended changes nothing.</param>
/// <param name="Attempt">This attempt, counted from 1.</param>
public sealed record ClaimedJob(Guid Id, Guid SiteId, string PayloadJson, int Attempt, Guid Token);

/// <summary>
/// The job queue: the Outbox table. A job is written in the transaction that records its work, so there is no job without work and no
/// work without a job. Claiming skips rows another worker is claiming (SKIP LOCKED) and gives a lease; a worker that dies loses it and
/// another one takes the job up. All times come from the database, so the clocks of the workers do not matter.
/// A job can run again after a crash; the inbox and the processors make that a no-op.
/// </summary>
public sealed class JobQueue(IServiceScopeFactory scopes)
{
    /// <summary>How long a silent worker keeps a job. A running one renews it three times as often.</summary>
    public TimeSpan Lease { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Finished jobs are kept this long to answer questions, then removed together with their inbox rows.</summary>
    public const int DoneDays = 7;
    public const int DeadDays = 90;

    public async Task<ClaimedJob?> ClaimAsync(string topic, CancellationToken ct)
    {
        var token = Guid.NewGuid();
        var lease = Lease.TotalSeconds;
        await using var scope = scopes.CreateAsyncScope();
        // The job says which site it belongs to, so it is found before one is in scope; see CrossSiteSql.
        var rows = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database.SqlQuery<ClaimedJob>($"""
            SELECT "Id", "SiteId", "PayloadJson", "Attempt", {token} AS "Token" FROM public."ClaimJob"({topic}, {token}, {lease})
            """).ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    /// <summary>False when the lease is no longer this claim's: the job then belongs to somebody else.</summary>
    public Task<bool> ExtendAsync(ClaimedJob job, CancellationToken ct) =>
        ChangeAsync(job, $"""UPDATE "Outbox" SET "LeaseUntil" = now() + make_interval(secs => {Lease.TotalSeconds}) WHERE "Id" = {job.Id} AND "LeasedBy" = {job.Token}""", ct);

    public Task<bool> DoneAsync(ClaimedJob job, CancellationToken ct) =>
        ChangeAsync(job, $"""UPDATE "Outbox" SET "DoneAt" = now(), "LeaseUntil" = NULL, "LeasedBy" = NULL, "NextAttemptAt" = NULL WHERE "Id" = {job.Id} AND "LeasedBy" = {job.Token}""", ct);

    /// <param name="error">The type of the error. Never its message, which can hold data.</param>
    public Task<bool> RetryAsync(ClaimedJob job, string error, CancellationToken ct) =>
        ChangeAsync(job, $"""UPDATE "Outbox" SET "LastError" = {error}, "NextAttemptAt" = now() + make_interval(secs => {Backoff(job.Attempt).TotalSeconds}), "LeaseUntil" = NULL, "LeasedBy" = NULL WHERE "Id" = {job.Id} AND "LeasedBy" = {job.Token}""", ct);

    public Task<bool> DeadAsync(ClaimedJob job, string error, CancellationToken ct) =>
        ChangeAsync(job, $"""UPDATE "Outbox" SET "LastError" = {error}, "DeadAt" = now(), "LeaseUntil" = NULL, "LeasedBy" = NULL, "NextAttemptAt" = NULL WHERE "Id" = {job.Id} AND "LeasedBy" = {job.Token}""", ct);

    /// <summary>Returns the job and the attempt: a worker that is told to stop has not failed.</summary>
    public Task<bool> GiveBackAsync(ClaimedJob job, CancellationToken ct) =>
        ChangeAsync(job, $"""UPDATE "Outbox" SET "Attempts" = "Attempts" - 1, "LeaseUntil" = NULL, "LeasedBy" = NULL WHERE "Id" = {job.Id} AND "LeasedBy" = {job.Token}""", ct);

    /// <summary>Removes finished jobs past their time, a thousand at a time. An open job is never removed. Returns how many went.</summary>
    public async Task<int> CleanAsync(string topic, string consumer, CancellationToken ct)
    {
        List<Guid> sites;
        await using (var scope = scopes.CreateAsyncScope())
            sites = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.Select(s => s.Id).ToListAsync(ct);
        var total = 0;
        foreach (var site in sites)
        {
            await using var scope = SiteScope(site);
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            while (true)
            {
                var gone = (await db.Database.SqlQuery<int>($"""
                    WITH gone AS (
                        DELETE FROM "Outbox" WHERE "Id" IN (
                            SELECT "Id" FROM "Outbox" WHERE "SiteId" = {site} AND "Topic" = {topic} AND ("DoneAt" < now() - make_interval(days => {DoneDays}) OR "DeadAt" < now() - make_interval(days => {DeadDays}))
                            LIMIT 1000 FOR UPDATE SKIP LOCKED)
                        RETURNING "Id"),
                    seen AS (DELETE FROM "Inbox" AS i USING gone WHERE i."Consumer" = {consumer} AND i."MessageId" = gone."Id")
                    SELECT count(*)::int AS "Value" FROM gone
                    """).ToListAsync(ct)).Single();
                total += gone;
                if (gone < 1000) break;
            }
        }
        return total;
    }

    /// <summary>
    /// How long a failed job waits: 5, 20, 80 and 320 seconds, and up to a quarter more so that jobs that failed together do not come back together.
    /// Five attempts so outlast an interruption of seven minutes. Longer than ten minutes it never waits.
    /// </summary>
    public static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(600, 5 * Math.Pow(4, Math.Clamp(attempt - 1, 0, 10))) * (1 + Random.Shared.NextDouble() / 4));

    /// <summary>Changes a job in its own site's scope: the database refuses it in any other.</summary>
    private async Task<bool> ChangeAsync(ClaimedJob job, FormattableString sql, CancellationToken ct)
    {
        await using var scope = SiteScope(job.SiteId);
        return await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database.ExecuteSqlInterpolatedAsync(sql, ct) == 1;
    }

    private AsyncServiceScope SiteScope(Guid site)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "worker:queue", "system");
        return scope;
    }
}
