using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>What leaves the figures with a connection, and what stays because another connection has it too.</summary>
public sealed record RemovalCounts(int Systems, int Services, int Assets, int Flows, int ScanResults, int Certificates, int Facts, int Shared);
public sealed record RemovalPreview(Guid Id, string Name, string Version, RemovalCounts Counts, int Divers, bool Busy);

/// <summary>
/// Removes a connection together with what only it brought. Its rows are retired the way a complete snapshot retires what
/// it no longer carries: dated, kept, and out of every current figure. What another connection also holds goes on under
/// that connection. Nothing is deleted from the evidence, from the audit trail or from another connection.
/// </summary>
public sealed partial class ConnectionRemoval(CoveDbContext db, ISiteContext site, IdentityReconciler identities, IdentityReview review, EventReconciler events, TrafficDiscovery discovery,
    RecordPublisher publisher, TimeProvider clock)
{
    [GeneratedRegex("[0-9a-f]{64}$", RegexOptions.IgnoreCase)]
    private static partial Regex Fingerprint();

    private Task<bool> BusyAsync(Guid id, CancellationToken ct) => db.ImportRuns.AnyAsync(r => r.SourceInstanceId == id && (r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running), ct);

    public async Task<RemovalPreview> PreviewAsync(Guid id, CancellationToken ct)
    {
        var source = await db.SourceInstances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.RemovedAt == null, ct) ?? throw WorkflowException.NotFound("Connection");
        return new RemovalPreview(source.Id, source.Name, WorkflowService.Version(source.RowVersion), await CountAsync(id, ct),
            await db.Divers.CountAsync(d => d.SourceInstanceId == id && d.Status != DiverStatus.Revoked, ct), await BusyAsync(id, ct));
    }

    private async Task<RemovalCounts> CountAsync(Guid id, CancellationToken ct)
    {
        var shared = 0;
        // A row goes when it counts and no other connection holds the same thing.
        async Task<int> Only<T>(DbSet<T> set) where T : NativeEntity
        {
            var twins = set.Where(o => o.SupersededById != null);
            var held = await set.CountAsync(e => e.SourceInstanceId == id && (e.RetiredAt == null || (e.SupersededById != null && set.Any(o => o.Id == e.SupersededById && o.RetiredAt == null))), ct);
            var alone = await set.CountAsync(e => e.SourceInstanceId == id && e.RetiredAt == null && !twins.Any(o => o.SupersededById == e.Id), ct);
            shared += held - alone;
            return alone;
        }
        var flows = db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted);
        var sent = await flows.CountAsync(f => f.SourceInstanceId == id && (f.RetiredAt == null || f.SupersededById != null), ct);
        var sole = await flows.CountAsync(f => f.SourceInstanceId == id && f.RetiredAt == null && !flows.Any(o => o.SupersededById == f.Id), ct);
        shared += sent - sole;
        var (gone, kept) = await CertificatesAsync(id, ct);
        shared += kept.Count;
        return new RemovalCounts(await Only(db.Systems), await Only(db.Services), await Only(db.Assets), sole, await Only(db.ScanResults), gone.Count,
            await Only(db.EvidenceFacts) + await Only(db.SupplierStatements) + await Only(db.BomDocuments), shared);
    }

    /// <summary>Certificates this connection reported: those nobody else reports, and the others with the records that still describe them, oldest first.</summary>
    private async Task<(List<string> Gone, Dictionary<string, List<Guid>> Kept)> CertificatesAsync(Guid id, CancellationToken ct)
    {
        var said = await (from r in db.SourceRecordRevisions.AsNoTracking()
                          where r.RecordKind == RecordKinds.Certificate && !r.AmbiguousContent
                          join s in db.SourceInstances.AsNoTracking() on r.SourceInstanceId equals s.Id
                          where s.RemovedAt == null
                          orderby r.ObservedAt ?? r.IngestedAt
                          select new { r.Id, r.SourceInstanceId, r.NativeKey }).ToListAsync(ct);
        var by = said.ToLookup(r => Fingerprint().Match(r.NativeKey).Value.ToLowerInvariant());
        var mine = by.Where(g => g.Key.Length > 0 && g.Any(r => r.SourceInstanceId == id)).ToList();
        return ([.. mine.Where(g => g.All(r => r.SourceInstanceId == id)).Select(g => g.Key)],
            mine.Where(g => g.Any(r => r.SourceInstanceId != id)).ToDictionary(g => g.Key, g => g.Where(r => r.SourceInstanceId != id).Select(r => r.Id).ToList()));
    }

    public async Task<RemovalCounts> RemoveAsync(Guid id, string? typedName, string? version, CancellationToken ct) =>
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await identities.LockAsync(ct);
            var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.Id == id && s.RemovedAt == null, ct) ?? throw WorkflowException.NotFound("Connection");
            if (!string.Equals(typedName?.Trim(), source.Name, StringComparison.Ordinal)) throw WorkflowException.Invalid("name_mismatch", "Type the connection's name exactly as it is shown to remove it.");
            if (version is null) throw WorkflowException.Invalid("version_required", "State the version of the connection you are removing, as returned when you last read it.");
            if (!string.Equals(WorkflowService.Version(source.RowVersion), version, StringComparison.OrdinalIgnoreCase)) throw WorkflowException.Conflict("stale_version", "The connection changed after you read it. Read it again and retry.");
            if (await BusyAsync(id, ct)) throw WorkflowException.Conflict("import_running", "A delivery of this connection is still being read. Wait until it is finished, then remove the connection.");
            var now = clock.GetUtcNow();
            var counts = await CountAsync(id, ct);
            var (gone, kept) = await CertificatesAsync(id, ct);

            source.RemovedAt = now;
            source.Paused = true;
            source.ScheduleMinutes = null;
            source.NextRunAt = null;
            foreach (var d in await db.Divers.Where(d => d.SourceInstanceId == id && d.Status != DiverStatus.Revoked).ToListAsync(ct))
            {
                d.Status = DiverStatus.Revoked; d.RevokedAt = now; d.EnrolTokenHash = null; d.EnrolTokenExpiresAt = null; d.KeyHash = null;
                db.AuditEvents.Add(Audit.Event(site, now, "diver.revoked", "diver", d.Id.ToString(), null, new { d.Code }));
            }
            db.AuditEvents.Add(Audit.Event(site, now, "connector.removed", "connector", id.ToString(), null,
                new { source.Code, source.Name, counts.Systems, counts.Services, counts.Assets, counts.Flows, counts.ScanResults, counts.Certificates, counts.Facts, counts.Shared }));
            await db.SaveChangesAsync(ct);

            var assets = await db.Assets.Where(a => a.SourceInstanceId == id && a.RetiredAt == null).Select(a => a.Id).ToListAsync(ct);
            var released = new List<Guid>(assets);
            released.AddRange(await db.Services.Where(a => a.SourceInstanceId == id && a.RetiredAt == null).Select(a => a.Id).ToListAsync(ct));
            released.AddRange(await db.ServiceSegments.Where(a => a.SourceInstanceId == id && a.RetiredAt == null).Select(a => a.Id).ToListAsync(ct));
            var endpoints = db.Endpoints.Where(e => (e.RetiredAt == null || e.SupersededById != null) && db.Assets.Any(a => a.Id == e.AssetId && a.SourceInstanceId == id));
            released.AddRange(await endpoints.Select(e => e.Id).ToListAsync(ct));
            await endpoints.ExecuteUpdateAsync(u => u.SetProperty(e => e.RetiredAt, now).SetProperty(e => e.SupersededById, (Guid?)null), ct);
            await RetireAsync(db.Systems); await RetireAsync(db.Services); await RetireAsync(db.Assets); await RetireAsync(db.Deployments); await RetireAsync(db.ServiceSegments); await RetireAsync(db.Relationships);
            await RetireAsync(db.CaptureHealth); await RetireAsync(db.ScanResults); await RetireAsync(db.BomDocuments); await RetireAsync(db.BomComponents); await RetireAsync(db.BomDependencies);
            await RetireAsync(db.SupplierStatements); await RetireAsync(db.EvidenceFacts);

            // Connection events: one that another source also reported is counted under that source from now on.
            var all = db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted);
            var promoted = await all.Where(f => f.SupersededById != null && f.SourceInstanceId != id && all.Any(o => o.Id == f.SupersededById && o.SourceInstanceId == id)).Select(f => f.Id).ToListAsync(ct);
            await db.MatchCandidates.Where(m => m.SubjectKind == "flow" && m.Status == "open" && all.Any(f => f.Id == m.SubjectId && f.SourceInstanceId == id)).ExecuteDeleteAsync(ct);
            await all.Where(f => f.SourceInstanceId == id && (f.RetiredAt == null || f.SupersededById != null)).ExecuteUpdateAsync(u => u.SetProperty(f => f.RetiredAt, now).SetProperty(f => f.SupersededById, (Guid?)null)
                .SetProperty(f => f.ClientAssetId, (Guid?)null).SetProperty(f => f.EndpointId, (Guid?)null).SetProperty(f => f.SegmentId, (Guid?)null).SetProperty(f => f.ServiceId, (Guid?)null)
                .SetProperty(f => f.MatchStatus, MatchStatus.Unresolved), ct);
            foreach (var batch in promoted.Chunk(1000))
                await all.Where(f => batch.Contains(f.Id)).ExecuteUpdateAsync(u => u.SetProperty(f => f.RetiredAt, (DateTimeOffset?)null).SetProperty(f => f.SupersededById, (Guid?)null), ct);

            // Certificates: what others also report is described by what they said, and only by that.
            await db.CertificateUses.Where(x => x.SourceInstanceId == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.RetiredAt, now), ct);
            foreach (var batch in gone.Chunk(1000)) await db.Certificates.Where(c => batch.Contains(c.Sha256)).ExecuteUpdateAsync(u => u.SetProperty(c => c.RetiredAt, now), ct);
            foreach (var batch in kept.Chunk(200))
            {
                var shas = batch.Select(b => b.Key).ToList();
                var revisionIds = batch.SelectMany(b => b.Value).ToList();
                var revisions = await db.SourceRecordRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
                var rows = await db.Certificates.Where(c => shas.Contains(c.Sha256)).ToDictionaryAsync(c => c.Sha256, ct);
                foreach (var (sha, from) in batch)
                {
                    if (!rows.TryGetValue(sha, out var c)) continue;
                    c.SubjectCommonName = c.SubjectAlternativeNamesJson = c.IssuerCommonName = c.IssuerSha256 = c.SerialNumber = c.SubjectKeyAlgorithm = c.SignatureAlgorithm = c.Template = null;
                    c.NotBefore = c.NotAfter = null;
                    c.SubjectKeyBits = null;
                    foreach (var (r, n) in from.Select((revision, i) => (revisions[revision], i)))
                    {
                        var record = (CertificateRecord)Canonical.Deserialize(r.ExtractJson);
                        if (n == 0) { c.SourceInstanceId = r.SourceInstanceId; c.Origin = record.Origin; c.EvidenceState = record.EvidenceState; }
                        RecordPublisher.Describe(c, record, r.Id, r.ObservedAt ?? r.IngestedAt);
                    }
                }
                await db.SaveChangesAsync(ct);
            }
            db.ChangeTracker.Clear();

            // What this connection stood for: a copy found in traffic, or another connection's own row, counts again.
            await discovery.RestoreAsync(assets, ct);
            await discovery.SupersedeAsync(now, ct);
            var moved = await identities.ReconcileAsync(now, ct);
            var flows = new HashSet<Guid>(promoted);
            flows.UnionWith(moved.FlowIds);
            flows.UnionWith(await identities.ReleaseAsync(released, ct));
            flows.UnionWith(await events.PairAsync(promoted, now, ct));
            await review.SettleAsync(flows, now, ct);
            await RediscoverAsync(now, ct);
            await tx.CommitAsync(ct);
            return counts;

            async Task RetireAsync<T>(DbSet<T> set) where T : NativeEntity =>
                await set.Where(e => e.SourceInstanceId == id && (e.RetiredAt == null || e.SupersededById != null))
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.RetiredAt, now).SetProperty(e => e.SupersededById, (Guid?)null), ct);
        });

    /// <summary>What other computers' own traffic shows was kept under the removed connection when it was first to see it. It is found again from their connections.</summary>
    private async Task RediscoverAsync(DateTimeOffset now, CancellationToken ct)
    {
        var watching = await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null && db.Divers.Any(d => d.SourceInstanceId == s.Id) && db.Flows.Any(f => f.SourceInstanceId == s.Id && f.MatchStatus != MatchStatus.Matched)).ToListAsync(ct);
        var again = false;
        foreach (var source in watching)
        {
            if (!await discovery.AppliesAsync(source, ct) || await db.ImportRuns.AsNoTracking().Where(r => r.SourceInstanceId == source.Id && r.Mode == "commit").OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct) is not { } run) continue;
            var waiting = await db.Flows.Where(f => f.SourceInstanceId == source.Id && f.MatchStatus != MatchStatus.Matched).Select(f => f.Id).ToListAsync(ct);
            foreach (var (home, records) in await discovery.RecordsAsync(source, waiting, DateTimeOffset.MinValue, ct))
            {
                await publisher.ApplyChunkAsync(run, home, records, now, new RecordPublisher.Result(), ct, namesAreApproved: true);
                await publisher.LinkInventoryAsync(home.Id, ct);
                again = true;
            }
        }
        if (again) await review.SettleAsync([], now, ct);
    }
}
