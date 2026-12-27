namespace Cove.Domain.Normalized;

// Gate G2 record kinds. Registered on NormalizedRecord with the G1 kinds.

/// <summary>
/// One scanner result for one target service in one scan. A negative result is limited to the tested path and time.
/// An offer is capability evidence only; production adoption needs separate observation.
/// </summary>
public sealed record ScanResultRecord : NormalizedRecord
{
    /// <summary>Original scan identity. It is retained when the same scan reaches COVE by more than one route.</summary>
    public required string ScanId { get; init; }
    public string? ScanName { get; init; }
    public string? Repository { get; init; }
    public string? Scanner { get; init; }
    public string? TargetHostname { get; init; }
    public string? TargetAddress { get; init; }
    public int? Port { get; init; }
    public string? Transport { get; init; }
    /// <summary>Service name as the scanner reported it (for example "www").</summary>
    public string? Service { get; init; }
    public required string PluginId { get; init; }
    public string? PluginName { get; init; }
    public string? PluginVersion { get; init; }
    public string? Severity { get; init; }
    /// <summary>One of <see cref="ScanResultKinds"/>.</summary>
    public required string ResultKind { get; init; }
    /// <summary>Names exactly as the scanner reported them. Classification happens later, against the registry.</summary>
    public IReadOnlyList<string> OfferedGroups { get; init; } = [];
    /// <summary>
    /// What else the same connections showed, by function: the signature of a TLS handshake, or the host keys, ciphers and MACs an SSH
    /// server lists. An SSH name has <see cref="Classification.AlgorithmRegistry.Ssh"/> as its protocol. Empty when the source reports none.
    /// </summary>
    public IReadOnlyList<InventoryItem> Items { get; init; } = [];
    /// <summary>The scanner's own description of what and how it tested, limited to permitted text.</summary>
    public string? TestContext { get; init; }
    /// <summary>current or mitigated, when the source distinguishes them.</summary>
    public string? State { get; init; }
    /// <summary>Attachment the plugin refers to. Presence is never assumed.</summary>
    public string? AttachmentName { get; init; }
    public string? AttachmentId { get; init; }
    /// <summary>true when the bytes were received, false when the source says they are missing, null when unknown.</summary>
    public bool? AttachmentPresent { get; init; }
    public required string EvidenceState { get; init; }
    public required string Method { get; init; }
}

public static class ScanResultKinds
{
    public const string PqcOffered = "pqcOffered";
    public const string PqcNotOffered = "pqcNotOffered";
    public const string CipherInventory = "cipherInventory";
    public const string Other = "other";
    public static readonly IReadOnlyList<string> All = [PqcOffered, PqcNotOffered, CipherInventory, Other];
}

/// <summary>One named algorithm, group, suite or protocol version listed by a scanner inventory.</summary>
public sealed record InventoryItem(string Function, string Name, string? RawId, string? ProtocolVersion);

/// <summary>
/// Structured cipher inventory for one scanned target (Tenable plugin 277652 attachment or a manual upload).
/// <see cref="FormatStatus"/> says whether the layout was verified against a real sample.
/// </summary>
public sealed record CipherInventoryRecord : NormalizedRecord
{
    public required string ScanId { get; init; }
    public string? TargetHostname { get; init; }
    public string? TargetAddress { get; init; }
    public int? Port { get; init; }
    public string? Transport { get; init; }
    public required string PluginId { get; init; }
    public string? PluginVersion { get; init; }
    public required string ParserVersion { get; init; }
    /// <summary>synthetic (COVE-owned example layout), verified (derived from a sanitized real sample) or pending (unknown layout; nothing extracted).</summary>
    public required string FormatStatus { get; init; }
    public IReadOnlyList<InventoryItem> Items { get; init; } = [];
    public required string EvidenceState { get; init; }
    public required string Method { get; init; }
}

/// <summary>Public certificate metadata. Never the certificate bytes, never a private key.</summary>
public sealed record CertificateRecord : NormalizedRecord
{
    /// <summary>Lower-case hex SHA-256 fingerprint of the DER certificate.</summary>
    public required string Sha256 { get; init; }
    public string? SubjectCommonName { get; init; }
    public IReadOnlyList<string> SubjectAlternativeNames { get; init; } = [];
    public string? IssuerCommonName { get; init; }
    public string? IssuerSha256 { get; init; }
    public string? SerialNumber { get; init; }
    public DateTimeOffset? NotBefore { get; init; }
    public DateTimeOffset? NotAfter { get; init; }
    public string? SubjectKeyAlgorithm { get; init; }
    public int? SubjectKeyBits { get; init; }
    public string? SubjectKeyParameters { get; init; }
    public string? SignatureAlgorithm { get; init; }
    public string? Template { get; init; }
    /// <summary>issued (an authority's record), observed (seen in use) or declared.</summary>
    public required string Origin { get; init; }
    public required string EvidenceState { get; init; }
}

