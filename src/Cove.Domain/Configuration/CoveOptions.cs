namespace Cove.Domain.Configuration;

/// <summary>Root runtime configuration, bound from the "Cove" section. Secrets are referenced by file path, never inline.</summary>
public sealed class CoveOptions
{
    public const string Section = "Cove";

    /// <summary>Production, Pilot, Development or Demo. Demo features are only legal in Development and Demo.</summary>
    public string Environment { get; set; } = "Production";
    /// <summary>The name or address of the machine this process runs on, for the list of running processes. Empty: the name the system gives, which in a container is the container's.</summary>
    public string? Machine { get; set; }
    public DatabaseOptions Database { get; set; } = new();
    public EvidenceStoreOptions EvidenceStore { get; set; } = new();
    public IdentityOptions Identity { get; set; } = new();
    public DemoOptions Demo { get; set; } = new();
    public LimitOptions Limits { get; set; } = new();
    public CodeScanOptions CodeScan { get; set; } = new();
    public WorkerOptions Worker { get; set; } = new();
    public SecretOptions Secrets { get; set; } = new();
    public OfflineOptions Offline { get; set; } = new();
    public RetentionOptions Retention { get; set; } = new();
    public NotificationOptions Notifications { get; set; } = new();
}

/// <summary>Where COVE sends what is firing. Nothing leaves COVE until an address is set here by the operator.</summary>
public sealed class NotificationOptions
{
    /// <summary>An https address that accepts a JSON POST, such as a chat or paging tool's incoming webhook. Empty means off.</summary>
    public string? WebhookUrl { get; set; }
    /// <summary>A file holding a token sent as "Authorization: Bearer". Optional.</summary>
    public string? WebhookTokenFile { get; set; }
    public int PollMinutes { get; set; } = 15;
}

public sealed class DatabaseOptions
{
    /// <summary>Connection string without a password when <see cref="PasswordFile"/> is used.</summary>
    public string ConnectionString { get; set; } = "";
    public string? PasswordFile { get; set; }
    /// <summary>Separate, more privileged identity used only by the migration job.</summary>
    public string? MigratorConnectionString { get; set; }
    public string? MigratorPasswordFile { get; set; }
    /// <summary>Single-host demo only: the migration job creates the application login from <see cref="PasswordFile"/>.</summary>
    public bool ProvisionApplicationLogin { get; set; }
    /// <summary>
    /// Stay ready, and go on working, on a database that a newer version has already updated. Only while going back to an earlier version whose release notes
    /// allow it, or while replicas are replaced one after the other.
    /// </summary>
    public bool AcceptNewerSchema { get; set; }
}

public sealed class EvidenceStoreOptions
{
    /// <summary>"Directory" (single host), "S3", or "Database" (rows in COVE's own database, so that every machine sees them).</summary>
    public string Kind { get; set; } = "Directory";
    /// <summary>With the kind Database only the command <c>files-to-database</c> reads it: the folder that the files were in before.</summary>
    public string? DirectoryPath { get; set; }
    public string? S3Endpoint { get; set; }
    public string? S3Bucket { get; set; }
    public string? S3AccessKeyFile { get; set; }
    public string? S3SecretKeyFile { get; set; }
    /// <summary>Signing region. S3-compatible private stores usually accept the default.</summary>
    public string S3Region { get; set; } = "us-east-1";
}

public sealed class IdentityOptions
{
    /// <summary>
    /// OIDC issuer of the one provider that is set here, on the server. Optional since 0.3.0: people can sign in with accounts of COVE's own,
    /// and more providers are set up in the console. Empty means not set.
    /// </summary>
    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecretFile { get; set; }
    public string? Audience { get; set; }
    /// <summary>Where the key ring is kept: "Path" (a directory every replica mounts) or "Database" (a table every replica reads).</summary>
    public string SessionKeyRing { get; set; } = "Path";
    /// <summary>The directory for "Path". With "Database" only the command <c>files-to-database</c> reads it: where the key ring was before.</summary>
    public string? SessionKeyRingPath { get; set; }
    /// <summary>
    /// For an installation that answers on http://127.0.0.1 only: cookies are then sent over plain HTTP too, because not every browser keeps a
    /// Secure cookie from there. Never set it where another machine can reach COVE: COVE cannot see that from inside a container.
    /// </summary>
    public bool PlainHttpOnThisMachine { get; set; }
}

