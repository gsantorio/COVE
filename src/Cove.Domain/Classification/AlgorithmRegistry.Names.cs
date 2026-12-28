using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

// Names that need more than a table row: drafts and broken post-quantum schemes, the OIDs of classical certificate algorithms, the
// chained key exchanges of IKE, ciphers and codes outside TLS, old TLS versions, and what a verdict and a security level are.
public static partial class AlgorithmRegistry
{
    private static Weak Draft(string standard) => new(AlgorithmWeakness.Weak, $"This is a withdrawn draft and does not work with the final standard. Replace it with {standard}.");
    // Properties and not fields: the tables in the other files are filled before the fields of this one.
    private static Weak KyberDraft => Draft("ML-KEM");
    private static Weak DilithiumDraft => Draft("ML-DSA");
    private static Weak SphincsDraft => Draft("SLH-DSA");
    // NIST IR 8545, section 4 (SIKE) and NIST IR 8413, section 4 (Rainbow).
    private static Weak BrokenSike => new(AlgorithmWeakness.Disallowed, "SIKE was broken in 2022, without a quantum computer (NIST IR 8545).");
    private static Weak BrokenRainbow => new(AlgorithmWeakness.Disallowed, "Rainbow is broken: an attack found the private key with one laptop (NIST IR 8413).");
    private static Weak SmallBlock => new(AlgorithmWeakness.Weak, "This cipher works in blocks of 64 bits, so long sessions leak data. The attack is called Sweet32 (CVE-2016-2183).");

    /// <summary>
    /// The class that counts. A post-quantum algorithm that is broken, or a draft that a standard has replaced, is not quantum-safe: it counts
    /// as classical does. Every number and every verdict in one word goes through here.
    /// A connection keeps the answer of the day it arrived: Home, Systems and policies read that one. The cryptographic uses and the register of
    /// protocols ask again with the list of today, so after a change of the list the two can differ for older connections, and both say so.
    /// </summary>
    public static string Verdict(string classification, bool weak) => weak && IsPqSelection(classification) ? CryptoClass.Classical : classification;

    // --- certificate algorithms by OID ---

    // Read on 2026-12-27:
    //   1.2.840.113549.1.1  RFC 4055 and RFC 8017; 1.2.840.10045 RFC 5480 and RFC 5758; 1.2.840.10040.4 RFC 3279; 1.3.101 RFC 8410
    //   2.16.840.1.101.3.4.3 (1-16) https://csrc.nist.gov/projects/computer-security-objects-register/algorithm-registration
    //   1.3.6.1.5.5.7.6 (30-36) https://www.iana.org/assignments/smi-numbers/smi-numbers.xhtml, from RFC 8692 and RFC 9925
    private static readonly Dictionary<string, string> CertificateOids = new(StringComparer.Ordinal)
    {
        ["1.2.840.113549.1.1.1"] = "rsaEncryption",
        ["1.2.840.113549.1.1.4"] = "md5WithRSAEncryption",
        ["1.2.840.113549.1.1.5"] = "sha1WithRSAEncryption",
        ["1.2.840.113549.1.1.10"] = "RSASSA-PSS",
        ["1.2.840.113549.1.1.11"] = "sha256WithRSAEncryption",
        ["1.2.840.113549.1.1.12"] = "sha384WithRSAEncryption",
        ["1.2.840.113549.1.1.13"] = "sha512WithRSAEncryption",
        ["1.2.840.113549.1.1.14"] = "sha224WithRSAEncryption",
        ["1.2.840.10045.2.1"] = "ECDSA",
        ["1.2.840.10045.4.1"] = "ecdsa-with-SHA1",
        ["1.2.840.10045.4.3.1"] = "ecdsa-with-SHA224",
        ["1.2.840.10045.4.3.2"] = "ecdsa-with-SHA256",
        ["1.2.840.10045.4.3.3"] = "ecdsa-with-SHA384",
        ["1.2.840.10045.4.3.4"] = "ecdsa-with-SHA512",
        ["1.2.840.10040.4.1"] = "DSA",
        ["1.2.840.10040.4.3"] = "dsa-with-SHA1",
        ["2.16.840.1.101.3.4.3.1"] = "dsa-with-SHA224",
        ["2.16.840.1.101.3.4.3.2"] = "dsa-with-SHA256",
        ["2.16.840.1.101.3.4.3.3"] = "dsa-with-SHA384",
        ["2.16.840.1.101.3.4.3.4"] = "dsa-with-SHA512",
        ["2.16.840.1.101.3.4.3.5"] = "dsa-with-SHA3-224",
        ["2.16.840.1.101.3.4.3.6"] = "dsa-with-SHA3-256",
        ["2.16.840.1.101.3.4.3.7"] = "dsa-with-SHA3-384",
        ["2.16.840.1.101.3.4.3.8"] = "dsa-with-SHA3-512",
        ["2.16.840.1.101.3.4.3.9"] = "ecdsa-with-SHA3-224",
        ["2.16.840.1.101.3.4.3.10"] = "ecdsa-with-SHA3-256",
        ["2.16.840.1.101.3.4.3.11"] = "ecdsa-with-SHA3-384",
        ["2.16.840.1.101.3.4.3.12"] = "ecdsa-with-SHA3-512",
        ["2.16.840.1.101.3.4.3.13"] = "rsassa-pkcs1-v1-5-with-SHA3-224",
        ["2.16.840.1.101.3.4.3.14"] = "rsassa-pkcs1-v1-5-with-SHA3-256",
        ["2.16.840.1.101.3.4.3.15"] = "rsassa-pkcs1-v1-5-with-SHA3-384",
        ["2.16.840.1.101.3.4.3.16"] = "rsassa-pkcs1-v1-5-with-SHA3-512",
        ["1.3.6.1.5.5.7.6.30"] = "RSASSA-PSS-SHAKE128",
        ["1.3.6.1.5.5.7.6.31"] = "RSASSA-PSS-SHAKE256",
        ["1.3.6.1.5.5.7.6.32"] = "ecdsa-with-SHAKE128",
        ["1.3.6.1.5.5.7.6.33"] = "ecdsa-with-SHAKE256",
        ["1.3.6.1.5.5.7.6.36"] = NotSigned,
        ["1.3.101.110"] = "X25519",
        ["1.3.101.111"] = "X448",
        ["1.3.101.112"] = "Ed25519",
        ["1.3.101.113"] = "Ed448",
    };

