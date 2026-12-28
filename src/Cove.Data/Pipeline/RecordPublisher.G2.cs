using Cove.Data.Planning;
using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

// G2 record kinds: scanner results, certificates, bills of materials and supplier statements.
// Each stays in its own evidence state; none of them changes an observed flow.
public sealed partial class RecordPublisher
{
    private async Task<T?> FindNativeAsync<T>(DbSet<T> set, SourceInstance source, string nativeKey, CancellationToken ct) where T : NativeEntity =>
        set.Local.FirstOrDefault(e => e.SourceInstanceId == source.Id && e.NativeKey == nativeKey)
        ?? await set.FirstOrDefaultAsync(e => e.SourceInstanceId == source.Id && e.NativeKey == nativeKey, ct);

    private static T Start<T>(DbSet<T> set, T entity, SourceInstance source, DateTimeOffset now) where T : NativeEntity
    {
        entity.SourceInstanceId = source.Id;
        entity.FirstKnownAt = now;
        entity.UpdatedAt = now;
        set.Add(entity);
        return entity;
    }

    private static string? Json<T>(IReadOnlyCollection<T> list) => list.Count == 0 ? null : JsonSerializer.Serialize(list, Canonical.Json);

    internal const string InventoryKey = "inventory:";

    private async Task ApplyG2Async(NormalizedRecord record, SourceRecordRevision revision, SourceInstance source, long order, DateTimeOffset observed,
        DateTimeOffset now, Result result, CancellationToken ct)
    {
        switch (record)
        {
            case ScanResultRecord r:
                {
                    var e = await FindNativeAsync(db.ScanResults, source, r.NativeKey, ct)
                        ?? Start(db.ScanResults, new ScanResult { NativeKey = r.NativeKey, RecordKind = RecordKinds.ScanResult, ScanId = r.ScanId, PluginId = r.PluginId, ResultKind = r.ResultKind, EvidenceState = r.EvidenceState }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.ScanId = r.ScanId; e.Repository = r.Repository; e.PluginId = r.PluginId; e.PluginName = r.PluginName; e.PluginVersion = r.PluginVersion;
                        e.ResultKind = r.ResultKind; e.TargetHostname = r.TargetHostname; e.TargetAddress = r.TargetAddress; e.Port = r.Port; e.Transport = r.Transport;
                        e.Severity = r.Severity; e.State = r.State; e.OfferedGroupsJson = Json(r.OfferedGroups); e.ItemsJson = Json(r.Items); e.TestContext = r.TestContext;
                        e.NotesJson = r.Uncertainty.Count == 0 ? null : Json(r.Uncertainty.Take(16).Select(note => note.Length <= 600 ? note : note[..600]).ToList());
                        e.AttachmentName = r.AttachmentName; e.AttachmentPresent = r.AttachmentPresent; e.EvidenceState = r.EvidenceState; e.ObservedAt = r.ObservedAt;
                        Current(e, revision, order, observed);
                    }
                    result.ScanEvidenceChanged = true;
                    break;
                }
            case CipherInventoryRecord r:
                {
                    // Shares the scan-result table; the prefix keeps its key apart from the plugin result that refers to it.
                    var key = InventoryKey + r.NativeKey;
                    var e = await FindNativeAsync(db.ScanResults, source, key, ct)
                        ?? Start(db.ScanResults, new ScanResult { NativeKey = key, RecordKind = RecordKinds.CipherInventory, ScanId = r.ScanId, PluginId = r.PluginId, ResultKind = ScanResultKinds.CipherInventory, EvidenceState = r.EvidenceState }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.ScanId = r.ScanId; e.PluginId = r.PluginId; e.PluginVersion = r.PluginVersion; e.TargetHostname = r.TargetHostname; e.TargetAddress = r.TargetAddress;
                        e.Port = r.Port; e.Transport = r.Transport; e.ItemsJson = Json(r.Items); e.FormatStatus = r.FormatStatus; e.AttachmentPresent = true;
                        e.EvidenceState = r.EvidenceState; e.ObservedAt = r.ObservedAt;
                        Current(e, revision, order, observed);
                    }
                    result.ScanEvidenceChanged = true;
                    break;
                }
            case CertificateRecord r:
                {
                    var sha = r.Sha256.ToLowerInvariant();
                    var e = db.Certificates.Local.FirstOrDefault(c => c.Sha256 == sha) ?? await db.Certificates.IgnoreQueryFilters(CoveDbContext.Uncounted).FirstOrDefaultAsync(c => c.Sha256 == sha, ct);
                    if (e is null)
                    {
                        e = new Certificate { Sha256 = sha, Origin = r.Origin, EvidenceState = r.EvidenceState, SourceInstanceId = source.Id, FirstKnownAt = now, UpdatedAt = DateTimeOffset.MinValue };
                        db.Certificates.Add(e);
                    }
                    // Its earlier connections were all removed: this one reports it now.
                    if (e.RetiredAt is not null) { e.RetiredAt = null; e.SourceInstanceId = source.Id; }
                    if (observed >= e.UpdatedAt) Describe(e, r, revision.Id, observed);
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case CertificateUseRecord r:
                {
                    db.CertificateUses.Add(new CertificateUse
                    {
                        Sha256 = r.Sha256.ToLowerInvariant(),
                        Role = r.Role,
                        ChainPosition = r.ChainPosition,
                        Hostname = r.Hostname,
                        Port = r.Port,
                        EvidenceState = r.EvidenceState,
                        Method = r.Method,
                        ObservedAt = r.ObservedAt,
                        SourceRevisionId = revision.Id,
                        SourceInstanceId = source.Id,
                        FlowLineage = r.Lineage,
                        FlowRunId = r.RunId,
                        FlowKey = r.FlowId,
                    });
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case BomDocumentRecord r:
                {
                    var e = await FindNativeAsync(db.BomDocuments, source, r.NativeKey, ct)
                        ?? Start(db.BomDocuments, new BomDocument { NativeKey = r.NativeKey, SpecVersion = r.SpecVersion }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.SerialNumber = r.SerialNumber; e.DocumentVersion = r.DocumentVersion; e.SpecVersion = r.SpecVersion; e.CreatedAtSource = r.CreatedAt;
                        e.RootBomRef = r.RootBomRef; e.RootName = r.RootName; e.RootVersion = r.RootVersion; e.SupplierName = r.SupplierName;
                        e.ArtifactDigest = r.ArtifactDigest?.ToLowerInvariant(); e.ComponentCount = r.ComponentCount; e.DependencyCount = r.DependencyCount;
                        e.UnresolvedReferencesJson = Json(r.UnresolvedReferences); e.HadSignature = r.HadSignature;
                        Current(e, revision, order, observed);
                    }
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case BomComponentRecord r:
                {
                    var document = await FindNativeAsync(db.BomDocuments, source, r.DocumentKey, ct)
                        ?? throw new InvalidOperationException("A BOM component arrived before its document record.");
                    var e = await FindNativeAsync(db.BomComponents, source, r.NativeKey, ct)
                        ?? Start(db.BomComponents, new BomComponent { NativeKey = r.NativeKey, BomRef = r.BomRef, ComponentType = r.ComponentType, Name = r.Name, DetailJson = "{}" }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.DocumentId = document.Id; e.BomRef = r.BomRef; e.ParentBomRef = r.ParentBomRef; e.ComponentType = r.ComponentType; e.Name = r.Name; e.Version = r.Version;
                        e.Purl = r.Purl; e.CryptoAssetType = r.CryptoAssetType; e.Primitive = r.Primitive; e.ParameterSetIdentifier = r.ParameterSetIdentifier;
                        e.Classification = r.CryptoAssetType == "algorithm" ? AlgorithmRegistry.ClassifyDeclared(r.ParameterSetIdentifier is { Length: > 0 } && !r.Name.Contains(r.ParameterSetIdentifier, StringComparison.OrdinalIgnoreCase) ? r.Name + "-" + r.ParameterSetIdentifier : r.Name, r.Primitive).Algorithm.Classification : null;
                        e.DetailJson = Canonical.Serialize(r);
                        Current(e, revision, order, observed);
                    }
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case BomDependencyRecord r:
                {
                    var document = await FindNativeAsync(db.BomDocuments, source, r.DocumentKey, ct)
                        ?? throw new InvalidOperationException("A BOM dependency arrived before its document record.");
                    var e = await FindNativeAsync(db.BomDependencies, source, r.NativeKey, ct)
                        ?? Start(db.BomDependencies, new BomDependency { NativeKey = r.NativeKey, Ref = r.Ref, DependsOnJson = "[]" }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.DocumentId = document.Id; e.Ref = r.Ref; e.DependsOnJson = JsonSerializer.Serialize(r.DependsOn, Canonical.Json); e.ProvidesJson = Json(r.Provides);
                        Current(e, revision, order, observed);
                    }
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case SupplierStatementRecord r:
                {
                    var e = await FindNativeAsync(db.SupplierStatements, source, r.NativeKey, ct)
                        ?? Start(db.SupplierStatements, new SupplierStatement { NativeKey = r.NativeKey, Supplier = r.Supplier, Product = r.Product, StatementKind = r.StatementKind, EvidenceState = r.EvidenceState }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        e.FollowUpDate = await FollowUpAsync(e, e.FollowUpDate, r.FollowUpDate, e.StatementKind == r.StatementKind, ct);
                        e.Supplier = r.Supplier; e.Product = r.Product; e.Release = r.Release; e.StatementKind = r.StatementKind; e.TargetRelease = r.TargetRelease;
                        e.CommittedDate = r.CommittedDate; e.Capability = r.Capability; e.Reference = r.Reference;
                        e.EvidenceState = r.EvidenceState; e.ObservedAt = r.ObservedAt;
                        Current(e, revision, order, observed);
                    }
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            case EvidenceFactRecord r:
                {
                    // The contract is enforced here as well as in the adapters: an unknown kind or attribute never reaches a table.
                    if (FactKinds.Permitted(r.FactKind) is not { } permitted || !(FactSubjects.All.Contains(r.SubjectType) || r.SubjectType == FactSubjects.Identity) || r.Attributes.Keys.Any(k => !permitted.Contains(k) || FactKinds.LooksSecret(k)))
                        throw new InvalidOperationException("Fact kind, subject type or attribute is not in the contract.");
                    var e = await FindNativeAsync(db.EvidenceFacts, source, r.NativeKey, ct)
                        ?? Start(db.EvidenceFacts, new EvidenceFact { NativeKey = r.NativeKey, FactKind = r.FactKind, SubjectType = r.SubjectType, SubjectKey = r.SubjectKey, AttributesJson = "{}", EvidenceState = r.EvidenceState }, source, now);
                    if (IsNewer(e, order, r.ContentDigest))
                    {
                        // A statement about something else has nothing to do with the record it was tied to before.
                        if (e.SubjectType != r.SubjectType || e.SubjectKey != r.SubjectKey) e.SystemId = e.ServiceId = e.ServiceSegmentId = e.AssetId = null;
                        var attributes = new SortedDictionary<string, string>(r.Attributes.ToDictionary(k => k.Key, v => v.Value), StringComparer.Ordinal);
                        if (r.FactKind == FactKinds.SupplierResponse && JsonSerializer.Deserialize<Dictionary<string, string>>(e.AttributesJson, Canonical.Json) is { } was)
                        {
                            var again = await FollowUpAsync(e, SupplierFollowUp.Of(was), SupplierFollowUp.Of(attributes), was.GetValueOrDefault("response") == attributes.GetValueOrDefault("response"), ct);
                            if (again is { } day) attributes[SupplierFollowUp.Attribute] = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                            else if (SupplierFollowUp.Of(attributes) is not null) attributes.Remove(SupplierFollowUp.Attribute);
                        }
                        e.FactKind = r.FactKind; e.SubjectType = r.SubjectType; e.SubjectKey = r.SubjectKey; e.Product = r.Product; e.Release = r.Release;
                        e.AttributesJson = JsonSerializer.Serialize(attributes, Canonical.Json);
                        e.ValidFrom = r.ValidFrom; e.ValidTo = r.ValidTo; e.Reference = r.Reference; e.EvidenceState = r.EvidenceState; e.ObservedAt = r.ObservedAt;
                        Current(e, revision, order, observed);
                    }
                    result.DeclaredEvidenceChanged = true;
                    break;
                }
            default:
                throw new InvalidOperationException("Unknown record kind.");
        }
    }

    /// <summary>
    /// When to ask a supplier again, after a newer delivery of the same statement. A person may have changed the date on the page
    /// Suppliers: that stands while the file still says what it said before, and ends with a new answer or a new date in the file.
    /// </summary>
    private async Task<DateOnly?> FollowUpAsync(NativeEntity e, DateOnly? now, DateOnly? inFile, bool sameAnswer, CancellationToken ct)
    {
        if (!sameAnswer || now == inFile || e.CurrentRevisionId is not { } last) return inFile;
        var before = await db.SourceRecordRevisions.AsNoTracking().Where(r => r.Id == last).Select(r => r.ExtractJson).FirstOrDefaultAsync(ct);
        return before is not null && SupplierFollowUp.Of(Canonical.Deserialize(before)) == inFile ? now : inFile;
    }

    /// <summary>Public metadata only. A later source may fill a field an earlier one left unknown; it never blanks one.</summary>
    public static void Describe(Certificate e, CertificateRecord r, Guid revisionId, DateTimeOffset observed)
    {
        e.SubjectCommonName = r.SubjectCommonName ?? e.SubjectCommonName;
        e.SubjectAlternativeNamesJson = Json(r.SubjectAlternativeNames) ?? e.SubjectAlternativeNamesJson;
        e.IssuerCommonName = r.IssuerCommonName ?? e.IssuerCommonName; e.IssuerSha256 = r.IssuerSha256?.ToLowerInvariant() ?? e.IssuerSha256;
        e.SerialNumber = r.SerialNumber ?? e.SerialNumber; e.NotBefore = r.NotBefore ?? e.NotBefore; e.NotAfter = r.NotAfter ?? e.NotAfter;
        e.SubjectKeyAlgorithm = r.SubjectKeyAlgorithm ?? e.SubjectKeyAlgorithm; e.SubjectKeyBits = r.SubjectKeyBits ?? e.SubjectKeyBits;
        e.SignatureAlgorithm = r.SignatureAlgorithm ?? e.SignatureAlgorithm; e.Template = r.Template ?? e.Template;
        if (r.Origin == "issued") e.Origin = "issued";
        e.CurrentRevisionId = revisionId;
        e.UpdatedAt = observed;
    }

    /// <summary>
    /// Resolves scanner results to inventory endpoints and certificate uses to certificates and flows, inside the site in scope.
    /// A target that matches no endpoint, or more than one asset, stays unresolved and visible; it is never guessed.
    /// </summary>
    public async Task LinkEvidenceAsync(CancellationToken ct)
    {
        var pending = await db.ScanResults.Where(s => s.MatchStatus != MatchStatus.Matched && s.RetiredAt == null).ToListAsync(ct);
        if (pending.Count > 0)
        {
            // A name or address that only a second connection gives leads to the endpoint and asset that count.
            var endpoints = await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null || e.SupersededById != null).ToListAsync(ct);
            var counted = endpoints.Where(e => e.RetiredAt == null).ToDictionary(e => e.Id);
            var addresses = await (from a in db.AssetAliases.AsNoTracking()
                                   where a.AliasKind == "address" && a.Status == "approved" && a.ValidTo == null
                                   join x in db.Assets.AsNoTracking() on a.AssetId equals x.Id
                                   select new { a.Value, AssetId = x.SupersededById ?? x.Id }).ToListAsync(ct);
            foreach (var scan in pending)
            {
                var reasons = new List<string>();
                var byName = scan.TargetHostname is null ? [] : endpoints.Where(e => e.Port == scan.Port && string.Equals(e.Hostname, scan.TargetHostname, StringComparison.OrdinalIgnoreCase))
                    .Select(e => counted.GetValueOrDefault(e.SupersededById ?? e.Id)).OfType<Endpoint>().Distinct().ToList();
                List<Endpoint> candidates = byName;
                if (byName.Count > 0) reasons.Add("The scanned host name and port match one server address in this site's inventory.");
                else if (scan.TargetAddress is not null)
                {
                    var assetIds = addresses.Where(a => a.Value == scan.TargetAddress).Select(a => a.AssetId).Distinct().ToList();
                    candidates = [.. counted.Values.Where(e => e.Port == scan.Port && assetIds.Contains(e.AssetId))];
                    if (candidates.Count > 0) reasons.Add("The scanned address is an approved alias of the machine that owns this port.");
                }
                if (candidates.Select(c => c.AssetId).Distinct().Count() == 1)
                {
                    scan.EndpointId = candidates.Count == 1 ? candidates[0].Id : null;
                    scan.AssetId = candidates[0].AssetId;
                    scan.MatchStatus = scan.EndpointId is null ? MatchStatus.Ambiguous : MatchStatus.Matched;
                    if (scan.EndpointId is null) reasons.Add("More than one server address on that machine uses this port, so none was chosen.");
                }
                else if (candidates.Count == 0 && scan.TargetAddress is not null && addresses.Where(a => a.Value == scan.TargetAddress).Select(a => a.AssetId).Distinct().ToList() is { Count: 1 } owners)
                {
                    // Inventory declares no endpoint on this port. The result is still evidence about the asset that owns the address.
                    scan.AssetId = owners[0];
                    scan.EndpointId = null;
                    scan.MatchStatus = MatchStatus.Matched;
                    reasons.Add("The scanned address is an approved alias of one machine. Inventory lists no server address on this port, so the result belongs to the machine only.");
                }
                else
                {
                    scan.MatchStatus = candidates.Count == 0 ? MatchStatus.Unresolved : MatchStatus.Ambiguous;
                    reasons.Add(candidates.Count == 0 ? "No server address in this site's inventory matches the scanned target and port." : "The scanned target matches server addresses on more than one machine.");
                }
                scan.MatchReasons = JsonSerializer.Serialize(reasons, Canonical.Json);
            }
            await db.SaveChangesAsync(ct);
        }

        // Set-based, parameterless and confined by row-level security to the site in scope.
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "CertificateUses" AS u SET "CertificateId" = c."Id" FROM "Certificates" AS c WHERE c."SiteId" = u."SiteId" AND c."Sha256" = u."Sha256" AND u."CertificateId" IS NULL;
            UPDATE "CertificateUses" AS u SET "FlowId" = f."Id" FROM "Flows" AS f WHERE f."SiteId" = u."SiteId" AND f."SourceInstanceId" = u."SourceInstanceId" AND f."Lineage" = u."FlowLineage" AND f."RunId" = u."FlowRunId" AND f."FlowKey" = u."FlowKey" AND u."FlowId" IS NULL AND u."FlowKey" IS NOT NULL;
            UPDATE "BomDocuments" AS d SET "DeploymentId" = x."Id", "MatchMethod" = 'digest'
              FROM (SELECT DISTINCT ON (p."SiteId", p."ArtifactDigest") p."SiteId", p."ArtifactDigest", p."Id" FROM "Deployments" AS p WHERE p."ArtifactDigest" IS NOT NULL AND p."RetiredAt" IS NULL ORDER BY p."SiteId", p."ArtifactDigest", p."Id") AS x
              WHERE x."SiteId" = d."SiteId" AND x."ArtifactDigest" = d."ArtifactDigest" AND d."MatchMethod" = 'none';
            """, ct);
        await LinkFactsAsync(ct);
    }

    /// <summary>
    /// A server that keeps its certificate is seen again with every scan. Of the sightings that differ in nothing but the time, the
    /// first and the latest stay; each one remains in the source records. Covers what this run brought, and with it the rows that
    /// earlier versions kept for the same certificate. A certificate seen in one connection is an event of its own and is left alone.
    /// </summary>
    public Task FoldCertificateUsesAsync(Guid importRunId, Guid sourceId, CancellationToken ct) => db.Database.ExecuteSqlAsync($"""
        WITH brought AS (
            SELECT DISTINCT u."Sha256" FROM "SourceRecordRevisions" AS r JOIN "CertificateUses" AS u ON u."SourceRevisionId" = r."Id"
            WHERE r."ImportRunId" = {importRunId} AND u."FlowRunId" IS NULL),
        ranked AS (
            SELECT u."Id",
                row_number() OVER (PARTITION BY u."Sha256", u."Hostname", u."Port", u."Role", u."ChainPosition", u."EndpointId", u."EvidenceState", u."Method" ORDER BY u."ObservedAt", u."Id") AS "FromFirst",
                row_number() OVER (PARTITION BY u."Sha256", u."Hostname", u."Port", u."Role", u."ChainPosition", u."EndpointId", u."EvidenceState", u."Method" ORDER BY u."ObservedAt" DESC, u."Id" DESC) AS "FromLast"
            FROM brought AS b JOIN "CertificateUses" AS u ON u."Sha256" = b."Sha256"
            WHERE u."SourceInstanceId" = {sourceId} AND u."FlowRunId" IS NULL AND u."ObservedAt" IS NOT NULL AND u."RetiredAt" IS NULL)
        DELETE FROM "CertificateUses" AS u USING ranked WHERE u."Id" = ranked."Id" AND ranked."FromFirst" > 1 AND ranked."FromLast" > 1
        """, ct);

    /// <summary>What one import brought that is not tied to anything: its own rows, not what was already waiting in the site.</summary>
    public async Task<int> UnresolvedAsync(Guid importRunId, CancellationToken ct)
    {
        var mine = db.SourceRecordRevisions.Where(r => r.ImportRunId == importRunId);
        return await db.ImportRowOutcomes.CountAsync(o => o.ImportRunId == importRunId && o.Unresolved, ct)
            + await (from r in mine join v in db.FlowRevisions on r.Id equals v.SourceRevisionId join f in db.Flows on v.FlowId equals f.Id where f.MatchStatus != MatchStatus.Matched select f.Id).Distinct().CountAsync(ct)
            + await (from r in mine join s in db.ScanResults on r.Id equals s.CurrentRevisionId where s.MatchStatus != MatchStatus.Matched && s.RetiredAt == null select s.Id).CountAsync(ct)
            + await (from r in mine join f in db.EvidenceFacts on r.Id equals f.CurrentRevisionId where f.UnresolvedReason != null && f.RetiredAt == null select f.Id).CountAsync(ct);
    }

    /// <summary>
    /// Ties facts to inventory by the exact name the source gave. One active match ties the fact; none or several
    /// leave it untied with the reason. A fact that was tied and no longer matches one record keeps its last tie and gets the
    /// reason, so what an owner stated does not vanish when another import adds a second record of that name.
    /// Re-run after every import because inventory may arrive later.
    /// </summary>
    public const string LastTieKept = " It stays with the record it was last tied to.";

    private async Task LinkFactsAsync(CancellationToken ct)
    {
        var facts = await db.EvidenceFacts.Where(f => f.RetiredAt == null && (f.SubjectType == FactSubjects.System || f.SubjectType == FactSubjects.Service || f.SubjectType == FactSubjects.ServiceSegment || f.SubjectType == FactSubjects.Asset)).ToListAsync(ct);
        if (facts.Count == 0) return;
        var systems = (await db.Systems.AsNoTracking().Where(x => x.RetiredAt == null).Select(x => new { x.Id, x.Name }).ToListAsync(ct)).ToLookup(x => x.Name, x => x.Id, StringComparer.OrdinalIgnoreCase);
        var services = await db.Services.AsNoTracking().Where(x => x.RetiredAt == null).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        var serviceByName = services.ToLookup(x => x.Name, x => x.Id, StringComparer.OrdinalIgnoreCase);
        var segments = await db.ServiceSegments.AsNoTracking().Where(x => x.RetiredAt == null && x.ServiceId != null).Select(x => new { x.Id, x.Name, ServiceId = x.ServiceId!.Value }).ToListAsync(ct);
        var serviceNames = services.ToDictionary(x => x.Id, x => x.Name);
        // A segment is named "Service / Segment" so that two services may reuse a segment name.
        // A segment may be named on its own when the name is unique in the site, or as "Service / Segment" when two services reuse a name.
        var segmentByName = segments.Where(x => serviceNames.ContainsKey(x.ServiceId)).SelectMany(x => new[] { (Key: serviceNames[x.ServiceId] + " / " + x.Name, x.Id, x.ServiceId), (Key: x.Name, x.Id, x.ServiceId) })
            .ToLookup(x => x.Key, x => (x.Id, x.ServiceId), StringComparer.OrdinalIgnoreCase);
        var assets = (await db.Assets.AsNoTracking().Where(x => x.RetiredAt == null).Select(x => new { x.Id, x.Name }).ToListAsync(ct)).ToLookup(x => x.Name, x => x.Id, StringComparer.OrdinalIgnoreCase);
        var systemNow = await db.Systems.AsNoTracking().Where(x => x.SupersededById != null).ToDictionaryAsync(x => x.Id, x => x.SupersededById!.Value, ct);
        var serviceNow = await db.Services.AsNoTracking().Where(x => x.SupersededById != null).ToDictionaryAsync(x => x.Id, x => x.SupersededById!.Value, ct);
        var segmentNow = await db.ServiceSegments.AsNoTracking().Where(x => x.SupersededById != null).ToDictionaryAsync(x => x.Id, x => x.SupersededById!.Value, ct);
        var assetNow = await db.Assets.AsNoTracking().Where(x => x.SupersededById != null).ToDictionaryAsync(x => x.Id, x => x.SupersededById!.Value, ct);
        static Guid? Now(Dictionary<Guid, Guid> map, Guid? id) => id is { } x ? map.GetValueOrDefault(x, x) : null;
        foreach (var fact in facts)
        {
            Guid? system = null, service = null, segment = null, asset = null;
            int found;
            switch (fact.SubjectType)
            {
                case FactSubjects.System: { var m = systems[fact.SubjectKey].ToList(); found = m.Count; if (found == 1) system = m[0]; break; }
                case FactSubjects.Service: { var m = serviceByName[fact.SubjectKey].ToList(); found = m.Count; if (found == 1) service = m[0]; break; }
                case FactSubjects.ServiceSegment: { var m = segmentByName[fact.SubjectKey].ToList(); found = m.Count; if (found == 1) { segment = m[0].Id; service = m[0].ServiceId; } break; }
                default: { var m = assets[fact.SubjectKey].ToList(); found = m.Count; if (found == 1) asset = m[0]; break; }
            }
            var reason = found switch
            {
                1 => null,
                0 => fact.SubjectType == FactSubjects.ServiceSegment ? "No path step in this site has this name." : $"No {fact.SubjectType} in this site has this name.",
                _ => fact.SubjectType == FactSubjects.ServiceSegment ? $"{found} path steps in this site share this name. Name it as \"Service / Path step\"." : $"{found} inventory records in this site share this name.",
            };
            if (found != 1 && (fact.SystemId ?? fact.ServiceId ?? fact.AssetId) is not null)
            {
                system = Now(systemNow, fact.SystemId); service = Now(serviceNow, fact.ServiceId); segment = Now(segmentNow, fact.ServiceSegmentId); asset = Now(assetNow, fact.AssetId);
                reason += LastTieKept;
            }
            if (fact.SystemId != system || fact.ServiceId != service || fact.ServiceSegmentId != segment || fact.AssetId != asset || fact.UnresolvedReason != reason)
            {
                fact.SystemId = system; fact.ServiceId = service; fact.ServiceSegmentId = segment; fact.AssetId = asset; fact.UnresolvedReason = reason;
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
