using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>The certificate last seen presented at one address.</summary>
public sealed record PresentedCertificateDto(string Hostname, int Port, Guid CertificateId, string? SubjectCommonName, string? IssuerCommonName, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, int? DaysToExpiry, DateTimeOffset? SeenAt);
/// <param name="Traffic">Connections sent to the system in the window, by protection.</param>
public sealed record SystemEvidenceDto(Guid Id, string Name, bool Outside, TrafficCountsDto Traffic, IReadOnlyList<PresentedCertificateDto> Certificates);

public sealed partial class ReadQueries
{
    /// <summary>
    /// For every system: how its connections were protected, and the certificate each of its addresses last presented.
    /// Counted per system in the database, so a system is never missing because others are busier or have more certificates.
    /// </summary>
    public async Task<List<SystemEvidenceDto>> SystemEvidenceAsync(QueryWindow w, CancellationToken ct)
    {
        var systems = await db.Systems.AsNoTracking().Where(y => y.RetiredAt == null && y.FirstKnownAt <= w.AsOf).OrderBy(y => y.Name).Select(y => new { y.Id, y.Name, y.SystemClass }).ToListAsync(ct);
        var counts = (await (from x in FlowsAsOf(w)
                             where x.Rev.ObservedRole != ObservedRole.Server
                             join s in db.Services on x.Flow.ServiceId equals s.Id
                             where s.SystemId != null
                             group x by new { s.SystemId, x.Rev.Classification, x.Rev.Protocol } into g
                             select new { g.Key.SystemId, g.Key.Classification, g.Key.Protocol, N = g.Count() }).ToListAsync(ct))
            .ToLookup(r => r.SystemId!.Value, r => (Kind: Protection.Of(r.Classification, r.Protocol), r.N));

        // An address belongs to the system of the service that uses it, or else to the system of its computer.
        var addresses = await (from e in db.Endpoints.AsNoTracking()
                               where e.RetiredAt == null && e.Hostname != null
                               join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                               let viaService = (from g in db.ServiceSegments join s in db.Services on g.ServiceId equals s.Id where g.TargetEndpointId == e.Id && g.RetiredAt == null select s.SystemId).FirstOrDefault()
                               select new { e.Id, Hostname = e.Hostname!, e.Port, SystemId = viaService ?? a.SystemId }).ToListAsync(ct);
        var end = w.To ?? w.AsOf;
        var leaves = db.CertificateUses.AsNoTracking().Where(u => u.Role == "serverLeaf" && u.Port != null && (u.Hostname != null || u.EndpointId != null));
        var uses = (await leaves.Where(u => u.ObservedAt == null || u.ObservedAt < end)
                .GroupBy(u => new { u.EndpointId, u.Hostname, u.Port, u.Sha256 }).Select(g => new { g.Key.EndpointId, g.Key.Hostname, g.Key.Port, g.Key.Sha256, At = g.Max(u => u.ObservedAt) }).ToListAsync(ct))
            // Without these, a server that went back to its earlier certificate would show the one in between.
            .Concat(await CertificateSightings.Between(db, leaves.Where(u => u.ObservedAt >= end), null, end, w.AsOf)
                .GroupBy(s => new { s.Use.EndpointId, s.Use.Hostname, s.Use.Port, s.Use.Sha256 }).Select(g => new { g.Key.EndpointId, g.Key.Hostname, g.Key.Port, g.Key.Sha256, At = g.Max(s => s.Last) }).ToListAsync(ct))
            .Concat((await db.FlowRevisions.AsNoTracking().Where(r => r.CertificateSha256 != null && r.Sni != null && r.DestinationPort != null && r.IngestedAt <= w.AsOf && (r.ObservedAt == null || r.ObservedAt < end) && db.Flows.Any(f => f.Id == r.FlowId))
                .GroupBy(r => new { r.Sni, r.DestinationPort, r.CertificateSha256 }).Select(g => new { g.Key.Sni, g.Key.DestinationPort, g.Key.CertificateSha256, At = g.Max(r => r.ObservedAt) }).ToListAsync(ct))
                .Select(r => new { EndpointId = (Guid?)null, Hostname = r.Sni, Port = r.DestinationPort, Sha256 = r.CertificateSha256!, r.At })).ToList();
        static string Address(string host, int port) => host.ToLowerInvariant() + ":" + port;
        var byEndpoint = uses.Where(u => u.EndpointId != null).ToLookup(u => u.EndpointId!.Value);
        var byAddress = uses.Where(u => u.Hostname != null).ToLookup(u => Address(u.Hostname!, u.Port!.Value));
        var presented = addresses.Where(a => a.SystemId != null).Select(a => (Address: a, Use: byEndpoint[a.Id].Concat(byAddress[Address(a.Hostname, a.Port)]).MaxBy(u => u.At))).Where(x => x.Use is not null).ToList();
        var shas = presented.Select(x => x.Use!.Sha256).Distinct().ToList();
        var certificates = await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256)).Select(c => new { c.Id, c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.NotBefore, c.NotAfter }).ToDictionaryAsync(c => c.Sha256, StringComparer.OrdinalIgnoreCase, ct);
        var now = clock.GetUtcNow();
        var bySystem = presented.Where(x => certificates.ContainsKey(x.Use!.Sha256)).ToLookup(x => x.Address.SystemId!.Value, x =>
        {
            var c = certificates[x.Use!.Sha256];
            return new PresentedCertificateDto(x.Address.Hostname, x.Address.Port, c.Id, c.SubjectCommonName, c.IssuerCommonName, c.NotBefore, c.NotAfter, c.NotAfter is { } until ? (int)Math.Floor((until - now).TotalDays) : null, x.Use.At);
        });
        return [.. systems.Select(y => new SystemEvidenceDto(y.Id, y.Name, y.SystemClass == Pipeline.TrafficDiscovery.OutsideClass, Counts(counts[y.Id]), [.. bySystem[y.Id].OrderBy(c => c.Hostname, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Port)]))];
    }
}
