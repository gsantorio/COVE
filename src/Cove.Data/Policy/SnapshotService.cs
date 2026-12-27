using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

public sealed record SnapshotSegmentCounts(Guid? ServiceId, Guid? SegmentId, int Hybrid, int PostQuantum, int Classical, int Unknown, int Total, int Confirmed, int ConfirmedPq);
public sealed record SnapshotComparison(string Baseline, string Current, int FlowsOnlyInBaseline, int FlowsOnlyInCurrent, int FlowsInBoth, int SelectionChanged, int CompletionChanged,
    IReadOnlyList<Guid> ChangedFlowIds, IReadOnlyList<SnapshotSegmentDelta> Segments, IReadOnlyList<string> PolicyChanges, IReadOnlyList<string> Notes);
public sealed record SnapshotSegmentDelta(Guid? ServiceId, Guid? SegmentId, SnapshotSegmentCounts? Baseline, SnapshotSegmentCounts? Current, string Coverage);

/// <summary>
/// A dated snapshot freezes the sample: the flow revisions known at the cutoff and how each was matched then.
/// Later imports, rematching or policy changes cannot alter it, so an earlier assessment can always be reproduced.
/// With an earlier cutoff, policies, sources and exclusions are picked by their own dates. A match and a client group keep
/// no history, so the request is refused when either changed after the cutoff: today's value is never saved under an old date.
/// </summary>
public sealed class SnapshotService(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    /// <summary>
    /// Waits for an import that is being published, and keeps the next one waiting. Its rows carry the time their publication began but
    /// appear only when it ends: without the wait a snapshot could freeze without rows that were known at its cutoff.
    /// </summary>
    public Task<Snapshot> CreateAsync(string name, DateTimeOffset from, DateTimeOffset to, DateTimeOffset? asOf, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try { await db.LockInventoryAsync(site.SiteId, LongestWait, "An import is being published.", ct); }
            catch (InvalidOperationException) { throw WorkflowException.Conflict("import_running", "An import is being published, and the snapshot has to wait for it. Try again in a few minutes."); }
            var snapshot = await CreateLockedAsync(name, from, to, asOf, ct);
            await tx.CommitAsync(ct);
            return snapshot;
        });

    /// <summary>Somebody is waiting for the answer.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);

    private async Task<Snapshot> CreateLockedAsync(string name, DateTimeOffset from, DateTimeOffset to, DateTimeOffset? asOf, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) throw WorkflowException.Invalid("name_required", "Give the snapshot a name (200 characters at most).");
        if (to <= from) throw WorkflowException.Invalid("invalid_window", "The window end must be after its start.");
        var now = clock.GetUtcNow();
        var cutoff = asOf ?? now;
        if (cutoff > now) throw WorkflowException.Invalid("cutoff_in_future", "The data cutoff cannot be in the future.");

        var rows = await (from f in db.Flows
                          where f.FirstIngestedAt <= cutoff
                          from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= cutoff).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                              // A name lookup or plain HTTP has no key exchange, so no figure made from a snapshot counts it.
                          where r.ObservedAt >= @from && r.ObservedAt < to && (r.Protocol == null || !Protection.Plain.Contains(r.Protocol))
                          join a in db.Assets on f.ClientAssetId equals a.Id into ja
                          from a in ja.DefaultIfEmpty()
                          orderby f.Id
                          select new { f.Id, RevisionId = r.Id, f.ServiceId, f.SegmentId, a.ClientGroup, f.ClientRelease, f.MatchStatus, ChangedSince = f.MatchedAt > cutoff || db.SourceRecordRevisions.Any(x => x.Id == a.CurrentRevisionId && x.IngestedAt > cutoff), r.ObservedAt, r.SelectedGroup, r.Classification, r.HandshakeCompletion, r.HandshakeSignature, r.SourceRevisionId })
            .AsNoTracking().ToListAsync(ct);
        if (asOf is not null)
        {
            const string Instead = " after that time, and the earlier values were not kept. Save a snapshot of what is known now, or choose a later time.";
            if (rows.Count(r => r.ChangedSince) is > 0 and var changed)
                throw WorkflowException.Conflict("cutoff_not_reproducible", $"What was known at {cutoff:yyyy-MM-dd HH:mm} UTC can no longer be shown. The match or the client details of {changed} of {rows.Count} traffic records changed{Instead}");
            // Dismissing something COVE had added takes its matches away and leaves no date on the flows.
            if (await db.AuditEvents.AnyAsync(e => e.SiteId == site.SiteId && e.Action == "discovery.dismissed" && e.At > cutoff, ct))
                throw WorkflowException.Conflict("cutoff_not_reproducible", $"What was known at {cutoff:yyyy-MM-dd HH:mm} UTC can no longer be shown. Something that had been added from traffic was removed{Instead}");
        }

        var snapshot = new Snapshot { Name = name.Trim(), WindowFrom = from, WindowTo = to, DataCutoff = cutoff, Status = "ready", CreatedBy = site.Actor, CreatedAt = now };
        db.Snapshots.Add(snapshot);
        db.SnapshotFlows.AddRange(rows.Select(r => new SnapshotFlow
        {
            SnapshotId = snapshot.Id,
            FlowId = r.Id,
            FlowRevisionId = r.RevisionId,
            ServiceId = r.ServiceId,
            SegmentId = r.SegmentId,
            ClientGroup = r.ClientGroup,
            ClientRelease = r.ClientRelease,
            MatchStatus = r.MatchStatus,
            ObservedAt = r.ObservedAt,
            SelectedGroup = r.SelectedGroup,
            KeyClass = r.Classification,
            Completion = r.HandshakeCompletion,
            HandshakeSignature = r.HandshakeSignature,
        }));

        var sources = await db.SourceInstances.AsNoTracking().Where(s => s.CreatedAt <= cutoff).ToListAsync(ct);
        var lastGood = await db.ImportRuns.AsNoTracking().Where(r => r.Mode == "commit" && (r.Status == ImportStatus.Succeeded || r.Status == ImportStatus.Partial) && r.FinishedAt <= cutoff)
            .GroupBy(r => r.SourceInstanceId).Select(g => new { g.Key, At = g.Max(r => r.FinishedAt) }).ToListAsync(ct);
        var policies = await (from v in db.PolicyVersions.AsNoTracking()
                              where v.ActivatedAt <= cutoff && (v.RetiredAt == null || v.RetiredAt > cutoff)
                              join p in db.PolicyProfiles.AsNoTracking() on v.ProfileId equals p.Id
                              select new { p.Key, v.Number, v.Id }).ToListAsync(ct);
        // Ending an exclusion early overwrites its planned end, so for one that was revoked later the planned end is not known.
        var exclusions = await db.ScopeExclusions.AsNoTracking()
            .Where(e => e.DecidedAt <= cutoff && (e.Status == "approved" || e.Status == "expired" || e.Status == "revoked") && (e.EffectiveFrom == null || e.EffectiveFrom <= cutoff) && e.ExpiresAt > cutoff)
            .Select(e => new { e.SystemId, e.ApprovalReference, ExpiresAt = e.Status == "revoked" ? null : e.ExpiresAt }).ToListAsync(ct);
        var threat = await Planning.PlanningQueries.ThreatDateAsync(db, cutoff, ct);
        // How a source was verified carries no date, so it is only stated when the cutoff is now.
        snapshot.MetadataJson = JsonSerializer.Serialize(new
        {
            timezone = "UTC",
            registryVersion = AlgorithmRegistry.Version,
            sources = sources.OrderBy(s => s.Code, StringComparer.Ordinal).Select(s => new { s.Code, s.AdapterKind, verification = asOf is null ? s.Verification : null, lastGoodRunAt = lastGood.FirstOrDefault(l => l.Key == s.Id)?.At }),
            activePolicies = policies.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new { profile = p.Key, version = p.Number, versionId = p.Id }),
            exclusions,
            threatDate = new { stated = threat is not null, threat?.Date, yearOnly = threat?.YearOnly, threat?.Basis, threat?.SetAt },
            samplingRule = "Every logical flow observed in the window and known at the cutoff, counted once at its newest revision.",
        }, Canonical.Json);
        var summary = Summarize(rows.Select(r => (r.ServiceId, r.SegmentId, r.Classification, r.HandshakeCompletion)));
        snapshot.SummaryJson = JsonSerializer.Serialize(new { flows = rows.Count, matched = rows.Count(r => r.MatchStatus == MatchStatus.Matched), segments = summary }, Canonical.Json);
        // The digest covers the frozen identities, so a restored copy can be compared with the original.
        snapshot.ContentDigest = Canonical.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", rows.Select(r => $"{r.Id:N}|{r.SourceRevisionId:N}|{r.SegmentId:N}|{r.Classification}|{r.HandshakeCompletion}"))));
        db.AuditEvents.Add(Pipeline.Audit.Event(site, now, "snapshot.created", "snapshot", snapshot.Id.ToString(), null, new { from, to, cutoff, flows = rows.Count }));
        await db.SaveChangesAsync(ct);
        return snapshot;
    }

    public static List<SnapshotSegmentCounts> Summarize(IEnumerable<(Guid? ServiceId, Guid? SegmentId, string Class, string Completion)> rows) =>
        [.. rows.GroupBy(r => (r.ServiceId, r.SegmentId)).Select(g =>
        {
            int Count(string c) => g.Count(x => x.Class == c);
            int hybrid = Count(CryptoClass.Hybrid), pq = Count(CryptoClass.PostQuantum), classical = Count(CryptoClass.Classical), total = g.Count();
            var confirmed = g.Where(x => x.Completion == HandshakeCompletion.EndpointConfirmed).ToList();
            return new SnapshotSegmentCounts(g.Key.ServiceId, g.Key.SegmentId, hybrid, pq, classical, total - hybrid - pq - classical, total, confirmed.Count, confirmed.Count(x => AlgorithmRegistry.IsPqSelection(x.Class)));
        }).OrderBy(s => s.ServiceId).ThenBy(s => s.SegmentId)];

    /// <summary>
    /// Baseline comparison. A change in the sample population (flows present in only one snapshot) is reported apart
    /// from an actual change in what the same flow shows, and apart from a change of policy.
    /// </summary>
    public async Task<SnapshotComparison> CompareAsync(Guid baselineId, Guid currentId, CancellationToken ct)
    {
        var baseline = await db.Snapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == baselineId, ct) ?? throw WorkflowException.NotFound("Baseline snapshot");
        var current = await db.Snapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == currentId, ct) ?? throw WorkflowException.NotFound("Current snapshot");
        var a = await db.SnapshotFlows.AsNoTracking().Where(f => f.SnapshotId == baselineId).ToListAsync(ct);
        var b = await db.SnapshotFlows.AsNoTracking().Where(f => f.SnapshotId == currentId).ToListAsync(ct);
        var byFlow = b.ToDictionary(f => f.FlowId);
        var both = a.Where(f => byFlow.ContainsKey(f.FlowId)).ToList();
        var selectionChanged = both.Where(f => byFlow[f.FlowId].SelectedGroup != f.SelectedGroup || byFlow[f.FlowId].KeyClass != f.KeyClass).ToList();
        var completionChanged = both.Where(f => byFlow[f.FlowId].Completion != f.Completion).ToList();
        var sa = Summarize(a.Select(f => (f.ServiceId, f.SegmentId, f.KeyClass, f.Completion)));
        var sb = Summarize(b.Select(f => (f.ServiceId, f.SegmentId, f.KeyClass, f.Completion)));
        var keys = sa.Select(s => (s.ServiceId, s.SegmentId)).Union(sb.Select(s => (s.ServiceId, s.SegmentId))).ToList();
        var deltas = keys.Select(k =>
        {
            var x = sa.FirstOrDefault(s => (s.ServiceId, s.SegmentId) == k);
            var y = sb.FirstOrDefault(s => (s.ServiceId, s.SegmentId) == k);
            return new SnapshotSegmentDelta(k.ServiceId, k.SegmentId, x, y, x is null ? "gained" : y is null ? "lost" : "both");
        }).ToList();
        string Policies(Snapshot s) => s.MetadataJson is null ? "[]" : JsonDocument.Parse(s.MetadataJson).RootElement.TryGetProperty("activePolicies", out var p) ? p.GetRawText() : "[]";
        var policyChanges = Policies(baseline) == Policies(current) ? new List<string>() : ["The active policy versions differ between the two snapshots: baseline " + Policies(baseline) + ", current " + Policies(current) + "."];
        var notes = new List<string>();
        if (baseline.WindowFrom != current.WindowFrom || baseline.WindowTo != current.WindowTo) notes.Add("The snapshots cover different time windows, so most differences come from other connections being seen.");
        // Snapshots saved before COVE kept a threat date say nothing about it, so there is nothing to compare.
        if (Threat(baseline) is { } before && Threat(current) is { } after && before != after) notes.Add($"The assumed threat date differs: {before} in the baseline, {after} in the current snapshot.");
        static string? Threat(Snapshot s) => s.MetadataJson is null || !JsonDocument.Parse(s.MetadataJson).RootElement.TryGetProperty("threatDate", out var t) ? null
            : t.TryGetProperty("date", out var d) ? t.GetProperty("yearOnly").GetBoolean() ? d.GetString()![..4] : d.GetString() : "not set";
        return new SnapshotComparison(baseline.PublicId, current.PublicId, a.Count - both.Count, b.Count - both.Count, both.Count, selectionChanged.Count, completionChanged.Count,
            [.. selectionChanged.Concat(completionChanged).Select(f => f.FlowId).Distinct()], deltas, policyChanges, notes);
    }
}
