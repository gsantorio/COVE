namespace Cove.Domain.Entities;

/// <summary>Marks rows that belong to exactly one site. Row-level security and query filters key on <see cref="SiteId"/>.</summary>
public interface ISiteScoped
{
    Guid SiteId { get; set; }
}

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>A current-state row projected from the newest revision of one source record. Rebuildable from revisions.</summary>
public abstract class NativeEntity : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SourceInstanceId { get; set; }
    public required string NativeKey { get; set; }
    public DateTimeOffset FirstKnownAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>
    /// When this row stopped counting: a complete authoritative snapshot no longer carried it, its connection was removed,
    /// or another connection's row already stands for the same real thing (see <see cref="SupersededById"/>).
    /// </summary>
    public DateTimeOffset? RetiredAt { get; set; }
    /// <summary>
    /// The row of another connection that stands for the same real thing. Set together with <see cref="RetiredAt"/>, and
    /// always names a row that counts itself. The evidence stays; when that row goes, this one counts again.
    /// </summary>
    public Guid? SupersededById { get; set; }
    public Guid? CurrentRevisionId { get; set; }
    /// <summary>Ordering key of the revision this row reflects (source revision, else observation time).</summary>
    public long CurrentRevisionOrder { get; set; }
    public string? CurrentDigest { get; set; }
}

// ---------- Scope and access ----------

public sealed class Site : Entity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Binds a subject (user, group or machine principal) to one role in one site.</summary>
public sealed class RoleBinding : Entity
{
    public Guid SiteId { get; set; }
    /// <summary>The code of the provider that the person or group belongs to: two providers may have a group of the same name.</summary>
    public string Provider { get; set; } = Account.SettingsProvider;
    /// <summary>user, group or machine.</summary>
    public required string SubjectKind { get; set; }
    public required string Subject { get; set; }
    public string? DisplayName { get; set; }
    public required string Role { get; set; }
    public bool EvidenceEntitlement { get; set; }
    public bool ExportEntitlement { get; set; }
    public bool ApprovalEntitlement { get; set; }
    /// <summary>For machine principals: the only source they may write to.</summary>
    public Guid? SourceInstanceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SystemRecordEntity : NativeEntity
{
    public required string Name { get; set; }
    public string? SystemClass { get; set; }
    public string? Environment { get; set; }
    public string? Lifecycle { get; set; }
    public string? Criticality { get; set; }
    public bool? HighValue { get; set; }
    public DateOnly? DataSensitivityEndDate { get; set; }
}

public sealed class BusinessService : NativeEntity
{
    public required string Name { get; set; }
    public Guid? SystemId { get; set; }
    public string? SystemNativeKey { get; set; }
    public string? BusinessImpact { get; set; }
    public string? Environment { get; set; }
    public string? Lifecycle { get; set; }
}

/// <summary>Effective-dated ownership. A change closes the previous row instead of overwriting it.</summary>
public sealed class OwnerAssignment : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>system or service.</summary>
    public required string SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    /// <summary>service, technical or program.</summary>
    public required string Responsibility { get; set; }
    public string? OwnerName { get; set; }
    public string? OwnerReference { get; set; }
    public string? SupportGroup { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
    public DateTimeOffset? EffectiveTo { get; set; }
    public DateTimeOffset KnownAt { get; set; }
    public Guid? SourceRevisionId { get; set; }
    /// <summary>Who to go to when the owner does not act. Set by a reassignment in COVE.</summary>
    public string? EscalationContact { get; set; }
    /// <summary>Account that recorded a reassignment in COVE. Null for rows projected from a source.</summary>
    public string? AssignedBy { get; set; }
    public string? Reason { get; set; }
}

// ---------- Inventory ----------

public sealed class Asset : NativeEntity
{
    public required string Name { get; set; }
    public string? AssetClass { get; set; }
    public string? OperatingSystem { get; set; }
    public string? ClientGroup { get; set; }
    public Guid? SystemId { get; set; }
    public string? SystemNativeKey { get; set; }
}

/// <summary>An effective-dated name by which an asset is known. A shared name alone never proves identity.</summary>
public sealed class AssetAlias : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid AssetId { get; set; }
    /// <summary>hostname, address or computer.</summary>
    public required string AliasKind { get; set; }
    /// <summary>Lower-cased value.</summary>
    public required string Value { get; set; }
    /// <summary>approved, candidate or rejected.</summary>
    public required string Status { get; set; }
    /// <summary>authoritative (from the source of record) or steward (reviewed decision).</summary>
    public required string Origin { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
}

public sealed class Endpoint : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid AssetId { get; set; }
    /// <summary>Lower-cased hostname or SNI.</summary>
    public string? Hostname { get; set; }
    public int Port { get; set; }
    public required string Transport { get; set; }
    public string? Protocol { get; set; }
    public DateTimeOffset FirstKnownAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    /// <summary>The endpoint of another connection's record that is the same server address. Set together with <see cref="RetiredAt"/>.</summary>
    public Guid? SupersededById { get; set; }
}

