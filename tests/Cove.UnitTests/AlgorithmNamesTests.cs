using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>Names as products, standards and logs write them. The sources are named beside the tables in the registry.</summary>
public sealed class AlgorithmNamesTests
{
    private const string Nist = AlgorithmStanding.NistStandard, Pending = AlgorithmStanding.NistPending, NotNist = AlgorithmStanding.NotNist, Obsolete = AlgorithmStanding.ObsoleteDraft;

    [Theory]
    [InlineData("id-ecPublicKey", CryptoClass.Classical, "EC", Nist)]
    [InlineData("EC", CryptoClass.Classical, "EC", Nist)]
    [InlineData("ECC", CryptoClass.Classical, "EC", Nist)]
    [InlineData("ECC 256", CryptoClass.Classical, "EC", Nist)]
    [InlineData("prime256v1", CryptoClass.Classical, "ECDH", Nist)]
    [InlineData("FN-DSA-512", CryptoClass.PostQuantum, "FN-DSA", Pending)]
    [InlineData("falcon1024", CryptoClass.PostQuantum, "FN-DSA", Pending)]
    [InlineData("MLDSA65-ECDSA-P256-SHA512", CryptoClass.Hybrid, "Composite ML-DSA", Nist)]
    [InlineData("id-MLDSA65-RSA3072-PSS-SHA512", CryptoClass.Hybrid, "Composite ML-DSA", Nist)]
    [InlineData("1.3.6.1.5.5.7.6.40", CryptoClass.Hybrid, "Composite ML-DSA", Nist)]
    [InlineData("ML-DSA-65 + ECDSA-P256", CryptoClass.Hybrid, "Composite ML-DSA", Nist)]
    [InlineData("ML-DSA-44+RSA", CryptoClass.Hybrid, "Composite ML-DSA", Nist)]
    [InlineData("LMS", CryptoClass.PostQuantum, "HSS/LMS", Nist)]
    [InlineData("LMS_SHA256_M32_H10", CryptoClass.PostQuantum, "HSS/LMS", Nist)]
    [InlineData("HSS", CryptoClass.PostQuantum, "HSS/LMS", Nist)]
    [InlineData("id-alg-hss-lms-hashsig", CryptoClass.PostQuantum, "HSS/LMS", Nist)]
    [InlineData("1.2.840.113549.1.9.16.3.17", CryptoClass.PostQuantum, "HSS/LMS", Nist)]
    [InlineData("XMSS", CryptoClass.PostQuantum, "XMSS", Nist)]
    [InlineData("XMSS-SHA2_10_256", CryptoClass.PostQuantum, "XMSS", Nist)]
    [InlineData("XMSS^MT", CryptoClass.PostQuantum, "XMSS", Nist)]
    [InlineData("XMSSMT-SHA2_20/2_256", CryptoClass.PostQuantum, "XMSS", Nist)]
    [InlineData("dilithium3", CryptoClass.PostQuantum, "Dilithium (draft)", Obsolete)]
    [InlineData("SHA256-RSA", CryptoClass.Classical, "RSA", Nist)]
    [InlineData("2.16.840.1.101.3.4.4.2", CryptoClass.PostQuantum, "ML-KEM", Nist)]
    public void A_signature_or_certificate_key_is_read(string name, string classification, string family, string standing)
    {
        var read = AlgorithmRegistry.ClassifySignature(name);
        Assert.Equal((classification, family, standing), (read.Classification, read.Family, read.Standing));
        Assert.Equal(name, read.RawName);
    }

    [Theory]
    [InlineData("ML-DSA-44", "mldsa44", "0x0904", "2.16.840.1.101.3.4.3.17")]
    [InlineData("ML-DSA-65", "id-ml-dsa-65", "0x0905", "2.16.840.1.101.3.4.3.18")]
    [InlineData("ML-DSA-87", "MLDSA87", "0x0906", "2.16.840.1.101.3.4.3.19")]
    [InlineData("SLH-DSA-SHA2-128s", "slhdsa_sha2_128s", "0x0911", "2.16.840.1.101.3.4.3.20")]
    [InlineData("SLH-DSA-SHA2-256f", "slhdsa_sha2_256f", "0x0916", "2.16.840.1.101.3.4.3.25")]
    [InlineData("SLH-DSA-SHAKE-128s", "id-slh-dsa-shake-128s", "0x0917", "2.16.840.1.101.3.4.3.26")]
    [InlineData("SLH-DSA-SHAKE-256f", "slhdsa_shake_256f", "0x091c", "2.16.840.1.101.3.4.3.31")]
    public void One_signature_algorithm_has_one_identity_in_every_spelling(string identity, params string[] spellings)
    {
        foreach (var name in spellings.Append(identity))
        {
            var read = AlgorithmRegistry.ClassifySignature(name);
            Assert.Equal((identity, CryptoClass.PostQuantum, Nist), (read.Identity, read.Classification, read.Standing));
            Assert.True(AlgorithmRegistry.IsSameAlgorithm(CryptoFunction.HandshakeAuthentication, identity, name));
        }
    }

