using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.CycloneDx;
using Cove.Data.Planning;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>What owners and inventory say about one system, for the registers auditors ask for. Null and empty: nobody stated it.</summary>
/// <param name="Id">The ID of its service, or of its system where it has no service. It stays the same from one report to the next.</param>
/// <param name="ServiceId">Null for a record in inventory that has no service, so that no evidence can be tied to it.</param>
/// <param name="Stated">The attributes of the owner's designation, those of the service before those of its system.</param>
/// <param name="ProtectUntil">The latest day any of its data has to stay protected.</param>
public sealed record SystemProfile(Guid Id, Guid? ServiceId, string Name, bool Outside, IReadOnlyDictionary<string, string> Stated, string? HighValue, IReadOnlyList<string> OperatingSystems, DateOnly? ProtectUntil)
{
    public string? Said(string attribute) => Stated.GetValueOrDefault(attribute);
}

/// <summary>One quantum-vulnerable algorithm a system uses or offers for one purpose. <paramref name="KeyBits"/> is null when no evidence states a length.</summary>
public sealed record VulnerableUse(Guid ServiceId, string Algorithm, string Function, int? KeyBits, IReadOnlyList<string> EvidenceStates, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen);
/// <summary>A public-key use that nobody can call vulnerable or safe.</summary>
public sealed record UnjudgedUse(Guid ServiceId, string Name, string Function, string? Reason, string Where);
public sealed record VulnerableUses(IReadOnlyList<VulnerableUse> Uses, IReadOnlyList<UnjudgedUse> Unjudged, IReadOnlySet<Guid> WithEvidence);

/// <summary>One combination of protocol, version, cipher suite and key exchange that connections to one place used.</summary>
public sealed record ProtocolUse(Guid? ServiceId, string? PathStep, string? Protocol, string? Version, string? CipherSuite, string? KeyExchange, string Where, bool? QuantumSafe, string? Weakness, int Connections, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen);
/// <summary>A protocol version, cipher or key exchange a scan found on offer. Offered is not used.</summary>
public sealed record ProtocolOffer(Guid? ServiceId, string Kind, string Name, string Where, bool? QuantumSafe, string? Weakness, DateTimeOffset? LastSeen);
public sealed record ProtocolRegister(IReadOnlyList<ProtocolUse> Used, IReadOnlyList<ProtocolOffer> Offered, bool Cut);

/// <summary>One certificate at one place for one system. Device, address and system are null when no evidence names them.</summary>
/// <param name="Declared">True where only an export states that the certificate is there, and nothing saw it. Null without a place.</param>
public sealed record CertificateHolder(Guid? ServiceId, string Sha256, string? Subject, string? Issuer, string? SerialNumber, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, string? KeyAlgorithm, int? KeyBits, string? SignatureAlgorithm,
    string? Role, string? Device, string? Address, DateTimeOffset? LastSeen, bool? Declared = null);
public sealed record AddressWithoutCertificate(Guid ServiceId, string Address, string Device);
public sealed record CertificateRegister(IReadOnlyList<CertificateHolder> Holders, IReadOnlyList<AddressWithoutCertificate> Addresses, bool Cut);

/// <summary>
/// The rows behind the federal inventory, the protocol register and the certificate register. They count nothing new: algorithms in use come
/// from the cryptography lists, and what each name means from the algorithm registry. The site is the one in scope, by row-level security.
/// </summary>
public sealed partial class RegisterQueries(CoveDbContext db, CbomQueries cboms, PlanningQueries planning)
{
    public const int MaxRows = 20_000;
    private const string Mitigated = "mitigated";

    // ---------- Systems ----------

