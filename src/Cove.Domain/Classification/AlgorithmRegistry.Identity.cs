using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>One algorithm of a sign-in or domain file, named and judged.</summary>
/// <param name="Name">What a person reads: "RS256", "rsa-sha256", "13 (ECDSAP256SHA256)".</param>
/// <param name="Note">What the registry of names says beside the verdict, such as that a number comes from a draft.</param>
public sealed record IdentityClass(string Function, string Name, AlgorithmClass Algorithm, string? Note = null);

// Signatures outside TLS: the names of sign-in files (JOSE and XML Signature) and the numbers of DNSSEC. Only what a registry lists is
// translated to a name this registry knows. Anything else stays unknown, also when it looks like a name we could guess.
public static partial class AlgorithmRegistry
{
    /// <summary>The day the lists below were read at IANA. See docs/connectors/identity-files.md.</summary>
    public const string IdentityNamesRead = "2026-12-27";

    // https://www.iana.org/assignments/jose/web-signature-encryption-algorithms.csv. ML-DSA: RFC 9964 (Proposed Standard, May 2026).
    private static readonly Dictionary<string, string> JoseSignatures = new(StringComparer.Ordinal)
    {
        ["RS256"] = "rsa_pkcs1_sha256",
        ["RS384"] = "rsa_pkcs1_sha384",
        ["RS512"] = "rsa_pkcs1_sha512",
        ["RS1"] = "rsa_pkcs1_sha1",
        ["PS256"] = "rsa_pss_rsae_sha256",
        ["PS384"] = "rsa_pss_rsae_sha384",
        ["PS512"] = "rsa_pss_rsae_sha512",
        ["ES256"] = "ecdsa_secp256r1_sha256",
        ["ES384"] = "ecdsa_secp384r1_sha384",
        ["ES512"] = "ecdsa_secp521r1_sha512",
        ["ES256K"] = "ecdsa-with-SHA256",
        ["EdDSA"] = "EdDSA",
        ["Ed25519"] = "ed25519",
        ["Ed448"] = "ed448",
        ["ML-DSA-44"] = "ML-DSA-44",
        ["ML-DSA-65"] = "ML-DSA-65",
        ["ML-DSA-87"] = "ML-DSA-87",
        ["HS1"] = "HMAC-SHA1",
        ["HS256"] = "HMAC-SHA256",
        ["HS384"] = "HMAC-SHA384",
        ["HS512"] = "HMAC-SHA512",
    };

    /// <summary>RSA key transport, and the elliptic-curve agreements of ECDH-ES and HPKE.</summary>
    [GeneratedRegex(@"^(?:(?<rsa>RSA1_5|RSA-OAEP(?:-256|-384|-512)?)|(?<ec>ECDH-ES(?:\+A(?:128|192|256)KW)?|HPKE-(?:[0-7]|[012357]-KE)))$")]
    private static partial Regex JosePublicKeyEncryption();
    [GeneratedRegex(@"^(?:A(128|192|256)(?:KW|GCMKW|GCM|CBC-HS(?:256|384|512))|PBES2-HS(?:256\+A(128)|384\+A(192)|512\+A(256))KW)$")]
    private static partial Regex JoseAes();

