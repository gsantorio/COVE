using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>How a use answers the question for one algorithm, curve or key size.</summary>
public enum UseMatch
{
    No,
    /// <summary>It is of the same kind and does not say which one: an elliptic-curve key without its curve, an RSA key without its size.</summary>
    NotStated,
    Named,
}

/// <summary>
/// What somebody asks about in "Where do we use X?". Every spelling of an algorithm, a curve, a key size or a protocol version is one
/// subject. Anything else is a name, of a library or of a certificate authority.
/// </summary>
/// <param name="Kind">algorithm, protocol or name.</param>
/// <param name="Name">The one name the answer uses. For a name: the text as it was typed.</param>
/// <param name="Aliases">Other spellings that mean the same.</param>
public sealed partial record CryptoSubject(string Kind, string Name, IReadOnlyList<string> Aliases)
{
    public const string Algorithm = "algorithm";
    public const string Protocol = "protocol";
    public const string Text = "name";
    private const string Elliptic = "Elliptic curves";

    /// <summary>The sizes that names of RSA keys give. A list, because "rsa" can stand before other digits: rsa_pkcs1_sha256.</summary>
    [GeneratedRegex("rsa(?:pss|sign|encryption)?(15360|16384|512|768|1024|1536|2048|3072|4096|6144|7680|8192)(?!\\d)")] private static partial Regex RsaSize();
    [GeneratedRegex("^(?:ff)?dhe?(\\d{3,5})$")] private static partial Regex DhSize();
    /// <summary>The curves NIST calls P. Not secp256k1 and not brainpoolP256r1, which have the same size.</summary>
    [GeneratedRegex("(?<!brainpool)p(192|224|256|384|521)(?![k\\d]|bp|r1tls13)|prime(192|256)v1")] private static partial Regex NistCurve();
    [GeneratedRegex("brainpoolp(\\d{3})r1|ecp(\\d{3})bp")] private static partial Regex Brainpool();
    [GeneratedRegex("p(\\d{3})k1?(?!\\d)")] private static partial Regex Koblitz();
    [GeneratedRegex("ed(25519|448)|edwards(25519)")] private static partial Regex Edwards();
    [GeneratedRegex("(?:x|curve)(25519|448)")] private static partial Regex Montgomery();
    [GeneratedRegex("aes(128|192|256)(gcm|cbc|ctr|ccm|ocb|xts|kwp|kw|siv)?")] private static partial Regex AesSize();
    [GeneratedRegex("(mlkem|mldsa|kyber|dilithium)(\\d{2,4})")] private static partial Regex Lattice();
    [GeneratedRegex("sha1(?!\\d)")] private static partial Regex Sha1();
    /// <summary>SHA-2 by its size: sha256, sha2-256. A 3 before it is SHA-3.</summary>
    [GeneratedRegex("sha2?(224|256|384|512)(?!\\d)")] private static partial Regex Sha2();
    [GeneratedRegex("sha3(224|256|384|512)")] private static partial Regex Sha3();
    [GeneratedRegex("md5(?!\\d)")] private static partial Regex Md5();
    [GeneratedRegex("^(?:rs|ps|es|hs)(256|384|512)$")] private static partial Regex Jose();
    [GeneratedRegex("^ikev?([12])(?:0|v\\d)?$")] private static partial Regex Ike();

