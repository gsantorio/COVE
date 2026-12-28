using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>What a person reads about stored data, a signer or a key. "Not known" is an answer of its own and never counts as safe.</summary>
public static class StoredResult
{
    public const string NotQuantumSafe = "notQuantumSafe";
    /// <summary>A problem today, before any quantum computer.</summary>
    public const string WeakToday = "weakToday";
    public const string NotKnown = "notKnown";
    public const string QuantumSafe = "quantumSafe";
    /// <summary>Symmetric encryption and hashes, as the cryptography lists name them: a quantum computer does not break them.</summary>
    public const string NotAtRisk = "notAtRisk";
    /// <summary>Worst first. The worst part decides the whole.</summary>
    public static readonly IReadOnlyList<string> All = [NotQuantumSafe, WeakToday, NotKnown, QuantumSafe, NotAtRisk];
}

/// <summary>One part of the protection, judged by itself.</summary>
/// <param name="Part">cipher, keyWrapping, signature, trustAnchor or key.</param>
/// <param name="Stated">The words of the source. Null: nobody stated it.</param>
/// <param name="Function">One of <see cref="CryptoFunction"/>.</param>
public sealed record StoredPart(string Part, string? Stated, string Function, AlgorithmClass Algorithm, string Result, string Reason);

/// <summary>
/// Judges what owners state about stored data and signers, and what key services list about their keys. The verdict of each algorithm is the
/// registry's own (<see cref="AlgorithmRegistry.Verdict"/>); this only says which part it is about and what follows from it.
/// </summary>
public static class StoredProtection
{
    public const string Cipher = "cipher";
    public const string KeyWrapping = "keyWrapping";
    public const string Signature = "signature";
    public const string TrustAnchor = "trustAnchor";
    public const string Key = "key";

    public static string ResultOf(AlgorithmClass algorithm)
    {
        var weak = algorithm.Weakness is not null;
        return AlgorithmRegistry.Verdict(algorithm.Classification, weak) switch
        {
            CryptoClass.Classical => StoredResult.NotQuantumSafe,
            CryptoClass.Unknown => StoredResult.NotKnown,
            _ when weak => StoredResult.WeakToday,
            CryptoClass.Symmetric or CryptoClass.HashFunction => StoredResult.NotAtRisk,
            _ => StoredResult.QuantumSafe,
        };
    }

    public static string Worst(IEnumerable<StoredPart> parts)
    {
        var results = parts.Select(p => p.Result).ToHashSet(StringComparer.Ordinal);
        return StoredResult.All.FirstOrDefault(results.Contains) ?? StoredResult.NotKnown;
    }

    /// <summary>The cipher on the data, apart from what protects its key: AES-256 holds, and the RSA key that wraps it does not.</summary>
    public static IReadOnlyList<StoredPart> OfStorage(string? cipher, string? wrapping) =>
    [
        Part(Cipher, cipher, CryptoFunction.DataProtection, AlgorithmRegistry.ReadStated(cipher, encryptsData: true),
            "A quantum computer breaks this encryption.", "A quantum computer does not break this cipher.", "Nobody stated which cipher protects the data."),
        Part(KeyWrapping, wrapping, CryptoFunction.KeyEstablishment, AlgorithmRegistry.ReadStated(wrapping),
            "A quantum computer opens the key that protects the data, whatever the cipher.", "A quantum computer does not open the key this way.", "Nobody stated how the key itself is protected."),
    ];

    public static IReadOnlyList<StoredPart> OfSigning(string? signature, string? anchor) =>
    [
        Part(Signature, signature, CryptoFunction.HandshakeAuthentication, AlgorithmRegistry.ReadStated(signature),
            "A quantum computer can forge this signature.", "A quantum computer cannot forge this signature.", "Nobody stated how it is signed."),
        Part(TrustAnchor, anchor, CryptoFunction.HandshakeAuthentication, AlgorithmRegistry.ReadStated(anchor),
            "A quantum computer can sign in place of this trust anchor.", "A quantum computer cannot sign in place of this trust anchor.", "Nobody stated the algorithm of the trust anchor."),
    ];

