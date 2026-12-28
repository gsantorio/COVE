using System.Text.Json;
using Cove.Connectors.CodeScan;
using Cove.Data.Pipeline;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record CodeSystemDto(Guid Id, string Name);
/// <param name="Ref">The branch, tag or commit that links use. Null: the default branch.</param>
public sealed record CodeRepositoryDto(string Url, string? Kind, string? Ref);
/// <summary>Each library once, however many files declare it.</summary>
public sealed record CodeLibraryCounts(int PublicKey, int PostQuantum, int NotAtRisk);
/// <summary>Uses by class. <paramref name="Weak"/> is not one more class: these uses are in the others too, and are left out of the total.</summary>
/// <param name="Weak">What is weak today and has no other verdict: MD5, or a withdrawn draft such as Dilithium. Of the findings COVE kept, because only they say so.</param>
public sealed record CodeCountsDto(int Classical, int Hybrid, int PostQuantum, int Symmetric, int Hash, int Unknown, int Keys, int Weak)
{
    public int Total => Classical + Hybrid + PostQuantum + Symmetric + Hash + Unknown + Keys;
    /// <summary>The weak ones among the hybrid and the post-quantum ones: withdrawn drafts and broken schemes.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int WeakPostQuantum { get; init; }
    /// <summary>Hybrid and post-quantum, without those.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int QuantumSafe => Math.Max(0, Hybrid + PostQuantum - WeakPostQuantum);
}
/// <param name="Earlier">How many older reviews of the same project there are. Always 0 in the list of one project.</param>
/// <param name="LibraryListVersion">Null for a review from before COVE read libraries: that it counts none then says nothing.</param>
public sealed record CodeScanDto(Guid Id, string Name, string FileName, CodeSystemDto? System, string UploadedBy, DateTimeOffset UploadedAt, int FilesRead, int FilesSkipped, CodeCountsDto Counts, string? CutReason, bool MayDelete,
    int Earlier, string Source, CodeRepositoryDto? Repository, CodeLibraryCounts Libraries, string? LibraryListVersion);
public sealed record CodeAlgorithmDto(string Algorithm, string Classification, bool Weak, int Count);
public sealed record CodePreviousDto(Guid Id, DateTimeOffset UploadedAt, string UploadedBy, CodeCountsDto Counts);
/// <summary>Against the review of the same project just before. <paramref name="NotQuantumSafe"/> is negative when there are fewer now.</summary>
/// <param name="Inexact">One of the two reviews is not complete, or they were read with different rules, so what only one of them read can count as new or gone.</param>
/// <param name="NewGroups">The new ones, by what they ask for.</param>
public sealed record CodeChangeDto(int New, int Gone, int NotQuantumSafe, bool Inexact, CodeGroupsDto NewGroups);
public sealed record CodeGroupsDto(int Attention, int QuantumSafe, int NotAtRisk);
public sealed record CodeScanDetailDto(CodeScanDto Summary, IReadOnlyList<CodeTally> Languages, IReadOnlyList<CodeTally> Skipped, int CommentLines, int FindingsKept, IReadOnlyList<CodeAlgorithmDto> Algorithms, string RuleSetVersion, string RegistryVersion,
    IReadOnlyList<CodeLibrary> Libraries, string? LibraryListVersion, CodePreviousDto? Previous, CodeChangeDto? Change, int Earlier, CodeGroupsDto Groups,
    IReadOnlyList<CodeFunctionCountsDto> ByFunction, IReadOnlyList<CodeHistoryPointDto> History);
/// <summary>Kept findings of one kind of use. Each is in one of the five.</summary>
/// <param name="NotQuantumSafe">With every key written in the code.</param>
public sealed record CodeFunctionCountsDto(string Function, int NotQuantumSafe, int Weak, int Unknown, int QuantumSafe, int NotAtRisk);
/// <param name="Complete">False when the review left files or findings unread, so its numbers can be too low.</param>
public sealed record CodeHistoryPointDto(Guid Id, DateTimeOffset UploadedAt, string? Ref, int NotQuantumSafe, int Keys, int Weak, int Unknown, int Total, bool Complete, string RuleSetVersion);
public sealed record CodeFindingDto(Guid Id, string Path, int Line, string RuleId, string Function, string? Algorithm, int? KeyBits, string? Classification, string? Weakness, string? WeaknessReason, string? UnknownReason, string? Text,
    string? Problem, string? Advice, string? Standard, string? Link, bool IsNew);
