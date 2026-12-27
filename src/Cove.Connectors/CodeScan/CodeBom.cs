using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>A review as its bill of materials needs it.</summary>
public sealed record CodeBomSource(Guid Id, string Name, DateTimeOffset ReviewedAt, string? RepositoryUrl, string? RepositoryRef, string RuleSetVersion, string RegistryVersion, string? LibraryListVersion, string? CutReason,
    IReadOnlyList<CodeFinding> Findings, IReadOnlyList<CodeLibrary> Libraries);

/// <summary>One asset of a review: an algorithm for one use, or the keys written in one file.</summary>
/// <param name="AssetType">One of <see cref="CbomAssetType"/>.</param>
public sealed record CodeAsset<T>(string Key, string AssetType, string Name, string Function, string? Classification, bool Weak, string? UnknownReason, IReadOnlyList<T> Rows);

/// <summary>
/// Writes a review as CycloneDX 1.6: one cryptographic asset for each algorithm with the places it was found, and each library as a
/// component. A key in the code and a use without a name are no algorithm, so they are only counted.
/// </summary>
public static partial class CodeBom
{
    private const string Root = "code";
    private const string Spec = CycloneDxSchemas.V16;
    /// <summary>A protocol version is an asset of its own kind.</summary>
    private static readonly HashSet<string> ProtocolRules = [.. CodeRules.Current.Rules.Where(r => r.Read == "protocol").Select(r => r.Id)];

    private const string KeyInTheCode = "Key written in the code";
    private const string NotNamed = "Algorithm not named";

    /// <summary>One name of a finding, with what makes this one weak and not another of the same list.</summary>
    private sealed record Use(string Algorithm, CodeFinding Finding, string? Weakness, string? Reason);

    /// <summary>
    /// The assets of a review for the list of cryptography lists. Unlike <see cref="Export"/> by default, one algorithm used in two ways is two
    /// assets, and so are two key sizes; a key in the code and a use without a name are assets too.
    /// </summary>
    /// <param name="finding">What a row says, for rows that stand for several findings.</param>
    public static IReadOnlyList<CodeAsset<T>> AssetsOf<T>(IEnumerable<T> rows, Func<T, CodeFinding> finding) =>
        [.. rows.SelectMany(row => EachUseOf(finding(row)).Select(use => (Row: row, Use: use))).GroupBy(x => KeyOf(x.Use), StringComparer.Ordinal).Select(g =>
        {
            var uses = g.Select(x => x.Use).ToList();
            var verdict = Known(Verdict(uses), uses[0]);
            var reason = uses.Select(u => u.Finding.UnknownReason).FirstOrDefault(r => r is not null) ?? (verdict == CryptoClass.Unknown ? "There is no verdict for this algorithm." : null);
            var weak = uses.Any(u => u.Weakness is not null);
            return new CodeAsset<T>(g.Key, TypeOf(uses[0]), Named(uses[0]), uses[0].Finding.Function, verdict, weak, reason, [.. g.Select(x => x.Row)]);
        })];

    /// <summary>The verdict that asks for the most work, when one name was judged in two ways.</summary>
    private static string? Verdict(IEnumerable<Use> uses) => uses.Select(u => u.Finding.Classification).MinBy(c => Cbom.Rank(c, false));

    /// <summary>Only a key in the code has no verdict. Anything else without one is not known.</summary>
    private static string? Known(string? verdict, Use use) => verdict ?? (IsKey(use) ? null : CryptoClass.Unknown);

    private static bool IsKey(Use use) => use.Finding.Function == CodeFunction.HardCodedKey;
    private static string TypeOf(Use use) => IsKey(use) ? CbomAssetType.Key : ProtocolRules.Contains(use.Finding.RuleId) && use.Finding.Algorithm is not null ? CbomAssetType.Protocol : CbomAssetType.Algorithm;

