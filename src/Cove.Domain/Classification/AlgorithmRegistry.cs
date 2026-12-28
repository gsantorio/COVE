using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>
/// Where an algorithm stands with NIST. For a hybrid this speaks of its post-quantum part, because that is the part
/// that has to hold against a quantum computer.
/// </summary>
public static class AlgorithmStanding
{
    /// <summary>Specified or approved in a NIST standard or recommendation that is in force.</summary>
    public const string NistStandard = "nistStandard";
    /// <summary>Chosen by NIST, but the standard is not published yet.</summary>
    public const string NistPending = "nistPending";
    /// <summary>Not a current NIST standard. Another body may have standardized it, such as the IETF.</summary>
    public const string NotNist = "notNistStandard";
    /// <summary>An early draft that a finished standard has replaced.</summary>
    public const string ObsoleteDraft = "obsoleteDraft";
    public const string Unknown = "unknown";
    public static readonly IReadOnlyList<string> All = [NistStandard, NistPending, NotNist, ObsoleteDraft, Unknown];
}

/// <summary>Whether an algorithm is a problem today, before any quantum computer exists. Null means no known problem.</summary>
public static class AlgorithmWeakness
{
    /// <summary>Should be replaced, but a rule still allows it for some uses. Also a draft that a finished standard has replaced.</summary>
    public const string Weak = "weak";
    /// <summary>NIST or the IETF says it must not be used for new protection.</summary>
    public const string Disallowed = "disallowed";
    public static readonly IReadOnlyList<string> All = [Weak, Disallowed];
}

/// <summary>One classified algorithm use. Raw names and numeric IDs are preserved next to the normalized family.</summary>
public sealed record AlgorithmClass(
    string RawName, string? NumericId, string Family, string? ParameterSet, string Classification,
    IReadOnlyList<string> Components, string Standardization, string SourceReference, string? UnknownReason = null)
{
    /// <summary>
    /// The registry's one name for this exact algorithm, whatever spelling, code point or OID was reported. Two uses with
    /// the same identity are the same algorithm. Null when only the family was recognized.
    /// </summary>
    public string? Identity { get; init; }
    /// <summary>One of <see cref="AlgorithmStanding"/>.</summary>
    public string Standing { get; init; } = AlgorithmStanding.Unknown;
    /// <summary>One of <see cref="AlgorithmWeakness"/>, or null.</summary>
    public string? Weakness { get; init; }
    /// <summary>One sentence for the reader, when <see cref="Weakness"/> is set.</summary>
    public string? WeaknessReason { get; init; }
    /// <summary>The last year NIST allows it, when it is allowed today and an end is set. It is not weak today.</summary>
    public int? AllowedUntil { get; init; }
}

/// <summary>
/// Deterministic, versioned registry of cryptographic names. This file holds key-establishment groups. Signatures, TLS
/// cipher suites, and ciphers with hashes and declared (BOM) names are in the files beside it.
/// </summary>
public static partial class AlgorithmRegistry
{
    public const string Version = "2026.12-g7";
    private const string Iana = "IANA TLS Supported Groups registry";
    private const string IanaSsh = "IANA SSH Key Exchange Method Names registry";
    private const string IanaIke = "IANA IKEv2 Key Exchange Method Transform IDs registry";
    private const string Fips203 = "NIST FIPS 203; ";
    private const string SshMlKem = Fips203 + "RFC 10042; " + IanaSsh;

    private sealed record Weak(string Level, string Reason);

    private static readonly Weak SmallDh = new(AlgorithmWeakness.Disallowed, "This Diffie-Hellman group is smaller than 2048 bits. NIST does not allow it (SP 800-131A).");
    private static readonly Weak SmallCurve = new(AlgorithmWeakness.Disallowed, "This curve is smaller than 224 bits. NIST does not allow it (SP 800-131A).");
    private static readonly Weak Sha1Exchange = new(AlgorithmWeakness.Weak, "This key exchange uses SHA-1. NIST will end all use of SHA-1 by the end of 2030.");
    private static readonly Weak OldGroup = new(AlgorithmWeakness.Weak, "The IETF advises against this group (RFC 8247).");

