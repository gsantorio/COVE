using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

// Signatures and certificate keys: TLS signature schemes, certificate algorithm OIDs, and the names products print.
public static partial class AlgorithmRegistry
{
    private const string IanaSignature = "IANA TLS SignatureScheme registry";
    private const string NistOids = "NIST Computer Security Objects Register";

    private static readonly Weak OldHashSignature = new(AlgorithmWeakness.Disallowed, "It signs over SHA-1 or MD5. NIST does not allow that for new signatures (SP 800-131A), and TLS 1.2 forbids it (RFC 9155).");
    private static readonly Weak SmallRsa = new(AlgorithmWeakness.Disallowed, "RSA keys smaller than 2048 bits are not allowed for new signatures (SP 800-131A).");
    private static readonly Weak OldDsa = new(AlgorithmWeakness.Disallowed, "NIST no longer allows DSA for new signatures (FIPS 186-5).");

    private static Entry Classic(string name, int id, string family, Weak? weak = null, string standing = AlgorithmStanding.NistStandard) =>
        new(name, id, family, name, CryptoClass.Classical, [family], weak is null ? "standard" : "deprecated", IanaSignature, standing, weak);
    private static Entry Pq(string name, string family, int? id, string oid, string source) =>
        new(name, id, family, name, CryptoClass.PostQuantum, [family], "standard", source + "; " + NistOids, Oid: oid);
    private static Entry Composite(int arc, string mldsa, string classical, string rest) =>
        new($"MLDSA{mldsa}-{classical}{rest}", null, "Composite ML-DSA", $"ML-DSA-{mldsa} + {classical}", CryptoClass.Hybrid, ["ML-DSA-" + mldsa, classical], "standard",
            "RFC 10073; NIST FIPS 204", Oid: "1.3.6.1.5.5.7.6." + arc);

    private static Entry SshComposite(string name, string mldsa, string classical) =>
        new(name, null, "Composite ML-DSA", $"ML-DSA-{mldsa} + {classical}", CryptoClass.Hybrid, ["ML-DSA-" + mldsa, classical], "registered, draft specification",
            "IETF draft-ietf-sshm-composite-sigs; IANA SSH Public Key Algorithm Names registry; NIST FIPS 204");

