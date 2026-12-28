using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>"Where do we use X?": every spelling is one subject, look-alikes are not, and a use that does not say which one it is stays apart.</summary>
public sealed class CryptoSubjectTests
{
    [Theory]
    [InlineData("P-256", "P-256")]
    [InlineData("p256", "P-256")]
    [InlineData("secp256r1", "P-256")]
    [InlineData("prime256v1", "P-256")]
    [InlineData("NIST P-256", "P-256")]
    [InlineData("nistp256", "P-256")]
    [InlineData("1.2.840.10045.3.1.7", "P-256")]
    [InlineData("0x0017", "P-256")]
    [InlineData("group19", "P-256")]
    [InlineData("ecdh-sha2-nistp256", "P-256")]
    [InlineData("secp256k1", "secp256k1")]
    [InlineData("P-256K", "secp256k1")]
    [InlineData("brainpoolP256r1", "brainpoolP256r1")]
    [InlineData("curve25519", "X25519")]
    [InlineData("curve25519-sha256@libssh.org", "X25519")]
    [InlineData("ed25519", "Ed25519")]
    [InlineData("RSA 2048", "RSA-2048")]
    [InlineData("2048-bit RSA", "RSA-2048")]
    [InlineData("rsa", "RSA")]
    [InlineData("AES-256-GCM", "AES-256-GCM")]
    [InlineData("aes256", "AES-256")]
    [InlineData("SHA1", "SHA-1")]
    [InlineData("sha-256", "SHA-256")]
    [InlineData("SHA3-256", "SHA3-256")]
    [InlineData("Triple DES", "3DES")]
    [InlineData("modp2048", "DH-2048")]
    [InlineData("ffdhe2048", "DH-2048")]
    [InlineData("diffie-hellman-group14-sha1", "DH-2048")]
    [InlineData("MLKEM768", "ML-KEM-768")]
    [InlineData("ml-dsa-65", "ML-DSA-65")]
    [InlineData("x25519mlkem768", "X25519MLKEM768")]
    [InlineData("0x11EC", "X25519MLKEM768")]
    [InlineData("ecdsa_secp256r1_sha256", "ecdsa_secp256r1_sha256")]
    public void Every_spelling_of_an_algorithm_is_one_subject(string typed, string name)
    {
        var subject = CryptoSubject.Read(typed);
        Assert.Equal((CryptoSubject.Algorithm, name), (subject.Kind, subject.Name));
    }

    [Theory]
    [InlineData("TLS 1.0", "TLS 1.0")]
    [InlineData("TLSv1", "TLS 1.0")]
    [InlineData("tls1.2", "TLS 1.2")]
    [InlineData("SSLv3", "SSL 3.0")]
    [InlineData("IKEv1", "IKEv1")]
    public void A_protocol_version_is_no_algorithm(string typed, string name)
    {
        var subject = CryptoSubject.Read(typed);
        Assert.Equal((CryptoSubject.Protocol, name), (subject.Kind, subject.Name));
    }

    [Theory]
    [InlineData("OpenSSL")]
    [InlineData("Example Trust RSA4096 Root G5")]
    [InlineData("Example ECC P-256 Issuing CA")]
    [InlineData("Bouncy Castle")]
    [InlineData("Let's Example")]
    [InlineData("DesignCo")]
    public void A_name_that_only_holds_an_algorithm_stays_a_name(string typed) => Assert.Equal((CryptoSubject.Text, typed), (CryptoSubject.Read(typed).Kind, CryptoSubject.Read(typed).Name));

    private static UseMatch Group(string asked, string use) => CryptoSubject.Read(asked).Judge(AlgorithmRegistry.ClassifyGroup(use));
    private static UseMatch Signature(string asked, string use, int? bits = null) => CryptoSubject.Read(asked).Judge(AlgorithmRegistry.ClassifySignature(use, bits), bits);
    private static UseMatch Declared(string asked, string use, int? bits = null) => CryptoSubject.Read(asked).Judge(AlgorithmRegistry.ClassifyDeclared(use).Algorithm, bits);

