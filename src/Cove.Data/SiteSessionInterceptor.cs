using System.Data.Common;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Cove.Data;

/// <summary>
/// Binds the site to the database session on every connection checkout, so row-level security applies even to raw SQL.
/// It always writes a value: with no site in scope the setting is empty and site-scoped tables return no rows. A pooled
/// connection therefore never keeps the site of the work that used it before; Npgsql also resets it when it is reused.
/// The first connection of a login also proves that the login is under that security; see <see cref="ServiceLogin"/>.
/// </summary>
public sealed class SiteSessionInterceptor(ISiteContext site) : DbConnectionInterceptor
{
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
        cmd.CommandText = "SELECT set_config('cove.site_id', @site, false)";
        cmd.Parameters.Add(new NpgsqlParameter("site", site.SiteId?.ToString() ?? ""));
        return cmd;
    }
}