    private static bool SaysSize(Use use) => use.Finding.KeyBits is not { } bits || use.Finding.Algorithm is null || use.Algorithm.Contains(bits.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    /// <summary>C# and Node name only the hash of an HMAC, and two rows named SHA1 would look like one asset twice.</summary>
    private static string Named(Use use) => IsHmac(use) && !CodeAdvice.NamesHmac(use.Algorithm) ? "HMAC-" + use.Algorithm : SaysSize(use) ? use.Algorithm : $"{use.Algorithm} ({use.Finding.KeyBits} bits)";
    private static bool IsHmac(Use use) => use.Finding.Algorithm is not null && CodeAdvice.IsHmac(use.Finding.RuleId, use.Algorithm);

    private static string KeyOf(Use use)
    {
        // Key.pem and key.pem can be two files.
        if (IsKey(use)) return Cbom.KeyOf(CbomAssetType.Key, use.Finding.Path, use.Finding.Function);
        // Bills and scans give a protocol version no use, so it has none here.
        if (TypeOf(use) == CbomAssetType.Protocol) return Cbom.KeyOf(CbomAssetType.Protocol, Cbom.BareProtocol(CodeRules.Current.Names.GetValueOrDefault(use.Algorithm, use.Algorithm)), null);
        // An HMAC is not its hash: what breaks the hash does not break it.
        var hmac = IsHmac(use);
        var written = hmac ? CodeAdvice.WithoutHmac(use.Algorithm) : use.Algorithm;
        // The code's own name for it, such as NID_X9_62_prime256v1 or DiffieHellman, in the words of everyone else.
        var known = CodeRules.Current.Names.GetValueOrDefault(written, written);
        var name = (hmac ? "hmac" : "") + Cbom.Canonical(AlgorithmRegistry.ClassifyDeclared(known).Algorithm, known) + (SaysSize(use) ? "" : use.Finding.KeyBits!.Value.ToString(CultureInfo.InvariantCulture));
        return Cbom.KeyOf(TypeOf(use), use.Finding.Algorithm is null ? "" : name, use.Finding.Function);
    }

    private static IEnumerable<Use> EachUseOf(CodeFinding finding) =>
        finding.Function == CodeFunction.HardCodedKey ? [new(KeyInTheCode, finding, null, null)]
        : finding.Algorithm is null ? [new(NotNamed, finding, finding.Weakness, finding.WeaknessReason)]
        : UsesOf(finding);

    /// <param name="eachUse">One component for each of <see cref="AssetsOf"/>, so that the document has as many assets as the list says.</param>
    public static BomExport Export(CodeBomSource review, string identitySeed, DateTimeOffset createdAt, bool eachUse = false)
    {
        var key = $"code-review/{review.Id:N}";
        var places = new Dictionary<string, IReadOnlyList<BomPlace>>(StringComparer.Ordinal);
        var components = new List<BomComponentRecord>();
        BomComponentRecord Record(string bomRef, string type, string name) => new()
        {
            NativeKey = $"{key}#{bomRef}",
            SourceRevision = "1",
            RevisionMethod = "source",
            ContentDigest = "",
            RowLocator = bomRef,
            DocumentKey = key,
            BomRef = bomRef,
            ComponentType = type,
            Name = name,
            EvidenceState = Domain.Vocabulary.EvidenceState.Declared,
        };

        var uses = review.Findings.SelectMany(f => eachUse ? EachUseOf(f) : UsesOf(f)).ToList();
        // The same words as the page and the CSV: a line that already offers a quantum-safe group is not told to add one.
        var lines = new CodeLineAdvice(review.Findings.Select(f => (f.Path, f.Line, f.RuleId, f.Function, f.Classification, f.Weakness is not null)));
        foreach (var group in uses.GroupBy(u => eachUse ? (KeyOf(u), "", false) : (u.Algorithm.ToLowerInvariant(), u.Finding.Classification ?? "", ProtocolRules.Contains(u.Finding.RuleId))))
        {
            var bomRef = $"crypto:{components.Count + 1}";
            var (type, classification) = (TypeOf(group.First()), eachUse ? Known(Verdict(group), group.First()) : Verdict(group));
            var (name, functions) = (eachUse ? Named(group.First()) : group.First().Algorithm, group.Select(u => u.Finding.Function).ToHashSet(StringComparer.Ordinal));
            var sizes = group.Select(u => u.Finding.KeyBits).Distinct().ToList();
            var directions = group.Select(u => u.Finding.Algorithm is null ? lines.For(u.Finding) : lines.For(u.Finding with { Algorithm = u.Algorithm, Weakness = u.Weakness, WeaknessReason = u.Reason }, u.Algorithm != u.Finding.Algorithm)).ToList();
            components.Add(Record(bomRef, "cryptographic-asset", Safe(name) ?? "Name not shown") with
            {
                CryptoAssetType = type == CbomAssetType.Key ? "related-crypto-material" : type,
                ProtocolType = type == CbomAssetType.Protocol ? "tls" : null,
                RelatedMaterialType = type == CbomAssetType.Key ? "unknown" : null,
                Primitive = Primitive(group.All(IsHmac) ? "HMAC-" + name : name, classification, functions),
                ParameterSetIdentifier = sizes is [{ } only] ? only.ToString(CultureInfo.InvariantCulture) : null,
                NistQuantumSecurityLevel = type == CbomAssetType.Algorithm ? Level(CodeAdvice.Judged(group.First().Finding, group.First().Algorithm), classification, sizes is [{ } size] ? size : null) : null,
                SafeProperties = Properties(("cove:code:verdict", classification), ("cove:code:weakness", group.Select(u => u.Weakness).OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault()),
                    ("cove:code:problem", Joined(" ", directions.Select(d => d.Problem))), ("cove:code:advice", Joined(" ", directions.Select(d => d.Advice))),
                    ("cove:code:standard", Joined(", ", directions.SelectMany(d => d.Standard?.Split(", ") ?? []).Order(StringComparer.Ordinal)))),
            });
            places[bomRef] = [.. group.Select(u => new BomPlace(u.Finding.Path, u.Finding.Line, u.Finding.Function + (u.Finding.KeyBits is { } bits ? $", {bits} bits" : "")))];
        }
        foreach (var group in WithVersions(review.Libraries).GroupBy(l => (l.Ecosystem, Key: KeyOf(l), l.Version)))
        {
            var bomRef = $"library:{components.Count + 1}";
            var library = group.First();
            var exact = ExactVersion(library);
            var (space, name) = Parts(library);
            components.Add(Record(bomRef, "library", name) with
            {
                Group = space,
                Version = exact,
                Purl = Purl(library, exact),
                SafeProperties = Properties(("cove:code:libraryKind", library.Kind), ("cove:code:purpose", library.Purpose), ("cove:code:versionAsWritten", exact is null ? library.Version : null)),
            });
            places[bomRef] = [.. group.Select(l => new BomPlace(l.DeclaredIn))];
        }

        var cutLists = review.Findings.Count(f => f.Algorithm?.EndsWith('…') == true);
        var notComplete = string.Join(' ', new[] { review.CutReason, cutLists == 0 ? null : "Some long lists of algorithms were cut, so names at their end are missing." }.OfType<string>());
        if (notComplete.Length > ComponentShapes.MaxName) notComplete = notComplete[..(ComponentShapes.MaxName - 1)] + "…";
        var root = Record(Root, "application", Safe(review.Name) ?? "Code review") with
        {
            SafeProperties = Properties(("cove:code:reviewedAt", review.ReviewedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)), ("cove:code:repository", review.RepositoryUrl), ("cove:code:ref", review.RepositoryRef),
                ("cove:code:rules", review.RuleSetVersion), ("cove:code:algorithms", review.RegistryVersion), ("cove:code:libraryList", review.LibraryListVersion), ("cove:code:notComplete", notComplete.Length == 0 ? null : notComplete),
                ("cove:code:listsCut", cutLists == 0 ? null : cutLists.ToString(CultureInfo.InvariantCulture)),
                ("cove:code:keysInTheCode", Count(f => f.Function == CodeFunction.HardCodedKey)), ("cove:code:usesWithoutAName", Count(f => f.Function != CodeFunction.HardCodedKey && f.Algorithm is null))),
        };
        string Count(Func<CodeFinding, bool> which) => review.Findings.Count(which).ToString(CultureInfo.InvariantCulture);
        var refs = components.Select(c => c.BomRef).ToList();
        components.Insert(0, root);
        var document = new BomDocumentRecord
        {
            NativeKey = key,
            SourceRevision = "1",
            RevisionMethod = "source",
            ContentDigest = review.Id.ToString("N"),
            RowLocator = "review",
            SpecVersion = Spec,
            RootBomRef = Root,
            ComponentCount = components.Count,
            DependencyCount = 1,
            EvidenceState = Domain.Vocabulary.EvidenceState.Declared,
        };
        var dependency = new BomDependencyRecord { NativeKey = key + "#uses", SourceRevision = "1", RevisionMethod = "source", ContentDigest = "", RowLocator = Root, DocumentKey = key, Ref = Root, DependsOn = refs };
        return CycloneDxExporter.Export(new(document, components, [dependency]), new(Spec, identitySeed, createdAt, places));
    }

