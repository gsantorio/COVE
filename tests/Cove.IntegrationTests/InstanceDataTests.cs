using System.Net;
using System.Security.Cryptography;
using System.Text;
using Cove.Api.Divers;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Security;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>What belongs to no site is out of reach for a statement that works in one, and an installation of 0.2.0 comes over with everything it had.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class InstanceDataTests(CoveFixture fx)
{
    [Fact]
    public async Task Passwords_codes_and_keys_cannot_be_read_or_changed_from_within_a_site()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await cove.SetupCodeAsync();
        await root.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step", new { password = Installation.Password });
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/providers", new { code = "corp", name = "Corp", preset = "other", issuer = FakeProviders.Issuer("corp"), clientId = "cove", clientSecret = FakeProviders.Secret, scopes = Array.Empty<string>(), nameClaim = "name", emailClaim = "email", enabled = true });
        await cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "ana", password = "a wrong password" });
        var other = cove.Open();
        await other.ExpectAsync(200, HttpMethod.Post, "/auth/password", new { username = Installation.RootName, password = Installation.Password });
        await other.ExpectAsync(204, HttpMethod.Post, "/auth/logout");

        // As the application's own login, no ORM in the way.
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionStrings.Build(cove.Options.Database)) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        async Task<object?> AskAsync(string sql) { await using var cmd = new NpgsqlCommand(sql, conn); return await cmd.ExecuteScalarAsync(); }
        async Task RefusedAsync(string sql) => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AskAsync(sql))).SqlState);
        Assert.Equal("cove_service", await AskAsync("SELECT current_user::text"));
        var site = await AskAsync("SELECT \"Id\" FROM \"Sites\"");
        foreach (var table in InstanceSql.Hidden) Assert.True((long)(await AskAsync($"SELECT count(*) FROM \"{table}\""))! > 0, table + " is empty, so this test would prove nothing.");

        await AskAsync($"SELECT set_config('cove.site_id', '{site}', false)");
        foreach (var table in InstanceSql.Hidden)
        {
            Assert.Equal(0L, await AskAsync($"SELECT count(*) FROM \"{table}\""));
            Assert.Equal(0L, await AskAsync($"WITH x AS (DELETE FROM \"{table}\" RETURNING 1) SELECT count(*) FROM x"));
        }
        Assert.Equal(0L, await AskAsync("WITH x AS (UPDATE \"AccountSecrets\" SET \"PasswordHash\" = 'x' RETURNING 1) SELECT count(*) FROM x"));
        Assert.Equal(0L, await AskAsync("WITH x AS (UPDATE \"InstanceState\" SET \"SetupCodeHash\" = 'x' RETURNING 1) SELECT count(*) FROM x"));
        await RefusedAsync("INSERT INTO \"InstanceState\" (\"Id\", \"PasswordSignIn\", \"RequireTwoStep\") VALUES (2, true, false)");
        await RefusedAsync("INSERT INTO \"ProtectionKeys\" (\"Id\", \"FriendlyName\", \"Xml\", \"CreatedAt\") VALUES (gen_random_uuid(), 'x', '<x/>', now())");
        await RefusedAsync("INSERT INTO \"SignInWaits\" (\"Key\", \"Failures\", \"LastAt\") VALUES ('x', 1, now())");
        // Of the people, a site sees what its pages show: who did what. Addresses, groups, session stamps and who is root are not there to be read.
        Assert.Equal("Disabled DisplayName Id LastSignInAt Subject Username", await AskAsync("SELECT string_agg(attname, ' ' ORDER BY attname COLLATE \"C\") FROM pg_attribute WHERE attrelid = '\"AccountNames\"'::regclass AND attnum > 0"));
        Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"Accounts\""));
        Assert.Equal("Rowan Root", await AskAsync("SELECT \"DisplayName\" FROM \"AccountNames\""));
        await RefusedAsync("UPDATE \"AccountNames\" SET \"Disabled\" = false");
        Assert.Equal(0L, await AskAsync("WITH x AS (UPDATE \"Accounts\" SET \"IsInstanceAdministrator\" = true, \"Disabled\" = false RETURNING 1) SELECT count(*) FROM x"));
        Assert.Equal(0L, await AskAsync("WITH x AS (DELETE FROM \"Accounts\" RETURNING 1) SELECT count(*) FROM x"));
        await RefusedAsync("INSERT INTO \"Accounts\" (\"Id\", \"Kind\", \"Provider\", \"Subject\", \"DisplayName\", \"IsRoot\", \"IsInstanceAdministrator\", \"Disabled\", \"SessionStamp\", \"CreatedAt\") VALUES (gen_random_uuid(), 'local', 'cove', 'x', 'x', false, true, false, gen_random_uuid(), now())");
        // There is room for one root, whatever writes it.
        await AskAsync("SELECT set_config('cove.site_id', '', false)");
        var second = await Assert.ThrowsAsync<PostgresException>(() => AskAsync("INSERT INTO \"Accounts\" (\"Id\", \"Kind\", \"Provider\", \"Subject\", \"DisplayName\", \"IsRoot\", \"IsInstanceAdministrator\", \"Disabled\", \"SessionStamp\", \"CreatedAt\") VALUES (gen_random_uuid(), 'local', 'cove', 'x', 'x', true, true, false, gen_random_uuid(), now())"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, second.SqlState);
        await root.GetAsync("/api/v1/me");
    }

    /// <summary>A database as COVE 0.2.0 left it: its schema, made by its own migration, with a site, roles and entries in it.</summary>
    private async Task<string> OldDatabaseAsync()
    {
        var name = "cove_old_" + Guid.NewGuid().ToString("N")[..12];
        await using (var admin = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connection = In(name);
        await MigrateToAsync(connection, "Initial");
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var fill = new NpgsqlCommand("""
            INSERT INTO "Sites" ("Id", "Code", "Name", "CreatedAt") VALUES ('00000000-0000-4000-8000-000000000001', 'lab', 'Lab network', now());
            INSERT INTO "RoleBindings" ("Id", "SiteId", "SubjectKind", "Subject", "DisplayName", "Role", "EvidenceEntitlement", "ExportEntitlement", "ApprovalEntitlement", "CreatedAt") VALUES
                (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', 'group', 'cove-admins', 'Administrators', 'platformAdministrator', true, false, false, now()),
                (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', 'user', 'Ada-1', 'Ada', 'auditor', false, true, false, now()),
                (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', 'user', 'demo:all', 'Lab administrator', 'platformAdministrator', true, true, true, now()),
                (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', 'user', 'demo:all', 'Lab administrator', 'analyst', true, true, true, now());
            INSERT INTO "AuditEvents" ("Id", "SiteId", "Actor", "ActorKind", "Action", "ResourceKind", "At") VALUES
                (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', 'demo:all', 'user', 'evidence.read', 'evidence', now()), (gen_random_uuid(), NULL, 'demo:all', 'user', 'session.demo_login', 'session', now());
            """, conn);
        await fill.ExecuteNonQueryAsync();
        return name;
    }

    private string In(string database) => new NpgsqlConnectionStringBuilder(fx.AdminConnectionString) { Database = database, Pooling = false }.ConnectionString;

    private static async Task MigrateToAsync(string connection, string? migration)
    {
        var builder = new DbContextOptionsBuilder<CoveDbContext>();
        builder.UseCovePostgres(connection);
        await using var db = new CoveDbContext(builder.Options, new SiteContext());
        await db.GetService<IMigrator>().MigrateAsync(migration);
    }

    private async Task DropAsync(string name)
    {
        await using var admin = new NpgsqlConnection(fx.AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task An_installation_of_the_last_version_keeps_its_site_its_records_and_its_roles()
    {
        var old = await OldDatabaseAsync();
        try
        {
            Assert.Equal(0, await Commands.MigrateAsync(new CoveOptions { Database = { ConnectionString = In(old) } }, default));

            // One that signed in through its provider: nothing to do, and nobody lost a role.
            await using (var production = await Installation.StartAsync(fx, settingsProvider: true, template: old))
            {
                var ada = production.Open();
                Assert.Equal("offered", (await ada.GetAsync("/auth/options")).GetProperty("setup").GetString());
                await ada.ThroughAsync(production.Idp, "settings", "ada-1", "cove-admins"); // typed in another case, which 0.2.0 did not mind
                var me = await ada.GetAsync("/api/v1/me");
                Assert.Equal([Roles.Auditor, Roles.PlatformAdministrator], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
                Assert.Equal((true, true), (me.GetProperty("entitlements").GetProperty("evidence").GetBoolean(), me.GetProperty("entitlements").GetProperty("export").GetBoolean()));
            }

            // One that was made as "empty": its built-in account opens nothing any more, and the first launch keeps the site.
            await using var empty = await Installation.StartAsync(fx, template: old);
            var root = empty.Open();
            var options = await root.GetAsync("/auth/options");
            Assert.Equal(("required", false), (options.GetProperty("setup").GetString(), options.GetProperty("setupNeedsSite").GetBoolean()));

            // A diver that was enrolled before the update goes on delivering while COVE waits for its root administrator.
            var diverId = Guid.NewGuid();
            var key = $"lab.{diverId:N}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";
            await using (var scope = empty.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
                scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "lab").Select(s => s.Id).FirstAsync(), "test", "system");
                var source = await scope.ServiceProvider.GetRequiredService<ConnectorService>().CreateAsync(new ConnectorCreate("diver-old", "Lab scan", DiverCatalog.Find(DiverCatalog.TlsScan)!.AdapterKind, null, null, false, null, null), default);
                db.Divers.Add(new Diver
                {
                    Id = diverId,
                    Code = "diver-old",
                    Name = "Lab scan",
                    Kind = DiverCatalog.TlsScan,
                    Target = "10.20.0.0/24",
                    Status = DiverStatus.Connected,
                    SourceInstanceId = source.Id,
                    KeyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))),
                    RequestedBy = "demo:all",
                    RequestedAt = DateTimeOffset.UtcNow,
                    EnrolledAt = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();
            }
            HttpRequestMessage AsDiver(HttpMethod method, string path, string with, HttpContent? content = null)
            {
                var request = new HttpRequestMessage(method, path) { Content = content };
                request.Headers.TryAddWithoutValidation("Authorization", "Diver " + with);
                return request;
            }
            var host = empty.Factory.CreateClient();
            Assert.Equal("setup_required", await root.RefusedAsync(403, HttpMethod.Get, "/api/v1/divers"));
            Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/hello", key))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/names", key))).StatusCode);
            var scan = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"before-setup\",\"scanner\":\"COVE scan diver 4\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"10.20.0.0/24\",\"startedAt\":\"2026-12-01T03:00:00Z\",\"hosts\":[]}";
            Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(scan, Encoding.UTF8, "application/json")))).StatusCode);
            // Another key opens nothing, before setup as after it.
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key[..^1] + "0x", new StringContent(scan, Encoding.UTF8, "application/json")))).StatusCode);
            Assert.NotNull(await empty.InSiteAsync("lab", db => db.Divers.Where(d => d.Id == diverId).Select(d => d.LastDeliveryAt).SingleAsync()));

            await root.ExpectAsync(200, HttpMethod.Post, "/auth/setup", new { code = (await empty.SetupCodeAsync()).Out.Trim(), username = "rowan", displayName = "Rowan Root", password = Installation.Password });
            Assert.Equal("Lab network", (await root.GetAsync("/api/v1/me")).GetProperty("activeSite").GetProperty("name").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await root.SendAsync(HttpMethod.Post, "/auth/demo/login", new { user = "demo:all" })).StatusCode);
            // What it did stays in its name.
            Assert.Contains((await root.GetAsync("/api/v1/audit-events")).GetProperty("items").EnumerateArray(), e => e.GetProperty("actor").GetString() == "demo:all" && e.GetProperty("action").GetString() == "evidence.read");
            Assert.Equal(0, await empty.InSiteAsync("lab", db => db.RoleBindings.CountAsync(b => b.Subject == "demo:all")));
            Assert.Equal(2, await empty.InSiteAsync("lab", db => db.RoleBindings.CountAsync(b => b.Provider == "settings")));
        }
        finally { await DropAsync(old); }
    }

    /// <summary>The migration runs as the owner of the tables and no superuser, as docs/operations/database.md sets it up: the site policy holds for it too.</summary>
    [Fact]
    public async Task Code_reviews_of_the_last_version_get_their_project_in_every_site()
    {
        var name = await OldDatabaseAsync();
        var owner = name + "_owner";
        async Task<object?> AskAsync(string sql, string database = "postgres")
        {
            await using var conn = new NpgsqlConnection(In(database));
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            return await cmd.ExecuteScalarAsync();
        }
        try
        {
            await MigrateToAsync(In(name), "ServerCertificates");
            await AskAsync($$"""
                INSERT INTO "Sites" ("Id", "Code", "Name", "CreatedAt") VALUES ('00000000-0000-4000-8000-000000000002', 'plant', 'Plant network', now());
                INSERT INTO "CodeScans" ("Id", "SiteId", "Name", "FileName", "UploadedBy", "UploadedByName", "UploadedAt", "FilesRead", "FilesSkipped", "CommentLines", "LanguagesJson", "SkippedJson", "Classical", "Hybrid", "PostQuantum", "Symmetric", "Hash", "Unknown", "Keys", "RuleSetVersion", "RegistryVersion") VALUES
                    ('00000000-0000-4000-8000-000000000011', '00000000-0000-4000-8000-000000000001', ' Example Payroll', 'a.zip', 'demo:all', 'Lab administrator', now(), 1, 0, 0, '[]', '[]', 1, 0, 0, 0, 0, 0, 0, 'x', 'x'),
                    ('00000000-0000-4000-8000-000000000012', '00000000-0000-4000-8000-000000000002', 'EXAMPLE CLOCK', 'b.zip', 'demo:all', 'Lab administrator', now(), 1, 0, 0, '[]', '[]', 0, 0, 0, 0, 0, 0, 0, 'x', 'x');
                INSERT INTO "CodeScanFindings" ("Id", "SiteId", "CodeScanId", "Number", "Path", "Line", "RuleId", "Function") VALUES (gen_random_uuid(), '00000000-0000-4000-8000-000000000001', '00000000-0000-4000-8000-000000000011', 1, 'a.java', 1, 'x', 'hardCodedKey');
                CREATE ROLE {{owner}};
                ALTER SCHEMA public OWNER TO {{owner}};
                DO $$ DECLARE t text; BEGIN
                    FOR t IN SELECT tablename FROM pg_tables WHERE schemaname = 'public' LOOP EXECUTE format('ALTER TABLE public.%I OWNER TO {{owner}}', t); END LOOP;
                END $$;
                """, name);
            await MigrateToAsync(new NpgsqlConnectionStringBuilder(In(name)) { Options = "-c role=" + owner }.ConnectionString, null);

            Assert.Equal("example clock|upload|[]\nexample payroll|upload|[]", await AskAsync("SELECT string_agg(\"NameKey\" || '|' || \"Source\" || '|' || \"LibrariesJson\", E'\\n' ORDER BY \"NameKey\") FROM \"CodeScans\"", name));
            Assert.Equal(owner, await AskAsync("SELECT tableowner::text FROM pg_tables WHERE tablename = 'CodeHosts'", name));
            Assert.Equal(true, await AskAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = '\"CodeScans\"'::regclass", name));

            // A replica of the last version goes on saving reviews: its statement names none of the new columns.
            await AskAsync("""
                INSERT INTO "CodeScans" ("Id", "SiteId", "Name", "FileName", "UploadedBy", "UploadedByName", "UploadedAt", "FilesRead", "FilesSkipped", "CommentLines", "LanguagesJson", "SkippedJson", "Classical", "Hybrid", "PostQuantum", "Symmetric", "Hash", "Unknown", "Keys", "RuleSetVersion", "RegistryVersion") VALUES
                    ('00000000-0000-4000-8000-000000000013', '00000000-0000-4000-8000-000000000001', 'EXAMPLE Payroll ', 'c.zip', 'demo:all', 'Lab administrator', now(), 1, 0, 0, '[]', '[]', 1, 0, 0, 0, 0, 0, 0, 'x', 'x');
                """, name);
            Assert.Equal(2L, await AskAsync("SELECT count(*) FROM \"CodeScans\" WHERE \"NameKey\" = 'example payroll' AND \"Source\" = 'upload'", name));
        }
        finally
        {
            await DropAsync(name);
            await AskAsync($"DROP ROLE IF EXISTS {owner}");
        }
    }

    [Fact]
    public async Task A_replica_of_the_last_version_goes_on_working_and_the_way_back_is_safe()
    {
        var name = await OldDatabaseAsync();
        try
        {
            await MigrateToAsync(In(name), null);
            await using var conn = new NpgsqlConnection(In(name));
            await conn.OpenAsync();
            async Task<object?> AskAsync(string sql) { await using var cmd = new NpgsqlCommand(sql, conn); return await cmd.ExecuteScalarAsync(); }
            // Its statements: they know no provider. A role of another provider must not reach them.
            await AskAsync("INSERT INTO \"RoleBindings\" (\"Id\", \"SiteId\", \"SubjectKind\", \"Subject\", \"Role\", \"EvidenceEntitlement\", \"ExportEntitlement\", \"ApprovalEntitlement\", \"CreatedAt\") SELECT gen_random_uuid(), \"Id\", 'user', 'new-1', 'auditor', false, false, false, now() FROM \"Sites\"");
            await AskAsync("INSERT INTO \"RoleBindings\" (\"Id\", \"SiteId\", \"Provider\", \"SubjectKind\", \"Subject\", \"Role\", \"EvidenceEntitlement\", \"ExportEntitlement\", \"ApprovalEntitlement\", \"CreatedAt\") SELECT gen_random_uuid(), \"Id\", 'corp', 'group', 'staff', 'auditor', false, false, false, now() FROM \"Sites\"");
            Assert.Equal(1L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'new-1', '{}')"));
            Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'x', '{staff}')"));
            Assert.Equal(1L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'x', '{staff}', 'corp')"));

            await conn.CloseAsync();
            await MigrateToAsync(In(name), "Initial");
            await conn.OpenAsync();
            Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'x', '{staff}')"));
            Assert.Equal(1L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('group', 'cove-admins', '{}')"));
            Assert.Equal(DBNull.Value, await AskAsync("SELECT to_regclass('public.\"Accounts\"')::text"));
            await conn.CloseAsync();
            await MigrateToAsync(In(name), null);
        }
        finally { await DropAsync(name); }
    }
}
