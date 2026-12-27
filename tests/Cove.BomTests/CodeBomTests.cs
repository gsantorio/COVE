using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;

namespace Cove.BomTests;

/// <summary>The bill of materials of a code review. Everything in it is made up.</summary>
public class CodeBomTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static CodeFinding Finding(string path, int line, string function, string? algorithm, string? classification, int? bits = null, string? weakness = null, string rule = "x") =>
        new(path, line, rule, function, algorithm, bits, classification, weakness, null, null, null);

    private static CodeBomSource Review(IReadOnlyList<CodeFinding> findings, IReadOnlyList<CodeLibrary>? libraries = null, string name = "Example payroll", string? cut = null) =>
        new(Guid.Parse("00000000-0000-4000-8000-000000000001"), name, At, "https://github.com/example/payroll", "v7", "r", "g", "l", cut, findings, libraries ?? []);

    private static JsonNode Write(CodeBomSource review)
    {
        var json = CodeBom.Export(review, "seed", At).Json;
        using var document = JsonDocument.Parse(json);
        Assert.True(CycloneDxSchemas.For("1.6").IsValid(document.RootElement));
        return JsonNode.Parse(json)!;
    }

    private static Dictionary<string, string> Properties(JsonNode component) => component["properties"]?.AsArray().ToDictionary(p => p!["name"]!.GetValue<string>(), p => p!["value"]!.GetValue<string>()) ?? [];
    private static List<string> Places(JsonNode component) => [.. component["evidence"]!["occurrences"]!.AsArray().Select(o => $"{o!["location"]}:{o["line"]} {o["additionalContext"]}")];

    [Fact]
    public void Each_algorithm_is_one_asset_with_its_places()
    {
        var bom = Write(Review([
            Finding("a.java", 3, "signature", "RSA", "classical", 2048), Finding("b.java", 9, "encryption", "rsa", "classical", 4096), Finding("b.java", 10, "hash", "MD5", "hash", weakness: "weak"),
            Finding("c.conf", 1, "tlsSetting", "X25519, P-256", "classical"), Finding("c.conf", 1, "tlsSetting", "X25519MLKEM768", "hybrid"), Finding("c.conf", 2, "tlsSetting", "TLSv1.3", "unknown", rule: "java.ssl-context"),
            Finding("d.java", 1, "keyExchange", "ML-KEM-768", "postQuantum"), Finding("d.java", 2, "encryption", "AES/GCM/NoPadding", "symmetric"),
            Finding("e.pem", 1, "hardCodedKey", null, null), Finding("e.java", 1, "signature", null, "unknown"),
        ]));
        var assets = bom["components"]!.AsArray().ToDictionary(c => c!["name"]!.GetValue<string>(), c => c!);
        Assert.Equal(["RSA", "MD5", "X25519", "P-256", "X25519MLKEM768", "TLSv1.3", "ML-KEM-768", "AES/GCM/NoPadding"], assets.Keys);
        Assert.All(assets.Values, a => Assert.Equal("cryptographic-asset", a["type"]!.GetValue<string>()));
        Assert.Equal(["a.java:3 signature, 2048 bits", "b.java:9 encryption, 4096 bits"], Places(assets["RSA"]));
        string? Primitive(string name) => assets[name]["cryptoProperties"]!["algorithmProperties"]?["primitive"]?.GetValue<string>();
        Assert.Equal(["signature", "hash", "unknown", "combiner", null, "kem", "ae"], new[] { "RSA", "MD5", "X25519", "X25519MLKEM768", "TLSv1.3", "ML-KEM-768", "AES/GCM/NoPadding" }.Select(Primitive));
        Assert.Equal("protocol", assets["TLSv1.3"]["cryptoProperties"]!["assetType"]!.GetValue<string>());
        Assert.Equal(0, assets["RSA"]["cryptoProperties"]!["algorithmProperties"]!["nistQuantumSecurityLevel"]!.GetValue<int>());
        Assert.Equal(("hash", "weak", "Use SHA-256 or SHA-3."), (Properties(assets["MD5"])["cove:code:verdict"], Properties(assets["MD5"])["cove:code:weakness"], Properties(assets["MD5"])["cove:code:advice"]));

        var root = bom["metadata"]!["component"]!;
        Assert.Equal("Example payroll", root["name"]!.GetValue<string>());
        Assert.Equal(("1", "1", "https://github.com/example/payroll", "v7"), (Properties(root)["cove:code:keysInTheCode"], Properties(root)["cove:code:usesWithoutAName"], Properties(root)["cove:code:repository"], Properties(root)["cove:code:ref"]));
        Assert.False(Properties(root).ContainsKey("cove:code:notComplete"));
        Assert.Equal(8, bom["dependencies"]![0]!["dependsOn"]!.AsArray().Count);
    }

    [Fact]
    public void An_asset_has_the_primitive_and_the_level_of_its_name()
    {
        var bom = Write(Review([
            Finding("a", 1, "signature", "MLDSA65-Ed25519-SHA512", "hybrid"), Finding("a", 2, "keyExchange", "X25519MLKEM768", "hybrid"), Finding("a", 3, "hash", "HmacSHA256", "hash"),
            Finding("a", 4, "encryption", "RC4", "symmetric", weakness: "disallowed"), Finding("a", 5, "encryption", "ChaCha20", "symmetric"), Finding("a", 6, "encryption", "ChaCha20-Poly1305", "symmetric"),
            Finding("a", 7, "keyExchange", "ML-KEM-768", "postQuantum"), Finding("a", 8, "signature", "ML-DSA-44", "postQuantum"), Finding("a", 9, "encryption", "AES-256-GCM", "symmetric"),
            Finding("a", 10, "keyExchange", "ML-KEM", "postQuantum"), Finding("a", 11, "keyExchange", "Kyber768", "postQuantum", weakness: "weak"), Finding("a", 12, "hash", "PBKDF2", "hash"), Finding("a", 13, "encryption", "Blowfish", "symmetric", weakness: "weak"),
        ]));
        Assert.Equal([("MLDSA65-Ed25519-SHA512", "signature", null), ("X25519MLKEM768", "combiner", null), ("HmacSHA256", "mac", null), ("RC4", "stream-cipher", null), ("ChaCha20", "stream-cipher", null), ("ChaCha20-Poly1305", "ae", null),
            ("ML-KEM-768", "kem", 3), ("ML-DSA-44", "signature", 2), ("AES-256-GCM", "ae", 5), ("ML-KEM", "kem", null), ("Kyber768", "kem", null), ("PBKDF2", "kdf", null), ("Blowfish", "block-cipher", null)],
            bom["components"]!.AsArray().Select(c => (c!["name"]!.GetValue<string>(), c["cryptoProperties"]!["algorithmProperties"]!["primitive"]!.GetValue<string>(), c["cryptoProperties"]!["algorithmProperties"]!["nistQuantumSecurityLevel"]?.GetValue<int?>())));
    }

    [Theory]
    [InlineData("npm", "@noble/curves", "1.4.0", "@noble", "curves", "1.4.0", "pkg:npm/%40noble/curves@1.4.0")]
    [InlineData("npm", "jose", "^5.2.0", null, "jose", null, "pkg:npm/jose")]
    [InlineData("npm", "jose", "5", null, "jose", null, "pkg:npm/jose")]
    [InlineData("pypi", "PyJWT", "==2.8.0", null, "PyJWT", "2.8.0", "pkg:pypi/pyjwt@2.8.0")]
    [InlineData("pypi", "argon2_cffi", ">=23", null, "argon2_cffi", null, "pkg:pypi/argon2-cffi")]
    [InlineData("maven", "org.bouncycastle:bcprov-jdk18on", "1.78", "org.bouncycastle", "bcprov-jdk18on", "1.78", "pkg:maven/org.bouncycastle/bcprov-jdk18on@1.78")]
    [InlineData("maven", "com.jcraft:jsch", "${jsch.version}", "com.jcraft", "jsch", null, "pkg:maven/com.jcraft/jsch")]
    [InlineData("go", "github.com/golang-jwt/jwt/v5", "v5.2.1", null, "github.com/golang-jwt/jwt/v5", "v5.2.1", "pkg:golang/github.com/golang-jwt/jwt/v5@v5.2.1")]
    [InlineData("nuget", "SSH.NET", "[2024.1.0]", null, "SSH.NET", "2024.1.0", "pkg:nuget/SSH.NET@2024.1.0")]
    public void A_library_has_its_package_address_and_only_an_exact_version(string ecosystem, string name, string written, string? space, string expected, string? version, string purl)
    {
        var bom = Write(Review([], [new(ecosystem, name, written, "a/x", "publicKey", "Example"), new(ecosystem, name, written, "b/x", "publicKey", "Example")]));
        var library = Assert.Single(bom["components"]!.AsArray())!;
        Assert.Equal(("library", space, expected, version, purl), (library["type"]!.GetValue<string>(), library["group"]?.GetValue<string>(), library["name"]!.GetValue<string>(), library["version"]?.GetValue<string>(), library["purl"]!.GetValue<string>()));
        Assert.Equal(["a/x: ", "b/x: "], Places(library));
        Assert.Equal(version is null ? written : null, Properties(library).GetValueOrDefault("cove:code:versionAsWritten"));
    }

    [Theory]
    [InlineData("nuget", "SSH.NET", "ssh.net", new[] { "2024.1.0" }, "2024.1.0:a,b0")]
    [InlineData("nuget", "SSH.NET", "SSH.NET", new[] { "2024.1.0", "2023.0.0" }, "-:a|2024.1.0:b0|2023.0.0:b1")]
    [InlineData("go", "github.com/golang-jwt/jwt/v4", "github.com/golang-jwt/jwt/v5", new[] { "v5.2.1" }, "-:a|v5.2.1:b0")]
    public void A_library_without_a_version_is_the_same_one_that_has_it_elsewhere(string ecosystem, string name, string same, string[] versions, string expected)
    {
        var bom = Write(Review([], [new(ecosystem, name, null, "a", "publicKey", "Example"), .. versions.Select((v, i) => new CodeLibrary(ecosystem, same, v, $"b{i}", "publicKey", "Example"))]));
        Assert.Equal(expected, string.Join('|', bom["components"]!.AsArray().Select(c => $"{c!["version"]?.GetValue<string>() ?? "-"}:{string.Join(',', c["evidence"]!["occurrences"]!.AsArray().Select(o => o!["location"]))}")));
    }

    [Fact]
    public void A_list_that_was_cut_is_counted_and_the_document_is_not_complete()
    {
        const string Cut = "This review lists 5,000 of 6,000 findings.", Lists = "Some long lists of algorithms were cut, so names at their end are missing.";
        IReadOnlyList<CodeFinding> findings = [Finding("a.conf", 1, "tlsSetting", "X25519, P-256, secp3…", "classical"), Finding("a.conf", 2, "tlsSetting", "X25519, P-256", "classical")];
        var bom = Write(Review(findings));
        Assert.Equal(["X25519", "P-256"], bom["components"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));
        var root = Properties(bom["metadata"]!["component"]!);
        Assert.Equal(("1", Lists), (root["cove:code:listsCut"], root["cove:code:notComplete"]));
        Assert.Equal($"{Cut} {Lists}", Properties(Write(Review(findings, cut: Cut))["metadata"]!["component"]!)["cove:code:notComplete"]);
        // A reason too long for a property is shortened and not lost.
        Assert.EndsWith("…", Properties(Write(Review(findings, cut: string.Concat(Enumerable.Repeat(Cut + " ", 9))))["metadata"]!["component"]!)["cove:code:notComplete"]);
        Assert.False(Properties(Write(Review([findings[1]]))["metadata"]!["component"]!).ContainsKey("cove:code:listsCut"));
    }

    [Fact]
    public void Long_paths_and_a_name_like_a_secret_do_not_stop_the_download()
    {
        var path = string.Concat(Enumerable.Repeat("folder/", 40)) + "secret=x.java";
        var bom = Write(Review([Finding(path, 1, "hash", "MD5", "hash", weakness: "weak")], name: "password: hunter2", cut: "This review lists 5,000 of 6,000 findings."));
        Assert.Equal([path + ":1 hash"], Places(bom["components"]![0]!));
        Assert.Equal("Code review", bom["metadata"]!["component"]!["name"]!.GetValue<string>());
        Assert.StartsWith("This review lists", Properties(bom["metadata"]!["component"]!)["cove:code:notComplete"]);
    }

    [Fact]
    public void A_line_that_offers_a_quantum_safe_group_too_is_not_told_to_offer_one()
    {
        var bom = Write(Review([
            Finding("c.conf", 1, "tlsSetting", "X25519", "classical"), Finding("c.conf", 1, "tlsSetting", "X25519MLKEM768", "hybrid"), Finding("d.conf", 4, "tlsSetting", "P-256", "classical"),
        ]));
        var assets = bom["components"]!.AsArray().ToDictionary(c => c!["name"]!.GetValue<string>(), c => c!);
        Assert.Equal("X25519 is still allowed next to a quantum-safe group.", Properties(assets["X25519"])["cove:code:problem"]);
        Assert.Equal("Remove X25519 once every client supports the quantum-safe group.", Properties(assets["X25519"])["cove:code:advice"]);
        Assert.False(Properties(assets["X25519"]).ContainsKey("cove:code:standard"));
        Assert.Equal("Add the hybrid group X25519MLKEM768. It needs TLS 1.3.", Properties(assets["P-256"])["cove:code:advice"]);
        foreach (var said in new[] { "problem", "advice", "standard" }) Assert.False(Properties(assets["X25519MLKEM768"]).ContainsKey("cove:code:" + said));
    }

    [Fact]
    public void An_asset_carries_the_problem_the_advice_and_the_standards_of_all_its_uses_once()
    {
        string[] functions = ["signature", "encryption", "keyExchange", "keyGeneration", "signature"];
        var rsa = Properties(Assert.Single(Write(Review([.. functions.Select((f, i) => Finding("a.java", i + 1, f, "RSA", "classical"))]))["components"]!.AsArray())!);
        Assert.StartsWith("This uses RSA signatures. A quantum computer can forge them. This uses RSA encryption. A quantum computer can break it. This uses RSA key exchange.", rsa["cove:code:problem"]);
        Assert.StartsWith("Sign with ML-DSA. SLH-DSA also works. Agree on a key with ML-KEM", rsa["cove:code:advice"]);
        Assert.Equal("FIPS 203, FIPS 204, FIPS 205", rsa["cove:code:standard"]);
        // The names of one setting are assets of their own, and each is told about itself. Neither is the only one.
        var assets = Write(Review([Finding("c.conf", 1, "tlsSetting", "X25519, P-256", "classical")]))["components"]!.AsArray();
        Assert.Equal(["This TLS setting allows X25519, which is not quantum-safe.", "This TLS setting allows P-256, which is not quantum-safe."], assets.Select(a => Properties(a!)["cove:code:problem"]));
    }

    [Fact]
    public void The_same_list_can_be_written_as_1_7()
    {
        var review = Review([Finding("a.java", 3, "signature", "RSA", "classical", 2048), Finding("c.conf", 2, "tlsSetting", "TLSv1.3", "unknown", rule: "java.ssl-context"), Finding("e.pem", 1, "hardCodedKey", null, null)], [new("npm", "jose", "5.2.0", "package.json", "publicKey", "Example")]);
        var (old, now) = (JsonNode.Parse(CodeBom.Export(review, "seed", At, eachUse: true).Json)!, JsonNode.Parse(CodeBom.Export(review, "seed", At, eachUse: true, CycloneDxSchemas.V17).Json)!);
        Assert.Equal(("1.6", "1.7"), (old["specVersion"]!.GetValue<string>(), now["specVersion"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(old["components"], now["components"]));
        Assert.NotEqual(old["serialNumber"]!.GetValue<string>(), now["serialNumber"]!.GetValue<string>());
    }

    [Fact]
    public void An_empty_review_is_still_a_valid_document() => Assert.Empty(Write(Review([]))["components"]!.AsArray());

    [Fact]
    public async Task COVE_can_import_what_it_wrote()
    {
        var json = CodeBom.Export(Review([Finding("a.java", 3, "signature", "RSA", "classical")], [new("npm", "jose", "5.2.0", "package.json", "publicKey", "Example")]), "seed", At).Json;
        var model = await Read.Model(json);
        Assert.Equal(["Example payroll", "RSA", "jose"], model.Components.Select(c => c.Name));
        Assert.Equal(("a.java:3", 1), (model.Components[1].FirstPlace, model.Components[1].Places));
        // The place and the line are kept. What a tool wrote beside them can be a line of code and is not.
        var again = Encoding.UTF8.GetString(CycloneDxExporter.Export(model, new("1.6", "seed", At)).Json);
        Assert.Contains("\"a.java\"", again);
        Assert.DoesNotContain("additionalContext", again);
    }
}
