using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record SeenMachineDto(Guid? AssetId, string? Name, string? Address, DateTimeOffset? LastSeenAt);
/// <summary>Clients with the same program, release and answer. A client is one program on one machine or address.</summary>
/// <param name="Verdict">`keep`, `lose` or `notKnown`.</param>
public sealed record RequirementClientsDto(string Verdict, string Reason, string? Program, string? Release, int Clients, IReadOnlyList<SeenMachineDto> Seen);
/// <param name="Unnamed">Connections that name no client, so they are in none of the three counts.</param>
/// <param name="MoreGroups">Groups left out of <paramref name="Groups"/>. The counts include them.</param>
public sealed record RequirementDto(int Keep, int Lose, int NotKnown, int Unnamed, IReadOnlyList<RequirementClientsDto> Groups, int MoreGroups);
/// <summary>What the connections seen say about one server, if it required one of two things. A reading of what was seen, never a promise.</summary>
/// <param name="Accepts">A current test or a connection in the window shows that it accepts quantum-safe key exchange.</param>
/// <param name="OneSided">A log that names only clients without quantum-safe key exchange is part of it, so clients that would keep the connection are missing.</param>
/// <param name="Tls13">Null for SSH, which has no such version.</param>
public sealed record ServerRequirementDto(string? Hostname, int? Port, string? Protocol, bool Accepts, bool OneSided, RequirementDto QuantumSafe, RequirementDto? Tls13);

public static class RequirementVerdict
{
    public const string Keep = "keep";
    public const string Lose = "lose";
    public const string NotKnown = "notKnown";
    internal static int Rank(string verdict) => verdict switch { Lose => 0, NotKnown => 1, _ => 2 };
}

/// <summary>The rules, apart from the database.</summary>
public static class IfRequired
{
    /// <param name="Version">The TLS version by its one name. Null for SSH and when it was not recorded.</param>
    public sealed record Connection(bool QuantumSafe, string? Version, DateTimeOffset? LastSeenAt)
    {
        // Only TLS 1.3 can carry a quantum-safe key exchange, so one that did was TLS 1.3.
        internal bool Meets(bool tls13) => QuantumSafe || (tls13 && Version == "TLS 1.3");
        internal bool Older => !QuantumSafe && Version is not null && Version != "TLS 1.3";
    }

    /// <param name="tls13">Judge "requires TLS 1.3". Otherwise "requires quantum-safe key exchange".</param>
    /// <param name="here">What one client did at this server.</param>
    /// <param name="programKnown">Without a program, two kinds of connection from one machine can be two programs.</param>
    /// <param name="elsewhere">The same program on the same machine met it with another server in the window.</param>
    /// <param name="speaks13Since">The first moment the server is known to accept TLS 1.3. Null when nothing shows it.</param>
    public static (string Verdict, string Reason) Judge(bool tls13, IReadOnlyCollection<Connection> here, bool programKnown, bool elsewhere, DateTimeOffset? speaks13Since)
    {
        var what = tls13 ? "TLS 1.3" : "quantum-safe key exchange";
        if (here.All(c => c.Meets(tls13))) return (RequirementVerdict.Keep, $"Used {what} every time.");
        var met = here.Where(c => c.Meets(tls13)).ToList();
        // A server that speaks TLS 1.3 picks it whenever the client offers it. An older version there means the client did not.
        var could = here.Where(c => c.Older && c.LastSeenAt >= speaks13Since).ToList();
        if (met.Count > 0)
        {
            if (!programKnown) return (RequirementVerdict.NotKnown, $"This machine connected with and without {what}, and the programs are not known.");
            return could.Exists(c => !(c.LastSeenAt < met.Max(m => m.LastSeenAt)))
                ? (RequirementVerdict.NotKnown, "Its newest connection used an older TLS version than earlier ones.")
                : (RequirementVerdict.Keep, $"Also used {what} here.");
        }
        if (programKnown && elsewhere)
            return could.Count > 0 ? (RequirementVerdict.NotKnown, $"Used {what} with another server, but an older TLS version here.") : (RequirementVerdict.Keep, $"Used {what} with another server.");
        if (could.Count > 0 && here.All(c => c.Older)) return (RequirementVerdict.Lose, "Used an older TLS version, although the server accepts TLS 1.3.");
        if (here.All(c => c.Older)) return (RequirementVerdict.NotKnown, "Used an older TLS version. It is not known whether the server accepted TLS 1.3 then.");
        return (RequirementVerdict.NotKnown, tls13 ? "The TLS version of some connections was not recorded." : "Not seen with quantum-safe key exchange. It may still support it.");
    }
}

public sealed partial class ReadQueries
{
    private sealed record Ability(string? Client, string? Program, string? Release, bool Ssh);

