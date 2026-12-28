using System.Diagnostics;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Works on one job of its kind at a time. A job counts as done only after its database commit. A failure waits longer each time, and
/// after the last allowed attempt the job is set aside: marked dead, counted, and its run or report says that it failed.
/// </summary>
public abstract class QueueConsumer<TMessage>(string name, string topic, IServiceScopeFactory scopes, JobQueue queue, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger log) : BackgroundService where TMessage : class
{
    private static readonly TimeSpan CleanEvery = TimeSpan.FromHours(1);

    /// <summary>Test hook: invoked after the database commit and before the job is marked done.</summary>
    public Func<Guid, Task>? BeforeAck { get; set; }

    protected abstract Guid WorkId(TMessage message);
    /// <summary>Does the work, in a scope bound to the job's site.</summary>
    protected abstract Task WorkAsync(IServiceProvider services, Guid workId, CancellationToken ct);
    /// <summary>Records that the work will not be tried again, in a scope bound to the job's site.</summary>
    protected abstract Task IsolateAsync(IServiceProvider services, Guid workId, CancellationToken ct);

    /// <summary>Applies one job once per (consumer, message): the inbox makes a job that runs again a no-op. The site is the one the server wrote on the job.</summary>
    public async Task ProcessAsync(Guid messageId, Guid siteId, Guid workId, CancellationToken ct)
    {
        await using var scope = SiteScope(siteId);
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        using var logScope = log.BeginScope(new Dictionary<string, object?> { ["site"] = await codes.GetAsync(db, siteId, ct), ["runId"] = workId }); // G4 logs
        if (await db.Inbox.AnyAsync(i => i.Consumer == name && i.MessageId == messageId, ct)) return;
        await WorkAsync(scope.ServiceProvider, workId, ct);
        db.ChangeTracker.Clear();
        db.Inbox.Add(new InboxMessage { Consumer = name, MessageId = messageId, ProcessedAt = clock.GetUtcNow() });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { /* another replica recorded the same message; the work itself is idempotent */ }
    }

    private AsyncServiceScope SiteScope(Guid siteId)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "worker:" + name, "system");
        return scope;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long? cleaned = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await scopes.DatabaseFitsAsync(stoppingToken, () => metrics.ConsumerConnected(name, false));
                var worked = await RunNextAsync(stoppingToken);
                if (worked) continue;
                if (cleaned is not { } at || clock.GetElapsedTime(at) >= CleanEvery)
                {
                    await queue.CleanAsync(topic, name, stoppingToken);
                    cleaned = clock.GetTimestamp();
                }
                await Task.Delay(options.Worker.OutboxPollMilliseconds, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                metrics.ConsumerConnected(name, false);
                log.LogWarning("The {Consumer} queue cannot be read: {Error}", name, ex.GetType().Name);
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); } catch (OperationCanceledException) { }
            }
        }
        metrics.ConsumerConnected(name, false);
    }

    /// <summary>Takes the oldest job that is due and works on it. False when there is none.</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        var asked = Stopwatch.GetTimestamp();
        var job = await queue.ClaimAsync(topic, ct);
        Alive();
        if (job is null) return false;
        await HandleAsync(job, asked, ct);
        return true;
    }

    private void Alive()
    {
        metrics.ConsumerConnected(name, true);
        metrics.RoleSucceeded(name, clock.GetUtcNow());
    }

    private async Task HandleAsync(ClaimedJob job, long asked, CancellationToken stopping)
    {
        // One trace per job; the scope carries through retries and errors.
        using var trace = new Activity("cove." + name).Start();
        var logFields = new Dictionary<string, object?> { ["messageId"] = job.Id, ["site"] = codes.Known(job.SiteId) ?? job.SiteId.ToString() };
        using var logScope = log.BeginScope(logFields);
        // The workers that had it before died without a word. Running it once more could go on for ever.
        if (job.Attempt > options.Worker.MaxDeliveryAttempts) { await SetAsideAsync(job, "WorkerLost", stopping); return; }

        using var work = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using var finished = new CancellationTokenSource();
        // The work ends with the lease by itself. It does not depend on a renewal that can hang or a loop that can be late.
        LeaseFrom(asked, work);
        var renewing = RenewAsync(job, work, finished.Token);
        string? failure = null;
        try
        {
            var message = JsonSerializer.Deserialize<TMessage>(job.PayloadJson, Canonical.Json) ?? throw new JsonException("Empty message.");
            logFields["runId"] = WorkId(message);
            await ProcessAsync(job.Id, job.SiteId, WorkId(message), work.Token);
            if (BeforeAck is not null) await BeforeAck(WorkId(message));
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (stopping.IsCancellationRequested)
            {
                using var brief = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await queue.GiveBackAsync(job, brief.Token); }
                catch (Exception ex) { log.LogWarning("The job could not be given back; it is taken up when its lease ends: {Error}", ex.GetType().Name); }
                stopping.ThrowIfCancellationRequested();
            }
            log.LogWarning("The lease of the job was lost. Another worker takes it up.");
            return;
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name;
            log.LogError("The {Consumer} job {MessageId} failed on attempt {Attempt}: {Error}", name, job.Id, job.Attempt, failure);
        }
        finally
        {
            await finished.CancelAsync();
            await renewing;
        }

        // When one of these fails the lease ends by itself and the job is taken up again.
        if (failure is null) await queue.DoneAsync(job, stopping);
        else if (job.Attempt >= options.Worker.MaxDeliveryAttempts) await SetAsideAsync(job, failure, stopping);
        else if (await queue.RetryAsync(job, failure, stopping)) metrics.DeliveryRetried(name);
    }

    private async Task SetAsideAsync(ClaimedJob job, string error, CancellationToken ct)
    {
        // A worker that lost the job must not say that the work failed: another one may be doing it.
        if (!await queue.ExtendAsync(job, ct)) { log.LogWarning("The lease of the job was lost. Another worker takes it up."); return; }
        TMessage? message = null;
        try { message = JsonSerializer.Deserialize<TMessage>(job.PayloadJson, Canonical.Json); }
        catch (JsonException) { log.LogError("The job {MessageId} cannot be read, so no run or report is marked.", job.Id); }
        if (message is not null)
        {
            await using var scope = SiteScope(job.SiteId);
            await IsolateAsync(scope.ServiceProvider, WorkId(message), ct);
        }
        if (await queue.DeadAsync(job, error, ct)) metrics.DeliveryIsolated(name);
    }

    /// <summary>Stops the work when the lease ends, counted from when it was asked for: the database gave it no earlier than that.</summary>
    private void LeaseFrom(long asked, CancellationTokenSource work)
    {
        var left = queue.Lease - Stopwatch.GetElapsedTime(asked);
        work.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
    }

    /// <summary>Keeps the lease while the job runs, and stops the work at once when somebody else holds it.</summary>
    private async Task RenewAsync(ClaimedJob job, CancellationTokenSource work, CancellationToken finished)
    {
        try
        {
            while (true)
            {
                await Task.Delay(queue.Lease / 3, finished);
                var asked = Stopwatch.GetTimestamp();
                // A renewal that hangs is given up early enough for another try before the lease ends.
                using var brief = CancellationTokenSource.CreateLinkedTokenSource(finished);
                brief.CancelAfter(queue.Lease / 6);
                try
                {
                    if (!await queue.ExtendAsync(job, brief.Token)) { await work.CancelAsync(); return; }
                    LeaseFrom(asked, work);
                    Alive();
                }
                catch (Exception ex) when (!finished.IsCancellationRequested)
                {
                    log.LogWarning("The lease of the job could not be renewed: {Error}", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