    [Theory]
    [InlineData("secp256r1")]
    [InlineData("SecP256r1MLKEM768")]
    [InlineData("ecdh-sha2-nistp256")]
    [InlineData("mlkem768nistp256-sha256")]
    [InlineData("ecp256")]
    public void A_curve_is_found_in_every_key_exchange_that_uses_it(string use) => Assert.Equal(UseMatch.Named, Group("P-256", use));

    [Theory]
    [InlineData("secp384r1")]
    [InlineData("secp256k1")]
    [InlineData("brainpoolP256r1")]
    [InlineData("ecp256bp")]
    [InlineData("x25519")]
    [InlineData("X25519MLKEM768")]
    [InlineData("ffdhe2048")]
    [InlineData("modp2048s256")]
    [InlineData("sntrup761x25519-sha512")]
    public void A_curve_of_the_same_size_or_another_group_is_not_it(string use) => Assert.Equal(UseMatch.No, Group("P-256", use));

    [Fact]
    public void Signatures_and_keys_say_the_curve_or_that_it_is_not_known()
    {
        Assert.Equal(UseMatch.Named, Signature("P-256", "ecdsa_secp256r1_sha256"));
        Assert.Equal(UseMatch.Named, Signature("P-256", "ecdsa-sha2-nistp256"));
        // OpenSSL prints this for every curve. With 256 bits it can be P-256, and nobody said so.
        Assert.Equal(UseMatch.NotStated, Signature("P-256", "id-ecPublicKey", 256));
        Assert.Equal(UseMatch.NotStated, Signature("secp256k1", "id-ecPublicKey", 256));
        Assert.Equal(UseMatch.No, Signature("P-256", "id-ecPublicKey", 384));
        Assert.Equal(UseMatch.No, Signature("P-256", "ssh-ed25519"));
        Assert.Equal(UseMatch.No, Signature("P-256", "rsaEncryption", 2048));
        Assert.Equal(UseMatch.NotStated, Signature("P-256", "ecdsa-with-SHA256"));
    }

    [Fact]
    public void A_key_size_counts_only_where_it_is_that_size()
    {
        Assert.Equal(UseMatch.Named, Signature("RSA-2048", "rsaEncryption", 2048));
        Assert.Equal(UseMatch.No, Signature("RSA-2048", "rsaEncryption", 4096));
        Assert.Equal(UseMatch.NotStated, Signature("RSA-2048", "rsaEncryption"));
        Assert.Equal(UseMatch.NotStated, Signature("RSA-2048", "rsa_pss_rsae_sha256"));
        Assert.Equal(UseMatch.Named, Signature("RSA", "rsaEncryption", 4096));
        Assert.Equal(UseMatch.Named, Declared("AES-256", "AES-256-GCM"));
        Assert.Equal(UseMatch.No, Declared("AES-256", "AES-128-GCM"));
        Assert.Equal(UseMatch.NotStated, Declared("AES-256", "AES"));
        Assert.Equal(UseMatch.Named, Group("DH-2048", "diffie-hellman-group14-sha256"));
        Assert.Equal(UseMatch.NotStated, Group("DH-2048", "diffie-hellman-group-exchange-sha256"));
    }