    /// <summary>Families that a person names in more than one way, by the spelling without case and punctuation.</summary>
    private static readonly Dictionary<string, string> Families = new(StringComparer.Ordinal)
    {
        ["rsa"] = "RSA",
        ["ecdsa"] = "ECDSA",
        ["eddsa"] = "EdDSA",
        ["dsa"] = "DSA",
        ["dss"] = "DSA",
        ["ecdh"] = "ECDH",
        ["ecdhe"] = "ECDH",
        ["dh"] = "DH",
        ["dhe"] = "DH",
        ["ffdhe"] = "DH",
        ["diffiehellman"] = "DH",
        ["ec"] = Elliptic,
        ["ecc"] = Elliptic,
        ["ellipticcurve"] = Elliptic,
        ["ellipticcurves"] = Elliptic,
        ["aes"] = "AES",
        ["des"] = "DES",
        ["3des"] = "3DES",
        ["tripledes"] = "3DES",
        ["tdes"] = "3DES",
        ["rc4"] = "RC4",
        ["arcfour"] = "RC4",
        ["chacha20"] = "ChaCha20",
        ["chacha20poly1305"] = "ChaCha20",
        ["sha1"] = "SHA-1",
        ["sha"] = "SHA-1",
        ["sha2"] = "SHA-2",
        ["sha3"] = "SHA-3",
        ["md5"] = "MD5",
        ["mlkem"] = "ML-KEM",
        ["mldsa"] = "ML-DSA",
        ["slhdsa"] = "SLH-DSA",
        ["fndsa"] = "FN-DSA",
        ["falcon"] = "FN-DSA",
        ["kyber"] = "Kyber",
        ["dilithium"] = "Dilithium",
        ["blowfish"] = "Blowfish",
        ["idea"] = "IDEA",
        ["cast5"] = "CAST5",
        ["camellia"] = "CAMELLIA",
        ["hqc"] = "HQC",
        ["xmss"] = "XMSS",
        ["lms"] = "HSS/LMS",
        ["hss"] = "HSS/LMS",
    };

