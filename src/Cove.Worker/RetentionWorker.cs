using Cove.Data;
using Cove.Data.Retention;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Runs the configured retention once an hour. Any number of replicas may run it: batches are serialized by the hold lock.
/// Without a legal hold register it deletes nothing and says so once.
/// </summary>
public sealed class RetentionWorker(IServiceScopeFactory scopes, ILegalHoldRegister holds, CoveOptions options, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Retention.Any) return;
        if (!holds.Available)
        {
            log.LogWarning("Retention is configured, but this release has no legal hold register. Nothing is deleted.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Retention pass failed: {Error}", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>One pass over every site. Returns the number of records deleted.</summary>
    public async Task<int> TickAsync(CancellationToken ct)
    {
        List<Guid> siteIds;
        await using (var scope = scopes.CreateAsyncScope())
            siteIds = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var deleted = 0;
        foreach (var siteId in siteIds)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "worker:retention", "system");
            deleted += await scope.ServiceProvider.GetRequiredService<RetentionPurge>().RunAsync(ct);
        }
        return deleted;
    }
}
