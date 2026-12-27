using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>Java, Kotlin, C#, Go and C: a name that chooses an algorithm without the call that would use it, and what only looks like one.</summary>
public sealed class CodeScannerNamesCompiledTests
{
    /// <summary>The first and the last name of each rule's list, and a line that is one name or one character away from both.</summary>
    [Theory]
    [InlineData("java.signature-name", "A.java", """static final String ALG = "SHA256withRSA";""", """static final String ALG = "RSASSA-PSS";""", """static final String ALG = "SHA256withRSAx";""")]
    [InlineData("java.signature-name", "A.kt", """val algorithm: String = "ECDSA" """, """val algorithm: String = "EdDSA" """, """val title: String = "EdDSA" """)]
    [InlineData("java.cipher-name", "A.java", """static final String MODE = "AES/GCM/NoPadding";""", """static final String MODE = "ARCFOUR";""", """static final String MODE = "AES/readme";""")]
    [InlineData("java.cipher-short-name", "A.java", """return new SecretKeySpec(raw, "AES");""", """return new SecretKeySpec(raw, "ChaCha20");""", """return new SecretText(raw, "ChaCha20");""")]
    [InlineData("java.cipher-short-name", "A.kt", """private const val KEY_ALGORITHM = "AES" """, """private const val KEY_ALGORITHM = "ChaCha20" """, """private const val KEY_LABEL = "AES" """)]
    [InlineData("java.rsa-cipher-name", "A.java", """static final String MODE = "RSA/ECB/PKCS1Padding";""", """static final String MODE = "RSA/None/OAEPWithSHA-256AndMGF1Padding";""", """static final String MODE = "RSA/readme";""")]
    [InlineData("java.mac-name", "A.java", """return new SecretKeySpec(bytes, "HmacSHA3-256");""", """return new SecretKeySpec(bytes, "HmacMD5");""", """return new SecretKeySpec(bytes, "HmacMD5Test");""")]
    [InlineData("java.digest-name", "A.java", """static final String DIGEST = "MD5";""", """static final String DIGEST = "RIPEMD-160";""", """static final String LABEL = "MD5";""")]
    [InlineData("java.digest-name", "A.kt", """val d = Tools.getMessageDigest("MD5")""", """val d = Tools.getMessageDigest("RIPEMD160")""", """val d = Tools.show("RIPEMD160")""")]
    [InlineData("java.key-name", "A.java", """return tools.getKeyPairGen("RSA").generateKeyPair();""", """return tools.getKeyPairGen("SLH-DSA").generateKeyPair();""", """return tools.getKeyPair("RSA");""")]
    [InlineData("java.hash-member", "A.java", """builder.setHashType(HashType.MD5);""", """builder.setHashType(HashType.SHA3_256);""", """builder.setState(State.SHA3_256);""")]
    [InlineData("java.curve-member", "A.java", """k = generateKeyPair(CurveType.NIST_P256);""", """k = generateKeyPair(CurveType.Ed448);""", """k = loadKeyPair(CurveType.NIST_P256);""")]
    [InlineData("java.curve-member", "A.cs", """var k = tools.GenerateKey(ECCurve.NamedCurves.nistP256);""", """var k = tools.GenerateKey(ECCurve.NamedCurves.brainpoolP256r1);""", """var c = ECCurve.NamedCurves.nistP256;""")]
    [InlineData("android.key", "A.kt", """start(KeyProperties.KEY_ALGORITHM_RSA)""", """start(KeyProperties.KEY_ALGORITHM_EC)""", """start(KeyProperties.KEY_ALGORITHM_ECX)""")]
    [InlineData("android.cipher", "A.kt", """val t = KeyProperties.KEY_ALGORITHM_AES + "/x" """, """val t = KeyProperties.KEY_ALGORITHM_3DES + "/x" """, """val t = KeyProperties.KEY_ALGORITHM_AESX + "/x" """)]
    [InlineData("android.digest", "A.java", """b.setDigests(KeyProperties.DIGEST_MD5);""", """b.setDigests(KeyProperties.DIGEST_SHA512);""", """b.setDigests(KeyProperties.DIGEST_NONE);""")]
    [InlineData("android.hmac", "A.kt", """start(KeyProperties.KEY_ALGORITHM_HMAC_SHA1)""", """start(KeyProperties.KEY_ALGORITHM_HMAC_SHA512)""", """start(KeyProperties.KEY_ALGORITHM_HMAC_NONE)""")]
    [InlineData("java.tls-suite-name", "A.kt", """client.cipherSuites("SSL_RSA_WITH_RC4_128_SHA")""", """client.cipherSuites(CipherSuite.TLS_CHACHA20_POLY1305_SHA256)""", """val s = CipherSuite.TLS_CHACHA20_POLY1305_SHA256""")]
    [InlineData("java.jwt-method", "A.java", """var a = Algorithm.RSA256(publicKey, null);""", """var a = Algorithm.ECDSA512(publicKey, null);""", """var a = Shape.ECDSA512(publicKey, null);""")]
    [InlineData("java.jwt-mac-method", "A.java", """var a = Algorithm.HMAC256(secret);""", """var a = Algorithm.HMAC512(secret);""", """var a = Algorithm.HMAC(secret);""")]
    [InlineData("jose.name-signature", "A.java", """header = new Header(JWSAlgorithm.RS256);""", """header = new Header(JWSAlgorithm.EdDSA);""", """header = new Header(JWSAlgorithm.RS2560);""")]
    [InlineData("jose.name-signature", "a.go", """token := jwt.New(jwt.SigningMethodPS256)""", """token := jwt.New(jwt.SigningMethodES512)""", """token := jwt.New(jwt.SigningMethodNone)""")]
    [InlineData("jose.name-signature", "A.cs", """options.Algorithm = "ES384";""", """options.Algorithm = "ES256K";""", """options.Name = "ES256K";""")]
    [InlineData("jose.name-mac", "A.kt", """key.setAlgorithm(Algorithm.HS256)""", """key.setAlgorithm(Algorithm.HS512)""", """key.setAlgorithm(Algorithm.HS5120)""")]
    [InlineData("jose.name-encryption", "A.cs", """JWT.Encode(json, key, JweAlgorithm.RSA_OAEP);""", """JWT.Encode(json, key, JweAlgorithm.RSA1_5);""", """JWT.Encode(json, key, JweAlgorithm.DIR);""")]
    [InlineData("jose.name-exchange", "a.go", """alg := jose.ECDH_ES""", """alg := jose.ECDH_ES_A256KW""", """alg := jose.A256KW""")]
    [InlineData("name.curve", "A.cs", """var pair = GenerateKeyPair("secp256r1", random);""", """var pair = GenerateKeyPair("P-521", random);""", """var pair = GenerateKeyPair("P-5210", random);""")]
    [InlineData("name.tls-group", "A.kt", """val groups = listOf("X25519MLKEM768")""", """val groups = listOf("ffdhe2048")""", """val groups = listOf("X25519MLKEM")""")]
    [InlineData("ssh.exchange-name", "A.java", """config.setKexAlgorithms("diffie-hellman-group14-sha256");""", """config.setKexAlgorithms("mlkem768x25519-sha256");""", """config.setKexAlgorithms("diffie-hellman");""")]
    [InlineData("ssh.signature-name", "a.go", """hostKeyAlgorithms := []string{"ssh-rsa"}""", """hostKeyAlgorithms := []string{"sk-ssh-ed25519@openssh.com"}""", """hostKeyAlgorithms := []string{"ssh-rsa-key-file"}""")]
    [InlineData("cs.hash-name", "A.cs", """return HashAlgorithmName.MD5;""", """return HashAlgorithmName.SHA3_256;""", """return HashAlgorithmName.SHA3_X;""")]
    [InlineData("cs.hash-name", "A.cs", """return CngAlgorithm.MD5;""", """return CngAlgorithm.Sha512;""", """return CngAlgorithm.Shape;""")]
    [InlineData("cs.hash-name", "A.cs", """var h = HashAlgorithm.Create("MD5");""", """var h = HashAlgorithm.Create("SHA");""", """var h = HashAlgorithm.Create("Rijndael");""")]
    [InlineData("cs.prf", "A.cs", """Pbkdf2(p, s, KeyDerivationPrf.HMACSHA1, n, 32);""", """Pbkdf2(p, s, KeyDerivationPrf.HMACSHA512, n, 32);""", """Pbkdf2(p, s, KeyDerivationPrf.HMACSHA3, n, 32);""")]
    [InlineData("cs.cng-key", "A.cs", """CngKey.Create(CngAlgorithm.Rsa);""", """CngKey.Create(CngAlgorithm.ECDiffieHellmanP521);""", """CngKey.Create(CngAlgorithm.Rsa2);""")]
    [InlineData("cs.security-signature", "A.cs", """new SigningCredentials(key, SecurityAlgorithms.RsaSsaPssSha256);""", """new SigningCredentials(key, SecurityAlgorithms.EcdsaSha512Signature);""", """new SigningCredentials(key, SecurityAlgorithms.EcdsaSha);""")]
    [InlineData("cs.security-hash", "A.cs", """new SigningCredentials(key, SecurityAlgorithms.HmacSha256Signature);""", """new SigningCredentials(key, SecurityAlgorithms.Sha512Digest);""", """new SigningCredentials(key, SecurityAlgorithms.HmacSha);""")]
    [InlineData("cs.security-encryption", "A.cs", """var a = SecurityAlgorithms.RsaOAEP;""", """var a = SecurityAlgorithms.RsaV15KeyWrap;""", """var a = SecurityAlgorithms.Aes128KW;""")]
    [InlineData("cs.security-exchange", "A.cs", """var a = SecurityAlgorithms.EcdhEs;""", """var a = SecurityAlgorithms.EcdhEsA256kw;""", """var a = SecurityAlgorithms.EcdhEsX;""")]
    [InlineData("openssl.cipher-name", "a.c", """#define TICKET_CIPHER EVP_aes_256_cbc""", """#define TICKET_CIPHER EVP_chacha20_poly1305""", """#define TICKET_CIPHER EVP_aes_size""")]
    [InlineData("openssl.digest-name", "a.c", """start(ctx, EVP_md5, key);""", """start(ctx, EVP_ripemd160, key);""", """start(ctx, EVP_md5_size, key);""")]
    [InlineData("openssl.digest-name", "a.c", """md = EVP_get_digestbyname("md5");""", """md = EVP_get_digestbyname("ripemd160");""", """md = EVP_get_digestbyname("ripemd");""")]
    [InlineData("openssl.digest-name", "a.c", """p = OSSL_PARAM_construct_utf8_string(OSSL_MAC_PARAM_DIGEST, "MD5", 0);""", """p = OSSL_PARAM_construct_utf8_string(OSSL_MAC_PARAM_DIGEST, "RIPEMD160", 0);""", """p = OSSL_PARAM_construct_utf8_string(OSSL_MAC_PARAM_CIPHER, "MD5", 0);""")]
    [InlineData("openssl.cipher-by-name", "a.c", """c = EVP_get_cipherbyname("aes-256-cbc");""", """c = EVP_get_cipherbyname("chacha20-poly1305");""", """c = EVP_get_cipherbyname("aes");""")]
    [InlineData("openssl.nid-curve", "a.c", """EVP_PKEY_CTX_set_ec_paramgen_curve_nid(ctx, NID_X9_62_prime256v1);""", """EVP_PKEY_CTX_set_ec_paramgen_curve_nid(ctx, NID_ED448);""", """EVP_PKEY_CTX_set_ec_paramgen_curve_nid(ctx, NID_undef);""")]
    [InlineData("openssl.nid-digest", "a.c", """RSA_verify(NID_md5, d, n, s, len, key);""", """RSA_verify(NID_ripemd160, d, n, s, len, key);""", """RSA_check(NID_md5, d, n, s, len, key);""")]
    [InlineData("openssl.suite-list", "a.c", """#define CIPHERS "ECDHE-RSA-AES128-GCM-SHA256" """, """const char *c = "TLS_CHACHA20_POLY1305_SHA256";""", """#define NOTE "HIGH and low" """)]
    [InlineData("mbedtls.digest", "a.c", """mbedtls_md_info_from_type(MBEDTLS_MD_MD5);""", """mbedtls_md_info_from_type(MBEDTLS_MD_RIPEMD160);""", """mbedtls_md_info_from_type(MBEDTLS_MD_NONE);""")]
    [InlineData("mbedtls.curve", "a.c", """mbedtls_ecp_gen_key(MBEDTLS_ECP_DP_SECP256R1, k, f, r);""", """mbedtls_ecdsa_genkey(&c, MBEDTLS_ECP_DP_CURVE448, f, r);""", """mbedtls_ecp_group_load(&g, MBEDTLS_ECP_DP_CURVE448);""")]
    [InlineData("mbedtls.cipher", "a.c", """mbedtls_cipher_info_from_type(MBEDTLS_CIPHER_AES_128_CBC);""", """mbedtls_cipher_info_from_type(MBEDTLS_CIPHER_CHACHA20);""", """mbedtls_cipher_info_from_type(MBEDTLS_CIPHER_NONE);""")]
    [InlineData("cng.digest", "a.c", """BCryptOpenAlgorithmProvider(&h, BCRYPT_MD5_ALGORITHM, NULL, 0);""", """CryptCreateHash(p, CALG_SHA_512, 0, 0, &h);""", """open(&h, BCRYPT_MD5_ALGORITHM, NULL, 0);""")]
    [InlineData("cng.cipher", "a.c", """BCryptOpenAlgorithmProvider(&h, BCRYPT_AES_ALGORITHM, NULL, 0);""", """CryptGenKey(p, CALG_RC2, 0, &k);""", """CryptGenKey(p, CALG_NO_SIGN, 0, &k);""")]
    [InlineData("go.hash-name", "a.go", """opts := crypto.MD5""", """opts := crypto.BLAKE2b_256""", """opts := shapes.MD5""")]
    [InlineData("go.hash-name", "a.go", """sum := tools.Of(md5.New, data)""", """sum := tools.Of(sha3.New256, data)""", """sum := make([]byte, md5.Size)""")]
    [InlineData("go.hmac", "a.go", """mac := hmac.New(md5.New, key)""", """key := pbkdf2.Key(password, salt, 4096, 32, sha3.New256)""", """mac := cmac.New(sha3.New256, key)""")]
    [InlineData("openssl.hmac", "a.c", """HMAC(EVP_md5(), key, 16, data, n, out, &len);""", """PKCS5_PBKDF2_HMAC(p, n, s, 8, 1000, EVP_ripemd160(), 32, out);""", """MAC(EVP_ripemd160(), key, 16, data, n, out, &len);""")]
    [InlineData("openssl.hmac", "a.c", """HMAC(EVP_get_digestbyname("md5"), key, 16, d, n, o, &len);""", """HMAC_Init_ex(c, key, 16, EVP_get_digestbyname("ripemd160"), NULL);""", """HMAC(EVP_get_digestbyname("ripemd"), key, 16, d, n, o, &len);""")]
    [InlineData("mbedtls.hmac", "a.c", """mbedtls_md_hmac(mbedtls_md_info_from_type(MBEDTLS_MD_MD5), k, 16, d, n, o);""", """mbedtls_pkcs5_pbkdf2_hmac_ext(MBEDTLS_MD_RIPEMD160, p, n, s, 8, 1000, 32, o);""", """mbedtls_md_info_from_type(MBEDTLS_MD_RIPEMD160);""")]
    [InlineData("cs.kdf", "A.cs", """var k = Rfc2898DeriveBytes.Pbkdf2(p, s, 1000, HashAlgorithmName.MD5, 32);""", """var k = HKDF.DeriveKey(HashAlgorithmName.SHA3_512, secret, 32);""", """var k = Tools.DeriveKey(HashAlgorithmName.SHA3_512, secret, 32);""")]
    [InlineData("bc.hmac", "A.java", """HMac mac = new HMac(new MD5Digest());""", """HMac mac = new HMac(new SHA3Digest(256));""", """CMac mac = new CMac(new SHA3Digest(256));""")]
    [InlineData("java.hash-call", "A.java", """id = DigestUtils.md5Hex(x);""", """id = DigestUtils.sha3_512Hex(x);""", """id = DigestUtils.sha3_x(x);""")]
    [InlineData("go.curve", "a.go", """key, err := tools.GenerateKey(elliptic.P224(), r)""", """key, err := tools.GenerateKey(elliptic.P521(), r)""", """key, err := tools.LoadKey(elliptic.P521(), r)""")]
    [InlineData("go.signature-name", "a.go", """t.SignatureAlgorithm = x509.MD5WithRSA""", """t.SignatureAlgorithm = x509.PureEd25519""", """t.SignatureAlgorithm = x509.UnknownSignatureAlgorithm""")]
    [InlineData("go.key-seed", "a.go", """key := ed25519.NewKeyFromSeed(seed)""", """k := ed25519.NewKeyFromSeed(s[:32])""", """n := ed25519.SeedSize""")]
    [InlineData("ssh.go-name", "a.go", """cfg.HostKeyAlgorithms = []string{ssh.KeyAlgoRSA}""", """cfg.HostKeyAlgorithms = []string{ssh.KeyAlgoSKED25519}""", """want := []string{ssh.KeyAlgoSKED25519}""")]
    [InlineData("bc.kotlin-key-pair", "A.kt", """val g = RSAKeyPairGenerator()""", """val g = XMSSMTKeyPairGenerator()""", """val g = MyKeyPairGenerator()""")]
    [InlineData("bc.kotlin-signer", "A.kt", """val s = RSADigestSigner(SHA256Digest())""", """val s = XMSSSigner()""", """val s = MySigner()""")]
    [InlineData("bc.kotlin-agreement", "A.kt", """val a = ECDHBasicAgreement()""", """val a = X448Agreement()""", """val a = X44Agreement()""")]
    [InlineData("bc.kotlin-kem", "A.kt", """val k = MLKEMGenerator(random)""", """val k = SNTRUPrimeKEMExtractor(key)""", """val k = MyGenerator(random)""")]
    [InlineData("bc.kotlin-engine", "A.kt", """val e = AESEngine()""", """val e = IDEAEngine()""", """val e = DieselEngine()""")]
    [InlineData("bc.kotlin-rsa-engine", "A.kt", """val e = RSAEngine()""", """val e = RsaBlindedEngine()""", """val e = RSAEngineX()""")]
    [InlineData("bc.kotlin-digest", "A.kt", """val d = MD5Digest()""", """val d = Sha3Digest(256)""", """val d = MyDigest(256)""")]
    public void The_first_and_the_last_name_of_a_rule_are_found_and_what_is_next_to_them_is_not(string rule, string file, string first, string last, string nearMiss)
    {
        foreach (var code in new[] { first, last })
        {
            var found = Assert.Single(Scan(file, code + "\n").Findings, f => f.RuleId == rule);
            Assert.NotNull(found.Algorithm);
        }
        Assert.DoesNotContain(Scan(file, nearMiss + "\n").Findings, f => f.RuleId == rule);
    }

