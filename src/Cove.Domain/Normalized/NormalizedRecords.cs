using System.Text.Json.Serialization;

namespace Cove.Domain.Normalized;

/// <summary>
/// Source-neutral records produced by connector adapters and consumed by the import pipeline.
/// Adapters populate only allowlisted fields. Absent values stay null (unknown); adapters never guess.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SystemRecord), RecordKinds.System)]
[JsonDerivedType(typeof(ServiceRecord), RecordKinds.Service)]
[JsonDerivedType(typeof(AssetRecord), RecordKinds.Asset)]
[JsonDerivedType(typeof(DeploymentRecord), RecordKinds.Deployment)]
[JsonDerivedType(typeof(ServiceSegmentRecord), RecordKinds.ServiceSegment)]
[JsonDerivedType(typeof(RelationshipRecord), RecordKinds.Relationship)]
[JsonDerivedType(typeof(FlowRecord), RecordKinds.Flow)]
[JsonDerivedType(typeof(EndpointReportRecord), RecordKinds.EndpointReport)]
[JsonDerivedType(typeof(CaptureHealthRecord), RecordKinds.CaptureHealth)]
[JsonDerivedType(typeof(UpstreamPolicyRecord), RecordKinds.UpstreamPolicy)]
[JsonDerivedType(typeof(ScanResultRecord), RecordKinds.ScanResult)]
[JsonDerivedType(typeof(CipherInventoryRecord), RecordKinds.CipherInventory)]
[JsonDerivedType(typeof(CertificateRecord), RecordKinds.Certificate)]
[JsonDerivedType(typeof(CertificateUseRecord), RecordKinds.CertificateUse)]
[JsonDerivedType(typeof(BomDocumentRecord), RecordKinds.BomDocument)]
[JsonDerivedType(typeof(BomComponentRecord), RecordKinds.BomComponent)]
[JsonDerivedType(typeof(BomDependencyRecord), RecordKinds.BomDependency)]
[JsonDerivedType(typeof(SupplierStatementRecord), RecordKinds.SupplierStatement)]
[JsonDerivedType(typeof(EvidenceFactRecord), RecordKinds.EvidenceFact)]
public abstract record NormalizedRecord
{
    /// <summary>Stable key in the source's own namespace (for example a CMDB sys_id or "run_id/flow_id").</summary>
    public required string NativeKey { get; init; }
    /// <summary>Source revision identifier, or a digest of canonical allowed fields when the source has none.</summary>
    public required string SourceRevision { get; init; }
    /// <summary>"source" when the source supplied the revision, "digest" when derived.</summary>
    public required string RevisionMethod { get; init; }
    /// <summary>Numeric ordering of revisions of the same record when the source provides one.</summary>
    public long? RevisionOrder { get; init; }
    /// <summary>Effective observation time with source precision (UTC). Never the ingest time.</summary>
    public DateTimeOffset? ObservedAt { get; init; }
    /// <summary>Original UTC offset text when the source supplied a non-UTC time.</summary>
    public string? OriginalOffset { get; init; }
    /// <summary>Lower-case hex SHA-256 over the canonical allowlisted fields of this record.</summary>
    public required string ContentDigest { get; init; }
    /// <summary>Permitted locator within the source document or page, for example "line:12".</summary>
    public required string RowLocator { get; init; }
    /// <summary>Specific reasons why any field is uncertain or absent.</summary>
    public IReadOnlyList<string> Uncertainty { get; init; } = [];
}

public static class RecordKinds
{
    public const string System = "system";
    public const string Service = "service";
    public const string Asset = "asset";
    public const string Deployment = "deployment";
    public const string ServiceSegment = "serviceSegment";
    public const string Relationship = "relationship";
    public const string Flow = "flow";
    public const string EndpointReport = "endpointReport";
    public const string CaptureHealth = "captureHealth";
    public const string UpstreamPolicy = "upstreamPolicy";
    public const string ScanResult = "scanResult";
    public const string CipherInventory = "cipherInventory";
    public const string Certificate = "certificate";
    public const string CertificateUse = "certificateUse";
    public const string BomDocument = "bomDocument";
    public const string BomComponent = "bomComponent";
    public const string BomDependency = "bomDependency";
    public const string SupplierStatement = "supplierStatement";
    public const string EvidenceFact = "evidenceFact";
}

