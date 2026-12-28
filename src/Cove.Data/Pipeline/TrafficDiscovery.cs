using System.Net;
using System.Net.Sockets;
using System.Text;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// Automatic discovery from observed traffic (owner's decision, 2026-12-23): the computer that reports a connection is
/// added as a computer, and a destination nobody has described yet is added as a system, once per organization.
/// Everything made here goes through the normal publisher as records of the reporting source, is labeled as
/// discovered, and says what is not known. It runs only for sources fed by a diver that watches a computer's traffic, and for CloudTrail.
/// A destination that inventory already describes is left to the correlator, so one device does not get two records.
/// </summary>
public sealed class TrafficDiscovery(CoveDbContext db, ISiteContext site)
{
    /// <summary>Any client on the network. The TLS scan declares the same group as the initiator of what it finds.</summary>
    public const string Clients = "network-clients";
    public const string Prefix = "discovered/";
    private const string DiverKind = "cipherazzi-windows";
    private const string Unnamed = "Internet addresses without a name";
    /// <summary>The class of a system that belongs to someone else. It is listed, and left out of this site's own measures.</summary>
    public const string OutsideClass = "Outside service";
    private static readonly string[] SecondLevels = ["co", "com", "org", "net", "gov", "ac", "edu"];

    /// <summary>CloudTrail counts too: the AWS service itself says it was called, and it is an outside service nobody describes in inventory.</summary>
    public async Task<bool> AppliesAsync(SourceInstance source, CancellationToken ct) => source.AdapterKind == Cove.Connectors.CloudTrail.CloudTrailAdapter.Kind ||
        await db.Divers.AnyAsync(d => d.SourceInstanceId == source.Id && d.Kind == DiverKind, ct);

    /// <summary>The organization a public name belongs to, as far as the name alone tells: its last two labels, or three under a country's second level.</summary>
    public static string Organization(string host)
    {
        if (IPAddress.TryParse(host, out _)) return host;
        var labels = host.Split('.');
        if (labels.Length <= 2) return host;
        var take = labels[^1].Length == 2 && SecondLevels.Contains(labels[^2]) ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    private static bool Inside(string host) =>
        IPAddress.TryParse(host, out var ip) ? Private(ip) : !host.Contains('.') || host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal);

