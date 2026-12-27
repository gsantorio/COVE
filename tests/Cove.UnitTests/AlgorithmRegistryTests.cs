using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

public sealed class AlgorithmRegistryTests
{
    [Theory]
    [InlineData("X25519MLKEM768")]
    [InlineData("SecP256r1MLKEM768")]
    public void A_hybrid_group_is_hybrid_and_names_both_components(string name)
    {
        var group = AlgorithmRegistry.ClassifyGroup(name);
        Assert.Equal(CryptoClass.Hybrid, group.Classification);
        Assert.Equal(2, group.Components.Count);
        Assert.Contains(group.Components, c => c.Contains("ML-KEM", StringComparison.OrdinalIgnoreCase) || c.Contains("MLKEM", StringComparison.OrdinalIgnoreCase));
        Assert.True(AlgorithmRegistry.IsPqSelection(group.Classification));
    }

    [Theory]
    [InlineData("MLKEM768")]
    [InlineData("ML-KEM-1024")]
    public void Pure_ml_kem_is_post_quantum(string name) => Assert.Equal(CryptoClass.PostQuantum, AlgorithmRegistry.ClassifyGroup(name).Classification);

    [Theory]
    [InlineData("X25519")]
    [InlineData("secp256r1")]
    public void Classical_groups_stay_classical(string name)
    {
        var group = AlgorithmRegistry.ClassifyGroup(name);
        Assert.Equal(CryptoClass.Classical, group.Classification);
        Assert.False(AlgorithmRegistry.IsPqSelection(group.Classification));
    }

    [Theory]
    [InlineData("ML-DSA-65")]
    [InlineData("mldsa87")]
    [InlineData("SLH-DSA-SHA2-128s")]
    [InlineData("slhdsa_shake_256f")]
    public void Ml_dsa_and_slh_dsa_signatures_are_post_quantum(string name) => Assert.Equal(CryptoClass.PostQuantum, AlgorithmRegistry.ClassifySignature(name).Classification);

    [Fact]
    public void A_classical_signature_is_classical() => Assert.Equal(CryptoClass.Classical, AlgorithmRegistry.ClassifySignature("rsa_pss_rsae_sha256").Classification);

    [Fact]
    public void An_unknown_identifier_stays_unknown_and_says_why()
    {
        var group = AlgorithmRegistry.ClassifyGroup("FutureGroup9000", "0xFFF0");
        Assert.Equal(CryptoClass.Unknown, group.Classification);
        Assert.False(string.IsNullOrWhiteSpace(group.UnknownReason));
        Assert.False(AlgorithmRegistry.IsPqSelection(group.Classification));
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifySignature(null).Classification);
    }

    [Fact]
    public void A_cipher_suite_is_split_by_function_and_says_nothing_about_key_establishment()
    {
        var parts = AlgorithmRegistry.ClassifyCipherSuite("TLS_AES_256_GCM_SHA384");
        Assert.Equal([CryptoFunction.DataProtection, CryptoFunction.Hash], parts.Select(p => p.Function));
        Assert.Equal(CryptoClass.Symmetric, parts[0].Algorithm.Classification);
        Assert.Equal(CryptoClass.HashFunction, parts[1].Algorithm.Classification);
        Assert.DoesNotContain(parts, p => p.Function is CryptoFunction.KeyEstablishment or CryptoFunction.HandshakeAuthentication);
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyCipherSuite("TLS_FUTURE_SUITE")[0].Algorithm.Classification);
    }

    [Fact]
    public void Declared_names_are_sorted_into_their_function()
    {
        Assert.Equal(CryptoFunction.DataProtection, AlgorithmRegistry.ClassifyDeclared("AES-256-GCM").Function);
        Assert.Equal(CryptoFunction.Hash, AlgorithmRegistry.ClassifyDeclared("SHA-384").Function);
        Assert.Equal(CryptoFunction.KeyEstablishment, AlgorithmRegistry.ClassifyDeclared("X25519MLKEM768").Function);
        Assert.Equal(CryptoFunction.HandshakeAuthentication, AlgorithmRegistry.ClassifyDeclared("ML-DSA-65").Function);
    }

    [Theory]
    [InlineData("sha256WithRSAEncryption", "RSA", CryptoClass.Classical)]
    [InlineData("rsa_pss_rsae_sha256", "RSA", CryptoClass.Classical)]
    [InlineData("RSA-PSS", "RSA", CryptoClass.Classical)]
    [InlineData("ecdsa-with-SHA384", "ECDSA", CryptoClass.Classical)]
    [InlineData("ecdsa_secp256r1_sha256", "ECDSA", CryptoClass.Classical)]
    [InlineData("ED25519", "EdDSA", CryptoClass.Classical)]
    [InlineData("id-ml-dsa-65", "ML-DSA", CryptoClass.PostQuantum)]
    public void A_signature_is_recognised_in_its_tls_and_certificate_spellings(string name, string family, string classification)
    {
        var signature = AlgorithmRegistry.ClassifySignature(name);
        Assert.Equal(family, signature.Family);
        Assert.Equal(classification, signature.Classification);
    }

    [Fact]
    public void A_hash_keeps_its_own_family_and_a_signature_or_protocol_is_not_called_a_hash()
    {
        Assert.Equal("SHA-2", AlgorithmRegistry.ClassifyDeclared("SHA-384").Algorithm.Family);
        Assert.Equal("SHA-2", AlgorithmRegistry.ClassifyDeclared("SHA384").Algorithm.Family);
        Assert.Equal("SHA-3", AlgorithmRegistry.ClassifyDeclared("SHA3-256").Algorithm.Family);
        Assert.Equal("SHA-3", AlgorithmRegistry.ClassifyDeclared("SHAKE256").Algorithm.Family);
        var signed = AlgorithmRegistry.ClassifyDeclared("sha256WithRSAEncryption");
        Assert.Equal(CryptoFunction.HandshakeAuthentication, signed.Function);
        Assert.Equal(CryptoClass.Classical, signed.Algorithm.Classification);
        var protocol = AlgorithmRegistry.ClassifyDeclared("TLSv1.3");
        Assert.Equal(CryptoClass.Unknown, protocol.Algorithm.Classification);
        Assert.Contains("protocol version", protocol.Algorithm.UnknownReason);
        // A cipher suite name still goes its own way.
        Assert.Equal(CryptoClass.Symmetric, AlgorithmRegistry.ClassifyCipherSuite("TLS_AES_256_GCM_SHA384")[0].Algorithm.Classification);
    }
}