public sealed record OwnerRef(string? Name, string? Reference, string? SupportGroup);

public sealed record SystemRecord : NormalizedRecord
{
    public required string Name { get; init; }
    public string? SystemClass { get; init; }
    public string? Environment { get; init; }
    public string? Lifecycle { get; init; }
    public string? Criticality { get; init; }
    public bool? HighValue { get; init; }
    public DateOnly? DataSensitivityEndDate { get; init; }
    public OwnerRef? Owner { get; init; }
    /// <summary>Site code as stated by the source. The pipeline compares it with the registered source's site; it never selects the site.</summary>
    public string? StatedSiteCode { get; init; }
}

public sealed record ServiceRecord : NormalizedRecord
{
    public required string Name { get; init; }
    public string? SystemNativeKey { get; init; }
    public string? BusinessImpact { get; init; }
    public string? Environment { get; init; }
    public string? Lifecycle { get; init; }
    public OwnerRef? Owner { get; init; }
    public string? StatedSiteCode { get; init; }
}

public sealed record EndpointSpec(string? Hostname, int Port, string Transport, string? Protocol);

public sealed record AssetRecord : NormalizedRecord
{
    public required string Name { get; init; }
    /// <summary>workstation, server, gateway, loadBalancer, database, other.</summary>
    public string? AssetClass { get; init; }
    public string? OperatingSystem { get; init; }
    public string? SystemNativeKey { get; init; }
    /// <summary>Owner-defined client group label, for example "payroll-clients".</summary>
    public string? ClientGroup { get; init; }
    public IReadOnlyList<string> Hostnames { get; init; } = [];
    public IReadOnlyList<string> Addresses { get; init; } = [];
    public IReadOnlyList<EndpointSpec> Endpoints { get; init; } = [];
    public string? StatedSiteCode { get; init; }
}

/// <summary>An inventory statement that a product release is installed on an asset. Never implies runtime use.</summary>
public sealed record DeploymentRecord : NormalizedRecord
{
    public required string AssetNativeKey { get; init; }
    public required string Product { get; init; }
    public string? Release { get; init; }
    public string? Provider { get; init; }
    /// <summary>Process image names this product runs as, when the source states it (for example "java.exe").</summary>
    public IReadOnlyList<string> ProcessNames { get; init; } = [];
    public required string EvidenceState { get; init; }
    /// <summary>Digest of the installed artifact ("sha256:..."), when the inventory states one.</summary>
    public string? ArtifactDigest { get; init; }
}

/// <summary>One hop of a service path. A gateway's client-facing and backend connections are separate segments.</summary>
public sealed record ServiceSegmentRecord : NormalizedRecord
{
    public required string ServiceNativeKey { get; init; }
    public required int Sequence { get; init; }
    public required string Name { get; init; }
    /// <summary>Native key of the initiating asset, when it is a single asset.</summary>
    public string? InitiatorAssetNativeKey { get; init; }
    /// <summary>Client group label when the initiator is a population of clients.</summary>
    public string? InitiatorClientGroup { get; init; }
    public required string TargetAssetNativeKey { get; init; }
    public required EndpointSpec TargetEndpoint { get; init; }
    public string? CustomerResponsibility { get; init; }
    public string? ProviderResponsibility { get; init; }
}

public sealed record RelationshipRecord : NormalizedRecord
{
    public required string ParentNativeKey { get; init; }
    public required string ChildNativeKey { get; init; }
    public required string RelationType { get; init; }
}

public sealed record ProcessRef(string? Name, string? Path, long? Pid);

