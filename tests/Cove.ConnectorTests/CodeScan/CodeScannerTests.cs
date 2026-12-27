using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Cove.Connectors.CodeScan;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>The scanner on made-up code, zipped in memory. Every expected verdict is the algorithm registry's.</summary>
public sealed class CodeScannerTests
{
    internal static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    internal static CodeScanResult Scan(byte[] zip, CodeScanOptions? limits = null, string source = CodeScanSource.Upload, string? repository = null) => CodeScanner.Scan(new MemoryStream(zip), limits ?? new(), source, repository);
    internal static CodeScanResult Scan(string name, string text) => Scan(Zip((name, text)));

    /// <summary>One finding as text: line, function, algorithm, key size and class.</summary>
    private static string Say(CodeFinding f) => $"{f.Line} {f.Function} {f.Algorithm ?? "-"}{(f.KeyBits is { } bits ? " " + bits : "")} {f.Classification ?? "-"}";

    public static TheoryData<string, string, string[]> Languages => new()
    {
        {
            "Keys.java",
            """
            class Keys {
              Cipher c = Cipher.getInstance("RSA/ECB/PKCS1Padding");
              Cipher a = Cipher.getInstance("AES/GCM/NoPadding");
              KeyPairGenerator g = KeyPairGenerator.getInstance("EC");
              KeyAgreement k = KeyAgreement.getInstance("X25519");
              Signature s = Signature.getInstance("SHA256withRSA");
              MessageDigest d = MessageDigest.getInstance("MD5");
              Mac m = Mac.getInstance("HmacSHA256");
              SSLContext t = SSLContext.getInstance("TLSv1.2");
              KEM q = KEM.getInstance("ML-KEM-768");
              Signature p = Signature.getInstance("ML-DSA-65");
              Object b = new MLKEMKeyPairGenerator();
              Object o = new ECDSASigner(null);
              Object r = new RSAKeyGenParameterSpec(1024, null);
              Object i = MLKEMParameters.ml_kem_1024;
            }
            """,
            [
                "2 encryption RSA/ECB/PKCS1Padding classical", "3 encryption AES/GCM/NoPadding symmetric", "4 keyGeneration EC classical", "5 keyExchange X25519 classical",
                "6 signature SHA256withRSA classical", "7 hash MD5 hash", "8 hash HmacSHA256 hash", "9 tlsSetting TLSv1.2 unknown", "10 keyExchange ML-KEM-768 postQuantum",
                "11 signature ML-DSA-65 postQuantum", "12 keyGeneration MLKEM postQuantum", "13 signature ECDSA classical", "14 keyGeneration RSA 1024 classical", "15 keyExchange ml_kem_1024 postQuantum",
            ]
        },
        {
            "Tls.kt",
            """
            val digest = MessageDigest.getInstance("SHA-256")
            socket.sslParameters.setNamedGroups(arrayOf("x25519"))
            System.setProperty("jdk.tls.namedGroups", "X25519MLKEM768, x25519")
            """,
            ["1 hash SHA-256 hash", "2 tlsSetting x25519 classical", "3 tlsSetting X25519MLKEM768 hybrid", "3 tlsSetting x25519 classical"]
        },
        {
            "pay.py",
            """
            import hashlib, ssl, oqs
            d = hashlib.sha1(data)
            key = rsa.generate_private_key(
                public_exponent=65537,
                key_size=2048,
            )
            ec_key = ec.generate_private_key(ec.SECP256R1())
            box = AESGCM(secret)
            x = X25519PrivateKey.generate()
            r = RSA.generate(3072)
            e = ECC.generate(curve='P-256')
            c = AES.new(session, AES.MODE_GCM)
            ctx.minimum_version = ssl.TLSVersion.TLSv1_2
            ctx.set_ciphers("ECDHE-RSA-AES256-GCM-SHA384")
            with oqs.KeyEncapsulation("ML-KEM-768") as kem:
                pass
            sig = oqs.Signature('ML-DSA-65')
            """,
            [
                "2 hash sha1 hash", "3 keyGeneration rsa 2048 classical", "7 keyGeneration SECP256R1 classical", "8 encryption AESGCM symmetric", "9 keyGeneration X25519 classical",
                "10 keyGeneration RSA 3072 classical", "11 keyGeneration P-256 classical", "12 encryption AES symmetric", "13 tlsSetting TLSv1_2 unknown",
                "14 tlsSetting ECDHE-RSA-AES256-GCM-SHA384 classical", "15 keyExchange ML-KEM-768 postQuantum", "17 signature ML-DSA-65 postQuantum",
            ]
        },
        {
            "Box.cs",
            """
            using var rsa = RSA.Create(2048);
            using var dh = ECDiffieHellman.Create();
            using var aes = new AesGcm(key, 16);
            var hash = SHA256.HashData(data);
            using var kem = MLKem.GenerateKey(MLKemAlgorithm.MLKem768);
            using var dsa = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
            options.EnabledSslProtocols = SslProtocols.Tls13;
            using var old = TripleDES.Create();
            using var mac = new HMACSHA256(key);
            """,
            [
                "1 keyGeneration RSA 2048 classical", "2 keyGeneration ECDiffieHellman classical", "3 encryption AesGcm symmetric", "4 hash SHA256 hash", "5 keyGeneration MLKem768 postQuantum",
                "6 keyGeneration MLDsa65 postQuantum", "7 tlsSetting Tls13 unknown", "8 encryption TripleDES symmetric", "9 hash SHA256 hash",
            ]
        },
        {
            "tls.c",
            """
            EVP_PKEY_CTX *a = EVP_PKEY_CTX_new_from_name(NULL, "ML-KEM-768", NULL);
            EVP_PKEY *b = EVP_PKEY_Q_keygen(NULL, NULL, "RSA", (size_t)3072);
            RSA_generate_key_ex(rsa, 2048, e, NULL);
            EC_KEY *k = EC_KEY_new_by_curve_name(NID_X9_62_prime256v1);
            SSL_CTX_set1_groups_list(ctx, "X25519MLKEM768:X25519");
            EVP_EncryptInit_ex(c, EVP_aes_256_gcm(), NULL, key, iv);
            EVP_DigestInit(m, EVP_md5());
            OQS_KEM *q = OQS_KEM_new(OQS_KEM_alg_ml_kem_768);
            OQS_SIG_ml_dsa_65_sign(s, &n, m, l, sk);
            ECDH_compute_key(out, 32, p, k, NULL);
            SSL_CTX_set_min_proto_version(ctx, TLS1_2_VERSION);
            """,
            [
                "1 keyGeneration ML-KEM-768 postQuantum", "2 keyGeneration RSA 3072 classical", "3 keyGeneration RSA 2048 classical", "4 keyGeneration X9_62_prime256v1 classical",
                "5 tlsSetting X25519 classical", "5 tlsSetting X25519MLKEM768 hybrid", "6 encryption aes_256_gcm symmetric", "7 hash md5 hash", "8 keyExchange ml_kem_768 postQuantum",
                "9 signature ml_dsa_65 postQuantum", "10 keyExchange ECDH classical", "11 tlsSetting TLS1_2_VERSION unknown",
            ]
        },
        {
            "main.go",
            """
            key, _ := rsa.GenerateKey(rand.Reader, 2048)
            ec, _ := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
            dk, _ := mlkem.GenerateKey768()
            curve := ecdh.X25519()
            sum := sha256.Sum256(data)
            block, _ := aes.NewCipher(k)
            cfg := &tls.Config{
              MinVersion: tls.VersionTLS13,
              CurvePreferences: []tls.CurveID{tls.X25519MLKEM768, tls.CurveP256},
            }
            """,
            [
                "1 keyGeneration RSA 2048 classical", "2 keyGeneration P256 classical", "3 keyExchange ML-KEM-768 postQuantum", "4 keyExchange X25519 classical", "5 hash sha256 hash",
                "6 encryption aes symmetric", "8 tlsSetting VersionTLS13 unknown", "9 tlsSetting P256 classical", "9 tlsSetting X25519MLKEM768 hybrid",
            ]
        },
        {
            "app.ts",
            """
            const h = crypto.createHash('md5').update(body);
            const c = crypto.createCipheriv("aes-256-gcm", key, iv);
            const p = generateKeyPairSync('rsa', { modulusLength: 2048 });
            const s = crypto.createSign('RSA-SHA256');
            const u = crypto.createSign('SHA256');
            await crypto.subtle.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveKey']);
            await crypto.subtle.digest('SHA-256', bytes);
            const f = forge.pki.rsa.generateKeyPair({ bits: 2048, e: 0x10001 });
            const url = 'https://payroll.example.test'; const e = crypto.createECDH('prime256v1');
            """,
            [
                "1 hash md5 hash", "2 encryption aes-256-gcm symmetric", "3 keyGeneration rsa 2048 classical", "4 signature RSA-SHA256 classical", "5 signature SHA256 unknown",
                "6 keyGeneration ECDH classical", "7 hash SHA-256 hash", "8 keyGeneration RSA 2048 classical", "9 keyExchange prime256v1 classical",
            ]
        },
        {
            "nginx.conf",
            """
            ssl_protocols TLSv1.2 TLSv1.3;
            ssl_ciphers ECDHE-RSA-AES128-GCM-SHA256:TLS_AES_256_GCM_SHA384:!aNULL;
            ssl_ecdh_curve X25519MLKEM768:X25519:prime256v1;
            # ssl_ecdh_curve secp521r1;
            """,
            [
                "1 tlsSetting TLSv1.2, TLSv1.3 unknown", "2 tlsSetting ECDHE-RSA-AES128-GCM-SHA256 classical", "2 tlsSetting TLS_AES_256_GCM_SHA384 symmetric",
                "3 tlsSetting X25519, prime256v1 classical", "3 tlsSetting X25519MLKEM768 hybrid",
            ]
        },
        {
            "apache.conf",
            "SSLCipherSuite ECDHE-ECDSA-AES256-GCM-SHA384\nSSLOpenSSLConfCmd Groups X25519MLKEM768\n",
            ["1 tlsSetting ECDHE-ECDSA-AES256-GCM-SHA384 classical", "2 tlsSetting X25519MLKEM768 hybrid"]
        },
        {
            "etc/ssh/sshd_config",
            "KexAlgorithms sntrup761x25519-sha512@openssh.com,curve25519-sha256\nCiphers aes256-ctr\nHostKeyAlgorithms ssh-ed25519\nKexAlgorithms -diffie-hellman-group14-sha1\n",
            ["1 keyExchange curve25519-sha256 classical", "1 keyExchange sntrup761x25519-sha512@openssh.com hybrid", "2 encryption aes256-ctr symmetric", "3 signature ssh-ed25519 classical"]
        },
        { "openssl.cnf", "[tls]\nGroups = X25519MLKEM768:P-256\n", ["2 tlsSetting P-256 classical", "2 tlsSetting X25519MLKEM768 hybrid"] },
    };

