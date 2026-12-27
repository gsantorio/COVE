namespace Cove.Domain.Entities;

/// <summary>Current state of one imported fact (see <c>EvidenceFactRecord</c>). Links to inventory are derived and rebuildable.</summary>
public sealed class EvidenceFact : NativeEntity
{
    public required string FactKind { get; set; }
    public required string SubjectType { get; set; }
    public required string SubjectKey { get; set; }
    public string? Product { get; set; }
    public string? Release { get; set; }
    /// <summary>Canonical JSON object of the allowlisted attributes.</summary>
    public required string AttributesJson { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string? Reference { get; set; }
    public required string EvidenceState { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public Guid? SystemId { get; set; }
    public Guid? ServiceId { get; set; }
    public Guid? ServiceSegmentId { get; set; }
    public Guid? AssetId { get; set; }
    /// <summary>Why the subject could not be tied to inventory. Null when it is tied or needs no tie (product, person, role).</summary>
    public string? UnresolvedReason { get; set; }
}

// ---------- Obligations (FR-02) ----------

/// <summary>One version of an obligation: what applies, who approved it and on what basis. Versions are never edited after approval.</summary>
public sealed class Obligation : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Key { get; set; }
    public int Version { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    /// <summary>The approving authority, by office or role name.</summary>
    public string? Authority { get; set; }
    /// <summary>The policy, contract or agreement this rests on.</summary>
    public string? ContractBasis { get; set; }
    public DateOnly? EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    /// <summary>draft, approved or retired.</summary>
    public required string Status { get; set; }
    public bool Fictional { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? ApprovalReference { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>Whether an obligation applies to one system or service. It stays pending until someone with authority confirms it.</summary>
public sealed class ObligationScope : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string ObligationKey { get; set; }
    /// <summary>system or service.</summary>
    public required string SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    /// <summary>pending, confirmed or notApplicable.</summary>
    public required string Status { get; set; }
    public required string ProposedBy { get; set; }
    public DateTimeOffset ProposedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? Reason { get; set; }
    public uint RowVersion { get; set; }
}

// ---------- Work ordering (FR-23) ----------

/// <summary>An attributed, dated decision to place a finding ahead of or behind the published ordering.</summary>
public sealed class PriorityOverride : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid FindingId { get; set; }
    /// <summary>first or last: the finding is ordered before or after every finding without an override.</summary>
    public required string Placement { get; set; }
    public required string Reason { get; set; }
    public required string DecidedBy { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public DateOnly? ReviewDate { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? EndedBy { get; set; }
    public string? EndReason { get; set; }
}

// ---------- Plan (FR-27, FR-30, FR-32, FR-33) ----------

public sealed class Milestone : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Key { get; set; }
    public required string Title { get; set; }
    /// <summary>tls, keyEstablishment, signature, serviceClosure or other. Schedules of different tracks are never merged.</summary>
    public required string Track { get; set; }
    public Guid? ServiceId { get; set; }
    public string? OwnerName { get; set; }
    /// <summary>The committed date. A change of forecast never moves it.</summary>
    public DateOnly TargetDate { get; set; }
    /// <summary>The owner's current expectation for this milestone on its own, before prerequisites are considered.</summary>
    public DateOnly ForecastDate { get; set; }
    /// <summary>Working time this milestone needs after its prerequisites are done.</summary>
    public int DurationDays { get; set; }
    /// <summary>planned, inProgress, done or cancelled.</summary>
    public required string Status { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public uint RowVersion { get; set; }
}

public sealed class MilestoneLink : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid PrerequisiteId { get; set; }
    public Guid DependentId { get; set; }
    public int LagDays { get; set; }
}

/// <summary>
/// A target with a date, counted with a figure COVE already has. The count itself is never stored: it is worked out when asked.
/// </summary>
public sealed class Goal : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Name { get; set; }
    /// <summary>servers, rule or certificates.</summary>
    public required string Measure { get; set; }
    /// <summary>With the measure "rule": the policy and the rule in it. A finding carries the same two, so a new version of the policy keeps the goal.</summary>
    public Guid? ProfileId { get; set; }
    public string? RuleKey { get; set; }
    /// <summary>False: only the systems in <see cref="GoalSystem"/>.</summary>
    public bool WholeSite { get; set; }
    public DateOnly TargetDate { get; set; }
    public string? OwnerName { get; set; }
    public required string CreatedBy { get; set; }
    public required string CreatedByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>One chosen system of a goal. It stays when the system leaves the inventory, so the goal can say so.</summary>
public sealed class GoalSystem : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid GoalId { get; set; }
    public Guid SystemId { get; set; }
}

/// <summary>Append-only change log of the plan.</summary>
public sealed class PlanChange : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>milestone, goal, upgrade, budgetLine, obligation, responsibility or threatDate.</summary>
    public required string SubjectKind { get; set; }
    public required string SubjectKey { get; set; }
    public required string Field { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Reason { get; set; }
    public required string ChangedBy { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>
/// The day from which this site assumes somebody can read recorded traffic with a quantum computer. Every change adds a row and
/// no row is edited, so the date that applied at any past moment can be shown. No row means nobody has set one.
/// </summary>
public sealed class ThreatDate : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>1, 2, 3 … per site. The highest is in force.</summary>
    public int Number { get; set; }
    /// <summary>Null when the date was taken away.</summary>
    public DateOnly? Date { get; set; }
    /// <summary>Only a year was given; <see cref="Date"/> is its first day.</summary>
    public bool YearOnly { get; set; }
    public string? Basis { get; set; }
    public required string SetBy { get; set; }
    public DateTimeOffset SetAt { get; set; }
}

/// <summary>One upgrade that several services consume. Its cost is counted once.</summary>
public sealed class SharedUpgrade : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Key { get; set; }
    public required string Title { get; set; }
    public string? Product { get; set; }
    public string? TargetRelease { get; set; }
    public string? OwnerName { get; set; }
    /// <summary>planned, inProgress, done or cancelled.</summary>
    public required string Status { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class UpgradeConsumer : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid UpgradeId { get; set; }
    public Guid ServiceId { get; set; }
    public DateTimeOffset? WindowStart { get; set; }
    public DateTimeOffset? WindowEnd { get; set; }
    public string? OwnerName { get; set; }
    public string? Note { get; set; }
}

public sealed class BudgetLine : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Key { get; set; }
    /// <summary>Calendar month, "yyyy-MM".</summary>
    public required string Period { get; set; }
    /// <summary>labour or purchase.</summary>
    public required string Category { get; set; }
    public required string Description { get; set; }
    public decimal? Hours { get; set; }
    public decimal? Rate { get; set; }
    /// <summary>Purchase amount. For labour the amount is hours × rate and is not stored.</summary>
    public decimal? Amount { get; set; }
    public required string Currency { get; set; }
    public Guid? MilestoneId { get; set; }
    public Guid? UpgradeId { get; set; }
    public Guid? ServiceId { get; set; }
    /// <summary>The assumption behind the figure, in the owner's words.</summary>
    public string? Basis { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
}

// ---------- Scoped delivery (FR-47) ----------

/// <summary>A notice for one recipient about one subject. The dedupe key makes a retry a no-op.</summary>
public sealed class Notice : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>exposure, missingData or dueDate.</summary>
    public required string Kind { get; set; }
    public required string DedupeKey { get; set; }
    public required string Recipient { get; set; }
    public required string SubjectKind { get; set; }
    public required string SubjectKey { get; set; }
    public required string Summary { get; set; }
    public DateOnly? DueDate { get; set; }
    /// <summary>pending, delivered or failed.</summary>
    public required string Status { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
}

// ---------- Offline packages (FR-39) ----------

/// <summary>One offline package presented to this site: accepted once, or refused with the check that failed.</summary>
public sealed class OfflinePackage : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid PackageId { get; set; }
    /// <summary>accepted or refused.</summary>
    public required string Status { get; set; }
    public string? KeyId { get; set; }
    public string? ManifestSha256 { get; set; }
    public string? OriginSite { get; set; }
    public string? OriginLabel { get; set; }
    public string? FailedCheck { get; set; }
    public string? FailureCode { get; set; }
    public int FileCount { get; set; }
    /// <summary>JSON array of the import runs the package's files became.</summary>
    public string? ImportsJson { get; set; }
    public required string ReceivedBy { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}


/// <summary>
/// One scheduled occurrence that was claimed. The unique key (subject, due time) makes the database refuse a second
/// claim of the same occurrence, whichever replica asks and however many schedulers run. <see cref="Token"/> rises
/// with every claim in the site's database and orders claims without relying on clocks.
/// </summary>
public sealed class ScheduleOccurrence : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>"connector" or "report".</summary>
    public required string SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public long Token { get; set; }
    public required string ClaimedBy { get; set; }
    public DateTimeOffset ClaimedAt { get; set; }
    /// <summary>The import run or report job this occurrence started; null when the occurrence was consumed without starting one.</summary>
    public Guid? StartedId { get; set; }
}

/// <summary>
/// A diver: a collector that a named person asked COVE to deploy for one site and one stated target. COVE holds the
/// installer; the host fetches it with a one-time enrollment token, then delivers evidence to the diver's own source
/// with a key COVE keeps only as a digest. Revoking a diver ends both.
/// </summary>
public sealed class Diver : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>A kind from the diver catalog, for example "cipherazzi".</summary>
    public required string Kind { get; set; }
    /// <summary>Where the requester said it will run and what it may observe. Recorded, not enforced by COVE.</summary>
    public required string Target { get; set; }
    /// <summary>"awaiting", "connected" or "revoked".</summary>
    public required string Status { get; set; }
    /// <summary>The source this diver delivers to. Created with the diver.</summary>
    public Guid SourceInstanceId { get; set; }
    public string? EnrolTokenHash { get; set; }
    public DateTimeOffset? EnrolTokenExpiresAt { get; set; }
    public string? KeyHash { get; set; }
    public string? Hostname { get; set; }
    public string? ReportedVersion { get; set; }
    public required string RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? EnrolledAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset? LastDeliveryAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// One code review: a zip of source code that COVE read once for uses of cryptography. The zip is not kept, and nothing
/// of it but these counts and the rows of <see cref="CodeScanFinding"/>.
/// </summary>
public sealed class CodeScan : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>The name the person who uploaded it gave.</summary>
    public required string Name { get; set; }
    /// <summary>
    /// The name without the spaces around it and in small letters. The database works it out from <see cref="Name"/>. Reviews of one site with
    /// the same key are reviews of one project.
    /// </summary>
    public string NameKey { get; private set; } = "";
    public required string FileName { get; set; }
    /// <summary>One of <see cref="CodeScanSource"/>.</summary>
    public string Source { get; set; } = CodeScanSource.Upload;
    /// <summary>The https address of the repository's page. No user info, query, fragment, ".git" or "/" at the end.</summary>
    public string? RepositoryUrl { get; set; }
    /// <summary>One of <see cref="CodeHostKind"/>, or null where COVE does not know how the host links to a line.</summary>
    public string? RepositoryKind { get; set; }
    /// <summary>The branch, tag or commit that links use. Null means the default branch.</summary>
    public string? RepositoryRef { get; set; }
    /// <summary>The system the code belongs to, when one was chosen.</summary>
    public Guid? SystemId { get; set; }
    public required string UploadedBy { get; set; }
    public required string UploadedByName { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public int FilesRead { get; set; }
    public int FilesSkipped { get; set; }
    public int CommentLines { get; set; }
    /// <summary>Files read by language, and files left out by reason, as a list of names and counts.</summary>
    public required string LanguagesJson { get; set; }
    public required string SkippedJson { get; set; }
    // Every use that was counted, those past the limit on kept findings included.
    public int Classical { get; set; }
    public int Hybrid { get; set; }
    public int PostQuantum { get; set; }
    public int Symmetric { get; set; }
    public int Hash { get; set; }
    public int Unknown { get; set; }
    public int Keys { get; set; }
    /// <summary>Why the scan is not complete, in a sentence. Null when it is.</summary>
    public string? CutReason { get; set; }
    public required string RuleSetVersion { get; set; }
    public required string RegistryVersion { get; set; }
    /// <summary>The libraries that do cryptography, as the project's own files declare them: at most <see cref="MaxLibraries"/>.</summary>
    public string LibrariesJson { get; set; } = "[]";
    /// <summary>Null for a review from before COVE read libraries.</summary>
    public string? LibraryListVersion { get; set; }

    public const int MaxLibraries = 300;
}

/// <summary>How the code of a review came to COVE.</summary>
public static class CodeScanSource
{
    public const string Upload = "upload";
    public const string Repository = "repository";
    public const string Pipeline = "pipeline";
}

public static class CodeHostKind
{
    public const string GitHub = "github";
    public const string GitLab = "gitlab";
    public static bool IsKnown(string? value) => value is GitHub or GitLab;
}

/// <summary>A server with repositories that a platform administrator lets COVE fetch code from.</summary>
public sealed class CodeHost : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Name { get; set; }
    /// <summary>One of <see cref="CodeHostKind"/>.</summary>
    public required string Kind { get; set; }
    /// <summary>The https address people open, without a "/" at the end.</summary>
    public required string BaseUrl { get; set; }
    /// <summary>The access token, encrypted with the server's key ring for this site. No endpoint returns it in either form. Null: only public repositories.</summary>
    public string? TokenProtected { get; set; }
    /// <summary>The last four characters of a token that is long enough for them to give nothing away.</summary>
    public string? TokenEnding { get; set; }
    public required string ChangedBy { get; set; }
    public required string ChangedByName { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>A key with which a pipeline sends the code of one project. It opens nothing else. COVE keeps only its digest.</summary>
public sealed class CodeUploadKey : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>The name of the reviews it makes.</summary>
    public required string Name { get; set; }
    public Guid? SystemId { get; set; }
    public string? RepositoryUrl { get; set; }
    public string? RepositoryKind { get; set; }
    /// <summary>SHA-256 in hex. Null once the key is revoked.</summary>
    public string? KeyHash { get; set; }
    public required string CreatedBy { get; set; }
    public required string CreatedByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
}

/// <summary>One place in the uploaded code where cryptography is used.</summary>
public sealed class CodeScanFinding : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid CodeScanId { get; set; }
    /// <summary>Its place in the scan, by path and line, from 1.</summary>
    public int Number { get; set; }
    public required string Path { get; set; }
    public int Line { get; set; }
    public required string RuleId { get; set; }
    public required string Function { get; set; }
    /// <summary>As the code writes it. Null when the line does not name one.</summary>
    public string? Algorithm { get; set; }
    public int? KeyBits { get; set; }
    /// <summary>The algorithm registry's class. Null for a key written in the file.</summary>
    public string? Classification { get; set; }
    public string? Weakness { get; set; }
    public string? WeaknessReason { get; set; }
    public string? UnknownReason { get; set; }
    /// <summary>The one line of code, cleaned. Null where the line holds a key.</summary>
    public string? Text { get; set; }
}

/// <summary>
/// A public host name the scan diver may test by name (owner's decision, 2026-12-24). A name is tested only while a
/// row for it stands: a person listed it and stated on what basis the organization may test it. Rows are never
/// deleted; a removed name keeps who removed it and when.
/// </summary>
public sealed class DiverPublicName : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public Guid DiverId { get; set; }
    public required string Name { get; set; }
    /// <summary>"owned": the organization owns the name. "permitted": it has written permission to test it.</summary>
    public required string Basis { get; set; }
    public required string AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public string? RemovedBy { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
    /// <summary>What the diver said of the name in its last scan: "tested", "noTls", "noAnswer" or "notResolved".</summary>
    public string? LastState { get; set; }
    public DateTimeOffset? LastScanAt { get; set; }
}

public static class PublicNameBasis
{
    public const string Owned = "owned";
    public const string Permitted = "permitted";
    public static bool IsKnown(string? value) => value is Owned or Permitted;
}

public static class PublicNameState
{
    public const string Tested = "tested";
    public const string NoTls = "noTls";
    public const string NoAnswer = "noAnswer";
    public const string NotResolved = "notResolved";
    public static bool IsKnown(string? value) => value is Tested or NoTls or NoAnswer or NotResolved;
}

/// <summary>
/// A standing question about certificates: tell me when one that matches is within this many days of expiry.
/// What it matches is worked out when it is read; nothing is sent anywhere.
/// </summary>
public sealed class CertificateAlert : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public required string Name { get; set; }
    public int DaysBefore { get; set; }
    /// <summary>Only certificates whose subject or a subject alternative name contains this text. Null means all.</summary>
    public string? SubjectContains { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// What the headline server figure was on one UTC day: the state when COVE last worked it out that day, from the evidence
/// that was current then. A later scan never changes an earlier day. A day COVE did not run has no row; it is not filled in.
/// </summary>
public sealed class CapabilityDay : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    public DateOnly Day { get; set; }
    /// <summary>When the counts were worked out. The last time that day stands.</summary>
    public DateTimeOffset RecordedAt { get; set; }
    public int TlsOffered { get; set; }
    public int TlsNist { get; set; }
    public int TlsNegative { get; set; }
    public int TlsConflicting { get; set; }
    public int TlsUntested { get; set; }
    public int TlsStale { get; set; }
    public int SshOffered { get; set; }
    public int SshNist { get; set; }
    public int SshNegative { get; set; }
    public int SshConflicting { get; set; }
    public int SshUntested { get; set; }
    public int SshStale { get; set; }
}

/// <summary>
/// The language model this site's COVE AI asks. One per site, set by a platform administrator. The key itself is
/// never here: only the name of the mounted secret that holds it.
/// </summary>
public sealed class AssistantConnection : Entity, ISiteScoped
{
    public Guid SiteId { get; set; }
    /// <summary>A preset code from the API's provider list. It also decides the protocol.</summary>
    public required string Provider { get; set; }
    public required string BaseUrl { get; set; }
    public required string Model { get; set; }
    /// <summary>Name of a mounted secret, or null. Never set together with <see cref="KeyProtected"/>.</summary>
    public string? KeyReference { get; set; }
    /// <summary>
    /// A key a platform administrator typed into the console, encrypted with the server's key ring for this site. It is
    /// decrypted only at the moment a question is sent, and no endpoint returns it in either form.
    /// </summary>
    public string? KeyProtected { get; set; }
    /// <summary>The last four characters of a typed key that is long enough for them to give nothing away, so an administrator can tell which key is in use.</summary>
    public string? KeyEnding { get; set; }
    /// <summary>False: the provider gets counts only. True: also names of systems, servers and certificate subjects.</summary>
    public bool ShareNames { get; set; }
    public bool Enabled { get; set; }
    public required string ChangedBy { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>How often a working diver of each kind contacts COVE, and when its silence is worth saying.</summary>
public static class DiverSchedule
{
    /// <summary>Minutes between contacts. Null for a kind that reports once and stops.</summary>
    public static int? EveryMinutes(string kind) => kind switch { "cipherazzi-windows" => 15, "zeek-forward" => 60, "tls-scan" => 360, "certificate-forward" => 1440, _ => null };

    /// <summary>True when the last contact is more than two intervals and half an hour ago.</summary>
    public static bool Overdue(string kind, DateTimeOffset? lastContact, DateTimeOffset now) =>
        EveryMinutes(kind) is { } every && lastContact is { } last && now - last > TimeSpan.FromMinutes((every * 2) + 30);
}

public static class DiverStatus
{
    public const string Awaiting = "awaiting";
    public const string Connected = "connected";
    public const string Revoked = "revoked";
}
