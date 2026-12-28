namespace Cove.Domain.Normalized;

/// <summary>
/// One statement about one subject, supplied by an inventory export or an owner template.
/// The kind fixes which attributes are allowed (<see cref="FactKinds.Attributes"/>). A fact is evidence in its stated
/// state only: an installed product is not runtime use, a supplier claim is not a test, and nothing here holds a secret.
/// </summary>
public sealed record EvidenceFactRecord : NormalizedRecord
{
    /// <summary>One of <see cref="FactKinds"/>.</summary>
    public required string FactKind { get; init; }
    /// <summary>One of <see cref="FactSubjects"/>.</summary>
    public required string SubjectType { get; init; }
    /// <summary>The subject as the source names it: a system, service or segment name, a host name, a certificate fingerprint, a person's account ID, a role name.</summary>
    public required string SubjectKey { get; init; }
    /// <summary>Product the fact is about, when it is about one.</summary>
    public string? Product { get; init; }
    /// <summary>Exact release, edition or build of <see cref="Product"/>. Never a range.</summary>
    public string? Release { get; init; }
    /// <summary>Allowlisted attributes for this kind, keyed by camelCase name. Values are text exactly as supplied, after trimming. Absent means not stated.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new SortedDictionary<string, string>(StringComparer.Ordinal);
    public DateOnly? ValidFrom { get; init; }
    public DateOnly? ValidTo { get; init; }
    /// <summary>Where the statement comes from: a ticket, document or contract reference. Never a URL with credentials.</summary>
    public string? Reference { get; init; }
    public required string EvidenceState { get; init; }
}

public static class FactSubjects
{
    public const string System = "system";
    public const string Service = "service";
    public const string ServiceSegment = "serviceSegment";
    public const string Asset = "asset";
    public const string Product = "product";
    public const string Certificate = "certificate";
    public const string Person = "person";
    public const string Role = "role";
    /// <summary>A sign-in provider, a service or a domain as its own file names it. Never in an owner template, so not in <see cref="All"/>.</summary>
    public const string Identity = "identity";
    /// <summary>A key in a key service that nothing ties to a system. Its subject key is the ID the service gives it.</summary>
    public const string Key = "key";
    public static readonly IReadOnlyList<string> All = [System, Service, ServiceSegment, Asset, Product, Certificate, Person, Role, Key];
}

/// <summary>Kinds of fact and the attributes each one may carry. An attribute that is not listed is refused, not stored.</summary>
public static class FactKinds
{
    /// <summary>FR-03. Subject: system or service.</summary>
    public const string Designation = "designation";
    /// <summary>FR-09. An installed OS, product or cryptographic provider on a device. Subject: asset.</summary>
    public const string SoftwareInstall = "softwareInstall";
    /// <summary>FR-10. A build, library or container dependency of a deployed release, by digest. Subject: product.</summary>
    public const string BuildDependency = "buildDependency";
    /// <summary>FR-11. Storage or backup protection. Key references only, never key material. Subject: system, service or asset.</summary>
    public const string StorageProtection = "storageProtection";
    /// <summary>FR-12. Who signs, who verifies and which trust anchor. Subject: system, service or product.</summary>
    public const string SigningTrust = "signingTrust";
    /// <summary>FR-22 input. How long the data must stay protected. Subject: system or service.</summary>
    public const string DataLifetime = "dataLifetime";
    /// <summary>FR-24. A way to make the change for a release. Subject: product.</summary>
    public const string ChangePath = "changePath";
    /// <summary>FR-25. Edition, lifecycle dates, maintainer and support commitment. Subject: product.</summary>
    public const string ProductLifecycle = "productLifecycle";
    /// <summary>FR-26. A supplier's answer per release and function. Subject: product.</summary>
    public const string SupplierResponse = "supplierResponse";
    /// <summary>FR-28. Who is responsible for a segment. Subject: serviceSegment.</summary>
    public const string SegmentResponsibility = "segmentResponsibility";
    /// <summary>FR-29. A module validation. Subject: product.</summary>
    public const string ModuleValidation = "moduleValidation";
    /// <summary>FR-35. A pilot result for one client build and one server build. Subject: service or product.</summary>
    public const string PilotResult = "pilotResult";
    /// <summary>FR-06. A course a role must take. Subject: role.</summary>
    public const string TrainingRequirement = "trainingRequirement";
    /// <summary>FR-06. A course a person attended. Subject: person.</summary>
    public const string TrainingAttendance = "trainingAttendance";
    /// <summary>FR-06. A person holding a role. Subject: person.</summary>
    public const string RoleAssignment = "roleAssignment";

    /// <summary>A VPN tunnel and its IKE settings. Whether preshared keys are used, never a key. Subject: the gateway (asset), a system or a service.</summary>
    public const string VpnTunnel = "vpnTunnel";

    /// <summary>What a sign-in or domain file states about its signatures, as read by its own connector. No owner template has it, so it is not in <see cref="Attributes"/>.</summary>
    public const string IdentitySignatures = "identitySignatures";
    /// <summary><c>items</c> is a JSON list of <see cref="IdentityItem"/>.</summary>
    public static readonly IReadOnlyList<string> IdentityAttributes = ["origin", "name", "items"];

