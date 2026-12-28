using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Connectors.Readiness;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record AreaStatusDto(string Area, string Status, DateTimeOffset? LatestEvidenceAt, int FreshnessHours, IReadOnlyList<string> Gaps);
/// <param name="Impact">The impact an owner stated in the template designation, as written. Null when nobody stated one.</param>
public sealed record SystemCoverageDto(Guid Id, string Name, string? SystemClass, string? Criticality, OwnerDto? Owner, string Status, bool Excluded, string? ExclusionReference,
    IReadOnlyList<AreaStatusDto> Areas, IReadOnlyList<string> Gaps, bool Discovered = false, string? Impact = null);
public sealed record CoverageDto(WindowDto Window, int Population, int Excluded, int Eligible, int Full, int Partial, int Stale, int Unseen, Rate FullCoverage,
    IReadOnlyList<SystemCoverageDto> Systems, string Definition)
{
    /// <summary>The caller's role may not see areas and gaps, so they were emptied. Empty then means hidden, not nothing.</summary>
    public bool DetailHidden { get; init; }
}
public sealed record ScanEvidenceDto(Guid Id, string ScanId, string PluginId, string ResultKind, DateTimeOffset? ObservedAt, IReadOnlyList<string> OfferedGroups, string Source, string? State, Guid? EvidenceId)
{
    /// <summary>What the source said about this result: why, what is weak, and advice for the owner.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>What an SSH server lists beside its key exchange methods, in its own order. Empty when the source did not read them.</summary>
    public IReadOnlyList<string> HostKeys { get; init; } = [];
    public IReadOnlyList<string> Ciphers { get; init; } = [];
    public IReadOnlyList<string> Macs { get; init; } = [];
}
/// <summary>One server address before its tests are read: whose it is, and the records it stands for.</summary>
public sealed record CapabilityPlace(Guid? SystemId, Guid AssetId, IReadOnlySet<Guid> EndpointIds);
public sealed record EndpointCapabilityDto(Guid EndpointId, string? Hostname, int Port, string AssetName, string? ServiceName, string? SystemName, string Status,
    IReadOnlyList<string> OfferedGroups, IReadOnlyList<ScanEvidenceDto> Evidence, string Reason, DateTimeOffset? LastTestedAt = null, bool Discovered = false,
    string? Protocol = null, string? OperatingSystem = null, string? Standard = null)
{
    /// <summary>How it proves who it is, apart from key exchange. Null when nothing is known.</summary>
    public ServerAuthenticationDto? Authentication { get; init; }
    /// <summary>Whether it also accepts classical key exchange. Null unless it accepts quantum-safe.</summary>
    public ClassicalFallback? Classical { get; init; }
    /// <summary>The connections that describe or tested this server address, by name. It is counted once whatever their number.</summary>
    public IReadOnlyList<string> SeenBy { get; init; } = [];
    /// <summary>Every system that uses this address. `SystemName` is only the first of them. For goals, which are counted on the server.</summary>
    [JsonIgnore] public IReadOnlyList<Guid> SystemIds { get; init; } = [];
    /// <summary>The system that `SystemName` names.</summary>
    [JsonIgnore] public Guid? SystemId { get; init; }
    /// <summary>The machine that `AssetName` names.</summary>
    [JsonIgnore] public Guid AssetId { get; init; }
    /// <summary>Every record of this address, itself first. For <see cref="WhatItTakesQueries"/>.</summary>
    [JsonIgnore] public IReadOnlyList<Guid> EndpointIds { get; init; } = [];
    /// <summary>What it takes to make this address quantum-safe. Null until it is asked for, and without a current test.</summary>
    public WhatItTakes? Takes { get; init; }
}
public sealed record CapabilityDto(WindowDto Window, int Offered, int Negative, int Conflicting, int Untested, int Total, Rate OfferedRate, IReadOnlyList<EndpointCapabilityDto> Endpoints, string Definition)
{
    /// <summary>The caller's role may not see scanner results and machines, so they were emptied.</summary>
    public bool DetailHidden { get; init; }
    /// <summary>For a reader who may see totals and addresses, but no single scan and no machine.</summary>
    public CapabilityDto WithoutDetail() => this with { DetailHidden = true, Endpoints = [.. Endpoints.Select(e => e with { AssetName = "", Evidence = [], Takes = WhatItTakesQueries.VerdictOnly(e.Takes) })] };
    /// <summary>The day the catalog behind `Takes` was read. Null when nobody asked for it.</summary>
    public DateOnly? CatalogReadOn { get; init; }
}