    // https://www.iana.org/assignments/xml-security-uris: the URIs without "http://www.w3.org/". It lists no ML-DSA and no SLH-DSA.
    [GeneratedRegex(@"^(?:2000/09/xmldsig#(?<n>(?:dsa|rsa|hmac)-sha1)|2001/04/xmldsig-more#(?<n>ecdsa-sha(?:1|224|256|384|512)|rsa-(?:md5|sha224|sha256|sha384|sha512|ripemd160)|hmac-(?:md5|ripemd160|sha224|sha256|sha384|sha512))|2007/05/xmldsig-more#(?<n>ecdsa-(?:ripemd160|whirlpool)|(?:md2|md5|ripemd128|ripemd160|sha1|sha224|sha256|sha384|sha512|sha3-224|sha3-256|sha3-384|sha3-512|whirlpool)-rsa-MGF1|rsa-(?:pss|whirlpool))|2009/xmldsig11#(?<n>dsa-sha256)|2021/04/xmldsig-more#(?<n>ecdsa-sha3-(?:224|256|384|512)|eddsa-(?:ed25519|ed448)(?:ph|ctx)?|xmss(?:mt)?-(?:sha2|shake|shake256)-[0-9]+(?:-[0-9]+)?-(?:192|256|512)))$")]
    private static partial Regex XmlSignature();
    [GeneratedRegex(@"^(?:2000/09/xmldsig#(?<n>sha1)|2001/04/xmldsig-more#(?<n>md5|sha224|sha384)|2001/04/xmlenc#(?<n>sha256|sha512|ripemd160)|2007/05/xmldsig-more#(?<n>sha3-(?:224|256|384|512)))$")]
    private static partial Regex XmlDigest();
    [GeneratedRegex(@"^(?:2001/04/xmlenc#(?<n>(?<rsa>rsa-1_5|rsa-oaep-mgf1p)|(?<dh>dh)|(?<tdes>tripledes-cbc)|(?:kw-)?aes(?<aes>128|192|256)(?:-cbc)?)|2009/xmlenc11#(?<n>(?<rsa>rsa-oaep)|(?<dh>ECDH-ES|dh-es)|aes(?<aes>128|192|256)-gcm|kw-aes-(?<aes>128|192|256)-pad)|2021/04/xmldsig-more#(?<n>(?<dh>x25519|x448)|(?<chacha>chacha20|chacha20poly1305)))$")]
    private static partial Regex XmlEncryption();

    private static Weak Forbidden(string source) => new(AlgorithmWeakness.Disallowed, $"DNSSEC must not sign with this any more ({source}).");
    private static Weak OldDigest(string source) => new(AlgorithmWeakness.Disallowed, $"A DS record must not use this digest any more ({source}).");
    private const string DnssecSource = "IANA DNSSEC algorithm numbers";
    private const string DnssecDraft = "The number is assigned from an Internet-Draft. No post-quantum signature for DNSSEC is an RFC as of December 27, 2026.";

    /// <param name="Mnemonic">As IANA writes it.</param>
    /// <param name="Means">The name this registry has for it. Null: none that is judged.</param>
    private sealed record DnssecNumber(string Mnemonic, string? Means, Weak? Weak = null, string? Note = null);

    // https://www.iana.org/assignments/dns-sec-alg-numbers (last updated 2026-12-03). "MUST NOT" is the column "Use for DNSSEC Signing".
    // 18 and 19 rest on draft-westerbaan-dnssec-mldsa and draft-kaizer-dnsop-ml-dsa-mtl-dnssec, both individual Internet-Drafts.
    private static readonly Dictionary<int, DnssecNumber> DnssecNumbers = new()
    {
        [1] = new("RSAMD5", "md5WithRSAEncryption", Forbidden("IANA registry")),
        [3] = new("DSA", "dsa-with-SHA1", Forbidden("IANA registry")),
        [5] = new("RSASHA1", "sha1WithRSAEncryption", Forbidden("RFC 9905")),
        [6] = new("DSA-NSEC3-SHA1", "dsa-with-SHA1", Forbidden("IANA registry")),
        [7] = new("RSASHA1-NSEC3-SHA1", "sha1WithRSAEncryption", Forbidden("RFC 9905")),
        [8] = new("RSASHA256", "sha256WithRSAEncryption"),
        [10] = new("RSASHA512", "sha512WithRSAEncryption"),
        [12] = new("ECC-GOST", "GOST R 34.10-2001", Forbidden("RFC 9906")),
        [13] = new("ECDSAP256SHA256", "ecdsa_secp256r1_sha256"),
        [14] = new("ECDSAP384SHA384", "ecdsa_secp384r1_sha384"),
        [15] = new("ED25519", "ed25519"),
        [16] = new("ED448", "ed448"),
        [17] = new("SM2SM3", "SM2"),
        [18] = new("MLDSA44", "ML-DSA-44", Note: DnssecDraft),
        [19] = new("MTLMLDSA44", null, Note: DnssecDraft),
        [23] = new("ECC-GOST12", "GOST R 34.10-2012"),
    };