public sealed class DemoOptions
{
    /// <summary>Enables isolated synthetic sign-in. Forbidden in Production and Pilot.</summary>
    public bool SignInEnabled { get; set; }
    /// <summary>Allows synthetic fixture import with the demo banner. Forbidden in Production and Pilot.</summary>
    public bool SampleDataEnabled { get; set; }
    /// <summary>The accounts to enter with a click. They exist only together with the sample data; every other installation starts with a root administrator.</summary>
    public bool Accounts => SignInEnabled && SampleDataEnabled;
    /// <summary>File with the HMAC key used to sign demo machine tokens. Generated locally, never tracked.</summary>
    public string? MachineTokenKeyFile { get; set; }
    /// <summary>Optional fixed clock for the deterministic Payroll demonstration (ISO 8601 UTC).</summary>
    public string? FixedClockUtc { get; set; }
}

public sealed class WorkerOptions
{
    /// <summary>Roles this worker process runs: import, report, scheduler. Empty means all.</summary>
    public string[] Roles { get; set; } = [];
    /// <summary>How often an idle worker looks for a new job.</summary>
    public int OutboxPollMilliseconds { get; set; } = 500;
    public int MaxDeliveryAttempts { get; set; } = 5;
    public int SchedulerPollSeconds { get; set; } = 15;
}

public sealed class LimitOptions
{
    public long MaxUploadBytes { get; set; } = 64L * 1024 * 1024;
    public int MaxRecordsPerBatch { get; set; } = 100_000;
    public int MaxStringLength { get; set; } = 4096;
    public int MaxJsonDepth { get; set; } = 32;
    public int MaxConcurrentImportsPerSource { get; set; } = 1;
    /// <summary>Password, code and setup attempts from one address in a minute. Behind a proxy that hides addresses, everyone counts as one.</summary>
    public int SignInsPerMinute { get; set; } = 60;
}

/// <summary>Limits of a code review. A zip past the first two is refused; past the others the scan is cut, and says so.</summary>
public sealed class CodeScanOptions
{
    /// <summary>The zip is held in memory, never on disk, so this is also memory for each upload.</summary>
    public long MaxUploadBytes { get; set; } = 50L * 1024 * 1024;
    public int MaxEntries { get; set; } = 20_000;
    /// <summary>Counted while reading, whatever the zip says about itself.</summary>
    public long MaxUncompressedBytes { get; set; } = 500L * 1024 * 1024;
    public long MaxFileBytes { get; set; } = 2L * 1024 * 1024;
    public int MaxFindings { get; set; } = 5_000;
    public int MaxSeconds { get; set; } = 60;
}

/// <summary>Where connector credentials are read from. Sources hold a reference name only; the value never enters the database.</summary>
public sealed class SecretOptions
{
    /// <summary>Directory of mounted secret files, one file per reference name. Null means no connector secrets are available.</summary>
    public string? DirectoryPath { get; set; }
}

/// <summary>Signed offline data packages. Intake is off until an instance code and a trust store are configured.</summary>
public sealed class OfflineOptions
{
    /// <summary>This COVE instance's own name. A package must be addressed to it. Never taken from the package or the caller.</summary>
    public string Instance { get; set; } = "";
    /// <summary>Directory or JSON file of trusted public keys.</summary>
    public string? TrustStorePath { get; set; }
    /// <summary>Private scratch directory for verified files before they enter the import pipeline. Defaults to the system temporary directory.</summary>
    public string? StagingPath { get; set; }
    public int MaxAgeDays { get; set; } = 30;
}

/// <summary>
/// Days to keep each data class; unset keeps it for good. Nothing is deleted until the release has a legal hold register,
/// whatever is set here. Report files and notices have no setting yet: see docs/operations/backup-restore.md.
/// </summary>
public sealed class RetentionOptions
{
    /// <summary>Original bytes of previewed uploads that were never committed.</summary>
    public int? StagedUploadDays { get; set; }
    /// <summary>Diagnostics of rejected import rows. The run and its counts stay.</summary>
    public int? RejectedRowDays { get; set; }
    /// <summary>Audit events of a site. Records of retention deletions are always kept.</summary>
    public int? AuditEventDays { get; set; }

    public bool Any => StagedUploadDays is not null || RejectedRowDays is not null || AuditEventDays is not null;
}
