using System.Text;
using System.Text.Json;
using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>How the scanner tells one use from two, and an HMAC from a hash, whatever the language.</summary>
public sealed class CodeScannerEngineTests
{
    // --- one use or two ---

    /// <summary>Each finds on the line of both what it finds alone. Whether a rule looks for the name at all is not the question here.</summary>
    [Theory]
    [InlineData("a.py", "hashlib.sha256", "hashes.SHA1")]
    [InlineData("a.py", "hashlib.sha256", "hashes.SHA512")]
    [InlineData("a.py", "hmac.new(k, m, hashlib.md5)", "hashes.MD5")]
    [InlineData("a.go", "\"RS256\"", "x509.SHA1WithRSA")]
    [InlineData("a.java", "\"HmacMD5\"", "HashType.MD5")]
    [InlineData("a.java", "\"X25519\"", "CurveType.NIST_P256")]
    [InlineData("a.java", "\"P-256\"", "CurveType.NIST_P384")]
    [InlineData("a.c", "EVP_sha256()", "NID_sha512")]
    [InlineData("a.c", "NID_sha512", "MBEDTLS_MD_SHA384")]
    public void Two_different_names_on_a_line_are_two_uses(string file, string one, string other)
    {
        IEnumerable<string?> Found(string code) => Scan(file, code + "\n").Findings.Select(f => f.Algorithm).Order();
        Assert.Equal(Found($"f({one})").Concat(Found($"f({other})")).Order(), Found($"f({one}, {other})"));
    }

    [Fact]
    public void Two_ways_to_write_one_name_are_one_use() => Assert.Equal(["sha256"], Scan("a.py", "f(hashlib.sha256, hashes.SHA256)\n").Findings.Select(f => f.Algorithm));

    /// <summary>What version 0.5.0 found in each example of its tests, by its own scanner. A newer rule can add one, such as the hash beside a signature, and must not take one away.</summary>
    private const string Released = """
        a.java: keyGeneration AES symmetric
        a.java: tlsSetting TLSv1.3 unknown
        a.java: tlsSetting TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256 classical
        a.java: tlsSetting X25519MLKEM768 hybrid
        a.java: keyGeneration secp256r1 classical
        a.java: keyGeneration X25519 classical
        a.java: keyExchange ECDH classical
        a.java: keyExchange MLKEM postQuantum
        a.java: signature ml_dsa_65 postQuantum
        a.java: signature SLH-DSA postQuantum
        a.java: encryption AES symmetric
        a.java: hash SHA256 hash
        a.py: hash sha256 hash
        a.py: keyGeneration DH classical
        a.py: keyExchange ECDH classical
        a.py: signature ECDSA classical
        a.py: encryption RSA classical
        a.py: signature RSA classical
        a.py: encryption AES symmetric
        a.py: hash SHA256 hash
        a.py: hash SHA256 hash
        a.py: signature pkcs1_15 classical
        a.py: tlsSetting prime256v1 classical
        a.cs: keyGeneration RSACryptoServiceProvider classical
        a.cs: keyGeneration MLKem postQuantum
        a.cs: encryption Aes symmetric
        a.cs: hash SHA256 hash
        a.cs: hash SHA1 hash
        a.cs: tlsSetting TLS_AES_128_GCM_SHA256 symmetric
        a.c: keyGeneration X25519 classical
        a.c: keyGeneration P-256 classical
        a.c: keyGeneration RSA classical
        a.c: keyGeneration DH classical
        a.c: encryption RSA classical
        a.c: signature ECDSA classical
        a.c: keyExchange ML-KEM-768 postQuantum
        a.c: keyExchange ECDH classical
        a.c: signature ML-DSA-65 postQuantum
        a.c: encryption AES-256-GCM symmetric
        a.c: hash SHA256 hash
        a.c: hash SHA1 hash
        a.c: tlsSetting ECDHE-RSA-AES128-GCM-SHA256 classical
        a.c: signature ml_dsa_65 postQuantum
        a.c: keyExchange ml_kem_768 postQuantum
        a.go: keyGeneration ed25519 classical
        a.go: encryption RSA classical
        a.go: signature ecdsa classical
        a.go: encryption 3DES symmetric
        a.go: encryption chacha20poly1305 symmetric
        a.go: tlsSetting TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256 classical
        a.js: signature RSA-SHA256 classical
        a.java: encryption RSA classical
        a.py: encryption PKCS1_OAEP classical
        a.js: keyExchange modp14 classical
        a.js: hash sha256 hash
        a.js: keyExchange DH classical
        a.js: tlsSetting X25519MLKEM768 hybrid; tlsSetting X25519 classical
        a.js: tlsSetting ECDHE-RSA-AES128-GCM-SHA256 classical
        a.js: tlsSetting TLSv1.2 unknown
        a.js: encryption AES-GCM symmetric
        a.js: signature ECDSA classical
        a.js: keyExchange X25519 classical
        a.js: keyGeneration ed25519 classical
        a.js: hash sha256 hash
        a.js: keyExchange ml_kem768 postQuantum
        a.js: signature ml_dsa65 postQuantum
        a.conf: tlsSetting TLSv1.3 unknown
        a.cnf: tlsSetting ECDHE-RSA-AES128-GCM-SHA256 classical
        a.cnf: tlsSetting TLSv1.2 unknown
        """;

