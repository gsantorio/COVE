using System.Data.Common;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Cove.Data;

/// <summary>
/// Binds the site to the database session on every connection checkout, so row-level security applies even to raw SQL.
/// It always writes a value: with no site in scope the setting is empty and site-scoped tables return no rows. A pooled
/// connection therefore never keeps the site of the work that used it before; Npgsql also resets it when it is reused.
/// With several database hosts it also sends the connection to the one that is the main database now; a retry asks again and so finds the new one.
/// The first connection of a login also proves that the login is under that security; see <see cref="ServiceLogin"/>.
/// </summary>
public sealed class SiteSessionInterceptor(ISiteContext site, MainDatabase? main = null) : DbConnectionInterceptor
{
    /// <summary>
    /// When a process dies, its connection closes and its locks go at once. When a whole machine goes dark, nothing says so: PostgreSQL asks after two hours by
    /// default, and until then a half-done import would keep its locks, and the worker that takes the job over would fail on them until the job is set aside.
    /// With this it asks after 15 seconds of silence and gives up 15 seconds later.
    /// </summary>
    public const string NoticeALostMachine = "set_config('tcp_keepalives_idle', '15', false), set_config('tcp_keepalives_interval', '5', false), set_config('tcp_keepalives_count', '3', false)";

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (main is { Several: true }) connection.ConnectionString = main.ConnectionString;
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ConnectionOpening(connection, eventData, result));

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (!ServiceLogin.HasPassed(connection))
        {
            using var ask = ServiceLogin.Ask(connection);
            ServiceLogin.Accept(connection, ask.ExecuteScalar());
        }
        using var cmd = Build(connection);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (!ServiceLogin.HasPassed(connection))
        {
            await using var ask = ServiceLogin.Ask(connection);
            ServiceLogin.Accept(connection, await ask.ExecuteScalarAsync(cancellationToken));
        }
        await using var cmd = Build(connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand Build(DbConnection connection)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT set_config('cove.site_id', @site, false), " + NoticeALostMachine;
        cmd.Parameters.Add(new NpgsqlParameter("site", site.SiteId?.ToString() ?? ""));
        return cmd;
    }
}
