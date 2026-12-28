using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Turns due report schedules into report jobs. Any number of replicas may run it: a due run is claimed with a conditional
/// update, so one replica queues each report. Generation is the report consumer's work.
/// </summary>
public sealed class ReportScheduler(IServiceScopeFactory scopes, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger<ReportScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await scopes.DatabaseFitsAsync(stoppingToken); await TickAsync(stoppingToken); metrics.RoleSucceeded("report_scheduler", clock.GetUtcNow()); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Report scheduler pass failed: {Error}", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, options.Worker.SchedulerPollSeconds)), stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>One pass over every site. Returns the number of reports this replica queued.</summary>
    public async Task<int> TickAsync(CancellationToken ct)
    {
        List<Guid> siteIds;
        await using (var scope = scopes.CreateAsyncScope())
            siteIds = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var queued = 0;
        await SitePass.RunAsync(siteIds, log, ct, async siteId =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var site = scope.ServiceProvider.GetRequiredService<SiteContext>();
            site.Set(siteId, "scheduler", "system");
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            using var logScope = log.BeginScope(new Dictionary<string, object?> { ["site"] = await codes.GetAsync(db, siteId, ct) }); // G4 logs
            var schedules = new ReportSchedules(db, site, clock);
            foreach (var id in await schedules.DueAsync(ct))
            {
                // One broken schedule must not hold up the others.
                try { if (await schedules.ClaimAndQueueDueAsync(id, ct) is not null) queued++; }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning("Report schedule {ScheduleId} did not run: {Error}", id, ex.GetType().Name); }
                db.ChangeTracker.Clear();
            }
        });
        return queued;
    }
}
