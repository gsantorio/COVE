using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

// TLS cipher suites. Up to TLS 1.2 the suite names the key exchange and the certificate type as well as the cipher.
// Names read on 2026-12-24: https://www.iana.org/assignments/tls-parameters/tls-parameters-4.csv, and the output of
// "openssl ciphers -v ALL:COMPLEMENTOFALL" (3.0.2), which also gives the key exchange OpenSSL means by each short name.
public static partial class AlgorithmRegistry
{
    /// <summary>The client encrypts the secret to the server's RSA key. Whoever gets that key later can read every recorded session.</summary>
    public const string RsaTransport = "RSA key transport";
    private const string SuiteSource = "IANA TLS Cipher Suites registry";

    private static readonly Weak NoForwardSecrecy = new(AlgorithmWeakness.Disallowed, "It has no forward secrecy: whoever gets the server's key later can read all recorded traffic. TLS 1.2 no longer allows it (RFC 10015).");
    private static readonly Weak OldDhe = new(AlgorithmWeakness.Disallowed, "TLS 1.2 no longer allows this older form of Diffie-Hellman (RFC 10015).");

    private sealed record KeyExchange(string Family, string Class, string[] Components, Weak? Weak = null, string? Unknown = null, string Standing = AlgorithmStanding.NistStandard);

    private static readonly KeyExchange RsaKx = new(RsaTransport, CryptoClass.Classical, ["RSA"], NoForwardSecrecy);
    private static readonly KeyExchange DheKx = new("DHE", CryptoClass.Classical, ["DH"], OldDhe);
    private static readonly KeyExchange EcdheKx = new("ECDHE", CryptoClass.Classical, ["ECDH"]);
    private static readonly KeyExchange FixedDhKx = new("DH with a fixed key", CryptoClass.Classical, ["DH"], NoForwardSecrecy);
    private static readonly KeyExchange FixedEcdhKx = new("ECDH with a fixed key", CryptoClass.Classical, ["ECDH"], new(AlgorithmWeakness.Weak, "It has no forward secrecy: whoever gets the server's key later can read all recorded traffic. RFC 10015 advises against it."));
    private static readonly KeyExchange PskKx = new("Pre-shared key", CryptoClass.Unknown, [], Unknown: "Both sides used a key they already shared, so there was no key exchange to judge. How that key was made is not known.");
    private static readonly KeyExchange NoKx = new("unknown", CryptoClass.Unknown, [], Unknown: "The cipher suite names a key exchange that cannot be judged.");

    /// <summary>By the part of the IANA name before _WITH_.</summary>
    private static readonly Dictionary<string, (KeyExchange Exchange, string? Authentication)> Exchanges = new(StringComparer.Ordinal)
    {
        ["RSA"] = (RsaKx, "RSA"),
        ["DH_RSA"] = (FixedDhKx, "RSA"),
        ["DH_DSS"] = (FixedDhKx, "DSA"),
        ["DHE_RSA"] = (DheKx, "RSA"),
        ["DHE_DSS"] = (DheKx, "DSA"),
        ["DH_ANON"] = (DheKx, null),
        ["ECDH_RSA"] = (FixedEcdhKx, "RSA"),
        ["ECDH_ECDSA"] = (FixedEcdhKx, "ECDSA"),
        ["ECDHE_RSA"] = (EcdheKx, "RSA"),
        ["ECDHE_ECDSA"] = (EcdheKx, "ECDSA"),
        ["ECDH_ANON"] = (EcdheKx, null),
        ["PSK"] = (PskKx, "PSK"),
        // The key exchange is classical in these three. A strong pre-shared key adds protection that COVE cannot see.
        ["RSA_PSK"] = (RsaKx with { Weak = new(AlgorithmWeakness.Weak, "It has no forward secrecy: whoever gets the server's key and the shared key later can read all recorded traffic.") }, "RSA"),
        ["DHE_PSK"] = (DheKx with { Weak = null }, "PSK"),
        ["PSK_DHE"] = (DheKx with { Weak = null }, "PSK"),
        ["ECDHE_PSK"] = (EcdheKx, "PSK"),
        ["SRP_SHA"] = (new("SRP", CryptoClass.Classical, ["DH"], Standing: AlgorithmStanding.NotNist), "PSK"),
        ["SRP_SHA_RSA"] = (new("SRP", CryptoClass.Classical, ["DH"], Standing: AlgorithmStanding.NotNist), "RSA"),
        ["SRP_SHA_DSS"] = (new("SRP", CryptoClass.Classical, ["DH"], Standing: AlgorithmStanding.NotNist), "DSA"),
        ["ECCPWD"] = (new("ECCPWD", CryptoClass.Classical, ["ECDH"], Standing: AlgorithmStanding.NotNist), "PSK"),
        ["GOSTR341112_256"] = (new("GOST R 34.10", CryptoClass.Classical, ["GOST R 34.10"], Standing: AlgorithmStanding.NotNist), "GOST R 34.10"),
    };

