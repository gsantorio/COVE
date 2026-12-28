using Cove.Domain.Classification;

namespace Cove.UnitTests;

/// <summary>A tunnel's key exchange, its post-quantum preshared key and its authentication are judged apart.</summary>
public class IkeTunnelTests
{
    private static string[] List(string text) => text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Theory]
    // Transform IDs 35 to 37: https://www.iana.org/assignments/ikev2-parameters/ikev2-parameters-8.csv, read on 2026-12-27.
    [InlineData("group35", "", IkeState.QuantumSafe)]
    [InlineData("36", "", IkeState.QuantumSafe)]
    [InlineData("DH37", "", IkeState.QuantumSafe)]
    [InlineData("ML_KEM_768", "", IkeState.QuantumSafe)]
    [InlineData("group14", "", IkeState.NotQuantumSafe)]
    [InlineData("DH Group 19", "", IkeState.NotQuantumSafe)]
    [InlineData("CURVE_25519", "", IkeState.NotQuantumSafe)]
    [InlineData("MODP_2048_256", "", IkeState.NotQuantumSafe)]
    [InlineData("MODP_1024_160", "", IkeState.NotQuantumSafe)]
    [InlineData("ECP_384_BP", "", IkeState.NotQuantumSafe)]
    // RFC 9370: only a post-quantum exchange among the additional ones makes the difference.
    [InlineData("CURVE_25519", "ML_KEM_768", IkeState.QuantumSafe)]
    [InlineData("19", "36", IkeState.QuantumSafe)]
    [InlineData("group19", "group20", IkeState.NotQuantumSafe)]
    [InlineData("group19", "none", IkeState.NotQuantumSafe)]
    [InlineData("group19", "group20; ML-KEM-1024", IkeState.QuantumSafe)]
    [InlineData("x25519-ke1_mlkem768", "", IkeState.QuantumSafe)]
    // A choice is as good as its worst part.
    [InlineData("group36; group14", "", IkeState.NotQuantumSafe)]
    [InlineData("group14; group19", "ML-KEM-768", IkeState.QuantumSafe)]
    // Never a guess.
    [InlineData("", "", IkeState.Unknown)]
    [InlineData("", "ML-KEM-768", IkeState.Unknown)]
    [InlineData("our own", "", IkeState.Unknown)]
    [InlineData("group36; our own", "", IkeState.Unknown)]
    [InlineData("group38", "", IkeState.Unknown)]
    [InlineData("KE_NONE", "", IkeState.Unknown)]
    [InlineData("MODP_CUSTOM", "", IkeState.Unknown)]
    public void The_key_exchange_gets_one_verdict(string groups, string additional, string state)
    {
        var verdict = AlgorithmRegistry.JudgeIkeKeyExchange(List(groups), List(additional));
        Assert.Equal(state, verdict.State);
        if (state == IkeState.Unknown) Assert.NotNull(verdict.Reason);
    }

    [Fact]
    public void A_choice_that_can_fall_back_says_to_what() =>
        Assert.Equal("It can still use group14, which is not quantum-safe.", AlgorithmRegistry.JudgeIkeKeyExchange(["group36", "group14"], []).Reason);

    [Theory]
    [InlineData("rsa", IkeState.NotQuantumSafe)]
    [InlineData("ecdsa", IkeState.NotQuantumSafe)]
    [InlineData("eddsa", IkeState.NotQuantumSafe)]
    [InlineData("mlDsa", IkeState.QuantumSafe)]
    [InlineData("slhDsa", IkeState.QuantumSafe)]
    [InlineData("presharedKey", IkeState.SharedKey)]
    [InlineData("publicKey", IkeState.Unknown)]
    [InlineData("eap", IkeState.Unknown)]
    [InlineData("other", IkeState.Unknown)]
    [InlineData("something else", IkeState.Unknown)]
    [InlineData(null, IkeState.Unknown)]
    public void Authentication_is_judged_on_its_own(string? method, string state) => Assert.Equal(state, AlgorithmRegistry.JudgeIkeAuthentication(method).State);

    [Fact]
    public void What_is_weak_today_is_said_beside_the_verdict()
    {
        Assert.NotEmpty(AlgorithmRegistry.JudgeIkeKeyExchange(["MODP_1024"], []).Weak);
        Assert.Empty(AlgorithmRegistry.JudgeIkeKeyExchange(["ECP_384"], []).Weak);
        // With a choice of groups the reader has to learn which one is weak.
        Assert.Equal(["group5 is smaller than 2048 bits. NIST does not allow it (SP 800-131A)."], AlgorithmRegistry.JudgeIkeKeyExchange(["group14", "group5"], []).Weak);
        Assert.Equal(["MODP_1024 is smaller than 2048 bits. NIST does not allow it (SP 800-131A).", "group5 is smaller than 2048 bits. NIST does not allow it (SP 800-131A).", "The IETF advises against group24 (RFC 8247)."],
            AlgorithmRegistry.JudgeIkeKeyExchange(["MODP_1024", "group5", "group24"], []).Weak);
        Assert.Equal(3, AlgorithmRegistry.WeakInIke("1", ["3DES_CBC", "HMAC_MD5_96"]).Count);
        Assert.Empty(AlgorithmRegistry.WeakInIke("2", ["AES_GCM_16-256", "AES_CBC-256", "CHACHA20_POLY1305", "HMAC_SHA2_256_128", "AES-256-GCM"]));
    }
}