/// <summary>One revision of one logical connection as seen by one sensor. The logical flow is (lineage, runId, flowId).</summary>
public sealed record FlowRecord : NormalizedRecord
{
    /// <summary>Upstream database identity that scopes run and flow IDs (Cipherazzi database_id).</summary>
    public required string Lineage { get; init; }
    public required string RunId { get; init; }
    public required string FlowId { get; init; }
    /// <summary>Sensor host that observed the connection. Observing a connection does not identify the remote process.</summary>
    public required string Computer { get; init; }
    public DateTimeOffset? FirstSeen { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
    public string? SourceAddress { get; init; }
    public int? SourcePort { get; init; }
    public string? DestinationAddress { get; init; }
    public int? DestinationPort { get; init; }
    public string? Transport { get; init; }
    /// <summary>Protocol family as named upstream (tls_name may describe a non-TLS protocol).</summary>
    public string? Protocol { get; init; }
    public string? ProtocolVersion { get; init; }
    public string? Sni { get; init; }
    public string? Alpn { get; init; }
    public string? ConnectionState { get; init; }
    public string? CipherSuiteId { get; init; }
    public string? CipherSuiteName { get; init; }
    public string? SelectedGroup { get; init; }
    public string? SelectedGroupId { get; init; }
    public IReadOnlyList<string> OfferedGroups { get; init; } = [];
    public string? KeyExchange { get; init; }
    public string? Encryption { get; init; }
    public int? KeyBits { get; init; }
    /// <summary>Certificate/authentication family as reported upstream. Not a handshake signature.</summary>
    public string? Authentication { get; init; }
    /// <summary>Handshake signature scheme when visible; null when encrypted or unobserved.</summary>
    public string? HandshakeSignature { get; init; }
    public string? CertificateSha256 { get; init; }
    public ProcessRef? SourceProcess { get; init; }
    public ProcessRef? DestinationProcess { get; init; }
    public required string HandshakeCompletion { get; init; }
    public required string PeerVerification { get; init; }
    public required string ObservedRole { get; init; }
    public IReadOnlyList<string> CaptureQuality { get; init; } = [];
    public required string EvidenceState { get; init; }
    public required string Method { get; init; }
}

/// <summary>An endpoint provider's reported result. Kept distinct from packet evidence.</summary>
public sealed record EndpointReportRecord : NormalizedRecord
{
    public required string Lineage { get; init; }
    public required string RunId { get; init; }
    public required string EventId { get; init; }
    public required string Computer { get; init; }
    public string? Provider { get; init; }
    public string? ReportKind { get; init; }
    public string? Result { get; init; }
    public bool? Success { get; init; }
    public bool? PeerVerified { get; init; }
    public string? Peer { get; init; }
    public int? Port { get; init; }
    public string? Protocol { get; init; }
    public string? Cipher { get; init; }
    public string? SelectedGroup { get; init; }
    public string? SignatureScheme { get; init; }
    /// <summary>Upstream correlation to a flow in the same run, when the source proves it.</summary>
    public string? CorrelatedFlowId { get; init; }
    public IReadOnlyList<string> CaptureQuality { get; init; } = [];
}

public sealed record CaptureHealthRecord : NormalizedRecord
{
    public required string Lineage { get; init; }
    public required string RunId { get; init; }
    public required string Computer { get; init; }
    public string? CaptureSource { get; init; }
    public string? Status { get; init; }
    public string? ProcessStatus { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? StoppedAt { get; init; }
    /// <summary>Loss and limit counters by upstream name (capture_lost, queue_lost, truncated, ...).</summary>
    public IReadOnlyDictionary<string, long> Counters { get; init; } = new Dictionary<string, long>();
}

/// <summary>An upstream tool's policy decision, recorded as attributed input. It is never a COVE assessment.</summary>
public sealed record UpstreamPolicyRecord : NormalizedRecord
{
    public required string Lineage { get; init; }
    public required string Computer { get; init; }
    public string? RunId { get; init; }
    public string? FlowId { get; init; }
    public string? EndpointEventId { get; init; }
    public required string PolicyName { get; init; }
    public required string Status { get; init; }
    public int? IssueCount { get; init; }
    public IReadOnlyList<string> Issues { get; init; } = [];
}
