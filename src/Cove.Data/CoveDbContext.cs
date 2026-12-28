using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace Cove.Data;

public sealed partial class CoveDbContext(DbContextOptions<CoveDbContext> options, ISiteContext site) : DbContext(options)
{
    private readonly ISiteContext _site = site;
    /// <summary>Evaluated per query by the global filters.</summary>
    /// <summary>For the few queries written in SQL, which the site filter does not reach.</summary>
    internal Guid? CurrentSiteId => _site.SiteId;

    public DbSet<Site> Sites => Set<Site>();
    public DbSet<RoleBinding> RoleBindings => Set<RoleBinding>();
    public DbSet<SystemRecordEntity> Systems => Set<SystemRecordEntity>();
    public DbSet<BusinessService> Services => Set<BusinessService>();
    public DbSet<OwnerAssignment> OwnerAssignments => Set<OwnerAssignment>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetAlias> AssetAliases => Set<AssetAlias>();
    public DbSet<Endpoint> Endpoints => Set<Endpoint>();
    public DbSet<Deployment> Deployments => Set<Deployment>();
    public DbSet<ServiceSegment> ServiceSegments => Set<ServiceSegment>();
    public DbSet<Relationship> Relationships => Set<Relationship>();
    public DbSet<SourceInstance> SourceInstances => Set<SourceInstance>();
    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();
    public DbSet<ImportRowOutcome> ImportRowOutcomes => Set<ImportRowOutcome>();
    public DbSet<StagedRecord> StagedRecords => Set<StagedRecord>();
    public DbSet<SourceRecordRevision> SourceRecordRevisions => Set<SourceRecordRevision>();
    public DbSet<Flow> Flows => Set<Flow>();
    public DbSet<FlowRevision> FlowRevisions => Set<FlowRevision>();
    public DbSet<EndpointReport> EndpointReports => Set<EndpointReport>();
    public DbSet<CaptureHealth> CaptureHealth => Set<CaptureHealth>();
    public DbSet<UpstreamPolicyResult> UpstreamPolicyResults => Set<UpstreamPolicyResult>();
    public DbSet<MatchCandidate> MatchCandidates => Set<MatchCandidate>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();
    public DbSet<StoredFilePiece> StoredFilePieces => Set<StoredFilePiece>();
    public DbSet<ProtectionKey> ProtectionKeys => Set<ProtectionKey>();
    public DbSet<Account> Accounts => Set<Account>();
    /// <summary>All that can be read of an account while a site is in scope.</summary>
    public DbSet<AccountName> AccountNames => Set<AccountName>();
    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();
    public DbSet<AccountSecret> AccountSecrets => Set<AccountSecret>();
    public DbSet<SignInWait> SignInWaits => Set<SignInWait>();
    public DbSet<RunningProcess> RunningProcesses => Set<RunningProcess>();
    public DbSet<InstanceState> InstanceState => Set<InstanceState>();
    public DbSet<SignInProvider> SignInProviders => Set<SignInProvider>();
    public DbSet<ServerCertificate> ServerCertificates => Set<ServerCertificate>();
    public DbSet<TrustedAuthority> TrustedAuthorities => Set<TrustedAuthority>();

    /// <summary>Ignores letter case and keeps accents apart. Created by the first migration; PostgreSQL 18 is the first version that can search with it.</summary>
    public const string Collation = "cove_ci";

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // One collation for every text column: names, codes and digests match whatever their letter case, in the unique indexes too.
        configurationBuilder.Properties<string>().HaveMaxLength(400).UseCollation(Collation);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasCollation(Collation, locale: "und-u-ks-level2", provider: "icu", deterministic: false);
        Search.Map(b);
        b.HasSequence<long>("ImportRunNumbers").StartsAt(1).IncrementsBy(1);