    [Fact]
    public void Algorithms_that_differ_are_not_the_same()
    {
        Assert.Equal("rsa_pss_rsae_sha256", AlgorithmRegistry.ClassifySignature("0x0804").Identity);
        Assert.Equal("gostr34102012_512c", AlgorithmRegistry.ClassifySignature("0x070F").Identity);
        // Signatures of the hashed form do not verify as the plain form.
        Assert.Equal("hash-ml-dsa-65-with-sha512", AlgorithmRegistry.ClassifySignature("2.16.840.1.101.3.4.3.33").Identity);
        Assert.Equal("hash-slh-dsa-SHAKE-256f-with-shake256", AlgorithmRegistry.ClassifySignature("2.16.840.1.101.3.4.3.46").Identity);
        foreach (var other in new[] { "ML-DSA-87", "0x0904", "id-hash-ml-dsa-65-with-sha512", "MLDSA65-ECDSA-P256-SHA512", "ML-DSA", "rsa_pss_rsae_sha256", "0xFFFF" })
            Assert.False(AlgorithmRegistry.IsSameAlgorithm(CryptoFunction.HandshakeAuthentication, "ML-DSA-65", other));
        // A code point of a signature is not one of a group: 0x001D is x25519 only as a group.
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifySignature("0x001D").Classification);
    }

    [Theory]
    [InlineData("ML-KEM", CryptoClass.PostQuantum, Nist)]
    [InlineData("HQC", CryptoClass.PostQuantum, Pending)]
    [InlineData("HQC-256", CryptoClass.PostQuantum, Pending)]
    [InlineData("FrodoKEM", CryptoClass.PostQuantum, NotNist)]
    [InlineData("FrodoKEM-976-AES", CryptoClass.PostQuantum, NotNist)]
    [InlineData("X-Wing", CryptoClass.Hybrid, Nist)]
    [InlineData("x25519_mlkem512", CryptoClass.Hybrid, Nist)]
    [InlineData("p384_kyber768", CryptoClass.Hybrid, Obsolete)]
    [InlineData("X25519Kyber768Draft00", CryptoClass.Hybrid, Obsolete)]
    [InlineData("mlkem512-sha256", CryptoClass.PostQuantum, Nist)]
    [InlineData("mlkem768-sha256", CryptoClass.PostQuantum, Nist)]
    [InlineData("mlkem1024-sha384", CryptoClass.PostQuantum, Nist)]
    [InlineData("mlkem768x25519-sha256", CryptoClass.Hybrid, Nist)]
    [InlineData("sntrup761x25519-sha512@openssh.com", CryptoClass.Hybrid, NotNist)]
    [InlineData("sntrup4591761x25519-sha512@tinyssh.org", CryptoClass.Hybrid, NotNist)]
    public void A_post_quantum_key_exchange_is_read_and_says_where_it_stands(string name, string classification, string standing)
    {
        var read = AlgorithmRegistry.ClassifyGroup(name);
        Assert.Equal((classification, standing, null), (read.Classification, read.Standing, read.Weakness));
        Assert.True(AlgorithmRegistry.IsPostQuantumKeyExchange(name));
        Assert.Equal(CryptoFunction.KeyEstablishment, AlgorithmRegistry.ClassifyDeclared(name).Function);
    }

    [Theory]
    [InlineData("0x11E9", "SecP256r1MLKEM512", Nist)]
    [InlineData("0x11EA", "MLKEM512X25519", Nist)]
    [InlineData("0x11EE", "curveSM2MLKEM768", Nist)]
    [InlineData("0x11EF", "MLKEM1024X448", Nist)]
    [InlineData("0x11F0", "SecP384r1MLKEM768", Nist)]
    [InlineData("0x639A", "SecP256r1Kyber768Draft00", Obsolete)]
    public void Every_hybrid_code_point_of_the_iana_list_is_known(string id, string name, string standing)
    {
        // The same whether the number arrives as an ID or in place of a name.
        foreach (var read in new[] { AlgorithmRegistry.ClassifyGroup(null, id), AlgorithmRegistry.ClassifyGroup(id), AlgorithmRegistry.ClassifyGroup("unknown-1", id) })
            Assert.Equal((name, CryptoClass.Hybrid, id, standing), (read.Identity, read.Classification, read.NumericId, read.Standing));
    }

    [Theory]
    [InlineData("ffdhe6144", "ffdhe6144", null)]
    [InlineData("ffdhe8192", "ffdhe8192", null)]
    [InlineData("brainpoolP256r1", "brainpoolP256r1", null)]
    [InlineData("brainpoolP512r1tls13", "brainpoolP512r1tls13", null)]
    [InlineData("modp1024", "modp1024", AlgorithmWeakness.Disallowed)]
    [InlineData("modp1536", "modp1536", AlgorithmWeakness.Disallowed)]
    [InlineData("MODP2048", "modp2048", null)]
    [InlineData("modp3072", "modp3072", null)]
    [InlineData("modp4096", "modp4096", null)]
    [InlineData("group2", "modp1024", AlgorithmWeakness.Disallowed)]
    [InlineData("group14", "modp2048", null)]
    [InlineData("DH Group 14", "modp2048", null)]
    [InlineData("group19", "secp256r1", null)]
    [InlineData("ecp384", "secp384r1", null)]
    [InlineData("curve25519", "x25519", null)]
    [InlineData("secp192r1", "secp192r1", AlgorithmWeakness.Disallowed)]
    [InlineData("diffie-hellman-group1-sha1", "diffie-hellman-group1-sha1", AlgorithmWeakness.Disallowed)]
    [InlineData("diffie-hellman-group14-sha1", "diffie-hellman-group14-sha1", AlgorithmWeakness.Weak)]
    [InlineData("gss-group14-sha256-toWM5Slw5Ew8Mqkay+al2g==", null, null)]
    [InlineData("gss-gex-sha1-toWM5Slw5Ew8Mqkay+al2g==", null, AlgorithmWeakness.Weak)]
    [InlineData("ECDHE", "ECDHE", null)]
    [InlineData("RSA", AlgorithmRegistry.RsaTransport, AlgorithmWeakness.Disallowed)]
    public void A_classical_key_exchange_is_classical(string name, string? identity, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifyKeyExchange(name);
        Assert.Equal((CryptoClass.Classical, identity, weakness), (read.Classification, read.Identity, read.Weakness));
        Assert.Equal(weakness is null, read.WeaknessReason is null);
        Assert.False(AlgorithmRegistry.IsPostQuantumKeyExchange(name));
    }

    [Theory]
    [InlineData("group99")]
    [InlineData("X25519MLKEM9999")]
    [InlineData("no mlkem support")]
    [InlineData("ext-info-s")]
    [InlineData("kex-strict-s-v00@openssh.com")]
    public void A_name_that_is_not_understood_in_full_stays_unknown(string name)
    {
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyKeyExchange(name).Classification);
        Assert.False(AlgorithmRegistry.IsPostQuantumKeyExchange(name));
    }

    [Theory]
    [InlineData("SHA-1", CryptoFunction.Hash, "SHA-1", AlgorithmWeakness.Weak)]
    [InlineData("SHA1", CryptoFunction.Hash, "SHA-1", AlgorithmWeakness.Weak)]
    [InlineData("MD5", CryptoFunction.Hash, "MD5", AlgorithmWeakness.Weak)]
    [InlineData("MD4", CryptoFunction.Hash, "MD4", AlgorithmWeakness.Weak)]
    [InlineData("md2", CryptoFunction.Hash, "MD2", AlgorithmWeakness.Weak)]
    [InlineData("SHA-256", CryptoFunction.Hash, "SHA-2", null)]
    [InlineData("SHA-512/256", CryptoFunction.Hash, "SHA-2", null)]
    [InlineData("SHA3-384", CryptoFunction.Hash, "SHA-3", null)]
    [InlineData("3DES", CryptoFunction.DataProtection, "3DES", AlgorithmWeakness.Disallowed)]
    [InlineData("DESede", CryptoFunction.DataProtection, "3DES", AlgorithmWeakness.Disallowed)]
    [InlineData("DES", CryptoFunction.DataProtection, "DES", AlgorithmWeakness.Disallowed)]
    [InlineData("RC4", CryptoFunction.DataProtection, "RC4", AlgorithmWeakness.Disallowed)]
    [InlineData("AES-128-GCM", CryptoFunction.DataProtection, "AES", null)]
    [InlineData("SHA256-RSA", CryptoFunction.HandshakeAuthentication, "RSA", null)]
    [InlineData("SHA1-RSA", CryptoFunction.HandshakeAuthentication, "RSA", AlgorithmWeakness.Disallowed)]
    [InlineData("md5WithRSAEncryption", CryptoFunction.HandshakeAuthentication, "RSA", AlgorithmWeakness.Disallowed)]
    [InlineData("RSA-1024", CryptoFunction.HandshakeAuthentication, "RSA", AlgorithmWeakness.Disallowed)]
    [InlineData("RSA-2048", CryptoFunction.HandshakeAuthentication, "RSA", null)]
    [InlineData("FN-DSA-512", CryptoFunction.HandshakeAuthentication, "FN-DSA", null)]
    [InlineData("LMS", CryptoFunction.HandshakeAuthentication, "HSS/LMS", null)]
    public void A_declared_name_has_its_family_and_says_when_it_is_weak_today(string name, string function, string family, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifyDeclared(name);
        Assert.Equal((function, family, weakness), (read.Function, read.Algorithm.Family, read.Algorithm.Weakness));
    }

    [Fact]
    public void The_primitive_a_document_states_does_not_hide_a_known_name()
    {
        Assert.Equal(("RC4", AlgorithmWeakness.Disallowed), (AlgorithmRegistry.ClassifyDeclared("RC4", "stream-cipher").Algorithm.Family, AlgorithmRegistry.ClassifyDeclared("RC4", "stream-cipher").Algorithm.Weakness));
        Assert.Equal(CryptoClass.Symmetric, AlgorithmRegistry.ClassifyDeclared("Speck", "block-cipher").Algorithm.Classification);
        Assert.Equal("BLAKE2b", AlgorithmRegistry.ClassifyDeclared("BLAKE2b", "hash").Algorithm.Family);
    }

    [Fact]
    public void A_certificate_key_that_is_too_small_is_marked()
    {
        Assert.Equal(AlgorithmWeakness.Disallowed, AlgorithmRegistry.ClassifySignature("rsaEncryption", 1024).Weakness);
        Assert.Null(AlgorithmRegistry.ClassifySignature("rsaEncryption", 2048).Weakness);
        Assert.Equal(AlgorithmWeakness.Disallowed, AlgorithmRegistry.ClassifySignature("id-ecPublicKey", 192).Weakness);
        Assert.Null(AlgorithmRegistry.ClassifySignature("id-ecPublicKey", 256).Weakness);
    }

    [Theory]
    // IANA name or OpenSSL name; key exchange; who signs; cipher; hash.
    [InlineData("TLS_RSA_WITH_AES_128_CBC_SHA", AlgorithmRegistry.RsaTransport, "RSA", "AES-128-CBC", "SHA-1")]
    [InlineData("AES256-GCM-SHA384", AlgorithmRegistry.RsaTransport, "RSA", "AES-256-GCM", "SHA-2")]
    [InlineData("AES128-SHA", AlgorithmRegistry.RsaTransport, "RSA", "AES-128-CBC", "SHA-1")]
    [InlineData("AES128-CCM8", AlgorithmRegistry.RsaTransport, "RSA", "AES-128-CCM8", "SHA-2")]
    [InlineData("TLS_DHE_RSA_WITH_AES_256_GCM_SHA384", "DHE", "RSA", "AES-256-GCM", "SHA-2")]
    [InlineData("DHE-RSA-AES128-SHA", "DHE", "RSA", "AES-128-CBC", "SHA-1")]
    [InlineData("TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256", "ECDHE", "ECDSA", "CHACHA20-POLY1305", "SHA-2")]
    [InlineData("ECDHE-RSA-AES256-GCM-SHA384", "ECDHE", "RSA", "AES-256-GCM", "SHA-2")]
    [InlineData("ECDHE-RSA-CHACHA20-POLY1305", "ECDHE", "RSA", "CHACHA20-POLY1305", "SHA-2")]
    [InlineData("TLS_ECDH_RSA_WITH_AES_128_CBC_SHA256", "ECDH with a fixed key", "RSA", "AES-128-CBC", "SHA-2")]
    [InlineData("DES-CBC3-SHA", AlgorithmRegistry.RsaTransport, "RSA", "DES-CBC3", "SHA-1")]
    [InlineData("RC4-MD5", AlgorithmRegistry.RsaTransport, "RSA", "RC4", "MD5")]
    [InlineData("DHE-PSK-AES256-CBC-SHA384", "DHE", "Pre-shared key", "AES-256-CBC", "SHA-2")]
    public void An_older_cipher_suite_is_read_in_full(string name, string exchange, string signer, string cipher, string hash)
    {
        var parts = AlgorithmRegistry.ClassifyCipherSuite(name).ToDictionary(p => p.Function, p => p.Algorithm);
        Assert.Equal((exchange, signer, cipher, hash), (parts[CryptoFunction.KeyEstablishment].Family, parts[CryptoFunction.HandshakeAuthentication].Family, parts[CryptoFunction.DataProtection].ParameterSet, parts[CryptoFunction.Hash].Family));
        Assert.Equal(Protection.NotQuantumSafe, Protection.Of(AlgorithmRegistry.ClassifyKeyExchange(null, null, name).Classification, "TLS 1.2"));
    }

    [Fact]
    public void Rsa_key_transport_can_be_told_apart_and_weak_ciphers_are_marked()
    {
        var rsa = AlgorithmRegistry.ClassifyKeyExchange(null, null, "TLS_RSA_WITH_AES_128_CBC_SHA");
        Assert.Equal((AlgorithmRegistry.RsaTransport, AlgorithmWeakness.Disallowed), (rsa.Family, rsa.Weakness));
        Assert.Contains("no forward secrecy", rsa.WeaknessReason, StringComparison.Ordinal);
        Assert.Null(AlgorithmRegistry.ClassifyKeyExchange(null, null, "ECDHE-RSA-AES128-SHA").Weakness);
        AlgorithmClass Part(string suite, string function) => AlgorithmRegistry.ClassifyCipherSuite(suite).Single(p => p.Function == function).Algorithm;
        foreach (var suite in new[] { "DES-CBC3-SHA", "TLS_RSA_WITH_RC4_128_SHA", "TLS_RSA_EXPORT_WITH_DES40_CBC_SHA", "TLS_RSA_WITH_NULL_SHA256" })
            Assert.Equal(AlgorithmWeakness.Disallowed, Part(suite, CryptoFunction.DataProtection).Weakness);
        // With a key, SHA-1 is still allowed. In a signature it is not.
        Assert.Null(Part("AES128-SHA", CryptoFunction.Hash).Weakness);
        Assert.Equal(AlgorithmWeakness.Weak, Part("RC4-MD5", CryptoFunction.Hash).Weakness);
    }

    [Fact]
    public void A_suite_proves_a_key_exchange_only_when_it_names_one()
    {
        // TLS 1.3 suites name none.
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyKeyExchange(null, null, "TLS_AES_256_GCM_SHA384").Classification);
        // A shared key is not a key exchange.
        var psk = AlgorithmRegistry.ClassifyKeyExchange(null, null, "TLS_PSK_WITH_AES_128_CBC_SHA");
        Assert.Equal(CryptoClass.Unknown, psk.Classification);
        Assert.Contains("already shared", psk.UnknownReason, StringComparison.Ordinal);
        // A group that was reported decides, known or not.
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyKeyExchange(null, "0x270F", "ECDHE-RSA-AES128-SHA").Classification);
        Assert.Equal("x25519", AlgorithmRegistry.ClassifyKeyExchange("X25519", null, "ECDHE-RSA-AES128-SHA").Identity);
        // A cipher on its own is not a suite.
        foreach (var cipher in new[] { "RC4", "AES128", "AES-256-GCM", "NULL" })
            Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyKeyExchange(null, null, cipher).Classification);
    }
}
