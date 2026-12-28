using System.Text.Json;
using Cove.Connectors.CycloneDx;
using Cove.Data.Planning;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record StoredPartDto(string Part, string? Stated, string? Algorithm, string Classification, string Result, string Reason);
/// <summary>What a statement or a key belongs to. All IDs null: the name is in the source and not in the inventory, or needs no tie, like a product.</summary>
public sealed record StoredPlaceDto(string SubjectType, string Name, Guid? SystemId, Guid? ServiceId, Guid? AssetId);
public sealed record StoredKeyDto(string Provider, string KeyId, string? KeySpec, string? Usage, string? State, string? CreatedAt, string? Rotation, string? NextRotationAt, string? Protection, bool? InHsm);
/// <param name="Kind">storage, signing or key.</param>
/// <param name="Name">The data set, the signer or the key.</param>
/// <param name="About">The medium the data is on, or what the signer signs.</param>
/// <param name="Places">For a key: every system it is tied to. Empty: not placed.</param>
/// <param name="SecretAfterThreat">Storage only. Null when the threat date or the end of secrecy is not known.</param>
/// <param name="AnchorUpdatable">Signing only. Null: nobody stated it.</param>
public sealed record StoredItemDto(Guid Id, string Kind, string? Name, string? About, IReadOnlyList<StoredPlaceDto> Places, string Result, IReadOnlyList<StoredPartDto> Parts, DateOnly? ProtectUntil, bool? SecretAfterThreat,
    string? KeyReference, bool? AnchorUpdatable, string? UpdatePath, StoredKeyDto? Key, string EvidenceState);
public sealed record StoredCountDto(int Total, int NotQuantumSafe, int WeakToday, int NotKnown, int QuantumSafe, int NotAtRisk);
/// <param name="SecretAfterThreat">Data sets that are not quantum-safe and stay secret past the threat date.</param>
/// <param name="AnchorsFixed">Signers that are not quantum-safe and whose trust anchor cannot be updated.</param>
/// <param name="SystemsNotStated">Systems about whose stored data nobody stated anything. Null for the answer about one system.</param>
public sealed record StoredSummaryDto(StoredCountDto Storage, StoredCountDto Signing, StoredCountDto Keys, int SecretAfterThreat, int AnchorsFixed, int KeysNotPlaced, int? SystemsNotStated);
/// <param name="DetailHidden">The reader's role sees the numbers and no single record.</param>
public sealed record StoredProtectionDto(IReadOnlyList<StoredItemDto> Items, int Total, bool Cut, ThreatDateDto? ThreatDate, StoredSummaryDto Summary, bool DetailHidden);

/// <summary>
/// Judges what owners state about stored data and signers, and the keys that key services list. Nothing is stored: the verdict follows from the
/// statement when it is read. A key belongs to a system only where the list or a person says so.
/// </summary>
public sealed class StoredProtectionQueries(CoveDbContext db, TimeProvider clock)
{
    public const string Storage = "storage";
    public const string Signing = "signing";
    public const string Key = "key";
    public const int MaxItems = 2000;

    /// <summary>Null when the site has no such service.</summary>
    public async Task<StoredProtectionDto?> ReadAsync(Guid? serviceId, bool detail, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var service = serviceId is { } id ? await db.Services.AsNoTracking().Where(s => s.Id == id && s.RetiredAt == null).Select(s => new { s.Id, s.SystemId }).FirstOrDefaultAsync(ct) : null;
        if (serviceId is not null && service is null) return null;
        var threat = await PlanningQueries.ThreatDateAsync(db, now, ct);
        var items = await ItemsAsync(db, now, threat?.Date, ct);
        int? notStated = null;
        if (service is not null)
        {
            var assets = await ServiceConstraints.AssetsOnPathAsync(db, service.Id, ct);
            var products = await InstalledAsync(items, assets, ct);
            items = items.FindAll(i => i.Places.Any(p => p.ServiceId == service.Id || (p.SystemId is { } s && s == service.SystemId) || (p.AssetId is { } a && assets.Contains(a))) || products.Contains(i.Id));
        }
        else
        {
            var systems = await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null && s.SystemClass != Pipeline.TrafficDiscovery.OutsideClass).Select(s => s.Id).ToListAsync(ct);
            var systemOf = await db.Services.AsNoTracking().Where(s => s.SystemId != null).ToDictionaryAsync(s => s.Id, s => s.SystemId!.Value, ct);
            var systemOfAsset = await db.Assets.AsNoTracking().Where(a => a.SystemId != null).ToDictionaryAsync(a => a.Id, a => a.SystemId!.Value, ct);
            var stated = items.Where(i => i.Kind == Storage).SelectMany(i => i.Places)
                .Select(p => p.SystemId ?? (p.ServiceId is { } s && systemOf.TryGetValue(s, out var y) ? y : p.AssetId is { } a && systemOfAsset.TryGetValue(a, out var z) ? z : null)).OfType<Guid>().ToHashSet();
            notStated = systems.Count(s => !stated.Contains(s));
        }

