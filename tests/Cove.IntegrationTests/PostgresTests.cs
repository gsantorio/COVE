using System.Text.Json;
using Cove.Data;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>Where PostgreSQL behaves differently from what the code expects of a database, and COVE has to make up for it.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class PostgresTests(CoveFixture fx)
{
    private async Task<Site> NewSiteAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = new Site { Code = "pg-" + Guid.NewGuid().ToString("N")[..8], Name = "PostgreSQL test site", CreatedAt = DateTimeOffset.UtcNow };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site;
    }

    private async Task<T> InAsync<T>(Guid site, Func<CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private static SourceInstance Source(string code, DateTimeOffset at) => new() { Code = code, Name = code, AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = at };

    [Fact]
    public async Task One_pooled_connection_used_by_two_sites_and_by_none_never_shows_another_sites_rows()
    {
        var (a, b) = ((await NewSiteAsync()).Id, (await NewSiteAsync()).Id);
        foreach (var id in new[] { a, b }) await InAsync(id, async db => { db.SourceInstances.Add(Source("pooled", DateTimeOffset.UtcNow)); return await db.SaveChangesAsync(); });

        // COVE's own context and interceptor on a pool of one connection, so every unit of work gets the one the last used.
        var pool = new NpgsqlConnectionStringBuilder(fx.AppConnectionString) { MaxPoolSize = 1, ApplicationName = "one-connection" }.ConnectionString;
        var backends = new HashSet<int>();
        async Task<List<Guid>> SeenAsync(Guid? site)
        {
            var context = new SiteContext();
            context.Set(site, "test", "system");
            var options = new DbContextOptionsBuilder<CoveDbContext>();
            options.UseCovePostgres(pool).AddInterceptors(new SiteSessionInterceptor(context));
            await using var db = new CoveDbContext(options.Options, context);
            backends.Add((await db.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").ToListAsync()).Single());
            // Without the ORM's own filter: only the database keeps the sites apart here.
            return await db.Database.SqlQuery<Guid>($"SELECT DISTINCT \"SiteId\" AS \"Value\" FROM \"SourceInstances\"").ToListAsync();
        }
        for (var round = 0; round < 3; round++)
        {
            Assert.Equal([a], await SeenAsync(a));
            Assert.Empty(await SeenAsync(null));
            Assert.Equal([b], await SeenAsync(b));
            Assert.Equal([a], await SeenAsync(a));
            Assert.Equal([b], await SeenAsync(b));
            Assert.Empty(await SeenAsync(null));
        }
        Assert.Single(backends);
    }

    [Fact]
    public async Task Search_and_keys_ignore_letter_case_and_keep_accents_apart()
    {
        var site = await NewSiteAsync();
        await InAsync(site.Id, async db =>
        {
            var source = Source("Case-Source", DateTimeOffset.UtcNow);
            db.Add(source);
            foreach (var name in new[] { "Payroll-DB-01", "MÜNCHEN gateway", "Cafe", "50%_off" })
                db.Add(new Asset { NativeKey = name, Name = name, SourceInstanceId = source.Id, FirstKnownAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        Task<List<string>> FindAsync(string text) => InAsync(site.Id, db => db.Assets.Where(a => Search.Has(a.Name, text)).Select(a => a.Name).ToListAsync());
        Assert.Equal(["Payroll-DB-01"], await FindAsync("payROLL-db"));
        Assert.Equal(["MÜNCHEN gateway"], await FindAsync("münchen GATE"));
        Assert.Empty(await FindAsync("munchen"));
        // Signs that mean something in a LIKE pattern are only signs.
        Assert.Equal(["50%_off"], await FindAsync("%_O"));
        Assert.Empty(await FindAsync("5_%"));
        Assert.Equal("Cafe", await InAsync(site.Id, db => db.Assets.Where(a => a.Name == "CAFE").Select(a => a.Name).SingleAsync()));
        Assert.Equal(1, await InAsync(site.Id, db => db.Assets.CountAsync(a => a.Name.StartsWith("pay"))));
        // Two connections whose codes differ only in case are one, as before.
        var twice = await Assert.ThrowsAsync<DbUpdateException>(() => InAsync(site.Id, async db => { db.Add(Source("case-SOURCE", DateTimeOffset.UtcNow)); return await db.SaveChangesAsync(); }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(twice.InnerException).SqlState);

        // The same through the API: the console's search box.
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<List<string?>> NamesAsync(string search) => [.. (await ana.GetAsync("west", "/api/v1/services?limit=100&search=" + search)).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("name").GetString())];
        var name = (await NamesAsync(""))[0]!;
        Assert.Contains(name, await NamesAsync(Uri.EscapeDataString(name.ToUpperInvariant())));
        Assert.Contains(name, await NamesAsync(Uri.EscapeDataString(name.ToLowerInvariant())));
    }

    [Fact]
    public async Task A_time_with_an_offset_is_stored_and_found_as_the_same_moment()
    {
        var site = await NewSiteAsync();
        var local = new DateTimeOffset(2026, 12, 1, 1, 30, 0, TimeSpan.FromHours(5.5));
        await InAsync(site.Id, async db => { db.Add(Source("offset", local)); return await db.SaveChangesAsync(); });
        var read = await InAsync(site.Id, db => db.SourceInstances.Where(s => s.CreatedAt == local && s.CreatedAt >= local.ToOffset(TimeSpan.FromHours(-8))).Select(s => s.CreatedAt).SingleAsync());
        Assert.Equal((local, TimeSpan.Zero), (read, read.Offset));
        // An array and an update are parameters too.
        Assert.Equal(1, await InAsync(site.Id, db => db.SourceInstances.Where(s => new[] { local }.Contains(s.CreatedAt)).ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAt, local.AddHours(1)))));
        Assert.Equal(local.AddHours(1), await InAsync(site.Id, db => db.SourceInstances.Select(s => s.NextRunAt).SingleAsync()));

        // The API takes a window in any offset and answers as for the same window in UTC.
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<string> TotalAsync(string window) => (await ana.GetAsync("west", "/api/v1/readiness?" + window)).GetProperty("observedPqKeySelection").GetRawText();
        Assert.Equal(await TotalAsync(CoveFixture.Window), await TotalAsync("from=" + Uri.EscapeDataString("2026-12-01T05:30:00+05:30") + "&to=" + Uri.EscapeDataString("2026-12-01T16:00:00-08:00")));
    }

    [Fact]
    public async Task Text_the_database_cannot_hold_is_cleaned_and_not_refused()
    {
        var site = await NewSiteAsync();
        // In variables: EF writes a constant into the statement itself, and what a source sends is never a constant.
        var (sent, list) = ("a\0b\ud800c \U0001F512", new[] { "a\0b\ud800c \U0001F512" });
        await InAsync(site.Id, async db => { db.Add(Source(sent, DateTimeOffset.UtcNow)); return await db.SaveChangesAsync(); });
        Assert.Equal("ab\ufffdc \U0001F512", await InAsync(site.Id, db => db.SourceInstances.Select(s => s.Code).SingleAsync()));
        Assert.Equal(1, await InAsync(site.Id, db => db.SourceInstances.CountAsync(s => list.Contains(s.Code))));
        // A search for it is a search that finds something else, not an error.
        Assert.Equal(200, await (await fx.SignInAsync("demo:ana.west")).StatusAsync("west", "/api/v1/services?search=%00x"));
    }

    [Fact]
    public async Task A_missing_value_sorts_first_upwards_and_last_downwards()
    {
        var site = await NewSiteAsync();
        await InAsync(site.Id, async db =>
        {
            var (none, early, late) = (Source("none", DateTimeOffset.UtcNow), Source("early", DateTimeOffset.UtcNow), Source("late", DateTimeOffset.UtcNow));
            (early.NextRunAt, late.NextRunAt) = (DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
            db.AddRange(early, none, late);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(["none", "early", "late"], await InAsync(site.Id, db => db.SourceInstances.OrderBy(s => s.NextRunAt).Select(s => s.Code).ToListAsync()));
        Assert.Equal(["late", "early", "none"], await InAsync(site.Id, db => db.SourceInstances.OrderByDescending(s => s.NextRunAt).Select(s => s.Code).ToListAsync()));
        // A column that cannot be NULL keeps the plain order, so an index on it can serve the sort.
        Assert.DoesNotContain("NULLS", await InAsync(site.Id, db => Task.FromResult(db.AuditEvents.OrderByDescending(e => e.At).ToQueryString())));
    }

    [Fact]
    public async Task A_change_by_someone_else_is_noticed()
    {
        var site = await NewSiteAsync();
        await InAsync(site.Id, async db => { db.Add(Source("version", DateTimeOffset.UtcNow)); return await db.SaveChangesAsync(); });
        await InAsync(site.Id, async mine =>
        {
            var held = await mine.SourceInstances.SingleAsync();
            var before = held.RowVersion;
            await InAsync(site.Id, db => db.SourceInstances.ExecuteUpdateAsync(u => u.SetProperty(s => s.Name, "theirs")));
            held.Name = "mine";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => mine.SaveChangesAsync());
            await mine.Entry(held).ReloadAsync();
            Assert.NotEqual(before, held.RowVersion);
            held.Name = "mine";
            return await mine.SaveChangesAsync();
        });
        Assert.Equal("mine", await InAsync(site.Id, db => db.SourceInstances.Select(s => s.Name).SingleAsync()));
    }

    [Fact]
    public async Task Requests_for_a_run_at_the_same_moment_never_leave_two_runs_open()
    {
        var site = await NewSiteAsync();
        var source = Source("pull", DateTimeOffset.UtcNow);
        source.AdapterKind = Cove.Connectors.Relay.RelaySqlServerAdapter.Kind;
        await InAsync(site.Id, async db => { db.Add(source); return await db.SaveChangesAsync(); });
        async Task<Guid> RequestAsync()
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site.Id, "test", "user");
            return (await scope.ServiceProvider.GetRequiredService<Cove.Data.Pipeline.ConnectorService>().RequestRunAsync(source.Id, false, "manual", default)).Run.Id;
        }
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RequestAsync()));
        // The worker can finish one run while others are still asking; then the next may start, and only then.
        var runs = await InAsync(site.Id, db => db.ImportRuns.AsNoTracking().OrderBy(r => r.Number).ToListAsync());
        Assert.NotEmpty(runs);
        Assert.All(runs.Zip(runs.Skip(1)), pair => Assert.True(pair.First.FinishedAt is { } end && end <= pair.Second.CreatedAt.AddMilliseconds(1)));
    }

    [Fact]
    public async Task A_named_lock_makes_the_second_wait_and_says_why_when_it_gives_up()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.LockAsync("pg-test-lock", TimeSpan.FromSeconds(5), "busy", default)); // no transaction to hold it
        async Task<string> SecondAsync(string name) => await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var other = fx.Factory.Services.CreateAsyncScope();
            var second = other.ServiceProvider.GetRequiredService<CoveDbContext>();
            return await second.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await second.Database.BeginTransactionAsync();
                try { await second.LockAsync(name, TimeSpan.FromMilliseconds(200), "busy", default); return "taken"; }
                catch (InvalidOperationException ex) { return ex.Message; }
            });
        });
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await db.LockAsync("pg-test-lock", TimeSpan.FromSeconds(5), "busy", default);
                Assert.Equal("busy", await SecondAsync("pg-test-lock"));
                Assert.Equal("taken", await SecondAsync("pg-test-other"));
            }
            Assert.Equal("taken", await SecondAsync("pg-test-lock"));
        });
    }

    [Fact]
    public async Task A_lock_waits_as_long_as_it_says_whatever_the_usual_limit_of_a_statement_is()
    {
        await using var holding = fx.Factory.Services.CreateAsyncScope();
        var db = holding.ServiceProvider.GetRequiredService<CoveDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.LockAsync("pg-test-long", TimeSpan.FromSeconds(5), "busy", default);
            await using var waiting = fx.Factory.Services.CreateAsyncScope();
            var second = waiting.ServiceProvider.GetRequiredService<CoveDbContext>();
            second.Database.SetCommandTimeout(1);
            await second.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var other = await second.Database.BeginTransactionAsync();
                Assert.Equal("busy", (await Assert.ThrowsAsync<InvalidOperationException>(() => second.LockAsync("pg-test-long", TimeSpan.FromSeconds(3), "busy", default))).Message);
            });
            Assert.Equal(1, second.Database.GetCommandTimeout());
        });
    }

    [Fact]
    public async Task A_time_taken_now_is_the_same_after_it_was_stored()
    {
        var site = await NewSiteAsync();
        var clock = fx.Factory.Services.GetRequiredService<TimeProvider>();
        // One moment in ten is whole by chance.
        for (var i = 0; i < 20; i++)
        {
            var now = clock.GetUtcNow();
            var code = "time-" + i;
            await InAsync(site.Id, async db => { db.Add(Source(code, now)); return await db.SaveChangesAsync(); });
            Assert.True(now == await InAsync(site.Id, db => db.SourceInstances.Where(s => s.Code == code).Select(s => s.CreatedAt).SingleAsync()));
        }
    }
}