    private static string Bare(string text) => new([.. text.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>What a text means. A name that only holds an algorithm, such as "Example RSA4096 Root", stays a name.</summary>
    public static CryptoSubject Read(string text)
    {
        var typed = text.Trim();
        var bare = Bare(typed);
        if (Ike().Match(bare) is { Success: true } ike) return new(Protocol, "IKEv" + ike.Groups[1].Value, []);
        if (AlgorithmRegistry.ProtocolVersion(typed) is { } version) return new(Protocol, version, []);
        if (Exact(typed, bare) is not { } name) return new(Text, typed, []);
        return new(Algorithm, name, [.. AliasesOf(name).Where(a => a != name)]);
    }

    private static string? Exact(string typed, string bare)
    {
        // "2048-bit RSA" and "RSA 2048 bits" are RSA-2048.
        var sized = bare.Replace("bits", "", StringComparison.Ordinal).Replace("bit", "", StringComparison.Ordinal);
        if (SizeFirst().Match(sized) is { Success: true } first) sized = first.Groups[2].Value + first.Groups[1].Value;
        if (Families.TryGetValue(sized, out var family)) return family;
        if (SizeLast().Match(sized) is { Success: true } last)
            return (last.Groups[1].Value switch { "rsa" => "RSA", "aes" => "AES", _ => "DH" }) + "-" + last.Groups[2].Value;
        if (Whole(typed, bare) is { } curve) return curve;
        // The registry's exact names only: its families are also found inside other words.
        var group = AlgorithmRegistry.ClassifyGroup(typed);
        if (group.Identity is not null) return Narrowest(group) ?? group.Identity;
        var signature = AlgorithmRegistry.ClassifySignature(typed);
        if (signature.Identity is { } scheme && scheme != AlgorithmRegistry.NotSigned) return Lattice().IsMatch(bare) && signature.Classification == CryptoClass.PostQuantum ? Narrowest(signature) ?? scheme : scheme;
        if (typed.Contains(' ', StringComparison.Ordinal)) return null;
        var declared = AlgorithmRegistry.ClassifyDeclared(typed).Algorithm;
        return declared.Classification is CryptoClass.Symmetric or CryptoClass.HashFunction && declared.Family != "none" ? Narrowest(declared) ?? declared.Family : null;
    }

    [GeneratedRegex("^(\\d{3,5})(rsa|aes|dh)$")] private static partial Regex SizeFirst();
    [GeneratedRegex("^(rsa|aes|dh|ffdhe|dhe|modp)(\\d{3,5})$")] private static partial Regex SizeLast();

    /// <summary>A curve on its own, in any of its spellings.</summary>
    private static string? Whole(string typed, string bare)
    {
        var named = AlgorithmRegistry.CurveName(typed);
        if (named != typed) bare = Bare(named);
        string? Only(Regex pattern, Func<Match, string> name) => pattern.Match(bare) is { Success: true } m && (m.Value == bare || bare[..m.Index] is "nist" or "sec" or "nistsec" or "ec" && bare[(m.Index + m.Length)..] is "" or "r1") ? name(m) : null;
        return Only(NistCurve(), Nist) ?? Only(Brainpool(), m => $"brainpoolP{Group(m)}r1") ?? Only(Koblitz(), m => $"secp{m.Groups[1].Value}k1") ?? Only(Edwards(), m => "Ed" + Group(m)) ?? Only(Montgomery(), m => "X" + m.Groups[1].Value);
    }

    private static string Group(Match m) => m.Groups.Values.Skip(1).First(g => g.Success).Value;
    private static string Nist(Match m) => "P-" + Group(m);

    /// <summary>The most exact name of one algorithm that is not a combination. A hybrid keeps its own name.</summary>
    private static string? Narrowest(AlgorithmClass algorithm)
    {
        if (algorithm.Classification == CryptoClass.Hybrid) return null;
        var terms = Terms(algorithm, null);
        // Diffie-Hellman methods of SSH also name a hash, which is not what the question is about.
        var wanted = algorithm.Classification == CryptoClass.HashFunction ? terms : terms.Where(t => !IsHash(t));
        return wanted.Where(t => ParentOf(t) is not null).OrderByDescending(t => ParentOf(ParentOf(t)!) is not null).ThenBy(t => t, StringComparer.Ordinal).FirstOrDefault();
    }

    private static bool IsHash(string term) => term.StartsWith("SHA", StringComparison.Ordinal) || term == "MD5";

    /// <summary>What a term is one kind of: P-256 of elliptic curves, RSA-2048 of RSA, AES-256-GCM of AES-256.</summary>
    private static string? ParentOf(string term)
    {
        if (term is "X25519" or "X448" or "Ed25519" or "Ed448" || term.StartsWith("P-", StringComparison.Ordinal) || term.StartsWith("secp", StringComparison.Ordinal) || term.StartsWith("brainpoolP", StringComparison.Ordinal)) return Elliptic;
        var parts = term.Split('-');
        if (term.StartsWith("SHA-", StringComparison.Ordinal) && parts[1].Length == 3) return "SHA-2";
        if (term.StartsWith("SHA3-", StringComparison.Ordinal)) return "SHA-3";
        if (parts.Length == 3 && parts[0] == "AES") return "AES-" + parts[1];
        if (parts.Length == 2 && parts[0] is "RSA" or "DH" or "AES" or "Kyber" or "Dilithium" && parts[1].All(char.IsAsciiDigit)) return parts[0];
        return parts.Length == 3 && (parts[0], parts[1]) is ("ML", "KEM") or ("ML", "DSA") ? parts[0] + "-" + parts[1] : null;
    }

    /// <summary>Everything a use says about itself, in the names this record uses.</summary>
    private static HashSet<string> Terms(AlgorithmClass use, int? bits)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in use.Components.Append(use.Family).Append(use.Identity).Append(use.ParameterSet).Append(use.RawName).OfType<string>())
        {
            var bare = Bare(part);
            if (bare.Length == 0) continue;
            void All(Regex pattern, Func<Match, string> name) { foreach (Match m in pattern.Matches(bare)) terms.Add(name(m)); }
            All(NistCurve(), Nist);
            All(Brainpool(), m => $"brainpoolP{Group(m)}r1");
            All(Koblitz(), m => $"secp{m.Groups[1].Value}k1");
            All(Edwards(), m => "Ed" + Group(m));
            All(Montgomery(), m => "X" + m.Groups[1].Value);
            All(RsaSize(), m => "RSA-" + m.Groups[1].Value);
            All(DhSize(), m => "DH-" + m.Groups[1].Value);
            All(AesSize(), m => "AES-" + m.Groups[1].Value);
            All(AesSize(), m => "AES-" + m.Groups[1].Value + (m.Groups[2].Success ? "-" + m.Groups[2].Value.ToUpperInvariant() : ""));
            All(Lattice(), m => m.Groups[1].Value switch { "mlkem" => "ML-KEM-", "mldsa" => "ML-DSA-", "kyber" => "Kyber-", _ => "Dilithium-" } + m.Groups[2].Value);
            All(Sha1(), _ => "SHA-1");
            All(Sha2(), m => "SHA-" + m.Groups[1].Value);
            All(Sha3(), m => "SHA3-" + m.Groups[1].Value);
            All(Md5(), _ => "MD5");
            All(Jose(), m => "SHA-" + m.Groups[1].Value);
            // The families are read from the parts and never from the raw name: a suite names more than the one use that this is.
            if (part == use.RawName && part != use.Family) continue;
            if (Families.TryGetValue(bare, out var family)) terms.Add(family);
            foreach (var (start, means) in Starts) if (bare.StartsWith(start, StringComparison.Ordinal)) terms.Add(means);
        }
        // After the names above: a set without case keeps the first spelling, and the parents go by it.
        if (use.Identity is { } identity) terms.Add(identity);
        if (use.Family == AlgorithmRegistry.RsaTransport) terms.Add("RSA");
        // As a host key method, ssh-rsa signs with SHA-1. The registry marks it only there.
        if (use.RawName.StartsWith("ssh-rsa", StringComparison.OrdinalIgnoreCase) && use.Weakness is not null) terms.Add("SHA-1");
        if (bits is { } size && (terms.Contains("RSA") || terms.Contains("DH"))) terms.Add((terms.Contains("RSA") ? "RSA-" : "DH-") + size.ToString(CultureInfo.InvariantCulture));
        if (terms.Contains("ECDH") || terms.Contains("ECDSA") || terms.Contains("EdDSA")) terms.Add(Elliptic);
        foreach (var term in terms.ToList()) for (var up = ParentOf(term); up is not null; up = ParentOf(up)) terms.Add(up);
        // What a curve is used for follows from its own name for these two pairs only.
        if (terms.Contains("X25519") || terms.Contains("X448")) terms.Add("ECDH");
        if (terms.Contains("Ed25519") || terms.Contains("Ed448")) terms.Add("EdDSA");
        return terms;
    }

