using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Cove.Data;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Cove.Api.Hosting;

/// <summary>One-shot commands run by the release job or an operator: <c>migrate</c>, <c>seed-demo</c>, <c>demo-token</c>.</summary>
public static class Commands
{
    public const string DemoIssuer = "cove-demo";
    public const string DemoAudience = "cove-api";

    /// <summary>Applies migrations once under an application lock, using the separate migrator identity.</summary>
    public static async Task<int> MigrateAsync(CoveOptions options, CancellationToken ct)
    {
        var migrator = new DatabaseOptions
        {
            ConnectionString = options.Database.MigratorConnectionString ?? options.Database.ConnectionString,
            // A dedicated migrator connection never inherits the application password.
            PasswordFile = options.Database.MigratorConnectionString is null ? options.Database.PasswordFile : options.Database.MigratorPasswordFile,
        };
        // Of several databases, the main one.
        using var main = new MainDatabase(new CoveOptions { Database = migrator }, Microsoft.Extensions.Logging.Abstractions.NullLogger<MainDatabase>.Instance);
        await main.LookAsync(ct);
        var connectionString = main.ConnectionString;
        var dbOptions = new DbContextOptionsBuilder<CoveDbContext>();
        // An hour: a migration can build an index on the largest table.
        dbOptions.UseCovePostgres(connectionString, retries: 10, commandTimeoutSeconds: 3600);
        await using var db = new CoveDbContext(dbOptions.Options, new SiteContext());
        // One open connection for everything: the lock belongs to the session, and concurrent release jobs apply migrations once.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(ct, async token => await db.Database.OpenConnectionAsync(token));
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.PostgreSqlVersion.Major < MinimumPostgres)
        {
            Console.Error.WriteLine($"migrate: refused. COVE needs PostgreSQL {MinimumPostgres} or later; this server is version {connection.PostgreSqlVersion.Major}.");
            return 78;
        }
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock(hashtextextended('cove-migrate', 0))", ct);
        try
        {
            await db.Database.MigrateAsync(ct);
            Console.WriteLine("migrate: schema is up to date (" + (await db.Database.GetAppliedMigrationsAsync(ct)).Last() + ")");
            if (options.Database.ProvisionApplicationLogin) await ProvisionLoginAsync(connection, options, ct);
        }
        finally { await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock(hashtextextended('cove-migrate', 0))", CancellationToken.None); }
        return 0;
    }

    /// <summary>The first version that can search text with COVE's collation.</summary>
    private const int MinimumPostgres = 18;

    /// <summary>Single host only: creates the login the application uses, or gives it the password in the file, and makes it a member of cove_app.</summary>
    private static async Task ProvisionLoginAsync(NpgsqlConnection connection, CoveOptions options, CancellationToken ct)
    {
        var login = new NpgsqlConnectionStringBuilder(options.Database.ConnectionString).Username;
        if (string.IsNullOrWhiteSpace(login)) throw new InvalidOperationException("Cove:Database:ConnectionString must name the application login (Username) so that it can be provisioned.");
        if (login.ToUpperInvariant() is "COVE_APP" or "COVE_REPORTING" or "COVE_MIGRATOR" || string.Equals(login, connection.UserName, StringComparison.Ordinal))
            throw new InvalidOperationException("The application login must not be a role COVE already uses for something else: cove_app, cove_reporting, cove_migrator or the identity that runs the migration.");
        var password = File.ReadAllText(options.Database.PasswordFile ?? throw new InvalidOperationException("Cove:Database:PasswordFile is required to provision the application login.")).Trim();
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // The password never leaves this process: the server gets what it would have stored anyway. That is kept out of the server's log
        // as well, as far as the role may: only a superuser can change what is logged.
        await using (var quiet = new NpgsqlCommand("""
            DO $$ BEGIN
                IF (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) THEN
                    SET LOCAL log_statement = 'none'; SET LOCAL log_min_error_statement = 'panic'; SET LOCAL log_min_duration_statement = -1;
                    SET LOCAL log_min_duration_sample = -1; SET LOCAL log_transaction_sample_rate = 0;
                END IF;
            END $$
            """, connection, transaction)) await quiet.ExecuteNonQueryAsync(ct);
        await using var build = new NpgsqlCommand("""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @login) THEN 'ALTER' ELSE 'CREATE' END
                || format(' ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L; GRANT cove_app TO %I', @login, @verifier, @login)
            """, connection, transaction) { Parameters = { new("login", login), new("verifier", ScramVerifier(password)) } };
        var statement = (string)(await build.ExecuteScalarAsync(ct))!;
        await using var apply = new NpgsqlCommand(statement, connection, transaction);
        await apply.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        Console.WriteLine("migrate: application login is provisioned as a member of cove_app");
    }