    private async Task<List<ServerRequirementDto>> RequirementsAsync(QueryWindow w, IReadOnlyCollection<Seen> seen, IReadOnlyDictionary<Guid, EndpointCapabilityDto> tested, Func<string?, int?, bool> named, bool detail, CancellationToken ct)
    {
        // What the same programs on the same machines did anywhere on this site. The program of a connection seen at its server is the server's, so it does not count.
        var asked = seen.Where(s => !s.Safe && s.Client is not null && (s.RealProgram ?? s.RealRelease) is not null).ToList();
        var assets = asked.Select(s => s.Asset).OfType<Guid>().Distinct().ToList();
        var computers = asked.Where(s => s.Asset is null).Select(s => s.Computer).OfType<string>().Distinct().ToList();
        var addresses = asked.Where(s => s.Asset is null && s.Computer is null).Select(s => s.Address).OfType<string>().Distinct().ToList();
        var others = asked.Count == 0 ? [] : await FlowsAsOf(w).Where(x => x.Rev.HandshakeCompletion != HandshakeCompletion.Failed && (x.Rev.ProcessName != null || x.Flow.ClientRelease != null)
                && ((x.Flow.ClientAssetId != null && assets.Contains(x.Flow.ClientAssetId.Value)) || computers.Contains(x.Flow.Computer) || (x.Rev.SourceAddress != null && addresses.Contains(x.Rev.SourceAddress))))
            .GroupBy(x => new { x.Flow.ClientAssetId, x.Flow.Computer, x.Rev.SourceAddress, x.Rev.ProcessName, Inbound = x.Rev.ObservedRole == ObservedRole.Server, x.Flow.ClientRelease, x.Rev.Protocol, x.Rev.ProtocolVersion, x.Rev.Classification }).Select(g => g.Key).ToListAsync(ct);
        var (safe, tls13) = (new HashSet<Ability>(), new HashSet<Ability>());
        foreach (var o in others)
        {
            var client = o.ClientAssetId?.ToString() ?? (LoggedBy.NotTheClient(o.Computer) ? null : o.Computer.ToLowerInvariant()) ?? o.SourceAddress;
            var ability = new Ability(client, o.Inbound ? null : o.ProcessName, o.ClientRelease, o.Protocol == AlgorithmRegistry.Ssh);
            if (Protection.Of(o.Classification, o.Protocol) == Protection.QuantumSafe) { safe.Add(ability); tls13.Add(ability); }
            else if (AlgorithmRegistry.TlsVersion(o.Protocol, o.ProtocolVersion) == "TLS 1.3") tls13.Add(ability);
        }

        var result = new List<ServerRequirementDto>();
        foreach (var server in seen.Where(s => s.Ssh || s.Protocol == "TLS" || s.Protocol is null).GroupBy(s => (s.Host, s.Port, s.Ssh)))
        {
            var test = server.Where(s => s.EndpointId != null).Select(s => tested.GetValueOrDefault(s.EndpointId!.Value)).FirstOrDefault(t => t is not null);
            // A test that found quantum-safe key exchange was TLS 1.3 at that moment, and so was a connection of that version.
            var since = server.Key.Ssh ? null : server.Where(s => s.Safe || s.Version == "TLS 1.3").Select(s => s.First)
                .Concat(test?.Evidence.Where(e => e.ResultKind == Cove.Domain.Normalized.ScanResultKinds.PqcOffered).Select(e => e.ObservedAt) ?? []).Min();
            var clients = server.Where(s => s.Client is not null).GroupBy(s => new Ability(s.Client, s.RealProgram, s.RealRelease, s.Ssh)).ToList();
            var unnamed = server.Where(s => s.Client is null).Sum(s => s.N);
            RequirementDto Judged(bool version)
            {
                var judged = clients.Select(c => (Client: c, Said: IfRequired.Judge(version, [.. c.Select(s => new IfRequired.Connection(s.Safe, s.Version, s.Latest))],
                    (c.Key.Program ?? c.Key.Release) is not null, (version ? tls13 : safe).Contains(c.Key), since))).ToList();
                int Count(string verdict) => judged.Count(j => j.Said.Verdict == verdict);
                var groups = judged.GroupBy(j => (j.Said, Program: detail ? j.Client.Key.Program : null, j.Client.First().Release))
                    .Select(g => new RequirementClientsDto(g.Key.Said.Verdict, g.Key.Said.Reason, g.Key.Program, g.Key.Release, g.Count(), !detail ? [] :
                        [.. g.Select(j => j.Client.OrderByDescending(s => s.Latest).First()).Select(s => new SeenMachineDto(s.Asset, s.Name, s.Address, s.Latest)).OrderBy(m => m.Name ?? m.Address, StringComparer.OrdinalIgnoreCase).Take(MaxClientMachines)]))
                    .OrderBy(g => RequirementVerdict.Rank(g.Verdict)).ThenByDescending(g => g.Clients).ThenBy(g => g.Release ?? g.Program, StringComparer.Ordinal).ThenBy(g => g.Reason, StringComparer.Ordinal).ToList();
                return new(Count(RequirementVerdict.Keep), Count(RequirementVerdict.Lose), Count(RequirementVerdict.NotKnown), unnamed, [.. groups.Take(MaxClientPrograms)], Math.Max(0, groups.Count - MaxClientPrograms));
            }
            result.Add(new(named(server.Key.Host, server.Key.Port) ? server.Key.Host : null, server.Key.Port, server.Select(s => s.Protocol).FirstOrDefault(p => p is not null),
                test is not null || server.Any(s => s.Safe), server.Any(s => s.OneSided), Judged(false), server.Key.Ssh ? null : Judged(true)));
        }
        return [.. result.OrderByDescending(s => s.QuantumSafe.Lose + s.QuantumSafe.NotKnown).ThenBy(s => s.Hostname, StringComparer.Ordinal).ThenBy(s => s.Port)];
    }
}
