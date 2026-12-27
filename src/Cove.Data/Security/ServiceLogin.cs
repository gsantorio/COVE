using System.Collections.Concurrent;
using System.Data.Common;
using Cove.Domain.Configuration;
using Npgsql;

namespace Cove.Data.Security;

/// <summary>The login of the API, the workers and their commands would not be held by row-level security, so COVE does not work with it.</summary>
public sealed class UnsafeServiceLoginException(string message) : Exception(message);

/// <summary>
/// Checks that the service login is under the site policies. A superuser and a role with BYPASSRLS are outside them. The owner of the
/// tables can switch them off, and may look past the site in two tables (<see cref="CrossSiteSql"/>). Being a member of such a role
/// counts too: SET ROLE is enough to become it. <c>migrate</c> has a login of its own and is not checked.
/// </summary>
public static class ServiceLogin
{
    private const string Question = """
        SELECT CASE
            WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_roles r WHERE (r.rolsuper OR r.rolbypassrls) AND pg_catalog.pg_has_role(current_user, r.oid, 'MEMBER')) THEN 'privileged'
            WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attname = 'SiteId' AND NOT a.attisdropped
                WHERE c.relnamespace = (SELECT oid FROM pg_catalog.pg_namespace WHERE nspname = 'public') AND c.relkind IN ('r', 'p') AND pg_catalog.pg_has_role(current_user, c.relowner, 'MEMBER')) THEN 'owner'
            ELSE '' END
        """;

    /// <summary>Connection strings, without their password, whose login passed. Asked once per process.</summary>
    private static readonly ConcurrentDictionary<string, bool> Passed = new(StringComparer.Ordinal);

    public static bool HasPassed(DbConnection connection) => Passed.ContainsKey(connection.ConnectionString);

    public static DbCommand Ask(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = Question;
        return command;
    }

    public static void Accept(DbConnection connection, object? answer)
    {
        var name = new NpgsqlConnectionStringBuilder(connection.ConnectionString).Username;
        var fault = (answer as string) switch
        {
            "" => null,
            "privileged" => "is a superuser, has BYPASSRLS, or is a member of a role that is or has",
            "owner" => "owns COVE's tables, or is a member of the role that does",
            _ => "could not be checked",
        };
        if (fault is not null)
            throw new UnsafeServiceLoginException($"COVE does not start: the database login \"{name}\" {fault}. The rules that keep the sites apart would not hold for it. Use a login that is only a member of cove_app; see docs/operations/database.md.");
        Passed[connection.ConnectionString] = true;
    }

    /// <summary>
    /// At start: the reason not to, or null. A database that does not answer is no reason: the login is then checked on the first connection that opens,
    /// which fails if the login is unsafe.
    /// </summary>
    public static async Task<string?> RefusalAsync(DatabaseOptions options, CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionStrings.Build(options)) { Timeout = 5, Pooling = false }.ConnectionString);
            await connection.OpenAsync(ct);
            await using var command = Ask(connection);
            Accept(connection, await command.ExecuteScalarAsync(ct));
            return null;
        }
        catch (UnsafeServiceLoginException ex) { return ex.Message; }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException) { return null; }
    }
}