    // Read on 2026-12-24:
    //   Code points     https://www.iana.org/assignments/tls-parameters/tls-signaturescheme.csv (the SLH-DSA ones come from a draft)
    //   ML-DSA, SLH-DSA https://csrc.nist.gov/projects/computer-security-objects-register/algorithm-registration (sigAlgs 17-46)
    //   Composite       https://www.iana.org/assignments/smi-numbers/smi-numbers.xhtml (1.3.6.1.5.5.7.6, 37-54) and RFC 10073
    //   HSS/LMS, XMSS   RFC 9708 and RFC 9802; approved for use by NIST SP 800-208
    private static readonly Entry[] Signatures =
    [
        Classic("rsa_pkcs1_sha1", 0x0201, "RSA", OldHashSignature), Classic("ecdsa_sha1", 0x0203, "ECDSA", OldHashSignature),
        Classic("rsa_pkcs1_sha256", 0x0401, "RSA"), Classic("rsa_pkcs1_sha384", 0x0501, "RSA"), Classic("rsa_pkcs1_sha512", 0x0601, "RSA"),
        Classic("rsa_pkcs1_sha256_legacy", 0x0420, "RSA"), Classic("rsa_pkcs1_sha384_legacy", 0x0520, "RSA"), Classic("rsa_pkcs1_sha512_legacy", 0x0620, "RSA"),
        Classic("ecdsa_secp256r1_sha256", 0x0403, "ECDSA"), Classic("ecdsa_secp384r1_sha384", 0x0503, "ECDSA"), Classic("ecdsa_secp521r1_sha512", 0x0603, "ECDSA"),
        Classic("rsa_pss_rsae_sha256", 0x0804, "RSA"), Classic("rsa_pss_rsae_sha384", 0x0805, "RSA"), Classic("rsa_pss_rsae_sha512", 0x0806, "RSA"),
        Classic("rsa_pss_pss_sha256", 0x0809, "RSA"), Classic("rsa_pss_pss_sha384", 0x080A, "RSA"), Classic("rsa_pss_pss_sha512", 0x080B, "RSA"),
        Classic("ed25519", 0x0807, "EdDSA"), Classic("ed448", 0x0808, "EdDSA"),
        Classic("ecdsa_brainpoolP256r1tls13_sha256", 0x081A, "ECDSA"), Classic("ecdsa_brainpoolP384r1tls13_sha384", 0x081B, "ECDSA"), Classic("ecdsa_brainpoolP512r1tls13_sha512", 0x081C, "ECDSA"),
        Classic("eccsi_sha256", 0x0704, "ECCSI", standing: AlgorithmStanding.NotNist),
        .. new[] { ("iso_ibs1", 0x0705), ("iso_ibs2", 0x0706), ("iso_chinese_ibs", 0x0707) }.Select(s => Classic(s.Item1, s.Item2, "Identity-based signature", standing: AlgorithmStanding.NotNist)),
        .. new[] { ("bign-with-hbelt", 0x0710), ("bign-with-bash384", 0x0711), ("bign-with-bash512", 0x0712) }.Select(s => Classic(s.Item1, s.Item2, "BIGN", standing: AlgorithmStanding.NotNist)),
        Classic("sm2sig_sm3", 0x0708, "SM2", standing: AlgorithmStanding.NotNist),
        .. new[] { "256a", "256b", "256c", "256d", "512a", "512b", "512c" }.Select((s, i) => Classic("gostr34102012_" + s, 0x0709 + i, "GOST R 34.10", standing: AlgorithmStanding.NotNist)),
        .. new[] { "44", "65", "87" }.SelectMany((size, i) => new[]
        {
            Pq("ML-DSA-" + size, "ML-DSA", 0x0904 + i, $"2.16.840.1.101.3.4.3.{17 + i}", "NIST FIPS 204; " + IanaSignature),
            // Signs a hash of the message. It has its own OID because its signatures do not verify as plain ML-DSA.
            Pq($"hash-ml-dsa-{size}-with-sha512", "ML-DSA", null, $"2.16.840.1.101.3.4.3.{32 + i}", "NIST FIPS 204"),
        }),
        .. new[] { "SHA2", "SHAKE" }.SelectMany(hash => new[] { "128s", "128f", "192s", "192f", "256s", "256f" }.Select(size => (hash, size))).SelectMany((s, i) => new[]
        {
            Pq($"SLH-DSA-{s.hash}-{s.size}", "SLH-DSA", 0x0911 + i, $"2.16.840.1.101.3.4.3.{20 + i}", "NIST FIPS 205; " + IanaSignature),
            Pq($"hash-slh-dsa-{s.hash}-{s.size}-with-" + (s.hash == "SHA2" ? s.size.StartsWith("128", StringComparison.Ordinal) ? "sha256" : "sha512" : s.size.StartsWith("128", StringComparison.Ordinal) ? "shake128" : "shake256"),
                "SLH-DSA", null, $"2.16.840.1.101.3.4.3.{35 + i}", "NIST FIPS 205"),
        }),
        Composite(37, "44", "RSA2048", "-PSS-SHA256"), Composite(38, "44", "RSA2048", "-PKCS15-SHA256"), Composite(39, "44", "Ed25519", "-SHA512"), Composite(40, "44", "ECDSA-P256", "-SHA256"),
        Composite(41, "65", "RSA3072", "-PSS-SHA512"), Composite(42, "65", "RSA3072", "-PKCS15-SHA512"), Composite(43, "65", "RSA4096", "-PSS-SHA512"), Composite(44, "65", "RSA4096", "-PKCS15-SHA512"),
        Composite(45, "65", "ECDSA-P256", "-SHA512"), Composite(46, "65", "ECDSA-P384", "-SHA512"), Composite(47, "65", "ECDSA-brainpoolP256r1", "-SHA512"), Composite(48, "65", "Ed25519", "-SHA512"),
        Composite(49, "87", "ECDSA-P384", "-SHA512"), Composite(50, "87", "ECDSA-brainpoolP384r1", "-SHA512"), Composite(51, "87", "Ed448", "-SHAKE256"),
        Composite(52, "87", "RSA3072", "-PSS-SHA512"), Composite(53, "87", "RSA4096", "-PSS-SHA512"), Composite(54, "87", "ECDSA-P521", "-SHA512"),
        // SSH host keys and user keys, read on 2026-12-27: https://www.iana.org/assignments/ssh-parameters/ssh-parameters.xhtml, from
        // draft-ietf-sshm-composite-sigs. OpenSSH 10.6 (October 2026) is the first release with the Ed25519 one switched on.
        SshComposite("ssh-mldsa44-ed25519", "44", "Ed25519"), SshComposite("ssh-mldsa87-p384", "87", "ECDSA-P384"),
        // Stateful hash-based signatures, used for firmware. The parameter set is inside the key, not in the name.
        new("HSS/LMS", null, "HSS/LMS", null, CryptoClass.PostQuantum, ["HSS/LMS"], "standard", "NIST SP 800-208; RFC 9708", Oid: "1.2.840.113549.1.9.16.3.17"),
        new("XMSS", null, "XMSS", null, CryptoClass.PostQuantum, ["XMSS"], "standard", "NIST SP 800-208; RFC 9802", Oid: "1.3.6.1.5.5.7.6.34"),
        new("XMSS^MT", null, "XMSS", null, CryptoClass.PostQuantum, ["XMSS"], "standard", "NIST SP 800-208; RFC 9802", Oid: "1.3.6.1.5.5.7.6.35"),
    ];

