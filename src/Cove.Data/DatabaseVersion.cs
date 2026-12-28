using System.Diagnostics;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Data;

public enum DatabaseFit
{
    /// <summary>The database does not answer.</summary>
    Unknown,
    Fits,
    /// <summary>It lacks a migration that this version needs: <c>migrate</c> has not run.</summary>
    DatabaseOlder,
    /// <summary>It has a migration that this version does not know: another machine was updated first.</summary>
    DatabaseNewer,
}

/// <summary>
/// Whether this version of COVE and the database belong together. While they do not, the process is not ready and the worker takes no work; when either
/// side is updated it goes on by itself. Asked again at most every few seconds, by whoever needs the answer, and never by an ordinary request.
/// </summary>
public sealed class DatabaseVersion(IServiceScopeFactory scopes, CoveOptions options, ILogger<DatabaseVersion> log) : IDisposable
{
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Tuple<DatabaseFit, long>? _last;

    public bool Usable(DatabaseFit fit) => fit == DatabaseFit.Fits || fit == DatabaseFit.DatabaseNewer && options.Database.AcceptNewerSchema;

    /// <summary>For people, or null when nothing is wrong.</summary>
    public string? Reason(DatabaseFit fit) => Usable(fit) ? null : fit switch
    {
        DatabaseFit.DatabaseOlder => "The database is older than this version of COVE. Update the database.",
        DatabaseFit.DatabaseNewer => "This version of COVE is older than the database. Update COVE on this machine.",
        _ => "The database does not answer.",
    };

    public async ValueTask<DatabaseFit> CurrentAsync(CancellationToken ct)
    {
        if (Fresh() is { } known) return known;
        await _gate.WaitAsync(ct);
        try
        {
            if (Fresh() is { } meanwhile) return meanwhile;
            var fit = await ReadAsync(ct);
            // Said when it changes, not each time.
            if (_last?.Item1 != fit)
            {
                if (fit == DatabaseFit.Unknown) log.LogWarning("The database does not answer.");
                else if (Reason(fit) is { } reason) log.LogError("{Reason} Until then this process is not ready, and a worker takes no work.", reason);
                else if (_last is not null) log.LogInformation("The database and this version of COVE fit together.");
            }
            _last = Tuple.Create(fit, Stopwatch.GetTimestamp());
            return fit;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Returns when work may be done. A worker calls it before each piece of work.</summary>
    /// <param name="waiting">Called while it has to wait.</param>
    public async Task WaitAsync(CancellationToken ct, Action? waiting = null)
    {
        while (!Usable(await CurrentAsync(ct)))
        {
            waiting?.Invoke();
            await Task.Delay(Recheck, ct);
        }
    }

    private DatabaseFit? Fresh() => _last is { } last && Stopwatch.GetElapsedTime(last.Item2) < Recheck ? last.Item1 : null;

    private async Task<DatabaseFit> ReadAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database;
            var applied = (await db.GetAppliedMigrationsAsync(limit.Token)).ToHashSet(StringComparer.Ordinal);
            var known = db.GetMigrations().ToList();
            return !known.TrueForAll(applied.Contains) ? DatabaseFit.DatabaseOlder : applied.Count > known.Count ? DatabaseFit.DatabaseNewer : DatabaseFit.Fits;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException) { return DatabaseFit.Unknown; }
    }

    public void Dispose() => _gate.Dispose();
}
