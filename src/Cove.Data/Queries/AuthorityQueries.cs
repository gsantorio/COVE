using Cove.Data.Planning;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <param name="Total">All of them. The list holds the first <see cref="AuthorityQueries.MaxRows"/>, the last to end first.</param>
public sealed record OutlivingAuthoritiesDto(DateOnly ThreatDate, bool YearOnly, int Total, IReadOnlyList<CertificateDto> Items);

/// <summary>
/// Certificate authorities that are still valid when the site assumes a quantum computer exists, with a key such a computer breaks.
/// From that day on anyone could sign a certificate in their name, so each needs a successor before then.
/// </summary>
public sealed class AuthorityQueries(CoveDbContext db, InventoryQueries inventory, TimeProvider clock)
{
    public const int MaxRows = 100;

    /// <summary>
    /// Null when no threat date is set. An authority is one that stood above a server's certificate in a chain, or that the source of
    /// another certificate names as its issuer by fingerprint. A matching name alone is no proof, so it does not count.
    /// </summary>
    public async Task<OutlivingAuthoritiesDto?> OutlivingAsync(CancellationToken ct)
    {
        if (await PlanningQueries.ThreatDateAsync(db, clock.GetUtcNow(), ct) is not { Date: { } threat } set) return null;
        // From the first moment of the threat date, as the axis of the Certificates page draws it.
        var from = new DateTimeOffset(threat.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var held = await db.Certificates.AsNoTracking()
            .Where(c => c.NotAfter > from && (db.CertificateUses.Any(u => u.Sha256 == c.Sha256 && (u.Role == "intermediate" || u.Role == "root")) || db.Certificates.Any(x => x.IssuerSha256 == c.Sha256 && x.Sha256 != c.Sha256)))
            .OrderByDescending(c => c.NotAfter).ThenBy(c => c.Sha256).Select(c => new { c.Id, c.SubjectKeyAlgorithm, c.SubjectKeyBits }).ToListAsync(ct);
        // Its own key signs. A quantum-safe one keeps its word whoever signed the authority itself. A key that is not known stays on the list, named as that.
        var breakable = held.Where(c => AlgorithmRegistry.ClassifySignature(c.SubjectKeyAlgorithm, c.SubjectKeyBits) is var key && !AlgorithmRegistry.IsPqSelection(AlgorithmRegistry.Verdict(key.Classification, key.Weakness is not null))).Select(c => c.Id).ToList();
        var shown = breakable.Take(MaxRows).ToList();
        var items = shown.Count == 0 ? [] : await inventory.CertificatesAsync(null, null, null, ct, shown);
        return new(threat, set.YearOnly, breakable.Count, [.. items.OrderBy(c => shown.IndexOf(c.Id))]);
    }
}