    /// <summary>Families as the parts of an algorithm spell them: "ECDSA-P256", "RSA2048", "DHE", "SLH-DSA-SHA2-128s".</summary>
    private static readonly (string Start, string Means)[] Starts =
    [
        ("rsa", "RSA"), ("ecdsa", "ECDSA"), ("ecdh", "ECDH"), ("eddsa", "EdDSA"), ("dh", "DH"), ("ffdhe", "DH"), ("slhdsa", "SLH-DSA"), ("mlkem", "ML-KEM"), ("mldsa", "ML-DSA"), ("aes", "AES"),
        ("fndsa", "FN-DSA"), ("kyber", "Kyber"), ("dilithium", "Dilithium"), ("sha2", "SHA-2"), ("sha3", "SHA-3"), ("sha1", "SHA-1"), ("chacha20", "ChaCha20"), ("compositemldsa", "ML-DSA"),
    ];

    /// <summary>Whether a classified use is this algorithm. Only for <see cref="Algorithm"/>.</summary>
    /// <param name="bits">The size of the key, when it is known beside the name.</param>
    public UseMatch Judge(AlgorithmClass use, int? bits = null)
    {
        if (Kind != Algorithm) return UseMatch.No;
        var terms = Terms(use, bits);
        if (terms.Contains(Name)) return UseMatch.Named;
        for (var up = ParentOf(Name); up is not null; up = ParentOf(up))
        {
            if (!terms.Contains(up)) continue;
            // It names another one of the same kind, or its key has another size.
            if (terms.Any(t => ParentOf(t) == up)) return UseMatch.No;
            return bits is { } size && SizeOf(Name) is { } mine && size != mine ? UseMatch.No : UseMatch.NotStated;
        }
        return UseMatch.No;
    }

