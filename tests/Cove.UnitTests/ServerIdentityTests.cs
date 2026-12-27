using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>How a server proves who it is, and what its SSH greeting offers besides key exchange.</summary>
public sealed class ServerIdentityTests
{
    [Theory]
    [InlineData("rsa_pss_rsae_sha256", "rsaEncryption", "sha256WithRSAEncryption", "notQuantumSafe")]
    [InlineData("mldsa65", "ML-DSA-65", "ML-DSA-65", "quantumSafe")]
    // The weakest known part decides: here the authority above signs with RSA.
    [InlineData("mldsa65", "ML-DSA-65", "sha256WithRSAEncryption", "notQuantumSafe")]
    [InlineData(null, "rsaEncryption", null, "notQuantumSafe")]
    [InlineData(null, "ML-DSA-65", null, "unknown")]
    [InlineData("something_new", "ML-DSA-65", "ML-DSA-65", "unknown")]
    // A withdrawn draft and a broken scheme are no more quantum-safe here than on any other page.
    [InlineData(null, "dilithium3", "ML-DSA-65", "notQuantumSafe")]
    [InlineData(null, "Rainbow-I-Classic", "Rainbow-I-Classic", "notQuantumSafe")]
    public void The_weakest_known_part_decides_and_a_gap_is_never_safe(string? signature, string? key, string? issued, string expected) =>
        Assert.Equal(expected, ServerAuthenticationDto.Of(signature, new Certificate { Sha256 = "ab", Origin = "observed", EvidenceState = "observed", SubjectKeyAlgorithm = key, SignatureAlgorithm = issued })!.State);

    [Fact]
    public void A_signature_alone_is_not_enough_to_call_an_identity_quantum_safe()
    {
        Assert.Null(ServerAuthenticationDto.Of(null, null));
        Assert.Equal("unknown", ServerAuthenticationDto.Of("mldsa65", null)!.State);
        Assert.Equal("notQuantumSafe", ServerAuthenticationDto.Of("ecdsa_secp256r1_sha256", null)!.State);
        Assert.Equal(new ServerAuthenticationDto("notQuantumSafe", null, null, null), ServerAuthenticationDto.Of("ecdsa_secp256r1_sha256", null)!.StateOnly());
    }

    [Theory]
    [InlineData("ssh-ed25519,rsa-sha2-512", "notQuantumSafe")]
    [InlineData("ssh-ed25519,ssh-mldsa44-ed25519", "quantumSafe")]
    [InlineData("ssh-ed25519,ssh-brand-new", "unknown")]
    public void One_quantum_safe_host_key_method_on_offer_counts(string methods, string expected) => Assert.Equal(expected, ServerAuthenticationDto.OfHostKeys(methods.Split(','))!.State);

    [Theory]
    [InlineData(CryptoFunction.HandshakeAuthentication, "ssh-rsa", AlgorithmWeakness.Weak)]
    [InlineData(CryptoFunction.HandshakeAuthentication, "ssh-dss", AlgorithmWeakness.Disallowed)]
    [InlineData(CryptoFunction.HandshakeAuthentication, "rsa-sha2-256", null)]
    [InlineData(CryptoFunction.DataProtection, "aes128-cbc", AlgorithmWeakness.Weak)]
    [InlineData(CryptoFunction.DataProtection, "arcfour256", AlgorithmWeakness.Disallowed)]
    [InlineData(CryptoFunction.DataProtection, "chacha20-poly1305@openssh.com", null)]
    [InlineData(CryptoFunction.DataProtection, "aes256-gcm@openssh.com", null)]
    [InlineData(CryptoFunction.Hash, "hmac-md5", AlgorithmWeakness.Weak)]
    [InlineData(CryptoFunction.Hash, "hmac-sha1-96-etm@openssh.com", AlgorithmWeakness.Weak)]
    // Still in OpenSSH's own default list.
    [InlineData(CryptoFunction.Hash, "hmac-sha1", null)]
    [InlineData(CryptoFunction.Hash, "umac-64-etm@openssh.com", null)]
    public void A_name_from_an_ssh_list_says_whether_it_is_weak_today(string function, string name, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifySsh(function, name);
        Assert.NotEqual(CryptoClass.Unknown, read.Classification);
        Assert.Equal(weakness, read.Weakness);
        Assert.Equal(name, read.RawName);
    }

    [Fact]
    public void An_ssh_rsa_key_is_not_weak_for_its_format_name_and_a_new_name_stays_unknown()
    {
        Assert.Null(AlgorithmRegistry.ClassifySignature("ssh-rsa").Weakness);
        Assert.Equal(CryptoClass.Classical, AlgorithmRegistry.ClassifySignature("ssh-dss").Classification);
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifySsh(CryptoFunction.DataProtection, "brand-new-cipher").Classification);
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifySsh(CryptoFunction.Hash, "brand-new-mac").Classification);
    }

    [Theory]
    [InlineData("DH-1024", AlgorithmWeakness.Disallowed)]
    [InlineData("ffdhe1024", AlgorithmWeakness.Disallowed)]
    [InlineData("DH-2048", null)]
    [InlineData("ffdhe2048", null)]
    public void A_diffie_hellman_group_is_classical_and_a_small_one_is_weak_today(string name, string? weakness)
    {
        var read = AlgorithmRegistry.ClassifyGroup(name);
        Assert.Equal((CryptoClass.Classical, weakness), (read.Classification, read.Weakness));
    }
}
