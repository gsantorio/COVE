namespace Cove.Domain.Entities;

// Gate G2 persistence model: scope, scanner and declared evidence, policy, findings, work and reports.

// ---------- Scope ----------

/// <summary>An approved, expiring removal of one system from the eligible population. The system stays discoverable.</summary>
public sealed class ScopeExclusion : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SystemId { get; set; }
    public required string Reason { get; set; }
    /// <summary>requested, approved, rejected, expired or revoked.</summary>
    public required string Status { get; set; }
    public required string RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? ApprovalReference { get; set; }
    public DateTimeOffset? EffectiveFrom { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>A collection area every eligible system (optionally of one class) must have fresh evidence in.</summary>
public sealed class CoverageRequirement : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public string? SystemClass { get; set; }
    /// <summary>When set, the requirement applies only to systems with this criticality.</summary>
    public string? Criticality { get; set; }
    /// <summary>scanner or observation. Inventory defines the population and is not an area.</summary>
    public required string Area { get; set; }
    public int FreshnessHours { get; set; }
}

// ---------- Scanner, certificate, BOM and supplier evidence ----------

public sealed class ScanResult : NativeEntity
{
    /// <summary>scanResult or cipherInventory.</summary>
    public required string RecordKind { get; set; }
    public required string ScanId { get; set; }
    public string? Repository { get; set; }
    public required string PluginId { get; set; }
    public string? PluginName { get; set; }
    public string? PluginVersion { get; set; }
    public required string ResultKind { get; set; }
    public string? TargetHostname { get; set; }
    public string? TargetAddress { get; set; }
    public int? Port { get; set; }
    public string? Transport { get; set; }
    public string? Severity { get; set; }
    public string? State { get; set; }
    public string? OfferedGroupsJson { get; set; }
    public string? ItemsJson { get; set; }
    public string? TestContext { get; set; }
    /// <summary>What the source said about this result beyond its kind: why, what is weak, and advice for the owner. A JSON list of sentences.</summary>
    public string? NotesJson { get; set; }
    public string? AttachmentName { get; set; }
    public bool? AttachmentPresent { get; set; }
    public string? FormatStatus { get; set; }
    public required string EvidenceState { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public Guid? AssetId { get; set; }
    public Guid? EndpointId { get; set; }
    public string MatchStatus { get; set; } = "unresolved";
    public string? MatchReasons { get; set; }
}

public sealed class Certificate : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Sha256 { get; set; }
    public string? SubjectCommonName { get; set; }
    public string? SubjectAlternativeNamesJson { get; set; }
    public string? IssuerCommonName { get; set; }
    public string? IssuerSha256 { get; set; }
    public string? SerialNumber { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public DateTimeOffset? NotAfter { get; set; }
    public string? SubjectKeyAlgorithm { get; set; }
    public int? SubjectKeyBits { get; set; }
    public string? SignatureAlgorithm { get; set; }
    public string? Template { get; set; }
    public required string Origin { get; set; }
    public required string EvidenceState { get; set; }
    public Guid SourceInstanceId { get; set; }
    public Guid? CurrentRevisionId { get; set; }
    public DateTimeOffset FirstKnownAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>When the last connection that reported this certificate was removed. Set back to null when one reports it again.</summary>
    public DateTimeOffset? RetiredAt { get; set; }
}

/// <summary>An evidenced binding of a certificate to a flow or endpoint. Absence means "no observed binding", not "unused".</summary>
public sealed class CertificateUse : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid? CertificateId { get; set; }
    public required string Sha256 { get; set; }
    public required string Role { get; set; }
    public int? ChainPosition { get; set; }
    public Guid? FlowId { get; set; }
    public Guid? EndpointId { get; set; }
    public string? Hostname { get; set; }
    public int? Port { get; set; }
    public required string EvidenceState { get; set; }
    public required string Method { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public Guid SourceRevisionId { get; set; }
    public Guid SourceInstanceId { get; set; }
    /// <summary>Source identity of the flow this use belongs to, kept so the link can be made when the flow arrives later.</summary>
    public string? FlowLineage { get; set; }
    public string? FlowRunId { get; set; }
    public string? FlowKey { get; set; }
    /// <summary>When the connection that reported this use was removed.</summary>
    public DateTimeOffset? RetiredAt { get; set; }
}

public sealed class BomDocument : NativeEntity
{
    public string? SerialNumber { get; set; }
    public int? DocumentVersion { get; set; }
    public required string SpecVersion { get; set; }
    public DateTimeOffset? CreatedAtSource { get; set; }
    public string? RootBomRef { get; set; }
    public string? RootName { get; set; }
    public string? RootVersion { get; set; }
    public string? SupplierName { get; set; }
    public string? ArtifactDigest { get; set; }
    public int ComponentCount { get; set; }
    public int DependencyCount { get; set; }
    public string? UnresolvedReferencesJson { get; set; }
    public bool HadSignature { get; set; }
    /// <summary>Deployed release this BOM describes, when matched by digest or a reviewed mapping.</summary>
    public Guid? DeploymentId { get; set; }
    /// <summary>none, digest or reviewed.</summary>
    public string MatchMethod { get; set; } = "none";
    public string? MatchDecidedBy { get; set; }
}

public sealed class BomComponent : NativeEntity
{
    public Guid DocumentId { get; set; }
    public required string BomRef { get; set; }
    public string? ParentBomRef { get; set; }
    public required string ComponentType { get; set; }
    public required string Name { get; set; }
    public string? Version { get; set; }
    public string? Purl { get; set; }
    public string? CryptoAssetType { get; set; }
    public string? Primitive { get; set; }
    public string? ParameterSetIdentifier { get; set; }
    /// <summary>COVE classification of the declared algorithm, by function. Null for non-cryptographic components.</summary>
    public string? Classification { get; set; }
    /// <summary>Full normalized record JSON (allowlisted fields only).</summary>
    public required string DetailJson { get; set; }
}

public sealed class BomDependency : NativeEntity
{
    public Guid DocumentId { get; set; }
    public required string Ref { get; set; }
    public required string DependsOnJson { get; set; }
    public string? ProvidesJson { get; set; }
}

public sealed class SupplierStatement : NativeEntity
{
    public required string Supplier { get; set; }
    public required string Product { get; set; }
    public string? Release { get; set; }
    public required string StatementKind { get; set; }
    public string? TargetRelease { get; set; }
    public DateOnly? CommittedDate { get; set; }
    public string? Capability { get; set; }
    public string? Reference { get; set; }
    public DateOnly? FollowUpDate { get; set; }
    public required string EvidenceState { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
}

// ---------- Matching review ----------

/// <summary>A reviewer's decision on a match candidate. Keyed by stable source identity so it survives reimport.</summary>
public sealed class MatchDecision : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid MatchCandidateId { get; set; }
    /// <summary>Stable subject identity: "flow:{sourceCode}:{lineage}/{run}/{flow}".</summary>
    public required string SubjectKey { get; set; }
    public required string Aspect { get; set; }
    /// <summary>confirm, reject or reverse.</summary>
    public required string Decision { get; set; }
    public Guid? ChosenAssetId { get; set; }
    public Guid? ChosenEndpointId { get; set; }
    public required string Reviewer { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Set when a later decision replaces this one. History is never deleted.</summary>
    public DateTimeOffset? SupersededAt { get; set; }
}

/// <summary>Two inventory records judged to be one asset. Both source records are kept; the merge can be reversed.</summary>
public sealed class AssetMerge : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SurvivingAssetId { get; set; }
    public Guid MergedAssetId { get; set; }
    /// <summary>active or reversed.</summary>
    public required string Status { get; set; }
    public required string DecidedBy { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public required string Reason { get; set; }
    public string? ReversedBy { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public string? ReverseReason { get; set; }
}

// ---------- Policy ----------

public sealed class PolicyProfile : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? OwnerName { get; set; }
    /// <summary>Jurisdiction or contract reference.</summary>
    public string? Reference { get; set; }
    /// <summary>True for development profiles that are not a real obligation. Shown wherever results appear.</summary>
    public bool Fictional { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PolicyVersion : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid ProfileId { get; set; }
    public int Number { get; set; }
    /// <summary>draft, approved, active or retired.</summary>
    public required string Status { get; set; }
    /// <summary>Rule document (contracts/schemas/cove.policy-rules-1.schema.json). Data only; never evaluated as code.</summary>
    public required string RulesJson { get; set; }
    public string? Reasoning { get; set; }
    public required string RegistryVersion { get; set; }
    public DateTimeOffset? EffectiveFrom { get; set; }
    public DateTimeOffset? EffectiveTo { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    /// <summary>Set while the active version waits for a second person to confirm that it is retired, and kept once it is.</summary>
    public string? RetireRequestedBy { get; set; }
    public DateTimeOffset? RetireRequestedAt { get; set; }
    public string? RetireReason { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>A dated, frozen sample: window, data cutoff and the exact flow revisions and matches known then.</summary>
public sealed class Snapshot : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public long Number { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset WindowFrom { get; set; }
    public DateTimeOffset WindowTo { get; set; }
    public DateTimeOffset DataCutoff { get; set; }
    /// <summary>building, ready or failed.</summary>
    public required string Status { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Last good run per source, registry and mapping versions, exclusions in force.</summary>
    public string? MetadataJson { get; set; }
    /// <summary>Metrics computed from the frozen rows when the snapshot was taken.</summary>
    public string? SummaryJson { get; set; }
    public string? ContentDigest { get; set; }
    public string PublicId => "snp-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class SnapshotFlow : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SnapshotId { get; set; }
    public Guid FlowId { get; set; }
    public Guid FlowRevisionId { get; set; }
    public Guid? ServiceId { get; set; }
    public Guid? SegmentId { get; set; }
    public string? ClientGroup { get; set; }
    public string? ClientRelease { get; set; }
    public required string MatchStatus { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public string? SelectedGroup { get; set; }
    public required string KeyClass { get; set; }
    public required string Completion { get; set; }
    public string? HandshakeSignature { get; set; }
}

/// <summary>One evaluation of one rule on one subject. Immutable; records the policy version and evidence used.</summary>
public sealed class Assessment : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid PolicyVersionId { get; set; }
    public required string RuleKey { get; set; }
    public required string Purpose { get; set; }
    public Guid? ServiceId { get; set; }
    public Guid? SegmentId { get; set; }
    public string? ClientGroup { get; set; }
    /// <summary>Stable subject key shared with <see cref="Finding.Key"/>.</summary>
    public required string SubjectKey { get; set; }
    /// <summary>pass, fail, insufficientEvidence, conflictingEvidence, notApplicable or applicabilityPending.</summary>
    public required string Result { get; set; }
    public required string Reason { get; set; }
    /// <summary>IDs of the flows (or other evidence) that support the result.</summary>
    public required string SupportingJson { get; set; }
    public string? GapsJson { get; set; }
    /// <summary>The certificates and scan results behind the result, when it does not rest on connections alone. Null when there are none.</summary>
    public string? EvidenceJson { get; set; }
    public int SampleCount { get; set; }
    public int FailingCount { get; set; }
    public DateTimeOffset WindowFrom { get; set; }
    public DateTimeOffset WindowTo { get; set; }
    public DateTimeOffset DataCutoff { get; set; }
    public Guid? SnapshotId { get; set; }
    /// <summary>True for a draft tested against a snapshot. Simulations never change findings.</summary>
    public bool Simulated { get; set; }
    public Guid? FindingId { get; set; }
    /// <summary>manual, import, verification or simulation.</summary>
    public required string Trigger { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// ---------- Findings, work and exceptions ----------

public sealed class Finding : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public long Number { get; set; }
    /// <summary>Stable key: site, subject or service segment, cryptographic purpose, policy family and logical rule.</summary>
    public required string Key { get; set; }
    public Guid ProfileId { get; set; }
    public required string RuleKey { get; set; }
    public required string PolicyFamily { get; set; }
    public required string Purpose { get; set; }
    public Guid? ServiceId { get; set; }
    public Guid? SegmentId { get; set; }
    public string? ClientGroup { get; set; }
    public required string Title { get; set; }
    /// <summary>open, assigned, inProgress, awaitingVerification or verifiedClosed.</summary>
    public required string Status { get; set; }
    public required string CurrentResult { get; set; }
    public Guid? CurrentAssessmentId { get; set; }
    public DateTimeOffset FirstDetectedAt { get; set; }
    public DateTimeOffset LastAssessedAt { get; set; }
    /// <summary>Observation time of the newest failing evidence. Retained when evidence later expires.</summary>
    public DateTimeOffset? LastFailureObservedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Time of the recorded corrective change. Only evidence observed after it can verify or regress the finding.</summary>
    public DateTimeOffset? EvidenceFloor { get; set; }
    public int ReopenCount { get; set; }
    public string? NextActionJson { get; set; }
    public uint RowVersion { get; set; }
    public string PublicId => "fnd-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class FindingEvent : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid FindingId { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Actor { get; set; }
    /// <summary>detected, assessed, assigned, statusChanged, exceptionRequested, exceptionApproved, exceptionExpired, verified, reopened, lateEvidence.</summary>
    public required string Kind { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string? Note { get; set; }
    public string? DetailsJson { get; set; }
    /// <summary>What COVE knew when this happened (data cutoff of the triggering assessment).</summary>
    public DateTimeOffset? KnownAsOf { get; set; }
}

/// <summary>One distinct corrective change. Several findings may share it; cost is counted once here.</summary>
public sealed class WorkItem : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public long Number { get; set; }
    /// <summary>investigation, configurationChange, upgrade, replacement, retirement or riskReview.</summary>
    public required string Type { get; set; }
    public required string Title { get; set; }
    /// <summary>open, assigned, inProgress, awaitingVerification or verifiedClosed.</summary>
    public required string Status { get; set; }
    public string? Assignee { get; set; }
    public string? AssigneeName { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Blockers { get; set; }
    public string? ChangeReference { get; set; }
    public DateTimeOffset? ChangeRecordedAt { get; set; }
    /// <summary>Who recorded the change. The verifier must be someone else.</summary>
    public string? Implementer { get; set; }
    public string? VerifiedBy { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public decimal? EstimatedHours { get; set; }
    public decimal? HourlyRate { get; set; }
    public decimal? DirectCost { get; set; }
    public string? Currency { get; set; }
    public string? CostConfidence { get; set; }
    /// <summary>Caller-supplied key that makes creation safe to retry.</summary>
    public string? RequestKey { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint RowVersion { get; set; }
    public string PublicId => "wk-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class WorkItemFinding : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid WorkItemId { get; set; }
    public Guid FindingId { get; set; }
    /// <summary>Cleared when the finding is detached or reopened onto a new item. One active item per finding.</summary>
    public bool Active { get; set; } = true;
    public DateTimeOffset LinkedAt { get; set; }
}

public sealed class WorkItemEvent : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid WorkItemId { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Actor { get; set; }
    public required string Action { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string? Note { get; set; }
}

/// <summary>A risk acceptance. It never creates a pass and the underlying result stays visible.</summary>
public sealed class ExceptionDecision : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public long Number { get; set; }
    public Guid FindingId { get; set; }
    /// <summary>requested, approved, rejected, expired or revoked.</summary>
    public required string Status { get; set; }
    public required string RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public required string Justification { get; set; }
    public string? CompensatingMeasures { get; set; }
    public string? ResidualExposure { get; set; }
    public string? ApprovalReference { get; set; }
    public string? DecisionMaker { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateOnly? ReviewDate { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? ExpiredAt { get; set; }
    public uint RowVersion { get; set; }
    public string PublicId => "exc-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

// ---------- Reports ----------

public sealed class ReportDefinition : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Name { get; set; }
    /// <summary>executiveReadiness, ownerActions, evidenceRegister, certificates, suppliers, exceptions, dataQuality, connectorHealth, baselineComparison, inventory or cbom.</summary>
    public required string Kind { get; set; }
    /// <summary>pdf, xlsx, csv, json or cyclonedx.</summary>
    public required string Format { get; set; }
    public string? FiltersJson { get; set; }
    public int? ScheduleMinutes { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public string? Audience { get; set; }
    public bool Enabled { get; set; } = true;
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ReportJob : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public long Number { get; set; }
    public Guid? DefinitionId { get; set; }
    public required string Kind { get; set; }
    public required string Format { get; set; }
    /// <summary>queued, running, succeeded or failed.</summary>
    public required string Status { get; set; }
    public required string RequestedBy { get; set; }
    public Guid? SnapshotId { get; set; }
    public string? ParametersJson { get; set; }
    /// <summary>Scope snapshot, window, timezone, data cutoff, last good run per source, policy and mapping versions, audience, exclusions, generation time.</summary>
    public string? MetadataJson { get; set; }
    public string? ObjectRef { get; set; }
    public string? Sha256 { get; set; }
    public long? Length { get; set; }
    public int? RowCount { get; set; }
    public string? FailureCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string PublicId => "rpt-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}