    private static readonly Dictionary<string, Entry> SignaturesByName = ByName(Signatures,
        // The SSH names of draft-sfluhrer-ssh-mldsa mean plain ML-DSA. liboqs calls the plain form of SLH-DSA "pure".
        // RFC 9864 gives ES256, ES384 and ES512 of COSE a name that says the curve.
        [("esp256", "ecdsa_secp256r1_sha256"), ("esp384", "ecdsa_secp384r1_sha384"), ("esp512", "ecdsa_secp521r1_sha512"), ("sshmldsa44", "ML-DSA-44"), ("sshmldsa65", "ML-DSA-65"), ("sshmldsa87", "ML-DSA-87"),
            .. new[] { "SHA2", "SHAKE" }.SelectMany(hash => new[] { "128s", "128f", "192s", "192f", "256s", "256f" }.Select(size => ($"slhdsapure{hash.ToLowerInvariant()}{size}", $"SLH-DSA-{hash}-{size}"))),
            ("lms", "HSS/LMS"), ("hss", "HSS/LMS"), ("lmshss", "HSS/LMS"), ("hsslmshashsig", "HSS/LMS"), ("mtshashsig", "HSS/LMS"), ("xmsshashsig", "XMSS"), ("xmssmthashsig", "XMSS^MT")]);
    private static readonly Dictionary<int, Entry> SignaturesById = Signatures.Where(s => s.Id is not null).ToDictionary(s => s.Id!.Value);

    [GeneratedRegex("^id-(alg-)?", RegexOptions.IgnoreCase)]
    private static partial Regex IdPrefix();
    [GeneratedRegex(@"(?<![A-Z])(LMS|HSS|LMOTS)(?![A-Z])")]
    private static partial Regex Lms();
    /// <summary>A hash that is broken for signatures. SHA-1 is not the start of SHA-128 or SHA-160.</summary>
    [GeneratedRegex(@"SHA-?1(?!\d)|MD[245](?!\d)")]
    private static partial Regex OldHash();
    [GeneratedRegex(@"RSA-?(512|768|1024)(?!\d)")]
    private static partial Regex RsaTooSmall();
    /// <summary>id-ecPublicKey is what OpenSSL prints for every elliptic-curve key. EC and ECC are how other tools write it.</summary>
    [GeneratedRegex(@"^(ID-)?(ECPUBLICKEY|ECC?)(?![A-Z])")]
    private static partial Regex EcKey();
    [GeneratedRegex(@"RSA|ECDSA|ED25519|ED448|EDDSA|(?<![A-Z])(NIST)?P-?(256|384|521)(?!\d)|SECP\d|BRAINPOOL")]
    private static partial Regex ClassicalSigner();