        StoredCountDto Count(string kind)
        {
            var results = items.Where(i => i.Kind == kind).Select(i => i.Result).ToList();
            int Of(string result) => results.Count(r => r == result);
            return new(results.Count, Of(StoredResult.NotQuantumSafe), Of(StoredResult.WeakToday), Of(StoredResult.NotKnown), Of(StoredResult.QuantumSafe), Of(StoredResult.NotAtRisk));
        }
        var summary = new StoredSummaryDto(Count(Storage), Count(Signing), Count(Key),
            items.Count(i => i.Kind == Storage && i.Result == StoredResult.NotQuantumSafe && i.SecretAfterThreat == true),
            items.Count(i => i.Kind == Signing && i.Result == StoredResult.NotQuantumSafe && i.AnchorUpdatable == false),
            items.Count(i => i.Kind == Key && i.Places.All(p => p.SystemId is null && p.ServiceId is null && p.AssetId is null)), notStated);
        if (!detail) return new([], items.Count, false, threat, summary, true);
        var rank = StoredResult.All.Select((result, at) => (result, at)).ToDictionary(r => r.result, r => r.at);
        return new([.. items.OrderBy(i => rank[i.Result]).ThenBy(i => i.SecretAfterThreat == true ? 0 : 1).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Take(MaxItems)], items.Count, items.Count > MaxItems, threat, summary, false);
    }

    /// <summary>The signers of products that inventory lists on these computers.</summary>
    private async Task<HashSet<Guid>> InstalledAsync(List<StoredItemDto> items, HashSet<Guid> assets, CancellationToken ct)
    {
        var ids = items.Where(i => i.Kind == Signing && i.Places.Any(p => p.SubjectType == FactSubjects.Product)).Select(i => i.Id).ToList();
        if (ids.Count == 0 || assets.Count == 0) return [];
        var signed = await db.EvidenceFacts.AsNoTracking().Where(f => ids.Contains(f.Id)).Select(f => new { f.Id, Product = f.Product ?? f.SubjectKey, f.Release }).ToListAsync(ct);
        var products = signed.Select(s => s.Product).Distinct().ToList();
        var installed = (await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && d.AssetId != null && assets.Contains(d.AssetId.Value) && products.Contains(d.Product)).Select(d => new { d.Product, d.Release }).ToListAsync(ct))
            .Concat(await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall && f.AssetId != null && assets.Contains(f.AssetId.Value) && f.Product != null && products.Contains(f.Product))
                .Select(f => new { Product = f.Product!, f.Release }).ToListAsync(ct)).ToLookup(i => i.Product, i => i.Release);
        return [.. signed.Where(s => installed[s.Product].Any(release => s.Release is null || release is null || string.Equals(release, s.Release, StringComparison.OrdinalIgnoreCase))).Select(s => s.Id)];
    }

    /// <summary>Every statement and key of the site that was known at a moment, judged.</summary>
    internal static async Task<List<StoredItemDto>> ItemsAsync(CoveDbContext db, DateTimeOffset at, DateOnly? threat, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(at.UtcDateTime);
        string[] kinds = [FactKinds.StorageProtection, FactKinds.SigningTrust, FactKinds.CryptographicKey, FactKinds.DataLifetime];
        // The names come along in the one query, because the list of cryptography lists asks this for every site.
        var facts = (await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && kinds.Contains(f.FactKind) && f.FirstKnownAt <= at && (f.ValidTo == null || f.ValidTo >= today))
            .OrderBy(f => f.FactKind).ThenBy(f => f.SubjectKey).ThenBy(f => f.NativeKey)
            .Select(f => new
            {
                Fact = f,
                System = db.Systems.Where(s => s.Id == f.SystemId && s.RetiredAt == null).Select(s => s.Name).FirstOrDefault(),
                Service = db.Services.Where(s => s.Id == f.ServiceId && s.RetiredAt == null).Select(s => s.Name).FirstOrDefault(),
                ServiceSystem = db.Services.Where(s => s.Id == f.ServiceId && s.RetiredAt == null).Select(s => s.SystemId).FirstOrDefault(),
                Asset = db.Assets.Where(a => a.Id == f.AssetId && a.RetiredAt == null).Select(a => a.Name).FirstOrDefault(),
            }).ToListAsync(ct))
            .Select(f => new Stated(f.Fact, JsonSerializer.Deserialize<Dictionary<string, string>>(f.Fact.AttributesJson, Canonical.Json) ?? [], f.Service ?? f.System ?? f.Asset, f.Fact.SystemId ?? f.ServiceSystem)).ToLookup(f => f.Fact.FactKind);

        // Null: it was tied to something that is retired, and so is the statement.
        static StoredPlaceDto? Place(Stated stated)
        {
            var f = stated.Fact;
            if ((f.ServiceId ?? f.SystemId ?? f.AssetId) is null) return new(f.SubjectType, f.SubjectKey, null, null, null);
            return stated.TiedTo is not { } name ? null : f.ServiceId is not null ? new(f.SubjectType, name, null, f.ServiceId, null) : f.SystemId is not null ? new(f.SubjectType, name, f.SystemId, null, null) : new(f.SubjectType, name, null, null, f.AssetId);
        }
        // The same words for one data set, and the same system: a service's data is its system's data.
        static bool SameSubject(Stated one, Stated other) => one.SystemId is { } x && other.SystemId is { } y ? x == y : SameRecord(one.Fact, other.Fact);
        static bool SameRecord(EvidenceFact a, EvidenceFact b) => a.ServiceId is { } s && b.ServiceId is { } t ? s == t
            : a.AssetId is { } c && b.AssetId is { } d ? c == d : a.SubjectType == b.SubjectType && string.Equals(a.SubjectKey, b.SubjectKey, StringComparison.OrdinalIgnoreCase);
        DateOnly? Until(Stated storage) => facts[FactKinds.DataLifetime].Where(l => SameSubject(l, storage) && (l["dataSet"] is not { } x || storage["dataSet"] is not { } y || string.Equals(x, y, StringComparison.OrdinalIgnoreCase)))
            .Select(l => PlanningQueries.SecretUntil(l["protectUntil"], l["protectYears"], l.Fact.ValidFrom, today)).Max();

        var keys = facts[FactKinds.CryptographicKey].Select(k => (Row: k, Part: StoredProtection.OfKey(k["provider"], k["keySpec"], k["usage"], k["keyId"]))).ToList();
        // A person ties a key by writing its ID, or its short name where only one key has it.
        var byId = keys.Where(k => k.Row["keyId"] is not null).ToLookup(k => k.Row["keyId"]!, StringComparer.Ordinal);
        var byName = keys.Where(k => k.Row["keyName"] is not null).ToLookup(k => k.Row["keyName"]!, StringComparer.Ordinal);
        (Stated Row, StoredPart Part)? KeyOf(string? reference) => reference is null ? null : byId[reference].ToList() is [var one] ? one : byName[reference].ToList() is [var named] ? named : null;

        var items = new List<StoredItemDto>();
        var usedBy = new List<(Guid Key, StoredPlaceDto Place)>();
        foreach (var f in facts[FactKinds.StorageProtection])
        {
            if (Place(f) is not { } place) continue;
            var parts = StoredProtection.OfStorage(f["encryptionAlgorithm"], f["wrappingMethod"]);
            if (KeyOf(f["keyReference"]) is { } key)
            {
                if ((place.SystemId ?? place.ServiceId ?? place.AssetId) is not null) usedBy.Add((key.Row.Fact.Id, place));
                // Nobody stated how the key is protected, and the key service lists the very key: its type is the answer.
                if (parts[1].Stated is null && !KeySpecs.Signs(key.Row["usage"])) parts = [parts[0], key.Part with { Part = StoredProtection.KeyWrapping }];
            }
            var until = Until(f);
            items.Add(Item(f, Storage, f["dataSet"], f["medium"], [place], parts) with { ProtectUntil = until, SecretAfterThreat = threat is { } t && until is { } u ? u > t : null, KeyReference = f["keyReference"] });
        }
        foreach (var f in facts[FactKinds.SigningTrust])
            if (Place(f) is { } place)
                items.Add(Item(f, Signing, f["signer"], f["purpose"], [place], StoredProtection.OfSigning(f["signatureAlgorithm"], f["trustAnchorAlgorithm"])) with { AnchorUpdatable = Flag(f["anchorUpdatable"]), UpdatePath = f["updatePath"] });
        var ties = usedBy.ToLookup(u => u.Key, u => u.Place);
        foreach (var (k, part) in keys)
        {
            // The subject of a key that nothing places is the key itself, which is no place. A system that is not in the inventory keeps its name.
            List<StoredPlaceDto> places = [.. (k.Fact.SubjectType == FactSubjects.Key ? [] : new[] { Place(k) }.OfType<StoredPlaceDto>()).Concat(ties[k.Fact.Id]).DistinctBy(p => (p.SystemId, p.ServiceId, p.AssetId, p.Name))];
            items.Add(Item(k, Key, k["keyName"], k["usage"], places, [part]) with
            { Key = new(k["provider"] ?? "", k["keyId"] ?? k.Fact.SubjectKey, k["keySpec"], k["usage"], k["state"], k["createdAt"], k["rotation"], k["nextRotationAt"], k["protection"], Flag(k["inHsm"])) });
        }
        return items;
    }

    /// <summary>The algorithms of an item as assets of a system's cryptography list. What nobody stated is no asset, and neither is "not encrypted".</summary>
    internal static IEnumerable<CbomAsset> Assets(StoredItemDto item) => item.Parts.Where(p => p.Stated is not null && p.Algorithm is not null).Select(p =>
    {
        var read = item.Kind == Key ? KeySpecs.Read(item.Key!.Provider, item.Key.KeySpec, item.Key.KeyId) : AlgorithmRegistry.ReadStated(p.Stated, p.Part == StoredProtection.Cipher);
        var use = p.Part switch
        {
            StoredProtection.Cipher => CryptoFunction.DataProtection,
            StoredProtection.KeyWrapping => CryptoFunction.KeyEstablishment,
            StoredProtection.Key when read.Classification == CryptoClass.HashFunction => CryptoFunction.Hash,
            StoredProtection.Key when !KeySpecs.Signs(item.About) => read.Classification == CryptoClass.Symmetric ? CryptoFunction.DataProtection : CryptoFunction.KeyEstablishment,
            _ => CryptoFunction.HandshakeAuthentication,
        };
        return new CbomAsset(Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Canonical(read, p.Algorithm!), use), CbomAssetType.Algorithm, p.Algorithm!, use, read.Classification, read.Weakness is not null, item.EvidenceState,
            CbomOrigin.Stated, item.Name ?? "", 1, null, null, p.Result == StoredResult.NotKnown ? p.Reason : null, null);
    });

    /// <param name="TiedTo">The name of the record it is tied to. Null: tied to none, or to one that is retired.</param>
    /// <param name="SystemId">The system it is about, also through a service.</param>
    private sealed record Stated(EvidenceFact Fact, IReadOnlyDictionary<string, string> Attributes, string? TiedTo, Guid? SystemId)
    {
        public string? this[string name] => Attributes.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }

    private static bool? Flag(string? text) => bool.TryParse(text, out var value) ? value : null;

    private static StoredItemDto Item(Stated f, string kind, string? name, string? about, IReadOnlyList<StoredPlaceDto> places, IReadOnlyList<StoredPart> parts) =>
        new(f.Fact.Id, kind, name, about, places, StoredProtection.Worst(parts),
            [.. parts.Select(p => new StoredPartDto(p.Part, p.Stated, p.Algorithm.Family == "none" || p.Stated is null ? null : p.Algorithm.Identity ?? p.Stated, p.Algorithm.Classification, p.Result, p.Reason))],
            null, null, null, null, null, null, f.Fact.EvidenceState);
}
