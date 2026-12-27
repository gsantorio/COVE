using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>What someone who means harm, or two things at the same moment, must not be able to do to sign-in, accounts and providers.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class SignInSafetyTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Accounts = "/api/v1/instance/accounts", Providers = "/api/v1/instance/providers", Policy = "/api/v1/instance/sign-in-policy";
    private Installation _cove = null!;

    public async Task InitializeAsync() => _cove = await Installation.StartAsync(fx, settingsProvider: true);
    public async Task DisposeAsync() => await _cove.DisposeAsync();

    private static Dictionary<string, object?> Form(string code) => new()
    {
        ["code"] = code,
        ["name"] = "Provider " + code,
        ["preset"] = "other",
        ["issuer"] = FakeProviders.Issuer(code),
        ["clientId"] = FakeProviders.ClientId,
        ["scopes"] = new[] { "openid", "profile" },
        ["groupsClaim"] = "groups",
        ["nameClaim"] = "name",
        ["emailClaim"] = "email",
        ["enabled"] = true,
    };

    private static Dictionary<string, object?> With(Dictionary<string, object?> form, string key, object? value) { form[key] = value; return form; }
    private static object Mapping(string group, string role = Roles.Auditor) => new { group, site = "head-office", role, entitlements = new { evidence = true, export = true, approval = false } };
    private Task<Guid> IdAsync(string subject) => _cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Subject == subject).Select(a => a.Id).SingleAsync());

    private async Task<Browser> SetUpWithAsync(params string[] providers)
    {
        var root = await _cove.SetUpAsync();
        foreach (var code in providers) await root.ExpectAsync(201, HttpMethod.Post, Providers, Form(code));
        return root;
    }

    private async Task<HttpStatusCode> TryAsync(string username, string password) => (await _cove.Open().SendAsync(HttpMethod.Post, "/auth/password", new { username, password })).StatusCode;

    private static byte[] Decode(string base32)
    {
        var bits = string.Concat(base32.Select(c => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2))];
    }

    private string CodeOf(byte[] secret) => Totp.Code(secret, Totp.Step(_cove.Time.GetUtcNow()));

    private async Task<(byte[] Secret, string[] Recovery)> TwoStepAsync(Browser person)
    {
        var secret = Decode((await person.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step", new { password = Installation.Password })).GetProperty("secret").GetString()!);
        var codes = await person.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step/confirm", new { code = CodeOf(secret) });
        _cove.Time.Ahead += TimeSpan.FromSeconds(90);
        return (secret, [.. codes.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!)]);
    }

    /// <summary>The worker's view of a site: the service login, with that site in scope.</summary>
    private async Task<T> AsWorkerAsync<T>(Func<CoveDbContext, SiteContext, IServiceProvider, Task<T>> work)
    {
        var site = await _cove.InSiteAsync(null, db => db.Sites.Select(s => s.Id).SingleAsync());
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var context = new SiteContext();
        context.Set(site, "test", "system");
        var builder = new DbContextOptionsBuilder<CoveDbContext>();
        builder.UseCovePostgres(ConnectionStrings.Build(_cove.Options.Database)).AddInterceptors(new SiteSessionInterceptor(context));
        await using var db = new CoveDbContext(builder.Options, context);
        return await work(db, context, scope.ServiceProvider);
    }

    [Fact]
    public async Task Look_alikes_of_a_username_do_not_get_tries_of_their_own()
    {
        var root = await _cove.SetUpAsync();
        var id = await _cove.AddPersonAsync(root, "ana");
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.UnprocessableEntity, await TryAsync("ana", "a wrong password"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryAsync("ANA ", Installation.Password));
        foreach (var name in new[] { "ana\u200b", "a\u00adna", "\u200dana", "\uff41na", "\u24d0na", "an\u0001a" })
            Assert.True(HttpStatusCode.OK != await TryAsync(name, Installation.Password), string.Concat(name.Select(c => ((int)c).ToString("x4", null))) + " got in.");
        Assert.NotEqual(JsonValueKind.Null, (await root.GetAsync($"{Accounts}/{id}")).GetProperty("account").GetProperty("waitingUntil").ValueKind);
    }

    [Fact]
    public async Task An_administrators_reset_wins_over_a_password_change_at_the_same_moment()
    {
        var root = await _cove.SetUpAsync();
        var id = await _cove.AddPersonAsync(root, "ana");
        await using var scope = _cove.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var (account, secret) = (await db.Accounts.SingleAsync(a => a.Id == id), await db.AccountSecrets.SingleAsync(s => s.AccountId == id));
        var temporary = (await root.ExpectAsync(200, HttpMethod.Post, $"{Accounts}/{id}/reset-password")).GetProperty("temporaryPassword").GetString()!;
        (secret.PasswordHash, secret.TemporaryUntil, account.SessionStamp) = (Passwords.Hash("the intruder's password"), null, Guid.NewGuid());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal("newPassword", await _cove.Open().PasswordAsync("ana", temporary));
    }

    [Fact]
    public async Task Strangers_cannot_keep_someone_out_who_has_a_temporary_password_or_a_known_browser()
    {
        var root = await _cove.SetUpAsync();
        var id = await _cove.AddPersonAsync(root, "ana");
        async Task GuessAsync() { for (var i = 0; i < 6; i++) await TryAsync("ana", "a wrong password"); }
        await GuessAsync();
        var temporary = (await root.ExpectAsync(200, HttpMethod.Post, $"{Accounts}/{id}/reset-password")).GetProperty("temporaryPassword").GetString()!;
        await GuessAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryAsync("ana", "a wrong password"));
        var ana = _cove.Open();
        Assert.Equal("newPassword", await ana.PasswordAsync("ana", temporary));
        await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/new", new { password = Installation.Password });

        // Someone who knows the password and not the code closes the second step. Her own browser has a count of its own there too.
        var (secret, _) = await TwoStepAsync(ana);
        var stranger = _cove.Open();
        Assert.Equal("twoStep", await stranger.PasswordAsync("ana", Installation.Password));
        for (var i = 0; i < 5; i++) await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { recoveryCode = "not one of them" });
        await stranger.RefusedAsync(429, HttpMethod.Post, "/auth/password/two-step", new { code = CodeOf(secret) });
        await ana.ExpectAsync(204, HttpMethod.Post, "/auth/logout");
        ana = new Browser(ana.Http);
        Assert.Equal("twoStep", await ana.PasswordAsync("ana", Installation.Password));
        await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step", new { code = CodeOf(secret) });
    }

    [Fact]
    public async Task Large_bodies_are_refused_before_they_are_read()
    {
        var root = await SetUpWithAsync("corp");
        var large = new string('x', 1 << 20);
        foreach (var path in new[] { "/auth/password", "/AUTH/password/", "/auth/setup", "/auth/password/new", "/api/v1/profile/password", Accounts, Providers })
            Assert.Equal("payload_too_large", await root.RefusedAsync(413, HttpMethod.Post, path, new StringContent($$"""{ "username": "ana", "password": "{{large}}" }""", Encoding.UTF8, "application/json")));
        foreach (var path in new[] { "/auth/callback", "/auth/callback/corp" })
        {
            var back = await _cove.Open().Http.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string> { ["state"] = large + large }));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, back.StatusCode);
        }
    }

    [Fact]
    public async Task A_group_that_only_looks_like_a_mapped_one_gives_nothing()
    {
        var root = await SetUpWithAsync("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/settings/mappings", Mapping("staff"));
        async Task<bool> GetsInAsync(string provider, string sub, string group)
        {
            var one = _cove.Open();
            Assert.Equal("/", await one.ThroughAsync(_cove.Idp, provider, sub, group));
            return (await one.SendAsync(HttpMethod.Get, "/api/v1/me")).StatusCode == HttpStatusCode.OK;
        }
        Assert.True(await GetsInAsync("corp", "a", "staff"));
        Assert.True(await GetsInAsync("settings", "a", "staff"));
        Assert.True(await GetsInAsync("settings", "b", "STAFF")); // 0.2.0 did not mind letter case either
        var wrong = new List<string>();
        foreach (var (provider, group) in new[] { ("corp", "STAFF"), ("corp", "STAFF\u200b"), ("corp", "staff\u200b"), ("corp", "\uff53taff"), ("settings", "STAFF\u200b"), ("settings", "\uff53taff") })
            if (await GetsInAsync(provider, "x" + wrong.Count + Guid.NewGuid().ToString("N"), group)) wrong.Add(provider + " " + string.Concat(group.Select(c => ((int)c).ToString("x4", null))));
        Assert.Empty(wrong);
        // Two groups whose names differ in letter case are two groups there, so each can have its mapping.
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("Staff"));
    }

    [Fact]
    public async Task A_copied_session_ends_when_its_person_signs_out_and_no_other_session_does()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "ana", roles: Roles.Analyst);
        var elsewhere = await _cove.SignInAsync("ana");
        var http = _cove.Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://cove.example.test") });
        var csrf = (await http.GetAsync("/auth/options")).Headers.GetValues("Set-Cookie").First().Split(';')[0].Split('=')[1];
        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string session, object? body = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            request.Headers.Add("Cookie", $"cove.csrf={csrf}; {session}");
            request.Headers.Add("X-CSRF-Token", csrf);
            return await http.SendAsync(request);
        }
        var signedIn = await SendAsync(HttpMethod.Post, "/auth/password", "x=y", new { username = "ana", password = Installation.Password });
        var copy = signedIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cove.session=", StringComparison.Ordinal)).Split(';')[0];
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/me", copy)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, "/auth/logout", copy)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/me", copy)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/auth/session", copy)).StatusCode);
        await elsewhere.GetAsync("/api/v1/me");
    }

    [Fact]
    public async Task Without_the_key_ring_a_code_is_wrong_and_a_recovery_code_still_works()
    {
        var root = await _cove.SetUpAsync();
        var (secret, recovery) = await TwoStepAsync(root);
        await _cove.SqlAsync("DELETE FROM \"ProtectionKeys\"");
        var moved = _cove.StartHost();
        async Task<Browser> FirstStepAsync() { var b = _cove.Open(moved); Assert.Equal("twoStep", await b.PasswordAsync(Installation.RootName, Installation.Password)); return b; }
        Assert.Equal("code_wrong", await (await FirstStepAsync()).RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { code = CodeOf(secret) }));
        await (await FirstStepAsync()).ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step", new { recoveryCode = recovery[0] });
    }

    [Fact]
    public async Task Every_failed_guess_leaves_an_entry()
    {
        await _cove.SetupCodeAsync();
        await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/setup", new { code = "not the code", username = "x1", displayName = "X", password = Installation.Password, siteName = "X" });
        var root = await _cove.SetUpAsync();
        await root.RefusedAsync(422, HttpMethod.Post, "/api/v1/profile/password", new { present = "a wrong password", password = "a second made-up password" });
        await root.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step", new { password = Installation.Password });
        await root.RefusedAsync(422, HttpMethod.Post, "/api/v1/profile/two-step/confirm", new { code = "x" });
        await _cove.AddPersonAsync(root, "ana");
        await root.ExpectAsync(200, HttpMethod.Put, Policy, new { passwordSignIn = true, requireTwoStep = true });
        var ana = _cove.Open();
        Assert.Equal("twoStepSetup", await ana.PasswordAsync("ana", Installation.Password));
        await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step-setup");
        await ana.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step-setup/confirm", new { code = "x" });
        var failed = (await _cove.AuditTextAsync()).Split('\n').Where(e => e.Contains("\"session.failed\"", StringComparison.Ordinal)).ToList();
        Assert.Equal((1, 1, 2), (failed.Count(e => e.Contains("setup code", StringComparison.Ordinal)), failed.Count(e => e.Contains("present password", StringComparison.Ordinal)), failed.Count(e => e.Contains("two-step setup", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task An_instance_administrator_cannot_shut_the_others_out()
    {
        var root = await SetUpWithAsync("corp", "spare");
        await _cove.AddPersonAsync(root, "ines", instanceAdministrator: true);
        var pia = _cove.Open();
        await pia.ThroughAsync(_cove.Idp, "corp", "pia");
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{await IdAsync("corp:pia")}", new { instanceAdministrator = true });
        var ines = await _cove.SignInAsync("ines");

        Assert.Equal("root_needed", await pia.RefusedAsync(403, HttpMethod.Put, Policy, new { passwordSignIn = false, requireTwoStep = false }));
        await pia.ExpectAsync(200, HttpMethod.Put, Policy, new { passwordSignIn = true, requireTwoStep = false });
        foreach (var form in new[] { With(Form("corp"), "enabled", false), With(Form("corp"), "clientSecret", "a wrong one"), With(Form("corp"), "clientSecret", ""), With(Form("corp"), "clientId", "another"), With(Form("corp"), "scopes", new[] { "nobody-knows-this" }), With(Form("corp"), "issuer", FakeProviders.Issuer("elsewhere")) })
            Assert.Equal("root_needed", await ines.RefusedAsync(403, HttpMethod.Put, Providers + "/corp", form));
        // The rest is hers to change, and so is a provider that no other administrator needs.
        await ines.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", With(Form("corp"), "name", "Corporation"));
        await ines.ExpectAsync(200, HttpMethod.Put, Providers + "/spare", With(Form("spare"), "enabled", false));
        await pia.GetAsync(Accounts);
        // Nobody switches off their own way in either. Root may do all of it.
        Assert.Equal("own_account", await pia.RefusedAsync(409, HttpMethod.Put, Providers + "/corp", With(Form("corp"), "enabled", false)));
        await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", With(Form("corp"), "enabled", false));
        await root.ExpectAsync(200, HttpMethod.Put, Policy, new { passwordSignIn = false, requireTwoStep = false });
        await pia.GetAsync("/api/v1/profile", 401);
        await ines.GetAsync("/api/v1/profile", 401);
    }

    private static Task<JsonElement> ScheduleAsync(Browser owner) => owner.ExpectAsync(201, HttpMethod.Post, "/api/v1/report-schedules", new { name = "Every hour", kind = "executiveReadiness", format = "json", everyMinutes = 60 });

    [Fact]
    public async Task Report_schedules_stop_with_the_account_and_with_the_group()
    {
        var root = await SetUpWithAsync("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff", Roles.Analyst));
        var (pia, max) = (_cove.Open(), _cove.Open());
        await pia.ThroughAsync(_cove.Idp, "corp", "pia", "staff");
        await max.ThroughAsync(_cove.Idp, "corp", "max", "staff");
        var hers = (await ScheduleAsync(pia)).GetProperty("id").GetGuid();
        var his = (await ScheduleAsync(max)).GetProperty("id").GetGuid();
        await pia.ExpectAsync(202, HttpMethod.Post, "/api/v1/reports", new { kind = "executiveReadiness", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" });
        Task<(bool Ran, bool Enabled)> DueAsync(Guid id) => AsWorkerAsync(async (db, site, _) =>
        {
            _cove.Time.Ahead += TimeSpan.FromMinutes(61);
            var job = await new ReportSchedules(db, site, _cove.Time).ClaimAndQueueDueAsync(id, default);
            return (job is not null, await db.ReportDefinitions.Where(d => d.Id == id).Select(d => d.Enabled).SingleAsync());
        });
        Assert.Equal((true, true), await DueAsync(his));

        // Gone: the schedule stops, and what was asked for and not made yet is not made.
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Accounts}/{await IdAsync("corp:pia")}");
        Assert.Equal((false, false), await DueAsync(hers));
        var job = await _cove.InSiteAsync("head-office", db => db.ReportJobs.SingleAsync(j => j.RequestedBy == "corp:pia"));
        await AsWorkerAsync(async (db, site, services) => { await ActivatorUtilities.CreateInstance<ReportJobProcessor>(services, db, site).ProcessAsync(job.Id, default); return 0; });
        job = await _cove.InSiteAsync("head-office", db => db.ReportJobs.SingleAsync(j => j.Id == job.Id));
        Assert.Equal(("failed", "authorization_changed"), (job.Status, job.FailureCode));

        // Still there, and no longer in the group at the next sign-in.
        await _cove.Open().ThroughAsync(_cove.Idp, "corp", "max", "others");
        Assert.Equal((false, false), await DueAsync(his));
    }

    [Fact]
    public async Task Someone_disabled_who_comes_through_a_provider_cannot_be_deleted_into_a_new_start()
    {
        var root = await SetUpWithAsync("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia", "staff");
        var id = await IdAsync("corp:pia");
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { disabled = true });
        Assert.Equal("disabled_provider_account", await root.RefusedAsync(409, HttpMethod.Delete, $"{Accounts}/{id}"));
        Assert.Equal("/?signin=disabled", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia", "staff"));
        // One with a password has no way to come back, so it can go.
        var ana = await _cove.AddPersonAsync(root, "ana");
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{ana}", new { disabled = true });
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Accounts}/{ana}");
        // Neither has anyone once the provider is gone.
        await root.ExpectAsync(204, HttpMethod.Delete, Providers + "/corp");
        Assert.Equal(0, await _cove.InSiteAsync(null, db => db.Accounts.CountAsync(a => a.Provider == "corp")));
    }

    [Fact]
    public async Task Grant_finds_the_provider_whatever_the_letter_case_and_the_person_only_as_written()
    {
        var root = await SetUpWithAsync("corp");
        Task<(int Exit, string Out, string Error)> Grant(params string[] args) => Installation.CommandAsync(() => GrantCommand.RunAsync(_cove.Factory.Services, ["grant", "--site", "head-office", .. args], default));
        Assert.Equal(0, (await Grant("--provider", "CORP", "--user", "pia", "--role", Roles.Auditor)).Exit);
        Assert.Equal(0, (await Grant("--provider", "corp", "--user", "Pia", "--role", Roles.Auditor)).Exit); // someone else
        foreach (var sub in new[] { "pia", "Pia" })
        {
            var one = _cove.Open();
            await one.ThroughAsync(_cove.Idp, "corp", sub);
            Assert.Equal([Roles.Auditor], (await one.GetAsync("/api/v1/me")).GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        }
        // What the console sets for one does not touch the other.
        await root.ExpectAsync(200, HttpMethod.Put, $"{Accounts}/{await IdAsync("corp:pia")}/sites/head-office", new { roles = new[] { Roles.Analyst }, entitlements = new { evidence = false, export = false, approval = false } });
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Accounts}/{await IdAsync("corp:pia")}");
        Assert.Equal(["corp:Pia"], await _cove.InSiteAsync("head-office", db => db.RoleBindings.Where(b => b.Provider == "corp").Select(b => b.Subject).ToListAsync()));
        Assert.Equal(0, (await Grant("--remove", "--provider", "Corp", "--user", "Pia", "--role", Roles.Auditor)).Exit);
    }

    [Fact]
    public async Task A_value_that_is_missing_is_not_taken_as_no()
    {
        var root = await SetUpWithAsync("corp");
        Assert.Equal("value_required", await root.RefusedAsync(422, HttpMethod.Put, Policy, new { passwordSignIn = true }));
        Assert.Equal("value_required", await root.RefusedAsync(422, HttpMethod.Put, Policy, new { requireTwoStep = true }));
        Assert.Equal("value_required", await root.RefusedAsync(422, HttpMethod.Put, Policy, new { }));
        var form = Form("corp");
        form.Remove("enabled");
        Assert.Equal("value_required", await root.RefusedAsync(422, HttpMethod.Put, Providers + "/corp", form));
        form["code"] = "next";
        Assert.Equal("value_required", await root.RefusedAsync(422, HttpMethod.Post, Providers, form));
        var policy = await root.GetAsync(Policy);
        Assert.Equal((true, false), (policy.GetProperty("passwordSignIn").GetBoolean(), policy.GetProperty("requireTwoStep").GetBoolean()));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("removed")]
    [InlineData("off, known person")]
    [InlineData("moved")]
    public async Task A_sign_in_under_way_does_not_outlive_its_provider(string what)
    {
        var root = await SetUpWithAsync("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        if (what.EndsWith("person", StringComparison.Ordinal)) await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia", "staff");
        var hold = (Reached: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _cove.Idp.Hold = hold;
        var pia = _cove.Open();
        var under = pia.ThroughAsync(_cove.Idp, "corp", "pia", "staff");
        await hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (what == "removed") await root.ExpectAsync(204, HttpMethod.Delete, Providers + "/corp");
        else await root.ExpectAsync(200, HttpMethod.Put, Providers + "/corp", what == "moved" ? With(Form("corp"), "issuer", FakeProviders.Issuer("elsewhere")) : With(Form("corp"), "enabled", false));
        hold.Release.SetResult();
        var end = await under;
        await pia.GetAsync("/auth/session", 401);
        Assert.Equal(what == "moved" ? "/?signin=again" : "/?signin=disabled", end);
        if (!what.EndsWith("person", StringComparison.Ordinal)) Assert.Equal(0, await _cove.InSiteAsync(null, db => db.Accounts.CountAsync(a => a.Provider == "corp")));
    }

    [Fact]
    public async Task A_session_needs_its_provider_to_be_there_and_switched_on()
    {
        await SetUpWithAsync("corp");
        var pia = _cove.Open();
        await pia.ThroughAsync(_cove.Idp, "corp", "pia");
        await pia.GetAsync("/api/v1/profile");
        // Whatever switched it off and however it went, not through the route that also ends the sessions.
        await _cove.SqlAsync("UPDATE \"SignInProviders\" SET \"Enabled\" = false");
        await pia.GetAsync("/api/v1/profile", 401);
        await _cove.SqlAsync("UPDATE \"SignInProviders\" SET \"Enabled\" = true, \"RemovedAt\" = now()");
        await pia.GetAsync("/api/v1/profile", 401);
    }

    [Theory]
    [InlineData("token_endpoint")]
    [InlineData("userinfo_endpoint")]
    [InlineData("pushed_authorization_request_endpoint")]
    [InlineData("authorization_endpoint")]
    [InlineData("jwks_uri")]
    public async Task Nothing_goes_to_an_address_without_https(string which)
    {
        var root = await SetUpWithAsync("corp");
        _cove.Idp.Publish = (_, says) => says[which] = "http://corp.idp.example.test/" + which switch { "token_endpoint" => "token", "userinfo_endpoint" => "userinfo", "jwks_uri" => "keys", _ => "authorize" };
        var pia = _cove.Open();
        Assert.Equal("/?signin=settings", await pia.ThroughAsync(_cove.Idp, "corp", "pia"));
        await root.ExpectAsync(200, HttpMethod.Post, Providers + "/corp/test");
        Assert.DoesNotContain(_cove.Idp.Asked, a => a.Scheme != "https");
        await pia.GetAsync("/auth/session", 401);
    }

    [Fact]
    public async Task Only_the_allowed_domain_gets_in_where_one_is_set()
    {
        var root = await _cove.SetUpAsync();
        Assert.Equal("invalid_domain", await root.RefusedAsync(422, HttpMethod.Post, Providers, With(Form("corp"), "hostedDomain", "https://example.test")));
        Assert.Equal("example.test", (await root.ExpectAsync(201, HttpMethod.Post, Providers, With(Form("corp"), "hostedDomain", " Example.test "))).GetProperty("hostedDomain").GetString());
        async Task<string> ComeAsync(string sub, string? domain)
        {
            _cove.Idp.Spoil = claims => { if (domain is not null) claims["hd"] = domain; };
            return await _cove.Open().ThroughAsync(_cove.Idp, "corp", sub);
        }
        Assert.Equal("/?signin=domain", await ComeAsync("a", null));
        Assert.Equal("/?signin=domain", await ComeAsync("b", "elsewhere.example.test"));
        Assert.Equal("/", await ComeAsync("c", "EXAMPLE.test"));
        Assert.Equal(["corp:c"], await _cove.InSiteAsync(null, db => db.Accounts.Where(a => a.Provider == "corp").Select(a => a.Subject).ToListAsync()));
        Assert.Contains("\"session.refused\"", await _cove.AuditTextAsync(), StringComparison.Ordinal);
        // Google's own page decides who may come when no domain is set, and COVE cannot see it.
        await root.ExpectAsync(201, HttpMethod.Post, Providers, With(Form("search"), "preset", "google"));
        Assert.Contains("consent screen", (await root.ExpectAsync(200, HttpMethod.Post, Providers + "/search/test")).GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("consent screen", (await root.ExpectAsync(200, HttpMethod.Post, Providers + "/corp/test")).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Control_characters_from_a_provider_break_nothing()
    {
        var root = await SetUpWithAsync("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/corp/mappings", Mapping("staff"));
        var pia = _cove.Open();
        Assert.Equal("/", await pia.ThroughAsync(_cove.Idp, "corp", "pia", "a\0b", "staff", "c\nd"));
        await root.GetAsync(Accounts);
        await pia.GetAsync("/api/v1/me");
        Assert.Equal("/?signin=settings", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "p\0ia"));
        Assert.Equal("/?signin=settings", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "p\nia"));
    }

    [Fact]
    public async Task Another_spelling_of_the_address_is_under_the_same_limit()
    {
        var root = await SetUpWithAsync("corp");
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 21; i++) answers.Add((await root.SendAsync(HttpMethod.Post, $"{Providers}/corp/{(i % 3) switch { 0 => "test", 1 => "TEST", _ => "test/" }}")).StatusCode);
        Assert.All(answers.Take(20), s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[20]);

        await using var strict = await Installation.StartAsync(fx, extra: new() { ["Cove__Limits__SignInsPerMinute"] = "3" });
        await strict.SetUpAsync(); // the first of the three
        foreach (var path in new[] { "/AUTH/Password", "/auth/password/" }) await strict.Open().RefusedAsync(422, HttpMethod.Post, path, new { username = "x", password = "x" });
        Assert.Equal("rate_limited", await strict.Open().RefusedAsync(429, HttpMethod.Post, "/auth/PASSWORD/two-step", new { code = "x" }));
    }

    [Fact]
    public async Task A_provider_that_does_not_answer_is_not_asked_again_and_again()
    {
        await SetUpWithAsync("corp");
        int Fetches() => _cove.Idp.Asked.Count(a => a.Host.StartsWith("corp.", StringComparison.Ordinal) && a.AbsolutePath.EndsWith("openid-configuration", StringComparison.Ordinal));
        _cove.Idp.Down.Add("corp");
        await _cove.Open().GetAsync("/health/sign-in", 503);
        var first = Fetches();
        await _cove.Open().GetAsync("/health/sign-in", 503);
        Assert.Equal("/?signin=unreachable", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia"));
        Assert.Equal(first, Fetches());
        // Back again: at the latest half a minute later people can sign in.
        _cove.Idp.Down.Clear();
        _cove.Time.Ahead += TimeSpan.FromSeconds(31);
        Assert.Equal("/", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia"));
        await _cove.Open().GetAsync("/health/sign-in");
    }

    [Fact]
    public async Task A_web_page_in_place_of_the_settings_is_a_wrong_address()
    {
        await SetUpWithAsync("corp");
        _cove.Idp.Html.Add("corp");
        var health = await _cove.Open().GetAsync("/health/sign-in", 503);
        Assert.Equal("settings", health.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("code").GetString() == "corp").GetProperty("reason").GetString());
        Assert.Equal("/?signin=settings", await _cove.Open().ThroughAsync(_cove.Idp, "corp", "pia"));
    }

    [Fact]
    public async Task A_provider_whose_secret_could_not_be_read_is_not_kept_without_it()
    {
        var root = await _cove.SetUpAsync();
        _cove.Idp.Confidential.Add("corp");
        await root.ExpectAsync(201, HttpMethod.Post, Providers, With(Form("corp"), "clientSecret", FakeProviders.Secret));
        // This replica does not have the key yet that the other one just made.
        var stored = await _cove.InSiteAsync(null, db => db.SignInProviders.Select(p => p.ClientSecret!).SingleAsync());
        await _cove.SqlAsync("UPDATE \"SignInProviders\" SET \"ClientSecret\" = 'not readable yet'");
        var late = _cove.StartHost();
        Assert.Equal("/?signin=settings", await _cove.Open(late).ThroughAsync(_cove.Idp, "corp", "pia"));
        await _cove.SqlAsync($"UPDATE \"SignInProviders\" SET \"ClientSecret\" = '{stored}'");
        Assert.Equal("/", await _cove.Open(late).ThroughAsync(_cove.Idp, "corp", "pia"));
    }

    /// <summary>
    /// COVE 0.2.0 asked whether the caller's type is "Bearer" or the token says cove_kind = machine. The type of a caller with a real token is another one, so there
    /// too only the claim made a program: a token without it is a person's, whose groups count.
    /// </summary>
    [Fact]
    public async Task A_token_is_a_programs_only_when_it_says_so()
    {
        var root = await _cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, Providers + "/settings/mappings", Mapping("staff"));
        await _cove.InSiteAsync("head-office", async db =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = await db.Sites.Select(s => s.Id).SingleAsync(), Provider = Account.SettingsProvider, SubjectKind = "machine", Subject = "loader", Role = Roles.Machine, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        async Task<(HttpStatusCode Status, string[] Roles, string? Type)> AskAsync(Dictionary<string, object> claims)
        {
            var token = _cove.Idp.BearerFor("settings", claims);
            var http = _cove.Factory.CreateClient(new() { HandleCookies = false, BaseAddress = new Uri("https://cove.example.test") });
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var answer = await http.GetAsync("/api/v1/me");
            var roles = answer.IsSuccessStatusCode ? (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray() : [];
            await using var scope = _cove.Factory.Services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Headers.Authorization = "Bearer " + token;
            return (answer.StatusCode, roles, (await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme)).Principal?.Identity?.AuthenticationType);
        }
        var person = await AskAsync(new() { ["sub"] = "ada", ["groups"] = new[] { "staff" } });
        Assert.Equal((HttpStatusCode.OK, "AuthenticationTypes.Federation"), (person.Status, person.Type));
        Assert.Equal([Roles.Auditor], person.Roles);
        var program = await AskAsync(new() { ["sub"] = "loader", ["cove_kind"] = "machine", ["groups"] = new[] { "staff" } });
        Assert.Equal((HttpStatusCode.OK, "AuthenticationTypes.Federation"), (program.Status, program.Type));
        Assert.Equal([Roles.Machine], program.Roles); // its groups give it nothing
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(new() { ["sub"] = "loader" })).Status);
    }
}