    /// <summary>
    /// Classifies a signature or certificate key by its reported name, its TLS code point ("0x0905") or its OID.
    /// Unrecognized names stay unknown with a reason. <paramref name="keyBits"/> is the size of a certificate key when it is
    /// known, because "rsaEncryption" alone does not show that a key is too small.
    /// </summary>
    public static AlgorithmClass ClassifySignature(string? rawName, int? keyBits = null)
    {
        var name = rawName?.Trim() ?? "";
        if (name.Length == 0)
            return Unknown("", "No signature or key family was reported for this observation.");
        if (IsHex(name))
            return TryParseId(name, out var id) && SignaturesById.TryGetValue(id, out var scheme) ? Known(scheme, name, null) : NotListed(name);
        if (CertificateOids.TryGetValue(name, out var meant)) return ClassifySignature(meant, keyBits) with { RawName = name };
        if (Bare(IdPrefix().Replace(name, "")) is "unsigned" or "notsigned")
            return Unknown(name, "Not signed. The certificate itself says that it has no signature (RFC 9925).") with { Family = "none", SourceReference = "RFC 9925", Identity = NotSigned };
        // SSH software puts its own name behind an @.
        if (SignaturesByName.TryGetValue(Bare(IdPrefix().Replace(name, "")), out var hit) || SignaturesByName.TryGetValue(Bare(name.Split('@')[0]), out hit)) return Known(hit, name, null);

        // Names come in the TLS form (rsa_pss_rsae_sha256), the certificate form (sha256WithRSAEncryption, ecdsa-with-SHA384)
        // and plain (RSA). The family is the same wherever it sits in the name. The post-quantum families come first:
        // "ML-DSA" and "FN-DSA" both contain "DSA".
        var upper = name.ToUpperInvariant().Replace('_', '-');
        bool Has(string family) => upper.Contains(family, StringComparison.Ordinal);
        (string Family, string Std, string Standing, string Ref, Weak? Weak)? pq =
            Has("ML-DSA") || Has("MLDSA") ? ("ML-DSA", "standard", AlgorithmStanding.NistStandard, "NIST FIPS 204", null) :
            Has("SLH-DSA") || Has("SLHDSA") ? ("SLH-DSA", "standard", AlgorithmStanding.NistStandard, "NIST FIPS 205", null) :
            // FIPS 206 is "in development": https://csrc.nist.gov/projects/post-quantum-cryptography/post-quantum-cryptography-standardization, read on 2026-12-24.
            Has("FN-DSA") || Has("FNDSA") || Has("FALCON") ? ("FN-DSA", "standard pending", AlgorithmStanding.NistPending, "NIST FIPS 206 (in development)", null) :
            Has("DILITHIUM") ? ("Dilithium (draft)", "obsolete draft", AlgorithmStanding.ObsoleteDraft, "Replaced by NIST FIPS 204", DilithiumDraft) :
            Has("SPHINCS") ? ("SPHINCS+ (draft)", "obsolete draft", AlgorithmStanding.ObsoleteDraft, "Replaced by NIST FIPS 205", SphincsDraft) :
            Has("RAINBOW") ? ("Rainbow", "broken", AlgorithmStanding.NotNist, "NIST IR 8413", BrokenRainbow) :
            Has("XMSS") ? ("XMSS", "standard", AlgorithmStanding.NistStandard, "NIST SP 800-208", null) :
            Lms().IsMatch(upper) ? ("HSS/LMS", "standard", AlgorithmStanding.NistStandard, "NIST SP 800-208", null) : null;
        if (pq is { } p)
            return ClassicalSigner().Match(upper) is { Success: true } classical
                ? new AlgorithmClass(name, null, "Composite " + p.Family, name, CryptoClass.Hybrid, [p.Family, classical.Value], p.Std, p.Ref) { Standing = p.Standing, Weakness = p.Weak?.Level, WeaknessReason = p.Weak?.Reason }
                : new AlgorithmClass(name, null, p.Family, name, CryptoClass.PostQuantum, [p.Family], p.Std, p.Ref) { Standing = p.Standing, Weakness = p.Weak?.Level, WeaknessReason = p.Weak?.Reason };

        // A certificate can hold a key-exchange key (ML-KEM), and the name of a composite one also has RSA in it.
        var exchange = ClassifyGroup(name) with { NumericId = null };
        if (IsPqSelection(exchange.Classification)) return exchange;
        var family = Has("ECDSA") ? "ECDSA" : Has("RSA") ? "RSA" : Has("ED25519") || Has("ED448") || Has("EDDSA") ? "EdDSA" : Has("DSA") || Has("DSS") ? "DSA"
            : EcKey().IsMatch(upper) ? "EC" : Has("GOST") ? "GOST R 34.10" : Has("SM2") ? "SM2" : null;
        if (family is not null)
        {
            var weak = OldHash().IsMatch(upper) ? OldHashSignature : family == "DSA" ? OldDsa : RsaTooSmall().IsMatch(upper) || (family == "RSA" && keyBits < 2048) ? SmallRsa
                : family is "EC" or "ECDSA" && keyBits < 224 ? SmallCurve : null;
            return new AlgorithmClass(name, null, family, name, CryptoClass.Classical, [family], weak is null ? "standard" : "deprecated", IanaSignature)
            { Standing = family is "GOST R 34.10" or "SM2" ? AlgorithmStanding.NotNist : AlgorithmStanding.NistStandard, Weakness = weak?.Level, WeaknessReason = weak?.Reason };
        }
        // A certificate key can also be named by its curve (prime256v1).
        return exchange.Classification != CryptoClass.Unknown ? exchange : NotListed(name);
    }

    private static AlgorithmClass NotListed(string name) => Unknown(name, "Signature identifier is not in registry version " + Version + "; queued for review.");

    /// <summary>True when two names, code points or OIDs mean the same signature algorithm or the same key-establishment group.</summary>
    public static bool IsSameAlgorithm(string function, string? a, string? b)
    {
        AlgorithmClass Read(string? name) => function == CryptoFunction.KeyEstablishment ? ClassifyKeyExchange(name) : ClassifySignature(name);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || (Read(a).Identity is { } identity && identity == Read(b).Identity);
    }
}
