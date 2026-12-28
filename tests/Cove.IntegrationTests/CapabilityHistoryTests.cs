using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Cove.Worker;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The daily record of the headline server figure: what a day means, who may read it, and that no day is invented.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CapabilityHistoryTests(CoveFixture fx)
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Noon, so that a test that runs around midnight still speaks about whole days.
    private static readonly DateTimeOffset Today = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);
    private static DateTimeOffset Ago(int days) => Today.AddDays(-days);
    private static DateOnly Day(int ago) => DateOnly.FromDateTime(Ago(ago).UtcDateTime);

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private static CapabilityHistory At(IServiceProvider sp, CoveDbContext db, DateTimeOffset now) =>
        new(db, sp.GetRequiredService<ScopeQueries>(), sp.GetRequiredService<IdentityReconciler>(), new Clock(now));

    private async Task<Guid> SiteIdAsync(string? code = null)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        if (code is not null) return (await db.Sites.FirstAsync(s => s.Code == code)).Id;
        var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Ago(60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    }

    /// <summary>One TLS and one SSH address on one server, each with one offered result of ten days ago.</summary>
    private Task<Guid> SeedAsync(Guid site) => InAsync(site, async (_, db) =>
    {
        var source = new SourceInstance { Code = "scan", Name = "Scan", AdapterKind = "cove.tls-scan", PermittedEvidenceStates = "tested", CreatedAt = Ago(50) };
        T Known<T>(T e) where T : NativeEntity { e.SourceInstanceId = source.Id; e.FirstKnownAt = e.UpdatedAt = Ago(50); return e; }
        var service = Known(new BusinessService { NativeKey = "v", Name = "Orders" });
        var asset = Known(new Asset { NativeKey = "a", Name = "srv-1" });
        db.AddRange(source, service, asset);
        var tls = Guid.Empty;
        foreach (var (port, protocol, group) in new[] { (443, "TLS", "X25519MLKEM768"), (22, "SSH", "sntrup761x25519-sha512@openssh.com") })
        {
            var endpoint = new Endpoint { AssetId = asset.Id, Hostname = "srv-1.example.test", Port = port, Transport = "TCP", Protocol = protocol, FirstKnownAt = Ago(50) };
            var result = Known(new ScanResult { NativeKey = protocol, RecordKind = RecordKinds.ScanResult, ScanId = "scan-1", PluginId = "p", ResultKind = ScanResultKinds.PqcOffered, EvidenceState = EvidenceState.Tested, EndpointId = endpoint.Id, AssetId = asset.Id, ObservedAt = Ago(10), OfferedGroupsJson = $"[\"{group}\"]" });
            db.AddRange(endpoint, result, Known(new ServiceSegment { NativeKey = protocol, ServiceId = service.Id, ServiceNativeKey = "v", Name = protocol, InitiatorClientGroup = "clients", TargetAssetNativeKey = "a", TargetAssetId = asset.Id, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = port, TargetTransport = "TCP" }));
            if (protocol == "TLS") tls = result.Id;
        }
        await db.SaveChangesAsync();
        return tls;
    });

    [Fact]
    public async Task A_day_keeps_what_was_true_then_and_days_without_a_record_stay_absent()
    {
        var site = await SiteIdAsync();
        var tls = await SeedAsync(site);
        await InAsync(site, async (sp, db) => { await At(sp, db, Ago(3)).RecordTodayAsync(default); return 0; });
        // The same address is scanned again: the new result overwrites the old one, as the publisher does it.
        await InAsync(site, (_, db) => db.ScanResults.Where(s => s.Id == tls).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.ResultKind, ScanResultKinds.PqcNotOffered).SetProperty(s => s.OfferedGroupsJson, (string?)null).SetProperty(s => s.ScanId, "scan-2").SetProperty(s => s.ObservedAt, Ago(2))));
        await InAsync(site, async (sp, db) =>
        {
            await At(sp, db, Ago(1).AddHours(-6)).RecordTodayAsync(default);
            await At(sp, db, Ago(1)).RecordTodayAsync(default); // later the same day: it replaces that day's row
            return 0;
        });

        var (history, stored, then, now) = await InAsync(site, async (sp, db) => (
            await At(sp, db, Today).ReadAsync(new QueryWindow(Ago(30), Today, Today), default),
            await db.CapabilityDays.AsNoTracking().OrderBy(d => d.Day).ToListAsync(),
            await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, Ago(3)), default),
            await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, Today), default)));

        Assert.Equal([Day(3), Day(1)], stored.Select(d => d.Day));
        Assert.Equal(Ago(1), stored[1].RecordedAt);
        // Today is not stored yet and is worked out on the spot; the day in between is absent, and so are the ones before.
        Assert.Equal([Day(3), Day(1), Day(0)], history.Days.Select(d => d.Day));
        Assert.Equal(Day(3), history.RecordedSince);
        Assert.Equal([(2, 1, 0), (1, 0, 1), (1, 0, 1)], history.Days.Select(d => (d.All.Offered, d.All.Nist, d.All.Negative)));
        Assert.Equal((0, 1, 1, 0), (history.Days[1].Tls.Offered, history.Days[1].Tls.Negative, history.Days[1].Ssh.Offered, history.Days[1].Ssh.Nist));
        Assert.Equal((now.Offered, now.Negative, now.Conflicting, now.Untested, now.Total), (history.Days[^1].All.Offered, history.Days[^1].All.Negative, history.Days[^1].All.Conflicting, history.Days[^1].All.Untested, history.Days[^1].All.Total));
        // Why no earlier day is ever filled in: asked today about that day, the evidence of that day is gone.
        Assert.Equal((1, 1), (then.Offered, then.Untested));

        // What COVE knew two days ago does not include rows written since, nor a figure for today.
        var past = await InAsync(site, (sp, db) => At(sp, db, Today).ReadAsync(new QueryWindow(Ago(30), Today, Ago(2)), default));
        Assert.Equal([Day(3)], past.Days.Select(d => d.Day));
        // A window that ends at midnight does not contain the day that starts there.
        var midnight = new DateTimeOffset(Today.UtcDateTime.Date, TimeSpan.Zero);
        Assert.Equal([Day(3), Day(1)], (await InAsync(site, (sp, db) => At(sp, db, Today).ReadAsync(new QueryWindow(null, midnight, Today), default))).Days.Select(d => d.Day));
    }

    [Fact]
    public async Task A_test_that_grows_too_old_is_no_longer_counted_on_that_day()
    {
        var site = await SiteIdAsync();
        await SeedAsync(site);
        await InAsync(site, async (sp, db) => { foreach (var ago in new[] { 3, -5 }) await At(sp, db, Ago(ago)).RecordTodayAsync(default); return 0; });
        var rows = await InAsync(site, (_, db) => db.CapabilityDays.AsNoTracking().OrderBy(d => d.Day).ToListAsync());
        Assert.Equal([(1, 0, 0), (0, 1, 1)], rows.Select(r => (r.TlsOffered, r.TlsUntested, r.TlsStale)));
    }

    [Fact]
    public async Task Workers_that_record_at_the_same_time_leave_one_row_and_none_fails()
    {
        var site = await SiteIdAsync();
        await SeedAsync(site);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => InAsync(site, async (sp, _) => { await sp.GetRequiredService<CapabilityHistory>().RecordTodayAsync(default); return 0; })));
        Assert.Equal(1, Assert.Single(await InAsync(site, (_, db) => db.CapabilityDays.AsNoTracking().ToListAsync())).TlsOffered);
    }

    [Fact]
    public async Task The_worker_records_every_site_and_a_site_sees_only_its_own()
    {
        var (mine, other) = (await SiteIdAsync(), await SiteIdAsync());
        await SeedAsync(mine);
        var recorder = fx.Factory.Services.GetRequiredService<CapabilityRecorder>();
        await recorder.TickAsync(default);
        await recorder.TickAsync(default); // a second replica, or the next hour: still one row
        var row = Assert.Single(await InAsync(mine, (_, db) => db.CapabilityDays.AsNoTracking().ToListAsync()));
        Assert.Equal((1, 1), (row.TlsOffered, row.SshOffered));
        Assert.Equal(0, Assert.Single(await InAsync(other, (_, db) => db.CapabilityDays.AsNoTracking().ToListAsync())).TlsOffered);

        // As the application's own login and without the ORM's filter, the database shows and accepts one site only.
        await using var sql = new NpgsqlConnection(fx.AppConnectionString);
        await sql.OpenAsync();
        await using (var set = new NpgsqlCommand("SELECT set_config('cove.site_id', @s, false)", sql)) { set.Parameters.AddWithValue("s", other.ToString()); await set.ExecuteNonQueryAsync(); }
        await using (var count = new NpgsqlCommand("SELECT count(*)::int FROM \"CapabilityDays\" WHERE \"SiteId\" <> @s", sql)) { count.Parameters.AddWithValue("s", other); Assert.Equal(0, (int)(await count.ExecuteScalarAsync())!); }
        await using var steal = new NpgsqlCommand("UPDATE \"CapabilityDays\" SET \"SiteId\" = @mine", sql);
        steal.Parameters.AddWithValue("mine", mine);
        await Assert.ThrowsAsync<PostgresException>(() => steal.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task An_import_writes_todays_row_and_the_route_agrees_with_the_dial()
    {
        var east = await SiteIdAsync("east");
        var admin = await fx.SignInAsync("demo:admin");
        var all = await fx.SignInAsync("demo:all");
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/connectors", JsonContent.Create(new { code = "history-scan", name = "History scan", adapterKind = "cove.tls-scan", authoritative = false }));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var connector = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        try
        {
            async Task<CapabilityDay?> RowAsync() => (await InAsync(east, (_, db) => db.CapabilityDays.AsNoTracking().OrderByDescending(d => d.Day).Take(1).ToListAsync())).SingleOrDefault();
            // The newer scan is the one that counts, so the two must not share a second.
            async Task ScanAsync(string id, bool offered, int minutesAgo)
            {
                var at = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
                var file = $$"""{"schema":"cove.tls-scan/1","scanId":"{{id}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.78.0.0/24","startedAt":"{{at}}","hosts":[{"address":"10.78.0.9","hostname":"history.example.test","endpoints":[{"port":443,"observedAt":"{{at}}","protocol":"TLSv1.3","groupsAccepted":[{{(offered ? "\"X25519MLKEM768\"," : "")}}"X25519"],"groupsRefused":[{{(offered ? "" : "\"X25519MLKEM768\"")}}]}]}]}""";
                await all.ImportFileAsync("east", "history-scan", "/upload/scan.json", bytes: Encoding.UTF8.GetBytes(file));
            }
            var before = await RowAsync();
            await ScanAsync("h-1", offered: true, minutesAgo: 2);
            var good = (await RowAsync())!;
            Assert.Equal((before?.TlsOffered ?? 0) + 1, good.TlsOffered);
            await ScanAsync("h-2", offered: false, minutesAgo: 1);
            var bad = (await RowAsync())!;
            Assert.Equal((good.TlsOffered - 1, good.TlsNegative + 1), (bad.TlsOffered, bad.TlsNegative));
            Assert.True(bad.RecordedAt > good.RecordedAt);

            var dial = await all.GetAsync("east", "/api/v1/capability");
            var history = await all.GetAsync("east", "/api/v1/capability/history");
            var last = history.GetProperty("days").EnumerateArray().Last().GetProperty("all");
            foreach (var key in new[] { "offered", "negative", "conflicting", "untested", "total" }) Assert.Equal(dial.GetProperty(key).GetInt32(), last.GetProperty(key).GetInt32());
        }
        finally
        {
            var preview = await admin.GetAsync("east", $"/api/v1/connectors/{connector}/removal");
            await admin.SendAsync(HttpMethod.Post, "east", $"/api/v1/connectors/{connector}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
        }
    }

    [Fact]
    public async Task Whoever_may_read_the_dial_may_read_its_history_and_nobody_else()
    {
        const string path = "/api/v1/capability/history";
        var desk = await fx.SignInAsync("demo:helpdesk.west");
        Assert.Equal(200, await desk.StatusAsync("west", path));
        Assert.Equal(403, await desk.StatusAsync("east", path));
        Assert.Equal(401, await fx.AnonymousClient().StatusAsync("west", path));
        foreach (var route in new[] { "/api/v1/capability", path }) Assert.Equal(403, await fx.MachineClient("west-lab-agent").StatusAsync("west", route));
        Assert.Equal(422, await desk.StatusAsync("west", path + "?from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z"));
    }

    [Theory]
    [InlineData("00:00:00", 60)]
    [InlineData("22:30:00", 60)]
    [InlineData("23:10:00", 49)]
    [InlineData("23:59:00", 60)]
    [InlineData("23:59:30", 60)]
    public void The_last_record_of_a_day_is_written_a_minute_before_midnight(string time, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), CapabilityRecorder.Wait(DateTimeOffset.Parse($"2026-12-24T{time}Z", System.Globalization.CultureInfo.InvariantCulture)));
}