public sealed record CodeFindingPage(IReadOnlyList<CodeFindingDto> Items, int Total, string? NextCursor);
/// <summary>A finding of the review before that this one does not have any more.</summary>
public sealed record CodeGoneDto(string Path, string Function, string? Algorithm, string? Classification, bool Weak);
public sealed record CodeGonePage(IReadOnlyList<CodeGoneDto> Items, int Total);

/// <summary>All that is kept of one review, for a download.</summary>
public sealed record CodeExport(CodeBomSource Review, string? RepositoryKind, Guid SiteId);

/// <summary>What a review is saved with, whichever way its code came in. <paramref name="Source"/> is one of <see cref="CodeScanSource"/>.</summary>
/// <param name="Fetched">Where COVE fetched the code itself. For the audit trail.</param>
public sealed record CodeReviewRequest(string Name, string FileName, CodeSystemDto? System, string Who, string WhoName, string Source, string? RepositoryUrl = null, string? RepositoryKind = null, string? RepositoryRef = null, CodeFetched? Fetched = null);
/// <param name="Host">The name of the code host connection.</param>
public sealed record CodeFetched(string Host, string Repository);

/// <summary>The parts a review is read in: what needs work, what is quantum-safe, and what a quantum computer does not break.</summary>
public static class CodeGroup
{
    /// <summary>A key in the code, not quantum-safe, not known, or weak today.</summary>
    public const string Attention = "attention";
    public const string QuantumSafe = "quantumSafe";
    public const string NotAtRisk = "notAtRisk";
    public static readonly IReadOnlyList<string> All = [Attention, QuantumSafe, NotAtRisk];

    /// <inheritdoc cref="CodeWords.IsWeak"/>
    public static bool IsWeak(string? classification, string? weakness) => CodeWords.IsWeak(classification, weakness);

    /// <summary><see cref="Of(IQueryable{CodeScanFinding}, string)"/> says the same to the database.</summary>
    internal static string Of(string? classification, bool weak) => classification switch
    {
        null or CryptoClass.Classical or CryptoClass.Unknown => Attention,
        _ when weak => Attention,
        CryptoClass.Hybrid or CryptoClass.PostQuantum => QuantumSafe,
        _ => NotAtRisk,
    };

    internal static IQueryable<CodeScanFinding> Of(IQueryable<CodeScanFinding> q, string group) => group switch
    {
        Attention => q.Where(f => f.Classification == null || f.Classification == CryptoClass.Classical || f.Classification == CryptoClass.Unknown || f.Weakness != null),
        QuantumSafe => q.Where(f => f.Weakness == null && (f.Classification == CryptoClass.Hybrid || f.Classification == CryptoClass.PostQuantum)),
        _ => q.Where(f => f.Weakness == null && (f.Classification == CryptoClass.Symmetric || f.Classification == CryptoClass.HashFunction)),
    };
}