public sealed class Deployment : NativeEntity
{
    public Guid? AssetId { get; set; }
    public required string AssetNativeKey { get; set; }
    public required string Product { get; set; }
    public string? Release { get; set; }
    public string? Provider { get; set; }
    /// <summary>Lower-cased process image names separated by '|', with leading and trailing '|'.</summary>
    public string? ProcessNames { get; set; }
    public required string EvidenceState { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    /// <summary>Digest of the installed artifact ("sha256:..."), when the inventory states one. Used to match a BOM to a deployed release.</summary>
    public string? ArtifactDigest { get; set; }
}

public sealed class ServiceSegment : NativeEntity
{
    public Guid? ServiceId { get; set; }
    public required string ServiceNativeKey { get; set; }
    public int Sequence { get; set; }
    public required string Name { get; set; }
    public Guid? InitiatorAssetId { get; set; }
    public string? InitiatorAssetNativeKey { get; set; }
    public string? InitiatorClientGroup { get; set; }
    public Guid? TargetAssetId { get; set; }
    public required string TargetAssetNativeKey { get; set; }
    public Guid? TargetEndpointId { get; set; }
    public string? TargetHostname { get; set; }
    public int TargetPort { get; set; }
    public required string TargetTransport { get; set; }
    public string? TargetProtocol { get; set; }
    public string? CustomerResponsibility { get; set; }
    public string? ProviderResponsibility { get; set; }
}

public sealed class Relationship : NativeEntity
{
    public required string ParentNativeKey { get; set; }
    public required string ChildNativeKey { get; set; }
    public required string RelationType { get; set; }
}

// ---------- Collection ----------

public sealed class SourceInstance : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string AdapterKind { get; set; }
    /// <summary>Bumped when the upstream identity changes (database ID change, rollback); scopes record identity.</summary>
    public int SourceEpoch { get; set; } = 1;
    /// <summary>Evidence states this source may assert, comma separated.</summary>
    public required string PermittedEvidenceStates { get; set; }
    /// <summary>True when this source is the system of record for inventory identity in its site.</summary>
    public bool Authoritative { get; set; }
    public string? ConfigJson { get; set; }
    /// <summary>Reference to a secret held outside the database. Never the secret itself.</summary>
    public string? CredentialReference { get; set; }
    public int? FreshnessLimitMinutes { get; set; }
    public bool Paused { get; set; }
    /// <summary>fixture, live or unverified.</summary>
    public string Verification { get; set; } = "unverified";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Interval between scheduled pulls. Null means manual runs only.</summary>
    public int? ScheduleMinutes { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    /// <summary>Last durably committed pull checkpoint. Advanced in the same transaction as the page it covers.</summary>
    public string? CheckpointJson { get; set; }
    /// <summary>Worker that currently holds the scheduled run, and until when. Claimed with optimistic concurrency.</summary>
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    /// <summary>Set when the connector stopped itself for reconciliation (identity change, rollback, unsupported schema).</summary>
    public string? StoppedReason { get; set; }
    /// <summary>When a person removed this connection. The row stays so that evidence and the audit trail can still name it.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
    public uint RowVersion { get; set; }
}

public sealed class ImportRun : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>Monotonic number behind the public "imp-000042" identifier.</summary>
    public long Number { get; set; }
    public Guid SourceInstanceId { get; set; }
    /// <summary>preview or commit.</summary>
    public required string Mode { get; set; }
    public required string Status { get; set; }
    public required string AdapterKind { get; set; }
    public required string AdapterVersion { get; set; }
    public string? SchemaVersion { get; set; }
    public string? ManifestJson { get; set; }
    /// <summary>SHA-256 of the received bytes.</summary>
    public string? ContentDigest { get; set; }
    public long? ContentLength { get; set; }
    /// <summary>Reference to transient staged bytes; cleared when purged.</summary>
    public string? StagedObjectRef { get; set; }
    public bool CompleteSnapshot { get; set; }
    public required string RequestedBy { get; set; }
    public string? CorrelationId { get; set; }
    public int Total { get; set; }
    public int Accepted { get; set; }
    public int Rejected { get; set; }
    public int Duplicate { get; set; }
    public int Unresolved { get; set; }
    public long? LastSafeOffset { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public Guid? PreviewOfRunId { get; set; }
    /// <summary>upload, manual or scheduled.</summary>
    public string Trigger { get; set; } = "upload";
    /// <summary>For pull runs: incremental or full.</summary>
    public string? PullKind { get; set; }
    /// <summary>The attempt that works on the run now, new each time one starts. An earlier attempt that is still alive can write nothing more.</summary>
    public Guid? AttemptId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public uint RowVersion { get; set; }
    public string PublicId => "imp-" + Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class ImportRowOutcome : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid ImportRunId { get; set; }
    public long Offset { get; set; }
    public required string RowLocator { get; set; }
    public required string Outcome { get; set; }
    public bool Unresolved { get; set; }
    public string? RecordKind { get; set; }
    public string? NativeKey { get; set; }
    public string? Code { get; set; }
    /// <summary>Sanitized. Never contains the rejected value.</summary>
    public string? Message { get; set; }
    public string? Field { get; set; }
}

/// <summary>Validated rows waiting for atomic publication. Purged after the run finishes.</summary>
public sealed class StagedRecord : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid ImportRunId { get; set; }
    public long Offset { get; set; }
    public required string RecordKind { get; set; }
    public required string PayloadJson { get; set; }
}

