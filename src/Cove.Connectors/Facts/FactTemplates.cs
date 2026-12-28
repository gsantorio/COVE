using System.Text.RegularExpressions;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Facts;

/// <summary>
/// What an owner template may say, beyond the attribute allowlist in <see cref="FactKinds"/>: columns, subject types, value
/// formats, closed vocabularies and identity. The published copies are contracts/schemas/cove.facts-1.schema.json and
/// contracts/templates/facts, and contract tests keep them identical to this class.
/// </summary>
public static class FactTemplates
{
    /// <summary>Columns that precede the attributes in every CSV template, and the fields of a JSON fact beside "attributes".</summary>
    public static readonly IReadOnlyList<string> FixedColumns =
        ["kind", "id", "subjectType", "subjectKey", "product", "release", "validFrom", "validTo", "reference", "evidenceState"];

    /// <summary>The exact CSV header of one kind.</summary>
    public static IReadOnlyList<string> Columns(string kind) => [.. FixedColumns, .. FactKinds.Attributes[kind]];

    /// <summary>How many attributes a template had before columns were added at its end. A file with that shorter header is still read.</summary>
    private static readonly Dictionary<string, int> FormerAttributes = new(StringComparer.Ordinal) { [FactKinds.Designation] = 6, [FactKinds.ModuleValidation] = 9 };

    /// <summary>The kind whose template has this header, today or before columns were added. Null for any other header.</summary>
    public static string? KindOf(IReadOnlyList<string> header) => FactKinds.Attributes.Keys.FirstOrDefault(kind => Columns(kind).SequenceEqual(header, StringComparer.Ordinal)
        || FormerAttributes.TryGetValue(kind, out var former) && Columns(kind).Take(FixedColumns.Count + former).SequenceEqual(header, StringComparer.Ordinal));

    public static readonly IReadOnlyDictionary<string, FactRule> Rules = new Dictionary<string, FactRule>(StringComparer.Ordinal)
    {
        [FactKinds.Designation] = new([FactSubjects.System, FactSubjects.Service], [], [],
            ["highValue", "mission", "environment", "impact", "sensitivityEndDate"]),
        [FactKinds.SoftwareInstall] = new([FactSubjects.Asset], ["product"], ["architecture"], ["release", "category"]),
        [FactKinds.BuildDependency] = new([FactSubjects.Product], ["release", "dependencyName"],
            ["artifactDigest", "dependencyType", "dependencyName", "dependencyVersion"], ["artifactDigest", "dependencyVersion", "dependencyDigest"]),
        [FactKinds.StorageProtection] = new([FactSubjects.System, FactSubjects.Service, FactSubjects.Asset], [], ["dataSet", "medium"],
            ["dataSet", "medium", "encryptionAlgorithm", "keyReference", "wrappingMethod", "hsmReference", "backupProtected"]),
        [FactKinds.SigningTrust] = new([FactSubjects.System, FactSubjects.Service, FactSubjects.Product], ["purpose"], ["purpose"],
            ["signer", "verifier", "trustAnchor", "signatureAlgorithm"]),
        [FactKinds.DataLifetime] = new([FactSubjects.System, FactSubjects.Service], [], ["dataSet"],
            ["dataSet", "protectUntil", "exposedPath", "replacementLeadDays"]),
        [FactKinds.ChangePath] = new([FactSubjects.Product], ["pathKind"], ["pathKind"], ["release", "leadDays"]),
        [FactKinds.ProductLifecycle] = new([FactSubjects.Product], [], ["edition"],
            ["release", "maintainer", "endOfSupportDate", "endOfLifeDate", "supportCommitment"]),
        [FactKinds.SupplierResponse] = new([FactSubjects.Product], ["supplier", "response"], ["supplier", "function"],
            ["release", "function", "explanation", "contact", "nextReviewDate"]),
        [FactKinds.SegmentResponsibility] = new([FactSubjects.ServiceSegment], ["party"], ["party"], ["responsibility", "organization", "contact"]),
        [FactKinds.ModuleValidation] = new([FactSubjects.Product], [], ["validationReference", "operatingEnvironment"],
            ["release", "validationReference", "moduleVersion", "operatingEnvironment", "mode", "status", "assuranceReviewDate"]),
        [FactKinds.PilotResult] = new([FactSubjects.Service, FactSubjects.Product], ["clientBuild", "serverBuild"],
            ["clientBuild", "serverBuild", "algorithm", "testedAt"],
            ["algorithm", "outcome", "latencyMsP50", "latencyMsP95", "clientHelloBytes", "serverFlightBytes", "fallbackObserved", "rollbackCriteria", "testedAt"]),
        [FactKinds.TrainingRequirement] = new([FactSubjects.Role], ["course"], ["course"], ["dueWithinDays"]),
        [FactKinds.TrainingAttendance] = new([FactSubjects.Person], ["course"], ["course"], ["completedOn"]),
        [FactKinds.RoleAssignment] = new([FactSubjects.Person], ["role"], ["role"], []),
        [FactKinds.VpnTunnel] = new([FactSubjects.Asset, FactSubjects.System, FactSubjects.Service], ["tunnelName"], ["tunnelName"],
            ["remoteGateway", "ikeVersion", "keyExchange", "authentication", "encryption", "postQuantumPresharedKey"]),
    };