/// <summary>Code reviews of the site in scope. They are a list of their own: no readiness figure reads them.</summary>
public sealed class CodeScanQueries(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    public const int MaxRows = 500;
    public const int MaxGone = 200;
    public const int MaxHistory = 12;

    /// <summary>
    /// The newest review of each project, or of each project among the reviews tied to <paramref name="systemId"/>. With
    /// <paramref name="project"/>, the ID of any review: every review of that one's project. Null when the site has no such review.
    /// </summary>
    public async Task<IReadOnlyList<CodeScanDto>?> ListAsync(Guid? systemId, Guid? project, Func<CodeScan, bool> mayDelete, CancellationToken ct)
    {
        var all = db.CodeScans.AsNoTracking();
        if (systemId is not null) all = all.Where(s => s.SystemId == systemId);
        IQueryable<CodeScan> q;
        if (project is null)
            q = all.Where(s => !all.Any(o => o.NameKey == s.NameKey && (o.UploadedAt > s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) > 0))));
        else
        {
            if (await db.CodeScans.Where(s => s.Id == project).Select(s => s.NameKey).FirstOrDefaultAsync(ct) is not { } key) return null;
            q = all.Where(s => s.NameKey == key);
        }
        var rows = await q.OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(MaxRows).Select(s => new
        {
            Scan = s,
            Earlier = project != null ? 0 : db.CodeScans.Count(o => o.NameKey == s.NameKey && (o.UploadedAt < s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) < 0))),
        }).ToListAsync(ct);
        var names = await SystemNamesAsync([.. rows.Select(r => r.Scan)], ct);
        var weak = await WeakAsync([.. rows.Select(r => r.Scan.Id)], ct);
        return [.. rows.Select(r => Dto(r.Scan, names, mayDelete(r.Scan), r.Earlier, weak.GetValueOrDefault(r.Scan.Id)))];
    }

    /// <summary>How many kept findings of each review <see cref="CodeGroup.IsWeak"/> is true for. A review without one is left out.</summary>
    private Task<Dictionary<Guid, (int All, int PostQuantum)>> WeakAsync(IReadOnlyList<Guid> scans, CancellationToken ct) => db.CodeScanFindings.AsNoTracking()
        .Where(f => scans.Contains(f.CodeScanId) && f.Weakness != null && f.Classification != null && f.Classification != CryptoClass.Classical && f.Classification != CryptoClass.Unknown)
        .GroupBy(f => f.CodeScanId).Select(g => new { g.Key, Count = g.Count(), PostQuantum = g.Count(f => f.Classification == CryptoClass.Hybrid || f.Classification == CryptoClass.PostQuantum) }).ToDictionaryAsync(g => g.Key, g => (g.Count, g.PostQuantum), ct);

    /// <summary>The older reviews of the same project.</summary>
    private IQueryable<CodeScan> Before(CodeScan scan) =>
        db.CodeScans.AsNoTracking().Where(o => o.NameKey == scan.NameKey && (o.UploadedAt < scan.UploadedAt || (o.UploadedAt == scan.UploadedAt && o.Id.CompareTo(scan.Id) < 0)));

    private Task<CodeScan?> PreviousAsync(CodeScan scan, CancellationToken ct) => Before(scan).OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);

    /// <summary>
    /// What makes a finding the same one in another review: its path, what it is and its algorithm. A line number moves, so it does not count.
    /// As everywhere in COVE, upper and lower case are one. No algorithm is an algorithm of its own here.
    /// </summary>
    private static (string, string, string) Same(string path, string function, string? algorithm) => (path.ToUpperInvariant(), function, algorithm?.ToUpperInvariant() ?? "");

    /// <summary>
    /// The kept findings of one review in short, in their order. Two reviews are compared here and not in the database: right after a large
    /// review was saved, the database has no figures about it yet and compares every pair.
    /// </summary>
    private Task<List<CodeGoneDto>> ShortAsync(Guid id, CancellationToken ct) => db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id).OrderBy(f => f.Number)
        .Select(f => new CodeGoneDto(f.Path, f.Function, f.Algorithm, f.Classification, f.Weakness != null && f.Classification != null && f.Classification != CryptoClass.Classical && f.Classification != CryptoClass.Unknown)).ToListAsync(ct);

    private static HashSet<(string, string, string)> KeysOf(IEnumerable<CodeGoneDto> findings) => [.. findings.Select(f => Same(f.Path, f.Function, f.Algorithm))];

    private static List<CodeGoneDto> OnlyIn(IEnumerable<CodeGoneDto> findings, IEnumerable<CodeGoneDto> other)
    {
        var known = KeysOf(other);
        return [.. findings.Where(f => !known.Contains(Same(f.Path, f.Function, f.Algorithm)))];
    }

    private async Task<CodeChangeDto> ChangeAsync(CodeScan scan, CodeScan previous, CancellationToken ct)
    {
        var (now, before) = (await ShortAsync(scan.Id, ct), await ShortAsync(previous.Id, ct));
        var added = OnlyIn(now, before);
        int New(string group) => added.Count(f => CodeGroup.Of(f.Classification, f.Weak) == group);
        return new(added.Count, OnlyIn(before, now).Count, scan.Classical - previous.Classical, scan.CutReason is not null || previous.CutReason is not null || scan.RuleSetVersion != previous.RuleSetVersion || scan.RegistryVersion != previous.RegistryVersion,
            new(New(CodeGroup.Attention), New(CodeGroup.QuantumSafe), New(CodeGroup.NotAtRisk)));
    }

    /// <summary>What the review before had and this one does not, the first <see cref="MaxGone"/>. Null when the site has no such review.</summary>
    public async Task<CodeGonePage?> GoneAsync(Guid id, CancellationToken ct)
    {
        if (await db.CodeScans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } scan) return null;
        if (await PreviousAsync(scan, ct) is not { } previous) return new([], 0);
        var gone = OnlyIn(await ShortAsync(previous.Id, ct), await ShortAsync(id, ct));
        return new([.. gone.Take(MaxGone)], gone.Count);
    }

    /// <summary>Null when the site has no such review.</summary>
    public async Task<CodeExport?> ExportAsync(Guid id, CancellationToken ct)
    {
        if (await db.CodeScans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } scan) return null;
        var findings = await db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id).OrderBy(f => f.Number)
            .Select(f => new CodeFinding(f.Path, f.Line, f.RuleId, f.Function, f.Algorithm, f.KeyBits, f.Classification, f.Weakness, f.WeaknessReason, f.UnknownReason, null)).ToListAsync(ct);
        return new(new(scan.Id, scan.Name, scan.UploadedAt, scan.RepositoryUrl, scan.RepositoryRef, scan.RuleSetVersion, scan.RegistryVersion, scan.LibraryListVersion, scan.CutReason, findings, LibrariesOf(scan)), scan.RepositoryKind, scan.SiteId);
    }

    /// <summary>What changed since the review of the same project just before. Null when there is none, or when <paramref name="sender"/> did not send it.</summary>
    public async Task<CodeChangeDto?> ChangeAsync(Guid id, string sender, CancellationToken ct) =>
        await db.CodeScans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } scan && await PreviousAsync(scan, ct) is { } previous && previous.UploadedBy == sender ? await ChangeAsync(scan, previous, ct) : null;

    public async Task<CodeScanDetailDto?> FindAsync(Guid id, Func<CodeScan, bool> mayDelete, CancellationToken ct)
    {
        if (await db.CodeScans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } scan) return null;
        var findings = db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id);
        // No cut of its own: there are never more names than kept findings.
        var algorithms = await findings.Where(f => f.Algorithm != null && f.Classification != null).GroupBy(f => new { f.Algorithm, f.Classification, Weak = f.Weakness != null && f.Classification != CryptoClass.Classical && f.Classification != CryptoClass.Unknown })
            .Select(g => new { g.Key.Algorithm, g.Key.Classification, g.Key.Weak, Count = g.Count() }).OrderByDescending(g => g.Count).ThenBy(g => g.Algorithm).ToListAsync(ct);
        var classes = await findings.GroupBy(f => new { f.Function, f.Classification, Weak = f.Weakness != null }).Select(g => new { g.Key.Function, g.Key.Classification, g.Key.Weak, Count = g.Count() }).ToListAsync(ct);
        int Kept(string group) => classes.Where(c => CodeGroup.Of(c.Classification, c.Weak) == group).Sum(c => c.Count);
        CodeFunctionCountsDto CountsIn(string function)
        {
            int Of(Func<string?, bool, bool> which) => classes.Where(c => c.Function == function && which(c.Classification, c.Weak)).Sum(c => c.Count);
            return new(function, Of((c, _) => c is null or CryptoClass.Classical), Of((c, w) => w && Judged(c)), Of((c, _) => c == CryptoClass.Unknown),
                Of((c, w) => !w && c is CryptoClass.Hybrid or CryptoClass.PostQuantum), Of((c, w) => !w && c is CryptoClass.Symmetric or CryptoClass.HashFunction));
        }
        static bool Judged(string? c) => c is not (null or CryptoClass.Classical or CryptoClass.Unknown);
        var earlier = await Before(scan).CountAsync(ct);
        List<CodeScan> reviews = [scan, .. await Before(scan).OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(MaxHistory - 1).ToListAsync(ct)];
        var previous = reviews.ElementAtOrDefault(1);
        var weak = await WeakAsync([.. reviews.Select(r => r.Id)], ct);
        return new(Dto(scan, await SystemNamesAsync([scan], ct), mayDelete(scan), earlier, weak.GetValueOrDefault(id)), Read(scan.LanguagesJson), Read(scan.SkippedJson), scan.CommentLines, classes.Sum(c => c.Count),
            [.. algorithms.Select(a => new CodeAlgorithmDto(a.Algorithm!, a.Classification!, a.Weak, a.Count))], scan.RuleSetVersion, scan.RegistryVersion,
            LibrariesOf(scan), scan.LibraryListVersion, previous is null ? null : new(previous.Id, previous.UploadedAt, previous.UploadedByName, CountsOf(previous, weak.GetValueOrDefault(previous.Id))), previous is null ? null : await ChangeAsync(scan, previous, ct), earlier,
            new(Kept(CodeGroup.Attention), Kept(CodeGroup.QuantumSafe), Kept(CodeGroup.NotAtRisk)),
            [.. CodeFunction.All.Where(f => classes.Exists(c => c.Function == f)).Select(CountsIn)],
            [.. Enumerable.Reverse(reviews).Select(r => (Review: r, Counts: CountsOf(r, weak.GetValueOrDefault(r.Id)))).Select(r => new CodeHistoryPointDto(r.Review.Id, r.Review.UploadedAt, r.Review.RepositoryRef, r.Counts.Classical, r.Counts.Keys, r.Counts.Weak, r.Counts.Unknown, r.Counts.Total, !CodeScanner.LeftUnread(r.Review.CutReason), r.Review.RuleSetVersion))]);
    }

    /// <summary>Null when the site has no such review. <paramref name="after"/> is the number of the last finding already shown.</summary>
    public async Task<CodeFindingPage?> FindingsAsync(Guid id, string? group, IReadOnlyList<string> classifications, string? function, string? path, int after, int limit, CancellationToken ct, CryptoSubject? subject = null)
    {
        if (await db.CodeScans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } scan) return null;
        var q = db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id);
        if (group is not null) q = CodeGroup.Of(q, group);
        if (classifications.Count > 0) q = q.Where(f => classifications.Contains(f.Classification!));
        if (function is not null) q = q.Where(f => f.Function == function);
        if (path is not null) q = q.Where(f => Search.Has(f.Path, path));
        if (subject is not null)
        {
            var names = await db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id && f.Algorithm != null).Select(f => new { Algorithm = f.Algorithm!, f.KeyBits }).Distinct().ToListAsync(ct);
            var wanted = names.Where(n => WhereQueries.OfCode(subject, n.Algorithm, n.KeyBits) != UseMatch.No).Select(n => n.Algorithm + "\n" + n.KeyBits?.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
            q = q.Where(f => f.Algorithm != null && wanted.Contains(f.Algorithm + "\n" + (f.KeyBits == null ? "" : f.KeyBits.ToString())));
        }
        var total = await q.CountAsync(ct);
        var known = await PreviousAsync(scan, ct) is { } previous ? KeysOf(await ShortAsync(previous.Id, ct)) : null;
        var rows = await q.Where(f => f.Number > after).OrderBy(f => f.Number).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        // Read apart from the filters and the page: the other findings of the same line may be on neither.
        var classical = page.Where(f => f.Classification == CryptoClass.Classical).Select(f => f.Path).Distinct().ToList();
        var others = classical.Count == 0 ? [] : await db.CodeScanFindings.AsNoTracking().Where(f => f.CodeScanId == id && classical.Contains(f.Path) && (f.Classification == CryptoClass.Hybrid || f.Classification == CryptoClass.PostQuantum || f.Classification == CryptoClass.Unknown))
            .Select(f => new { f.Path, f.Line, f.RuleId, f.Function, f.Classification, Weak = f.Weakness != null }).ToListAsync(ct);
        var advice = new CodeLineAdvice(others.Select(f => (f.Path, f.Line, f.RuleId, f.Function, (string?)f.Classification, f.Weak)));
        return new([.. page.Select(f =>
            {
                var says = advice.For(new(f.Path, f.Line, f.RuleId, f.Function, f.Algorithm, f.KeyBits, f.Classification, f.Weakness, f.WeaknessReason, f.UnknownReason, null));
                return new CodeFindingDto(f.Id, f.Path, f.Line, f.RuleId, f.Function, f.Algorithm, f.KeyBits, f.Classification, f.Weakness, f.WeaknessReason, f.UnknownReason, f.Text, says.Problem, says.Advice, says.Standard,
                    RepositoryAddress.LinkTo(scan.RepositoryUrl, scan.RepositoryKind, scan.RepositoryRef, f.Path, f.Line), known?.Contains(Same(f.Path, f.Function, f.Algorithm)) == false);
            })],
            total, rows.Count > limit ? page[^1].Number.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    /// <summary>What a review can be tied to: the names of the systems and nothing else of them.</summary>
    public async Task<IReadOnlyList<CodeSystemDto>> SystemsAsync(CancellationToken ct) =>
        await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).ThenBy(s => s.Id).Select(s => new CodeSystemDto(s.Id, s.Name)).ToListAsync(ct);

    public Task<string?> SystemNameAsync(Guid id, CancellationToken ct) => db.Systems.AsNoTracking().Where(s => s.Id == id && s.RetiredAt == null).Select(s => (string?)s.Name).FirstOrDefaultAsync(ct);

    /// <summary>How the host of an address links to a line: known for the two public hosts, and for the host of a code host connection of this site.</summary>
    public async Task<string?> RepositoryKindAsync(string url, CancellationToken ct)
    {
        var host = new Uri(url).IdnHost;
        if (RepositoryAddress.KindOf(host) is { } known) return known;
        var hosts = await db.CodeHosts.AsNoTracking().Where(h => h.RemovedAt == null).OrderBy(h => h.Name).Select(h => new { h.Kind, h.BaseUrl }).ToListAsync(ct);
        return hosts.FirstOrDefault(h => Uri.TryCreate(h.BaseUrl, UriKind.Absolute, out var known) && string.Equals(known.IdnHost, host, StringComparison.OrdinalIgnoreCase))?.Kind;
    }

    public async Task<CodeScanDto> SaveAsync(CodeReviewRequest review, CodeScanResult result, string? requestId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var scan = new CodeScan
        {
            Name = review.Name,
            FileName = review.FileName,
            Source = review.Source,
            RepositoryUrl = review.RepositoryUrl,
            RepositoryKind = review.RepositoryKind,
            RepositoryRef = review.RepositoryRef,
            SystemId = review.System?.Id,
            UploadedBy = review.Who,
            UploadedByName = review.WhoName,
            UploadedAt = now,
            FilesRead = result.FilesRead,
            FilesSkipped = result.Skipped.Sum(s => s.Files),
            CommentLines = result.CommentLines,
            LanguagesJson = JsonSerializer.Serialize(result.Languages, Canonical.Json),
            SkippedJson = JsonSerializer.Serialize(result.Skipped, Canonical.Json),
            Classical = result.Counts.Classical,
            Hybrid = result.Counts.Hybrid,
            PostQuantum = result.Counts.PostQuantum,
            Symmetric = result.Counts.Symmetric,
            Hash = result.Counts.Hash,
            Unknown = result.Counts.Unknown,
            Keys = result.Counts.Keys,
            CutReason = result.CutReason,
            RuleSetVersion = result.RuleSetVersion,
            RegistryVersion = result.RegistryVersion,
            LibrariesJson = JsonSerializer.Serialize(result.Libraries.Take(CodeScan.MaxLibraries), Canonical.Json),
            LibraryListVersion = result.LibraryListVersion,
        };
        db.CodeScans.Add(scan);
        db.CodeScanFindings.AddRange(result.Findings.Select((f, i) => new CodeScanFinding
        {
            CodeScanId = scan.Id,
            Number = i + 1,
            Path = f.Path,
            Line = f.Line,
            RuleId = f.RuleId,
            Function = f.Function,
            Algorithm = f.Algorithm,
            KeyBits = f.KeyBits,
            Classification = f.Classification,
            Weakness = f.Weakness,
            WeaknessReason = f.WeaknessReason,
            UnknownReason = f.UnknownReason,
            Text = f.Text,
        }));
        // Counts only: a line of code, a path or an algorithm never goes to the audit trail.
        db.AuditEvents.Add(Audit.Event(site, now, "codeScan.uploaded", "codeScan", scan.Id.ToString(), requestId, new { scan.Name, scan.FilesRead, scan.FilesSkipped, findings = result.Counts.Total, scan.Source, codeHost = review.Fetched?.Host, repository = review.Fetched?.Repository }));
        await db.SaveChangesAsync(ct);
        var weak = result.Findings.Where(f => CodeGroup.IsWeak(f.Classification, f.Weakness)).ToList();
        return Dto(scan, review.System is null ? [] : new() { [review.System.Id] = review.System.Name }, true, await Before(scan).CountAsync(CancellationToken.None), (weak.Count, weak.Count(f => AlgorithmRegistry.IsPqSelection(f.Classification!))));
    }

    public Task<CodeScan?> ToDeleteAsync(Guid id, CancellationToken ct) => db.CodeScans.FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>The findings go with the review: the database deletes them with it.</summary>
    public async Task DeleteAsync(CodeScan scan, string? requestId, CancellationToken ct)
    {
        var findings = scan.Classical + scan.Hybrid + scan.PostQuantum + scan.Symmetric + scan.Hash + scan.Unknown + scan.Keys;
        db.CodeScans.Remove(scan);
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "codeScan.deleted", "codeScan", scan.Id.ToString(), requestId, new { scan.Name, scan.FilesRead, scan.FilesSkipped, findings }));
        await db.SaveChangesAsync(ct);
    }

    private async Task<Dictionary<Guid, string>> SystemNamesAsync(IReadOnlyList<CodeScan> scans, CancellationToken ct)
    {
        var ids = scans.Where(s => s.SystemId is not null).Select(s => s.SystemId!.Value).Distinct().ToList();
        return ids.Count == 0 ? [] : await db.Systems.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
    }

    private static IReadOnlyList<CodeTally> Read(string json) => JsonSerializer.Deserialize<List<CodeTally>>(json, Canonical.Json) ?? [];

    private static IReadOnlyList<CodeLibrary> LibrariesOf(CodeScan scan) => JsonSerializer.Deserialize<List<CodeLibrary>>(scan.LibrariesJson, Canonical.Json) ?? [];

    private static CodeCountsDto CountsOf(CodeScan s, (int All, int PostQuantum) weak) => new(s.Classical, s.Hybrid, s.PostQuantum, s.Symmetric, s.Hash, s.Unknown, s.Keys, weak.All) { WeakPostQuantum = weak.PostQuantum };

    private static CodeScanDto Dto(CodeScan s, Dictionary<Guid, string> systems, bool mayDelete, int earlier, (int All, int PostQuantum) weak)
    {
        var libraries = LibrariesOf(s);
        int Of(string kind) => libraries.Where(l => l.Kind == kind).DistinctBy(l => (l.Ecosystem, CodeLibraries.KeyOf(l.Ecosystem, l.Name))).Count();
        return new(s.Id, s.Name, s.FileName, s.SystemId is { } id && systems.TryGetValue(id, out var name) ? new(id, name) : null, s.UploadedByName, s.UploadedAt, s.FilesRead, s.FilesSkipped,
            CountsOf(s, weak), s.CutReason, mayDelete, earlier, s.Source, s.RepositoryUrl is null ? null : new(s.RepositoryUrl, s.RepositoryKind, s.RepositoryRef),
            new(Of(CodeLibraryKind.PublicKey), Of(CodeLibraryKind.PostQuantum), Of(CodeLibraryKind.NotAtRisk)), s.LibraryListVersion);
    }
}