    private sealed record Entry(string Name, int? Id, string Family, string? Params, string Class, string[] Components, string Std, string Ref,
        string Standing = AlgorithmStanding.NistStandard, Weak? Weak = null, string? Oid = null);

    private static Entry Ec(string name, int? id, string? set = null, string? component = null, string? source = null, string standing = AlgorithmStanding.NistStandard, Weak? weak = null) =>
        new(name, id, "ECDH", set ?? name, CryptoClass.Classical, [component ?? "ECDH-" + (set ?? name)], "standard", source ?? Iana, standing, weak);
    private static Entry Dh(string name, int? id, string set, string component, string source, Weak? weak = null, string std = "standard") =>
        new(name, id, "DH", set, CryptoClass.Classical, [component], std, source, weak == SmallDh ? AlgorithmStanding.NotNist : AlgorithmStanding.NistStandard, weak);
    private static Entry MlKem(string name, int? id, string size, string source, string std = "standard", string? oid = null) =>
        new(name, id, "ML-KEM", "ML-KEM-" + size, CryptoClass.PostQuantum, ["ML-KEM-" + size], std, Fips203 + source, Oid: oid);
    private static Entry HybridKem(string name, int? id, string classical, string component, string size, string source, string std = "registered") =>
        new(name, id, "Hybrid ECDH+ML-KEM", $"{classical} + ML-KEM-{size}", CryptoClass.Hybrid, [component, "ML-KEM-" + size], std, source);

    private static Entry CompositeKem(int arc, string size, string classical) =>
        new($"MLKEM{size}-{classical}-SHA3-256", null, $"Hybrid {(classical.StartsWith("RSA", StringComparison.Ordinal) ? "RSA" : "ECDH")}+ML-KEM", $"{classical} + ML-KEM-{size}", CryptoClass.Hybrid, [classical, "ML-KEM-" + size],
            "standard", Fips203 + "IETF draft-ietf-lamps-pq-composite-kem-23", Oid: "1.3.6.1.5.5.7.6." + arc);

