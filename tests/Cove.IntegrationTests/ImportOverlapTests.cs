using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Api.Hosting;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Storage;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// Two workers with the same import: one was paused, its lease ended, and another took the job up. The first does not know. Nothing may be lost
/// or retired by that. And a job that was set aside can be put back.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ImportOverlapTests(CoveFixture fx)
{
    /// <summary>More than one chunk, so that some rows are staged when the reader is held.</summary>
    private const int Servers = 620;

    /// <summary>The real reader, held before the end of the file until the test lets it go on.</summary>
    private sealed class HeldAdapter(IFileAdapter inner, TaskCompletionSource reached, Task release) : IFileAdapter, IAdapterRegistry
    {
        public AdapterDescriptor Describe() => inner.Describe();
        public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => inner.ValidateConfig(config);
        public IReadOnlyList<AdapterDescriptor> List() => [Describe()];
        public ISourceAdapter? Find(string kind) => this;
        public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits, long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var row in inner.ReadAsync(content, manifest, limits, resumeAfterOffset, cancellationToken)) yield return row;
            reached.TrySetResult();
            await release;
        }
    }

    private sealed record Place(Guid Site, string Code, Guid Source);

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private async Task<Place> PlaceAsync()
    {
        var site = new Site { Code = "ov-" + Guid.NewGuid().ToString("N")[..8], Name = "Overlap test site", CreatedAt = DateTimeOffset.UtcNow };
        var source = new SourceInstance { Code = "cmdb", Name = "cmdb", AdapterKind = "cmdb.snapshot", Authoritative = true, PermittedEvidenceStates = "installed", CreatedAt = DateTimeOffset.UtcNow };
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            db.Sites.Add(site);
            await db.SaveChangesAsync();
        }
        await InAsync(site.Id, async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        return new Place(site.Id, site.Code, source.Id);
    }

    /// <summary>A complete list of servers. <paramref name="changed"/> of them carry a newer revision than the time before.</summary>
    private static byte[] Snapshot(string site, int servers, int changed) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = "cove.cmdb-snapshot/1",
        instance = "cmdb.example.test",
        exportedAt = "2026-12-01T05:30:00Z",
        complete = true,
        site,
        tables = new Dictionary<string, object[]>
        {
            ["cmdb_ci"] = [.. Enumerable.Range(0, servers).Select(i => (object)new { sys_id = i.ToString("x32", System.Globalization.CultureInfo.InvariantCulture), name = $"srv-{i:D4}", sys_class_name = "cmdb_ci_server", fqdn = $"srv-{i:D4}.example.test", ip_address = $"10.90.{i / 250}.{(i % 250) + 1}", sys_updated_on = i < changed ? "2026-11-22 09:00:00" : "2026-11-21 09:00:00", sys_mod_count = i < changed ? "2" : "1" })],
        },
    });

    /// <summary>A run that is waiting, without a job: the test's own processors work on it and no worker does.</summary>
    private Task<Guid> RunAsync(Place place, byte[] file) => InAsync(place.Site, async (sp, db) =>
    {
        var staged = await sp.GetRequiredService<IEvidenceStore>().StageAsync(place.Site, new MemoryStream(file), 64_000_000, default);
        var adapter = sp.GetRequiredService<IAdapterRegistry>().Find("cmdb.snapshot")!.Describe();
        var run = new ImportRun
        {
            SourceInstanceId = place.Source,
            Mode = "commit",
            Status = ImportStatus.Queued,
            AdapterKind = adapter.Kind,
            AdapterVersion = adapter.AdapterVersion,
            CompleteSnapshot = true,
            RequestedBy = "test",
            ManifestJson = JsonSerializer.Serialize(new FileManifest { SourceCode = "cmdb", Format = "json", CompleteSnapshot = true }, Canonical.Json),
            ContentDigest = staged.Sha256,
            ContentLength = staged.Length,
            StagedObjectRef = staged.Reference,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Add(run);
        await db.SaveChangesAsync();
        return run.Id;
    });

    private Task<bool> ProcessAsync(Place place, Guid run, IAdapterRegistry? adapters = null, Func<Task>? beforePublished = null) => InAsync(place.Site, async (sp, _) =>
    {
        var processor = adapters is null ? sp.GetRequiredService<ImportProcessor>() : ActivatorUtilities.CreateInstance<ImportProcessor>(sp, adapters);
        processor.BeforePublished = beforePublished;
        await processor.ProcessAsync(run, default);
        return true;
    });

    private Task<(string Status, int Total, int Accepted, int Duplicate, int Servers, int Retired, int Staged)> StateAsync(Place place, Guid run) => InAsync(place.Site, async (_, db) =>
    {
        var r = await db.ImportRuns.AsNoTracking().SingleAsync(x => x.Id == run);
        return (r.Status, r.Total, r.Accepted, r.Duplicate, await db.Assets.CountAsync(a => a.RetiredAt == null), await db.Assets.CountAsync(a => a.RetiredAt != null), await db.StagedRecords.CountAsync());
    });

    [Fact]
    public async Task A_worker_paused_while_reading_writes_nothing_after_another_one_took_the_import_over()
    {
        var place = await PlaceAsync();
        Assert.True(await ProcessAsync(place, await RunAsync(place, Snapshot(place.Code, Servers, 0))));
        var run = await RunAsync(place, Snapshot(place.Code, Servers, 10));

        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var paused = ProcessAsync(place, run, new HeldAdapter((IFileAdapter)fx.Factory.Services.GetRequiredService<IAdapterRegistry>().Find("cmdb.snapshot")!, reached, release.Task));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // The second worker starts over and is held at the same place; the first wakes up in the middle of that.
        var (second, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var taking = ProcessAsync(place, run, new HeldAdapter((IFileAdapter)fx.Factory.Services.GetRequiredService<IAdapterRegistry>().Find("cmdb.snapshot")!, second, go.Task));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(30));
        release.SetResult();
        await Assert.ThrowsAsync<ImportTakenOverException>(() => paused);
        go.SetResult();
        Assert.True(await taking);
        Assert.Equal((ImportStatus.Succeeded, Servers, 10, Servers - 10, Servers, 0, 0), await StateAsync(place, run));
    }

    [Fact]
    public async Task A_worker_that_takes_over_waits_for_a_publication_and_then_finds_it_done()
    {
        var place = await PlaceAsync();
        Assert.True(await ProcessAsync(place, await RunAsync(place, Snapshot(place.Code, 40, 0))));
        var run = await RunAsync(place, Snapshot(place.Code, 41, 10));

        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var publishing = ProcessAsync(place, run, beforePublished: async () => { reached.TrySetResult(); await release.Task; });
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var taking = ProcessAsync(place, run);
        await Task.Delay(1000);
        Assert.False(taking.IsCompleted);
        release.SetResult();
        Assert.True(await publishing);
        Assert.True(await taking);
        Assert.Equal((ImportStatus.Succeeded, 41, 11, 30, 41, 0, 0), await StateAsync(place, run));
        Assert.Equal(1, await InAsync(place.Site, (_, db) => db.AuditEvents.CountAsync(e => e.Action == "import.published" && e.ResourceId == run.ToString())));
    }

    [Fact]
    public async Task An_import_that_was_set_aside_goes_back_in_the_queue_by_its_number_and_is_then_done()
    {
        var place = await PlaceAsync();
        var run = await RunAsync(place, Snapshot(place.Code, 5, 0));
        var number = await InAsync(place.Site, async (sp, db) =>
        {
            await sp.GetRequiredService<ImportProcessor>().SetAsideAsync(run, default);
            db.Outbox.Add(new OutboxMessage { SiteId = place.Site, Topic = Topics.ImportRun, PayloadJson = JsonSerializer.Serialize(new ImportMessage(run), Canonical.Json), CreatedAt = DateTimeOffset.UtcNow, Attempts = 5, DeadAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return (await db.ImportRuns.AsNoTracking().SingleAsync(r => r.Id == run)).PublicId;
        });
        Task<int> RequeueAsync(params string[] args) => RequeueCommand.RunAsync(fx.Factory.Services, ["requeue", .. args], default);
        Assert.Equal(64, await RequeueAsync("--site", place.Code));
        Assert.Equal(64, await RequeueAsync("--site", place.Code, "--queue", "other"));
        Assert.Equal(66, await RequeueAsync("--site", "no-such-site", "--id", number));
        Assert.Equal(1, await RequeueAsync("--site", "west", "--id", number)); // not in that site
        Assert.Equal(1, await RequeueAsync("--site", place.Code, "--queue", "report"));
        var failed = await InAsync(place.Site, (_, db) => db.ImportRuns.AsNoTracking().SingleAsync(r => r.Id == run));
        Assert.Equal((ImportStatus.Failed, JobRequeue.Exhausted), (failed.Status, failed.FailureCode));
        Assert.Contains("requeue", failed.FailureMessage, StringComparison.Ordinal);

        Assert.Equal(0, await RequeueAsync("--site", place.Code, "--id", number));
        for (var i = 0; i < 100 && (await StateAsync(place, run)).Status != ImportStatus.Succeeded; i++) await Task.Delay(200);
        Assert.Equal((ImportStatus.Succeeded, 5, 5, 0, 5, 0, 0), await StateAsync(place, run));
        Assert.Equal(1, await InAsync(place.Site, (_, db) => db.AuditEvents.CountAsync(e => e.Action == "import.requeued" && e.ResourceId == run.ToString() && e.Actor == "command:requeue")));
        // It is done, so there is nothing to put back.
        Assert.Equal(1, await RequeueAsync("--site", place.Code, "--id", number));
    }

    [Fact]
    public async Task What_a_job_cannot_be_run_again_for_is_said()
    {
        var place = await PlaceAsync();
        var results = await InAsync(place.Site, async (sp, db) =>
        {
            Guid Dead(object payload, string topic) { var o = new OutboxMessage { SiteId = place.Site, Topic = topic, PayloadJson = JsonSerializer.Serialize(payload, Canonical.Json), CreatedAt = DateTimeOffset.UtcNow, Attempts = 5, DeadAt = DateTimeOffset.UtcNow }; db.Add(o); return o.Id; }
            ImportRun Failed(string code, string? file, string? pull) { var r = new ImportRun { SourceInstanceId = place.Source, Mode = "commit", Status = ImportStatus.Failed, FailureCode = code, AdapterKind = "cmdb.snapshot", AdapterVersion = "1", RequestedBy = "test", StagedObjectRef = file, PullKind = pull, CreatedAt = DateTimeOffset.UtcNow }; db.Add(r); return r; }
            Dead(new ImportMessage(Failed("no_acceptable_rows", "x", null).Id), Topics.ImportRun);
            Dead(new ImportMessage(Failed(JobRequeue.Exhausted, null, null).Id), Topics.ImportRun);
            Dead(new ImportMessage(Failed(JobRequeue.Exhausted, null, "incremental").Id), Topics.ImportRun);
            var waiting = Failed("x", null, "incremental");
            (waiting.Status, waiting.FailureCode) = (ImportStatus.Queued, null);
            Dead(new { }, Topics.ImportRun);
            var report = new ReportJob { Kind = "certificates", Format = "json", Status = "failed", FailureCode = JobRequeue.Exhausted, RequestedBy = "test", CreatedAt = DateTimeOffset.UtcNow, ParametersJson = "{}" };
            db.Add(report);
            // On a queue no worker reads, so only its state is looked at.
            var job = Dead(new Cove.Reporting.ReportMessage(report.Id), "test.no-worker");
            await db.SaveChangesAsync();
            var imports = await sp.GetRequiredService<JobRequeue>().RunAsync(null, Topics.ImportRun, default);
            Assert.Null(Assert.Single(await sp.GetRequiredService<JobRequeue>().RunAsync(job.ToString(), null, default)).Refusal);
            Assert.Equal("queued", (await db.ReportJobs.AsNoTracking().SingleAsync(j => j.Id == report.Id)).Status);
            return imports;
        });
        Assert.Collection(results.Select(r => r.Refusal), r => Assert.Contains("request the work again", r), r => Assert.Contains("send the file again", r), r => Assert.Contains("another run", r), r => Assert.Contains("does not exist", r));
    }
}