    /// <summary>The rules that name no algorithm of their own list.</summary>
    [Theory]
    [InlineData("cs.rsa-signature", "A.cs", """key.SignData(data, name, RSASignaturePadding.Pkcs1);""", """key.SignData(data, name, RSASignaturePadding.Pss);""", """void Set(RSASignaturePadding padding) { }""")]
    [InlineData("cs.rsa-encryption", "A.cs", """key.Encrypt(data, RSAEncryptionPadding.Pkcs1);""", """key.Encrypt(data, RSAEncryptionPadding.CreateOaep(name));""", """void Set(RSAEncryptionPadding padding) { }""")]
    [InlineData("go.curve25519", "a.go", """out, err := curve25519.X25519(a, b)""", """curve25519.ScalarBaseMult(&a, &b)""", """n := curve25519.PointSize""")]
    public void A_name_that_stands_for_one_algorithm_is_found(string rule, string file, string first, string last, string nearMiss)
    {
        foreach (var code in new[] { first, last }) Assert.Equal(rule, Assert.Single(Scan(file, code + "\n").Findings).RuleId);
        Assert.Empty(Scan(file, nearMiss + "\n").Findings);
    }

    [Theory]
    // What the program refuses.
    [InlineData("A.java", """client.disallowedCipherSuites("TLS_RSA_WITH_AES_128_CBC_SHA");""")]
    [InlineData("A.kt", """val weakSuites = arrayOf("SHA1withRSA", "MD5withRSA")""")]
    [InlineData("A.cs", """var blockedSuites = new[] { TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA };""")]
    [InlineData("a.go", """var insecureHashes = []crypto.Hash{crypto.MD5, crypto.SHA1}""")]
    [InlineData("a.c", """static const char *banned_ciphers = "DHE-RSA-AES128-SHA:!aNULL";""")]
    [InlineData("a.c", """#define DISABLED_CIPHERS "DHE-RSA-AES128-SHA" """)]
    // Cases, arrows, maps and labels.
    [InlineData("A.kt", "HashType.SHA256,\nHashType.SHA384,\n-> 32")]
    [InlineData("A.kt", "HashType.SHA256, HashType.SHA384 -> 32")]
    [InlineData("A.kt", """when (a) { "RS256", "RS384" -> 1 }""")]
    [InlineData("A.kt", """val sizes = mapOf("SHA256withRSA" to 256, "HmacSHA1" to 160)""")]
    [InlineData("A.cs", """{ "SHA256withRSA", 256 },""")]
    [InlineData("A.cs", """SecurityAlgorithms.RsaSha256 => 2048,""")]
    [InlineData("a.go", """x509.SHA256WithRSA: {oid, crypto.SHA256},""")]
    [InlineData("a.go", """var kinds = map[int]maker{1: md5.New, 2: sha1.New}""")]
    [InlineData("a.go", "case jose.ES256,\n\tjose.ES384:\n\treturn 1")]
    [InlineData("A.java", """case "SHA256withRSA": return 1;""")]
    [InlineData("A.java", """LOG.info("SHA256withRSA");""")]
    [InlineData("A.kt", """println("HmacSHA256")""")]
    [InlineData("a.c", """printf("using EVP_sha256");""")]
    [InlineData("a.go", """log.Print("P-256")""")]
    [InlineData("A.java", """String displayName = "SHA256withRSA";""")]
    [InlineData("A.java", """throw new Unsupported("ES256");""")]
    // A key that is loaded, and a curve or key type on its own.
    [InlineData("A.java", """KeyFactory f = KeyFactory.getInstance("RSA");""")]
    [InlineData("A.java", """String keyType = "RSA";""")]
    [InlineData("A.java", """return "Ed25519";""")]
    [InlineData("a.c", """const char *curve = "prime256v1";""")]
    [InlineData("a.go", """curve = elliptic.P384()""")]
    [InlineData("a.c", """group = EC_GROUP_new(NID_secp384r1);""")]
    // Tables of names, and constants that only define one.
    [InlineData("A.java", """RS256("RS256", "SHA256withRSA"),""")]
    [InlineData("A.java", """public static final String RS256 = "RS256";""")]
    [InlineData("A.java", """List<String> all = List.of("RS256", "RS384", "RS512");""")]
    [InlineData("a.c", """const WCHAR BCRYPT_SHA256_ALGORITHM[] = L"SHA256";""")]
    [InlineData("a.c", """{ "aes-128-cbc", EVP_aes_128_cbc },""")]
    [InlineData("a.c", """#define APP_AES256 EVP_aes_256_cbc""")]
    [InlineData("a.c", "static const struct method rsa = {\n    \"ssh-rsa\",\n};")]
    // Annotations, attributes and tags.
    [InlineData("A.java", """@Schema(example = "RS256") String name;""")]
    [InlineData("A.java", """@JsonProperty("SHA256withRSA") String name;""")]
    [InlineData("A.cs", """[JsonPropertyName("ES256")] public string Name { get; set; }""")]
    [InlineData("a.go", "Alg string `json:\"alg\" example:\"ES256\"`")]
    // Questions.
    [InlineData("A.java", """if (name.equals("ES256")) return 1;""")]
    [InlineData("A.java", """if ("ES256".equalsIgnoreCase(name)) return 1;""")]
    [InlineData("A.java", """if (HashType.SHA256 != type) return 1;""")]
    [InlineData("A.java", """if (Set.of("RS256", "ES256").contains(alg)) return 1;""")]
    [InlineData("A.kt", """if (alg in listOf("RS256")) go()""")]
    [InlineData("A.kt", """if (a !in setOf(JWSAlgorithm.ES256, JWSAlgorithm.ES384)) stop()""")]
    [InlineData("A.cs", """if (a is "ES256" or "ES384") return;""")]
    [InlineData("A.cs", """Check(nameof(HashAlgorithmName.SHA1));""")]
    [InlineData("a.go", """if strings.HasPrefix(name, "ssh-rsa") { return }""")]
    [InlineData("a.c", """if (EVP_PKEY_id(key) != EVP_PKEY_RSA) return 0;""")]
    [InlineData("a.c", """if (strncmp(name, "ssh-rsa", 7) == 0) return 1;""")]
    // Imports, comments, types and examples.
    [InlineData("A.java", """import com.example.HashType.SHA256;""")]
    [InlineData("A.java", """// uses "SHA256withRSA" and HashType.SHA1""")]
    [InlineData("A.java", """private int sha256Digest(String name) { return 1; }""")]
    [InlineData("a.go", """func use(key *rsa.PublicKey, curve elliptic.Curve) {}""")]
    [InlineData("a.c", "#ifdef EVP_PKEY_ED25519\n#endif")]
    [InlineData("A.kt", "val example = \"\"\"{\"kty\":\"EC\",\n  \"alg\": \"ES256\"}\"\"\"")]
    // Methods with the name of a Bouncy Castle class.
    [InlineData("A.java", """public void SHA256Digest() { }""")]
    [InlineData("A.java", """public static MessageDigest SHA1Digest() {""")]
    [InlineData("A.cs", """Cipher RSAEngine(int x) {""")]
    [InlineData("A.kt", """fun SHA256Digest() = 1""")]
    // An enum behind a list of suites has nothing to do with it.
    [InlineData("A.cs", "enum State\n{\n    Disabled = 1,\n    Blocked = 2,\n}")]
    // A name in a table of implementations, whether a row stands on one line or on several.
    [InlineData("a.c", """{ KIND_MD5, "MD5", 16, EVP_md5 },""")]
    [InlineData("a.c", "static const struct kind bf = {\n    \"bf\",\n    EVP_bf_cbc,\n    448 / 8,\n};")]
    [InlineData("a.go", "m := map[string]crypto.Hash{\n\t\"a\": crypto.SHA1,\n\t\"b\": crypto.SHA256,\n\t\"c\": crypto.SHA512,\n}")]
    [InlineData("A.java", """enum Kind { FIRST("RS256"), SECOND("ES256"); }""")]
    [InlineData("A.kt", """enum class Kind(val alg: String) { FIRST("RS256"), SECOND("ES256") }""")]
    [InlineData("A.cs", """public static string[] AllEncryption = new[] { SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.RsaPKCS1 };""")]
    [InlineData("A.cs", """public IEnumerable<string> SupportedEncryption { get; } = [SecurityAlgorithms.RsaOAEP];""")]
    // The label of an object identifier.
    [InlineData("A.kt", "\"1.2.840.1.2\" -> \"RSASSA-PSS\"")]
    [InlineData("A.java", """var names = Map.of("1.2.3.4", "SHA256withRSA");""")]
    // A conversion takes no algorithm, so a list of three is a table through it.
    [InlineData("a.go", """string(jose.HS256), string(jose.HS384), string(jose.HS512),""")]
    [InlineData("a.go", """x := [][]byte{[]byte("RS256"), []byte("ES256"), []byte("PS256")}""")]
    [InlineData("a.go", """x := string(jose.HS256)""")]
    [InlineData("a.go", """var size = crypto.SHA256.Size()""")]
    // A call that only asks.
    [InlineData("a.c", """if (hostkey_alg_permitted("rsa-sha2-512")) use(k);""")]
    [InlineData("a.c", "if (kex_has_any_alg(peer[SERVER_HOST_KEY_ALGS],\n    \"rsa-sha2-256,rsa-sha2-512\")) use(k);")]
    [InlineData("a.c", """if (!kex_names_valid("curve25519-sha256")) return 0;""")]
    [InlineData("a.go", """if hostKeyAllowed("ssh-rsa") { return }""")]
    [InlineData("A.java", """if (kexAlgorithms.contains("curve25519-sha256")) return;""")]
    [InlineData("A.java", """if (isKexKnown(List.of("curve25519-sha256"))) return;""")]
    public void A_line_that_names_an_algorithm_and_chooses_none_is_left_out(string file, string code) => Assert.Empty(Scan(file, code + "\n").Findings);

