using System.Text.Json;
using Cove.Connectors.Adcs;
using Cove.Data.Certificates;
using Cove.Data.Planning;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record AssetDto(Guid Id, string Name, string? AssetClass, string? OperatingSystem, string? ClientGroup, Guid? SystemId, string? SystemName, IReadOnlyList<string> Hostnames,
    IReadOnlyList<string> Addresses, IReadOnlyList<string> Endpoints, IReadOnlyList<string> Software, string Source, DateTimeOffset UpdatedAt, DateTimeOffset? RetiredAt, Guid? MergedInto, bool Discovered = false)
{
    /// <summary>The connections that hold a record of this asset, by name. The record itself is counted once.</summary>
    public IReadOnlyList<string> SeenBy { get; init; } = [];
}
public sealed record ApplicationDto(Guid Id, string Name, string? SystemClass, string? Environment, string? Lifecycle, string? Criticality, bool? HighValue, DateOnly? DataSensitivityEndDate,
    OwnerDto? Owner, int Services, int Assets, bool Excluded, DateTimeOffset? RetiredAt)
{
    /// <summary>The connections that hold a record of this system, by name. The system itself is counted once.</summary>
    public IReadOnlyList<string> SeenBy { get; init; } = [];
}
public sealed record CertificateUseDto(string Role, int? ChainPosition, Guid? ObservationId, string? Hostname, int? Port, string EvidenceState, string Method, DateTimeOffset? ObservedAt);
public sealed record CertificateDto(Guid Id, string Sha256, string? SubjectCommonName, IReadOnlyList<string> SubjectAlternativeNames, string? IssuerCommonName, string? SerialNumber,
    DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, int? DaysToExpiry, string? SubjectKeyAlgorithm, int? SubjectKeyBits, string SubjectKeyClassification, string? SignatureAlgorithm,
    string SignatureClassification, string Origin, string EvidenceState, int ObservedUses, string Binding, IReadOnlyList<CertificateUseDto> Uses, Guid? EvidenceId, string Source,
    string SubjectKeyStanding = AlgorithmStanding.Unknown, string? SubjectKeyWeaknessReason = null, string SignatureStanding = AlgorithmStanding.Unknown, string? SignatureWeaknessReason = null,
    bool Replaced = false)
{
    /// <summary>Who runs the authority that issued it.</summary>
    public CertificateIssuerDto? Issuer { get; init; }
    /// <summary>The most days its successor may last, when that is less than this one was issued for. Only for a server's own certificate from a public authority.</summary>
    public int? RenewalLimitDays { get; init; }
    /// <summary>The authority whose own announcement sets that limit. Null when it is the rule for every public authority.</summary>
    public string? RenewalLimitBy { get; init; }
    /// <summary>Whether browsers, Windows and Apple stop trusting it for an authority above it. Null for an authority.</summary>
    public ChainDistrustDto? ChainDistrust { get; init; }
}
/// <param name="CertificateId">The certificate of the list that this is, by serial number and end date. Null when no source with a SHA-256 fingerprint has it.</param>
/// <param name="On">The machines, by name. At most 50 are listed.</param>
public sealed record InstalledCertificateDto(Guid? CertificateId, string Sha1, string? SubjectCommonName, string? IssuerCommonName, string? SerialNumber, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter,
    int? DaysToExpiry, string? KeyAlgorithm, string? KeySize, string KeyClassification, string? SignatureAlgorithm, string SignatureClassification, string EvidenceState, int Machines, IReadOnlyList<string> On, IReadOnlyList<string> Sources);
/// <param name="Total">All of them. At most 500 are listed, soonest to end first.</param>
public sealed record InstalledCertificatesDto(int Total, IReadOnlyList<InstalledCertificateDto> Items);
public sealed record BomSummaryDto(Guid Id, string? SerialNumber, int? DocumentVersion, string SpecVersion, string? RootName, string? RootVersion, string? SupplierName, string? ArtifactDigest,
    int ComponentCount, int DependencyCount, int CryptoAssets, IReadOnlyList<string> UnresolvedReferences, bool HadSignature, string MatchMethod, string? DeployedOn, string EvidenceState,
    DateTimeOffset? CreatedAt, DateTimeOffset KnownAt, string Source, Guid? EvidenceId);
public sealed record BomComponentDto(Guid Id, string BomRef, string? ParentBomRef, string ComponentType, string Name, string? Version, string? Purl, string? CryptoAssetType, string? Primitive,
    string? ParameterSetIdentifier, string? Function, string? Classification, bool ObservedInUse, Guid? EvidenceId,
    string? Standing, string? Weakness, string? WeaknessReason);
public sealed record BomDependencyDto(string Ref, IReadOnlyList<string> DependsOn, IReadOnlyList<string> Provides);
public sealed record BomDetailDto(BomSummaryDto Summary, IReadOnlyList<BomComponentDto> Components, IReadOnlyList<BomDependencyDto> Dependencies, string Note);
public sealed record SupplierStatementDto(Guid Id, string Supplier, string Product, string? Release, string StatementKind, string? TargetRelease, DateOnly? CommittedDate, string? Capability,
    string? Reference, DateOnly? FollowUpDate, string EvidenceState, DateTimeOffset? StatedAt, int DeployedOn, string Source, Guid? EvidenceId, string Note);
public sealed record CryptoUseDto(string Function, string Algorithm, string? RawId, string Classification, string? Family, IReadOnlyList<string> Components, string EvidenceState, string Method,
    string SubjectKind, string Subject, Guid? ServiceId, Guid? SegmentId, string? Provider, string? Parameters, string? Peer, int Count, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen,
    string? UnknownReason, string RegistryVersion, string Standing = AlgorithmStanding.Unknown, string? Weakness = null, string? WeaknessReason = null);
public sealed record ConnectorHealthDto(Guid Id, string Code, string Name, string AdapterKind, string Status, string Verification, bool Paused, int? ScheduleMinutes, DateTimeOffset? NextRunAt,
    DateTimeOffset? LastSuccessfulRunAt, DateTimeOffset? LastAttemptAt, string? LastOutcome, string? LastFailure, bool LastRunEmpty, int? FreshnessLimitMinutes, int? LagMinutes, bool Stale,
    int Backlog, ImportCountsDto? LastRunCounts, string? StoppedReason, bool HasCheckpoint, string? LastRunId);

public sealed record ScannedServerDto(string? Address, string? Hostname, IReadOnlyList<int> Ports, int Results, DateTimeOffset? LastTestedAt, IReadOnlyList<string> Sources);
/// <param name="Total">All such servers. At most 200 are listed.</param>
public sealed record ScannedOutsideDto(int Total, IReadOnlyList<ScannedServerDto> Items);

/// <summary>Where a cryptographic use was read, for the filter of the list.</summary>
public static class CryptoUseSource
{
    public const string Servers = "servers";
    public const string Traffic = "traffic";
    public const string Products = "products";
    public const string Identity = "identity";
    public static readonly IReadOnlyList<string> All = [Servers, Traffic, Products, Identity];
    internal static string Of(string subjectKind) => subjectKind switch { "endpoint" => Servers, "bom" => Products, "identity" => Identity, _ => Traffic };
}

