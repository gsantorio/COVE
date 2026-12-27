using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// Publishes validated records into immutable revisions and rebuildable current-state projections.
/// Works on one chunk at a time inside the caller's transaction. Observation time, never ingest time, orders amendments.
/// </summary>
public sealed partial class RecordPublisher(CoveDbContext db)
{
    public sealed class Result
    {
        public HashSet<Guid> TouchedFlowIds { get; } = [];
        public bool InventoryChanged { get; set; }
        public bool ScanEvidenceChanged { get; set; }
        public bool DeclaredEvidenceChanged { get; set; }
        /// <summary>Native keys seen per record kind, for complete-snapshot tombstones.</summary>
        public Dictionary<string, HashSet<string>> SeenKeys { get; } = new(StringComparer.Ordinal);
        public List<(long Offset, string Locator, string Kind, string NativeKey)> AmbiguousRevisions { get; } = [];
    }

    public static long OrderOf(NormalizedRecord r) =>
        r.RevisionOrder ?? (r.ObservedAt is { } t ? t.ToUnixTimeMilliseconds() * 1000 + t.Microsecond : 0);

    /// <summary>True when (order, digest) is newer than the row's current revision. Ties break on digest so arrival order never matters.</summary>
    private static bool IsNewer(NativeEntity e, long order, string digest) =>
        e.CurrentRevisionId is null || order > e.CurrentRevisionOrder ||
        (order == e.CurrentRevisionOrder && string.CompareOrdinal(digest, e.CurrentDigest) > 0);

    private bool _namesAreApproved;

    public async Task ApplyChunkAsync(ImportRun run, SourceInstance source, IReadOnlyList<(long Offset, NormalizedRecord Record)> chunk,
        DateTimeOffset now, Result result, CancellationToken ct, bool namesAreApproved = false)
    {
        // Set only for records COVE made itself from a sensor's own reports: the name a sensor gives itself needs no second opinion.
        _namesAreApproved = namesAreApproved;
        // Revisions with the same identity but different content are kept and isolated, never merged.
        var keys = chunk.Select(c => c.Record.NativeKey).Distinct().ToList();
        var priorRevisions = await db.SourceRecordRevisions.AsNoTracking()
            .Where(r => r.SourceInstanceId == source.Id && r.SourceEpoch == source.SourceEpoch && keys.Contains(r.NativeKey))
            .Select(r => new { r.RecordKind, r.NativeKey, r.SourceRevision, r.ContentDigest })
            .ToListAsync(ct);
        var sameIdentity = priorRevisions.ToLookup(r => (r.RecordKind, r.NativeKey, r.SourceRevision), r => r.ContentDigest);

        var systems = await LoadAsync(db.Systems, source, chunk.Select(c => c.Record).OfType<SystemRecord>().Select(r => r.NativeKey), ct);
        var services = await LoadAsync(db.Services, source, chunk.Select(c => c.Record).OfType<ServiceRecord>().Select(r => r.NativeKey), ct);
        var assets = await LoadAsync(db.Assets, source, chunk.Select(c => c.Record).OfType<AssetRecord>().Select(r => r.NativeKey), ct);
        var deployments = await LoadAsync(db.Deployments, source, chunk.Select(c => c.Record).OfType<DeploymentRecord>().Select(r => r.NativeKey), ct);
        var segments = await LoadAsync(db.ServiceSegments, source, chunk.Select(c => c.Record).OfType<ServiceSegmentRecord>().Select(r => r.NativeKey), ct);
        var relationships = await LoadAsync(db.Relationships, source, chunk.Select(c => c.Record).OfType<RelationshipRecord>().Select(r => r.NativeKey), ct);
        var health = await LoadAsync(db.CaptureHealth, source, chunk.Select(c => c.Record).OfType<CaptureHealthRecord>().Select(r => r.NativeKey), ct);
        var flowKeys = chunk.Select(c => c.Record).OfType<FlowRecord>().Select(r => r.NativeKey).Distinct().ToList();
        var flows = flowKeys.Count == 0 ? [] : await db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted)
            .Where(f => f.SourceInstanceId == source.Id && f.SourceEpoch == source.SourceEpoch && flowKeys.Contains(f.NativeKey))
            .ToDictionaryAsync(f => f.NativeKey, StringComparer.Ordinal, ct);
        var flowIds = flows.Values.Select(f => f.Id).ToList();
        var flowBest = flowIds.Count == 0 ? [] : (await db.FlowRevisions.AsNoTracking().Where(r => flowIds.Contains(r.FlowId))
                .Select(r => new { r.FlowId, r.RevisionOrder, r.Id }).ToListAsync(ct))
            .GroupBy(r => r.FlowId).ToDictionary(g => g.Key, g => g.Max(x => x.RevisionOrder));

