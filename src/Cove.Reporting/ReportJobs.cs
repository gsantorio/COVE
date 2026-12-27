using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Cove.Reporting;

public static class ReportStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

public static class ReportTopics
{
    public const string Run = "report.run";
}

public sealed record ReportMessage(Guid ReportJobId);

/// <summary>The bindings and roles behind a request. The worker checks they still hold before it generates anything.</summary>
public sealed record ReportGrant(IReadOnlyList<Guid> BindingIds, IReadOnlyList<string> Roles);

/// <summary>Resolved parameters, fixed when the job is accepted. Stored as the job's ParametersJson.</summary>
public sealed record ReportParameters(DateTimeOffset From, DateTimeOffset To, DateTimeOffset AsOf, string? SnapshotPublicId, Guid? BaselineSnapshotId, string? BaselineSnapshotPublicId, SortedDictionary<string, string> Filters, ReportGrant Grant)
{
    public static ReportParameters Read(ReportJob job)
    {
        var p = JsonSerializer.Deserialize<ReportParameters>(job.ParametersJson ?? throw new InvalidOperationException("The job has no parameters."), Canonical.Json)!;
        // Deserialization sorts by culture; reports need one order everywhere.
        return p with { Filters = new SortedDictionary<string, string>(p.Filters, StringComparer.Ordinal) };
    }
}

public sealed record ReportRequest(string Kind, string Format, DateTimeOffset? From, DateTimeOffset? To, DateTimeOffset? AsOf, string? SnapshotId, string? BaselineSnapshotId, IReadOnlyDictionary<string, string?>? Filters);

public sealed record ReportJobDto(string Id, string Kind, string Format, string Status, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? FinishedAt, DateTimeOffset From, DateTimeOffset To, DateTimeOffset AsOf,
    string? FileName, long? SizeBytes, string? Sha256, int? RowCount, string? FailureCode)
{
    public static ReportJobDto Of(ReportJob j)
    {
        var p = ReportParameters.Read(j);
        return new ReportJobDto(j.PublicId, j.Kind, j.Format, j.Status, j.RequestedBy, j.CreatedAt, j.FinishedAt, p.From, p.To, p.AsOf,
            j.Status == ReportStatus.Succeeded ? ReportCatalog.FileName(j.Kind, j.Format, j.Number) : null, j.Length, j.Sha256, j.RowCount, j.FailureCode);
    }
}

/// <summary>The schedule behind a job. The job belongs to the schedule's owner, whoever ran the scheduler.</summary>
public sealed record ReportOrigin(Guid ScheduleId, string Owner);