/// <summary>Inventory and source-fact lists. Each fact keeps its own evidence state; nothing here promotes one into another.</summary>
public sealed class InventoryQueries(CoveDbContext db, TimeProvider clock, Tls.OutgoingTrust trust)
{
    private static IReadOnlyList<string> List(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<string>>(json, Canonical.Json) ?? [];

    /// <summary>The most rows the lists of systems, certificates and supplier statements hold.</summary>
    public const int MaxRows = 2000;

    public async Task<List<AssetDto>> AssetsAsync(string? search, Guid? systemId, bool includeRetired, int limit, CancellationToken ct)
    {
        // A record of a second connection for the same thing is part of the one that counts, not a retired asset of its own.
        var q = db.Assets.AsNoTracking().Where(a => a.SupersededById == null || a.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix));
        if (!includeRetired) q = q.Where(a => a.RetiredAt == null);
        if (systemId is { } sid) q = q.Where(a => a.SystemId == sid);
        if (search is { Length: > 0 })
            q = q.Where(a => Search.Has(a.Name, search) || db.AssetAliases.Any(x => (x.AssetId == a.Id || db.Assets.Any(t => t.Id == x.AssetId && t.SupersededById == a.Id)) && Search.Has(x.Value, search)) || (a.ClientGroup != null && Search.Has(a.ClientGroup, search)));
        var assets = await q.OrderBy(a => a.Name).ThenBy(a => a.Id).Take(limit).ToListAsync(ct);
        var ids = assets.Select(a => a.Id).ToList();
        var twins = await db.Assets.AsNoTracking().Where(t => t.SupersededById != null && ids.Contains(t.SupersededById.Value)).Select(t => new { t.Id, Into = t.SupersededById!.Value, t.SourceInstanceId }).ToListAsync(ct);
        var holders = twins.ToLookup(t => t.Into, t => t.SourceInstanceId);
        var into = twins.ToDictionary(t => t.Id, t => t.Into);
        var records = ids.Concat(into.Keys).ToList();
        var aliases = (await db.AssetAliases.AsNoTracking().Where(a => records.Contains(a.AssetId) && a.ValidTo == null).ToListAsync(ct)).Select(a => new { AssetId = into.GetValueOrDefault(a.AssetId, a.AssetId), a.AliasKind, a.Value }).Distinct().ToList();
        var aliasesOf = aliases.ToLookup(a => (a.AssetId, a.AliasKind), a => a.Value);
        // A port that only the second connection lists is on this asset too.
        var endpoints = (await db.Endpoints.AsNoTracking().Where(e => records.Contains(e.AssetId) && e.RetiredAt == null).ToListAsync(ct)).ToLookup(e => into.GetValueOrDefault(e.AssetId, e.AssetId));
        var software = (await db.Deployments.AsNoTracking().Where(d => d.AssetId != null && ids.Contains(d.AssetId.Value) && d.RetiredAt == null).ToListAsync(ct)).ToLookup(d => d.AssetId!.Value);
        var systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var merges = await db.AssetMerges.AsNoTracking().Where(m => m.Status == "active" && ids.Contains(m.MergedAssetId)).ToDictionaryAsync(m => m.MergedAssetId, m => m.SurvivingAssetId, ct);
        return [.. assets.Select(a => new AssetDto(a.Id, a.Name, a.AssetClass, a.OperatingSystem, a.ClientGroup, a.SystemId, a.SystemId is { } s ? systems.GetValueOrDefault(s) : null,
            [.. aliasesOf[(a.Id, "hostname")].Order(StringComparer.Ordinal)],
            [.. aliasesOf[(a.Id, "address")].Order(StringComparer.Ordinal)],
            [.. endpoints[a.Id].Select(e => $"{e.Hostname}:{e.Port}/{e.Transport}").Order(StringComparer.Ordinal)],
            [.. software[a.Id].Select(d => d.Product + " " + (d.Release ?? "unknown release") + " (installed)").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            sources.GetValueOrDefault(a.SourceInstanceId, ""), a.UpdatedAt, a.RetiredAt, merges.TryGetValue(a.Id, out var kept) ? kept : null, a.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix, StringComparison.Ordinal))
        { SeenBy = SeenBy(sources, a.SourceInstanceId, holders[a.Id]) })];
    }

    private static List<string> SeenBy(Dictionary<Guid, string> sources, Guid owner, IEnumerable<Guid> others) =>
        [.. others.Prepend(owner).Distinct().Select(id => sources.GetValueOrDefault(id)).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];

