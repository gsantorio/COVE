using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// Resolves a flow to a client asset, a target endpoint and a service segment inside one site.
/// Identity needs scoped authoritative IDs or approved aliases plus corroborating fields: a matching hostname
/// needs the port and transport too, and a shared name alone never joins. Nothing here crosses a site boundary.
/// Uncertain results are queued for a steward and stay visible as coverage gaps.
/// </summary>
public sealed class Correlator(CoveDbContext db, TrafficDiscovery discovery)
{
    public async Task<int> CorrelateAsync(IReadOnlyCollection<Guid> flowIds, DateTimeOffset now, CancellationToken ct)
    {
        var unresolved = 0;
        foreach (var batch in flowIds.Chunk(500))
        {
            var flows = await db.Flows.Where(f => batch.Contains(f.Id)).ToListAsync(ct);
            var revIds = flows.Where(f => f.CurrentRevisionId != null).Select(f => f.CurrentRevisionId!.Value).ToList();
            var revs = await db.FlowRevisions.AsNoTracking().Where(r => revIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);

            var computers = flows.Select(f => f.Computer.Trim().ToLowerInvariant()).Distinct().ToList();
            var aliases = await db.AssetAliases.AsNoTracking()
                .Where(a => computers.Contains(a.Value) && (a.AliasKind == "computer" || a.AliasKind == "hostname") && a.Status == "approved")
                .ToListAsync(ct);
            // A name that a second connection gives a device leads to the one asset that stands for it.
            var named = aliases.Select(a => a.AssetId).Distinct().ToList();
            var standIn = await db.Assets.AsNoTracking().Where(a => named.Contains(a.Id) && a.SupersededById != null).ToDictionaryAsync(a => a.Id, a => a.SupersededById!.Value, ct);
            foreach (var a in aliases) a.AssetId = standIn.GetValueOrDefault(a.AssetId, a.AssetId);
            var hosts = revs.Values.Select(Host).OfType<string>().Distinct().ToList();
            // Inventory that answers to a name or address without listing the port: the connection still belongs to that system.
            var answering = (await discovery.KnownAssetsAsync(hosts, ct)).ToLookup(a => a.Value, a => a.AssetId);
            var answeringIds = answering.SelectMany(g => g).Distinct().ToList();
            var answeringAssets = await db.Assets.AsNoTracking().Where(a => answeringIds.Contains(a.Id) && a.SystemId != null).ToDictionaryAsync(a => a.Id, ct);
            var systemIds = answeringAssets.Values.Select(a => a.SystemId!.Value).Distinct().ToList();
            var systemServices = (await db.Services.AsNoTracking().Where(v => v.SystemId != null && systemIds.Contains(v.SystemId.Value) && v.RetiredAt == null).ToListAsync(ct)).ToLookup(v => v.SystemId!.Value);
            var endpoints = await db.Endpoints.AsNoTracking().Where(e => e.Hostname != null && hosts.Contains(e.Hostname) && (e.RetiredAt == null || e.SupersededById != null)).ToListAsync(ct);
            // The same server address under the name another connection uses for it: the connection belongs to the one that counts.
            var called = endpoints.ToLookup(e => (e.SupersededById ?? e.Id, e.Hostname!));
            var others = endpoints.Where(e => e.SupersededById != null).Select(e => e.SupersededById!.Value).Where(id => endpoints.All(e => e.Id != id)).Distinct().ToList();
            endpoints.RemoveAll(e => e.SupersededById != null);
            if (others.Count > 0) endpoints.AddRange(await db.Endpoints.AsNoTracking().Where(e => others.Contains(e.Id) && e.RetiredAt == null).ToListAsync(ct));
            // An SSH server's log names its machine and no port, so the SSH address is found by the machine.
            if (flows.Any(f => f.Computer.StartsWith(LoggedBy.Sshd, StringComparison.OrdinalIgnoreCase)))
            {
                var here = endpoints.Select(e => e.Id).ToList();
                endpoints.AddRange(await db.Endpoints.AsNoTracking().Where(e => answeringIds.Contains(e.AssetId) && e.Protocol == AlgorithmRegistry.Ssh && e.RetiredAt == null && !here.Contains(e.Id)).ToListAsync(ct));
            }
            var endpointIds = endpoints.Select(e => e.Id).ToList();
            // Endpoints COVE added itself from traffic: a match to one of them is said to be that, not a match to described inventory.
            var endpointAssetIds = endpoints.Select(e => e.AssetId).Distinct().ToList();
            var selfMade = (await db.Assets.AsNoTracking().Where(a => endpointAssetIds.Contains(a.Id) && a.NativeKey.StartsWith(TrafficDiscovery.Prefix)).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
            var segments = await db.ServiceSegments.AsNoTracking()
                .Where(s => s.TargetEndpointId != null && endpointIds.Contains(s.TargetEndpointId.Value) && s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct);
            // A network sensor sits between the two ends. The client is whoever owns the address the connection left from.
            var senders = flows.Where(f => LoggedBy.NotTheClient(f.Computer)).Select(f => revs.GetValueOrDefault(f.CurrentRevisionId ?? Guid.Empty)?.SourceAddress?.Trim().ToLowerInvariant()).OfType<string>().Distinct().ToList();
            var sending = senders.Count == 0 ? null : (await discovery.KnownAssetsAsync(senders, ct)).ToLookup(a => a.Value, a => a.AssetId);
            var assetIds = aliases.Select(a => a.AssetId).Concat(sending?.SelectMany(g => g) ?? []).Distinct().ToList();
            var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id) && a.RetiredAt == null).ToDictionaryAsync(a => a.Id, ct);
            var deployments = await db.Deployments.AsNoTracking().Where(d => d.AssetId != null && assetIds.Contains(d.AssetId.Value) && d.RetiredAt == null && d.ProcessNames != null).ToListAsync(ct);
            var existing = await db.MatchCandidates.Where(m => m.SubjectKind == "flow" && batch.Contains(m.SubjectId)).ToListAsync(ct);
            // Reviewer decisions are keyed by stable source identity, so they keep applying after a reimport.
            var subjectKeys = flows.Select(SubjectKey).ToList();
            var decisions = await db.MatchDecisions.AsNoTracking().Where(d => subjectKeys.Contains(d.SubjectKey) && d.SupersededAt == null && d.Decision == "confirm").ToListAsync(ct);
            // Active merges: a merged record resolves to the surviving asset. Both inventory records stay as they are.
            var merges = await db.AssetMerges.AsNoTracking().Where(m => m.Status == "active").ToDictionaryAsync(m => m.MergedAssetId, m => m.SurvivingAssetId, ct);
            // What a person chose keeps its meaning when another connection's record now stands for the same thing.
            var chosenAssets = decisions.Where(d => d.ChosenAssetId != null).Select(d => d.ChosenAssetId!.Value).Concat(merges.Keys).Concat(merges.Values).Distinct().ToList();
            foreach (var (from, to) in await db.Assets.AsNoTracking().Where(a => chosenAssets.Contains(a.Id) && a.SupersededById != null).ToDictionaryAsync(a => a.Id, a => a.SupersededById!.Value, ct)) standIn[from] = to;
            merges = merges.Select(m => (From: standIn.GetValueOrDefault(m.Key, m.Key), To: standIn.GetValueOrDefault(m.Value, m.Value))).Where(m => m.From != m.To).DistinctBy(m => m.From).ToDictionary(m => m.From, m => m.To);
            var chosenEndpoints = decisions.Where(d => d.ChosenEndpointId != null).Select(d => d.ChosenEndpointId!.Value).Distinct().ToList();
            var endpointStandIn = await db.Endpoints.AsNoTracking().Where(e => chosenEndpoints.Contains(e.Id) && e.SupersededById != null).ToDictionaryAsync(e => e.Id, e => e.SupersededById!.Value, ct);
            foreach (var d in decisions)
            {
                if (d.ChosenAssetId is { } chosen) d.ChosenAssetId = standIn.GetValueOrDefault(chosen, chosen);
                if (d.ChosenEndpointId is { } target) d.ChosenEndpointId = endpointStandIn.GetValueOrDefault(target, target);
            }
            var extraAssetIds = decisions.Where(d => d.ChosenAssetId != null).Select(d => d.ChosenAssetId!.Value).Concat(merges.Values).Where(id => !assets.ContainsKey(id)).Distinct().ToList();
            if (extraAssetIds.Count > 0)
            {
                foreach (var a in await db.Assets.AsNoTracking().Where(a => extraAssetIds.Contains(a.Id) && a.RetiredAt == null).ToListAsync(ct)) assets[a.Id] = a;
                deployments.AddRange(await db.Deployments.AsNoTracking().Where(d => d.AssetId != null && extraAssetIds.Contains(d.AssetId.Value) && d.RetiredAt == null && d.ProcessNames != null).ToListAsync(ct));
            }
            var chosenEndpointIds = decisions.Where(d => d.ChosenEndpointId != null).Select(d => d.ChosenEndpointId!.Value).Where(id => endpoints.All(e => e.Id != id)).Distinct().ToList();
            if (chosenEndpointIds.Count > 0)
            {
                endpoints.AddRange(await db.Endpoints.AsNoTracking().Where(e => chosenEndpointIds.Contains(e.Id) && e.RetiredAt == null).ToListAsync(ct));
                segments.AddRange(await db.ServiceSegments.AsNoTracking().Where(s => s.TargetEndpointId != null && chosenEndpointIds.Contains(s.TargetEndpointId.Value) && s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct));
            }

            foreach (var flow in flows)
            {
                var reasons = new List<string>();
                var problems = new List<(string Aspect, string Reason, object? Candidates, bool Ambiguous)>();
                revs.TryGetValue(flow.CurrentRevisionId ?? Guid.Empty, out var rev);
                var at = rev?.ObservedAt ?? now;

                // Client asset: the sensor that observed the connection, by approved alias valid at observation time.
                var computer = flow.Computer.Trim().ToLowerInvariant();
                var assetHits = aliases.Where(a => a.Value == computer && a.ValidFrom <= at && (a.ValidTo == null || a.ValidTo > at) && assets.ContainsKey(a.AssetId))
                    .Select(a => merges.TryGetValue(a.AssetId, out var survivor) && assets.ContainsKey(survivor) ? survivor : a.AssetId).Distinct().ToList();
                Asset? client = null;
                var key = SubjectKey(flow);
                var assetDecision = decisions.FirstOrDefault(d => d.SubjectKey == key && d.Aspect == "clientAsset" && d.ChosenAssetId != null && assets.ContainsKey(d.ChosenAssetId.Value));
                var endpointDecision = decisions.FirstOrDefault(d => d.SubjectKey == key && d.Aspect == "endpoint" && d.ChosenEndpointId != null && endpoints.Any(e => e.Id == d.ChosenEndpointId));
                // The client is known by its address only: a sensor on the network, or the server's side, logged the connection.
                var sensor = LoggedBy.NotTheClient(flow.Computer);
                var sshd = flow.Computer.StartsWith(LoggedBy.Sshd, StringComparison.OrdinalIgnoreCase);
                var logged = sshd ? "The server's own log names this connection." : flow.Computer.StartsWith(LoggedBy.CloudTrail, StringComparison.OrdinalIgnoreCase) ? "The AWS service logged this connection." : "A network sensor saw this connection.";
                if (assetDecision is not null) { client = assets[assetDecision.ChosenAssetId!.Value]; reasons.Add($"Reviewer {assetDecision.Reviewer} confirmed machine '{client.Name}': {assetDecision.Reason}"); }
                else if (sensor)
                {
                    // The sensor is not the client, so its own name is never looked up. No question is raised either: a busy
                    // log would raise one per connection, and the answer is to describe the client in inventory.
                    var owners = rev?.SourceAddress?.Trim().ToLowerInvariant() is { } from && sending is not null ? sending[from].Where(assets.ContainsKey).Distinct().ToList() : [];
                    if (owners.Count == 1) { client = assets[owners[0]]; reasons.Add($"{logged} It left from an address that inventory holds for '{client.Name}'."); }
                    else reasons.Add(owners.Count == 0 ? $"{logged} No machine in inventory has the address it left from, so the client is not known." : $"{logged} More than one machine in inventory has the address it left from, so the client is not known.");
                }
                else if (rev?.ObservedRole == ObservedRole.Server)
                    problems.Add(("clientAsset", "The sensor saw this connection from the server's side, which does not show which computer made it.", null, false));
                else if (assetHits.Count == 1)
                {
                    client = assets[assetHits[0]];
                    reasons.Add(client.NativeKey.StartsWith(TrafficDiscovery.Prefix, StringComparison.Ordinal)
                        ? $"The sensor reported this computer's name, and '{client.Name}' was added automatically from it. Nobody has reviewed that."
                        : $"Sensor computer name matches one approved alias of machine '{client.Name}' in this site.");
                }
                else if (assetHits.Count == 0) problems.Add(("clientAsset", "No machine in this site's inventory is known by the sensor's computer name.", null, false));
                else problems.Add(("clientAsset", "The sensor's computer name is an approved alias of more than one machine.", assetHits.Select(id => new { assetId = id, name = assets[id].Name }), true));

                // Target endpoint: hostname or SNI + port (+ transport when reported) inside the site.
                Endpoint? endpoint = null;
                Guid? assigned = null;
                if (endpointDecision is not null) { endpoint = endpoints.First(e => e.Id == endpointDecision.ChosenEndpointId); reasons.Add($"Reviewer {endpointDecision.Reviewer} confirmed the server address: {endpointDecision.Reason}"); }
                else if (sshd && rev is not null && Host(rev) is { } login)
                {
                    // The log names the machine and not the port its SSH server listens on. Where inventory holds one SSH address for it, that is the one.
                    var owners = answering[login].Distinct().ToList();
                    var hits = endpoints.Where(e => e.Protocol == AlgorithmRegistry.Ssh && (called.Contains((e.Id, login)) || (owners.Count == 1 && e.AssetId == owners[0]))).DistinctBy(e => e.Id).ToList();
                    var services = owners.Count == 1 && answeringAssets.TryGetValue(owners[0], out var there) ? systemServices[there.SystemId!.Value].ToList() : [];
                    if (hits.Count == 1) { endpoint = hits[0]; reasons.Add("The log's machine has one SSH address in this site's inventory."); }
                    else if (services.Count == 1) { assigned = services[0].Id; reasons.Add($"The log's machine is '{answeringAssets[owners[0]].Name}' in inventory. Which SSH address it was is not known, so no path step applies."); }
                    else problems.Add(("endpoint", "This site's inventory does not show which SSH address the log's machine has.", null, false));
                }
                else if (rev is null || Host(rev) is not { } host || rev.DestinationPort is null)
                    problems.Add(("endpoint", "This connection shows no server name or port, so its server address is not known.", null, false));
                else
                {
                    var hits = endpoints.Where(e => called.Contains((e.Id, host)) && e.Port == rev.DestinationPort && (rev.Transport == null || e.Transport == rev.Transport.ToUpperInvariant())).ToList();
                    var owners = answering[host].Where(answeringAssets.ContainsKey).Distinct().ToList();
                    var services = owners.Count == 1 ? systemServices[answeringAssets[owners[0]].SystemId!.Value].ToList() : [];
                    if (hits.Count == 1)
                    {
                        endpoint = hits[0];
                        reasons.Add(selfMade.Contains(endpoint.AssetId)
                            ? "Server name, port and transport match a server address that was added automatically from traffic. No scan or person has described it."
                            : "Server name, port and transport match one server address in this site's inventory.");
                    }
                    else if (hits.Count == 0 && services.Count == 1) { assigned = services[0].Id; reasons.Add($"The destination is a name or address of '{answeringAssets[owners[0]].Name}', which inventory already holds. That port is not listed for it, so no path step applies."); }
                    else if (hits.Count == 0) problems.Add(("endpoint", "No server address in this site's inventory matches the name, port and transport of this connection.", null, false));
                    else problems.Add(("endpoint", "More than one server address in this site's inventory matches the name, port and transport of this connection.", hits.Select(e => new { endpointId = e.Id, assetId = e.AssetId }), true));
                }

                // Segment: the endpoint must be a segment target and the client a declared initiator of it.
                ServiceSegment? segment = null;
                if (endpoint is not null && client is not null)
                {
                    var segs = segments.Where(s => s.TargetEndpointId == endpoint.Id &&
                        (s.InitiatorAssetId == client.Id || (s.InitiatorClientGroup != null && s.InitiatorClientGroup == client.ClientGroup))).ToList();
                    if (segs.Count == 1) { segment = segs[0]; reasons.Add($"The client is one that path step '{segment.Name}' starts from."); }
                    // A computer COVE added on its own was never declared as anyone's client. Its connection still belongs to the
                    // service that owns the endpoint, when only one does. The same holds for a client known by its address only.
                    else if (segs.Count == 0 && (sensor || client.ClientGroup == TrafficDiscovery.Clients) && segments.Where(s => s.TargetEndpointId == endpoint.Id).Select(s => s.ServiceId).Distinct().ToList() is [{ } only])
                    { assigned = only; reasons.Add($"The server address belongs to one service. The client {(client.ClientGroup == TrafficDiscovery.Clients ? "was added automatically and " : "")}is not named as the start of a path step, so no path step applies."); }
                    else if (segs.Count == 0) problems.Add(("segment", "No path step that leads to this server address starts from this client.", null, false));
                    else problems.Add(("segment", "The client and server address fit more than one path step.", segs.Select(s => new { segmentId = s.Id, s.Name }), true));
                }

                // A network sensor names no client. The connection still belongs to the service that owns the endpoint, when only one does.
                if (sensor && endpoint is not null && client is null && segments.Where(s => s.TargetEndpointId == endpoint.Id).Select(s => s.ServiceId).Distinct().ToList() is [{ } one])
                { assigned = one; reasons.Add("The server address belongs to one service. The client is not known, so no path step applies."); }

                // Client release: an installed product that runs as the observed process on the client. Installation is not runtime proof; it only labels the client population.
                string? release = null;
                // CloudTrail holds what the client said of itself: a program with its version.
                if (flow.Computer.StartsWith(LoggedBy.CloudTrail, StringComparison.OrdinalIgnoreCase)) release = rev?.ProcessName?.Replace('/', '|');
                else if (client is not null && rev?.ProcessName is { Length: > 0 } proc)
                {
                    var deps = deployments.Where(d => d.AssetId == client.Id && d.ProcessNames!.Contains("|" + proc + "|", StringComparison.Ordinal)).ToList();
                    if (deps.Count == 1) release = deps[0].Product + "|" + (deps[0].Release ?? "unknown");
                }

                flow.ClientAssetId = client?.Id;
                flow.EndpointId = endpoint?.Id;
                flow.SegmentId = segment?.Id;
                flow.ServiceId = segment?.ServiceId ?? assigned;
                flow.ClientRelease = release;
                flow.MatchStatus = segment is not null || assigned is not null ? MatchStatus.Matched : problems.Any(p => p.Ambiguous) ? MatchStatus.Ambiguous : MatchStatus.Unresolved;
                flow.MatchReasons = JsonSerializer.Serialize(reasons.Concat(problems.Select(p => p.Reason)), Canonical.Json);
                flow.MatchedAt = now;
                if (segment is null && assigned is null) unresolved++;

                // Review queue: one open candidate per flow and aspect; steward decisions are never overwritten here.
                // A connection that came in to the reporting computer, or that never left it, has nothing a reviewer could
                // choose: the other side is not in inventory by its nature. It stays unmatched and raises no question.
                var nothingToAsk = rev?.ObservedRole == ObservedRole.Server || (rev is not null && Host(rev) is { } to && TrafficDiscovery.Nowhere(to));
                if (nothingToAsk) problems.RemoveAll(p => !p.Ambiguous);
                foreach (var stale in existing.Where(m => m.SubjectId == flow.Id && m.Status == "open" && !problems.Any(p => p.Aspect == m.Aspect))) db.MatchCandidates.Remove(stale);
                foreach (var p in problems)
                {
                    var candidate = existing.FirstOrDefault(m => m.SubjectId == flow.Id && m.Aspect == p.Aspect);
                    if (candidate is null)
                    {
                        candidate = new MatchCandidate { SubjectKind = "flow", SubjectId = flow.Id, Aspect = p.Aspect, Status = "open", ReasonsJson = "[]", CreatedAt = now };
                        db.MatchCandidates.Add(candidate);
                        existing.Add(candidate);
                    }
                    if (candidate.Status != "open") continue;
                    candidate.ReasonsJson = JsonSerializer.Serialize(new[] { p.Reason }, Canonical.Json);
                    candidate.CandidatesJson = p.Candidates is null ? null : JsonSerializer.Serialize(p.Candidates, Canonical.Json);
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return unresolved;
    }

    /// <summary>What the connection called its destination: the name it sent, or the address when it sent none.</summary>
    private static string? Host(FlowRevision r) => (r.Sni ?? r.DestinationAddress)?.Trim().TrimEnd('.').ToLowerInvariant() is { Length: > 0 } host ? host : null;

    /// <summary>Stable identity of a flow for reviewer decisions: source and native key, never a row ID.</summary>
    public static string SubjectKey(Flow flow) => $"flow:{flow.SourceInstanceId:N}:{flow.SourceEpoch}:{flow.NativeKey}";

    /// <summary>Flows that are not matched yet; re-evaluated when inventory changes.</summary>
    public Task<List<Guid>> PendingFlowIdsAsync(CancellationToken ct) =>
        db.Flows.Where(f => f.MatchStatus != MatchStatus.Matched).Select(f => f.Id).ToListAsync(ct);
}
