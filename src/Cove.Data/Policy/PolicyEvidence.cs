using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

/// <summary>
/// Evidence for policy checks that is not one connection: the certificates servers presented, and what scans say servers accept.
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
    public static async Task<PolicyEvidence> LoadAsync(CoveDbContext db, IReadOnlyList<ServiceSegment> segments, IReadOnlyList<Sample> flows, DateTimeOffset from, DateTimeOffset scansFrom,
        DateTimeOffset to, DateTimeOffset cutoff, bool scans, CancellationToken ct)
    {
        var found = new List<(Guid? Segment, string Sha, Guid? Flow, DateTimeOffset? At)>();
        var offers = new List<(Guid Segment, Sample Sample)>();
        found.AddRange(flows.Where(f => f.CertificateSha256 is not null).Select(f => (f.SegmentId, f.CertificateSha256!, (Guid?)f.FlowId, f.ObservedAt)));

        if (scans)
        {
            var bySample = flows.DistinctBy(f => f.FlowId).ToDictionary(f => f.FlowId);
            var uses = await (from u in db.CertificateUses.AsNoTracking()
                              where u.Role != "clientLeaf" && u.ObservedAt < to && u.ObservedAt >= (u.FlowKey != null ? @from : scansFrom) && (u.EvidenceState == EvidenceState.Observed || u.EvidenceState == EvidenceState.Tested)
                              join r in db.SourceRecordRevisions.AsNoTracking() on u.SourceRevisionId equals r.Id
                              where r.IngestedAt <= cutoff
                              select new { u.Sha256, u.FlowId, u.FlowKey, u.Hostname, u.Port, u.ObservedAt }).ToListAsync(ct);
            foreach (var use in uses.Where(u => u.FlowId is { } id && bySample.ContainsKey(id)))
                found.Add((bySample[use.FlowId!.Value].SegmentId, use.Sha256, use.FlowId, use.ObservedAt));

            var results = await (from s in db.ScanResults.AsNoTracking()
                                 where s.RetiredAt == null && s.EndpointId != null && s.ObservedAt < to && s.ObservedAt >= scansFrom
                                 join r in db.SourceRecordRevisions.AsNoTracking() on s.CurrentRevisionId equals r.Id
                                 where r.IngestedAt <= cutoff
                                 select new { s.Id, EndpointId = s.EndpointId!.Value, s.TargetHostname, s.TargetAddress, s.Port, s.ItemsJson, s.PluginName, s.ObservedAt, s.RecordKind, Extract = s.RecordKind == RecordKinds.ScanResult ? r.ExtractJson : null }).ToListAsync(ct);

            // The names a scan used for an endpoint, so that a certificate it saw under an address reaches the same endpoint.
            var endpoints = await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null && e.Hostname != null).Select(e => new { e.Id, Hostname = e.Hostname!, e.Port }).ToListAsync(ct);
            var addresses = endpoints.Select(e => (e.Id, Address: Address(e.Hostname, e.Port)))
                .Concat(results.Where(r => r.Port != null).SelectMany(r => new[] { r.TargetHostname, r.TargetAddress }.OfType<string>().Select(h => (Id: r.EndpointId, Address: Address(h, r.Port!.Value)))))
                .Distinct().ToLookup(x => x.Id, x => x.Address);
            var segmentsAt = segments.SelectMany(s => (s.TargetEndpointId is { } e ? addresses[e] : []).Concat(s.TargetHostname is { } h ? [Address(h, s.TargetPort)] : []).Distinct().Select(a => (a, s.Id))).ToLookup(x => x.a, x => x.Id);

            // What a server presents is a state, not a series: only the newest look at each address counts, so a replaced certificate does not.
            foreach (var place in uses.Where(u => u.FlowKey is null && u is { Hostname: not null, Port: not null }).GroupBy(u => Address(u.Hostname!, u.Port!.Value)))
            {
                var newest = place.Max(u => u.ObservedAt);
                foreach (var use in place.Where(u => u.ObservedAt == newest))
                {
                    var here = segmentsAt[place.Key].Select(id => (Guid?)id).DefaultIfEmpty(null);
                    found.AddRange(here.Select(segment => (segment, use.Sha256, (Guid?)null, use.ObservedAt)));
                }
            }

            var segmentsOf = segments.Where(s => s.TargetEndpointId != null).ToLookup(s => s.TargetEndpointId!.Value, s => s.Id);
            foreach (var r in results)
            {
                var offered = Offered(r.ItemsJson, r.Extract);
                if (offered.Count == 0) continue;
                var item = new EvidenceItem(EvidenceItem.ScanResult, r.Id, $"Scan of {r.TargetHostname ?? r.TargetAddress ?? "the server"}{(r.Port is { } p ? ":" + p : "")}, {r.ObservedAt:yyyy-MM-dd}");
                offers.AddRange(segmentsOf[r.EndpointId].Select(segment => (segment, new Sample(Guid.Empty, segment, null, null, r.ObservedAt, null, CryptoClass.Unknown, HandshakeCompletion.Unconfirmed, null) { Offered = offered, Other = item })));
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