    public async Task<List<SystemProfile>> SystemsAsync(DateOnly asOf, CancellationToken ct)
    {
        var facts = await planning.FactsAsync(new FactFilter(FactKinds.Designation, null, null, null, null, null, null), MaxRows, ct);
        var lifetimes = await planning.FactsAsync(new FactFilter(FactKinds.DataLifetime, null, null, null, null, null, null), MaxRows, ct);
        var systems = await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).Select(s => new { s.Id, s.Name, s.SystemClass, s.HighValue, s.DataSensitivityEndDate }).ToListAsync(ct);
        var services = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).Select(s => new { s.Id, s.Name, s.SystemId }).ToListAsync(ct);
        var running = (await db.Assets.AsNoTracking().Where(a => a.RetiredAt == null && a.SystemId != null && a.OperatingSystem != null).Select(a => new { a.SystemId, a.OperatingSystem }).Distinct().ToListAsync(ct))
            .ToLookup(a => a.SystemId!.Value, a => a.OperatingSystem!);
        // The newest statement counts, as on the page of designations.
        var ofSystem = facts.Where(f => f.SystemId != null).GroupBy(f => f.SystemId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).First().Attributes);
        var ofService = facts.Where(f => f.ServiceId != null && f.SystemId == null).GroupBy(f => f.ServiceId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).First().Attributes);
        var byId = systems.ToDictionary(s => s.Id);
        var served = services.Select(s => s.SystemId).OfType<Guid>().ToHashSet();

        SystemProfile Of(Guid? service, string name, Guid? system)
        {
            var record = system is { } id ? byId.GetValueOrDefault(id) : null;
            var stated = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (system is { } y && ofSystem.TryGetValue(y, out var general)) foreach (var (k, v) in general) stated[k] = v;
            if (service is { } s && ofService.TryGetValue(s, out var own)) foreach (var (k, v) in own) stated[k] = v;
            DateOnly?[] until = [Day(stated.GetValueOrDefault("sensitivityEndDate")) ?? record?.DataSensitivityEndDate,
                .. lifetimes.Where(f => f.ServiceId is { } fs ? fs == service : f.SystemId is { } fy && fy == system).Select(f => Day(f.Attributes.GetValueOrDefault("protectUntil"))
                    ?? (int.TryParse(f.Attributes.GetValueOrDefault("protectYears"), NumberStyles.None, CultureInfo.InvariantCulture, out var years) && years < 1000 ? (f.ValidFrom ?? asOf).AddYears(years) : null))];
            return new(service ?? system!.Value, service, name, record?.SystemClass == Pipeline.TrafficDiscovery.OutsideClass, stated, stated.GetValueOrDefault("highValue") ?? (record?.HighValue is { } h ? h ? "true" : "false" : null),
                system is { } o ? [.. running[o].Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)] : [], until.Max());
        }
        return [.. services.Select(s => Of(s.Id, s.Name, s.SystemId)).Concat(systems.Where(s => !served.Contains(s.Id)).Select(s => Of(null, s.Name, s.Id)))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.ServiceId)];
    }

    private static DateOnly? Day(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    // ---------- Quantum-vulnerable algorithms ----------

    /// <summary>Every public-key algorithm of every system that connections used or scans found on offer in the window, certificates included.</summary>
    public async Task<VulnerableUses> VulnerableAsync(QueryWindow w, CancellationToken ct)
    {
        var assets = await cboms.InUseAsync(w, ct);
        var shas = assets.SelectMany(g => g).Select(a => a.Certificate?.Sha256).OfType<string>().Distinct().ToList();
        var certificates = shas.Count == 0 ? [] : await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256)).Select(c => new { c.Sha256, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm }).ToDictionaryAsync(c => c.Sha256, ct);
        var uses = new List<(Guid Service, string Key, string Name, string Function, int? Bits, string State, DateTimeOffset? First, DateTimeOffset? Last)>();
        var unjudged = new List<UnjudgedUse>();
        foreach (var system in assets)
            foreach (var a in system)
            {
                void Add(string function, string? name, AlgorithmClass algorithm, int? bits, string? unknown)
                {
                    if (algorithm.Classification == CryptoClass.Unknown) unjudged.Add(new(system.Key, name ?? "Not reported", function, unknown ?? algorithm.UnknownReason, a.Where));
                    else if (algorithm.Classification == CryptoClass.Classical)
                        uses.Add((system.Key, Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Canonical(algorithm, name!), function), name!, function, bits ?? KeyBits(name!), a.EvidenceState, a.FirstSeen, a.LastSeen));
                }
                if (a.AssetType == CbomAssetType.Certificate)
                {
                    var c = certificates.GetValueOrDefault(a.Certificate?.Sha256 ?? "");
                    Add(CryptoFunction.CertificateSubjectKey, c?.SubjectKeyAlgorithm, AlgorithmRegistry.ClassifySignature(c?.SubjectKeyAlgorithm, c?.SubjectKeyBits), c?.SubjectKeyBits, a.UnknownReason);
                    Add(CryptoFunction.IssuerSignature, c?.SignatureAlgorithm, AlgorithmRegistry.ClassifySignature(c?.SignatureAlgorithm), null, a.UnknownReason);
                }
                else if (a.AssetType == CbomAssetType.Algorithm && a.Function is CryptoFunction.KeyEstablishment or CryptoFunction.HandshakeAuthentication or CryptoFunction.CertificateSubjectKey or CryptoFunction.IssuerSignature)
                {
                    if (a.Classification == CryptoClass.Unknown) unjudged.Add(new(system.Key, a.Name, a.Function, a.UnknownReason, a.Where));
                    else if (a.Classification == CryptoClass.Classical) uses.Add((system.Key, a.Key, a.Name, a.Function, KeyBits(a.Name), a.EvidenceState, a.FirstSeen, a.LastSeen));
                }
            }
        return new(
            [.. uses.GroupBy(u => (u.Service, u.Key, u.Function, u.Bits)).Select(g => new VulnerableUse(g.Key.Service, g.Select(u => u.Name).Min(StringComparer.Ordinal)!, g.Key.Function, g.Key.Bits,
                    [.. g.Select(u => u.State).Distinct().Order(StringComparer.Ordinal)], g.Min(u => u.First), g.Max(u => u.Last)))
                .OrderBy(u => u.Function, StringComparer.Ordinal).ThenBy(u => u.Algorithm, StringComparer.Ordinal).ThenBy(u => u.KeyBits)],
            [.. unjudged.Distinct().OrderBy(u => u.Function, StringComparer.Ordinal).ThenBy(u => u.Name, StringComparer.Ordinal).ThenBy(u => u.Where, StringComparer.Ordinal)],
            assets.Select(g => g.Key).ToHashSet());
    }

    /// <summary>The key length a name states by itself, such as that of a curve or a group. Never the length of a hash in the same name.</summary>
    public static int? KeyBits(string name)
    {
        if (LengthInName().Match(name) is { Success: true } m) return int.Parse(m.Groups["bits"].Value, CultureInfo.InvariantCulture);
        if (Group().Match(name) is { Success: true } g)
            return g.Groups[1].Value switch { "1" or "2" => g.Groups[1].Value == "1" ? 768 : 1024, "5" => 1536, "14" => 2048, "15" => 3072, "16" => 4096, "17" => 6144, "18" => 8192, _ => null };
        return name.Contains("25519", StringComparison.Ordinal) ? 256 : name.Contains("x448", StringComparison.OrdinalIgnoreCase) ? 448 : name.Contains("ed448", StringComparison.OrdinalIgnoreCase) ? 456 : null;
    }

    [GeneratedRegex(@"(?:secp|sect|brainpoolP|nistp|prime|P-?)(?<bits>192|224|256|320|384|512|521)|(?:ffdhe|RSA[-_ ]?|DH[-_ ]?|DSA[-_ ]?)(?<bits>1024|1536|2048|3072|4096|6144|7680|8192|15360)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex LengthInName();
    [GeneratedRegex(@"diffie-hellman-group([0-9]{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Group();

    // ---------- Protocols and cipher suites ----------

    private static bool? Safe(IEnumerable<AlgorithmClass> keyExchanges)
    {
        var all = keyExchanges.ToList();
        return all.Count == 0 || all.Exists(a => a.Classification == CryptoClass.Unknown) ? null : all.TrueForAll(a => AlgorithmRegistry.IsPqSelection(a.Classification));
    }

    public async Task<ProtocolRegister> ProtocolsAsync(QueryWindow w, CancellationToken ct)
    {
        var steps = await db.ServiceSegments.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        // Each connection counts by its newest revision known then, as on every other page.
        var flows = await (from f in db.Flows.AsNoTracking()
                           where f.RetiredAt == null && f.FirstIngestedAt <= w.AsOf
                           from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                           where (w.From == null || r.ObservedAt >= w.From) && (w.To == null || r.ObservedAt < w.To)
                           select new { f.ServiceId, f.SegmentId, r.Protocol, r.ProtocolVersion, r.CipherSuiteName, r.SelectedGroup, r.SelectedGroupId, Host = r.Sni ?? r.DestinationAddress, r.DestinationPort, r.ObservedAt })
            .GroupBy(x => new { x.ServiceId, x.SegmentId, x.Protocol, x.ProtocolVersion, x.CipherSuiteName, x.SelectedGroup, x.SelectedGroupId, x.Host, x.DestinationPort })
            .Select(g => new { g.Key, Count = g.Count(), First = g.Min(x => x.ObservedAt), Last = g.Max(x => x.ObservedAt) })
            .OrderBy(g => g.Key.Host).ThenBy(g => g.Key.DestinationPort).ThenBy(g => g.Key.ServiceId).ThenBy(g => g.Key.SegmentId).ThenBy(g => g.Key.Protocol).ThenBy(g => g.Key.ProtocolVersion).ThenBy(g => g.Key.CipherSuiteName).ThenBy(g => g.Key.SelectedGroup).ThenBy(g => g.Key.SelectedGroupId)
            .Take(MaxRows).ToListAsync(ct);
        var used = flows.Select(f =>
        {
            var parts = InventoryQueries.UsesOf(f.Key.SelectedGroup, f.Key.SelectedGroupId, f.Key.CipherSuiteName, null).ToList();
            var exchanges = parts.Where(p => p.Function == CryptoFunction.KeyEstablishment).Select(p => p.Algorithm).ToList();
            return new ProtocolUse(f.Key.ServiceId, f.Key.SegmentId is { } step ? steps.GetValueOrDefault(step) : null, f.Key.Protocol, AlgorithmRegistry.TlsVersion(f.Key.Protocol, f.Key.ProtocolVersion) ?? f.Key.ProtocolVersion, f.Key.CipherSuiteName,
                f.Key.SelectedGroup ?? f.Key.SelectedGroupId ?? exchanges.FirstOrDefault()?.RawName, At(f.Key.Host, f.Key.DestinationPort), Safe(exchanges), Weaknesses(parts.Select(p => p.Algorithm)), f.Count, f.First, f.Last);
        }).ToList();

        var (byEndpoint, _) = await cboms.AddressesAsync(ct);
        var (fits, earlier) = ScopeQueries.ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.RetiredAt == null && s.FirstKnownAt <= w.AsOf), w.To ?? w.AsOf, w.AsOf);
        static List<T> Listed<T>(string? json) => json is null ? [] : JsonSerializer.Deserialize<List<T>>(json, Canonical.Json) ?? [];
        var scans = (await fits.Where(s => (s.State == null || s.State != Mitigated) && (s.ItemsJson != null || s.OfferedGroupsJson != null) && (w.From == null || s.ObservedAt >= w.From))
                .Select(s => new { s.EndpointId, s.ItemsJson, s.OfferedGroupsJson, Host = s.TargetHostname ?? s.TargetAddress, s.Port, s.ObservedAt }).ToListAsync(ct))
            .Select(s => (s.EndpointId, Items: Listed<InventoryItem>(s.ItemsJson), Groups: Listed<string>(s.OfferedGroupsJson), s.Host, s.Port, s.ObservedAt)).ToList();
        foreach (var e in await earlier.Where(e => w.From == null || e.Revision.ObservedAt >= w.From).Select(e => new { e.Scan.EndpointId, e.Revision.ExtractJson }).ToListAsync(ct))
            if (Canonical.Deserialize(e.ExtractJson) is ScanResultRecord { State: not Mitigated } r) scans.Add((e.EndpointId, [.. r.Items], [.. r.OfferedGroups], r.TargetHostname ?? r.TargetAddress, r.Port, r.ObservedAt));
            else if (Canonical.Deserialize(e.ExtractJson) is CipherInventoryRecord i) scans.Add((e.EndpointId, [.. i.Items], [], i.TargetHostname ?? i.TargetAddress, i.Port, i.ObservedAt));
        var offers = scans.SelectMany(s =>
        {
            var items = s.Items.Concat(s.Groups.Select(g => new InventoryItem(CryptoFunction.KeyEstablishment, g, null, null)));
            var systems = s.EndpointId is { } e && byEndpoint.Contains(e) ? byEndpoint[e].Order().Select(x => (Guid?)x) : [null];
            return from item in items
                   let read = item.Function == CryptoFunction.ProtocolVersion ? null : InventoryQueries.Listed(item)
                   from system in systems
                   select new ProtocolOffer(system, item.Function, item.Name, At(s.Host, s.Port), item.Function == CryptoFunction.KeyEstablishment ? Safe([read!]) : null, read is null ? null : Weaknesses([read]), s.ObservedAt);
        }).GroupBy(o => (o.ServiceId, o.Kind, o.Name, o.Where)).Select(g => g.OrderByDescending(o => o.LastSeen).First() with { LastSeen = g.Max(o => o.LastSeen) })
            .OrderBy(o => o.Where, StringComparer.Ordinal).ThenBy(o => o.Kind, StringComparer.Ordinal).ThenBy(o => o.Name, StringComparer.Ordinal).ThenBy(o => o.ServiceId).ToList();
        return new(used, [.. offers.Take(MaxRows)], flows.Count >= MaxRows || offers.Count > MaxRows);
    }

    private static string? Weaknesses(IEnumerable<AlgorithmClass> parts) => string.Join(" ", parts.Where(p => p.Weakness is not null).Select(p => p.WeaknessReason ?? p.RawName).Distinct()) is { Length: > 0 } said ? said : null;

    private static string At(string? host, int? port) => (host ?? "address not reported") + (port is null ? "" : ":" + port.Value.ToString(CultureInfo.InvariantCulture));

    // ---------- Certificates and devices ----------

    /// <summary>Every certificate with each place it was seen at or declared for. One without any is a row without a place.</summary>
    public async Task<CertificateRegister> CertificatesAsync(CancellationToken ct)
    {
        var (byEndpoint, byAddress) = await cboms.AddressesAsync(ct);
        var endpoints = await (from e in db.Endpoints.AsNoTracking()
                               where e.RetiredAt == null
                               join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                               select new { e.Id, e.Hostname, e.Port, Device = a.Name }).ToListAsync(ct);
        var deviceOf = endpoints.ToDictionary(e => e.Id, e => e.Device);
        var devicesAt = endpoints.Where(e => e.Hostname != null).ToLookup(e => (e.Hostname!.ToLowerInvariant(), e.Port), e => e.Device);
        // A register that is cut loses the certificates that nothing names at a place, not the others.
        var current = db.Certificates.AsNoTracking().Where(c => c.RetiredAt == null);
        var certificates = await current.OrderBy(c => !db.CertificateUses.Any(u => u.Sha256 == c.Sha256) && !db.FlowRevisions.Any(r => r.CertificateSha256 == c.Sha256)).ThenBy(c => c.Sha256).Take(MaxRows).ToListAsync(ct);
        var stated = await (from u in db.CertificateUses.AsNoTracking()
                            where u.RetiredAt == null
                            join f in db.Flows.AsNoTracking() on u.FlowId equals f.Id into flows
                            from f in flows.DefaultIfEmpty()
                            group u by new { u.Sha256, u.Role, u.Hostname, u.Port, f.EndpointId, ServiceId = (Guid?)f.ServiceId, u.EvidenceState } into g
                            select new { g.Key, Last = g.Max(u => u.ObservedAt) }).ToListAsync(ct);
        // A sensor writes the certificate on the connection and no use of it.
        var inTraffic = await (from r in db.FlowRevisions.AsNoTracking()
                               where r.CertificateSha256 != null
                               join f in db.Flows.AsNoTracking() on r.FlowId equals f.Id
                               group r by new { Sha256 = r.CertificateSha256!, Hostname = r.Sni ?? r.DestinationAddress, Port = r.DestinationPort, f.EndpointId, f.ServiceId } into g
                               select new { g.Key, Last = g.Max(r => r.ObservedAt) }).ToListAsync(ct);
        IEnumerable<(string Sha256, string Role, string? Hostname, int? Port, Guid? EndpointId, Guid? ServiceId, bool Declared, DateTimeOffset? Last)> all =
            [.. stated.Select(u => (u.Key.Sha256, u.Key.Role, u.Key.Hostname, u.Key.Port, u.Key.EndpointId, u.Key.ServiceId, !CertificateSightings.IsSeen(u.Key.EvidenceState), u.Last)),
                .. inTraffic.Select(u => (u.Key.Sha256, "serverLeaf", u.Key.Hostname, u.Key.Port, u.Key.EndpointId, u.Key.ServiceId, false, u.Last))];
        var uses = all.ToLookup(u => u.Sha256, StringComparer.OrdinalIgnoreCase);

        var holders = new List<CertificateHolder>();
        // From every certificate on record: one that did not fit in the register is known all the same.
        var onRecord = (await current.Select(c => c.Sha256).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var held = all.Where(u => u.Hostname is not null && u.Port is not null && onRecord.Contains(u.Sha256)).Select(u => (u.Hostname!.ToLowerInvariant(), u.Port!.Value)).ToHashSet();
        foreach (var c in certificates)
        {
            CertificateHolder Row(Guid? service, string? role, string? device, string? address, DateTimeOffset? last, bool? declared) =>
                new(service, c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.SerialNumber, c.NotBefore, c.NotAfter, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm, role, device, address, last, declared);
            var places = uses[c.Sha256].SelectMany(u =>
            {
                (string, int)? at = u.Hostname is { } host && u.Port is { } port ? (host.ToLowerInvariant(), port) : null;
                List<Guid> systems = u.ServiceId is { } s ? [s] : u.EndpointId is { } e && byEndpoint.Contains(e) ? [.. byEndpoint[e]] : at is { } a ? [.. byAddress[a]] : [];
                // Several devices can answer for one name. Each of them holds the certificate.
                List<string> devices = u.EndpointId is { } x && deviceOf.TryGetValue(x, out var one) ? [one] : at is { } b ? [.. devicesAt[b].Distinct(StringComparer.Ordinal)] : [];
                return from system in systems.Count == 0 ? [null] : systems.Select(i => (Guid?)i)
                       from device in devices.Count == 0 ? [null] : devices.Select(d => (string?)d)
                       select Row(system, u.Role, device, u.Hostname is null ? null : At(u.Hostname, u.Port), u.Last, u.Declared);
            }).GroupBy(r => (r.ServiceId, r.Role, r.Device, r.Address?.ToLowerInvariant())).Select(g => g.OrderBy(r => r.Declared).ThenByDescending(r => r.LastSeen).First()).ToList();
            holders.AddRange(places.Count > 0 ? places : [Row(null, null, null, null, null, null)]);
        }
        var without = endpoints.Where(e => e.Hostname != null && !held.Contains((e.Hostname.ToLowerInvariant(), e.Port)))
            .SelectMany(e => byEndpoint[e.Id].Select(s => new AddressWithoutCertificate(s, At(e.Hostname, e.Port), e.Device))).Distinct()
            .OrderBy(a => a.Address, StringComparer.Ordinal).ThenBy(a => a.Device, StringComparer.Ordinal).ThenBy(a => a.ServiceId).ToList();
        return new([.. holders.Take(MaxRows).OrderBy(h => h.Subject, StringComparer.Ordinal).ThenBy(h => h.Sha256, StringComparer.Ordinal).ThenBy(h => h.Address, StringComparer.Ordinal).ThenBy(h => h.Device, StringComparer.Ordinal).ThenBy(h => h.Role, StringComparer.Ordinal).ThenBy(h => h.ServiceId)],
            without, certificates.Count >= MaxRows || holders.Count > MaxRows);
    }
}
