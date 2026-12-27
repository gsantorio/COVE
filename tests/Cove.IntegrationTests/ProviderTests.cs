using System.Net;
using System.Net.Http.Headers;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Sign-in through providers that are set up while COVE runs, and through the one in the settings file, and what their groups give.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ProviderTests(CoveFixture fx)
{
    private const string Providers = "/api/v1/instance/providers";

    private static Dictionary<string, object?> Form(string code, string? secret = null, bool enabled = true, string? issuer = null) => new()
    {
        ["code"] = code,
        ["name"] = "Provider " + code,
        ["preset"] = "other",
        ["issuer"] = issuer ?? FakeProviders.Issuer(code),
        ["clientId"] = FakeProviders.ClientId,
        ["clientSecret"] = secret,
        ["scopes"] = new[] { "openid", "profile" },
        ["groupsClaim"] = "groups",
        ["nameClaim"] = "name",
        ["emailClaim"] = "email",
        ["enabled"] = enabled,
    };

    private static object Mapping(string group, string role = Roles.Auditor, string site = "head-office") => new { group, site, role, entitlements = new { evidence = true, export = false, approval = false } };

    [Fact]
    public async Task A_provider_works_at_once_on_every_replica_and_its_groups_give_roles()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        var other = cove.StartHost();
        cove.Idp.Confidential.Add("corp");
        Assert.Equal(HttpStatusCode.NotFound, (await cove.Open(other).SendAsync(HttpMethod.Get, "/auth/login/corp")).StatusCode);
        var made = await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp", FakeProviders.Secret));
        Assert.Equal(("https://cove.example.test/auth/callback/corp", true), (made.GetProperty("redirectAddress").GetString(), made.GetProperty("secretSet").GetBoolean()));
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        Assert.Equal("mapping_exists", await root.RefusedAsync(409, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff")));

        var pia = cove.Open(other);
        Assert.Equal("corp", (await pia.GetAsync("/auth/options")).GetProperty("providers")[0].GetProperty("code").GetString());
        Assert.Equal("/", await pia.ThroughAsync(cove.Idp, "corp", "pia", "staff", "others"));
        var me = await pia.GetAsync("/auth/session");
        Assert.Equal(("corp:pia", "Person pia", "corp"), (me.GetProperty("subject").GetString(), me.GetProperty("displayName").GetString(), me.GetProperty("account").GetProperty("provider").GetProperty("code").GetString()));
        Assert.Equal([Roles.Auditor], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.True(me.GetProperty("entitlements").GetProperty("evidence").GetBoolean());
        var profile = await pia.GetAsync("/api/v1/profile");
        Assert.Equal("person@example.test", profile.GetProperty("email").GetString());
        Assert.Equal("staff", profile.GetProperty("sites")[0].GetProperty("groups")[0].GetString());
        Assert.Equal("provider_account", await pia.RefusedAsync(409, HttpMethod.Put, "/api/v1/profile", new { displayName = "Someone Else" }));
        Assert.Equal("provider_account", await pia.RefusedAsync(409, HttpMethod.Post, "/api/v1/profile/password", new { present = "", password = Installation.Password }));

        // A mapping that goes takes the role with it at the next click; a group that goes, at the next sign-in.
        var id = (await root.GetAsync(Providers + "/corp/mappings")).GetProperty("items")[0].GetProperty("id").GetGuid();
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Providers}/corp/mappings/{id}");
        Assert.Equal("no_role", (await pia.GetAsync("/api/v1/me", 403)).GetProperty("code").GetString());
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        await pia.GetAsync("/api/v1/me");
        Assert.Equal("/", await cove.Open().ThroughAsync(cove.Idp, "corp", "pia"));
        await pia.GetAsync("/api/v1/me", 403);

        // Disabled in COVE: out at once, and the provider's word does not bring them back.
        var account = (await root.GetAsync("/api/v1/instance/accounts?kind=external")).GetProperty("items")[0];
        await root.ExpectAsync(200, HttpMethod.Patch, "/api/v1/instance/accounts/" + account.GetProperty("id").GetGuid(), new { disabled = true });
        await pia.GetAsync("/api/v1/profile", 401);
        Assert.Equal("/?signin=disabled", await cove.Open().ThroughAsync(cove.Idp, "corp", "pia", "staff"));

        // Switched off: no button, no sign-in, no session. On both replicas.
        var quin = cove.Open();
        await quin.ThroughAsync(cove.Idp, "corp", "quin", "staff");
        var off = Form("corp", enabled: false);
        off.Remove("clientSecret");
        Assert.True((await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", off)).GetProperty("secretSet").GetBoolean()); // left out, so kept
        await quin.GetAsync("/api/v1/me", 401);
        Assert.Equal("/?signin=disabled", await cove.Open(other).ThroughAsync(cove.Idp, "corp", "quin"));
        Assert.Equal(0, (await quin.GetAsync("/auth/options")).GetProperty("providers").GetArrayLength());
    }

    [Fact]
    public async Task What_a_group_gives_never_becomes_the_accounts_own()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp"));
        // The group gives the evidence entitlement.
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/providers/corp/mappings", Mapping("staff"));
        var ana = cove.Open();
        Assert.Equal("/", await ana.ThroughAsync(cove.Idp, "corp", "ana", "staff"));
        var listed = (await root.GetAsync("/api/v1/instance/accounts?kind=external")).GetProperty("items")[0];
        Assert.Equal("{\"sites\":1,\"own\":[],\"fromGroups\":[\"auditor\"]}", listed.GetProperty("roleSummary").GetRawText());
        var address = $"/api/v1/instance/accounts/{listed.GetProperty("id").GetGuid()}";
        const string nothing = "{\"evidence\":false,\"export\":false,\"approval\":false}", evidence = "{\"evidence\":true,\"export\":false,\"approval\":false}";
        var site = (await root.GetAsync(address)).GetProperty("sites")[0];
        Assert.Equal((evidence, nothing), (site.GetProperty("entitlements").GetRawText(), site.GetProperty("ownEntitlements").GetRawText()));
        var group = Assert.Single(site.GetProperty("fromGroups").EnumerateArray().ToList());
        Assert.Equal(("staff", Roles.Auditor, evidence), (group.GetProperty("group").GetString(), group.GetProperty("role").GetString(), group.GetProperty("entitlements").GetRawText()));

        // What the console's form does: it starts from the account's own, adds a role, and saves.
        var saved = await root.ExpectAsync(200, HttpMethod.Put, address + "/sites/head-office", new { roles = site.GetProperty("own").EnumerateArray().Select(r => r.GetString()).Append(Roles.HelpDesk), entitlements = site.GetProperty("ownEntitlements") });
        site = saved.GetProperty("sites")[0];
        Assert.Equal((evidence, nothing), (site.GetProperty("entitlements").GetRawText(), site.GetProperty("ownEntitlements").GetRawText()));
        Assert.Equal("{\"sites\":1,\"own\":[\"helpDesk\"],\"fromGroups\":[\"auditor\"]}", saved.GetProperty("account").GetProperty("roleSummary").GetRawText());
        Assert.True((await ana.GetAsync("/api/v1/me")).GetProperty("entitlements").GetProperty("evidence").GetBoolean());

        // She leaves the group: at the next sign-in only the own role is left, and the entitlement is gone with the group.
        ana = cove.Open();
        Assert.Equal("/", await ana.ThroughAsync(cove.Idp, "corp", "ana"));
        var me = await ana.GetAsync("/api/v1/me");
        Assert.Equal([Roles.HelpDesk], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.False(me.GetProperty("entitlements").GetProperty("evidence").GetBoolean());
    }

    [Fact]
    public async Task Two_providers_do_not_mix_their_people_or_their_groups()
    {
        await using var cove = await Installation.StartAsync(fx, settingsProvider: true);
        var root = await cove.SetUpAsync();
        foreach (var code in new[] { "corp", "partner" }) await root.ExpectAsync(201, HttpMethod.Post, Providers, Form(code));
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("admins", Roles.PlatformAdministrator));

        var (corp, partner, own) = (cove.Open(), cove.Open(), cove.Open());
        await corp.ThroughAsync(cove.Idp, "corp", "sam", "admins");
        await partner.ThroughAsync(cove.Idp, "partner", "sam", "admins");
        await own.ThroughAsync(cove.Idp, "settings", "sam", "admins");
        await corp.GetAsync("/api/v1/me");
        await partner.GetAsync("/api/v1/me", 403);
        await own.GetAsync("/api/v1/me", 403);
        Assert.Equal(["corp:sam", "partner:sam", "sam"], await cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Kind == "external").Select(a => a.Subject).OrderBy(s => s).ToListAsync()));

        // A role given to one person does not reach the other of the same name, nor one that differs in letter case.
        var id = await cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Subject == "partner:sam").Select(a => a.Id).SingleAsync());
        await root.ExpectAsync(200, HttpMethod.Put, $"/api/v1/instance/accounts/{id}/sites/head-office", new { roles = new[] { Roles.HelpDesk }, entitlements = new { evidence = false, export = false, approval = false } });
        await partner.GetAsync("/api/v1/me");
        await own.GetAsync("/api/v1/me", 403);
        var shout = cove.Open();
        await shout.ThroughAsync(cove.Idp, "partner", "SAM");
        await shout.GetAsync("/api/v1/me", 403);

        // The settings provider keeps the bare names of 0.2.0, and may not borrow the ones that mean something in COVE.
        var rootSubject = (await root.GetAsync("/api/v1/profile")).GetProperty("subject").GetString()!;
        foreach (var stolen in new[] { rootSubject, "demo:all", "corp:sam", "ACCOUNT:x" }) Assert.Equal("/?signin=settings", await cove.Open().ThroughAsync(cove.Idp, "settings", stolen, "admins"));

        // An answer of one provider does not work at another one's address.
        var crossed = cove.Open();
        var start = await crossed.SendAsync(HttpMethod.Get, "/auth/login/partner");
        var (callback, form) = cove.Idp.Authorize(start.Headers.Location!, "sam", ["admins"]);
        var back = await crossed.Http.PostAsync(callback.ToString().Replace("/partner", "/corp", StringComparison.Ordinal), new FormUrlEncodedContent(form));
        Assert.Equal("/?signin=again", back.Headers.Location!.OriginalString);
        await crossed.GetAsync("/auth/session", 401);
        Assert.Equal(HttpStatusCode.NotFound, (await crossed.Http.PostAsync("/auth/callback/settings", new FormUrlEncodedContent(form))).StatusCode);
    }

    [Fact]
    public async Task A_forged_or_foreign_answer_opens_nothing()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp"));
        async Task<string> TryAsync(Action<Dictionary<string, object>>? spoil = null, bool forge = false)
        {
            (cove.Idp.Spoil, cove.Idp.Forge) = (spoil, forge);
            var browser = cove.Open();
            var end = await browser.ThroughAsync(cove.Idp, "corp", "eve");
            if (end != "/") await browser.GetAsync("/auth/session", 401);
            return end;
        }
        foreach (var (claim, value) in new (string, object)[] { ("iss", "https://evil.example.test"), ("aud", "someone-else"), ("nonce", "another"), ("exp", 1L) })
        {
            var end = await TryAsync(c => c[claim] = value);
            Assert.True(end.StartsWith("/?signin=", StringComparison.Ordinal), $"A token with another {claim} got as far as {end}.");
        }
        Assert.StartsWith("/?signin=", await TryAsync(forge: true), StringComparison.Ordinal);
        Assert.Equal("/", await TryAsync());

        // An answer that another browser asked for is no answer to this one.
        var (mine, theirs) = (cove.Open(), cove.Open());
        var (callback, form) = cove.Idp.Authorize((await theirs.SendAsync(HttpMethod.Get, "/auth/login/corp")).Headers.Location!, "eve", []);
        Assert.Equal("/?signin=again", (await mine.Http.PostAsync(callback, new FormUrlEncodedContent(form))).Headers.Location!.OriginalString);
        // Nor does COVE send anyone to another site afterwards.
        foreach (var to in new[] { "https://evil.example.test/", "//evil.example.test", "/\\evil.example.test", "/%09/evil.example.test" })
        {
            var browser = cove.Open();
            (callback, form) = cove.Idp.Authorize((await browser.SendAsync(HttpMethod.Get, "/auth/login/corp?returnUrl=" + (to.Contains('%') ? to : Uri.EscapeDataString(to)))).Headers.Location!, "eve", []);
            Assert.Equal("/", (await browser.Http.PostAsync(callback, new FormUrlEncodedContent(form))).Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task The_test_action_and_the_health_page_say_what_is_wrong()
    {
        await using var cove = await Installation.StartAsync(fx, settingsProvider: true);
        cove.Idp.Confidential.Add("corp");
        var root = await cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp", "not the secret"));
        async Task<(bool Ok, string Text)> TestAsync(string code) { var r = await root.ExpectAsync(200, HttpMethod.Post, $"{Providers}/{code}/test"); return (r.GetProperty("ok").GetBoolean(), r.GetRawText()); }
        var wrong = await TestAsync("corp");
        Assert.False(wrong.Ok);
        Assert.Contains("does not accept the client ID or the client secret", wrong.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("not the secret", wrong.Text, StringComparison.Ordinal);
        await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", Form("corp", FakeProviders.Secret));
        Assert.True((await TestAsync("corp")).Ok);
        Assert.True((await TestAsync("settings")).Ok);
        Assert.Equal("ok", (await root.GetAsync("/health/sign-in")).GetProperty("status").GetString());

        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("gone", issuer: "https://gone.idp.example.test"));
        cove.Idp.Down.Add("gone");
        var down = await TestAsync("gone");
        Assert.False(down.Ok);
        Assert.Contains("cannot be reached", down.Text, StringComparison.Ordinal);
        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("path", issuer: "https://path.idp.example.test/realms/none"));
        Assert.Contains("no sign-in settings", (await TestAsync("path")).Text, StringComparison.Ordinal);
        var health = await root.GetAsync("/health/sign-in", 503);
        Assert.Equal(["settings:ok", "corp:ok", "gone:failed", "path:failed"], health.GetProperty("providers").EnumerateArray().Select(p => p.GetProperty("code").GetString() + ":" + p.GetProperty("status").GetString()));
        Assert.Equal("/?signin=unreachable", await cove.Open().ThroughAsync(cove.Idp, "gone", "x"));
        Assert.Equal("/?signin=settings", await cove.Open().ThroughAsync(cove.Idp, "path", "x"));
        await root.RefusedAsync(404, HttpMethod.Post, Providers + "/nothing/test");
    }

    [Fact]
    public async Task Values_are_checked_and_a_code_or_an_address_cannot_be_taken_over()
    {
        await using var cove = await Installation.StartAsync(fx, settingsProvider: true);
        var root = await cove.SetUpAsync();
        async Task BadAsync(string code, string key, object? value) { var form = Form("corp"); form[key] = value; Assert.Equal(code, await root.RefusedAsync(422, HttpMethod.Post, Providers, form)); }
        foreach (var code in new[] { "settings", "cove", "demo", "account", "A", "x", "a/b", "../x", "a:b" }) await BadAsync("invalid_code", "code", code);
        foreach (var issuer in new[] { "http://idp.example.test", "idp", "https://user@idp.example.test", "https://idp.example.test?x=1", "https://idp.example.test/#x", "https://login.example.test/<tenant ID>/v2.0", "" }) await BadAsync("invalid_issuer", "issuer", issuer);
        await BadAsync("invalid_name", "name", " ");
        await BadAsync("invalid_client", "clientId", "");
        await BadAsync("invalid_scopes", "scopes", new[] { "two words" });
        await BadAsync("invalid_claim", "nameClaim", "");

        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp", FakeProviders.Secret));
        Assert.Equal("code_taken", await root.RefusedAsync(409, HttpMethod.Post, Providers, Form("corp")));
        // The secret is not sent to another address without being given again.
        var moved = Form("corp", issuer: FakeProviders.Issuer("elsewhere"));
        moved.Remove("clientSecret");
        Assert.Equal("secret_needed", await root.RefusedAsync(422, HttpMethod.Put, Providers + "/corp", moved));
        moved["clientSecret"] = "";
        Assert.False((await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", moved)).GetProperty("secretSet").GetBoolean());
        await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", Form("corp"));
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        var pia = cove.Open();
        await pia.ThroughAsync(cove.Idp, "corp", "pia", "staff");
        await pia.GetAsync("/api/v1/me");
        Assert.Equal("issuer_in_use", await root.RefusedAsync(409, HttpMethod.Put, Providers + "/corp", moved));

        // An instance administrator who came through a provider does not lose the right, or the account, to another one.
        var id = await cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Subject == "corp:pia").Select(a => a.Id).SingleAsync());
        await root.ExpectAsync(200, HttpMethod.Patch, "/api/v1/instance/accounts/" + id, new { instanceAdministrator = true });
        await cove.AddPersonAsync(root, "ines", instanceAdministrator: true);
        Assert.Equal("root_needed", await (await cove.SignInAsync("ines")).RefusedAsync(403, HttpMethod.Delete, Providers + "/corp"));
        Assert.Equal("own_account", await pia.RefusedAsync(409, HttpMethod.Delete, Providers + "/corp"));

        await root.ExpectAsync(204, HttpMethod.Delete, Providers + "/corp");
        await pia.GetAsync("/api/v1/profile", 401);
        Assert.Equal(0, await cove.InSiteAsync(null, db => db.Accounts.CountAsync(a => a.Provider == "corp")));
        Assert.Equal(0, await cove.InSiteAsync("head-office", db => db.RoleBindings.CountAsync(b => b.Provider == "corp")));
        Assert.Equal("code_taken", await root.RefusedAsync(409, HttpMethod.Post, Providers, Form("corp")));
        await root.GetAsync(Providers + "/corp/mappings", 404);
        // The one from the settings file is only shown.
        Assert.Equal("provider_from_settings", await root.RefusedAsync(409, HttpMethod.Put, Providers + "/settings", Form("settings")));
        Assert.Equal("provider_from_settings", await root.RefusedAsync(409, HttpMethod.Delete, Providers + "/settings"));
        Assert.Equal("https://cove.example.test/auth/callback", (await root.GetAsync(Providers)).GetProperty("items")[0].GetProperty("redirectAddress").GetString());
    }

    [Fact]
    public async Task The_settings_provider_works_without_a_root_account_as_in_the_last_version()
    {
        await using var cove = await Installation.StartAsync(fx, settingsProvider: true);
        Assert.Equal("required", (await cove.Open().GetAsync("/auth/options")).GetProperty("setup").GetString());
        Task<(int Exit, string Out, string Error)> Grant(params string[] args) => Installation.CommandAsync(() => GrantCommand.RunAsync(cove.Factory.Services, ["grant", "--site", "hq", .. args], default));
        Assert.Equal(0, (await Grant("--site-name", "Head office", "--group", "cove-admins", "--role", Roles.PlatformAdministrator)).Exit);
        Assert.Equal("offered", (await cove.Open().GetAsync("/auth/options")).GetProperty("setup").GetString());

        var ada = cove.Open();
        Assert.Equal("/", await ada.ThroughAsync(cove.Idp, "settings", "ada", "cove-admins"));
        Assert.Equal([Roles.PlatformAdministrator], (await ada.GetAsync("/api/v1/me")).GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal("ada", (await ada.GetAsync("/api/v1/me")).GetProperty("subject").GetString());
        await ada.GetAsync("/api/v1/instance/accounts", 403);

        // A bearer token from the same provider still works, for a program and for a person; not in the name of a COVE account, and not for someone disabled.
        async Task<HttpStatusCode> BearerAsync(Dictionary<string, object> claims, string path = "/api/v1/me")
        {
            var http = cove.Factory.CreateClient(new() { HandleCookies = false, BaseAddress = new Uri("https://cove.example.test") });
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cove.Idp.BearerFor("settings", claims));
            return (await http.GetAsync(path)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await BearerAsync(new() { ["sub"] = "script", ["groups"] = new[] { "cove-admins" } }));
        Assert.Equal(HttpStatusCode.Forbidden, await BearerAsync(new() { ["sub"] = "script" }));

        // The root account can be made later. The site and everybody's roles stay.
        var code = (await cove.SetupCodeAsync()).Out.Trim();
        var root = cove.Open();
        await root.ExpectAsync(200, HttpMethod.Post, "/auth/setup", new { code, username = "rowan.root", displayName = "Rowan Root", password = Installation.Password });
        Assert.Equal("hq", (await root.GetAsync("/auth/session")).GetProperty("activeSite").GetProperty("code").GetString());
        await ada.GetAsync("/api/v1/me");
        var subject = (await root.GetAsync("/api/v1/profile")).GetProperty("subject").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, await BearerAsync(new() { ["sub"] = subject, ["cove_account"] = "x", ["groups"] = new[] { "cove-admins" } }));
        Assert.Equal(HttpStatusCode.Forbidden, await BearerAsync(new() { ["sub"] = "ada", ["groups"] = new[] { "cove-admins" } }, "/api/v1/instance/accounts"));
        Assert.Equal(HttpStatusCode.Forbidden, await BearerAsync(new() { ["sub"] = "ada", ["groups"] = new[] { "cove-admins" } }, "/api/v1/profile"));
        var id = await cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Subject == "ada").Select(a => a.Id).SingleAsync());
        await root.ExpectAsync(200, HttpMethod.Patch, "/api/v1/instance/accounts/" + id, new { disabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, await BearerAsync(new() { ["sub"] = "ada", ["groups"] = new[] { "cove-admins" } }));

        // grant for a provider of the console.
        Assert.Equal(64, (await Grant("--provider", "corp", "--user", "pia", "--role", Roles.Auditor)).Exit);
        await root.ExpectAsync(201, HttpMethod.Post, Providers, Form("corp"));
        Assert.Equal(0, (await Grant("--provider", "corp", "--user", "pia", "--role", Roles.Auditor)).Exit);
        var pia = cove.Open();
        await pia.ThroughAsync(cove.Idp, "corp", "pia");
        await pia.GetAsync("/api/v1/me");
        var people = (await root.GetAsync("/api/v1/access/people")).GetProperty("items").EnumerateArray().Single(p => p.GetProperty("subject").GetString() == "corp:pia");
        Assert.Equal("Provider corp", people.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Someone_disabled_gets_no_more_reports()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        var id = await cove.AddPersonAsync(root, "ana");
        await root.ExpectAsync(200, HttpMethod.Put, $"/api/v1/instance/accounts/{id}/sites/head-office", new { roles = new[] { Roles.Analyst }, entitlements = new { evidence = true, export = true, approval = false } });
        var ana = await cove.SignInAsync("ana");
        await ana.ExpectAsync(202, HttpMethod.Post, "/api/v1/reports", new { kind = "executiveReadiness", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" });
        await root.ExpectAsync(200, HttpMethod.Patch, "/api/v1/instance/accounts/" + id, new { disabled = true });
        var (site, job) = await cove.InSiteAsync("head-office", async db => (await db.Sites.Select(s => s.Id).SingleAsync(), await db.ReportJobs.Select(j => j.Id).SingleAsync()));
        await using var scope = fx.Factory.Services.CreateAsyncScope(); // the worker's services, on this installation's database
        var context = new SiteContext();
        context.Set(site, "test", "system");
        var builder = new DbContextOptionsBuilder<CoveDbContext>();
        builder.UseCovePostgres(ConnectionStrings.Build(cove.Options.Database)).AddInterceptors(new SiteSessionInterceptor(context));
        await using var db = new CoveDbContext(builder.Options, context);
        var worker = ActivatorUtilities.CreateInstance<Cove.Reporting.ReportJobProcessor>(scope.ServiceProvider, db, context);
        await worker.ProcessAsync(job, default);
        var stopped = await db.ReportJobs.AsNoTracking().SingleAsync(j => j.Id == job);
        Assert.Equal(("failed", "authorization_changed"), (stopped.Status, stopped.FailureCode));
        Assert.True((await db.AccountNames.SingleAsync(a => a.Id == id)).Disabled); // the account is still there
    }
}
