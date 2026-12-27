using System.Diagnostics;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Data.Storage;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Pipeline;

/// <summary>
/// Runs one import: validate and stage incrementally, then publish atomically.
/// Safe to run again for the same run ID: a finished run is a no-op and an interrupted run restarts from clean staging,
/// so a redelivered message can never double count.
/// Two workers can hold the same run for a while: one that was paused does not know that its lease ended. So each attempt writes its own
/// mark on the run, and every write of an attempt first locks the run and looks for that mark. The lock is held to the commit: a new
/// attempt waits for a publication that is under way, and an attempt that was replaced can write nothing more.
/// </summary>
public sealed class ImportProcessor(CoveDbContext db, IEvidenceStore store, ISiteContext site, IAdapterRegistry adapters, RecordPublisher publisher,
    Correlator correlator, TrafficDiscovery discovery, IdentityReconciler identities, EventReconciler events, Policy.PolicyEvaluator evaluator, Queries.CapabilityHistory history, ISecretResolver secrets, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger<ImportProcessor> log)
{
    private const int ChunkSize = 500;

    /// <summary>G4 metrics: the run this call brought to a final state; null when it found nothing to do.</summary>
    private ImportRun? _finished;
    /// <summary>This attempt's mark on the run.</summary>
    private Guid _attempt;
    /// <summary>How long an attempt waits for the one before it to finish publishing.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(5);

    /// <summary>Test hook: invoked inside the publishing transaction, before it is closed.</summary>
    public Func<Task>? BeforePublished { get; set; }

    public async Task ProcessAsync(Guid importRunId, CancellationToken ct)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        // G4 metrics and logs: measured around the work, recorded once per finished run.
        var started = Stopwatch.GetTimestamp();
        var code = await codes.GetAsync(db, siteId, ct);
        _finished = null;
        await ProcessRunAsync(importRunId, siteId, ct);
        if (_finished is not { } done) return;
        metrics.ImportFinished(code, done.AdapterKind, done.Status, done.Mode == "commit", done.Accepted, done.Rejected, done.Duplicate, Stopwatch.GetElapsedTime(started));
        log.LogInformation("Import {ImportId} ({Mode}) finished as {Status}: {Total} rows, {Accepted} accepted, {Rejected} rejected, {Duplicate} duplicate. Failure code: {FailureCode}. Correlation: {correlationId}",
            done.PublicId, done.Mode, done.Status, done.Total, done.Accepted, done.Rejected, done.Duplicate, done.FailureCode ?? "none", done.CorrelationId);
    }

    private async Task ProcessRunAsync(Guid importRunId, Guid siteId, CancellationToken ct)
    {
        if (await StartAsync(importRunId, ct) is not { } run) return;
        // Read after the run is this attempt's: an earlier attempt may have moved the checkpoint until then.
        var source = await db.SourceInstances.AsNoTracking().FirstAsync(s => s.Id == run.SourceInstanceId, ct);
        if (source.RemovedAt is not null) { await FailAsync(run, "connection_removed", "The connection was removed before this delivery was read.", ct); return; }
        var registered = adapters.Find(run.AdapterKind);
        var adapter = registered as IFileAdapter;
        var pull = registered as IPullAdapter;
        if (registered is null || (adapter is null && pull is null)) { await FailAsync(run, ErrorCodes.UnsupportedSchema, "No adapter is registered for this source.", ct); return; }
        var descriptor = registered.Describe();
        if (descriptor.AdapterVersion != run.AdapterVersion) { await FailAsync(run, "adapter_changed", "The adapter version changed after the run was accepted.", ct); return; }
        if (adapter is not null && run.StagedObjectRef is null) { await FailAsync(run, "staged_content_missing", "The staged content is no longer available.", ct); return; }

        var manifest = JsonSerializer.Deserialize<FileManifest>(run.ManifestJson ?? "{}", Canonical.Json) ?? new FileManifest { SourceCode = source.Code };
        var limits = new AdapterLimits(options.Limits.MaxUploadBytes, options.Limits.MaxRecordsPerBatch, options.Limits.MaxStringLength, options.Limits.MaxJsonDepth);
        var permitted = source.PermittedEvidenceStates.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var siteCode = await db.Sites.Where(s => s.Id == siteId).Select(s => s.Code).FirstAsync(ct);
        int total = 0, accepted = 0, rejected = 0, duplicate = 0;
        long lastOffset = -1;
        var seenInBatch = new HashSet<(string, string, string, string)>();
        // A template file carries the code of a connection. The connection it was sent to counts, not the file: see FileSource.
        // Left out, the code is filled in. A different one is replaced only when a person checked the file for this connection first
        // (a preview, and the commit of that preview), and never when it is the code of another connection of this site.
        string? declaredSource = null;
        byte[]? adopted = null;
        if (FileSource.Names(descriptor.Kind) && adapter is not null && run.StagedObjectRef is not null && !string.Equals(manifest.Format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            using var held = new MemoryStream();
            await using (var head = await store.OpenStagedAsync(siteId, run.StagedObjectRef, ct)) await head.CopyToAsync(held, ct);
            var bytes = held.ToArray();
            if (FileSource.Read(bytes, options.Limits.MaxJsonDepth) is { } declared)
            {
                declaredSource = declared.Code;
                var checkedByPerson = run.Mode == "preview" || run.PreviewOfRunId is not null;
                var other = declaredSource is { } named && named != source.Code && (!checkedByPerson || await db.SourceInstances.AnyAsync(s => s.Code == named && s.Id != source.Id, ct));
                // A digest in the manifest covers the file as sent. When it does not match, the adapter has to see that file and refuse it.
                var intact = string.IsNullOrWhiteSpace(manifest.ExpectedSha256) || string.Equals(manifest.ExpectedSha256.Trim(), run.ContentDigest, StringComparison.OrdinalIgnoreCase);
                if (!other && intact && declaredSource != source.Code)
                {
                    adopted = FileSource.Write(bytes, declared, source.Code);
                    manifest = manifest with { ExpectedSha256 = null };
                    declaredSource = source.Code;
                }
            }
        }
        const string OtherSource = "The file carries the code of another connection (sourceId). Send it to that connection, or take the sourceId line out of the file. It is then filled in for you.";

        // How old a complete export is decides whether what it leaves out may be retired.
        var complete = run is { Mode: "commit", CompleteSnapshot: true } && source.Authoritative && descriptor.DeletionSemantics == "fullSnapshotTombstone";
        DateTimeOffset? exportedAt = null;
        var olderRows = false;
        if (complete && adapter is not null)
            await using (var head = await store.OpenStagedAsync(siteId, run.StagedObjectRef!, ct)) exportedAt = await SnapshotAge.ExportedAtAsync(head, ct);

        var publishedAccepted = 0;
        try
        {
            if (adapter is not null)
            {
                await using var content = adopted is null ? await store.OpenStagedAsync(siteId, run.StagedObjectRef!, ct) : new MemoryStream(adopted, writable: false);
                var pending = new List<AdapterRow>(ChunkSize);
                await foreach (var row in adapter.ReadAsync(content, manifest, limits, null, ct))
                {
                    pending.Add(row);
                    if (pending.Count >= ChunkSize) { await StageChunkAsync(pending); pending.Clear(); }
                }
                if (pending.Count > 0) await StageChunkAsync(pending);
            }
            else
            {
                // Pull sources: each page's rows and the checkpoint that covers them are committed together,
                // so a restart replays at most the last uncommitted page and never skips one.
                using var config = JsonDocument.Parse(string.IsNullOrWhiteSpace(source.ConfigJson) ? "{}" : source.ConfigJson);
                var connection = new SourceConnection(config.RootElement, secrets.ResolveAsync);
                var full = run.PullKind == "full";
                var checkpoint = full || source.CheckpointJson is null ? null : new Checkpoint(source.CheckpointJson);
                for (var pages = 0; ; pages++)
                {
                    if (pages >= 100_000) throw new AdapterDocumentException("limit_exceeded", "The source returned more pages than one run may read.");
                    var page = await pull!.ReadPageAsync(connection, checkpoint, ChunkSize, full, ct);
                    foreach (var chunk in page.Rows.Chunk(ChunkSize)) await StageChunkAsync([.. chunk]);
                    await PublishAsync(importRunId, source, descriptor, ct, finalize: false, checkpointJson: page.Next.Json);
                    publishedAccepted = accepted;
                    checkpoint = page.Next;
                    if (!page.More) break;
                }
            }
        }
        catch (AdapterDocumentException ex)
        {
            // A bad document must not update current inventory: discard everything staged from it.
            // For a pull source, pages already committed with their checkpoint stay; the unfinished page is discarded.
            await FailAsync(run, ex.Code, ex.Message, ct, async failed =>
            {
                await db.StagedRecords.Where(s => s.ImportRunId == run.Id).ExecuteDeleteAsync(ct);
                if (pull is not null && ex.Code is ErrorCodes.SourceIdentityChanged or ErrorCodes.UnsupportedSchema or "invalid_checkpoint")
                {
                    // The connector stops itself until an operator reconciles the source. It must not keep reading.
                    await db.SourceInstances.Where(x => x.Id == source.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.StoppedReason, ex.Code), ct);
                }
                failed.Total = total; failed.Rejected = rejected; failed.Duplicate = duplicate; failed.Accepted = publishedAccepted;
            });
            return;
        }

        void Counts(ImportRun of) { of.Total = total; of.Accepted = accepted; of.Rejected = rejected; of.Duplicate = duplicate; of.LastSafeOffset = lastOffset; }
        if (run.Mode == "preview")
        {
            _finished = await OwnAsync(run.Id, async mine =>
            {
                Counts(mine);
                await db.StagedRecords.Where(s => s.ImportRunId == run.Id).ExecuteDeleteAsync(ct);
                mine.Status = ImportStatus.Previewed;
                mine.FinishedAt = clock.GetUtcNow();
            }, ct);
            return;
        }
        if (accepted == 0 && duplicate == 0 && rejected > 0)
        {
            // Nothing usable arrived. This must not look like a successful (empty) feed.
            await FailAsync(run, "no_acceptable_rows", "Every row was rejected. See the row diagnostics.", ct, failed => { Counts(failed); return Task.CompletedTask; });
            return;
        }
        await OwnAsync(run.Id, mine => { Counts(mine); return Task.CompletedTask; }, ct);
        await PublishAsync(importRunId, source, descriptor, ct, exportedAt: exportedAt, olderRows: olderRows);
        return;

        async Task StageChunkAsync(List<AdapterRow> rows)
        {
            var candidates = new List<(AdapterRow Row, NormalizedRecord Record, string Kind)>();
            var staged = new List<object>();
            foreach (var row in rows)
            {
                total++;
                lastOffset = row.Offset;
                if (row.Record is null)
                {
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, row.Rejection?.Code ?? ErrorCodes.MalformedRow, row.Rejection?.SafeMessage ?? "The row was rejected.", row.Rejection?.Field);
                    continue;
                }
                var record = row.Record;
                var kind = RecordPublisher.KindOf(record);
                var stated = record switch { SystemRecord s => s.StatedSiteCode, ServiceRecord s => s.StatedSiteCode, AssetRecord a => a.StatedSiteCode, _ => null };
                var state = record switch
                {
                    FlowRecord f => f.EvidenceState,
                    DeploymentRecord d => d.EvidenceState,
                    ScanResultRecord x => x.EvidenceState,
                    CipherInventoryRecord x => x.EvidenceState,
                    CertificateRecord x => x.EvidenceState,
                    CertificateUseRecord x => x.EvidenceState,
                    BomDocumentRecord x => x.EvidenceState,
                    BomComponentRecord x => x.EvidenceState,
                    SupplierStatementRecord x => x.EvidenceState,
                    EvidenceFactRecord x => x.EvidenceState,
                    _ => null,
                };
                if (stated is not null && !string.Equals(stated, siteCode, StringComparison.OrdinalIgnoreCase))
                {
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, ErrorCodes.SiteMismatch, "The row states a different site than the one this source is registered to.", null, kind, record.NativeKey);
                }
                else if (state is not null && !permitted.Contains(state))
                {
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, ErrorCodes.EvidenceStateNotPermitted, "This source is not approved to assert that evidence state.", "evidenceState", kind, record.NativeKey);
                }
                else if (descriptor.Kind == "cove.observations" && record is FlowRecord own && own.Lineage != "cove:" + source.Code)
                {
                    // The batch names a source; it must be the registered source the caller is bound to.
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, ErrorCodes.SiteMismatch, OtherSource, "sourceId", kind, record.NativeKey);
                }
                else if (declaredSource is not null && !string.Equals(declaredSource, source.Code, StringComparison.Ordinal))
                {
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, ErrorCodes.SiteMismatch, OtherSource, "sourceId", kind, record.NativeKey);
                }
                else if (!descriptor.RecordKinds.Contains(kind))
                {
                    rejected++;
                    Outcome(row, RowOutcomeKind.Rejected, ErrorCodes.InvalidValue, "The adapter is not registered to produce this record kind.", null, kind, record.NativeKey);
                }
                else candidates.Add((row, record, kind));
            }

            var keys = candidates.Select(c => c.Record.NativeKey).Distinct().ToList();
            var prior = keys.Count == 0 ? [] : await db.SourceRecordRevisions.AsNoTracking()
                    .Where(r => r.SourceInstanceId == source.Id && r.SourceEpoch == source.SourceEpoch && keys.Contains(r.NativeKey))
                    .Select(r => new { r.RecordKind, r.NativeKey, r.SourceRevision, r.ContentDigest, r.RevisionOrder, r.ObservedAt, r.IngestedAt }).ToListAsync(ct);
            var known = prior.Select(r => (r.RecordKind, r.NativeKey, r.SourceRevision, r.ContentDigest)).ToHashSet();
            // The newest revision held for each record, ranked the way the publisher ranks them.
            var newest = prior.GroupBy(r => (r.RecordKind, r.NativeKey)).ToDictionary(g => g.Key, g => g
                .Select(r => (Order: r.RevisionOrder ?? (r.ObservedAt is { } t ? t.ToUnixTimeMilliseconds() * 1000 + t.Microsecond : 0), r.ContentDigest))
                .OrderBy(r => r.Order).ThenBy(r => r.ContentDigest, StringComparer.Ordinal).Last());
            // A time after its own import is a mistake at the source. Once put right there, it would make every later file look older.
            var lastSeen = !complete ? [] : prior.Where(r => r.ObservedAt <= r.IngestedAt).GroupBy(r => (r.RecordKind, r.NativeKey)).ToDictionary(g => g.Key, g => g.Max(r => r.ObservedAt));
            foreach (var (row, original, kind) in candidates)
            {
                var record = original;
                // This file holds an earlier state of the record than an import before it did.
                olderRows |= lastSeen.TryGetValue((kind, record.NativeKey), out var seen) && record.ObservedAt < seen;
                var identity = (kind, record.NativeKey, record.SourceRevision, record.ContentDigest);
                // A source that names revisions by content sends the same name when a value returns (A, B, then A again).
                // If something else has been newest since, and this copy is later, it is a new revision and gets its own name.
                if (record.RevisionMethod == "digest" && known.Contains(identity) && newest.TryGetValue((kind, record.NativeKey), out var latest)
                    && latest.ContentDigest != record.ContentDigest && RecordPublisher.OrderOf(record) > latest.Order)
                {
                    record = record with { SourceRevision = $"{record.SourceRevision}@{RecordPublisher.OrderOf(record)}" };
                    identity = (kind, record.NativeKey, record.SourceRevision, record.ContentDigest);
                }
                if (known.Contains(identity) || !seenInBatch.Add(identity))
                {
                    duplicate++;
                    Outcome(row, RowOutcomeKind.Duplicate, "duplicate_revision", "This exact revision was already received.", null, kind, record.NativeKey);
                    continue;
                }
                accepted++;
                if (run.Mode == "preview" && accepted <= RecordNames.Kept) Outcome(row, RowOutcomeKind.Accepted, RecordNames.Code, RecordNames.Of(record), null, kind);
                staged.Add(new StagedRecord { ImportRunId = run.Id, Offset = row.Offset, RecordKind = kind, PayloadJson = Canonical.Serialize(record) });
            }
            await OwnAsync(run.Id, _ => { db.AddRange(staged); return Task.CompletedTask; }, ct);

            void Outcome(AdapterRow row, string outcome, string code, string message, string? field, string? kind = null, string? key = null) =>
                staged.Add(new ImportRowOutcome { ImportRunId = run.Id, Offset = row.Offset, RowLocator = row.RowLocator, Outcome = outcome, Code = code, Message = message, Field = field, RecordKind = kind, NativeKey = key });
        }
    }

    private async Task<ImportRun?> StartAsync(Guid runId, CancellationToken ct)
    {
        _attempt = Guid.NewGuid();
        return await TransactAsync(async () =>
        {
            if (!await db.LockImportRunAsync(runId, null, Wait, ct)) { log.LogWarning("Import run {RunId} is not visible in the site in scope; skipping.", runId); return null; }
            var run = await db.ImportRuns.FirstAsync(r => r.Id == runId, ct);
            if (ImportStatus.IsTerminal(run.Status) || run.Status == ImportStatus.Previewed) return null;
            run.AttemptId = _attempt;
            run.Status = ImportStatus.Running;
            run.StartedAt = clock.GetUtcNow();
            run.Total = run.Accepted = run.Rejected = run.Duplicate = run.Unresolved = 0;
            // Clean staging left by an interrupted attempt of this same run.
            await db.StagedRecords.Where(s => s.ImportRunId == runId).ExecuteDeleteAsync(ct);
            await db.ImportRowOutcomes.Where(o => o.ImportRunId == runId).ExecuteDeleteAsync(ct);
            return run;
        }, ct);
    }

    /// <summary>Records that the run will not be tried again. Whoever still works on it can write nothing more.</summary>
    public Task SetAsideAsync(Guid runId, CancellationToken ct) => TransactAsync(async () =>
    {
        if (!await db.LockImportRunAsync(runId, null, Wait, ct)) return null;
        var run = await db.ImportRuns.FirstAsync(r => r.Id == runId, ct);
        if (ImportStatus.IsTerminal(run.Status) || run.Status == ImportStatus.Previewed) return null;
        run.AttemptId = Guid.NewGuid();
        run.Status = ImportStatus.Failed;
        run.FailureCode = JobRequeue.Exhausted;
        run.FailureMessage = "Processing failed repeatedly and the job was set aside. Nothing unfinished was published. After the cause is fixed, the operator can put the job back in the queue with the requeue command; or send the delivery again.";
        run.FinishedAt = clock.GetUtcNow();
        return run;
    }, ct);

    /// <summary>One change of a run that this attempt still holds.</summary>
    private async Task<ImportRun> OwnAsync(Guid runId, Func<ImportRun, Task> change, CancellationToken ct) => (await TransactAsync(async () =>
    {
        var run = await HoldAsync(runId, ct);
        await change(run);
        return run;
    }, ct))!;

    private async Task<ImportRun> HoldAsync(Guid runId, CancellationToken ct) =>
        await db.LockImportRunAsync(runId, _attempt, Wait, ct) ? await db.ImportRuns.FirstAsync(r => r.Id == runId, ct) : throw new ImportTakenOverException();

    private async Task<ImportRun?> TransactAsync(Func<Task<ImportRun?>> work, CancellationToken ct)
    {
        var run = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var changed = await work();
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return changed;
        });
        db.ChangeTracker.Clear();
        return run;
    }

    /// <summary>Publishes the staged batch in one transaction, then purges staging and transient bytes.</summary>
    private async Task PublishAsync(Guid importRunId, SourceInstance source, AdapterDescriptor descriptor, CancellationToken ct, bool finalize = true, string? checkpointJson = null,
        DateTimeOffset? exportedAt = null, bool olderRows = false)
    {
        var siteId = site.SiteId!.Value;
        string? stagedRef;
        var conflicts = 0;
        var strategy = db.Database.CreateExecutionStrategy();
        stagedRef = await strategy.ExecuteAsync(async () =>
        {
            _finished = null;
            conflicts = 0;
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await identities.LockAsync(ct);
            // Held to the commit, so nobody restarts the run underneath this publication.
            var run = await HoldAsync(importRunId, ct);
            // The time these rows are known from. Taken under the inventory lock, it is later than any cutoff a snapshot or a report has read up to.
            var now = clock.GetUtcNow();
            if (!await db.SourceInstances.AnyAsync(s => s.Id == source.Id && s.RemovedAt == null, ct))
            {
                var unread = Fail(run, "connection_removed", "The connection was removed before this delivery was read to the end.");
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                _finished = run;
                return unread;
            }
            var result = new RecordPublisher.Result();
            long after = -1;
            while (true)
            {
                var page = await db.StagedRecords.AsNoTracking().Where(s => s.ImportRunId == importRunId && s.Offset > after).OrderBy(s => s.Offset).Take(ChunkSize).ToListAsync(ct);
                if (page.Count == 0) break;
                after = page[^1].Offset;
                await publisher.ApplyChunkAsync(run, source, [.. page.Select(s => (s.Offset, Canonical.Deserialize(s.PayloadJson)))], now, result, ct);
            }
            foreach (var a in result.AmbiguousRevisions)
                db.ImportRowOutcomes.Add(new ImportRowOutcome { ImportRunId = importRunId, Offset = a.Offset, RowLocator = a.Locator, Outcome = RowOutcomeKind.Accepted, Unresolved = true, Code = ErrorCodes.AmbiguousRevision, Message = "The same source revision arrived with different content. Both are kept; current state is unchanged pending review.", RecordKind = a.Kind, NativeKey = a.NativeKey });
            await db.SaveChangesAsync(ct);

            // Other sources that keep discovered records this import added to; their references are linked below.
            var homes = new List<SourceInstance>();
            // Automatic discovery: what these connections show and inventory does not hold yet is added before they are matched.
            if (result.TouchedFlowIds.Count > 0 && await discovery.AppliesAsync(source, ct))
            {
                // Recent connections of this source that are still unmatched are looked at again, so nothing depends on arrival order.
                var since = now.AddDays(-7);
                var waiting = await db.Flows.Where(f => f.SourceInstanceId == source.Id && f.MatchStatus != MatchStatus.Matched && f.ObservedAt > since).Select(f => f.Id).ToListAsync(ct);
                var found = await discovery.RecordsAsync(source, [.. result.TouchedFlowIds.Union(waiting)], since, ct);
                foreach (var (home, records) in found)
                {
                    await publisher.ApplyChunkAsync(run, home, records, now, result, ct, namesAreApproved: true);
                    if (home.Id != source.Id) homes.Add(home);
                }
                if (found.Count > 0) await db.SaveChangesAsync(ct);
            }

            conflicts = result.AmbiguousRevisions.Count;
            // An event another connection already delivered is counted once; what counts now instead is matched below.
            var correlated = new HashSet<Guid>(result.TouchedFlowIds);
            correlated.UnionWith(await events.PairAsync(result.TouchedFlowIds, now, ct));
            // A partial batch cannot retire absent assets; only a complete authoritative snapshot may.
            // Rows skipped as exact duplicates are still part of the snapshot: they are present, not absent.
            var reconciled = 0;
            var retires = false;
            string? keptBecause = null;
            if (finalize && run.CompleteSnapshot && run.Rejected == 0 && source.Authoritative && descriptor.DeletionSemantics == "fullSnapshotTombstone")
            {
                keptBecause = SnapshotAge.WhyOlder(exportedAt, await SnapshotAge.LastExportAsync(db, source.Id, ct), olderRows);
                retires = keptBecause is null;
            }
            if (retires)
            {
                var unchanged = await db.ImportRowOutcomes.AsNoTracking().Where(o => o.ImportRunId == importRunId && o.Outcome == RowOutcomeKind.Duplicate && o.RecordKind != null && o.NativeKey != null)
                    .Select(o => new { o.RecordKind, o.NativeKey }).ToListAsync(ct);
                foreach (var o in unchanged) RecordPublisher.MarkSeen(result, o.RecordKind!, o.NativeKey!);
                reconciled = await publisher.TombstoneAbsentAsync(source, result, now, ct);
            }
            if (result.InventoryChanged || reconciled > 0)
            {
                await discovery.SupersedeAsync(now, ct);
                await publisher.LinkInventoryAsync(source.Id, ct);
                foreach (var home in homes) await publisher.LinkInventoryAsync(home.Id, ct);
                // The same system, server or address from a second connection is one thing, credited to both.
                correlated.UnionWith((await identities.ReconcileAsync(now, ct)).FlowIds);
                // New inventory can resolve earlier flows; re-evaluate everything not yet matched plus this batch.
                var pending = await correlator.PendingFlowIdsAsync(ct);
                correlated.UnionWith(pending);
            }
            if (correlated.Count > 0) await correlator.CorrelateAsync(correlated, now, ct);

            // Scanner results and certificate uses are tied to inventory; a target that matches nothing stays unresolved and visible.
            if (result.InventoryChanged || reconciled > 0 || result.ScanEvidenceChanged || result.DeclaredEvidenceChanged) await publisher.LinkEvidenceAsync(ct);
            // New or newly matched observations are assessed against the active policies in the same transaction.
            await evaluator.OnFlowsChangedAsync(correlated, ct);
            if (result.ScanEvidenceChanged || result.DeclaredEvidenceChanged) await evaluator.OnScansChangedAsync(importRunId, ct);
            // After the policies were checked: they look at everything this import brought.
            if (result.DeclaredEvidenceChanged) await publisher.FoldCertificateUsesAsync(importRunId, source.Id, ct);
            // The headline server figure can only have changed when servers or scan results did; today's record follows it.
            if (result.InventoryChanged || reconciled > 0 || result.ScanEvidenceChanged)
            {
                await db.SaveChangesAsync(ct);
                await history.RecordAsync(ct);
            }

            if (BeforePublished is not null) await BeforePublished();
            run = await db.ImportRuns.FirstAsync(r => r.Id == importRunId, ct);
            if (checkpointJson is not null)
                await db.SourceInstances.Where(x => x.Id == source.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.CheckpointJson, checkpointJson), ct);
            if (!finalize)
            {
                await db.SaveChangesAsync(ct);
                await db.StagedRecords.Where(s => s.ImportRunId == importRunId).ExecuteDeleteAsync(ct);
                await tx.CommitAsync(ct);
                return null;
            }
            run.Unresolved = await publisher.UnresolvedAsync(run.Id, ct);
            run.Status = run.Rejected > 0 ? ImportStatus.Partial : ImportStatus.Succeeded;
            run.FinishedAt = clock.GetUtcNow();
            var reference = run.StagedObjectRef;
            run.StagedObjectRef = null;
            // A time in the future would make every later export look old.
            if (retires && exportedAt is { } exported) run.ManifestJson = SnapshotAge.Note(run.ManifestJson, exported < now ? exported : now);
            // Before the first row, so that it is read first.
            if (keptBecause is not null)
                db.ImportRowOutcomes.Add(new ImportRowOutcome { ImportRunId = run.Id, Offset = -1, RowLocator = "Whole file", Outcome = RowOutcomeKind.Accepted, Code = SnapshotAge.Code, Message = keptBecause });
            db.AuditEvents.Add(Audit.Event(site, run.FinishedAt.Value, "import.published", "import", run.Id.ToString(), run.CorrelationId,
                new { status = run.Status, run.Total, run.Accepted, run.Rejected, run.Duplicate, run.Unresolved, nothingRetired = keptBecause is null ? null : SnapshotAge.Code }));
            await db.SaveChangesAsync(ct);
            await db.StagedRecords.Where(s => s.ImportRunId == importRunId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            _finished = run;
            return reference;
        });
        metrics.ImportConflicts(await codes.GetAsync(db, siteId, ct), conflicts);
        if (stagedRef is not null) await store.PurgeStagedAsync(siteId, stagedRef, CancellationToken.None);
    }

    private async Task FailAsync(ImportRun run, string code, string message, CancellationToken ct, Func<ImportRun, Task>? change = null)
    {
        string? reference = null;
        _finished = await OwnAsync(run.Id, async mine =>
        {
            if (change is not null) await change(mine);
            reference = Fail(mine, code, message);
        }, ct);
        if (reference is not null) await store.PurgeStagedAsync(site.SiteId!.Value, reference, CancellationToken.None);
    }

    /// <summary>Marks the run failed. Returns the received file, to be purged once this is committed.</summary>
    private string? Fail(ImportRun run, string code, string message)
    {
        run.Status = ImportStatus.Failed;
        run.FailureCode = code;
        run.FailureMessage = message.Length > 1000 ? message[..1000] : message;
        run.FinishedAt = clock.GetUtcNow();
        var reference = run.StagedObjectRef;
        run.StagedObjectRef = null;
        db.AuditEvents.Add(Audit.Event(site, run.FinishedAt.Value, "import.failed", "import", run.Id.ToString(), run.CorrelationId, new { code }));
        return reference;
    }
}

/// <summary>Another attempt works on this import run now. This one stops without a trace in the run.</summary>
public sealed class ImportTakenOverException() : Exception("Another attempt works on this import run now.");
