using System.Text.Json;
using Cove.Data.Policy;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <param name="Subject">What the tunnel belongs to, as the source names it: a gateway, a system or a service.</param>
/// <param name="KeyExchangeState">quantumSafe, notQuantumSafe or unknown. A post-quantum preshared key never changes it.</param>
/// <param name="PostQuantumPresharedKey">yes, optional (the tunnel can come up without it), no, or null when not stated.</param>
/// <param name="AuthenticationState">quantumSafe, notQuantumSafe, sharedKey or unknown.</param>
/// <param name="Weak">What is a problem today, before any quantum computer.</param>
/// <param name="EvidenceState">observed (in use, as the gateway reports it), configured, or declared and claimed (a person stated it).</param>
public sealed record TunnelDto(Guid FactId, string Name, string SubjectType, string Subject, Guid? SystemId, string? SystemName, string? LocalGateway, string? RemoteGateway, string? IkeVersion,
    IReadOnlyList<string> KeyExchange, IReadOnlyList<string> AdditionalKeyExchanges, string KeyExchangeState, string? KeyExchangeReason, string? PostQuantumPresharedKey, bool? UsesPresharedKey,
    string? Authentication, string AuthenticationState, string? AuthenticationReason, string? Encryption, string? Integrity, int? LifetimeSeconds, IReadOnlyList<string> Weak,
    string EvidenceState, DateTimeOffset? ObservedAt, string Source, string? UnresolvedReason);

/// <param name="Earlier">Tunnels that only an older list of the same gateway names. They are not in the items: they may be down or gone.</param>
/// <param name="Cut">More is on record than was read, so the list and both numbers are incomplete.</param>
public sealed record TunnelListDto(IReadOnlyList<TunnelDto> Items, int Total, int Earlier, bool Cut);

/// <summary>VPN tunnels with their verdicts. What is in use, what is configured and what a person stated stay separate rows.</summary>
public sealed class TunnelQueries(CoveDbContext db, TimeProvider clock)
{
    private static readonly char[] Separators = [';', ','];
    private static string[] Names(string? text) => text?.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    public async Task<TunnelListDto> ListAsync(CancellationToken ct, int limit = Planning.PlanningQueries.MaxFacts)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var rows = await (from f in db.EvidenceFacts.AsNoTracking()
                          join s in db.SourceInstances.AsNoTracking() on f.SourceInstanceId equals s.Id
                          where f.FactKind == FactKinds.VpnTunnel && f.RetiredAt == null && (f.ValidFrom == null || f.ValidFrom <= today) && (f.ValidTo == null || f.ValidTo >= today)
                          orderby f.ObservedAt descending, f.Id
                          select new { Fact = f, Source = s.Name }).Take(limit + 1).ToListAsync(ct);
        var cut = rows.Count > limit;
        if (cut) rows.RemoveAt(limit);

        // A gateway's list is complete for its moment, so a tunnel that only an older one names is not said to be there now.
        // A person's file names what that person knows, and leaving a tunnel out of the next one says nothing.
        static bool FromGateway(EvidenceFact f) => f.EvidenceState is EvidenceState.Observed or EvidenceState.Configured;
        var newest = rows.Where(r => FromGateway(r.Fact)).GroupBy(r => (r.Fact.SourceInstanceId, r.Fact.SubjectKey, r.Fact.EvidenceState)).ToDictionary(g => g.Key, g => g.Max(r => r.Fact.ObservedAt));
        var current = rows.Where(r => !FromGateway(r.Fact) || newest[(r.Fact.SourceInstanceId, r.Fact.SubjectKey, r.Fact.EvidenceState)] == r.Fact.ObservedAt).ToList();

        var assets = await db.Assets.AsNoTracking().Where(a => a.SystemId != null).Select(a => new { a.Id, a.SystemId }).ToDictionaryAsync(a => a.Id, a => a.SystemId, ct);
        var services = await db.Services.AsNoTracking().Where(s => s.SystemId != null).Select(s => new { s.Id, s.SystemId }).ToDictionaryAsync(s => s.Id, s => s.SystemId, ct);
        var systems = await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var items = current.Select(r => Judge(r.Fact, r.Source, r.Fact.SystemId ?? (r.Fact.AssetId is { } a ? assets.GetValueOrDefault(a) : r.Fact.ServiceId is { } s ? services.GetValueOrDefault(s) : null), systems))
            .OrderBy(t => t.Subject, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.EvidenceState, StringComparer.Ordinal).ThenBy(t => t.FactId).ToList();
        return new(items, items.Count, rows.Count - current.Count, cut);
    }

    private static TunnelDto Judge(EvidenceFact f, string source, Guid? system, Dictionary<Guid, string> systems)
    {
        var stated = JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json) ?? [];
        string? Of(string name) => stated.GetValueOrDefault(name);
        var (groups, additional) = (Names(Of("keyExchange")), Names(Of("additionalKeyExchanges")));
        var exchange = AlgorithmRegistry.JudgeIkeKeyExchange(groups, additional);
        var authentication = AlgorithmRegistry.JudgeIkeAuthentication(Of("authentication"));
        var name = system is { } id ? systems.GetValueOrDefault(id) : null;
        return new(f.Id, Of("tunnelName") ?? f.SubjectKey, f.SubjectType, f.SubjectKey, name is null ? null : system, name, Of("localGateway"), Of("remoteGateway"), Of("ikeVersion"),
            groups, additional, exchange.State, exchange.Reason, Of("postQuantumPresharedKey"), Of("usesPresharedKey") switch { "yes" => true, "no" => false, _ => null },
            Of("authentication"), authentication.State, authentication.Reason, Of("encryption"), Of("integrity"), int.TryParse(Of("lifetimeSeconds"), out var life) ? life : null,
            [.. exchange.Weak, .. AlgorithmRegistry.WeakInIke(Of("ikeVersion"), [.. Names(Of("encryption")), .. Names(Of("integrity"))])],
            f.EvidenceState, f.ObservedAt, source, f.UnresolvedReason);
    }
}