    /// <summary>A key as its key service lists it. Only a name on the service's own list of key types is read: see <see cref="KeySpecs"/>.</summary>
    public static StoredPart OfKey(string? provider, string? spec, string? purpose, string? keyId = null)
    {
        var algorithm = KeySpecs.Read(provider, spec, keyId);
        var function = algorithm.Classification switch
        {
            CryptoClass.Symmetric => CryptoFunction.DataProtection,
            CryptoClass.HashFunction => CryptoFunction.Hash,
            _ => KeySpecs.Signs(purpose) ? CryptoFunction.HandshakeAuthentication : CryptoFunction.KeyEstablishment,
        };
        return Part(Key, spec, function, algorithm, KeySpecs.Signs(purpose) ? "A quantum computer can forge what this key signs." : "A quantum computer breaks this key.",
            "A quantum computer does not break this key.", "The list does not say what type of key this is.");
    }

    private static StoredPart Part(string part, string? stated, string function, AlgorithmClass algorithm, string broken, string holds, string missing)
    {
        var result = ResultOf(algorithm);
        return new(part, string.IsNullOrWhiteSpace(stated) ? null : stated.Trim(), function, algorithm, result, result switch
        {
            StoredResult.NotQuantumSafe => broken,
            StoredResult.WeakToday => algorithm.WeaknessReason ?? "Out of date.",
            StoredResult.QuantumSafe or StoredResult.NotAtRisk => holds,
            _ => string.IsNullOrWhiteSpace(stated) ? missing : algorithm.UnknownReason ?? "No algorithm is named.",
        });
    }
}

public static partial class AlgorithmRegistry
{
    private const string NothingNamed = "No algorithm that can be judged is named.";

