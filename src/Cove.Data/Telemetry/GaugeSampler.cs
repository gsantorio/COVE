using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Telemetry;

/// <summary>The certificate COVE answers with on HTTPS. Only the API has one, and only where no ingress or proxy ends HTTPS before it.</summary>
public interface IOwnCertificate
{
    DateTimeOffset? NotAfter { get; }
}

/// <summary>
/// Measures everything that needs a query or a file, at most once per <see cref="MonitoringOptions.SampleSeconds"/> and only
/// when someone scrapes. The queries read one snapshot of the database: a long import neither blocks them nor is blocked. They run inside each site's own scope because row-level security shows nothing without one.
/// </summary>
public sealed class GaugeSampler(IServiceScopeFactory scopes, CoveMetrics metrics, CoveOptions options, MonitoringOptions monitoring, TimeProvider clock, IServiceProvider services, ILogger<GaugeSampler> log) : IDisposable
{
    /// <summary>
    /// Marker the backup tool writes to the evidence store root (the bucket root with S3) after a backup has completed:
    /// <c>{"completedAt":"2026-12-22T02:00:00Z"}</c>. Other properties are ignored. With files in the database it is <see cref="InstanceState.LastBackupAt"/>.
    /// </summary>
    public const string BackupMarker = ".cove-last-backup.json";
    /// <summary>Topic of a job and the queue label it is counted under.</summary>
    private static readonly (string Topic, string Queue)[] Queues = [("import.run", "import"), ("report.run", "report")];
    private const int MaxMarkerBytes = 64 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _sampledAt;

