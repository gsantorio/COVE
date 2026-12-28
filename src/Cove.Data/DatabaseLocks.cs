using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cove.Data;

public static class DatabaseLocks
{
    /// <summary>The database gives up first and says why. The client waits this much longer, for a server that no longer answers at all.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Takes the named lock in the caller's transaction and holds it to the end of it. A name is hashed to the number PostgreSQL
    /// locks by; two names that shared a number would only wait for each other.
    /// </summary>
    public static Task LockAsync(this CoveDbContext db, string name, TimeSpan wait, string refusal, CancellationToken ct) =>
        WaitAsync(db, wait, refusal, async () => await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 0))", ct), ct);

    /// <summary>The same lock, or false at once when somebody else holds it.</summary>
    public static async Task<bool> TryLockAsync(this CoveDbContext db, string name, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("The lock needs a transaction.");
        return (await db.Database.SqlQuery<bool>($"""SELECT pg_try_advisory_xact_lock(hashtextextended({name}, 0)) AS "Value" """).ToListAsync(ct)).Single();
    }

    /// <summary>
    /// One publication, removal, decision or snapshot at a time in a site. A time taken after this lock is held is later than that
    /// of everything published before, so a reader that holds it, or held it since its cutoff, misses nothing.
    /// </summary>
    public static Task LockInventoryAsync(this CoveDbContext db, Guid? siteId, TimeSpan wait, string refusal, CancellationToken ct) => db.LockAsync("cove-inventory-" + siteId, wait, refusal, ct);

    /// <summary>
    /// Held while a policy run that is no part of an import writes its lines. It is not the lock of the inventory, so a long import
    /// does not keep the run waiting. Whoever needs both takes that one first.
    /// </summary>
    public static Task LockFindingsAsync(this CoveDbContext db, Guid? siteId, TimeSpan wait, string refusal, CancellationToken ct) => db.LockAsync("cove-findings-" + siteId, wait, refusal, ct);

    /// <summary>One request for a run of a connection at a time.</summary>
    public static Task LockRunRequestsAsync(this CoveDbContext db, Guid sourceId, CancellationToken ct) =>
        db.LockAsync("cove-run-" + sourceId, TimeSpan.FromSeconds(15), "Another run of this connection is still being requested.", ct);

    /// <summary>
    /// Locks the row of an import run to the end of the caller's transaction. With <paramref name="attempt"/>, false when another
    /// attempt has taken the run over; without it, false when the run is not there.
    /// </summary>
    public static Task<bool> LockImportRunAsync(this CoveDbContext db, Guid runId, Guid? attempt, TimeSpan wait, CancellationToken ct) =>
        // NO KEY: rows that refer to the run can still be written meanwhile. After a wait PostgreSQL looks at the row anew.
        WaitAsync(db, wait, "An earlier attempt at this import is still being published.", async () => (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM "ImportRuns" WHERE "Id" = {runId} AND ({attempt}::uuid IS NULL OR "AttemptId" = {attempt}) FOR NO KEY UPDATE
            """).ToListAsync(ct)).Count == 1, ct);

    private static async Task<T> WaitAsync<T>(CoveDbContext db, TimeSpan wait, string refusal, Func<Task<T>> statement, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("The lock needs a transaction.");
        // Rows this lock protects may be read only after it is held, so it is a statement of its own.
        var limit = ((int)wait.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {limit}, true)", ct);
        var usual = db.Database.GetCommandTimeout();
        T result;
        db.Database.SetCommandTimeout(wait + Margin);
        // Not a timeout to the retry strategy: waiting again as long would not help.
        try { result = await statement(); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable) { throw new InvalidOperationException(refusal, ex); }
        finally { db.Database.SetCommandTimeout(usual); }
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', '0', true)", ct);
        return result;
    }
}
