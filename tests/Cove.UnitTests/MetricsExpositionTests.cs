using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using Cove.Data.Telemetry;

namespace Cove.UnitTests;

/// <summary>The Prometheus text COVE writes, and the rule that no label may grow with hosts, users or records.</summary>
public sealed partial class MetricsExpositionTests
{
    [GeneratedRegex("""^(?<name>[a-zA-Z_:][a-zA-Z0-9_:]*)(\{(?<labels>[a-zA-Z_]\w*="(\\[\\"n]|[^"\\\n])*"(,[a-zA-Z_]\w*="(\\[\\"n]|[^"\\\n])*")*)\})? (?<value>-?\d+(\.\d+)?([eE][+-]?\d+)?|NaN|[+-]Inf)$""")]
    private static partial Regex SampleLine();

    /// <summary>Checks every line against the 0.0.4 grammar and returns the samples by "name{labels}".</summary>
    private static Dictionary<string, double> Parse(string text)
    {
        Assert.EndsWith("\n", text);
        var types = new Dictionary<string, string>();
        var samples = new Dictionary<string, double>();
        foreach (var line in text[..^1].Split('\n'))
        {
            if (line.StartsWith("# HELP ", StringComparison.Ordinal)) continue;
            if (line.StartsWith("# TYPE ", StringComparison.Ordinal)) { var p = line.Split(' '); Assert.True(types.TryAdd(p[2], p[3]), "TYPE twice: " + p[2]); continue; }
            var m = SampleLine().Match(line);
            Assert.True(m.Success, "Not a sample line: " + line);
            var family = Regex.Replace(m.Groups["name"].Value, "_(bucket|sum|count)$", "");
            Assert.True(types.ContainsKey(family) || types.ContainsKey(m.Groups["name"].Value), "No TYPE before: " + line);
            Assert.True(samples.TryAdd(line[..line.LastIndexOf(' ')], m.Groups["value"].Value switch { "+Inf" => double.PositiveInfinity, var v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) }), "Series twice: " + line);
        }
        return samples;
    }

    [Fact]
    public void Counters_histograms_and_gauges_are_written_in_the_text_format()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        metrics.ImportFinished("west", "cove.cmdb", "partial", committed: true, 10, 2, 1, TimeSpan.FromSeconds(3));
        metrics.ImportFinished("west", "cove.cmdb", "previewed", committed: false, 10, 2, 1, TimeSpan.FromSeconds(0.2));
        var snapshot = new GaugeSnapshot();
        snapshot.Max("cove_database_latency_seconds", 0.0125);
        metrics.Publish(snapshot);
        var s = Parse(exporter.Write());

        Assert.Equal(10, s["cove_import_rows_total{adapter=\"cove.cmdb\",outcome=\"accepted\",site=\"west\"}"]); // the preview's rows are not counted
        Assert.Equal(1, s["cove_import_runs_total{adapter=\"cove.cmdb\",site=\"west\",status=\"partial\"}"]);
        Assert.Equal(0.0125, s["cove_database_latency_seconds"]);
        Assert.Equal(1, s["cove_import_duration_seconds_bucket{adapter=\"cove.cmdb\",le=\"0.5\"}"]);
        Assert.Equal(2, s["cove_import_duration_seconds_bucket{adapter=\"cove.cmdb\",le=\"5\"}"]);
        Assert.Equal(2, s["cove_import_duration_seconds_bucket{adapter=\"cove.cmdb\",le=\"+Inf\"}"]);
        Assert.Equal(2, s["cove_import_duration_seconds_count{adapter=\"cove.cmdb\"}"]);
        Assert.Equal(3.2, s["cove_import_duration_seconds_sum{adapter=\"cove.cmdb\"}"], 6);
        Assert.Equal(0, s["cove_delivery_isolated_total{consumer=\"import\"}"]); // present before the first failure
    }

    [Fact]
    public void A_gauge_that_was_not_measured_is_absent_and_not_zero()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        Assert.DoesNotContain(Parse(exporter.Write()).Keys, k => k.StartsWith("cove_backup_age_seconds", StringComparison.Ordinal));
        var snapshot = new GaugeSnapshot();
        snapshot.Max("cove_backup_age_seconds", 60);
        metrics.Publish(snapshot);
        Assert.Equal(60, Parse(exporter.Write())["cove_backup_age_seconds"]);
        metrics.Publish(new GaugeSnapshot());
        Assert.DoesNotContain(Parse(exporter.Write()).Keys, k => k.StartsWith("cove_backup_age_seconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Label_values_are_escaped()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        metrics.ImportConflicts("a\"b\\c\nd", 1);
        Assert.Equal(1, Parse(exporter.Write())["cove_import_conflicts_total{site=\"a\\\"b\\\\c\\nd\"}"]);
    }

    [Fact]
    public void Open_label_values_are_bounded_and_the_rest_is_merged()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        for (var i = 0; i < CoveMetrics.MaxSites + 25; i++) metrics.ImportConflicts("site-" + i, 1);
        var series = Parse(exporter.Write()).Where(k => k.Key.StartsWith("cove_import_conflicts_total", StringComparison.Ordinal)).ToDictionary();
        Assert.Equal(CoveMetrics.MaxSites + 1, series.Count);
        Assert.Equal(25, series["cove_import_conflicts_total{site=\"" + CoveMetrics.Other + "\"}"]);
    }

    [Fact]
    public void A_label_that_is_not_on_the_list_is_never_written()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        var snapshot = new GaugeSnapshot();
        snapshot.Add("cove_conflicts_open", 3, new("site", "west"), new("host", "pay-app-01.example.test"), new("user", "ops"));
        metrics.Publish(snapshot);
        var text = exporter.Write();
        Assert.Equal(3, Parse(text)["cove_conflicts_open{site=\"west\"}"]);
        Assert.DoesNotContain("example.test", text);
        foreach (var forbidden in new[] { "host", "computer", "user", "ip", "address", "file", "id", "run", "job", "serial" }) Assert.DoesNotContain(forbidden, CoveMetrics.AllowedLabels);
    }

    [Fact]
    public void Failure_codes_fold_into_a_closed_set()
    {
        var reasons = new[] { "unsupported_schema", "login_failed", "malformed_document", "delivery_exhausted", "anything else", null }.Select(CoveMetrics.FailureReason);
        Assert.Equal(["schema_drift", "source_access", "content", "delivery_exhausted", "other", "other"], reasons);
    }

    [Fact]
    public void Another_meter_with_the_same_name_is_not_collected()
    {
        using var metrics = new CoveMetrics();
        using var exporter = new PrometheusExporter(metrics);
        using var other = new CoveMetrics();
        other.ImportConflicts("elsewhere", 1);
        Assert.DoesNotContain("elsewhere", exporter.Write());
    }

    [Theory]
    [InlineData("""{"completedAt":"2026-12-22T02:00:00Z","cutoff":"2026-12-22T01:55:00Z"}""", true)]
    [InlineData("""{"completedAt":"2026-12-22T02:00:00"}""", false)] // no zone: the age would be a guess
    [InlineData("""{"completedAt":"2027-01-22T02:00:00Z"}""", false)] // in the future
    [InlineData("""{"startedAt":"2026-12-22T02:00:00Z"}""", false)]
    [InlineData("not json", false)]
    [InlineData("", false)]
    public void Backup_marker_is_used_only_when_it_can_be_trusted(string content, bool known)
    {
        var at = GaugeSampler.BackupCompletedAt(System.Text.Encoding.UTF8.GetBytes(content), new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(known ? new DateTimeOffset(2026, 12, 22, 2, 0, 0, TimeSpan.Zero) : null, at);
    }

    // ---------- Alert rules ----------

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cove.sln"))) dir = dir.Parent;
        return Path.Combine([dir!.FullName, .. parts]);
    }

    [Fact]
    public void Every_metric_in_the_alert_rules_is_exported_and_every_runbook_exists()
    {
        using var metrics = new CoveMetrics();
        var exported = new HashSet<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (i, _) =>
            {
                if (!ReferenceEquals(i.Meter, metrics.Meter)) return;
                exported.Add(i.Name);
                if (i is Histogram<double>) foreach (var suffix in new[] { "_bucket", "_sum", "_count" }) exported.Add(i.Name + suffix);
            },
        };
        listener.Start();
        var rules = File.ReadAllText(RepoFile("deploy", "observability", "alerts.yaml"));
        var used = Regex.Matches(rules, @"\bcove_[a-z0-9_]+").Select(m => m.Value).Distinct().ToList();
        Assert.True(used.Count > 10);
        Assert.Empty(used.Except(exported));
        var runbooks = Regex.Matches(rules, @"runbook: (docs/runbooks/[a-z\-]+\.md)").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(Regex.Count(rules, @"- alert: "), runbooks.Count);
        Assert.All(runbooks, r => Assert.True(File.Exists(RepoFile(r.Split('/'))), r));
    }
}