    /// <summary>What a connector may state: the attributes of an owner template or of an export of another product, or those of a sign-in file.</summary>
    public static IReadOnlyList<string>? Permitted(string kind) => kind == IdentitySignatures ? IdentityAttributes : kind == InstalledCertificate ? InstalledCertificateAttributes : All.GetValueOrDefault(kind);

    /// <summary>A key as its key service lists it: what it is and never the key. Subject: key, or the system its tag names. No owner template has it.</summary>
    public const string CryptographicKey = "cryptographicKey";

    /// <summary>The kinds an owner template can state.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Attributes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        [Designation] = ["highValue", "mission", "environment", "impact", "sensitivityEndDate", "approvedBy",
            // What auditors ask for beside it: DORA (criticalFunction) and the federal inventory (the rest).
            "criticalFunction", "fismaId", "fips199", "hvaId", "softwareType", "softwareVendor", "hosting", "cloudProvider", "dataTypes"],
        [SoftwareInstall] = ["category", "publisher", "provider", "edition", "architecture", "installDate", "lastInventoryAt", "inventoryClass", "deviceId", "siteCode"],
        [BuildDependency] = ["artifactDigest", "dependencyName", "dependencyVersion", "dependencyDigest", "dependencyType", "buildId"],
        [StorageProtection] = ["dataSet", "medium", "encryptionAlgorithm", "keyReference", "wrappingMethod", "hsmReference", "hsmModel", "backupProtected", "backupLocationClass", "keyRotationDays"],
        [SigningTrust] = ["purpose", "signer", "verifier", "trustAnchor", "signatureAlgorithm", "trustAnchorAlgorithm", "updatePath", "anchorUpdatable"],
        [DataLifetime] = ["dataSet", "protectUntil", "protectYears", "exposedPath", "replacementLeadDays"],
        [ChangePath] = ["pathKind", "leadDays", "needsOutage", "needsSupplier", "needsEquipment", "notes"],
        [ProductLifecycle] = ["edition", "maintainer", "releaseDate", "endOfSupportDate", "endOfLifeDate", "supportCommitment"],
        [SupplierResponse] = ["supplier", "function", "response", "explanation", "contact", "nextReviewDate", "targetRelease", "committedDate"],
        [SegmentResponsibility] = ["party", "responsibility", "organization", "contact", "agreementReference"],
        [ModuleValidation] = ["validationReference", "standard", "moduleName", "moduleVersion", "operatingEnvironment", "mode", "status", "assuranceReviewDate", "assuranceReviewer",
            // Two more lines of the certificate at NIST: until when it is active, and what it lists, post-quantum algorithms among them.
            "sunsetDate", "approvedAlgorithms"],
        [PilotResult] = ["clientBuild", "serverBuild", "algorithm", "outcome", "latencyMsP50", "latencyMsP95", "baselineLatencyMsP50", "clientHelloBytes", "serverFlightBytes", "fallbackObserved", "rollbackCriteria", "rolledBack", "testedAt"],
        [TrainingRequirement] = ["course", "dueWithinDays"],
        [TrainingAttendance] = ["course", "completedOn", "provider"],
        [RoleAssignment] = ["role", "team"],
        [VpnTunnel] = ["tunnelName", "localGateway", "remoteGateway", "ikeVersion", "keyExchange", "additionalKeyExchanges", "authentication", "encryption", "integrity",
            "usesPresharedKey", "postQuantumPresharedKey", "lifetimeSeconds"],
    };

    /// <summary>The kinds that only an export of another product brings.</summary>
    private static readonly Dictionary<string, IReadOnlyList<string>> Imported = new(StringComparer.Ordinal)
    {
        [CryptographicKey] = ["provider", "keyId", "keyName", "keySpec", "usage", "state", "createdAt", "rotation", "nextRotationAt", "protection", "inHsm"],
    };

    /// <summary>Every kind there can be, with its attributes.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> All = Attributes.Concat(Imported).ToDictionary(StringComparer.Ordinal);

    /// <summary>
    /// A certificate that a tool found in a store on a machine. Subject: certificate, by the SHA-1 fingerprint the tool gives. Only an import
    /// makes one, so it is no template and not in <see cref="Attributes"/>.
    /// </summary>
    public const string InstalledCertificate = "installedCertificate";
    private static readonly IReadOnlyList<string> InstalledCertificateAttributes =
        ["machine", "subjectCommonName", "issuerCommonName", "serialNumber", "notBefore", "notAfter", "keyAlgorithm", "keySize", "signatureAlgorithm"];

    public static bool IsKnown(string? kind) => kind is not null && Attributes.ContainsKey(kind);

    /// <summary>Attribute names that look like they hold a secret. A template or export carrying one is refused whole.</summary>
    public static bool LooksSecret(string name) =>
        name.Contains("password", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("privateKey", StringComparison.OrdinalIgnoreCase) || name.Contains("keyMaterial", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("pin", StringComparison.OrdinalIgnoreCase) && name.Length <= 4;
}