        b.Entity<Site>(e => { e.Property(x => x.Code).HasMaxLength(64); e.HasIndex(x => x.Code).IsUnique(); });
        b.Entity<RoleBinding>(e =>
        {
            e.Property(x => x.SubjectKind).HasMaxLength(16);
            e.Property(x => x.Subject).HasMaxLength(256);
            e.Property(x => x.Role).HasMaxLength(64);
            e.HasIndex(x => new { x.SubjectKind, x.Subject });
            // The default also serves a replica of COVE 0.2.0 that still runs while this version is rolled out: it names no provider.
            e.Property(x => x.Provider).HasMaxLength(32).HasDefaultValue(Account.SettingsProvider).HasSentinel("");
            // As the comparison of rights (InstanceSql): at a provider of the console "Staff" and "staff" are two groups, at the one from the settings file they never were.
            e.HasIndex(x => new { x.SiteId, x.SubjectKind, x.Subject, x.Role }, "IX_RoleBindings_Settings").IsUnique().HasFilter("\"Provider\" = 'settings'");
            e.HasIndex(x => new { x.SiteId, x.Provider, x.SubjectKind, x.Subject, x.Role }, "IX_RoleBindings_Providers").IsUnique().HasFilter("\"Provider\" <> 'settings'")
                .UseCollation(null!, null!, null!, "C", null!);
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        });

        Native<SystemRecordEntity>(b, "Systems");
        Native<BusinessService>(b, "Services");
        Native<Asset>(b, "Assets");
        Native<Deployment>(b, "Deployments");
        Native<ServiceSegment>(b, "ServiceSegments");
        Native<Relationship>(b, "Relationships");
        Native<CaptureHealth>(b, "CaptureHealth");

