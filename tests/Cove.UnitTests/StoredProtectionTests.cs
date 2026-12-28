using Cove.Domain.Classification;

namespace Cove.UnitTests;

/// <summary>Stored data, signers and listed keys get the registry's one verdict, part by part.</summary>
public class StoredProtectionTests
{
    [Theory]
    // The cipher holds; the key that wraps it decides the whole.
    [InlineData("AES-256-XTS", "RSA-OAEP-3072", "quantumSafe", "notQuantumSafe", "notQuantumSafe")]
    [InlineData("AES-256-GCM", "ECDH P-384 with AES-KW", "quantumSafe", "notQuantumSafe", "notQuantumSafe")]
    [InlineData("AES-256-GCM", "AES-KW-256", "quantumSafe", "quantumSafe", "quantumSafe")]
    [InlineData("AES-256-GCM", "ML-KEM-1024", "quantumSafe", "quantumSafe", "quantumSafe")]
    [InlineData("AES-256-GCM", "X25519MLKEM768", "quantumSafe", "quantumSafe", "quantumSafe")]
    // Not known stays apart from safe, also when the other part is safe.
    [InlineData("AES-256-GCM", null, "quantumSafe", "notKnown", "notKnown")]
    [InlineData("AES-256-GCM", "none", "quantumSafe", "notKnown", "notKnown")]
    [InlineData("AES-256-GCM", "Universal envelope", "quantumSafe", "notKnown", "notKnown")]
    [InlineData("AES-256-GCM", "SHA-256", "quantumSafe", "notKnown", "notKnown")]
    [InlineData("Vendor default", "AES-256", "notKnown", "quantumSafe", "notKnown")]
    [InlineData(null, "RSA-2048", "notKnown", "notQuantumSafe", "notQuantumSafe")]
    [InlineData(null, null, "notKnown", "notKnown", "notKnown")]
    // Two names that are no known hybrid do not say whether one of them is enough.
    [InlineData("AES-256-GCM", "RSA-3072 or ML-KEM-768", "quantumSafe", "notKnown", "notKnown")]
    [InlineData("3DES", "AES-256", "weakToday", "quantumSafe", "weakToday")]
    [InlineData("None", "AES-256", "weakToday", "quantumSafe", "weakToday")]
    public void The_cipher_is_judged_apart_from_what_protects_its_key(string? cipher, string? wrapping, string ofCipher, string ofKey, string whole)
    {
        var parts = StoredProtection.OfStorage(cipher, wrapping);
        Assert.Equal([ofCipher, ofKey, whole], [parts[0].Result, parts[1].Result, StoredProtection.Worst(parts)]);
        Assert.All(parts, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason)));
    }

    [Theory]
    [InlineData("sha256WithRSAEncryption", "RSA-4096", "notQuantumSafe", "notQuantumSafe")]
    [InlineData("ECDSA-P256-SHA256", null, "notQuantumSafe", "notKnown")]
    [InlineData("Ed25519", "ML-DSA-87", "notQuantumSafe", "quantumSafe")]
    [InlineData("ML-DSA-65", "ML-DSA-87", "quantumSafe", "quantumSafe")]
    [InlineData("SHA-256", "Vendor key", "notKnown", "notKnown")]
    public void A_signature_is_judged_apart_from_its_trust_anchor(string? signature, string? anchor, string ofSignature, string ofAnchor) =>
        Assert.Equal([ofSignature, ofAnchor], StoredProtection.OfSigning(signature, anchor).Select(p => p.Result));

    [Theory]
    [InlineData("aws", "SYMMETRIC_DEFAULT", "quantumSafe")]
    [InlineData("aws", "RSA_2048", "notQuantumSafe")]
    [InlineData("aws", "ECC_NIST_P384", "notQuantumSafe")]
    [InlineData("aws", "ECC_NIST_EDWARDS25519", "notQuantumSafe")]
    [InlineData("aws", "ECC_SECG_P256K1", "notQuantumSafe")]
    [InlineData("aws", "SM2", "notQuantumSafe")]
    [InlineData("aws", "HMAC_256", "quantumSafe")]
    [InlineData("aws", "ML_DSA_65", "quantumSafe")]
    [InlineData("aws", "ML_KEM_768", "quantumSafe")]
    [InlineData("azure", "RSA-HSM 3072", "notQuantumSafe")]
    [InlineData("azure", "EC P-256K", "notQuantumSafe")]
    [InlineData("azure", "oct-HSM 256", "quantumSafe")]
    [InlineData("google", "GOOGLE_SYMMETRIC_ENCRYPTION", "quantumSafe")]
    [InlineData("google", "AES_256_KWP", "quantumSafe")]
    [InlineData("google", "RSA_DECRYPT_OAEP_4096_SHA512", "notQuantumSafe")]
    [InlineData("google", "RSA_SIGN_RAW_PKCS1_2048", "notQuantumSafe")]
    [InlineData("google", "EC_SIGN_P256_SHA256", "notQuantumSafe")]
    [InlineData("google", "KEM_ECDH_P384", "notQuantumSafe")]
    [InlineData("google", "KEM_XWING", "quantumSafe")]
    [InlineData("google", "PQ_SIGN_ML_DSA_65", "quantumSafe")]
    [InlineData("google", "PQ_SIGN_ML_DSA_87_EXTERNAL_MU", "quantumSafe")]
    [InlineData("google", "PQ_SIGN_SLH_DSA_SHA2_128S", "quantumSafe")]
    [InlineData("google", "PQ_SIGN_HASH_SLH_DSA_SHA2_128S_SHA256", "quantumSafe")]
    // A name the vendor's page does not have is not known, however post-quantum it looks, and so is a name of another service.
    [InlineData("aws", "ML_DSA_99", "notKnown")]
    [InlineData("aws", "ML-DSA-65", "notKnown")]
    [InlineData("azure", "ML-DSA 65", "notKnown")]
    [InlineData("azure", "EC P-999", "notKnown")]
    [InlineData("google", "PQ_SIGN_SLH_DSA_SHA2_256S", "notKnown")]
    [InlineData("google", "RSA_SIGN_PSS_1024_SHA256", "notKnown")]
    [InlineData("google", "EXTERNAL_SYMMETRIC_ENCRYPTION", "notKnown")]
    [InlineData("google", "ML_DSA_65", "notKnown")]
    [InlineData("other", "RSA_2048", "notKnown")]
    [InlineData("azure", null, "notKnown")]
    public void Only_a_key_type_on_the_vendors_own_page_gets_a_verdict(string provider, string? spec, string expected) =>
        Assert.Equal(expected, StoredProtection.OfKey(provider, spec, null).Result);

    [Fact]
    public void The_default_key_of_a_china_region_is_another_cipher()
    {
        Assert.Contains("SM4", KeySpecs.Read("aws", "SYMMETRIC_DEFAULT", "arn:aws-cn:kms:cn-north-1:111122223333:key/a").Family, StringComparison.Ordinal);
        Assert.Contains("AES", KeySpecs.Read("aws", "SYMMETRIC_DEFAULT", "arn:aws:kms:us-west-2:111122223333:key/a").Family, StringComparison.Ordinal);
    }

    [Fact]
    public void No_statement_at_all_is_not_known() => Assert.Equal(StoredResult.NotKnown, StoredProtection.Worst([]));
}