    // RFC 5480 (secp), RFC 5639 (brainpool, 1.3.36.3.3.2.8.1.1) and SEC 2 (secp256k1).
    private static readonly Dictionary<string, string> CurveOids = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.3.1.1"] = "P-192",
        ["1.3.132.0.33"] = "P-224",
        ["1.2.840.10045.3.1.7"] = "P-256",
        ["1.3.132.0.34"] = "P-384",
        ["1.3.132.0.35"] = "P-521",
        ["1.3.132.0.10"] = "secp256k1",
        ["1.3.36.3.3.2.8.1.1.5"] = "brainpoolP224r1",
        ["1.3.36.3.3.2.8.1.1.7"] = "brainpoolP256r1",
        ["1.3.36.3.3.2.8.1.1.11"] = "brainpoolP384r1",
        ["1.3.36.3.3.2.8.1.1.13"] = "brainpoolP512r1",
    };

    /// <summary>What a certificate without a signature says (RFC 9925).</summary>
    public const string NotSigned = "Not signed";

    /// <summary>
    /// The one name of a certificate key or signature OID, the same on every platform. An OID that is not listed stays as it is.
    /// </summary>
    public static string CertificateName(string oid) => CertificateOids.TryGetValue(oid, out var name) ? name : SignaturesByName.TryGetValue(oid, out var signature) ? signature.Name
        : GroupsByName.TryGetValue(oid, out var group) ? group.Name : oid;
    /// <summary>The name of a curve OID, or the OID.</summary>
    public static string CurveName(string oid) => CurveOids.GetValueOrDefault(oid, oid);

    /// <summary>An OID as the name it stands for. Any other text stays as it is.</summary>
    private static string Named(string text) => CertificateOids.TryGetValue(text, out var name) || CurveOids.TryGetValue(text, out name) ? name : text;

    // --- key exchange ---

    /// <summary>
    /// The key exchanges of one IKE proposal, as strongSwan writes them: x25519-ke1_mlkem768 (RFC 9370, and
    /// https://docs.strongswan.org/docs/latest/config/proposals.html). All of them go into the key, so one quantum-safe part is enough.
    /// One part that is not known leaves the whole unknown.
    /// </summary>
    private static AlgorithmClass? Chained(string name)
    {
        var parts = ChainMark().Split(name);
        if (parts.Length < 2 || parts.Any(p => p.Length == 0)) return null;
        var read = parts.Select(p => ClassifyGroup(p)).ToList();
        if (read.Exists(r => r.Classification == CryptoClass.Unknown)) return null;
        // The best of the post-quantum parts carries it. Without any, the first part names what is used.
        var best = read.Where(r => IsPqSelection(r.Classification)).OrderBy(r => r.Weakness is null ? 0 : 1).ThenBy(r => r.Standing == AlgorithmStanding.NistStandard ? 0 : 1).FirstOrDefault();
        var classical = read.Find(r => r.Classification == CryptoClass.Classical);
        var kind = best is null ? CryptoClass.Classical : classical is null ? best.Classification : CryptoClass.Hybrid;
        var carries = best ?? read[0];
        return new AlgorithmClass(name, null, best is null || classical is null ? carries.Family : $"Hybrid {classical.Family}+{best.Family}", string.Join(" + ", read.Select(r => r.ParameterSet ?? r.Family)), kind,
            [.. read.SelectMany(r => r.Components).Distinct(StringComparer.Ordinal)], carries.Standardization, "RFC 9370; " + carries.SourceReference)
        { Standing = carries.Standing, Weakness = carries.Weakness, WeaknessReason = carries.WeaknessReason };
    }

    [GeneratedRegex("[-_]ke[1-7]_", RegexOptions.IgnoreCase)]
    private static partial Regex ChainMark();

    /// <summary>Encryption with a public key that rests on the discrete logarithm, which a quantum computer solves (NIST IR 8547).</summary>
    private static AlgorithmClass? PublicKeyEncryption(string name) => PublicKeyScheme().Match(Bare(name)) is not { Success: true } match ? null
        : new AlgorithmClass(name, null, match.Groups[1].Success ? "ElGamal" : "ECIES", name, CryptoClass.Classical, [match.Groups[1].Success ? "ElGamal" : "ECIES"], "not a NIST standard", "NIST IR 8547") { Standing = AlgorithmStanding.NotNist };

    [GeneratedRegex("^(?:(elgamal)|ecies)")]
    private static partial Regex PublicKeyScheme();

    // --- old versions of TLS ---

    /// <summary>
    /// A protocol version is no algorithm, so what it protects with is not known from its name. The old ones are an exception: they are not
    /// allowed today, and the quantum-safe groups exist only in TLS 1.3. Sources: RFC 6176, RFC 7568, RFC 8996.
    /// </summary>
    public static AlgorithmClass ClassifyProtocol(string name)
    {
        var version = ProtocolVersion(name);
        // DTLS 1.0 follows TLS 1.1, and there never was a DTLS 1.1.
        var shown = version == "TLS 1.1" && Bare(name).Contains("dtls", StringComparison.Ordinal) ? "DTLS 1.0" : version;
        var source = version switch { "SSL 2.0" => "RFC 6176", "SSL 3.0" => "RFC 7568", "TLS 1.0" or "TLS 1.1" => "RFC 8996", _ => null };
        return source is null ? Unknown(name, "This names a protocol version, not an algorithm. The algorithms it used are listed on their own lines.")
            : new AlgorithmClass(name, null, "TLS", shown, CryptoClass.Classical, [shown!], "deprecated", source)
            { Standing = AlgorithmStanding.NotNist, Weakness = AlgorithmWeakness.Disallowed, WeaknessReason = $"{shown} is out of date and must not be used ({source})." };
    }

    /// <summary>
    /// The TLS version a program or a file names: "TLSv1", "TLSv1_1", "VersionTLS10", "TLS1_1_VERSION", "SSLv3". DTLS 1.0 is TLS 1.1.
    /// Null when it names none: "SSLv23", "TLS" and "SSL" mean whatever both sides support.
    /// </summary>
    public static string? ProtocolVersion(string name)
    {
        if (ProtocolText().Match(Bare(name)) is not { Success: true } match) return TlsVersion(name, null);
        var (family, digits) = (match.Groups[1].Value, match.Groups[2].Value);
        if (family == "dtls") return digits switch { "1" or "10" => "TLS 1.1", "12" => "TLS 1.2", "13" => "TLS 1.3", _ => null };
        return TlsVersion(family, digits.Length == 1 ? digits + ".0" : $"{digits[0]}.{digits[1]}") is { } version && version.StartsWith("SSL", StringComparison.Ordinal) == (family == "ssl") ? version : null;
    }

    [GeneratedRegex("^(?:version|protocol)?(dtls|tls|ssl)v?([1-3][0-3]?)(?:version|method|client|server)?$")]
    private static partial Regex ProtocolText();

    // --- codes that check a message, and functions that make a key ---

    // KMAC and Poly1305: SP 800-185 and RFC 8439. HKDF: RFC 5869. PBKDF2: RFC 8018. scrypt: RFC 7914. Argon2: RFC 9106.
    [GeneratedRegex("^(HMAC|KMAC|POLY1305|HKDF|PBKDF2|ARGON2|BCRYPT|SCRYPT)")]
    private static partial Regex KeyedName();
    [GeneratedRegex("^HMAC-?(?:WITH-?)?")]
    private static partial Regex HmacPrefix();
    [GeneratedRegex("^(BLAKE2|RIPEMD-?160|SM3(?!\\d)|ASCON-?(?:HASH|XOF|CXOF))")]
    private static partial Regex OtherHashName();

    /// <summary>A quantum computer breaks none of these. An HMAC with an old hash carries the mark of that hash, as in a code review.</summary>
    private static AlgorithmClass? Keyed(string name)
    {
        var upper = name.ToUpperInvariant().Replace('_', '-');
        if (KeyedName().Match(upper) is not { Success: true } match) return null;
        var inner = match.Value == "HMAC" && upper.Length > 5 ? HashOf(name, HmacPrefix().Replace(upper, "")) : null;
        return new AlgorithmClass(name, null, match.Value switch { "POLY1305" => "Poly1305", "ARGON2" => "Argon2", "BCRYPT" => "bcrypt", "SCRYPT" => "scrypt", _ => match.Value }, name, CryptoClass.HashFunction, [name],
            inner?.Weakness is null ? "standard" : "deprecated", "")
        {
            Standing = match.Value is "HMAC" or "KMAC" or "HKDF" or "PBKDF2" ? AlgorithmStanding.NistStandard : AlgorithmStanding.NotNist,
            Weakness = inner?.Weakness,
            WeaknessReason = inner?.Weakness is null ? null : $"This HMAC uses {inner.Family}, which is out of date.",
        };
    }

    // --- how strong, for a list of cryptography ---

    [GeneratedRegex(@"ML-KEM-(512|768|1024)")] private static partial Regex KemSet();
    [GeneratedRegex(@"ML-DSA-(44|65|87)")] private static partial Regex DsaSet();
    [GeneratedRegex(@"SLH-DSA-(?:SHA2|SHAKE)-(128|192|256)")] private static partial Regex SlhSet();
    [GeneratedRegex(@"^AES[-_ ]?(128|192|256)(?!\d)", RegexOptions.IgnoreCase)] private static partial Regex AesSet();
    [GeneratedRegex(@"^LMS[-_]SHA(?:KE|256)[-_]M(24|32)[-_]H\d+$|^XMSS(?:MT)?[-_]SHA(?:2|KE256)[-_][\d/]+[-_](192|256)$", RegexOptions.IgnoreCase)] private static partial Regex HashTreeSet();

    /// <summary>
    /// The security category of NIST IR 8547, tables 3 to 7: 1 to 5, and 0 for an algorithm a quantum computer breaks. Null where the name
    /// gives no parameter set, and for a hybrid, for which NIST lists none.
    /// </summary>
    public static int? SecurityCategory(AlgorithmClass algorithm, int? keyBits = null)
    {
        if (algorithm.Classification == CryptoClass.Classical) return 0;
        if (algorithm.Weakness is not null) return null;
        static int? Size(Regex pattern, string? text) => text is not null && pattern.Match(text) is { Success: true } m ? int.Parse(m.Groups.Values.Skip(1).First(g => g.Success).Value, CultureInfo.InvariantCulture) : null;
        static int? Level(int? bits) => bits switch { 128 => 1, 192 => 3, 256 => 5, _ => null };
        var name = (algorithm.Identity ?? algorithm.RawName).ToUpperInvariant().Replace('_', '-');
        return algorithm switch
        {
            { Classification: CryptoClass.PostQuantum, Family: "ML-KEM" } => Size(KemSet(), algorithm.ParameterSet ?? name) switch { 512 => 1, 768 => 3, 1024 => 5, _ => null },
            { Classification: CryptoClass.PostQuantum, Family: "ML-DSA" } => Size(DsaSet(), name) switch { 44 => 2, 65 => 3, 87 => 5, _ => null },
            { Classification: CryptoClass.PostQuantum, Family: "SLH-DSA" } => Level(Size(SlhSet(), name)),
            { Classification: CryptoClass.PostQuantum, Family: "HSS/LMS" or "XMSS" } => Size(HashTreeSet(), algorithm.RawName) switch { 24 or 192 => 3, 32 or 256 => 5, _ => null },
            { Family: "AES" } => Level(Size(AesSet(), algorithm.RawName) ?? keyBits),
            { Family: "Ascon" } => name.Contains("AEAD128", StringComparison.Ordinal) ? 1 : null,
            _ => null,
        };
    }
}