    [Theory]
    [InlineData("A.java", """alg = type == 1 ? HashType.SHA256 : other;""", "SHA256")]
    [InlineData("A.java", """String alg = config.get("jwt.alg", "RS256");""", "RS256")]
    [InlineData("A.java", """HashType.SHA256, x -> x.run());""", "SHA256")]
    [InlineData("A.cs", """case "a" when Use(SecurityAlgorithms.RsaSha256): return 1;""", "RsaSha256")]
    [InlineData("a.go", """key := replace(crypto.SHA1)""", "SHA1")]
    [InlineData("a.go", """signer, err := jose.NewSigner(jose.SigningKey{Algorithm: jose.RS256, Key: k}, nil)""", "RS256")]
    [InlineData("a.go", """f(string(jose.HS256))""", "HS256")]
    [InlineData("a.go", """alg := string(jose.HS256)""", "HS256")]
    [InlineData("a.go", """err := cert.CheckSignature(x509.SHA256WithRSA, data, sig)""", "SHA256WithRSA")]
    [InlineData("A.java", """config.setAllowedKexAlgorithms(List.of("curve25519-sha256"));""", "curve25519-sha256")]
    [InlineData("a.c", "start(ctx,\n    EVP_md5,\n    key);", "md5")]
    [InlineData("a.c", """struct config c = { .hash = EVP_md5, .size = 16 };""", "md5")]
    [InlineData("A.cs", """var c = new EncryptingCredentials(key, SecurityAlgorithms.RsaOAEP, enc);""", "RsaOAEP")]
    // What is called is a use, also where the result is only compared, printed or thrown.
    [InlineData("A.java", """throw new Unknown(DigestUtils.sha256Hex(x));""", "sha256")]
    [InlineData("A.java", """if (h.equals(DigestUtils.md5Hex(x))) go();""", "md5")]
    [InlineData("A.java", """log.info(DigestUtils.md5Hex(x));""", "md5")]
    [InlineData("A.java", """cache.remove(DigestUtils.sha256Hex(id));""", "sha256")]
    [InlineData("A.kt", """if (sum == Hashing.sha512().hashBytes(x).toString()) go()""", "sha512")]
    public void A_choice_beside_a_question_or_in_a_call_is_found(string file, string code, string algorithm) => Assert.Equal(algorithm, Assert.Single(Scan(file, code + "\n").Findings).Algorithm);

