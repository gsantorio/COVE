using System.Text.Json;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

/// <summary>
/// Evidence for policy checks that is not one connection: the certificates servers presented, what scans say servers accept, how
/// a server signed a scan's test connection, and what SSH servers list.
/// It is read from what COVE already stores and tied to a service segment by the segment's own endpoint; nothing is guessed.
/// </summary>
public sealed class PolicyEvidence
{
    /// <summary>Certificates and scan results by segment.</summary>
    public required ILookup<Guid, Sample> BySegment { get; init; }
    /// <summary>Certificates a scan saw on a server that no declared service path reaches.</summary>
    public required IReadOnlyList<Sample> Unlinked { get; init; }

    public static readonly PolicyEvidence None = new() { BySegment = Array.Empty<Sample>().ToLookup(_ => Guid.Empty), Unlinked = [] };

    /// <param name="scansFrom">The oldest scan that still speaks for a server. The newest look before <paramref name="to"/> counts.</param>
    /// <param name="scans">False for a snapshot: it froze connections, and a scan result keeps only its newest state.</param>
    /// <param name="everywhere">False when only what belongs to <paramref name="segments"/> is asked for: nothing else is read, and <see cref="Unlinked"/> stays empty.</param>
    public static async Task<PolicyEvidence> LoadAsync(CoveDbContext db, IReadOnlyList<ServiceSegment> segments, IReadOnlyList<Sample> flows, DateTimeOffset from, DateTimeOffset scansFrom,
        DateTimeOffset to, DateTimeOffset cutoff, bool scans, bool everywhere, CancellationToken ct)
    {
        var found = new List<(Guid? Segment, string Sha, Guid? Flow, DateTimeOffset? At)>();
        var offers = new List<(Guid Segment, Sample Sample)>();
        found.AddRange(flows.Where(f => f.CertificateSha256 is not null).Select(f => (f.SegmentId, f.CertificateSha256!, (Guid?)f.FlowId, f.ObservedAt)));

        if (scans)
        {
            var bySample = flows.DistinctBy(f => f.FlowId).ToDictionary(f => f.FlowId);
            var steps = segments.Select(s => s.Id).ToList();
            var targets = segments.Where(s => s.TargetEndpointId != null).Select(s => s.TargetEndpointId!.Value).Distinct().ToList();
            var ofFlows = db.CertificateUses.AsNoTracking().Where(u => u.FlowKey != null && u.FlowId != null);
            if (!everywhere) ofFlows = ofFlows.Where(u => db.Flows.Any(f => f.Id == u.FlowId && f.SegmentId != null && steps.Contains(f.SegmentId.Value)));
            foreach (var use in await (from u in ofFlows.Seen()
                                       where u.Role != "clientLeaf" && u.ObservedAt < to && u.ObservedAt >= @from
                                       join r in db.SourceRecordRevisions.AsNoTracking() on u.SourceRevisionId equals r.Id
                                       where r.IngestedAt <= cutoff
                                       select new { u.Sha256, FlowId = u.FlowId!.Value, u.ObservedAt }).ToListAsync(ct))
                if (bySample.TryGetValue(use.FlowId, out var shown)) found.Add((shown.SegmentId, use.Sha256, use.FlowId, use.ObservedAt));

            var tested = db.ScanResults.AsNoTracking().Where(s => s.RetiredAt == null && s.EndpointId != null && (everywhere || targets.Contains(s.EndpointId.Value)));
            var results = await (from s in tested
                                 where s.ObservedAt < to && s.ObservedAt >= scansFrom
                                 join r in db.SourceRecordRevisions.AsNoTracking() on s.CurrentRevisionId equals r.Id
                                 where r.IngestedAt <= cutoff
                                 select new { s.Id, EndpointId = s.EndpointId!.Value, s.TargetHostname, s.TargetAddress, s.Port, s.ItemsJson, s.PluginName, s.ObservedAt, s.RecordKind, Extract = s.RecordKind == RecordKinds.ScanResult ? r.ExtractJson : null }).ToListAsync(ct);
            // A result holds its newest test. When that one came later, the newest one that fits is in the source records.
            var earlierTests = await (from s in tested
                                      where s.ObservedAt >= to || db.SourceRecordRevisions.Any(r => r.Id == s.CurrentRevisionId && r.IngestedAt > cutoff)
                                      from r in db.SourceRecordRevisions.Where(r => r.SourceInstanceId == s.SourceInstanceId && r.RecordKind == s.RecordKind && !r.AmbiguousContent
                                          && r.NativeKey == (s.RecordKind == RecordKinds.CipherInventory ? s.NativeKey.Substring(Pipeline.RecordPublisher.InventoryKey.Length) : s.NativeKey)
                                          && r.IngestedAt <= cutoff && r.ObservedAt < to && r.ObservedAt >= scansFrom).OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.IngestedAt).Take(1)
                                      select new { s.Id, EndpointId = s.EndpointId!.Value, s.TargetHostname, s.TargetAddress, s.Port, s.PluginName, r.ObservedAt, s.RecordKind, r.ExtractJson }).ToListAsync(ct);
            results.AddRange(earlierTests.Select(e => new
            {
                e.Id,
                e.EndpointId,
                e.TargetHostname,
                e.TargetAddress,
                e.Port,
                ItemsJson = Canonical.Deserialize(e.ExtractJson) is CipherInventoryRecord i ? JsonSerializer.Serialize(i.Items, Canonical.Json) : null,
                e.PluginName,
                e.ObservedAt,
                e.RecordKind,
                Extract = e.RecordKind == RecordKinds.ScanResult ? e.ExtractJson : null,
            })!);

            // The names a scan used for an endpoint, so that a certificate it saw under an address reaches the same endpoint.
            var endpoints = await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null && e.Hostname != null && (everywhere || targets.Contains(e.Id))).Select(e => new { e.Id, Hostname = e.Hostname!, e.Port }).ToListAsync(ct);
            var addresses = endpoints.Select(e => (e.Id, Address: Address(e.Hostname, e.Port)))
                .Concat(results.Where(r => r.Port != null).SelectMany(r => new[] { r.TargetHostname, r.TargetAddress }.OfType<string>().Select(h => (Id: r.EndpointId, Address: Address(h, r.Port!.Value)))))
                .Distinct().ToLookup(x => x.Id, x => x.Address);
            var segmentsAt = segments.SelectMany(s => (s.TargetEndpointId is { } e ? addresses[e] : []).Concat(s.TargetHostname is { } h ? [Address(h, s.TargetPort)] : []).Distinct().Select(a => (a, s.Id))).ToLookup(x => x.a, x => x.Id);