        b.Entity<BusinessService>().HasOne<SystemRecordEntity>().WithMany().HasForeignKey(x => x.SystemId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Asset>().HasIndex(x => new { x.SiteId, x.ClientGroup });
        b.Entity<OwnerAssignment>(e =>
        {
            e.Property(x => x.SubjectKind).HasMaxLength(16);
            e.Property(x => x.Responsibility).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.SubjectKind, x.SubjectId, x.Responsibility, x.EffectiveFrom });
        });
        b.Entity<AssetAlias>(e =>
        {
            e.Property(x => x.AliasKind).HasMaxLength(16);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Origin).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.AliasKind, x.Value });
            e.HasOne<Asset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Endpoint>(e =>
        {
            e.Property(x => x.Transport).HasMaxLength(16);
            e.Property(x => x.Protocol).HasMaxLength(64);
            e.HasIndex(x => new { x.SiteId, x.Hostname, x.Port });
            e.HasOne<Asset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Deployment>().HasIndex(x => new { x.SiteId, x.AssetId });
        b.Entity<ServiceSegment>(e =>
        {
            e.HasIndex(x => new { x.SiteId, x.ServiceId, x.Sequence });
            e.HasIndex(x => new { x.SiteId, x.TargetEndpointId });
        });

        b.Entity<SourceInstance>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(64);
            e.Property(x => x.ConfigJson).HasColumnType("text");
            // A removed connection keeps its row for the evidence that names it; its code is free again.
            e.HasIndex(x => new { x.SiteId, x.Code }).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
            e.Property(x => x.CheckpointJson).HasColumnType("text");
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ImportRun>(e =>
        {
            e.Property(x => x.Number).HasDefaultValueSql("nextval('\"ImportRunNumbers\"')");
            e.Property(x => x.ManifestJson).HasColumnType("text");
            e.Property(x => x.FailureMessage).HasMaxLength(1000);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Ignore(x => x.PublicId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.SourceInstanceId, x.CreatedAt });
            e.HasOne<SourceInstance>().WithMany().HasForeignKey(x => x.SourceInstanceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ImportRowOutcome>(e =>
        {
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.Outcome).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.ImportRunId, x.Offset });
            // PostgreSQL deletes children without asking the site policy, so a key with ON DELETE CASCADE names the site as well.
            e.HasOne<ImportRun>().WithMany().HasForeignKey(x => new { x.SiteId, x.ImportRunId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<StagedRecord>(e =>
        {
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.RecordKind).HasMaxLength(40);
            e.HasIndex(x => new { x.SiteId, x.ImportRunId, x.Offset });
            e.HasOne<ImportRun>().WithMany().HasForeignKey(x => new { x.SiteId, x.ImportRunId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<SourceRecordRevision>(e =>
        {
            e.Property(x => x.RecordKind).HasMaxLength(40);
            e.Property(x => x.SourceRevision).HasMaxLength(100);
            e.Property(x => x.RevisionMethod).HasMaxLength(16);
            e.Property(x => x.ContentDigest).HasMaxLength(64);
            e.Property(x => x.Retained).HasMaxLength(16);
            e.Property(x => x.ExtractJson).HasColumnType("text");
            e.Property(x => x.OriginalOffset).HasMaxLength(16);
            // Permanent source uniqueness: a replay under any upload ID deduplicates here.
            e.HasIndex(x => new { x.SiteId, x.SourceInstanceId, x.SourceEpoch, x.RecordKind, x.NativeKey, x.SourceRevision, x.ContentDigest }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.ImportRunId });
            // The newest record of one thing before a moment, or its records in a window, whatever number of times it was reported.
            e.HasIndex(x => new { x.SiteId, x.SourceInstanceId, x.RecordKind, x.NativeKey, x.ObservedAt });
            e.HasOne<SourceInstance>().WithMany().HasForeignKey(x => x.SourceInstanceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Flow>(e =>
        {
            e.Property(x => x.Lineage).HasMaxLength(100);
            e.Property(x => x.RunId).HasMaxLength(100);
            e.Property(x => x.FlowKey).HasMaxLength(100);
            e.Property(x => x.MatchStatus).HasMaxLength(16);
            e.Property(x => x.MatchReasons).HasColumnType("text");
            e.HasIndex(x => new { x.SiteId, x.SourceInstanceId, x.SourceEpoch, x.Lineage, x.RunId, x.FlowKey }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.ServiceId, x.ObservedAt });
            e.HasIndex(x => new { x.SiteId, x.MatchStatus });
            e.HasIndex(x => new { x.SiteId, x.SegmentId });
            e.HasIndex(x => new { x.SiteId, x.ObservedAt });
            e.HasIndex(x => new { x.SiteId, x.SupersededById }).HasFilter("\"SupersededById\" IS NOT NULL");
        });
        b.Entity<FlowRevision>(e =>
        {
            e.Property(x => x.Uncertainty).HasColumnType("text");
            e.Property(x => x.CaptureQuality).HasMaxLength(400);
            e.HasIndex(x => new { x.SiteId, x.FlowId, x.RevisionOrder, x.IngestedAt });
            e.HasIndex(x => x.SourceRevisionId).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.CertificateSha256 }).HasFilter("\"CertificateSha256\" IS NOT NULL");
            // The certificate an address presented last, without reading every connection there ever was.
            e.HasIndex(x => new { x.SiteId, x.Sni, x.DestinationPort, x.ObservedAt }).HasNullSortOrder(NullSortOrder.Unspecified, NullSortOrder.Unspecified, NullSortOrder.Unspecified, NullSortOrder.NullsFirst).IncludeProperties(x => new { x.CertificateSha256, x.FlowId }).HasFilter("\"CertificateSha256\" IS NOT NULL");
            e.HasOne<Flow>().WithMany().HasForeignKey(x => x.FlowId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<SourceRecordRevision>().WithMany().HasForeignKey(x => x.SourceRevisionId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<EndpointReport>(e => e.HasIndex(x => new { x.SiteId, x.SourceInstanceId, x.Lineage, x.RunId, x.CorrelatedFlowKey }));
        b.Entity<EndpointReport>().HasIndex(x => x.SourceRevisionId).IsUnique();
        b.Entity<CaptureHealth>().Property(x => x.CountersJson).HasColumnType("text");
        b.Entity<UpstreamPolicyResult>().HasIndex(x => x.SourceRevisionId).IsUnique();
        b.Entity<MatchCandidate>(e =>
        {
            e.Property(x => x.ReasonsJson).HasColumnType("text");
            e.Property(x => x.CandidatesJson).HasColumnType("text");
            e.Property(x => x.DecisionReason).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.SiteId, x.SubjectKind, x.SubjectId, x.Aspect }).IsUnique();
        });

        b.Entity<ProtectionKey>(e => e.Property(x => x.Xml).HasColumnType("text"));
        b.Entity<AuditEvent>(e =>
        {
            e.Property(x => x.DetailsJson).HasColumnType("text");
            e.HasIndex(x => new { x.SiteId, x.At });
        });
        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("Outbox");
            e.Property(x => x.PayloadJson).HasMaxLength(4000);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.Property(x => x.Topic).HasMaxLength(100);
            // A worker looks for the oldest open job of its kind; finished rows are not in this index.
            e.HasIndex(x => new { x.Topic, x.CreatedAt }).HasFilter("\"DoneAt\" IS NULL AND \"DeadAt\" IS NULL");
            e.HasIndex(x => x.DoneAt).HasFilter("\"DoneAt\" IS NOT NULL");
            e.HasIndex(x => x.DeadAt).HasFilter("\"DeadAt\" IS NOT NULL");
        });
        b.Entity<InboxMessage>(e =>
        {
            e.ToTable("Inbox");
            e.Property(x => x.Consumer).HasMaxLength(100);
            e.HasKey(x => new { x.Consumer, x.MessageId });
            e.HasIndex(x => x.MessageId);
        });
        b.Entity<IdempotencyRecord>(e =>
        {
            e.Property(x => x.Caller).HasMaxLength(256);
            e.Property(x => x.Operation).HasMaxLength(100);
            e.Property(x => x.Key).HasMaxLength(128);
            e.Property(x => x.RequestDigest).HasMaxLength(64);
            e.Property(x => x.ResourceId).HasMaxLength(64);
            e.HasIndex(x => new { x.SiteId, x.Caller, x.Operation, x.Key }).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
        });

        b.Entity<StoredFile>(e =>
        {
            e.Property(x => x.Area).HasMaxLength(16);
            e.Property(x => x.Sha256).HasMaxLength(64);
        });
        b.Entity<StoredFilePiece>(e =>
        {
            e.HasKey(x => new { x.SiteId, x.FileId, x.Number });
            e.HasOne<StoredFile>().WithMany().HasForeignKey(x => new { x.SiteId, x.FileId }).HasPrincipalKey(x => new { x.SiteId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Account>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.Provider).HasMaxLength(32);
            // A provider's subject is exact: two that differ in letter case are two people.
            e.Property(x => x.Subject).HasMaxLength(256).UseCollation("C");
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.GroupsJson).HasColumnType("text");
            e.Property(x => x.PreferencesJson).HasMaxLength(1000);
            e.Property(x => x.SessionStamp).IsConcurrencyToken();
            e.HasIndex(x => x.Username).IsUnique();
            e.HasIndex(x => x.Subject).IsUnique();
            e.HasIndex(x => x.IsRoot).IsUnique().HasFilter("\"IsRoot\"");
        });
        b.Entity<AccountName>(e => e.HasNoKey().ToView("AccountNames").Property(x => x.Subject).UseCollation("C"));
        b.Entity<EndedSession>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.HasIndex(x => x.Until); });
        b.Entity<AccountSecret>(e =>
        {
            e.HasKey(x => x.AccountId);
            e.Property(x => x.RecoveryCodes).HasMaxLength(1000);
            e.HasOne<Account>().WithOne().HasForeignKey<AccountSecret>(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SignInWait>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(80).UseCollation("C");
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.LastAt);
        });
        b.Entity<RunningProcess>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Machine).HasMaxLength(200);
            e.Property(x => x.Role).HasMaxLength(16);
            e.Property(x => x.Version).HasMaxLength(40);
        });
        b.Entity<InstanceState>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SetupCodeHash).HasMaxLength(64);
            e.HasOne<ServerCertificate>().WithMany().HasForeignKey(x => x.ServerCertificateId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ServerCertificate>().WithMany().HasForeignKey(x => x.PreviousServerCertificateId).OnDelete(DeleteBehavior.Restrict);
            e.HasData(new InstanceState());
        });
        b.Entity<ServerCertificate>(e =>
        {
            e.Property(x => x.KeyFingerprint).HasMaxLength(64);
            e.Property(x => x.KeyProtected).HasColumnType("text").UseCollation("C");
            e.Property(x => x.RequestPem).HasColumnType("text").UseCollation("C");
            e.Property(x => x.RequestedNames).HasColumnType("text");
            e.Property(x => x.CertificatePem).HasColumnType("text").UseCollation("C");
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            // One person discards a request while another's certificate for it is being saved: the later one finds it changed, and loses nothing.
            e.Property(x => x.StoredAt).IsConcurrencyToken();
            e.HasIndex(x => x.KeyFingerprint);
        });
        b.Entity<TrustedAuthority>(e =>
        {
            e.Property(x => x.CertificatePem).HasColumnType("text").UseCollation("C");
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.Property(x => x.AddedBy).HasMaxLength(256);
            e.HasIndex(x => x.Fingerprint).IsUnique();
        });
        b.Entity<SignInProvider>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Preset).HasMaxLength(16);
            e.Property(x => x.ClientId).HasMaxLength(256);
            e.Property(x => x.ClientSecret).HasMaxLength(4000);
            e.Property(x => x.Scopes).HasMaxLength(2000);
            e.Property(x => x.HostedDomain).HasMaxLength(253);
            e.HasIndex(x => x.Code).IsUnique();
        });

        ConfigureG2(b);
        ConfigureG3(b);

        // Application-layer site scope (defense in depth; row-level security in the database enforces the same rule).
        foreach (var type in b.Model.GetEntityTypes().Where(t => typeof(ISiteScoped).IsAssignableFrom(t.ClrType)).ToList())
        {
            var method = typeof(CoveDbContext).GetMethod(nameof(ApplySiteFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(type.ClrType);
            method.Invoke(this, [b]);
        }
        b.Entity<Flow>().HasQueryFilter(CountedFilter, f => f.RetiredAt == null);
        b.Entity<Certificate>().HasQueryFilter(CountedFilter, c => c.RetiredAt == null);
        b.Entity<CertificateUse>().HasQueryFilter(CountedFilter, u => u.RetiredAt == null);
    }

    private void ApplySiteFilter<T>(ModelBuilder b) where T : class, ISiteScoped =>
        b.Entity<T>().HasQueryFilter(SiteFilter, e => e.SiteId == CurrentSiteId);

    private const string SiteFilter = "site";
    /// <summary>
    /// Leaves out a connection event, a certificate or a use of one that no longer counts (<see cref="Flow.RetiredAt"/>). Every figure
    /// reads through it; only evidence, history and the import itself look past it with <see cref="Uncounted"/>.
    /// </summary>
    private const string CountedFilter = "counted";
    /// <summary>Pass to IgnoreQueryFilters to see what does not count too. The site filter stays on.</summary>
    public static readonly string[] Uncounted = [CountedFilter];

    private static void Native<T>(ModelBuilder b, string table) where T : class
    {
        b.Entity<T>(e =>
        {
            e.ToTable(table);
            e.HasIndex("SiteId", "SourceInstanceId", "NativeKey").IsUnique();
        });
    }

    /// <summary>What a person or a machine may do, in every site. Only for sign-in, before a site is chosen: with one in scope it finds nothing.</summary>
    public Task<List<RoleBinding>> RoleBindingsOfAsync(string kind, string subject, IReadOnlyCollection<string> groups, string provider, CancellationToken ct) =>
        RoleBindings.FromSql($"SELECT * FROM public.\"RoleBindingsOf\"({kind}, {subject}, {groups.ToArray()}, {provider})").AsNoTracking().ToListAsync(ct);

    /// <summary>
    /// Which of these group bindings of the site in scope no longer come from the groups that the account had at its last sign-in. None for a name without an
    /// account, such as a program's: its groups are in its token, and nobody but the provider knows them.
    /// </summary>
    public Task<List<Guid>> GroupRolesLostAsync(string subject, IReadOnlyCollection<Guid> bindings, CancellationToken ct) =>
        Database.SqlQuery<Guid>($"SELECT * FROM public.\"GroupRolesLost\"({subject}, {bindings.ToArray()})").ToListAsync(ct);

    /// <summary>The bindings of one person, group or program. Only the provider in the settings file lets letter case pass, as COVE 0.2.0 did.</summary>
    public static IQueryable<RoleBinding> BindingsOf(IQueryable<RoleBinding> bindings, string provider, string kind, string subject)
    {
        var found = bindings.Where(b => b.Provider == provider && b.SubjectKind == kind);
        return provider == Account.SettingsProvider ? found.Where(b => b.Subject == subject) : found.Where(b => EF.Functions.Collate(b.Subject, "C") == subject);
    }

    /// <summary>Tables with the plain site policy, derived from the model. The role bindings, the audit trail and the queue have a rule of their own.</summary>
    public static IReadOnlyList<string> SiteScopedTables(Microsoft.EntityFrameworkCore.Metadata.IModel model) =>
        [.. model.GetEntityTypes().Where(t => typeof(ISiteScoped).IsAssignableFrom(t.ClrType)).Select(t => t.GetTableName()!).Distinct().OrderBy(n => n, StringComparer.Ordinal)];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampSite();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampSite();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>New site-scoped rows take the ambient site. A row for any other site is refused before it reaches SQL.</summary>
    private void StampSite()
    {
        foreach (var entry in ChangeTracker.Entries<ISiteScoped>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var site = _site.SiteId ?? throw new InvalidOperationException("A site-scoped change was attempted with no site in scope.");
            if (entry.State == EntityState.Added && entry.Entity.SiteId == Guid.Empty) entry.Entity.SiteId = site;
            if (entry.Entity.SiteId != site) throw new InvalidOperationException("A site-scoped change targeted a different site than the one in scope.");
        }
    }
}
