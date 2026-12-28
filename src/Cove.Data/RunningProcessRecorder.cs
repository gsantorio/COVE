using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cove.Data;

/// <summary>
/// Keeps this process's row in RunningProcesses: which machine, API or worker, which version, last seen when. The times are the database's. Written also while the
/// database is newer than this version, so that a machine nobody updated can be found.
/// </summary>
public sealed class RunningProcessRecorder(string role, IServiceScopeFactory scopes, CoveOptions options, DatabaseVersion version, ILogger<RunningProcessRecorder> log) : BackgroundService
{
    public const string Api = "api", Worker = "worker";
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    /// <summary>A process that was not seen for this long is gone.</summary>
    public const int GoneMinutes = 3;
    private const int KeptDays = 1;

    private readonly Guid _id = Guid.CreateVersion7();
    private readonly string _machine = Cut(string.IsNullOrWhiteSpace(options.Machine) ? Environment.MachineName : options.Machine.Trim());
    private readonly string _version = typeof(CoveDbContext).Assembly.GetName().Version!.ToString(3);
    private bool _failed, _written;

    private static string Cut(string name) => name.Length <= 200 ? name : name[..200];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Every;
            try
            {
                // The table may not be there yet. Asking also writes a mismatch to the log of a process that has no work.
                if (await version.CurrentAsync(stoppingToken) is DatabaseFit.Fits or DatabaseFit.DatabaseNewer) await BeatAsync(stoppingToken);
                else wait = DatabaseVersion.Recheck;
                _failed = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!_failed) log.LogWarning("This process could not be recorded as running: {Error}", ex.GetType().Name);
                _failed = true;
            }
            try { await Task.Delay(wait, stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    public async Task BeatAsync(CancellationToken ct)
    {
        await RunAsync($"""
            INSERT INTO "RunningProcesses" ("Id", "Machine", "Role", "Version", "StartedAt", "SeenAt") VALUES ({_id}, {_machine}, {role}, {_version}, now(), now())
                ON CONFLICT ("Id") DO UPDATE SET "SeenAt" = excluded."SeenAt";
            DELETE FROM "RunningProcesses" WHERE "Id" IN (SELECT "Id" FROM "RunningProcesses" WHERE "SeenAt" < now() - make_interval(days => {KeptDays}) FOR UPDATE SKIP LOCKED)
            """, ct);
        _written = true;
    }

    /// <summary>A process that is told to stop says goodbye. One that dies is gone after <see cref="GoneMinutes"/>.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!_written) return;
        using var brief = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        brief.CancelAfter(TimeSpan.FromSeconds(3));
        try { await RunAsync($"""DELETE FROM "RunningProcesses" WHERE "Id" = {_id}""", brief.Token); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.LogDebug("The row of this process stays until it is old: {Error}", ex.GetType().Name); }
    }

    private async Task RunAsync(FormattableString sql, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope(); // no site is in scope: the table answers only then
        await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database.ExecuteSqlInterpolatedAsync(sql, ct);
    }
}

public static class RunningProcessRegistration
{
    /// <summary>For a process that serves or works, and not for a command: follows the main database, and records that this process runs.</summary>
    public static IServiceCollection AddCoveProcess(this IServiceCollection services, string role)
    {
        services.AddHostedService(sp => sp.GetRequiredService<MainDatabase>());
        // Not AddHostedService: that keeps one of a type, and a host may be API and worker in one.
        services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<RunningProcessRecorder>(sp, role));
        return services;
    }
}
