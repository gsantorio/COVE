using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cove.Connectors.CodeScan;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>Where a cryptography list comes from. The same words go to the contract and the console.</summary>
public static class CbomKind
{
    public const string Supplier = "supplier";
    public const string Code = "code";
    public const string System = "system";
    public static readonly IReadOnlyList<string> All = [Supplier, Code, System];
}

/// <summary>Where one asset of a system's list comes from.</summary>
public static class CbomOrigin
{
    public const string Observed = "observed";
    public const string Code = "code";
    public const string Supplier = "supplier";
    /// <summary>Read from a sign-in or domain file that is about the system.</summary>
    public const string Identity = "identity";
    /// <summary>An owner stated it, or a key service lists it. Nobody saw it in use.</summary>
    public const string Stated = "stated";
}

/// <summary>What an asset is. <see cref="Key"/> is related-crypto-material in CycloneDX.</summary>
public static class CbomAssetType
{
    public const string Algorithm = "algorithm";
    public const string Certificate = "certificate";
    public const string Protocol = "protocol";
    public const string Key = "key";
}

/// <summary>The review or the bill an asset of a system's list was taken from.</summary>
public sealed record CbomSource(string Kind, Guid Id, string Name);

/// <summary>What a certificate says about itself, for the document.</summary>
public sealed record CbomCertificate(string Sha256, string? Subject, string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter);

/// <summary>
/// One cryptographic asset of a list. Its evidence state is a fact of its own: the same asset known in two ways, or from two sources,
/// is two of these with the same <paramref name="Key"/>.
/// </summary>
/// <param name="Classification">One of <see cref="CryptoClass"/>. Null for a key written in the code, which is no algorithm.</param>
/// <param name="Where">The first place.</param>
public sealed record CbomAsset(string Key, string AssetType, string Name, string? Function, string? Classification, bool Weak, string EvidenceState, string Origin, string Where, int Places,
    DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen, string? UnknownReason, CbomSource? Source)
{
    [JsonIgnore] public CbomCertificate? Certificate { get; init; }
    /// <summary>Where the bill itself says this was found, and in how many places. Null: it does not say.</summary>
    [JsonIgnore] public (string First, int Count)? Stated { get; init; }
    /// <summary>How many assets of the list this stands for. More than one only where the database counted them and the list shows no single one.</summary>
    [JsonIgnore] public int Count { get; init; } = 1;
    [JsonIgnore] public bool IsKeyInCode => AssetType == CbomAssetType.Key && Classification is null;
}

/// <summary>Assets by verdict. Each asset is in one of them at most: what is not at risk is in none.</summary>
/// <param name="Keys">Keys written in the code.</param>
public sealed record CbomCounts(int Assets, int NotQuantumSafe, int Weak, int Keys, int Unknown, int QuantumSafe)
{
    /// <summary>The only place the assets of a list are counted.</summary>
    public static CbomCounts Of(IReadOnlyCollection<CbomAsset> assets)
    {
        int Count(int rank) => assets.Where(a => Cbom.Rank(a) == rank).Sum(a => a.Count);
        return new(assets.Sum(a => a.Count), Count(0), Count(1), Count(-1), Count(2), Count(3));
    }
}

/// <param name="Same">How many assets of the right list have a key the left one has too. With <paramref name="Added"/> that is the whole right list.</param>
public sealed record CbomDifference(IReadOnlyList<CbomAsset> Added, IReadOnlyList<CbomAsset> Gone, int Same);

/// <summary>The rules every cryptography list shares: what makes two assets the same, their order, and how two lists differ.</summary>
public static partial class Cbom
{
    /// <summary>
    /// The same for one asset in any two lists: what it is, its one name whatever the spelling, and what it is used for. It says nothing
    /// about how COVE knows it.
    /// </summary>
    public static string KeyOf(string assetType, string canonical, string? function) => $"{assetType}:{canonical}:{Use(function)}";

    /// <summary>What an algorithm is used for, in the one word of a code review. Bills and connections have words of their own for the same use.</summary>
    public static string? Use(string? function) => function switch
    {
        CryptoFunction.KeyEstablishment => CodeFunction.KeyExchange,
        CryptoFunction.HandshakeAuthentication or CryptoFunction.IssuerSignature or CryptoFunction.IdentitySignature => CodeFunction.Signature,
        CryptoFunction.DataProtection or CryptoFunction.IdentityEncryption => CodeFunction.Encryption,
        _ => function,
    };

    /// <summary>
    /// The registry's one name for an algorithm, or the name as given without case and punctuation. SHA-1, 3DES and RC4 have too many
    /// spellings for that (DES-CBC3, 3DES_EDE_CBC, DESede), so each of them is one asset whatever its mode: all of it has to go.
    /// </summary>
    public static string Canonical(AlgorithmClass algorithm, string name) => algorithm.Family is "SHA-1" or "3DES" or "RC4" ? Bare(algorithm.Family) : Bare(algorithm.Identity ?? WithoutOwner(name));

    /// <summary>SSH software puts its own name behind an @: aes256-gcm@openssh.com is AES-256-GCM.</summary>
    private static string WithoutOwner(string name) => name.IndexOf('@', StringComparison.Ordinal) is > 0 and var at ? name[..at] : name;

