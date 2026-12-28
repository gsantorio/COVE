using Cove.Data;
using Cove.Domain.Configuration;
using Cove.Reporting;

namespace Cove.Worker;

public static class WorkerRegistration
{
    /// <summary>Registers the worker roles selected by configuration. An empty role list runs every role.</summary>
    public static IServiceCollection AddCoveWorker(this IServiceCollection services, CoveOptions options)
    {
        bool Has(string role) => options.Worker.Roles.Length == 0 || options.Worker.Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
        services.AddCoveProcess(RunningProcessRecorder.Worker);
        services.AddSingleton<JobQueue>();
        if (Has("import")) { services.AddSingleton<ImportConsumer>(); services.AddHostedService(sp => sp.GetRequiredService<ImportConsumer>()); }
        if (Has("report")) { services.AddCoveReporting(); services.AddSingleton<ReportConsumer>(); services.AddHostedService(sp => sp.GetRequiredService<ReportConsumer>()); }
        if (Has("scheduler")) { services.AddSingleton<Scheduler>(); services.AddHostedService(sp => sp.GetRequiredService<Scheduler>()); }
        // Report schedules are claimed the same way as pull runs: any replica may run this, one starts each report.
        if (Has("scheduler")) { services.AddSingleton<ReportScheduler>(); services.AddHostedService(sp => sp.GetRequiredService<ReportScheduler>()); }
        if (Has("scheduler")) { services.AddSingleton<RetentionWorker>(); services.AddHostedService(sp => sp.GetRequiredService<RetentionWorker>()); }
        if (Has("scheduler")) { services.AddSingleton<CapabilityRecorder>(); services.AddHostedService(sp => sp.GetRequiredService<CapabilityRecorder>()); }
        // Sends what is firing to the operator's address. It does nothing until that address is configured.
        if (Has("scheduler"))
        {
            services.AddSingleton(sp => new Notifier(sp.GetRequiredService<IServiceScopeFactory>(), options, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<Notifier>>(),
            sp.GetRequiredService<Cove.Connectors.Abstractions.IOutgoingHttp>().Handler(h => (h.AllowAutoRedirect, h.PooledConnectionLifetime) = (false, TimeSpan.FromMinutes(5))))); services.AddHostedService(sp => sp.GetRequiredService<Notifier>());
        }
        return services;
    }
}
