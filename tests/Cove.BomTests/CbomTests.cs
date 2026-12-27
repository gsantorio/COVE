using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.BomTests;

/// <summary>The rules of a cryptography list, and the document COVE writes for a system. Everything in it is made up.</summary>
public class CbomTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Bill = Guid.Parse("00000000-0000-4000-8000-0000000000b1");

    private static CbomAsset Asset(string name, string? classification, bool weak = false, string state = "observed", string origin = "observed", string type = "algorithm", string? function = "keyEstablishment", CbomSource? source = null) =>
        new(Cbom.KeyOf(type, Cbom.Bare(name), function), type, name, function, classification, weak, state, origin, "payroll.example.test:443", 2, At, At.AddHours(1), classification == "unknown" ? "Not in the registry." : null, source);

    private static JsonNode Write(IReadOnlyList<CbomAsset> assets, IReadOnlyList<string>? leftOut = null, string name = "Payroll", DateTimeOffset? asOf = null) =>
        Checked(SystemCbom.Export(new(Guid.Parse("00000000-0000-4000-8000-000000000001"), name, assets, At.AddDays(-1), At, asOf ?? At, true, leftOut ?? []), "seed", At).Json);

    private static JsonNode Checked(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.True(CycloneDxSchemas.For("1.6").IsValid(document.RootElement));
        return JsonNode.Parse(json)!;
    }

    private static Dictionary<string, string> Properties(JsonNode component) => component["properties"]?.AsArray().ToDictionary(p => p!["name"]!.GetValue<string>(), p => p!["value"]!.GetValue<string>()) ?? [];

    [Fact]
    public void One_algorithm_has_one_name_whatever_the_spelling()
    {
        string Key(string name) => Cbom.Canonical(AlgorithmRegistry.ClassifyDeclared(name).Algorithm, name);
        Assert.Equal(Key("x25519"), Key("X25519"));
        Assert.Equal(Key("P-256"), Key("prime256v1"));
        Assert.Equal(Key("ML-KEM-768"), Key("2.16.840.1.101.3.4.4.2"));
        Assert.Equal(Key("AES-256-GCM"), Key("aes_256_gcm"));
        Assert.NotEqual(Key("AES-128-GCM"), Key("AES-256-GCM"));
        Assert.NotEqual(Key("TLSv1.2"), Key("TLSv1.3"));
        Assert.NotEqual("", Key("---"));
        Assert.Equal(Cbom.BareProtocol("TLS 1.3"), Cbom.BareProtocol("TLSv1.3"));
        Assert.NotEqual(Cbom.BareProtocol("TLS 1.2"), Cbom.BareProtocol("TLS 1.3"));
    }

    [Fact]
    public void Two_lists_differ_by_key_and_not_by_how_an_asset_is_known()
    {
        CbomAsset[] left = [Asset("X25519", "classical"), Asset("MD5", "hash", true, function: "hash"), Asset("RSA", "classical", function: "signature")];
        CbomAsset[] right = [Asset("x25519", "classical", state: "declared", origin: "supplier"), Asset("X25519", "classical"), Asset("X25519MLKEM768", "hybrid"), Asset("RSA", "classical", function: "encryption")];
        var (added, gone, same) = Cbom.Compare(left, right);
        Assert.Equal(["RSA encryption", "X25519MLKEM768 keyEstablishment"], added.Select(a => $"{a.Name} {a.Function}"));
        Assert.Equal(["RSA signature", "MD5 hash"], gone.Select(a => $"{a.Name} {a.Function}"));
        // Counted as the rows are: X25519 is on the right twice, once for each way it is known.
        Assert.Equal(2, same);
        Assert.Equal(right.Length, added.Count + same);
    }

    [Fact]
    public void Each_asset_is_counted_once_and_a_broken_one_is_not_also_weak()
    {
        CbomAsset[] all = [Asset("SHA-1 RSA", "classical", true), Asset("X25519", "classical"), Asset("MD5", "hash", true), Asset("key", null, type: "key"), Asset("Q", "unknown"), Asset("ML-KEM-768", "postQuantum"), Asset("X25519MLKEM768", "hybrid"), Asset("AES", "symmetric")];
        Assert.Equal(new CbomCounts(8, 2, 1, 1, 1, 2), CbomCounts.Of(all));
        // A key that a bill names is not one written in the code.
        Assert.Equal(new CbomCounts(1, 0, 0, 0, 1, 0), CbomCounts.Of([Asset("signing-key", "unknown", origin: "supplier", type: "key")]));
        Assert.Equal(["key", "SHA-1 RSA", "X25519", "MD5", "Q", "ML-KEM-768", "X25519MLKEM768", "AES"], Cbom.Sorted(all.Reverse()).Select(a => a.Name));
    }

    [Theory]
    [InlineData("classical", "postQuantum", "classical")]
    [InlineData("postQuantum", "classical", "classical")]
    [InlineData("postQuantum", null, "unknown")]
    [InlineData("unknown", "classical", "classical")]
    [InlineData("postQuantum", "postQuantum", "postQuantum")]
    [InlineData("postQuantum", "hybrid", "postQuantum")]
    [InlineData("postQuantum", "hash", "unknown")]
    [InlineData("hash", "postQuantum", "unknown")]
    public void A_certificate_is_as_safe_as_its_weaker_half(string? key, string? signature, string expected) => Assert.Equal(expected, Cbom.OfCertificate(key, signature));

    [Fact]
    public void A_system_document_keeps_how_each_asset_is_known_and_where_it_comes_from()
    {
        var certificate = Asset("payroll.example.test", "classical", type: "certificate", function: null) with { Certificate = new(new string('a', 64), "payroll.example.test", "Example Test Issuing CA", At, At.AddYears(1)) };
        CbomAsset[] assets = [Asset("X25519", "classical"), Asset("X25519", "classical", state: "offered"), Asset("X25519", "classical", state: "declared", origin: "supplier", source: new("supplier", Bill, "Payroll Client 4.2.0")),
            certificate, Asset("TLS 1.3", "unknown", type: "protocol", function: null), Asset("Key written in the code", null, false, "declared", "code", "key", "hardCodedKey")];
        var bom = Write(assets, ["code"]);
        var components = bom["components"]!.AsArray();
        Assert.Equal(assets.Length, components.Count);
        Assert.All(components, c => Assert.Equal("cryptographic-asset", c!["type"]!.GetValue<string>()));
        Assert.Equal([("observed", "observed"), ("offered", "observed"), ("declared", "supplier"), ("observed", "observed"), ("observed", "observed"), ("declared", "code")],
            components.Select(c => Properties(c!)).Select(p => (p["cove:evidenceState"], p["cove:origin"])));
        Assert.Equal(["algorithm", "algorithm", "algorithm", "certificate", "protocol", "related-crypto-material"], components.Select(c => c!["cryptoProperties"]!["assetType"]!.GetValue<string>()));
        Assert.Equal("Payroll Client 4.2.0", Properties(components[2]!)["cove:source"]);
        Assert.Equal("key-agree", components[0]!["cryptoProperties"]!["algorithmProperties"]!["primitive"]!.GetValue<string>());
        Assert.Equal("payroll.example.test", components[3]!["cryptoProperties"]!["certificateProperties"]!["subjectName"]!.GetValue<string>());
        Assert.Equal("Not in the registry.", Properties(components[4]!)["cove:unknownReason"]);
        Assert.Equal("payroll.example.test:443", components[0]!["evidence"]!["occurrences"]![0]!["location"]!.GetValue<string>());

        Assert.Equal("COVE", bom["metadata"]!["tools"]!["components"]![0]!["name"]!.GetValue<string>());
        var root = Properties(bom["metadata"]!["component"]!);
        Assert.Equal(("2026-11-30T08:00:00Z", "2026-12-01T08:00:00Z", "code"), (root["cove:window:from"], root["cove:window:to"], root["cove:leftOut"]));
        Assert.Equal(assets.Length, bom["dependencies"]![0]!["dependsOn"]!.AsArray().Count);
    }

    [Fact]
    public void The_document_has_a_serial_number_of_its_own_that_follows_what_is_in_it()
    {
        string Serial(JsonNode bom) => bom["serialNumber"]!.GetValue<string>();
        var one = Serial(Write([Asset("X25519", "classical")]));
        Assert.StartsWith("urn:uuid:", one);
        Assert.Equal(one, Serial(Write([Asset("X25519", "classical")], asOf: At.AddDays(3))));
        Assert.NotEqual(one, Serial(Write([Asset("X25519", "classical", state: "offered")])));
        Assert.NotEqual(one, Serial(Write([Asset("X25519", "classical")], ["code"])));
    }

    [Fact]
    public void A_list_with_nothing_or_with_a_name_like_a_secret_is_still_a_valid_document()
    {
        Assert.Empty(Write([])["components"]!.AsArray());
        var bom = Write([Asset("password: hunter2", "unknown")], name: "password: hunter2");
        Assert.DoesNotContain("hunter2", bom.ToJsonString());
        Assert.Single(bom["components"]!.AsArray());
    }

    [Fact]
    public void A_place_with_a_name_like_a_secret_is_left_out_and_a_long_path_is_not()
    {
        static string Where(string where) => Assert.Single(Write([Asset("X25519", "classical") with { Where = where }])["components"]!.AsArray())!["evidence"]?["occurrences"]![0]!["location"]!.GetValue<string>() ?? "none";
        Assert.Equal("none", Where("config/password=example-value.txt:3"));
        Assert.Equal("none", Where("https://user:example@payroll.example.test/x"));
        var path = string.Concat(Enumerable.Repeat("folder/", 25)) + "Main.java:3";
        Assert.Equal(path, Where(path));
    }

    // ---------- One asset, one key ----------

    private static string OfCode(string function, string name) => Assert.Single(CodeBom.AssetsOf([Finding("a", 1, function, name, "classical")], f => f)).Key;
    private static string OfBill(string name, string? primitive = null, string? curve = null, string? mode = null, string? padding = null)
    {
        var use = AlgorithmRegistry.ClassifyDeclared(name, primitive);
        return Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Declared(use.Algorithm, name, curve, mode, padding).Canonical, use.Function);
    }
    private static string OfSuite(string suite, string function) => AlgorithmRegistry.ClassifyCipherSuite(suite).Where(p => p.Function == function)
        .Select(p => Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Canonical(p.Algorithm, p.Algorithm.ParameterSet ?? p.Algorithm.RawName), p.Function)).Single();

    [Fact]
    public void One_algorithm_has_one_key_whoever_names_it()
    {
        Assert.Equal(OfCode("signature", "P-256"), OfCode("signature", "X9_62_prime256v1"));
        Assert.Equal(OfCode("hash", "SHA-1"), OfCode("hash", "SHA"));
        Assert.Equal(OfCode("hash", "SHA1"), OfSuite("TLS_RSA_WITH_AES_128_CBC_SHA", CryptoFunction.Hash));
        Assert.Equal(OfCode("keyExchange", "DH"), OfCode("keyExchange", "DiffieHellman"));
        Assert.Equal(OfSuite("DES-CBC3-SHA", CryptoFunction.DataProtection), OfSuite("TLS_RSA_WITH_3DES_EDE_CBC_SHA", CryptoFunction.DataProtection));
        Assert.Equal(OfCode("encryption", "DESede/CBC/PKCS5Padding"), OfSuite("DES-CBC3-SHA", CryptoFunction.DataProtection));
        Assert.Equal(OfCode("keyExchange", "X25519"), OfBill("curve25519", "key-agree"));
        Assert.Equal(OfCode("signature", "ECDSA"), OfBill("ECDSA", "signature"));
        Assert.NotEqual(OfCode("signature", "RSA"), OfCode("encryption", "RSA"));
        Assert.NotEqual(OfCode("hash", "SHA-1"), OfCode("hash", "HmacSHA1"));
    }

    [Theory]
    [InlineData("nginx.protocols", "TLSv1.3", "TLS 1.3")]
    [InlineData("py.ssl-version", "TLSv1_3", "TLSv1.3")]
    [InlineData("cs.tls-version", "Tls12", "TLS 1.2")]
    [InlineData("go.tls-version", "VersionTLS13", "TLS 1.3")]
    [InlineData("openssl.tls-version", "TLS1_2_VERSION", "TLS 1.2")]
    [InlineData("nginx.protocols", "TLSv1", "TLS 1.0")]
    [InlineData("nginx.protocols", "SSLv3", "SSL 3.0")]
    public void A_TLS_version_in_code_is_the_one_a_bill_or_a_scan_names(string rule, string written, string elsewhere)
    {
        var asset = Assert.Single(CodeBom.AssetsOf([Finding("a", 1, "tlsSetting", written, "unknown", rule: rule)], f => f));
        // As the bills and the scans make theirs: a version has no use.
        Assert.Equal((CbomAssetType.Protocol, Cbom.KeyOf(CbomAssetType.Protocol, Cbom.BareProtocol(elsewhere), null)), (asset.AssetType, asset.Key));
        Assert.NotEqual(Cbom.BareProtocol("TLS 1.1"), Cbom.BareProtocol(written));
    }

    [Fact]
    public void An_SSH_name_with_its_maker_behind_it_is_the_same_algorithm()
    {
        Assert.Equal(OfBill("AES-256-GCM", "ae"), OfCode("encryption", "aes256-gcm@openssh.com"));
        Assert.Equal(OfBill("ChaCha20-Poly1305", "ae"), OfCode("encryption", "chacha20-poly1305@openssh.com"));
        Assert.NotEqual(OfCode("encryption", "aes128-gcm@openssh.com"), OfCode("encryption", "aes256-gcm@openssh.com"));
    }

    [Fact]
    public void An_HMAC_is_one_asset_whatever_the_language_and_never_its_hash()
    {
        CodeFinding[] findings =
        [
            Finding("a.java", 1, "hash", "HmacSHA1", "hash", weakness: "weak", rule: "java.mac"), Finding("a.cs", 1, "hash", "SHA1", "hash", weakness: "weak", rule: "cs.hmac-class"), Finding("a.js", 1, "hash", "sha1", "hash", weakness: "weak", rule: "node.hmac"),
            Finding("b.java", 1, "hash", "SHA-1", "hash", weakness: "weak", rule: "java.digest"), Finding("b.cs", 1, "hash", "SHA256", "hash", rule: "cs.hmac"), Finding("c.java", 1, "hash", "HmacSHA256", "hash", rule: "java.mac"),
        ];
        Assert.Equal(["HmacSHA1 3", "SHA-1 1", "HMAC-SHA256 2"], CodeBom.AssetsOf(findings, f => f).Select(a => $"{a.Name} {a.Rows.Count}"));
    }

    [Fact]
    public void Two_things_with_almost_one_name_are_two_assets()
    {
        static string Certificate(string subject, string issuer = "CN=Example Test Issuing CA") => Cbom.CanonicalCertificate(subject, issuer, At);
        Assert.NotEqual(Certificate("CN=app-11.example.test"), Certificate("CN=app1-1.example.test"));
        Assert.Equal(Certificate("CN=app-11.example.test"), Certificate(" cn=APP-11.example.test", "CN=EXAMPLE test issuing CA"));
        // Upper and lower case tell two files apart.
        Assert.Equal(2, CodeBom.AssetsOf([Finding("a/Key.pem", 1, "hardCodedKey", null, null), Finding("a/key.pem", 1, "hardCodedKey", null, null)], f => f).Count);
    }

    [Fact]
    public void The_curve_the_mode_and_the_padding_of_a_bill_tell_two_algorithms_apart()
    {
        Assert.NotEqual(OfBill("ECDSA", "signature", curve: "secp256r1"), OfBill("ECDSA", "signature", curve: "secp384r1"));
        Assert.Equal(OfBill("ECDSA", "signature", curve: "secp256r1"), OfBill("ECDSA", "signature", curve: "nist/P-256"));
        Assert.NotEqual(OfBill("AES-128", "block-cipher", mode: "cbc"), OfBill("AES-128", "block-cipher", mode: "gcm"));
        Assert.Equal(OfBill("AES-128-GCM", "ae"), OfBill("AES-128", "ae", mode: "gcm"));
        Assert.NotEqual(OfBill("RSA-2048", "pke", padding: "oaep"), OfBill("RSA-2048", "pke", padding: "pkcs1v15"));
        // What the name says already is not said twice, and "unknown" says nothing.
        static string Name(string name, string? curve = null, string? mode = null, string? padding = null) => Cbom.Declared(AlgorithmRegistry.ClassifyDeclared(name).Algorithm, name, curve, mode, padding).Name;
        Assert.Equal(["ECDSA-secp256r1", "ECDSA-P256", "x25519", "AES-128-CBC-PKCS7", "AES-256-GCM", "DES-EDE3-CBC"],
            new[] { Name("ECDSA", "secp256r1"), Name("ECDSA-P256", "secp256r1"), Name("x25519", "Curve25519"), Name("AES-128", null, "cbc", "pkcs7"), Name("AES-256-GCM", null, "gcm", "raw"), Name("DES-EDE3", null, "cbc", "unknown") });
    }

    // ---------- The assets of a code review ----------

    [Theory]
    [InlineData("encryption", "symmetric", "aes256-ctr, 3des-cbc", "3des-cbc")]
    [InlineData("keyExchange", "classical", "curve25519-sha256, diffie-hellman-group14-sha1", "diffie-hellman-group14-sha1")]
    [InlineData("tlsSetting", "classical", "ECDHE-RSA-AES128-GCM-SHA256, AES256-SHA", "AES256-SHA")]
    // The registry knows neither as weak. Which one it was is not known, so neither is called fine.
    [InlineData("encryption", "symmetric", "aes256-ctr, aes128-ctr", "aes256-ctr, aes128-ctr")]
    public void In_a_list_the_weak_one_is_marked_and_says_why(string function, string verdict, string written, string weak)
    {
        CodeFinding[] findings = [new("sshd_config", 1, "x", function, written, null, verdict, "disallowed", "The reason of the worst.", null, null)];
        var assets = CodeBom.AssetsOf(findings, f => f);
        Assert.Equal(weak.Split(", "), assets.Where(a => a.Weak).Select(a => a.Name));
        var bom = Checked(CodeBom.Export(new(Guid.NewGuid(), "Example", At, null, null, "r", "g", "l", null, findings, []), "seed", At, eachUse: true).Json);
        var said = bom["components"]!.AsArray().ToDictionary(c => c!["name"]!.GetValue<string>(), c => Properties(c!));
        Assert.All(written.Split(", "), n => Assert.Equal(weak.Split(", ").Contains(n), said[n].ContainsKey("cove:code:weakness")));
        Assert.All(weak.Split(", "), n => Assert.Contains("problem", string.Join(' ', said[n].Keys)));
    }

    [Fact]
    public void A_list_that_lost_its_weak_name_does_not_mark_the_good_ones()
    {
        // The name cut off is AES256-SHA, the weak one. The registry knows none of those kept as weak.
        const string Kept = "ECDHE-RSA-AES128-GCM-SHA256, ECDHE-RSA-AES256-GCM-SHA384";
        static IEnumerable<string> Weak(string written) => CodeBom.AssetsOf([Finding("a.conf", 1, "tlsSetting", written, "classical", weakness: "weak")], f => f).Where(a => a.Weak).Select(a => a.Name);
        Assert.Equal(2, CodeBom.AssetsOf([Finding("a.conf", 1, "tlsSetting", Kept + ", AES2…", "classical", weakness: "weak")], f => f).Count);
        Assert.Empty(Weak(Kept + ", AES2…"));
        Assert.Equal(["AES256-SHA"], Weak("AES256-SHA, " + Kept + ", ECD…"));
        Assert.Equal(2, Weak(Kept).Count());
    }

    private static CodeFinding Finding(string path, int line, string function, string? algorithm, string? classification, int? bits = null, string? weakness = null, string rule = "x", string? unknown = null) =>
        new(path, line, rule, function, algorithm, bits, classification, weakness, null, unknown, null);

    [Fact]
    public void A_review_has_as_many_assets_in_its_list_as_in_its_file()
    {
        CodeFinding[] findings =
        [
            Finding("a.java", 3, "signature", "RSA", "classical", 2048), Finding("b.java", 9, "encryption", "rsa", "classical", 2048), Finding("b.java", 12, "encryption", "RSA", "classical", 4096), Finding("c.java", 1, "encryption", "RSA", "classical", 2048),
            Finding("c.conf", 1, "tlsSetting", "X25519, prime256v1", "classical"), Finding("d.conf", 1, "tlsSetting", "P-256", "classical"), Finding("c.conf", 2, "tlsSetting", "TLSv1.3", "unknown", rule: "java.ssl-context", unknown: "A version."),
            Finding("e.pem", 1, "hardCodedKey", null, null), Finding("e.pem", 30, "hardCodedKey", null, null), Finding("f.pem", 1, "hardCodedKey", null, null),
            Finding("g.java", 1, "signature", null, "unknown", unknown: "It is set in a variable."), Finding("g.java", 4, "hash", "MD5", "hash", weakness: "weak"),
        ];
        var assets = CodeBom.AssetsOf(findings, f => f);
        Assert.Equal(["RSA (2048 bits) signature 1", "rsa (2048 bits) encryption 2", "RSA (4096 bits) encryption 1", "X25519 tlsSetting 1", "prime256v1 tlsSetting 2", "TLSv1.3 tlsSetting 1", "Key written in the code hardCodedKey 2", "Key written in the code hardCodedKey 1", "Algorithm not named signature 1", "MD5 hash 1"],
            assets.Select(a => $"{a.Name} {a.Function} {a.Rows.Count}"));
        Assert.Equal(assets.Count, assets.Select(a => a.Key).Distinct().Count());
        Assert.Equal(["MD5"], assets.Where(a => a.Weak).Select(a => a.Name));
        var noVerdict = Assert.Single(CodeBom.AssetsOf([Finding("a.java", 1, "signature", "Example-9", null)], f => f));
        Assert.Equal(("unknown", true), (noVerdict.Classification, noVerdict.UnknownReason is not null));
        Assert.Equal("It is set in a variable.", assets.Single(a => a.Name == "Algorithm not named").UnknownReason);

        var bom = Checked(CodeBom.Export(new(Guid.NewGuid(), "Example payroll", At, null, null, "r", "g", "l", null, findings, [new("npm", "jose", "5.2.0", "package.json", "publicKey", "Example")]), "seed", At, eachUse: true).Json);
        var components = bom["components"]!.AsArray();
        Assert.Equal(assets.Select(a => a.Name), components.Where(c => c!["type"]!.GetValue<string>() == "cryptographic-asset").Select(c => c!["name"]!.GetValue<string>()));
        Assert.Contains(components, c => c!["type"]!.GetValue<string>() == "library");
    }
}
