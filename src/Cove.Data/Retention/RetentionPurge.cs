using System.Linq.Expressions;
using Cove.Data.Pipeline;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Retention;

/// <summary>
/// Deletes what is older than its configured retention in the site in scope. Every batch is one transaction that takes the hold lock,
/// reads the active holds, deletes, and writes its own audit event, so a deletion without its record cannot be committed.
/// </summary>
public sealed class RetentionPurge(CoveDbContext db, ISiteContext site, IEvidenceStore store, ILegalHoldRegister holds, CoveOptions options, TimeProvider clock)
{
    public const string HoldLock = "cove-legal-hold";
    /// <summary>These records are the evidence that something was deleted; they are never purged themselves.</summary>
    public const string AuditAction = "retention.purged";
    public const int BatchSize = 500;

    /// <summary>Returns the number of records deleted.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (!holds.Available) throw new InvalidOperationException("Retention cannot run: no legal hold register is available.");
        if (site.SiteId is null) throw new InvalidOperationException("No site in scope.");
        var r = options.Retention;
        var deleted = 0;
        if (r.StagedUploadDays is { } staged) deleted += await RepeatAsync("stagedUploads", staged, StagedUploadsAsync, ct);
        if (r.RejectedRowDays is { } rejected) deleted += await RepeatAsync("rejectedRows", rejected, RejectedRowsAsync, ct) + await RepeatAsync("duplicateRows", rejected, DuplicateRowsAsync, ct);
        if (r.AuditEventDays is { } audit) deleted += await RepeatAsync("auditEvents", audit, (_, active, c) => AuditEventsAsync(audit, active, c), ct);
        return deleted;
    }

    /// <summary>
    /// Keys that made a repeated request return the first answer, after the seven days they are good for. They are no evidence: the audit
    /// trail holds who sent what, and a delivery that comes again later adds no record twice. So no setting and no hold applies.
    /// </summary>
    public Task<int> ExpiredRequestKeysAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        return db.IdempotencyRecords.Where(i => i.SiteId == siteId && i.ExpiresAt < now).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Files in the database that no record names, a day after they were begun: an upload whose process ended, or a file that could not be removed after its
    /// import or its record's retention let go of it. A finished import removes its file whatever is held, so no setting and no hold applies here either.
    /// One statement, so that a file which passes from a check to its import is seen with one of the two.
    /// </summary>
    public Task<int> LeftoverFilesAsync(CancellationToken ct)
    {
        var before = clock.GetUtcNow().AddDays(-1);
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        return db.Database.ExecuteSqlAsync($"""
            DELETE FROM "StoredFiles" f WHERE f."SiteId" = {siteId} AND f."CreatedAt" < {before}
                AND NOT EXISTS (SELECT 1 FROM "ImportRuns" r WHERE r."SiteId" = {siteId} AND r."StagedObjectRef" = replace(f."Id"::text, '-', ''))
                AND NOT EXISTS (SELECT 1 FROM "ReportJobs" j WHERE j."SiteId" = {siteId} AND j."ObjectRef" = replace(f."Id"::text, '-', ''))
            """, ct);
    }

    private sealed record Batch(int Deleted, IReadOnlyList<string> Files, bool Recorded = false);

    private async Task<int> RepeatAsync(string dataClass, int days, Func<DateTimeOffset, IReadOnlyList<LegalHold>, CancellationToken, Task<Batch>> delete, CancellationToken ct)
    {
        var before = clock.GetUtcNow().AddDays(-days);
        var total = 0;
        while (true)
        {
            var batch = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.LockAsync(HoldLock, TimeSpan.FromSeconds(15), "The legal hold lock could not be taken.", ct);
                var active = await holds.ActiveAsync(ct);
                // A hold on the whole site ends the matter for every class.
                var done = active.Any(h => h.SourceInstanceId is null) ? new Batch(0, []) : await delete(before, active, ct);
                if (done is { Deleted: > 0, Recorded: false })
                {
                    db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), AuditAction, "retention", dataClass, null, new { dataClass, olderThan = before, retentionDays = days, deleted = done.Deleted, activeHolds = active.Count }));
                    await db.SaveChangesAsync(ct);
                }
                await tx.CommitAsync(ct);
                return done;
            });
            // The database no longer refers to these files. A crash here leaves an unreferenced file, never a reference without a file.
            foreach (var file in batch.Files) await store.PurgeStagedAsync(site.SiteId!.Value, file, CancellationToken.None);
            total += batch.Deleted;
            if (batch.Deleted < BatchSize) return total;
        }
    }

    /// <summary>Original bytes of previews nobody committed. The run and its row results stay; committing it then answers preview_expired.</summary>
    private async Task<Batch> StagedUploadsAsync(DateTimeOffset before, IReadOnlyList<LegalHold> active, CancellationToken ct)
    {
        var held = HeldSources(active);
        Expression<Func<ImportRun, bool>> due = r => r.Mode == "preview" && r.Status == ImportStatus.Previewed && r.StagedObjectRef != null && r.CreatedAt < before && !held.Contains(r.SourceInstanceId);
        var rows = await db.ImportRuns.AsNoTracking().Where(due).OrderBy(r => r.CreatedAt).Take(BatchSize).Select(r => new { r.Id, r.StagedObjectRef }).ToListAsync(ct);
        var files = new List<string>();
        // The condition is checked again on the update: a commit that takes the bytes over in the meantime keeps them.
        foreach (var row in rows)
            if (await db.ImportRuns.Where(due).Where(r => r.Id == row.Id && r.StagedObjectRef == row.StagedObjectRef).ExecuteUpdateAsync(u => u.SetProperty(r => r.StagedObjectRef, (string?)null), ct) == 1)
                files.Add(row.StagedObjectRef!);
        return new Batch(files.Count, files);
    }

    /// <summary>Diagnostics of rejected rows. The run keeps its counts, so a total never changes because its detail expired.</summary>
    private Task<Batch> RejectedRowsAsync(DateTimeOffset before, IReadOnlyList<LegalHold> active, CancellationToken ct) => RowsAsync(o => o.Outcome == RowOutcomeKind.Rejected, before, active, ct);

    /// <summary>
    /// Rows that said a record was already stored, and the names shown for a check nobody saved. The record itself is in the
    /// source records. What waits for a review is neither, and stays.
    /// </summary>
    private Task<Batch> DuplicateRowsAsync(DateTimeOffset before, IReadOnlyList<LegalHold> active, CancellationToken ct) => RowsAsync(o => !o.Unresolved && (o.Outcome == RowOutcomeKind.Duplicate || o.Code == RecordNames.Code), before, active, ct);

    private async Task<Batch> RowsAsync(Expression<Func<ImportRowOutcome, bool>> which, DateTimeOffset before, IReadOnlyList<LegalHold> active, CancellationToken ct)
    {
        var held = HeldSources(active);
        var runs = db.ImportRuns.Where(r => r.FinishedAt < before && !held.Contains(r.SourceInstanceId)).Select(r => r.Id);
        var ids = await db.ImportRowOutcomes.AsNoTracking().Where(which).Where(o => runs.Contains(o.ImportRunId)).OrderBy(o => o.Id).Take(BatchSize).Select(o => o.Id).ToListAsync(ct);
        return new Batch(ids.Count == 0 ? 0 : await db.ImportRowOutcomes.Where(o => ids.Contains(o.Id)).ExecuteDeleteAsync(ct), []);
    }

    /// <summary>
    /// An audit event cannot be tied to one source, so any hold in the site keeps them all. The application may not delete audit
    /// events itself; the function takes the oldest that are due in the site in scope and writes the record of that deletion.
    /// </summary>
    private async Task<Batch> AuditEventsAsync(int days, IReadOnlyList<LegalHold> active, CancellationToken ct)
    {
        if (active.Count > 0) return new Batch(0, []);
        var deleted = await db.Database.SqlQuery<int>($"""SELECT public."PurgeAuditEvents"({days}, {BatchSize}, {site.Actor}) AS "Value" """).ToListAsync(ct);
        return new Batch(deleted.Single(), [], Recorded: true);
    }

    private static List<Guid> HeldSources(IReadOnlyList<LegalHold> active) => [.. active.Where(h => h.SourceInstanceId is not null).Select(h => h.SourceInstanceId!.Value)];
}