    /// <summary>
    /// A setting that offers several algorithms is one finding and as many uses. The finding says that one of them is weak today, and the
    /// registry says which. When it knows none of them as weak, all of them stay marked. When a name was cut off, that one can be the weak
    /// one, so none is marked: <c>cove:code:notComplete</c> says that names are missing.
    /// </summary>
    private static IEnumerable<Use> UsesOf(CodeFinding finding)
    {
        if (finding.Function == CodeFunction.HardCodedKey || finding.Algorithm is not { } written) return [];
        if (!written.Contains(", ", StringComparison.Ordinal)) return [new(written, finding, finding.Weakness, finding.WeaknessReason)];
        // The last name of a list that was too long is cut off.
        var all = written.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var names = all.Where(n => !n.EndsWith('…')).ToList();
        if (finding.Weakness is null) return names.Select(n => new Use(n, finding, null, null));
        var judged = names.Select(n => (Name: n, Class: CodeAdvice.Judged(finding, n))).ToList();
        return judged.Exists(n => n.Class.Weakness is not null) ? judged.Select(n => new Use(n.Name, finding, n.Class.Weakness, n.Class.WeaknessReason))
            : names.Count < all.Length ? names.Select(n => new Use(n, finding, null, null))
            : names.Select(n => new Use(n, finding, finding.Weakness, finding.WeaknessReason));
    }