    // https://www.iana.org/assignments/ds-rr-types (last updated 2026-01-13)
    private static readonly Dictionary<int, (string Name, Weak? Weak)> DsDigests = new()
    {
        [1] = ("SHA-1", OldDigest("RFC 9905")),
        [2] = ("SHA-256", null),
        [3] = ("GOST R 34.11-94", OldDigest("RFC 9906")),
        [4] = ("SHA-384", null),
        [5] = ("GOST R 34.11-2012", null),
        [6] = ("SM3", null),
    };

    /// <summary>A DNSSEC algorithm by the mnemonic a zone file may write in place of its number. Null when IANA lists none of that name.</summary>
    public static int? DnssecAlgorithm(string mnemonic) =>
        DnssecNumbers.FirstOrDefault(n => n.Value.Mnemonic.Equals(mnemonic, StringComparison.OrdinalIgnoreCase)) is { Value: not null } found ? found.Key : null;

    /// <summary>
    /// Judges one entry of a sign-in or domain file. It has functions of its own, <see cref="CryptoFunction.IdentitySignature"/> and
    /// <see cref="CryptoFunction.IdentityEncryption"/>, so that it never counts for the key exchange of a system.
    /// </summary>
    public static IdentityClass ClassifyIdentity(string origin, IdentityItem item)
    {
        var function = item.Use switch
        {
            IdentityUse.Digest => CryptoFunction.Hash,
            IdentityUse.ContentEncryption => CryptoFunction.DataProtection,
            IdentityUse.Encryption => CryptoFunction.IdentityEncryption,
            _ => CryptoFunction.IdentitySignature,
        };
        if (item.Kind == IdentityKind.Algorithm || item.KeyAlgorithm is null && item.Algorithm is not null) return Named(origin, function, item);
        var key = item.KeyAlgorithm;
        if (key is null) return new(function, "Not stated", Unknown("", "The file names this key and does not say what kind it is."));
        var name = key + (item.KeyParameters is { } set && !key.Contains(set, StringComparison.OrdinalIgnoreCase) ? " " + set : item.KeyParameters is null && item.KeyBits is { } bits ? " " + bits.ToString(CultureInfo.InvariantCulture) : "");
        var read = ClassifySignature(key, item.KeyBits);
        if (item.Algorithm is null) return new(function, name, read);
        // The key says how strong it is, and the algorithm beside it can still be one that is broken today.
        var stated = Named(origin, function, item).Algorithm;
        return new(function, $"{item.Algorithm}, {name}", read.Weakness is null && stated.Weakness is not null ? read with { Weakness = stated.Weakness, WeaknessReason = stated.WeaknessReason } : read);
    }

    private static IdentityClass Named(string origin, string function, IdentityItem item)
    {
        var value = item.Algorithm!;
        return origin switch
        {
            IdentityOrigin.Dnssec when item.Use == IdentityUse.Digest => DsDigest(value),
            IdentityOrigin.Dnssec => Dnssec(function, value, item.KeyBits),
            IdentityOrigin.Saml => Xml(function, item.Use, value),
            _ => Jose(function, item.Use, value, item.KeyBits),
        };
    }