/// <summary>Accepts report requests: validates, fixes the scope, and records the job with its outbox message in one transaction.</summary>
public sealed class ReportRequests(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    private const string Operation = "reports.create";
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public async Task<ReportJob> AcceptAsync(ReportRequest request, ReportGrant grant, string? idempotencyKey, string? correlationId, CancellationToken ct, ReportOrigin? origin = null)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        var info = ReportCatalog.Find(request.Kind) ?? throw ReportException.Invalid("unsupported_kind", "The report kind is not known. GET /api/v1/reports/kinds lists the kinds.");
        if (!info.Formats.Contains(request.Format, StringComparer.Ordinal)) throw ReportException.Invalid("unsupported_format", "This kind is available as: " + string.Join(", ", info.Formats) + ".");
        var filters = ReportCatalog.NormalizeFilters(info.Kind, request.Filters);
        // The digest covers the request as sent, so a retry that leaves asOf out still matches the first attempt.
        var digest = Canonical.Digest(("kind", request.Kind), ("format", request.Format), ("from", request.From), ("to", request.To), ("asOf", request.AsOf), ("snapshot", request.SnapshotId),
            ("baseline", request.BaselineSnapshotId), ("filters", string.Join("\u001f", filters.Select(f => f.Key + "=" + f.Value))));
        if (idempotencyKey is not null && await PriorAsync(siteId, idempotencyKey, digest, ct) is { } prior) return prior;

        var now = clock.GetUtcNow();
        var parameters = await ResolveAsync(info, request, filters, grant, now, ct);
        var job = new ReportJob
        {
            Kind = info.Kind,
            Format = request.Format,
            Status = ReportStatus.Queued,
            DefinitionId = origin?.ScheduleId,
            RequestedBy = origin?.Owner ?? site.Actor,
            SnapshotId = parameters.SnapshotId,
            ParametersJson = JsonSerializer.Serialize(parameters.Value, Canonical.Json),
            CreatedAt = now,
        };
        db.ReportJobs.Add(job);
        db.Outbox.Add(new OutboxMessage { SiteId = siteId, Topic = ReportTopics.Run, PayloadJson = JsonSerializer.Serialize(new ReportMessage(job.Id), Canonical.Json), CreatedAt = now });
        if (idempotencyKey is not null)
            db.IdempotencyRecords.Add(new IdempotencyRecord { SiteId = siteId, Caller = site.Actor, Operation = Operation, Key = idempotencyKey, RequestDigest = digest, ResourceId = job.Id.ToString(), CreatedAt = now, ExpiresAt = now.AddDays(7) });
        db.AuditEvents.Add(Audit.Event(site, now, "report.requested", "report", job.Id.ToString(), correlationId,
            new { kind = job.Kind, format = job.Format, parameters.Value.From, parameters.Value.To, parameters.Value.AsOf, filters = filters.Keys, scheduleId = origin?.ScheduleId, owner = origin?.Owner }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (idempotencyKey is not null)
        {
            // A concurrent request with the same key won the unique index.
            db.ChangeTracker.Clear();
            return await PriorAsync(siteId, idempotencyKey, digest, ct) ?? throw new InvalidOperationException("The report request could not be recorded.");
        }
        await db.Entry(job).ReloadAsync(ct);
        return job;
    }

    private async Task<ReportJob?> PriorAsync(Guid siteId, string key, string digest, CancellationToken ct)
    {
        var prior = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(i => i.SiteId == siteId && i.Caller == site.Actor && i.Operation == Operation && i.Key == key, ct);
        if (prior is null) return null;
        if (prior.RequestDigest != digest) throw new IdempotencyConflictException();
        var id = Guid.Parse(prior.ResourceId);
        return await db.ReportJobs.AsNoTracking().FirstAsync(j => j.Id == id, ct);
    }

    private async Task<(ReportParameters Value, Guid? SnapshotId)> ResolveAsync(ReportKindInfo info, ReportRequest r, SortedDictionary<string, string> filters, ReportGrant grant, DateTimeOffset now, CancellationToken ct)
    {
        var comparison = info.Kind == ReportKinds.BaselineComparison;
        if (comparison && (string.IsNullOrEmpty(r.SnapshotId) || string.IsNullOrEmpty(r.BaselineSnapshotId))) throw ReportException.Invalid("snapshot_required", "A baseline comparison needs snapshotId (current) and baselineSnapshotId.");
        if (!comparison && !string.IsNullOrEmpty(r.BaselineSnapshotId)) throw ReportException.Invalid("invalid_parameter", "baselineSnapshotId is only used by baselineComparison.");
        var current = await SnapshotAsync(r.SnapshotId, ct);
        var baseline = await SnapshotAsync(r.BaselineSnapshotId, ct);
        if (comparison && current!.Id == baseline!.Id) throw ReportException.Invalid("same_snapshot", "Choose two different snapshots.");
        // A named snapshot supplies the window and the cutoff; the job shows the values used.
        if (current is not null) return (new ReportParameters(current.WindowFrom, current.WindowTo, current.DataCutoff, current.PublicId, baseline?.Id, baseline?.PublicId, filters, grant), current.Id);
        if (r.From is not { } from || r.To is not { } to) throw ReportException.Invalid("window_required", "from and to are required.");
        if (to <= from) throw ReportException.Invalid("invalid_window", "to must be later than from.");
        var asOf = r.AsOf ?? now;
        if (asOf > now + ClockTolerance) throw ReportException.Invalid("cutoff_in_future", "asOf cannot be in the future.");
        // A caller's clock may run slightly ahead; the cutoff itself is never in the future.
        return (new ReportParameters(from.ToUniversalTime(), to.ToUniversalTime(), (asOf > now ? now : asOf).ToUniversalTime(), null, null, null, filters, grant), null);
    }

    private async Task<Snapshot?> SnapshotAsync(string? id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var snapshot = await new WorkQueries(db, clock).FindSnapshotAsync(id, ct) ?? throw new ReportException("not_found", 404, "The snapshot was not found.");
        return snapshot.Status == "ready" ? snapshot : throw new ReportException("snapshot_not_ready", 409, "The snapshot is not ready.");
    }

    public async Task<ReportJob?> FindAsync(string id, CancellationToken ct)
    {
        if (Guid.TryParse(id, out var guid)) return await db.ReportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == guid, ct);
        return id.StartsWith("rpt-", StringComparison.Ordinal) && long.TryParse(id.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? await db.ReportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Number == n, ct) : null;
    }
}

/// <summary>Generates one queued job. Safe to call again for the same job: a finished job is never regenerated.</summary>
public sealed class ReportJobProcessor(CoveDbContext db, ISiteContext site, ReportGenerator generator, IReportStore store, TimeProvider clock, CoveMetrics metrics, ILogger<ReportJobProcessor> log)
{
    public const long MaxBytes = 128L * 1024 * 1024;

