using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Cove.Data.Telemetry;

/// <summary>
/// Every measurement COVE exports, on one meter, registered once per process. Instruments carry their Prometheus name.
/// Counters and histograms are recorded where the work happens; gauges come from the last <see cref="GaugeSnapshot"/>.
/// Labels are limited to <see cref="AllowedLabels"/>, and every label with an open value range goes through <see cref="Bounded"/>.
/// </summary>
public sealed class CoveMetrics : IDisposable
{
    public const string MeterName = "Cove";
    /// <summary>Label value that collects everything beyond a bound.</summary>
    public const string Other = "_other";
    /// <summary>Bounds on distinct label values per process. Values beyond them are merged into <see cref="Other"/>.</summary>
    public const int MaxSites = 50, MaxSources = 500, MaxAdapters = 50, MaxReportKinds = 50, MaxCertificates = 20;

    /// <summary>The only label names any COVE metric may carry. Host, user, address, file name and record or job IDs are not among them.</summary>
    public static readonly IReadOnlySet<string> AllowedLabels = new HashSet<string>(StringComparer.Ordinal)
        { "site", "source", "adapter", "status", "outcome", "consumer", "queue", "kind", "role", "reason", "area", "certificate" };

    /// <summary>Gauges filled by <see cref="GaugeSampler"/>. A gauge without a value in the last sample is absent, never zero.</summary>
    public static readonly IReadOnlyDictionary<string, string> Gauges = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["cove_database_up"] = "1 when the last sample could read its figures from the database in time, otherwise 0.",
        ["cove_database_latency_seconds"] = "Duration of a trivial query on an open connection in the last sample.",
        ["cove_queue_pending"] = "Import runs or report jobs that are queued or running.",
        ["cove_queue_oldest_age_seconds"] = "Age of the oldest queued or running import run or report job; 0 when there is none.",
        ["cove_queue_dead"] = "Jobs that failed on every attempt and are set aside. They stay on record for 90 days.",
        ["cove_source_freshness_age_seconds"] = "Time since the last successful or partial committed run of a source. Absent when the source has never succeeded.",
        ["cove_source_freshness_limit_seconds"] = "Configured freshness limit of a source. Absent when none is set or the source is paused.",
        ["cove_source_failing"] = "1 when the latest finished committed run of a source failed, otherwise 0.",
        ["cove_source_stopped"] = "1 when a source stopped itself for reconciliation, otherwise 0.",
        ["cove_import_failures_24h"] = "Import runs that failed in the last 24 hours, by class of reason.",
        ["cove_report_failures_24h"] = "Report jobs that failed in the last 24 hours.",
        ["cove_conflicts_open"] = "Identity match candidates waiting for a steward.",
        ["cove_capture_dropped_events"] = "Dropped, truncated or limited capture events stated by the newest health record of every capture run.",
        ["cove_quarantine_rows"] = "Rows rejected by committed import runs that are still on record.",
        ["cove_evidence_store_bytes"] = "Bytes the database records as held in the evidence store. Files the database does not know are not counted.",
        ["cove_evidence_store_objects"] = "Objects the database records as held in the evidence store.",
        ["cove_evidence_volume_free_bytes"] = "Free bytes available to COVE on the volume that holds the evidence store.",
        ["cove_evidence_volume_size_bytes"] = "Size of the volume that holds the evidence store.",
        ["cove_backup_age_seconds"] = "Time since the backup recorded in the backup marker completed. Absent when no valid marker exists.",
        ["cove_certificate_not_after_timestamp_seconds"] = "Expiry of a configured certificate file, as Unix time.",
        ["cove_server_certificate_not_after_timestamp_seconds"] = "Expiry of the certificate this replica answers with on HTTPS, or of an authority in its chain that ends before it, as Unix time. Absent where an ingress or proxy ends HTTPS.",
        ["cove_certificate_readable"] = "1 when a configured certificate file could be read, otherwise 0.",
        ["cove_worker_consumer_connected"] = "1 while this process can read its queue in the database, otherwise 0.",
        ["cove_worker_role_last_success_timestamp_seconds"] = "Unix time of the last completed pass of a worker loop. Absent until the first one.",
        ["cove_metrics_sites_failed"] = "Sites whose measurements could not be read in the last sample.",
    };

    private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _consumers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _roles = new(StringComparer.Ordinal);
    private readonly Counter<long> _importRuns, _importRows, _importConflicts, _retries, _isolated, _reportRuns;
    private readonly Histogram<double> _importDuration, _reportDuration;
    private volatile GaugeSnapshot _snapshot = new();

    public CoveMetrics()
    {
        Meter = new Meter(MeterName);
        _importRuns = Meter.CreateCounter<long>("cove_import_runs_total", description: "Import runs finished by this process.");
        _importRows = Meter.CreateCounter<long>("cove_import_rows_total", description: "Rows of committed import runs handled by this process, by outcome.");
        _importConflicts = Meter.CreateCounter<long>("cove_import_conflicts_total", description: "Source revisions that arrived again with different content and were kept for review.");
        _retries = Meter.CreateCounter<long>("cove_delivery_retries_total", description: "Jobs put back in the queue for another attempt after a failure.");
        _isolated = Meter.CreateCounter<long>("cove_delivery_isolated_total", description: "Jobs set aside after the last allowed attempt failed.");
        _reportRuns = Meter.CreateCounter<long>("cove_report_runs_total", description: "Report jobs finished by this process.");
        _importDuration = Histogram("cove_import_duration_seconds", "Processing time of a finished import run.");
        _reportDuration = Histogram("cove_report_duration_seconds", "Processing time of a finished report job.");
        foreach (var (name, help) in Gauges) Meter.CreateObservableGauge(name, () => Observe(name), description: help);
    }

    public Meter Meter { get; }

    private Histogram<double> Histogram(string name, string help) => Meter.CreateHistogram(name, unit: null, description: help, tags: null,
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.1, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300, 600, 1800] });

    /// <summary>Starts the counters whose labels are known in advance at zero, so the first failure is visible as an increase.</summary>
    public void StartAtZero()
    {
        foreach (var consumer in new[] { "import", "report" }) { _retries.Add(0, Tag("consumer", consumer)); _isolated.Add(0, Tag("consumer", consumer)); }
    }

    // ---------- Recorded where the work happens ----------

    /// <summary>One import run reached a final state. Rows are counted for committed runs only: a preview's rows come again with its commit.</summary>
    public void ImportFinished(string site, string adapter, string status, bool committed, int accepted, int rejected, int duplicate, TimeSpan elapsed)
    {
        var s = Tag("site", Bounded("site", site, MaxSites));
        var a = Tag("adapter", Bounded("adapter", adapter, MaxAdapters));
        _importRuns.Add(1, s, a, Tag("status", status));
        _importDuration.Record(elapsed.TotalSeconds, a);
        if (!committed) return;
        _importRows.Add(accepted, s, a, Tag("outcome", "accepted"));
        _importRows.Add(rejected, s, a, Tag("outcome", "rejected"));
        _importRows.Add(duplicate, s, a, Tag("outcome", "duplicate"));
    }

    public void ImportConflicts(string site, int count) { if (count > 0) _importConflicts.Add(count, Tag("site", Bounded("site", site, MaxSites))); }

    public void ReportFinished(string kind, string status, TimeSpan? elapsed)
    {
        var k = Tag("kind", Bounded("kind", kind, MaxReportKinds));
        _reportRuns.Add(1, k, Tag("status", status));
        if (elapsed is { } time) _reportDuration.Record(time.TotalSeconds, k);
    }

    public void DeliveryRetried(string consumer) => _retries.Add(1, Tag("consumer", consumer));
    public void DeliveryIsolated(string consumer) => _isolated.Add(1, Tag("consumer", consumer));
    public void ConsumerConnected(string consumer, bool connected) => _consumers[consumer] = connected;
    /// <summary>A worker loop completed one pass without an error.</summary>
    public void RoleSucceeded(string role, DateTimeOffset at) => _roles[role] = at;

    // ---------- Gauges ----------

    public void Publish(GaugeSnapshot snapshot) => _snapshot = snapshot;

    private IEnumerable<Measurement<double>> Observe(string name) => name switch
    {
        "cove_worker_consumer_connected" => _consumers.Select(c => new Measurement<double>(c.Value ? 1 : 0, Tag("consumer", c.Key))),
        "cove_worker_role_last_success_timestamp_seconds" => _roles.Select(r => new Measurement<double>(r.Value.ToUnixTimeMilliseconds() / 1000.0, Tag("role", r.Key))),
        _ => _snapshot.Of(name),
    };

    // ---------- Label hygiene ----------

    /// <summary>Returns the value while fewer than <paramref name="max"/> distinct ones were seen for the label, afterwards <see cref="Other"/>.</summary>
    public string Bounded(string label, string value, int max)
    {
        lock (_seen)
        {
            if (!_seen.TryGetValue(label, out var known)) _seen[label] = known = new HashSet<string>(StringComparer.Ordinal);
            if (known.Contains(value)) return value;
            if (known.Count >= max) return Other;
            known.Add(value);
            return value;
        }
    }

    /// <summary>Folds the open set of failure codes into five classes.</summary>
    public static string FailureReason(string? code) => code switch
    {
        "unsupported_schema" or "adapter_changed" or "source_identity_changed" or "invalid_checkpoint" => "schema_drift",
        "source_unavailable" or "login_failed" or "permission_denied" or "credential_unavailable" or "invalid_configuration" or "interrupted_transfer" => "source_access",
        "malformed_document" or "missing_field" or "invalid_value" or "limit_exceeded" or "prohibited_content" or "no_acceptable_rows" => "content",
        "delivery_exhausted" => "delivery_exhausted",
        _ => "other",
    };

    public static KeyValuePair<string, object?> Tag(string name, string value) => new(name, value);

    public void Dispose() => Meter.Dispose();
}