/// <summary>
/// One immutable revision of one source record: the evidence behind every displayed fact.
/// Identity: (site, source instance, source epoch, record kind, native key, source revision).
/// </summary>
public sealed class SourceRecordRevision : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SourceInstanceId { get; set; }
    public int SourceEpoch { get; set; }
    public required string RecordKind { get; set; }
    public required string NativeKey { get; set; }
    public required string SourceRevision { get; set; }
    public required string RevisionMethod { get; set; }
    public long? RevisionOrder { get; set; }
    public required string ContentDigest { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public string? OriginalOffset { get; set; }
    /// <summary>When COVE came to know this revision. Used for as-of reproduction.</summary>
    public DateTimeOffset IngestedAt { get; set; }
    public Guid ImportRunId { get; set; }
    public required string RowLocator { get; set; }
    /// <summary>original, extract or locatorOnly.</summary>
    public required string Retained { get; set; }
    /// <summary>Permitted, allowlisted extract as canonical JSON.</summary>
    public required string ExtractJson { get; set; }
    /// <summary>Set when a later revision with identical identity but different content arrived; both are kept and isolated.</summary>
    public bool AmbiguousContent { get; set; }
}

/// <summary>A logical connection counted once for negotiation metrics, however many revisions arrive.</summary>
public sealed class Flow : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SourceInstanceId { get; set; }
    public int SourceEpoch { get; set; }
    public required string Lineage { get; set; }
    public required string RunId { get; set; }
    public required string FlowKey { get; set; }
    public required string NativeKey { get; set; }
    public required string Computer { get; set; }
    public DateTimeOffset FirstIngestedAt { get; set; }
    // Identity resolution (rebuildable projection)
    public Guid? ClientAssetId { get; set; }
    public Guid? EndpointId { get; set; }
    public Guid? SegmentId { get; set; }
    public Guid? ServiceId { get; set; }
    public required string MatchStatus { get; set; }
    public string? MatchReasons { get; set; }
    public string? ClientRelease { get; set; }
    public DateTimeOffset? MatchedAt { get; set; }
    // Current-state projection copied from the latest revision (rebuildable)
    public Guid? CurrentRevisionId { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public string? SelectedGroup { get; set; }
    public string? Classification { get; set; }
    public string? HandshakeCompletion { get; set; }
    public int RevisionCount { get; set; }
    /// <summary>When this record stopped counting: another connection reported the same event, or its connection was removed.</summary>
    public DateTimeOffset? RetiredAt { get; set; }
    /// <summary>The record of another connection that this same event is counted under. Null when the connection was removed.</summary>
    public Guid? SupersededById { get; set; }
}

/// <summary>Immutable per-revision observation of a flow.</summary>
public sealed class FlowRevision : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid FlowId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public long RevisionOrder { get; set; }
    public DateTimeOffset IngestedAt { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastSeen { get; set; }
    public string? SourceAddress { get; set; }
    public int? SourcePort { get; set; }
    public string? DestinationAddress { get; set; }
    public int? DestinationPort { get; set; }
    public string? Transport { get; set; }
    public string? Protocol { get; set; }
    public string? ProtocolVersion { get; set; }
    public string? Sni { get; set; }
    public string? CipherSuiteName { get; set; }
    public string? SelectedGroup { get; set; }
    public string? SelectedGroupId { get; set; }
    public required string Classification { get; set; }
    public string? Authentication { get; set; }
    public string? HandshakeSignature { get; set; }
    public string? CertificateSha256 { get; set; }
    public string? ProcessName { get; set; }
    public required string HandshakeCompletion { get; set; }
    public required string PeerVerification { get; set; }
    public required string ObservedRole { get; set; }
    public string? CaptureQuality { get; set; }
    public required string EvidenceState { get; set; }
    public required string Method { get; set; }
    public string? Uncertainty { get; set; }
}

