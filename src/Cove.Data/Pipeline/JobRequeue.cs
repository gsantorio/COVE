using System.Text.Json;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <param name="Work">The import or report number, or the job ID when the job names neither.</param>
/// <param name="Refusal">Why the job stays set aside; null when it is back in the queue.</param>
public sealed record RequeuedJob(Guid JobId, string Work, string? Refusal);

/// <summary>Puts jobs that were set aside back in the queue, with their import or report open again and all their attempts.</summary>
public sealed class JobRequeue(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    /// <summary>The failure code of an import or report whose job was set aside. Any other failure is a result, and stays one.</summary>
    public const string Exhausted = "delivery_exhausted";
    public const string ReportTopic = "report.run";

    private sealed record Reference(Guid? ImportRunId, Guid? ReportJobId);

    /// <param name="id">A job ID, an import or report number (imp-000042, rpt-000042), or null for every job of the topic.</param>
    public async Task<IReadOnlyList<RequeuedJob>> RunAsync(string? id, string? topic, CancellationToken ct)
    {
        var dead = await db.Outbox.AsNoTracking().Where(o => o.SiteId == site.SiteId && o.DeadAt != null && (topic == null || o.Topic == topic)).OrderBy(o => o.CreatedAt).ToListAsync(ct);
        var done = new List<RequeuedJob>();
        foreach (var job in dead)
        {
            var reference = Read(job);
            var work = reference.ImportRunId is { } i ? await db.ImportRuns.AsNoTracking().Where(r => r.Id == i).Select(r => new { r.Number }).FirstOrDefaultAsync(ct) is { } run ? $"imp-{run.Number:D6}" : null
                : reference.ReportJobId is { } j && await db.ReportJobs.AsNoTracking().Where(r => r.Id == j).Select(r => new { r.Number }).FirstOrDefaultAsync(ct) is { } report ? $"rpt-{report.Number:D6}" : null;
            if (id is not null && !string.Equals(id, work, StringComparison.OrdinalIgnoreCase) && !(Guid.TryParse(id, out var guid) && (guid == job.Id || guid == reference.ImportRunId || guid == reference.ReportJobId))) continue;
            done.Add(new RequeuedJob(job.Id, work ?? job.Id.ToString(), work is null ? "its import or report does not exist" : await OneAsync(job.Id, reference, ct)));
        }
        return done;
    }

    private static Reference Read(OutboxMessage job)
    {
        try { return JsonSerializer.Deserialize<Reference>(job.PayloadJson, Domain.Normalized.Canonical.Json) ?? new(null, null); }
        catch (JsonException) { return new(null, null); }
    }

    private Task<string?> OneAsync(Guid jobId, Reference reference, CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        const string Finished = "it did not fail for want of attempts; request the work again instead";
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (reference.ImportRunId is { } runId)
        {
            var sourceId = await db.ImportRuns.Where(r => r.Id == runId).Select(r => r.SourceInstanceId).FirstAsync(ct);
            await db.LockRunRequestsAsync(sourceId, ct);
            await db.LockImportRunAsync(runId, null, TimeSpan.FromSeconds(15), ct);
            var run = await db.ImportRuns.FirstAsync(r => r.Id == runId, ct);
            if (run.Status != ImportStatus.Failed || run.FailureCode != Exhausted) return Finished;
            if (run.PullKind is null && run.StagedObjectRef is null) return "the file it was to read is gone; send the file again";
            if (run.PullKind is not null && await db.ImportRuns.AnyAsync(r => r.SourceInstanceId == sourceId && (r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running), ct))
                return "another run of its connection is waiting or running, and continues from the same place";
            (run.Status, run.FailureCode, run.FailureMessage, run.StartedAt, run.FinishedAt) = (ImportStatus.Queued, null, null, null, null);
        }
        else if (await db.ReportJobs.Where(j => j.Id == reference.ReportJobId && j.Status == "failed" && j.FailureCode == Exhausted)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, "queued").SetProperty(j => j.FailureCode, (string?)null).SetProperty(j => j.FinishedAt, (DateTimeOffset?)null), ct) == 0) return Finished;
        if (await db.Outbox.Where(o => o.Id == jobId && o.DeadAt != null).ExecuteUpdateAsync(u => u.SetProperty(o => o.DeadAt, (DateTimeOffset?)null).SetProperty(o => o.Attempts, 0)
            .SetProperty(o => o.NextAttemptAt, (DateTimeOffset?)null).SetProperty(o => o.LeaseUntil, (DateTimeOffset?)null).SetProperty(o => o.LeasedBy, (Guid?)null), ct) == 0) return "it is back in the queue already";
        var (kind, workId) = reference.ImportRunId is { } import ? ("import", import) : ("report", reference.ReportJobId!.Value);
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), kind + ".requeued", kind, workId.ToString(), null, new { jobId }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    });
}