/// <summary>Server addresses by result. `Nist` is part of `Offered`, and `Stale` (tested, but too long ago to count) is part of `Untested`.</summary>
public sealed record CapabilityCountsDto(int Offered, int Nist, int Negative, int Conflicting, int Untested, int Stale)
{
    public int Total => Offered + Negative + Conflicting + Untested;

    /// <summary>The only place the headline is counted: GET /capability and the daily record both use it.</summary>
    public static CapabilityCountsDto Of(IReadOnlyCollection<EndpointCapabilityDto> rows)
    {
        int Count(string status) => rows.Count(r => r.Status == status);
        return new(Count("offered"), rows.Count(r => r is { Status: "offered", Standard: "nist" }), Count("negative"), Count("conflicting"), Count("untested"), rows.Count(r => r is { Status: "untested", LastTestedAt: not null }));
    }

    /// <summary>Whether tests give a figure at all: there is a current one, and not half of them are out of date.</summary>
    public static bool IsKnown(int total, int untested, int stale) => total > untested && !(stale > 0 && stale * 2 >= total);

    public static CapabilityCountsDto operator +(CapabilityCountsDto a, CapabilityCountsDto b) =>
        new(a.Offered + b.Offered, a.Nist + b.Nist, a.Negative + b.Negative, a.Conflicting + b.Conflicting, a.Untested + b.Untested, a.Stale + b.Stale);
}