    public async Task EnsureFreshAsync(CancellationToken ct)
    {
        if (Fresh()) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (Fresh()) return;
            // Not tied to the scrape: a scraper that hangs up must not leave the next one without values.
            metrics.Publish(await SampleAsync());
            _sampledAt = clock.GetTimestamp();
        }
        finally { _gate.Release(); }
    }

    private bool Fresh() => _sampledAt != 0 && clock.GetElapsedTime(_sampledAt) < TimeSpan.FromSeconds(monitoring.SampleSeconds);

    private async Task<GaugeSnapshot> SampleAsync()
    {
        using var timeout = new CancellationTokenSource(Limit);
        GaugeSnapshot snapshot;
        try
        {
            snapshot = new GaugeSnapshot();
            await DatabaseAsync(snapshot, timeout.Token);
            snapshot.Max("cove_database_up", 1);
        }
        catch (Exception ex)
        {
            // Half a sample would look like empty queues. Without the database every gauge read from it is absent.
            log.LogWarning("The database could not be measured: {Error}", ex.GetType().Name);
            snapshot = new GaugeSnapshot();
            snapshot.Max("cove_database_up", 0);
        }
        if (options.EvidenceStore.Kind == "Directory" && options.EvidenceStore.DirectoryPath is { Length: > 0 } root) EvidenceVolume(snapshot, Path.GetFullPath(root));
        await BackupAsync(snapshot);
        Certificates(snapshot);
        if (services.GetService<IOwnCertificate>()?.NotAfter is { } end) snapshot.Max("cove_server_certificate_not_after_timestamp_seconds", end.ToUnixTimeSeconds());
        return snapshot;
    }

    private async Task DatabaseAsync(GaugeSnapshot to, CancellationToken ct)
    {
        List<(Guid Id, string Code)> sites;
        var now = clock.GetUtcNow();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            await db.Database.OpenConnectionAsync(ct);
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "SELECT 1";
                var started = Stopwatch.GetTimestamp();
                await command.ExecuteScalarAsync(ct);
                to.Max("cove_database_latency_seconds", Stopwatch.GetElapsedTime(started).TotalSeconds);
            }
            sites = [.. (await db.Sites.AsNoTracking().OrderBy(s => s.Code).Select(s => new { s.Id, s.Code }).ToListAsync(ct)).Select(s => (s.Id, s.Code))];
            // Present with no site yet as well. Each site adds its own below.
            foreach (var (_, queue) in Queues) to.Add("cove_queue_dead", 0, CoveMetrics.Tag("queue", queue));
        }

        var failed = 0;
        foreach (var (id, code) in sites)
        {
            var site = new GaugeSnapshotPart();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "metrics", "system");
                var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
                await SnapshotAsync(db, async () => { site.Clear(); await SiteAsync(db, code, now, site, ct); return true; }, ct);
                site.CopyTo(to);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                log.LogWarning("Site {Site} could not be measured: {Error}", code, ex.GetType().Name);
            }
        }
        to.Max("cove_metrics_sites_failed", failed);
    }

    private static Task<T> SnapshotAsync<T>(CoveDbContext db, Func<Task<T>> read, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var result = await read();
            await tx.CommitAsync(ct);
            return result;
        });

    private async Task SiteAsync(CoveDbContext db, string code, DateTimeOffset now, GaugeSnapshotPart to, CancellationToken ct)
    {
        var site = CoveMetrics.Tag("site", metrics.Bounded("site", code, CoveMetrics.MaxSites));
        var since = now.AddHours(-24);
        // No site label: an alert on it is about the workers.
        var dead = await db.Outbox.Where(o => o.DeadAt != null).GroupBy(o => o.Topic).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        foreach (var (topic, queue) in Queues) to.Add("cove_queue_dead", dead.GetValueOrDefault(topic), CoveMetrics.Tag("queue", queue));

        // One pass over the runs of the site answers most questions.
        var runs = await db.ImportRuns.GroupBy(r => r.SourceInstanceId).Select(g => new
        {
            g.Key,
            LastGood = g.Max(r => r.Mode == "commit" && (r.Status == ImportStatus.Succeeded || r.Status == ImportStatus.Partial) ? r.FinishedAt : null),
            LastFailed = g.Max(r => r.Mode == "commit" && r.Status == ImportStatus.Failed ? r.FinishedAt : null),
            Open = g.Sum(r => r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running ? 1 : 0),
            OldestOpen = g.Min(r => r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running ? (DateTimeOffset?)r.CreatedAt : null),
            Rejected = g.Sum(r => r.Mode == "commit" ? (long)r.Rejected : 0L),
            Staged = g.Sum(r => r.StagedObjectRef != null ? 1 : 0),
            StagedBytes = g.Sum(r => r.StagedObjectRef != null ? r.ContentLength ?? 0L : 0L),
        }).ToListAsync(ct);
        to.Add("cove_queue_pending", runs.Sum(r => r.Open), site, CoveMetrics.Tag("queue", "import"));
        to.Max("cove_queue_oldest_age_seconds", Age(now, runs.Min(r => r.OldestOpen)) ?? 0, site, CoveMetrics.Tag("queue", "import"));
        to.Add("cove_quarantine_rows", runs.Sum(r => r.Rejected), site);

        foreach (var s in await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null).Select(s => new { s.Id, s.Code, s.Paused, s.StoppedReason, s.FreshnessLimitMinutes }).ToListAsync(ct))
        {
            // Site and source together are bounded, so one site cannot use up the labels of another with equal source codes.
            var bounded = metrics.Bounded("source", code + "\u001f" + s.Code, CoveMetrics.MaxSources) == CoveMetrics.Other ? CoveMetrics.Other : s.Code;
            var source = CoveMetrics.Tag("source", bounded);
            var run = runs.FirstOrDefault(r => r.Key == s.Id);
            if (Age(now, run?.LastGood) is { } age) to.Max("cove_source_freshness_age_seconds", age, site, source);
            // One limit cannot stand for several sources, so none is stated for the merged rest.
            if (s.FreshnessLimitMinutes is { } limit && !s.Paused && bounded != CoveMetrics.Other) to.Max("cove_source_freshness_limit_seconds", limit * 60.0, site, source);
            to.Max("cove_source_failing", run?.LastFailed is { } bad && (run.LastGood is not { } good || bad > good) ? 1 : 0, site, source);
            to.Max("cove_source_stopped", s.StoppedReason is null ? 0 : 1, site, source);
        }

        foreach (var reason in new[] { "schema_drift", "source_access", "content", "delivery_exhausted", "other" }) to.Add("cove_import_failures_24h", 0, site, CoveMetrics.Tag("reason", reason));
        foreach (var f in await db.ImportRuns.Where(r => r.Status == ImportStatus.Failed && r.FinishedAt >= since).GroupBy(r => r.FailureCode).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            to.Add("cove_import_failures_24h", f.Count, site, CoveMetrics.Tag("reason", CoveMetrics.FailureReason(f.Key)));

        var reports = await db.ReportJobs.GroupBy(j => 1).Select(g => new
        {
            Open = g.Sum(j => j.Status == "queued" || j.Status == "running" ? 1 : 0),
            OldestOpen = g.Min(j => j.Status == "queued" || j.Status == "running" ? (DateTimeOffset?)j.CreatedAt : null),
            Failed = g.Sum(j => j.Status == "failed" && j.FinishedAt >= since ? 1 : 0),
            Files = g.Sum(j => j.ObjectRef != null ? 1 : 0),
            Bytes = g.Sum(j => j.ObjectRef != null ? j.Length ?? 0L : 0L),
        }).FirstOrDefaultAsync(ct);
        to.Add("cove_queue_pending", reports?.Open ?? 0, site, CoveMetrics.Tag("queue", "report"));
        to.Max("cove_queue_oldest_age_seconds", Age(now, reports?.OldestOpen) ?? 0, site, CoveMetrics.Tag("queue", "report"));
        to.Add("cove_report_failures_24h", reports?.Failed ?? 0, site);

        var staged = CoveMetrics.Tag("area", "staged");
        var finished = CoveMetrics.Tag("area", "reports");
        to.Add("cove_evidence_store_objects", runs.Sum(r => r.Staged), staged);
        to.Add("cove_evidence_store_bytes", runs.Sum(r => r.StagedBytes), staged);
        to.Add("cove_evidence_store_objects", reports?.Files ?? 0, finished);
        to.Add("cove_evidence_store_bytes", reports?.Bytes ?? 0, finished);

        to.Add("cove_conflicts_open", await db.MatchCandidates.CountAsync(m => m.Status == "open", ct), site);
        to.Add("cove_capture_dropped_events", await db.CaptureHealth.Where(c => c.RetiredAt == null).SumAsync(c => c.LossTotal, ct), site);
    }

    private static double? Age(DateTimeOffset now, DateTimeOffset? then) => then is { } t ? Math.Max(0, (now - t).TotalSeconds) : null;

    // ---------- Files ----------

    private void EvidenceVolume(GaugeSnapshot to, string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            to.Max("cove_evidence_volume_free_bytes", drive.AvailableFreeSpace);
            to.Max("cove_evidence_volume_size_bytes", drive.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { log.LogWarning("The evidence volume could not be measured: {Error}", ex.GetType().Name); }
    }

    private async Task BackupAsync(GaugeSnapshot to)
    {
        using var timeout = new CancellationTokenSource(Limit);
        try
        {
            if (options.EvidenceStore.Kind == "Database")
            {
                await using var scope = scopes.CreateAsyncScope();
                var last = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().InstanceState.Select(s => s.LastBackupAt).SingleAsync(timeout.Token);
                if (last is { } completed && Believable(completed, clock.GetUtcNow())) to.Max("cove_backup_age_seconds", Age(clock.GetUtcNow(), completed)!.Value);
                return;
            }
            await using var marker = await OpenMarkerAsync(timeout.Token);
            if (marker is null) return;
            // One byte more than allowed is enough to know that it is too long.
            var buffer = new byte[MaxMarkerBytes + 1];
            var length = await marker.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token);
            if (length <= MaxMarkerBytes && BackupCompletedAt(buffer.AsMemory(0, length), clock.GetUtcNow()) is { } at) to.Max("cove_backup_age_seconds", Age(clock.GetUtcNow(), at)!.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or System.Data.Common.DbException or InvalidOperationException) { log.LogWarning("The backup marker could not be read: {Error}", ex.GetType().Name); }
    }

    private async Task<Stream?> OpenMarkerAsync(CancellationToken ct)
    {
        // Resolved here because the client exists only for an S3 store.
        if (!EvidenceAccess.Granted(options)) return null;
        if (options.EvidenceStore.Kind == "S3") return await services.GetRequiredService<S3Client>().GetAsync(BackupMarker, ct);
        var path = Path.Combine(options.EvidenceStore.DirectoryPath!, BackupMarker);
        return File.Exists(path) ? File.OpenRead(path) : null;
    }

    private static bool Believable(DateTimeOffset completed, DateTimeOffset now) => completed <= now.AddMinutes(5);

    /// <summary>The time in the marker, or null when it cannot be trusted: not JSON, not UTC, or in the future.</summary>
    public static DateTimeOffset? BackupCompletedAt(ReadOnlyMemory<byte> marker, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(marker);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("completedAt", out var value) || value.ValueKind != JsonValueKind.String) return null;
            var text = value.GetString()!;
            if (!text.EndsWith('Z') || !value.TryGetDateTimeOffset(out var at)) return null;
            return Believable(at, now) ? at : null;
        }
        catch (JsonException) { return null; }
    }

    private void Certificates(GaugeSnapshot to)
    {
        foreach (var (name, path) in monitoring.Certificates)
        {
            var label = CoveMetrics.Tag("certificate", name);
            try
            {
                // Reads the first certificate block only. For a chain file that is the server's own certificate.
                using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(path));
                to.Max("cove_certificate_not_after_timestamp_seconds", new DateTimeOffset(certificate.NotAfter).ToUnixTimeSeconds(), label);
                to.Max("cove_certificate_readable", 1, label);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
            {
                to.Max("cove_certificate_readable", 0, label);
                log.LogWarning("Certificate {Certificate} could not be read: {Error}", name, ex.GetType().Name);
            }
        }
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Values of one site, held back until all of them were read. A retry or a failure half way leaves nothing behind.</summary>
    private sealed class GaugeSnapshotPart
    {
        private readonly List<Action<GaugeSnapshot>> _values = [];
        public void Add(string name, double value, params KeyValuePair<string, object?>[] tags) => _values.Add(s => s.Add(name, value, tags));
        public void Max(string name, double value, params KeyValuePair<string, object?>[] tags) => _values.Add(s => s.Max(name, value, tags));
        public void Clear() => _values.Clear();
        public void CopyTo(GaugeSnapshot target) => _values.ForEach(v => v(target));
    }
}
