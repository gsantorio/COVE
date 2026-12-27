using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Data.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The monitoring listener against the real database, queue and worker: an import moves the counters and the gauges are really read.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed partial class G4MetricsTests(CoveFixture fx)
{
    [GeneratedRegex("""^([a-z0-9_]+(?:\{[a-z]+="(?:\\.|[^"\\])*"(?:,[a-z]+="(?:\\.|[^"\\])*")*\})?) (\S+)$""")]
    private static partial Regex Sample();

    private HttpClient Monitoring() => new() { BaseAddress = new Uri($"http://localhost:{fx.Factory.Services.GetRequiredService<MonitoringServer>().Port}") };

    /// <summary>A sample taken after the call began: gauges are reused for a second in the tests.</summary>
    private static async Task<(Dictionary<string, double> Samples, string Text)> ScrapeAsync(HttpClient http)
    {
        await Task.Delay(1100);
        var response = await http.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        var samples = new Dictionary<string, double>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l[0] != '#'))
        {
            var m = Sample().Match(line);
            Assert.True(m.Success, line);
            samples.Add(m.Groups[1].Value, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        return (samples, text);
    }

    [Fact]
    public async Task An_import_moves_the_counters_and_the_gauges_are_measured()
    {
        using var http = Monitoring();
        var ops = await fx.SignInAsync("demo:ops");
        var (before, _) = await ScrapeAsync(http);

        // The snapshot is already known, so every row is a duplicate and other tests see no change.
        var run = await ops.ImportFileAsync("east", "east-cmdb", "east/cmdb-snapshot.json", complete: true);
        var rows = run.GetProperty("counts").GetProperty("total").GetInt32();
        Assert.True(rows > 0);
        var rejected = await ops.PreviewAsync("east", "east-cmdb", "broken.json", bytes: Encoding.UTF8.GetBytes("{ not json"));
        var rejectedId = (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal("failed", await ops.WaitAsync("east", rejectedId));

        var (after, text) = await ScrapeAsync(http);
        var adapter = Assert.Single(after.Keys, k => k.StartsWith("cove_import_runs_total{", StringComparison.Ordinal) && k.Contains("site=\"east\"") && k.Contains("previewed") && after[k] > before.GetValueOrDefault(k));
        var labels = adapter[(adapter.IndexOf('{') + 1)..adapter.IndexOf(",site=", StringComparison.Ordinal)];
        double Moved(string key) => after.GetValueOrDefault(key) - before.GetValueOrDefault(key);
        Assert.Equal(1, Moved($"cove_import_runs_total{{{labels},site=\"east\",status=\"succeeded\"}}"));
        Assert.Equal(1, Moved($"cove_import_runs_total{{{labels},site=\"east\",status=\"failed\"}}"));
        Assert.Equal(rows, Moved($"cove_import_rows_total{{{labels},outcome=\"duplicate\",site=\"east\"}}"));
        Assert.Equal(3, Moved($"cove_import_duration_seconds_count{{{labels}}}"));
        Assert.Equal(1, Moved("cove_import_failures_24h{reason=\"content\",site=\"east\"}"));

        Assert.Equal(1, after["cove_database_up"]);
        Assert.InRange(after["cove_database_latency_seconds"], double.Epsilon, 5);
        Assert.Equal(0, after["cove_metrics_sites_failed"]);
        Assert.InRange(after["cove_source_freshness_age_seconds{site=\"east\",source=\"east-cmdb\"}"], 0, 60);
        Assert.Equal(0, after["cove_source_stopped{site=\"east\",source=\"east-cmdb\"}"]);
        Assert.True(after.ContainsKey("cove_queue_dead{queue=\"import\"}"));
        foreach (var key in new[] { "cove_queue_oldest_age_seconds{queue=\"import\",site=\"west\"}", "cove_queue_oldest_age_seconds{queue=\"report\",site=\"west\"}", "cove_conflicts_open{site=\"west\"}", "cove_capture_dropped_events{site=\"west\"}",
            "cove_quarantine_rows{site=\"west\"}", "cove_report_failures_24h{site=\"west\"}", "cove_evidence_store_bytes{area=\"reports\"}", "cove_evidence_store_objects{area=\"staged\"}", "cove_delivery_retries_total{consumer=\"import\"}" })
            Assert.True(after.ContainsKey(key), key);
        Assert.InRange(after["cove_evidence_volume_free_bytes"], 1, after["cove_evidence_volume_size_bytes"]);
        Assert.Equal(1, after["cove_worker_consumer_connected{consumer=\"import\"}"]);
        Assert.InRange(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - after["cove_worker_role_last_success_timestamp_seconds{role=\"import\"}"], -2, 60);

        // Neither hosts nor users nor record IDs, although the database is full of them.
        foreach (var forbidden in new[] { "example.test", "demo:", "imp-", "rpt-" }) Assert.DoesNotContain(forbidden, text);
    }

    [Fact]
    public async Task A_report_is_counted_and_timed()
    {
        using var http = Monitoring();
        var analyst = await fx.SignInAsync("demo:ana.west");
        var (before, _) = await ScrapeAsync(http);
        var response = await analyst.SendAsync(HttpMethod.Post, "west", "/api/v1/reports", JsonContent.Create(new { kind = "certificates", format = "csv", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var status = "";
        for (var i = 0; i < 240 && status is not ("succeeded" or "failed"); i++)
        {
            await Task.Delay(250);
            status = (await analyst.GetAsync("west", "/api/v1/reports/" + id)).GetProperty("status").GetString()!;
        }
        Assert.Equal("succeeded", status);
        var (after, _) = await ScrapeAsync(http);
        double Moved(string key) => after.GetValueOrDefault(key) - before.GetValueOrDefault(key);
        Assert.Equal(1, Moved("cove_report_runs_total{kind=\"certificates\",status=\"succeeded\"}"));
        Assert.Equal(1, Moved("cove_report_duration_seconds_count{kind=\"certificates\"}"));
        Assert.True(Moved("cove_report_duration_seconds_sum{kind=\"certificates\"}") > 0);
        Assert.Equal(1, Moved("cove_evidence_store_objects{area=\"reports\"}"));
    }

    [Fact]
    public async Task A_job_that_was_set_aside_is_counted()
    {
        using var http = Monitoring();
        const string Dead = "cove_queue_dead{queue=\"report\"}";
        var before = (await ScrapeAsync(http)).Samples[Dead];
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Cove.Data.CoveDbContext>();
        var site = db.Sites.First().Id;
        scope.ServiceProvider.GetRequiredService<Cove.Data.SiteContext>().Set(site, "test", "system");
        var row = new Cove.Domain.Entities.OutboxMessage { SiteId = site, Topic = Cove.Reporting.ReportTopics.Run, PayloadJson = "{}", CreatedAt = DateTimeOffset.UtcNow, DeadAt = DateTimeOffset.UtcNow };
        db.Outbox.Add(row);
        await db.SaveChangesAsync();
        try { Assert.Equal(before + 1, (await ScrapeAsync(http)).Samples[Dead]); }
        finally { db.Outbox.Remove(row); await db.SaveChangesAsync(); }
    }

    [Fact]
    public async Task Backup_age_is_absent_until_a_marker_exists()
    {
        using var http = Monitoring();
        var marker = Path.Combine(fx.Options.EvidenceStore.DirectoryPath!, GaugeSampler.BackupMarker);
        Assert.DoesNotContain("cove_backup_age_seconds", (await ScrapeAsync(http)).Samples.Keys);
        try
        {
            await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { completedAt = DateTimeOffset.UtcNow.AddHours(-2).UtcDateTime }));
            Assert.InRange((await ScrapeAsync(http)).Samples["cove_backup_age_seconds"], 7190, 7300);
        }
        finally { File.Delete(marker); }
    }

    [Fact]
    public async Task Metrics_are_served_only_on_the_monitoring_port_and_the_probes_answer()
    {
        using var http = Monitoring();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/live")).StatusCode);
        var ready = await http.GetAsync("/health/ready");
        var state = await ready.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ready.StatusCode == HttpStatusCode.OK, state.GetRawText());
        Assert.True(state.GetProperty("database").GetBoolean());
        Assert.False(state.TryGetProperty("broker", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/v1/imports")).StatusCode);

        // With the built-in sign-in there is no provider to ask; the address still answers, without a sign-in.
        var signIn = await fx.AnonymousClient().Http.GetFromJsonAsync<JsonElement>("/health/sign-in");
        Assert.Equal("builtIn", signIn.GetProperty("status").GetString());

        var open = await fx.AnonymousClient().Http.GetAsync("/metrics");
        Assert.DoesNotContain("cove_", await open.Content.ReadAsStringAsync());
    }
}