    [Fact]
    public void What_the_released_scanner_found_is_still_found()
    {
        var examples = typeof(CodeScannerTests).GetMethod(nameof(CodeScannerTests.Each_other_rule_finds_its_own_call_and_the_registry_knows_the_name))!.GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>().Select(a => a.GetData(null!).Single()).ToList();
        var expected = Released.Split('\n');
        Assert.InRange(examples.Count, expected.Length, 1000);
        foreach (var (example, wanted) in examples.Zip(expected))
        {
            var (file, uses) = wanted.Trim().Split(": ") is [var name, var list] ? (name, list) : throw new InvalidOperationException(wanted);
            Assert.Equal(file, example[1]);
            Assert.Subset(Scan(file, example[2] + "\n").Findings.Select(f => $"{f.Function} {f.Algorithm} {f.Classification}").ToHashSet(), uses.Split("; ").ToHashSet());
        }
    }

    // --- HMAC ---

    [Theory]
    [InlineData("a.py", "x = hmac.new(k, m, hashlib.sha1)", "hmacsha1", true)]
    [InlineData("a.py", "x = HMAC(k, hashes.SHA1(), b)", "hmacsha1", true)]
    [InlineData("a.py", "x = pbkdf2_hmac('sha1', p, s, 1)", "hmacsha1", true)]
    [InlineData("a.js", "x = pbkdf2Sync(p, s, 1, 32, 'sha1')", "hmacsha1", true)]
    [InlineData("a.js", "x = hkdfSync('sha1', p, s, i, 32)", "hmacsha1", true)]
    [InlineData("a.js", "hmac.start('sha1', k)", "hmacsha1", true)]
    [InlineData("a.js", "x = createHmac('sha1', k)", "hmacsha1", true)]
    [InlineData("a.java", "Mac.getInstance(\"HmacSHA1\");", "hmacsha1", true)]
    [InlineData("a.java", "f = SecretKeyFactory.getInstance(\"PBKDF2WithHmacSHA1\");", "hmacsha1", true)]
    [InlineData("a.kt", "val a = KeyProperties.KEY_ALGORITHM_HMAC_SHA1", "hmacsha1", true)]
    [InlineData("a.java", "Algorithm a = Algorithm.HMAC256(secret);", "hmacsha256", false)]
    [InlineData("a.go", "token := jwt.New(jwt.SigningMethodHS256)", "hmacsha256", false)]
    [InlineData("a.js", "x = { alg: 'HS256' }", "hmacsha256", false)]
    [InlineData("a.js", "x = createHmac('sha256', k)", "hmacsha256", false)]
    [InlineData("a.js", "x = createHash('sha256')", "sha256", false)]
    [InlineData("a.go", "h := hmac.New(sha1.New, key)", "hmacsha1", true)]
    [InlineData("a.go", "h := hmac.New(crypto.SHA1.New, key)", "hmacsha1", true)]
    [InlineData("a.go", "h := hkdf.New(sha256.New, secret, salt, info)", "hmacsha256", false)]
    [InlineData("a.go", "k := pbkdf2.Key(p, s, 4096, 32, sha1.New)", "hmacsha1", true)]
    [InlineData("a.c", "HMAC(EVP_sha1(), k, n, d, l, o, &z);", "hmacsha1", true)]
    [InlineData("a.c", "HMAC(EVP_get_digestbyname(\"sha1\"), k, n, d, l, o, &z);", "hmacsha1", true)]
    [InlineData("a.c", "PKCS5_PBKDF2_HMAC(p, strlen(p), s, 8, 1000,\n    EVP_sha1(), 32, out);", "hmacsha1", true)]
    [InlineData("a.c", "mbedtls_md_hmac(mbedtls_md_info_from_type(MBEDTLS_MD_SHA1), k, n, d, l, o);", "hmacsha1", true)]
    [InlineData("a.py", "s = pbkdf2_hmac(digest='sha1', secret=x)", "hmacsha1", true)]
    [InlineData("a.py", "s = hmac_oneshot(k, m, hashlib.sha1)", "hmacsha1", true)]
    [InlineData("a.py", "s = PBKDF2HMAC(\n    algorithm=hashes.SHA1(),\n    length=32)", "hmacsha1", true)]
    [InlineData("a.cs", "var k = Rfc2898DeriveBytes.Pbkdf2(p, s, 1000, HashAlgorithmName.SHA1, 32);", "hmacsha1", true)]
    [InlineData("a.java", "var mac = new HMac(new SHA1Digest());", "hmacsha1", true)]
    [InlineData("a.java", "f = SecretKeyFactory.getInstance(\"PBEWithHmacSHA1AndAES_128\");", "hmacsha1", true)]
    public void An_hmac_is_one_asset_of_its_own_and_has_its_own_sentence(string file, string code, string asset, bool old)
    {
        var finding = Assert.Single(Scan(file, code + "\n").Findings);
        Assert.Equal($"algorithm:{asset}:hash", Assert.Single(CodeBom.AssetsOf([finding], f => f)).Key);
        Assert.Equal(old ? "This HMAC uses SHA-1, which is out of date." : null, CodeAdvice.For(finding).Problem);
    }