    /// <summary>
    /// The one name of a certificate a bill describes. Punctuation counts here: app-11.example.test and app1-1.example.test are two servers.
    /// </summary>
    public static string CanonicalCertificate(string subject, string? issuer, DateTimeOffset? notAfter) =>
        string.Join('|', subject.Trim().ToLowerInvariant(), issuer?.Trim().ToLowerInvariant(), notAfter?.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    /// <summary>
    /// The shown name and the canonical one of a declared algorithm, with the curve, mode and padding the bill gives beside a name that lacks
    /// them: AES-128 with cbc and with gcm are two algorithms.
    /// </summary>
    public static (string Name, string Canonical) Declared(AlgorithmClass algorithm, string name, string? curve, string? mode, string? padding)
    {
        var (shown, canonical) = (name, Canonical(algorithm, name));
        var said = string.Join('|', new[] { name, algorithm.Identity, algorithm.ParameterSet }.OfType<string>().Select(Bare));
        // A curve has many names too, and the bill may give another one than the algorithm's.
        var group = curve is null ? null : AlgorithmRegistry.ClassifyGroup(curve.Split('/')[^1]);
        Add(curve, group?.Identity, group?.ParameterSet);
        Add(mode?.ToUpperInvariant());
        Add(padding?.ToUpperInvariant());
        return (shown, canonical);

        void Add(string? part, string? identity = null, string? set = null)
        {
            if (string.IsNullOrWhiteSpace(part) || part.ToLowerInvariant() is "unknown" or "other" or "raw") return;
            if (new[] { part, identity, set }.OfType<string>().Any(p => said.Contains(Bare(p), StringComparison.Ordinal))) return;
            shown += "-" + part;
            if (algorithm.Family is not ("SHA-1" or "3DES" or "RC4")) canonical += Bare(identity ?? part);
        }
    }

    /// <summary>A dot stays: 1.2 and 12 are two versions.</summary>
    public static string Bare(string name) =>
        new string([.. name.Where(c => char.IsLetterOrDigit(c) || c == '.').Select(char.ToLowerInvariant)]) is { Length: > 0 } bare ? bare : name.Trim().ToLowerInvariant();

    /// <summary>"TLS 1.3" and "TLSv1.3" are one version, and so are the names programs have for it: TLSv1_3, Tls13, VersionTLS13, TLS1_3_VERSION.</summary>
    public static string BareProtocol(string name) =>
        Version().Match(Bare(name)) is { Success: true } v ? $"{v.Groups[1].Value}v{v.Groups[2].Value}.{(v.Groups[3].Success ? v.Groups[3].Value : "0")}" : Bare(name);

    [GeneratedRegex(@"\A(?:version)?(d?tls|ssl)v?([0-9])(?:\.?([0-9]))?(?:version|method)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex Version();

    /// <summary>0: not quantum-safe, 1: weak today, 2: not known, 3: quantum-safe, 4: the rest.</summary>
    public static int Rank(string? classification, bool weak) => classification switch
    {
        CryptoClass.Classical => 0,
        _ when weak => 1,
        CryptoClass.Unknown => 2,
        CryptoClass.Hybrid or CryptoClass.PostQuantum => 3,
        _ => 4,
    };

    /// <summary>As above, and -1 for a key written in the code: it comes first and is in no other number.</summary>
    public static int Rank(CbomAsset asset) => asset.IsKeyInCode ? -1 : Rank(asset.Classification, asset.Weak);

    public static List<CbomAsset> Sorted(IEnumerable<CbomAsset> assets) =>
        [.. assets.OrderBy(Rank).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Key, StringComparer.Ordinal)
            .ThenBy(a => a.Origin, StringComparer.Ordinal).ThenBy(a => a.EvidenceState, StringComparer.Ordinal).ThenBy(a => a.Source?.Id).ThenBy(a => a.Where, StringComparer.Ordinal)];

    public static CbomDifference Compare(IReadOnlyCollection<CbomAsset> left, IReadOnlyCollection<CbomAsset> right)
    {
        var (before, after) = (left.Select(a => a.Key).ToHashSet(StringComparer.Ordinal), right.Select(a => a.Key).ToHashSet(StringComparer.Ordinal));
        return new(Sorted(right.Where(a => !before.Contains(a.Key))), Sorted(left.Where(a => !after.Contains(a.Key))), right.Count(a => before.Contains(a.Key)));
    }

    /// <summary>A certificate is as safe as the weaker of its key and the signature on it. What is not known stays not known, and so does a signature that names only its hash.</summary>
    /// <remarks>A half that is broken or a withdrawn draft counts as not quantum-safe, as on the page of certificates.</remarks>
    public static string OfCertificate(AlgorithmClass? key, AlgorithmClass? signature) => OfCertificate(Counted(key), Counted(signature));
    private static string? Counted(AlgorithmClass? half) => half is null ? null : AlgorithmRegistry.Verdict(half.Classification, half.Weakness is not null);

    public static string OfCertificate(string? key, string? signature) =>
        key == CryptoClass.Classical || signature == CryptoClass.Classical ? CryptoClass.Classical
        : key is CryptoClass.Hybrid or CryptoClass.PostQuantum && signature is CryptoClass.Hybrid or CryptoClass.PostQuantum ? key!
        : CryptoClass.Unknown;
}
