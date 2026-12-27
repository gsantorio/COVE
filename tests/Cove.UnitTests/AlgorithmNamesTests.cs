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
    [InlineData("SLH-DSA-SHA2-128s", "SLH_DSA_PURE_SHA2_128S", "slh_dsa_pure_sha2_128s")]
    [InlineData("ML-DSA-65", "ssh-mldsa-65")]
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
        Assert.Equal(("ssh-mldsa44-ed25519", CryptoClass.Hybrid), (AlgorithmRegistry.ClassifySignature("ssh-mldsa44-ed25519@openssh.com").Identity, AlgorithmRegistry.ClassifySignature("ssh-mldsa44-ed25519").Classification));
        Assert.Equal("ecdsa_secp256r1_sha256", AlgorithmRegistry.ClassifySignature("ESP256").Identity);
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
        // A draft that a standard has replaced is not something to keep.
        Assert.Equal((classification, standing, standing == Obsolete ? AlgorithmWeakness.Weak : null), (read.Classification, read.Standing, read.Weakness));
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

    [Theory]
    // Draft names and broken schemes. The reason says what to use instead.
    [InlineData("Kyber768", "ML-KEM", AlgorithmWeakness.Weak)]
    [InlineData("X25519Kyber768Draft00", "ML-KEM", AlgorithmWeakness.Weak)]
    [InlineData("0x6399", "ML-KEM", AlgorithmWeakness.Weak)]
    [InlineData("dilithium3", "ML-DSA", AlgorithmWeakness.Weak)]
    [InlineData("p256_dilithium2", "ML-DSA", AlgorithmWeakness.Weak)]
    [InlineData("SPHINCS+-SHAKE-256f", "SLH-DSA", AlgorithmWeakness.Weak)]
    [InlineData("SIKEp434", "IR 8545", AlgorithmWeakness.Disallowed)]
    [InlineData("Rainbow-V-Classic", "IR 8413", AlgorithmWeakness.Disallowed)]
    public void A_draft_or_a_broken_scheme_is_not_quantum_safe(string name, string says, string weakness)
    {
        var read = AlgorithmRegistry.ClassifyGroup(name) is { Classification: not CryptoClass.Unknown } group ? group : AlgorithmRegistry.ClassifySignature(name);
        Assert.True(AlgorithmRegistry.IsPqSelection(read.Classification));
        Assert.Equal(weakness, read.Weakness);
        Assert.Contains(says, read.WeaknessReason, StringComparison.Ordinal);
        Assert.Equal(CryptoClass.Classical, AlgorithmRegistry.Verdict(read.Classification, true));
    }

    [Theory]
    [InlineData("Classic-McEliece-6960119f", CryptoClass.PostQuantum, "Classic McEliece")]
    [InlineData("BIKE-L3", CryptoClass.PostQuantum, "BIKE")]
    [InlineData("NTRU-HPS-2048-509", CryptoClass.PostQuantum, "NTRU")]
    [InlineData("NTRU-HRSS-701", CryptoClass.PostQuantum, "NTRU")]
    [InlineData("x25519_bikel1", CryptoClass.Hybrid, "Hybrid ECDH+BIKE")]
    [InlineData("ECIES", CryptoClass.Classical, "ECIES")]
    [InlineData("ECIESwithAES-CBC", CryptoClass.Classical, "ECIES")]
    [InlineData("ElGamal", CryptoClass.Classical, "ElGamal")]
    [InlineData("ElGamal/None/PKCS1Padding", CryptoClass.Classical, "ElGamal")]
    public void A_scheme_outside_the_nist_standards_is_known(string name, string classification, string family)
    {
        var read = AlgorithmRegistry.ClassifyDeclared(name).Algorithm;
        Assert.Equal((classification, family, NotNist, null), (read.Classification, read.Family, read.Standing, read.Weakness));
    }

    [Theory]
    [InlineData(55, "MLKEM768-RSA2048-SHA3-256")]
    [InlineData(56, "MLKEM768-RSA3072-SHA3-256")]
    [InlineData(57, "MLKEM768-RSA4096-SHA3-256")]
    [InlineData(58, "MLKEM768-X25519-SHA3-256")]
    [InlineData(59, "MLKEM768-ECDH-P256-SHA3-256")]
    [InlineData(60, "MLKEM768-ECDH-P384-SHA3-256")]
    [InlineData(61, "MLKEM768-ECDH-brainpoolP256r1-SHA3-256")]
    [InlineData(62, "MLKEM1024-RSA3072-SHA3-256")]
    [InlineData(63, "MLKEM1024-ECDH-P384-SHA3-256")]
    [InlineData(64, "MLKEM1024-ECDH-brainpoolP384r1-SHA3-256")]
    [InlineData(65, "MLKEM1024-X448-SHA3-256")]
    [InlineData(66, "MLKEM1024-ECDH-P521-SHA3-256")]
    public void A_composite_ml_kem_key_has_its_oid_and_its_name(int arc, string name)
    {
        foreach (var written in new[] { "1.3.6.1.5.5.7.6." + arc, name, "id-" + name })
        {
            Assert.Equal((name, CryptoClass.Hybrid, Nist), (AlgorithmRegistry.ClassifyGroup(written).Identity, AlgorithmRegistry.ClassifyGroup(written).Classification, AlgorithmRegistry.ClassifyGroup(written).Standing));
            Assert.Equal(CryptoFunction.KeyEstablishment, AlgorithmRegistry.ClassifyDeclared(written).Function);
            Assert.Equal(CryptoClass.Hybrid, AlgorithmRegistry.ClassifySignature(written).Classification);
        }
    }

    [Theory]
    // RFC 9370, as strongSwan writes it.
    [InlineData("x25519-ke1_mlkem768", CryptoClass.Hybrid, null)]
    [InlineData("ecp384-ke1_mlkem1024", CryptoClass.Hybrid, null)]
    [InlineData("x25519-ke7_mlkem768", CryptoClass.Hybrid, null)]
    [InlineData("curve25519-ke1_kyber768-ke2_mlkem768", CryptoClass.Hybrid, null)]
    [InlineData("curve25519-ke1_kyber768", CryptoClass.Hybrid, AlgorithmWeakness.Weak)]
    [InlineData("mlkem768-ke1_mlkem1024", CryptoClass.PostQuantum, null)]
    [InlineData("modp3072-ke1_ecp384", CryptoClass.Classical, null)]
    [InlineData("modp1024-ke1_ecp384", CryptoClass.Classical, AlgorithmWeakness.Disallowed)]
    [InlineData("x25519-ke1_example", CryptoClass.Unknown, null)]
    [InlineData("x25519-ke8_mlkem768", CryptoClass.Unknown, null)]
    public void Several_key_exchanges_of_ike_are_judged_together(string name, string classification, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifyKeyExchange(name);
        Assert.Equal((classification, weakness), (read.Classification, read.Weakness));
        Assert.Equal(classification == CryptoClass.Unknown, read.UnknownReason is not null);
    }

    [Theory]
    [InlineData("1.2.840.10045.4.3.1", "ecdsa-with-SHA224", "ECDSA", null)]
    [InlineData("1.2.840.10045.4.3.3", "ecdsa-with-SHA384", "ECDSA", null)]
    [InlineData("1.2.840.113549.1.1.5", "sha1WithRSAEncryption", "RSA", AlgorithmWeakness.Disallowed)]
    [InlineData("1.2.840.113549.1.1.14", "sha224WithRSAEncryption", "RSA", null)]
    [InlineData("1.2.840.10040.4.3", "dsa-with-SHA1", "DSA", AlgorithmWeakness.Disallowed)]
    [InlineData("2.16.840.1.101.3.4.3.1", "dsa-with-SHA224", "DSA", AlgorithmWeakness.Disallowed)]
    [InlineData("2.16.840.1.101.3.4.3.8", "dsa-with-SHA3-512", "DSA", AlgorithmWeakness.Disallowed)]
    [InlineData("2.16.840.1.101.3.4.3.11", "ecdsa-with-SHA3-384", "ECDSA", null)]
    [InlineData("2.16.840.1.101.3.4.3.14", "rsassa-pkcs1-v1-5-with-SHA3-256", "RSA", null)]
    [InlineData("1.3.6.1.5.5.7.6.30", "RSASSA-PSS-SHAKE128", "RSA", null)]
    [InlineData("1.3.6.1.5.5.7.6.33", "ecdsa-with-SHAKE256", "ECDSA", null)]
    [InlineData("1.3.101.112", "Ed25519", "EdDSA", null)]
    [InlineData("1.3.101.110", "X25519", "ECDH", null)]
    [InlineData("1.3.101.111", "X448", "ECDH", null)]
    public void A_classical_oid_is_known_to_the_registry(string oid, string name, string family, string? weakness)
    {
        Assert.Equal(name, AlgorithmRegistry.CertificateName(oid));
        foreach (var read in new[] { AlgorithmRegistry.ClassifySignature(oid), AlgorithmRegistry.ClassifyDeclared(oid).Algorithm })
            Assert.Equal((oid, CryptoClass.Classical, family, weakness), (read.RawName, read.Classification, read.Family, read.Weakness));
    }

    [Fact]
    public void A_curve_oid_has_its_name_and_an_unlisted_oid_keeps_itself()
    {
        Assert.Equal(("P-224", "secp256k1", "brainpoolP384r1", "1.2.3.4.5"), (AlgorithmRegistry.CurveName("1.3.132.0.33"), AlgorithmRegistry.CurveName("1.3.132.0.10"), AlgorithmRegistry.CurveName("1.3.36.3.3.2.8.1.1.11"), AlgorithmRegistry.CurveName("1.2.3.4.5")));
        Assert.Equal("secp256r1", AlgorithmRegistry.ClassifyGroup("1.2.840.10045.3.1.7").Identity);
        Assert.Equal("1.2.3.4.5", AlgorithmRegistry.CertificateName("1.2.3.4.5"));
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifySignature("1.2.3.4.5").Classification);
    }

    [Theory]
    [InlineData("1.3.6.1.5.5.7.6.36")]
    [InlineData("id-alg-unsigned")]
    [InlineData("Not signed")]
    public void A_certificate_without_a_signature_is_not_signed_and_never_safe(string name)
    {
        var read = AlgorithmRegistry.ClassifySignature(name);
        Assert.Equal((CryptoClass.Unknown, AlgorithmRegistry.NotSigned), (read.Classification, read.Identity));
        Assert.StartsWith("Not signed", read.UnknownReason, StringComparison.Ordinal);
        Assert.Equal(AlgorithmRegistry.NotSigned, AlgorithmRegistry.CertificateName("1.3.6.1.5.5.7.6.36"));
    }

    [Theory]
    [InlineData("HMAC-SHA256", CryptoClass.HashFunction, "HMAC", null)]
    [InlineData("hmacWithSHA256", CryptoClass.HashFunction, "HMAC", null)]
    [InlineData("HMAC-SHA1", CryptoClass.HashFunction, "HMAC", AlgorithmWeakness.Weak)]
    [InlineData("hmacWithSHA1", CryptoClass.HashFunction, "HMAC", AlgorithmWeakness.Weak)]
    [InlineData("HMAC-MD5-96", CryptoClass.HashFunction, "HMAC", AlgorithmWeakness.Weak)]
    [InlineData("KMAC256", CryptoClass.HashFunction, "KMAC", null)]
    [InlineData("Poly1305", CryptoClass.HashFunction, "Poly1305", null)]
    [InlineData("HKDF-SHA256", CryptoClass.HashFunction, "HKDF", null)]
    [InlineData("PBKDF2", CryptoClass.HashFunction, "PBKDF2", null)]
    [InlineData("Argon2id", CryptoClass.HashFunction, "Argon2", null)]
    [InlineData("bcrypt", CryptoClass.HashFunction, "bcrypt", null)]
    [InlineData("scrypt", CryptoClass.HashFunction, "scrypt", null)]
    [InlineData("BLAKE2b", CryptoClass.HashFunction, "BLAKE2b", null)]
    [InlineData("RIPEMD160", CryptoClass.HashFunction, "RIPEMD160", null)]
    [InlineData("SM3", CryptoClass.HashFunction, "SM3", null)]
    [InlineData("Ascon-Hash256", CryptoClass.HashFunction, "Ascon-Hash256", null)]
    [InlineData("Ascon-AEAD128", CryptoClass.Symmetric, "Ascon", null)]
    [InlineData("Twofish", CryptoClass.Symmetric, "Twofish", null)]
    [InlineData("Salsa20", CryptoClass.Symmetric, "Salsa20", null)]
    [InlineData("Blowfish", CryptoClass.Symmetric, "Blowfish", AlgorithmWeakness.Weak)]
    [InlineData("BF-CBC", CryptoClass.Symmetric, "Blowfish", AlgorithmWeakness.Weak)]
    [InlineData("CAST5-CBC", CryptoClass.Symmetric, "CAST5", AlgorithmWeakness.Weak)]
    public void A_name_a_quantum_computer_does_not_break_is_known(string name, string classification, string family, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifyDeclared(name).Algorithm;
        Assert.Equal((classification, family, weakness), (read.Classification, read.Family, read.Weakness));
    }

    [Theory]
    [InlineData("SHA-224", 2030)]
    [InlineData("SHA224", 2030)]
    [InlineData("SHA-512/224", 2030)]
    [InlineData("SHA512_224", 2030)]
    [InlineData("SHA3-224", 2030)]
    [InlineData("SHA-256", null)]
    [InlineData("SHA-512/256", null)]
    [InlineData("SHA3-256", null)]
    [InlineData("SHA-1", null)]
    public void A_hash_with_112_bits_is_allowed_until_2030_and_not_weak_today(string name, int? until)
    {
        var read = AlgorithmRegistry.ClassifyDeclared(name).Algorithm;
        Assert.Equal(until, read.AllowedUntil);
        if (until is not null) Assert.Null(read.Weakness);
    }

    [Theory]
    [InlineData("SSLv2", "SSL 2.0")]
    [InlineData("SSLv3", "SSL 3.0")]
    [InlineData("TLSv1", "TLS 1.0")]
    [InlineData("TLS1_VERSION", "TLS 1.0")]
    [InlineData("VersionTLS10", "TLS 1.0")]
    [InlineData("TLSv1_1", "TLS 1.1")]
    [InlineData("Tls11", "TLS 1.1")]
    [InlineData("DTLSv1.0", "DTLS 1.0")]
    public void An_old_version_of_tls_is_not_allowed_today(string name, string version)
    {
        foreach (var read in new[] { AlgorithmRegistry.ClassifyProtocol(name), AlgorithmRegistry.ClassifyDeclared(name).Algorithm })
        {
            Assert.Equal((CryptoClass.Classical, AlgorithmWeakness.Disallowed, version), (read.Classification, read.Weakness, read.ParameterSet));
            Assert.Contains("(RFC ", read.WeaknessReason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("TLSv1.2")]
    [InlineData("TLSv1.3")]
    [InlineData("DTLS 1.2")]
    [InlineData("SSLv23")]
    [InlineData("TLS")]
    [InlineData("SSH 2.0")]
    public void Any_other_version_says_nothing_about_the_algorithms(string name) =>
        Assert.Equal((CryptoClass.Unknown, null), (AlgorithmRegistry.ClassifyProtocol(name).Classification, AlgorithmRegistry.ClassifyProtocol(name).Weakness));

    [Theory]
    // NIST IR 8547, tables 3 to 7.
    [InlineData("ML-KEM-512", 1)]
    [InlineData("MLKEM768", 3)]
    [InlineData("ML-KEM-1024", 5)]
    [InlineData("ML-DSA-44", 2)]
    [InlineData("id-ml-dsa-65", 3)]
    [InlineData("ML-DSA-87", 5)]
    [InlineData("SLH-DSA-SHA2-128s", 1)]
    [InlineData("SLH-DSA-SHAKE-192f", 3)]
    [InlineData("SLH-DSA-SHAKE-256s", 5)]
    [InlineData("LMS_SHA256_M24_H20", 3)]
    [InlineData("LMS_SHA256_M32_H10", 5)]
    [InlineData("XMSS-SHA2_10_192", 3)]
    [InlineData("XMSS-SHA2_10_256", 5)]
    [InlineData("AES-128-GCM", 1)]
    [InlineData("AES-192", 3)]
    [InlineData("aes256-ctr", 5)]
    [InlineData("Ascon-AEAD128", 1)]
    [InlineData("RSA", 0)]
    [InlineData("X25519", 0)]
    [InlineData("ML-KEM", null)]
    [InlineData("AES", null)]
    [InlineData("LMS", null)]
    [InlineData("Kyber768", null)]
    [InlineData("X25519MLKEM768", null)]
    [InlineData("SHA-256", null)]
    [InlineData("example", null)]
    public void A_parameter_set_has_the_security_category_nist_lists(string name, int? category) => Assert.Equal(category, AlgorithmRegistry.SecurityCategory(AlgorithmRegistry.ClassifyDeclared(name).Algorithm));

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