            var atAddresses = db.CertificateUses.AsNoTracking().Where(u => u.FlowKey == null && u.Hostname != null && u.Port != null);
            if (!everywhere)
            {
                var hosts = segments.Select(s => s.TargetHostname).OfType<string>().Concat(endpoints.Select(e => e.Hostname)).Concat(results.SelectMany(r => new[] { r.TargetHostname, r.TargetAddress }.OfType<string>())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                atAddresses = atAddresses.Where(u => hosts.Contains(u.Hostname!));
            }
            // A certificate that stays in place has a row for its first and its latest sighting. The source records hold those in between.
            var uses = await (from u in atAddresses.Seen()
                              where u.Role != "clientLeaf"
                              join r in db.SourceRecordRevisions.AsNoTracking() on u.SourceRevisionId equals r.Id
                              let own = r.IngestedAt <= cutoff && u.ObservedAt < to && u.ObservedAt >= scansFrom ? u.ObservedAt : null
                              let earlier = db.SourceRecordRevisions.Where(x => x.SourceInstanceId == r.SourceInstanceId && x.SourceEpoch == r.SourceEpoch && x.RecordKind == r.RecordKind && x.NativeKey == r.NativeKey && !x.AmbiguousContent
                                  && x.IngestedAt <= cutoff && x.ObservedAt < to && x.ObservedAt >= scansFrom).Max(x => x.ObservedAt)
                              where own != null || earlier != null
                              select new { u.Sha256, u.Role, u.Hostname, u.Port, ObservedAt = own > earlier || earlier == null ? own : earlier }).ToListAsync(ct);

            // What a server presents is a state, not a series: only the newest look at each address counts, so a replaced certificate does not.
            // Traffic is a look as well, at the server's own certificate and not at the authorities above it.
            var inTraffic = (await CertificateSightings.InTrafficAsync(db, uses.Select(u => (u.Hostname!, u.Port!.Value)), to, cutoff, ct)).ToDictionary(s => Address(s.Hostname, s.Port));
            foreach (var place in uses.GroupBy(u => Address(u.Hostname!, u.Port!.Value)))
            {
                var newest = place.Max(u => u.ObservedAt);
                var shown = place.Where(u => u.ObservedAt == newest).ToList();
                var since = inTraffic.TryGetValue(place.Key, out var last) && last.At > newest && !shown.Exists(u => string.Equals(u.Sha256, last.Sha256, StringComparison.OrdinalIgnoreCase)) ? last : null;
                var looks = shown.Where(u => since is null || u.Role != "serverLeaf").Select(u => (u.Sha256, u.ObservedAt)).Concat(since is null ? [] : [(since.Sha256, ObservedAt: since.At)]);
                foreach (var look in looks.Distinct())
                {
                    var here = segmentsAt[place.Key].Select(id => (Guid?)id).DefaultIfEmpty(null);
                    found.AddRange(here.Select(segment => (segment, look.Sha256, (Guid?)null, look.ObservedAt)));
                }
            }

            var segmentsOf = segments.Where(s => s.TargetEndpointId != null).ToLookup(s => s.TargetEndpointId!.Value, s => s.Id);
            var details = new List<(Guid Endpoint, Sample Sample)>();
            foreach (var r in results)
            {
                var offered = Offered(r.ItemsJson, r.Extract);
                var (signature, lists) = Details(r.Extract);
                if (offered.Count == 0 && signature is null && lists.Count == 0) continue;
                var item = new EvidenceItem(EvidenceItem.ScanResult, r.Id, $"Scan of {r.TargetHostname ?? r.TargetAddress ?? "the server"}{(r.Port is { } p ? ":" + p : "")}, {r.ObservedAt:yyyy-MM-dd}");
                offers.AddRange(segmentsOf[r.EndpointId].Select(segment => (segment, new Sample(Guid.Empty, segment, null, null, r.ObservedAt, null, CryptoClass.Unknown, HandshakeCompletion.Unconfirmed, null) { Offered = offered, Other = item })).Where(_ => offered.Count > 0));
                var look = new Sample(Guid.Empty, null, null, null, r.ObservedAt, null, CryptoClass.Unknown, HandshakeCompletion.EndpointConfirmed, signature) { Other = item };
                if (signature is not null) details.Add((r.EndpointId, look with { Tested = true }));
                if (lists.Count > 0) details.Add((r.EndpointId, look with { SshLists = lists }));
            }
            // How a server proves who it is, and what it lists, is a state: only the newest look says how it stands.
            foreach (var kind in details.GroupBy(d => (d.Endpoint, d.Sample.Tested)))
            {
                var newest = kind.Max(d => d.Sample.ObservedAt);
                foreach (var (endpoint, sample) in kind.Where(d => d.Sample.ObservedAt == newest)) offers.AddRange(segmentsOf[endpoint].Select(segment => (segment, sample with { SegmentId = segment })));
            }
        }

