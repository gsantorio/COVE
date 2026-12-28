using Cove.Data;
using Cove.Data.Accounts;
using Cove.Data.Retention;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Runs the configured retention once an hour. Any number of replicas may run it: batches are serialized by the hold lock.
/// Without a legal hold register it deletes no data and says so once. Request keys past their end, files that no record names and old waits of the
/// sign-in are no data: they go in any case.
/// </summary>
public sealed class RetentionWorker(IServiceScopeFactory scopes, ILegalHoldRegister holds, CoveOptions options, TimeProvider clock, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Retention.Any && !holds.Available) log.LogWarning("Retention is configured, but this release has no legal hold register. Nothing is deleted.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await scopes.DatabaseFitsAsync(stoppingToken); await TickAsync(stoppingToken); }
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
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            await new SignInWaits(db, clock).ForgetOldAsync(ct); // here, because no site can see them
            siteIds = await db.Sites.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        }
        var deleted = 0;
        await SitePass.RunAsync(siteIds, log, ct, async siteId =>
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "worker:retention", "system");
            var purge = scope.ServiceProvider.GetRequiredService<RetentionPurge>();
            deleted += await purge.ExpiredRequestKeysAsync(ct);
            deleted += await purge.LeftoverFilesAsync(ct);
            if (options.Retention.Any && holds.Available) deleted += await purge.RunAsync(ct);
        });
        return deleted;
    }
}
