using Cove.Data;

namespace Cove.Worker;

internal static class WorkerGate
{
    /// <summary>Returns when this version and the database fit together. Every worker role waits here before it does anything.</summary>
    public static async Task DatabaseFitsAsync(this IServiceScopeFactory scopes, CancellationToken ct, Action? waiting = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseVersion>().WaitAsync(ct, waiting);
    }
}

/// <summary>Work done for one site after the other.</summary>
internal static class SitePass
{
    /// <summary>
    /// A site that fails does not keep the others waiting. The pass still ends with an error then, so that it is not recorded as a success.
    /// </summary>
    public static async Task RunAsync(IEnumerable<Guid> siteIds, ILogger log, CancellationToken ct, Func<Guid, Task> work)
    {
        var failed = new List<Exception>();
        foreach (var siteId in siteIds)
        {
            try { await work(siteId); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("The pass for site {SiteId} failed: {Error}", siteId, ex.GetType().Name);
                failed.Add(ex);
            }
        }
        if (failed.Count > 0) throw new AggregateException("The pass failed for some sites.", failed);
    }
}
