using System.Text.Json;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record CbomSystemDto(Guid Id, string Name);
/// <summary>One cryptography list in short. <paramref name="Kind"/> is one of <see cref="CbomKind"/>.</summary>
/// <param name="System">A service: what the console calls a system.</param>
public sealed record CbomDto(string Kind, Guid Id, string Name, string? Version, string? SupplierName, CbomSystemDto? System, int Assets, int NotQuantumSafe, int Weak, int Keys, int Unknown, int QuantumSafe,
    DateTimeOffset AsOf, bool Complete, bool MayExport, IReadOnlyList<string> Origins);
public sealed record CbomPage(IReadOnlyList<CbomDto> Items, int Total, bool Cut, IReadOnlyList<string> Kinds);
public sealed record CbomVersionDto(string Kind, Guid Id, string? Version, DateTimeOffset AsOf);
public sealed record CbomWindowDto(DateTimeOffset From, DateTimeOffset To);
public sealed record CbomDetailDto(CbomDto Summary, IReadOnlyList<CbomAsset> Assets, bool Cut, IReadOnlyList<CbomVersionDto> Versions, IReadOnlyList<string> LeftOut, CbomWindowDto? Window);
public sealed record CbomComparisonDto(CbomDto Left, CbomDto Right, CbomWindowDto? LeftWindow, CbomWindowDto? RightWindow, IReadOnlyList<CbomAsset> Added, IReadOnlyList<CbomAsset> Gone, int Same, bool Cut, bool ReadDifferently);

/// <summary>What the caller may read and take along. The API works it out from the roles; nothing here looks at a person.</summary>
public sealed record CbomRights(bool Detail, bool Code, bool Export)
{
    public IReadOnlyList<string> Kinds { get; } = [.. CbomKind.All.Where(k => k == CbomKind.Code ? Code : Detail)];
}

/// <summary>One list with every asset, before it is cut for an answer.</summary>
public sealed record CbomLoaded(CbomDto Summary, IReadOnlyList<CbomAsset> Assets, IReadOnlyList<string> LeftOut)
{
    /// <summary>For a system with a start given: the window that was used.</summary>
    public CbomWindowDto? Window { get; init; }

    /// <summary>The rule sets its code reviews were read with. Empty for a list without code.</summary>
    public IReadOnlyList<string> RuleSets { get; init; } = [];
}

/// <summary>
/// Every cryptography list of the site in scope: the bills suppliers sent, the code reviews, and one for each system COVE holds evidence for.
/// Nothing is stored: a list is put together when it is read. How COVE knows an asset stays with it, so the same algorithm known in two ways
/// is two rows. The number of queries does not depend on the number of systems, bills or reviews, and the parts of bills are counted in the database.
/// </summary>
public sealed class CbomQueries(CoveDbContext db)
{
    public const int MaxRows = 500;
    public const int MaxAssets = 2000;
    public const int MaxVersions = 20;
    private const string Mitigated = "mitigated";
    private const string NotReported = "Key exchange not reported";

    // ---------- Answers ----------

