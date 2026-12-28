using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>The names of sign-in and domain files get the verdict their algorithm has everywhere, and only names a registry lists get one.</summary>
public sealed class IdentityRegistryTests
{
    private static IdentityClass Judge(string origin, string name, string use = IdentityUse.Signing, int? bits = null) =>
        AlgorithmRegistry.ClassifyIdentity(origin, new(IdentityKind.Algorithm, use, null, name, KeyBits: bits));

    [Theory]
    [InlineData(IdentityOrigin.OpenId, "RS256", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.OpenId, "ES256", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.OpenId, "Ed25519", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.OpenId, "ML-DSA-65", CryptoClass.PostQuantum)]
    [InlineData(IdentityOrigin.OpenId, "HS256", CryptoClass.HashFunction)]
    // Not in the registry on the day it was read, whatever the name suggests.
    [InlineData(IdentityOrigin.OpenId, "SLH-DSA-SHA2-128s", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.OpenId, "Dilithium3", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.OpenId, "rs256", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.OpenId, "none", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2021/04/xmldsig-more#ml-dsa-65", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.Saml, "https://example.test/#rsa-sha256", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.Dnssec, "8", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.Dnssec, "13", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.Dnssec, "15", CryptoClass.Classical)]
    [InlineData(IdentityOrigin.Dnssec, "18", CryptoClass.PostQuantum)]
    [InlineData(IdentityOrigin.Dnssec, "19", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.Dnssec, "20", CryptoClass.Unknown)]
    [InlineData(IdentityOrigin.Dnssec, "253", CryptoClass.Unknown)]
    public void A_name_has_the_verdict_of_its_algorithm(string origin, string name, string expected)
    {
        var read = Judge(origin, name).Algorithm;
        Assert.Equal(expected, read.Classification);
        Assert.Equal(expected == CryptoClass.Unknown, read.UnknownReason is not null);
    }

    [Theory]
    [InlineData(IdentityOrigin.OpenId, "none", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.OpenId, "RS1", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.OpenId, "RSA1_5", IdentityUse.Encryption)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2000/09/xmldsig#rsa-sha1", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2000/09/xmldsig#sha1", IdentityUse.Digest)]
    [InlineData(IdentityOrigin.Saml, "http://www.w3.org/2001/04/xmlenc#tripledes-cbc", IdentityUse.Encryption)]
    [InlineData(IdentityOrigin.Dnssec, "1", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.Dnssec, "5", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.Dnssec, "7", IdentityUse.Signing)]
    [InlineData(IdentityOrigin.Dnssec, "1", IdentityUse.Digest)]
    [InlineData(IdentityOrigin.Dnssec, "3", IdentityUse.Digest)]
    public void What_is_broken_today_says_so(string origin, string name, string use)
    {
        var read = Judge(origin, name, use).Algorithm;
        Assert.NotNull(read.Weakness);
        Assert.NotNull(read.WeaknessReason);
    }

    [Fact]
    public void A_post_quantum_number_of_dnssec_says_that_it_rests_on_a_draft()
    {
        Assert.Contains("Internet-Draft", Judge(IdentityOrigin.Dnssec, "18").Note, StringComparison.Ordinal);
        Assert.Contains("Internet-Draft", Judge(IdentityOrigin.Dnssec, "19").Note, StringComparison.Ordinal);
        Assert.Null(Judge(IdentityOrigin.Dnssec, "13").Note);
    }

    [Fact]
    public void A_short_key_is_weak_and_a_good_key_does_not_hide_a_broken_algorithm()
    {
        IdentityClass Key(int bits, string? alg) => AlgorithmRegistry.ClassifyIdentity(IdentityOrigin.KeySet, new(IdentityKind.Key, IdentityUse.Signing, null, alg, "RSA", bits));
        Assert.NotNull(Key(1024, null).Algorithm.Weakness);
        Assert.Null(Key(3072, "RS256").Algorithm.Weakness);
        Assert.NotNull(Key(3072, "RS1").Algorithm.Weakness);
    }

    [Fact]
    public void Nothing_here_ever_counts_as_a_key_exchange()
    {
        Assert.DoesNotContain(CryptoFunction.IdentitySignature, CryptoFunction.All);
        Assert.DoesNotContain(CryptoFunction.IdentityEncryption, CryptoFunction.All);
        foreach (var origin in (string[])[IdentityOrigin.Saml, IdentityOrigin.OpenId, IdentityOrigin.KeySet, IdentityOrigin.Dnssec])
            foreach (var use in (string[])[IdentityUse.Signing, IdentityUse.Encryption, IdentityUse.Any, IdentityUse.ContentEncryption, IdentityUse.Digest])
                foreach (var name in (string[])["ECDH-ES", "RSA-OAEP", "13", "http://www.w3.org/2009/xmlenc11#ECDH-ES"])
                    Assert.Contains(Judge(origin, name, use).Function, (string[])[CryptoFunction.IdentitySignature, CryptoFunction.IdentityEncryption, CryptoFunction.DataProtection, CryptoFunction.Hash]);
    }
}