public sealed class EndpointReport : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SourceInstanceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public required string NativeKey { get; set; }
    public required string Lineage { get; set; }
    public required string RunId { get; set; }
    public required string Computer { get; set; }
    public string? Provider { get; set; }
    public string? Result { get; set; }
    public bool? Success { get; set; }
    public string? CorrelatedFlowKey { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public DateTimeOffset IngestedAt { get; set; }
}

public sealed class CaptureHealth : NativeEntity
{
    public required string Lineage { get; set; }
    public required string RunId { get; set; }
    public required string Computer { get; set; }
    public string? Status { get; set; }
    public long LossTotal { get; set; }
    public string? CountersJson { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
}

/// <summary>An upstream tool's policy decision, kept as attributed input only.</summary>
public sealed class UpstreamPolicyResult : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid SourceInstanceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public required string NativeKey { get; set; }
    public required string PolicyName { get; set; }
    public required string Status { get; set; }
    public string? FlowNativeKey { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public DateTimeOffset IngestedAt { get; set; }
}

/// <summary>An uncertain identity candidate waiting for a steward. Unresolved rows stay visible as coverage gaps.</summary>
public sealed class MatchCandidate : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>flow.</summary>
    public required string SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    /// <summary>clientAsset or endpoint.</summary>
    public required string Aspect { get; set; }
    /// <summary>open, confirmed, rejected, split or reversed.</summary>
    public required string Status { get; set; }
    public required string ReasonsJson { get; set; }
    public string? CandidatesJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DecisionReason { get; set; }
}

// ---------- Infrastructure ----------

public sealed class AuditEvent : Entity
{
    public Guid? SiteId { get; set; }
    public required string Actor { get; set; }
    public required string ActorKind { get; set; }
    public required string Action { get; set; }
    public required string ResourceKind { get; set; }
    public string? ResourceId { get; set; }
    public string? RequestId { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Redacted change summary.</summary>
    public string? DetailsJson { get; set; }
}

/// <summary>
/// A job of the queue, written in the same transaction as the work it stands for. The payload carries opaque references only.
/// Open: neither done nor dead. A worker holds an open job while its lease runs; the lease ends by itself when the worker dies.
/// </summary>
public sealed class OutboxMessage : Entity
{
    public Guid SiteId { get; set; }
    public required string Topic { get; set; }
    public required string PayloadJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Attempts started, the running one included.</summary>
    public int Attempts { get; set; }
    /// <summary>After a failed attempt: not before this time.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    /// <summary>The claim that holds the lease, new for each claim. A worker that lost its lease can change nothing here.</summary>
    public Guid? LeasedBy { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    /// <summary>Set after the last allowed attempt failed. COVE does not try the job again.</summary>
    public DateTimeOffset? DeadAt { get; set; }
}

/// <summary>Worker inbox: one row per (consumer, message) so each operation is applied once.</summary>
public sealed class InboxMessage
{
    public required string Consumer { get; set; }
    public Guid MessageId { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }
}

/// <summary>One element of the browser session key ring, shared by every API replica. Not site data: it holds no evidence.</summary>
public sealed class ProtectionKey : Entity
{
    public required string FriendlyName { get; set; }
    public required string Xml { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// An upload waiting to be read, or a finished report, when these are kept in the database (Cove:EvidenceStore:Kind=Database). Its ID is the reference
/// that the import or the report holds. Digest and length are written last: without them the file is not complete and nobody can open it.
/// </summary>
public sealed class StoredFile : Entity, ISiteScoped
{
    public const string Staged = "staged";
    public const string Report = "report";
    public Guid SiteId { get; set; }
    /// <summary>staged or report.</summary>
    public required string Area { get; set; }
    public string? Sha256 { get; set; }
    public long? Length { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One piece of a <see cref="StoredFile"/>, so that no file has to be in memory as a whole. Numbered from 0; all but the last have the same size.</summary>
public sealed class StoredFilePiece : ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid FileId { get; set; }
    public int Number { get; set; }
    public required byte[] Content { get; set; }
}

public sealed class IdempotencyRecord : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Caller { get; set; }
    public required string Operation { get; set; }
    public required string Key { get; set; }
    public required string RequestDigest { get; set; }
    public required string ResourceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
