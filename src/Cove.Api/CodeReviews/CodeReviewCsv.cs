using Cove.Connectors.CodeScan;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Cove.Reporting.Writers;

namespace Cove.Api.CodeReviews;

/// <summary>A review as one table: a row for each finding, then a row for each library, in the words of the console.</summary>
public static class CodeReviewCsv
{
    private static readonly string[] Columns = ["row", "path", "line", "what", "algorithm", "keyBits", "verdict", "reason", "problem", "advice", "standard", "link", "library", "version", "ecosystem", "purpose"];

    public static string Write(CodeBomSource review, string? repositoryKind)
    {
        var advice = new CodeLineAdvice(review.Findings.Select(f => (f.Path, f.Line, f.RuleId, f.Function, f.Classification, f.Weakness is not null)));
        var rows = review.Findings.Select(f =>
        {
            var says = advice.For(f);
            return new object?[]
            {
                "finding", f.Path, f.Line, What(f.Function), f.Algorithm, f.KeyBits, Verdict(f.Classification, f.Weakness), f.WeaknessReason ?? f.UnknownReason, says.Problem, says.Advice, says.Standard,
                RepositoryAddress.LinkTo(review.RepositoryUrl, repositoryKind, review.RepositoryRef, f.Path, f.Line), null, null, null, null,
            };
        }).Concat(review.Libraries.Select(l => new object?[] { "library", l.DeclaredIn, null, null, null, null, Verdict(l), null, null, null, null, null, l.Name, l.Version, l.Ecosystem, l.Purpose })).ToList();
        // Whoever has only the file must learn from it that something is missing.
        if (review.CutReason is not null) rows.Add(["note", null, null, null, null, null, null, review.CutReason, null, null, null, null, null, null, null, null]);
        return CsvReportWriter.Table(new TableSection("codeReview", review.Name, null, [.. Columns.Select(c => new ReportColumn(c, c))], rows, rows.Count));
    }

    private static string What(string function) => function switch
    {
        CodeFunction.KeyExchange => "Key exchange",
        CodeFunction.Signature => "Signature",
        CodeFunction.Encryption => "Encryption",
        CodeFunction.Hash => "Hash",
        CodeFunction.TlsSetting => "TLS setting",
        CodeFunction.KeyGeneration => "Key generation",
        CodeFunction.HardCodedKey => "Key in the code",
        _ => function,
    };

    private static string Verdict(string? classification, string? weakness) => classification switch
    {
        _ when CodeGroup.IsWeak(classification, weakness) => "Weak today",
        null => "Replace this key",
        CryptoClass.Classical => "Not quantum-safe",
        CryptoClass.Hybrid or CryptoClass.PostQuantum => "Quantum-safe",
        CryptoClass.Unknown => "Not known",
        _ => "Not at risk",
    };

    private static string Verdict(CodeLibrary library) => library.Kind switch
    {
        CodeLibraryKind.PublicKey => "Needs a look",
        CodeLibraryKind.PostQuantum => "Offers post-quantum algorithms",
        _ => "Not at risk",
    };
}