/// <summary>
/// Scope metrics (COVE-Build.md §9). Coverage and capability are separate from observed adoption and from policy
/// results. Every system in the dated population appears, whether or not any collector reaches it.
/// </summary>
public sealed class ScopeQueries(CoveDbContext db)
{
    public const int DefaultScannerFreshnessHours = 14 * 24;
    private static IReadOnlyList<string> List(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<string>>(json, Canonical.Json) ?? [];
    private static IReadOnlyList<InventoryItem> Items(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<InventoryItem>>(json, Canonical.Json) ?? [];
    private static List<string> Ssh(Tested s, string function) => [.. s.Items.Where(i => i.Function == function && i.ProtocolVersion == AlgorithmRegistry.Ssh).Select(i => i.Name)];
    private static DateTimeOffset End(QueryWindow w) => w.To ?? w.AsOf;

    /// <summary>What <see cref="Pipeline.RecordPublisher"/> puts before the key of a cipher inventory, in the table and not in the history.</summary>
    internal const string InventoryKey = Pipeline.RecordPublisher.InventoryKey;

    internal sealed class EarlierScan
    {
        public required ScanResult Scan { get; init; }
        public required SourceRecordRevision Revision { get; init; }
    }

    /// <summary>
    /// The newest result of each row that was made before <paramref name="end"/> and known at <paramref name="asOf"/>. A repeated scan of an
    /// address overwrites its row, so when the row holds a later result the one that fits is in the history.
    /// </summary>
    internal static (IQueryable<ScanResult> Fits, IQueryable<EarlierScan> Earlier) ScansAt(CoveDbContext db, IQueryable<ScanResult> of, DateTimeOffset end, DateTimeOffset asOf) => (
        of.Where(s => (s.ObservedAt == null || s.ObservedAt < end) && !db.SourceRecordRevisions.Any(r => r.Id == s.CurrentRevisionId && r.IngestedAt > asOf)),
        from s in of
        where s.ObservedAt >= end || db.SourceRecordRevisions.Any(r => r.Id == s.CurrentRevisionId && r.IngestedAt > asOf)
        from r in db.SourceRecordRevisions.AsNoTracking().Where(r => r.SourceInstanceId == s.SourceInstanceId && r.RecordKind == s.RecordKind
            && r.NativeKey == (s.RecordKind == RecordKinds.CipherInventory ? s.NativeKey.Substring(InventoryKey.Length) : s.NativeKey)
            && !r.AmbiguousContent && r.IngestedAt <= asOf && r.ObservedAt < end).OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.IngestedAt).Take(1)
        select new EarlierScan { Scan = s, Revision = r });

    /// <summary>One scanner result about an endpoint, from its row or from the history.</summary>
    private sealed record Tested(Guid Id, Guid EndpointId, Guid Source, string ScanId, string PluginId, string ResultKind, DateTimeOffset? ObservedAt, string? State, IReadOnlyList<string> Offered, IReadOnlyList<string> Notes, IReadOnlyList<InventoryItem> Items, Guid? EvidenceId, string? Context);

    private async Task<ILookup<Guid, Tested>> TestedAsync(List<Guid> endpoints, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        var (fits, earlier) = ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.EndpointId != null && endpoints.Contains(s.EndpointId.Value) && s.RecordKind == RecordKinds.ScanResult && s.RetiredAt == null && s.FirstKnownAt <= asOf), end, asOf);
        var tested = (await fits.Where(s => s.ObservedAt != null && (s.ResultKind == ScanResultKinds.PqcOffered || s.ResultKind == ScanResultKinds.PqcNotOffered)).ToListAsync(ct))
            .Select(s => new Tested(s.Id, s.EndpointId!.Value, s.SourceInstanceId, s.ScanId, s.PluginId, s.ResultKind, s.ObservedAt, s.State, List(s.OfferedGroupsJson), List(s.NotesJson), Items(s.ItemsJson), s.CurrentRevisionId, s.TestContext)).ToList();
        foreach (var e in await earlier.Select(e => new { e.Scan.Id, EndpointId = e.Scan.EndpointId!.Value, e.Scan.SourceInstanceId, RevisionId = e.Revision.Id, e.Revision.ExtractJson }).ToListAsync(ct))
            if (Canonical.Deserialize(e.ExtractJson) is ScanResultRecord { ResultKind: ScanResultKinds.PqcOffered or ScanResultKinds.PqcNotOffered } r)
                tested.Add(new Tested(e.Id, e.EndpointId, e.SourceInstanceId, r.ScanId, r.PluginId, r.ResultKind, r.ObservedAt, r.State, r.OfferedGroups, r.Uncertainty, r.Items, e.RevisionId, r.TestContext));
        return tested.ToLookup(t => t.EndpointId);
    }

    internal async Task<Dictionary<Guid, ScopeExclusion>> ExclusionsAsync(QueryWindow w, CancellationToken ct)
    {
        var at = End(w);
        var rows = await db.ScopeExclusions.AsNoTracking().Where(e => (e.Status == "approved" || e.Status == "expired" || e.Status == "revoked") && e.DecidedAt <= w.AsOf).ToListAsync(ct);
        // In force at the window end: approved before the cutoff, effective, and not past its expiry then.
        return rows.Where(e => (e.EffectiveFrom ?? DateTimeOffset.MinValue) <= at && e.ExpiresAt > at).GroupBy(e => e.SystemId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.DecidedAt).First());
    }

    public async Task<CoverageDto> CoverageAsync(QueryWindow w, CancellationToken ct)
    {
        var end = End(w);
        // Someone else's service that traffic revealed is listed in inventory, and is not part of this site's population.
        var systems = await db.Systems.AsNoTracking().Where(s => (s.RetiredAt == null || (s.RetiredAt > end && s.SupersededById == null && !db.SourceInstances.Any(x => x.Id == s.SourceInstanceId && x.RemovedAt != null))) && s.SystemClass != Pipeline.TrafficDiscovery.OutsideClass).OrderBy(s => s.Name).ToListAsync(ct);
        var exclusions = await ExclusionsAsync(w, ct);
        var requirements = await db.CoverageRequirements.AsNoTracking().ToListAsync(ct);
        var services = (await db.Services.AsNoTracking().Where(s => s.RetiredAt == null && s.SystemId != null).Select(s => new { s.Id, s.SystemId }).ToListAsync(ct)).ToLookup(s => s.SystemId!.Value, s => s.Id);
        var segments = (await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct)).ToLookup(s => s.ServiceId!.Value);
        var assets = (await db.Assets.AsNoTracking().Where(a => a.RetiredAt == null && a.SystemId != null).Select(a => new { a.Id, a.SystemId }).ToListAsync(ct)).ToLookup(a => a.SystemId!.Value, a => a.Id);
        var (fits, earlier) = ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.AssetId != null && s.FirstKnownAt <= w.AsOf && s.RetiredAt == null), end, w.AsOf);
        var scans = (await fits.Where(s => s.ObservedAt != null).Select(s => new { s.AssetId, s.EndpointId, s.ObservedAt }).ToListAsync(ct))
            .Concat(await earlier.Select(e => new { e.Scan.AssetId, e.Scan.EndpointId, e.Revision.ObservedAt }).ToListAsync(ct)).ToLookup(s => s.AssetId!.Value);
        var flows = (await (from f in db.Flows
                            where f.SegmentId != null && f.FirstIngestedAt <= w.AsOf && f.ObservedAt < end
                            group f by f.SegmentId into g
                            select new { SegmentId = g.Key!.Value, Latest = g.Max(x => x.ObservedAt) }).ToListAsync(ct)).ToDictionary(f => f.SegmentId, f => f.Latest);
        var owners = await OwnersAsync(systems.Select(s => s.Id).ToList(), w.AsOf, ct);

        // The owner's statement, newest first, as the page Designations reads it.
        var impacts = (await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.Designation && f.SystemId != null).Select(f => new { f.SystemId, f.ObservedAt, f.AttributesJson }).ToListAsync(ct))
            .GroupBy(f => f.SystemId!.Value).ToDictionary(g => g.Key, g => JsonSerializer.Deserialize<Dictionary<string, string>>(g.OrderByDescending(f => f.ObservedAt).First().AttributesJson, Canonical.Json)?.GetValueOrDefault("impact"));

        var rows = new List<SystemCoverageDto>();
        foreach (var system in systems)
        {
            var required = requirements.Where(r => (r.SystemClass == null || r.SystemClass == system.SystemClass) && (r.Criticality == null || r.Criticality == system.Criticality))
                .GroupBy(r => r.Area).Select(g => g.OrderBy(r => r.FreshnessHours).First()).OrderBy(r => r.Area, StringComparer.Ordinal).ToList();
            var systemSegments = services[system.Id].SelectMany(id => segments[id]).OrderBy(s => s.Sequence).ToList();
            var areas = new List<AreaStatusDto>();
            foreach (var requirement in required)
            {
                var freshFrom = end.AddHours(-requirement.FreshnessHours);
                var gaps = new List<string>();
                DateTimeOffset? latest;
                if (requirement.Area == "scanner")
                {
                    var mine = assets[system.Id].SelectMany(id => scans[id]).ToList();
                    latest = mine.Max(s => s.ObservedAt);
                    // Every client-facing service endpoint of the system should have a current scan result.
                    foreach (var segment in systemSegments.Where(s => s.InitiatorClientGroup != null && s.TargetEndpointId != null))
                        if (!mine.Any(s => s.EndpointId == segment.TargetEndpointId && s.ObservedAt >= freshFrom))
                            gaps.Add($"Server address {segment.TargetHostname}:{segment.TargetPort} has no current scan result.");
                }
                else
                {
                    latest = systemSegments.Max(s => flows.GetValueOrDefault(s.Id));
                    foreach (var segment in systemSegments)
                        if (!(flows.GetValueOrDefault(segment.Id) >= freshFrom))
                            gaps.Add($"No current traffic seen on path step '{segment.Name}'.");
                    if (systemSegments.Count == 0) gaps.Add("No path step is on record for this system, so it is not known which traffic belongs to it.");
                }
                var status = latest is null ? "none" : latest >= freshFrom ? (gaps.Count == 0 ? "current" : "currentWithGap") : "stale";
                areas.Add(new AreaStatusDto(requirement.Area, status, latest, requirement.FreshnessHours, gaps));
            }
            // Full: every required area current with no gap. Partial: at least one current area and an outstanding gap.
            // Stale: historical evidence, nothing current. Unseen: no accepted evidence in any required area.
            var anyCurrent = areas.Any(a => a.Status is "current" or "currentWithGap");
            var coverage = areas.Count == 0 ? "unseen"
                : areas.All(a => a.Status == "current") ? "full"
                : anyCurrent ? "partial"
                : areas.Any(a => a.Status == "stale") ? "stale" : "unseen";
            var systemGaps = areas.Count == 0 ? ["No collection requirement applies to this system; it cannot be counted as covered."] : areas.SelectMany(a => a.Gaps).ToList();
            foreach (var a in areas.Where(a => a.Status == "none")) systemGaps.Add(a.Area == "scanner" ? "No scan result yet." : "No traffic seen yet.");
            foreach (var a in areas.Where(a => a.Status == "stale")) systemGaps.Add($"The newest {(a.Area == "scanner" ? "scan" : "traffic seen")} is older than {Span(a.FreshnessHours)}.");
            exclusions.TryGetValue(system.Id, out var exclusion);
            rows.Add(new SystemCoverageDto(system.Id, system.Name, system.SystemClass, system.Criticality, owners.GetValueOrDefault(system.Id), coverage, exclusion is not null, exclusion?.ApprovalReference, areas, systemGaps, system.NativeKey.StartsWith(Pipeline.TrafficDiscovery.Prefix, StringComparison.Ordinal), impacts.GetValueOrDefault(system.Id)));
        }
        var eligible = rows.Where(r => !r.Excluded).ToList();
        int Count(string s) => eligible.Count(r => r.Status == s);
        return new CoverageDto(new WindowDto(w.From, w.To, w.AsOf), rows.Count, rows.Count - eligible.Count, eligible.Count, Count("full"), Count("partial"), Count("stale"), Count("unseen"),
            Rate.Of(Count("full"), eligible.Count), rows,
            "A system counts as covered when every kind of evidence it needs is current. Systems left out by an approved exclusion are not counted.");
    }

    /// <param name="only">Which server addresses the caller needs. The tests and certificates of the others are not read, and each address says the same as in the whole answer.</param>
    public async Task<CapabilityDto> CapabilityAsync(QueryWindow w, CancellationToken ct, Func<CapabilityPlace, bool>? only = null)
    {
        var end = End(w);
        var exclusions = await ExclusionsAsync(w, ct);
        var freshness = await db.CoverageRequirements.AsNoTracking().Where(r => r.Area == "scanner").Select(r => (int?)r.FreshnessHours).MinAsync(ct) ?? DefaultScannerFreshnessHours;
        var freshFrom = end.AddHours(-freshness);
        // Eligible: endpoints that a client population connects to (the target of a segment initiated by a client group),
        // for systems that are not excluded. Untested endpoints stay in the denominator.
        var targets = await (from g in db.ServiceSegments.AsNoTracking()
                             where g.RetiredAt == null && g.InitiatorClientGroup != null && g.TargetEndpointId != null && g.ServiceId != null
                             join s in db.Services.AsNoTracking() on g.ServiceId equals s.Id
                             join e in db.Endpoints.AsNoTracking() on g.TargetEndpointId equals e.Id
                             join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                             join y in db.Systems.AsNoTracking() on s.SystemId equals y.Id into jy
                             from y in jy.DefaultIfEmpty()
                                 // An outside service is not this site's to scan or change, so it is not counted here.
                             where y == null || y.SystemClass != Pipeline.TrafficDiscovery.OutsideClass
                             select new { Endpoint = e, AssetSource = a.SourceInstanceId, AssetName = a.Name, AssetKey = a.NativeKey, AssetSystem = a.OperatingSystem, ServiceName = s.Name, SystemId = (Guid?)y.Id, SystemName = y.Name }).ToListAsync(ct);
        var eligible = targets.Where(t => t.SystemId is null || !exclusions.ContainsKey(t.SystemId.Value)).GroupBy(t => t.Endpoint.Id).Select(g => g.First()).OrderBy(t => t.Endpoint.Hostname, StringComparer.Ordinal).ToList();
        // One server address is one row, also when two records of it are kept apart: a name in front of two machines, or
        // two connections whose records nobody has said are one. An endpoint with no name is only itself.
        var sameAddress = eligible.ToLookup(t => t.Endpoint.Hostname is { Length: > 0 } host ? $"{host}|{t.Endpoint.Port}|{t.Endpoint.Transport}" : t.Endpoint.Id.ToString());
        eligible = [.. sameAddress.Select(g => g.OrderBy(t => t.Endpoint.FirstKnownAt).ThenBy(t => t.Endpoint.Id).First())];
        var alike = sameAddress.SelectMany(g => g.Select(t => (t.Endpoint.Id, All: g.Select(x => x.Endpoint.Id).ToHashSet()))).ToDictionary(x => x.Id, x => x.All);
        if (only is not null) eligible = [.. eligible.Where(t => only(new(t.SystemId, t.Endpoint.AssetId, alike[t.Endpoint.Id])))];
        var ids = eligible.SelectMany(t => alike[t.Endpoint.Id]).ToList();
        var users = targets.Where(t => t.SystemId is { } id && !exclusions.ContainsKey(id)).ToLookup(t => t.Endpoint.Id, t => t.SystemId!.Value);
        // Who describes each address: the owner of the row that counts, and of the rows of other connections it stands for.
        var describing = (await (from e in db.Endpoints.AsNoTracking()
                                 where e.SupersededById != null && ids.Contains(e.SupersededById.Value)
                                 join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                                 select new { Id = e.SupersededById!.Value, a.SourceInstanceId }).ToListAsync(ct)).Concat(targets.Select(t => new { t.Endpoint.Id, SourceInstanceId = t.AssetSource })).ToLookup(x => x.Id, x => x.SourceInstanceId);
        var scans = await TestedAsync(ids, end, w.AsOf, ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var presented = await ServerAuthenticationDto.PresentedAsync(db, [.. eligible.Select(t => (t.Endpoint.Id, t.Endpoint.Hostname, t.Endpoint.Port))], end, w.AsOf, ct);

        var rows = new List<EndpointCapabilityDto>();
        foreach (var t in eligible)
        {
            var mine = alike[t.Endpoint.Id].SelectMany(id => scans[id]).ToList();
            var current = mine.Where(s => s.ObservedAt >= freshFrom && s.State != "mitigated").ToList();
            // The newest result of each scan is what that scan says; scans that disagree are shown as a conflict, with both.
            var latestPerScan = current.GroupBy(s => (s.Source, s.ScanId)).Select(g => g.OrderByDescending(s => s.ObservedAt).First()).ToList();
            var newest = latestPerScan.Count == 0 ? null : latestPerScan.Max(s => s.ObservedAt);
            var deciding = latestPerScan.Where(s => s.ObservedAt == newest).ToList();
            var kinds = deciding.Select(s => s.ResultKind).Distinct().ToList();
            var (status, reason) = kinds.Count switch
            {
                0 => ("untested", mine.Count > 0 ? $"The newest scan is older than {Span(freshness)}." : "No scan has tested this server address yet."),
                1 when kinds[0] == ScanResultKinds.PqcOffered => ("offered", "The scan found that this server address accepts quantum-safe key exchange. Traffic shows whether anyone uses it."),
                1 => ("negative", "The scan found no quantum-safe key exchange on offer, on the path and at the time it tested."),
                _ => ("conflicting", "The newest scans disagree. Each is listed with its data source and its date."),
            };
            var evidence = current.OrderByDescending(s => s.ObservedAt).Select(s => new ScanEvidenceDto(s.Id, s.ScanId, s.PluginId, s.ResultKind, s.ObservedAt, s.Offered, sources.GetValueOrDefault(s.Source, ""), s.State, s.EvidenceId) { Notes = s.Notes, HostKeys = Ssh(s, CryptoFunction.HandshakeAuthentication), Ciphers = Ssh(s, CryptoFunction.DataProtection), Macs = Ssh(s, CryptoFunction.Hash) }).ToList();
            var offered = status == "offered" ? deciding.SelectMany(s => s.Offered).Where(g => AlgorithmRegistry.IsPqSelection(AlgorithmRegistry.ClassifyGroup(g).Classification)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList() : [];
            // A withdrawn draft (the Kyber hybrids of 2023) is post-quantum in name only: current clients no longer
            // offer it, so a server that accepts nothing newer is not counted as quantum-safe. The names stay listed.
            if (status == "offered" && StandardOf(offered) == "obsolete")
                (status, reason) = ("negative", $"The only post-quantum offer is a withdrawn draft ({string.Join(", ", offered)}). Current clients no longer use it, so this address does not count as quantum-safe until it offers ML-KEM.");
            rows.Add(new EndpointCapabilityDto(t.Endpoint.Id, t.Endpoint.Hostname, t.Endpoint.Port, t.AssetName, t.ServiceName, t.SystemName, status, offered, evidence, reason,
                // The newest test of any age, so an endpoint whose test has aged out reads as stale, not as never tested.
                mine.Max(s => s.ObservedAt), t.AssetKey.StartsWith(Pipeline.TrafficDiscovery.Prefix, StringComparison.Ordinal), t.Endpoint.Protocol, t.AssetSystem, StandardOf(offered))
            {
                Authentication = t.Endpoint.Protocol == AlgorithmRegistry.Ssh
                    ? ServerAuthenticationDto.OfHostKeys(evidence.Select(s => s.HostKeys).FirstOrDefault(k => k.Count > 0) ?? [])
                    : ServerAuthenticationDto.Of(current.OrderByDescending(s => s.ObservedAt).Select(s => s.Items.FirstOrDefault(i => i.Function == CryptoFunction.HandshakeAuthentication && i.ProtocolVersion is null)?.Name).FirstOrDefault(name => name is not null),
                        presented.GetValueOrDefault(t.Endpoint.Id)),
                Classical = status == "offered" ? ClassicalOf(current) : null,
                SeenBy = [.. alike[t.Endpoint.Id].SelectMany(id => describing[id]).Concat(mine.Select(s => s.Source)).Distinct().Select(id => sources.GetValueOrDefault(id)).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)],
                SystemId = t.SystemId,
                AssetId = t.Endpoint.AssetId,
                EndpointIds = [t.Endpoint.Id, .. alike[t.Endpoint.Id].Where(id => id != t.Endpoint.Id)],
                SystemIds = [.. alike[t.Endpoint.Id].SelectMany(id => users[id]).Distinct()],
            });
        }
        var counts = CapabilityCountsDto.Of(rows);
        return new CapabilityDto(new WindowDto(w.From, w.To, w.AsOf), counts.Offered, counts.Negative, counts.Conflicting, counts.Untested, counts.Total, Rate.Of(counts.Offered, counts.Total), rows,
            "Server addresses that a current scan found to accept quantum-safe key exchange, over all server addresses in scope that people and programs connect to, untested ones included. Outside services found in traffic are not counted.");
    }

    /// <summary>
    /// What the newest current scan that tried classical key exchange says. A scan that did not try it is passed over: it changes nothing about
    /// one that did. When several were made at that moment and one was accepted, it is accepted.
    /// </summary>
    private static ClassicalFallback ClassicalOf(IEnumerable<Tested> current) =>
        current.Where(s => s.ResultKind == ScanResultKinds.PqcOffered).Select(s => (s.ObservedAt, Said: ClassicalFallback.Of(s.PluginId, s.Offered, s.Context))).Where(x => x.Said != ClassicalFallback.NotTested)
            .OrderByDescending(x => x.ObservedAt).ThenByDescending(x => x.Said.State == ClassicalState.AlsoClassical).ThenByDescending(x => x.Said.State == ClassicalState.NotKnown).Select(x => x.Said).FirstOrDefault() ?? ClassicalFallback.NotTested;

    /// <summary>Whole days read better than 192 hours.</summary>
    private static string Span(int hours) => hours % 24 == 0 ? Policy.Said.Of(hours / 24, "day") : Policy.Said.Of(hours, "hour");

    /// <summary>How good the best offered method is: `nist` when it uses ML-KEM, `other` for a hybrid that is not a NIST standard, `obsolete` for a withdrawn draft or a broken method.</summary>
    public static string? StandardOf(IEnumerable<string> groups)
    {
        var offers = groups.Select(g => AlgorithmRegistry.ClassifyGroup(g)).Where(c => AlgorithmRegistry.IsPqSelection(c.Classification)).ToList();
        return offers.Count == 0 ? null
            : offers.Any(c => c.Weakness is null && c.Components.Any(name => name.StartsWith("ML-KEM", StringComparison.Ordinal))) ? "nist"
            : offers.Any(c => c.Weakness is null) ? "other"
            : "obsolete";
    }

    /// <summary>The owner on record of each of these systems.</summary>
    public async Task<Dictionary<Guid, OwnerDto>> OwnersAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == "system" && ids.Contains(o.SubjectId) && o.Responsibility == "service" && o.KnownAt <= at && (o.EffectiveTo == null || o.EffectiveTo > at)).ToListAsync(ct);
        return rows.GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).Select(o => new OwnerDto(o.OwnerName ?? o.OwnerReference ?? "Unnamed owner", o.OwnerReference, o.SupportGroup, o.EffectiveFrom == DateTimeOffset.MinValue ? null : o.EffectiveFrom)).First());
    }
}
