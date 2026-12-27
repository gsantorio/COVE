using System.Collections.Concurrent;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.IntegrationTests;

/// <summary>The job queue in the database: who gets a job, what happens when it fails, and what happens when its worker dies.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class QueueTests(CoveFixture fx)
{
    private sealed record TestMessage(Guid WorkId);

    /// <summary>A consumer of a queue of its own, so the fixture's workers and other tests do not touch these jobs.</summary>
    private sealed class TestConsumer(CoveFixture fx, string topic, JobQueue queue, Func<IServiceProvider, Guid, CancellationToken, Task> work, int attempts = 5)
        : QueueConsumer<TestMessage>("t" + topic, topic, fx.Factory.Services.GetRequiredService<IServiceScopeFactory>(), queue, new CoveOptions { Worker = { MaxDeliveryAttempts = attempts, OutboxPollMilliseconds = 50 } },
            TimeProvider.System, fx.Factory.Services.GetRequiredService<CoveMetrics>(), fx.Factory.Services.GetRequiredService<SiteCodes>(), NullLogger.Instance)
    {
        public ConcurrentQueue<Guid> Isolated { get; } = new();
        protected override Guid WorkId(TestMessage message) => message.WorkId;
        protected override Task WorkAsync(IServiceProvider services, Guid workId, CancellationToken ct) => work(services, workId, ct);
        protected override Task IsolateAsync(IServiceProvider services, Guid workId, CancellationToken ct) { Isolated.Enqueue(workId); return Task.CompletedTask; }
    }

    private readonly string _topic = "test." + Guid.NewGuid().ToString("N")[..12];

    private JobQueue Queue(double leaseSeconds = 60) => new(fx.Factory.Services.GetRequiredService<IServiceScopeFactory>()) { Lease = TimeSpan.FromSeconds(leaseSeconds) };

    private async Task<T> DbAsync<T>(Func<CoveDbContext, Task<T>> work, string site = "west")
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == site).Select(s => s.Id).SingleAsync(), "test", "system");
        return await work(db);
    }

    private Task<Guid> SiteAsync(string code = "west") => DbAsync(db => db.Sites.Where(s => s.Code == code).Select(s => s.Id).SingleAsync());

    private async Task<List<Guid>> AddAsync(int count = 1, string site = "west")
    {
        var siteId = await SiteAsync(site);
        return await DbAsync(async db =>
        {
            var rows = Enumerable.Range(0, count).Select(i => new OutboxMessage { SiteId = siteId, Topic = _topic, PayloadJson = JsonSerializer.Serialize(new { workId = Guid.NewGuid() }), CreatedAt = DateTimeOffset.UtcNow.AddMilliseconds(i) }).ToList();
            db.Outbox.AddRange(rows);
            await db.SaveChangesAsync();
            return rows.Select(r => r.Id).ToList();
        }, site);
    }

    private Task<OutboxMessage> RowAsync(Guid id, string site = "west") => DbAsync(db => db.Outbox.AsNoTracking().SingleAsync(o => o.Id == id), site);
    private Task DueNowAsync(Guid id) => DbAsync(db => db.Outbox.Where(o => o.Id == id).ExecuteUpdateAsync(u => u.SetProperty(o => o.NextAttemptAt, (DateTimeOffset?)null)));

    [Fact]
    public async Task Many_workers_share_the_jobs_and_none_is_handed_out_twice()
    {
        var ids = await AddAsync(60);
        var got = new ConcurrentBag<Guid>();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            var queue = Queue();
            while (await queue.ClaimAsync(_topic, default) is { } job) got.Add(job.Id);
        }));
        Assert.Equal(ids.Order(), got.Order());
        Assert.True(await DbAsync(db => db.Outbox.Where(o => o.Topic == _topic).AllAsync(o => o.Attempts == 1 && o.LeasedBy != null && o.LeaseUntil != null)));
    }

    [Fact]
    public async Task The_oldest_due_job_runs_first_in_its_own_site_and_is_marked_done()
    {
        var first = (await AddAsync(1, "west"))[0];
        var second = (await AddAsync(1, "east"))[0];
        var (west, east) = (await SiteAsync("west"), await SiteAsync("east"));
        var seen = new List<(Guid? Site, int Others)>();
        var consumer = new TestConsumer(fx, _topic, Queue(), async (sp, _, ct) =>
        {
            var site = sp.GetRequiredService<ISiteContext>().SiteId;
            // The database is bound to the job's site too, not only the ORM.
            var others = (await sp.GetRequiredService<CoveDbContext>().Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM \"SourceInstances\" WHERE \"SiteId\" <> {site}").ToListAsync(ct)).Single();
            seen.Add((site, others));
        });
        Assert.True(await consumer.RunNextAsync(default));
        Assert.NotNull((await RowAsync(first)).DoneAt);
        Assert.Null((await RowAsync(second, "east")).DoneAt);
        Assert.True(await consumer.RunNextAsync(default));
        Assert.False(await consumer.RunNextAsync(default));
        Assert.Equal([(west, 0), (east, 0)], seen);
        var row = await RowAsync(first);
        Assert.Equal((1, null, null, null), (row.Attempts, row.LeasedBy, row.LeaseUntil, row.DeadAt));
    }

    [Fact]
    public async Task A_failing_job_waits_longer_each_time_and_is_set_aside_after_the_last_attempt()
    {
        var id = (await AddAsync())[0];
        var runs = 0;
        var consumer = new TestConsumer(fx, _topic, Queue(), (_, _, _) => { runs++; throw new FormatException("holds example data"); }, attempts: 3);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.True(await consumer.RunNextAsync(default));
            var row = await RowAsync(id);
            // Only the type of the error is kept. Its message can hold data.
            Assert.Equal((attempt, "FormatException", null, null), (row.Attempts, row.LastError, row.DeadAt, row.LeasedBy));
            var wait = row.NextAttemptAt!.Value - DateTimeOffset.UtcNow;
            var least = 5 * Math.Pow(4, attempt - 1);
            Assert.InRange(wait.TotalSeconds, least - 2, least * 1.25 + 2);
            await DueNowAsync(id);
        }
        Assert.Empty(consumer.Isolated);
        Assert.True(await consumer.RunNextAsync(default));
        var dead = await RowAsync(id);
        Assert.NotNull(dead.DeadAt);
        Assert.Equal((3, 3, null), (runs, dead.Attempts, dead.DoneAt));
        Assert.Single(consumer.Isolated);
        // It is on record and nobody takes it again.
        Assert.False(await consumer.RunNextAsync(default));
    }

    [Fact]
    public async Task A_job_that_waits_for_its_next_attempt_is_not_handed_out_and_does_not_hold_up_others()
    {
        var ids = await AddAsync(2);
        await DbAsync(db => db.Outbox.Where(o => o.Id == ids[0]).ExecuteUpdateAsync(u => u.SetProperty(o => o.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(5))));
        Assert.Equal(ids[1], (await Queue().ClaimAsync(_topic, default))!.Id);
        Assert.Null(await Queue().ClaimAsync(_topic, default));
    }

    [Fact]
    public async Task The_job_of_a_worker_that_died_is_taken_up_when_its_lease_ends_and_the_dead_worker_can_change_nothing()
    {
        var id = (await AddAsync())[0];
        var died = Queue(1);
        var lost = (await died.ClaimAsync(_topic, default))!;
        Assert.Null(await Queue().ClaimAsync(_topic, default));
        await Task.Delay(1200);
        var taken = (await Queue().ClaimAsync(_topic, default))!;
        Assert.Equal((id, 2), (taken.Id, taken.Attempt));
        Assert.False(await died.ExtendAsync(lost, default));
        Assert.False(await died.DoneAsync(lost, default));
        Assert.False(await died.RetryAsync(lost, "x", default));
        Assert.False(await died.DeadAsync(lost, "x", default));
        Assert.Null((await RowAsync(id)).DoneAt);
        Assert.True(await Queue().DoneAsync(taken, default));
    }

    [Fact]
    public async Task A_job_that_kills_every_worker_is_set_aside_without_running_again()
    {
        var id = (await AddAsync())[0];
        for (var i = 0; i < 2; i++) { Assert.NotNull(await Queue(0.05).ClaimAsync(_topic, default)); await Task.Delay(100); }
        var ran = false;
        var consumer = new TestConsumer(fx, _topic, Queue(), (_, _, _) => { ran = true; return Task.CompletedTask; }, attempts: 2);
        Assert.True(await consumer.RunNextAsync(default));
        Assert.False(ran);
        Assert.Single(consumer.Isolated);
        Assert.NotNull((await RowAsync(id)).DeadAt);
    }

    [Fact]
    public async Task A_job_longer_than_its_lease_keeps_it_and_runs_once()
    {
        var id = (await AddAsync())[0];
        var runs = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new TestConsumer(fx, _topic, Queue(1), async (_, _, ct) => { runs++; started.TrySetResult(); await Task.Delay(3000, ct); });
        var running = consumer.RunNextAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10)); // or the others here could be the first to ask
        while (!running.IsCompleted) { Assert.Null(await Queue().ClaimAsync(_topic, default)); await Task.Delay(100); }
        Assert.True(await running);
        var row = await RowAsync(id);
        Assert.NotNull(row.DoneAt);
        Assert.Equal((1, 1), (runs, row.Attempts));
    }

    [Fact]
    public async Task A_worker_that_lost_its_lease_stops_the_work()
    {
        var id = (await AddAsync())[0];
        var stopped = false;
        var consumer = new TestConsumer(fx, _topic, Queue(1), async (_, _, ct) =>
        {
            await DbAsync(db => db.Outbox.Where(o => o.Id == id).ExecuteUpdateAsync(u => u.SetProperty(o => o.LeasedBy, Guid.NewGuid())));
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { stopped = true; throw; }
        });
        Assert.True(await consumer.RunNextAsync(default));
        Assert.True(stopped);
        Assert.Null((await RowAsync(id)).DoneAt);
    }

    [Fact]
    public async Task A_worker_whose_renewals_hang_stops_the_work_when_the_lease_ends()
    {
        var id = (await AddAsync())[0];
        await using var admin = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await admin.OpenAsync();
        TimeSpan? stopped = null;
        var consumer = new TestConsumer(fx, _topic, Queue(1), async (_, _, ct) =>
        {
            // Somebody holds the row, so a renewal neither works nor fails.
            await using var tx = await admin.BeginTransactionAsync(CancellationToken.None);
            await using (var hold = new Npgsql.NpgsqlCommand("SELECT 1 FROM \"Outbox\" WHERE \"Id\" = @id FOR UPDATE", admin, tx) { Parameters = { new("id", id) } }) await hold.ExecuteNonQueryAsync(CancellationToken.None);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); }
            finally { stopped = System.Diagnostics.Stopwatch.GetElapsedTime(started); }
        });
        Assert.True(await consumer.RunNextAsync(default));
        Assert.InRange(stopped!.Value.TotalSeconds, 0, 3);
        Assert.Null((await RowAsync(id)).DoneAt);
        // The renewal that hung can still have gone through when the row was free again; the lease then ends a second later.
        ClaimedJob? next = null;
        for (var i = 0; i < 50 && next is null; i++) { await Task.Delay(100); next = await Queue().ClaimAsync(_topic, default); }
        Assert.Equal(2, next!.Attempt);
    }

    [Fact]
    public async Task A_worker_that_lost_its_last_attempt_does_not_say_that_the_work_failed()
    {
        var id = (await AddAsync())[0];
        var consumer = new TestConsumer(fx, _topic, Queue(), async (_, _, _) =>
        {
            await DbAsync(db => db.Outbox.Where(o => o.Id == id).ExecuteUpdateAsync(u => u.SetProperty(o => o.LeasedBy, Guid.NewGuid())));
            throw new FormatException();
        }, attempts: 1);
        Assert.True(await consumer.RunNextAsync(default));
        Assert.Empty(consumer.Isolated);
        Assert.Null((await RowAsync(id)).DeadAt);
    }

    [Fact]
    public void Five_attempts_outlast_an_ordinary_interruption()
    {
        Assert.InRange(Enumerable.Range(1, 4).Sum(a => JobQueue.Backoff(a).TotalSeconds), 425, 425 * 1.25);
        Assert.InRange(JobQueue.Backoff(50).TotalSeconds, 600, 750);
    }

    [Fact]
    public async Task A_worker_told_to_stop_gives_the_job_and_the_attempt_back()
    {
        var id = (await AddAsync())[0];
        using var stop = new CancellationTokenSource();
        var consumer = new TestConsumer(fx, _topic, Queue(), async (_, _, ct) => { await stop.CancelAsync(); await Task.Delay(TimeSpan.FromSeconds(30), ct); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consumer.RunNextAsync(stop.Token));
        var row = await RowAsync(id);
        Assert.Equal((0, null, null, null), (row.Attempts, row.LeasedBy, row.LastError, row.DeadAt));
        Assert.Equal(id, (await Queue().ClaimAsync(_topic, default))!.Id);
    }

    [Fact]
    public async Task Work_committed_by_a_worker_that_died_before_saying_so_is_not_done_again()
    {
        var id = (await AddAsync())[0];
        var runs = 0;
        var consumer = new TestConsumer(fx, _topic, Queue(), (_, _, _) => { runs++; return Task.CompletedTask; }) { BeforeAck = _ => throw new IOException("the worker dies here") };
        Assert.True(await consumer.RunNextAsync(default));
        Assert.Null((await RowAsync(id)).DoneAt);
        await DueNowAsync(id);
        consumer.BeforeAck = null;
        Assert.True(await consumer.RunNextAsync(default));
        Assert.NotNull((await RowAsync(id)).DoneAt);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_running_worker_starts_a_new_job_within_a_second()
    {
        var started = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var consumer = new TestConsumer(fx, _topic, Queue(), (_, _, _) => { started.TrySetResult(DateTimeOffset.UtcNow); return Task.CompletedTask; });
        await consumer.StartAsync(default);
        await Task.Delay(300);
        await AddAsync();
        var added = DateTimeOffset.UtcNow;
        var at = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange((at - added).TotalSeconds, -1, 1);
        await consumer.StopAsync(default);
    }

    [Fact]
    public async Task Finished_jobs_are_removed_with_their_inbox_rows_after_their_time_and_open_ones_never()
    {
        var ids = await AddAsync(5);
        await DbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var rows = await db.Outbox.Where(o => o.Topic == _topic).OrderBy(o => o.CreatedAt).ToListAsync();
            rows[0].DoneAt = now.AddDays(-8);
            rows[1].DoneAt = now.AddDays(-6);
            rows[2].DeadAt = now.AddDays(-91);
            rows[3].DeadAt = now.AddDays(-89);
            rows[4].CreatedAt = now.AddDays(-400);
            db.Inbox.AddRange(ids.Select(id => new InboxMessage { Consumer = "t" + _topic, MessageId = id, ProcessedAt = now }));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(2, await Queue().CleanAsync(_topic, "t" + _topic, default));
        Guid[] kept = [ids[1], ids[3], ids[4]];
        Assert.Equal(kept.Order(), (await DbAsync(db => db.Outbox.Where(o => o.Topic == _topic).Select(o => o.Id).ToListAsync())).Order());
        Assert.Equal(kept.Order(), (await DbAsync(db => db.Inbox.Where(i => ids.Contains(i.MessageId)).Select(i => i.MessageId).ToListAsync())).Order());
    }
}
