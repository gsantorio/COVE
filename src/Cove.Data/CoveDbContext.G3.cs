using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data;

public sealed partial class CoveDbContext
{
    public DbSet<Obligation> Obligations => Set<Obligation>();
    public DbSet<ObligationScope> ObligationScopes => Set<ObligationScope>();
    public DbSet<PriorityOverride> PriorityOverrides => Set<PriorityOverride>();
    public DbSet<Milestone> Milestones => Set<Milestone>();
    public DbSet<MilestoneLink> MilestoneLinks => Set<MilestoneLink>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<GoalSystem> GoalSystems => Set<GoalSystem>();
    public DbSet<PlanChange> PlanChanges => Set<PlanChange>();
    public DbSet<SharedUpgrade> SharedUpgrades => Set<SharedUpgrade>();
    public DbSet<UpgradeConsumer> UpgradeConsumers => Set<UpgradeConsumer>();
    public DbSet<BudgetLine> BudgetLines => Set<BudgetLine>();
    public DbSet<Notice> Notices => Set<Notice>();
    public DbSet<ScheduleOccurrence> ScheduleOccurrences => Set<ScheduleOccurrence>();
    public DbSet<OfflinePackage> OfflinePackages => Set<OfflinePackage>();
    public DbSet<Diver> Divers => Set<Diver>();
    public DbSet<CertificateAlert> CertificateAlerts => Set<CertificateAlert>();
    public DbSet<DiverPublicName> DiverPublicNames => Set<DiverPublicName>();
    public DbSet<CapabilityDay> CapabilityDays => Set<CapabilityDay>();
    public DbSet<ThreatDate> ThreatDates => Set<ThreatDate>();
    public DbSet<CodeScan> CodeScans => Set<CodeScan>();
    public DbSet<CodeScanFinding> CodeScanFindings => Set<CodeScanFinding>();
    public DbSet<CodeHost> CodeHosts => Set<CodeHost>();
    public DbSet<CodeUploadKey> CodeUploadKeys => Set<CodeUploadKey>();
    public DbSet<AssistantConnection> AssistantConnections => Set<AssistantConnection>();

