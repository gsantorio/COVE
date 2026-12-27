using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>What the scanner must not do: keep a secret, stall, or leave something out without saying so.</summary>
public sealed class CodeScannerSafetyTests
{
    // --- what a kept line may hold ---

    [Theory]
    [InlineData("a.go", """b, _ := aes.NewCipher([]byte("example key 1234"))""")]
    [InlineData("a.go", """b, _ := des.NewCipher([]byte("12345678"))""")]
    [InlineData("a.go", """m := hmac.New(sha256.New, []byte("hunter2")); s := sha256.Sum256(b)""")]
    [InlineData("a.js", "crypto.createHmac('sha256', 'my-webhook-secret')")]
    [InlineData("a.js", "crypto.createCipheriv('aes-128-cbc', Buffer.from('sixteen byte key'), iv)")]
    [InlineData("a.py", "c = AES.new('This is a key123', AES.MODE_CBC, iv)")]
    [InlineData("a.py", "m = hmac.new(b'hunter2', body, hashlib.sha256()).digest()")]
    [InlineData("a.c", """EVP_EncryptInit_ex(c, EVP_aes_128_cbc(), NULL, "0123456789abcdef", iv);""")]
    [InlineData("a.c", """EVP_DecryptInit(c, EVP_aes_128_cbc(), (unsigned char *)"0123456789abcdef", iv);""")]
    [InlineData("a.c", """HMAC(EVP_sha256(), "hunter2", 7, d, n, md, &len);""")]
    public void A_key_given_to_the_call_itself_is_reported_and_its_line_not_kept(string file, string code)
    {
        var found = Scan(file, code).Findings;
        Assert.Contains(found, f => f.Function == CodeFunction.HardCodedKey);
        Assert.Contains(found, f => f.Function != CodeFunction.HardCodedKey);
        Assert.All(found, f => Assert.Null(f.Text));
    }

