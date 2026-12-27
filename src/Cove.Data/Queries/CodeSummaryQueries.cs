using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>Kept findings that are alike. <paramref name="Algorithm"/> is text from somebody's code.</summary>
/// <param name="Weak">As <see cref="CodeGroup.IsWeak"/>.</param>
public sealed record CodeUseCount(string Function, string? Algorithm, string? Classification, bool Weak, int Count);

/// <summary>Several code reviews together. One review on its own is <see cref="CodeScanQueries"/>.</summary>
public sealed class CodeSummaryQueries(CoveDbContext db)
{
    /// <summary>The kept findings of these reviews, counted in the database by what they do, their algorithm and their verdict.</summary>
    public async Task<IReadOnlyList<CodeUseCount>> UsesAsync(IReadOnlyCollection<Guid> reviews, CancellationToken ct) => reviews.Count == 0 ? [] :
        await db.CodeScanFindings.AsNoTracking().Where(f => reviews.Contains(f.CodeScanId))
            .GroupBy(f => new { f.Function, f.Algorithm, f.Classification, Weak = f.Weakness != null && f.Classification != null && f.Classification != CryptoClass.Classical && f.Classification != CryptoClass.Unknown })
            .Select(g => new CodeUseCount(g.Key.Function, g.Key.Algorithm, g.Key.Classification, g.Key.Weak, g.Count())).ToListAsync(ct);
}