    /// <summary>What PostgreSQL stores for a password (RFC 5803, SCRAM-SHA-256). It accepts this in place of the password itself.</summary>
    private static string ScramVerifier(string password)
    {
        const int Iterations = 4096;
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC)), salt, Iterations, HashAlgorithmName.SHA256, 32);
        var stored = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        return $"SCRAM-SHA-256${Iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(stored)}:{Convert.ToBase64String(HMACSHA256.HashData(salted, "Server Key"u8))}";
    }

    public const string FullAccessDemoUser = "demo:all";

    /// <summary>
    /// Did once prepare an installation without sample data. Since 0.3.0 the first launch does that: the root administrator names the first site. The command
    /// stays, and does nothing, because settings files written by 0.2.0 still name it.
    /// </summary>
    public static int SeedLab()
    {
        Console.WriteLine("seed-lab: nothing to do. Open COVE in a browser to set it up; the command setup-code prints the code it asks for.");
        return 0;
    }

    private sealed record DemoUser(string Subject, string Name, string Role, string[] Sites, bool Evidence = false, bool Export = false, bool Approval = false);

    /// <summary>Creates the synthetic sites, sources and users of the isolated demo. Refused outside Development and Demo.</summary>
    public static async Task<int> SeedDemoAsync(IServiceProvider services, CoveOptions options, CancellationToken ct)
    {
        if (!options.Demo.SampleDataEnabled || options.Environment is not ("Demo" or "Development"))
        {
            Console.Error.WriteLine("seed-demo: refused. Sample data is only allowed when Cove:Environment is Demo or Development and Cove:Demo:SampleDataEnabled is true.");
            return 78;
        }
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = scope.ServiceProvider.GetRequiredService<SiteContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        var sites = new Dictionary<string, Site>();
        foreach (var (code, name) in new[] { ("west", "West Region (synthetic)"), ("east", "East Region (synthetic)") })
        {
            var s = await db.Sites.FirstOrDefaultAsync(x => x.Code == code, ct);
            if (s is null) { s = new Site { Code = code, Name = name, CreatedAt = now }; db.Sites.Add(s); }
            sites[code] = s;
        }
        await db.SaveChangesAsync(ct);

        var sourceIds = new Dictionary<string, Guid>();
        (string Site, string Code, string Name, string Kind, bool Authoritative, string States)[] sources =
        [
            ("west", "west-cmdb", "West CMDB snapshot (synthetic)", "cmdb.snapshot", true, EvidenceState.Installed),
            ("west", "west-cipherazzi", "West Cipherazzi Publisher events (synthetic)", "cipherazzi.publisher-jsonl", false, EvidenceState.Observed),
            ("west", "west-lab", "West lab observations (synthetic)", "cove.observations", false, EvidenceState.Observed),
            ("west", "west-nessus", "West Nessus scan exports (synthetic)", "tenable.nessus-xml", false, EvidenceState.Offered + "," + EvidenceState.Tested),
            ("west", "west-tenable-attachments", "West cipher inventory attachments (synthetic layout)", "tenable.cipher-inventory-attachment", false, EvidenceState.Offered + "," + EvidenceState.Tested),
            ("west", "west-sbom", "West CycloneDX BOMs (synthetic)", "cyclonedx.json", false, EvidenceState.Declared),
            ("west", "west-context", "West supplier and certificate context (synthetic)", "cove.context", false, EvidenceState.Claimed + "," + EvidenceState.Declared),
            ("west", "west-facts", "West owner and infrastructure templates (synthetic)", "cove.facts", false, EvidenceState.Claimed + "," + EvidenceState.Declared + "," + EvidenceState.Tested),
            ("west", "west-adcs", "West AD CS issued certificates (synthetic layout)", "adcs.export", false, EvidenceState.Declared),
            ("west", "west-sccm", "West Configuration Manager inventory (synthetic layout)", "sccm.inventory-export", false, EvidenceState.Installed),
            ("east", "east-cmdb", "East CMDB snapshot (synthetic)", "cmdb.snapshot", true, EvidenceState.Installed),
            ("east", "east-cipherazzi", "East Cipherazzi Publisher events (synthetic)", "cipherazzi.publisher-jsonl", false, EvidenceState.Observed),
        ];
        foreach (var group in sources.GroupBy(s => s.Site))
        {
            site.Set(sites[group.Key].Id, "seed-demo", "system");
            foreach (var s in group)
            {
                var existing = await db.SourceInstances.FirstOrDefaultAsync(x => x.Code == s.Code, ct);
                if (existing is null)
                {
                    existing = new SourceInstance { Code = s.Code, Name = s.Name, AdapterKind = s.Kind, Authoritative = s.Authoritative, PermittedEvidenceStates = s.States, Verification = "fixture", FreshnessLimitMinutes = null, CreatedAt = now };
                    db.SourceInstances.Add(existing);
                }
                sourceIds[s.Code] = existing.Id;
            }
            await db.SaveChangesAsync(ct);
        }
        // Fictional coverage rule: every system needs a scanner result no older than 14 days;
        // criticality 1 systems also need observed traffic within the same period.
        foreach (var code in sites.Keys)
        {
            site.Set(sites[code].Id, "seed-demo", "system");
            if (!await db.CoverageRequirements.AnyAsync(ct))
            {
                db.CoverageRequirements.Add(new CoverageRequirement { Area = "scanner", FreshnessHours = 14 * 24 });
                db.CoverageRequirements.Add(new CoverageRequirement { Area = "observation", Criticality = "1 - most critical", FreshnessHours = 14 * 24 });
                await db.SaveChangesAsync(ct);
            }
        }
        DemoUser[] users =
        [
            new("demo:ana.west", "Ana Reyes", Roles.Analyst, ["west"], Evidence: true, Export: true),
            new("demo:eli.east", "Eli Novak", Roles.Analyst, ["east"], Evidence: true, Export: true),
            new("demo:exec.west", "Morgan Hale", Roles.ExecutiveViewer, ["west"]),
            new("demo:owner.west", "Dana Whitfield", Roles.ServiceOwner, ["west"], Evidence: true),
            new("demo:review.west", "Riley Chen", Roles.Reviewer, ["west"], Evidence: true, Approval: true),
            new("demo:steward.west", "Jordan Blake", Roles.DataSteward, ["west"], Evidence: true),
            new("demo:audit.west", "Casey Ito", Roles.Auditor, ["west"], Evidence: true),
            new("demo:helpdesk.west", "Robin Vale", Roles.HelpDesk, ["west"]),
            new("demo:ops", "Sam Ortiz", Roles.IntegrationOperator, ["west", "east"]),
            new("demo:admin", "Pat Lindqvist", Roles.PlatformAdministrator, ["west", "east"]),
            // One account for walking through the whole demo: every human role and entitlement in both sites.
            // A real deployment keeps these duties apart; rules that compare people (an approver who is not the
            // author) still apply to it.
            .. Roles.All.Where(role => role != Roles.Machine)
                .Select(role => new DemoUser(FullAccessDemoUser, "Full access (demo)", role, ["west", "east"], Evidence: true, Export: true, Approval: true)),
        ];
        foreach (var (code, machine, name, source) in new[] { ("west", "west-lab-agent", "West lab agent", "west-lab"), ("east", "east-agent", "East agent", "east-cipherazzi") })
        {
            site.Set(sites[code].Id, "seed-demo", "system");
            foreach (var u in users.Where(u => u.Sites.Contains(code)))
                await BindAsync(db, sites[code].Id, "user", u.Subject, u.Name, u.Role, u.Evidence, u.Export, u.Approval, null, now, ct);
            await BindAsync(db, sites[code].Id, "machine", machine, name, Roles.Machine, false, false, false, sourceIds[source], now, ct);
            await db.SaveChangesAsync(ct);
        }
        Console.WriteLine($"seed-demo: {sites.Count} sites, {sources.Length} sources, {users.Select(u => u.Subject).Distinct().Count()} synthetic users, 2 machine principals");
        return 0;
    }

    private static async Task BindAsync(CoveDbContext db, Guid siteId, string kind, string subject, string name, string role, bool evidence, bool export, bool approval, Guid? sourceId, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.RoleBindings.AnyAsync(b => b.SiteId == siteId && b.SubjectKind == kind && b.Subject == subject && b.Role == role, ct)) return;
        db.RoleBindings.Add(new RoleBinding { SiteId = siteId, SubjectKind = kind, Subject = subject, DisplayName = name, Role = role, EvidenceEntitlement = evidence, ExportEntitlement = export, ApprovalEntitlement = approval, SourceInstanceId = sourceId, CreatedAt = now });
    }

    public static SymmetricSecurityKey DemoKey(CoveOptions options)
    {
        var path = options.Demo.MachineTokenKeyFile ?? throw new InvalidOperationException("Cove:Demo:MachineTokenKeyFile is not configured.");
        var bytes = Encoding.UTF8.GetBytes(File.ReadAllText(path).Trim());
        if (bytes.Length < 32) throw new InvalidOperationException("The demo token key must be at least 32 bytes.");
        return new SymmetricSecurityKey(bytes);
    }

    /// <summary>Mints a short-lived machine token for the demo. The token is written to stdout only; never logged.</summary>
    public static int DemoToken(CoveOptions options, string[] args)
    {
        if (!options.Demo.Accounts || options.Environment is not ("Demo" or "Development"))
        {
            Console.Error.WriteLine("demo-token: refused outside the demo environment with sample data.");
            return 78;
        }
        var subject = args.SkipWhile(a => a != "--subject").Skip(1).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(subject)) { Console.Error.WriteLine("usage: demo-token --subject <machine-subject> [--minutes N]"); return 64; }
        var minutes = int.TryParse(args.SkipWhile(a => a != "--minutes").Skip(1).FirstOrDefault(), out var m) ? Math.Clamp(m, 1, 60) : 15;
        var token = new JwtSecurityToken(DemoIssuer, DemoAudience, [new Claim("sub", subject), new Claim("cove_kind", "machine")], DateTime.UtcNow.AddSeconds(-5), DateTime.UtcNow.AddMinutes(minutes),
            new SigningCredentials(DemoKey(options), SecurityAlgorithms.HmacSha256));
        Console.WriteLine(new JwtSecurityTokenHandler().WriteToken(token));
        return 0;
    }
}
