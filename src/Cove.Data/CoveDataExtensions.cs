using Cove.Connectors.Abstractions;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Data.Storage;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Cove.Data;

public static class CoveDataExtensions
{
    /// <summary>Registers the database context, site scope, evidence store, pipeline and read layer.</summary>
    public static IServiceCollection AddCoveData(this IServiceCollection services, CoveOptions options)
    {
        services.AddSingleton(options);
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(MicrosecondClock.Instance));
        services.AddCoveTelemetry(); // G4 metrics
        services.AddScoped<SiteContext>();
        services.AddScoped<ISiteContext>(sp => sp.GetRequiredService<SiteContext>());
        services.AddSingleton<MainDatabase>();
        services.AddSingleton<DatabaseVersion>();
        services.AddScoped<SiteSessionInterceptor>();
        var connectionString = ConnectionStrings.Build(options.Database);
        services.AddDbContext<CoveDbContext>((sp, o) => o
            .UseCovePostgres(connectionString)
            .AddInterceptors(sp.GetRequiredService<SiteSessionInterceptor>()));
        services.AddSingleton<Tls.OutgoingTrust>();
        services.AddSingleton<IOutgoingHttp>(sp => sp.GetRequiredService<Tls.OutgoingTrust>());
        services.TryAddSingleton(sp => S3Client.FromFiles(options.EvidenceStore.S3Endpoint!, options.EvidenceStore.S3Bucket!, options.EvidenceStore.S3AccessKeyFile, options.EvidenceStore.S3SecretKeyFile, options.EvidenceStore.S3Region,
            sp.GetRequiredService<IOutgoingHttp>().Handler(h => (h.AllowAutoRedirect, h.PooledConnectionLifetime) = (false, TimeSpan.FromMinutes(5)))));
        services.AddSingleton<DatabaseFiles>();
        services.AddSingleton<IEvidenceStore>(sp => options.EvidenceStore.Kind switch
        {
            "Directory" => new DirectoryEvidenceStore(options.EvidenceStore.DirectoryPath!),
            "S3" => new S3EvidenceStore(sp.GetRequiredService<S3Client>()),
            "Database" => new DatabaseEvidenceStore(sp.GetRequiredService<DatabaseFiles>()),
            _ => throw new NotSupportedException("Unknown evidence store kind."),
        });
        services.TryAddSingleton<IAdapterRegistry, AdapterRegistry>();
        services.AddScoped<ImportIntake>();
        services.AddScoped<ImportProcessor>();
        services.AddScoped<JobRequeue>();
        services.AddScoped<RecordPublisher>();
        services.AddScoped<Correlator>();
        services.AddScoped<IdentityReconciler>();
        services.AddScoped<EventReconciler>();
        services.AddScoped<IdentityReview>();
        services.AddScoped<ConnectionRemoval>();
        services.AddScoped<TrafficDiscovery>().AddScoped<Queries.AlertQueries>();
        services.AddScoped<ReadQueries>();
        services.AddScoped<ScopeQueries>().AddScoped<Queries.WhatItTakesQueries>().AddScoped<Queries.TunnelQueries>();
        services.AddScoped<CapabilityHistory>();
        services.AddScoped<ChangeQueries>();
        services.AddScoped<FellBackQueries>();
        services.AddScoped<EventQueries>();
        services.AddScoped<WorkQueries>();
        services.AddScoped<GovernanceQueries>();
        services.AddScoped<CodeScanQueries>();
        services.AddScoped<CodeSummaryQueries>();
        services.AddScoped<Planning.PlanningQueries>();
        services.AddScoped<Planning.PlanningService>();
        services.AddScoped<Planning.GoalQueries>();
        services.AddScoped<Planning.NoticeService>();
        services.AddSingleton<Planning.MockNoticeSink>();
        services.AddSingleton<Planning.INoticeSink>(sp => sp.GetRequiredService<Planning.MockNoticeSink>());
        services.AddScoped<InventoryQueries>();
        services.AddScoped<AuthorityQueries>();
        services.AddScoped<LifetimeQueries>();
        services.AddScoped<StoredProtectionQueries>();
        services.AddScoped<CbomQueries>();
        services.AddScoped<IdentityQueries>();
        services.AddScoped<RegisterQueries>().AddScoped<AgilityQueries>().AddScoped<WhereQueries>();
        services.AddScoped<Planning.SupplierWaits>();
        services.AddScoped<Policy.PolicyEvaluator>();
        services.AddScoped<Policy.WorkflowService>();
        services.AddScoped<Policy.SnapshotService>();
        services.AddScoped<ConnectorService>();
        services.TryAddSingleton<Retention.ILegalHoldRegister, Retention.NoLegalHoldRegister>();
        services.AddScoped<Retention.RetentionPurge>();
        services.AddSingleton<ISecretResolver>(_ => new FileSecretResolver(options.Secrets.DirectoryPath));
        return services;
    }
}

public static class ConnectionStrings
{
    /// <summary>Combines the configured connection string with a password read from a mounted secret file.</summary>
    public static string Build(DatabaseOptions db)
    {
        var builder = new NpgsqlConnectionStringBuilder(db.ConnectionString) { ApplicationName = "COVE" };
        if (!string.IsNullOrEmpty(db.PasswordFile)) builder.Password = File.ReadAllText(db.PasswordFile).Trim();
        // COVE signs in with a password, and its image has no Kerberos library: trying one would only print an error at every start.
        if (builder.GssEncryptionMode == GssEncryptionMode.Prefer) builder.GssEncryptionMode = GssEncryptionMode.Disable;
        // Of several hosts, never a standby: it takes no writes. See MainDatabase for the choice between them.
        if (builder.Host?.Contains(',') == true) builder.TargetSessionAttributes ??= "primary";
        // Both would let a connection carry one unit of work's site into another's.
        if (builder.NoResetOnClose || builder.Multiplexing) throw new InvalidOperationException("Cove:Database:ConnectionString must not set 'No Reset On Close' or 'Multiplexing'.");
        return builder.ConnectionString;
    }

    /// <summary>The one way COVE configures its context, in the services, the migration job, <c>dotnet ef</c> and the tests.</summary>
    public static DbContextOptionsBuilder UseCovePostgres(this DbContextOptionsBuilder options, string connectionString, int retries = 5, int? commandTimeoutSeconds = null) => options
        .UseNpgsql(connectionString, sql => sql.EnableRetryOnFailure(retries, TimeSpan.FromSeconds(10), null).CommandTimeout(commandTimeoutSeconds).MigrationsAssembly(typeof(CoveDbContext).Assembly.FullName))
        .ReplaceService<Microsoft.EntityFrameworkCore.Query.IQuerySqlGeneratorFactory, NullOrderingSqlGeneratorFactory>()
        .AddInterceptors(ParameterInterceptor.Instance);
}
