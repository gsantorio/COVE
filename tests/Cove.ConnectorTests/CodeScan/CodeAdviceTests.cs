using Cove.Connectors.CodeScan;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>What a finding says: the problem, what to do and the standard. The sentences are worked out from what the scanner finds in real lines.</summary>
public class CodeAdviceTests
{
    private const string Exchange = "Replace it with ML-KEM, or with the hybrid group X25519MLKEM768.", Sign = "Sign with ML-DSA. SLH-DSA also works.", Group = "Add the hybrid group X25519MLKEM768. It needs TLS 1.3.",
        Suite = "Use TLS 1.3 with the hybrid group X25519MLKEM768.", Ssh = "Add the hybrid method mlkem768x25519-sha256. It needs OpenSSH 9.9 or later.", Agree = "Agree on a key with ML-KEM, then encrypt with AES-256.",
        KemKey = "Make an ML-KEM key instead, or use the hybrid group X25519MLKEM768.", SignKey = "Make an ML-DSA key instead. SLH-DSA also works.", EitherKey = "Make an ML-KEM key for key exchange or an ML-DSA key for signatures instead.",
        SshSign = "Plan to move to the hybrid key type ssh-mldsa44-ed25519. It needs OpenSSH 10.6 or later and is still new.", Hmac = "Use HMAC-SHA-256.", Hash = "Use SHA-256 or SHA-3.", Cipher = "Use AES-256-GCM.", Value = "Look up the value. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement.", Groups = "Check which key exchange groups this server allows.";
    private const string Kem = "FIPS 203", Signing = "FIPS 204, FIPS 205", Both = "FIPS 203, FIPS 204";
    private const string NeedsNew = "Quantum-safe key exchange needs TLS 1.3.";
    private const string Later = "A quantum computer can later read traffic recorded today", Variable = "The algorithm used here is not known: it is set in a variable.";

    private static List<(CodeFinding Finding, CodeDirection Says)> Read(string file, string text)
    {
        var findings = Scan(file, text + "\n").Findings;
        var advice = new CodeLineAdvice(findings.Select(f => (f.Path, f.Line, f.RuleId, f.Function, f.Classification, f.Weakness is not null)));
        return [.. findings.Select(f => (f, advice.For(f)))];
    }