    /// <summary>Tests of an Android app and of Django are tests, whatever their files are called.</summary>
    [Theory]
    [InlineData("app/src/androidTest/java/Sign.kt")]
    [InlineData("app/src/sharedTest/java/Sign.java")]
    [InlineData("lib/src/testFixtures/java/Sign.java")]
    [InlineData("shop/tests.py")]
    [InlineData("shop/conftest.py")]
    [InlineData("app/src/main/java/SignTests.kt")]
    public void More_folders_and_files_of_tests_are_skipped(string path)
    {
        var code = path.EndsWith(".py", StringComparison.Ordinal) ? "import hashlib\nhashlib.md5(b'x')\n" : "MessageDigest.getInstance(\"MD5\");\n";
        var result = CodeScannerTests.Scan(CodeScannerTests.Zip((path, code), ("app/src/main/java/Read.java", "MessageDigest.getInstance(\"SHA-256\");\n")));
        // The folder around everything is left out of the paths, so only the end is sure.
        Assert.EndsWith("main/java/Read.java", Assert.Single(result.Findings).Path, StringComparison.Ordinal);
        Assert.Equal([("tests", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
    }

    /// <summary>The owner's choice of 2026-12-27: code that a tool wrote is skipped like a library, and folders named testing or external are read.</summary>
    [Theory]
    [InlineData("api/generated/Client.java", false)]
    [InlineData("api/Generated/Client.java", false)]
    [InlineData("proto/keys.pb.go", false)]
    [InlineData("proto/keys_pb2.py", false)]
    [InlineData("Forms/Login.Designer.cs", false)]
    [InlineData("Api/Client.g.cs", false)]
    [InlineData("api/testing/Client.java", true)]
    [InlineData("api/external/Client.java", true)]
    [InlineData("api/generator/Client.java", true)]
    [InlineData("proto/pb.go", true)]
    public void Generated_code_is_skipped_and_folders_that_can_hold_real_code_are_read(string path, bool read)
    {
        var code = path.EndsWith(".py", StringComparison.Ordinal) ? "import hashlib\nhashlib.md5(b'x')\n" : path.EndsWith(".go", StringComparison.Ordinal) ? "h := md5.Sum(x)\n" : path.EndsWith(".cs", StringComparison.Ordinal) ? "MD5.Create();\n" : "MessageDigest.getInstance(\"MD5\");\n";
        var result = CodeScannerTests.Scan(CodeScannerTests.Zip((path, code), ("app/src/main/java/Read.java", "MessageDigest.getInstance(\"SHA-256\");\n")));
        Assert.Equal(read ? 2 : 1, result.Findings.Count);
        Assert.Equal(read ? [] : [("libraries", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
    }

    /// <summary>By its name alone, as in a review that an older rule made.</summary>
    [Theory]
    [InlineData("HS256", "hmacsha256")]
    [InlineData("HMAC256", "hmacsha256")]
    [InlineData("HmacSHA1", "hmacsha1")]
    [InlineData("HMAC_SHA1", "hmacsha1")]
    [InlineData("hmac-sha256", "hmacsha256")]
    [InlineData("PBKDF2WithHmacSHA1", "hmacsha1")]
    [InlineData("PBEwithHmacSHA1", "hmacsha1")]
    [InlineData("SHA256", "sha256")]
    public void The_hash_in_the_name_of_an_hmac_is_read(string name, string asset)
    {
        var finding = new CodeFinding("a.java", 1, "a.rule", CodeFunction.Hash, name, null, "hash", null, null, null, null);
        Assert.Equal($"algorithm:{asset}:hash", Assert.Single(CodeBom.AssetsOf([finding], f => f)).Key);
    }

    [Fact]
    public void A_token_and_an_hmac_with_the_same_hash_keep_a_readable_name_in_the_list()
    {
        var assets = CodeBom.AssetsOf(Scan("a.js", "x = { alg: 'HS256' }\ny = createHmac('sha256', k)\nz = createHash('sha256')\n").Findings, f => f);
        Assert.Equal(["HS256 2", "sha256 1"], assets.Select(a => $"{a.Name} {a.Rows.Count}"));
    }

    [Fact]
    public void The_hash_of_the_key_of_an_hmac_stays_a_hash() =>
        Assert.Equal(["HMAC-sha256", "sha1"], Scan("a.go", "h := hmac.New(sha256.New, sum(sha1.New))\n").Findings.Select(f => f.Algorithm).Order(StringComparer.Ordinal));

    // --- tables in Python ---

    [Theory]
    [InlineData("X = {\n    ec.SECP192R1().name: 'a',\n}")]
    [InlineData("X = {\n    'a': ec.SECP192R1(),\n    'b': ec.SECP224R1(),\n    'c': ec.SECP256R1(),\n}")]
    [InlineData("X = {'a': hashes.SHA1(), 'b': hashes.SHA256(), 'c': hashes.SHA512()}")]
    [InlineData("X = {'a': hashlib.sha1, 'b': hashlib.sha256, 'c': hashlib.sha512}")]
    [InlineData("X = {'a': algorithms.AES, 'b': algorithms.Camellia, 'c': algorithms.SM4}")]
    [InlineData("from hashlib import sha1, sha256, sha512\nX = {'a': sha1, 'b': sha256, 'c': sha512}")]
    [InlineData("X = {hashes.SHA1: 'a', hashes.SHA256: 'b', hashes.SHA512: 'c'}")]
    [InlineData("k = rsa.RSAPublicNumbers(e, n).public_key()")]
    public void A_table_or_a_key_that_is_loaded_is_no_use(string code) => Assert.Empty(Scan("a.py", code + "\n").Findings);

    [Theory]
    [InlineData("X = {'a': ec.SECP192R1(), 'b': ec.SECP256R1()}", 2)]
    [InlineData("X = {'alg': 'RS256', 'hash': hashes.SHA256(), 'curve': ec.SECP256R1()}", 3)]
    [InlineData("X = {'a': hashlib.sha1(x), 'b': hashlib.md5(x), 'c': hashlib.sha256(x)}", 3)]
    public void Two_rows_settings_and_calls_with_data_are_uses(string code, int uses) => Assert.Equal(uses, Scan("a.py", code + "\n").Findings.Count);

    // --- the rules file ---

    /// <summary>A file without these texts is not searched, so a wrong one would lose uses without a word.</summary>
    [Fact]
    public void Every_match_holds_a_text_its_rule_needs()
    {
        var examples = new[] { typeof(CodeScannerTests), typeof(CodeScannerNamesScriptTests), typeof(CodeScannerNamesCompiledTests), typeof(CodeScannerEngineTests) }.SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()).SelectMany(a => a.GetData(null!).Single().OfType<string>()).Distinct().ToList();
        var needy = CodeRules.Current.Rules.Where(r => r.Needs is not null).ToList();
        Assert.InRange(needy.Count, 50, 1000);
        foreach (var rule in needy)
        {
            var matches = examples.SelectMany(e => rule.Matcher.Matches(e)).Where(m => !m.Groups["skip"].Success).ToList();
            Assert.True(matches.Count > 0 || rule.Pattern.Contains("{0}", StringComparison.Ordinal), rule.Id);
            Assert.All(matches, m => Assert.True(rule.Needs!.Any(n => m.Value.Contains(n, StringComparison.OrdinalIgnoreCase)), $"{rule.Id}: {m.Value}"));
        }
        // Without this, one rule for a name makes every file pay for the pattern that looks for asides.
        Assert.All(CodeRules.Current.Rules.Where(r => r.Named && r.Kinds.Any(k => k is "java" or "kotlin" or "csharp" or "go" or "c")), r => Assert.NotNull(r.Needs));
    }

    [Fact]
    public void No_name_stands_twice_in_the_rules_file()
    {
        using var stream = typeof(CodeRules).Assembly.GetManifestResourceStream("code-rules.json")!;
        using var all = new MemoryStream();
        stream.CopyTo(all);
        var bytes = all.ToArray().AsSpan();
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        Assert.Empty(Twice(bytes));
        Assert.Equal(["a", "b"], Twice("""{"a": {"b": 1, "c": 2, "b": 3}, "a": [{"d": 1}, {"d": 1}]}"""u8).Order());
    }

    /// <summary>A reader into objects keeps the last of two equal names without a word.</summary>
    private static List<string> Twice(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        var (open, twice) = (new Stack<HashSet<string>>(), new List<string>());
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject) open.Push([]);
            else if (reader.TokenType == JsonTokenType.EndObject) open.Pop();
            else if (reader.TokenType == JsonTokenType.PropertyName && !open.Peek().Add(reader.GetString()!)) twice.Add(reader.GetString()!);
        }
        return twice;
    }
}