    [Theory]
    [InlineData("a.go", """s := sha256.Sum256([]byte("hunter2"))""", """s := sha256.Sum256([]byte("…"))""")]
    [InlineData("a.js", "createHash('md5').update('hunter2')", "createHash('md5').update('…')")]
    [InlineData("a.js", "createHash('md5').update(`hunter2 ${x}`)", "createHash('md5').update(`…`)")]
    [InlineData("a.js", "createHash('md5').update(`hunter2", "createHash('md5').update(`…")]
    [InlineData("a.js", """s.replace(/"/g, x); createHash('md5').update("hunter2")""", """s.replace(/…/g, x); createHash('md5').update("…")""")]
    [InlineData("a.js", """don't("hunter2"); createHash("md5")""", "don'…")]
    [InlineData("a.py", """hashlib.md5(x); password = "it's-hunter2" """, """hashlib.md5(x); password = "…" """)]
    [InlineData("a.java", """open("jdbc:postgresql://user:hunter2@db.example.test/pay", MessageDigest.getInstance("MD5"));""", """open("…", MessageDigest.getInstance("MD5"));""")]
    [InlineData("a.java", """get("https://example.test/?token=hunter2", Cipher.getInstance("RSA/ECB/PKCS1Padding"));""", """get("…", Cipher.getInstance("RSA/ECB/PKCS1Padding"));""")]
    [InlineData("a.java", """Cipher.getInstance("AES"); // prod password: hunter2""", """Cipher.getInstance("AES");""")]
    [InlineData("a.java", """MessageDigest.getInstance(name); log("aes-hunter2", "my sha256 password", "rsa hunter2", "HMAC-hunter2");""", """MessageDigest.getInstance(name); log("…", "…", "…", "…");""")]
    [InlineData("a.java", """MessageDigest.getInstance(name); log("sha256-hunter2", "AES256hunter2", "ecdsa.hunter2", "RSA2048x");""", """MessageDigest.getInstance(name); log("…", "…", "…", "…");""")]
    [InlineData("a.cs", """var p = @"c:\"; MD5.HashData(Get("hunter2"));""", """var p = @"…"; MD5.HashData(Get("…"));""")]
    [InlineData("a.cs", """"MD5.HashData(Get("""hunter"2"""));"""", """"MD5.HashData(Get("""…"""));"""")]
    [InlineData("a.go", """md5.Sum(x, `c:\`, "hunter2")""", """md5.Sum(x, `…`, "…")""")]
    [InlineData("a.conf", "ssl_ciphers ECDHE-RSA-AES128-GCM-SHA256; set $password hunter2;", "ssl_ciphers ECDHE-RSA-AES128-GCM-SHA256; set $password …")]
    [InlineData("a.conf", "ssl_ciphers ECDHE-RSA-AES128-GCM-SHA256; db_password = hunter2", "ssl_ciphers ECDHE-RSA-AES128-GCM-SHA256; db_password = …")]
    [InlineData("a.conf", "ssl_protocols TLSv1.3; proxy_set_header api_key hunter2;", "ssl_protocols TLSv1.3; proxy_set_header api_key …")]
    [InlineData("a.conf", "ssl_protocols TLSv1.3; url https://user:hunter2@db.example.test/;", "ssl_protocols TLSv1.3; url https://…@db.example.test/;")]
    [InlineData("a.conf", "ssl_ciphers 'HIGH:ECDHE-RSA-CHACHA20-POLY1305-SHA256:!aNULL';", "ssl_ciphers 'HIGH:ECDHE-RSA-CHACHA20-POLY1305-SHA256:!aNULL';")]
    [InlineData("a.c", """const char *c = "ECDHE-RSA-AES128-SHA"; log("hunter2");""", """const char *c = "ECDHE-RSA-AES128-SHA"; log("…");""")]
    [InlineData("A.java", """s.setEnabledCipherSuites(new String[] { "TLS_AES_128_GCM_SHA256", "hunter2" });""", """s.setEnabledCipherSuites(new String[] { "TLS_AES_128_GCM_SHA256", "…" });""")]
    [InlineData("A.java", """s.setNamedGroups(new String[] { "x25519", "hunter2" });""", """s.setNamedGroups(new String[] { "x25519", "…" });""")]
    [InlineData("a.c", """SSL_CTX_set_cipher_list(ctx, "https://bob:hunter2@example.test/?c=ECDHE-RSA-AES128-SHA");""", """SSL_CTX_set_cipher_list(ctx, "…");""")]
    [InlineData("a.c", """SSL_CTX_set1_groups_list(ctx, "x25519:hunter2");""", """SSL_CTX_set1_groups_list(ctx, "…");""")]
    public void A_kept_line_holds_names_of_algorithms_and_no_other_quoted_text(string file, string code, string expected)
    {
        var found = Scan(file, code).Findings;
        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.Equal(expected.Trim(), f.Text));
    }

    /// <summary>Rules that read a list take only names of algorithms from it. The secrets are made up.</summary>
    [Theory]
    [InlineData("a.c", """const char *url = "https://bob:hunter2@example.test/?c=ECDHE-RSA-AES128-SHA";""")]
    [InlineData("a.c", """p = "psk hunter2 TLS_AES_128_GCM_SHA256";""")]
    [InlineData("a.c", """#define AUTH "hunter2:DHE-RSA-AES128-SHA:!aNULL" """)]
    [InlineData("a.c", """const char *e = "ECDHE-ECDSA-AES128-SHA:Hunter2";""")]
    [InlineData("a.c", """SSL_CTX_set_ciphersuites(ctx, "TLS_AES_128_GCM_SHA256:hunter2");""")]
    [InlineData("a.c", """SSL_set1_curves_list(ssl, "P-256:hunter2");""")]
    [InlineData("A.java", """s.setEnabledProtocols(new String[] { "TLSv1.2", "hunter2" });""")]
    [InlineData("A.kt", """s.enabledCipherSuites = arrayOf("TLS_AES_128_GCM_SHA256", "hunter2")""")]
    [InlineData("A.kt", """s.namedGroups = arrayOf("hunter2", "x25519")""")]
    [InlineData("A.java", """System.setProperty("jdk.tls.namedGroups", "x25519, hunter2");""")]
    [InlineData("A.java", """System.setProperty("jdk.tls.namedGroups", "hunter2");""")]
    [InlineData("A.java", """client.cipherSuites("TLS_AES_128_GCM_SHA256", "hunter2");""")]
    [InlineData("a.go", """cfg := &tls.Config{CipherSuites: []uint16{tls.TLS_AES_128_GCM_SHA256, get("hunter2")}}""")]
    [InlineData("a.go", """cfg := &tls.Config{CurvePreferences: []tls.CurveID{tls.X25519, get("hunter2")}}""")]
    [InlineData("a.go", """cfg.KeyExchanges = []string{"curve25519-sha256", "hunter2"}""")]
    [InlineData("A.java", """config.setHostKeyAlgorithms("ssh-ed25519,hunter2");""")]
    public void No_secret_becomes_the_name_of_an_algorithm(string file, string code) => Assert.All(Scan(file, code + "\n").Findings, f =>
    {
        Assert.DoesNotContain("hunter2", f.Algorithm ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hunter2", f.Text ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hunter2", f.UnknownReason ?? "", StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>Lines on which code and text cannot be told apart by reading them alone. Only the names of the algorithms stay. The words are made up.</summary>
    [Theory]
    [InlineData("A.java", "String s = \"\"\"\n  export PW=Zebra9pass; openssl \"SHA256withRSA\"\n  \"\"\";")]
    [InlineData("A.java", "String s = \"\"\"\n  a \\\"\"\" b\n  Zebra9pass \"HmacSHA256\" \"\"\"; g();")]
    [InlineData("A.kt", """val s = "pw ${f("Zebra9pass")} x"; val alg = "RS256" """)]
    [InlineData("A.kt", "val s = \"\"\"\n  Zebra9pass ${f(\"x\")} \"HmacSHA256\"\n  \"\"\"")]
    [InlineData("a.go", "s := `\ndsn=bob:Zebra9pass@tcp(db)/x?alg=\"RS256\"\n`")]
    [InlineData("a.go", "s := `\nZebra9pass md5.New() \"\n`")]
    [InlineData("A.cs", """var s = $"x {f("Zebra9pass")} y"; var alg = "RS256"; """)]
    [InlineData("A.cs", "var s = @\"\nZebra9pass HashAlgorithmName.SHA256\n\";")]
    [InlineData("A.cs", "var s = $@\"\nZebra9pass {f(\"RS256\")}\n\";")]
    [InlineData("A.cs", "var s = \"\"\"\n  Zebra9pass alg = \"RS256\"\n  \"\"\";")]
    [InlineData("A.cs", "var s = $$\"\"\"\n  Zebra9pass {x} {{f(\"RS256\")}}\n  \"\"\";")]
    [InlineData("A.cs", "var s = \"\"\"\"a \"\"\" Zebra9pass \"\"\"\"; var alg = \"RS256\";")]
    [InlineData("a.py", "s = f\"x {f('Zebra9pass')} y\"; alg = \"RS256\"")]
    [InlineData("a.py", "s = f\"x {f(\"Zebra9pass\")} y\"; alg = \"RS256\"")]
    [InlineData("a.py", "s = \"\"\"\nZebra9pass\n\"\"\"; alg = \"RS256\"")]
    [InlineData("a.py", "s = 'a \\\nZebra9pass hashlib.md5(x) \\\n'")]
    [InlineData("a.js", "const s = `\n  Zebra9pass createHash('md5')\n`;")]
    [InlineData("a.js", "const s = `x ${f(`Zebra9pass`)} y`; const alg = 'RS256'")]
    [InlineData("a.js", "const s = `x ${f(`\nZebra9pass createHash('md5')\n`)} y`;")]
    [InlineData("a.js", "const s = 'a \\\nZebra9pass createHash(\"md5\")';")]
    [InlineData("a.cpp", "auto s = R\"(\nZebra9pass EVP_sha256()\n)\";")]
    [InlineData("a.cpp", "auto s = R\"x(a )\" Zebra9pass\" EVP_sha256())x\";")]
    [InlineData("a.c", "char *s = \"a \\\nZebra9pass EVP_sha256() \\\n\";")]
    [InlineData("a.tsx", "const x = <p>Zebra9pass {f({ alg: 'RS256' })}</p>")]
    [InlineData("a.jsx", "return (\n  // a note\n  <p id=\"a\">\n    it's Zebra9pass {f({ alg: 'RS256' })} <br/>\n  </p>\n)")]
    [InlineData("a.jsx", "const x = <>Zebra9pass {createHash('md5')}</>")]
    [InlineData("a.vue", "<template>\n  <p>Zebra9pass {{ f({ alg: 'RS256' }) }}</p>\n</template>")]
    public void Of_a_line_in_a_text_only_the_names_of_algorithms_are_kept(string file, string code)
    {
        var found = Scan(file, code + "\n").Findings;
        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.DoesNotContain("Zebra9pass", string.Join(' ', f.Text, f.Algorithm, f.UnknownReason, f.WeaknessReason, f.Path), StringComparison.Ordinal));
        Assert.All(found, f => Assert.Equal($"… {f.Algorithm} …", f.Text));
    }

    /// <summary>The line after such a text, and texts that one line shows whole, are kept as before.</summary>
    [Theory]
    [InlineData("A.java", "String s = \"\"\"\n  a\n  \"\"\";\nMessageDigest.getInstance(\"MD5\").update(x);", "MessageDigest.getInstance(\"MD5\").update(x);")]
    [InlineData("A.kt", "val s = \"$a ${b.c} d\"; MessageDigest.getInstance(\"MD5\")", "val s = \"…\"; MessageDigest.getInstance(\"MD5\")")]
    [InlineData("a.go", "s := `\n\" a\n`\nh := md5.New(); f(x)", "h := md5.New(); f(x)")]
    [InlineData("a.ts", "const m = new Map<string, T>(); createHash('md5'); g<T>(m)", "const m = new Map<string, T>(); createHash('md5'); g<T>(m)")]
    [InlineData("a.ts", "if (a < b && c > d) createHash('md5')", "if (a < b && c > d) createHash('md5')")]
    [InlineData("a.jsx", "return (\n  <p>\n    {f(createHash('md5'))}\n  </p>)", "{f(createHash('md5'))}")]
    [InlineData("a.vue", "<template>\n  <p>a</p>\n</template>\n<script setup>\nconst h = createHash('md5'); f(x)\n</script>", "const h = createHash('md5'); f(x)")]
    [InlineData("a.js", "x = a.replace(/`/g, b); createHash('md5'); f(x)", "x = a.replace(/…/g, b); createHash('md5'); f(x)")]
    [InlineData("a.cpp", "int n = 1'000; EVP_md5();\nEVP_md5(); f(n);", "EVP_md5(); f(n);")]
    public void A_line_of_code_beside_a_text_is_kept(string file, string code, string expected) => Assert.Equal(expected, Scan(file, code + "\n").Findings[^1].Text);

    private const string Bytes = "0x2b, 0x7e, 0x15, 0x16, 0x28, 0xae, 0xd2, 0xa6, 0xab, 0xf7, 0x15, 0x88, 0x09, 0xcf, 0x4f, 0x3c";

    [Theory]
    [InlineData("a.go", "b, _ := aes.NewCipher([]byte{" + Bytes + "})")]
    [InlineData("a.go", "m := hmac.New(md5.New, []byte{" + Bytes + "}); md5.Sum(x)")]
    [InlineData("a.js", "crypto.createCipheriv('aes-128-cbc', Buffer.from([" + Bytes + "]), iv)")]
    [InlineData("a.js", "crypto.createHmac('sha256', new Uint8Array([" + Bytes + "]))")]
    [InlineData("a.cs", "var c = new AesGcm(new byte[] { " + Bytes + " });")]
    [InlineData("a.cs", "var c = new AesGcm([" + Bytes + "]);")]
    [InlineData("a.cs", "var c = new AesGcm(Convert.FromBase64String(\"a2V5\"));")]
    [InlineData("a.py", "c = AES.new(bytes([43, 126, 21, 22, 40, 174, 210, 166, 171, 247, 21, 136, 9, 207, 79, 60]), AES.MODE_CBC, iv)")]
    [InlineData("a.java", "f(Cipher.getInstance(\"AES\"), new SecretKeySpec(new byte[] { " + Bytes + " }, \"AES\"));")]
    [InlineData("a.java", "f(Cipher.getInstance(\"AES\"), new SecretKeySpec(new byte[] { (byte) 0x2b, (byte) 0x7e, 21, 22, -40, (byte)0xae, 1, 2, 3 }, \"AES\"));")]
    [InlineData("a.kt", "f(Cipher.getInstance(\"AES\"), SecretKeySpec(byteArrayOf(43, 0xae.toByte(), 21, 22, 40, 1, 2, 3, 4), \"AES\"))")]
    [InlineData("a.c", "unsigned char key[] = { " + Bytes + " }; EVP_aes_128_cbc();")]
    [InlineData("a.c", "static const uint8_t aes_key[16] = { 'h', 'u', 'n', 't', 'e', 'r', '2', '\\0', 0x01 }; EVP_aes_128_cbc();")]
    [InlineData("a.c", "EVP_EncryptInit_ex(c, EVP_aes_128_cbc(), NULL, (unsigned char[]){ " + Bytes + " }, iv);")]
    public void A_key_written_as_bytes_is_reported_and_its_line_not_kept(string file, string code)
    {
        var found = Scan(file, code).Findings;
        Assert.Contains(found, f => f.Function == CodeFunction.HardCodedKey);
        Assert.Contains(found, f => f.Function != CodeFunction.HardCodedKey);
        Assert.All(found, f => Assert.Null(f.Text));
    }

    [Fact]
    public void No_line_that_a_key_runs_over_is_kept()
    {
        var found = Scan("a.go", "key := []byte{\n 0x2b, 0x7e, 0x15, 0x16,\n 0x28, 0xae, 0xd2, 0xa6}; b := md5.Sum(x)\nmd5.Sum(y)\n").Findings;
        Assert.Equal([(1, "hardCodedKey", true), (3, "hash", true), (4, "hash", false)], found.Select(f => (f.Line, f.Function, f.Text is null)));
    }

    [Theory]
    [InlineData("a.go", "md5.Sum([]byte{" + Bytes + "})", "md5.Sum([]byte{…})")]
    [InlineData("a.java", "f(MessageDigest.getInstance(\"MD5\"), (byte) 0x2b, (byte)-1, 3, 4, 5, 6, 7, 8L);", "f(MessageDigest.getInstance(\"MD5\"), (byte) …);")]
    [InlineData("a.c", "MD5_Init(&c); unsigned char public_key[] = { " + Bytes + " };", "MD5_Init(&c); unsigned char public_key[] = { … };")]
    [InlineData("a.py", "hashlib.md5(x); size = [1, 2, 3, 4]", "hashlib.md5(x); size = [1, 2, 3, 4]")]
    [InlineData("a.conf", "ssl_ciphers MD5; bytes 43, 126, 21, 22, 40, 174, 210, 166;", "ssl_ciphers MD5; bytes …;")]
    public void A_row_of_numbers_in_a_kept_line_is_masked(string file, string code, string expected)
    {
        var finding = Assert.Single(Scan(file, code).Findings);
        Assert.Equal(expected, finding.Text);
    }

    [Fact]
    public void Numbers_at_the_place_where_a_long_line_is_cut_are_not_kept()
    {
        // Every masked text is short, so what stood two thousand characters into the line comes into the part that is kept.
        for (var pad = 0; pad < 60; pad++)
        {
            var line = "md5.Sum(x)" + new string('+', pad) + Times("[]byte{" + Bytes + "}", 40);
            Assert.All(Scan("a.go", line).Findings, f => Assert.DoesNotContain("0x2b", f.Text));
        }
    }

    /// <summary>Made up, and in two parts so that no scan of this repository takes it for a real one.</summary>
    private const string Made = "9f8a7b6c5d" + "4e3f2a1b0c";

    [Theory]
    [InlineData(".env", "JWT_SECRET_KEY=" + Made, 1)]
    [InlineData(".env", "export API_TOKEN='" + "9f8a7b6c-" + "5d4e.3f2a1b0c'", 1)]
    [InlineData("app.properties", "app.jwtSecret = " + Made, 1)]
    [InlineData("app.yaml", "  signing-key: " + "9f8a7b6c5d4e/" + "3f2a1b0c+A==", 1)]
    [InlineData(".env", "TOKEN_SOURCE=https://user:hunter2@example.test/a", 1)]
    [InlineData(".env", "KEY_SIZE=2048", 0)]
    [InlineData(".env", "TOKEN_EXPIRY=2026-12-31T00:00:00Z", 0)]
    [InlineData(".env", "SIGNING_KEY=/etc/keys/payroll-2026/signing", 0)]
    [InlineData(".env", "SIGNING_KEY=certs/payroll-2026/signing", 0)]
    [InlineData(".env", "SIGNING_KEY=" + "payroll-signing-2026.pem", 0)]
    [InlineData(".env", "TOKEN_SOURCE=https://id2.example.test/token", 0)]
    [InlineData(".env", "JWT_SECRET_KEY=${PAYROLL_JWT_SECRET_2026}", 0)]
    [InlineData(".env", "JWT_SECRET_KEY=prefix-${PAYROLL_JWT_SECRET_2026}", 0)]
    [InlineData(".env", "JWT_SECRET_KEY=replace-me-with-a-key", 0)]
    [InlineData(".env", "PUBLIC_KEY=" + Made, 0)]
    [InlineData(".env", "TOKENIZER=" + Made, 0)]
    [InlineData(".env", "SESSION_KEY=ECDHE-RSA-AES128-GCM-SHA256", 0)]
    public void A_key_in_a_setting_without_quotes_is_reported(string file, string line, int keys)
    {
        var found = Scan(file, "MODE=1\n" + line + "\n").Findings;
        Assert.Equal(keys, found.Count);
        Assert.All(found, f => Assert.Equal((2, CodeFunction.HardCodedKey, null), (f.Line, f.Function, f.Text)));
    }

    /// <summary>The engine that takes linear time has lost matches without an error, so each rule is held against the ordinary one.</summary>
    [Fact]
    public void Each_rule_finds_the_same_in_both_engines_of_dotnet()
    {
        var examples = new[] { typeof(CodeScannerTests), typeof(CodeScannerSafetyTests), typeof(CodeScannerNamesScriptTests), typeof(CodeScannerNamesCompiledTests), typeof(CodeScannerEngineTests) }.SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()).SelectMany(a => a.GetData(null!).Single().OfType<string>()).Distinct().ToList();
        var text = string.Join('\n', examples.Concat(examples));
        Assert.InRange(examples.Count, 100, 2000);
        static IEnumerable<string> Places(System.Text.RegularExpressions.Regex pattern, string text) => pattern.Matches(text).Select(m => $"{m.Index} {m.Length} {string.Join('|', new[] { "alg", "list", "var", "bits" }.Select(g => m.Groups[g].Value))}");
        foreach (var rule in CodeRules.Current.Rules)
        {
            var ordinary = new System.Text.RegularExpressions.Regex(rule.Pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            Assert.True(Places(ordinary, text).SequenceEqual(Places(rule.Matcher, text)), rule.Id);
        }
        var aside = System.Text.RegularExpressions.Regex.Replace(text, CodeRules.Current.Aside, m => string.Concat(m.Value.Select(c => c == '\n' ? c : ' ')), System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        Assert.Equal(aside, CodeRules.Current.WithoutAside(text));
        foreach (var (kind, pattern) in CodeRules.Current.ScriptAside.Concat(CodeRules.Current.NotBare).Concat(CodeRules.Current.Tables).Concat(CodeRules.Current.Rules.SelectMany(r => new[] { r.Imported, r.Each }.OfType<string>().Select(p => new KeyValuePair<string, string>(r.Id, p)))))
        {
            static IEnumerable<string> Found(string pattern, string text, System.Text.RegularExpressions.RegexOptions options) =>
                new System.Text.RegularExpressions.Regex(pattern, options | System.Text.RegularExpressions.RegexOptions.CultureInvariant).Matches(text).Select(m => $"{m.Index} {m.Length} {m.Groups["aside"].Value}{m.Groups["list"].Value}{m.Groups["keep"].Value}{m.Groups["alg"].Value}");
            Assert.True(Found(pattern, text, System.Text.RegularExpressions.RegexOptions.None).SequenceEqual(Found(pattern, text, System.Text.RegularExpressions.RegexOptions.NonBacktracking)), kind);
        }
    }

    [Fact]
    public void The_code_the_demo_uploads_holds_uses_and_no_key()
    {
        static CodeScanResult Of(string file) => Scan(File.ReadAllBytes(Path.Combine(Repo.Root, "fixtures/code", file)));
        var (before, now) = (Of("example-payroll-earlier.zip"), Of("example-payroll.zip"));
        foreach (var result in new[] { before, now })
        {
            Assert.Equal((7, 0, null), (result.FilesRead, result.Counts.Keys, result.CutReason));
            // The library folder, the test by its name and the text file.
            Assert.Equal([("libraries", 1), ("tests", 1), ("otherTypes", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
            Assert.All(result.Findings, f => Assert.NotNull(f.Text));
            Assert.Equal(40, RepositoryAddress.CommitIn(result.Wrapper)!.Length);
        }
        var counts = now.Counts;
        Assert.True(counts is { Classical: > 0, PostQuantum: > 0, Unknown: > 0, Symmetric: > 0, Hash: > 0 }, counts.ToString());
        Assert.Equal((11, 4, 5, 0), (counts.Total, counts.Classical, before.Counts.Classical, before.Counts.PostQuantum));
        Assert.Equal(["golang.org/x/crypto", "jose", "org.bouncycastle:bcprov-jdk18on", "@noble/post-quantum", "bcryptjs"], now.Libraries.Select(l => l.Name));
        Assert.Equal(CodeLibraryKind.All, now.Libraries.Select(l => l.Kind).Distinct());
        Assert.DoesNotContain(before.Libraries, l => l.Kind == CodeLibraryKind.PostQuantum);
    }

    [Fact]
    public void The_start_of_a_key_without_a_key_is_no_key()
    {
        const string header = "-----BEGIN " + "PRIVATE KEY-----";
        Assert.Empty(Scan("a.java", $"pem.replace(\"{header}\", \"\").replace(\"-----END PRIVATE KEY-----\", \"\")").Findings);
        Assert.Empty(Scan("a.py", $"if text.startswith('{header}'):\n    read_the_private_key_of_the_payroll_service(text)\n").Findings);
        foreach (var (key, rule) in new[]
        {
            ($"\"{header}\\n{Body}\\n\"", "key.private-block"),
            ($"\"{header}\\n\" +\n    \"{Body}\\n\" +", "key.private-block"),
            ($"{header.Replace("PRIVATE", "RSA PRIVATE", StringComparison.Ordinal)}\nProc-Type: 4,ENCRYPTED\nDEK-Info: AES-128-CBC,0011\n\n{Body}", "key.private-block-encrypted"),
        })
            Assert.Equal(rule, Assert.Single(Scan("a.java", key).Findings).RuleId);
    }

    // --- comments that are none ---

    [Theory]
    [InlineData("a.js", "url.replace(/\\/*$/, '');\ncreateHash('md5');")]
    [InlineData("a.js", "url.replace(/[/*]$/, '');\ncreateHash('md5');\n/* closed */")]
    [InlineData("a.js", "x = a /* never closed\ncreateHash('md5');")]
    [InlineData("a.java", "/* never closed\nMessageDigest.getInstance(\"MD5\");")]
    [InlineData("a.py", "x = \"\"\"never closed\nhashlib.md5(x)")]
    [InlineData("a.js", "x = `odd\ncreateHash('md5');")]
    public void An_odd_mark_does_not_hide_the_rest_of_the_file(string file, string text)
    {
        var finding = Assert.Single(Scan(file, text).Findings);
        Assert.Equal((2, "hash"), (finding.Line, finding.Classification));
    }

    // --- time ---

    private static string Times(string part, int count) => string.Concat(Enumerable.Repeat(part, count));

    /// <summary>What turns on every rule for an imported name.</summary>
    private const string Imports = "from hashlib import sha1\nfrom cryptography.hazmat.primitives.hashes import SHA256\nfrom cryptography.hazmat.primitives.asymmetric.ec import ECDSA, SECP256R1\nfrom cryptography.hazmat.primitives.ciphers.algorithms import AES\n";

    private static readonly Dictionary<string, (string File, string Text)> Hostile = new()
    {
        ["escaped backticks"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("\\`", 950_000)),
        ["open comments"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("/*", 950_000)),
        ["open patterns"] = ("a.ts", "createHash('md5')\n" + Times(Times("(/[", 1_600) + "\n", 390)),
        ["quotes and backslashes on one line"] = ("a.cs", "MD5.Create();" + Times("\\'\"\"", 480_000)),
        ["verbatim texts on one line"] = ("a.cs", "MD5.Create();" + Times("@\"\\", 640_000)),
        ["short texts on one line"] = ("a.cs", "MD5.Create();" + Times("\"a\",", 470_000)),
        ["uses on one line"] = ("a.go", string.Concat(Enumerable.Range(0, 60_000).Select(i => $"md5.Sum(x{i});"))),
        ["numbers on one line"] = ("a.cs", "MD5.Create();" + Times("1,", 900_000)),
        ["starts of byte keys"] = ("a.c", "MD5_Init(x);\n" + Times("char key[]={1,2,", 110_000)),
        ["names of passwords"] = ("a.conf", "ssl_ciphers MD5;" + Times("password", 230_000)),
        ["starts of keys"] = ("a.java", Times("-----BEGIN " + "PRIVATE KEY-----\n", 60_000) + "MessageDigest.getInstance(\"MD5\");"),
        ["starts of imports"] = ("a.py", "hashlib.md5(x)\n" + Times("from hashlib import (sha1\n", 60_000)),
        ["starts of questions about a kind"] = ("a.py", "from hashlib import sha1\n" + Times("isinstance(hashlib.md5,\n", 60_000)),
        ["starts of HMAC calls"] = ("a.py", "from hashlib import sha1\n" + Times("hmac.new(k, hashlib.md5,\n", 60_000)),
        ["uses of an imported name"] = ("a.py", "from hashlib import sha1\n" + Times("sha1(x);", 200_000)),
        ["starts of Web Crypto calls"] = ("a.ts", Times("subtle.sign({ name: 'ECDSA',\n", 50_000)),
        ["starts of key imports"] = ("a.ts", Times("subtle.importKey(name: 'ECDSA',\n", 45_000)),
        ["starts of imports in braces"] = ("a.ts", "createHash('md5')\n" + Times("import { sha256(\n", 80_000)),
        ["names of algorithms in a list"] = ("a.py", "hashlib.md5(x)\nalg = [" + Times("dir,", 400_000) + "'RS256']"),
        ["starts of algorithm settings"] = ("a.py", "hashlib.md5(x)\n" + Times("alg=[", 300_000)),
        ["one long name"] = ("a.py", "hashlib.md5(x)\n" + Times("cipheralghashcurvekex", 80_000)),
        ["starts of calls that hash"] = ("a.py", "hashlib.md5(x)\n" + Times("hash(a, ", 150_000)),
        ["starts of signatures"] = ("a.py", "hashlib.md5(x)\n" + Times("k.sign(d, ", 150_000)),
        ["members on one line"] = ("a.java", "MessageDigest.getInstance(\"MD5\");" + Times("a.b.c.", 300_000)),
        ["names of algorithms on one line"] = ("a.cs", "MD5.Create();\n" + Times("a.ES256,\"P-256\",", 60_000)),
        ["comparisons on one line"] = ("a.go", "md5.Sum(x);" + Times("a==b.c(", 200_000)),
        ["starts of comparing calls"] = ("a.c", "MD5_Init(x);" + Times("strcmp(a,", 180_000)),
        ["starts of comparing calls on lines"] = ("a.c", "MD5_Init(x);\n" + Times("strcmp(a,\n", 180_000)),
        ["cases that go on"] = ("a.go", "md5.Sum(x)\n" + Times("case a,\n", 200_000)),
        ["names before no arrow"] = ("a.kt", "MessageDigest.getInstance(\"MD5\")\n" + Times("a.b,", 400_000)),
        ["names before no arrow on lines"] = ("a.kt", "MessageDigest.getInstance(\"MD5\")\n" + Times("a.b,\n", 340_000)),
        ["open sets"] = ("a.kt", "MessageDigest.getInstance(\"MD5\")\n" + Times("in setOf(a,", 150_000)),
        ["open lists of groups"] = ("a.go", "md5.Sum(x)\n" + Times("CurvePreferences = []tls.CurveID{\n", 45_000)),
        ["open lists of suites"] = ("a.c", "MD5_Init(x);" + Times("=\"DHE-RSA-", 100_000)),
        ["starts of digest settings"] = ("a.c", "MD5_Init(x);" + Times("OSSL_A_PARAM_DIGEST,", 90_000)),
        ["starts of key specs"] = ("a.java", "MessageDigest.getInstance(\"MD5\");" + Times("SecretKeySpec(a,", 110_000)),
        ["odd quotes and five imports"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("'\"", 1_000_000)),
        ["settings of an algorithm on one line"] = ("a.py", Imports + Times("alg='RS256',", 170_000)),
        ["settings with a default on long lines"] = ("a.ts", Times(Times("alg:a||\"RS256\",", 320) + "\n", 430)),
        ["members and five imports"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("alg=a.a.a.a.", 170_000)),
        ["many import statements"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("from hashlib import a1\n", 88_000)),
        ["uses that are set again"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("sha1=f(sha1)\n", 150_000)),
        ["starts of comparisons and errors"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("raise a(x==hashlib.sha1,\n", 80_000)),
        ["starts of refused lists"] = ("a.ts", "createHash('md5')\n" + Times("blockedweak=[[\n", 120_000)),
        ["starts of types"] = ("a.ts", "createHash('md5')\n" + Times("type a={interface b{x|{\n", 75_000)),
        ["starts of refused lists in C#"] = ("a.cs", "MD5.Create();\n" + Times("weakSuites = new[] { a,", 60_000)),
        ["starts of refused calls"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("isWeak(a,", 150_000)),
        ["refused names on one line"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("weakremoved", 110_000)),
        ["starts of annotations"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("@A(b=\"c\",", 130_000)),
        ["arrows on lines"] = ("a.kt", "MessageDigest.getInstance(\"MD5\")\n" + Times("\"RS256\" ->\n", 100_000)),
        ["cases on lines"] = ("a.go", "md5.Sum(x)\n" + Times("case ES256:\n", 100_000)),
        ["lists of names on one line"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("\"RS256\",", 150_000)),
        ["keys that wait for their cipher"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("SecretKeySpec(k, \"AES\");\n", 60_000)),
        ["settings that wait for their cipher"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("alg = \"AES\" ", 110_000)),
        ["starts of settings of tokens"] = ("a.go", "md5.Sum(x)\n" + Times("alg = a.b(", 110_000)),
        ["starts of calls that make keys"] = ("a.go", "md5.Sum(x)\n" + Times("GenerateKey(a, ", 90_000)),
        ["starts of Windows calls"] = ("a.c", "MD5_Init(x);\n" + Times("BCryptOpen(a, ", 90_000)),
        ["lists of key exchange that go on"] = ("a.go", "md5.Sum(x)\nkex = []string{" + Times("\"curve25519-sha256\",", 60_000)),
        ["suites that go on"] = ("a.c", "MD5_Init(x);\nc = \"" + Times("DHE-RSA-AES128-SHA:", 60_000)),
        ["texts in texts"] = ("a.js", "createHash('md5')\n" + Times(Times("`${", 1_600) + "\n", 300)),
        ["texts in tags"] = ("a.jsx", "createHash('md5')\n" + Times(Times("<a b='${'>{`${", 300) + "\n", 300) + "</a>"),
        ["starts of tags"] = ("a.jsx", "createHash('md5')\n" + Times(Times("(<ab ", 900) + "\n", 300) + "</ab>"),
        ["quotes on one line of Go"] = ("a.go", "md5.Sum(x)\n" + Times("\"", 1_500_000)),
        ["quotes on one line of Kotlin"] = ("a.kt", "MessageDigest.getInstance(\"MD5\")\n" + Times("\"\"\"${", 300_000)),
        ["starts of raw texts"] = ("a.c", "MD5_Init(x);\n" + Times("R\"a(", 300_000)),
        ["starts of rows"] = ("a.c", "MD5_Init(x);\n" + Times("{EVP_md5,", 200_000)),
        ["rows of names"] = ("a.py", Imports + "hashlib.md5(x)\n" + Times("'a': ec.SECP256R1(), ", 80_000)),
        ["lists in calls that ask"] = ("a.java", "MessageDigest.getInstance(\"MD5\");\n" + Times("kex = of(of(of(\"curve25519-sha256\", ", 40_000)),
        ["two names in many calls"] = ("a.go", "md5.Sum(x)\n" + Times("f(\"RS256\", \"ES256\", x) ", 60_000)),
        ["starts of HMACs"] = ("a.c", "MD5_Init(x);\n" + Times("HMAC(a, ", 150_000)),
        ["one long suite"] = ("a.c", "MD5_Init(x);\nc = \"" + Times("AES", 300_000)),
    };
    public static TheoryData<string> HostileNames => [.. Hostile.Keys];

    /// <summary>Up to two megabytes on which a pass that starts again at every character needs hours.</summary>
    [Theory]
    [MemberData(nameof(HostileNames))]
    public void Hostile_text_is_read_in_seconds(string name)
    {
        var (file, text) = Hostile[name];
        Assert.InRange(text.Length, 800_000, 2 * 1024 * 1024);
        var zip = Zip((file, text));
        var clock = Stopwatch.StartNew();
        var result = Scan(zip);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        Assert.Equal(1, result.FilesRead);
        // Some of these hold more uses than COVE keeps. The time must not be the reason.
        Assert.True(result.CutReason is null || result.CutReason.StartsWith("This review lists", StringComparison.Ordinal), result.CutReason);
        Assert.NotEmpty(result.Findings);
    }

    /// <summary>
    /// One regular expression too many for each match made such files 15 to 70 times slower. The limit is far above what they need, so that a
    /// busy machine passes, and far below what they needed then.
    /// </summary>
    [Fact]
    public void Ten_hostile_scripts_do_not_use_up_the_time_of_a_scan()
    {
        var files = new[] { "odd quotes and five imports", "settings of an algorithm on one line", "settings with a default on long lines", "members and five imports", "many import statements" };
        var zip = Zip([.. files.SelectMany(name => new[] { 1, 2 }.Select(n => ($"{n}{files.ToList().IndexOf(name)}{Hostile[name].File}", Hostile[name].Text)))]);
        var clock = Stopwatch.StartNew();
        Assert.Equal(10, Scan(zip).FilesRead);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 15);
    }

    /// <summary>With a match timeout, .NET 10.0.16 finds nothing this far into a text, and says nothing.</summary>
    [Fact]
    public void A_use_far_into_a_large_file_is_found()
    {
        var found = Scan("a.java", Times("-----BEGIN " + "PRIVATE KEY-----\n", 20_000) + "MessageDigest.getInstance(\"MD5\");\nnew RSAKeyGenParameterSpec(2048, e);").Findings;
        Assert.Equal([20_001, 20_002], found.Select(f => f.Line));
    }

    [Fact]
    public void A_scan_past_its_time_stops_and_says_so()
    {
        var result = Scan(Zip(("a.py", "hashlib.md5(x)"), ("b.py", "hashlib.md5(x)")), new() { MaxSeconds = 0 });
        Assert.Equal("The scan stopped after 0 seconds, so some files were not read.", result.CutReason);
        Assert.Equal([("notReached", 2)], result.Skipped.Select(s => (s.Name, s.Files)));
        Assert.Equal((0, 0), (result.FilesRead, result.Counts.Total));
    }

    [Fact]
    public void The_time_is_looked_at_inside_a_file_too()
    {
        var asked = 0;
        Assert.Null(SourceText.WithoutComments(new string('x', 100_000), "slashes", "java", () => ++asked == 3).Text);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void A_scan_nobody_waits_for_ends()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => CodeScanner.Scan(new MemoryStream(Zip(("a.py", "hashlib.md5(x)"))), new(), "upload", null, stop.Token));
    }

    // --- counts and names ---

    [Theory]
    [InlineData("a.py", "hashlib.new(name)", "hash", "variable")]
    [InlineData("a.js", "crypto.createHash(config.hash)", "hash", "variable")]
    [InlineData("a.js", "crypto.createCipheriv(config.cipher, key, iv)", "symmetric", "variable")]
    [InlineData("a.java", "KeyGenerator.getInstance(NAME)", "symmetric", "variable")]
    [InlineData("a.java", "KeyGenerator.getInstance(\"Serpent\")", "symmetric", "does not have this name")]
    [InlineData("a.java", "Cipher.getInstance(NAME)", "unknown", "variable")]
    public void A_hash_or_symmetric_cipher_is_one_whatever_its_name(string file, string code, string expected, string reason)
    {
        var result = Scan(file, code);
        var finding = Assert.Single(result.Findings);
        Assert.Equal(expected, finding.Classification);
        Assert.Contains(reason, finding.UnknownReason);
        Assert.Equal(expected == "unknown" ? 1 : 0, result.Counts.Unknown);
    }

    [Fact]
    public void Three_hashes_in_variables_are_no_open_questions_beside_one_quantum_safe_call()
    {
        var counts = Scan("a.java", "KEM.getInstance(\"ML-KEM-768\");\n" + Times("MessageDigest.getInstance(name);\n", 3)).Counts;
        Assert.Equal((1, 0, 3), (counts.PostQuantum, counts.Unknown, counts.Hash));
    }

    [Fact]
    public void Rsa_encryption_is_not_told_that_it_signs()
    {
        var finding = Assert.Single(Scan("a.java", "Cipher.getInstance(\"RSA/ECB/OAEPWithSHA-1AndMGF1Padding\");").Findings);
        Assert.Equal(("classical", "RSA/ECB/OAEPWithSHA-1AndMGF1Padding", null), (finding.Classification, finding.Algorithm, finding.WeaknessReason));
    }

    [Fact]
    public void A_key_for_a_mac_is_the_hash_it_names()
    {
        var finding = Assert.Single(Scan("a.java", "KeyGenerator.getInstance(\"HmacSHA256\");").Findings);
        Assert.Equal(("hash", null), (finding.Classification, finding.UnknownReason));
    }

    [Theory]
    [InlineData("Groups = admin, users", 0)]
    [InlineData("Curves = smooth", 0)]
    [InlineData("Groups = X25519MLKEM768:X25519", 2)]
    [InlineData("Curves = P-256", 1)]
    public void A_list_of_groups_is_one_of_key_exchange_or_nothing(string line, int uses) => Assert.Equal(uses, Scan("app.ini", line + "\n").Findings.Count);

    [Theory]
    [InlineData(".env.local")]
    [InlineData("app/.env.production")]
    public void Every_env_file_is_read(string file) => Assert.Equal("Configuration", Assert.Single(Scan(file, "MODE=1\n").Languages).Name);

    // --- the zip itself ---

    [Fact]
    public void A_folder_to_skip_counts_also_where_the_label_leaves_it_out()
    {
        var result = Scan("payroll/node_modules/" + Times("folder/", 100) + "a.py", "hashlib.md5(x)");
        Assert.Empty(result.Findings);
        Assert.Equal([("libraries", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
    }

    [Fact]
    public void A_zip_that_states_few_entries_and_holds_many_is_refused_before_they_are_built()
    {
        var zip = Zip([.. Enumerable.Range(0, 5000).Select(i => ($"{i}.py", ""))]);
        var end = zip.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(end + 8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(end + 10), 1);
        // .NET builds all 5,000 and then calls the zip damaged. This stops at the 101st and says what is wrong.
        var refused = Assert.Throws<CodeScanException>(() => Scan(zip, new() { MaxEntries = 100 }));
        Assert.Equal("too_many_files", refused.Code);
        Assert.Contains("more than 100 entries", refused.Message);
    }

    [Fact]
    public void A_zip_with_a_comment_or_more_entries_than_16_bits_hold_is_read()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.Comment = "made up";
            for (var i = 0; i < 66_000; i++) zip.CreateEntry($"{i}.txt");
        }
        Assert.Equal(66_000, Scan(stream.ToArray(), new() { MaxEntries = 70_000 }).Skipped.Single().Files);
        Assert.Contains("66,000 entries", Assert.Throws<CodeScanException>(() => Scan(stream.ToArray())).Message);
        Assert.Equal(0, Scan(Zip()).FilesRead);
    }
}