        var shas = found.Select(f => f.Sha.ToLowerInvariant()).Distinct().ToList();
        var known = shas.Count == 0 ? [] : await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256) && c.FirstKnownAt <= cutoff).ToDictionaryAsync(c => c.Sha256, StringComparer.OrdinalIgnoreCase, ct);
        var certificates = found.GroupBy(f => (f.Segment, Sha: f.Sha.ToLowerInvariant())).Select(g =>
        {
            // Only the fingerprint is known: the certificate is counted, and what it holds stays unknown.
            var c = known.GetValueOrDefault(g.Key.Sha) ?? new Certificate { Id = Guid.Empty, Sha256 = g.Key.Sha, Origin = "observed", EvidenceState = EvidenceState.Observed };
            return new Sample(Guid.Empty, g.Key.Segment, null, null, g.Max(x => x.At), null, CryptoClass.Unknown, HandshakeCompletion.EndpointConfirmed, null)
            {
                Certificate = c,
                Other = new EvidenceItem(EvidenceItem.Certificate, c.Id, PolicyChecks.Name(c), c.Sha256),
                ShownBy = [.. g.Select(x => x.Flow).OfType<Guid>().Distinct()],
            };
        }).ToList();
        return new PolicyEvidence
        {
            BySegment = certificates.Where(c => c.SegmentId is not null).Select(c => (Segment: c.SegmentId!.Value, Sample: c)).Concat(offers).ToLookup(x => x.Segment, x => x.Sample),
            // The same certificate may be on a declared path as well, where it is judged.
            Unlinked = [.. certificates.Where(c => c.SegmentId is null && !certificates.Any(o => o.SegmentId is not null && o.Certificate!.Sha256 == c.Certificate!.Sha256))],
        };
    }

    public static string Address(string host, int port) => host.ToLowerInvariant() + ":" + port;

    /// <summary>The signature of a scan's test handshake, and the lists of an SSH server. A result the source calls settled no longer speaks for the server.</summary>
    private static (string? Signature, IReadOnlyList<InventoryItem> Ssh) Details(string? extract)
    {
        if (extract is null || !extract.Contains("\"items\"", StringComparison.Ordinal)) return (null, []);
        ScanResultRecord? record;
        try { record = Canonical.Deserialize(extract) as ScanResultRecord; }
        catch (JsonException) { return (null, []); }
        if (record is null or { State: "mitigated" }) return (null, []);
        return (record.Items.FirstOrDefault(i => i.Function == CryptoFunction.HandshakeAuthentication && i.ProtocolVersion is null)?.Name, [.. record.Items.Where(i => i.ProtocolVersion == AlgorithmRegistry.Ssh)]);
    }

    /// <summary>Protocol versions and cipher suites a scan states: the lines of an inventory, or the version one test handshake ended on.</summary>
    private static List<string> Offered(string? itemsJson, string? extract)
    {
        // A result of one test (it has an extract) speaks for the version it ended on. What else it saw on offer is shown, not judged.
        if (itemsJson is not null && extract is null)
            return [.. (JsonSerializer.Deserialize<List<InventoryItem>>(itemsJson, Canonical.Json) ?? []).Where(i => i.Function is CryptoFunction.ProtocolVersion or CryptoFunction.DataProtection).Select(i => i.Name)];
        if (extract is null) return [];
        try
        {
            using var json = JsonDocument.Parse(extract);
            return json.RootElement.TryGetProperty("service", out var service) && service.GetString() is { } text && AlgorithmRegistry.TlsVersion(text, null) is { } version ? [version] : [];
        }
        catch (JsonException) { return []; }
    }
}
