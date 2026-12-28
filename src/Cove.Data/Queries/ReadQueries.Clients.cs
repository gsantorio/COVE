using Cove.Connectors.Readiness;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <param name="Name">Set when inventory knows the machine, or the machine reported the connection itself.</param>
/// <param name="AlsoQuantumSafe">Its newest connection to this server whose key exchange is known was quantum-safe.</param>
public sealed record ClientMachineDto(Guid? AssetId, string? Name, string? Address, int NotQuantumSafe, DateTimeOffset? LastSeenAt, bool AlsoQuantumSafe);
/// <summary>The clients of one server that run the same program in the same release.</summary>
/// <param name="Machines">How many different machines or addresses.</param>
public sealed record ClientProgramDto(string? Program, string? Release, int NotQuantumSafe, DateTimeOffset? LastSeenAt, IReadOnlyList<string> KeyExchanges, string Step, int Machines, IReadOnlyList<ClientMachineDto> Seen);
/// <param name="AcceptedBy">`test`: a current scan found it on offer. `traffic`: a connection in the window used it.</param>
/// <param name="Connections">Every encrypted connection whose handshake did not fail. Null when a log names only those that are not quantum-safe, because a share of them would be wrong.</param>
/// <param name="NotRead">Those of them whose key exchange is not known.</param>
public sealed record ServerClientsDto(string? Hostname, int? Port, string? Protocol, string AcceptedBy, DateTimeOffset? AcceptedAt, int? Connections, int NotQuantumSafe, int NotRead, int Machines, IReadOnlyList<ClientProgramDto> Programs, int MorePrograms);
public sealed record ServiceClientsDto(WindowDto Window, IReadOnlyList<ServerClientsDto> Servers, int MoreServers, bool DetailHidden)
{
    /// <summary>What would happen to the clients of each address if it required more. Every address with encrypted connections is here.</summary>
    public IReadOnlyList<ServerRequirementDto> IfRequired { get; init; } = [];
    public int MoreIfRequired { get; init; }
    /// <summary>Clients beyond the ones seen last that this answer goes through. Their connections are counted and they are not judged.</summary>
    public int ClientsNotJudged { get; init; }
}

public sealed partial class ReadQueries
{
    /// <param name="OneSided">From a log that names only the clients that are not quantum-safe.</param>
    /// <param name="Client">What tells one client from another. Null when nothing does.</param>
    private sealed record Seen(string? Host, int? Port, Guid? EndpointId, bool Ssh, string? Protocol, bool OneSided, string? Client, Guid? Asset, string? Name, string? Address, string? Program, string? Release, string? Exchange, string Kind, int N, DateTimeOffset? Latest)
    {
        public DateTimeOffset? First { get; init; }
        /// <summary>The TLS version by its one name.</summary>
        public string? Version { get; init; }
        /// <summary>The program also when the reader may not see it. To judge by, never to send.</summary>
        public string? RealProgram { get; init; }
        public string? RealRelease { get; init; }
        /// <summary>The computer that reported its own connection, where inventory does not know it.</summary>
        public string? Computer { get; init; }
        /// <summary>The connections of all clients that are too many to go through.</summary>
        public bool Rest { get; init; }
        public bool Safe => Kind == Protection.QuantumSafe;
        public bool Behind => Kind == Protection.NotQuantumSafe;
    }

    private const int MaxClientServers = 50, MaxClientPrograms = 25, MaxClientMachines = 50;
    /// <summary>How many clients of a service are judged, the ones seen last first, and how many different kinds of connection of theirs are read.</summary>
    public const int MaxClients = 2_000, MaxClientRows = 20_000;