    [Theory]
    [MemberData(nameof(Languages))]
    public void Each_kind_of_file_gives_its_uses_with_line_algorithm_and_class(string name, string text, string[] expected)
    {
        var result = Scan(Zip((name, text)), repository: "https://github.com/example/payroll");
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Findings.Select(Say).Order(StringComparer.Ordinal));
        Assert.All(result.Findings, f => Assert.Equal(name, f.Path));
        Assert.All(result.Findings, f => Assert.NotNull(f.Text));
        Assert.All(result.Findings.Where(f => f.Classification == "unknown"), f => Assert.False(string.IsNullOrEmpty(f.UnknownReason)));
        Assert.Equal((1, null), (result.FilesRead, result.CutReason));
        Assert.Equal(expected.Length, result.Counts.Total);
    }

    [Theory]
    [InlineData("java.secret-key", "a.java", "KeyGenerator.getInstance(\"AES\")")]
    [InlineData("java.tls-versions", "a.java", "s.setEnabledProtocols(new String[] {\"TLSv1.3\"});")]
    [InlineData("java.tls-suites", "a.java", "s.setEnabledCipherSuites(new String[] {\"TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256\"});")]
    [InlineData("java.tls-groups", "a.java", "p.setNamedGroups(new String[] {\"X25519MLKEM768\"});")]
    [InlineData("java.curve", "a.java", "new ECGenParameterSpec(\"secp256r1\")")]
    [InlineData("java.named-parameters", "a.java", "g.initialize(NamedParameterSpec.X25519);")]
    [InlineData("bc.agreement", "a.java", "new ECDHBasicAgreement()")]
    [InlineData("bc.kem", "a.java", "new MLKEMGenerator(random)")]
    [InlineData("bc.signature-parameters", "a.java", "MLDSAParameters.ml_dsa_65")]
    [InlineData("bc.slh-dsa-parameters", "a.java", "SLHDSAParameters.sha2_128s")]
    [InlineData("bc.engine", "a.java", "new AESEngine()")]
    [InlineData("bc.digest", "a.java", "new SHA256Digest()")]
    [InlineData("py.hashlib-new", "a.py", "hashlib.new(\"sha256\")")]
    [InlineData("py.dh", "a.py", "dh.generate_parameters(generator=2, key_size=2048)")]
    [InlineData("py.ecdh", "a.py", "k.exchange(ec.ECDH(), peer)")]
    [InlineData("py.ecdsa", "a.py", "k.sign(d, ec.ECDSA(h))")]
    [InlineData("py.rsa-padding", "a.py", "padding.OAEP(mgf=m)")]
    [InlineData("py.rsa-signature", "a.py", "k.sign(d, padding.PKCS1v15(), h)")]
    [InlineData("py.cipher", "a.py", "Cipher(algorithms.AES(k), m)")]
    [InlineData("py.hashes", "a.py", "hashes.SHA256()")]
    [InlineData("pycrypto.hash", "a.py", "SHA256.new(d)")]
    [InlineData("pycrypto.signature", "a.py", "pkcs1_15.new(k)")]
    [InlineData("py.ssl-curve", "a.py", "ctx.set_ecdh_curve(\"prime256v1\")")]
    [InlineData("cs.key-provider", "a.cs", "new RSACryptoServiceProvider(2048)")]
    [InlineData("cs.pq-import", "a.cs", "MLKem.ImportEncapsulationKey(a, b)")]
    [InlineData("cs.cipher", "a.cs", "Aes.Create()")]
    [InlineData("cs.hmac", "a.cs", "HMACSHA256.HashData(k, d)")]
    [InlineData("cs.hash-class", "a.cs", "new SHA1Managed()")]
    [InlineData("cs.tls-suite", "a.cs", "TlsCipherSuite.TLS_AES_128_GCM_SHA256")]
    [InlineData("openssl.key-id", "a.c", "EVP_PKEY_CTX_new_id(EVP_PKEY_X25519, NULL)")]
    [InlineData("openssl.ec-gen", "a.c", "EVP_EC_gen(\"P-256\")")]
    [InlineData("openssl.rsa-gen", "a.c", "EVP_RSA_gen(2048)")]
    [InlineData("openssl.dh-legacy", "a.c", "DH_generate_key(dh)")]
    [InlineData("openssl.rsa-crypt", "a.c", "RSA_public_encrypt(n, a, b, r, p)")]
    [InlineData("openssl.sign-legacy", "a.c", "ECDSA_do_sign(d, n, k)")]
    [InlineData("openssl.fetch-kem", "a.c", "EVP_KEM_fetch(NULL, \"ML-KEM-768\", NULL)")]
    [InlineData("openssl.fetch-exchange", "a.c", "EVP_KEYEXCH_fetch(NULL, \"ECDH\", NULL)")]
    [InlineData("openssl.fetch-signature", "a.c", "EVP_SIGNATURE_fetch(NULL, \"ML-DSA-65\", NULL)")]
    [InlineData("openssl.fetch-cipher", "a.c", "EVP_CIPHER_fetch(NULL, \"AES-256-GCM\", NULL)")]
    [InlineData("openssl.fetch-digest", "a.c", "EVP_MD_fetch(NULL, \"SHA256\", NULL)")]
    [InlineData("openssl.digest-legacy", "a.c", "SHA1_Init(&c)")]
    [InlineData("openssl.tls-suites", "a.c", "SSL_CTX_set_cipher_list(ctx, \"ECDHE-RSA-AES128-GCM-SHA256\")")]
    [InlineData("liboqs.sig-new", "a.c", "OQS_SIG_new(OQS_SIG_alg_ml_dsa_65)")]
    [InlineData("liboqs.kem-call", "a.c", "OQS_KEM_ml_kem_768_encaps(c, s, p)")]
    [InlineData("go.other-key", "a.go", "ed25519.GenerateKey(nil)")]
    [InlineData("go.rsa-crypt", "a.go", "rsa.EncryptOAEP(h, r, p, m, nil)")]
    [InlineData("go.sign", "a.go", "ecdsa.SignASN1(r, k, h)")]
    [InlineData("go.triple-des", "a.go", "des.NewTripleDESCipher(k)")]
    [InlineData("go.chacha", "a.go", "chacha20poly1305.New(k)")]
    [InlineData("go.tls-suites", "a.go", "CipherSuites: []uint16{tls.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256}")]
    [InlineData("node.verify", "a.js", "createVerify(\"RSA-SHA256\")")]
    [InlineData("bc.rsa-engine", "a.java", "new RSAEngine()")]
    [InlineData("pycrypto.rsa-cipher", "a.py", "PKCS1_OAEP.new(k)")]
    [InlineData("node.dh-group", "a.js", "getDiffieHellman(\"modp14\")")]
    [InlineData("node.hmac", "a.js", "createHmac(\"sha256\", k)")]
    [InlineData("node.dh", "a.js", "createDiffieHellman(2048)")]
    [InlineData("node.tls-groups", "a.js", "x = { ecdhCurve: \"X25519MLKEM768:X25519\" }")]
    [InlineData("node.tls-suites", "a.js", "x = { ciphers: \"ECDHE-RSA-AES128-GCM-SHA256\" }")]
    [InlineData("node.tls-version", "a.js", "x = { minVersion: \"TLSv1.2\" }")]
    [InlineData("webcrypto.crypt", "a.js", "subtle.encrypt({ name: \"AES-GCM\", iv }, k, d)")]
    [InlineData("webcrypto.sign", "a.js", "subtle.sign({ hash: \"SHA-256\", name: \"ECDSA\" }, k, d)")]
    [InlineData("webcrypto.derive", "a.js", "subtle.deriveBits({ name: \"X25519\", public: p }, k, 256)")]
    [InlineData("forge.ed25519", "a.js", "ed25519.generateKeyPair()")]
    [InlineData("forge.hash", "a.js", "forge.md.sha256.create()")]
    [InlineData("noble.pq", "a.js", "ml_kem768.encapsulate(p)")]
    [InlineData("noble.pq-signature", "a.js", "ml_dsa65.sign(k, m)")]
    [InlineData("apache.protocols", "a.conf", "SSLProtocol -all +TLSv1.3")]
    [InlineData("openssl-conf.ciphers", "a.cnf", "CipherString = ECDHE-RSA-AES128-GCM-SHA256")]
    [InlineData("openssl-conf.version", "a.cnf", "MinProtocol = TLSv1.2")]
    [InlineData("jose.newer-name", "a.java", "String algorithm = \"ML-DSA-65\";")]
    [InlineData("jose.newer-name", "a.go", "h.Alg = \"Ed25519\"")]
    [InlineData("go.mldsa-key", "a.go", "k, err := mldsa.GenerateKey(mldsa.MLDSA65())")]
    [InlineData("go.mldsa-key", "a.go", "k, err := mldsa.GenerateKey(size)")]
    [InlineData("go.sign", "a.go", "err := mldsa.Verify(pub, m, s, nil)")]
    [InlineData("go.signature-name", "a.go", "t.SignatureAlgorithm = x509.MLDSA65")]
    [InlineData("ssh.go-name", "a.go", "c.HostKeyAlgorithms = []string{ssh.KeyAlgoMLDSA44Ed25519, ssh.KeyAlgoED25519}")]
    [InlineData("ssh.signature-name", "a.java", "c.setHostKeyAlgorithms(\"ssh-mldsa44-ed25519,ssh-ed25519\");")]
    [InlineData("ssh.code-signatures", "a.js", "x = { serverHostKey: ['ssh-mldsa-65'] }")]
    [InlineData("liboqs.sig-call", "a.c", "OQS_SIG_slh_dsa_pure_sha2_128s_sign(s, n, m, l, k);")]
    public void Each_other_rule_finds_its_own_call_and_the_registry_knows_the_name(string rule, string file, string code)
    {
        var found = Scan(file, code + "\n").Findings.Where(f => f.RuleId == rule).ToList();
        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.NotNull(f.Algorithm));
        if (CodeRules.Current.Rules.Single(r => r.Id == rule).Read != "protocol") Assert.All(found, f => Assert.NotEqual("unknown", f.Classification));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("The scan stopped after 60 seconds, so some files were not read.", true)]
    [InlineData("The files hold more than 500 MB uncompressed, so some were not read. 1 dependency file could not be read, so libraries can be missing.", true)]
    [InlineData("COVE keeps 5,000 findings of one scan. It counted 6,000.", true)]
    [InlineData("This review lists 5,000 of 6,000 findings.", true)]
    [InlineData("1 dependency file could not be read, so libraries can be missing.", false)]
    [InlineData("This review lists 300 of 412 libraries.", false)]
    [InlineData("This review lists 300 of at least 100,000 libraries. 1,200 dependency files could not be read, so libraries can be missing.", false)]
    // The former words, as older reviews have them.
    [InlineData("COVE could not read 1 dependency file, so libraries can be missing.", false)]
    [InlineData("COVE keeps 300 libraries of one scan. It counted 412.", false)]
    [InlineData("Every library is listed, but not every file that declares it.", false)]
    public void Only_files_or_findings_that_were_left_out_make_the_numbers_a_lower_bound(string? reason, bool unread) => Assert.Equal(unread, CodeScanner.LeftUnread(reason));

    [Fact]
    public void Every_rule_has_an_example_here()
    {
        // An example is a row of test data in any class here that starts with the id of the rule.
        var example = GetType().Assembly.GetTypes().Where(t => t.Namespace == GetType().Namespace).SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()).Select(a => a.GetData(null!).Single().FirstOrDefault() as string);
        var others = Languages.SelectMany(row => Scan((string)row[0], (string)row[1]).Findings).Select(f => f.RuleId);
        Assert.Empty(CodeRules.Current.Rules.Where(r => r.Function != CodeFunction.HardCodedKey).Select(r => r.Id).Except(example).Except(others));
    }

    [Fact]
    public void Every_rule_can_be_read_and_names_a_function_and_kinds_that_exist()
    {
        var rules = CodeRules.Current;
        Assert.Equal(rules.Rules.Count, rules.Rules.Select(r => r.Id).Distinct().Count());
        foreach (var rule in rules.Rules)
        {
            Assert.Contains(rule.Function, CodeFunction.All);
            Assert.All(rule.Kinds, k => Assert.True(k == "*" || rules.Kinds.ContainsKey(k), rule.Id));
            Assert.True(rule.Read is null or "suite" or "protocol", rule.Id);
            Assert.False(rule.Matcher.IsMatch(""), rule.Id);
        }
    }

    [Fact]
    public void What_the_registry_says_about_an_old_method_comes_with_the_finding()
    {
        var found = Scan("a.java", "MessageDigest.getInstance(\"MD5\"); Cipher.getInstance(\"DES/ECB/PKCS5Padding\");\nCipher.getInstance(\"AES\");").Findings;
        Assert.Equal((AlgorithmWeakness.Weak, "hash"), (found.Single(f => f.Algorithm == "MD5").Weakness, found.Single(f => f.Algorithm == "MD5").Classification));
        Assert.Equal((AlgorithmWeakness.Disallowed, "symmetric"), (found.Single(f => f.Algorithm!.StartsWith("DES", StringComparison.Ordinal)).Weakness, "symmetric"));
        Assert.Null(found.Single(f => f.Algorithm == "AES").Weakness);
        Assert.Equal(AlgorithmWeakness.Disallowed, Scan("a.cs", "RSA.Create(1024);").Findings.Single().Weakness);
    }

    [Theory]
    [InlineData("a.java", "Cipher.getInstance(ALGORITHM);", "variable")]
    [InlineData("a.java", "Cipher.getInstance(\"Serpent\");", "does not have this name")]
    [InlineData("a.js", "crypto.createSign('SHA256')", "only the hash")]
    public void What_the_line_does_not_say_is_not_known_with_the_reason(string file, string code, string reason)
    {
        var finding = Assert.Single(Scan(file, code).Findings);
        Assert.Equal("unknown", finding.Classification);
        Assert.Contains(reason, finding.UnknownReason);
    }

    [Fact]
    public void Comments_are_left_out_and_counted_and_lines_stay_where_they_are()
    {
        var java = Scan("a.java", "// Cipher.getInstance(\"DES\")\n/* Cipher.getInstance(\"DES\")\n   more */\nString u = \"https://x\"; Cipher.getInstance(\"AES\"); // Cipher.getInstance(\"DES\")\n");
        Assert.Equal("4 encryption AES symmetric", Say(Assert.Single(java.Findings)));
        Assert.Equal(4, java.CommentLines);
        var python = Scan("a.py", "\"\"\"Calls hashlib.md5()\n\"\"\"\n# hashlib.md5(x)\nhashlib.sha256(x)\n");
        Assert.Equal("4 hash sha256 hash", Say(Assert.Single(python.Findings)));
        Assert.Equal(3, python.CommentLines);
    }

    [Fact]
    public void Folders_and_files_that_are_not_the_persons_code_are_counted_and_never_read()
    {
        const string use = "crypto.createHash('md5')";
        var result = Scan(Zip(("app/index.js", use), ("app/node_modules/x/index.js", use), ("vendor/y.js", use), ("src/test/java/T.java", "Cipher.getInstance(\"DES\")"), ("app/lib.min.js", use), ("lib/z.jar", "PK"),
            ("logo.png", "x"), ("fake.js", "a\0b"), ("packed.js", use + new string(' ', 6000)), ("app/", "")));
        Assert.Equal("app/index.js", Assert.Single(result.Findings).Path);
        Assert.Equal(1, result.FilesRead);
        Assert.Equal([("libraries", 2), ("tests", 1), ("minified", 2), ("archives", 1), ("otherTypes", 1), ("binary", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
        Assert.Equal([("JavaScript and TypeScript", 1)], result.Languages.Select(l => (l.Name, l.Files)));
    }

    [Fact]
    public void A_scan_without_findings_still_says_what_it_read()
    {
        var result = Scan(Zip(("a.py", "print(1)"), ("b.py", "print(2)"), ("c.go", "package main"), ("d.txt", "x")));
        Assert.Empty(result.Findings);
        Assert.Equal((3, 0), (result.FilesRead, result.Counts.Total));
        Assert.Equal([("Python", 2), ("Go", 1)], result.Languages.Select(l => (l.Name, l.Files)));
        Assert.Equal((AlgorithmRegistry.Version, CodeRules.Current.Version), (result.RegistryVersion, result.RuleSetVersion));
    }

    // Put together here, so that no file of the repository holds the start of a key.
    private static string Block(string kind) => $"-----BEGIN {kind}PRIVATE KEY-----\n{Body}\n-----END {kind}PRIVATE KEY-----";
    internal static readonly string Body = string.Concat(Enumerable.Repeat("bWFkZSB1cCBh", 5));

    [Theory]
    [InlineData("server.pem", "RSA ")]
    [InlineData("notes.py", "")]
    [InlineData("id_ed25519", "OPENSSH ")]
    public void A_private_key_block_is_a_finding_without_its_line(string file, string kind)
    {
        var finding = Assert.Single(Scan(file, "x\n" + Block(kind)).Findings);
        Assert.Equal((2, CodeFunction.HardCodedKey, (string?)null, (string?)null, (string?)null), (finding.Line, finding.Function, finding.Text, finding.Algorithm, finding.Classification));
    }

    [Theory]
    [InlineData("a.java", "Key k = new SecretKeySpec(\"short-one\".getBytes(), \"AES\"); Cipher.getInstance(\"AES\");")]
    [InlineData("a.py", "c = AES.new(b'0123456789abcdef', AES.MODE_ECB)")]
    [InlineData("a.js", "const secretKey = '" + "q1w2e3r4t5y6u7i8o9p0'; crypto.createHash('md5')")]
    [InlineData("a.yaml", "api_key: \"q1w2e3r4t5y6u7i8o9p0\"")]
    public void A_line_that_holds_a_key_is_never_kept_for_any_finding_on_it(string file, string code)
    {
        var found = Scan(file, code).Findings;
        Assert.Contains(found, f => f.Function == CodeFunction.HardCodedKey);
        Assert.All(found, f => Assert.Null(f.Text));
    }

    [Fact]
    public void A_name_or_a_placeholder_is_not_a_key() =>
        Assert.DoesNotContain(Scan("a.cs", "var secretKey = \"PAYROLL_SECRET_KEY\";").Findings, f => f.Function == CodeFunction.HardCodedKey);

    [Theory]
    [InlineData("Cipher c = Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");", "Cipher c = Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");")]
    [InlineData("\tuse(\"TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256\")  ", "use(\"TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256\")")]
    [InlineData("f(\"0123456789abcdef0123456789abcdef\")", "f(\"…\")")]
    [InlineData("f('QmFzZTY0IGtleSBtYXRlcmlhbCBoZXJl', x)", "f('…', x)")]
    [InlineData("f(\"Bearer QmFzZTY0IGtleSBtYXRlcmlhbCBoZXJl\")", "f(\"…\")")]
    [InlineData("k = 0123456789abcdef0123456789abcdef", "k = …")]
    [InlineData("load(in, \"changeit\".toCharArray())", "load(in, \"…\".toCharArray())")]
    [InlineData("sha256(b\"payroll salt\")", "sha256(b\"…\")")]
    [InlineData("password = \"hunter2\", x", "password = \"…\", x")]
    [InlineData("deriveTheHybridKeyForEveryPayrollRun(x)", "deriveTheHybridKeyForEveryPayrollRun(x)")]
    public void A_kept_line_loses_key_material_and_keeps_names(string line, string expected) =>
        Assert.Equal(expected, SourceText.Clean(line, name => name.StartsWith("TLS_", StringComparison.Ordinal) || name.StartsWith("RSA/", StringComparison.Ordinal)));

    [Fact]
    public void The_scanner_keeps_long_algorithm_names_and_masks_a_key_on_the_same_line()
    {
        var text = Scan("a.java", "f(Signature.getInstance(\"SHA3-512withECDSAinP1363Format\"), \"0123456789abcdef0123456789abcdef\");").Findings.Single().Text;
        Assert.Equal("f(Signature.getInstance(\"SHA3-512withECDSAinP1363Format\"), \"…\");", text);
        var suites = Scan("a.conf", "ssl_ciphers ECDHE-RSA-CHACHA20-POLY1305-SHA256:DHE-RSA-AES256-GCM-SHA384;").Findings.Single();
        Assert.Equal("ssl_ciphers ECDHE-RSA-CHACHA20-POLY1305-SHA256:DHE-RSA-AES256-GCM-SHA384;", suites.Text);
    }

    [Fact]
    public void A_key_where_an_algorithm_belongs_is_not_kept_as_its_name()
    {
        var finding = Assert.Single(Scan("a.java", "MessageDigest.getInstance(\"0123456789abcdef0123456789abcdef\");").Findings);
        Assert.Equal(("hash", (string?)null), (finding.Classification, finding.Algorithm));
        Assert.Contains("looks like a key", finding.UnknownReason);
        Assert.DoesNotContain("0123456789abcdef", finding.Text);
    }

    [Fact]
    public void A_kept_line_is_cut_to_240_characters()
    {
        var text = Scan("a.go", "x := aes.NewCipher(k)" + string.Concat(Enumerable.Repeat(" + word", 100))).Findings.Single().Text!;
        Assert.Equal(SourceText.MaxLine, text.Length);
        Assert.StartsWith("x := aes.NewCipher(k)", text);
    }

    [Fact]
    public void A_file_that_is_not_a_zip_and_a_zip_with_too_many_entries_are_refused()
    {
        Assert.Equal("not_a_zip", Assert.Throws<CodeScanException>(() => Scan(Encoding.UTF8.GetBytes("not a zip"))).Code);
        var refused = Assert.Throws<CodeScanException>(() => Scan(Zip(("a.py", ""), ("b.py", ""), ("c.py", "")), new() { MaxEntries = 2 }));
        Assert.Equal("too_many_files", refused.Code);
        Assert.Contains("3 entries. The limit is 2", refused.Message);
    }

    [Fact]
    public void Too_much_uncompressed_stops_the_scan_and_says_so()
    {
        var filler = "hashlib.md5(x)\n" + new string(' ', 600_000);
        var result = Scan(Zip(("a.py", filler), ("b.py", filler), ("c.py", filler)), new() { MaxUncompressedBytes = 1024 * 1024 });
        Assert.Equal(1, result.FilesRead);
        Assert.Equal([("notReached", 2)], result.Skipped.Select(s => (s.Name, s.Files)));
        Assert.Contains("more than 1 MB uncompressed", result.CutReason);
        Assert.Single(result.Findings);
    }

    /// <summary>Writes a false uncompressed size for the only entry, in both places a zip states it.</summary>
    private static byte[] Lie(byte[] zip, uint size)
    {
        var span = zip.AsSpan();
        var central = span.IndexOf("PK\u0001\u0002"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(central + 24)..], size);
        BinaryPrimitives.WriteUInt32LittleEndian(span[22..], size);
        return zip;
    }

    [Fact]
    public void A_header_that_lies_about_the_size_gains_nothing()
    {
        var zip = Lie(Zip(("a.py", "hashlib.md5(x)\n" + new string(' ', 3_000_000))), 10);
        var result = Scan(zip, new() { MaxFileBytes = 1024 * 1024 });
        Assert.Empty(result.Findings);
        Assert.Equal(0, result.FilesRead);
        // Which of the two depends on whether .NET stops at the stated size. Never "read".
        Assert.Contains(Assert.Single(result.Skipped).Name, new[] { "tooLarge", "damaged" });
    }

    [Fact]
    public void One_large_file_is_skipped_and_the_others_are_read()
    {
        var result = Scan(Zip(("big.py", new string('x', 3000)), ("small.py", "hashlib.md5(x)")), new() { MaxFileBytes = 1000 });
        Assert.Equal([("tooLarge", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
        Assert.Equal("small.py", Assert.Single(result.Findings).Path);
        Assert.Null(result.CutReason);
    }

    [Fact]
    public void Findings_past_the_limit_are_counted_and_the_scan_says_it_was_cut()
    {
        var result = Scan(Zip(("a.py", string.Concat(Enumerable.Repeat("hashlib.md5(x)\n", 12)))), new() { MaxFindings = 5 });
        Assert.Equal((5, 12), (result.Findings.Count, result.Counts.Hash));
        Assert.Equal("This review lists 5 of 12 findings.", result.CutReason);
    }

    [Theory]
    [InlineData("../../etc/passwd.py", "etc/passwd.py")]
    [InlineData("/root/a.py", "root/a.py")]
    [InlineData("src\\main\\..\\a.py", "src/main/a.py")]
    [InlineData("a/./b.py", "a/b.py")]
    public void An_entry_name_is_only_a_label(string name, string expected)
    {
        Assert.Equal(expected, CodeScanner.CleanPath(name));
        Assert.Equal(expected, Assert.Single(Scan(Zip((name, "hashlib.md5(x)")), repository: "https://github.com/example/payroll").Findings).Path);
        // Without a repository the one folder around it goes too, and nothing unsafe comes back.
        Assert.Equal(expected[(expected.IndexOf('/') + 1)..], Assert.Single(Scan(name, "hashlib.md5(x)").Findings).Path);
    }

    private const string Use = "hashlib.md5(x)";
    private static string[] Paths(string source, string? repository, params string[] names) =>
        [.. Scan(Zip([.. names.Select(n => (n, Use))]), source: source, repository: repository).Findings.Select(f => f.Path)];

    [Fact]
    public void The_one_folder_around_everything_is_left_out_of_the_labels()
    {
        static string[] Uploaded(params string[] names) => Paths(CodeScanSource.Upload, null, names);
        // As GitHub packs a repository, and as "compress this folder" does.
        Assert.Equal(["apps/web/a.py", "b.py"], Uploaded("owner-repo-0a1b2c/apps/web/a.py", "owner-repo-0a1b2c/b.py"));
        Assert.Equal(["a.py", "lib/b.py"], Uploaded("project\\a.py", "project\\lib\\b.py"));
        // A file beside the folder or two folders: nothing is the wrapping.
        Assert.Equal(["a.py", "project/b.py"], Uploaded("a.py", "project/b.py"));
        Assert.Equal(["one/a.py", "two/b.py"], Uploaded("one/a.py", "two/b.py"));
        // What the folder holds never counts: a second thing in it changes no label.
        Assert.Equal(["main/a.py"], Uploaded("src/main/a.py"));
        Assert.Equal(["main/a.py", "test.py"], Uploaded("src/main/a.py", "src/test.py"));
    }

    [Theory]
    [InlineData("payroll-main/src/a.py", "src/a.py")]
    [InlineData("Payroll/src/a.py", "src/a.py")]
    [InlineData("example-payroll-0a1b2c3/src/a.py", "src/a.py")]
    [InlineData("src/a.py", "src/a.py")]
    [InlineData("payrolls/a.py", "payrolls/a.py")]
    [InlineData("example-payroll-main/a.py", "example-payroll-main/a.py")]
    public void With_a_repository_only_a_folder_named_after_it_or_a_commit_is_left_out(string name, string path)
    {
        const string Repository = "https://github.com/example/payroll";
        Assert.Equal([path], Paths(CodeScanSource.Upload, Repository, name));
        var beside = name.Split('/')[0] + "/b/b.py";
        Assert.Contains(path, Paths(CodeScanSource.Upload, Repository, name, beside));
    }

    [Theory]
    [InlineData("payroll-main/src/a.py", "payroll-main/src/a.py")]
    [InlineData("src/a.py", "src/a.py")]
    [InlineData("example-payroll-0a1b2c3/src/a.py", "src/a.py")]
    public void A_pipeline_sends_its_own_folders_and_only_an_archive_folder_is_left_out(string name, string path)
    {
        Assert.Equal([path], Paths(CodeScanSource.Pipeline, "https://github.com/example/payroll", name));
        Assert.Equal([path], Paths(CodeScanSource.Pipeline, null, name));
    }

    [Fact]
    public void The_folder_of_a_fetched_archive_is_left_out_whatever_its_name() =>
        Assert.Equal(["src/a.py"], Paths(CodeScanSource.Repository, "https://gitlab.com/example/hr/payroll", "anything/src/a.py"));

    [Fact]
    public void The_name_of_the_folder_that_is_left_out_skips_nothing()
    {
        foreach (var folder in new[] { "LabTests", "vendor", "tests", "node_modules" })
        {
            Assert.Equal(["x/a.py", "y/b.py"], Paths(CodeScanSource.Upload, null, $"{folder}/x/a.py", $"{folder}/y/b.py"));
            Assert.Empty(Paths(CodeScanSource.Upload, null, $"lab/{folder}/a.py", $"lab/{folder}/b.py"));
            // Where the folder stays in the path, it counts.
            Assert.Empty(Paths(CodeScanSource.Upload, "https://github.com/example/payroll", $"{folder}/x/a.py", $"{folder}/y/b.py"));
        }
    }

    [Fact]
    public void What_macOS_adds_to_a_zip_is_neither_read_nor_counted()
    {
        var result = Scan(Zip(("payroll/a.py", Use), ("payroll/.DS_Store", "x"), (".DS_Store", "x"), ("__MACOSX/payroll/._a.py", Use), ("__MACOSX/._payroll", "x")));
        Assert.Equal(("a.py", "payroll", 1, 0), (Assert.Single(result.Findings).Path, result.Wrapper, result.FilesRead, result.Skipped.Count));
    }

    [Fact]
    public void A_long_path_keeps_its_end()
    {
        var path = CodeScanner.CleanPath(string.Concat(Enumerable.Repeat("folder/", 100)) + "a.py");
        Assert.Equal(CodeScanner.MaxPath, path.Length);
        Assert.EndsWith("/a.py", path);
    }

    [Fact]
    public void Limits_that_cannot_work_are_reported_at_the_start()
    {
        static IEnumerable<string> Said(CodeScanOptions limits) => CoveOptionsValidator.Validate(new CoveOptions { CodeScan = limits }).Where(e => e.Contains("Cove:CodeScan", StringComparison.Ordinal));
        Assert.Empty(Said(new()));
        Assert.Single(Said(new() { MaxSeconds = 0 }));
        Assert.Single(Said(new() { MaxUploadBytes = 2L * 1024 * 1024 * 1024 }));
    }
}