    private static void ConfigureG3(ModelBuilder b)
    {
        b.Entity<Obligation>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.Key, x.Version }).IsUnique();
        });
        b.Entity<ObligationScope>(e =>
        {
            e.Property(x => x.ObligationKey).HasMaxLength(64);
            e.Property(x => x.SubjectKind).HasMaxLength(16);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.ObligationKey, x.SubjectKind, x.SubjectId }).IsUnique();
        });
        b.Entity<PriorityOverride>(e =>
        {
            e.Property(x => x.Placement).HasMaxLength(8);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.EndReason).HasMaxLength(1000);
            // One override in force per finding.
            e.HasIndex(x => new { x.SiteId, x.FindingId }).IsUnique().HasFilter("\"EndedAt\" IS NULL");
        });
        b.Entity<Milestone>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Track).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
        });
        b.Entity<MilestoneLink>(e =>
        {
            e.HasIndex(x => new { x.SiteId, x.PrerequisiteId, x.DependentId }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_MilestoneLinks_NotSelf", "\"PrerequisiteId\" <> \"DependentId\""));
        });
        b.Entity<Goal>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Measure).HasMaxLength(16);
            e.Property(x => x.RuleKey).HasMaxLength(64);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.TargetDate });
            e.ToTable(t => t.HasCheckConstraint("CK_Goals_Rule", "(\"Measure\" = 'rule' AND \"ProfileId\" IS NOT NULL AND \"RuleKey\" IS NOT NULL) OR (\"Measure\" <> 'rule' AND \"ProfileId\" IS NULL AND \"RuleKey\" IS NULL)"));
        });
        b.Entity<GoalSystem>(e =>
        {
            e.HasIndex(x => new { x.SiteId, x.GoalId, x.SystemId }).IsUnique();
            e.HasOne<Goal>().WithMany().HasForeignKey(x => new { x.SiteId, x.GoalId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<PlanChange>(e =>
        {
            e.Property(x => x.SubjectKind).HasMaxLength(20);
            e.Property(x => x.SubjectKey).HasMaxLength(100);
            e.Property(x => x.Field).HasMaxLength(40);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.ChangedAt });
        });
        b.Entity<ThreatDate>(e =>
        {
            e.Property(x => x.Basis).HasMaxLength(500);
            // Two people changing it at once: one of them gets a conflict.
            e.HasIndex(x => new { x.SiteId, x.Number }).IsUnique();
        });
        b.Entity<SharedUpgrade>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
        });
        b.Entity<UpgradeConsumer>(e =>
        {
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.UpgradeId, x.ServiceId }).IsUnique();
        });
        b.Entity<BudgetLine>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Period).HasMaxLength(7);
            e.Property(x => x.Category).HasMaxLength(16);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Hours).HasPrecision(12, 2);
            e.Property(x => x.Rate).HasPrecision(12, 2);
            e.Property(x => x.Amount).HasPrecision(14, 2);
            e.Property(x => x.Basis).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.Period });
            e.ToTable(t => t.HasCheckConstraint("CK_BudgetLines_Shape",
                "(\"Category\" = 'labour' AND \"Hours\" IS NOT NULL AND \"Rate\" IS NOT NULL AND \"Amount\" IS NULL AND \"Hours\" >= 0 AND \"Rate\" >= 0) OR (\"Category\" = 'purchase' AND \"Amount\" IS NOT NULL AND \"Hours\" IS NULL AND \"Rate\" IS NULL AND \"Amount\" >= 0)"));
        });
        b.HasSequence<long>("ScheduleFence");
        b.Entity<ScheduleOccurrence>(e =>
        {
            e.Property(x => x.SubjectKind).HasMaxLength(20);
            e.Property(x => x.Token).HasDefaultValueSql("nextval('\"ScheduleFence\"')");
            e.HasIndex(x => new { x.SiteId, x.SubjectKind, x.SubjectId, x.DueAt }).IsUnique();
        });
        b.Entity<DiverPublicName>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(253);
            e.Property(x => x.Basis).HasMaxLength(16);
            e.Property(x => x.AddedBy).HasMaxLength(200);
            e.Property(x => x.RemovedBy).HasMaxLength(200);
            e.Property(x => x.LastState).HasMaxLength(16);
            // A name stands once for a diver. Removed rows stay as the record of who listed and removed it.
            e.HasIndex(x => new { x.SiteId, x.DiverId, x.Name }).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
        });
        b.Entity<CertificateAlert>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.SubjectContains).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
        });
        // One row per site and day; writing a day again replaces it.
        b.Entity<CapabilityDay>().HasIndex(x => new { x.SiteId, x.Day }).IsUnique();
        b.Entity<AssistantConnection>(e =>
        {
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.BaseUrl).HasMaxLength(400);
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.KeyReference).HasMaxLength(128);
            e.Property(x => x.KeyProtected).HasMaxLength(4000);
            e.Property(x => x.KeyEnding).HasMaxLength(4);
            e.Property(x => x.ChangedBy).HasMaxLength(200);
            // One helper per site.
            e.HasIndex(x => x.SiteId).IsUnique();
        });
        b.Entity<CodeScan>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.UploadedBy).HasMaxLength(256);
            e.Property(x => x.LanguagesJson).HasMaxLength(2000);
            e.Property(x => x.SkippedJson).HasMaxLength(2000);
            e.Property(x => x.CutReason).HasMaxLength(1000);
            e.Property(x => x.RuleSetVersion).HasMaxLength(40);
            e.Property(x => x.RegistryVersion).HasMaxLength(40);
            // Generated, so a replica of the last version that does not know the column can go on saving. Twice as long as the name: İ becomes two characters.
            e.Property(x => x.NameKey).HasMaxLength(400).HasComputedColumnSql("lower(btrim(\"Name\"))", stored: true);
            // The default also serves a row written before this column was there.
            e.Property(x => x.Source).HasMaxLength(16).HasDefaultValue(CodeScanSource.Upload);
            e.Property(x => x.RepositoryUrl).HasMaxLength(400);
            e.Property(x => x.RepositoryKind).HasMaxLength(16);
            e.Property(x => x.RepositoryRef).HasMaxLength(200);
            e.Property(x => x.LibrariesJson).HasColumnType("text").HasDefaultValue("[]");
            e.Property(x => x.LibraryListVersion).HasMaxLength(40);
            e.HasIndex(x => new { x.SiteId, x.UploadedAt });
            e.HasIndex(x => new { x.SiteId, x.NameKey, x.UploadedAt });
            e.HasOne<SystemRecordEntity>().WithMany().HasForeignKey(x => x.SystemId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<CodeHost>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.BaseUrl).HasMaxLength(400);
            e.Property(x => x.TokenProtected).HasMaxLength(4000);
            e.Property(x => x.TokenEnding).HasMaxLength(4);
            // An address and a token belong to one request: of two changes at once, one gets a conflict.
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Property(x => x.ChangedBy).HasMaxLength(256);
            e.Property(x => x.ChangedByName).HasMaxLength(200);
            e.HasIndex(x => new { x.SiteId, x.Name }).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
        });
        b.Entity<CodeUploadKey>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.RepositoryUrl).HasMaxLength(400);
            e.Property(x => x.RepositoryKind).HasMaxLength(16);
            e.Property(x => x.KeyHash).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.Property(x => x.CreatedByName).HasMaxLength(200);
            e.Property(x => x.RevokedBy).HasMaxLength(256);
            e.HasIndex(x => new { x.SiteId, x.CreatedAt });
            e.HasOne<SystemRecordEntity>().WithMany().HasForeignKey(x => x.SystemId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<CodeScanFinding>(e =>
        {
            e.Property(x => x.RuleId).HasMaxLength(64);
            e.Property(x => x.Function).HasMaxLength(20);
            e.Property(x => x.Algorithm).HasMaxLength(200);
            e.Property(x => x.Classification).HasMaxLength(16);
            e.Property(x => x.Weakness).HasMaxLength(16);
            e.Property(x => x.Text).HasMaxLength(240);
            e.HasIndex(x => new { x.SiteId, x.CodeScanId, x.Number }).IsUnique();
            e.HasOne<CodeScan>().WithMany().HasForeignKey(x => new { x.SiteId, x.CodeScanId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Diver>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(64);
            e.Property(x => x.Target).HasMaxLength(400);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.EnrolTokenHash).HasMaxLength(64);
            e.Property(x => x.KeyHash).HasMaxLength(64);
            e.Property(x => x.Hostname).HasMaxLength(255);
            e.Property(x => x.ReportedVersion).HasMaxLength(64);
            e.Property(x => x.RequestedBy).HasMaxLength(400);
            e.HasIndex(x => new { x.SiteId, x.Code }).IsUnique();
        });
        b.Entity<OfflinePackage>(e =>
        {
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.KeyId).HasMaxLength(128);
            e.Property(x => x.ManifestSha256).HasMaxLength(64);
            e.Property(x => x.FailedCheck).HasMaxLength(40);
            e.Property(x => x.FailureCode).HasMaxLength(60);
            e.Property(x => x.ImportsJson).HasColumnType("text");
            // A package is accepted once. Refusals are kept as a record and do not block a later, valid presentation.
            e.HasIndex(x => new { x.SiteId, x.PackageId }).IsUnique().HasFilter("\"Status\" = 'accepted'");
            e.HasIndex(x => new { x.SiteId, x.ReceivedAt });
        });
        b.Entity<Notice>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.DedupeKey).HasMaxLength(200);
            e.Property(x => x.SubjectKind).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Summary).HasMaxLength(1000);
            // The same notice for the same recipient exists once, however often it is raised or retried.
            e.HasIndex(x => new { x.SiteId, x.DedupeKey }).IsUnique();
        });
    }
}