/// <summary>One consistent set of gauge values. Values that land on the same labels are added up or the larger one is kept.</summary>
public sealed class GaugeSnapshot
{
    private readonly Dictionary<string, Dictionary<string, (double Value, KeyValuePair<string, object?>[] Tags)>> _values = new(StringComparer.Ordinal);

    public void Add(string name, double value, params KeyValuePair<string, object?>[] tags) => Merge(name, value, tags, static (a, b) => a + b);
    public void Max(string name, double value, params KeyValuePair<string, object?>[] tags) => Merge(name, value, tags, Math.Max);

    private void Merge(string name, double value, KeyValuePair<string, object?>[] tags, Func<double, double, double> merge)
    {
        if (!CoveMetrics.Gauges.ContainsKey(name)) throw new ArgumentException("Unknown gauge.", nameof(name));
        if (!_values.TryGetValue(name, out var series)) _values[name] = series = new(StringComparer.Ordinal);
        var key = string.Join('\u001f', tags.Select(t => t.Key + "=" + t.Value));
        series[key] = series.TryGetValue(key, out var old) ? (merge(old.Value, value), tags) : (value, tags);
    }

    public IEnumerable<Measurement<double>> Of(string name) => _values.TryGetValue(name, out var series) ? series.Values.Select(v => new Measurement<double>(v.Value, v.Tags)) : [];
}