    // Read on 2026-12-24:
    //   TLS  https://www.iana.org/assignments/tls-parameters/tls-parameters-8.csv
    //   SSH  https://www.iana.org/assignments/ssh-parameters/ssh-parameters-16.csv
    //   IKE  https://www.iana.org/assignments/ikev2-parameters/ikev2-parameters-8.csv, with the short names (modp2048, ecp256)
    //        of https://docs.strongswan.org/docs/latest/config/proposals.html
    //   OIDs https://csrc.nist.gov/projects/computer-security-objects-register/algorithm-registration
    // Which classical curves and groups NIST allows: SP 800-56A Rev. 3, Appendix D. X25519, X448 and brainpool are not there.
    private static readonly Entry[] Groups =
    [
        Ec("secp256r1", 0x0017, "P-256", "ECDH-P256"),
        Ec("secp384r1", 0x0018, "P-384", "ECDH-P384"),
        Ec("secp521r1", 0x0019, "P-521", "ECDH-P521"),
        Ec("x25519", 0x001D, "X25519", "X25519", standing: AlgorithmStanding.NotNist),
        Ec("x448", 0x001E, "X448", "X448", standing: AlgorithmStanding.NotNist),
        Ec("secp224r1", 0x0015, "P-224", "ECDH-P224"),
        .. new[] { ("sect233k1", 6), ("sect233r1", 7), ("sect283k1", 9), ("sect283r1", 10), ("sect409k1", 11), ("sect409r1", 12), ("sect571k1", 13), ("sect571r1", 14) }
            .Select(c => Ec(c.Item1, c.Item2)),
        .. new[] { ("sect163k1", 1), ("sect163r1", 2), ("sect163r2", 3), ("sect193r1", 4), ("sect193r2", 5), ("secp160k1", 15), ("secp160r1", 16), ("secp160r2", 17), ("secp192k1", 18), ("secp192r1", 19) }
            .Select(c => Ec(c.Item1, c.Item2, standing: AlgorithmStanding.NotNist, weak: SmallCurve)),
        .. new[]
            {
                ("sect239k1", 8), ("secp224k1", 20), ("secp256k1", 22), ("brainpoolP256r1", 26), ("brainpoolP384r1", 27), ("brainpoolP512r1", 28),
                ("brainpoolP256r1tls13", 31), ("brainpoolP384r1tls13", 32), ("brainpoolP512r1tls13", 33), ("GC256A", 34), ("GC256B", 35), ("GC256C", 36), ("GC256D", 37),
                ("GC512A", 38), ("GC512B", 39), ("GC512C", 40), ("curveSM2", 41), ("bign-curve256v1", 42), ("bign-curve384v1", 43), ("bign-curve512v1", 44),
            }
            .Select(c => Ec(c.Item1, c.Item2, standing: AlgorithmStanding.NotNist)),
        .. new[] { ("ffdhe2048", 0x0100), ("ffdhe3072", 0x0101), ("ffdhe4096", 0x0102), ("ffdhe6144", 0x0103), ("ffdhe8192", 0x0104) }
            .Select(g => Dh(g.Item1, g.Item2, g.Item1, "FFDHE-" + g.Item1[5..], Iana)),
        .. new[] { ("arbitrary_explicit_prime_curves", 0xFF01), ("arbitrary_explicit_char2_curves", 0xFF02) }
            .Select(c => Ec(c.Item1, c.Item2, standing: AlgorithmStanding.NotNist)),
        MlKem("MLKEM512", 0x0200, "512", Iana, oid: "2.16.840.1.101.3.4.4.1"),
        MlKem("MLKEM768", 0x0201, "768", Iana, oid: "2.16.840.1.101.3.4.4.2"),
        MlKem("MLKEM1024", 0x0202, "1024", Iana, oid: "2.16.840.1.101.3.4.4.3"),
        HybridKem("SecP256r1MLKEM512", 0x11E9, "P-256", "ECDH-P256", "512", Iana, "registered, draft specification"),
        HybridKem("MLKEM512X25519", 0x11EA, "X25519", "X25519", "512", Iana, "registered, draft specification"),
        HybridKem("SecP256r1MLKEM768", 0x11EB, "P-256", "ECDH-P256", "768", Iana),
        HybridKem("X25519MLKEM768", 0x11EC, "X25519", "X25519", "768", Iana),
        HybridKem("SecP384r1MLKEM1024", 0x11ED, "P-384", "ECDH-P384", "1024", Iana),
        HybridKem("curveSM2MLKEM768", 0x11EE, "curveSM2", "ECDH-curveSM2", "768", Iana, "registered, draft specification"),
        HybridKem("MLKEM1024X448", 0x11EF, "X448", "X448", "1024", Iana, "registered, draft specification"),
        HybridKem("SecP384r1MLKEM768", 0x11F0, "P-384", "ECDH-P384", "768", Iana, "registered, draft specification"),
        new("X25519Kyber768Draft00", 0x6399, "Hybrid ECDH+Kyber (draft)", "X25519 + Kyber768 draft", CryptoClass.Hybrid, ["X25519", "Kyber-768-draft"], "obsolete draft", Iana, AlgorithmStanding.ObsoleteDraft, KyberDraft),
        new("SecP256r1Kyber768Draft00", 0x639A, "Hybrid ECDH+Kyber (draft)", "P-256 + Kyber768 draft", CryptoClass.Hybrid, ["ECDH-P256", "Kyber-768-draft"], "obsolete draft", Iana, AlgorithmStanding.ObsoleteDraft, KyberDraft),
        // Read on 2026-12-27: https://www.iana.org/assignments/smi-numbers/smi-numbers.xhtml (1.3.6.1.5.5.7.6, 55-66). Approved as an RFC, not yet numbered.
        CompositeKem(55, "768", "RSA2048"), CompositeKem(56, "768", "RSA3072"), CompositeKem(57, "768", "RSA4096"), CompositeKem(58, "768", "X25519"),
        CompositeKem(59, "768", "ECDH-P256"), CompositeKem(60, "768", "ECDH-P384"), CompositeKem(61, "768", "ECDH-brainpoolP256r1"), CompositeKem(62, "1024", "RSA3072"),
        CompositeKem(63, "1024", "ECDH-P384"), CompositeKem(64, "1024", "ECDH-brainpoolP384r1"), CompositeKem(65, "1024", "X448"), CompositeKem(66, "1024", "ECDH-P521"),
        // No code point: https://datatracker.ietf.org/doc/draft-connolly-cfrg-xwing-kem/ (X25519 with ML-KEM-768).
        HybridKem("X-Wing", null, "X25519", "X25519", "768", Fips203 + "IETF draft-connolly-cfrg-xwing-kem", "draft specification"),
        // SSH key exchange methods. They have names only, no numbers.
        HybridKem("mlkem768x25519-sha256", null, "X25519", "X25519", "768", SshMlKem),
        HybridKem("mlkem768nistp256-sha256", null, "P-256", "ECDH-P256", "768", SshMlKem),
        HybridKem("mlkem1024nistp384-sha384", null, "P-384", "ECDH-P384", "1024", SshMlKem),
        MlKem("mlkem512-sha256", null, "512", IanaSsh, "registered, draft specification"),
        MlKem("mlkem768-sha256", null, "768", IanaSsh, "registered, draft specification"),
        MlKem("mlkem1024-sha384", null, "1024", IanaSsh, "registered, draft specification"),
        // Streamlined NTRU Prime is post-quantum by design. NIST dropped it from its selection (IR 8413).
        new("sntrup761x25519-sha512", null, "Hybrid ECDH+NTRU Prime", "X25519 + sntrup761", CryptoClass.Hybrid, ["X25519", "sntrup761"], "registered, not a NIST standard", "RFC 9941; " + IanaSsh, AlgorithmStanding.NotNist),
        Ec("curve25519-sha256", null, "X25519", "X25519", IanaSsh, AlgorithmStanding.NotNist),
        Ec("curve448-sha512", null, "X448", "X448", IanaSsh, AlgorithmStanding.NotNist),
        Ec("ecdh-sha2-nistp256", null, "P-256", "ECDH-P256", IanaSsh),
        Ec("ecdh-sha2-nistp384", null, "P-384", "ECDH-P384", IanaSsh),
        Ec("ecdh-sha2-nistp521", null, "P-521", "ECDH-P521", IanaSsh),
        new("ecmqv-sha2", null, "ECMQV", "negotiated curve", CryptoClass.Classical, ["ECMQV"], "standard", "RFC 5656; " + IanaSsh, AlgorithmStanding.NotNist),
        Dh("diffie-hellman-group-exchange-sha256", null, "negotiated group", "DH", IanaSsh),
        Dh("diffie-hellman-group-exchange-sha1", null, "negotiated group, SHA-1", "DH", IanaSsh, Sha1Exchange, "deprecated"),
        Dh("diffie-hellman-group1-sha1", null, "1024-bit group, SHA-1", "DH-1024", IanaSsh, SmallDh, "deprecated"),
        Dh("diffie-hellman-group14-sha1", null, "2048-bit group, SHA-1", "DH-2048", IanaSsh, Sha1Exchange, "deprecated"),
        Dh("diffie-hellman-group14-sha256", null, "2048-bit group", "DH-2048", IanaSsh),
        Dh("diffie-hellman-group15-sha512", null, "3072-bit group", "DH-3072", IanaSsh),
        Dh("diffie-hellman-group16-sha512", null, "4096-bit group", "DH-4096", IanaSsh),
        Dh("diffie-hellman-group17-sha512", null, "6144-bit group", "DH-6144", IanaSsh),
        Dh("diffie-hellman-group18-sha512", null, "8192-bit group", "DH-8192", IanaSsh),
        new("rsa1024-sha1", null, RsaTransport, "1024-bit key, SHA-1", CryptoClass.Classical, ["RSA-1024"], "deprecated", IanaSsh, AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "RSA keys smaller than 2048 bits are not allowed (SP 800-131A).")),
        new("rsa2048-sha256", null, RsaTransport, "2048-bit key", CryptoClass.Classical, ["RSA-2048"], "standard", IanaSsh, AlgorithmStanding.NotNist),
        // IKE (IPsec). Its numbers are not TLS numbers, so they are reachable by "group14" and never as a numeric ID.
        .. new[] { (768, SmallDh), (1024, SmallDh), (1536, SmallDh), (2048, null), (3072, null), (4096, null), (6144, null), (8192, (Weak?)null) }
            .Select(g => Dh("modp" + g.Item1, null, g.Item1 + "-bit group", "DH-" + g.Item1, IanaIke, g.Item2, g.Item2 is null ? "standard" : "deprecated")),
        Dh("modp1024s160", null, "1024-bit group", "DH-1024", IanaIke, SmallDh, "deprecated"),
        Dh("modp2048s224", null, "2048-bit group", "DH-2048", IanaIke, OldGroup),
        Dh("modp2048s256", null, "2048-bit group", "DH-2048", IanaIke, OldGroup),
        Ec("brainpoolP224r1", null, source: IanaIke, standing: AlgorithmStanding.NotNist),
        Ec("GOST3410_2012_256", null, source: IanaIke, standing: AlgorithmStanding.NotNist),
        Ec("GOST3410_2012_512", null, source: IanaIke, standing: AlgorithmStanding.NotNist),
    ];

    private static readonly Dictionary<int, string> IkeGroups = new()
    {
        [1] = "modp768",
        [2] = "modp1024",
        [5] = "modp1536",
        [14] = "modp2048",
        [15] = "modp3072",
        [16] = "modp4096",
        [17] = "modp6144",
        [18] = "modp8192",
        [19] = "secp256r1",
        [20] = "secp384r1",
        [21] = "secp521r1",
        [22] = "modp1024s160",
        [23] = "modp2048s224",
        [24] = "modp2048s256",
        [25] = "secp192r1",
        [26] = "secp224r1",
        [27] = "brainpoolP224r1",
        [28] = "brainpoolP256r1",
        [29] = "brainpoolP384r1",
        [30] = "brainpoolP512r1",
        [31] = "x25519",
        [32] = "x448",
        [33] = "GOST3410_2012_256",
        [34] = "GOST3410_2012_512",
        [35] = "MLKEM512",
        [36] = "MLKEM768",
        [37] = "MLKEM1024",
    };

    /// <summary>Other spellings, by <see cref="Bare"/>. A spelling that differs only in case and punctuation needs no line here.</summary>
    private static readonly (string Alias, string Name)[] GroupAliases =
    [
        ("p192", "secp192r1"), ("p224", "secp224r1"), ("p256", "secp256r1"), ("p384", "secp384r1"), ("p521", "secp521r1"),
        ("prime192v1", "secp192r1"), ("prime256v1", "secp256r1"), ("nistp256", "secp256r1"), ("nistp384", "secp384r1"), ("nistp521", "secp521r1"),
        ("ecp192", "secp192r1"), ("ecp224", "secp224r1"), ("ecp256", "secp256r1"), ("ecp384", "secp384r1"), ("ecp521", "secp521r1"),
        ("ecp224bp", "brainpoolP224r1"), ("ecp256bp", "brainpoolP256r1"), ("ecp384bp", "brainpoolP384r1"), ("ecp512bp", "brainpoolP512r1"),
        ("curve25519", "x25519"), ("curve448", "x448"),
        // Read on 2026-12-27: the names swanctl prints and takes, https://github.com/strongswan/strongswan (src/libstrongswan/crypto/key_exchange.c).
        ("modp1024160", "modp1024s160"), ("modp2048224", "modp2048s224"), ("modp2048256", "modp2048s256"),
        ("gost3410256", "GOST3410_2012_256"), ("gost3410512", "GOST3410_2012_512"), ("gost256", "GOST3410_2012_256"), ("gost512", "GOST3410_2012_512"),
        ("x25519kyber768", "X25519Kyber768Draft00"),
    ];

    private static readonly Dictionary<string, Entry> GroupsByName = ByName(Groups, GroupAliases);
    private static readonly Dictionary<int, Entry> GroupsById = Groups.Where(g => g.Id is not null).ToDictionary(g => g.Id!.Value);

    private static Dictionary<string, Entry> ByName(Entry[] entries, (string Alias, string Name)[] aliases)
    {
        var names = entries.ToDictionary(e => Bare(e.Name), StringComparer.Ordinal);
        foreach (var entry in entries.Where(e => e.Oid is not null)) names.Add(entry.Oid!, entry);
        foreach (var (alias, name) in aliases) names.Add(alias, names[Bare(name)]);
        return names;
    }

    /// <summary>The spelling without case and punctuation. An OID keeps its dots.</summary>
    private static string Bare(string name) => Oid().IsMatch(name) ? name : new([.. name.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);

    [GeneratedRegex(@"^\d+(\.\d+){3,}$")]
    private static partial Regex Oid();
    [GeneratedRegex(@"^(ike|dh|modp|diffiehellman)?group(\d{1,2})$")]
    private static partial Regex IkeGroup();

    // Names no registry lists, as test builds, older SSH servers and bills of materials write them: a post-quantum part, or a
    // classical part and a post-quantum part, and nothing else that is not understood. One unknown piece leaves the name unknown.
    [GeneratedRegex(@"^(?:(?<pq>mlkem(?:512|768|1024)?|kyber(?:512|768|1024)?|hqc(?:128|192|256|1|3|5)?|(?:e)?frodo(?:kem)?(?:640|976|1344)?|sntrup\d*|(?:streamlined)?ntruprime|(?:classic)?mceliece\d*f?|bike(?:l?[135])?|ntru(?:hps\d*|hrss\d*)?|sikep?(?:434|503|610|751)?)|(?<classical>x25519|curve25519|x448|curve448|secp(?:256|384|521)r1|nistp(?:256|384|521)|p(?:256|384|521)|brainpoolp(?:256|384|512)r1|ecdhe?|rsa(?:2048|3072|4096)?)|id|alg|sha(?:2|3)?(?:256|384|512)|aes|shake|draft\d*|r3|d00)+$")]
    private static partial Regex KemParts();

    /// <summary>Classifies a selected or offered key-establishment group by name and/or numeric ID.</summary>
    public static AlgorithmClass ClassifyGroup(string? rawName, string? numericId = null)
    {
        var name = rawName?.Trim();
        var hit = string.IsNullOrEmpty(name) ? null : GroupByName(Named(name));
        if (hit is null && TryParseId(numericId, out var id)) hit = GroupsById.GetValueOrDefault(id);
        if (hit is not null) return Known(hit, name, numericId);
        if (!string.IsNullOrEmpty(name) && (FromParts(name) ?? Chained(name) ?? Gss(name) ?? PublicKeyEncryption(name) ?? SizedDh(name)) is { } read) return read with { NumericId = numericId };
        var reason = string.IsNullOrEmpty(name) && string.IsNullOrEmpty(numericId)
            ? "No key exchange method was reported for this connection."
            : "Group identifier is not in registry version " + Version + "; queued for review.";
        return new AlgorithmClass(name ?? "", numericId, "unknown", null, CryptoClass.Unknown, [], "unknown", "", reason);
    }

    /// <summary>
    /// The one rule for "is this key exchange post-quantum?", by group, method or key exchange name and/or TLS code point.
    /// True for pure post-quantum and for hybrid. It is also true for the obsolete Kyber drafts and for sntrup761, which are
    /// post-quantum but not NIST standards: read <see cref="AlgorithmClass.Standing"/> to tell those apart. Whether it counts as quantum-safe is
    /// <see cref="Verdict"/>.
    /// </summary>
    public static bool IsPostQuantumKeyExchange(string? name, string? numericId = null) => IsPqSelection(ClassifyKeyExchange(name, numericId).Classification);

    private static AlgorithmClass Known(Entry hit, string? name, string? numericId) =>
        new(string.IsNullOrEmpty(name) ? hit.Name : name, hit.Id is { } v ? "0x" + v.ToString("X4", CultureInfo.InvariantCulture) : numericId, hit.Family, hit.Params,
            hit.Class, hit.Components, hit.Std, hit.Ref)
        { Identity = hit.Name, Standing = hit.Standing, Weakness = hit.Weak?.Level, WeaknessReason = hit.Weak?.Reason };

    private static Entry? GroupByName(string name)
    {
        if (IsHex(name)) return TryParseId(name, out var id) ? GroupsById.GetValueOrDefault(id) : null;
        // SSH software puts its own name behind an @ while a method is not registered yet.
        var bare = Bare(name.Split('@')[0]);
        return GroupsByName.TryGetValue(bare, out var hit) || GroupsByName.TryGetValue(Bare(IdPrefix().Replace(name, "")), out hit) ? hit
            : IkeGroup().Match(bare) is { Success: true } ike && IkeGroups.TryGetValue(int.Parse(ike.Groups[2].Value, CultureInfo.InvariantCulture), out var known) ? GroupsByName[Bare(known)]
            : null;
    }

    private static AlgorithmClass? FromParts(string name)
    {
        var match = KemParts().Match(Bare(name.Split('@')[0]));
        if (!match.Success || match.Groups["pq"].Captures.Count != 1) return null;
        var pq = match.Groups["pq"].Value;
        var digits = new string([.. pq.Where(char.IsAsciiDigit)]);
        string With(string family) => digits.Length == 0 ? family : family + "-" + digits;
        var (family, component, standing, std, source) =
            pq.StartsWith("mlkem", StringComparison.Ordinal) ? ("ML-KEM", With("ML-KEM"), AlgorithmStanding.NistStandard, "standard", "NIST FIPS 203") :
            pq.StartsWith("kyber", StringComparison.Ordinal) ? ("Kyber (draft)", With("Kyber") + "-draft", AlgorithmStanding.ObsoleteDraft, "obsolete draft", "Replaced by NIST FIPS 203") :
            // https://csrc.nist.gov/projects/post-quantum-cryptography: selected in March 2025, standard still in preparation.
            pq.StartsWith("hqc", StringComparison.Ordinal) ? ("HQC", With("HQC"), AlgorithmStanding.NistPending, "standard pending", "NIST IR 8545") :
            // NIST IR 8413: both removed from the selection in 2022.
            pq.Contains("frodo", StringComparison.Ordinal) ? ("FrodoKEM", With("FrodoKEM"), AlgorithmStanding.NotNist, "not a NIST standard", "NIST IR 8413") :
            // NIST IR 8545: the first two are believed to be secure, and only HQC was chosen.
            pq.Contains("mceliece", StringComparison.Ordinal) ? ("Classic McEliece", With("Classic McEliece"), AlgorithmStanding.NotNist, "not a NIST standard", "NIST IR 8545") :
            pq.StartsWith("bike", StringComparison.Ordinal) ? ("BIKE", "BIKE", AlgorithmStanding.NotNist, "not a NIST standard", "NIST IR 8545") :
            pq.StartsWith("sike", StringComparison.Ordinal) ? ("SIKE", "SIKE", AlgorithmStanding.NotNist, "broken", "NIST IR 8545") :
            pq.StartsWith("ntru", StringComparison.Ordinal) && !pq.Contains("prime", StringComparison.Ordinal) ? ("NTRU", "NTRU", AlgorithmStanding.NotNist, "not a NIST standard", "NIST IR 8413") :
            ("NTRU Prime", digits.Length == 0 ? "NTRU Prime" : "sntrup" + digits, AlgorithmStanding.NotNist, "not a NIST standard", "NIST IR 8413");
        var weak = family switch { "Kyber (draft)" => KyberDraft, "SIKE" => BrokenSike, _ => null };
        var classical = match.Groups["classical"].Captures.Select(c => c.Value.ToUpperInvariant()).ToList();
        return classical.Count == 0
            ? new AlgorithmClass(name, null, family, component, CryptoClass.PostQuantum, [component], std, source) { Standing = standing, Weakness = weak?.Level, WeaknessReason = weak?.Reason }
            : new AlgorithmClass(name, null, $"Hybrid {(classical[0].StartsWith("RSA", StringComparison.Ordinal) ? "RSA" : "ECDH")}+{family}", $"{classical[^1]} + {component}", CryptoClass.Hybrid, [classical[^1], component], std, source) { Standing = standing, Weakness = weak?.Level, WeaknessReason = weak?.Reason };
    }

    /// <summary>The gss-* methods of the IANA SSH list. A method ends in a code for the login mechanism, so it has no fixed name. All are classical.</summary>
    private static AlgorithmClass? Gss(string name)
    {
        var match = GssMethod().Match(name);
        if (!match.Success) return null;
        var family = match.Groups[1].Value.StartsWith('g') ? "DH" : "ECDH";
        var weak = match.Groups[1].Value == "group1" ? SmallDh : match.Groups[2].Value == "1" ? Sha1Exchange : null;
        return new AlgorithmClass(name, null, family, match.Groups[1].Value, CryptoClass.Classical, [family], weak is null ? "standard" : "deprecated", IanaSsh)
        { Standing = AlgorithmStanding.NotNist, Weakness = weak?.Level, WeaknessReason = weak?.Reason };
    }

    /// <summary>
    /// A Diffie-Hellman group named by its size alone, as a scan reads it from a handshake: DH-1024. Earlier scan divers wrote
    /// ffdhe1024 for the same thing. The size decides: below 2048 bits it is not allowed.
    /// </summary>
    private static AlgorithmClass? SizedDh(string name)
    {
        if (DhSize().Match(Bare(name)) is not { Success: true } match) return null;
        var bits = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return Known(Dh("DH-" + bits, null, bits + "-bit group", "DH-" + bits, "NIST SP 800-131A", bits < 2048 ? SmallDh : null, bits < 2048 ? "deprecated" : "standard"), name, null);
    }

    [GeneratedRegex(@"^(?:ff)?dhe?(\d{3,5})$")]
    private static partial Regex DhSize();

    [GeneratedRegex(@"^gss-(group\d{1,2}|gex|nistp\d{3}|curve\d{3,5})-sha(\d+)-", RegexOptions.IgnoreCase)]
    private static partial Regex GssMethod();

    private static bool IsHex(string text) => text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseId(string? text, out int id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        return IsHex(text)
            ? int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, null, out id)
            : int.TryParse(text, out id);
    }

    /// <summary>True for a post-quantum or hybrid class. Whether it counts as quantum-safe also takes its weakness: see <see cref="Verdict"/>.</summary>
    public static bool IsPqSelection(string classification) => classification is CryptoClass.Hybrid or CryptoClass.PostQuantum;
}
