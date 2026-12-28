using System.Text.Json;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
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
internal sealed record SeenCertificate(string Hostname, int Port, string Sha256, DateTimeOffset? At);

/// <summary>
/// The one rule of which certificates are in use at a place, a host and port: every one that a source saw there, in a scan or in traffic, until
/// others were seen in its part of the chain without it for longer than <see cref="Alternation"/>. Where a page names one certificate, it is the one seen last.
/// An export that names a certificate there saw nothing. It neither shows that the certificate is there nor that another one left.
/// </summary>
internal static class CertificateSightings
{
    /// <summary>
    /// How long a certificate stays in use at a place after its last sighting there while another one is seen. One address can present two in turn:
    /// an RSA and an ECDSA certificate side by side, or several machines behind one name during a rollout. The slowest source sets the
    /// length. Traffic shows both within minutes and a scan within a few runs, some hours apart; a file that a person uploads once a week shows one
    /// certificate a week, so the other one is seven days old by then. The eighth day is for an upload that comes late.
    /// The price: a renewed certificate counts, and its alert goes on, for up to eight days or until the first sighting after them. A missing
    /// alert for a certificate still in use costs more. The time runs between sightings and not to today: where nobody looks, nothing is replaced.
    /// shortcut: uploads that are further apart, or that find the same one of two twice in a row, still call the other one replaced until it is seen again.
    /// </summary>
    public static readonly TimeSpan Alternation = TimeSpan.FromDays(8);

    /// <summary>Whether a source saw the certificate there, and did not only state it.</summary>
    public static bool IsSeen(string evidenceState) => evidenceState is EvidenceState.Observed or EvidenceState.Tested;

    /// <summary><see cref="IsSeen"/>, for the database.</summary>
    public static IQueryable<CertificateUse> Seen(this IQueryable<CertificateUse> uses) => uses.Where(u => u.EvidenceState == EvidenceState.Observed || u.EvidenceState == EvidenceState.Tested);

    /// <summary>
    /// Whether a look that showed one certificate could have shown another one, had it still been there: only in the same part of the chain. Many
    /// sources name the server's own certificate alone, and some no more than the first authority. An export may leave the position of an authority out.
    /// </summary>
    public static bool CouldShow(string seenRole, int? seenPosition, string role, int? position) =>
        IsAuthority(role) ? IsAuthority(seenRole) && (position is null || position == seenPosition) : role == seenRole;

    /// <summary>Whether it was sent above a certificate, and not as the certificate of a server or a client.</summary>
    public static bool IsAuthority(string role) => role is "intermediate" or "root";

    /// <summary>
    /// The server certificate each of these addresses presented last before <paramref name="end"/>, as far as it was known at <paramref name="asOf"/>:
    /// from scans and imported uses, from the sightings in between, and from traffic. Every page that names the certificate of an address reads it here.
    /// </summary>
    /// <returns>By the ID of the address. One without a certificate is not in it.</returns>
    public static async Task<Dictionary<Guid, SeenCertificate>> LastAsync(CoveDbContext db, IReadOnlyCollection<(Guid Id, string? Hostname, int Port)> addresses, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        if (addresses.Count == 0) return [];
        var hosts = addresses.Select(a => a.Hostname).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var leaves = db.CertificateUses.AsNoTracking().Seen().Where(u => u.Role == "serverLeaf" && u.Port != null && u.Hostname != null && hosts.Contains(u.Hostname));
        var uses = await leaves.Where(u => (u.ObservedAt == null || u.ObservedAt < end) && !db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt > asOf))
            .GroupBy(u => new { u.Hostname, u.Port, u.Sha256 }).Select(g => new SeenCertificate(g.Key.Hostname!, g.Key.Port!.Value, g.Key.Sha256, g.Max(u => u.ObservedAt))).ToListAsync(ct);
        // Without these, a server that went back to its earlier certificate would show the one in between.
        uses.AddRange(await Between(db, leaves.Where(u => u.ObservedAt >= end || db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt > asOf)), null, end, asOf)
            .GroupBy(s => new { s.Use.Hostname, s.Use.Port, s.Use.Sha256 }).Select(g => new SeenCertificate(g.Key.Hostname!, g.Key.Port!.Value, g.Key.Sha256, g.Max(s => s.Last))).ToListAsync(ct));
        uses.AddRange(await InTrafficAsync(db, addresses.Where(a => a.Hostname != null).Select(a => (a.Hostname!, a.Port)), end, asOf, ct));
        var byPlace = uses.ToLookup(u => Place(u.Hostname, u.Port));
        return addresses.DistinctBy(a => a.Id).Select(a => (a.Id, Last: (a.Hostname is null ? [] : byPlace[Place(a.Hostname, a.Port)])
                .OrderByDescending(u => u.At).ThenBy(u => u.Sha256, StringComparer.Ordinal).FirstOrDefault()))
            .Where(x => x.Last is not null).ToDictionary(x => x.Id, x => x.Last!);
    }

    /// <summary>The database compares a name whatever its letter case and answers with any one of the spellings.</summary>
    public static (string Host, int Port) Place(string host, int port) => (host.ToLowerInvariant(), port);

    /// <summary>The server's own certificate that the newest connection to each of these places showed. A connection does not name the authorities above it.</summary>
    public static async Task<List<SeenCertificate>> InTrafficAsync(CoveDbContext db, IEnumerable<(string Host, int Port)> at, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        // A sensor writes the certificate on the connection and no use of it. One look into the index per address, however many connections it had.
        var places = JsonSerializer.Serialize(at.Select(a => Place(a.Host, a.Port)).Distinct().Select(a => new { h = a.Host, p = a.Port }));
        return await db.Database.SqlQuery<SeenCertificate>($"""
            SELECT w."h" AS "Hostname", w."p" AS "Port", r."CertificateSha256" AS "Sha256", r."ObservedAt" AS "At"
            FROM json_to_recordset({places}::json) AS w("h" text, "p" int)
            CROSS JOIN LATERAL (
                SELECT f."CertificateSha256", f."ObservedAt" FROM "FlowRevisions" AS f
                WHERE f."SiteId" = {db.CurrentSiteId} AND f."Sni" = w."h" AND f."DestinationPort" = w."p" AND f."CertificateSha256" IS NOT NULL
                    AND (f."ObservedAt" IS NULL OR f."ObservedAt" < {end}) AND f."IngestedAt" <= {asOf}
                    AND EXISTS (SELECT 1 FROM "Flows" AS l WHERE l."Id" = f."FlowId" AND l."RetiredAt" IS NULL)
                ORDER BY f."ObservedAt" DESC NULLS LAST LIMIT 1) AS r
            """).ToListAsync(ct);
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