    /// <summary>One spelling for one package. In Go a new major version is another module.</summary>
    private static string KeyOf(CodeLibrary library) => library.Ecosystem == CodeEcosystem.Go ? library.Name : CodeLibraries.KeyOf(library.Ecosystem, library.Name);

    /// <summary>
    /// With central package management a .csproj names a package and Directory.Packages.props its version. A declaration without a version
    /// takes the one the review has for that library. With several versions, which one is meant is not known, so it stays without.
    /// </summary>
    private static IEnumerable<CodeLibrary> WithVersions(IReadOnlyList<CodeLibrary> libraries)
    {
        var versions = libraries.Where(l => l.Version is not null).ToLookup(l => (l.Ecosystem, KeyOf(l)), l => l.Version);
        return libraries.Select(l => l.Version is null && versions[(l.Ecosystem, KeyOf(l))].Distinct(StringComparer.Ordinal).ToList() is [var only] ? l with { Version = only } : l);
    }

    /// <summary>
    /// The security category of a named parameter set. Zero is the schema's word for "meets none of the levels". A verdict from before a name
    /// was known keeps the category empty.
    /// </summary>
    internal static int? Level(AlgorithmClass algorithm, string? classification, int? keyBits = null) =>
        classification == CryptoClass.Classical ? 0 : algorithm.Classification == classification ? AlgorithmRegistry.SecurityCategory(algorithm, keyBits) : null;