    public async Task<CbomPage> ListAsync(CbomRights rights, QueryWindow w, string? kind, Guid? serviceId, string? search, CancellationToken ct)
    {
        bool Wanted(string k) => rights.Kinds.Contains(k) && (kind is null || kind == k);
        var places = await PlacesAsync(db.Services, search, ct);
        var service = serviceId is { } id ? places.Find(p => p.Id == id) : null;
        if (serviceId is not null && service is null) return new([], 0, false, rights.Kinds);

        // What the filters leave out is not read: neither the systems without the text, nor which bill is installed where when no row says so.
        var chosen = Wanted(CbomKind.System) ? places.Where(p => p.Found && (service is null || p == service)).ToList() : [];
        var (bills, billsTotal) = Wanted(CbomKind.Supplier) && service is null ? await BillsAsync(search, null, ct) : ([], 0);
        var ofOneSystem = Wanted(CbomKind.Supplier) && service is not null;
        var map = await MapAsync(places, chosen.Count > 0 || bills.Count > 0 || ofOneSystem, chosen.Count > 0, ct);
        var deployed = map.ByAsset.Count == 0 ? [] : await DeployedAsync(map, chosen.Count > 0 || ofOneSystem ? null : [.. bills.Select(b => b.Id)], ct);
        if (ofOneSystem) (bills, billsTotal) = await BillsAsync(search, [.. deployed.Where(d => d.Service == service!.Id).Select(d => d.Bill.Id)], ct);
        var (reviews, reviewsTotal) = Wanted(CbomKind.Code) ? await ReviewsAsync(search, service, ct) : ([], 0);
        var (loaded, systems) = await SystemsAsync(map, deployed, chosen, w, rights, false, bills, reviews, ct);

        var systemOfBill = deployed.OrderBy(d => map.Services[d.Service].Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Service).ToLookup(d => d.Bill.Id, d => map.Services[d.Service]);
        var rows = bills.Select(b => Row(b, [.. loaded.Bills[b.Id].Select(p => p.Asset)], service ?? systemOfBill[b.Id].FirstOrDefault(), rights))
            .Concat(reviews.Select(r => Row(r, [.. loaded.Reviews[r.Id]], service ?? map.OfSystem(r.SystemId).FirstOrDefault(), rights)))
            .Concat(systems.Where(s => s.List.Assets.Count > 0).Select(s => s.List.Summary)).ToList();
        var total = billsTotal + reviewsTotal + rows.Count(r => r.Kind == CbomKind.System);
        return new([.. rows.OrderByDescending(r => r.AsOf).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id).Take(MaxRows)], total, total > MaxRows, rights.Kinds);
    }

    /// <summary>One list with its assets. Null when the site has none with this ID, or the caller may not read its kind.</summary>
    /// <param name="limit">With one, of the parts of bills only as many are read as can be among the first assets, in the order of the list. The summary counts all.</param>
    public async Task<CbomLoaded?> FindAsync(CbomRights rights, string kind, Guid id, QueryWindow w, CancellationToken ct, int? limit = null)
    {
        if (!rights.Kinds.Contains(kind)) return null;
        if (kind == CbomKind.Code)
        {
            if (await Reviews(db.CodeScans.AsNoTracking().Where(s => s.Id == id)).FirstOrDefaultAsync(ct) is not { } review) return null;
            var place = review.SystemId is { } tied ? (await PlacesAsync(db.Services.Where(s => s.SystemId == tied), null, ct)).FirstOrDefault() : null;
            var found = Cbom.Sorted((await InCodeAsync([id], true, ct))[id]);
            return new(Row(review, found, place, rights), found, []) { RuleSets = [review.RuleSet] };
        }
        if (kind == CbomKind.System)
        {
            var places = await PlacesAsync(db.Services, null, ct);
            if (places.Find(p => p.Id == id) is not { } service) return null;
            var map = await MapAsync(places, true, true, ct);
            var (loaded, systems) = await SystemsAsync(map, await DeployedAsync(map, null, ct), [service], w, rights, true, [], [], ct);
            var (list, sources) = systems[0];
            var declared = await PartsAsync([.. sources.Keys.SelectMany(b => loaded.Bills[b]).Where(p => p.Known)], w.AsOf, limit, ct);
            return list with { Assets = Cbom.Sorted([.. list.Assets.Where(a => a.Origin != CbomOrigin.Supplier), .. declared.Select(d => d.Asset with { Source = sources[d.Bill] })]) };
        }
        if (await Bills(db.BomDocuments.AsNoTracking().Where(d => d.Id == id)).FirstOrDefaultAsync(ct) is not { } bill) return null;
        var parts = (await CountedAsync([id], w.AsOf, true, ct))[id].ToList();
        var where = await MapAsync(await PlacesAsync(db.Services, null, ct), true, false, ct);
        var system = (await DeployedAsync(where, [id], ct)).Select(d => where.Services[d.Service]).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).FirstOrDefault();
        return new(Row(bill, [.. parts.Select(p => p.Asset)], system, rights), Cbom.Sorted((await PartsAsync(parts, null, limit, ct)).Select(p => p.Asset)), []);
    }

    public async Task<CbomDetailDto?> DetailAsync(CbomRights rights, string kind, Guid id, QueryWindow w, CancellationToken ct)
    {
        if (await FindAsync(rights, kind, id, w, ct, MaxAssets) is not { } found) return null;
        return new(found.Summary, [.. found.Assets.Take(MaxAssets)], found.Summary.Assets > MaxAssets, await VersionsAsync(kind, id, ct), found.LeftOut, found.Window);
    }

    /// <summary>What was seen in use or on offer for every system, without the parts of bills and code, which say nothing about use.</summary>
    public async Task<ILookup<Guid, CbomAsset>> InUseAsync(QueryWindow w, CancellationToken ct) =>
        await ObservedAsync(await MapAsync(await PlacesAsync(db.Services, null, ct), true, true, ct), null, w, ct);

    /// <summary>Which systems an address stands for, by its record and by its name and port. A name is in lower case.</summary>
    public async Task<(ILookup<Guid, Guid> ByEndpoint, ILookup<(string Host, int Port), Guid> ByAddress)> AddressesAsync(CancellationToken ct)
    {
        var map = await MapAsync(await PlacesAsync(db.Services, null, ct), true, true, ct);
        return (map.ByEndpoint, map.ByAddress);
    }

    public static CbomComparisonDto Compare(CbomLoaded left, CbomLoaded right)
    {
        var (added, gone, same) = Cbom.Compare(left.Assets, right.Assets);
        // Code on both sides, read with other rules: a rule that is new finds what was there all along.
        var readDifferently = left.RuleSets.Count > 0 && right.RuleSets.Count > 0 && !left.RuleSets.ToHashSet(StringComparer.Ordinal).SetEquals(right.RuleSets);
        return new(left.Summary, right.Summary, left.Window, right.Window, [.. added.Take(MaxAssets)], [.. gone.Take(MaxAssets)], same, added.Count > MaxAssets || gone.Count > MaxAssets, readDifferently);
    }

    private async Task<IReadOnlyList<CbomVersionDto>> VersionsAsync(string kind, Guid id, CancellationToken ct)
    {
        if (kind == CbomKind.Code)
            return await db.CodeScans.AsNoTracking().Where(s => s.Id != id && db.CodeScans.Any(o => o.Id == id && o.NameKey == s.NameKey)).OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(MaxVersions)
                .Select(s => new CbomVersionDto(CbomKind.Code, s.Id, s.RepositoryRef, s.UploadedAt)).ToListAsync(ct);
        if (kind == CbomKind.Supplier)
            return await WithCrypto(db.BomDocuments.AsNoTracking()).Where(d => d.Id != id && d.RootName != null && db.BomDocuments.Any(o => o.Id == id && o.RootName == d.RootName && o.SupplierName == d.SupplierName))
                .OrderByDescending(d => d.FirstKnownAt).ThenByDescending(d => d.Id).Take(MaxVersions).Select(d => new CbomVersionDto(CbomKind.Supplier, d.Id, d.RootVersion, d.FirstKnownAt)).ToListAsync(ct);
        return [];
    }

    private static CbomDto Row(string kind, Guid id, string name, string? version, string? supplier, Place? system, IReadOnlyCollection<CbomAsset> assets, DateTimeOffset asOf, bool complete, CbomRights rights, IReadOnlyList<string> origins)
    {
        var n = CbomCounts.Of(assets);
        return new(kind, id, name, version, supplier, system is null ? null : new(system.Id, system.Name), n.Assets, n.NotQuantumSafe, n.Weak, n.Keys, n.Unknown, n.QuantumSafe, asOf, complete, rights.Export, origins);
    }

    private static CbomDto Row(Bill b, IReadOnlyCollection<CbomAsset> assets, Place? system, CbomRights rights) =>
        Row(CbomKind.Supplier, b.Id, NameOf(b), b.Version, b.Supplier, system, assets, b.KnownAt, true, rights, [CbomOrigin.Supplier]);

    private static CbomDto Row(Review r, IReadOnlyCollection<CbomAsset> assets, Place? system, CbomRights rights) =>
        Row(CbomKind.Code, r.Id, r.Name, r.Ref, null, system, assets, r.At, r.Complete, rights, [CbomOrigin.Code]);

    private static string NameOf(Bill b) => b.Name ?? b.Serial ?? "Product without a name";

    // ---------- What there is ----------

    private sealed record Place(Guid Id, string Name, Guid? SystemId, DateTimeOffset KnownAt, bool Found);
    private sealed record Bill(Guid Id, string? Name, string? Version, string? Supplier, string? Serial, DateTimeOffset KnownAt);
    private sealed record Review(Guid Id, string Name, string? Ref, Guid? SystemId, string NameKey, DateTimeOffset At, string? CutReason, string RuleSet)
    {
        /// <summary>As in the history of a review: gaps in its libraries only leave no cryptography of the code out.</summary>
        public bool Complete => !CodeScanner.LeftUnread(CutReason);
    }

    /// <summary>Which services an address, an endpoint, a computer and a system stand for. Of a computer also since when COVE knows it.</summary>
    private sealed record Map(IReadOnlyDictionary<Guid, Place> Services, ILookup<Guid, Place> BySystem, ILookup<Guid, (Guid Service, DateTimeOffset KnownAt)> ByAsset, ILookup<Guid, Guid> ByEndpoint, ILookup<(string Host, int Port), Guid> ByAddress)
    {
        public IEnumerable<Place> OfSystem(Guid? systemId) => systemId is { } id ? BySystem[id] : [];
    }

    private static Task<List<Place>> PlacesAsync(IQueryable<BusinessService> services, string? search, CancellationToken ct) => services.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).ThenBy(s => s.Id)
        .Select(s => new Place(s.Id, s.Name, s.SystemId, s.FirstKnownAt, search == null || Search.Has(s.Name, search))).ToListAsync(ct);

    /// <param name="services">Every service of the site: an address belongs to those that use it before it belongs to others.</param>
    /// <param name="computers">Also read which computers belong to them.</param>
    /// <param name="addresses">Also read which addresses belong to them. Needs the computers.</param>
    private async Task<Map> MapAsync(List<Place> services, bool computers, bool addresses, CancellationToken ct)
    {
        var byId = services.ToDictionary(s => s.Id);
        var bySystem = services.Where(s => s.SystemId is not null).ToLookup(s => s.SystemId!.Value);
        var segments = !computers ? [] : (await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).Select(s => new { Service = s.ServiceId!.Value, s.TargetAssetId, s.InitiatorAssetId, s.TargetEndpointId, s.FirstKnownAt }).ToListAsync(ct))
            .Where(s => byId.ContainsKey(s.Service)).ToList();
        var assets = !computers ? [] : await db.Assets.AsNoTracking().Where(a => a.RetiredAt == null && a.SystemId != null).Select(a => new { a.Id, SystemId = a.SystemId!.Value, a.FirstKnownAt }).ToListAsync(ct);
        var endpoints = !addresses ? [] : await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null).Select(e => new { e.Id, e.AssetId, e.Hostname, e.Port }).ToListAsync(ct);

        // A computer belongs to the services that name it and to those of its own system. A client group names no computer: what is installed on
        // everybody's workstation is not part of each system those people use.
        var byAsset = segments.SelectMany(s => new[] { s.TargetAssetId, s.InitiatorAssetId }.OfType<Guid>().Select(a => (Asset: a, s.Service, s.FirstKnownAt)))
            .Concat(assets.SelectMany(a => bySystem[a.SystemId].Select(s => (Asset: a.Id, Service: s.Id, a.FirstKnownAt))))
            .GroupBy(x => (x.Asset, x.Service)).Select(g => (g.Key.Asset, g.Key.Service, KnownAt: Later(g.Min(x => x.FirstKnownAt), byId[g.Key.Service].KnownAt))).ToLookup(x => x.Asset, x => (x.Service, x.KnownAt));
        // An address belongs to the services that use it, or else to those of its computer's system.
        var targets = segments.Where(s => s.TargetEndpointId is not null).Select(s => (Endpoint: s.TargetEndpointId!.Value, s.Service)).Distinct().ToLookup(x => x.Endpoint, x => x.Service);
        var systemOf = assets.ToDictionary(a => a.Id, a => a.SystemId);
        var used = endpoints.SelectMany(e => (targets.Contains(e.Id) ? targets[e.Id] : systemOf.TryGetValue(e.AssetId, out var system) ? bySystem[system].Select(s => s.Id) : []).Select(s => (Endpoint: e, Service: s))).ToList();
        return new(byId, bySystem, byAsset, used.ToLookup(x => x.Endpoint.Id, x => x.Service),
            used.Where(x => x.Endpoint.Hostname is not null).Select(x => (Address: Address(x.Endpoint.Hostname!, x.Endpoint.Port), x.Service)).Distinct().ToLookup(x => x.Address, x => x.Service));
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static (string, int) Address(string host, int port) => (host.ToLowerInvariant(), port);

    private IQueryable<BomDocument> WithCrypto(IQueryable<BomDocument> q) => q.Where(d => d.RetiredAt == null && db.BomComponents.Any(c => c.DocumentId == d.Id && c.RetiredAt == null && c.CryptoAssetType != null));
    private IQueryable<Bill> Bills(IQueryable<BomDocument> q) => WithCrypto(q).Select(d => new Bill(d.Id, d.RootName, d.RootVersion, d.SupplierName, d.SerialNumber, d.FirstKnownAt));
    private static IQueryable<Review> Reviews(IQueryable<CodeScan> q) => q.Select(s => new Review(s.Id, s.Name, s.RepositoryRef, s.SystemId, s.NameKey, s.UploadedAt, s.CutReason, s.RuleSetVersion));

    /// <summary>
    /// The bills whose product is installed on a computer of a service. A bill names one installation; the same file on another computer has the
    /// same digest and counts there too. <c>KnownAt</c>: since when COVE knows the bill, the installation and whose computer it is.
    /// </summary>
    /// <param name="among">Only these bills. Null: all.</param>
    private async Task<List<(Bill Bill, Guid Service, DateTimeOffset KnownAt)>> DeployedAsync(Map map, List<Guid>? among, CancellationToken ct)
    {
        var rows = await (from d in WithCrypto(db.BomDocuments.AsNoTracking())
                          where (among == null || among.Contains(d.Id)) && (d.DeploymentId != null || d.ArtifactDigest != null)
                          from p in db.Deployments.Where(p => p.RetiredAt == null && p.AssetId != null && (p.Id == d.DeploymentId || (d.ArtifactDigest != null && p.ArtifactDigest == d.ArtifactDigest)))
                          select new { Bill = new Bill(d.Id, d.RootName, d.RootVersion, d.SupplierName, d.SerialNumber, d.FirstKnownAt), Asset = p.AssetId!.Value, p.FirstKnownAt }).ToListAsync(ct);
        return [.. rows.SelectMany(r => map.ByAsset[r.Asset].Select(s => (r.Bill, s.Service, KnownAt: Later(r.Bill.KnownAt, Later(r.FirstKnownAt, s.KnownAt)))))
            .GroupBy(x => (x.Bill.Id, x.Service)).Select(g => g.MinBy(x => x.KnownAt))];
    }

    private async Task<(List<Bill> Rows, int Total)> BillsAsync(string? search, List<Guid>? among, CancellationToken ct)
    {
        var q = db.BomDocuments.AsNoTracking().Where(d => search == null || (d.RootName != null && Search.Has(d.RootName, search)));
        if (among is not null) q = q.Where(d => among.Contains(d.Id));
        var rows = await Bills(q.OrderByDescending(d => d.FirstKnownAt).ThenBy(d => d.Id)).Take(MaxRows).ToListAsync(ct);
        return (rows, rows.Count < MaxRows ? rows.Count : await WithCrypto(q).CountAsync(ct));
    }

    /// <summary>The newest review of each project, as the Code page lists them.</summary>
    private async Task<(List<Review> Rows, int Total)> ReviewsAsync(string? search, Place? service, CancellationToken ct)
    {
        var all = db.CodeScans.AsNoTracking();
        if (service is not null) all = all.Where(s => s.SystemId != null && s.SystemId == service.SystemId);
        var q = all.Where(s => !all.Any(o => o.NameKey == s.NameKey && (o.UploadedAt > s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) > 0))));
        if (search is not null) q = q.Where(s => Search.Has(s.Name, search));
        var rows = await Reviews(q.OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(MaxRows)).ToListAsync(ct);
        return (rows, rows.Count < MaxRows ? rows.Count : await q.CountAsync(ct));
    }

    // ---------- Assets ----------

    /// <summary>One part of a bill, or as many as its <see cref="CbomAsset.Count"/> says.</summary>
    /// <param name="Known">COVE knew it at the date asked for.</param>
    /// <param name="Group">What the counted parts have in common, as <see cref="PartsAsync"/> finds them again. Null for a single one that is read in full.</param>
    private sealed record Part(Guid Bill, CbomAsset Asset, bool Known, string? Group);
    /// <summary>The parts of bills, counted, and the assets of reviews.</summary>
    private sealed record Loaded(ILookup<Guid, Part> Bills, ILookup<Guid, CbomAsset> Reviews);
    /// <summary>The list of a system. The parts of its bills are only counted in it: <paramref name="Bills"/> says which bills they are.</summary>
    private sealed record SystemList(CbomLoaded List, IReadOnlyDictionary<Guid, CbomSource> Bills);

    /// <summary>The lists of <paramref name="chosen"/>. <paramref name="bills"/> and <paramref name="reviews"/> are read along, so that nothing is asked twice.</summary>
    /// <param name="one">For the page of one system: also look up the first line of each use in code, and count the parts of bills by their names.</param>
    private async Task<(Loaded Loaded, List<SystemList> Systems)> SystemsAsync(Map map, List<(Bill Bill, Guid Service, DateTimeOffset KnownAt)> deployed, List<Place> chosen, QueryWindow w, CbomRights rights, bool one, IReadOnlyList<Bill> bills, IReadOnlyList<Review> reviews, CancellationToken ct)
    {
        var services = chosen.Select(s => s.Id).ToHashSet();
        var billsOf = deployed.Where(d => services.Contains(d.Service) && d.KnownAt <= w.AsOf).ToLookup(d => d.Service, d => d.Bill);
        // The newest review of each project among those tied to one system, as it was known then.
        var systemIds = chosen.Select(s => s.SystemId).OfType<Guid>().Distinct().ToList();
        var known = db.CodeScans.AsNoTracking().Where(s => s.SystemId != null && systemIds.Contains(s.SystemId.Value) && s.UploadedAt <= w.AsOf);
        var tied = (systemIds.Count == 0 ? [] : await Reviews(known.Where(s => !known.Any(o => o.SystemId == s.SystemId && o.NameKey == s.NameKey && (o.UploadedAt > s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) > 0))))).ToListAsync(ct))
            .OrderBy(r => r.NameKey, StringComparer.Ordinal).ToLookup(r => r.SystemId!.Value);

        var loaded = new Loaded(await CountedAsync([.. bills.Concat(billsOf.SelectMany(b => b)).Select(b => b.Id).Distinct()], w.AsOf, one, ct),
            rights.Code ? await InCodeAsync([.. reviews.Concat(tied.SelectMany(r => r)).Select(r => r.Id).Distinct()], one, ct) : Array.Empty<CbomAsset>().ToLookup(_ => Guid.Empty));
        if (chosen.Count == 0) return (loaded, []);
        var observed = await ObservedAsync(map, chosen.Count == map.Services.Count ? null : [.. services], w, ct);
        // What sign-in and domain files state about these systems.
        var files = (await IdentityQueries.ReadAsync(db, w.AsOf, null, ct, tied: true)).Where(f => f.Row.ServiceId is { } s && services.Contains(s)).ToLookup(f => f.Row.ServiceId!.Value);
        var stated = (await StoredProtectionQueries.ItemsAsync(db, w.AsOf, null, ct)).SelectMany(i => i.Places
                .SelectMany(p => p.ServiceId is { } v ? [v] : p.SystemId is not null ? map.OfSystem(p.SystemId).Select(o => o.Id) : p.AssetId is { } a ? map.ByAsset[a].Where(o => o.KnownAt <= w.AsOf).Select(o => o.Service) : []).Distinct()
                .SelectMany(v => StoredProtectionQueries.Assets(i).Select(a => (Service: v, Asset: a))))
            .Where(x => services.Contains(x.Service)).GroupBy(x => (x.Service, x.Asset.Key, x.Asset.EvidenceState))
            .Select(g => (g.Key.Service, Asset: g.First().Asset with { Places = g.Count() })).ToLookup(x => x.Service, x => x.Asset);
        var systems = chosen.Select(s =>
        {
            var seen = s.KnownAt <= w.AsOf ? observed[s.Id].ToList() : [];
            var code = s.SystemId is { } y ? tied[y].Select(r => (Review: r, Assets: loaded.Reviews[r.Id].Select(a => a with { Source = new(CbomKind.Code, r.Id, r.Name) }).ToList())).ToList() : [];
            var declared = billsOf[s.Id].Select(b => (Bill: b, Assets: loaded.Bills[b.Id].Where(p => p.Known).Select(p => p.Asset).ToList())).ToList();
            var signed = files[s.Id].SelectMany(IdentityQueries.Assets).GroupBy(a => a.Key).Select(g => g.First() with { Places = g.Select(a => a.Where).Distinct().Count() }).ToList();
            List<CbomAsset> assets = [.. seen, .. code.SelectMany(c => c.Assets), .. declared.SelectMany(d => d.Assets), .. signed, .. s.KnownAt <= w.AsOf ? stated[s.Id] : []];
            // The newest evidence that is in the list. With none, all there is to say is when COVE looked.
            DateTimeOffset[] times = [.. seen.Select(a => a.LastSeen).OfType<DateTimeOffset>(), .. code.Where(c => c.Assets.Count > 0).Select(c => c.Review.At), .. declared.Where(d => d.Assets.Count > 0).Select(d => d.Bill.KnownAt), .. files[s.Id].Select(f => f.Row.FirstKnownAt)];
            string[] origins = [.. new[] { CbomOrigin.Observed, CbomOrigin.Code, CbomOrigin.Supplier, CbomOrigin.Identity, CbomOrigin.Stated }.Where(o => assets.Exists(a => a.Origin == o))];
            var list = new CbomLoaded(Row(CbomKind.System, s.Id, s.Name, null, null, s, assets, times.Length > 0 ? times.Max() : w.AsOf, !rights.Code || code.All(c => c.Review.Complete), rights, origins), assets,
                !rights.Code && code.Count > 0 ? [CbomOrigin.Code] : [])
            {
                Window = w.From is { } from ? new(from, w.To ?? w.AsOf) : null,
                RuleSets = rights.Code ? [.. code.Where(c => c.Assets.Count > 0).Select(c => c.Review.RuleSet).Distinct(StringComparer.Ordinal)] : [],
            };
            return new SystemList(list, billsOf[s.Id].ToDictionary(b => b.Id, b => new CbomSource(CbomKind.Supplier, b.Id, b.Version is null ? NameOf(b) : $"{NameOf(b)} {b.Version}")));
        }).ToList();
        return (loaded, systems);
    }

    /// <summary>
    /// The cryptographic parts of bills, counted in the database. The verdict of an algorithm comes from its name, its primitive and its
    /// parameter set, so parts with the same three are one row. Only a certificate is read in full: its verdict is that of the algorithms it names.
    /// </summary>
    /// <param name="names">Also keep the names of what always has the same verdict, for <see cref="PartsAsync"/> to choose the first ones by.</param>
    private async Task<ILookup<Guid, Part>> CountedAsync(List<Guid> bills, DateTimeOffset asOf, bool names, CancellationToken ct)
    {
        if (bills.Count == 0) return Array.Empty<Part>().ToLookup(p => p.Bill);
        var all = Parts(bills);
        var counted = await all.Where(c => c.CryptoAssetType != CbomAssetType.Certificate)
            .Select(c => new { c.DocumentId, Type = c.CryptoAssetType!, Name = names || c.CryptoAssetType == CbomAssetType.Algorithm ? c.Name : "", c.Primitive, Set = c.ParameterSetIdentifier, Known = c.FirstKnownAt <= asOf })
            .GroupBy(c => c).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var certificates = (await all.Where(c => c.CryptoAssetType == CbomAssetType.Certificate).Select(c => new { c.DocumentId, c.BomRef, c.Name, Known = c.FirstKnownAt <= asOf, c.DetailJson }).ToListAsync(ct))
            .Select(c => (Row: c, Record: Canonical.Deserialize(c.DetailJson) as BomComponentRecord)).ToList();
        // A certificate names its key, and the key names its algorithm.
        var keyRefs = certificates.Select(c => c.Record?.SubjectPublicKeyRef).OfType<string>().Distinct().ToList();
        var algorithmOf = (keyRefs.Count == 0 ? [] : await all.Where(c => c.CryptoAssetType == RelatedMaterial && keyRefs.Contains(c.BomRef)).Select(c => new { c.DocumentId, c.BomRef, c.DetailJson }).ToListAsync(ct))
            .ToDictionary(k => (k.DocumentId, k.BomRef), k => (Canonical.Deserialize(k.DetailJson) as BomComponentRecord)?.RelatedMaterialAlgorithmRef);
        string? KeyRef(Guid bill, string? key) => key is null ? null : algorithmOf.GetValueOrDefault((bill, key)) ?? key;
        var refs = certificates.SelectMany(c => new[] { KeyRef(c.Row.DocumentId, c.Record?.SubjectPublicKeyRef), c.Record?.SignatureAlgorithmRef }).OfType<string>().Distinct().ToList();
        var algorithms = (refs.Count == 0 ? [] : await all.Where(c => c.CryptoAssetType == CbomAssetType.Algorithm && refs.Contains(c.BomRef)).Select(c => new { c.DocumentId, c.BomRef, c.Name, c.Primitive, Set = c.ParameterSetIdentifier }).ToListAsync(ct))
            .ToLookup(a => (a.DocumentId, a.BomRef), a => InventoryQueries.Declared(a.Name, a.Primitive, a.Set).Algorithm);
        return counted.Select(c => new Part(c.Key.DocumentId, Declared(c.Key.Type, c.Key.Name, c.Key.Primitive, c.Key.Set, null, "") with { Count = c.Count }, c.Key.Known, $"{c.Key.Type}\n{c.Key.Name}\n{c.Key.Primitive}\n{c.Key.Set}"))
            .Concat(certificates.Select(c =>
            {
                AlgorithmClass? Of(string? bomRef) => bomRef is null ? null : algorithms[(c.Row.DocumentId, bomRef)].FirstOrDefault();
                var (key, signature) = (Of(KeyRef(c.Row.DocumentId, c.Record?.SubjectPublicKeyRef)), Of(c.Record?.SignatureAlgorithmRef));
                var verdict = Cbom.OfCertificate(key, signature);
                return new Part(c.Row.DocumentId, Declared(CbomAssetType.Certificate,
                    Cbom.CanonicalCertificate(c.Record?.CertificateSubject ?? c.Row.Name, c.Record?.CertificateIssuer, c.Record?.CertificateNotAfter),
                    c.Row.Name, null, verdict, key?.Weakness is not null || signature?.Weakness is not null, verdict == CryptoClass.Unknown ? "The bill does not say which algorithms this certificate uses." : null, c.Row.BomRef) with
                { Stated = StatedIn(c.Record) }, c.Row.Known, null);
            })).ToLookup(p => p.Bill);
    }

    private const string RelatedMaterial = "related-crypto-material";
    private static (string, int)? StatedIn(BomComponentRecord? record) => record?.FirstPlace is { } first ? (first, record.Places) : null;

    private IQueryable<BomComponent> Parts(List<Guid> bills) => db.BomComponents.AsNoTracking().Where(c => bills.Contains(c.DocumentId) && c.RetiredAt == null && c.CryptoAssetType != null);

    /// <summary>
    /// The single parts behind what was counted: each cryptographic component of a bill is one asset. With a <paramref name="limit"/>, the
    /// database gives only that many, taken in the order of the list, beside the certificates, which are here already.
    /// </summary>
    private async Task<List<(Guid Bill, CbomAsset Asset)>> PartsAsync(List<Part> counted, DateTimeOffset? asOf, int? limit, CancellationToken ct)
    {
        var found = counted.Where(p => p.Group is null).Select(p => (p.Bill, p.Asset)).ToList();
        var groups = counted.Where(p => p.Group is not null).ToLookup(p => p.Group!);
        if (groups.Count == 0) return await PlacedAsync(found, ct);
        var rows = Parts([.. counted.Select(p => p.Bill).Distinct()]).Where(c => c.CryptoAssetType != CbomAssetType.Certificate && (asOf == null || c.FirstKnownAt <= asOf));
        if (limit is { } most)
        {
            var (wanted, last, room) = (new List<string>(), "", most);
            foreach (var g in groups.OrderBy(g => Cbom.Rank(g.First().Asset)).ThenBy(g => g.First().Asset.Name, StringComparer.OrdinalIgnoreCase).TakeWhile(_ => room > 0))
            {
                wanted.Add(last = g.Key);
                room -= g.Sum(p => p.Asset.Count);
            }
            // Of the last group there may be more than there is room for, so it stands at the end.
            rows = rows.Select(c => new { Row = c, Group = c.CryptoAssetType + "\n" + c.Name + "\n" + (c.Primitive ?? "") + "\n" + (c.ParameterSetIdentifier ?? "") }).Where(c => wanted.Contains(c.Group))
                .OrderBy(c => c.Group == last).ThenBy(c => c.Row.BomRef).ThenBy(c => c.Row.Id).Take(most).Select(c => c.Row);
        }
        found.AddRange((await rows.Select(c => new { c.DocumentId, c.BomRef, Type = c.CryptoAssetType!, c.Name, c.Primitive, Set = c.ParameterSetIdentifier, c.DetailJson }).ToListAsync(ct))
            .Select(c => (c.DocumentId, c, Record: Canonical.Deserialize(c.DetailJson) as BomComponentRecord))
            .Select(x => (x.DocumentId, Declared(x.c.Type, x.c.Name, x.c.Primitive, x.c.Set, x.Record, x.c.BomRef) with { Stated = StatedIn(x.Record) })));
        return await PlacedAsync(found, ct);
    }

    /// <summary>
    /// Says where each part is: the component of the bill that holds it, or that the bill says provides it, by name. The bill's own reference,
    /// which stands there before, tells a reader nothing, so without such a component it is the first place in the files
    /// that the bill states, or empty.
    /// </summary>
    private async Task<List<(Guid Bill, CbomAsset Asset)>> PlacedAsync(List<(Guid Bill, CbomAsset Asset)> found, CancellationToken ct)
    {
        if (found.Count == 0) return found;
        var bills = found.Select(f => f.Bill).Distinct().ToList();
        var named = db.BomComponents.AsNoTracking().Where(c => bills.Contains(c.DocumentId) && c.RetiredAt == null && c.CryptoAssetType == null);
        var holders = await (from c in Parts(bills).Where(c => c.ParentBomRef != null)
                             join p in named on new { c.DocumentId, Ref = c.ParentBomRef! } equals new { p.DocumentId, Ref = p.BomRef }
                             select new { c.DocumentId, c.BomRef, p.Name, p.Version }).ToListAsync(ct);
        var providers = await (from d in db.BomDependencies.AsNoTracking().Where(d => bills.Contains(d.DocumentId) && d.RetiredAt == null && d.ProvidesJson != null)
                               join p in named on new { d.DocumentId, d.Ref } equals new { p.DocumentId, Ref = p.BomRef }
                               select new { d.DocumentId, Provides = d.ProvidesJson!, p.Name, p.Version }).ToListAsync(ct);
        var places = holders.Select(h => (h.DocumentId, h.BomRef, Place: Named(h.Name, h.Version)))
            .Concat(providers.SelectMany(p => JsonSerializer.Deserialize<List<string>>(p.Provides, Canonical.Json)!.Select(r => (p.DocumentId, BomRef: r, Place: Named(p.Name, p.Version)))))
            .Distinct().OrderBy(p => p.Place, StringComparer.Ordinal).ToLookup(p => (p.DocumentId, p.BomRef), p => p.Place);
        return [.. found.Select(f => (f.Bill, places[(f.Bill, f.Asset.Where)].ToList() is { Count: > 0 } held ? f.Asset with { Where = held[0], Places = held.Count }
            : f.Asset with { Where = f.Asset.Stated?.First ?? "", Places = f.Asset.Stated?.Count ?? 1 }))];

        static string Named(string name, string? version) => version is null ? name : $"{name} {version}";
    }

    /// <summary>The names of the algorithms in each bill that are not quantum-safe, judged as in its cryptography list. A bill without cryptography is left out: it says nothing.</summary>
    public async Task<Dictionary<Guid, IReadOnlyList<string>>> NotQuantumSafeAsync(List<Guid> bills, CancellationToken ct)
    {
        if (bills.Count == 0) return [];
        var rows = await Parts(bills).Select(c => new { c.DocumentId, Type = c.CryptoAssetType!, c.Name, c.Primitive, Set = c.ParameterSetIdentifier, Detail = c.CryptoAssetType == CbomAssetType.Algorithm ? c.DetailJson : null }).ToListAsync(ct);
        return rows.GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, IReadOnlyList<string> (g) => [.. g.Where(r => r.Detail is not null)
            .Select(r => Declared(r.Type, r.Name, r.Primitive, r.Set, Canonical.Deserialize(r.Detail!) as BomComponentRecord, "")).Where(a => Cbom.Rank(a) == 0).DistinctBy(a => a.Key).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>The one rule for what a part of a bill is and how it is judged, for a single part and for as many as have these fields in common.</summary>
    /// <param name="record">What the bill says beyond these fields. It can change the name and the key, never the verdict.</param>
    private static CbomAsset Declared(string type, string name, string? primitive, string? set, BomComponentRecord? record, string where)
    {
        if (type == CbomAssetType.Algorithm)
        {
            var use = InventoryQueries.Declared(name, primitive, set);
            var (shown, canonical) = Cbom.Declared(use.Algorithm, InventoryQueries.DeclaredName(name, set), record?.Curve, record?.Mode, record?.Padding);
            return Declared(type, canonical, shown, use.Function, use.Algorithm.Classification, use.Algorithm.Weakness is not null, use.Algorithm.UnknownReason, where);
        }
        if (type == CbomAssetType.Protocol)
            return Protocol(CbomOrigin.Supplier, EvidenceState.Declared, record?.ProtocolVersion is { Length: > 0 } version && !name.Contains(version, StringComparison.Ordinal) ? $"{name} {version}" : name, where);
        return Declared(CbomAssetType.Key, string.Join('|', record?.RelatedMaterialType, Cbom.Bare(record?.RelatedMaterialId ?? name), record?.RelatedMaterialSize), name, null, CryptoClass.Unknown, false, "No algorithm for this was read from the bill.", where);
    }

    private static CbomAsset Declared(string type, string canonical, string name, string? function, string? classification, bool weak, string? reason, string where) =>
        new(Cbom.KeyOf(type, canonical, function), type, name, function, classification, weak, EvidenceState.Declared, CbomOrigin.Supplier, where, 1, null, null, reason, null);

    /// <summary>A protocol version is no algorithm, so whether it is quantum-safe is not known from its name. An old one is known: it is weak today and cannot be.</summary>
    private static CbomAsset Protocol(string origin, string state, string name, string where)
    {
        var read = AlgorithmRegistry.ClassifyProtocol(name);
        return new(Cbom.KeyOf(CbomAssetType.Protocol, Cbom.BareProtocol(name), null), CbomAssetType.Protocol, name, null, read.Classification, read.Weakness is not null, state, origin, where, 1, null, null,
            read.Classification == CryptoClass.Unknown ? "This names a protocol version. It does not say which algorithms are used." : null, null);
    }

    private sealed record CodeRow(Guid Scan, string RuleId, string Function, string? Algorithm, int? KeyBits, string? Classification, string? Weakness, string? UnknownReason, string? Path, int Count, int First);

    /// <summary>What code reviews found: declared, as in the download of a review. Code shows what a program names, not what it runs.</summary>
    private async Task<ILookup<Guid, CbomAsset>> InCodeAsync(List<Guid> reviews, bool places, CancellationToken ct)
    {
        // Grouped in the database: a review holds up to thousands of findings and few algorithms.
        var rows = reviews.Count == 0 ? [] : await db.CodeScanFindings.AsNoTracking().Where(f => reviews.Contains(f.CodeScanId))
            .GroupBy(f => new { f.CodeScanId, f.RuleId, f.Function, f.Algorithm, f.KeyBits, f.Classification, f.Weakness, f.UnknownReason, Path = f.Function == CodeFunction.HardCodedKey ? f.Path : null })
            .Select(g => new CodeRow(g.Key.CodeScanId, g.Key.RuleId, g.Key.Function, g.Key.Algorithm, g.Key.KeyBits, g.Key.Classification, g.Key.Weakness, g.Key.UnknownReason, g.Key.Path, g.Count(), g.Min(f => f.Number))).ToListAsync(ct);
        var found = rows.GroupBy(r => r.Scan).SelectMany(scan => CodeBom.AssetsOf(scan.OrderBy(r => r.First), r => new CodeFinding(r.Path ?? "", 0, r.RuleId, r.Function, r.Algorithm, r.KeyBits, r.Classification, r.Weakness, null, r.UnknownReason, null))
            .Select(a => (Scan: scan.Key, Asset: a, First: a.Rows.Min(r => r.First)))).ToList();
        var lines = new Dictionary<(Guid, int), string>();
        if (places && found.Count > 0)
        {
            var numbers = found.Select(f => f.First).Distinct().ToList();
            foreach (var f in await db.CodeScanFindings.AsNoTracking().Where(f => reviews.Contains(f.CodeScanId) && numbers.Contains(f.Number)).Select(f => new { f.CodeScanId, f.Number, f.Path, f.Line }).ToListAsync(ct))
                lines[(f.CodeScanId, f.Number)] = $"{f.Path}:{f.Line}";
        }
        return found.ToLookup(f => f.Scan, f => new CbomAsset(f.Asset.Key, f.Asset.AssetType, f.Asset.Name, f.Asset.Function, f.Asset.Classification, f.Asset.Weak, EvidenceState.Declared, CbomOrigin.Code,
            lines.GetValueOrDefault((f.Scan, f.First), ""), f.Asset.Rows.Sum(r => r.Count), null, null, f.Asset.UnknownReason, null));
    }

    private sealed record Seen(Guid Service, string Key, string Type, string Name, string? Function, string Classification, bool Weak, string? Reason, string State, string Where, DateTimeOffset? First, DateTimeOffset? Last, CbomCertificate? Certificate);

    /// <summary>What was seen on the servers of a service in the window, as far as COVE knew it then: the algorithms of its connections, its certificates, and what scans found on offer.</summary>
    /// <param name="only">These services. Null: all.</param>
    private async Task<ILookup<Guid, CbomAsset>> ObservedAsync(Map map, List<Guid>? only, QueryWindow w, CancellationToken ct)
    {
        var seen = new List<Seen>();
        void Add(Guid service, string function, AlgorithmClass algorithm, string name, string state, string where, DateTimeOffset? first, DateTimeOffset? last) =>
            seen.Add(new(service, Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Canonical(algorithm, name), function), CbomAssetType.Algorithm, name, function, algorithm.Classification, algorithm.Weakness is not null, algorithm.UnknownReason, state, where, first, last, null));

        // Connections: each counts by its newest revision known then, as on every other page. One row for each kind of connection to one place.
        var q = from f in db.Flows.AsNoTracking()
                where f.ServiceId != null && f.FirstIngestedAt <= w.AsOf && (only == null || only.Contains(f.ServiceId.Value))
                from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                where (w.From == null || r.ObservedAt >= w.From) && (w.To == null || r.ObservedAt < w.To)
                select new { Service = f.ServiceId!.Value, r.SelectedGroup, r.SelectedGroupId, r.CipherSuiteName, r.HandshakeSignature, r.CertificateSha256, Host = r.Sni ?? r.DestinationAddress, r.DestinationPort, r.EvidenceState, r.ObservedAt };
        var flows = await q.GroupBy(x => new { x.Service, x.SelectedGroup, x.SelectedGroupId, x.CipherSuiteName, x.HandshakeSignature, x.CertificateSha256, x.Host, x.DestinationPort, x.EvidenceState })
            .Select(g => new { g.Key, First = g.Min(x => x.ObservedAt), Last = g.Max(x => x.ObservedAt) }).ToListAsync(ct);
        foreach (var x in flows)
        {
            void Used(string function, AlgorithmClass algorithm, string name) => Add(x.Key.Service, function, algorithm, name, x.Key.EvidenceState, At(x.Key.Host, x.Key.DestinationPort), x.First, x.Last);
            var uses = InventoryQueries.UsesOf(x.Key.SelectedGroup, x.Key.SelectedGroupId, x.Key.CipherSuiteName, x.Key.HandshakeSignature).ToList();
            foreach (var use in uses) Used(use.Function, use.Algorithm, NameOf(use.Algorithm, x.Key.CipherSuiteName));
            // A TLS 1.3 suite does not name the key exchange. There was one all the same, and leaving it out would read as "nothing to do".
            if (x.Key.CipherSuiteName is not null && !uses.Exists(u => u.Function == CryptoFunction.KeyEstablishment)) Used(CryptoFunction.KeyEstablishment, AlgorithmRegistry.ClassifyGroup(null), NotReported);
        }

        // Certificates presented at an address of the service, and those its connections reported.
        var hosts = only is not null ? map.ByAddress.Where(a => a.Any(only.Contains)).Select(a => a.Key.Host).Distinct().ToList() : null;
        var atPlaces = db.CertificateUses.AsNoTracking().Where(u => u.Hostname != null && u.Port != null && (hosts == null || hosts.Contains(u.Hostname)));
        var inWindow = atPlaces.Where(u => (w.From == null || u.ObservedAt >= w.From) && (w.To == null || u.ObservedAt < w.To) && db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt <= w.AsOf));
        var presented = await inWindow.Select(u => new { Host = u.Hostname!, Port = u.Port!.Value, u.Sha256, u.EvidenceState, First = u.ObservedAt, Last = u.ObservedAt })
            .Concat(CertificateSightings.Between(db, atPlaces.Where(u => !inWindow.Any(i => i.Id == u.Id)), w.From, w.To, w.AsOf).Select(s => new { Host = s.Use.Hostname!, Port = s.Use.Port!.Value, s.Use.Sha256, s.Use.EvidenceState, s.First, s.Last }))
            .GroupBy(u => new { u.Host, u.Port, u.Sha256, u.EvidenceState }).Select(g => new { g.Key, First = g.Min(u => u.First), Last = g.Max(u => u.Last) }).ToListAsync(ct);
        var certificateUses = presented.SelectMany(p => map.ByAddress[Address(p.Key.Host, p.Key.Port)].Where(s => only is null || only.Contains(s)).Select(s => (Service: s, p.Key.Sha256, State: p.Key.EvidenceState, Where: At(p.Key.Host, p.Key.Port), p.First, p.Last)))
            .Concat(flows.Where(x => x.Key.CertificateSha256 is not null).Select(x => (x.Key.Service, Sha256: x.Key.CertificateSha256!, State: x.Key.EvidenceState, Where: At(x.Key.Host, x.Key.DestinationPort), x.First, x.Last))).ToList();
        var shas = certificateUses.Select(u => u.Sha256.ToLowerInvariant()).Distinct().ToList();
        var certificates = shas.Count == 0 ? [] : await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256) && c.FirstKnownAt <= w.AsOf)
            .Select(c => new { c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.NotBefore, c.NotAfter, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm }).ToDictionaryAsync(c => c.Sha256, StringComparer.OrdinalIgnoreCase, ct);
        foreach (var u in certificateUses)
        {
            var sha = u.Sha256.ToLowerInvariant();
            var c = certificates.GetValueOrDefault(sha);
            var (key, signature) = (AlgorithmRegistry.ClassifySignature(c?.SubjectKeyAlgorithm, c?.SubjectKeyBits), AlgorithmRegistry.ClassifySignature(c?.SignatureAlgorithm));
            var verdict = Cbom.OfCertificate(key, signature);
            seen.Add(new(u.Service, Cbom.KeyOf(CbomAssetType.Certificate, sha, null), CbomAssetType.Certificate, c?.SubjectCommonName ?? "Certificate " + sha[..Math.Min(12, sha.Length)], null, verdict, key.Weakness is not null || signature.Weakness is not null,
                verdict != CryptoClass.Unknown ? null : c is null ? "Only the fingerprint of this certificate was seen, so its algorithms are not known." : key.UnknownReason ?? signature.UnknownReason,
                u.State, u.Where, u.First, u.Last, new(sha, c?.SubjectCommonName, c?.IssuerCommonName, c?.NotBefore, c?.NotAfter)));
        }

        // Scans: what an address offered when it was tested. A finding the scanner calls fixed is not on offer any more.
        void Scanned(Guid endpoint, IEnumerable<InventoryItem>? items, IEnumerable<string>? groups, string state, string where, DateTimeOffset? first, DateTimeOffset? last)
        {
            var all = (items ?? []).Concat((groups ?? []).Select(g => new InventoryItem(CryptoFunction.KeyEstablishment, g, null, null))).ToList();
            foreach (var s in map.ByEndpoint[endpoint].Where(s => only is null || only.Contains(s)))
                foreach (var item in all)
                    if (item.Function == CryptoFunction.ProtocolVersion)
                    {
                        var p = Protocol(CbomOrigin.Observed, state, item.Name, where);
                        seen.Add(new(s, p.Key, p.AssetType, p.Name, null, p.Classification!, p.Weak, p.UnknownReason, state, where, first, last, null));
                    }
                    else
                    {
                        var listed = InventoryQueries.Listed(item);
                        // A cipher named by its whole suite is one asset with the same cipher seen in traffic, and has its name.
                        Add(s, item.Function, listed, item.Function == CryptoFunction.DataProtection ? NameOf(listed, item.Name) : item.Name, state, where, first, last);
                    }
        }
        var endpoints = only is not null ? map.ByEndpoint.Where(e => e.Any(only.Contains)).Select(e => e.Key).ToList() : null;
        var tested = db.ScanResults.AsNoTracking().Where(s => s.EndpointId != null && (endpoints == null || endpoints.Contains(s.EndpointId.Value)) && s.RetiredAt == null && s.FirstKnownAt <= w.AsOf);
        // The row of an address holds its newest test. When that one is outside the window or was not known yet, the newest one that fits is in the history.
        var fits = tested.Where(s => (w.From == null || s.ObservedAt >= w.From) && (w.To == null || s.ObservedAt < w.To) && db.SourceRecordRevisions.Any(r => r.Id == s.CurrentRevisionId && r.IngestedAt <= w.AsOf));
        foreach (var scan in await fits.Where(s => (s.State == null || s.State != Mitigated) && (s.ItemsJson != null || s.OfferedGroupsJson != null))
            .GroupBy(s => new { Endpoint = s.EndpointId!.Value, s.ItemsJson, s.OfferedGroupsJson, s.EvidenceState, Host = s.TargetHostname ?? s.TargetAddress, s.Port })
            .Select(g => new { g.Key, First = g.Min(s => s.ObservedAt), Last = g.Max(s => s.ObservedAt) }).ToListAsync(ct))
            Scanned(scan.Key.Endpoint, scan.Key.ItemsJson is null ? null : JsonSerializer.Deserialize<List<InventoryItem>>(scan.Key.ItemsJson, Canonical.Json),
                scan.Key.OfferedGroupsJson is null ? null : JsonSerializer.Deserialize<List<string>>(scan.Key.OfferedGroupsJson, Canonical.Json), scan.Key.EvidenceState, At(scan.Key.Host, scan.Key.Port), scan.First, scan.Last);
        var earlier = from s in tested
                      where !fits.Any(f => f.Id == s.Id)
                      from r in db.SourceRecordRevisions.Where(r => r.SourceInstanceId == s.SourceInstanceId && r.RecordKind == s.RecordKind && r.NativeKey == (s.RecordKind == RecordKinds.CipherInventory ? s.NativeKey.Substring(ScopeQueries.InventoryKey.Length) : s.NativeKey) && !r.AmbiguousContent && r.IngestedAt <= w.AsOf
                          && (w.From == null || r.ObservedAt >= w.From) && (w.To == null || r.ObservedAt < w.To)).OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.IngestedAt).Take(1)
                      select new { Endpoint = s.EndpointId!.Value, r.ExtractJson, r.ObservedAt };
        foreach (var scan in await earlier.ToListAsync(ct))
            switch (Canonical.Deserialize(scan.ExtractJson))
            {
                case ScanResultRecord r when r.State != Mitigated:
                    Scanned(scan.Endpoint, r.Items, r.OfferedGroups, r.EvidenceState, At(r.TargetHostname ?? r.TargetAddress, r.Port), scan.ObservedAt, scan.ObservedAt);
                    break;
                case CipherInventoryRecord r:
                    Scanned(scan.Endpoint, r.Items, null, r.EvidenceState, At(r.TargetHostname ?? r.TargetAddress, r.Port), scan.ObservedAt, scan.ObservedAt);
                    break;
            }

        return seen.GroupBy(s => (s.Service, s.Key, s.State)).Select(g =>
        {
            var one = g.OrderBy(s => s.Name, StringComparer.Ordinal).First();
            var places = g.Select(s => s.Where).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return (one.Service, Asset: new CbomAsset(one.Key, one.Type, one.Name, one.Function, one.Classification, one.Weak, one.State, CbomOrigin.Observed, places[0], places.Count, g.Min(s => s.First), g.Max(s => s.Last), one.Reason, null) { Certificate = one.Certificate });
        }).ToLookup(x => x.Service, x => x.Asset);
    }

    /// <summary>A part of a cipher suite carries the name of the whole suite. Here it is named for what it is.</summary>
    private static string NameOf(AlgorithmClass algorithm, string? suite) =>
        algorithm.RawName.Length > 0 && algorithm.RawName != suite?.Trim() ? algorithm.RawName : algorithm.Identity ?? algorithm.ParameterSet ?? algorithm.Components.FirstOrDefault() ?? algorithm.NumericId ?? algorithm.RawName;

    private static string At(string? host, int? port) => (host ?? "address not reported") + (port is null ? "" : ":" + port);
}
