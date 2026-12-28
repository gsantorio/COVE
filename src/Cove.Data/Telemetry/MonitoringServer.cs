using Cove.Data.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Telemetry;

/// <summary>
/// A second listener on its own port for <c>/metrics</c>, <c>/health/live</c> and <c>/health/ready</c>, in the API and in the worker.
/// It asks for no credentials, so it must stay inside the cluster. It is a separate port rather than a path so that an ingress,
/// which routes to the public port, cannot reach it by any path, header or rewrite.
/// </summary>
public sealed class MonitoringServer(PrometheusExporter exporter, GaugeSampler sampler, IServiceProvider services, Cove.Domain.Configuration.CoveOptions coveOptions,
    MonitoringOptions options, ILoggerFactory logs) : IHostedService, IAsyncDisposable
{
    private static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(5);
    private WebApplication? _app;

    /// <summary>The port in use once started. Differs from the configured one only when that is 0.</summary>
    public int Port { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled) return;
        // Empty builder: no configuration sources, so the settings of the public listener do not apply here.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 0;
            k.Limits.MaxConcurrentConnections = 32;
            k.ListenAnyIP(options.Port);
        });
        builder.Services.AddSingleton(logs);
        builder.Services.AddSingleton<IHostLifetime, HostedLifetime>();
        _app = builder.Build();
        _app.Run(HandleAsync);
        await _app.StartAsync(cancellationToken);
        Port = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("[::]", "localhost", StringComparison.Ordinal)).Port;
        logs.CreateLogger<MonitoringServer>().LogInformation("Metrics and health probes are served on port {Port}.", Port);
    }

    private async Task HandleAsync(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(http.Request.Method)) { http.Response.StatusCode = 405; return; }
        switch (http.Request.Path.Value)
        {
            case "/metrics":
                await sampler.EnsureFreshAsync(http.RequestAborted);
                http.Response.ContentType = PrometheusExporter.ContentType;
                await http.Response.WriteAsync(exporter.Write(), http.RequestAborted);
                break;
            case "/health/live":
                // Says only that the process answers. A restart does not repair a database.
                await http.Response.WriteAsJsonAsync(new Dictionary<string, object> { ["status"] = "live" }, http.RequestAborted);
                break;
            case "/health/ready":
                var (state, reason) = await ReadyAsync(http.RequestAborted);
                var ready = state.Values.All(v => v);
                http.Response.StatusCode = ready ? 200 : 503;
                var body = state.ToDictionary(s => s.Key, s => (object?)s.Value);
                body["status"] = ready ? "ready" : "not_ready";
                body["reason"] = reason;
                await http.Response.WriteAsJsonAsync(body, http.RequestAborted);
                break;
            default:
                http.Response.StatusCode = 404;
                break;
        }
    }

    private async Task<(Dictionary<string, bool> State, string? Reason)> ReadyAsync(CancellationToken aborted)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        limit.CancelAfter(ProbeLimit);
        var ct = limit.Token;
        var version = services.GetRequiredService<DatabaseVersion>();
        var fit = DatabaseFit.Unknown;
        await Try(async () => (fit = await version.CurrentAsync(ct)) != DatabaseFit.Unknown);
        var database = fit != DatabaseFit.Unknown && await Try(() => version.AnswersAsync(ct));
        var state = new Dictionary<string, bool>
        {
            ["database"] = database,
            // A role that is given no object-store credentials (the scheduler) does not use the store and does not check it.
            // A store that is the database is not asked when the database does not answer.
            ["evidenceStore"] = !EvidenceAccess.Granted(coveOptions) || (database || coveOptions.EvidenceStore.Kind != "Database") && await Try(() => services.GetRequiredService<IEvidenceStore>().IsAvailableAsync(ct)),
        };
        state["migrationsApplied"] = state["database"] && fit != DatabaseFit.DatabaseOlder;
        state["migrationsKnown"] = state["database"] && (fit != DatabaseFit.DatabaseNewer || version.Usable(fit));
        return (state, !state["database"] ? version.Reason(DatabaseFit.Unknown) : version.Reason(fit) ?? (state["evidenceStore"] ? null : "The evidence store does not answer."));

        static async Task<bool> Try(Func<Task<bool>> check)
        {
            try { return await check(); }
            catch (Exception) { return false; }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => _app?.StopAsync(cancellationToken) ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }

    /// <summary>The process owns the shutdown signal; this listener stops when its host stops it.</summary>
    private sealed class HostedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

public static class MonitoringRegistration
{
    /// <summary>The measurements themselves. Everything that does work depends on them, whether or not anyone scrapes.</summary>
    public static IServiceCollection AddCoveTelemetry(this IServiceCollection services)
    {
        services.TryAddSingleton<CoveMetrics>();
        services.TryAddSingleton<SiteCodes>();
        return services;
    }

    /// <summary>The monitoring listener. Requires <c>AddCoveData</c>. Throws when the settings are invalid.</summary>
    public static IServiceCollection AddCoveMonitoring(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(MonitoringOptions.Section).Get<MonitoringOptions>() ?? new MonitoringOptions();
        if (options.Validate().ToList() is { Count: > 0 } errors) throw new InvalidOperationException(string.Join(" ", errors));
        services.AddCoveTelemetry();
        services.TryAddSingleton(options);
        services.TryAddSingleton<PrometheusExporter>();
        services.TryAddSingleton<GaugeSampler>();
        services.TryAddSingleton<MonitoringServer>();
        services.AddHostedService(sp => sp.GetRequiredService<MonitoringServer>());
        return services;
    }
}

/// <summary>Whether this process was given the means to reach the evidence store. Pods are handed object-store credentials only for roles that read or write files.</summary>
public static class EvidenceAccess
{
    public static bool Granted(Cove.Domain.Configuration.CoveOptions options) =>
        options.EvidenceStore.Kind != "S3" || (File.Exists(options.EvidenceStore.S3AccessKeyFile ?? "") && File.Exists(options.EvidenceStore.S3SecretKeyFile ?? ""));
}
