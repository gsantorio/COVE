using System.Text.Json;
using Cove.Connectors.TlsScan;
using Cove.Connectors.TlsTools;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// One real thing is counted once, however many connections describe it. Where two connections hold the same system,
/// service, server, server address or segment, the row that was here first stands for it and the others step aside, the
/// way a copy found in traffic steps aside for a described device. Nothing is merged or lost: each connection keeps its
/// own rows, and when the row that stood for the thing goes, the next one counts again.
/// The answer is worked out from the rows alone, so it is the same whatever order the connections delivered in,
/// apart from which row stands for the thing. Two rows of one connection are never taken for one thing.
/// </summary>
public sealed class IdentityReconciler(CoveDbContext db, ISiteContext site, RecordPublisher publisher)
{
    /// <summary>The question asked when two records may be one thing and COVE cannot tell.</summary>
    public const string SameAsset = "sameAsset";
    public const string SameSystem = "sameSystem";

    private class Node
    {
        public Guid Id;
        public Guid Source;
        public string Kind = "";
        public string Key = "";
        public string Name = "";
        public DateTimeOffset Known;
        public Guid? Was;
        public Node? Into;
        public HashSet<Guid> Sources = [];
        public bool Scan => Kind is TlsScanAdapter.Kind or TlsToolAdapter.Kind;
        public Node Root { get { var n = this; while (n.Into is { } next) n = next; return n; } }
        public string DecisionKey(string subject) => $"{subject}:{Source:N}:{Key}";
        /// <summary>A key that is unique everywhere, as a ServiceNow sys_id is. A short number is not.</summary>
        public bool StrongKey => Guid.TryParse(Key, out _);
        public bool SameKey(Node other) => Kind == other.Kind && string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);
        public bool SameName(Node other) => string.Equals(Name.Trim(), other.Name.Trim(), StringComparison.OrdinalIgnoreCase);

