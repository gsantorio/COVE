using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data;

public sealed partial class CoveDbContext
{
    public DbSet<ScopeExclusion> ScopeExclusions => Set<ScopeExclusion>();
    public DbSet<CoverageRequirement> CoverageRequirements => Set<CoverageRequirement>();
    public DbSet<ScanResult> ScanResults => Set<ScanResult>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<CertificateUse> CertificateUses => Set<CertificateUse>();
    public DbSet<BomDocument> BomDocuments => Set<BomDocument>();
    public DbSet<BomComponent> BomComponents => Set<BomComponent>();
    public DbSet<BomDependency> BomDependencies => Set<BomDependency>();
    public DbSet<SupplierStatement> SupplierStatements => Set<SupplierStatement>();
    public DbSet<EvidenceFact> EvidenceFacts => Set<EvidenceFact>();
    public DbSet<MatchDecision> MatchDecisions => Set<MatchDecision>();
    public DbSet<AssetMerge> AssetMerges => Set<AssetMerge>();
    public DbSet<PolicyProfile> PolicyProfiles => Set<PolicyProfile>();
    public DbSet<PolicyVersion> PolicyVersions => Set<PolicyVersion>();
    public DbSet<Snapshot> Snapshots => Set<Snapshot>();
    public DbSet<SnapshotFlow> SnapshotFlows => Set<SnapshotFlow>();
    public DbSet<Assessment> Assessments => Set<Assessment>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<FindingEvent> FindingEvents => Set<FindingEvent>();
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<WorkItemFinding> WorkItemFindings => Set<WorkItemFinding>();
    public DbSet<WorkItemEvent> WorkItemEvents => Set<WorkItemEvent>();
    public DbSet<ExceptionDecision> Exceptions => Set<ExceptionDecision>();
    public DbSet<ReportDefinition> ReportDefinitions => Set<ReportDefinition>();
    public DbSet<ReportJob> ReportJobs => Set<ReportJob>();