    private static bool Private(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Addresses that name no one: this computer itself, a link-local neighbor, a group or nothing.</summary>
    public static bool Nowhere(string host)
    {
        if (!IPAddress.TryParse(host, out var ip)) return host is "localhost";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == AddressFamily.InterNetwork && (b[0] >= 224 || (b[0] == 169 && b[1] == 254) || b[3] == 255);
    }

    /// <summary>
    /// Records for what these flows show and inventory does not yet hold, grouped by the source that keeps them.
    /// Everything discovered about one organization is kept under the source that revealed it first, so a second
    /// computer that reaches the same company adds to that system and does not make another. Empty when nothing is new.
    /// </summary>
    public async Task<IReadOnlyList<(SourceInstance Home, IReadOnlyList<(long Offset, NormalizedRecord Record)> Records)>> RecordsAsync(SourceInstance source, IReadOnlyCollection<Guid> flowIds, DateTimeOffset since, CancellationToken ct)
    {
        // A computer's own addresses, as its outgoing connections show them. A connection to one of them goes to the
        // computer itself, whichever side the sensor could attribute, so it describes nothing new.
        var own = (await (from f in db.Flows.AsNoTracking()
                          where f.SourceInstanceId == source.Id && f.ObservedAt > since
                          join r in db.FlowRevisions.AsNoTracking() on f.CurrentRevisionId equals r.Id
                          where r.ObservedRole == ObservedRole.Client && r.SourceAddress != null
                          select new { f.Computer, r.SourceAddress }).Distinct().ToListAsync(ct))
            .Select(x => (x.Computer.Trim().ToLowerInvariant(), x.SourceAddress!.Trim().ToLowerInvariant())).ToHashSet();
        var seen = new List<(string Computer, string? Host, int? Port, string? Transport, string? Protocol)>();
        foreach (var batch in flowIds.Chunk(500))
            seen.AddRange((await (from f in db.Flows.AsNoTracking()
                                  where batch.Contains(f.Id)
                                  join r in db.FlowRevisions.AsNoTracking() on f.CurrentRevisionId equals r.Id
                                  // Seen from the server side, or sent to its own address, the destination is the reporting computer itself.
                                  where r.ObservedRole != ObservedRole.Server && (r.SourceAddress == null || r.SourceAddress != r.DestinationAddress)
                                  select new { f.Computer, r.Sni, r.DestinationAddress, r.DestinationPort, r.Transport, r.Protocol }).Distinct().ToListAsync(ct))
                .Select(x => (x.Computer.Trim().ToLowerInvariant(), (x.Sni ?? x.DestinationAddress)?.Trim().TrimEnd('.').ToLowerInvariant(), x.DestinationPort, (string?)x.Transport, (string?)x.Protocol)));

        var byHome = new Dictionary<Guid, List<NormalizedRecord>>();
        void Add(Guid home, NormalizedRecord record)
        {
            if (!byHome.TryGetValue(home, out var list)) byHome[home] = list = [];
            list.Add(record);
        }
        const string Method = "digest", Row = "discovered from traffic";
        string[] reported = ["Added automatically because this computer reported its own traffic. Owner and purpose are not known."];

        // Computers: the name a sensor gives itself is its name. One that inventory already knows is left alone.
        var computers = seen.Select(s => s.Computer).Where(c => c.Length > 0 && !LoggedBy.NotTheClient(c)).Distinct().ToList();
        var known = await db.AssetAliases.AsNoTracking().Where(a => computers.Contains(a.Value) && a.Status == "approved" && a.ValidTo == null && (a.AliasKind == "computer" || a.AliasKind == "hostname"))
            .Select(a => a.Value).ToListAsync(ct);
        foreach (var computer in computers.Except(known))
            Add(source.Id, new AssetRecord { NativeKey = $"{Prefix}computer/{computer}", Name = computer, AssetClass = "workstation", ClientGroup = Clients, Uncertainty = reported, SourceRevision = "", RevisionMethod = Method, ContentDigest = "", RowLocator = Row });

        // Destinations: a name or address with a port. Inventory that already answers to it keeps it.
        var targets = seen.Where(s => s.Host is { Length: > 0 and <= 253 } && s.Port is > 0 and < 65536 && !Nowhere(s.Host) && !own.Contains((s.Computer, s.Host)))
            .GroupBy(s => (Host: s.Host!, Port: s.Port!.Value, Transport: (s.Transport ?? "TCP").ToUpperInvariant())).Select(g => (g.Key.Host, g.Key.Port, g.Key.Transport, g.First().Protocol)).ToList();
        var hosts = targets.Select(t => t.Host).Distinct().ToList();
        var described = (await db.Endpoints.AsNoTracking().Where(e => e.Hostname != null && hosts.Contains(e.Hostname) && (e.RetiredAt == null || e.SupersededById != null)).Select(e => new { e.Hostname, e.Port, e.Transport }).ToListAsync(ct))
            .Select(e => (e.Hostname!, e.Port, e.Transport)).ToHashSet();
        var answering = (await KnownAssetsAsync(hosts, ct)).Select(a => a.Value).ToHashSet();
        // A public address that came with no name says nothing about whose it is; those are kept together.
        var fresh = targets.Where(t => !described.Contains((t.Host, t.Port, t.Transport)) && !answering.Contains(t.Host))
            .Select(t => (t.Host, t.Port, t.Transport, t.Protocol, Inside: Inside(t.Host), Org: !Inside(t.Host) && IPAddress.TryParse(t.Host, out _) ? Unnamed : Organization(t.Host))).ToList();

        // What a person removed stays removed: a retired discovered asset or system is not added again. What went only
        // because its connection was removed says nothing about the thing itself.
        var removedAssets = (await db.Assets.AsNoTracking().Where(a => a.RetiredAt != null && !db.SourceInstances.Any(x => x.Id == a.SourceInstanceId && x.RemovedAt <= a.RetiredAt) && fresh.Select(t => Prefix + "asset/" + t.Host).Contains(a.NativeKey)).Select(a => a.NativeKey).ToListAsync(ct)).ToHashSet();
        var removedSystems = (await db.Systems.AsNoTracking().Where(y => y.RetiredAt != null && !db.SourceInstances.Any(x => x.Id == y.SourceInstanceId && x.RemovedAt <= y.RetiredAt) && fresh.Select(t => Prefix + "system/" + t.Org).Contains(y.NativeKey)).Select(y => y.NativeKey).ToListAsync(ct)).ToHashSet();
        fresh = [.. fresh.Where(t => !removedAssets.Contains($"{Prefix}asset/{t.Host}") && !removedSystems.Contains($"{Prefix}system/{t.Org}"))];

        // Where each organization's records live, and the endpoints each host already has there: an asset lists all of them.
        var systemKeys = fresh.Select(t => $"{Prefix}system/{t.Org}").Distinct().ToList();
        var homes = (await db.Systems.AsNoTracking().Where(y => y.RetiredAt == null && systemKeys.Contains(y.NativeKey)).OrderBy(y => y.FirstKnownAt).Select(y => new { y.NativeKey, y.SourceInstanceId }).ToListAsync(ct))
            .GroupBy(y => y.NativeKey).ToDictionary(g => g.Key, g => g.First().SourceInstanceId);
        var assetKeys = fresh.Select(t => $"{Prefix}asset/{t.Host}").Distinct().ToList();
        var listed = (await (from a in db.Assets.AsNoTracking()
                             where a.RetiredAt == null && assetKeys.Contains(a.NativeKey)
                             join e in db.Endpoints.AsNoTracking() on a.Id equals e.AssetId
                             where e.RetiredAt == null
                             select new { a.NativeKey, a.SourceInstanceId, e.Port, e.Transport, e.Protocol }).ToListAsync(ct)).ToLookup(e => (e.NativeKey, e.SourceInstanceId));
        foreach (var host in fresh.GroupBy(t => t.Host))
        {
            var (org, inside) = (host.First().Org, host.First().Inside);
            string[] why = [inside
                ? "Added automatically because a computer was seen connecting to it. It was not scanned. Owner and purpose are not known."
                : $"Added automatically because a computer was seen connecting to it. Names ending in {org} are grouped as one outside service; that grouping is read from the name only."];
            var system = $"{Prefix}system/{org}";
            var service = $"{Prefix}service/{org}";
            var asset = $"{Prefix}asset/{host.Key}";
            var home = homes.GetValueOrDefault(system, source.Id);
            var specs = listed[(asset, home)].Select(e => new EndpointSpec(host.Key, e.Port, e.Transport, e.Protocol)).Concat(host.Select(t => new EndpointSpec(t.Host, t.Port, t.Transport, t.Protocol)))
                .DistinctBy(e => (e.Port, e.Transport)).OrderBy(e => e.Port).ThenBy(e => e.Transport, StringComparer.Ordinal).ToList();
            Add(home, new SystemRecord { NativeKey = system, Name = org, SystemClass = inside ? "Seen in traffic" : OutsideClass, Uncertainty = why, SourceRevision = "", RevisionMethod = Method, ContentDigest = "", RowLocator = Row });
            Add(home, new ServiceRecord { NativeKey = service, Name = org, SystemNativeKey = system, Uncertainty = why, SourceRevision = "", RevisionMethod = Method, ContentDigest = "", RowLocator = Row });
            Add(home, new AssetRecord { NativeKey = asset, Name = host.Key, AssetClass = inside ? "server" : "outside service", SystemNativeKey = system, Endpoints = specs, Uncertainty = why, SourceRevision = "", RevisionMethod = Method, ContentDigest = "", RowLocator = Row });
            foreach (var t in host)
            {
                var at = t.Transport == "TCP" ? $"{t.Host}/{t.Port}" : $"{t.Host}/{t.Port}/{t.Transport.ToLowerInvariant()}";
                Add(home, new ServiceSegmentRecord
                {
                    NativeKey = $"{Prefix}segment/{at}",
                    ServiceNativeKey = service,
                    Sequence = t.Transport == "TCP" ? t.Port : t.Port + 100_000,
                    Name = $"Network → {t.Host}:{t.Port}",
                    InitiatorClientGroup = Clients,
                    TargetAssetNativeKey = asset,
                    TargetEndpoint = new EndpointSpec(t.Host, t.Port, t.Transport, t.Protocol),
                    Uncertainty = ["initiator: any client that can reach it. Traffic from one computer does not show who else connects."],
                    SourceRevision = "",
                    RevisionMethod = Method,
                    ContentDigest = "",
                    RowLocator = Row,
                });
            }
        }

        // Named by content, and never sent twice: what its source already holds under the same key and content is left out.
        var found = new List<(SourceInstance, IReadOnlyList<(long, NormalizedRecord)>)>();
        foreach (var (homeId, records) in byHome)
        {
            var home = homeId == source.Id ? source : await db.SourceInstances.FirstAsync(x => x.Id == homeId, ct);
            var stamped = records.Select(r => { var digest = Canonical.Sha256Hex(Encoding.UTF8.GetBytes(Canonical.Serialize(r))); return r with { SourceRevision = digest, ContentDigest = digest }; })
                .DistinctBy(r => (r.NativeKey, r.ContentDigest)).ToList();
            var held = new HashSet<(string, string)>();
            foreach (var batch in stamped.Select(r => r.NativeKey).Distinct().Chunk(500))
                held.UnionWith((await db.SourceRecordRevisions.AsNoTracking().Where(r => r.SourceInstanceId == home.Id && r.SourceEpoch == home.SourceEpoch && batch.Contains(r.NativeKey))
                    .Select(r => new { r.NativeKey, r.ContentDigest }).ToListAsync(ct)).Select(r => (r.NativeKey, r.ContentDigest)));
            var unsent = stamped.Where(r => !held.Contains((r.NativeKey, r.ContentDigest))).Select(r => (-1L, r)).ToList();
            if (unsent.Count > 0) found.Add((home, unsent));
        }
        return found;
    }

    /// <summary>
    /// A device that traffic revealed first and a scan or inventory describes later would be listed twice. The copy made
    /// here steps aside: it is retired with its endpoints and segments, and its connections are handed back to be matched
    /// to the described device, which it names as its successor. True when anything was retired.
    /// </summary>
    public async Task<bool> SupersedeAsync(DateTimeOffset now, CancellationToken ct)
    {
        var mine = await db.Assets.Where(a => a.RetiredAt == null && a.NativeKey.StartsWith(Prefix + "asset/")).ToListAsync(ct);
        if (mine.Count == 0) return false;
        var described = (await KnownAssetsAsync([.. mine.Select(a => a.Name).Distinct()], ct)).GroupBy(a => a.Value).ToDictionary(g => g.Key, g => g.Min(a => a.AssetId));
        var gone = mine.Where(a => described.ContainsKey(a.Name)).ToList();
        if (gone.Count == 0) return false;
        foreach (var a in gone) a.SupersededById = described[a.Name];
        await RetireAsync(gone, now, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Retires discovered assets with their endpoints and segments, and hands their connections back to be matched.</summary>
    private async Task RetireAsync(List<Asset> gone, DateTimeOffset now, CancellationToken ct)
    {
        var assetIds = gone.Select(a => a.Id).ToList();
        var endpoints = await db.Endpoints.Where(e => assetIds.Contains(e.AssetId) && e.RetiredAt == null).ToListAsync(ct);
        var endpointIds = endpoints.Select(e => e.Id).ToList();
        var segments = await db.ServiceSegments.Where(s => s.TargetEndpointId != null && endpointIds.Contains(s.TargetEndpointId.Value) && s.RetiredAt == null).ToListAsync(ct);
        var segmentIds = segments.Select(s => s.Id).ToList();
        foreach (var a in gone) a.RetiredAt = now;
        foreach (var e in endpoints) e.RetiredAt = now;
        foreach (var s in segments) s.RetiredAt = now;
        // A discovered device's system with nothing left in it goes too.
        var systemIds = gone.Where(a => a.SystemId != null).Select(a => a.SystemId!.Value).Distinct().ToList();
        var inUse = await db.Assets.Where(a => a.RetiredAt == null && a.SystemId != null && systemIds.Contains(a.SystemId.Value) && !assetIds.Contains(a.Id)).Select(a => a.SystemId!.Value).Distinct().ToListAsync(ct);
        var empty = systemIds.Except(inUse).ToList();
        // An outside company's system stays: another of its names may turn up, and would need it.
        var retiring = await db.Systems.Where(y => empty.Contains(y.Id) && y.RetiredAt == null && y.SystemClass != OutsideClass).ToListAsync(ct);
        var retiringIds = retiring.Select(y => y.Id).ToList();
        foreach (var y in retiring) y.RetiredAt = now;
        foreach (var v in await db.Services.Where(v => v.SystemId != null && retiringIds.Contains(v.SystemId.Value) && v.RetiredAt == null).ToListAsync(ct)) v.RetiredAt = now;
        foreach (var f in await db.Flows.Where(f => (f.EndpointId != null && endpointIds.Contains(f.EndpointId.Value)) || (f.SegmentId != null && segmentIds.Contains(f.SegmentId.Value))).ToListAsync(ct))
        {
            f.EndpointId = null;
            f.SegmentId = null;
            f.ServiceId = null;
            f.MatchStatus = MatchStatus.Unresolved;
        }
    }

    /// <summary>
    /// A person says something COVE added is wrong or not wanted. One discovered asset, or with <paramref name="whole"/>
    /// everything discovered under its system, is retired and is not added again: a retired discovered record is the
    /// memory of that decision. Records that came from a source of record are never touched here.
    /// </summary>
    public async Task DismissAsync(Guid assetId, bool whole, string reason, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) throw WorkflowException.Invalid("reason_required", "Say why this is removed (500 characters at most).");
        var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == assetId && a.RetiredAt == null, ct) ?? throw WorkflowException.NotFound("Asset");
        if (!asset.NativeKey.StartsWith(Prefix, StringComparison.Ordinal))
            throw WorkflowException.Conflict("not_discovered", "Only something that was added automatically can be removed here. This came from a source, so correct it there.");
        var gone = whole && asset.SystemId is { } systemId
            ? await db.Assets.Where(a => a.SystemId == systemId && a.RetiredAt == null && a.NativeKey.StartsWith(Prefix)).ToListAsync(ct)
            : [asset];
        await RetireAsync(gone, now, ct);
        if (whole && asset.SystemId is { } id)
        {
            foreach (var y in await db.Systems.Where(y => y.Id == id && y.RetiredAt == null && y.NativeKey.StartsWith(Prefix)).ToListAsync(ct)) y.RetiredAt = now;
            foreach (var v in await db.Services.Where(v => v.SystemId == id && v.RetiredAt == null && v.NativeKey.StartsWith(Prefix)).ToListAsync(ct)) v.RetiredAt = now;
        }
        db.AuditEvents.Add(Audit.Event(site, now, "discovery.dismissed", "asset", asset.Id.ToString(), null, new { asset.Name, whole, reason = reason.Trim(), removed = gone.Count }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The connection that described a device was removed, and the copy made here from traffic had stepped aside for it.
    /// The traffic still shows the device, so the copy is active again with everything that was retired together with it.
    /// </summary>
    public async Task RestoreAsync(IReadOnlyCollection<Guid> lostAssetIds, CancellationToken ct)
    {
        foreach (var batch in lostAssetIds.Chunk(500))
            foreach (var a in await db.Assets.Where(a => a.SupersededById != null && batch.Contains(a.SupersededById.Value) && a.NativeKey.StartsWith(Prefix)).ToListAsync(ct))
            {
                var at = a.RetiredAt;
                a.RetiredAt = null;
                a.SupersededById = null;
                foreach (var e in await db.Endpoints.Where(e => e.AssetId == a.Id && e.RetiredAt == at).ToListAsync(ct)) e.RetiredAt = null;
                foreach (var s in await db.ServiceSegments.Where(s => s.TargetAssetId == a.Id && s.RetiredAt == at).ToListAsync(ct)) s.RetiredAt = null;
                foreach (var y in await db.Systems.Where(y => y.Id == a.SystemId && y.RetiredAt == at).ToListAsync(ct)) y.RetiredAt = null;
                foreach (var v in await db.Services.Where(v => v.SystemId == a.SystemId && v.SystemId != null && v.RetiredAt == at).ToListAsync(ct)) v.RetiredAt = null;
            }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Assets that inventory from any source already knows by one of these names or addresses, other than ones made here.
    /// A name that only a second connection gives still leads to the one asset that stands for the device.
    /// </summary>
    public async Task<List<(string Value, Guid AssetId)>> KnownAssetsAsync(IReadOnlyCollection<string> values, CancellationToken ct) =>
        (await (from a in db.AssetAliases.AsNoTracking()
                where values.Contains(a.Value) && a.ValidTo == null && a.Status != "rejected"
                join x in db.Assets.AsNoTracking() on a.AssetId equals x.Id
                where (x.RetiredAt == null || x.SupersededById != null) && !x.NativeKey.StartsWith(Prefix)
                select new { a.Value, AssetId = x.SupersededById ?? x.Id }).Distinct().ToListAsync(ct)).Select(a => (a.Value, a.AssetId)).ToList();
}
