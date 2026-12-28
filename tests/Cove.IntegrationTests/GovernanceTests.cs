using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The audit trail, the role assignments and the role rules, as each demo role sees them.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class GovernanceTests(CoveFixture fx)
{
    private const string Audit = "/api/v1/audit-events";

    private static List<JsonElement> Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private async Task AddAsync(string? siteCode, params AuditEvent[] events)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var id = siteCode is null ? (Guid?)null : await db.Sites.Where(s => s.Code == siteCode).Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "test", "system");
        foreach (var e in events) e.SiteId = id;
        db.AuditEvents.AddRange(events);
        await db.SaveChangesAsync();
    }

    private static AuditEvent Event(string actor, string action, DateTimeOffset at, string? details = null, string kind = "user") =>
        new() { Actor = actor, ActorKind = kind, Action = action, ResourceKind = "test", ResourceId = "t", At = at, DetailsJson = details };

    [Theory]
    [InlineData("demo:audit.west", 200)]
    [InlineData("demo:admin", 200)]
    [InlineData("demo:ana.west", 403)]
    [InlineData("demo:exec.west", 403)]
    [InlineData("demo:owner.west", 403)]
    [InlineData("demo:steward.west", 403)]
    [InlineData("demo:review.west", 403)]
    [InlineData("demo:ops", 403)]
    [InlineData("demo:helpdesk.west", 403)]
    public async Task Only_auditors_and_administrators_read_the_trail_and_the_accounts(string user, int expected)
    {
        var client = await fx.SignInAsync(user);
        Assert.Equal(expected, await client.StatusAsync("west", Audit));
        Assert.Equal(expected, await client.StatusAsync("west", "/api/v1/access/people"));
        Assert.Equal(user == "demo:helpdesk.west" ? 403 : 200, await client.StatusAsync("west", "/api/v1/access/roles"));
    }

    [Fact]
    public async Task Machines_and_strangers_read_none_of_it()
    {
        foreach (var path in new[] { Audit, "/api/v1/access/people", "/api/v1/access/roles" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await fx.MachineClient("west-lab-agent").Http.GetAsync(path)).StatusCode);
            Assert.Equal(401, await fx.AnonymousClient().StatusAsync(null, path));
        }
    }

    [Fact]
    public async Task A_site_never_shows_the_events_or_accounts_of_another()
    {
        var at = new DateTimeOffset(2031, 5, 1, 0, 0, 0, TimeSpan.Zero);
        await AddAsync("west", Event("demo:ana.west", "evidence.read", at));
        await AddAsync("east", Event("demo:eli.east", "evidence.read", at), Event("east-only-person", "evidence.read", at));
        await AddAsync(null, Event("demo:eli.east", "session.other", at));
        const string day = Audit + "?from=2031-05-01T00:00:00Z&to=2031-05-02T00:00:00Z";

        var auditor = await fx.SignInAsync("demo:audit.west");
        Assert.Equal("demo:ana.west", Assert.Single(Items(await auditor.GetAsync(null, day))).GetProperty("actor").GetString());
        Assert.Equal(403, await auditor.StatusAsync("east", day));
        Assert.Equal(403, await auditor.StatusAsync("east", "/api/v1/access/people"));
        Assert.Empty(Items(await auditor.GetAsync(null, day + "&who=eli")));

        // The same administrator sees each site by itself.
        var admin = await fx.SignInAsync("demo:admin");
        Assert.Equal(["demo:eli.east", "east-only-person"], Items(await admin.GetAsync("east", day)).Select(e => e.GetProperty("actor").GetString()).Order());
        Assert.Single(Items(await admin.GetAsync("west", day)));

        var west = await auditor.GetAsync(null, "/api/v1/access/people");
        Assert.DoesNotContain(Items(west), a => a.GetProperty("subject").GetString() is "demo:eli.east" or "east-agent");
        Assert.DoesNotContain("east-only-person", west.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("east-only-person", (await admin.GetAsync("east", "/api/v1/access/people")).GetProperty("unlisted").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_trail_is_newest_first_filtered_and_paged_without_gaps()
    {
        var at = new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero);
        // Three share an instant, so the page break has to fall between equal times.
        await AddAsync("west", Event("demo:ana.west", "evidence.read", at), Event("demo:ana.west", "report.downloaded", at), Event("demo:review.west", "exception.approved", at),
            Event("demo:ana.west", "bom.exported", at.AddHours(1)), Event("worker:import", "import.published", at.AddHours(2), kind: "system"));
        const string day = Audit + "?from=2031-06-01T00:00:00Z&to=2031-06-02T00:00:00Z";
        var auditor = await fx.SignInAsync("demo:audit.west");

        var seen = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await auditor.GetAsync(null, day + "&limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            seen.AddRange(Items(page));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null && seen.Count < 20);
        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Select(e => e.GetProperty("id").GetGuid()).Distinct().Count());
        Assert.Equal(seen.Select(e => e.GetProperty("at").GetDateTimeOffset()).OrderDescending(), seen.Select(e => e.GetProperty("at").GetDateTimeOffset()));
        Assert.Equal("COVE", seen[0].GetProperty("actorName").GetString());
        Assert.Equal("Ana Reyes", seen[1].GetProperty("actorName").GetString());

        async Task<IEnumerable<string?>> Actions(string filter) => Items(await auditor.GetAsync(null, day + filter)).Select(e => e.GetProperty("action").GetString()).Order();
        Assert.Equal(["bom.exported", "report.downloaded"], await Actions("&kind=exports"));
        Assert.Equal(["exception.approved"], await Actions("&who=riley"));
        Assert.Equal(["import.published"], await Actions("&who=cove"));
        Assert.Equal(["evidence.read"], await Actions("&who=ana&kind=evidence"));

        var next = (await auditor.GetAsync(null, day + "&limit=2")).GetProperty("nextCursor").GetString()!;
        var admin = await fx.SignInAsync("demo:admin");
        Assert.Equal(422, await admin.StatusAsync("east", day + "&limit=2&cursor=" + Uri.EscapeDataString(next)));
        Assert.Equal(422, await auditor.StatusAsync(null, day + "&kind=exports&cursor=" + Uri.EscapeDataString(next)));
        Assert.Equal(422, await auditor.StatusAsync(null, Audit + "?kind=everything"));
        Assert.Equal(422, await auditor.StatusAsync(null, Audit + "?from=2031-06-02T00:00:00Z&to=2031-06-01T00:00:00Z"));
    }

    [Fact]
    public async Task The_filter_for_exports_finds_every_kind_of_download()
    {
        var at = new DateTimeOffset(2031, 6, 11, 0, 0, 0, TimeSpan.Zero);
        string[] downloads = ["bom.exported", "cbom.exported", "codeScan.exported", "events.exported", "plan.exported", "report.downloaded", "traffic.exported", "where.exported"];
        await AddAsync("west", [.. downloads.Append("codeScan.uploaded").Append("supplier.followUpSet").Select((action, i) => Event("demo:ana.west", action, at.AddMinutes(i)))]);
        var auditor = await fx.SignInAsync("demo:audit.west");
        async Task<IEnumerable<string?>> Actions(string kind) => Items(await auditor.GetAsync(null, $"{Audit}?from=2031-06-11T00:00:00Z&to=2031-06-12T00:00:00Z&kind={kind}")).Select(e => e.GetProperty("action").GetString()).Order(StringComparer.Ordinal);
        Assert.Equal(downloads, await Actions("exports"));
        Assert.Equal(["supplier.followUpSet"], await Actions("planning"));
    }

    [Fact]
    public async Task Only_allowlisted_details_leave_the_server()
    {
        var at = new DateTimeOffset(2031, 7, 1, 0, 0, 0, TimeSpan.Zero);
        await AddAsync("west",
            Event("demo:ops", "connector.updated", at, """{"source":"west-cmdb","paused":true,"token":"s3cr3t-value","password":"s3cr3t-value","target":"s3cr3t-value","kind":{"token":"s3cr3t-value"}}"""),
            Event("demo:ops", "connector.updated", at, "s3cr3t-value is not JSON"));
        var page = await (await fx.SignInAsync("demo:audit.west")).GetAsync(null, Audit + "?from=2031-07-01T00:00:00Z&to=2031-07-02T00:00:00Z");
        Assert.DoesNotContain("s3cr3t-value", page.GetRawText(), StringComparison.Ordinal);
        var details = Items(page).SelectMany(e => e.GetProperty("details").EnumerateArray()).ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("value").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["source"] = "west-cmdb", ["paused"] = "true" }, details);
    }

    [Fact]
    public async Task Imports_are_named_the_way_people_know_them()
    {
        var auditor = await fx.SignInAsync("demo:audit.west");
        var published = Items(await auditor.GetAsync(null, Audit + "?kind=sources&limit=200&to=2030-01-01T00:00:00Z")).First(e => e.GetProperty("action").GetString() == "import.published");
        Assert.Matches("^imp-[0-9]{6} from West ", published.GetProperty("resourceName").GetString()!);
    }

    [Fact]
    public async Task People_shows_roles_entitlements_and_the_last_sign_in()
    {
        await fx.SignInAsync("demo:ana.west");
        var admin = await fx.SignInAsync("demo:admin");
        var people = await admin.GetAsync("west", "/api/v1/access/people");
        Assert.True(people.GetProperty("signInsRecorded").GetBoolean());
        var ana = Items(people).Single(a => a.GetProperty("subject").GetString() == "demo:ana.west");
        Assert.Equal("Ana Reyes", ana.GetProperty("displayName").GetString());
        Assert.Equal(Roles.Analyst, Assert.Single(ana.GetProperty("roles").EnumerateArray()).GetString());
        Assert.True(ana.GetProperty("entitlements").GetProperty("export").GetBoolean());
        Assert.False(ana.GetProperty("entitlements").GetProperty("approval").GetBoolean());
        Assert.True(ana.GetProperty("lastSignInAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddHours(-1));
        var agent = Items(people).Single(a => a.GetProperty("subject").GetString() == "west-lab-agent");
        Assert.Equal("West lab observations (synthetic)", agent.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, agent.GetProperty("lastSignInAt").ValueKind);
    }

    [Fact]
    public async Task The_rules_shown_are_the_rules_enforced()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var rules = await ops.GetAsync("west", "/api/v1/access/roles");
        var shown = rules.GetProperty("permissions").EnumerateArray().ToList();
        foreach (var permission in shown)
        {
            var code = permission.GetProperty("code").GetString()!;
            Assert.NotEqual(code, permission.GetProperty("text").GetString()); // every permission is put into words
            var holders = permission.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToHashSet();
            foreach (var role in rules.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!))
                Assert.Equal(Permissions.Allows(code, [role]), holders.Contains(role));
        }

        // The routes that add sources and divers test the role by name, so the map's entry for them is checked here.
        Assert.Equal([Roles.PlatformAdministrator], shown.Single(p => p.GetProperty("code").GetString() == Permissions.CreateConnectors).GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        var admin = await fx.SignInAsync("demo:admin");
        foreach (var path in new[] { "/api/v1/connectors", "/api/v1/divers" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Post, "west", path, JsonContent.Create(new { }))).StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, (await admin.SendAsync(HttpMethod.Post, "west", path, JsonContent.Create(new { }))).StatusCode);
        }
    }

    [Fact]
    public async Task Withheld_detail_is_flagged_as_hidden()
    {
        var exec = await fx.SignInAsync("demo:exec.west");
        var ana = await fx.SignInAsync("demo:ana.west");
        foreach (var path in new[] { "/api/v1/coverage?", "/api/v1/capability?" })
        {
            Assert.True((await exec.GetAsync(null, path + CoveFixture.Window)).GetProperty("detailHidden").GetBoolean());
            Assert.False((await ana.GetAsync(null, path + CoveFixture.Window)).GetProperty("detailHidden").GetBoolean());
        }
        // How long data stays exposed is part of the plan. A role that may not read the plan is refused.
        Assert.True((await exec.GetAsync("west", "/api/v1/exposure")).GetProperty("detailHidden").GetBoolean());
        Assert.False((await ana.GetAsync("west", "/api/v1/exposure")).GetProperty("detailHidden").GetBoolean());
        foreach (var account in new[] { "demo:ops", "demo:helpdesk.west" })
            Assert.Equal(403, await (await fx.SignInAsync(account)).StatusAsync("west", "/api/v1/exposure"));
    }

    [Fact]
    public async Task The_exposure_answer_for_an_executive_holds_no_data_set_path_or_machine_name()
    {
        var (ops, ana, exec) = (await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:exec.west"));
        await ops.ImportFileAsync("west", "west-facts", System.IO.Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json"));
        const string Machine = "gw-payroll-01";
        // The sample states data lifetimes for systems only. One for a machine is named after that machine.
        var added = await InWestAsync(async db =>
        {
            var fact = new EvidenceFact { NativeKey = "it-machine-lifetime", FactKind = FactKinds.DataLifetime, SubjectType = FactSubjects.Asset, SubjectKey = Machine, AssetId = await db.Assets.Where(a => a.Name == Machine && a.RetiredAt == null).Select(a => a.Id).FirstAsync(), AttributesJson = """{"dataSet":"Session cache"}""", EvidenceState = EvidenceState.Declared, SourceInstanceId = await db.SourceInstances.Where(s => s.Code == "west-facts").Select(s => s.Id).SingleAsync(), FirstKnownAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.Add(fact);
            await db.SaveChangesAsync();
            return fact.Id;
        });
        try
        {
            // Without escapes, which would hide an arrow in a path from the search.
            static string Raw(JsonElement answer) => JsonSerializer.Serialize(answer, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var (full, shown) = (Raw(await ana.GetAsync("west", "/api/v1/exposure")), Raw(await exec.GetAsync("west", "/api/v1/exposure")));
            Assert.Contains("\"Payroll\"", shown, StringComparison.Ordinal);
            Assert.All(["Payroll ledger", "Staff records", "Session cache", "Clients → gateway", "Staff → HR portal", Machine], hidden =>
            {
                Assert.Contains(hidden, full, StringComparison.Ordinal);
                Assert.DoesNotContain(hidden, shown, StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            await InWestAsync(db => db.EvidenceFacts.Where(f => f.Id == added).ExecuteDeleteAsync());
        }
    }

    private async Task<T> InWestAsync<T>(Func<CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).SingleAsync(), "test", "user");
        return await work(db);
    }

    [Fact]
    public async Task Connections_are_read_by_operators_and_administrators_only()
    {
        string[] paths = ["/api/v1/connectors", "/api/v1/connectors/adapters", "/api/v1/connectors/status", "/api/v1/connectors/health", "/api/v1/divers", "/api/v1/divers/kinds"];
        foreach (var account in new[] { "demo:ops", "demo:admin" })
        {
            var open = await fx.SignInAsync(account);
            foreach (var path in paths) Assert.Equal(200, await open.StatusAsync("west", path));
        }
        // The owner's decision of 2026-12-25: every other role, the auditor included, is refused.
        foreach (var account in new[] { "demo:ana.west", "demo:exec.west", "demo:owner.west", "demo:steward.west", "demo:review.west", "demo:audit.west" })
        {
            var closed = await fx.SignInAsync(account);
            foreach (var path in paths) Assert.Equal(403, await closed.StatusAsync("west", path));
        }
    }

    [Fact]
    public async Task The_help_desk_opens_home_systems_and_certificates_and_nothing_else()
    {
        var desk = await fx.SignInAsync("demo:helpdesk.west");
        foreach (var path in new[] { "/api/v1/me", "/api/v1/readiness?" + CoveFixture.Window, "/api/v1/capability?" + CoveFixture.Window, "/api/v1/certificates", "/api/v1/certificate-alerts" })
            Assert.Equal(200, await desk.StatusAsync("west", path));
        foreach (var path in new[]
        {
            "/api/v1/services", "/api/v1/observations?" + CoveFixture.Window, "/api/v1/coverage", "/api/v1/assets", "/api/v1/findings", "/api/v1/policies", "/api/v1/milestones", "/api/v1/boms",
            "/api/v1/connectors", "/api/v1/divers", "/api/v1/connectors/status", "/api/v1/imports", "/api/v1/reports", "/api/v1/snapshots", "/api/v1/access/people", "/api/v1/audit-events", "/api/v1/assistant",
        })
            Assert.Equal(403, await desk.StatusAsync("west", path));
        Assert.Equal(403, await desk.StatusAsync("east", "/api/v1/readiness"));
        foreach (var path in new[] { "/api/v1/certificate-alerts", "/api/v1/imports/preview", "/api/v1/connectors", "/api/v1/divers", "/api/v1/reports", "/api/v1/policies", "/api/v1/milestones" })
            Assert.Equal(HttpStatusCode.Forbidden, (await desk.SendAsync(HttpMethod.Post, "west", path, JsonContent.Create(new { }))).StatusCode);
        // What stands behind a result stays with the roles that may open single records.
        Assert.True((await desk.GetAsync("west", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("detailHidden").GetBoolean());
    }

    [Theory]
    [InlineData("demo:exec.west", "/api/v1/certificates", "This needs the role analyst, service owner, data steward, reviewer, auditor or help desk.")]
    [InlineData("demo:ana.west", "/api/v1/audit-events", "This needs the role platform administrator or auditor.")]
    public async Task A_refusal_names_the_roles_that_are_needed(string user, string path, string expected)
    {
        var response = await (await fx.SignInAsync(user)).SendAsync(HttpMethod.Get, "west", path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
    }

    /// <summary>Resolves access the way a request does: for a sample account, or for someone with a token from the provider in the settings file.</summary>
    private async Task<Access?> ResolveAsync(CoveOptions options, string subject, params string[] groups)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject), .. groups.Select(g => new Claim("groups", g))], AccessResolver.IsDemo(subject) ? AccountSessions.DemoType : "AuthenticationTypes.Federation"));
        return (await new AccessResolver(db, options, scope.ServiceProvider.GetRequiredService<AccountSessions>()).ResolveAsync(user, null, CancellationToken.None)).Access;
    }

    private static readonly CoveOptions Production = new() { Environment = "Production", Identity = new() { Authority = "https://login.example.test" } };

    [Fact]
    public async Task Demo_accounts_open_nothing_where_the_demo_sign_in_is_off()
    {
        Assert.NotNull(await ResolveAsync(fx.Options, Commands.FullAccessDemoUser));
        // The assignments of a demo database are still there; without the demo sign-in they are worth nothing.
        Assert.Null(await ResolveAsync(Production, Commands.FullAccessDemoUser));
        Assert.Null(await ResolveAsync(Production, "DEMO:admin"));
        Assert.Equal(78, await Commands.SeedDemoAsync(fx.Factory.Services, Production, CancellationToken.None));
        var forced = new CoveOptions { Environment = "Production", Demo = new() { SignInEnabled = true, SampleDataEnabled = true } };
        Assert.Equal(78, await Commands.SeedDemoAsync(fx.Factory.Services, forced, CancellationToken.None));
        // The sign-in without the sample data is not enough either: that is what an installation without sample data was in 0.2.0.
        Assert.Null(await ResolveAsync(new() { Environment = "Demo", Demo = new() { SignInEnabled = true } }, Commands.FullAccessDemoUser));
    }

    [Fact]
    public async Task Grant_lets_the_first_real_person_in()
    {
        Task<int> Grant(params string[] args) => GrantCommand.RunAsync(fx.Factory.Services, ["grant", .. args], CancellationToken.None);
        const string group = "cove-admins";
        try
        {
            Assert.Null(await ResolveAsync(Production, "person-1", group));

            // Refused, and nothing is written.
            Assert.Equal(64, await Grant("--site", "hq", "--group", group, "--role", Roles.PlatformAdministrator)); // no such site
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--group", group, "--role", "superuser"));
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--group", group, "--role", Roles.Machine));
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--group", group));
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--group", group, "--user", "person-1", "--role", Roles.Auditor));
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--user", "demo:all", "--role", Roles.Auditor));
            Assert.Equal(64, await Grant("--site", "hq", "--site-name", "Head office", "--group", group, "--role", Roles.Auditor, "--admin"));
            Assert.Null(await ResolveAsync(Production, "person-1", group));

            Assert.Equal(0, await Grant("--site", "hq", "--site-name", "Head office", "--group", group, "--role", Roles.PlatformAdministrator));
            var access = await ResolveAsync(Production, "person-1", group);
            Assert.Equal(("hq", "Head office"), (access!.ActiveSite.Code, access.ActiveSite.Name));
            Assert.Equal([Roles.PlatformAdministrator], access.Roles);
            Assert.False(access.Approval);
            Assert.Null(await ResolveAsync(Production, "person-2", "another-group"));
            Assert.Null(await ResolveAsync(Production, group)); // a group's assignment is not a person's

            // Again: nothing new, then one entitlement more.
            Assert.Equal(0, await Grant("--site", "hq", "--group", group, "--role", Roles.PlatformAdministrator));
            Assert.Equal(0, await Grant("--site", "hq", "--group", group, "--role", Roles.PlatformAdministrator, "--approval"));
            Assert.True((await ResolveAsync(Production, "person-1", group))!.Approval);

            Assert.Equal(0, await Grant("--remove", "--site", "hq", "--group", group, "--role", Roles.PlatformAdministrator));
            Assert.Null(await ResolveAsync(Production, "person-1", group));
            Assert.Equal(64, await Grant("--remove", "--site", "hq", "--group", group, "--role", Roles.PlatformAdministrator));

            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var id = await db.Sites.Where(s => s.Code == "hq").Select(s => s.Id).SingleAsync();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "test", "system");
            var events = await db.AuditEvents.Where(e => e.SiteId == id).ToListAsync();
            Assert.Equal(["role.changed", "role.granted", "role.removed", "site.created"], events.Select(e => e.Action).Order(StringComparer.Ordinal));
            Assert.Equal("platformAdministrator for group cove-admins", events.Single(e => e.Action == "role.granted").ResourceId);
        }
        finally
        {
            // Other tests share this database and count its sites.
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            if (await db.Sites.FirstOrDefaultAsync(s => s.Code == "hq") is { } hq)
            {
                scope.ServiceProvider.GetRequiredService<SiteContext>().Set(hq.Id, "test", "system");
                await db.RoleBindings.Where(b => b.Subject == group).ExecuteDeleteAsync();
                Assert.Equal(1, await db.CoverageRequirements.ExecuteDeleteAsync());
                await db.Sites.Where(s => s.Id == hq.Id).ExecuteDeleteAsync();
            }
        }
    }
}