    /// <summary>Whether a use with no key exchange on record could be this one. True for what is used to agree on a key.</summary>
    public bool CouldBeKeyExchange => Kind == Algorithm && (Name is "ECDH" or "DH" or "ML-KEM" or Elliptic or "X25519" or "X448" || Name.StartsWith("P-", StringComparison.Ordinal) || Name.StartsWith("DH-", StringComparison.Ordinal)
        || Name.StartsWith("ML-KEM-", StringComparison.Ordinal) || AlgorithmRegistry.ClassifyGroup(Name) is { Identity: not null, Classification: CryptoClass.Hybrid });

    private static int? SizeOf(string term) => term switch
    {
        "X25519" or "Ed25519" => 256,
        "X448" or "Ed448" => 448,
        _ => new string([.. term.SkipWhile(c => !char.IsAsciiDigit(c)).TakeWhile(char.IsAsciiDigit)]) is { Length: > 2 } digits ? int.Parse(digits, CultureInfo.InvariantCulture) : null,
    };

    /// <summary>Whether a protocol name and version is this one. Only for <see cref="Protocol"/>.</summary>
    public bool IsVersion(string? protocol, string? version = null) => Kind == Protocol && protocol is not null
        && ((AlgorithmRegistry.TlsVersion(protocol, version) ?? AlgorithmRegistry.ProtocolVersion(protocol)) == Name || (Ike().Match(Bare(protocol + version)) is { Success: true } ike && Name == "IKEv" + ike.Groups[1].Value));

    /// <summary>Whether a sentence somebody wrote names this subject: one of its words, or two that follow each other, mean the same.</summary>
    public bool IsIn(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return false;
        if (Kind == Text) return sentence.Contains(Name, StringComparison.OrdinalIgnoreCase);
        var words = Words().Split(sentence).Select(w => w.Trim('.', '-', ':')).Where(w => w.Length > 1 || w.Length == 1 && char.IsAsciiDigit(w[0])).Take(200).ToList();
        return words.Concat(words.Zip(words.Skip(1), (a, b) => a + " " + b)).Any(Means);

        bool Means(string text)
        {
            var read = Read(text);
            if (read.Kind != Kind) return false;
            if (read.Name == Name) return true;
            return Kind == Algorithm && AlgorithmRegistry.ClassifyGroup(read.Name) is { Identity: not null } group && Judge(group) == UseMatch.Named;
        }
    }

    [GeneratedRegex(@"[\s,;()/""']+")] private static partial Regex Words();

    private static string[] AliasesOf(string name) => name switch
    {
        "P-192" => ["secp192r1", "prime192v1"],
        "P-224" => ["secp224r1"],
        "P-256" => ["secp256r1", "prime256v1", "nistp256"],
        "P-384" => ["secp384r1", "nistp384"],
        "P-521" => ["secp521r1", "nistp521"],
        "X25519" => ["curve25519"],
        "X448" => ["curve448"],
        "DH" => ["Diffie-Hellman", "FFDHE", "MODP"],
        "DH-2048" => ["ffdhe2048", "group14", "MODP-2048"],
        "ECDH" => ["ECDHE"],
        "3DES" => ["Triple DES"],
        "RC4" => ["arcfour"],
        "ML-KEM-768" => ["MLKEM768"],
        _ => [],
    };
}