    /// <summary>
    /// For each address of a service that accepts quantum-safe key exchange, the clients that connected without it. A server that no test and no
    /// connection shows to accept it is not here: there the work is on the server. Without <paramref name="detail"/> no machine, program or
    /// address of a machine is named.
    /// </summary>
    public async Task<ServiceClientsDto?> ClientsAsync(Guid serviceId, QueryWindow w, bool detail, CancellationToken ct)
    {
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct)) return null;
        var window = new WindowDto(w.From, w.To, w.AsOf);
        string[] encrypted = [Protection.QuantumSafe, Protection.NotQuantumSafe, Protection.Unreadable];
        var plain = Protection.Plain;
        // What tells one client from another, as ClientOf says it below.
        var connections = FlowsInTime(w, serviceId).Where(x => x.Rev.HandshakeCompletion != HandshakeCompletion.Failed && (x.Rev.Protocol == null || !plain.Contains(x.Rev.Protocol)
                || x.Rev.Classification == CryptoClass.Hybrid || x.Rev.Classification == CryptoClass.PostQuantum || x.Rev.Classification == CryptoClass.Classical))
            .Select(x => new
            {
                x.Flow,
                x.Rev,
                Client = EF.Functions.Collate((x.Flow.ClientAssetId != null ? x.Flow.ClientAssetId.ToString()
                    : x.Rev.ObservedRole != ObservedRole.Server && !x.Flow.Computer.StartsWith(LoggedBy.Zeek) && !x.Flow.Computer.StartsWith(LoggedBy.CloudTrail) && !x.Flow.Computer.StartsWith(LoggedBy.Sshd) ? x.Flow.Computer : x.Rev.SourceAddress)!.ToLower(), "C"),
            });
        var clients = await connections.Where(x => x.Client != null).GroupBy(x => x.Client).Select(g => new { g.Key, Last = g.Max(x => x.Rev.ObservedAt) }).OrderByDescending(c => c.Last).ThenBy(c => c.Key).Take(MaxClients + 1).Select(c => c.Key).ToListAsync(ct);
        var all = clients.Count <= MaxClients ? clients.Count : await connections.Where(x => x.Client != null).Select(x => x.Client).Distinct().CountAsync(ct);
        var judged = clients.Take(MaxClients).ToList();
        var rows = await ReadAsync();
        // Clients of very many kinds each: fewer of them, so that the ones judged are judged on everything they did.
        while (rows.Count > MaxClientRows && judged.Count > 1)
        {
            judged = [.. judged.Take(judged.Count / 4)];
            rows = await ReadAsync();
        }
        var whole = judged.Count == all;
        async Task<List<ClientRow>> ReadAsync() => await connections.Where(x => all == judged.Count || x.Client == null || judged.Contains(x.Client))
            .GroupBy(x => new { x.Flow.EndpointId, Host = x.Rev.Sni ?? x.Rev.DestinationAddress, x.Rev.DestinationPort, x.Rev.Protocol, x.Rev.ProtocolVersion, x.Flow.ClientAssetId, x.Rev.SourceAddress, x.Flow.Computer, Inbound = x.Rev.ObservedRole == ObservedRole.Server, x.Rev.ProcessName, x.Flow.ClientRelease, x.Rev.SelectedGroup, x.Rev.SelectedGroupId, x.Rev.CipherSuiteName, x.Rev.Classification })
            .OrderByDescending(g => g.Count()).Select(g => new ClientRow(new(g.Key.EndpointId, g.Key.Host, g.Key.DestinationPort, g.Key.Protocol, g.Key.ProtocolVersion, g.Key.ClientAssetId, g.Key.SourceAddress, g.Key.Computer, g.Key.Inbound, g.Key.ProcessName, g.Key.ClientRelease, g.Key.SelectedGroup, g.Key.SelectedGroupId, g.Key.CipherSuiteName, g.Key.Classification),
                g.Count(), g.Max(x => x.Rev.ObservedAt), g.Min(x => x.Rev.ObservedAt), false)).Take(MaxClientRows + 1).ToListAsync(ct);
        // The others still count as connections, and as proof of what the server accepts.
        if (!whole)
            rows.AddRange(await connections.Where(x => x.Client != null && !judged.Contains(x.Client))
                .GroupBy(x => new { x.Flow.EndpointId, Host = x.Rev.Sni ?? x.Rev.DestinationAddress, x.Rev.DestinationPort, x.Rev.Protocol, x.Rev.ProtocolVersion, OneSided = x.Flow.Computer.StartsWith(LoggedBy.Sshd), x.Rev.Classification })
                .OrderByDescending(g => g.Count()).Select(g => new ClientRow(new(g.Key.EndpointId, g.Key.Host, g.Key.DestinationPort, g.Key.Protocol, g.Key.ProtocolVersion, null, null, g.Key.OneSided ? LoggedBy.Sshd : LoggedBy.Zeek, false, null, null, null, null, null, g.Key.Classification),
                    g.Count(), g.Max(x => x.Rev.ObservedAt), g.Min(x => x.Rev.ObservedAt), true)).Take(MaxClientRows).ToListAsync(ct));
        rows.RemoveAll(r => !encrypted.Contains(Protection.Of(r.Key.Classification, r.Key.Protocol)));
        if (rows.Count == 0) return new(window, [], 0, !detail);
        var notJudged = all - judged.Count;

        var tested = new Dictionary<Guid, EndpointCapabilityDto>();
        var shown = new HashSet<(string, int)>();
        foreach (var e in (await new ScopeQueries(db).CapabilityAsync(w, ct)).Endpoints)
        {
            if (e.Hostname is not null) shown.Add((e.Hostname, e.Port));
            if (e.Status == "offered") foreach (var id in e.EndpointIds) tested[id] = e;
        }
        var endpointIds = rows.Where(r => r.Key.EndpointId != null).Select(r => r.Key.EndpointId!.Value).Distinct().ToList();
        var endpoints = await db.Endpoints.AsNoTracking().Where(e => endpointIds.Contains(e.Id)).Select(e => new { e.Id, e.Hostname, e.Port }).ToDictionaryAsync(e => e.Id, ct);

        // Whoever logged a connection without being its client knows an address. Inventory names it where exactly one machine has it.
        var addresses = rows.Where(r => r.Key.ClientAssetId == null && r.Key.SourceAddress != null).Select(r => r.Key.SourceAddress!.ToLowerInvariant()).Distinct().ToList();
        var owners = await OwnersOfAsync(db, addresses, ct);
        var assetIds = rows.Where(r => r.Key.ClientAssetId != null).Select(r => r.Key.ClientAssetId!.Value).Concat(owners.SelectMany(g => g)).Distinct().ToList();
        var names = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Name }).ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var servers = new List<ServerClientsDto>();
        var seen = rows.Select(r =>
        {
            var k = r.Key;
            var at = k.EndpointId is { } id && endpoints.TryGetValue(id, out var e) ? (Host: e.Hostname ?? k.Host, Port: (int?)e.Port) : (k.Host, Port: k.DestinationPort);
            var (client, asset, computer) = ClientOf(k.ClientAssetId, k.Computer, k.SourceAddress, k.Inbound, owners);
            var program = k.Inbound ? null : k.ProcessName;
            var exchange = AlgorithmRegistry.ClassifyKeyExchange(k.SelectedGroup, k.SelectedGroupId, k.CipherSuiteName);
            return new Seen(at.Host?.ToLowerInvariant(), at.Port, k.EndpointId, k.Protocol == AlgorithmRegistry.Ssh, AlgorithmRegistry.IsTls(k.Protocol) ? "TLS" : k.Protocol,
                k.Computer.StartsWith(LoggedBy.Sshd, StringComparison.OrdinalIgnoreCase), client, asset, asset is { } a ? names.GetValueOrDefault(a) : computer,
                k.SourceAddress, detail ? program : null, detail ? k.ClientRelease : ClientRelease.For(k.ClientRelease, program), exchange.Identity ?? exchange.ParameterSet ?? k.SelectedGroup, Protection.Of(k.Classification, k.Protocol), r.N, r.Latest)
            { First = r.First, Version = AlgorithmRegistry.TlsVersion(k.Protocol, k.ProtocolVersion), RealProgram = program, RealRelease = k.ClientRelease, Computer = computer, Rest = r.Rest };
        }).ToList();
        // The address that clients connect to is on the Systems page of every role. Any other is mostly the name of a machine.
        bool Named(string? host, int? port) => detail || (host is not null && port is { } at && shown.Contains((host, at)));
        foreach (var server in seen.GroupBy(s => (s.Host, s.Port, s.Ssh)))
        {
            var behind = server.Where(s => s.Behind).ToList();
            var test = server.Where(s => s.EndpointId != null).Select(s => tested.GetValueOrDefault(s.EndpointId!.Value)).FirstOrDefault(t => t is not null);
            if (behind.Count == 0 || (test is null && !server.Any(s => s.Safe))) continue;
            var programs = server.Where(s => !s.Rest).GroupBy(s => (s.Program, s.Release)).Where(g => g.Any(s => s.Behind)).Select(g =>
            {
                var machines = g.GroupBy(s => s.Client).Where(m => m.Any(s => s.Behind)).Select(m => new
                {
                    Known = m.Key is not null,
                    Dto = new ClientMachineDto(m.First().Asset, m.First().Name, m.OrderByDescending(s => s.Latest).Select(s => s.Address).FirstOrDefault(a => a is not null), m.Where(s => s.Behind).Sum(s => s.N), m.Where(s => s.Behind).Max(s => s.Latest),
                        m.Any(s => s.Safe) && m.Where(s => s.Safe).Max(s => s.Latest) > m.Where(s => s.Behind).Max(s => s.Latest)),
                }).OrderByDescending(m => m.Known).ThenBy(m => m.Dto.AlsoQuantumSafe).ThenByDescending(m => m.Dto.NotQuantumSafe).ThenBy(m => m.Dto.Name ?? m.Dto.Address, StringComparer.OrdinalIgnoreCase).ToList();
                var release = g.Key.Release?.Split('|', 2);
                // Only a machine that is not itself on the list shows that the version can.
                var othersDo = g.GroupBy(s => s.Client).Any(m => m.Key is not null && m.All(s => s.Safe));
                return new ClientProgramDto(g.Key.Program, g.Key.Release, g.Where(s => s.Behind).Sum(s => s.N), g.Where(s => s.Behind).Max(s => s.Latest),
                    [.. g.Where(s => s.Behind).Select(s => s.Exchange).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
                    ClientStep.For(server.Key.Ssh, g.Key.Program, release?[0], release is [_, var version] && version != "unknown" ? version : null, othersDo, today),
                    machines.Count(m => m.Known), detail ? [.. machines.Take(MaxClientMachines).Select(m => m.Dto)] : []);
            }).OrderByDescending(p => p.Machines).ThenByDescending(p => p.NotQuantumSafe).ThenBy(p => p.Release ?? p.Program, StringComparer.Ordinal).ToList();
            servers.Add(new ServerClientsDto(Named(server.Key.Host, server.Key.Port) ? server.Key.Host : null, server.Key.Port, server.Select(s => s.Protocol).FirstOrDefault(p => p is not null), test is null ? "traffic" : "test",
                test?.LastTestedAt ?? server.Where(s => s.Safe).Max(s => s.Latest), server.Any(s => s.OneSided) ? null : server.Sum(s => s.N), behind.Sum(s => s.N), server.Where(s => s.Kind == Protection.Unreadable).Sum(s => s.N),
                behind.Where(s => s.Client is not null).Select(s => s.Client).Distinct().Count(), [.. programs.Take(MaxClientPrograms)], Math.Max(0, programs.Count - MaxClientPrograms)));
        }
        var ordered = servers.OrderByDescending(s => s.Machines).ThenByDescending(s => s.NotQuantumSafe).ThenBy(s => s.Hostname, StringComparer.Ordinal).ThenBy(s => s.Port).ToList();
        var required = await RequirementsAsync(w, seen, owners, tested, Named, detail, ct);
        return new(window, [.. ordered.Take(MaxClientServers)], Math.Max(0, ordered.Count - MaxClientServers), !detail) { IfRequired = [.. required.Take(MaxClientServers)], MoreIfRequired = Math.Max(0, required.Count - MaxClientServers), ClientsNotJudged = notJudged };
    }

    private sealed record ClientKey(Guid? EndpointId, string? Host, int? DestinationPort, string? Protocol, string? ProtocolVersion, Guid? ClientAssetId, string? SourceAddress, string Computer, bool Inbound, string? ProcessName, string? ClientRelease, string? SelectedGroup, string? SelectedGroupId, string? CipherSuiteName, string Classification);
    private sealed record ClientRow(ClientKey Key, int N, DateTimeOffset? Latest, DateTimeOffset? First, bool Rest);

    /// <summary>Who the client of a connection is: a machine of the inventory, a computer that reported its own outgoing connection, or an address.</summary>
    private static (string? Client, Guid? Asset, string? Computer) ClientOf(Guid? known, string by, string? address, bool inbound, ILookup<string, Guid> owners)
    {
        var asset = known ?? (address is not null && owners[address.ToLowerInvariant()].Take(2).ToList() is [var one] ? one : null);
        var computer = asset is null && !inbound && !LoggedBy.NotTheClient(by) ? by : null;
        return (asset?.ToString() ?? computer?.ToLowerInvariant() ?? address?.ToLowerInvariant(), asset, computer);
    }

    /// <summary>The machines that inventory gives each of these addresses, by address in lower case.</summary>
    internal static async Task<ILookup<string, Guid>> OwnersOfAsync(CoveDbContext db, IReadOnlyCollection<string> addresses, CancellationToken ct) =>
        (await (from a in db.AssetAliases.AsNoTracking()
                where addresses.Contains(a.Value) && a.ValidTo == null && a.Status != "rejected"
                join x in db.Assets.AsNoTracking() on a.AssetId equals x.Id
                where x.RetiredAt == null || x.SupersededById != null
                select new { a.Value, Id = x.SupersededById ?? x.Id }).Distinct().ToListAsync(ct)).ToLookup(a => a.Value, a => a.Id);
}