        public virtual void Absorb(Node twin)
        {
            twin.Into = this;
            Sources.UnionWith(twin.Sources);
        }
    }

    private sealed class AssetNode : Node
    {
        public Guid? SystemId;
        public HashSet<string> Hosts = [];
        public HashSet<string> Short = [];
        public HashSet<string> Addresses = [];

        public override void Absorb(Node twin)
        {
            base.Absorb(twin);
            var t = (AssetNode)twin;
            Hosts.UnionWith(t.Hosts); Short.UnionWith(t.Short); Addresses.UnionWith(t.Addresses);
        }

        public bool SharesName(AssetNode other) => Hosts.Overlaps(other.Hosts) || (Short.Overlaps(other.Short) && (Hosts.Count == 0 || other.Hosts.Count == 0));
    }

    private sealed class ServiceNode : Node { public Guid? SystemId; }
    private sealed class EndpointNode : Node { public Guid AssetId; public string? Host; public int Port; public string Transport = ""; }
    private sealed class SegmentNode : Node { public Guid? ServiceId; public Guid? InitiatorId; public string? Group; public Guid? TargetId; public Guid? EndpointId; public string? Host; public int Port; public string Transport = ""; }
    private sealed class DeploymentNode : Node { public Guid? AssetId; public string Release = ""; public string Processes = ""; }

    /// <param name="FlowIds">Connections that pointed at something that no longer stands for itself, and have to be matched again.</param>
    public sealed record Outcome(HashSet<Guid> FlowIds, bool Changed);

    private sealed record Question(string Subject, string Aspect, Guid Id, string Reason, string Candidates);

    /// <summary>
    /// One publication, removal or decision at a time in a site. Two connections that deliver the same things at once would
    /// otherwise each publish without seeing the other's rows. Taken first in the caller's transaction and held to its end.
    /// </summary>
    public Task LockAsync(CancellationToken ct) => db.LockInventoryAsync(site.SiteId, TimeSpan.FromMinutes(5), "Another import of this site is still being published.", ct);

    public async Task<Outcome> ReconcileAsync(DateTimeOffset now, CancellationToken ct)
    {
        var kinds = await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null).ToDictionaryAsync(s => s.Id, s => s.AdapterKind, ct);
        var names = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        const string Made = TrafficDiscovery.Prefix;
        var nothing = new Outcome([], false);

        // Rows a connection still holds, whether they count or another connection's row stands for them. What COVE added
        // from traffic has its own rule for stepping aside, so it is left out here.
        var holding = await db.Assets.Where(a => (a.RetiredAt == null || a.SupersededById != null) && !a.NativeKey.StartsWith(Made)).Select(a => a.SourceInstanceId)
            .Union(db.Systems.Where(a => (a.RetiredAt == null || a.SupersededById != null) && !a.NativeKey.StartsWith(Made)).Select(a => a.SourceInstanceId))
            .Union(db.Services.Where(a => (a.RetiredAt == null || a.SupersededById != null) && !a.NativeKey.StartsWith(Made)).Select(a => a.SourceInstanceId)).ToListAsync(ct);
        if (holding.Count < 2 && !await db.Assets.AnyAsync(a => a.SupersededById != null && !a.NativeKey.StartsWith(Made), ct) && !await db.Systems.AnyAsync(a => a.SupersededById != null, ct)
            && !await db.Services.AnyAsync(a => a.SupersededById != null, ct))
        {
            await AskAsync([], now, ct);
            return nothing;
        }
        // Each connection's rows refer to each other by its own keys first; the references are then led to what counts.
        foreach (var id in holding) await publisher.LinkInventoryAsync(id, ct);

        T Fill<T>(T n) where T : Node { n.Kind = kinds.GetValueOrDefault(n.Source, ""); n.Sources = [n.Source]; return n; }
        // A scan or an inventory describes a thing; an inventory says more, so its row stands for the thing.
        static List<T> Ranked<T>(IEnumerable<T> rows) where T : Node => [.. rows.OrderBy(n => n.Scan).ThenBy(n => n.Known).ThenBy(n => n.Id)];

        var systems = Ranked((await db.Systems.AsNoTracking().Where(x => (x.RetiredAt == null || x.SupersededById != null) && !x.NativeKey.StartsWith(Made))
            .Select(x => new Node { Id = x.Id, Source = x.SourceInstanceId, Key = x.NativeKey, Name = x.Name, Known = x.FirstKnownAt, Was = x.SupersededById }).ToListAsync(ct)).Select(Fill));
        var services = Ranked((await db.Services.AsNoTracking().Where(x => (x.RetiredAt == null || x.SupersededById != null) && !x.NativeKey.StartsWith(Made))
            .Select(x => new ServiceNode { Id = x.Id, Source = x.SourceInstanceId, Key = x.NativeKey, Name = x.Name, Known = x.FirstKnownAt, Was = x.SupersededById, SystemId = x.SystemId }).ToListAsync(ct)).Select(Fill));
        var assets = Ranked((await db.Assets.AsNoTracking().Where(x => (x.RetiredAt == null || x.SupersededById != null) && !x.NativeKey.StartsWith(Made))
            .Select(x => new AssetNode { Id = x.Id, Source = x.SourceInstanceId, Key = x.NativeKey, Name = x.Name, Known = x.FirstKnownAt, Was = x.SupersededById, SystemId = x.SystemId }).ToListAsync(ct)).Select(Fill));
        var segments = Ranked((await db.ServiceSegments.AsNoTracking().Where(x => (x.RetiredAt == null || x.SupersededById != null) && !x.NativeKey.StartsWith(Made))
            .Select(x => new SegmentNode { Id = x.Id, Source = x.SourceInstanceId, Key = x.NativeKey, Name = x.Name, Known = x.FirstKnownAt, Was = x.SupersededById, ServiceId = x.ServiceId, InitiatorId = x.InitiatorAssetId, Group = x.InitiatorClientGroup, TargetId = x.TargetAssetId, EndpointId = x.TargetEndpointId, Host = x.TargetHostname, Port = x.TargetPort, Transport = x.TargetTransport }).ToListAsync(ct)).Select(Fill));
        var deployments = Ranked((await db.Deployments.AsNoTracking().Where(x => x.RetiredAt == null || x.SupersededById != null)
            .Select(x => new DeploymentNode { Id = x.Id, Source = x.SourceInstanceId, Key = x.NativeKey, Name = x.Product, Known = x.FirstKnownAt, Was = x.SupersededById, AssetId = x.AssetId, Release = x.Release ?? "", Processes = x.ProcessNames ?? "" }).ToListAsync(ct)).Select(Fill));
        var assetById = assets.ToDictionary(a => a.Id);
        var systemById = systems.ToDictionary(a => a.Id);
        var serviceById = services.ToDictionary(a => a.Id);
        var endpoints = Ranked((await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null || e.SupersededById != null)
            .Select(e => new EndpointNode { Id = e.Id, AssetId = e.AssetId, Host = e.Hostname, Port = e.Port, Transport = e.Transport, Known = e.FirstKnownAt, Was = e.SupersededById }).ToListAsync(ct))
            .Where(e => assetById.ContainsKey(e.AssetId)).Select(e => { e.Source = assetById[e.AssetId].Source; return Fill(e); }));
        var endpointById = endpoints.ToDictionary(e => e.Id);
        foreach (var alias in await db.AssetAliases.AsNoTracking().Where(a => a.ValidTo == null && a.Status != "rejected").Select(a => new { a.AssetId, a.AliasKind, a.Value }).ToListAsync(ct))
        {
            if (!assetById.TryGetValue(alias.AssetId, out var a)) continue;
            if (alias.AliasKind == "address") a.Addresses.Add(alias.Value);
            else if (System.Net.IPAddress.TryParse(alias.Value, out _)) continue;
            else if (alias.Value.Contains('.')) a.Hosts.Add(alias.Value);
            else a.Short.Add(alias.Value);
        }

        var decided = (await db.MatchDecisions.AsNoTracking().Where(d => (d.Aspect == SameAsset || d.Aspect == SameSystem) && d.SupersededAt == null && d.Decision != "reverse").ToListAsync(ct)).ToDictionary(d => d.SubjectKey);
        var questions = new List<Question>();
        string Of(Node n) => names.GetValueOrDefault(n.Source, "another connection");

        // ---------- Servers and other machines ----------
        var byKey = new Dictionary<(string, string), List<AssetNode>>();
        var byWord = new Dictionary<string, List<AssetNode>>(StringComparer.Ordinal);
        void Index(AssetNode root, AssetNode from)
        {
            void Put<TKey>(Dictionary<TKey, List<AssetNode>> map, TKey key) where TKey : notnull { if (!map.TryGetValue(key, out var l)) map[key] = l = []; if (!l.Contains(root)) l.Add(root); }
            Put(byKey, (from.Kind, from.Key.ToLowerInvariant()));
            foreach (var w in from.Hosts.Concat(from.Short).Concat(from.Addresses)) Put(byWord, w);
        }
        foreach (var a in assets)
        {
            var decision = decided.GetValueOrDefault(a.DecisionKey("asset"));
            AssetNode? same = null;
            if (decision?.Decision == "confirm" && decision.ChosenAssetId is { } chosen && assetById.TryGetValue(chosen, out var picked) && !picked.Root.Sources.Contains(a.Source)) same = (AssetNode)picked.Root;
            if (decision is null || (decision.Decision == "confirm" && same is null))
            {
                var near = (byKey.GetValueOrDefault((a.Kind, a.Key.ToLowerInvariant())) ?? []).Concat(a.Hosts.Concat(a.Short).Concat(a.Addresses).SelectMany(w => byWord.GetValueOrDefault(w) ?? []))
                    .Distinct().Where(c => !c.Sources.Contains(a.Source)).ToList();
                var sure = near.Where(c => Certain(a, c)).ToList();
                if (sure.Count > 1 && sure.Where(c => a.SameKey(c) || (a.SharesName(c) && a.Addresses.Overlaps(c.Addresses))).ToList() is { Count: 1 } best) sure = best;
                if (sure.Count == 1) same = sure[0];
                else if ((sure.Count > 1 ? sure : [.. near.Where(a.SharesName)]) is { Count: > 0 } unsure)
                    questions.Add(new Question("asset", SameAsset, a.Id, unsure.Count > 1 ? "This record fits more than one record of another connection. Until someone decides, each is counted on its own."
                        : "Another connection has a record with the same name, but the addresses do not agree or are not known. Until someone decides, both are counted.",
                        JsonSerializer.Serialize(unsure.OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Id).Select(c => new { assetId = c.Id, name = $"{c.Name} ({string.Join(", ", c.Addresses.Order(StringComparer.Ordinal).DefaultIfEmpty("no address"))}) from {Of(c)}" }), Canonical.Json)));
            }
            same?.Absorb(a);
            Index(same ?? a, a);
        }

        // ---------- Systems ----------
        var holds = assets.Where(a => a.SystemId is { } s && systemById.ContainsKey(s)).ToLookup(a => a.SystemId!.Value);
        var systemsByKey = new Dictionary<(string, string), List<Node>>();
        var systemsByName = new Dictionary<string, List<Node>>(StringComparer.OrdinalIgnoreCase);
        var inside = systems.ToDictionary(s => s, s => holds[s.Id].Select(a => a.Root).ToHashSet());
        foreach (var s in systems)
        {
            var decision = decided.GetValueOrDefault(s.DecisionKey("system"));
            Node? same = null;
            if (decision?.Decision == "confirm" && decision.ChosenAssetId is { } chosen && systemById.TryGetValue(chosen, out var picked) && !picked.Root.Sources.Contains(s.Source)) same = picked.Root;
            if (decision is null || (decision.Decision == "confirm" && same is null))
            {
                var keyed = (systemsByKey.GetValueOrDefault((s.Kind, s.Key.ToLowerInvariant())) ?? []).Where(c => !c.Sources.Contains(s.Source)).ToList();
                same = keyed.FirstOrDefault(c => s.StrongKey || s.Scan || s.SameName(c));
                // What a scan calls a system is one machine. When that machine belongs to a described system, so does this.
                if (same is null && s.Scan && inside[s].Count > 0 && holds[s.Id].All(a => a.Into is not null))
                    same = inside[s].OfType<AssetNode>().Select(a => a.SystemId is { } id ? systemById.GetValueOrDefault(id)?.Root : null).FirstOrDefault(c => c is not null && c != s);
                if (same is null && !s.Scan)
                {
                    var named = (systemsByName.GetValueOrDefault(s.Name.Trim()) ?? []).Where(c => !c.Sources.Contains(s.Source)).ToList();
                    var sure = named.Where(c => inside[c].Overlaps(inside[s])).ToList();
                    if (sure.Count == 1) same = sure[0];
                    else if (named.Count > 0)
                        questions.Add(new Question("system", SameSystem, s.Id, "Another connection has a system with the same name, and no server in common shows whether they are one. Until someone decides, both are counted.",
                            JsonSerializer.Serialize(named.OrderBy(c => c.Id).Select(c => new { assetId = c.Id, name = $"{c.Name} from {Of(c)}" }), Canonical.Json)));
                }
            }
            if (same is not null) { same.Absorb(s); inside[same].UnionWith(inside[s]); }
            void Put<TKey>(Dictionary<TKey, List<Node>> map, TKey key) where TKey : notnull { if (!map.TryGetValue(key, out var l)) map[key] = l = []; if (!l.Contains(same ?? s)) l.Add(same ?? s); }
            Put(systemsByKey, (s.Kind, s.Key.ToLowerInvariant()));
            if (!s.Scan) Put(systemsByName, s.Name.Trim());
        }

        // ---------- Services ----------
        Node? SystemOf(ServiceNode v) => v.SystemId is { } id ? systemById.GetValueOrDefault(id)?.Root : null;
        var servicesByKey = new Dictionary<(string, string), List<ServiceNode>>();
        var servicesIn = new Dictionary<Node, List<ServiceNode>>();
        foreach (var v in services)
        {
            var home = SystemOf(v);
            var there = home is null ? [] : servicesIn.GetValueOrDefault(home) ?? [];
            var same = (servicesByKey.GetValueOrDefault((v.Kind, v.Key.ToLowerInvariant())) ?? []).FirstOrDefault(c => !c.Sources.Contains(v.Source) && (v.StrongKey || v.Scan || v.SameName(c)))
                ?? there.FirstOrDefault(c => !c.Sources.Contains(v.Source) && v.SameName(c));
            // A scan finds a machine, not what it is for. When the system has one service, the machine serves that one.
            if (same is null && v.Scan && there.Count == 1) same = there[0];
            if (same is not null) same.Absorb(v);
            else if (home is not null) { if (!servicesIn.TryGetValue(home, out var l)) servicesIn[home] = l = []; l.Add(v); }
            var key = (v.Kind, v.Key.ToLowerInvariant());
            if (!servicesByKey.TryGetValue(key, out var k)) servicesByKey[key] = k = [];
            k.Add((ServiceNode)v.Root);
        }

        // ---------- Server addresses ----------
        var serving = new Dictionary<(Node Asset, int Port, string Transport), List<EndpointNode>>();
        foreach (var e in endpoints.OrderBy(e => e.Scan).ThenBy(e => assetById[e.AssetId].Into is not null).ThenBy(e => e.Known).ThenBy(e => e.Id))
        {
            var owner = (AssetNode)assetById[e.AssetId].Root;
            var at = (owner, e.Port, e.Transport);
            if (!serving.TryGetValue(at, out var there)) serving[at] = there = [];
            var others = there.Where(c => c.AssetId != e.AssetId).ToList();
            var same = others.FirstOrDefault(c => c.Host == e.Host);
            // A scan names the port by the machine's own name or address; an inventory by the name clients use. One port, one server address.
            if (same is null && e.Scan && others.Count == 1 && (e.Host is null || owner.Addresses.Contains(e.Host) || owner.Hosts.Contains(e.Host) || owner.Short.Contains(e.Host))) same = others[0];
            if (same is null) there.Add(e); else same.Absorb(e);
        }

        // ---------- Segments and installed software ----------
        Guid? Counted<T>(Dictionary<Guid, T> rows, Guid? id) where T : Node => id is { } x && rows.TryGetValue(x, out var n) ? n.Root.Id : id;
        var paths = new Dictionary<object, List<Node>>();
        void Pair(Node n, object signature)
        {
            if (!paths.TryGetValue(signature, out var there)) paths[signature] = there = [];
            if (there.FirstOrDefault(c => !c.Sources.Contains(n.Source)) is { } same) same.Absorb(n); else there.Add(n);
        }
        var clientFacing = new Dictionary<Guid, SegmentNode>();
        foreach (var g in segments)
        {
            var target = Counted(endpointById, g.EndpointId);
            if (g.Scan && target is { } address && clientFacing.TryGetValue(address, out var described)) { described.Absorb(g); continue; }
            Pair(g, (Counted(serviceById, g.ServiceId), Counted(assetById, g.InitiatorId), g.Group, Counted(assetById, g.TargetId), target, target is null ? g.Host : null, g.Port, g.Transport));
            if (!g.Scan && g.Into is null && g.Group is not null && target is { } t) clientFacing.TryAdd(t, g);
        }
        // A scan's own service with nothing left in it: every address it had is part of a described service.
        var partsOf = segments.Where(g => g.ServiceId is { } id && serviceById.ContainsKey(id)).ToLookup(g => serviceById[g.ServiceId!.Value].Root);
        foreach (var v in services.Where(v => v.Scan && v.Into is null))
        {
            var mine = partsOf[v].ToList();
            if (mine.Count > 0 && mine.All(g => g.Root is SegmentNode { Scan: false }) && ((SegmentNode)mine[0].Root).ServiceId is { } into && serviceById.TryGetValue(into, out var stand) && stand.Root != v) stand.Root.Absorb(v);
        }
        foreach (var d in deployments)
            Pair(d, ("software", Counted(assetById, d.AssetId), d.Name.ToLowerInvariant(), d.Release.ToLowerInvariant(), d.Processes));

        // ---------- What changed ----------
        var moved = new Dictionary<Guid, Guid>();
        var changed = 0;
        async Task ApplyAsync<T>(IEnumerable<Node> nodes, DbSet<T> set, Func<T, Guid> idOf, Action<T, Guid?> write) where T : class
        {
            var list = nodes.ToList();
            var held = list.ToDictionary(n => n.Id);
            var different = list.Where(n => n.Was != (n.Into is null ? null : n.Root.Id)).ToList();
            foreach (var n in different)
            {
                if (n.Into is not null) moved[n.Id] = n.Root.Id;
                // The row that stood for this one is no longer held by its connection: what was decided about it follows.
                else if (n.Was is { } gone && !held.ContainsKey(gone)) moved.TryAdd(gone, n.Id);
                else if (n.Was is { } first && held[first].Root == n) moved.TryAdd(first, n.Id);
            }
            changed += different.Count;
            foreach (var batch in different.Chunk(500))
            {
                var ids = batch.Select(n => n.Id).ToList();
                foreach (var row in await set.Where(e => ids.Contains(EF.Property<Guid>(e, "Id"))).ToListAsync(ct)) write(row, held[idOf(row)] is { Into: not null } twin ? twin.Root.Id : null);
                await db.SaveChangesAsync(ct);
            }
        }
        void Native(NativeEntity e, Guid? into) { e.SupersededById = into; e.RetiredAt = into is null ? null : e.RetiredAt ?? now; }
        await ApplyAsync(systems, db.Systems, e => e.Id, Native);
        await ApplyAsync(services, db.Services, e => e.Id, Native);
        await ApplyAsync(assets, db.Assets, e => e.Id, Native);
        await ApplyAsync(segments, db.ServiceSegments, e => e.Id, Native);
        await ApplyAsync(deployments, db.Deployments, e => e.Id, Native);
        await ApplyAsync(endpoints, db.Endpoints, e => e.Id, (e, into) => { e.SupersededById = into; e.RetiredAt = into is null ? null : e.RetiredAt ?? now; });

        // References lead to the row that counts. Set-based, parameterless and confined by row-level security to the site in scope.
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "Assets" AS a SET "SystemId" = t."SystemId" FROM "Assets" AS t WHERE t."SiteId" = a."SiteId" AND t."SupersededById" = a."Id" AND a."SystemId" IS NULL AND t."SystemId" IS NOT NULL AND t."NativeKey" NOT LIKE 'discovered/%';
            UPDATE "Services" AS s SET "SystemId" = y."SupersededById" FROM "Systems" AS y WHERE y."SiteId" = s."SiteId" AND y."Id" = s."SystemId" AND y."SupersededById" IS NOT NULL;
            UPDATE "Assets" AS a SET "SystemId" = y."SupersededById" FROM "Systems" AS y WHERE y."SiteId" = a."SiteId" AND y."Id" = a."SystemId" AND y."SupersededById" IS NOT NULL;
            UPDATE "Deployments" AS d SET "AssetId" = a."SupersededById" FROM "Assets" AS a WHERE a."SiteId" = d."SiteId" AND a."Id" = d."AssetId" AND a."SupersededById" IS NOT NULL;
            UPDATE "ServiceSegments" AS g SET "ServiceId" = s."SupersededById" FROM "Services" AS s WHERE s."SiteId" = g."SiteId" AND s."Id" = g."ServiceId" AND s."SupersededById" IS NOT NULL;
            UPDATE "ServiceSegments" AS g SET "InitiatorAssetId" = a."SupersededById" FROM "Assets" AS a WHERE a."SiteId" = g."SiteId" AND a."Id" = g."InitiatorAssetId" AND a."SupersededById" IS NOT NULL;
            UPDATE "ServiceSegments" AS g SET "TargetAssetId" = a."SupersededById" FROM "Assets" AS a WHERE a."SiteId" = g."SiteId" AND a."Id" = g."TargetAssetId" AND a."SupersededById" IS NOT NULL AND g."NativeKey" NOT LIKE 'discovered/%';
            UPDATE "ServiceSegments" AS g SET "TargetEndpointId" = e."SupersededById" FROM "Endpoints" AS e WHERE e."SiteId" = g."SiteId" AND e."Id" = g."TargetEndpointId" AND e."SupersededById" IS NOT NULL;
            UPDATE "BomDocuments" AS b SET "DeploymentId" = d."SupersededById" FROM "Deployments" AS d WHERE d."SiteId" = b."SiteId" AND d."Id" = b."DeploymentId" AND d."SupersededById" IS NOT NULL;
            """, ct);
        await AskAsync(questions, now, ct);
        if (changed == 0) return nothing;
        await FollowAsync(moved, ct);
        return new Outcome(await ReleaseAsync(moved.Keys, ct), true);
    }

    /// <summary>Whether two records are one machine beyond doubt.</summary>
    private static bool Certain(AssetNode a, AssetNode b)
    {
        var name = a.SharesName(b);
        var address = a.Addresses.Overlaps(b.Addresses);
        if (a.SameKey(b) && (a.StrongKey || name || address)) return true;
        if (name && address) return true;
        // A scan reached the machine at that address, so the record that holds the address describes it.
        if ((a.Scan || b.Scan) && address) return true;
        // A full name is one machine's name. Without it, or when the addresses disagree, a name alone settles nothing.
        return a.Hosts.Overlaps(b.Hosts) && (a.Addresses.Count == 0 || b.Addresses.Count == 0);
    }

    /// <summary>Decisions people made about a row go with the thing it describes: findings, exclusions, plans and named owners.</summary>
    private async Task FollowAsync(Dictionary<Guid, Guid> moved, CancellationToken ct)
    {
        var services = await db.ServiceSegments.AsNoTracking().Select(s => new { s.Id, s.ServiceId }).ToDictionaryAsync(s => s.Id, s => s.ServiceId, ct);
        var findings = await db.Findings.ToListAsync(ct);
        var keys = findings.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var f in findings)
        {
            if (f.SegmentId is { } segment && moved.TryGetValue(segment, out var to))
            {
                var key = f.Key.Replace(segment.ToString("N"), to.ToString("N"), StringComparison.Ordinal);
                // The other segment already has a finding for the same rule: that one goes on, this one stays as it was.
                if (!keys.Add(key)) continue;
                keys.Remove(f.Key);
                f.Key = key;
                f.SegmentId = to;
                f.ServiceId = services.GetValueOrDefault(to) ?? f.ServiceId;
            }
            if (f.ServiceId is { } service && moved.TryGetValue(service, out var next)) f.ServiceId = next;
        }
        foreach (var e in await db.ScopeExclusions.ToListAsync(ct)) if (moved.TryGetValue(e.SystemId, out var to)) e.SystemId = to;
        // A goal keeps the systems it was made for. One that already holds the other record gives this one up.
        var chosen = await db.GoalSystems.ToListAsync(ct);
        var goals = new HashSet<Guid>();
        foreach (var g in chosen.ToList())
        {
            if (!moved.TryGetValue(g.SystemId, out var to)) continue;
            goals.Add(g.GoalId);
            if (chosen.Any(o => o.GoalId == g.GoalId && o.SystemId == to)) { chosen.Remove(g); db.GoalSystems.Remove(g); }
            else g.SystemId = to;
        }
        // A form that was opened before still names the old record, so it has to be read again.
        foreach (var goal in await db.Goals.Where(g => goals.Contains(g.Id)).ToListAsync(ct)) db.Entry(goal).Property(g => g.Name).IsModified = true;
        foreach (var m in await db.Milestones.Where(m => m.ServiceId != null).ToListAsync(ct)) if (moved.TryGetValue(m.ServiceId!.Value, out var to)) m.ServiceId = to;
        foreach (var b in await db.BudgetLines.Where(b => b.ServiceId != null).ToListAsync(ct)) if (moved.TryGetValue(b.ServiceId!.Value, out var to)) b.ServiceId = to;
        var consumers = await db.UpgradeConsumers.ToListAsync(ct);
        foreach (var c in consumers)
            if (moved.TryGetValue(c.ServiceId, out var to) && !consumers.Any(o => o.UpgradeId == c.UpgradeId && o.ServiceId == to)) c.ServiceId = to;
        var scopes = await db.ObligationScopes.ToListAsync(ct);
        foreach (var o in scopes)
            if (moved.TryGetValue(o.SubjectId, out var to) && !scopes.Any(x => x.ObligationKey == o.ObligationKey && x.SubjectKind == o.SubjectKind && x.SubjectId == to)) o.SubjectId = to;
        // The owner an inventory states stays with that inventory's own record; responsibilities people assigned move.
        foreach (var o in await db.OwnerAssignments.Where(o => o.Responsibility != "service" && o.EffectiveTo == null).ToListAsync(ct)) if (moved.TryGetValue(o.SubjectId, out var to)) o.SubjectId = to;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Lets go of rows that no longer stand for themselves: scan results are tied again, and the flows that pointed at them are returned to be matched again.</summary>
    public async Task<HashSet<Guid>> ReleaseAsync(IEnumerable<Guid> rows, CancellationToken ct)
    {
        var flows = new HashSet<Guid>();
        foreach (var batch in rows.Chunk(1000))
        {
            flows.UnionWith(await db.Flows.Where(f => (f.ClientAssetId != null && batch.Contains(f.ClientAssetId.Value)) || (f.EndpointId != null && batch.Contains(f.EndpointId.Value))
                || (f.SegmentId != null && batch.Contains(f.SegmentId.Value)) || (f.ServiceId != null && batch.Contains(f.ServiceId.Value))).Select(f => f.Id).ToListAsync(ct));
            await db.ScanResults.Where(s => (s.AssetId != null && batch.Contains(s.AssetId.Value)) || (s.EndpointId != null && batch.Contains(s.EndpointId.Value)))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.AssetId, (Guid?)null).SetProperty(s => s.EndpointId, (Guid?)null).SetProperty(s => s.MatchStatus, MatchStatus.Unresolved), ct);
        }
        return flows;
    }

    /// <summary>Keeps exactly the questions that are still open. An answer someone gave is never touched here.</summary>
    private async Task AskAsync(List<Question> questions, DateTimeOffset now, CancellationToken ct)
    {
        var existing = await db.MatchCandidates.Where(m => m.SubjectKind == "asset" || m.SubjectKind == "system").ToListAsync(ct);
        foreach (var stale in existing.Where(m => m.Status == "open" && !questions.Any(q => q.Id == m.SubjectId))) db.MatchCandidates.Remove(stale);
        var known = existing.ToDictionary(m => m.SubjectId);
        foreach (var q in questions)
        {
            if (!known.TryGetValue(q.Id, out var c)) db.MatchCandidates.Add(c = new MatchCandidate { SubjectKind = q.Subject, SubjectId = q.Id, Aspect = q.Aspect, Status = "open", ReasonsJson = "[]", CreatedAt = now });
            c.Status = "open";
            c.ReasonsJson = JsonSerializer.Serialize(new[] { q.Reason }, Canonical.Json);
            c.CandidatesJson = q.Candidates;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The key a decision about one inventory record is kept under: its connection and its own key, so it holds after a new import.</summary>
    public static string DecisionKey(string subject, NativeEntity row) => $"{subject}:{row.SourceInstanceId:N}:{row.NativeKey}";
}
