using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Policy;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Starts due pull runs and expires lapsed exceptions and exclusions. Any number of replicas may run it:
/// a due source is claimed with an optimistic update, so one replica starts each run.
/// </summary>
public sealed class Scheduler(IServiceScopeFactory scopes, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger<Scheduler> log) : BackgroundService
{
    private readonly string _worker = Environment.MachineName + ":" + Guid.NewGuid().ToString("N")[..8];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await scopes.DatabaseFitsAsync(stoppingToken); await TickAsync(stoppingToken); metrics.RoleSucceeded("scheduler", clock.GetUtcNow()); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Scheduler pass failed: {Error}", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, options.Worker.SchedulerPollSeconds)), stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>One pass over every site. Returns the number of runs this replica started.</summary>
    public async Task<int> TickAsync(CancellationToken ct)
    {
        List<Guid> siteIds;
        await using (var scope = scopes.CreateAsyncScope())
            siteIds = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var started = 0;
        await SitePass.RunAsync(siteIds, log, ct, async siteId =>
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "scheduler", "system");
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            using var logScope = log.BeginScope(new Dictionary<string, object?> { ["site"] = await codes.GetAsync(db, siteId, ct) }); // G4 logs
            var now = clock.GetUtcNow();
            var due = await db.SourceInstances.AsNoTracking()
                .Where(s => !s.Paused && s.StoppedReason == null && s.ScheduleMinutes != null && s.NextRunAt != null && s.NextRunAt <= now && (s.LeaseUntil == null || s.LeaseUntil <= now))
                .Select(s => s.Id).ToListAsync(ct);
            var connectors = scope.ServiceProvider.GetRequiredService<ConnectorService>();
            Exception? broken = null;
            foreach (var id in due)
            {
                try { if (await connectors.ClaimAndQueueDueAsync(id, _worker, ct)) started++; }
                catch (WorkflowException ex) { log.LogInformation("Scheduled run for source {SourceId} not started: {Code}", id, ex.Code); }
                // One broken source must not hold up the others.
                catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning("Scheduled run for source {SourceId} failed to start: {Error}", id, ex.GetType().Name); broken = ex; }
                db.ChangeTracker.Clear();
            }
            await scope.ServiceProvider.GetRequiredService<WorkflowService>().ExpireDueAsync(ct);
            if (broken is not null) throw new InvalidOperationException("A scheduled run failed to start.", broken);
        });
        return started;
    }
}
