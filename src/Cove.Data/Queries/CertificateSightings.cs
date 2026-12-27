using System.Text.Json;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>When the source records say the certificate of <see cref="Use"/> was seen, first and last in the window that was asked for.</summary>
internal sealed class CertificateSighting
{
    public required CertificateUse Use { get; init; }
    public required DateTimeOffset? First { get; init; }
    public required DateTimeOffset? Last { get; init; }
}

/// <summary>A certificate at one place, and when it was last seen there.</summary>
internal sealed record SeenCertificate(Guid? EndpointId, string? Hostname, int? Port, string Sha256, DateTimeOffset? At);

internal static class CertificateSightings
{
    /// <summary>
    /// The server certificate each of these addresses presented last before <paramref name="end"/>, as far as it was known at <paramref name="asOf"/>:
    /// from scans and imported uses, from the sightings in between, and from traffic. Every page that names the certificate of an address reads it here.
    /// </summary>
    /// <returns>By the ID of the address. One without a certificate is not in it.</returns>
    public static async Task<Dictionary<Guid, SeenCertificate>> LastAsync(CoveDbContext db, IReadOnlyCollection<(Guid Id, string? Hostname, int Port)> addresses, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        if (addresses.Count == 0) return [];
        var ids = addresses.Select(a => a.Id).ToList();
        var hosts = addresses.Select(a => a.Hostname).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var leaves = db.CertificateUses.AsNoTracking().Where(u => u.Role == "serverLeaf" && u.Port != null && ((u.EndpointId != null && ids.Contains(u.EndpointId.Value)) || (u.Hostname != null && hosts.Contains(u.Hostname))));
        var uses = await leaves.Where(u => (u.ObservedAt == null || u.ObservedAt < end) && !db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt > asOf))
            .GroupBy(u => new { u.EndpointId, u.Hostname, u.Port, u.Sha256 }).Select(g => new SeenCertificate(g.Key.EndpointId, g.Key.Hostname, g.Key.Port, g.Key.Sha256, g.Max(u => u.ObservedAt))).ToListAsync(ct);
        // Without these, a server that went back to its earlier certificate would show the one in between.
        uses.AddRange(await Between(db, leaves.Where(u => u.ObservedAt >= end || db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt > asOf)), null, end, asOf)
            .GroupBy(s => new { s.Use.EndpointId, s.Use.Hostname, s.Use.Port, s.Use.Sha256 }).Select(g => new SeenCertificate(g.Key.EndpointId, g.Key.Hostname, g.Key.Port, g.Key.Sha256, g.Max(s => s.Last))).ToListAsync(ct));
        // A sensor writes the certificate on the connection and no use of it. One look into the index per address, however many connections it had.
        var places = JsonSerializer.Serialize(addresses.Where(a => a.Hostname != null).Select(a => new { h = a.Hostname!.ToLowerInvariant(), p = a.Port }).Distinct());
        uses.AddRange(await db.Database.SqlQuery<SeenCertificate>($"""
            SELECT NULL::uuid AS "EndpointId", w."h" AS "Hostname", w."p" AS "Port", r."CertificateSha256" AS "Sha256", r."ObservedAt" AS "At"
            FROM json_to_recordset({places}::json) AS w("h" text, "p" int)
            CROSS JOIN LATERAL (
                SELECT f."CertificateSha256", f."ObservedAt" FROM "FlowRevisions" AS f
                WHERE f."SiteId" = {db.CurrentSiteId} AND f."Sni" = w."h" AND f."DestinationPort" = w."p" AND f."CertificateSha256" IS NOT NULL
                    AND (f."ObservedAt" IS NULL OR f."ObservedAt" < {end}) AND f."IngestedAt" <= {asOf}
                    AND EXISTS (SELECT 1 FROM "Flows" AS l WHERE l."Id" = f."FlowId" AND l."RetiredAt" IS NULL)
                ORDER BY f."ObservedAt" DESC NULLS LAST LIMIT 1) AS r
            """).ToListAsync(ct));
        static string Address(string host, int port) => host.ToLowerInvariant() + ":" + port;
        var byEndpoint = uses.Where(u => u.EndpointId != null).ToLookup(u => u.EndpointId!.Value);
        var byAddress = uses.Where(u => u.Hostname != null).ToLookup(u => Address(u.Hostname!, u.Port!.Value));
        return addresses.DistinctBy(a => a.Id).Select(a => (a.Id, Last: byEndpoint[a.Id].Concat(a.Hostname is null ? [] : byAddress[Address(a.Hostname, a.Port)])
                .OrderByDescending(u => u.At).ThenBy(u => u.Sha256, StringComparer.Ordinal).FirstOrDefault()))
            .Where(x => x.Last is not null).ToDictionary(x => x.Id, x => x.Last!);
    }

    /// <summary>
    /// A certificate that stays in place has a row for its first and its latest sighting. The source records hold those in between, so a
    /// row outside a window can stand for sightings inside it. Answers the rows that do, as far as it was known at <paramref name="asOf"/>.
    /// A certificate seen in one connection is an event of its own, and each has its row.
    /// </summary>
    /// <param name="outside">The rows that are not in the window themselves.</param>
    public static IQueryable<CertificateSighting> Between(CoveDbContext db, IQueryable<CertificateUse> outside, DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset asOf) =>
        (from u in outside
         where u.FlowRunId == null && u.ObservedAt != null
         join r in db.SourceRecordRevisions.AsNoTracking() on u.SourceRevisionId equals r.Id
         // Each is one look into the index, however often the certificate was seen.
         select new CertificateSighting
         {
             Use = u,
             First = db.SourceRecordRevisions.Where(h => h.SourceInstanceId == r.SourceInstanceId && h.RecordKind == r.RecordKind && h.NativeKey == r.NativeKey && !h.AmbiguousContent
                 && h.IngestedAt <= asOf && (start == null || h.ObservedAt >= start) && (end == null || h.ObservedAt < end)).Min(h => h.ObservedAt),
             Last = db.SourceRecordRevisions.Where(h => h.SourceInstanceId == r.SourceInstanceId && h.RecordKind == r.RecordKind && h.NativeKey == r.NativeKey && !h.AmbiguousContent
                 && h.IngestedAt <= asOf && (start == null || h.ObservedAt >= start) && (end == null || h.ObservedAt < end)).Max(h => h.ObservedAt),
         }).Where(s => s.Last != null);
}
