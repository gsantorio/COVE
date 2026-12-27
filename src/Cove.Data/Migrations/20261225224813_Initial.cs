using System;
using Cove.Data.Reporting;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <summary>Site-scoped tables as of this migration. A later one protects the tables it adds; a test compares the result with the model.</summary>
        private static readonly string[] Tables =
        [
            "Assessments",
            "AssetAliases",
            "AssetMerges",
            "Assets",
            "AssistantConnections",
            "BomComponents",
            "BomDependencies",
            "BomDocuments",
            "BudgetLines",
            "CapabilityDays",
            "CaptureHealth",
            "CertificateAlerts",
            "CertificateUses",
            "Certificates",
            "CodeScanFindings",
            "CodeScans",
            "CoverageRequirements",
            "Deployments",
            "DiverPublicNames",
            "Divers",
            "EndpointReports",
            "Endpoints",
            "EvidenceFacts",
            "Exceptions",
            "FindingEvents",
            "Findings",
            "FlowRevisions",
            "Flows",
            "GoalSystems",
            "Goals",
            "IdempotencyRecords",
            "ImportRowOutcomes",
            "ImportRuns",
            "MatchCandidates",
            "MatchDecisions",
            "MilestoneLinks",
            "Milestones",
            "Notices",
            "ObligationScopes",
            "Obligations",
            "OfflinePackages",
            "OwnerAssignments",
            "PlanChanges",
            "PolicyProfiles",
            "PolicyVersions",
            "PriorityOverrides",
            "Relationships",
            "ReportDefinitions",
            "ReportJobs",
            "ScanResults",
            "ScheduleOccurrences",
            "ScopeExclusions",
            "ServiceSegments",
            "Services",
            "SharedUpgrades",
            "SnapshotFlows",
            "Snapshots",
            "SourceInstances",
            "SourceRecordRevisions",
            "StagedRecords",
            "SupplierStatements",
            "Systems",
            "ThreatDates",
            "UpgradeConsumers",
            "UpstreamPolicyResults",
            "WorkItemEvents",
            "WorkItemFindings",
            "WorkItems",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:cove_ci", "und-u-ks-level2,und-u-ks-level2,icu,False");

            migrationBuilder.CreateSequence(
                name: "ExceptionNumbers");

            migrationBuilder.CreateSequence(
                name: "FindingNumbers");

            migrationBuilder.CreateSequence(
                name: "ImportRunNumbers");

            migrationBuilder.CreateSequence(
                name: "ReportNumbers");

            migrationBuilder.CreateSequence(
                name: "ScheduleFence");

            migrationBuilder.CreateSequence(
                name: "SnapshotNumbers");

            migrationBuilder.CreateSequence(
                name: "WorkItemNumbers");

            migrationBuilder.CreateTable(
                name: "AssetMerges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SurvivingAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    MergedAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    DecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci"),
                    ReversedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReverseReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetMerges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Assets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    AssetClass = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    OperatingSystem = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ClientGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    SystemNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Assets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AssistantConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    BaseUrl = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    KeyReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "cove_ci"),
                    KeyProtected = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "cove_ci"),
                    KeyEnding = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true, collation: "cove_ci"),
                    ShareNames = table.Column<bool>(type: "boolean", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ChangedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssistantConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: true),
                    Actor = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ActorKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Action = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ResourceKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ResourceId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RequestId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DetailsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BomDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DocumentVersion = table.Column<int>(type: "integer", nullable: true),
                    SpecVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAtSource = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RootBomRef = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RootName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RootVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SupplierName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ArtifactDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ComponentCount = table.Column<int>(type: "integer", nullable: false),
                    DependencyCount = table.Column<int>(type: "integer", nullable: false),
                    UnresolvedReferencesJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    HadSignature = table.Column<bool>(type: "boolean", nullable: false),
                    DeploymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchMethod = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    MatchDecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BomDocuments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BudgetLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Period = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false, collation: "cove_ci"),
                    Category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Description = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Hours = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    Rate = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false, collation: "cove_ci"),
                    MilestoneId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpgradeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Basis = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WithdrawnAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BudgetLines", x => x.Id);
                    table.CheckConstraint("CK_BudgetLines_Shape", "(\"Category\" = 'labour' AND \"Hours\" IS NOT NULL AND \"Rate\" IS NOT NULL AND \"Amount\" IS NULL AND \"Hours\" >= 0 AND \"Rate\" >= 0) OR (\"Category\" = 'purchase' AND \"Amount\" IS NOT NULL AND \"Hours\" IS NULL AND \"Rate\" IS NULL AND \"Amount\" >= 0)");
                });

            migrationBuilder.CreateTable(
                name: "CapabilityDays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TlsOffered = table.Column<int>(type: "integer", nullable: false),
                    TlsNist = table.Column<int>(type: "integer", nullable: false),
                    TlsNegative = table.Column<int>(type: "integer", nullable: false),
                    TlsConflicting = table.Column<int>(type: "integer", nullable: false),
                    TlsUntested = table.Column<int>(type: "integer", nullable: false),
                    TlsStale = table.Column<int>(type: "integer", nullable: false),
                    SshOffered = table.Column<int>(type: "integer", nullable: false),
                    SshNist = table.Column<int>(type: "integer", nullable: false),
                    SshNegative = table.Column<int>(type: "integer", nullable: false),
                    SshConflicting = table.Column<int>(type: "integer", nullable: false),
                    SshUntested = table.Column<int>(type: "integer", nullable: false),
                    SshStale = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CapabilityDays", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CaptureHealth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Lineage = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RunId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Computer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    LossTotal = table.Column<long>(type: "bigint", nullable: false),
                    CountersJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaptureHealth", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CertificateAlerts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    DaysBefore = table.Column<int>(type: "integer", nullable: false),
                    SubjectContains = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateAlerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    SubjectCommonName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SubjectAlternativeNamesJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    IssuerCommonName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    IssuerSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    SerialNumber = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    NotBefore = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NotAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SubjectKeyAlgorithm = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SubjectKeyBits = table.Column<int>(type: "integer", nullable: true),
                    SignatureAlgorithm = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Template = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Origin = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Certificates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CertificateUses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    CertificateId = table.Column<Guid>(type: "uuid", nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    ChainPosition = table.Column<int>(type: "integer", nullable: true),
                    FlowId = table.Column<Guid>(type: "uuid", nullable: true),
                    EndpointId = table.Column<Guid>(type: "uuid", nullable: true),
                    Hostname = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Port = table.Column<int>(type: "integer", nullable: true),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Method = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceRevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    FlowLineage = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FlowRunId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FlowKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateUses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CoverageRequirements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SystemClass = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Criticality = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Area = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    FreshnessHours = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CoverageRequirements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Deployments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssetNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Product = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Release = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Provider = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ProcessNames = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArtifactDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Deployments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiverPublicNames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    DiverId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false, collation: "cove_ci"),
                    Basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    AddedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RemovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "cove_ci"),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastState = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true, collation: "cove_ci"),
                    LastScanAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiverPublicNames", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Divers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Target = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnrolTokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    EnrolTokenExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    Hostname = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true, collation: "cove_ci"),
                    ReportedVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    RequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnrolledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastDeliveryAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Divers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EndpointReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Lineage = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RunId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Computer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Provider = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Result = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Success = table.Column<bool>(type: "boolean", nullable: true),
                    CorrelatedFlowKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IngestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndpointReports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceFacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FactKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    SubjectType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    SubjectKey = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false, collation: "cove_ci"),
                    Product = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "cove_ci"),
                    Release = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true, collation: "cove_ci"),
                    AttributesJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ValidFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    ValidTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Reference = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true, collation: "cove_ci"),
                    EvidenceState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceSegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    UnresolvedReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceFacts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Findings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"FindingNumbers\"')"),
                    Key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false, collation: "cove_ci"),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    RuleKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    PolicyFamily = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Purpose = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    CurrentResult = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    CurrentAssessmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    FirstDetectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastAssessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastFailureObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EvidenceFloor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReopenCount = table.Column<int>(type: "integer", nullable: false),
                    NextActionJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Findings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Flows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceEpoch = table.Column<int>(type: "integer", nullable: false),
                    Lineage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    RunId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    FlowKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Computer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstIngestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClientAssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    EndpointId = table.Column<Guid>(type: "uuid", nullable: true),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchStatus = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    MatchReasons = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ClientRelease = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    MatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SelectedGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Classification = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    HandshakeCompletion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RevisionCount = table.Column<int>(type: "integer", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Flows", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Goals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    Measure = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: true),
                    RuleKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    WholeSite = table.Column<bool>(type: "boolean", nullable: false),
                    TargetDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedByName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Goals", x => x.Id);
                    table.UniqueConstraint("AK_Goals_SiteId_Id", x => new { x.SiteId, x.Id });
                    table.CheckConstraint("CK_Goals_Rule", "(\"Measure\" = 'rule' AND \"ProfileId\" IS NOT NULL AND \"RuleKey\" IS NOT NULL) OR (\"Measure\" <> 'rule' AND \"ProfileId\" IS NULL AND \"RuleKey\" IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "IdempotencyRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Caller = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    Operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "cove_ci"),
                    RequestDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    ResourceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdempotencyRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Inbox",
                columns: table => new
                {
                    Consumer = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Inbox", x => new { x.Consumer, x.MessageId });
                });

            migrationBuilder.CreateTable(
                name: "MatchCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Aspect = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ReasonsJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CandidatesJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DecisionReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchCandidates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MatchDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    MatchCandidateId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Aspect = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    ChosenAssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChosenEndpointId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reviewer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci"),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SupersededAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchDecisions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MilestoneLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrerequisiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    DependentId = table.Column<Guid>(type: "uuid", nullable: false),
                    LagDays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MilestoneLinks", x => x.Id);
                    table.CheckConstraint("CK_MilestoneLinks_NotSelf", "\"PrerequisiteId\" <> \"DependentId\"");
                });

            migrationBuilder.CreateTable(
                name: "Milestones",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Track = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TargetDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ForecastDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DurationDays = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    CompletedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Milestones", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Notices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    DedupeKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    Recipient = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SubjectKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    SubjectKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci"),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Obligations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    Authority = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ContractBasis = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Fictional = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovalReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Obligations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ObligationScopes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObligationKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    SubjectKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    ProposedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObligationScopes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OfflinePackages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    KeyId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "cove_ci"),
                    ManifestSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    OriginSite = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    OriginLabel = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FailedCheck = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true, collation: "cove_ci"),
                    FailureCode = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true, collation: "cove_ci"),
                    FileCount = table.Column<int>(type: "integer", nullable: false),
                    ImportsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ReceivedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfflinePackages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Topic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    PayloadJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LeasedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Outbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OwnerAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Responsibility = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    OwnerReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SupportGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EffectiveTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    KnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    EscalationContact = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    AssignedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Reason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerAssignments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlanChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    SubjectKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    Field = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    OldValue = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    NewValue = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    ChangedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanChanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PolicyProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Reference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Fictional = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PolicyProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriorityOverrides",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    FindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Placement = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false, collation: "cove_ci"),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci"),
                    DecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReviewDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EndReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriorityOverrides", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FriendlyName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Xml = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Relationships",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ChildNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RelationType = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Relationships", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    Format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    FiltersJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ScheduleMinutes = table.Column<int>(type: "integer", nullable: true),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Audience = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"ReportNumbers\"')"),
                    DefinitionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    Format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    RequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParametersJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    MetadataJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ObjectRef = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    Length = table.Column<long>(type: "bigint", nullable: true),
                    RowCount = table.Column<int>(type: "integer", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScanResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ScanId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Repository = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    PluginId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    PluginName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    PluginVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ResultKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    TargetHostname = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TargetAddress = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Port = table.Column<int>(type: "integer", nullable: true),
                    Transport = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Severity = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    State = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    OfferedGroupsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ItemsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TestContext = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    NotesJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    AttachmentName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    AttachmentPresent = table.Column<bool>(type: "boolean", nullable: true),
                    FormatStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    EndpointId = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    MatchReasons = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanResults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleOccurrences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Token = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"ScheduleFence\"')"),
                    ClaimedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleOccurrences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServiceSegments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    InitiatorAssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    InitiatorAssetNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    InitiatorClientGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TargetAssetId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetAssetNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    TargetEndpointId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetHostname = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TargetPort = table.Column<int>(type: "integer", nullable: false),
                    TargetTransport = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    TargetProtocol = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CustomerResponsibility = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ProviderResponsibility = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceSegments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SharedUpgrades",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Product = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TargetRelease = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedUpgrades", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sites",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sites", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"SnapshotNumbers\"')"),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    WindowFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DataCutoff = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MetadataJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SummaryJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ContentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Snapshots", x => x.Id);
                    table.UniqueConstraint("AK_Snapshots_SiteId_Id", x => new { x.SiteId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "SupplierStatements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Supplier = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Product = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Release = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    StatementKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    TargetRelease = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CommittedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Capability = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Reference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FollowUpDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierStatements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Systems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SystemClass = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Environment = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Lifecycle = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Criticality = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    HighValue = table.Column<bool>(type: "boolean", nullable: true),
                    DataSensitivityEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Systems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ThreatDates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: true),
                    YearOnly = table.Column<bool>(type: "boolean", nullable: false),
                    Basis = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true, collation: "cove_ci"),
                    SetBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ThreatDates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UpgradeConsumers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpgradeId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OwnerName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeConsumers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UpstreamPolicyResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    PolicyName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FlowNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IngestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpstreamPolicyResults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"WorkItemNumbers\"')"),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    Assignee = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    AssigneeName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Blockers = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    ChangeReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ChangeRecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Implementer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    VerifiedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EstimatedHours = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    HourlyRate = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    DirectCost = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true, collation: "cove_ci"),
                    CostConfidence = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RequestKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkItems", x => x.Id);
                    table.CheckConstraint("CK_WorkItems_ClosedIsVerified", "\"Status\" <> 'verifiedClosed' OR (\"VerifiedBy\" IS NOT NULL AND \"VerifiedAt\" IS NOT NULL AND \"ChangeRecordedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_WorkItems_VerifiedAfterChange", "\"VerifiedAt\" IS NULL OR \"ChangeRecordedAt\" IS NULL OR \"VerifiedAt\" >= \"ChangeRecordedAt\"");
                    table.CheckConstraint("CK_WorkItems_VerifierIsNotImplementer", "\"VerifiedBy\" IS NULL OR \"Implementer\" IS NULL OR \"VerifiedBy\" <> \"Implementer\"");
                });

            migrationBuilder.CreateTable(
                name: "AssetAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    AliasKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Value = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    ValidFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssetAliases_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Endpoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Hostname = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Port = table.Column<int>(type: "integer", nullable: false),
                    Transport = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Protocol = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Endpoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Endpoints_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BomComponents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    BomRef = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ParentBomRef = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ComponentType = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Version = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Purl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    CryptoAssetType = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Primitive = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ParameterSetIdentifier = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Classification = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DetailJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BomComponents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BomComponents_BomDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "BomDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BomDependencies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ref = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    DependsOnJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ProvidesJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BomDependencies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BomDependencies_BomDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "BomDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Exceptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"ExceptionNumbers\"')"),
                    FindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    RequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Justification = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, collation: "cove_ci"),
                    CompensatingMeasures = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    ResidualExposure = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    ApprovalReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DecisionMaker = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReviewDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Exceptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Exceptions_Findings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "Findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FindingEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    FindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    FromStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ToStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci"),
                    DetailsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    KnownAsOf = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FindingEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FindingEvents_Findings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "Findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoalSystems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    GoalId = table.Column<Guid>(type: "uuid", nullable: false),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoalSystems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoalSystems_Goals_SiteId_GoalId",
                        columns: x => new { x.SiteId, x.GoalId },
                        principalTable: "Goals",
                        principalColumns: new[] { "SiteId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PolicyVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    RulesJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Reasoning = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "cove_ci"),
                    RegistryVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EffectiveTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ActivatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetireRequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RetireRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetireReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PolicyVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PolicyVersions_PolicyProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "PolicyProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RoleBindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    DisplayName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Role = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    EvidenceEntitlement = table.Column<bool>(type: "boolean", nullable: false),
                    ExportEntitlement = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovalEntitlement = table.Column<bool>(type: "boolean", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleBindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RoleBindings_Sites_SiteId",
                        column: x => x.SiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SourceInstances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    AdapterKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SourceEpoch = table.Column<int>(type: "integer", nullable: false),
                    PermittedEvidenceStates = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Authoritative = table.Column<bool>(type: "boolean", nullable: false),
                    ConfigJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CredentialReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FreshnessLimitMinutes = table.Column<int>(type: "integer", nullable: true),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    Verification = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ScheduleMinutes = table.Column<int>(type: "integer", nullable: true),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckpointJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    LeaseOwner = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StoppedReason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceInstances", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceInstances_Sites_SiteId",
                        column: x => x.SiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SnapshotFlows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    FlowId = table.Column<Guid>(type: "uuid", nullable: false),
                    FlowRevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ClientRelease = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    MatchStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SelectedGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    KeyClass = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Completion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    HandshakeSignature = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SnapshotFlows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SnapshotFlows_Snapshots_SiteId_SnapshotId",
                        columns: x => new { x.SiteId, x.SnapshotId },
                        principalTable: "Snapshots",
                        principalColumns: new[] { "SiteId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CodeScans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    FileName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    UploadedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    UploadedByName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    UploadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FilesRead = table.Column<int>(type: "integer", nullable: false),
                    FilesSkipped = table.Column<int>(type: "integer", nullable: false),
                    CommentLines = table.Column<int>(type: "integer", nullable: false),
                    LanguagesJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, collation: "cove_ci"),
                    SkippedJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, collation: "cove_ci"),
                    Classical = table.Column<int>(type: "integer", nullable: false),
                    Hybrid = table.Column<int>(type: "integer", nullable: false),
                    PostQuantum = table.Column<int>(type: "integer", nullable: false),
                    Symmetric = table.Column<int>(type: "integer", nullable: false),
                    Hash = table.Column<int>(type: "integer", nullable: false),
                    Unknown = table.Column<int>(type: "integer", nullable: false),
                    Keys = table.Column<int>(type: "integer", nullable: false),
                    CutReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    RuleSetVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    RegistryVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeScans", x => x.Id);
                    table.UniqueConstraint("AK_CodeScans_SiteId_Id", x => new { x.SiteId, x.Id });
                    table.ForeignKey(
                        name: "FK_CodeScans_Systems_SystemId",
                        column: x => x.SystemId,
                        principalTable: "Systems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ScopeExclusions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    RequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovalReference = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScopeExclusions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScopeExclusions_Systems_SystemId",
                        column: x => x.SystemId,
                        principalTable: "Systems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Services",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    SystemNativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    BusinessImpact = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Environment = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Lifecycle = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    FirstKnownAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededById = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Services", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Services_Systems_SystemId",
                        column: x => x.SystemId,
                        principalTable: "Systems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkItemEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    FromStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ToStatus = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkItemEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkItemEvents_WorkItems_WorkItemId",
                        column: x => x.WorkItemId,
                        principalTable: "WorkItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkItemFindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    FindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    LinkedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkItemFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkItemFindings_Findings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "Findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkItemFindings_WorkItems_WorkItemId",
                        column: x => x.WorkItemId,
                        principalTable: "WorkItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Assessments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    PolicyVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RuleKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Purpose = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SubjectKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Result = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, collation: "cove_ci"),
                    SupportingJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    GapsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EvidenceJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SampleCount = table.Column<int>(type: "integer", nullable: false),
                    FailingCount = table.Column<int>(type: "integer", nullable: false),
                    WindowFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DataCutoff = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    Simulated = table.Column<bool>(type: "boolean", nullable: false),
                    FindingId = table.Column<Guid>(type: "uuid", nullable: true),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Assessments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Assessments_PolicyVersions_PolicyVersionId",
                        column: x => x.PolicyVersionId,
                        principalTable: "PolicyVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"ImportRunNumbers\"')"),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Status = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    AdapterKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    AdapterVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SchemaVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ManifestJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ContentDigest = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ContentLength = table.Column<long>(type: "bigint", nullable: true),
                    StagedObjectRef = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CompleteSnapshot = table.Column<bool>(type: "boolean", nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CorrelationId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    Accepted = table.Column<int>(type: "integer", nullable: false),
                    Rejected = table.Column<int>(type: "integer", nullable: false),
                    Duplicate = table.Column<int>(type: "integer", nullable: false),
                    Unresolved = table.Column<int>(type: "integer", nullable: false),
                    LastSafeOffset = table.Column<long>(type: "bigint", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    FailureMessage = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    PreviewOfRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Trigger = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    PullKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportRuns", x => x.Id);
                    table.UniqueConstraint("AK_ImportRuns_SiteId_Id", x => new { x.SiteId, x.Id });
                    table.ForeignKey(
                        name: "FK_ImportRuns_SourceInstances_SourceInstanceId",
                        column: x => x.SourceInstanceId,
                        principalTable: "SourceInstances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SourceRecordRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceEpoch = table.Column<int>(type: "integer", nullable: false),
                    RecordKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    SourceRevision = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    RevisionMethod = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    RevisionOrder = table.Column<long>(type: "bigint", nullable: true),
                    ContentDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OriginalOffset = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true, collation: "cove_ci"),
                    IngestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    RowLocator = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Retained = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    ExtractJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    AmbiguousContent = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceRecordRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceRecordRevisions_SourceInstances_SourceInstanceId",
                        column: x => x.SourceInstanceId,
                        principalTable: "SourceInstances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CodeScanFindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    CodeScanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Path = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Line = table.Column<int>(type: "integer", nullable: false),
                    RuleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    Function = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, collation: "cove_ci"),
                    Algorithm = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "cove_ci"),
                    KeyBits = table.Column<int>(type: "integer", nullable: true),
                    Classification = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true, collation: "cove_ci"),
                    Weakness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true, collation: "cove_ci"),
                    WeaknessReason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    UnknownReason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Text = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeScanFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CodeScanFindings_CodeScans_SiteId_CodeScanId",
                        columns: x => new { x.SiteId, x.CodeScanId },
                        principalTable: "CodeScans",
                        principalColumns: new[] { "SiteId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportRowOutcomes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Offset = table.Column<long>(type: "bigint", nullable: false),
                    RowLocator = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Unresolved = table.Column<bool>(type: "boolean", nullable: false),
                    RecordKind = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    NativeKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Code = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    Field = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportRowOutcomes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportRowOutcomes_ImportRuns_SiteId_ImportRunId",
                        columns: x => new { x.SiteId, x.ImportRunId },
                        principalTable: "ImportRuns",
                        principalColumns: new[] { "SiteId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StagedRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Offset = table.Column<long>(type: "bigint", nullable: false),
                    RecordKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    PayloadJson = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StagedRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StagedRecords_ImportRuns_SiteId_ImportRunId",
                        columns: x => new { x.SiteId, x.ImportRunId },
                        principalTable: "ImportRuns",
                        principalColumns: new[] { "SiteId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FlowRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    FlowId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    IngestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceAddress = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SourcePort = table.Column<int>(type: "integer", nullable: true),
                    DestinationAddress = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    DestinationPort = table.Column<int>(type: "integer", nullable: true),
                    Transport = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Protocol = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ProtocolVersion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Sni = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CipherSuiteName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SelectedGroup = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    SelectedGroupId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    Classification = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Authentication = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    HandshakeSignature = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    CertificateSha256 = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    ProcessName = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    HandshakeCompletion = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    PeerVerification = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ObservedRole = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CaptureQuality = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    EvidenceState = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Method = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    Uncertainty = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FlowRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FlowRevisions_Flows_FlowId",
                        column: x => x.FlowId,
                        principalTable: "Flows",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FlowRevisions_SourceRecordRevisions_SourceRevisionId",
                        column: x => x.SourceRevisionId,
                        principalTable: "SourceRecordRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Assessments_PolicyVersionId",
                table: "Assessments",
                column: "PolicyVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_Assessments_SiteId_FindingId_CreatedAt",
                table: "Assessments",
                columns: new[] { "SiteId", "FindingId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Assessments_SiteId_PolicyVersionId_SubjectKey_CreatedAt",
                table: "Assessments",
                columns: new[] { "SiteId", "PolicyVersionId", "SubjectKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetAliases_AssetId",
                table: "AssetAliases",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetAliases_SiteId_AliasKind_Value",
                table: "AssetAliases",
                columns: new[] { "SiteId", "AliasKind", "Value" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetMerges_SiteId_MergedAssetId_Status",
                table: "AssetMerges",
                columns: new[] { "SiteId", "MergedAssetId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetMerges_SiteId_SurvivingAssetId",
                table: "AssetMerges",
                columns: new[] { "SiteId", "SurvivingAssetId" });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_SiteId_ClientGroup",
                table: "Assets",
                columns: new[] { "SiteId", "ClientGroup" });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_SiteId_SourceInstanceId_NativeKey",
                table: "Assets",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AssistantConnections_SiteId",
                table: "AssistantConnections",
                column: "SiteId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_SiteId_At",
                table: "AuditEvents",
                columns: new[] { "SiteId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_BomComponents_DocumentId",
                table: "BomComponents",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_BomComponents_SiteId_DocumentId_BomRef",
                table: "BomComponents",
                columns: new[] { "SiteId", "DocumentId", "BomRef" });

            migrationBuilder.CreateIndex(
                name: "IX_BomComponents_SiteId_SourceInstanceId_NativeKey",
                table: "BomComponents",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BomDependencies_DocumentId",
                table: "BomDependencies",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_BomDependencies_SiteId_DocumentId",
                table: "BomDependencies",
                columns: new[] { "SiteId", "DocumentId" });

            migrationBuilder.CreateIndex(
                name: "IX_BomDependencies_SiteId_SourceInstanceId_NativeKey",
                table: "BomDependencies",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BomDocuments_SiteId_ArtifactDigest",
                table: "BomDocuments",
                columns: new[] { "SiteId", "ArtifactDigest" });

            migrationBuilder.CreateIndex(
                name: "IX_BomDocuments_SiteId_SourceInstanceId_NativeKey",
                table: "BomDocuments",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BudgetLines_SiteId_Key",
                table: "BudgetLines",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BudgetLines_SiteId_Period",
                table: "BudgetLines",
                columns: new[] { "SiteId", "Period" });

            migrationBuilder.CreateIndex(
                name: "IX_CapabilityDays_SiteId_Day",
                table: "CapabilityDays",
                columns: new[] { "SiteId", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaptureHealth_SiteId_SourceInstanceId_NativeKey",
                table: "CaptureHealth",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Certificates_SiteId_NotAfter",
                table: "Certificates",
                columns: new[] { "SiteId", "NotAfter" });

            migrationBuilder.CreateIndex(
                name: "IX_Certificates_SiteId_Sha256",
                table: "Certificates",
                columns: new[] { "SiteId", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CertificateUses_SiteId_FlowId",
                table: "CertificateUses",
                columns: new[] { "SiteId", "FlowId" });

            migrationBuilder.CreateIndex(
                name: "IX_CertificateUses_SiteId_Sha256",
                table: "CertificateUses",
                columns: new[] { "SiteId", "Sha256" });

            migrationBuilder.CreateIndex(
                name: "IX_CertificateUses_SourceRevisionId",
                table: "CertificateUses",
                column: "SourceRevisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CodeScanFindings_SiteId_CodeScanId_Number",
                table: "CodeScanFindings",
                columns: new[] { "SiteId", "CodeScanId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CodeScans_SiteId_UploadedAt",
                table: "CodeScans",
                columns: new[] { "SiteId", "UploadedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CodeScans_SystemId",
                table: "CodeScans",
                column: "SystemId");

            migrationBuilder.CreateIndex(
                name: "IX_CoverageRequirements_SiteId_SystemClass_Criticality_Area",
                table: "CoverageRequirements",
                columns: new[] { "SiteId", "SystemClass", "Criticality", "Area" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_SiteId_AssetId",
                table: "Deployments",
                columns: new[] { "SiteId", "AssetId" });

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_SiteId_SourceInstanceId_NativeKey",
                table: "Deployments",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DiverPublicNames_SiteId_DiverId_Name",
                table: "DiverPublicNames",
                columns: new[] { "SiteId", "DiverId", "Name" },
                unique: true,
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Divers_SiteId_Code",
                table: "Divers",
                columns: new[] { "SiteId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EndpointReports_SiteId_SourceInstanceId_Lineage_RunId_Corre~",
                table: "EndpointReports",
                columns: new[] { "SiteId", "SourceInstanceId", "Lineage", "RunId", "CorrelatedFlowKey" });

            migrationBuilder.CreateIndex(
                name: "IX_EndpointReports_SourceRevisionId",
                table: "EndpointReports",
                column: "SourceRevisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Endpoints_AssetId",
                table: "Endpoints",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_Endpoints_SiteId_Hostname_Port",
                table: "Endpoints",
                columns: new[] { "SiteId", "Hostname", "Port" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceFacts_SiteId_FactKind_Product_Release",
                table: "EvidenceFacts",
                columns: new[] { "SiteId", "FactKind", "Product", "Release" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceFacts_SiteId_FactKind_SubjectType_SubjectKey",
                table: "EvidenceFacts",
                columns: new[] { "SiteId", "FactKind", "SubjectType", "SubjectKey" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceFacts_SiteId_SourceInstanceId_NativeKey",
                table: "EvidenceFacts",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Exceptions_FindingId",
                table: "Exceptions",
                column: "FindingId");

            migrationBuilder.CreateIndex(
                name: "IX_Exceptions_Number",
                table: "Exceptions",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Exceptions_SiteId_FindingId_Status",
                table: "Exceptions",
                columns: new[] { "SiteId", "FindingId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Exceptions_SiteId_Status_ExpiresAt",
                table: "Exceptions",
                columns: new[] { "SiteId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FindingEvents_FindingId",
                table: "FindingEvents",
                column: "FindingId");

            migrationBuilder.CreateIndex(
                name: "IX_FindingEvents_SiteId_FindingId_At",
                table: "FindingEvents",
                columns: new[] { "SiteId", "FindingId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_Findings_Number",
                table: "Findings",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Findings_SiteId_Key",
                table: "Findings",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Findings_SiteId_ServiceId",
                table: "Findings",
                columns: new[] { "SiteId", "ServiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_Findings_SiteId_Status",
                table: "Findings",
                columns: new[] { "SiteId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_FlowRevisions_FlowId",
                table: "FlowRevisions",
                column: "FlowId");

            migrationBuilder.CreateIndex(
                name: "IX_FlowRevisions_SiteId_FlowId_RevisionOrder_IngestedAt",
                table: "FlowRevisions",
                columns: new[] { "SiteId", "FlowId", "RevisionOrder", "IngestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FlowRevisions_SiteId_Sni_DestinationPort_ObservedAt",
                table: "FlowRevisions",
                columns: new[] { "SiteId", "Sni", "DestinationPort", "ObservedAt" },
                filter: "\"CertificateSha256\" IS NOT NULL")
                .Annotation("Npgsql:IndexInclude", new[] { "CertificateSha256", "FlowId" })
                .Annotation("Npgsql:IndexNullSortOrder", new[] { NullSortOrder.Unspecified, NullSortOrder.Unspecified, NullSortOrder.Unspecified, NullSortOrder.NullsFirst });

            migrationBuilder.CreateIndex(
                name: "IX_FlowRevisions_SourceRevisionId",
                table: "FlowRevisions",
                column: "SourceRevisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_MatchStatus",
                table: "Flows",
                columns: new[] { "SiteId", "MatchStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_ObservedAt",
                table: "Flows",
                columns: new[] { "SiteId", "ObservedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_ServiceId_ObservedAt",
                table: "Flows",
                columns: new[] { "SiteId", "ServiceId", "ObservedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_SourceInstanceId_SourceEpoch_Lineage_RunId_Flo~",
                table: "Flows",
                columns: new[] { "SiteId", "SourceInstanceId", "SourceEpoch", "Lineage", "RunId", "FlowKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_SupersededById",
                table: "Flows",
                columns: new[] { "SiteId", "SupersededById" },
                filter: "\"SupersededById\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Goals_SiteId_TargetDate",
                table: "Goals",
                columns: new[] { "SiteId", "TargetDate" });

            migrationBuilder.CreateIndex(
                name: "IX_GoalSystems_SiteId_GoalId_SystemId",
                table: "GoalSystems",
                columns: new[] { "SiteId", "GoalId", "SystemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRecords_SiteId_Caller_Operation_Key",
                table: "IdempotencyRecords",
                columns: new[] { "SiteId", "Caller", "Operation", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportRowOutcomes_SiteId_ImportRunId_Offset",
                table: "ImportRowOutcomes",
                columns: new[] { "SiteId", "ImportRunId", "Offset" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportRuns_Number",
                table: "ImportRuns",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportRuns_SiteId_SourceInstanceId_CreatedAt",
                table: "ImportRuns",
                columns: new[] { "SiteId", "SourceInstanceId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportRuns_SourceInstanceId",
                table: "ImportRuns",
                column: "SourceInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_Inbox_MessageId",
                table: "Inbox",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_MatchCandidates_SiteId_Status_CreatedAt",
                table: "MatchCandidates",
                columns: new[] { "SiteId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MatchCandidates_SiteId_SubjectKind_SubjectId_Aspect",
                table: "MatchCandidates",
                columns: new[] { "SiteId", "SubjectKind", "SubjectId", "Aspect" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MatchDecisions_SiteId_MatchCandidateId",
                table: "MatchDecisions",
                columns: new[] { "SiteId", "MatchCandidateId" });

            migrationBuilder.CreateIndex(
                name: "IX_MatchDecisions_SiteId_SubjectKey_Aspect_At",
                table: "MatchDecisions",
                columns: new[] { "SiteId", "SubjectKey", "Aspect", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_MilestoneLinks_SiteId_PrerequisiteId_DependentId",
                table: "MilestoneLinks",
                columns: new[] { "SiteId", "PrerequisiteId", "DependentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Milestones_SiteId_Key",
                table: "Milestones",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notices_SiteId_DedupeKey",
                table: "Notices",
                columns: new[] { "SiteId", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Obligations_SiteId_Key_Version",
                table: "Obligations",
                columns: new[] { "SiteId", "Key", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObligationScopes_SiteId_ObligationKey_SubjectKind_SubjectId",
                table: "ObligationScopes",
                columns: new[] { "SiteId", "ObligationKey", "SubjectKind", "SubjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OfflinePackages_SiteId_PackageId",
                table: "OfflinePackages",
                columns: new[] { "SiteId", "PackageId" },
                unique: true,
                filter: "\"Status\" = 'accepted'");

            migrationBuilder.CreateIndex(
                name: "IX_OfflinePackages_SiteId_ReceivedAt",
                table: "OfflinePackages",
                columns: new[] { "SiteId", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_DeadAt",
                table: "Outbox",
                column: "DeadAt",
                filter: "\"DeadAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_DoneAt",
                table: "Outbox",
                column: "DoneAt",
                filter: "\"DoneAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_Topic_CreatedAt",
                table: "Outbox",
                columns: new[] { "Topic", "CreatedAt" },
                filter: "\"DoneAt\" IS NULL AND \"DeadAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerAssignments_SiteId_SubjectKind_SubjectId_Responsibilit~",
                table: "OwnerAssignments",
                columns: new[] { "SiteId", "SubjectKind", "SubjectId", "Responsibility", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_PlanChanges_SiteId_ChangedAt",
                table: "PlanChanges",
                columns: new[] { "SiteId", "ChangedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PolicyProfiles_SiteId_Key",
                table: "PolicyProfiles",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PolicyVersions_ProfileId",
                table: "PolicyVersions",
                column: "ProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_PolicyVersions_SiteId_ProfileId_Number",
                table: "PolicyVersions",
                columns: new[] { "SiteId", "ProfileId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PriorityOverrides_SiteId_FindingId",
                table: "PriorityOverrides",
                columns: new[] { "SiteId", "FindingId" },
                unique: true,
                filter: "\"EndedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Relationships_SiteId_SourceInstanceId_NativeKey",
                table: "Relationships",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportDefinitions_Enabled_NextRunAt",
                table: "ReportDefinitions",
                columns: new[] { "Enabled", "NextRunAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportDefinitions_SiteId_Name",
                table: "ReportDefinitions",
                columns: new[] { "SiteId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_Number",
                table: "ReportJobs",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_SiteId_CreatedAt",
                table: "ReportJobs",
                columns: new[] { "SiteId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RoleBindings_SiteId_SubjectKind_Subject_Role",
                table: "RoleBindings",
                columns: new[] { "SiteId", "SubjectKind", "Subject", "Role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RoleBindings_SubjectKind_Subject",
                table: "RoleBindings",
                columns: new[] { "SubjectKind", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_ScanResults_SiteId_EndpointId_ObservedAt",
                table: "ScanResults",
                columns: new[] { "SiteId", "EndpointId", "ObservedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ScanResults_SiteId_ScanId_PluginId",
                table: "ScanResults",
                columns: new[] { "SiteId", "ScanId", "PluginId" });

            migrationBuilder.CreateIndex(
                name: "IX_ScanResults_SiteId_SourceInstanceId_NativeKey",
                table: "ScanResults",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleOccurrences_SiteId_SubjectKind_SubjectId_DueAt",
                table: "ScheduleOccurrences",
                columns: new[] { "SiteId", "SubjectKind", "SubjectId", "DueAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScopeExclusions_SiteId_SystemId_Status",
                table: "ScopeExclusions",
                columns: new[] { "SiteId", "SystemId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ScopeExclusions_SystemId",
                table: "ScopeExclusions",
                column: "SystemId");

            migrationBuilder.CreateIndex(
                name: "IX_Services_SiteId_SourceInstanceId_NativeKey",
                table: "Services",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Services_SystemId",
                table: "Services",
                column: "SystemId");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceSegments_SiteId_ServiceId_Sequence",
                table: "ServiceSegments",
                columns: new[] { "SiteId", "ServiceId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceSegments_SiteId_SourceInstanceId_NativeKey",
                table: "ServiceSegments",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServiceSegments_SiteId_TargetEndpointId",
                table: "ServiceSegments",
                columns: new[] { "SiteId", "TargetEndpointId" });

            migrationBuilder.CreateIndex(
                name: "IX_SharedUpgrades_SiteId_Key",
                table: "SharedUpgrades",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sites_Code",
                table: "Sites",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SnapshotFlows_SiteId_SnapshotId_SegmentId",
                table: "SnapshotFlows",
                columns: new[] { "SiteId", "SnapshotId", "SegmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_SnapshotFlows_SnapshotId_FlowId",
                table: "SnapshotFlows",
                columns: new[] { "SnapshotId", "FlowId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Snapshots_Number",
                table: "Snapshots",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Snapshots_SiteId_CreatedAt",
                table: "Snapshots",
                columns: new[] { "SiteId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SourceInstances_SiteId_Code",
                table: "SourceInstances",
                columns: new[] { "SiteId", "Code" },
                unique: true,
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SourceRecordRevisions_SiteId_ImportRunId",
                table: "SourceRecordRevisions",
                columns: new[] { "SiteId", "ImportRunId" });

            migrationBuilder.CreateIndex(
                name: "IX_SourceRecordRevisions_SiteId_SourceInstanceId_SourceEpoch_R~",
                table: "SourceRecordRevisions",
                columns: new[] { "SiteId", "SourceInstanceId", "SourceEpoch", "RecordKind", "NativeKey", "SourceRevision", "ContentDigest" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceRecordRevisions_SourceInstanceId",
                table: "SourceRecordRevisions",
                column: "SourceInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_StagedRecords_SiteId_ImportRunId_Offset",
                table: "StagedRecords",
                columns: new[] { "SiteId", "ImportRunId", "Offset" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierStatements_SiteId_Product_Release",
                table: "SupplierStatements",
                columns: new[] { "SiteId", "Product", "Release" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierStatements_SiteId_SourceInstanceId_NativeKey",
                table: "SupplierStatements",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Systems_SiteId_SourceInstanceId_NativeKey",
                table: "Systems",
                columns: new[] { "SiteId", "SourceInstanceId", "NativeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ThreatDates_SiteId_Number",
                table: "ThreatDates",
                columns: new[] { "SiteId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UpgradeConsumers_SiteId_UpgradeId_ServiceId",
                table: "UpgradeConsumers",
                columns: new[] { "SiteId", "UpgradeId", "ServiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UpstreamPolicyResults_SourceRevisionId",
                table: "UpstreamPolicyResults",
                column: "SourceRevisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemEvents_SiteId_WorkItemId_At",
                table: "WorkItemEvents",
                columns: new[] { "SiteId", "WorkItemId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemEvents_WorkItemId",
                table: "WorkItemEvents",
                column: "WorkItemId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemFindings_FindingId",
                table: "WorkItemFindings",
                column: "FindingId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemFindings_SiteId_FindingId",
                table: "WorkItemFindings",
                columns: new[] { "SiteId", "FindingId" },
                unique: true,
                filter: "\"Active\"");

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemFindings_SiteId_WorkItemId",
                table: "WorkItemFindings",
                columns: new[] { "SiteId", "WorkItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemFindings_WorkItemId",
                table: "WorkItemFindings",
                column: "WorkItemId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkItems_Number",
                table: "WorkItems",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkItems_SiteId_RequestKey",
                table: "WorkItems",
                columns: new[] { "SiteId", "RequestKey" },
                unique: true,
                filter: "\"RequestKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkItems_SiteId_Status_DueDate",
                table: "WorkItems",
                columns: new[] { "SiteId", "Status", "DueDate" });

            migrationBuilder.Sql(RowLevelSecuritySql.Protect(Tables));
            migrationBuilder.Sql(RowLevelSecuritySql.Protect("Outbox", "RoleBindings"));
            migrationBuilder.Sql(RowLevelSecuritySql.ProtectWithShared("AuditEvents"));
            migrationBuilder.Sql(ApplicationRoleSql.CreateRole);
            migrationBuilder.Sql(ApplicationRoleSql.Grant);
            migrationBuilder.Sql(CrossSiteSql.Create);
            migrationBuilder.Sql(AuditTrailSql.PurgeFunction);
            migrationBuilder.Sql(AuditTrailSql.AppendOnly);
            migrationBuilder.Sql(BiViewsSql.Create);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The roles stay: they belong to the database server, not to this database.
            migrationBuilder.Sql(BiViewsSql.Drop);
            migrationBuilder.Sql(CrossSiteSql.Drop);
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS public."PurgeAuditEvents"(integer, integer, text);""");

            migrationBuilder.DropTable(
                name: "Assessments");

            migrationBuilder.DropTable(
                name: "AssetAliases");

            migrationBuilder.DropTable(
                name: "AssetMerges");

            migrationBuilder.DropTable(
                name: "AssistantConnections");

            migrationBuilder.DropTable(
                name: "AuditEvents");

            migrationBuilder.DropTable(
                name: "BomComponents");

            migrationBuilder.DropTable(
                name: "BomDependencies");

            migrationBuilder.DropTable(
                name: "BudgetLines");

            migrationBuilder.DropTable(
                name: "CapabilityDays");

            migrationBuilder.DropTable(
                name: "CaptureHealth");

            migrationBuilder.DropTable(
                name: "CertificateAlerts");

            migrationBuilder.DropTable(
                name: "Certificates");

            migrationBuilder.DropTable(
                name: "CertificateUses");

            migrationBuilder.DropTable(
                name: "CodeScanFindings");

            migrationBuilder.DropTable(
                name: "CoverageRequirements");

            migrationBuilder.DropTable(
                name: "Deployments");

            migrationBuilder.DropTable(
                name: "DiverPublicNames");

            migrationBuilder.DropTable(
                name: "Divers");

            migrationBuilder.DropTable(
                name: "EndpointReports");

            migrationBuilder.DropTable(
                name: "Endpoints");

            migrationBuilder.DropTable(
                name: "EvidenceFacts");

            migrationBuilder.DropTable(
                name: "Exceptions");

            migrationBuilder.DropTable(
                name: "FindingEvents");

            migrationBuilder.DropTable(
                name: "FlowRevisions");

            migrationBuilder.DropTable(
                name: "GoalSystems");

            migrationBuilder.DropTable(
                name: "IdempotencyRecords");

            migrationBuilder.DropTable(
                name: "ImportRowOutcomes");

            migrationBuilder.DropTable(
                name: "Inbox");

            migrationBuilder.DropTable(
                name: "MatchCandidates");

            migrationBuilder.DropTable(
                name: "MatchDecisions");

            migrationBuilder.DropTable(
                name: "MilestoneLinks");

            migrationBuilder.DropTable(
                name: "Milestones");

            migrationBuilder.DropTable(
                name: "Notices");

            migrationBuilder.DropTable(
                name: "Obligations");

            migrationBuilder.DropTable(
                name: "ObligationScopes");

            migrationBuilder.DropTable(
                name: "OfflinePackages");

            migrationBuilder.DropTable(
                name: "Outbox");

            migrationBuilder.DropTable(
                name: "OwnerAssignments");

            migrationBuilder.DropTable(
                name: "PlanChanges");

            migrationBuilder.DropTable(
                name: "PriorityOverrides");

            migrationBuilder.DropTable(
                name: "ProtectionKeys");

            migrationBuilder.DropTable(
                name: "Relationships");

            migrationBuilder.DropTable(
                name: "ReportDefinitions");

            migrationBuilder.DropTable(
                name: "ReportJobs");

            migrationBuilder.DropTable(
                name: "RoleBindings");

            migrationBuilder.DropTable(
                name: "ScanResults");

            migrationBuilder.DropTable(
                name: "ScheduleOccurrences");

            migrationBuilder.DropTable(
                name: "ScopeExclusions");

            migrationBuilder.DropTable(
                name: "Services");

            migrationBuilder.DropTable(
                name: "ServiceSegments");

            migrationBuilder.DropTable(
                name: "SharedUpgrades");

            migrationBuilder.DropTable(
                name: "SnapshotFlows");

            migrationBuilder.DropTable(
                name: "StagedRecords");

            migrationBuilder.DropTable(
                name: "SupplierStatements");

            migrationBuilder.DropTable(
                name: "ThreatDates");

            migrationBuilder.DropTable(
                name: "UpgradeConsumers");

            migrationBuilder.DropTable(
                name: "UpstreamPolicyResults");

            migrationBuilder.DropTable(
                name: "WorkItemEvents");

            migrationBuilder.DropTable(
                name: "WorkItemFindings");

            migrationBuilder.DropTable(
                name: "PolicyVersions");

            migrationBuilder.DropTable(
                name: "BomDocuments");

            migrationBuilder.DropTable(
                name: "CodeScans");

            migrationBuilder.DropTable(
                name: "Assets");

            migrationBuilder.DropTable(
                name: "Flows");

            migrationBuilder.DropTable(
                name: "SourceRecordRevisions");

            migrationBuilder.DropTable(
                name: "Goals");

            migrationBuilder.DropTable(
                name: "Snapshots");

            migrationBuilder.DropTable(
                name: "ImportRuns");

            migrationBuilder.DropTable(
                name: "Findings");

            migrationBuilder.DropTable(
                name: "WorkItems");

            migrationBuilder.DropTable(
                name: "PolicyProfiles");

            migrationBuilder.DropTable(
                name: "Systems");

            migrationBuilder.DropTable(
                name: "SourceInstances");

            migrationBuilder.DropTable(
                name: "Sites");

            migrationBuilder.DropSequence(
                name: "ExceptionNumbers");

            migrationBuilder.DropSequence(
                name: "FindingNumbers");

            migrationBuilder.DropSequence(
                name: "ImportRunNumbers");

            migrationBuilder.DropSequence(
                name: "ReportNumbers");

            migrationBuilder.DropSequence(
                name: "ScheduleFence");

            migrationBuilder.DropSequence(
                name: "SnapshotNumbers");

            migrationBuilder.DropSequence(
                name: "WorkItemNumbers");
        }
    }
}