    public async Task<List<ApplicationDto>> ApplicationsAsync(string? search, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var systems = await db.Systems.AsNoTracking().Where(s => s.SupersededById == null && (search == null || Search.Has(s.Name, search))).OrderBy(s => s.Name).Take(MaxRows).ToListAsync(ct);
        var ids = systems.Select(s => s.Id).ToList();
        var services = await db.Services.AsNoTracking().Where(s => s.SystemId != null && s.RetiredAt == null).GroupBy(s => s.SystemId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var assets = await db.Assets.AsNoTracking().Where(s => s.SystemId != null && s.RetiredAt == null).GroupBy(s => s.SystemId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var excluded = (await db.ScopeExclusions.AsNoTracking().Where(e => e.Status == "approved" && e.ExpiresAt > now).Select(e => e.SystemId).ToListAsync(ct)).ToHashSet();
        var owners = (await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == "system" && ids.Contains(o.SubjectId) && o.Responsibility == "service" && o.EffectiveTo == null).ToListAsync(ct))
            .GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).Select(o => new OwnerDto(o.OwnerName ?? o.OwnerReference ?? "Unnamed owner", o.OwnerReference, o.SupportGroup, null)).First());
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var holders = (await db.Systems.AsNoTracking().Where(t => t.SupersededById != null && ids.Contains(t.SupersededById.Value)).Select(t => new { Into = t.SupersededById!.Value, t.SourceInstanceId }).ToListAsync(ct)).ToLookup(t => t.Into, t => t.SourceInstanceId);
        return [.. systems.Select(s => new ApplicationDto(s.Id, s.Name, s.SystemClass, s.Environment, s.Lifecycle, s.Criticality, s.HighValue, s.DataSensitivityEndDate, owners.GetValueOrDefault(s.Id),
            services.GetValueOrDefault(s.Id), assets.GetValueOrDefault(s.Id), excluded.Contains(s.Id), s.RetiredAt) { SeenBy = SeenBy(sources, s.SourceInstanceId, holders[s.Id]) })];
    }

    /// <summary>A scan and the connection it made are one look at a place. Traffic this close to a recorded use adds no use of its own.</summary>
    private static readonly TimeSpan SameScan = TimeSpan.FromMinutes(10);

    /// <param name="among">Only these certificates, applied before the list is cut.</param>
    public async Task<List<CertificateDto>> CertificatesAsync(string? search, int? expiringWithinDays, Guid? only, CancellationToken ct, IReadOnlyCollection<Guid>? among = null)
    {
        var now = clock.GetUtcNow();
        var q = db.Certificates.AsNoTracking().Where(c => only == null || c.Id == only);
        if (among is not null) q = q.Where(c => among.Contains(c.Id));
        if (search is { Length: > 0 }) q = q.Where(c => c.Sha256.StartsWith(search) || (c.SubjectCommonName != null && Search.Has(c.SubjectCommonName, search)) || (c.IssuerCommonName != null && Search.Has(c.IssuerCommonName, search)));
        if (expiringWithinDays is { } days) { var limit = now.AddDays(days); q = q.Where(c => c.NotAfter != null && c.NotAfter <= limit); }
        // A list that is cut keeps the ones closest to their end, on either side of today: what expired years ago must not push out what ends next week.
        var certificates = await q.OrderBy(c => c.NotAfter == null).ThenBy(c => Math.Abs((c.NotAfter!.Value - now).TotalSeconds)).ThenBy(c => c.Sha256).Take(MaxRows).ToListAsync(ct);
        return await DescribedAsync([.. certificates.OrderBy(c => c.NotAfter == null).ThenBy(c => c.NotAfter).ThenBy(c => c.Sha256, StringComparer.Ordinal)], now, ct);
    }

    /// <summary>
    /// Certificates that a tool found in a store on a machine. The tools give a SHA-1 fingerprint and no SHA-256, which is what the list goes by,
    /// so one is recognized there by its serial number and end date and never added to it. Installed is not in use.
    /// </summary>
    public async Task<InstalledCertificatesDto> InstalledAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // There is a fact for each certificate on each machine, so they are counted in the database. Every tool writes the end in UTC in one form, which sorts as text.
        // shortcut: each view goes through all of these facts, about two seconds for 500,000; a table with one row per certificate would replace this.
        var ending = await db.Database.SqlQuery<InstalledEnd>($"""
            SELECT f."SubjectKey" AS "Sha1", count(*) OVER ()::int AS "Total"
            FROM "EvidenceFacts" AS f
            WHERE f."SiteId" = {db.CurrentSiteId} AND f."FactKind" = {FactKinds.InstalledCertificate} AND f."RetiredAt" IS NULL
            GROUP BY f."SubjectKey"
            ORDER BY max((f."AttributesJson"::json ->> 'notAfter') COLLATE "C") NULLS LAST, f."SubjectKey" LIMIT 500
            """).ToListAsync(ct);
        if (ending.Count == 0) return new(0, []);
        var prints = ending.Select(e => e.Sha1).ToArray();
        // Two tools can name one machine, each in its own letter case.
        var on = (await db.Database.SqlQuery<InstalledOn>($"""
            SELECT m."Sha1", count(*)::int AS "Machines", (array_agg(m."Name" ORDER BY m."Key"))[1:50] AS "Names"
            FROM (SELECT f."Sha1", lower(f."Machine") AS "Key", min(f."Machine") AS "Name"
                FROM (SELECT f."SubjectKey" COLLATE "C" AS "Sha1", (f."AttributesJson"::json ->> 'machine') COLLATE "C" AS "Machine"
                    FROM "EvidenceFacts" AS f
                    WHERE f."SiteId" = {db.CurrentSiteId} AND f."FactKind" = {FactKinds.InstalledCertificate} AND f."RetiredAt" IS NULL AND f."SubjectKey" = ANY ({prints}) OFFSET 0) AS f
                GROUP BY 1, 2) AS m
            GROUP BY m."Sha1"
            """).ToListAsync(ct)).ToDictionary(o => o.Sha1, StringComparer.Ordinal);
        // What each connection said last of each of them.
        var facts = await db.Database.SqlQuery<InstalledStatement>($"""
            SELECT f."SubjectKey", f."AttributesJson", f."SourceInstanceId"
            FROM "EvidenceFacts" AS f
            JOIN (SELECT DISTINCT ON (n."SubjectKey" COLLATE "C", n."SourceInstanceId") n."Id"
                FROM "EvidenceFacts" AS n
                WHERE n."SiteId" = {db.CurrentSiteId} AND n."FactKind" = {FactKinds.InstalledCertificate} AND n."RetiredAt" IS NULL AND n."SubjectKey" = ANY ({prints})
                ORDER BY n."SubjectKey" COLLATE "C", n."SourceInstanceId", n."ObservedAt" DESC NULLS LAST, n."Id" DESC) AS n ON n."Id" = f."Id"
            ORDER BY f."ObservedAt" NULLS FIRST, f."Id"
            """).ToListAsync(ct);
        var said = facts.Select(f => (f.SubjectKey, f.SourceInstanceId, Attributes: JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json)!)).ToList();
        // A certificate ends at a whole second, so only those that end when one of these does are read.
        var ends = said.Select(f => Time(f.Attributes.GetValueOrDefault("notAfter"))).OfType<DateTimeOffset>().Distinct().ToList();
        var listed = (await db.Certificates.AsNoTracking().Where(c => c.SerialNumber != null && c.NotAfter != null && ends.Contains(c.NotAfter.Value)).Select(c => new { c.Id, c.SerialNumber, c.NotAfter, c.IssuerCommonName }).ToListAsync(ct))
            .ToLookup(c => (Serial(c.SerialNumber!), c.NotAfter!.Value.ToUnixTimeSeconds()));
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return new(ending[0].Total, [.. said.GroupBy(f => f.SubjectKey, StringComparer.Ordinal).Select(g =>
        {
            // One tool may state what another leaves out. The newest statement counts.
            string? Said(string name) => g.Select(f => f.Attributes.GetValueOrDefault(name)).LastOrDefault(v => v is not null);
            DateTimeOffset? Day(string name) => Time(Said(name));
            var (serial, issuer, notAfter) = (Said("serialNumber"), Said("issuerCommonName"), Day("notAfter"));
            var same = serial is null || notAfter is null ? [] : listed[(Serial(serial), notAfter.Value.ToUnixTimeSeconds())]
                .Where(c => issuer is null || c.IssuerCommonName is null || string.Equals(issuer, c.IssuerCommonName, StringComparison.OrdinalIgnoreCase)).ToList();
            var (algorithm, size, signature) = (Said("keyAlgorithm"), Said("keySize"), Said("signatureAlgorithm"));
            var key = AlgorithmRegistry.ClassifySignature(algorithm, int.TryParse(size, out var bits) ? bits : null);
            return new InstalledCertificateDto(same.Count == 1 ? same[0].Id : null, g.Key, Said("subjectCommonName"), issuer, serial, Day("notBefore"), notAfter,
                notAfter is { } end ? (int)Math.Floor((end - now).TotalDays) : null, algorithm is null ? null : key.Family ?? algorithm, size, key.Classification, signature,
                AlgorithmRegistry.ClassifySignature(signature).Classification, EvidenceState.Installed, on[g.Key].Machines, on[g.Key].Names,
                [.. g.Select(f => sources.GetValueOrDefault(f.SourceInstanceId)).OfType<string>().Distinct().Order(StringComparer.OrdinalIgnoreCase)]);
        }).OrderBy(c => c.NotAfter == null).ThenBy(c => c.NotAfter).ThenBy(c => c.Sha1, StringComparer.Ordinal)]);
        static DateTimeOffset? Time(string? text) => DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var at) ? at.ToUniversalTime() : null;
    }

    private sealed record InstalledEnd(string Sha1, int Total);
    private sealed record InstalledOn(string Sha1, int Machines, string[] Names);
    private sealed record InstalledStatement(string SubjectKey, string AttributesJson, Guid SourceInstanceId);

    /// <summary>A serial number as digits alone: sources differ in colons, letter case and zeros in front.</summary>
    private static string Serial(string text) => string.Concat(text.Where(char.IsAsciiHexDigit)).ToLowerInvariant().TrimStart('0');

    /// <summary>How long ago a certificate that nobody has seen in use may have expired and still be worth an alert.</summary>
    public const int ExpiredUnseenDays = 30;

    /// <summary>
    /// Every certificate in place that ends within these days, without a limit: an alert must not be lost because others are listed first.
    /// One that expired long ago counts only when it was seen on a server or an export declares it there. An issuer's export keeps the others for years.
    /// </summary>
    public async Task<List<CertificateDto>> ExpiringAsync(int withinDays, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (limit, recent) = (now.AddDays(withinDays), now.AddDays(-ExpiredUnseenDays));
        var ending = db.Certificates.AsNoTracking().Where(c => c.NotAfter <= limit);
        // Where a later export or a source names another certificate, an export no longer declares this one.
        var seen = db.CertificateUses.Seen().Concat(db.CertificateUses.Where(u => !db.CertificateUses.Any(o => o.Hostname != null && o.Hostname == u.Hostname && o.Port == u.Port && o.Sha256 != u.Sha256 && o.ObservedAt > u.ObservedAt))).Select(u => u.Sha256).Concat(db.FlowRevisions.Where(r => r.CertificateSha256 != null && db.Flows.Any(f => f.Id == r.FlowId)).Select(r => r.CertificateSha256!));
        var certificates = await ending.Where(c => c.NotAfter >= recent).ToListAsync(ct);
        certificates.AddRange(await ending.Where(c => c.NotAfter < recent && seen.Contains(c.Sha256)).ToListAsync(ct));
        certificates.AddRange(await DistrustedAsync(limit, now, ct));
        return [.. (await DescribedAsync([.. certificates.DistinctBy(c => c.Id).OrderBy(c => c.NotAfter).ThenBy(c => c.Sha256, StringComparer.Ordinal)], now, ct)).Where(c => !c.Replaced)];
    }

    /// <summary>
    /// The certificates that end later than this limit, and stop being trusted before it. Every certificate that lives past the first date
    /// is judged, in short form; only the affected ones are read in full.
    /// </summary>
    private async Task<List<Certificate>> DistrustedAsync(DateTimeOffset limit, DateTimeOffset now, CancellationToken ct)
    {
        var first = new DateTimeOffset(RootPrograms.First.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        if (limit < first) return [];
        var living = await db.Certificates.AsNoTracking().Where(c => (c.NotAfter == null || c.NotAfter > limit) && (c.NotAfter == null || c.NotAfter > first))
            .Select(c => new { c.Id, c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256, c.SignatureAlgorithm, c.NotAfter, c.SourceInstanceId }).ToListAsync(ct);
        if (living.Count == 0) return [];
        var (issuers, ownServices) = (await IssuersAsync(1, ct), (await db.SourceInstances.AsNoTracking().Where(s => s.AdapterKind == AdcsExportAdapter.Kind).Select(s => s.Id).ToListAsync(ct)).ToHashSet());
        var affected = living.Where(c =>
        {
            var link = new ChainLink(c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256) { SignatureAlgorithm = c.SignatureAlgorithm };
            return issuers.Distrust(link, issuers.Of(link, ownServices.Contains(c.SourceInstanceId)).Issuer, true, c.NotAfter, now) is { StopsEarly: true } found
                && new DateTimeOffset(found.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) <= limit;
        }).Select(c => c.Id).ToList();
        return affected.Count == 0 ? [] : await db.Certificates.AsNoTracking().Where(c => affected.Contains(c.Id)).ToListAsync(ct);
    }

    /// <summary>Every certificate from a public authority that somebody has to renew, without a limit: a total of the list, which is cut, would leave out those that end late.</summary>
    public async Task<List<CertificateDto>> RenewedAsync(CancellationToken ct)
    {
        var held = await db.Certificates.AsNoTracking().Select(c => new { c.Id, c.SourceInstanceId, Link = new ChainLink(c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256) }).ToListAsync(ct);
        var ownServices = await db.SourceInstances.AsNoTracking().Where(s => s.AdapterKind == AdcsExportAdapter.Kind).Select(s => s.Id).ToListAsync(ct);
        var issuers = await IssuersAsync(held.Count, ct);
        var ids = held.Where(c => issuers.Of(c.Link, ownServices.Contains(c.SourceInstanceId)).Issuer is { Kind: CertificateIssuerDto.Public, IsAuthority: false }).Select(c => c.Id).ToList();
        return [.. (await DescribedAsync(await db.Certificates.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct), clock.GetUtcNow(), ct)).Where(c => c.Issuer is { Renewed: true })];
    }

    /// <summary>The certificates that name this authority as their issuer, are its own, or lead to a public root of this organization. Not every certificate of an authority has its name.</summary>
    internal async Task<List<Guid>> IssuedByAsync(string authority, CancellationToken ct)
    {
        var held = await db.Certificates.AsNoTracking().Select(c => new { c.Id, c.SourceInstanceId, Link = new ChainLink(c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256) }).ToListAsync(ct);
        var ownServices = await db.SourceInstances.AsNoTracking().Where(s => s.AdapterKind == AdcsExportAdapter.Kind).Select(s => s.Id).ToListAsync(ct);
        var issuers = await IssuersAsync(held.Count, ct);
        bool Named(string? text) => text?.Contains(authority, StringComparison.OrdinalIgnoreCase) == true;
        return [.. held.Where(c => Named(c.Link.Issuer) || (issuers.Of(c.Link, ownServices.Contains(c.SourceInstanceId)).Issuer is var issuer && (Named(issuer.Organization) || (issuer.IsAuthority && Named(c.Link.Subject))))).Select(c => c.Id)];
    }

    private async Task<List<CertificateDto>> DescribedAsync(List<Certificate> certificates, DateTimeOffset now, CancellationToken ct)
    {
        var shas = certificates.Select(c => c.Sha256).ToList();
        // One row per place and role, however often it was looked at: a server that is scanned every few hours has thousands of sightings a year.
        // The row names the newest of the connections that showed it; their IDs are in the order they were made.
        var uses = await db.CertificateUses.AsNoTracking().Where(u => shas.Contains(u.Sha256))
            .GroupBy(u => new { u.Sha256, u.Hostname, u.Port, u.Role, u.EvidenceState, u.Method })
            .Select(g => new { g.Key.Sha256, g.Key.Hostname, g.Key.Port, g.Key.Role, g.Key.EvidenceState, g.Key.Method, ChainPosition = g.Min(u => u.ChainPosition), FlowId = g.Max(u => u.FlowId.ToString()), LastSeen = g.Max(u => u.ObservedAt) })
            .OrderBy(u => u.LastSeen).ToListAsync(ct);
        // A flow that reported this fingerprint is also an observed use, even when the source sent no separate use record.
        // One row per place it was seen, however many connections there were, so a busy source cannot grow the answer.
        var flowUses = (await db.FlowRevisions.AsNoTracking().Where(r => r.CertificateSha256 != null && shas.Contains(r.CertificateSha256) && db.Flows.Any(f => f.Id == r.FlowId))
                .GroupBy(r => new { r.CertificateSha256, r.Sni, r.DestinationPort })
                .Select(g => new { g.Key.CertificateSha256, g.Key.Sni, g.Key.DestinationPort, ObservedAt = g.Max(r => r.ObservedAt) }).ToListAsync(ct))
            .ToLookup(f => f.CertificateSha256!, StringComparer.OrdinalIgnoreCase);
        var usesOf = uses.ToLookup(u => u.Sha256, StringComparer.OrdinalIgnoreCase);
        // When any certificate was seen last at each place, by its part of the chain in a scan and in traffic. See CertificateSightings for the rule.
        var hosts = uses.Where(u => u.Hostname != null && u.Port != null).Select(u => u.Hostname!).Distinct().ToList();
        var scannedAt = (hosts.Count == 0 ? [] : await db.CertificateUses.AsNoTracking().Seen().Where(u => u.Hostname != null && u.Port != null && u.ObservedAt != null && hosts.Contains(u.Hostname))
                .GroupBy(u => new { u.Hostname, u.Port, u.Role, u.ChainPosition }).Select(g => new { g.Key.Hostname, g.Key.Port, g.Key.Role, g.Key.ChainPosition, At = g.Max(u => u.ObservedAt) }).ToListAsync(ct))
            .ToLookup(x => CertificateSightings.Place(x.Hostname!, x.Port!.Value));
        var trafficAt = (await CertificateSightings.InTrafficAsync(db, uses.Select(u => (u.Hostname, u.Port)).Concat(flowUses.SelectMany(f => f).Select(f => (Hostname: f.Sni, Port: f.DestinationPort)))
                .Where(p => p.Hostname is not null && p.Port is not null).Select(p => (p.Hostname!, p.Port!.Value)), DateTimeOffset.MaxValue, DateTimeOffset.MaxValue, ct))
            .ToLookup(s => CertificateSightings.Place(s.Hostname, s.Port), s => s.At);
        bool Replaced(List<CertificateUseDto> mine)
        {
            var places = mine.Where(u => u.Hostname is not null && u.Port is not null).ToLookup(u => CertificateSightings.Place(u.Hostname!, u.Port!.Value));
            return places.Any(p => p.Any(u => CertificateSightings.IsSeen(u.EvidenceState))) && places.All(p =>
            {
                var seen = p.Where(u => CertificateSightings.IsSeen(u.EvidenceState)).ToList();
                var others = scannedAt[p.Key].Where(s => p.Any(u => CertificateSightings.CouldShow(s.Role, s.ChainPosition, u.Role, u.ChainPosition))).Select(s => s.At);
                // A connection names the server's own certificate, so it says nothing of the authorities above it.
                if (p.Any(u => u.Role == "serverLeaf")) others = others.Concat(trafficAt[p.Key]);
                // Where only an export names it, it is gone once a source has seen another one there that much later.
                return others.Max() - (seen.Count > 0 ? seen : [.. p]).Max(u => u.ObservedAt) > CertificateSightings.Alternation;
            });
        }
        var connections = await db.SourceInstances.AsNoTracking().Select(s => new { s.Id, s.Name, s.AdapterKind }).ToListAsync(ct);
        var sources = connections.ToDictionary(s => s.Id, s => s.Name);
        var ownServices = connections.Where(s => s.AdapterKind == AdcsExportAdapter.Kind).Select(s => s.Id).ToHashSet();
        var issuers = await IssuersAsync(certificates.Count, ct);
        return [.. certificates.Select(c =>
        {
            var mine = usesOf[c.Sha256].Select(u => new CertificateUseDto(u.Role, u.ChainPosition, Guid.TryParse(u.FlowId, out var flow) ? flow : null, u.Hostname, u.Port, u.EvidenceState, u.Method, u.LastSeen)).ToList();
            // Traffic adds what the records of its use do not say: that it was seen there at all, or that it was seen there since.
            var known = mine.Where(m => CertificateSightings.IsSeen(m.EvidenceState)).ToLookup(m => (m.Hostname?.ToLowerInvariant(), m.Port), m => m.ObservedAt);
            foreach (var f in flowUses[c.Sha256].Where(f => known[(f.Sni?.ToLowerInvariant(), f.DestinationPort)] is var at && (!at.Any() || f.ObservedAt - at.Max() > SameScan)))
                mine.Add(new CertificateUseDto("serverLeaf", null, null, f.Sni, f.DestinationPort, EvidenceState.Observed, ObservationMethod.Packet, f.ObservedAt));
            // Replaced: every place it was at has since been seen without it for longer than two certificates in turn explain. One never seen at a place is not replaced.
            var replaced = Replaced(mine);
            var key = AlgorithmRegistry.ClassifySignature(c.SubjectKeyAlgorithm, c.SubjectKeyBits);
            var signature = AlgorithmRegistry.ClassifySignature(c.SignatureAlgorithm);
            var link = new ChainLink(c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256) { SignatureAlgorithm = c.SignatureAlgorithm };
            var (issuer, forServers) = issuers.Of(link, ownServices.Contains(c.SourceInstanceId));
            // One that expired long ago and was seen nowhere has nothing to renew, as with alerts.
            var renewed = issuer is { Kind: CertificateIssuerDto.Public, IsAuthority: false } && !replaced && (forServers || mine.Any(u => u.Role == "serverLeaf")) && (mine.Count > 0 || c.NotAfter >= now.AddDays(-ExpiredUnseenDays));
            var ownLimits = CertificateLifetimes.OwnOf(issuer.Organization);
            var limitDays = renewed && c is { NotBefore: { } from, NotAfter: { } to } ? CertificateLifetimes.ShorterNext(from, to, now, ownLimits) : null;
            // Sent above a server's own certificate and never as one: an authority, also while nothing else names it.
            var above = mine.Count > 0 && mine.TrueForAll(u => CertificateSightings.IsAuthority(u.Role));
            return new CertificateDto(c.Id, c.Sha256, c.SubjectCommonName, List(c.SubjectAlternativeNamesJson), c.IssuerCommonName, c.SerialNumber, c.NotBefore, c.NotAfter,
                c.NotAfter is { } na ? (int)Math.Floor((na - now).TotalDays) : null, c.SubjectKeyAlgorithm, c.SubjectKeyBits, key.Classification, c.SignatureAlgorithm, signature.Classification, c.Origin, c.EvidenceState, mine.Count,
                // Places and not times: of the many looks at a server that keeps its certificate, the first and the latest have a row.
                Binding(mine), mine, c.CurrentRevisionId, sources.GetValueOrDefault(c.SourceInstanceId, ""),
                key.Standing, key.WeaknessReason, signature.Standing, signature.WeaknessReason, replaced)
            {
                Issuer = issuer with { Renewed = renewed },
                RenewalLimitDays = limitDays,
                RenewalLimitBy = limitDays is not null && ownLimits is not null && limitDays < CertificateLifetimes.LongestOn(c.NotAfter > now ? c.NotAfter.Value : now) ? ownLimits.Issuer : null,
                ChainDistrust = above ? null : issuers.Distrust(link, issuer, forServers || mine.Any(u => u.Role == "serverLeaf"), c.NotAfter, now),
            };
        })];
    }

    /// <summary>A binding that an authority's export states was seen by nobody. A place counts as seen once anything saw it.</summary>
    private static string Binding(List<CertificateUseDto> uses)
    {
        if (uses.Count == 0) return "Not seen in use. An issued certificate does not show where, or whether, a server uses it.";
        var seen = uses.Where(u => CertificateSightings.IsSeen(u.EvidenceState)).ToList();
        var places = (seen.Count > 0 ? seen : uses).Where(u => u.Hostname is not null && u.Port is not null).Select(u => (u.Hostname!.ToLowerInvariant(), u.Port)).Distinct().Count();
        var at = places == 0 ? "" : " at " + Policy.Said.Of(places, "place");
        return seen.Count > 0 ? $"Seen in use{at}." : $"Declared{at}, not seen in use.";
    }

    /// <summary>Every certificate that can stand above one of these: another one names it as its issuer, by fingerprint or by name.</summary>
    private async Task<CertificateIssuers> IssuersAsync(int certificates, CancellationToken ct)
    {
        if (certificates == 0) return new([], []);
        var byPrint = db.Certificates.Where(x => x.IssuerSha256 != null && x.IssuerSha256 != x.Sha256).Select(x => x.IssuerSha256!);
        var byName = db.Certificates.Where(x => x.IssuerCommonName != null && (x.SubjectCommonName == null || x.IssuerCommonName != x.SubjectCommonName)).Select(x => x.IssuerCommonName!);
        var above = await db.Certificates.AsNoTracking().Where(c => byPrint.Contains(c.Sha256) || (c.SubjectCommonName != null && byName.Contains(c.SubjectCommonName)))
            .Select(c => new { c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256, c.SignatureAlgorithm, c.SubjectKeyAlgorithm, c.SubjectKeyBits }).ToListAsync(ct);
        // The curve of a key is in the evidence of the sources that name it, such as a certificate file; a scan gives the size only.
        var wanted = above.Where(c => c.SubjectKeyBits == 256 && new AuthorityKey(c.SubjectKeyAlgorithm, 256).Elliptic).Select(c => "certificate/" + c.Sha256).ToList();
        var curves = (wanted.Count == 0 ? [] : await db.SourceRecordRevisions.AsNoTracking().Where(r => r.RecordKind == RecordKinds.Certificate && wanted.Contains(r.NativeKey) && r.ExtractJson.Contains("subjectKeyParameters")).Select(r => new { r.NativeKey, r.ExtractJson }).ToListAsync(ct))
            .Select(r => (r.NativeKey, Curve: (Canonical.Deserialize(r.ExtractJson) as CertificateRecord)?.SubjectKeyParameters)).Where(r => r.Curve is { Length: > 0 }).ToLookup(r => r.NativeKey, r => r.Curve);
        return new([.. above.Select(c => new ChainLink(c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.IssuerSha256)
        {
            Key = new(c.SubjectKeyAlgorithm, c.SubjectKeyBits, curves["certificate/" + c.Sha256].FirstOrDefault()), SignatureAlgorithm = c.SignatureAlgorithm,
        })], await trust.AddedAsync(ct));
    }

    public async Task<List<BomSummaryDto>> BomsAsync(Guid? only, CancellationToken ct)
    {
        var documents = await db.BomDocuments.AsNoTracking().Where(d => d.RetiredAt == null && (only == null || d.Id == only)).OrderBy(d => d.RootName).ThenBy(d => d.RootVersion).ThenBy(d => d.Id).Take(1000).ToListAsync(ct);
        var ids = documents.Select(d => d.Id).ToList();
        var crypto = await db.BomComponents.AsNoTracking().Where(c => ids.Contains(c.DocumentId) && c.CryptoAssetType != null).GroupBy(c => c.DocumentId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var deploymentIds = documents.Where(d => d.DeploymentId != null).Select(d => d.DeploymentId!.Value).ToList();
        var deployed = await (from p in db.Deployments.AsNoTracking() where deploymentIds.Contains(p.Id) join a in db.Assets.AsNoTracking() on p.AssetId equals a.Id select new { p.Id, Text = p.Product + " " + p.Release + " on " + a.Name }).ToDictionaryAsync(x => x.Id, x => x.Text, ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return [.. documents.Select(d => new BomSummaryDto(d.Id, d.SerialNumber, d.DocumentVersion, d.SpecVersion, d.RootName, d.RootVersion, d.SupplierName, d.ArtifactDigest, d.ComponentCount, d.DependencyCount,
            crypto.GetValueOrDefault(d.Id), List(d.UnresolvedReferencesJson), d.HadSignature, d.MatchMethod, d.DeploymentId is { } p ? deployed.GetValueOrDefault(p) : null, EvidenceState.Declared,
            d.CreatedAtSource, d.FirstKnownAt, sources.GetValueOrDefault(d.SourceInstanceId, ""), d.CurrentRevisionId))];
    }

    /// <summary>
    /// Rebuilds the stored bill from the current revision of each of its rows and writes a derived CycloneDX document.
    /// The derived document has its own identity and names its source; nothing is invented and retired rows are left out.
    /// </summary>
    public async Task<Cove.Connectors.CycloneDx.BomExport?> ExportBomAsync(Guid id, string specVersion, DateTimeOffset createdAt, CancellationToken ct)
    {
        var document = await db.BomDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && d.RetiredAt == null, ct);
        if (document?.CurrentRevisionId is null) return null;
        var revisionIds = new List<Guid> { document.CurrentRevisionId.Value };
        revisionIds.AddRange(await db.BomComponents.AsNoTracking().Where(c => c.DocumentId == id && c.RetiredAt == null && c.CurrentRevisionId != null).Select(c => c.CurrentRevisionId!.Value).ToListAsync(ct));
        revisionIds.AddRange(await db.BomDependencies.AsNoTracking().Where(d => d.DocumentId == id && d.RetiredAt == null && d.CurrentRevisionId != null).Select(d => d.CurrentRevisionId!.Value).ToListAsync(ct));
        var extracts = await db.SourceRecordRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).OrderBy(r => r.RecordKind).ThenBy(r => r.NativeKey).Select(r => r.ExtractJson).ToListAsync(ct);
        var model = Cove.Connectors.CycloneDx.BomModel.From(extracts.Select(Canonical.Deserialize));
        return Cove.Connectors.CycloneDx.CycloneDxExporter.Export(model, new Cove.Connectors.CycloneDx.ExportOptions(specVersion, $"{document.SiteId:N}/{document.Id:N}", createdAt));
    }

    public async Task<BomDetailDto?> BomAsync(Guid id, CancellationToken ct)
    {
        var summary = (await BomsAsync(id, ct)).FirstOrDefault();
        if (summary is null) return null;
        var components = await db.BomComponents.AsNoTracking().Where(c => c.DocumentId == id && c.RetiredAt == null).OrderBy(c => c.BomRef).ToListAsync(ct);
        var dependencies = await db.BomDependencies.AsNoTracking().Where(d => d.DocumentId == id && d.RetiredAt == null).OrderBy(d => d.Ref).ToListAsync(ct);
        // "Observed in use" is true only when a flow in this site actually selected an algorithm with the same registered identity.
        var observedGroups = (await db.Flows.AsNoTracking().Where(f => f.SelectedGroup != null).Select(f => f.SelectedGroup!).Distinct().ToListAsync(ct))
            .Select(g => AlgorithmRegistry.ClassifyGroup(g).NumericId).Where(n => n != null).ToHashSet();
        return new BomDetailDto(summary, [.. components.Select(c =>
        {
            FunctionClass? fc = c.CryptoAssetType == "algorithm" ? Declared(c.Name, c.Primitive, c.ParameterSetIdentifier) : null;
            var observed = fc is { Function: CryptoFunction.KeyEstablishment } && AlgorithmRegistry.ClassifyGroup(fc.Algorithm.RawName).NumericId is { } n && observedGroups.Contains(n);
            return new BomComponentDto(c.Id, c.BomRef, c.ParentBomRef, c.ComponentType, c.Name, c.Version, c.Purl, c.CryptoAssetType, c.Primitive, c.ParameterSetIdentifier, fc?.Function, c.Classification, observed, c.CurrentRevisionId, fc?.Algorithm.Standing, fc?.Algorithm.Weakness, fc?.Algorithm.WeaknessReason);
        })], [.. dependencies.Select(d => new BomDependencyDto(d.Ref, List(d.DependsOnJson), List(d.ProvidesJson)))],
            "A component listed here is a declared dependency of the artifact. It does not show that the code ran or that an algorithm was negotiated.");
    }

    /// <summary>
    /// What suppliers stated, from context files and from the owner template for a supplier's answer. A letter that arrived both ways is one
    /// statement, by the same rule as <see cref="ServiceConstraints"/>.
    /// </summary>
    public async Task<List<SupplierStatementDto>> SuppliersAsync(string? search, CancellationToken ct)
    {
        const string claim = "A supplier statement is a claim about a release. It changes no observed or tested result.";
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var installed = await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && d.AssetId != null).GroupBy(d => new { d.Product, d.Release }).Select(g => new { g.Key.Product, g.Key.Release, N = g.Count() }).ToListAsync(ct);
        int Installed(string product, string? release) => installed.Where(i => string.Equals(i.Product, product, StringComparison.OrdinalIgnoreCase) && (release == null || i.Release == release)).Sum(i => i.N);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var answers = (await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SupplierResponse && f.Product != null && (f.ValidTo == null || f.ValidTo >= today)).ToListAsync(ct))
            .Select(f => (Fact: f, Said: JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json) ?? [])).ToList();
        var known = answers.Where(a => a.Fact.Reference is not null).ToLookup(a => ServiceConstraints.SameLetter(a.Fact.Product!, a.Fact.Reference), a => a.Fact.Release);
        var rows = (await db.SupplierStatements.AsNoTracking().Where(s => s.RetiredAt == null && (search == null || Search.Has(s.Supplier, search) || Search.Has(s.Product, search)))
                .OrderBy(s => s.Supplier).ThenBy(s => s.Product).ThenBy(s => s.Release).Take(MaxRows).ToListAsync(ct))
            .Where(s => s.Reference is null || !known[ServiceConstraints.SameLetter(s.Product, s.Reference)].Any(release => ServiceConstraints.SameRelease(release, s.Release)))
            .Select(s => new SupplierStatementDto(s.Id, s.Supplier, s.Product, s.Release, s.StatementKind, s.TargetRelease, s.CommittedDate, s.Capability, s.Reference, s.FollowUpDate, s.EvidenceState, s.ObservedAt,
                Installed(s.Product, s.Release), sources.GetValueOrDefault(s.SourceInstanceId, ""), s.CurrentRevisionId, claim))
            .Concat(answers.Select(a => (a.Fact, A: a.Said.GetValueOrDefault("supplier") ?? "Not stated", a.Said))
                .Where(a => search is null || a.A.Contains(search, StringComparison.OrdinalIgnoreCase) || a.Fact.Product!.Contains(search, StringComparison.OrdinalIgnoreCase))
                .Select(a => new SupplierStatementDto(a.Fact.Id, a.A, a.Fact.Product!, a.Fact.Release, a.Said.GetValueOrDefault("response") ?? "other", a.Said.GetValueOrDefault("targetRelease"),
                    ServiceConstraints.Date(a.Said.GetValueOrDefault("committedDate")), a.Said.GetValueOrDefault("explanation"), a.Fact.Reference, ServiceConstraints.Date(a.Said.GetValueOrDefault("nextReviewDate")),
                    a.Fact.EvidenceState, a.Fact.ObservedAt, Installed(a.Fact.Product!, a.Fact.Release), sources.GetValueOrDefault(a.Fact.SourceInstanceId, ""), a.Fact.CurrentRevisionId, claim)));
        return [.. rows.OrderBy(s => s.Supplier, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Product, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Release, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).Take(MaxRows)];
    }

    /// <summary>What one connection shows. An older suite also names the key exchange and the server's kind of key. They count only where nothing more exact was reported.</summary>
    internal static IEnumerable<FunctionClass> UsesOf(string? group, string? groupId, string? suite, string? signature)
    {
        if (group is not null || groupId is not null) yield return new(CryptoFunction.KeyEstablishment, AlgorithmRegistry.ClassifyGroup(group, groupId));
        if (signature is not null) yield return new(CryptoFunction.HandshakeAuthentication, AlgorithmRegistry.ClassifySignature(signature));
        if (suite is null) yield break;
        foreach (var part in AlgorithmRegistry.ClassifyCipherSuite(suite))
            if (part.Function == CryptoFunction.KeyEstablishment ? group is null && groupId is null : part.Function != CryptoFunction.HandshakeAuthentication || signature is null)
                yield return part;
    }

    /// <summary>A name in a scanner's inventory, read by what the scanner says it is for.</summary>
    internal static AlgorithmClass Listed(InventoryItem item) => item.Function switch
    {
        _ when item.ProtocolVersion == AlgorithmRegistry.Ssh => AlgorithmRegistry.ClassifySsh(item.Function, item.Name),
        CryptoFunction.KeyEstablishment => AlgorithmRegistry.ClassifyKeyExchange(item.Name, item.RawId),
        CryptoFunction.HandshakeAuthentication => AlgorithmRegistry.ClassifySignature(item.Name),
        // A scanner can name the whole cipher suite. What protects the data is its cipher.
        CryptoFunction.DataProtection when AlgorithmRegistry.ClassifyCipherSuite(item.Name)[0].Algorithm is { Classification: not CryptoClass.Unknown } cipher => cipher,
        _ => AlgorithmRegistry.ClassifyDeclared(item.Name).Algorithm,
    };

    /// <summary>The name of a declared algorithm, with its parameter set when the name does not say it.</summary>
    internal static string DeclaredName(string name, string? parameterSet) => parameterSet is { Length: > 0 } p && !name.Contains(p, StringComparison.OrdinalIgnoreCase) ? name + "-" + p : name;
    internal static FunctionClass Declared(string name, string? primitive, string? parameterSet) => AlgorithmRegistry.ClassifyDeclared(DeclaredName(name, parameterSet), primitive);

    /// <summary>
    /// Distinct cryptographic uses by function. Key establishment, authentication, data protection and hashing are separate
    /// rows; a hybrid group is one use with both components. Unknown identifiers are listed with the reason (review queue).
    /// </summary>
    /// <param name="asked">Only uses of this algorithm, curve or size, and those that do not say which one they are. What a network scan found on
    /// offer is listed only then: every group of every server would bury the rest.</param>
    /// <param name="seenIn">One of <see cref="CryptoUseSource"/>.</param>
    public async Task<List<CryptoUseDto>> CryptoUsesAsync(QueryWindow w, string? function, string? classification, Guid? serviceId, CancellationToken ct, CryptoSubject? asked = null, string? seenIn = null)
    {
        var q = from f in db.Flows.AsNoTracking()
                where f.FirstIngestedAt <= w.AsOf && (serviceId == null || f.ServiceId == serviceId)
                from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                select new { f.ServiceId, f.SegmentId, r.ObservedAt, r.SelectedGroup, r.SelectedGroupId, r.CipherSuiteName, r.HandshakeSignature, r.Sni, r.DestinationPort, r.ProcessName, r.EvidenceState, r.Method };
        if (w.From is { } from) q = q.Where(x => x.ObservedAt >= from);
        if (w.To is { } to) q = q.Where(x => x.ObservedAt < to);
        // Equal connections are one row with a count, so a busy month is not read connection by connection.
        var flows = await q.GroupBy(x => new { x.ServiceId, x.SegmentId, x.SelectedGroup, x.SelectedGroupId, x.CipherSuiteName, x.HandshakeSignature, x.Sni, x.DestinationPort, x.ProcessName, x.EvidenceState, x.Method })
            .Select(g => new { g.Key, N = g.Count(), First = g.Min(x => x.ObservedAt), Last = g.Max(x => x.ObservedAt) }).ToListAsync(ct);
        var segments = await db.ServiceSegments.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var uses = new List<(string Function, AlgorithmClass Alg, string State, string Method, string SubjectKind, string Subject, Guid? ServiceId, Guid? SegmentId, string? Provider, string? Peer, int N, DateTimeOffset? First, DateTimeOffset? Last)>();
        foreach (var flow in flows)
        {
            var x = flow.Key;
            var subject = x.SegmentId is { } sid && segments.TryGetValue(sid, out var name) ? (x.ServiceId is { } v && services.TryGetValue(v, out var sn) ? sn + " / " : "") + name : "Unmatched observation";
            var peer = x.Sni is null ? null : x.Sni + ":" + x.DestinationPort;
            void Add(string fn, AlgorithmClass alg) => uses.Add((fn, alg, x.EvidenceState, x.Method, x.SegmentId is null ? "observation" : "segment", subject, x.ServiceId, x.SegmentId, x.ProcessName, peer, flow.N, flow.First, flow.Last));
            foreach (var use in UsesOf(x.SelectedGroup, x.SelectedGroupId, x.CipherSuiteName, x.HandshakeSignature)) Add(use.Function, use.Algorithm);
        }
        // Declared algorithms from bills of materials: listed as declared, per document, never merged with observed use.
        var declared = await (from c in db.BomComponents.AsNoTracking()
                              where c.CryptoAssetType == "algorithm" && c.RetiredAt == null && c.FirstKnownAt <= w.AsOf
                              join d in db.BomDocuments.AsNoTracking() on c.DocumentId equals d.Id
                              select new { c.Name, c.Primitive, c.ParameterSetIdentifier, d.RootName, d.RootVersion, d.SupplierName, c.FirstKnownAt }).ToListAsync(ct);
        if (serviceId is null)
            foreach (var c in declared)
            {
                var fc = Declared(c.Name, c.Primitive, c.ParameterSetIdentifier);
                uses.Add((fc.Function, fc.Algorithm, EvidenceState.Declared, ObservationMethod.Manifest, "bom", $"{c.RootName} {c.RootVersion}", null, null, c.SupplierName, null, 1, null, null));
            }
        // Sign-in and domain files: what a public file states, with functions of its own, so none of it counts for a connection.
        if (serviceId is null)
            foreach (var source in await IdentityQueries.ReadAsync(db, w.AsOf, null, ct))
                foreach (var use in source.Judged)
                    uses.Add((use.Class.Function, use.Class.Algorithm with { RawName = use.Class.Name }, EvidenceState.Declared, ObservationMethod.Manifest, "identity", source.Name, null, null, null, null, 1, null, null));
        // Scanner cipher inventories: what an endpoint offered when it was tested. Offered is capability, never observed use.
        if (serviceId is null)
        {
            var end = w.To ?? w.AsOf;
            var (fits, earlier) = ScopeQueries.ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.RecordKind == RecordKinds.CipherInventory && s.RetiredAt == null && s.FirstKnownAt <= w.AsOf), end, w.AsOf);
            void Offered(IReadOnlyList<InventoryItem> items, string? host, int? port, string state, string plugin, DateTimeOffset? at)
            {
                var target = (host ?? "unknown target") + ":" + port;
                foreach (var item in items) uses.Add((item.Function, Listed(item), state, ObservationMethod.Scanner, "endpoint", target, null, null, "plugin " + plugin, target, 1, at, at));
            }
            foreach (var s in await fits.Where(s => s.ItemsJson != null).Select(s => new { s.ItemsJson, Host = s.TargetHostname ?? s.TargetAddress, s.Port, s.EvidenceState, s.ObservedAt, s.PluginId }).ToListAsync(ct))
                Offered(JsonSerializer.Deserialize<List<InventoryItem>>(s.ItemsJson!, Canonical.Json) ?? [], s.Host, s.Port, s.EvidenceState, s.PluginId, s.ObservedAt);
            foreach (var extract in await earlier.Select(e => e.Revision.ExtractJson).ToListAsync(ct))
                if (Canonical.Deserialize(extract) is CipherInventoryRecord r) Offered(r.Items, r.TargetHostname ?? r.TargetAddress, r.Port, r.EvidenceState, r.PluginId, r.ObservedAt);
            if (asked is not null)
            {
                static List<InventoryItem> Tested(IReadOnlyList<InventoryItem> items, IEnumerable<string> groups) => [.. items.Concat(groups.Select(g => new InventoryItem(CryptoFunction.KeyEstablishment, g, null, null)))];
                (fits, earlier) = ScopeQueries.ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.RecordKind == RecordKinds.ScanResult && s.RetiredAt == null && s.FirstKnownAt <= w.AsOf), end, w.AsOf);
                foreach (var s in await fits.Where(s => (s.State == null || s.State != "mitigated") && (s.ItemsJson != null || s.OfferedGroupsJson != null)).Select(s => new { s.ItemsJson, s.OfferedGroupsJson, Host = s.TargetHostname ?? s.TargetAddress, s.Port, s.EvidenceState, s.ObservedAt, s.PluginId }).ToListAsync(ct))
                    Offered(Tested(s.ItemsJson is null ? [] : JsonSerializer.Deserialize<List<InventoryItem>>(s.ItemsJson, Canonical.Json) ?? [], List(s.OfferedGroupsJson)), s.Host, s.Port, s.EvidenceState, s.PluginId, s.ObservedAt);
                foreach (var extract in await earlier.Select(e => e.Revision.ExtractJson).ToListAsync(ct))
                    if (Canonical.Deserialize(extract) is ScanResultRecord { State: not "mitigated" } r) Offered(Tested(r.Items, r.OfferedGroups), r.TargetHostname ?? r.TargetAddress, r.Port, r.EvidenceState, r.PluginId, r.ObservedAt);
            }
        }
        if (asked is not null) uses.RemoveAll(u => asked.Judge(u.Alg) == UseMatch.No);
        if (seenIn is not null) uses.RemoveAll(u => CryptoUseSource.Of(u.SubjectKind) != seenIn);
        var rows = uses.GroupBy(u => (u.Function, Name: u.Alg.RawName, u.Alg.NumericId, u.State, u.Method, u.SubjectKind, u.Subject, u.ServiceId, u.SegmentId, u.Provider, u.Peer)).Select(g =>
        {
            var alg = g.First().Alg;
            return new CryptoUseDto(g.Key.Function, g.Key.Name, alg.NumericId, alg.Classification, alg.Family == "unknown" ? null : alg.Family, alg.Components, g.Key.State, g.Key.Method, g.Key.SubjectKind, g.Key.Subject,
                g.Key.ServiceId, g.Key.SegmentId, g.Key.Provider, alg.ParameterSet, g.Key.Peer, g.Sum(u => u.N), g.Min(u => u.First), g.Max(u => u.Last), alg.UnknownReason, AlgorithmRegistry.Version, alg.Standing, alg.Weakness, alg.WeaknessReason);
        });
        if (function is { Length: > 0 }) rows = rows.Where(r => r.Function == function);
        if (classification is { Length: > 0 }) rows = rows.Where(r => r.Classification == classification);
        return [.. rows.OrderBy(r => r.Function, StringComparer.Ordinal).ThenBy(r => r.Subject, StringComparer.Ordinal).ThenBy(r => r.Algorithm, StringComparer.Ordinal).ThenBy(r => r.Provider, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Servers a scanner tested that match nothing in inventory, one row per address, newest first. Their results are kept
    /// and count for no system until inventory, a network scan or traffic adds the server.
    /// </summary>
    public async Task<ScannedOutsideDto> ScannedOutsideInventoryAsync(Guid? sourceId, Guid? importRunId, CancellationToken ct)
    {
        var rows = await (from s in db.ScanResults.AsNoTracking()
                          where s.MatchStatus == MatchStatus.Unresolved && s.RetiredAt == null && (s.TargetAddress != null || s.TargetHostname != null) && (sourceId == null || s.SourceInstanceId == sourceId)
                              && (importRunId == null || db.SourceRecordRevisions.Any(r => r.Id == s.CurrentRevisionId && r.ImportRunId == importRunId))
                          group s by new { s.TargetAddress, s.TargetHostname, s.Port, s.SourceInstanceId } into g
                          select new { g.Key.TargetAddress, g.Key.TargetHostname, g.Key.Port, g.Key.SourceInstanceId, Last = g.Max(s => s.ObservedAt), N = g.Count() }).ToListAsync(ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var servers = rows.GroupBy(r => (r.TargetAddress ?? r.TargetHostname)!, StringComparer.OrdinalIgnoreCase).Select(g => new ScannedServerDto(g.Select(r => r.TargetAddress).FirstOrDefault(a => a != null), g.Select(r => r.TargetHostname).FirstOrDefault(h => h != null),
                [.. g.Select(r => r.Port).OfType<int>().Where(p => p > 0).Distinct().Order()], g.Sum(r => r.N), g.Max(r => r.Last), [.. g.Select(r => sources.GetValueOrDefault(r.SourceInstanceId)).OfType<string>().Distinct().Order(StringComparer.OrdinalIgnoreCase)]))
            .OrderByDescending(s => s.LastTestedAt).ThenBy(s => s.Address ?? s.Hostname, StringComparer.Ordinal).ToList();
        return new ScannedOutsideDto(servers.Count, [.. servers.Take(200)]);
    }

    /// <summary>Per-source freshness, lag, backlog and last outcome. A failed or skipped feed never looks like a successful empty one.</summary>
    public async Task<List<ConnectorHealthDto>> ConnectorHealthAsync(Guid? only, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var sources = await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null && (only == null || s.Id == only)).OrderBy(s => s.Code).ToListAsync(ct);
        var ids = sources.Select(s => s.Id).ToList();
        var runs = await db.ImportRuns.AsNoTracking().Where(r => ids.Contains(r.SourceInstanceId) && r.Mode == "commit").GroupBy(r => r.SourceInstanceId)
            .Select(g => new { g.Key, Last = g.OrderByDescending(r => r.Number).First(), LastGood = g.Where(r => r.Status == ImportStatus.Succeeded || r.Status == ImportStatus.Partial).Max(r => r.FinishedAt), Backlog = g.Count(r => r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running) })
            .ToListAsync(ct);
        return [.. sources.Select(s =>
        {
            var run = runs.FirstOrDefault(r => r.Key == s.Id);
            var lag = run?.LastGood is { } good ? (int?)Math.Floor((now - good).TotalMinutes) : null;
            var stale = s.FreshnessLimitMinutes is { } limit && (lag is null || lag > limit);
            var status = s.StoppedReason is not null ? "stopped" : s.Paused ? "paused" : run is null ? "neverRun" : run.Last.Status == ImportStatus.Failed ? "failing"
                // Every record of the last delivery was turned away: the source answered, and gave COVE nothing it can use.
                // Rows it already has are delivered, not turned away: a file sent again with the same known gaps is no trouble.
                : run.Last is { Accepted: 0, Duplicate: 0, Rejected: > 0 } ? "rejecting" : stale ? "stale" : "ok";
            return new ConnectorHealthDto(s.Id, s.Code, s.Name, s.AdapterKind, status, s.Verification, s.Paused, s.ScheduleMinutes, s.NextRunAt, run?.LastGood, run?.Last.CreatedAt, run?.Last.Status,
                run?.Last.Status == ImportStatus.Failed ? run.Last.FailureCode : null, run?.Last is { Status: ImportStatus.Succeeded, Total: 0 }, s.FreshnessLimitMinutes, lag, stale, run?.Backlog ?? 0,
                run is null ? null : new ImportCountsDto(run.Last.Total, run.Last.Accepted, run.Last.Rejected, run.Last.Duplicate, run.Last.Unresolved), s.StoppedReason, s.CheckpointJson is not null, run?.Last.PublicId);
        })];
    }
}
