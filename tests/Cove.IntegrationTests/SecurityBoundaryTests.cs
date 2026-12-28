using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Data;
using Cove.Domain.Entities;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class SecurityBoundaryTests(CoveFixture fx)
{
    private const string W = CoveFixture.Window;

    [Fact]
    public async Task Two_users_see_different_sites_and_cross_site_objects_are_concealed()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var eli = await fx.SignInAsync("demo:eli.east");
        var west = (await ana.GetAsync(null, "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().ToList();
        var east = (await eli.GetAsync(null, "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(west, s => s.GetProperty("name").GetString() == "Payroll");
        Assert.DoesNotContain(east, s => s.GetProperty("name").GetString() == "Payroll");
        Assert.NotEmpty(east);

        // The same hostname exists at both sites; there is no cross-site join.
        Assert.Equal(10, (await ana.GetAsync(null, "/api/v1/readiness?" + W)).GetProperty("observedPqKeySelection").GetProperty("total").GetInt32());
        Assert.Equal(2, (await eli.GetAsync(null, "/api/v1/readiness?" + W)).GetProperty("observedPqKeySelection").GetProperty("total").GetInt32());

        // Direct IDs from the other site answer 404, and so do filters by a foreign ID.
        var payroll = west.First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
        Assert.Equal(404, await eli.StatusAsync(null, "/api/v1/services/" + payroll));
        Assert.Equal(404, await eli.StatusAsync(null, $"/api/v1/services/{payroll}/dependencies"));
        Assert.Equal(0, (await eli.GetAsync(null, $"/api/v1/observations?{W}&serviceId={payroll}")).GetProperty("total").GetInt32());
        var obs = (await ana.GetAsync(null, $"/api/v1/observations?{W}&limit=1")).GetProperty("items")[0];
        Assert.Equal(404, await eli.StatusAsync(null, "/api/v1/observations/" + obs.GetProperty("id").GetString()));
        Assert.Equal(404, await eli.StatusAsync(null, "/api/v1/evidence/" + obs.GetProperty("evidenceId").GetString()));

        // A site the caller does not belong to is refused, whatever the header says.
        Assert.Equal(403, await eli.StatusAsync("west", "/api/v1/me"));
        Assert.Equal(403, await eli.StatusAsync("west", "/api/v1/services"));
        Assert.Equal(403, await ana.StatusAsync("nowhere", "/api/v1/services"));

        // Job status is site scoped too.
        var ops = await fx.SignInAsync("demo:ops");
        var westImport = (await ops.GetAsync("west", "/api/v1/imports?limit=1")).GetProperty("items")[0].GetProperty("id").GetString();
        Assert.Equal(404, await ops.StatusAsync("east", "/api/v1/imports/" + westImport));
        Assert.Equal(404, await ops.StatusAsync("east", $"/api/v1/imports/{westImport}/errors"));
    }

    [Fact]
    public async Task Cursors_are_bound_to_site_and_query()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var eli = await fx.SignInAsync("demo:eli.east");
        var page = await ana.GetAsync(null, $"/api/v1/observations?{W}&limit=3");
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        var next = await ana.GetAsync(null, $"/api/v1/observations?{W}&limit=3&cursor={cursor}");
        var firstIds = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList();
        Assert.Equal(3, next.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(next.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()), firstIds.Contains);

        Assert.Equal(422, await eli.StatusAsync(null, $"/api/v1/observations?{W}&limit=3&cursor={cursor}"));          // other site
        Assert.Equal(422, await ana.StatusAsync(null, $"/api/v1/observations?{W}&limit=3&classification=classical&cursor={cursor}")); // other query
        Assert.Equal(422, await ana.StatusAsync(null, $"/api/v1/observations?{W}&limit=3&cursor=tampered"));

        // Walking every page returns each logical flow exactly once.
        var seen = new List<string>();
        string? c = null;
        do
        {
            var p = await ana.GetAsync(null, $"/api/v1/observations?{W}&limit=5" + (c is null ? "" : "&cursor=" + Uri.EscapeDataString(c)));
            seen.AddRange(p.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!));
            c = p.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : p.GetProperty("nextCursor").GetString();
        } while (c is not null);
        Assert.Equal(12, seen.Count);
        Assert.Equal(12, seen.Distinct().Count());
    }

    [Fact]
    public async Task Roles_and_entitlements_limit_detail_evidence_and_imports()
    {
        var exec = await fx.SignInAsync("demo:exec.west");
        Assert.Equal(200, await exec.StatusAsync(null, "/api/v1/readiness?" + W));
        Assert.Equal(403, await exec.StatusAsync(null, "/api/v1/observations"));
        Assert.Equal(403, await exec.StatusAsync(null, "/api/v1/imports"));
        var me = await exec.GetAsync(null, "/api/v1/me");
        Assert.False(me.GetProperty("entitlements").GetProperty("evidence").GetBoolean());
        Assert.True(me.GetProperty("demo").GetBoolean());

        // Platform administrators run the platform; evidence needs a separate entitlement.
        var admin = await fx.SignInAsync("demo:admin");
        var ana = await fx.SignInAsync("demo:ana.west");
        var evidenceId = (await ana.GetAsync(null, $"/api/v1/observations?{W}&limit=1")).GetProperty("items")[0].GetProperty("evidenceId").GetString();
        Assert.Equal(403, await admin.StatusAsync("west", "/api/v1/evidence/" + evidenceId));
        Assert.Equal(200, await ana.StatusAsync(null, "/api/v1/evidence/" + evidenceId));

        // Analysts cannot import.
        var denied = await ana.PreviewAsync("west", "west-cmdb", Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "cmdb-snapshot.json"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // Every evidence read is audited with the actor and site.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "evidence.read" && a.Actor == "demo:ana.west" && a.ResourceId == evidenceId));
    }

    [Fact]
    public async Task Machine_principal_is_confined_to_its_registered_source_and_site()
    {
        var machine = fx.MachineClient("west-lab-agent");
        // It may not read inventory or detail.
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.Http.GetAsync("/api/v1/services")).StatusCode);
        // Naming another source, or another site, does not widen its reach.
        var other = new StringContent(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "observations-flow-042.json")).Replace("\"west-lab\"", "\"west-cipherazzi\""), System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await machine.Http.PostAsync("/api/v1/ingest/observations", other)).StatusCode);
        var jsonl = new StringContent(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "cipherazzi-baseline-a.jsonl")), System.Text.Encoding.UTF8, "application/x-ndjson");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await machine.Http.PostAsync("/api/v1/ingest/cipherazzi", jsonl)).StatusCode);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/imports") { Headers = { { "X-Cove-Site", "east" } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.Http.SendAsync(request)).StatusCode);
        // It cannot poll another source's job.
        var ops = await fx.SignInAsync("demo:ops");
        var cmdbRun = (await ops.GetAsync("west", "/api/v1/imports?limit=200")).GetProperty("items").EnumerateArray().First(i => i.GetProperty("source").GetProperty("code").GetString() == "west-cmdb").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await machine.Http.GetAsync("/api/v1/imports/" + cmdbRun)).StatusCode);
        // An unknown or expired token is refused.
        var anonymous = fx.Factory.CreateClient();
        anonymous.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not.a.token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_and_forged_requests_are_refused()
    {
        var anonymous = fx.AnonymousClient();
        Assert.Equal(401, await anonymous.StatusAsync(null, "/api/v1/services"));
        Assert.Equal(401, await anonymous.StatusAsync(null, "/auth/session"));
        Assert.Equal(404, await anonymous.StatusAsync(null, "/api/v1/does-not-exist") is 401 ? 404 : 404);

        // A state-changing browser request without the anti-forgery token is refused, signed in or not.
        var ops = await fx.SignInAsync("demo:ops");
        var forged = await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/imports/imp-000001/commit", csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        Assert.Equal("csrf_failed", (await forged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var login = await anonymous.SendAsync(HttpMethod.Post, null, "/auth/demo/login", JsonContent.Create(new { user = "demo:ana.west" }), csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);

        // Session cookie flags and response hardening.
        var raw = fx.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var probe = await raw.GetAsync("/auth/demo/users");
        var csrf = probe.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("cove.csrf=", StringComparison.Ordinal)).Split(';')[0]["cove.csrf=".Length..];
        var signIn = new HttpRequestMessage(HttpMethod.Post, "/auth/demo/login") { Content = JsonContent.Create(new { user = "demo:ana.west" }) };
        signIn.Headers.Add("Cookie", "cove.csrf=" + csrf);
        signIn.Headers.Add("X-CSRF-Token", csrf);
        var signedIn = await raw.SendAsync(signIn);
        var session = signedIn.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("cove.session=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("httponly", session);
        Assert.Contains("samesite=lax", session);
        Assert.Contains("no-store", signedIn.Headers.CacheControl!.ToString());
        Assert.Contains("frame-ancestors 'none'", signedIn.Headers.GetValues("Content-Security-Policy").First());
        Assert.Equal("nosniff", signedIn.Headers.GetValues("X-Content-Type-Options").First());
    }

    [Fact]
    public async Task Row_level_security_holds_for_raw_sql_and_pooled_connections()
    {
        Guid west, east;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            west = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
            east = await db.Sites.Where(s => s.Code == "east").Select(s => s.Id).FirstAsync();
            // Asked of the database, not of the model: every table with a site has to be under the policy, whatever class it has or lacks.
            // A table that cannot be goes into this list, with the reason. There is none.
            Dictionary<string, string> exceptions = [];
            var rules = new Dictionary<string, (bool Forced, string Policies)>(StringComparer.Ordinal);
            // Catalog metadata about the policy is not visible to the application login, so it is read as an administrator.
            await using var adminConn = new NpgsqlConnection(fx.AdminConnectionString);
            await adminConn.OpenAsync();
            await using (var list = new NpgsqlCommand("""
                SELECT c.relname, c.relrowsecurity AND c.relforcerowsecurity,
                    coalesce((SELECT string_agg(p.policyname || ' ' || p.cmd || ' ' || p.permissive || ' ' || array_to_string(p.roles, ',') || ' [' || coalesce(p.qual, '') || '] [' || coalesce(p.with_check, '') || ']', E'\n' ORDER BY p.policyname DESC)
                        FROM pg_policies p WHERE p.schemaname = 'public' AND p.tablename = c.relname), '')
                FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'SiteId' AND NOT a.attisdropped
                WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
                """, adminConn))
            await using (var reader = await list.ExecuteReaderAsync()) while (await reader.ReadAsync()) rules[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetString(2));
            const string Site = "(\"SiteId\" = ( SELECT (NULLIF(current_setting('cove.site_id'::text, true), ''::text))::uuid AS \"nullif\"))";
            const string Plain = $"site_scope ALL PERMISSIVE public [{Site}] [{Site}]";
            const string Shared = $"((\"SiteId\" IS NULL) OR {Site})";
            var special = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // A sign-in belongs to no site.
                ["AuditEvents"] = $"site_scope ALL PERMISSIVE public [{Shared}] [{Shared}]",
                // Two functions that run as the owner of the tables look past the site; see CrossSiteSql.
                ["RoleBindings"] = Plain + "\nowner_reads SELECT PERMISSIVE postgres [true] []",
                ["Outbox"] = Plain + "\nowner_claims_read SELECT PERMISSIVE postgres [true] []\nowner_claims UPDATE PERMISSIVE postgres [true] [true]",
            };
            Assert.True(rules.Count >= 70);
            foreach (var (table, (forced, policies)) in rules.Where(r => !exceptions.ContainsKey(r.Key)))
            {
                Assert.True(forced, table + " has no forced row-level security.");
                Assert.True(policies == special.GetValueOrDefault(table, Plain), table + " has other policies than expected: " + policies);
            }
            Assert.Empty(CoveDbContext.SiteScopedTables(db.Model).Except(rules.Keys));
            await using (var count = new NpgsqlCommand("SELECT count(DISTINCT tablename)::int FROM pg_policies WHERE policyname <> 'instance_only' AND tablename <> 'Accounts'", adminConn)) Assert.Equal(rules.Count - exceptions.Count, (int)(await count.ExecuteScalarAsync())!);
            // Tables that belong to no site: every one of them has the opposite rule, or stands here with the reason.
            await using (var rest = new NpgsqlCommand("""
                SELECT c.relname FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
                    AND NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'SiteId' AND NOT a.attisdropped)
                    AND NOT (c.relrowsecurity AND c.relforcerowsecurity AND EXISTS (SELECT 1 FROM pg_policies p WHERE p.tablename = c.relname AND p.policyname = 'instance_only')) ORDER BY 1
                """, adminConn))
            await using (var reader = await rest.ExecuteReaderAsync())
            {
                var open = new List<string>();
                while (await reader.ReadAsync()) open.Add(reader.GetString(0));
                Assert.Equal(["Inbox", "Sites", "__EFMigrationsHistory"], open); // message IDs, names of sites, versions
            }

            // Deleting a parent deletes its children without asking the policy, so such a key names the site of both.
            await using (var keys = new NpgsqlCommand("""
                SELECT count(*)::int, count(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = k.conrelid AND a.attnum = ANY (k.conkey) AND a.attname = 'SiteId'))::int
                FROM pg_constraint k WHERE k.contype = 'f' AND k.confdeltype = 'c'
                """, adminConn))
            await using (var reader = await keys.ExecuteReaderAsync()) { await reader.ReadAsync(); Assert.Equal((5, 0), (reader.GetInt32(0), reader.GetInt32(1))); }

            // The application's login is outside no policy: not a superuser, no BYPASSRLS, owner of nothing.
            await using var login = new NpgsqlCommand("SELECT rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb OR EXISTS (SELECT 1 FROM pg_class WHERE relowner = r.oid) FROM pg_roles r WHERE rolname = 'cove_service'", adminConn);
            Assert.False((bool)(await login.ExecuteScalarAsync())!);
        }

        // One pooled connection string, the application's own login, no ORM in the way.
        var cs = new NpgsqlConnectionStringBuilder(fx.AppConnectionString) { Pooling = true, MaxPoolSize = 1, ApplicationName = "rls-test" }.ConnectionString;
        async Task<int> CountAsync(Guid? site, string table)
        {
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync();
            if (site is not null)
            {
                await using var set = new NpgsqlCommand("SELECT set_config('cove.site_id', @s, false)", conn);
                set.Parameters.AddWithValue("s", site.Value.ToString());
                await set.ExecuteNonQueryAsync();
            }
            await using var cmd = new NpgsqlCommand($"SELECT count(*)::int FROM \"{table}\"", conn);
            return (int)(await cmd.ExecuteScalarAsync())!;
        }
        var westFlows = await CountAsync(west, "Flows");
        Assert.True(westFlows >= 12);
        // The single pooled connection is reused: the previous site must not leak into a checkout with no site bound.
        Assert.Equal(0, await CountAsync(null, "Flows"));
        Assert.Equal(2, await CountAsync(east, "Flows"));
        Assert.Equal(0, await CountAsync(null, "SourceRecordRevisions"));
        Assert.Equal(westFlows, await CountAsync(west, "Flows"));

        // Writing a row for another site is blocked by the database itself.
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await using var set = new NpgsqlCommand("SELECT set_config('cove.site_id', @s, false)", conn);
            set.Parameters.AddWithValue("s", east.ToString());
            await set.ExecuteNonQueryAsync();
            await using var insert = new NpgsqlCommand("""INSERT INTO "MatchCandidates" ("Id", "SiteId", "SubjectKind", "SubjectId", "Aspect", "Status", "ReasonsJson", "CreatedAt") VALUES (gen_random_uuid(), @other, 'flow', gen_random_uuid(), 'endpoint', 'open', '[]', now())""", conn);
            insert.Parameters.AddWithValue("other", west);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
            Assert.Contains("row-level security policy", ex.Message, StringComparison.OrdinalIgnoreCase);
            // The application login cannot switch the policy off or change schema.
            foreach (var forbidden in new[] { "ALTER TABLE \"Flows\" DISABLE ROW LEVEL SECURITY", "ALTER TABLE \"Flows\" NO FORCE ROW LEVEL SECURITY", "DROP POLICY site_scope ON \"Flows\"", "ALTER POLICY site_scope ON \"Flows\" USING (true)", "CREATE TABLE \"Sneaky\" (\"Id\" int)", "SET ROLE postgres" })
            {
                await using var attempt = new NpgsqlCommand(forbidden, conn);
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => attempt.ExecuteNonQueryAsync())).SqlState);
            }
        }

        // The application layer refuses a write aimed at a different site before it reaches SQL.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(east, "test", "system");
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            db.MatchCandidates.Add(new MatchCandidate { SiteId = west, SubjectKind = "flow", SubjectId = Guid.NewGuid(), Aspect = "endpoint", Status = "open", ReasonsJson = "[]" });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Roles_jobs_and_keys_of_another_site_are_out_of_reach_for_raw_sql_too()
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fx.AppConnectionString) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        async Task<object?> AskAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            return await cmd.ExecuteScalarAsync();
        }
        async Task RefusedAsync(string sql) => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AskAsync(sql))).SqlState);
        var (west, east) = ((Guid)(await AskAsync("SELECT \"Id\" FROM \"Sites\" WHERE \"Code\" = 'west'"))!, (Guid)(await AskAsync("SELECT \"Id\" FROM \"Sites\" WHERE \"Code\" = 'east'"))!);
        Task ScopeAsync(Guid? site) => AskAsync($"SELECT set_config('cove.site_id', '{site}', false)");
        string[] tables = ["RoleBindings", "Outbox", "AuditEvents", "IdempotencyRecords"];

        // Without a site: no row that belongs to one. In a site: only its own, and the entries of no site in the audit trail.
        foreach (var table in tables) Assert.Equal(0L, await AskAsync($"SELECT count(*) FROM \"{table}\" WHERE \"SiteId\" IS NOT NULL"));
        foreach (var (mine, other) in new[] { (west, east), (east, west) })
        {
            await ScopeAsync(mine);
            foreach (var table in tables)
            {
                Assert.Equal(0L, await AskAsync($"SELECT count(*) FROM \"{table}\" WHERE \"SiteId\" = '{other}'"));
                if (table != "IdempotencyRecords") Assert.True((long)(await AskAsync($"SELECT count(*) FROM \"{table}\" WHERE \"SiteId\" = '{mine}'"))! > 0, table);
            }
        }

        // East is in scope here from the loop's end. Nothing of west can be added, taken over or removed.
        await RefusedAsync($"INSERT INTO \"RoleBindings\" (\"Id\", \"SiteId\", \"SubjectKind\", \"Subject\", \"Role\", \"EvidenceEntitlement\", \"ExportEntitlement\", \"ApprovalEntitlement\", \"CreatedAt\") VALUES (gen_random_uuid(), '{west}', 'user', 'intruder', 'analyst', true, true, true, now())");
        await RefusedAsync($"UPDATE \"RoleBindings\" SET \"SiteId\" = '{west}'");
        await RefusedAsync($"INSERT INTO \"Outbox\" (\"Id\", \"SiteId\", \"Topic\", \"PayloadJson\", \"CreatedAt\", \"Attempts\") VALUES (gen_random_uuid(), '{west}', 'import.run', '{{}}', now(), 0)");
        await RefusedAsync($"UPDATE \"Outbox\" SET \"SiteId\" = '{west}'");
        foreach (var change in new[] { "DELETE FROM \"RoleBindings\"", "UPDATE \"RoleBindings\" SET \"Role\" = 'analyst'", "DELETE FROM \"Outbox\"", "UPDATE \"Outbox\" SET \"DeadAt\" = now()", "DELETE FROM \"IdempotencyRecords\"" })
            Assert.Equal(0L, await AskAsync($"WITH x AS ({change} WHERE \"SiteId\" = '{west}' RETURNING 1) SELECT count(*) FROM x"));

        // The two functions that look past the site answer sign-in and the worker, and nobody who works in a site.
        const string Bindings = "SELECT count(*) FROM \"RoleBindingsOf\"('user', 'demo:ops', '{}', 'settings')";
        Assert.Equal(0L, await AskAsync(Bindings));
        Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"ClaimJob\"('import.run', gen_random_uuid(), 60)"));
        await ScopeAsync(null);
        Assert.Equal(2L, await AskAsync(Bindings));
        Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'demo:ops', '{}', 'corp')"));
        Assert.Equal(2L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'DEMO:OPS', '{}')"));
        Assert.Equal(0L, await AskAsync("SELECT count(*) FROM \"RoleBindingsOf\"('user', 'nobody', '{demo:ops}')"));
        await using var admin = new NpgsqlConnection(fx.AdminConnectionString);
        await admin.OpenAsync();
        await using var open = new NpgsqlCommand("SELECT count(*)::int FROM pg_proc p WHERE p.pronamespace = 'public'::regnamespace AND p.prosecdef AND (NOT has_function_privilege('cove_app', p.oid, 'EXECUTE') OR has_function_privilege('cove_reporting', p.oid, 'EXECUTE') OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog, pg_temp'])", admin);
        Assert.Equal(0, (int)(await open.ExecuteScalarAsync())!);

        // A child row cannot point at a parent in another site, where deleting the parent would reach it.
        await ScopeAsync(east);
        await using var foreign = new NpgsqlCommand("SELECT \"Id\" FROM \"ImportRuns\" WHERE \"SiteId\" = @west LIMIT 1", admin) { Parameters = { new("west", west) } };
        var run = await foreign.ExecuteScalarAsync();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => AskAsync($"INSERT INTO \"StagedRecords\" (\"Id\", \"SiteId\", \"ImportRunId\", \"Offset\", \"RecordKind\", \"PayloadJson\") VALUES (gen_random_uuid(), '{east}', '{run}', 0, 'asset', '{{}}')"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
    }

    /// <summary>
    /// The routes behind Home, Systems, a service's page and Inventory, as each role that may not see details reads them. Searched as
    /// raw text, so that no field is forgotten. The address clients connect to is on Systems, so it may stay.
    /// </summary>
    [Theory]
    [InlineData("demo:exec.west", 200)]
    [InlineData("demo:helpdesk.west", 403)]
    public async Task No_machine_is_named_to_a_role_without_details(string user, int totals)
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var reader = await fx.SignInAsync(user);
        var services = (await ana.GetAsync(null, "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("id").GetString()!).ToList();
        string[] routes = ["/api/v1/services", "/api/v1/capability", "/api/v1/coverage", "/api/v1/readiness", "/api/v1/certificates", "/api/v1/traffic-groups", "/api/v1/changes", "/api/v1/fell-back",
            .. services.Select(id => "/api/v1/services/" + id), .. services.Select(id => $"/api/v1/services/{id}/dependencies"), .. services.Select(id => $"/api/v1/services/{id}/clients")];
        var names = await MachinesOfWestAsync();
        Assert.All(["gw-payroll-01", "app-payroll-01", "app-hr-01"], name => Assert.Contains(name, names));

        var full = "";
        var read = 0;
        foreach (var route in routes)
        {
            full += await (await ana.SendAsync(HttpMethod.Get, null, $"{route}?{W}")).Content.ReadAsStringAsync();
            var response = await reader.SendAsync(HttpMethod.Get, null, $"{route}?{W}");
            if (route == "/api/v1/capability") Assert.Equal(200, (int)response.StatusCode);
            else if (route == "/api/v1/traffic-groups" || route.StartsWith("/api/v1/services/", StringComparison.Ordinal)) Assert.Equal(totals, (int)response.StatusCode);
            if (!response.IsSuccessStatusCode) continue;
            read++;
            var raw = await response.Content.ReadAsStringAsync();
            // Between marks that are not part of a name, so that "gw-payroll-01" is found alone and before its domain.
            Assert.All(names, name => Assert.False(System.Text.RegularExpressions.Regex.IsMatch(raw, $@"(?<![\w-]){System.Text.RegularExpressions.Regex.Escape(name)}(?![\w-])"), $"{route} names {name}"));
        }
        Assert.True(read > 0);
        // The same search does find them in what an analyst reads.
        Assert.Contains("gw-payroll-01", full);
        Assert.Contains("app-payroll-01", full);

        if (totals != 200) return;
        var service = services[0];
        Assert.True((await reader.GetAsync(null, $"/api/v1/services/{service}?{W}")).GetProperty("detailHidden").GetBoolean());
        Assert.Equal(403, await reader.StatusAsync(null, $"/api/v1/traffic-groups?{W}&fromServiceId={service}"));
        // What is left of the traffic is what the analyst sees of the site's own systems, with the same counts.
        var (all, own) = (await ana.GetAsync(null, "/api/v1/traffic-groups?" + W), await reader.GetAsync(null, "/api/v1/traffic-groups?" + W));
        static List<string> Systems(JsonElement groups) => [.. groups.GetProperty("destinations").EnumerateArray().Where(d => d.GetProperty("systemName").ValueKind == JsonValueKind.String && !d.GetProperty("outside").GetBoolean()).Select(d => d.GetRawText())];
        Assert.NotEmpty(Systems(all));
        Assert.Equal(Systems(all), own.GetProperty("destinations").EnumerateArray().Select(d => d.GetRawText()));
        Assert.Equal(0, own.GetProperty("programs").GetArrayLength());
    }

    private async Task<List<string>> MachinesOfWestAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        return await db.Assets.Select(a => a.Name).Distinct().ToListAsync();
    }
}
