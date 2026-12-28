using Cove.Data;
using Cove.Data.Queries;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Keeps the daily record of the headline server figure, so that a day without an import is present too. It runs every hour,
/// because a figure also changes when a test grows too old or a person changes the scope, and once in the last minute of the
/// UTC day, so that the row is the state at the end of that day. Any number of replicas may run it: a day has one row.
/// </summary>
public sealed class CapabilityRecorder(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CapabilityRecorder> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await scopes.DatabaseFitsAsync(stoppingToken); await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Recording the daily server figure failed: {Error}", ex.GetType().Name); }
            try { await Task.Delay(Wait(clock.GetUtcNow()), stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>An hour, or less when the last minute of the day comes first.</summary>
    public static TimeSpan Wait(DateTimeOffset now)
    {
        var hour = TimeSpan.FromHours(1);
        var left = TimeSpan.FromDays(1) - TimeSpan.FromMinutes(1) - now.UtcDateTime.TimeOfDay;
        return left > TimeSpan.Zero && left < hour ? left : hour;
    }

    /// <summary>One pass over every site. A site that fails does not keep the others from being recorded.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        List<Guid> siteIds;
        await using (var scope = scopes.CreateAsyncScope())
            siteIds = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        foreach (var siteId in siteIds)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "worker:capability", "system");
            try { await scope.ServiceProvider.GetRequiredService<CapabilityHistory>().RecordTodayAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning("The daily server figure of site {SiteId} was not recorded: {Error}", siteId, ex.GetType().Name); }
        }
    }
}