        foreach (var (offset, record) in chunk)
        {
            var kind = KindOf(record);
            Seen(result, kind, record.NativeKey);
            var ambiguous = sameIdentity[(kind, record.NativeKey, record.SourceRevision)].Any(d => d != record.ContentDigest);
            var revision = new SourceRecordRevision
            {
                SourceInstanceId = source.Id,
                SourceEpoch = source.SourceEpoch,
                RecordKind = kind,
                NativeKey = record.NativeKey,
                SourceRevision = record.SourceRevision,
                RevisionMethod = record.RevisionMethod,
                RevisionOrder = record.RevisionOrder,
                ContentDigest = record.ContentDigest,
                ObservedAt = record.ObservedAt,
                OriginalOffset = record.OriginalOffset,
                IngestedAt = now,
                ImportRunId = run.Id,
                RowLocator = record.RowLocator,
                Retained = "extract",
                ExtractJson = Canonical.Serialize(record),
                AmbiguousContent = ambiguous,
            };
            db.SourceRecordRevisions.Add(revision);
            if (ambiguous)
            {
                // Same source revision, different content: keep both, change no projection, send to review.
                result.AmbiguousRevisions.Add((offset, record.RowLocator, kind, record.NativeKey));
                continue;
            }

            var order = OrderOf(record);
            var observed = record.ObservedAt ?? now;
            switch (record)
            {
                case SystemRecord r:
                    {
                        var e = Upsert(systems, db.Systems, r, source, now, () => new SystemRecordEntity { NativeKey = r.NativeKey, Name = r.Name });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.Name = r.Name; e.SystemClass = r.SystemClass; e.Environment = r.Environment; e.Lifecycle = r.Lifecycle;
                            e.Criticality = r.Criticality; e.HighValue = r.HighValue; e.DataSensitivityEndDate = r.DataSensitivityEndDate;
                            Current(e, revision, order, observed);
                            await OwnerAsync("system", e.Id, r.Owner, observed, now, revision.Id, ct);
                        }
                        result.InventoryChanged = true;
                        break;
                    }
                case ServiceRecord r:
                    {
                        var e = Upsert(services, db.Services, r, source, now, () => new BusinessService { NativeKey = r.NativeKey, Name = r.Name });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.Name = r.Name; e.SystemNativeKey = r.SystemNativeKey; e.BusinessImpact = r.BusinessImpact; e.Environment = r.Environment; e.Lifecycle = r.Lifecycle;
                            Current(e, revision, order, observed);
                            await OwnerAsync("service", e.Id, r.Owner, observed, now, revision.Id, ct);
                        }
                        result.InventoryChanged = true;
                        break;
                    }
                case AssetRecord r:
                    {
                        var e = Upsert(assets, db.Assets, r, source, now, () => new Asset { NativeKey = r.NativeKey, Name = r.Name });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.Name = r.Name; e.AssetClass = r.AssetClass; e.OperatingSystem = r.OperatingSystem; e.ClientGroup = r.ClientGroup; e.SystemNativeKey = r.SystemNativeKey;
                            Current(e, revision, order, observed);
                            await AliasesAndEndpointsAsync(e, r, source, observed, now, ct);
                        }
                        result.InventoryChanged = true;
                        break;
                    }
                case DeploymentRecord r:
                    {
                        var e = Upsert(deployments, db.Deployments, r, source, now, () => new Deployment { NativeKey = r.NativeKey, AssetNativeKey = r.AssetNativeKey, Product = r.Product, EvidenceState = r.EvidenceState });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.AssetNativeKey = r.AssetNativeKey; e.Product = r.Product; e.Release = r.Release; e.Provider = r.Provider; e.EvidenceState = r.EvidenceState; e.ArtifactDigest = r.ArtifactDigest;
                            e.ProcessNames = r.ProcessNames.Count == 0 ? null : "|" + string.Join('|', r.ProcessNames.Select(p => p.Trim().ToLowerInvariant())) + "|";
                            e.ObservedAt = r.ObservedAt;
                            Current(e, revision, order, observed);
                        }
                        result.InventoryChanged = true;
                        break;
                    }
                case ServiceSegmentRecord r:
                    {
                        var e = Upsert(segments, db.ServiceSegments, r, source, now, () => new ServiceSegment { NativeKey = r.NativeKey, ServiceNativeKey = r.ServiceNativeKey, Name = r.Name, TargetAssetNativeKey = r.TargetAssetNativeKey, TargetTransport = r.TargetEndpoint.Transport });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.ServiceNativeKey = r.ServiceNativeKey; e.Sequence = r.Sequence; e.Name = r.Name;
                            e.InitiatorAssetNativeKey = r.InitiatorAssetNativeKey; e.InitiatorClientGroup = r.InitiatorClientGroup;
                            e.TargetAssetNativeKey = r.TargetAssetNativeKey; e.TargetHostname = r.TargetEndpoint.Hostname?.Trim().ToLowerInvariant();
                            e.TargetPort = r.TargetEndpoint.Port; e.TargetTransport = r.TargetEndpoint.Transport.ToUpperInvariant(); e.TargetProtocol = r.TargetEndpoint.Protocol;
                            e.CustomerResponsibility = r.CustomerResponsibility; e.ProviderResponsibility = r.ProviderResponsibility;
                            Current(e, revision, order, observed);
                        }
                        result.InventoryChanged = true;
                        break;
                    }
                case RelationshipRecord r:
                    {
                        var e = Upsert(relationships, db.Relationships, r, source, now, () => new Relationship { NativeKey = r.NativeKey, ParentNativeKey = r.ParentNativeKey, ChildNativeKey = r.ChildNativeKey, RelationType = r.RelationType });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.ParentNativeKey = r.ParentNativeKey; e.ChildNativeKey = r.ChildNativeKey; e.RelationType = r.RelationType;
                            Current(e, revision, order, observed);
                        }
                        break;
                    }
                case CaptureHealthRecord r:
                    {
                        var e = Upsert(health, db.CaptureHealth, r, source, now, () => new CaptureHealth { NativeKey = r.NativeKey, Lineage = r.Lineage, RunId = r.RunId, Computer = r.Computer });
                        if (IsNewer(e, order, r.ContentDigest))
                        {
                            e.Status = r.Status; e.ObservedAt = r.ObservedAt; e.CountersJson = JsonSerializer.Serialize(r.Counters, Canonical.Json);
                            e.LossTotal = r.Counters.Where(c => c.Key.EndsWith("_lost", StringComparison.Ordinal) || c.Key is "truncated" or "flow_limit" or "reassembly_limit").Sum(c => c.Value);
                            Current(e, revision, order, observed);
                        }
                        break;
                    }
                case FlowRecord r:
                    {
                        if (!flows.TryGetValue(r.NativeKey, out var flow))
                        {
                            flow = new Flow
                            {
                                SourceInstanceId = source.Id,
                                SourceEpoch = source.SourceEpoch,
                                Lineage = r.Lineage,
                                RunId = r.RunId,
                                FlowKey = r.FlowId,
                                NativeKey = r.NativeKey,
                                Computer = r.Computer,
                                FirstIngestedAt = now,
                                MatchStatus = MatchStatus.Unresolved,
                            };
                            db.Flows.Add(flow);
                            flows[r.NativeKey] = flow;
                        }
                        var cls = AlgorithmRegistry.ClassifyKeyExchange(r.SelectedGroup, r.SelectedGroupId, r.CipherSuiteName);
                        var process = (r.ObservedRole == ObservedRole.Server ? r.DestinationProcess : r.SourceProcess)?.Name;
                        var fr = new FlowRevision
                        {
                            FlowId = flow.Id,
                            SourceRevisionId = revision.Id,
                            RevisionOrder = order,
                            IngestedAt = now,
                            ObservedAt = r.ObservedAt,
                            FirstSeen = r.FirstSeen,
                            LastSeen = r.LastSeen,
                            SourceAddress = r.SourceAddress,
                            SourcePort = r.SourcePort,
                            DestinationAddress = r.DestinationAddress,
                            DestinationPort = r.DestinationPort,
                            Transport = r.Transport?.ToUpperInvariant(),
                            Protocol = r.Protocol,
                            ProtocolVersion = r.ProtocolVersion,
                            Sni = r.Sni?.Trim().ToLowerInvariant(),
                            CipherSuiteName = r.CipherSuiteName,
                            SelectedGroup = r.SelectedGroup,
                            SelectedGroupId = r.SelectedGroupId,
                            // A withdrawn draft counts as not quantum-safe, as it does for a server that offers nothing newer.
                            Classification = AlgorithmRegistry.Verdict(cls.Classification, cls.Weakness is not null),
                            Authentication = r.Authentication,
                            HandshakeSignature = r.HandshakeSignature,
                            CertificateSha256 = r.CertificateSha256,
                            ProcessName = process?.Trim().ToLowerInvariant(),
                            HandshakeCompletion = r.HandshakeCompletion,
                            PeerVerification = r.PeerVerification,
                            ObservedRole = r.ObservedRole,
                            CaptureQuality = r.CaptureQuality.Count == 0 ? null : string.Join(',', r.CaptureQuality),
                            EvidenceState = r.EvidenceState,
                            Method = r.Method,
                            Uncertainty = r.Uncertainty.Count == 0 ? null : JsonSerializer.Serialize(r.Uncertainty, Canonical.Json),
                        };
                        db.FlowRevisions.Add(fr);
                        flow.RevisionCount++;
                        var best = flowBest.GetValueOrDefault(flow.Id, long.MinValue);
                        if (flow.CurrentRevisionId is null || order >= best)
                        {
                            flowBest[flow.Id] = order;
                            flow.CurrentRevisionId = fr.Id; flow.ObservedAt = fr.ObservedAt; flow.SelectedGroup = fr.SelectedGroup;
                            flow.Classification = fr.Classification; flow.HandshakeCompletion = fr.HandshakeCompletion;
                        }
                        result.TouchedFlowIds.Add(flow.Id);
                        break;
                    }
                case EndpointReportRecord r:
                    db.EndpointReports.Add(new EndpointReport
                    {
                        SourceInstanceId = source.Id,
                        SourceRevisionId = revision.Id,
                        NativeKey = r.NativeKey,
                        Lineage = r.Lineage,
                        RunId = r.RunId,
                        Computer = r.Computer,
                        Provider = r.Provider,
                        Result = r.Result,
                        Success = r.Success,
                        CorrelatedFlowKey = r.CorrelatedFlowId,
                        ObservedAt = r.ObservedAt,
                        IngestedAt = now,
                    });
                    break;
                case UpstreamPolicyRecord r:
                    db.UpstreamPolicyResults.Add(new UpstreamPolicyResult
                    {
                        SourceInstanceId = source.Id,
                        SourceRevisionId = revision.Id,
                        NativeKey = r.NativeKey,
                        PolicyName = r.PolicyName,
                        Status = r.Status,
                        FlowNativeKey = r.RunId is not null && r.FlowId is not null ? $"{r.Lineage}/{r.RunId}/{r.FlowId}" : null,
                        ObservedAt = r.ObservedAt,
                        IngestedAt = now,
                    });
                    break;
                default:
                    await ApplyG2Async(record, revision, source, order, observed, now, result, ct);
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    public static string KindOf(NormalizedRecord r) => r switch
    {
        SystemRecord => RecordKinds.System,
        ServiceRecord => RecordKinds.Service,
        AssetRecord => RecordKinds.Asset,
        DeploymentRecord => RecordKinds.Deployment,
        ServiceSegmentRecord => RecordKinds.ServiceSegment,
        RelationshipRecord => RecordKinds.Relationship,
        FlowRecord => RecordKinds.Flow,
        EndpointReportRecord => RecordKinds.EndpointReport,
        CaptureHealthRecord => RecordKinds.CaptureHealth,
        UpstreamPolicyRecord => RecordKinds.UpstreamPolicy,
        ScanResultRecord => RecordKinds.ScanResult,
        CipherInventoryRecord => RecordKinds.CipherInventory,
        CertificateRecord => RecordKinds.Certificate,
        CertificateUseRecord => RecordKinds.CertificateUse,
        BomDocumentRecord => RecordKinds.BomDocument,
        BomComponentRecord => RecordKinds.BomComponent,
        BomDependencyRecord => RecordKinds.BomDependency,
        SupplierStatementRecord => RecordKinds.SupplierStatement,
        EvidenceFactRecord => RecordKinds.EvidenceFact,
        _ => throw new InvalidOperationException("Unknown record kind."),
    };

    /// <summary>Records that a complete snapshot carried this key, including rows skipped as exact duplicates of what is already stored.</summary>
    public static void MarkSeen(Result result, string kind, string key) => Seen(result, kind, key);

    private static void Seen(Result result, string kind, string key)
    {
        if (!result.SeenKeys.TryGetValue(kind, out var set)) result.SeenKeys[kind] = set = new HashSet<string>(StringComparer.Ordinal);
        set.Add(key);
    }

    private static async Task<Dictionary<string, T>> LoadAsync<T>(DbSet<T> set, SourceInstance source, IEnumerable<string> keys, CancellationToken ct) where T : NativeEntity
    {
        var list = keys.Distinct().ToList();
        if (list.Count == 0) return new Dictionary<string, T>(StringComparer.Ordinal);
        return await set.Where(e => e.SourceInstanceId == source.Id && list.Contains(e.NativeKey)).ToDictionaryAsync(e => e.NativeKey, StringComparer.Ordinal, ct);
    }

    private static T Upsert<T>(Dictionary<string, T> cache, DbSet<T> set, NormalizedRecord r, SourceInstance source, DateTimeOffset now, Func<T> create) where T : NativeEntity
    {
        if (cache.TryGetValue(r.NativeKey, out var e)) return e;
        e = create();
        e.SourceInstanceId = source.Id;
        e.FirstKnownAt = now;
        e.UpdatedAt = now;
        set.Add(e);
        cache[r.NativeKey] = e;
        return e;
    }

    private static void Current(NativeEntity e, SourceRecordRevision revision, long order, DateTimeOffset observed)
    {
        e.CurrentRevisionId = revision.Id;
        e.CurrentRevisionOrder = order;
        e.CurrentDigest = revision.ContentDigest;
        e.UpdatedAt = observed;
        // A record that reappears in the source is active again. Whether another connection already has it is asked anew.
        e.RetiredAt = null;
        e.SupersededById = null;
    }

    /// <summary>Owner changes are effective-dated: the previous assignment is closed, never overwritten.</summary>
    private async Task OwnerAsync(string subjectKind, Guid subjectId, OwnerRef? owner, DateTimeOffset effective, DateTimeOffset now, Guid revisionId, CancellationToken ct)
    {
        var current = db.OwnerAssignments.Local.FirstOrDefault(o => o.SubjectKind == subjectKind && o.SubjectId == subjectId && o.Responsibility == "service" && o.EffectiveTo == null)
            ?? await db.OwnerAssignments.FirstOrDefaultAsync(o => o.SubjectKind == subjectKind && o.SubjectId == subjectId && o.Responsibility == "service" && o.EffectiveTo == null, ct);
        var same = current is not null && owner is not null && current.OwnerName == owner.Name && current.OwnerReference == owner.Reference && current.SupportGroup == owner.SupportGroup;
        if (same) return;
        if (current is not null) current.EffectiveTo = effective;
        if (owner is null || (owner.Name is null && owner.Reference is null && owner.SupportGroup is null)) return;
        db.OwnerAssignments.Add(new OwnerAssignment
        {
            SubjectKind = subjectKind,
            SubjectId = subjectId,
            Responsibility = "service",
            OwnerName = owner.Name,
            OwnerReference = owner.Reference,
            SupportGroup = owner.SupportGroup,
            EffectiveFrom = effective,
            KnownAt = now,
            SourceRevisionId = revisionId,
        });
    }

    private async Task AliasesAndEndpointsAsync(Asset asset, AssetRecord r, SourceInstance source, DateTimeOffset observed, DateTimeOffset now, CancellationToken ct)
    {
        var wanted = new HashSet<(string Kind, string Value)>();
        void Add(string kind, string? v) { if (!string.IsNullOrWhiteSpace(v)) wanted.Add((kind, v.Trim().ToLowerInvariant())); }
        Add("computer", r.Name);
        foreach (var h in r.Hostnames) { Add("hostname", h); Add("computer", h.Split('.')[0]); }
        foreach (var a in r.Addresses) Add("address", a);

        var existing = await db.AssetAliases.Where(a => a.AssetId == asset.Id && a.Origin == "authoritative" && a.ValidTo == null).ToListAsync(ct);
        foreach (var gone in existing.Where(a => !wanted.Contains((a.AliasKind, a.Value)))) gone.ValidTo = observed;
        foreach (var (kind, value) in wanted.Where(w => !existing.Any(a => a.AliasKind == w.Kind && a.Value == w.Value)))
            db.AssetAliases.Add(new AssetAlias { AssetId = asset.Id, AliasKind = kind, Value = value, Status = source.Authoritative || _namesAreApproved ? "approved" : "candidate", Origin = "authoritative", ValidFrom = asset.FirstKnownAt == now ? DateTimeOffset.MinValue : observed });

        var endpoints = await db.Endpoints.Where(e => e.AssetId == asset.Id).ToListAsync(ct);
        var specs = r.Endpoints.Select(s => (Host: s.Hostname?.Trim().ToLowerInvariant(), s.Port, Transport: s.Transport.ToUpperInvariant(), s.Protocol)).ToList();
        foreach (var e in endpoints)
        {
            e.RetiredAt = specs.Any(s => s.Host == e.Hostname && s.Port == e.Port && s.Transport == e.Transport) ? null : e.RetiredAt ?? observed;
            e.SupersededById = null;
        }
        foreach (var s in specs.Where(s => !endpoints.Any(e => e.Hostname == s.Host && e.Port == s.Port && e.Transport == s.Transport)))
            db.Endpoints.Add(new Endpoint { AssetId = asset.Id, Hostname = s.Host, Port = s.Port, Transport = s.Transport, Protocol = s.Protocol, FirstKnownAt = now });
    }

    /// <summary>Resolves native-key references between inventory rows of one source after a batch is applied.</summary>
    public async Task LinkInventoryAsync(Guid sourceId, CancellationToken ct)
    {
        var p = new Npgsql.NpgsqlParameter("src", sourceId);
        // Parameterized set-based updates; row-level security confines them to the site in scope.
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "Services" AS t SET "SystemId" = l."Id"
              FROM (SELECT n."Id" AS "Row", o."Id" FROM "Services" AS n LEFT JOIN "Systems" AS o ON o."SiteId" = n."SiteId" AND o."SourceInstanceId" = n."SourceInstanceId" AND o."NativeKey" = n."SystemNativeKey" WHERE n."SourceInstanceId" = @src) AS l
              WHERE t."Id" = l."Row" AND t."SystemId" IS DISTINCT FROM l."Id";
            UPDATE "Assets" AS t SET "SystemId" = l."Id"
              FROM (SELECT n."Id" AS "Row", o."Id" FROM "Assets" AS n LEFT JOIN "Systems" AS o ON o."SiteId" = n."SiteId" AND o."SourceInstanceId" = n."SourceInstanceId" AND o."NativeKey" = n."SystemNativeKey" WHERE n."SourceInstanceId" = @src) AS l
              WHERE t."Id" = l."Row" AND t."SystemId" IS DISTINCT FROM l."Id";
            UPDATE "Deployments" AS t SET "AssetId" = l."Id"
              FROM (SELECT n."Id" AS "Row", o."Id" FROM "Deployments" AS n LEFT JOIN "Assets" AS o ON o."SiteId" = n."SiteId" AND o."SourceInstanceId" = n."SourceInstanceId" AND o."NativeKey" = n."AssetNativeKey" WHERE n."SourceInstanceId" = @src) AS l
              WHERE t."Id" = l."Row" AND t."AssetId" IS DISTINCT FROM l."Id";
            UPDATE "ServiceSegments" AS t SET "ServiceId" = l."ServiceId", "InitiatorAssetId" = l."InitiatorAssetId", "TargetAssetId" = l."TargetAssetId", "TargetEndpointId" = l."TargetEndpointId"
              FROM (
                SELECT g."Id" AS "Row", s."Id" AS "ServiceId", ia."Id" AS "InitiatorAssetId", ta."Id" AS "TargetAssetId",
                    (SELECT e."Id" FROM "Endpoints" AS e WHERE e."SiteId" = g."SiteId" AND e."AssetId" = ta."Id" AND e."Port" = g."TargetPort" AND e."Transport" = g."TargetTransport"
                        AND coalesce(e."Hostname", '') = coalesce(g."TargetHostname", '') AND (e."RetiredAt" IS NULL OR e."SupersededById" IS NOT NULL) ORDER BY e."Id" LIMIT 1) AS "TargetEndpointId"
                FROM "ServiceSegments" AS g
                LEFT JOIN "Services" AS s ON s."SiteId" = g."SiteId" AND s."SourceInstanceId" = g."SourceInstanceId" AND s."NativeKey" = g."ServiceNativeKey"
                LEFT JOIN "Assets" AS ia ON ia."SiteId" = g."SiteId" AND ia."SourceInstanceId" = g."SourceInstanceId" AND ia."NativeKey" = g."InitiatorAssetNativeKey"
                LEFT JOIN "Assets" AS ta ON ta."SiteId" = g."SiteId" AND ta."SourceInstanceId" = g."SourceInstanceId" AND ta."NativeKey" = g."TargetAssetNativeKey"
                WHERE g."SourceInstanceId" = @src) AS l
              WHERE t."Id" = l."Row";
            """, [p], ct);
    }

    /// <summary>
    /// Reconciles current inventory with a full, complete authoritative snapshot: rows absent from it are retired with a
    /// dated tombstone, and retired rows it carries again are active again. <see cref="Result.SeenKeys"/> must hold every
    /// key the snapshot carried, unchanged rows included. Callers must only invoke this for a complete snapshot with no rejected rows.
    /// </summary>
    public async Task<int> TombstoneAbsentAsync(SourceInstance source, Result result, DateTimeOffset now, CancellationToken ct)
    {
        var retired = 0;
        retired += await RetireAsync(db.Systems, source, result, RecordKinds.System, now, ct);
        retired += await RetireAsync(db.Services, source, result, RecordKinds.Service, now, ct);
        retired += await RetireAsync(db.Assets, source, result, RecordKinds.Asset, now, ct);
        retired += await RetireAsync(db.Deployments, source, result, RecordKinds.Deployment, now, ct);
        retired += await RetireAsync(db.ServiceSegments, source, result, RecordKinds.ServiceSegment, now, ct);
        retired += await RetireAsync(db.Relationships, source, result, RecordKinds.Relationship, now, ct);
        retired += await RetireAsync(db.EvidenceFacts, source, result, RecordKinds.EvidenceFact, now, ct);
        await db.SaveChangesAsync(ct);
        return retired;
    }

    private static async Task<int> RetireAsync<T>(DbSet<T> set, SourceInstance source, Result result, string kind, DateTimeOffset now, CancellationToken ct) where T : NativeEntity
    {
        // Only kinds the snapshot actually carried are in scope: a snapshot without a table retires nothing of that kind.
        if (!result.SeenKeys.TryGetValue(kind, out var seen) || seen.Count == 0) return 0;
        var rows = await set.Where(e => e.SourceInstanceId == source.Id).ToListAsync(ct);
        // A row that another connection's row stands for is still held by this source, so it can be absent like any other.
        var gone = rows.Where(e => (e.RetiredAt == null || e.SupersededById != null) && !seen.Contains(e.NativeKey)).ToList();
        foreach (var e in gone) { e.RetiredAt = now; e.SupersededById = null; }
        var back = rows.Where(e => e.RetiredAt != null && e.SupersededById == null && seen.Contains(e.NativeKey)).ToList();
        foreach (var e in back) e.RetiredAt = null;
        return gone.Count + back.Count;
    }
}