    /// <summary>Attributes with a closed vocabulary. Every other text attribute is free text.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Vocabularies = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["category"] = ["operatingSystem", "product", "cryptographicProvider"],
        ["party"] = ["customer", "provider"],
        ["response"] = ["plannedUpgrade", "supported", "notSupported", "noResponse", "other"],
        ["outcome"] = ["passed", "failed", "inconclusive"],
        ["pathKind"] = ["configuration", "code", "equipment", "supplier"],
        ["purpose"] = ["identity", "software", "firmware", "update"],
        ["fips199"] = ["low", "moderate", "high"],
        ["softwareType"] = ["cots", "gots", "other"],
        ["hosting"] = ["agency", "commercialCloud", "governmentCloud", "hybrid"],
        ["ikeVersion"] = ["1", "2"],
        ["authentication"] = IkeAuthentication.All,
        ["usesPresharedKey"] = ["yes", "no"],
        ["postQuantumPresharedKey"] = ["yes", "optional", "no"],
    };

    public static readonly IReadOnlySet<string> Dates = new HashSet<string>(StringComparer.Ordinal)
    {
        "sensitivityEndDate", "installDate", "lastInventoryAt", "protectUntil", "releaseDate", "endOfSupportDate", "endOfLifeDate",
        "nextReviewDate", "committedDate", "assuranceReviewDate", "sunsetDate", "testedAt", "completedOn",
    };

    public static readonly IReadOnlySet<string> Booleans = new HashSet<string>(StringComparer.Ordinal)
    {
        "highValue", "criticalFunction", "backupProtected", "anchorUpdatable", "needsOutage", "needsSupplier", "needsEquipment", "fallbackObserved", "rolledBack",
    };

    public static readonly IReadOnlySet<string> WholeNumbers = new HashSet<string>(StringComparer.Ordinal)
    {
        "keyRotationDays", "protectYears", "replacementLeadDays", "leadDays", "dueWithinDays",
        "latencyMsP50", "latencyMsP95", "baselineLatencyMsP50", "clientHelloBytes", "serverFlightBytes", "lifetimeSeconds",
    };

    public static readonly IReadOnlySet<string> Digests = new HashSet<string>(StringComparer.Ordinal) { "artifactDigest", "dependencyDigest" };

    /// <summary>
    /// Attributes that name a key, a key store or an algorithm, and beside which a key could be pasted. They hold a label, slot, key ID or name,
    /// never the key.
    /// </summary>
    public static readonly IReadOnlySet<string> KeyReferences = new HashSet<string>(StringComparer.Ordinal)
    {
        "keyReference", "hsmReference", "tunnelName", "keyExchange", "additionalKeyExchanges", "encryption", "integrity",
    };

    /// <summary>
    /// The state of a fact that states none. A supplier's answer is a claim and an owner's statement is a declaration.
    /// Nothing defaults to tested: a pilot result says so itself.
    /// </summary>
    public static string DefaultState(string kind) => kind == FactKinds.SupplierResponse ? EvidenceState.Claimed : EvidenceState.Declared;

    public static IReadOnlyList<string> PermittedStates(string kind) => kind switch
    {
        FactKinds.SupplierResponse => [EvidenceState.Claimed],
        FactKinds.PilotResult => [EvidenceState.Declared, EvidenceState.Claimed, EvidenceState.Tested],
        _ => [EvidenceState.Declared, EvidenceState.Claimed],
    };

    /// <summary>
    /// Finds what is probably a key where a reference belongs: 32 or more hexadecimal digits, also when separated by colons or
    /// spaces, padded base64, or a long mixed run. A UUID with hyphens passes. A short or disguised key cannot be recognized.
    /// </summary>
    public static bool LooksLikeKeyMaterial(string text)
    {
        if (HexKey.IsMatch(text) || PaddedBase64.IsMatch(text)) return true;
        foreach (var run in EncodedRun.EnumerateMatches(text))
            foreach (var piece in UnseparatedRun.EnumerateMatches(text.AsSpan(run.Index, run.Length)))
            {
                var part = text.AsSpan(run.Index + piece.Index, piece.Length);
                if (part.ContainsAnyInRange('A', 'Z') && part.ContainsAnyInRange('a', 'z') && part.ContainsAnyInRange('0', '9')) return true;
            }
        return false;
    }

    private const RegexOptions Linear = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private static readonly Regex HexKey = new("([0-9A-Fa-f][: ]?){32}", Linear);
    private static readonly Regex PaddedBase64 = new("[A-Za-z0-9+/_-]{20,}={1,2}", Linear);
    private static readonly Regex EncodedRun = new("[A-Za-z0-9+/_-]{40,}", Linear);
    private static readonly Regex UnseparatedRun = new("[A-Za-z0-9+]{16,}", Linear);
}

/// <param name="Subjects">Subject types the kind accepts.</param>
/// <param name="Required">Fields without which the statement has no meaning. A row that lacks one is rejected.</param>
/// <param name="Discriminator">Attributes that, with kind, subject, product and release, identify a fact that has no id.</param>
/// <param name="Expected">Owner inputs that planning needs. An absent one is recorded as not stated, never filled in.</param>
public sealed record FactRule(IReadOnlyList<string> Subjects, IReadOnlyList<string> Required, IReadOnlyList<string> Discriminator, IReadOnlyList<string> Expected);