    /// <summary>What OpenSSL puts in front of the cipher, longest first where one starts another. A suite with nothing in front uses RSA key transport.</summary>
    private static readonly Dictionary<string, string> OpenSslExchanges = new(StringComparer.Ordinal)
    {
        [""] = "RSA",
        ["ECDHE-ECDSA-"] = "ECDHE_ECDSA",
        ["ECDHE-RSA-"] = "ECDHE_RSA",
        ["ECDHE-PSK-"] = "ECDHE_PSK",
        ["ECDHE-"] = "ECDHE_RSA",
        ["ECDH-RSA-"] = "ECDH_RSA",
        ["ECDH-ECDSA-"] = "ECDH_ECDSA",
        ["AECDH-"] = "ECDH_ANON",
        ["ADH-"] = "DH_ANON",
        ["DHE-RSA-"] = "DHE_RSA",
        ["EDH-RSA-"] = "DHE_RSA",
        ["DHE-DSS-"] = "DHE_DSS",
        ["EDH-DSS-"] = "DHE_DSS",
        ["DHE-PSK-"] = "DHE_PSK",
        ["DH-RSA-"] = "DH_RSA",
        ["DH-DSS-"] = "DH_DSS",
        ["RSA-PSK-"] = "RSA_PSK",
        ["PSK-"] = "PSK",
        ["SRP-RSA-"] = "SRP_SHA_RSA",
        ["SRP-DSS-"] = "SRP_SHA_DSS",
        ["SRP-"] = "SRP_SHA",
    };

    [GeneratedRegex("^(?:TLS|SSL)_(.+?)(?:_EXPORT(?:1024)?)?_WITH_(.+?)(?:_(SHA|SHA256|SHA384|SHA512|MD5|SM3))?$")]
    private static partial Regex IanaSuite();
    [GeneratedRegex("^(?:EXP-)?((?:ECDHE-ECDSA|ECDHE-RSA|ECDHE-PSK|ECDHE|ECDH-RSA|ECDH-ECDSA|AECDH|ADH|DHE-RSA|EDH-RSA|DHE-DSS|EDH-DSS|DHE-PSK|DH-RSA|DH-DSS|RSA-PSK|PSK|SRP-RSA|SRP-DSS|SRP)-)?" +
        "((?:AES|ARIA|CAMELLIA)-?(?:128|256)(?:-GCM|-CCM8?|-CBC)?|CHACHA20-POLY1305|DES-CBC3?|3DES-EDE-CBC|RC4|RC2-CBC|SEED|IDEA-CBC|NULL)(?:-(SHA|SHA256|SHA384|MD5))?$")]
    private static partial Regex OpenSslSuite();

    private sealed record Suite(KeyExchange Exchange, string? Authentication, string Cipher, string? Mac);

    private static Suite? ParseSuite(string name)
    {
        var upper = name.ToUpperInvariant();
        var iana = IanaSuite().Match(upper);
        if (iana.Success)
        {
            var (exchange, authentication) = Exchanges.GetValueOrDefault(iana.Groups[1].Value, (NoKx, null));
            return new(exchange, authentication, iana.Groups[2].Value, iana.Groups[3].Success ? iana.Groups[3].Value : null);
        }
        var openSsl = OpenSslSuite().Match(upper);
        // Every CBC, RC4 and NULL suite ends in its hash. Without one, "RC4" or "AES128" names a cipher and not a suite.
        if (!openSsl.Success || (!openSsl.Groups[3].Success && !openSsl.Groups[2].Value.Contains("CCM", StringComparison.Ordinal) && !openSsl.Groups[1].Success)) return null;
        var known = Exchanges[OpenSslExchanges[openSsl.Groups[1].Value]];
        return new(known.Exchange, known.Authentication, openSsl.Groups[2].Value, openSsl.Groups[3].Success ? openSsl.Groups[3].Value : null);
    }