    /// <summary>The words are those of the CycloneDX schema.</summary>
    internal static string? Primitive(string name, string? classification, HashSet<string> functions)
    {
        bool Has(params string[] parts) => parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        if (classification == CryptoClass.HashFunction)
            return Has("PBKDF2", "HKDF", "Argon2", "scrypt", "bcrypt") ? "kdf" : Has("KMAC", "Poly1305") || CodeAdvice.NamesHmac(name) ? "mac" : Has("SHAKE", "XOF") ? "xof" : "hash";
        if (classification == CryptoClass.Symmetric)
            return Has("GCM", "CCM", "POLY1305", "Ascon") ? "ae" : Has("RC4", "ARCFOUR", "ChaCha20", "Salsa20") ? "stream-cipher"
                : Has("AES", "DES", "Blowfish", "BF-", "CAST5", "Twofish", "Camellia", "ARIA", "SEED", "SM4", "IDEA", "RC2") ? "block-cipher" : "unknown";
        // Two signatures in one are a signature. Two key exchanges in one are what the schema calls a combiner.
        if (classification == CryptoClass.Hybrid) return functions.Contains(CodeFunction.Signature) || Has("MLDSA", "ML-DSA") ? "signature" : "combiner";
        if (functions.Contains(CodeFunction.Signature)) return "signature";
        if (functions.Contains(CodeFunction.KeyExchange)) return classification == CryptoClass.PostQuantum ? "kem" : "key-agree";
        return functions.Contains(CodeFunction.Encryption) && classification == CryptoClass.Classical ? "pke" : "unknown";
    }

    /// <summary>The version when the file names one and not a range or a variable.</summary>
    private static string? ExactVersion(CodeLibrary library)
    {
        var written = library.Version;
        if (written is null) return null;
        if (library.Ecosystem == CodeEcosystem.PyPi && written.StartsWith("==", StringComparison.Ordinal)) written = written.TrimStart('=').Trim();
        if (library.Ecosystem == CodeEcosystem.NuGet && written.StartsWith('[') && written.EndsWith(']')) written = written[1..^1];
        return (library.Ecosystem == CodeEcosystem.Npm ? ThreeParts() : OneVersion()).IsMatch(written) ? written : null;
    }

    [GeneratedRegex(@"\Av?[0-9][A-Za-z0-9.+-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex OneVersion();
    /// <summary>In npm "5" and "5.2" are ranges.</summary>
    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+(?:[-+][A-Za-z0-9.+-]+)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex ThreeParts();

    private static (string? Space, string Name) Parts(CodeLibrary library) => library.Ecosystem switch
    {
        CodeEcosystem.Maven when library.Name.Split(':') is [var space, var name] => (space, name),
        CodeEcosystem.Npm when library.Name.Split('/') is [var space, var name] => (space, name),
        _ => (null, library.Name),
    };

    private static string Purl(CodeLibrary library, string? version)
    {
        var name = library.Ecosystem switch
        {
            CodeEcosystem.PyPi => CodeLibraries.KeyOf(library.Ecosystem, library.Name),
            CodeEcosystem.Maven => library.Name.Replace(':', '/'),
            CodeEcosystem.Go => library.Name.ToLowerInvariant(),
            _ => library.Name,
        };
        var type = library.Ecosystem == CodeEcosystem.Go ? "golang" : library.Ecosystem;
        return $"pkg:{type}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}{(version is null ? "" : "@" + Uri.EscapeDataString(version))}";
    }

    /// <summary>Each text once, as many as one property holds.</summary>
    private static string? Joined(string between, IEnumerable<string?> texts) =>
        texts.OfType<string>().Distinct(StringComparer.Ordinal).Aggregate((string?)null, (all, text) => all is null ? text : all.Length + between.Length + text.Length > ComponentShapes.MaxName ? all : all + between + text);

    internal static Dictionary<string, string> Properties(params (string Name, string? Value)[] all) =>
        all.Where(p => p.Value is not null && Safe(p.Value) is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.Ordinal);

    /// <summary>The exporter refuses a whole document for one text that looks like a secret. Such a text is left out here.</summary>
    internal static string? Safe(string text) => SensitiveText.IsSensitive(text) || text.Any(char.IsControl) || text.Length > ComponentShapes.MaxName ? null : text;
}