    [Fact]
    public void A_hash_is_found_inside_a_signature_and_its_look_alikes_are_not()
    {
        Assert.Equal(UseMatch.Named, Signature("SHA-1", "sha1WithRSAEncryption"));
        Assert.Equal(UseMatch.Named, Signature("SHA-1", "ecdsa-with-SHA1"));
        Assert.Equal(UseMatch.No, Signature("SHA-1", "sha256WithRSAEncryption"));
        Assert.Equal(UseMatch.Named, Signature("SHA-256", "sha256WithRSAEncryption"));
        Assert.Equal(UseMatch.No, Declared("SHA-256", "SHA3-256"));
        Assert.Equal(UseMatch.Named, CryptoSubject.Read("SHA-1").Judge(AlgorithmRegistry.ClassifySsh(CryptoFunction.HandshakeAuthentication, "ssh-rsa")));
        Assert.Equal(UseMatch.No, CryptoSubject.Read("SHA-1").Judge(AlgorithmRegistry.ClassifySsh(CryptoFunction.HandshakeAuthentication, "rsa-sha2-256")));
    }

    [Fact]
    public void A_suite_is_read_part_by_part()
    {
        UseMatch Best(string asked, string suite) => AlgorithmRegistry.ClassifyCipherSuite(suite).Max(p => CryptoSubject.Read(asked).Judge(p.Algorithm));
        const string old = "TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA";
        Assert.Equal(UseMatch.Named, Best("RSA", old));
        Assert.Equal(UseMatch.Named, Best("ECDH", old));
        Assert.Equal(UseMatch.Named, Best("AES-128", old));
        Assert.Equal(UseMatch.Named, Best("SHA-1", old));
        Assert.Equal(UseMatch.NotStated, Best("P-256", old));
        Assert.Equal(UseMatch.No, Best("ECDSA", old));
        Assert.Equal(UseMatch.No, Best("DH", old));
        Assert.Equal(UseMatch.No, Best("RSA", "TLS_AES_128_GCM_SHA256"));
        Assert.Equal(UseMatch.Named, Best("RC4", "TLS_RSA_WITH_RC4_128_MD5"));
        Assert.Equal(UseMatch.Named, Best("3DES", "DES-CBC3-SHA"));
    }

    [Fact]
    public void Post_quantum_parts_and_whole_hybrids_are_both_found()
    {
        Assert.Equal(UseMatch.Named, Group("ML-KEM-768", "X25519MLKEM768"));
        Assert.Equal(UseMatch.Named, Group("ML-KEM", "SecP384r1MLKEM1024"));
        Assert.Equal(UseMatch.No, Group("ML-KEM-768", "SecP384r1MLKEM1024"));
        Assert.Equal(UseMatch.Named, Group("X25519MLKEM768", "X25519MLKEM768"));
        Assert.Equal(UseMatch.No, Group("X25519MLKEM768", "x25519"));
        Assert.Equal(UseMatch.Named, Signature("ML-DSA", "ML-DSA-65"));
    }

    [Fact]
    public void A_sentence_names_a_subject_by_any_of_its_spellings()
    {
        Assert.True(CryptoSubject.Read("P-256").IsIn("Release 9 replaces ECDSA (secp256r1) with ML-DSA."));
        Assert.True(CryptoSubject.Read("ML-KEM-768").IsIn("Hybrid key exchange X25519MLKEM768 in TLS 1.3."));
        Assert.True(CryptoSubject.Read("TLS 1.0").IsIn("Turns off TLS 1.0, and later TLS 1.1."));
        Assert.False(CryptoSubject.Read("TLS 1.0").IsIn("TLS 1.3 only."));
        Assert.False(CryptoSubject.Read("P-256").IsIn("Uses P-384 and secp256k1."));
        Assert.False(CryptoSubject.Read("SHA-1").IsIn(null));
    }

    [Fact]
    public void Versions_are_compared_in_any_spelling()
    {
        var old = CryptoSubject.Read("TLS 1.0");
        Assert.True(old.IsVersion("TLS", "1.0"));
        Assert.True(old.IsVersion("TLSv1.0"));
        Assert.False(old.IsVersion("TLS", "1.2"));
        Assert.True(CryptoSubject.Read("IKEv1").IsVersion("IKE", "1"));
        Assert.False(CryptoSubject.Read("IKEv1").IsVersion("IKEv2"));
    }
}
