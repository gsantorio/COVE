using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.CodeScan;
using Json.Schema;

namespace Cove.BomTests;

/// <summary>The SARIF file of a code review. Everything in it is made up.</summary>
public class CodeSarifTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The official schema is written for draft 4, which the validator does not know. It uses nothing that means something else in draft 7:
    /// no exclusiveMinimum or exclusiveMaximum, and one id, that of the schema itself.
    /// </summary>
    private static readonly JsonSchema Official = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(Repo.Root, "tests/Cove.BomTests/Sarif/sarif-schema-2.1.0.json")).Replace("http://json-schema.org/draft-04/schema#", "http://json-schema.org/draft-07/schema#", StringComparison.Ordinal),
        new BuildOptions { SchemaRegistry = new SchemaRegistry(), Dialect = Dialect.Draft07 });

    private static bool IsValid(JsonNode log) => Official.Evaluate(JsonSerializer.SerializeToElement(log), new EvaluationOptions { OutputFormat = OutputFormat.Flag, RequireFormatValidation = true }).IsValid;

    private static CodeFinding Finding(string path, int line, string function, string? algorithm, string? classification, string? weakness = null, string rule = "x", string? unknown = null) =>
        new(path, line, rule, function, algorithm, null, classification, weakness, null, unknown, "PLANTED LINE");

    private static JsonNode Write(IReadOnlyList<CodeFinding> findings, string? cut = null, string name = "Example payroll")
    {
        var log = JsonNode.Parse(CodeSarif.Write(new(Guid.Parse("00000000-0000-4000-8000-000000000001"), name, At, "https://github.com/example/payroll", "v7", "2026.12-7", "g", "l", cut, findings, [])))!;
        Assert.True(IsValid(log));
        return Assert.Single(log["runs"]!.AsArray())!;
    }

    private static string Text(JsonNode? node) => node!.GetValue<string>();
    private static JsonArray Results(JsonNode run) => run["results"]!.AsArray();
    private static string Mark(JsonNode? result) => Text(result!["partialFingerprints"]!["primaryLocationLineHash"]);

    [Fact]
    public void Each_finding_that_needs_work_is_one_result_with_its_level_and_the_words_of_the_page()
    {
        var run = Write([
            Finding("a.java", 3, "signature", "RSA", "classical", rule: "java.signature"), Finding("a.java", 9, "signature", "SHA1withRSA", "classical", "disallowed", "java.signature"),
            Finding("b.py", 2, "hash", "md5", "hash", "weak", "py.hash"), Finding("b.py", 4, "signature", null, "unknown", rule: "py.sign", unknown: CodeUnknown.NoName),
            Finding("k.pem", 1, "hardCodedKey", null, null, rule: "key.private-block"),
            // None of these is a result.
            Finding("c.py", 1, "keyExchange", "ML-KEM-768", "postQuantum", rule: "py.kem"), Finding("c.py", 2, "tlsSetting", "X25519MLKEM768", "hybrid", rule: "py.tls"),
            Finding("c.py", 3, "hash", "sha256", "hash", rule: "py.hash"), Finding("c.py", 4, "encryption", "AES-256-GCM", "symmetric", rule: "py.aes"),
        ]);
        Assert.Equal(["warning a.java:3", "error a.java:9", "error b.py:2", "note b.py:4", "error k.pem:1"], Results(run).Select(r =>
        {
            var place = r!["locations"]![0]!["physicalLocation"]!;
            return $"{Text(r["level"])} {Text(place["artifactLocation"]!["uri"])}:{place["region"]!["startLine"]}";
        }));
        Assert.Equal("This uses RSA signatures. A quantum computer can forge them. Sign with ML-DSA. SLH-DSA also works.", Text(Results(run)[0]!["message"]!["text"]));
        Assert.Equal(("Not quantum-safe", "RSA", "FIPS 204, FIPS 205"), (Text(Results(run)[0]!["properties"]!["verdict"]), Text(Results(run)[0]!["properties"]!["algorithm"]), Text(Results(run)[0]!["properties"]!["standard"])));

        var driver = run["tool"]!["driver"]!;
        Assert.Equal(("COVE", "2026.12-7"), (Text(driver["name"]), Text(driver["version"])));
        var rules = driver["rules"]!.AsArray();
        Assert.Equal(["java.signature", "key.private-block", "py.hash", "py.sign"], rules.Select(r => Text(r!["id"])));
        Assert.All(Results(run), r => Assert.Equal(Text(r!["ruleId"]), Text(rules[r["ruleIndex"]!.GetValue<int>()]!["id"])));
        Assert.Equal(("Signature: Not quantum-safe", "error"), (Text(rules[0]!["shortDescription"]!["text"]), Text(rules[0]!["defaultConfiguration"]!["level"])));
        // What GitHub requires of a rule and refuses when it is empty.
        Assert.All(rules, r => Assert.All(new[] { "shortDescription", "fullDescription", "help" }, field => Assert.InRange(Text(r![field]!["text"]).Length, 1, 1024)));
    }

    [Fact]
    public void It_names_files_and_lines_and_holds_no_line_of_code() =>
        Assert.DoesNotContain("PLANTED", Encoding.UTF8.GetString(CodeSarif.Write(new(Guid.Empty, "n", At, null, null, "r", "g", null, null, [Finding("a.java", 1, "signature", "RSA", "classical")], []))));

    [Fact]
    public void A_finding_keeps_its_fingerprint_when_lines_move_and_two_in_one_file_have_two()
    {
        var before = Results(Write([Finding("a.java", 3, "signature", "RSA", "classical"), Finding("a.java", 9, "signature", "RSA", "classical"), Finding("b.java", 3, "signature", "RSA", "classical"), Finding("a.java", 12, "signature", "ECDSA", "classical")])).Select(Mark).ToList();
        var after = Results(Write([Finding("a.java", 30, "signature", "RSA", "classical"), Finding("a.java", 31, "hash", "MD5", "hash", "weak", "y"), Finding("a.java", 90, "signature", "RSA", "classical"), Finding("b.java", 4, "signature", "RSA", "classical"), Finding("a.java", 120, "signature", "ECDSA", "classical")])).Select(Mark).ToList();
        Assert.Equal(4, before.Distinct().Count());
        Assert.Equal(before, after.Where((_, i) => i != 1));
    }

    [Fact]
    public void A_path_is_a_relative_address_and_a_brace_is_doubled()
    {
        var run = Write([Finding("src/my app/a#1:ü.java", 1, "signature", "Example{0}", "unknown", unknown: "Not in the list.")], name: "shop/web");
        Assert.Equal("src/my%20app/a%231%3A%C3%BC.java", Text(Results(run)[0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]));
        Assert.StartsWith("The name Example{{0}} is not known", Text(Results(run)[0]!["message"]!["text"]));
        // GitHub takes what stands before the last slash as the category.
        Assert.Equal("cove/shop-web/00000000-0000-4000-8000-000000000001", Text(run["automationDetails"]!["id"]));
    }

    [Fact]
    public void An_incomplete_review_says_so_and_an_empty_one_is_valid()
    {
        Assert.Equal("The scan stopped.", Text(Write([], "The scan stopped.")["invocations"]![0]!["toolExecutionNotifications"]![0]!["message"]!["text"]));
        Assert.Null(Write([])["invocations"]![0]!["toolExecutionNotifications"]);
    }

    [Fact]
    public void The_schema_refuses_what_is_wrong()
    {
        Assert.False(IsValid(JsonNode.Parse("""{"version":"2.1.0","runs":[{"tool":{"driver":{}}}]}""")!));
        Assert.False(IsValid(JsonNode.Parse("""{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"COVE"}},"results":[{"message":{"text":"x"},"level":"bad"}]}]}""")!));
        Assert.True(IsValid(JsonNode.Parse("""{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"COVE"}},"results":[]}]}""")!));
    }
}