    public async Task ProcessAsync(Guid jobId, CancellationToken ct)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        // Filtered by site: a message that names another site's job finds nothing.
        var job = await db.ReportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || job.Status is ReportStatus.Succeeded or ReportStatus.Failed) return;
        _started = Stopwatch.GetTimestamp(); // G4 metrics
        await Open(jobId).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ReportStatus.Running), ct);

        GeneratedReport report;
        try
        {
            var parameters = ReportParameters.Read(job);
            await EnsureStillGrantedAsync(siteId, job.RequestedBy, parameters.Grant, ct);
            await WaitForPublicationAsync(siteId, ct);
            report = await generator.GenerateAsync(job, parameters, ct);
            if (report.Content.LongLength > MaxBytes) throw new ReportException("report_too_large", 422, "The report exceeds the size limit. Narrow the window or the filters.");
        }
        catch (ReportException ex) { await FailAsync(jobId, ex.Code, ct); return; }
        catch (WorkflowException ex) { await FailAsync(jobId, ex.Code, ct); return; }

        db.ChangeTracker.Clear();
        var file = await store.SaveAsync(siteId, report.Content, ct);
        var metadata = JsonSerializer.Serialize(report.Metadata, Canonical.Json);
        bool won;
        try
        {
            won = await CloseAsync(jobId, "report.generated", new { job.Kind, job.Format, file.Sha256, bytes = file.Length, rows = report.RowCount }, (query, now) => query.ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, ReportStatus.Succeeded).SetProperty(j => j.ObjectRef, file.Reference).SetProperty(j => j.Sha256, file.Sha256).SetProperty(j => j.Length, file.Length)
                .SetProperty(j => j.RowCount, report.RowCount).SetProperty(j => j.MetadataJson, metadata).SetProperty(j => j.FinishedAt, now), ct), ct);
        }
        catch
        {
            // The outcome of the commit may be unknown: keep the file if the job did record it.
            if (!await db.ReportJobs.AsNoTracking().AnyAsync(j => j.Id == jobId && j.ObjectRef == file.Reference, CancellationToken.None)) await store.DeleteAsync(siteId, file.Reference, CancellationToken.None);
            throw;
        }
        // Another replica finished the job first: its file and digest stand.
        if (!won) await store.DeleteAsync(siteId, file.Reference, ct);
        else Finished(job.Kind, job.PublicId, ReportStatus.Succeeded, null);
    }

    /// <summary>
    /// An import that was being published at the report's cutoff shows its rows only when it ends. Once the inventory lock was held, everything
    /// known at the cutoff can be read, and whatever is published later carries a later time.
    /// </summary>
    private Task WaitForPublicationAsync(Guid siteId, CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockInventoryAsync(siteId, TimeSpan.FromMinutes(5), "An import of this site is still being published.", ct);
        await tx.CommitAsync(ct);
    });

    public async Task FailAsync(Guid jobId, string code, CancellationToken ct)
    {
        var closed = await CloseAsync(jobId, "report.failed", new { code },
            (query, now) => query.ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ReportStatus.Failed).SetProperty(j => j.FailureCode, code).SetProperty(j => j.FinishedAt, now), ct), ct);
        if (closed && await db.ReportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct) is { } job) Finished(job.Kind, job.PublicId, ReportStatus.Failed, code);
    }

    /// <summary>G4 metrics and logs: start of the generation in this process; null when a job is failed without one.</summary>
    private long? _started;

    private void Finished(string kind, string id, string status, string? code)
    {
        metrics.ReportFinished(kind, status, _started is { } started ? Stopwatch.GetElapsedTime(started) : null);
        log.LogInformation("Report {ReportId} ({Kind}) finished as {Status}. Failure code: {FailureCode}", id, kind, status, code ?? "none");
    }

    private IQueryable<ReportJob> Open(Guid jobId) => db.ReportJobs.Where(j => j.Id == jobId && (j.Status == ReportStatus.Queued || j.Status == ReportStatus.Running));

    /// <summary>Moves an open job to its final state together with the audit event. False when the job was already final.</summary>
    private async Task<bool> CloseAsync(Guid jobId, string action, object details, Func<IQueryable<ReportJob>, DateTimeOffset, Task<int>> update, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var now = clock.GetUtcNow();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await update(Open(jobId), now) == 0) return false;
            db.AuditEvents.Add(Audit.Event(site, now, action, "report", jobId.ToString(), null, details));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });
    }

    /// <summary>Authorization is checked again before generating: a revoked binding, role or export entitlement stops the job.</summary>
    private async Task EnsureStillGrantedAsync(Guid siteId, string requester, ReportGrant grant, CancellationToken ct)
    {
        var bindings = await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == siteId && grant.BindingIds.Contains(b.Id)).ToListAsync(ct);
        if (ReportAuthorization.Problem(await ReportAuthorization.StillHeldAsync(db, requester, bindings, ct), grant.Roles) is not null)
            throw new ReportException("authorization_changed", 403, "The requester is no longer authorized for this report.");
    }
}

public static class ReportingRegistration
{
    /// <summary>Registers report generation for the worker. Requires <c>AddCoveData</c>.</summary>
    public static IServiceCollection AddCoveReporting(this IServiceCollection services)
    {
        services.TryAddSingleton(sp => DirectoryReportStore.Open(sp.GetRequiredService<CoveOptions>(), sp));
        services.AddScoped<ReportGenerator>();
        services.AddScoped<ReportJobProcessor>();
        return services;
    }
}
