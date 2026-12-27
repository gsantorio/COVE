using System.Text.RegularExpressions;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cove.IntegrationTests;

/// <summary>A production install: an administrator runs the SQL of docs/operations/database.md, then the release job works without any administrator right.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed partial class DatabaseRoleTests(CoveFixture fx) : IAsyncLifetime
{
    private readonly PostgreSqlContainer _server = new PostgreSqlBuilder(CoveFixture.PostgresImage).WithUsername("postgres").Build();
    private readonly string _dir = Directory.CreateTempSubdirectory("cove-roles-").FullName;

    [GeneratedRegex(@"```sql\n(CREATE ROLE cove_app.*?)```", RegexOptions.Singleline)]
    private static partial Regex Documented();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private string Connection(string user, string password, string database = "cove") =>
        new NpgsqlConnectionStringBuilder(_server.GetConnectionString()) { Username = user, Password = password, Database = database, Pooling = false }.ConnectionString;

    private static async Task<object?> RunAsync(string connection, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return await cmd.ExecuteScalarAsync();
    }

    [Fact]
    public async Task The_documented_roles_are_enough_and_none_is_an_administrator()
    {
        var sql = Documented().Match(await File.ReadAllTextAsync(Path.Combine(fx.RepoRoot, "docs", "operations", "database.md"))).Groups[1].Value;
        Assert.NotEmpty(sql);
        // CREATE DATABASE has to be a statement of its own.
        foreach (var statement in sql.Replace("<migrator password>", "it-migrator", StringComparison.Ordinal).Replace("<service password>", "it-service", StringComparison.Ordinal).Split(";\n", StringSplitOptions.RemoveEmptyEntries))
            await RunAsync(_server.GetConnectionString(), statement);

        await File.WriteAllTextAsync(Path.Combine(_dir, "migrator"), "it-migrator\n");
        await File.WriteAllTextAsync(Path.Combine(_dir, "service"), "it-service\n");
        string Without(string user) { var b = new NpgsqlConnectionStringBuilder(Connection(user, "x")); b.Remove("Password"); return b.ConnectionString; }
        var options = new CoveOptions
        {
            Environment = "Production",
            Database = { ConnectionString = Without("cove_service"), PasswordFile = Path.Combine(_dir, "service"), MigratorConnectionString = Without("cove_migrator"), MigratorPasswordFile = Path.Combine(_dir, "migrator") },
        };
        // Twice at the same moment, as two release jobs would, and once more later.
        Assert.All(await Task.WhenAll(Commands.MigrateAsync(options, default), Commands.MigrateAsync(options, default)), code => Assert.Equal(0, code));
        Assert.Equal(0, await Commands.MigrateAsync(options, default));

        var (service, migrator) = (Connection("cove_service", "it-service"), Connection("cove_migrator", "it-migrator"));
        Assert.Equal(false, await RunAsync(migrator, "SELECT rolsuper OR rolcreaterole OR rolcreatedb OR rolbypassrls FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal("cove_migrator", await RunAsync(migrator, "SELECT string_agg(DISTINCT tableowner::text, ',') FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal(true, await RunAsync(migrator, "SELECT has_table_privilege('cove_reporting', 'bi.\"Services\"', 'SELECT')"));

        // The application works as it does in the demo, and the site policy holds for it and for the owner of the tables.
        var builder = new DbContextOptionsBuilder<CoveDbContext>();
        var site = new SiteContext();
        builder.UseCovePostgres(ConnectionStrings.Build(options.Database)).AddInterceptors(new SiteSessionInterceptor(site));
        await using var db = new CoveDbContext(builder.Options, site);
        var row = new Cove.Domain.Entities.Site { Code = "prod", Name = "Prod (test)", CreatedAt = DateTimeOffset.UtcNow };
        db.Sites.Add(row);
        await db.SaveChangesAsync();
        site.Set(row.Id, "test", "system");
        db.CoverageRequirements.Add(new Cove.Domain.Entities.CoverageRequirement { Area = "scanner", FreshnessHours = 1 });
        await db.SaveChangesAsync();
        const string Count = "SELECT count(*)::int FROM \"CoverageRequirements\"";
        Assert.Equal(0, await RunAsync(service, Count));
        Assert.Equal(0, await RunAsync(migrator, Count));
        Assert.Equal(1, await RunAsync(migrator, $"SET cove.site_id = '{row.Id}'; {Count}"));
        Assert.Equal(1, await RunAsync(service, $"SET cove.site_id = '{row.Id}'; {Count}"));

        // The function that purges the audit trail runs with the rights of cove_migrator, which is enough for it.
        db.AuditEvents.Add(new Cove.Domain.Entities.AuditEvent { SiteId = row.Id, Actor = "x", ActorKind = "user", Action = "test.old", ResourceKind = "test", At = DateTimeOffset.UtcNow.AddDays(-500) });
        await db.SaveChangesAsync();
        Assert.Equal(1, await RunAsync(service, $"SET cove.site_id = '{row.Id}'; SELECT \"PurgeAuditEvents\"(400, 500, 'retention')"));

        // Neither the owner of the tables nor anybody else whom the policies do not hold may work as the application.
        await RunAsync(_server.GetConnectionString(), "CREATE ROLE it_bypass LOGIN BYPASSRLS IN ROLE cove_app PASSWORD 'it'");
        await RunAsync(_server.GetConnectionString(), "CREATE ROLE it_member LOGIN IN ROLE cove_app, cove_migrator PASSWORD 'it'");
        Task<string?> RefusalAsync(string connection) => Cove.Data.Security.ServiceLogin.RefusalAsync(new DatabaseOptions { ConnectionString = connection }, default);
        Assert.Null(await RefusalAsync(service));
        var administrator = new NpgsqlConnectionStringBuilder(_server.GetConnectionString()) { Database = "cove" }.ConnectionString;
        foreach (var (connection, why) in new[] { (administrator, "is a superuser"), (Connection("it_bypass", "it"), "BYPASSRLS"), (migrator, "owns COVE's tables"), (Connection("it_member", "it"), "owns COVE's tables") })
        {
            Assert.Contains(why, await RefusalAsync(connection), StringComparison.Ordinal);
            var unsafeOptions = new DbContextOptionsBuilder<CoveDbContext>();
            unsafeOptions.UseCovePostgres(connection).AddInterceptors(new SiteSessionInterceptor(new SiteContext()));
            await using var refused = new CoveDbContext(unsafeOptions.Options, new SiteContext());
            await Assert.ThrowsAsync<Cove.Data.Security.UnsafeServiceLoginException>(() => refused.Sites.CountAsync());
        }
        // The programs themselves, and the commands that sign in as the application.
        foreach (var start in new[] { "Cove.Api.dll", "Cove.Worker.dll", "Cove.Api.dll grant", "Cove.Api.dll requeue", "Cove.Worker.dll run-report" })
        {
            var (code, said) = await StartAsync(start, migrator);
            Assert.True(code == 78 && said.Contains("COVE does not start", StringComparison.Ordinal), $"{start}: {code} {said}");
        }

        // What a later migration adds, the application may use without another grant.
        await RunAsync(migrator, "CREATE TABLE \"Later\" (\"Id\" int)");
        Assert.Equal(0, await RunAsync(service, "SELECT count(*)::int FROM \"Later\""));
        foreach (var forbidden in new[] { "CREATE TABLE \"Mine\" (\"Id\" int)", "DELETE FROM \"__EFMigrationsHistory\"", "DROP TABLE \"Later\"", "SET ROLE cove_migrator" })
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(service, forbidden))).SqlState);
    }

    /// <summary>Runs one of COVE's programs as an operator would, with <paramref name="connection"/> as the login of the application.</summary>
    private static async Task<(int Code, string Said)> StartAsync(string command, string connection)
    {
        var parts = command.Split(' ');
        var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet", [Path.Combine(AppContext.BaseDirectory, parts[0]), .. parts[1..]])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            // The rest comes from the fixture's own settings, which are valid.
            Environment = { ["Cove__Database__ConnectionString"] = connection, ["Cove__Database__PasswordFile"] = "" },
        };
        using var process = System.Diagnostics.Process.Start(info)!;
        var said = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(true); return (-1, "it did start: " + await output); }
        return (process.ExitCode, await said);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_password_of_a_provisioned_login_never_reaches_the_server_or_its_log(bool superuser)
    {
        const string Password = "It's a \"tést\" p\\ssword-0nly";
        var admin = _server.GetConnectionString();
        await RunAsync(admin, "CREATE ROLE it_provisioner LOGIN CREATEROLE PASSWORD 'it'");
        await RunAsync(admin, "CREATE DATABASE cove OWNER it_provisioner");
        foreach (var setting in new[] { "log_statement = 'all'", "log_min_duration_statement = 0", "log_parameter_max_length = -1" }) await RunAsync(admin, "ALTER SYSTEM SET " + setting);
        await RunAsync(admin, "SELECT pg_reload_conf()");
        await File.WriteAllTextAsync(Path.Combine(_dir, "service"), Password + "\n");
        var options = new CoveOptions
        {
            Database =
            {
                ConnectionString = Connection("cove_service", "x"), PasswordFile = Path.Combine(_dir, "service"), ProvisionApplicationLogin = true,
                MigratorConnectionString = superuser ? new NpgsqlConnectionStringBuilder(admin) { Database = "cove" }.ConnectionString : Connection("it_provisioner", "it"),
            },
        };
        // Once to create the login and once to set its password again, which only a superuser may do.
        for (var i = 0; i < (superuser ? 2 : 1); i++) Assert.Equal(0, await Commands.MigrateAsync(options, default));
        Assert.Equal("cove_service", await RunAsync(Connection("cove_service", Password), "SELECT current_user::text"));
        await Task.Delay(500);
        var (output, errors) = await _server.GetLogsAsync();
        var log = output + errors;
        Assert.Contains("statement:", log, StringComparison.Ordinal);
        Assert.DoesNotContain("ssword-0nly", log, StringComparison.Ordinal);
        // Only a superuser can keep what the server stores for it, which is not the password, out of the log as well.
        if (superuser) Assert.DoesNotContain("SCRAM-SHA-256$", log, StringComparison.Ordinal);
    }
}