    private static void ConfigureG2(ModelBuilder b)
    {
        foreach (var name in new[] { "FindingNumbers", "WorkItemNumbers", "ExceptionNumbers", "SnapshotNumbers", "ReportNumbers" })
            b.HasSequence<long>(name).StartsAt(1).IncrementsBy(1);

        b.Entity<ScopeExclusion>(e =>
        {
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.SystemId, x.Status });
            e.HasOne<SystemRecordEntity>().WithMany().HasForeignKey(x => x.SystemId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<CoverageRequirement>(e =>
        {
            e.Property(x => x.Area).HasMaxLength(32);
            e.HasIndex(x => new { x.SiteId, x.SystemClass, x.Criticality, x.Area }).IsUnique();
        });

        Native<ScanResult>(b, "ScanResults");
        b.Entity<ScanResult>(e =>
        {
            e.Property(x => x.OfferedGroupsJson).HasColumnType("text");
            e.Property(x => x.ItemsJson).HasColumnType("text");
            e.Property(x => x.NotesJson).HasColumnType("text");
            e.Property(x => x.TestContext).HasMaxLength(2000);
            e.Property(x => x.MatchReasons).HasColumnType("text");
            e.Property(x => x.PluginId).HasMaxLength(32);
            e.Property(x => x.ResultKind).HasMaxLength(32);
            e.HasIndex(x => new { x.SiteId, x.EndpointId, x.ObservedAt });
            e.HasIndex(x => new { x.SiteId, x.ScanId, x.PluginId });
        });
        b.Entity<Certificate>(e =>
        {
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.IssuerSha256).HasMaxLength(64);
            e.Property(x => x.SubjectAlternativeNamesJson).HasColumnType("text");
            e.HasIndex(x => new { x.SiteId, x.Sha256 }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.NotAfter });
        });
        b.Entity<CertificateUse>(e =>
        {
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Role).HasMaxLength(32);
            e.HasIndex(x => new { x.SiteId, x.Sha256 });
            e.HasIndex(x => new { x.SiteId, x.FlowId });
            e.HasIndex(x => new { x.SiteId, x.Hostname, x.Port, x.Sha256, x.ObservedAt });
            e.HasIndex(x => x.SourceRevisionId).IsUnique();
        });
        Native<BomDocument>(b, "BomDocuments");
        b.Entity<BomDocument>(e =>
        {
            e.Property(x => x.UnresolvedReferencesJson).HasColumnType("text");
            e.HasIndex(x => new { x.SiteId, x.ArtifactDigest });
        });
        Native<BomComponent>(b, "BomComponents");
        b.Entity<BomComponent>(e =>
        {
            e.Property(x => x.DetailJson).HasColumnType("text");
            e.Property(x => x.Purl).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.DocumentId, x.BomRef });
            e.HasOne<BomDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });
        Native<BomDependency>(b, "BomDependencies");
        b.Entity<BomDependency>(e =>
        {
            e.Property(x => x.DependsOnJson).HasColumnType("text");
            e.Property(x => x.ProvidesJson).HasColumnType("text");
            e.HasIndex(x => new { x.SiteId, x.DocumentId });
            e.HasOne<BomDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });
        Native<SupplierStatement>(b, "SupplierStatements");
        b.Entity<SupplierStatement>().HasIndex(x => new { x.SiteId, x.Product, x.Release });
        Native<EvidenceFact>(b, "EvidenceFacts");
        b.Entity<EvidenceFact>(e =>
        {
            e.Property(x => x.FactKind).HasMaxLength(40);
            e.Property(x => x.AttributesJson).HasColumnType("text");
            e.Property(x => x.SubjectType).HasMaxLength(20);
            e.Property(x => x.SubjectKey).HasMaxLength(300);
            e.Property(x => x.Product).HasMaxLength(200);
            e.Property(x => x.Release).HasMaxLength(100);
            e.Property(x => x.Reference).HasMaxLength(300);
            e.Property(x => x.EvidenceState).HasMaxLength(20);
            e.Property(x => x.UnresolvedReason).HasMaxLength(300);
            e.HasIndex(x => new { x.SiteId, x.FactKind, x.SubjectType, x.SubjectKey });
            e.HasIndex(x => new { x.SiteId, x.FactKind, x.Product, x.Release });
            e.HasIndex(x => new { x.SiteId, x.FactKind, x.AssetId });
        });

        b.Entity<MatchDecision>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.Decision).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.SubjectKey, x.Aspect, x.At });
            e.HasIndex(x => new { x.SiteId, x.MatchCandidateId });
        });
        b.Entity<AssetMerge>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.ReverseReason).HasMaxLength(1000);
            e.Property(x => x.Status).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.MergedAssetId, x.Status });
            e.HasIndex(x => new { x.SiteId, x.SurvivingAssetId });
        });

        b.Entity<PolicyProfile>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
        });
        b.Entity<PolicyVersion>(e =>
        {
            e.Property(x => x.RulesJson).HasColumnType("text");
            e.Property(x => x.Reasoning).HasMaxLength(4000);
            e.Property(x => x.RetireReason).HasMaxLength(1000);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.SiteId, x.ProfileId, x.Number }).IsUnique();
            e.HasOne<PolicyProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Snapshot>(e =>
        {
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"SnapshotNumbers\"')");
            e.Property(x => x.MetadataJson).HasColumnType("text");
            e.Property(x => x.SummaryJson).HasColumnType("text");
            e.Property(x => x.Status).HasMaxLength(16);
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.CreatedAt });
        });
        b.Entity<SnapshotFlow>(e =>
        {
            e.HasIndex(x => new { x.SiteId, x.SnapshotId, x.SegmentId });
            e.HasIndex(x => new { x.SnapshotId, x.FlowId }).IsUnique();
            e.HasOne<Snapshot>().WithMany().HasForeignKey(x => new { x.SiteId, x.SnapshotId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Assessment>(e =>
        {
            e.Property(x => x.SupportingJson).HasColumnType("text");
            e.Property(x => x.GapsJson).HasColumnType("text");
            e.Property(x => x.EvidenceJson).HasColumnType("text");
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.Result).HasMaxLength(32);
            e.Property(x => x.Trigger).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.FindingId, x.CreatedAt });
            e.HasIndex(x => new { x.SiteId, x.PolicyVersionId, x.SubjectKey, x.CreatedAt });
            e.HasOne<PolicyVersion>().WithMany().HasForeignKey(x => x.PolicyVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Finding>(e =>
        {
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"FindingNumbers\"')");
            e.Property(x => x.Key).HasMaxLength(300);
            e.Property(x => x.Status).HasMaxLength(32);
            e.Property(x => x.CurrentResult).HasMaxLength(32);
            e.Property(x => x.NextActionJson).HasColumnType("text");
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            // One logical finding per stable key: regressions reopen it instead of creating another.
            e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.Status });
            e.HasIndex(x => new { x.SiteId, x.ServiceId });
        });
        b.Entity<FindingEvent>(e =>
        {
            e.Property(x => x.Note).HasMaxLength(2000);
            e.Property(x => x.DetailsJson).HasColumnType("text");
            e.Property(x => x.Kind).HasMaxLength(32);
            e.HasIndex(x => new { x.SiteId, x.FindingId, x.At });
            e.HasOne<Finding>().WithMany().HasForeignKey(x => x.FindingId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<WorkItem>(e =>
        {
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"WorkItemNumbers\"')");
            e.Property(x => x.Status).HasMaxLength(32);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Blockers).HasMaxLength(2000);
            e.Property(x => x.RequestKey).HasMaxLength(128);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.EstimatedHours).HasPrecision(12, 2);
            e.Property(x => x.HourlyRate).HasPrecision(12, 2);
            e.Property(x => x.DirectCost).HasPrecision(14, 2);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.Status, x.DueDate });
            e.HasIndex(x => new { x.SiteId, x.RequestKey }).IsUnique().HasFilter("\"RequestKey\" IS NOT NULL");
            // Separation of duties and closure rules hold even for a writer that bypasses the application.
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_WorkItems_VerifierIsNotImplementer", "\"VerifiedBy\" IS NULL OR \"Implementer\" IS NULL OR \"VerifiedBy\" <> \"Implementer\"");
                t.HasCheckConstraint("CK_WorkItems_ClosedIsVerified", "\"Status\" <> 'verifiedClosed' OR (\"VerifiedBy\" IS NOT NULL AND \"VerifiedAt\" IS NOT NULL AND \"ChangeRecordedAt\" IS NOT NULL)");
                t.HasCheckConstraint("CK_WorkItems_VerifiedAfterChange", "\"VerifiedAt\" IS NULL OR \"ChangeRecordedAt\" IS NULL OR \"VerifiedAt\" >= \"ChangeRecordedAt\"");
            });
        });
        b.Entity<WorkItemFinding>(e =>
        {
            // A finding has at most one active work item, enforced by the database.
            e.HasIndex(x => new { x.SiteId, x.FindingId }).IsUnique().HasFilter("\"Active\"");
            e.HasIndex(x => new { x.SiteId, x.WorkItemId });
            e.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Finding>().WithMany().HasForeignKey(x => x.FindingId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<WorkItemEvent>(e =>
        {
            e.Property(x => x.Note).HasMaxLength(2000);
            e.Property(x => x.Action).HasMaxLength(32);
            e.HasIndex(x => new { x.SiteId, x.WorkItemId, x.At });
            e.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ExceptionDecision>(e =>
        {
            e.ToTable("Exceptions");
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"ExceptionNumbers\"')");
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Justification).HasMaxLength(2000);
            e.Property(x => x.CompensatingMeasures).HasMaxLength(2000);
            e.Property(x => x.ResidualExposure).HasMaxLength(2000);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.FindingId, x.Status });
            e.HasIndex(x => new { x.SiteId, x.Status, x.ExpiresAt });
            e.HasOne<Finding>().WithMany().HasForeignKey(x => x.FindingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ReportDefinition>(e =>
        {
            e.Property(x => x.FiltersJson).HasColumnType("text");
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Format).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.Name });
            e.HasIndex(x => new { x.Enabled, x.NextRunAt });
        });
        b.Entity<ReportJob>(e =>
        {
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"ReportNumbers\"')");
            e.Property(x => x.ParametersJson).HasColumnType("text");
            e.Property(x => x.MetadataJson).HasColumnType("text");
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Format).HasMaxLength(16);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.CreatedAt });
        });
    }
}