    /// <summary>The released rules for "new", which no line around them may hide.</summary>
    [Theory]
    [InlineData("A.java", """sig = matches(new Ed25519Signer());""", "bc.signer")]
    [InlineData("A.java", """if (engine.matches(new RSAEngine())) {}""", "bc.rsa-engine")]
    [InlineData("A.java", """throw fail(new org.example.RSAEngine());""", "bc.rsa-engine")]
    [InlineData("A.java", """replaceAll(new SHA1Digest(), x);""", "bc.digest")]
    [InlineData("A.cs", """case 1: return new AesEngine();""", "bc.engine")]
    public void A_bouncy_castle_object_is_found_wherever_it_is_made(string file, string code, string rule) => Assert.Equal(rule, Assert.Single(Scan(file, code + "\n").Findings).RuleId);

    /// <summary>The rules for names came later. They add nothing to the lines that the rules for calls already read, and hide none.</summary>
    [Fact]
    public void Each_example_of_a_call_is_found_by_its_own_rule_and_no_other()
    {
        var examples = typeof(CodeScannerTests).GetMethod(nameof(CodeScannerTests.Each_other_rule_finds_its_own_call_and_the_registry_knows_the_name))!.GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>().Select(a => a.GetData(null!).Single().Cast<string>().ToArray()).Where(a => a[1] is "a.java" or "a.kt" or "a.cs" or "a.go" or "a.c").ToList();
        Assert.True(examples.Count > 30, examples.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.All(examples, e => Assert.Equal([e[0]], Scan(e[1], e[2] + "\n").Findings.Select(f => f.RuleId).Distinct()));
    }

    [Theory]
    [InlineData("A.java", """Signature.getInstance("SHA256withRSA");""", "java.signature")]
    [InlineData("A.java", """Mac.getInstance("HmacSHA256");""", "java.mac")]
    [InlineData("A.java", "Mac mac = Mac.getInstance(\"HmacSHA256\");\nmac.init(new SecretKeySpec(key, \"HmacSHA256\"));", "java.mac")]
    [InlineData("A.java", "static final String ALGORITHM = \"AES\";\nstatic final String TRANSFORMATION = \"AES/CBC/PKCS5Padding\";", "java.cipher-name")]
    [InlineData("A.java", """new Alg("RS256", "SHA256withRSA");""", "java.signature-name")]
    [InlineData("a.c", """group = EVP_EC_gen("prime256v1");""", "openssl.ec-gen")]
    public void One_use_is_one_finding(string file, string code, string rule) => Assert.Equal(rule, Assert.Single(Scan(file, code + "\n").Findings).RuleId);

    /// <summary>One match runs over the whole call. Every name in it counts.</summary>
    [Theory]
    [InlineData("A.java", """f("RS256", "ES256");""", "ES256 RS256")]
    [InlineData("A.java", """f(o, "RS256", o2, "ES256");""", "ES256 RS256")]
    [InlineData("A.java", """x.setAlgorithms("ES256", "ES384");""", "ES256 ES384")]
    [InlineData("A.java", """alg = pick("RS256", "ES256");""", "ES256 RS256")]
    [InlineData("A.java", """all = Stream.of("ES256", "RS256");""", "ES256 RS256")]
    [InlineData("A.java", """f("HS256", "HS512");""", "HS256 HS512")]
    [InlineData("A.java", """f(HashType.SHA256, "SHA-512");""", "SHA-512 SHA256")]
    [InlineData("A.java", """f("SHA-512", HashType.SHA256);""", "SHA-512 SHA256")]
    [InlineData("A.java", """digest("SHA-1", "SHA-256");""", "SHA-1 SHA-256")]
    [InlineData("A.java", """GenerateKeyPair("P-256", "P-384");""", "P-256 P-384")]
    [InlineData("A.java", """generateKey(CurveType.NIST_P256, CurveType.NIST_P384);""", "NIST_P256 NIST_P384")]
    [InlineData("A.kt", """f("RS256", "PS256")""", "PS256 RS256")]
    [InlineData("A.cs", """f("RS256", "RS512");""", "RS256 RS512")]
    [InlineData("a.go", """f(jose.RS256, jose.ES256)""", "ES256 RS256")]
    [InlineData("a.go", """f("RS256", x509.SHA1WithRSA)""", "RS256 SHA1WithRSA")]
    [InlineData("a.go", """f(string(jose.HS256), string(jose.RS256))""", "HS256 RS256")]
    [InlineData("a.go", """tools.GenerateKeys(elliptic.P256(), elliptic.P384())""", "P256 P384")]
    [InlineData("a.c", """mbedtls_pick(MBEDTLS_MD_SHA256, MBEDTLS_MD_SHA512);""", "SHA256 SHA512")]
    [InlineData("a.c", """BCryptPick(BCRYPT_MD5_ALGORITHM, BCRYPT_SHA256_ALGORITHM);""", "MD5 SHA256")]
    // The same one twice, however it is written, is one.
    [InlineData("A.java", """f("RS256", "RS256");""", "RS256")]
    [InlineData("A.java", """f(HashType.SHA512, "SHA-512");""", "SHA-512")]
    [InlineData("a.go", """f("RS256", x509.SHA256WithRSA)""", "RS256")]
    public void Two_names_in_one_call_are_two_uses(string file, string code, string names) =>
        Assert.Equal(names, string.Join(' ', Scan(file, code + "\n").Findings.Select(f => f.Algorithm).Order(StringComparer.Ordinal)));

    /// <summary>Its length and its letters are those of a key, and it is none.</summary>
    [Theory]
    [InlineData("""static final String MODE = "Blowfish/CBC/PKCS5Padding";""", "Blowfish/CBC/PKCS5Padding")]
    [InlineData("""Cipher.getInstance("Blowfish/CBC/PKCS5Padding");""", "Blowfish/CBC/PKCS5Padding")]
    [InlineData("""Cipher.getInstance("PBEWithHmacSHA1AndAES_128");""", "PBEWithHmacSHA1AndAES_128")]
    [InlineData("""Cipher.getInstance("Zebra9passZebra9pass/Zebra9pass");""", null)]
    public void A_long_name_of_a_cipher_is_shown(string code, string? name)
    {
        var found = Assert.Single(Scan("A.java", code + "\n").Findings);
        Assert.Equal((name, name is null ? code.Replace("Zebra9passZebra9pass/Zebra9pass", "…", StringComparison.Ordinal) : code), (found.Algorithm, found.Text));
    }

    [Fact]
    public void Two_algorithms_on_one_line_stay_two() =>
        Assert.Equal(["hash", "signature"], Scan("A.cs", "k.SignData(d, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);\n").Findings.Select(f => f.Function).Order());

    [Fact]
    public void A_line_keeps_its_number_and_its_text_after_a_question_over_several_lines()
    {
        var found = Assert.Single(Scan("A.kt", "if (a !in setOf(JWSAlgorithm.ES256,\n    JWSAlgorithm.ES384)) stop()\nalg = JWSAlgorithm.EdDSA\n").Findings);
        Assert.Equal((3, "alg = JWSAlgorithm.EdDSA"), (found.Line, found.Text));
    }

    [Theory]
    [InlineData("PBKDF2WithHmacSHA1", true)]
    [InlineData("PBEWithHmacSHA1", true)]
    [InlineData("PBKDF2WithHmacSHA256", false)]
    public void A_password_function_is_as_weak_as_its_hash(string name, bool weak)
    {
        var found = Assert.Single(Scan("A.java", $"static final String KDF = \"{name}\";\n").Findings);
        Assert.Equal((name, weak), (found.Algorithm, found.Weakness is not null));
    }
}
