using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Worker;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.IntegrationTests;

/// <summary>What has to hold when COVE runs as two or more processes on one database, on one machine or on several.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class SeveralProcessesTests(CoveFixture fx)
{
    private static readonly Uri Address = new("https://alerts.example.test/hook");

    /// <summary>The address that alerts go to. Counts each thing that arrives.</summary>
    private sealed class Receiver : HttpMessageHandler
    {
        public ConcurrentQueue<string> Keys { get; } = new();
        public Func<Task>? Before { get; set; }
        public Func<Task>? After { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var items = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.GetProperty("items");
            if (Before is not null) await Before();
            ct.ThrowIfCancellationRequested();
            foreach (var item in items.EnumerateArray()) Keys.Enqueue(item.GetProperty("key").GetString()!);
            await Task.Delay(20, ct); // time for the other one to come in between
            if (After is not null) await After();
            ct.ThrowIfCancellationRequested();
            return new(HttpStatusCode.NoContent);
        }
    }

    private static Notifier Worker(WebApplicationFactory<Program> host, Receiver to) =>
        new(host.Services.GetRequiredService<IServiceScopeFactory>(), new CoveOptions(), TimeProvider.System, NullLogger<Notifier>.Instance, to);

    /// <summary>Connections that were stopped: each is one thing to send.</summary>
    private static Task<int> TroubleAsync(Installation cove, int count) => cove.InSiteAsync("head-office", db =>
    {
        for (var i = 0; i < count; i++)
        {
            var code = "stopped-" + Guid.NewGuid().ToString("N")[..12];
            db.SourceInstances.Add(new SourceInstance { Code = code, Name = code, AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", StoppedReason = "test", CreatedAt = DateTimeOffset.UtcNow });
        }
        return db.SaveChangesAsync();
    });

    private static async Task DrainAsync(params Notifier[] workers)
    {
        for (var i = 0; i < 10; i++) foreach (var worker in workers) await worker.TickAsync(Address, default);
    }

    [Fact]
    public async Task Two_workers_send_each_alert_once()
    {
        await using var cove = await Installation.StartAsync(fx);
        await cove.SetUpAsync();
        var to = new Receiver();
        using var one = Worker(cove.Factory, to);
        using var two = Worker(cove.StartHost(), to);
        for (var round = 1; round <= 25; round++)
        {
            await TroubleAsync(cove, 3);
            await Task.WhenAll(one.TickAsync(Address, default), two.TickAsync(Address, default));
        }
        await DrainAsync(one, two);
        Assert.Equal(75, to.Keys.Count);
        Assert.Equal(75, to.Keys.Distinct().Count());
        Assert.Equal(75, await cove.InSiteAsync("head-office", db => db.AuditEvents.CountAsync(e => e.Action == "notification.sent")));
    }

    [Fact]
    public async Task A_worker_that_dies_loses_no_alert_and_only_one_that_dies_between_sending_and_recording_repeats_it()
    {
        await using var cove = await Installation.StartAsync(fx);
        await cove.SetUpAsync();
        var second = cove.StartHost();
        var to = new Receiver();
        using var other = Worker(second, to);

        // Before it arrived: the other one sends it, once.
        await TroubleAsync(cove, 2);
        using (var dies = new CancellationTokenSource())
        {
            var early = new Receiver { Before = dies.CancelAsync };
            using var worker = Worker(cove.Factory, early);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.TickAsync(Address, dies.Token));
            Assert.Empty(early.Keys);
        }
        await DrainAsync(other);
        Assert.Equal((2, 2), (to.Keys.Count, to.Keys.Distinct().Count()));

        // It arrived, and then only the worker's connection broke: it records it on a new one and does not send again.
        to.Keys.Clear();
        await TroubleAsync(cove, 2);
        var broke = new Receiver
        {
            After = () => cove.SqlAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{cove.Database}' AND state = 'idle in transaction'"),
        };
        using (var worker = Worker(cove.Factory, broke)) Assert.Equal(2, await worker.TickAsync(Address, default));
        await DrainAsync(other);
        Assert.Equal((2, 0), (broke.Keys.Count, to.Keys.Count));

        // It arrived, and the worker died before it wrote that down: the same things come once more, with the same keys.
        await TroubleAsync(cove, 2);
        using (var dies = new CancellationTokenSource())
        {
            var late = new Receiver { After = dies.CancelAsync };
            using var worker = Worker(cove.Factory, late);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.TickAsync(Address, dies.Token));
            await DrainAsync(other);
            Assert.Equal(2, late.Keys.Count);
            Assert.Equal(late.Keys.Order(), to.Keys.Order());
        }
    }

    [Fact]
    public async Task The_limit_for_an_address_counts_the_attempts_at_every_machine_together()
    {
        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__Limits__SignInsPerMinute"] = "5" });
        await cove.SetUpAsync(); // the first of the five
        var machines = new[] { cove.Factory, cove.StartHost(), cove.StartHost() };
        for (var i = 0; i < 4; i++) await cove.Open(machines[i % 3]).RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "x" + i, password = "x" });
        foreach (var machine in machines)
            Assert.Equal("rate_limited", await cove.Open(machine).RefusedAsync(429, HttpMethod.Post, "/auth/password", new { username = "y", password = "x" }));
        cove.Time.Ahead += TimeSpan.FromSeconds(61);
        await cove.Open(cove.StartHost()).RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "z", password = "x" });
    }

    [Fact]
    public async Task Replicas_that_start_together_on_an_empty_key_ring_make_one_key()
    {
        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__Identity__SessionKeyRing"] = "Database", ["Cove__Identity__SessionKeyRingPath"] = "" });
        await cove.SqlAsync("DELETE FROM \"ProtectionKeys\"");
        var replicas = Enumerable.Range(0, 6).Select(_ =>
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddCoveData(cove.Options);
            services.AddDataProtection().SetApplicationName("cove");
            services.AddOptions<KeyManagementOptions>().Configure<IServiceScopeFactory>((o, scopes) => o.XmlRepository = new DatabaseKeyRing(scopes));
            return services.BuildServiceProvider();
        }).ToList();
        await Task.WhenAll(replicas.Select(r => Task.Run(() => DatabaseKeyRing.PrepareAsync(r, NullLogger.Instance, default))));
        Assert.Equal(1, await cove.InSiteAsync(null, db => db.ProtectionKeys.CountAsync()));
        foreach (var replica in replicas) await replica.DisposeAsync();
    }

    // ---------- Versions ----------

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue($"{logLevel}: {formatter(state, exception)}");
        public void Dispose() { }
    }

    private static async Task<(int Status, JsonElement Body)> ReadyAsync(HttpClient http)
    {
        var response = await http.GetAsync("/health/ready");
        return ((int)response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
    }

    private static async Task<JsonElement> UntilAsync(HttpClient http, int status)
    {
        for (var i = 0; ; i++)
        {
            var (now, body) = await ReadyAsync(http);
            if (now == status) return body;
            Assert.True(i < 60, $"Still {now}: {body}");
            await Task.Delay(250);
        }
    }

    [Theory]
    [InlineData("newer")]
    [InlineData("older")]
    public async Task A_version_that_does_not_fit_the_database_is_not_ready_and_takes_no_job_until_it_fits(string database)
    {
        var lines = new Lines();
        Func<CoveOptions>? worker = null;
        await using var cove = await Installation.StartAsync(fx, services: s => { s.AddSingleton<ILoggerProvider>(lines); if (worker is not null) s.AddCoveWorker(worker()); });
        await cove.SetUpAsync();
        worker = () => cove.Options;
        var host = cove.StartHost();
        using var api = cove.Open(host).Http;
        using var monitoring = new HttpClient { BaseAddress = new Uri($"http://localhost:{host.Services.GetRequiredService<MonitoringServer>().Port}") };
        Assert.Equal(JsonValueKind.Null, (await UntilAsync(api, 200)).GetProperty("reason").ValueKind);
        await UntilAsync(monitoring, 200);

        const string Newer = "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20991231000000_FromALaterVersion', '10.0.0')", NoLonger = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '2099%'";
        const string Older = "CREATE TABLE public.aside AS SELECT * FROM \"__EFMigrationsHistory\" ORDER BY 1 DESC LIMIT 1; DELETE FROM \"__EFMigrationsHistory\" h USING public.aside a WHERE a.\"MigrationId\" = h.\"MigrationId\"";
        const string Updated = "INSERT INTO \"__EFMigrationsHistory\" SELECT * FROM public.aside; DROP TABLE public.aside";
        await cove.SqlAsync(database == "newer" ? Newer : Older);
        var expected = database == "newer" ? "This version of COVE is older than the database. Update COVE on this machine." : "The database is older than this version of COVE. Update the database.";
        var body = await UntilAsync(api, 503);
        Assert.Equal((expected, true, database == "older"), (body.GetProperty("reason").GetString(), body.GetProperty("database").GetBoolean(), body.GetProperty("migrationsPending").GetBoolean()));
        body = await UntilAsync(monitoring, 503);
        Assert.Equal((expected, database == "newer", database == "older"), (body.GetProperty("reason").GetString(), body.GetProperty("migrationsApplied").GetBoolean(), body.GetProperty("migrationsKnown").GetBoolean()));

        var job = Guid.CreateVersion7();
        await cove.InSiteAsync("head-office", async db =>
        {
            db.Outbox.Add(new OutboxMessage { Id = job, SiteId = db.CurrentSite(), Topic = "import.run", PayloadJson = JsonSerializer.Serialize(new { importRunId = Guid.NewGuid() }), CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        Task<int> AttemptsAsync() => cove.InSiteAsync("head-office", db => db.Outbox.Where(o => o.Id == job).Select(o => o.Attempts).SingleAsync());
        await Task.Delay(DatabaseVersion.Recheck * 2.4);
        Assert.Equal(0, await AttemptsAsync());
        Assert.Equal(503, (await ReadyAsync(api)).Status);
        Assert.Equal(2, lines.All.Count(l => l.StartsWith("Error: " + expected, StringComparison.Ordinal))); // once in each of the two processes

        await cove.SqlAsync(database == "newer" ? NoLonger : Updated);
        await UntilAsync(api, 200);
        await UntilAsync(monitoring, 200);
        for (var i = 0; i < 60 && await AttemptsAsync() == 0; i++) await Task.Delay(250);
        Assert.Equal(1, await AttemptsAsync());

        if (database == "older") return;
        // Going back to an earlier version on purpose.
        await cove.SqlAsync(Newer);
        cove.Change("Cove__Database__AcceptNewerSchema", "true");
        using var allowed = cove.Open(cove.StartHost()).Http;
        await UntilAsync(allowed, 200);
        await UntilAsync(api, 503);
    }

    // ---------- Who is running ----------

    [Fact]
    public async Task Each_process_is_recorded_with_its_machine_and_version_and_no_site_can_see_it()
    {
        Func<CoveOptions>? worker = null;
        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__Machine"] = "192.0.2.11" }, services: s => { if (worker is not null) s.AddCoveWorker(worker()); });
        await cove.SetUpAsync();
        worker = () => cove.Options;
        cove.Change("Cove__Machine", "192.0.2.12");
        var second = cove.StartHost();
        Task<List<RunningProcess>> RowsAsync() => cove.InSiteAsync(null, db => db.RunningProcesses.AsNoTracking().OrderBy(p => p.Machine).ThenBy(p => p.Role).ToListAsync());
        for (var i = 0; i < 60 && (await RowsAsync()).Count < 3; i++) await Task.Delay(250);
        var rows = await RowsAsync();
        Assert.Equal([("192.0.2.11", "api"), ("192.0.2.12", "api"), ("192.0.2.12", "worker")], rows.Select(r => (r.Machine, r.Role)));
        Assert.All(rows, r => Assert.Matches(@"^\d+\.\d+\.\d+$", r.Version));
        Assert.All(rows, r => Assert.InRange(r.SeenAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1)));

        Assert.Equal(0, await cove.InSiteAsync("head-office", db => db.RunningProcesses.CountAsync()));

        // Seen again, and what is long gone is cleared away.
        await cove.SqlAsync("UPDATE \"RunningProcesses\" SET \"SeenAt\" = now() - interval '2 days'");
        using var recorder = ActivatorUtilities.CreateInstance<RunningProcessRecorder>(second.Services, RunningProcessRecorder.Worker);
        await recorder.BeatAsync(default);
        await recorder.BeatAsync(default);
        Assert.Single(await RowsAsync());

        // A process that stops says goodbye.
        await recorder.StopAsync(default);
        Assert.Empty(await RowsAsync());
    }
}

internal static class SiteOfContext
{
    /// <summary>The site in scope, for rows written by hand.</summary>
    public static Guid CurrentSite(this CoveDbContext db) => db.Database.SqlQuery<Guid>($"SELECT current_setting('cove.site_id')::uuid AS \"Value\"").AsEnumerable().Single();
}
