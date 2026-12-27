using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// Writes what needs work in a review as SARIF 2.1.0, the format code hosts and editors read to show a finding on its line. The words are
/// those of the page and the CSV. Like the CSV it names files and lines and never holds a line of code.
/// </summary>
public static class CodeSarif
{
    /// <summary>The address the schema gives itself. A reader compares it and COVE never opens it.</summary>
    public const string Schema = "https://docs.oasis-open.org/sarif/sarif/v2.1.0/errata01/os/schemas/sarif-schema-2.1.0.json";
    /// <summary>The longest description of a rule that GitHub takes.</summary>
    private const int MaxDescription = 1024;
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    private sealed record Row(CodeFinding Finding, CodeDirection Says);

    public static byte[] Write(CodeBomSource review)
    {
        // Every finding of a line counts for its advice, also those that are no result.
        var lines = new CodeLineAdvice(review.Findings.Select(f => (f.Path, f.Line, f.RuleId, f.Function, f.Classification, f.Weakness is not null)));
        var rows = review.Findings.Where(NeedsWork).Select(f => new Row(f, lines.For(f))).ToList();
        var rules = rows.GroupBy(r => r.Finding.RuleId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var indexOf = rules.Select((g, i) => (g.Key, Index: i)).ToDictionary(r => r.Key, r => r.Index, StringComparer.Ordinal);
        var seen = new Dictionary<(string, string, string, string?), int>();
        var results = new JsonArray();
        foreach (var (finding, says) in rows)
        {
            var same = (finding.Path, finding.RuleId, finding.Function, finding.Algorithm);
            seen[same] = seen.GetValueOrDefault(same) + 1;
            results.Add(new JsonObject
            {
                ["ruleId"] = finding.RuleId,
                ["ruleIndex"] = indexOf[finding.RuleId],
                ["level"] = Level(finding),
                ["message"] = Text($"{says.Problem} {says.Advice}"),
                ["locations"] = new JsonArray(new JsonObject
                {
                    ["physicalLocation"] = new JsonObject
                    {
                        ["artifactLocation"] = new JsonObject { ["uri"] = Uri(finding.Path), ["uriBaseId"] = "%SRCROOT%" },
                        // The whole line. Where in it the name stands is not kept, so there is no last column.
                        ["region"] = new JsonObject { ["startLine"] = finding.Line, ["startColumn"] = 1, ["endLine"] = finding.Line },
                    },
                }),
                ["partialFingerprints"] = Fingerprints(finding, seen[same]),
                ["properties"] = Object(("what", CodeWords.What(finding.Function)), ("verdict", CodeWords.Verdict(finding.Classification, finding.Weakness)), ("algorithm", finding.Algorithm),
                    ("keyBits", finding.KeyBits), ("reason", finding.WeaknessReason ?? finding.UnknownReason), ("standard", says.Standard)),
            });
        }

        var invocation = new JsonObject { ["executionSuccessful"] = true, ["endTimeUtc"] = review.ReviewedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) };
        // Whoever has only the file must learn from it that something is missing.
        if (review.CutReason is { } cut) invocation["toolExecutionNotifications"] = new JsonArray(new JsonObject { ["level"] = "warning", ["message"] = Text(cut) });
        var log = new JsonObject
        {
            ["$schema"] = Schema,
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject { ["driver"] = new JsonObject { ["name"] = "COVE", ["version"] = review.RuleSetVersion, ["rules"] = new JsonArray([.. rules.Select(Rule)]) } },
                // What stands before the last slash keeps two projects of one repository apart.
                ["automationDetails"] = new JsonObject { ["id"] = $"cove/{review.Name.Replace('/', '-')}/{review.Id}" },
                ["invocations"] = new JsonArray(invocation),
                ["columnKind"] = "utf16CodeUnits",
                ["results"] = results,
                ["properties"] = Object(("review", review.Name), ("repository", review.RepositoryUrl), ("ref", review.RepositoryRef), ("algorithms", review.RegistryVersion)),
            }),
        };
        return Encoding.UTF8.GetBytes(log.ToJsonString(Format) + "\n");
    }

    /// <summary>The findings the page puts under what needs work. What is quantum-safe or not at risk is no result.</summary>
    private static bool NeedsWork(CodeFinding finding) =>
        finding.Classification is null or CryptoClass.Classical or CryptoClass.Unknown || CodeWords.IsWeak(finding.Classification, finding.Weakness);

    /// <summary>What has to go now is an error, also when it is not quantum-safe as well. What a quantum computer breaks later is a warning.</summary>
    private static string Level(CodeFinding finding) => finding.Classification is null || finding.Weakness is not null ? "error" : finding.Classification == CryptoClass.Classical ? "warning" : "note";

    /// <summary>
    /// The same for one finding in two reviews when the lines around it move: it rests on what tells findings of two reviews apart in COVE,
    /// the path, what it is and the algorithm, and on which of several like it in the file this one is. GitHub reads the first name only.
    /// </summary>
    private static JsonObject Fingerprints(CodeFinding finding, int number)
    {
        var text = string.Join('\n', finding.Path, finding.RuleId, finding.Function, finding.Algorithm, number.ToString(CultureInfo.InvariantCulture));
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return new() { ["primaryLocationLineHash"] = hash, ["coveFinding/v1"] = hash };
    }

    private static JsonNode Rule(IGrouping<string, Row> rule)
    {
        var worst = rule.Select(r => Level(r.Finding)).MinBy(l => l switch { "error" => 0, "warning" => 1, _ => 2 });
        var verdicts = rule.Select(r => CodeWords.Verdict(r.Finding.Classification, r.Finding.Weakness)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new JsonObject
        {
            ["id"] = rule.Key,
            ["shortDescription"] = Text($"{string.Join(", ", rule.Select(r => CodeWords.What(r.Finding.Function)).Distinct(StringComparer.Ordinal))}: {string.Join(", ", verdicts)}"),
            ["fullDescription"] = Text(Joined(rule.Select(r => r.Says.Problem))),
            ["help"] = Text(Joined(rule.Select(r => r.Says.Advice))),
            ["defaultConfiguration"] = new JsonObject { ["level"] = worst },
            ["properties"] = new JsonObject { ["tags"] = new JsonArray("cryptography") },
        };
    }

    /// <summary>Each sentence once, as many as fit.</summary>
    private static string Joined(IEnumerable<string?> texts) =>
        texts.OfType<string>().Distinct(StringComparer.Ordinal).Aggregate("", (all, text) => all.Length == 0 ? text : all.Length + 1 + text.Length > MaxDescription ? all : $"{all} {text}");

    /// <summary>A brace stands for a placeholder in SARIF, and a doubled one for itself.</summary>
    private static string Plain(string text) => text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
    private static JsonObject Text(string text) => new() { ["text"] = Plain(text) };

    /// <summary>A path from the root of the code as a relative address: a space or a # in a name is written with a percent sign.</summary>
    private static string Uri(string path) => string.Join('/', path.Split('/').Select(System.Uri.EscapeDataString));

    private static JsonObject Object(params (string Name, JsonNode? Value)[] fields) => new(fields.Where(f => f.Value is not null).Select(f => KeyValuePair.Create(f.Name, f.Value)));
}
