using Cove.Connectors.CodeScan;

namespace Cove.ConnectorTests.CodeScan;

public sealed class CodeAlgorithmNamesTests
{
    [Theory]
    [InlineData("signature", "SHA256withRSA", "classical", "RSA")]
    [InlineData("keyGeneration", "RSA", "classical", "RSA")]
    [InlineData("keyExchange", "X25519MLKEM768", "hybrid", "X25519MLKEM768")]
    [InlineData("encryption", "AES/GCM/NoPadding", "symmetric", "AES")]
    [InlineData("hash", "MD5", "hash", "MD5")]
    [InlineData("hash", "SHA", "hash", "SHA-1")]
    [InlineData("tlsSetting", "x25519, prime256v1", "classical", "x25519, secp256r1")]
    [InlineData("tlsSetting", "ECDHE-RSA-AES128-GCM-SHA256", "classical", "ECDHE")]
    public void A_name_becomes_the_registrys_own_word(string function, string written, string classification, string expected) =>
        Assert.Equal(expected, string.Join(", ", CodeAlgorithmNames.Of(function, written, classification)));

    [Theory]
    // The registry takes any text as a hash when it is told so, and any text that starts with SHA.
    [InlineData("hash", "SHADOWPROJECT", "hash")]
    [InlineData("hash", "AcmeDigest-v2", "hash")]
    [InlineData("signature", "SHA_acme_secret", "hash")]
    [InlineData("encryption", "AcmeCipher9000", "unknown")]
    [InlineData("encryption", "AcmeCipher9000", "symmetric")]
    // Judged otherwise when the review was made.
    [InlineData("keyGeneration", "RSA", "postQuantum")]
    [InlineData("tlsSetting", "acme-suite-of-ours…", "classical")]
    [InlineData("keyExchange", null, "classical")]
    [InlineData("hardCodedKey", "RSA", null)]
    public void Text_from_the_code_gives_nothing(string function, string? written, string? classification) =>
        Assert.Empty(CodeAlgorithmNames.Of(function, written, classification));

    [Fact]
    public void Whatever_the_text_none_of_it_comes_back()
    {
        const string own = "zebra7";
        string[] shapes = [own, "RSA-" + own, "AES-" + own, "SHA-" + own, "MD5-" + own, "ECDH-" + own, "DH" + own, "TLS_ECDHE_RSA_WITH_" + own, "ECDHE-RSA-" + own, "CAMELLIA-" + own, own + "withRSA", "MLKEM768-" + own, "ML-DSA-" + own, "gss-group14-sha256-" + own, "x25519@" + own, "HMAC-" + own];
        string[] classes = ["classical", "hybrid", "postQuantum", "symmetric", "hash", "unknown"];
        var given = from f in CodeFunction.All from s in shapes from c in classes from name in CodeAlgorithmNames.Of(f, s, c) select name;
        Assert.All(given, name => Assert.DoesNotContain(own, name, StringComparison.OrdinalIgnoreCase));
    }
}