/// <summary>A proven use of a certificate: which flow or endpoint presented it, in what role and chain position.</summary>
public sealed record CertificateUseRecord : NormalizedRecord
{
    public required string Sha256 { get; init; }
    /// <summary>serverLeaf, clientLeaf, intermediate or root.</summary>
    public required string Role { get; init; }
    public int? ChainPosition { get; init; }
    public string? Lineage { get; init; }
    public string? RunId { get; init; }
    public string? FlowId { get; init; }
    public string? EndpointEventId { get; init; }
    public string? Hostname { get; init; }
    public int? Port { get; init; }
    public required string EvidenceState { get; init; }
    public required string Method { get; init; }
}

/// <summary>Identity of one bill of materials document. <c>bom-ref</c> values are scoped to it.</summary>
public sealed record BomDocumentRecord : NormalizedRecord
{
    public string? SerialNumber { get; init; }
    public int? DocumentVersion { get; init; }
    public required string SpecVersion { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public string? RootBomRef { get; init; }
    public string? RootName { get; init; }
    public string? RootVersion { get; init; }
    public string? SupplierName { get; init; }
    /// <summary>Digest of the described artifact ("sha256:..."), when the document states one.</summary>
    public string? ArtifactDigest { get; init; }
    public int ComponentCount { get; init; }
    public int DependencyCount { get; init; }
    /// <summary>bom-refs referenced but not defined in the document.</summary>
    public IReadOnlyList<string> UnresolvedReferences { get; init; } = [];
    /// <summary>True when the document carried a signature. COVE never treats it as valid over modified content.</summary>
    public bool HadSignature { get; init; }
    public required string EvidenceState { get; init; }
}

/// <summary>One component of a BOM. A library in an artifact is a declared dependency, not execution or negotiation.</summary>
public sealed record BomComponentRecord : NormalizedRecord
{
    /// <summary>NativeKey of the owning <see cref="BomDocumentRecord"/>.</summary>
    public required string DocumentKey { get; init; }
    public required string BomRef { get; init; }
    public string? ParentBomRef { get; init; }
    /// <summary>CycloneDX component type (application, library, cryptographic-asset, ...).</summary>
    public required string ComponentType { get; init; }
    public required string Name { get; init; }
    public string? Version { get; init; }
    public string? Group { get; init; }
    public string? Purl { get; init; }
    public string? Cpe { get; init; }
    public IReadOnlyDictionary<string, string> Hashes { get; init; } = new Dictionary<string, string>();
    /// <summary>algorithm, certificate, protocol or related-crypto-material, for cryptographic assets.</summary>
    public string? CryptoAssetType { get; init; }
    public string? Oid { get; init; }
    public string? Primitive { get; init; }
    public string? ParameterSetIdentifier { get; init; }
    public string? Curve { get; init; }
    public string? Mode { get; init; }
    public string? Padding { get; init; }
    public IReadOnlyList<string> CryptoFunctions { get; init; } = [];
    public int? ClassicalSecurityLevel { get; init; }
    public int? NistQuantumSecurityLevel { get; init; }
    public string? ProtocolType { get; init; }
    public string? ProtocolVersion { get; init; }
    public IReadOnlyList<string> CipherSuites { get; init; } = [];
    public string? CertificateSubject { get; init; }
    public string? CertificateIssuer { get; init; }
    public DateTimeOffset? CertificateNotBefore { get; init; }
    public DateTimeOffset? CertificateNotAfter { get; init; }
    public string? SignatureAlgorithmRef { get; init; }
    public string? SubjectPublicKeyRef { get; init; }
    /// <summary>Type and identifier of related material. Material values are rejected at parse time.</summary>
    public string? RelatedMaterialType { get; init; }
    public string? RelatedMaterialId { get; init; }
    public int? RelatedMaterialSize { get; init; }
    /// <summary>The algorithm of related material, such as that of a public key.</summary>
    public string? RelatedMaterialAlgorithmRef { get; init; }
    /// <summary>Where the tool that wrote the BOM found this: a path, with its line when it has one. The first of <see cref="Places"/>.</summary>
    public string? FirstPlace { get; init; }
    public int Places { get; init; }
    /// <summary>Policy-approved extension properties only.</summary>
    public IReadOnlyDictionary<string, string> SafeProperties { get; init; } = new Dictionary<string, string>();
    /// <summary>Sanitized original component JSON, kept so a same-version export can round-trip permitted content.</summary>
    public string? PermittedJson { get; init; }
    public required string EvidenceState { get; init; }
}

/// <summary>One dependency entry of a BOM.</summary>
public sealed record BomDependencyRecord : NormalizedRecord
{
    public required string DocumentKey { get; init; }
    public required string Ref { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = [];
    public IReadOnlyList<string> Provides { get; init; } = [];
}

/// <summary>A supplier's release-specific statement. It is a claim and never changes observed use.</summary>
public sealed record SupplierStatementRecord : NormalizedRecord
{
    public required string Supplier { get; init; }
    public required string Product { get; init; }
    public string? Release { get; init; }
    /// <summary>plannedUpgrade, supported, notSupported, noResponse or other.</summary>
    public required string StatementKind { get; init; }
    public string? TargetRelease { get; init; }
    public DateOnly? CommittedDate { get; init; }
    public string? Capability { get; init; }
    public string? Reference { get; init; }
    public DateOnly? FollowUpDate { get; init; }
    public required string EvidenceState { get; init; }
}
