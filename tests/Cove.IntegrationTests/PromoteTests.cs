using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Worker;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit.Abstractions;

namespace Cove.IntegrationTests;

/// <summary>Two real PostgreSQL servers in replication: the main one goes away, the standby is promoted, and the former main one comes back.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class PromoteTests(CoveFixture fx, ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    private readonly int _mainPort = FreePort(), _standbyPort = FreePort();
    private INetwork _network = null!;
    private IContainer _main = null!, _standby = null!;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The same port also after a restart, as a real machine has.</summary>
    private ContainerBuilder Server(int port) => new ContainerBuilder(CoveFixture.PostgresImage).WithNetwork(_network).WithPortBinding(port, 5432)
        .WithEnvironment("POSTGRES_PASSWORD", _password).WithEnvironment("PGPASSWORD", _password).WithEnvironment("POSTGRES_DB", "cove");

    public async Task InitializeAsync()
    {
        _network = new NetworkBuilder().Build();
        await _network.CreateAsync();
        _main = Server(_mainPort).WithNetworkAliases("main").Build();
        await _main.StartAsync();
        await AnswersAsync(_mainPort);
        var allowed = await _main.ExecAsync(["sh", "-c", "echo 'host replication all all scram-sha-256' >> \"$PGDATA/pg_hba.conf\" && psql -qU postgres -c 'SELECT pg_reload_conf()'"]);
        Assert.True(allowed.ExitCode == 0, allowed.Stderr);
        _standby = Server(_standbyPort).WithEntrypoint("sh", "-c", "mkdir -p \"$PGDATA\" && chown -R postgres:postgres /var/lib/postgresql && chmod 700 \"$PGDATA\" && gosu postgres pg_basebackup -h main -U postgres -D \"$PGDATA\" -R -X stream && exec gosu postgres postgres").Build();
        await _standby.StartAsync();
        await AnswersAsync(_standbyPort);
    }

    public async Task DisposeAsync()
    {
        await _standby.DisposeAsync();
        await _main.DisposeAsync();
        await _network.DisposeAsync();
    }

    private string Admin(int port) => new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = port, Username = "postgres", Password = _password, Database = "cove", Pooling = false, Timeout = 5 }.ConnectionString;

    private async Task<T> AskAsync<T>(int port, string sql)
    {
        await using var connection = new NpgsqlConnection(Admin(port));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private async Task AnswersAsync(int port)
    {
        for (var i = 0; ; i++)
        {
            try { await AskAsync<int>(port, "SELECT 1"); return; }
            catch (Exception e) when (e is NpgsqlException or TimeoutException && i < 120) { await Task.Delay(500); }
        }
    }

    private async Task CaughtUpAsync()
    {
        var written = await AskAsync<string>(_mainPort, "SELECT pg_current_wal_lsn()::text");
        for (var i = 0; !await AskAsync<bool>(_standbyPort, $"SELECT pg_last_wal_replay_lsn() >= '{written}'::pg_lsn"); i++)
        {
            Assert.True(i < 100, "The standby does not follow.");
            await Task.Delay(100);
        }
    }

    private sealed record Message(Guid WorkId);

    /// <summary>A worker whose job leaves a mark, waits, and leaves it again.</summary>
    private sealed class Marker(IServiceProvider services, JobQueue queue, Task goOn) : QueueConsumer<Message>("promote", "test.promote", services.GetRequiredService<IServiceScopeFactory>(), queue,
        new CoveOptions { Worker = { OutboxPollMilliseconds = 100 } }, TimeProvider.System, services.GetRequiredService<CoveMetrics>(), services.GetRequiredService<SiteCodes>(), NullLogger.Instance)
    {
        public TaskCompletionSource Begun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Guid WorkId(Message message) => message.WorkId;
        protected override async Task WorkAsync(IServiceProvider services, Guid workId, CancellationToken ct)
        {
            var db = services.GetRequiredService<CoveDbContext>();
            await db.Database.ExecuteSqlAsync($"INSERT INTO \"Marks\" VALUES ({workId}, 'begun') ON CONFLICT DO NOTHING", ct);
            Begun.TrySetResult();
            await goOn.WaitAsync(ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO \"Marks\" VALUES ({workId}, 'done') ON CONFLICT DO NOTHING", ct);
        }
        protected override Task IsolateAsync(IServiceProvider services, Guid workId, CancellationToken ct) => Task.CompletedTask;
    }

    [Theory]
    [InlineData("stopped")] // its connections close
    [InlineData("dark")] // nothing answers any more and nothing says so, as when a machine loses its network
    public async Task When_the_standby_takes_over_everything_goes_on_there_and_the_former_main_database_is_not_written_to_again(string how)
    {
        var admin = new CoveOptions { Database = { ConnectionString = Admin(_mainPort) } };
        var app = new NpgsqlConnectionStringBuilder(fx.Options.Database.ConnectionString) { Host = $"127.0.0.1:{_mainPort},127.0.0.1:{_standbyPort}", Database = "cove", TargetSessionAttributes = "primary" };
        app.Remove("Port");
        var pair = new DatabaseOptions { ConnectionString = app.ConnectionString, PasswordFile = fx.Options.Database.PasswordFile };
        var migrator = new NpgsqlConnectionStringBuilder(Admin(_mainPort)) { Host = $"127.0.0.1:{_standbyPort},127.0.0.1:{_mainPort}" }; // the standby first: it is passed over
        Assert.Equal(0, await Commands.MigrateAsync(new CoveOptions { Database = { ConnectionString = pair.ConnectionString, PasswordFile = pair.PasswordFile, MigratorConnectionString = migrator.ConnectionString, ProvisionApplicationLogin = true } }, default));
        await AskAsync<int>(_mainPort, "CREATE TABLE \"Marks\" (\"Id\" uuid, \"What\" text, PRIMARY KEY (\"Id\", \"What\")); GRANT ALL ON \"Marks\" TO PUBLIC; SELECT 1");

        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__Database__ConnectionString"] = pair.ConnectionString, ["Cove__Identity__SessionKeyRing"] = "Database", ["Cove__EvidenceStore__Kind"] = "Database" }); // as several machines run it
        var root = await cove.SetUpAsync();
        var second = cove.StartHost();
        var other = await cove.SignInAsync(Installation.RootName, host: second);

        async Task<Guid> JobAsync() => await cove.InSiteAsync("head-office", async db =>
        {
            var work = Guid.NewGuid();
            db.Outbox.Add(new OutboxMessage { SiteId = db.CurrentSite(), Topic = "test.promote", PayloadJson = JsonSerializer.Serialize(new { workId = work }), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return work;
        });
        var goOn = new TaskCompletionSource();
        // One job of a worker that dies together with the main database, and one of a worker that lives on.
        var orphan = await JobAsync();
        Assert.NotNull(await new JobQueue(cove.Factory.Services.GetRequiredService<IServiceScopeFactory>()).ClaimAsync("test.promote", default));
        using var worker = new Marker(second.Services, new JobQueue(second.Services.GetRequiredService<IServiceScopeFactory>()), goOn.Task);
        var inFlight = await JobAsync();
        await worker.StartAsync(default);
        await worker.Begun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await CaughtUpAsync();

        // Requests keep arriving all the while.
        using var enough = new CancellationTokenSource();
        var users = new[] { cove.Factory, second }.Select(async host =>
        {
            while (!enough.IsCancellationRequested)
            {
                try { using var _ = await cove.Open(host).Http.GetAsync("/health/ready"); } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
                await Task.Delay(200);
            }
        }).ToArray();

        if (how == "dark") await _main.PauseAsync();
        else await _main.StopAsync();
        await Task.Delay(TimeSpan.FromSeconds(5));
        var clock = Stopwatch.StartNew();
        Assert.True(await AskAsync<bool>(_standbyPort, "SELECT pg_promote()"));
        goOn.SetResult();

        // Written through both machines, with the sessions from before.
        async Task<TimeSpan> WritesAsync(WebApplicationFactory<Program> host)
        {
            while (true)
            {
                try { await cove.SignInAsync(Installation.RootName, host: host); return clock.Elapsed; }
                catch (Exception e) when (clock.Elapsed < TimeSpan.FromMinutes(2)) { GC.KeepAlive(e); await Task.Delay(250); }
            }
        }
        var back = await Task.WhenAll(WritesAsync(cove.Factory), WritesAsync(second));
        output.WriteLine($"{how}: sign-in works {back[0].TotalSeconds:F1} s and {back[1].TotalSeconds:F1} s after the promote");
        Assert.All(back, t => Assert.InRange(t, TimeSpan.Zero, TimeSpan.FromSeconds(60)));
        await root.GetAsync("/api/v1/me");
        await other.GetAsync("/api/v1/me");

        while (await AskAsync<long>(_standbyPort, "SELECT count(*) FROM \"Outbox\" WHERE \"Topic\" = 'test.promote' AND \"DoneAt\" IS NOT NULL") < 2)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromMinutes(4), "A job was lost.");
            await Task.Delay(250);
        }
        output.WriteLine($"{how}: both jobs done {clock.Elapsed.TotalSeconds:F1} s after the promote");
        Assert.Equal(2, await AskAsync<long>(_standbyPort, $"SELECT count(*) FROM \"Marks\" WHERE \"What\" = 'done' AND \"Id\" IN ('{orphan}', '{inFlight}')"));

        // The former main database is back. It is first in the list, and it accepts writes.
        if (how == "dark") await _main.UnpauseAsync();
        else await _main.StartAsync();
        await AnswersAsync(_mainPort);
        Assert.False(await AskAsync<bool>(_mainPort, "SELECT pg_is_in_recovery()"));
        await Task.Delay(MainDatabase.Every * 2.5);
        var third = cove.StartHost(); // a process that starts now, and saw nothing of all this
        const string Marks = "SELECT count(*) FROM \"Marks\"", Beats = "SELECT max(\"SeenAt\")::text FROM \"RunningProcesses\"";
        var (marks, beat) = (await AskAsync<long>(_mainPort, Marks), await AskAsync<string>(_mainPort, Beats));
        var before = await AskAsync<long>(_standbyPort, Marks);
        for (var i = 0; i < 10; i++) foreach (var host in new[] { cove.Factory, second, third })
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database.ExecuteSqlAsync($"INSERT INTO \"Marks\" VALUES ({Guid.NewGuid()}, 'after')");
        }
        await Task.Delay(TimeSpan.FromSeconds(65)); // each process has written its heartbeat meanwhile
        Assert.Equal((marks, beat), (await AskAsync<long>(_mainPort, Marks), await AskAsync<string>(_mainPort, Beats)));
        Assert.Equal(before + 30, await AskAsync<long>(_standbyPort, Marks));
        Assert.Equal(3, await AskAsync<long>(_standbyPort, "SELECT count(*) FROM \"RunningProcesses\" WHERE \"SeenAt\" > now() - interval '70 seconds'"));

        // Now the new one goes away as well. Nobody falls back to the former one, which is behind.
        await _standby.PauseAsync();
        await Task.Delay(MainDatabase.Every * 2.5);
        foreach (var host in new[] { cove.Factory, second, third })
        {
            // Said soon, also with nothing behind it: a balancer that waits a few seconds hears "not ready" and not silence.
            var asked = Stopwatch.GetTimestamp();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await cove.Open(host).Http.GetAsync("/health/ready")).StatusCode);
            Assert.True(Stopwatch.GetElapsedTime(asked) < TimeSpan.FromSeconds(8), $"/health/ready took {Stopwatch.GetElapsedTime(asked).TotalSeconds:0.0} s to say that it is not ready");
        }
        Assert.Equal(marks, await AskAsync<long>(_mainPort, Marks));
        await _standby.UnpauseAsync();
        await enough.CancelAsync();
        await Task.WhenAll(users);
        await worker.StopAsync(default);
    }

    [Fact]
    public void The_list_of_hosts_is_split_as_npgsql_splits_it()
    {
        static string[] Hosts(string list) => [.. MainDatabase.Split($"Host={list};Port=5555;Username=x;Target Session Attributes=primary").Select(c => new NpgsqlConnectionStringBuilder(c)).Select(c => $"{c.Host}|{c.Port}|{c.TargetSessionAttributes}")];
        Assert.Equal(["192.0.2.11|5432|", "db.example.test|5555|"], Hosts("192.0.2.11:5432, db.example.test"));
        Assert.Equal(["[2001:db8::1]|5433|", "2001:db8::2|5555|"], Hosts("[2001:db8::1]:5433,2001:db8::2"));
        Assert.Single(MainDatabase.Split("Host=db.example.test;Username=x"));
    }
}