    [GeneratedRegex(@"[\s,;()]+", RegexOptions.CultureInvariant)]
    private static partial Regex StatedBreak();
    /// <summary>"Universal" and "reversal" hold the letters RSA. Only a name that starts with them, or sha256WithRSA, is RSA.</summary>
    [GeneratedRegex(@"(?<![A-Z])RSA|WITH-?RSA", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RealRsa();
    [GeneratedRegex(@"^(none|no|not encrypted|unencrypted|plain ?text|clear ?text)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoCipher();

    /// <summary>
    /// The algorithm in what a person wrote: "RSA-OAEP-3072", "ECDH P-384 with AES-KW", "X25519 + ML-KEM-768". Each name in it gets the registry's
    /// verdict. A classical part beside a cipher decides, because it carries the key. A classical and a post-quantum name that do not form
    /// one known hybrid leave it unknown: the words do not say whether both must be broken or one is enough.
    /// </summary>
    /// <param name="encryptsData">"none" then means that the data is not encrypted at all.</param>
    public static AlgorithmClass ReadStated(string? text, bool encryptsData = false)
    {
        var name = text?.Trim() ?? "";
        if (name.Length == 0) return Unknown("", "Not stated.");
        if (NoCipher().IsMatch(name))
            return encryptsData
                ? new AlgorithmClass(name, null, "none", null, CryptoClass.Symmetric, [], "unknown", "") { Standing = AlgorithmStanding.NotNist, Weakness = AlgorithmWeakness.Disallowed, WeaknessReason = "The data is not encrypted." }
                : Unknown(name, NothingNamed);
        // One name for both parts of a hybrid, as groups and proposals write it. Every piece of it has to be understood.
        if (ClassifyGroup(name) is { } exchange && IsPqSelection(exchange.Classification)) return exchange;
        var named = StatedBreak().Split(name).Where(t => t.Length > 0).Select(One).OfType<AlgorithmClass>().ToList();
        var (quantumSafe, classical) = (named.Find(a => IsPqSelection(a.Classification)), named.Find(a => a.Classification == CryptoClass.Classical));
        if (quantumSafe is not null && classical is not null) return Unknown(name, "A quantum-safe and a classical algorithm are named, and not how they work together.");
        return (classical ?? named.Find(a => IsPqSelection(a.Classification) && a.Weakness is not null) ?? quantumSafe
            ?? named.Find(a => a.Weakness is not null) ?? named.FirstOrDefault()) is { } found ? found with { RawName = name } : Unknown(name, NothingNamed);

        static AlgorithmClass? One(string token)
        {
            var read = ClassifyDeclared(token).Algorithm;
            // A hash beside a signature or a padding decides nothing, and a hash alone protects no data and no key.
            return read.Classification is CryptoClass.Unknown or CryptoClass.HashFunction || (read.Family == "RSA" && !RealRsa().IsMatch(token)) ? null : read;
        }
    }
}

/// <summary>
/// The key types that three key services list, each by the name its own page gives it. A name that is not here is not guessed at: it stays
/// unknown, also when it looks post-quantum. Sources, read on 2026-12-27:
///   AWS    https://docs.aws.amazon.com/kms/latest/developerguide/symm-asymm-choose-key-spec.html
///   Azure  https://learn.microsoft.com/en-us/rest/api/keyvault/keys/get-key/get-key (kty and crv; it lists no post-quantum type)
///   Google https://cloud.google.com/kms/docs/reference/rest/v1/CryptoKeyVersionAlgorithm
/// </summary>
public static partial class KeySpecs
{
    public const string Aws = "aws";
    public const string Azure = "azure";
    public const string Google = "google";

    private static readonly Dictionary<string, string> AwsSpecs = new(StringComparer.Ordinal)
    {
        ["SYMMETRIC_DEFAULT"] = "AES-256-GCM",
        ["RSA_2048"] = "RSA-2048",
        ["RSA_3072"] = "RSA-3072",
        ["RSA_4096"] = "RSA-4096",
        ["ECC_NIST_P256"] = "P-256",
        ["ECC_NIST_P384"] = "P-384",
        ["ECC_NIST_P521"] = "P-521",
        ["ECC_NIST_EDWARDS25519"] = "Ed25519",
        ["ECC_SECG_P256K1"] = "secp256k1",
        ["SM2"] = "SM2",
        ["HMAC_224"] = "HMAC-SHA224",
        ["HMAC_256"] = "HMAC-SHA256",
        ["HMAC_384"] = "HMAC-SHA384",
        ["HMAC_512"] = "HMAC-SHA512",
        ["ML_DSA_44"] = "ML-DSA-44",
        ["ML_DSA_65"] = "ML-DSA-65",
        ["ML_DSA_87"] = "ML-DSA-87",
        ["ML_KEM_512"] = "ML-KEM-512",
        ["ML_KEM_768"] = "ML-KEM-768",
        ["ML_KEM_1024"] = "ML-KEM-1024",
    };

    private static readonly Dictionary<string, string> GoogleSpecs = new(StringComparer.Ordinal)
    {
        // https://cloud.google.com/kms/docs/algorithms: 256-bit AES keys in Galois Counter Mode.
        ["GOOGLE_SYMMETRIC_ENCRYPTION"] = "AES-256-GCM",
        ["AES_128_GCM"] = "AES-128-GCM",
        ["AES_256_GCM"] = "AES-256-GCM",
        ["AES_128_CBC"] = "AES-128-CBC",
        ["AES_256_CBC"] = "AES-256-CBC",
        ["AES_128_CTR"] = "AES-128-CTR",
        ["AES_256_CTR"] = "AES-256-CTR",
        ["AES_256_KWP"] = "AES-256-KWP",
        ["EC_SIGN_P256_SHA256"] = "P-256",
        ["EC_SIGN_P384_SHA384"] = "P-384",
        ["EC_SIGN_SECP256K1_SHA256"] = "secp256k1",
        ["EC_SIGN_ED25519"] = "Ed25519",
        ["KEM_ECDH_P256"] = "P-256",
        ["KEM_ECDH_P384"] = "P-384",
        ["HMAC_SHA1"] = "HMAC-SHA1",
        ["HMAC_SHA224"] = "HMAC-SHA224",
        ["HMAC_SHA256"] = "HMAC-SHA256",
        ["HMAC_SHA384"] = "HMAC-SHA384",
        ["HMAC_SHA512"] = "HMAC-SHA512",
        ["ML_KEM_768"] = "ML-KEM-768",
        ["ML_KEM_1024"] = "ML-KEM-1024",
        ["KEM_XWING"] = "X-Wing",
        ["PQ_SIGN_ML_DSA_44"] = "ML-DSA-44",
        ["PQ_SIGN_ML_DSA_65"] = "ML-DSA-65",
        ["PQ_SIGN_ML_DSA_87"] = "ML-DSA-87",
        ["PQ_SIGN_ML_DSA_44_EXTERNAL_MU"] = "ML-DSA-44",
        ["PQ_SIGN_ML_DSA_65_EXTERNAL_MU"] = "ML-DSA-65",
        ["PQ_SIGN_ML_DSA_87_EXTERNAL_MU"] = "ML-DSA-87",
        ["PQ_SIGN_SLH_DSA_SHA2_128S"] = "SLH-DSA-SHA2-128s",
        ["PQ_SIGN_HASH_SLH_DSA_SHA2_128S_SHA256"] = "hash-slh-dsa-SHA2-128s-with-sha256",
    };

    [GeneratedRegex(@"^RSA_(?:SIGN_(?:PSS|PKCS1)_(2048|3072|4096)_SHA(?:256|512)|SIGN_RAW_PKCS1_(2048|3072|4096)|DECRYPT_OAEP_(2048|3072|4096)_SHA(?:1|256|512))$")]
    private static partial Regex GoogleRsa();
    /// <summary>The adapter writes the type, then the curve or the size: "RSA-HSM 3072", "EC P-256", "oct-HSM 256".</summary>
    [GeneratedRegex(@"^(RSA|EC|oct)(?:-HSM)?(?: (\S+))?$")]
    private static partial Regex AzureType();

    /// <summary>The registry's reading of a key type.</summary>
    /// <param name="keyId">In the China Regions of AWS the default type is another cipher, and the ARN of the key says where it is.</param>
    public static AlgorithmClass Read(string? provider, string? spec, string? keyId = null)
    {
        if (string.IsNullOrWhiteSpace(spec)) return Unknown("", "The list does not say what type of key this is.");
        var name = provider switch
        {
            Aws when spec == "SYMMETRIC_DEFAULT" && keyId?.StartsWith("arn:aws-cn:", StringComparison.Ordinal) == true => "SM4",
            Aws => AwsSpecs.GetValueOrDefault(spec),
            Google when GoogleRsa().Match(spec) is { Success: true } rsa => "RSA-" + rsa.Groups.Values.Skip(1).First(g => g.Success).Value,
            Google => GoogleSpecs.GetValueOrDefault(spec),
            Azure when AzureType().Match(spec) is { Success: true } type => (type.Groups[1].Value, type.Groups[2].Value) switch
            {
                ("RSA", "") => "RSA",
                ("RSA", var size) => "RSA-" + size,
                ("EC", "") => "EC",
                ("EC", "P-256" or "P-384" or "P-521") => type.Groups[2].Value,
                ("EC", "P-256K") => "secp256k1",
                ("oct", "") => "AES",
                ("oct", var size) => "AES-" + size,
                _ => null,
            },
            _ => null,
        };
        return name is null ? Unknown(spec, spec == "EXTERNAL_SYMMETRIC_ENCRYPTION" ? "An external key manager holds this key, and the list does not name its algorithm." : "This key type is not on the list this version knows.")
            : AlgorithmRegistry.ClassifyDeclared(name).Algorithm with { RawName = spec };
    }

    /// <summary>What each service calls a key that signs. Azure lists operations: a key that may also decrypt is judged as one that protects data.</summary>
    public static bool Signs(string? purpose) => purpose is "SIGN_VERIFY" or "ASYMMETRIC_SIGN"
        || (purpose is not null && purpose.Split(", ") is var operations && operations.Contains("sign") && !operations.Contains("decrypt") && !operations.Contains("unwrapKey"));

    private static AlgorithmClass Unknown(string name, string reason) => new(name, null, "unknown", null, CryptoClass.Unknown, [], "unknown", "", reason);
}