    [Theory]
    // Key exchange.
    [InlineData("a.java", "KeyAgreement.getInstance(\"X25519\");", "This uses X25519 key exchange. " + Later + ".", Exchange, Kem)]
    [InlineData("a.java", "KeyAgreement.getInstance(\"DiffieHellman\");", "This uses Diffie-Hellman key exchange. " + Later + ".", Exchange, Kem)]
    [InlineData("a.go", "ecdh.P256()", "This uses P-256 key exchange. " + Later + ".", Exchange, Kem)]
    [InlineData("sshd_config", "KexAlgorithms curve25519-sha256,ecdh-sha2-nistp256", "This uses key exchange with X25519 and P-256. " + Later + ".", Ssh, Kem)]
    [InlineData("sshd_config", "KexAlgorithms diffie-hellman-group14-sha1", "This uses Diffie-Hellman key exchange. " + Later + ", and this exchange is weak today: it uses SHA-1.", Ssh, Kem)]
    [InlineData("sshd_config", "KexAlgorithms curve25519-sha256,diffie-hellman-group1-sha1", "This uses key exchange with X25519 and Diffie-Hellman. " + Later + ", and part of this list is weak today: this Diffie-Hellman group is smaller than 2048 bits.", Ssh, Kem)]
    // One short name for two groups, and only one of them is weak.
    [InlineData("sshd_config", "KexAlgorithms diffie-hellman-group16-sha512,diffie-hellman-group14-sha1", "This uses Diffie-Hellman key exchange. " + Later + ", and part of this list is weak today: it uses SHA-1.", Ssh, Kem)]
    // Signatures.
    [InlineData("a.java", "Signature.getInstance(\"SHA256withRSA\");", "This uses RSA signatures. A quantum computer can forge them.", Sign, Signing)]
    [InlineData("a.java", "Signature.getInstance(\"SHA256withECDSA\");", "This uses ECDSA signatures. A quantum computer can forge them.", Sign, Signing)]
    [InlineData("a.java", "Signature.getInstance(\"Ed25519\");", "This uses Ed25519 signatures. A quantum computer can forge them.", Sign, Signing)]
    [InlineData("a.java", "Signature.getInstance(\"SHA1withRSA\");", "This uses RSA signatures. A quantum computer can forge them, and the algorithm is weak today: it uses SHA-1 or MD5.", Sign, Signing)]
    [InlineData("a.java", "Signature.getInstance(\"SHA256withDSA\");", "This uses DSA signatures. A quantum computer can forge them, and the algorithm is weak today: NIST no longer allows DSA for new signatures.", Sign, Signing)]
    [InlineData("sshd_config", "HostKeyAlgorithms ssh-ed25519,rsa-sha2-256,ssh-rsa", "This uses signatures with Ed25519 and RSA. A quantum computer can forge them.", SshSign, null)]
    [InlineData("sshd_config", "HostKeyAlgorithms ssh-ed25519", "This uses Ed25519 signatures. A quantum computer can forge them.", SshSign, null)]
    [InlineData("a.js", "crypto.createHash('RSA-SHA256')", "This name stands for an RSA signature. A quantum computer can forge it.", Sign, Signing)]
    // Encryption with a public key.
    [InlineData("a.java", "Cipher.getInstance(\"RSA/ECB/OAEPWithSHA-256AndMGF1Padding\");", "This uses RSA encryption. A quantum computer can break it.", Agree, Kem)]
    // Keys that are made.
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"RSA\");", "This makes an RSA key. A quantum computer can break keys of this kind.", EitherKey, Both)]
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"EC\");", "This makes an elliptic-curve key. A quantum computer can break keys of this kind.", EitherKey, Both)]
    [InlineData("a.java", "new ECGenParameterSpec(\"secp256r1\");", "This makes a P-256 key. A quantum computer can break keys of this kind.", EitherKey, Both)]
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"X25519\");", "This makes an X25519 key. A quantum computer can break keys of this kind.", KemKey, Kem)]
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"DH\");", "This makes a Diffie-Hellman key. A quantum computer can break keys of this kind.", KemKey, Kem)]
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"Ed25519\");", "This makes an Ed25519 key. A quantum computer can break keys of this kind.", SignKey, Signing)]
    [InlineData("a.cs", "ECDsa.Create()", "This makes an ECDSA key. A quantum computer can break keys of this kind.", SignKey, Signing)]
    [InlineData("a.java", "new ECGenParameterSpec(\"secp160r1\");", "This makes a secp160r1 key. A quantum computer can break keys of this kind, and this one is weak today: this curve is smaller than 224 bits.", EitherKey, Both)]
    [InlineData("a.py", "rsa.generate_private_key(public_exponent=65537, key_size=1024)", "This makes an RSA key. A quantum computer can break keys of this kind, and this one is weak today: RSA keys smaller than 2048 bits are not allowed for new signatures.", EitherKey, Both)]
    // TLS settings.
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519;", "This TLS setting allows only X25519, which is not quantum-safe.", Group, Kem)]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519:prime256v1;", "This TLS setting allows only X25519 and P-256, which are not quantum-safe.", Group, Kem)]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519:prime256v1:secp384r1:secp521r1:x448;", "This TLS setting allows only X25519, P-256, P-384 and 2 more, which are not quantum-safe.", Group, Kem)]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519:secp192r1;", "This TLS setting allows only X25519 and secp192r1, which are not quantum-safe. Part of this list is also weak today: this curve is smaller than 224 bits.", Group, Kem)]
    [InlineData("nginx.conf", "ssl_ciphers ECDHE-RSA-AES256-GCM-SHA384;", "This TLS setting allows ECDHE key exchange, which is not quantum-safe.", Suite, Kem)]
    [InlineData("nginx.conf", "ssl_ciphers AES256-SHA;", "This TLS setting allows RSA key exchange, which is not quantum-safe. It is also weak today: whoever gets the server's key later can read all recorded traffic.", Suite, Kem)]
    [InlineData("nginx.conf", "ssl_protocols TLSv1.2 TLSv1.3;", "This sets the TLS version. It does not show whether the key exchange is quantum-safe.", Groups, null)]
    [InlineData("nginx.conf", "ssl_protocols TLSv1.2;", "This sets the TLS version. It does not show whether the key exchange is quantum-safe.", Groups + " The quantum-safe ones need TLS 1.3.", null)]
    // Old versions of TLS. RFC 6176, RFC 7568 and RFC 8996.
    [InlineData("nginx.conf", "ssl_protocols SSLv2 SSLv3;", "This setting allows SSL 2.0 and SSL 3.0, which are out of date and weak today. " + NeedsNew, Suite, Kem)]
    [InlineData("nginx.conf", "ssl_protocols TLSv1 TLSv1.1;", "This setting allows TLS 1.0 and TLS 1.1, which are out of date and weak today. " + NeedsNew, Suite, Kem)]
    [InlineData("a.py", "c.minimum_version = ssl.TLSVersion.TLSv1", "This setting allows TLS 1.0, which is out of date and weak today. " + NeedsNew, Suite, Kem)]
    [InlineData("a.cs", "o.EnabledSslProtocols = SslProtocols.Tls;", "This setting allows TLS 1.0, which is out of date and weak today. " + NeedsNew, Suite, Kem)]
    [InlineData("a.go", "c.MinVersion = tls.VersionTLS11", "This setting allows TLS 1.1, which is out of date and weak today. " + NeedsNew, Suite, Kem)]
    [InlineData("a.c", "SSL_CTX_set_min_proto_version(ctx, SSL3_VERSION);", "This setting allows SSL 3.0, which is out of date and weak today. " + NeedsNew, Suite, Kem)]
    // Drafts, what is broken, and what is not finished.
    [InlineData("a.java", "KEM.getInstance(\"Kyber768\");", "Kyber768 is a withdrawn draft and does not work with the final standard.", "Replace it with ML-KEM.", Kem)]
    [InlineData("a.java", "Signature.getInstance(\"Dilithium3\");", "Dilithium3 is a withdrawn draft and does not work with the final standard.", "Replace it with ML-DSA.", "FIPS 204")]
    [InlineData("a.java", "Signature.getInstance(\"SPHINCS+\");", "SPHINCS+ is a withdrawn draft and does not work with the final standard.", "Replace it with SLH-DSA.", "FIPS 205")]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519Kyber768Draft00;", "X25519Kyber768Draft00 is a withdrawn draft and does not work with the final standard.", "Replace it with the hybrid group X25519MLKEM768.", Kem)]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519MLKEM768:X25519Kyber768Draft00;", "X25519Kyber768Draft00 is a withdrawn draft and does not work with the final standard.", "Remove X25519Kyber768Draft00 from this list.", null)]
    [InlineData("a.java", "KEM.getInstance(\"SIKEp434\");", "SIKEp434 is broken today. The attack needs no quantum computer.", "Replace it with ML-KEM.", Kem)]
    [InlineData("a.java", "Signature.getInstance(\"Falcon-512\");", "NIST has not finished the standard for Falcon-512.", "Do not rely on it in production yet.", null)]
    // Allowed, and with an end.
    [InlineData("a.py", "hashlib.sha224(x)", "sha224 is allowed until 2030. After that, NIST no longer accepts this strength.", "Plan to move to SHA-256 or SHA-3.", null)]
    [InlineData("a.java", "Cipher.getInstance(\"Blowfish/CBC/PKCS5Padding\");", "Blowfish is weak today: this cipher works in blocks of 64 bits, so long sessions leak data.", Cipher, null)]
    [InlineData("a.java", "Cipher.getInstance(\"ECIES\");", "This uses ECIES encryption. A quantum computer can break it.", Agree, Kem)]
    [InlineData("nginx.conf", "ssl_ciphers HIGH:!aNULL;", "The name HIGH is not known, so it is unclear whether this is quantum-safe.", Groups, null)]
    [InlineData("nginx.conf", "ssl_ciphers PSK-AES256-CBC-SHA;", "This TLS setting uses a key that both sides already share. The code does not show how that key was made.", "Find out how both sides got the shared key.", null)]
    [InlineData("a.py", "ctx.set_ciphers(NAMES)", Variable, "Look up the value, then check which key exchange groups it allows.", null)]
    // Weak today. A quantum computer is not the matter here.
    [InlineData("a.js", "crypto.createHash('md5')", "MD5 is broken today: two different files can get the same MD5 value.", Hash, null)]
    [InlineData("a.java", "KeyGenerator.getInstance(\"HmacMD5\");", "This HMAC uses MD5, which is out of date.", Hmac, null)]
    [InlineData("a.java", "Mac.getInstance(\"HmacSHA1\");", "This HMAC uses SHA-1, which is out of date.", Hmac, null)]
    [InlineData("a.js", "crypto.createHmac('md5', k)", "This HMAC uses MD5, which is out of date.", Hmac, null)]
    [InlineData("a.cs", "new HMACSHA1(k)", "This HMAC uses SHA-1, which is out of date.", Hmac, null)]
    [InlineData("a.cs", "HMACMD5.HashData(k, d)", "This HMAC uses MD5, which is out of date.", Hmac, null)]
    [InlineData("a.java", "Mac.getInstance(\"HmacSHA256\");", null, null, null)]
    [InlineData("a.java", "MessageDigest.getInstance(\"MD4\");", "MD4 is broken today: two different files can get the same MD4 value.", Hash, null)]
    [InlineData("a.java", "MessageDigest.getInstance(\"MD2\");", "MD2 is weak today: attacks on MD2 are known, and the IETF retired it in 2011.", Hash, null)]
    [InlineData("a.py", "hashlib.sha1(x)", "SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030.", Hash, null)]
    [InlineData("a.java", "Cipher.getInstance(\"DESede/CBC/PKCS5Padding\");", "3DES is out of date. NIST has not allowed it for new encryption since the end of 2023.", Cipher, null)]
    [InlineData("a.java", "Cipher.getInstance(\"DES/CBC/PKCS5Padding\");", "DES is broken today. Its key is so short that every possible key can be tried.", Cipher, null)]
    [InlineData("a.py", "ARC4.new(k)", "RC4 is broken today, and TLS forbids it.", Cipher, null)]
    [InlineData("a.cs", "new RC2CryptoServiceProvider()", "RC2 is weak today. TLS used it only with a 40-bit key, which is no longer allowed.", Cipher, null)]
    [InlineData("a.py", "algorithms.IDEA(k)", "IDEA is weak today. The internet standards body (IETF) advises against it in TLS.", Cipher, null)]
    [InlineData("a.c", "EVP_CIPHER_fetch(NULL, \"NULL\", NULL);", "NULL means no encryption. Anyone who sees the data can read it.", Cipher, null)]
    [InlineData("sshd_config", "Ciphers aes256-ctr,3des-cbc", "3DES is out of date. NIST has not allowed it for new encryption since the end of 2023.", "Remove 3DES from this list.", null)]
    [InlineData("sshd_config", "Ciphers aes256-ctr,3des-cbc,arcfour", "3DES and RC4 are weak today and should no longer be used.", "Remove 3DES and RC4 from this list.", null)]
    // Not known.
    [InlineData("a.java", "Signature.getInstance(name);", Variable, Value, null)]
    [InlineData("a.java", "Cipher.getInstance(name);", Variable, Value, null)]
    [InlineData("a.java", "KeyAgreement.getInstance(name);", Variable, Value, null)]
    [InlineData("a.go", "ecdsa.GenerateKey(curve, r)", Variable, Value, null)]
    [InlineData("a.java", "Signature.getInstance(\"SHA256\");", "This signature names only its hash. The kind of key decides whether it is quantum-safe.", "Find out which kind of key signs here. RSA, DSA and elliptic-curve keys need a quantum-safe replacement.", null)]
    [InlineData("a.java", "Cipher.getInstance(\"Example\");", "The name Example is not known, so it is unclear whether this is quantum-safe.", "Find out what this name stands for. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement.", null)]
    [InlineData("a.java", "KeyPairGenerator.getInstance(\"bWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1c1\");", "The algorithm used here is not known: the name looks like a key, so it was not kept.", "Check this line. If it holds a key, make a new one, keep it outside the code, and stop using this one.", null)]
    // Nothing is wrong.
    [InlineData("a.java", "MessageDigest.getInstance(\"SHA-256\");", null, null, null)]
    [InlineData("a.java", "MessageDigest.getInstance(name);", null, null, null)]
    [InlineData("a.java", "Cipher.getInstance(\"AES/GCM/NoPadding\");", null, null, null)]
    [InlineData("a.java", "KEM.getInstance(\"ML-KEM-768\");", null, null, null)]
    [InlineData("nginx.conf", "ssl_ecdh_curve X25519MLKEM768;", null, null, null)]
    public void A_finding_says_what_is_wrong_and_what_to_do(string file, string line, string? problem, string? advice, string? standard) =>
        Assert.Equal(new CodeDirection(problem, advice, standard), Assert.Single(Read(file, line)).Says);

    [Theory]
    [InlineData("server.pem", "-----BEGIN " + "PRIVATE KEY-----\nbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBh", "private")]
    [InlineData("a.py", "AES.new(b\"0123456789abcdef\")", "secret")]
    public void A_key_in_the_code_can_be_used_by_whoever_reads_it(string file, string text, string kind) =>
        Assert.Equal(new CodeDirection($"A {kind} key is written in the code. Anyone who can read the code can use it.", "Make a new key, keep it outside the code, and stop using this one."),
            Assert.Single(Read(file, text), f => f.Finding.Function == CodeFunction.HardCodedKey).Says);

    [Theory]
    [InlineData("-----BEGIN ENCRYPTED " + "PRIVATE KEY-----\n")]
    [InlineData("-----BEGIN RSA " + "PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\nDEK-Info: AES-128-CBC,0011\n\n")]
    [InlineData("-----BEGIN OPENSSH " + "PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAACmFlczI1Ni1jdHI")]
    public void An_encrypted_key_is_not_said_to_be_open_to_every_reader(string start) =>
        Assert.Equal(new CodeDirection("An encrypted private key is written in the code. It does not belong there: its passphrase is often nearby.", "Make a new key, keep it outside the code, and stop using this one."),
            Assert.Single(Read("server.pem", start + "bWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBh")).Says);

    [Fact]
    public void A_group_beside_a_quantum_safe_one_is_to_be_removed_later_and_not_told_to_add_one()
    {
        var remove = new CodeDirection("X25519 is still allowed next to a quantum-safe group.", "Remove X25519 once every client supports the quantum-safe group.");
        var add = new CodeDirection("This TLS setting allows only X25519, which is not quantum-safe.", Group, Kem);
        List<(string?, CodeDirection)> Of(string text) => [.. Read("nginx.conf", text).Select(f => (f.Finding.Algorithm, f.Says)).OrderBy(f => f.Algorithm, StringComparer.Ordinal)];
        Assert.Equal([("X25519", remove), ("X25519MLKEM768", CodeDirection.None)], Of("ssl_ecdh_curve X25519MLKEM768:X25519;"));
        // On another line it is another setting.
        Assert.Equal([("X25519", add), ("X25519MLKEM768", CodeDirection.None)], Of("ssl_ecdh_curve X25519MLKEM768;\nssl_ecdh_curve X25519;"));
        // Beside a name COVE does not know, it is not said to be the only one.
        Assert.Equal("This TLS setting allows X25519, which is not quantum-safe.", Of("ssl_ecdh_curve X25519:example;")[0].Item2.Problem);
        // A withdrawn draft beside it is another offer, and no quantum-safe one.
        Assert.Equal(new CodeDirection("This TLS setting allows X25519, which is not quantum-safe.", Group, Kem), Of("ssl_ecdh_curve X25519Kyber768Draft00:X25519;")[0].Item2);
        // Several at once, one of them weak.
        static CodeDirection Beside(string file, string text) => Read(file, text).Single(f => f.Finding.Classification == CryptoClass.Classical).Says;
        Assert.Equal(new CodeDirection("X25519 and Diffie-Hellman are still allowed next to a quantum-safe key exchange. Part of this list is also weak today: it uses SHA-1.", "Remove diffie-hellman-group14-sha1 now, and the rest once every client supports the quantum-safe one."),
            Beside("sshd_config", "KexAlgorithms mlkem768x25519-sha256,curve25519-sha256,diffie-hellman-group14-sha1"));
        // What is weak today does not wait, and with nothing else on the line there is no rest.
        Assert.Equal("Remove diffie-hellman-group1-sha1 now, and the rest once every client supports the quantum-safe one.", Beside("sshd_config", "KexAlgorithms mlkem768x25519-sha256,curve25519-sha256,diffie-hellman-group1-sha1").Advice);
        Assert.Equal("Remove secp192r1 now.", Beside("nginx.conf", "ssl_ecdh_curve X25519MLKEM768:secp192r1;").Advice);
    }

    [Fact]
    public void An_SSH_key_type_beside_a_quantum_safe_one_is_not_told_to_move_to_it()
    {
        static CodeDirection Classical(string text) => Read("sshd_config", text).Single(f => f.Finding.Classification == CryptoClass.Classical).Says;
        var findings = Read("sshd_config", "HostKeyAlgorithms ssh-mldsa44-ed25519@openssh.com,ssh-ed25519");
        Assert.Equal([("ssh-mldsa44-ed25519@openssh.com", CryptoClass.Hybrid, CodeDirection.None),
            ("ssh-ed25519", CryptoClass.Classical, new CodeDirection("Ed25519 is still allowed next to a quantum-safe key type.", "Remove Ed25519 once every client supports the quantum-safe one."))],
            findings.Select(f => (f.Finding.Algorithm!, f.Finding.Classification!, f.Says)));
        Assert.Equal("Remove Ed25519 and RSA once every client supports the quantum-safe one.", Classical("PubkeyAcceptedAlgorithms ssh-ed25519,ssh-mldsa44-ed25519,rsa-sha2-512").Advice);
        // On another line it is another setting.
        Assert.Equal(SshSign, Classical("HostKeyAlgorithms ssh-mldsa44-ed25519\nCASignatureAlgorithms ssh-ed25519").Advice);
        // In a program two signatures on one line are two calls and no offer.
        Assert.Equal(Sign, Read("a.java", "Signature.getInstance(\"ML-DSA-65\"); Signature.getInstance(\"Ed25519\");").Single(f => f.Finding.Classification == CryptoClass.Classical).Says.Advice);
    }

    private static CodeFinding Finding(string function, string? classification, string? algorithm, string? weakness = null, string? unknownReason = null) =>
        new("a.conf", 7, "x", function, algorithm, null, classification, weakness, null, unknownReason, null);

    [Theory]
    [InlineData("b.conf", 7, CodeFunction.TlsSetting, CryptoClass.Hybrid)]
    [InlineData("a.conf", 8, CodeFunction.TlsSetting, CryptoClass.Hybrid)]
    [InlineData("a.conf", 7, CodeFunction.Signature, CryptoClass.PostQuantum)]
    [InlineData("a.conf", 7, CodeFunction.TlsSetting, CryptoClass.Classical)]
    public void Only_a_quantum_safe_group_of_the_same_line_changes_the_advice(string path, int line, string function, string classification)
    {
        var group = Finding(CodeFunction.TlsSetting, CryptoClass.Classical, "X25519");
        Assert.Equal(CodeAdvice.For(group), new CodeLineAdvice([(path, line, "x", function, classification, false)]).For(group));
        // Nor does one change the advice for a signature.
        var signature = Finding(CodeFunction.Signature, CryptoClass.Classical, "RSA");
        Assert.Equal(CodeAdvice.For(signature), new CodeLineAdvice([("a.conf", 7, "x", CodeFunction.TlsSetting, CryptoClass.Hybrid, false)]).For(signature));
    }

    /// <summary>Every kind of use with every verdict, also those no rule gives today, and with reasons an older version may have stored.</summary>
    [Fact]
    public void A_problem_is_named_exactly_where_there_is_one_and_never_without_advice()
    {
        foreach (var function in CodeFunction.All)
            foreach (var classification in new[] { CryptoClass.Classical, CryptoClass.Hybrid, CryptoClass.PostQuantum, CryptoClass.Symmetric, CryptoClass.HashFunction, CryptoClass.Unknown, null })
                foreach (var weakness in AlgorithmWeakness.All.Append(null))
                    foreach (var algorithm in new[] { null, "RSA", "MD5", "Example", "X25519, P-256, secp3…" })
                        foreach (var reason in new[] { null, "An older reason.", CodeUnknown.InVariable, CodeUnknown.InVariableBefore, CodeUnknown.NoName, CodeUnknown.KeyLike, CodeUnknown.Version, CodeUnknown.HashOnly })
                        {
                            var says = CodeAdvice.For(Finding(function, classification, algorithm, weakness, reason));
                            var wrong = function == CodeFunction.HardCodedKey || classification is null or CryptoClass.Classical or CryptoClass.Unknown || (weakness is not null && classification is not (CryptoClass.Classical or CryptoClass.Unknown or null));
                            var which = $"{function} {classification} {weakness} {algorithm} {reason}: {says}";
                            Assert.True(wrong == says.Problem is not null && wrong == says.Advice is not null, which);
                            Assert.True(says.Standard is null || says.Advice is not null, which);
                            if (!wrong) continue;
                            // The number of a standard has its own place, and one or two sentences are enough.
                            Assert.DoesNotContain("FIPS", says.Advice + says.Problem);
                            foreach (var text in new[] { says.Problem!, says.Advice! })
                            {
                                Assert.EndsWith(".", text);
                                Assert.True(char.IsUpper(text[0]) && text.Split(". ").Length <= 2 && !text.Contains("  ") && !text.Contains(".."), which);
                            }
                            // A quantum computer breaks public keys, not hashes and symmetric encryption.
                            if (classification is CryptoClass.Symmetric or CryptoClass.HashFunction && function != CodeFunction.HardCodedKey) Assert.DoesNotContain("quantum", says.Problem + says.Advice);
                        }
    }

    [Fact]
    public void An_older_review_gets_the_same_words_for_an_algorithm_in_a_variable() =>
        Assert.Equal(CodeAdvice.For(Finding(CodeFunction.TlsSetting, CryptoClass.Unknown, null, null, CodeUnknown.InVariable)), CodeAdvice.For(Finding(CodeFunction.TlsSetting, CryptoClass.Unknown, null, null, CodeUnknown.InVariableBefore)));

    [Fact]
    public void A_list_that_was_cut_does_not_show_half_a_name() =>
        Assert.Equal("This TLS setting allows only X25519, P-256 and more, which are not quantum-safe.", CodeAdvice.For(Finding(CodeFunction.TlsSetting, CryptoClass.Classical, "X25519, P-256, secp3…")).Problem);
}
