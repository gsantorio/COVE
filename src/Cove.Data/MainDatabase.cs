using System.Globalization;
using Cove.Domain.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cove.Data;

/// <summary>
/// With a standby, the connection string lists several hosts. This finds the one that is the main database and sends every connection there.
/// Npgsql alone is not enough: asked for a primary, it takes the first host of the list that accepts writes. A former main database that comes back
/// after a standby took over accepts writes too, and it may stand first. PostgreSQL starts a new timeline at every takeover, so of two that accept
/// writes the one on the higher timeline is right, and this process never goes to one that is not ahead of the highest timeline it has seen.
/// It also never goes to a database of another installation; that takes a restart.
/// What this cannot do: a process that reaches only the former main database, and never saw the new one, has no way to know.
/// With one host it does nothing.
/// </summary>
public sealed class MainDatabase(CoveOptions options, ILogger<MainDatabase> log) : BackgroundService
{
    /// <summary>How long after a takeover a process may still ask the former host.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private const int AnswerSeconds = 3;

    private const string Question = """
        SELECT (pg_control_system()).system_identifier::text,
            CASE WHEN pg_is_in_recovery() THEN NULL ELSE left(pg_walfile_name(pg_current_wal_insert_lsn()), 8) END
        """;

    private readonly string[] _hosts = Split(ConnectionStrings.Build(options.Database));
    private volatile string _now = ConnectionStrings.Build(options.Database);
    private string? _system;
    private uint _timeline;
    private volatile string? _undecided;
    private HashSet<string> _said = [];

    public bool Several => _hosts.Length > 1;

    /// <summary>Where to connect now. The whole list until a main database was found. Fails when the list names unrelated databases.</summary>
    public string ConnectionString => _undecided is { } why ? throw new InvalidOperationException(why) : _now;

    /// <param name="Timeline">Null: a standby, which takes no writes.</param>
    private sealed record Answer(string Connection, string System, uint? Timeline);

    /// <summary>One connection string for each host of the list.</summary>
    public static string[] Split(string connectionString)
    {
        var all = new NpgsqlConnectionStringBuilder(connectionString);
        if (all.Host is not { } list || !list.Contains(',')) return [connectionString];
        return [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(host =>
        {
            var one = new NpgsqlConnectionStringBuilder(connectionString) { TargetSessionAttributes = null };
            var colon = host.LastIndexOf(':');
            // An IPv6 address without a port has several colons.
            var port = colon > 0 && (host.IndexOf(':') == colon || host[colon - 1] == ']') ? int.Parse(host[(colon + 1)..], CultureInfo.InvariantCulture) : (int?)null;
            (one.Host, one.Port) = port is { } given ? (host[..colon], given) : (host, all.Port);
            return one.ConnectionString;
        })];
    }

    /// <summary>Asks every host once and decides. A host that does not answer has no say.</summary>
    public async Task LookAsync(CancellationToken ct)
    {
        if (!Several || _undecided is not null) return;
        var writers = (await Task.WhenAll(_hosts.Select(h => AskAsync(h, ct)))).OfType<Answer>().Where(a => a.Timeline is not null).ToList();
        if (writers.Count == 0) return; // nobody to change to

        // Two unrelated databases, and nothing says which one is right. Data written to the wrong one cannot be merged back, so neither is used, also when
        // one of them misses a later look.
        if (_system is null && writers.Exists(w => w.System != writers[0].System))
        {
            _undecided = $"The hosts {string.Join(" and ", writers.Select(w => HostOf(w.Connection)))} are different database installations and both accept writes. None is used. Take the wrong one out of the connection string and restart COVE.";
            log.LogError("{Reason}", _undecided);
            return;
        }

        // Timelines can be compared only within one database cluster. A takeover always starts a higher one: on an equal one there is only a copy.
        var best = writers.Where(w => _system is null || w.System == _system).MaxBy(w => w.Timeline);
        if (best is not null && (_system is null || best.Timeline > _timeline))
        {
            (_system, _timeline) = (best.System, best.Timeline!.Value);
            if (_now != best.Connection)
            {
                var before = _now;
                _now = best.Connection;
                log.LogInformation("The main database is the one at {Host}.", HostOf(best.Connection));
                await using var old = new NpgsqlConnection(before);
                NpgsqlConnection.ClearPool(old);
            }
        }

        // Said when it changes, not at every look.
        var others = writers.Where(w => w.Connection != _now).ToList();
        foreach (var other in others.Where(w => !_said.Contains(w.Connection)))
        {
            if (other.System != _system) log.LogError("The database at {Host} is another installation than the main database at {Main}. It is not used. To change to it, list only that host and restart COVE.", HostOf(other.Connection), HostOf(_now));
            else log.LogError("The database at {Host} accepts writes, but the main database is the one at {Main}. It is not used.", HostOf(other.Connection), HostOf(_now));
        }
        _said = [.. others.Select(w => w.Connection)];
    }

    private static string HostOf(string connection)
    {
        var one = new NpgsqlConnectionStringBuilder(connection);
        return $"{one.Host}:{one.Port}";
    }

    private static async Task<Answer?> AskAsync(string host, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(AnswerSeconds));
        try
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(host) { Pooling = false, Timeout = AnswerSeconds, CommandTimeout = AnswerSeconds, CancellationTimeout = -1 }.ConnectionString);
            await connection.OpenAsync(limit.Token);
            await using var command = new NpgsqlCommand(Question, connection);
            await using var reader = await command.ExecuteReaderAsync(limit.Token);
            await reader.ReadAsync(limit.Token);
            return new(host, reader.GetString(0), reader.IsDBNull(1) ? null : uint.Parse(reader.GetString(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException or IOException or OperationCanceledException) { return null; }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (Several && !stoppingToken.IsCancellationRequested)
        {
            try
            {
                await LookAsync(stoppingToken);
                await Task.Delay(Every, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }
}