    /// <summary>
    /// Classifies how a connection agreed its key: by the group that was selected, and when none was reported, by the cipher
    /// suite. Up to TLS 1.2 the suite proves the kind of key exchange, and all of them are classical: the hybrid groups exist
    /// only for TLS 1.3 (RFC 10024). A group that was reported but is not known stays unknown.
    /// </summary>
    public static AlgorithmClass ClassifyKeyExchange(string? name, string? numericId = null, string? cipherSuite = null)
    {
        var group = ClassifyGroup(name, numericId);
        if (group.Classification != CryptoClass.Unknown) return group;
        if (!string.IsNullOrWhiteSpace(name))
            return Bare(name) switch
            {
                "rsa" => Exchanged(name, RsaKx),
                "dhe" or "edh" or "dh" or "ffdhe" or "dhersa" => Exchanged(name, DheKx with { Weak = null }),
                "ecdhe" or "ecdh" or "ecdhersa" or "ecdheecdsa" => Exchanged(name, EcdheKx),
                _ => group,
            };
        if (!string.IsNullOrWhiteSpace(numericId) || string.IsNullOrWhiteSpace(cipherSuite) || ParseSuite(cipherSuite.Trim()) is not { } suite) return group;
        return Exchanged(cipherSuite.Trim(), suite.Exchange);
    }

    private static AlgorithmClass Exchanged(string name, KeyExchange kx) =>
        new(name, null, kx.Family, kx.Class == CryptoClass.Classical ? kx.Family : null, kx.Class, kx.Components, kx.Class == CryptoClass.Classical ? "standard" : "unknown", SuiteSource, kx.Unknown)
        {
            Identity = kx.Class == CryptoClass.Classical ? kx.Family : null,
            Standing = kx.Class == CryptoClass.Classical ? kx.Standing : AlgorithmStanding.Unknown,
            Weakness = kx.Weak?.Level,
            WeaknessReason = kx.Weak?.Reason,
        };

    /// <summary>
    /// Splits a cipher suite into the functions it names. A TLS 1.3 suite says nothing about key establishment or
    /// authentication; callers leave those unconfirmed. An older suite names both, and they follow the first two parts.
    /// </summary>
    public static IReadOnlyList<FunctionClass> ClassifyCipherSuite(string? rawName)
    {
        var name = rawName?.Trim() ?? "";
        if (name.Length == 0)
            return [new(CryptoFunction.DataProtection, Unknown("", "No cipher suite was reported."))];
        (string Cipher, string Hash)? modern = name.ToUpperInvariant() switch
        {
            "TLS_AES_128_GCM_SHA256" => ("AES-128-GCM", "SHA-256"),
            "TLS_AES_256_GCM_SHA384" => ("AES-256-GCM", "SHA-384"),
            "TLS_CHACHA20_POLY1305_SHA256" => ("ChaCha20-Poly1305", "SHA-256"),
            "TLS_AES_128_CCM_SHA256" => ("AES-128-CCM", "SHA-256"),
            "TLS_AES_128_CCM_8_SHA256" => ("AES-128-CCM-8", "SHA-256"),
            _ => null,
        };
        if (modern is { } m)
            return
            [
                new(CryptoFunction.DataProtection, Cipher(name, m.Cipher)! with { ParameterSet = m.Cipher, Components = [m.Cipher], SourceReference = SuiteSource + "; RFC 8446" }),
                new(CryptoFunction.Hash, HashOf(name, m.Hash) with { ParameterSet = m.Hash, Components = [m.Hash] }),
            ];
        var suite = ParseSuite(name);
        var notListed = Unknown(name, "Cipher suite is not in registry version " + Version + "; queued for review.");
        if (suite is null) return [new(CryptoFunction.DataProtection, notListed)];
        // A suite that names no hash uses SHA-256 (RFC 5246, section 5).
        var mac = HashOf(name, suite.Mac ?? "SHA256");
        // The hash protects each message with a secret key here. NIST still allows SHA-1 for that, unlike in a signature
        // (SP 800-131A, section 9). MD5 stays marked.
        if (mac.Family == "SHA-1") mac = mac with { Weakness = null, WeaknessReason = null };
        return
        [
            new(CryptoFunction.DataProtection, Cipher(name, suite.Cipher) ?? notListed),
            new(CryptoFunction.Hash, mac),
            new(CryptoFunction.KeyEstablishment, Exchanged(name, suite.Exchange)),
            new(CryptoFunction.HandshakeAuthentication, suite.Authentication switch
            {
                "PSK" => new AlgorithmClass(name, null, "Pre-shared key", null, CryptoClass.Symmetric, ["Pre-shared key"], "standard", SuiteSource),
                { } signer => ClassifySignature(signer) with { RawName = name, SourceReference = SuiteSource },
                null => Unknown(name, suite.Exchange == NoKx ? "The cipher suite names a way to prove who the server is that cannot be judged." : "This cipher suite does not prove who the server is."),
            }),
        ];
    }
}