    private static IdentityClass Jose(string function, string use, string value, int? keyBits)
    {
        if (use is not (IdentityUse.Encryption or IdentityUse.ContentEncryption))
            return new(function, value, value == "none"
                ? Unknown(value, "Not signed. Anyone can write such a token (RFC 7518, section 3.6).") with { Family = "none", Weakness = AlgorithmWeakness.Disallowed, WeaknessReason = "Tokens without a signature are accepted. IANA lists \"none\" as deprecated." }
                : JoseSignatures.TryGetValue(value, out var means) ? Symmetric(means) ?? ClassifySignature(means, keyBits)
                : NotRegistered(value, "JOSE"));
        if (JosePublicKeyEncryption().Match(value) is { Success: true } pk)
            return new(function, value, pk.Groups["rsa"].Success
                ? ClassifySignature("RSA", keyBits) is { Weakness: null } rsa && value == "RSA1_5" ? rsa with { Weakness = AlgorithmWeakness.Weak, WeaknessReason = "IANA lists RSA1_5 as deprecated for new use." } : ClassifySignature("RSA", keyBits)
                : ClassifyDeclared("ECDH", "key-agree").Algorithm);
        if (value == "dir") return new(function, value, Unknown(value, "Both sides use a key they already share. The file does not say which kind."));
        return new(function, value, JoseAes().Match(value) is { Success: true } aes
            ? ClassifyDeclared("AES-" + aes.Groups.Values.Skip(1).First(g => g.Success).Value).Algorithm : NotRegistered(value, "JOSE"));
    }

    private static IdentityClass Xml(string function, string use, string value)
    {
        const string Base = "http://www.w3.org/";
        var path = value.StartsWith(Base, StringComparison.Ordinal) ? value[Base.Length..] : "";
        var match = (use switch { IdentityUse.Digest => XmlDigest(), IdentityUse.Encryption or IdentityUse.ContentEncryption => XmlEncryption(), _ => XmlSignature() }).Match(path);
        if (!match.Success) return new(function, value.Contains('#', StringComparison.Ordinal) ? value[(value.LastIndexOf('#') + 1)..] : value, NotRegistered(value, "XML security"));
        var name = match.Groups["n"].Value;
        if (use == IdentityUse.Digest) return new(function, name, ClassifyDeclared(name, "hash").Algorithm);
        if (use is not (IdentityUse.Encryption or IdentityUse.ContentEncryption)) return new(function, name, Symmetric(name) ?? ClassifySignature(name));
        // One element of the metadata lists both what wraps the key and what encrypts the content.
        return match.Groups["rsa"].Success ? new(CryptoFunction.IdentityEncryption, name, ClassifySignature("RSA"))
            : match.Groups["dh"].Success ? new(CryptoFunction.IdentityEncryption, name, ClassifyDeclared(name.StartsWith("dh", StringComparison.Ordinal) ? "DH" : "ECDH", "key-agree").Algorithm)
            : new(CryptoFunction.DataProtection, name, ClassifyDeclared(match.Groups["tdes"].Success ? "3DES" : match.Groups["chacha"].Success ? "ChaCha20" : "AES-" + match.Groups["aes"].Value).Algorithm);
    }

    private static IdentityClass Dnssec(string function, string value, int? keyBits)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || !DnssecNumbers.TryGetValue(number, out var known))
            return new(function, value, NotRegistered(value, "DNSSEC"));
        var name = $"{value} ({known.Mnemonic})";
        if (known.Means is null) return new(function, name, Unknown(name, "It signs with a scheme that only an Internet-Draft describes. No standard judges it yet."), known.Note);
        var read = ClassifySignature(known.Means, keyBits) with { SourceReference = DnssecSource };
        return new(function, name, known.Weak is { } weak ? read with { Weakness = weak.Level, WeaknessReason = weak.Reason } : read, known.Note);
    }

    private static IdentityClass DsDigest(string value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || !DsDigests.TryGetValue(number, out var known))
            return new(CryptoFunction.Hash, value, NotRegistered(value, "DS digest"));
        var read = HashOf(known.Name, known.Name) with { SourceReference = "IANA DS digest types" };
        return new(CryptoFunction.Hash, $"{value} ({known.Name})", known.Weak is { } weak ? read with { Weakness = weak.Level, WeaknessReason = weak.Reason } : read);
    }

    /// <summary>A shared-key code signs nothing a quantum computer breaks.</summary>
    private static AlgorithmClass? Symmetric(string name) => name.StartsWith("hmac", StringComparison.OrdinalIgnoreCase) ? Keyed(name) : null;

    private static AlgorithmClass NotRegistered(string value, string registry) =>
        Unknown(value, $"The IANA registry for {registry} does not list this name for this use (read on December 27, 2026).");
}
