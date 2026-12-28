using System.Net;
using System.Text.Json;
using Cove.Api.Hosting;
using Cove.Data.Accounts;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.IntegrationTests;

/// <summary>First launch, passwords, two-step, and what administrators may do with accounts.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class AccountTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Accounts = "/api/v1/instance/accounts";
    private Installation _cove = null!;

    public async Task InitializeAsync() => _cove = await Installation.StartAsync(fx);
    public async Task DisposeAsync() => await _cove.DisposeAsync();

    private static byte[] Decode(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32.Select(c => Convert.ToString(alphabet.IndexOf(c, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2))];
    }

    private string CodeOf(byte[] secret, int steps = 0) => Totp.Code(secret, Totp.Step(_cove.Time.GetUtcNow()) + steps);

    /// <summary>A code that is wrong now: not one of the three that COVE would take.</summary>
    private string WrongCode(byte[] secret)
    {
        var right = new[] { -2, -1, 0, 1, 2 }.Select(i => CodeOf(secret, i)).ToHashSet();
        return Enumerable.Range(0, 10).Select(i => i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !right.Contains(c));
    }

    private async Task<(byte[] Secret, string[] Recovery)> TwoStepAsync(Browser person)
    {
        var secret = Decode((await person.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step", new { password = Installation.Password })).GetProperty("secret").GetString()!);
        var codes = await person.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step/confirm", new { code = CodeOf(secret) });
        _cove.Time.Ahead += TimeSpan.FromSeconds(60); // that code is used up
        return (secret, [.. codes.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!)]);
    }

    [Fact]
    public async Task Nothing_answers_before_setup_and_setup_needs_the_code_and_works_once()
    {
        var stranger = _cove.Open();
        var options = await stranger.GetAsync("/auth/options");
        Assert.Equal(("required", true), (options.GetProperty("setup").GetString(), options.GetProperty("setupNeedsSite").GetBoolean()));
        foreach (var path in new[] { "/api/v1/me", "/api/v1/services", "/api/v1/profile", Accounts, "/api/v1/nothing-here", "/auth/demo/users", "/auth/login", "/auth/login/x", "/auth/callback" })
            Assert.Equal("setup_required", await stranger.RefusedAsync(403, HttpMethod.Get, path));
        Assert.Equal("setup_required", await stranger.RefusedAsync(403, HttpMethod.Post, "/auth/password", new { username = "x", password = "y" }));
        // A diver's routes answer by their own rule: nobody holds a token or a key of a COVE that was never set up.
        Assert.Equal("enrolment_refused", await stranger.RefusedAsync(403, HttpMethod.Post, "/divers/enrol", new { token = "x.y" }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync(HttpMethod.Post, "/divers/hello")).StatusCode);
        await stranger.GetAsync("/auth/session", 401);
        await stranger.GetAsync("/health/ready");

        object Form(string code, string username = Installation.RootName, string password = Installation.Password, string? siteName = "Head office") => new { code, username, displayName = "Rowan Root", password, siteName };
        // No code was made yet, so none is right. An empty one least of all.
        Assert.Equal("setup_code_wrong", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form("")));
        var (exit, output, _) = await _cove.SetupCodeAsync();
        Assert.Equal(0, exit);
        Assert.Matches("\\A[a-z02-9]{4}(-[a-z02-9]{4}){3}\n\\z", output);
        var first = output.Trim();
        var second = (await _cove.SetupCodeAsync()).Out.Trim();
        Assert.Equal("setup_code_wrong", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form(first))); // only the newest one works
        Assert.Equal("setup_code_wrong", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form("abcd-efgh-jkmn-pqrs")));
        // A mistake elsewhere does not use the code up.
        Assert.Equal("invalid_username", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form(second, "x")));
        Assert.Equal("weak_password", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form(second, password: "too short")));
        Assert.Equal("weak_password", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form(second, password: "password1234")));
        Assert.Equal("site_name_needed", await stranger.RefusedAsync(422, HttpMethod.Post, "/auth/setup", Form(second, siteName: null)));

        // Two people with the same code at the same moment: one of them is root.
        var rivals = await Task.WhenAll(Enumerable.Range(0, 4).Select(async i => await _cove.Open().SendAsync(HttpMethod.Post, "/auth/setup", Form(second.ToUpperInvariant().Replace("-", " ", StringComparison.Ordinal), "root" + i))));
        Assert.Single(rivals, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await _cove.InSiteAsync(null, db => db.Accounts.CountAsync()));
        Assert.Equal(1, await _cove.InSiteAsync(null, db => db.Sites.CountAsync()));

        Assert.Equal("done", (await stranger.GetAsync("/auth/options")).GetProperty("setup").GetString());
        Assert.Equal("already_set_up", await stranger.RefusedAsync(409, HttpMethod.Post, "/auth/setup", Form(second)));
        var (again, nothing, why) = await _cove.SetupCodeAsync();
        Assert.Equal((3, ""), (again, nothing));
        Assert.Single(why.Trim().Split('\n'));
    }

    [Fact]
    public async Task Root_holds_every_role_in_every_site_and_so_do_its_reports()
    {
        var root = await _cove.SetUpAsync();
        var me = await root.GetAsync("/auth/session");
        Assert.True(me.GetProperty("account").GetProperty("root").GetBoolean());
        Assert.True(me.GetProperty("account").GetProperty("instanceAdministrator").GetBoolean());
        Assert.Equal(("head-office", "Head office"), (me.GetProperty("activeSite").GetProperty("code").GetString(), me.GetProperty("activeSite").GetProperty("name").GetString()));
        Assert.Equal(Roles.All.Where(r => r != Roles.Machine).Order(StringComparer.Ordinal), me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal("dark", me.GetProperty("preferences").GetProperty("theme").GetString());

        // A new site is root's at once, with the rule that lets a system count as covered.
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/sites", new { code = "branch", name = "Branch" });
        Assert.Equal("site_exists", await root.RefusedAsync(409, HttpMethod.Post, "/api/v1/instance/sites", new { code = "branch", name = "Again" }));
        Assert.Equal("invalid_site_code", await root.RefusedAsync(422, HttpMethod.Post, "/api/v1/instance/sites", new { code = "No Good", name = "x" }));
        await root.GetAsync("/api/v1/me", site: "branch");
        Assert.Equal(1, await _cove.InSiteAsync("branch", db => db.CoverageRequirements.CountAsync()));
        Assert.Equal("Main branch", (await root.ExpectAsync(200, HttpMethod.Put, "/api/v1/instance/sites/branch", new { name = "Main branch" })).GetProperty("name").GetString());
        var people = (await root.GetAsync("/api/v1/access/people", site: "branch")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("Rowan Root", people.GetProperty("displayName").GetString());
        Assert.NotEqual(JsonValueKind.Null, people.GetProperty("lastSignInAt").ValueKind);
        await root.ExpectAsync(202, HttpMethod.Post, "/api/v1/reports", new { kind = "executiveReadiness", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, "branch");
    }

    [Fact]
    public async Task A_wrong_password_an_unknown_name_and_a_disabled_account_look_the_same()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "ana");
        var gone = await _cove.AddPersonAsync(root, "dora");
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{gone}", new { disabled = true });

        var answers = new List<string>();
        foreach (var (username, password) in new[] { ("ana", "a wrong password"), ("nobody", "a wrong password"), ("dora", Installation.Password), ("dora", "a wrong password"), ("", ""), (new string('x', 5000), new string('x', 5000)) })
        {
            var response = await _cove.Open().SendAsync(HttpMethod.Post, "/auth/password", new { username, password });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.False(response.Headers.TryGetValues("Set-Cookie", out _));
            var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(await response.Content.ReadAsStringAsync())!;
            body.Remove("traceId");
            answers.Add(JsonSerializer.Serialize(body));
        }
        Assert.Single(answers.Distinct());
        Assert.Contains("sign_in_failed", answers[0], StringComparison.Ordinal);
        // The work is the same as well: a hash for an unknown name too. Measured loosely, because this machine is shared.
        async Task<double> TimeAsync(string username)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 3; i++) await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username, password = "a wrong password" });
            return watch.Elapsed.TotalMilliseconds;
        }
        var (known, unknown) = (await TimeAsync("ana"), await TimeAsync("someone-else"));
        Assert.InRange(unknown / known, 0.3, 3.4);
        // What was typed as a name that does not exist may be a password, so it is written nowhere.
        await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "my-secret-typed-in-the-wrong-box", password = "x" });
        Assert.DoesNotContain("wrong-box", await _cove.AuditTextAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failures_make_an_account_wait_and_an_administrator_can_end_it()
    {
        var root = await _cove.SetUpAsync();
        var id = await _cove.AddPersonAsync(root, "ana");
        async Task<HttpResponseMessage> Try(string password, string username = "ana") => await _cove.Open().SendAsync(HttpMethod.Post, "/auth/password", new { username, password });

        // Many at the same moment: none slips past the count.
        var many = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Try("a wrong password")));
        Assert.Equal(5, many.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(7, many.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        var waiting = await Try(Installation.Password); // the right one waits too
        Assert.Equal(HttpStatusCode.TooManyRequests, waiting.StatusCode);
        var problem = JsonSerializer.Deserialize<JsonElement>(await waiting.Content.ReadAsStringAsync());
        Assert.Equal("sign_in_wait", problem.GetProperty("code").GetString());
        Assert.InRange(problem.GetProperty("retryAfterSeconds").GetInt32(), 1, 30);
        Assert.Equal(problem.GetProperty("retryAfterSeconds").GetInt32(), (int)waiting.Headers.RetryAfter!.Delta!.Value.TotalSeconds);
        // A name that does not exist waits in the same way.
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Try("x", "nobody")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Try("x", "nobody")).StatusCode);

        // The wait grows and stays under a quarter of an hour.
        var waits = new List<int>();
        for (var i = 0; i < 8; i++)
        {
            _cove.Time.Ahead += TimeSpan.FromMinutes(16);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Try("a wrong password")).StatusCode);
            waits.Add((await _cove.Open().ExpectAsync(429, HttpMethod.Post, "/auth/password", new { username = "ana", password = "x" })).GetProperty("retryAfterSeconds").GetInt32());
        }
        Assert.Equal(waits.Order(), waits);
        Assert.InRange(waits[0], 31, 60);
        Assert.InRange(waits[^1], 880, 900);

        var shown = (await root.GetAsync($"{Accounts}/{id}")).GetProperty("account");
        Assert.NotEqual(JsonValueKind.Null, shown.GetProperty("waitingUntil").ValueKind);
        await root.ExpectAsync(204, HttpMethod.Post, $"{Accounts}/{id}/clear-wait");
        await _cove.SignInAsync("ana");
        Assert.Equal(JsonValueKind.Null, (await root.GetAsync($"{Accounts}/{id}")).GetProperty("account").GetProperty("waitingUntil").ValueKind);
    }

    [Fact]
    public async Task Guessing_does_not_keep_root_out_for_good()
    {
        var root = await _cove.SetUpAsync();
        async Task GuessAsync() { for (var i = 0; i < 8; i++) await _cove.Open().SendAsync(HttpMethod.Post, "/auth/password", new { username = Installation.RootName, password = "a wrong password" }); }
        await GuessAsync();
        Assert.Equal("sign_in_wait", await _cove.Open().RefusedAsync(429, HttpMethod.Post, "/auth/password", new { username = Installation.RootName, password = Installation.Password }));
        // The browser root signed in with before has a door of its own.
        await root.ExpectAsync(204, HttpMethod.Post, "/auth/logout");
        Assert.Equal("done", await new Browser(root.Http).PasswordAsync(Installation.RootName, Installation.Password));
        // Any other browser gets in when the wait is over, however many guesses there were.
        _cove.Time.Ahead += TimeSpan.FromMinutes(16);
        await _cove.SignInAsync(Installation.RootName);

        // And the server has the last word.
        await GuessAsync();
        var (exit, output, error) = await Installation.CommandAsync(() => RootCommands.ResetRootAsync(_cove.Factory.Services, ["reset-root", "--username", "renamed"], default));
        Assert.Equal(0, exit);
        Assert.DoesNotContain(output.Trim(), error, StringComparison.Ordinal);
        await root.GetAsync("/auth/session", 401);
        var next = _cove.Open();
        Assert.Equal("newPassword", await next.PasswordAsync("renamed", output.Trim()));
        await next.ExpectAsync(200, HttpMethod.Post, "/auth/password/new", new { password = "another made-up password" });
        Assert.True((await next.GetAsync("/auth/session")).GetProperty("account").GetProperty("root").GetBoolean());
        Assert.DoesNotContain(output.Trim(), await _cove.AuditTextAsync(), StringComparison.Ordinal);
        Assert.Equal(64, (await Installation.CommandAsync(() => RootCommands.ResetRootAsync(_cove.Factory.Services, ["reset-root", "--force"], default))).Exit);
    }

    [Fact]
    public async Task The_server_ends_every_session_of_every_account_and_people_sign_in_again()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "pat", roles: Cove.Domain.Vocabulary.Roles.Analyst);
        var pat = await _cove.SignInAsync("pat");
        await pat.GetAsync("/auth/session");
        var before = await _cove.InSiteAsync(null, db => db.Accounts.AsNoTracking().OrderBy(a => a.Id).Select(a => a.SessionStamp).ToListAsync());

        var (exit, output, _) = await Installation.CommandAsync(() => RootCommands.EndSessionsAsync(_cove.Factory.Services, ["end-sessions"], default));
        Assert.Equal(0, exit);
        Assert.Contains("2 account(s)", output, StringComparison.Ordinal);
        // The sessions of before open nothing any more, whoever holds them.
        await root.GetAsync("/auth/session", 401);
        await pat.GetAsync("/auth/session", 401);
        var after = await _cove.InSiteAsync(null, db => db.Accounts.AsNoTracking().OrderBy(a => a.Id).Select(a => a.SessionStamp).ToListAsync());
        Assert.Equal(2, after.Distinct().Count());
        Assert.Empty(after.Intersect(before));
        // Nothing else changed: the same passwords let people in again.
        await (await _cove.SignInAsync("pat")).GetAsync("/auth/session");
        await (await _cove.SignInAsync(Installation.RootName)).GetAsync("/auth/session");
        Assert.Contains("\"Action\":\"session.all_ended\"", await _cove.AuditTextAsync(), StringComparison.Ordinal);
        Assert.Equal(64, (await Installation.CommandAsync(() => RootCommands.EndSessionsAsync(_cove.Factory.Services, ["end-sessions", "--all"], default))).Exit);
    }

    [Fact]
    public async Task A_temporary_password_has_to_be_replaced_and_opens_nothing_by_itself()
    {
        var root = await _cove.SetUpAsync();
        var made = await root.ExpectAsync(201, HttpMethod.Post, Accounts, new { username = "nora", displayName = "Nora New", email = "nora@example.test" });
        Assert.True(made.GetProperty("account").GetProperty("temporaryPassword").GetBoolean());
        var temporary = made.GetProperty("temporaryPassword").GetString()!;
        Assert.Equal("username_taken", await root.RefusedAsync(409, HttpMethod.Post, Accounts, new { username = "NORA", displayName = "Another" }));

        var nora = _cove.Open();
        Assert.Equal("newPassword", await nora.PasswordAsync("Nora", temporary));
        await nora.GetAsync("/auth/session", 401);
        await nora.GetAsync("/api/v1/profile", 401);
        Assert.Equal("sign_in_expired", await nora.RefusedAsync(409, HttpMethod.Post, "/auth/password/two-step", new { code = "000000" })); // not the step it is for
        Assert.Equal("weak_password", await nora.RefusedAsync(422, HttpMethod.Post, "/auth/password/new", new { password = temporary }));
        await nora.ExpectAsync(200, HttpMethod.Post, "/auth/password/new", new { password = Installation.Password });
        Assert.Equal("no_role", (await nora.GetAsync("/auth/session", 403)).GetProperty("code").GetString());
        Assert.Equal("Nora New", (await nora.GetAsync("/api/v1/profile")).GetProperty("displayName").GetString());
        await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "nora", password = temporary });

        // It runs out after a week.
        var late = (await root.ExpectAsync(200, HttpMethod.Post, $"{Accounts}/{made.GetProperty("account").GetProperty("id").GetGuid()}/reset-password")).GetProperty("temporaryPassword").GetString();
        await nora.GetAsync("/api/v1/profile", 401);
        _cove.Time.Ahead += TimeSpan.FromDays(7.1);
        Assert.Equal("temporary_password_expired", await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "nora", password = late }));
    }

    [Fact]
    public async Task A_new_password_a_disabled_account_and_time_end_sessions()
    {
        var root = await _cove.SetUpAsync();
        var id = await _cove.AddPersonAsync(root, "ana", roles: Roles.Analyst);
        // The other browser talks to another replica.
        var other = _cove.StartHost();
        var (here, there) = (await _cove.SignInAsync("ana"), await _cove.SignInAsync("ana", host: other));
        await there.GetAsync("/api/v1/me");
        Assert.Equal("password_wrong", await here.RefusedAsync(422, HttpMethod.Post, "/api/v1/profile/password", new { present = "a wrong password", password = "a second made-up password" }));
        Assert.Equal("weak_password", await here.RefusedAsync(422, HttpMethod.Post, "/api/v1/profile/password", new { present = Installation.Password, password = "short" }));
        await here.ExpectAsync(204, HttpMethod.Post, "/api/v1/profile/password", new { present = Installation.Password, password = "a second made-up password" });
        await here.GetAsync("/api/v1/me");
        await there.GetAsync("/api/v1/me", 401);

        there = await _cove.SignInAsync("ana", "a second made-up password", other);
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { disabled = true });
        await here.GetAsync("/api/v1/me", 401);
        await there.GetAsync("/api/v1/me", 401);
        await there.GetAsync("/api/v1/profile", 401);
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { disabled = false });
        await here.GetAsync("/api/v1/me", 401); // an old session does not come back

        // A session in use the whole day ends after twelve hours.
        here = await _cove.SignInAsync("ana", "a second made-up password");
        for (var hour = 0; hour < 11; hour++) { _cove.Time.Ahead += TimeSpan.FromHours(1); await here.GetAsync("/api/v1/me"); }
        _cove.Time.Ahead += TimeSpan.FromHours(1.1);
        await here.GetAsync("/api/v1/me", 401);
    }

    [Fact]
    public async Task Two_step_takes_a_code_once_and_each_recovery_code_once()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "teo", roles: Roles.Analyst);
        var (teo, elsewhere) = (await _cove.SignInAsync("teo"), await _cove.SignInAsync("teo"));
        Assert.Equal("password_wrong", await teo.RefusedAsync(422, HttpMethod.Post, "/api/v1/profile/two-step", new { password = "a wrong password" }));
        Assert.Equal("two_step_not_started", await teo.RefusedAsync(409, HttpMethod.Post, "/api/v1/profile/two-step/confirm", new { code = "123456" }));
        var (secret, recovery) = await TwoStepAsync(teo);
        Assert.Equal(10, recovery.Distinct().Count());
        await elsewhere.GetAsync("/api/v1/me", 401);
        Assert.Equal("two_step_on", await teo.RefusedAsync(409, HttpMethod.Post, "/api/v1/profile/two-step", new { password = Installation.Password }));

        async Task<Browser> FirstStep() { var b = _cove.Open(); Assert.Equal("twoStep", await b.PasswordAsync("teo", Installation.Password)); return b; }
        var one = await FirstStep();
        await one.GetAsync("/api/v1/me", 401);
        Assert.Equal("code_wrong", await one.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { code = WrongCode(secret) }));
        Assert.Equal("code_wrong", await one.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { code = CodeOf(secret, -3) }));
        var code = CodeOf(secret);
        // The same code from several browsers at once lets one of them in.
        var many = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => await (await FirstStep()).SendAsync(HttpMethod.Post, "/auth/password/two-step", new { code })));
        Assert.Single(many, r => r.StatusCode == HttpStatusCode.OK);
        _cove.Time.Ahead += TimeSpan.FromMinutes(20); // past any wait
        one = await FirstStep();
        var ahead = CodeOf(secret, 1); // a phone half a minute ahead. Worked out once: half a minute later it would be another code.
        await one.ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step", new { code = ahead });
        await one.GetAsync("/api/v1/me");
        Assert.Equal("code_wrong", await (await FirstStep()).RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { code = ahead }));

        await (await FirstStep()).ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step", new { recoveryCode = recovery[3].ToUpperInvariant() });
        Assert.Equal("code_wrong", await (await FirstStep()).RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { recoveryCode = recovery[3] }));
        Assert.Equal(9, (await one.GetAsync("/api/v1/profile")).GetProperty("twoStep").GetProperty("recoveryCodesLeft").GetInt32());
        var fresh = (await one.ExpectAsync(200, HttpMethod.Post, "/api/v1/profile/two-step/recovery-codes", new { password = Installation.Password })).GetProperty("recoveryCodes");
        Assert.Equal(10, fresh.GetArrayLength());
        Assert.Equal("code_wrong", await (await FirstStep()).RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { recoveryCode = recovery[4] }));

        // Guessing codes waits as guessing passwords does.
        _cove.Time.Ahead += TimeSpan.FromDays(1.1);
        var guesser = await FirstStep();
        for (var i = 0; i < 5; i++) await guesser.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step", new { code = WrongCode(secret) });
        Assert.Equal("sign_in_wait", await guesser.RefusedAsync(429, HttpMethod.Post, "/auth/password/two-step", new { code = CodeOf(secret) }));

        // Lost phone: an administrator switches it off, and the sessions end.
        var id = (await root.GetAsync(Accounts + "?search=teo", 401)).ValueKind; // root's session is over a day old by now
        Assert.Equal(JsonValueKind.Object, id);
        root = await _cove.SignInAsync(Installation.RootName);
        var teoId = (await root.GetAsync(Accounts + "?search=teo")).GetProperty("items")[0].GetProperty("id").GetGuid();
        await root.ExpectAsync(204, HttpMethod.Post, $"{Accounts}/{teoId}/reset-two-step");
        Assert.Equal("two_step_off", await root.RefusedAsync(409, HttpMethod.Post, $"{Accounts}/{teoId}/reset-two-step"));
        teo = await _cove.SignInAsync("teo");
        Assert.False((await teo.GetAsync("/api/v1/profile")).GetProperty("twoStep").GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task The_policy_can_ask_everyone_with_a_password_for_two_step()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "ana", roles: Roles.Analyst);
        await root.ExpectAsync(200, HttpMethod.Put, "/api/v1/instance/sign-in-policy", new { passwordSignIn = true, requireTwoStep = true });
        var ana = _cove.Open();
        Assert.Equal("twoStepSetup", await ana.PasswordAsync("ana", Installation.Password));
        await ana.GetAsync("/api/v1/me", 401);
        var secret = Decode((await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step-setup")).GetProperty("secret").GetString()!);
        Assert.Equal("code_wrong", await ana.RefusedAsync(422, HttpMethod.Post, "/auth/password/two-step-setup/confirm", new { code = WrongCode(secret) }));
        var done = await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/two-step-setup/confirm", new { code = CodeOf(secret) });
        Assert.Equal(("done", 10), (done.GetProperty("next").GetString(), done.GetProperty("recoveryCodes").GetArrayLength()));
        await ana.GetAsync("/api/v1/me");
        Assert.Equal("two_step_required", await ana.RefusedAsync(409, HttpMethod.Post, "/api/v1/profile/two-step/off", new { password = Installation.Password }));
        await root.ExpectAsync(200, HttpMethod.Put, "/api/v1/instance/sign-in-policy", new { passwordSignIn = true, requireTwoStep = false });
        await ana.ExpectAsync(204, HttpMethod.Post, "/api/v1/profile/two-step/off", new { password = Installation.Password });
        await _cove.SignInAsync("ana");
    }

    [Fact]
    public async Task With_password_sign_in_off_only_root_gets_in_with_one()
    {
        var root = await _cove.SetUpAsync();
        await _cove.AddPersonAsync(root, "ana", roles: Roles.Analyst);
        var ana = await _cove.SignInAsync("ana");
        await root.ExpectAsync(200, HttpMethod.Put, "/api/v1/instance/sign-in-policy", new { passwordSignIn = false, requireTwoStep = false });
        await ana.GetAsync("/api/v1/me", 401);
        await root.GetAsync("/api/v1/me");
        Assert.Equal("sign_in_failed", await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "ana", password = Installation.Password }));
        Assert.False((await _cove.Open().GetAsync("/auth/options")).GetProperty("passwordSignIn").GetBoolean());
        await _cove.SignInAsync(Installation.RootName);
    }

    [Fact]
    public async Task Nobody_makes_themselves_more_and_only_root_touches_administrators()
    {
        var root = await _cove.SetUpAsync();
        var rootId = (await root.GetAsync("/api/v1/profile")).GetProperty("account").GetProperty("id").GetGuid();
        var siteAdmin = await _cove.AddPersonAsync(root, "sid", roles: Roles.PlatformAdministrator);
        var ines = await _cove.AddPersonAsync(root, "ines", instanceAdministrator: true);
        var iris = await _cove.AddPersonAsync(root, "iris", instanceAdministrator: true);

        // An administrator of a site is not one of the installation, whatever route is asked.
        var sid = await _cove.SignInAsync("sid");
        await sid.GetAsync("/api/v1/access/people");
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, Accounts), (HttpMethod.Post, Accounts), (HttpMethod.Get, $"{Accounts}/{siteAdmin}"), (HttpMethod.Patch, $"{Accounts}/{siteAdmin}"), (HttpMethod.Delete, $"{Accounts}/{ines}"),
            (HttpMethod.Post, $"{Accounts}/{ines}/reset-password"), (HttpMethod.Post, $"{Accounts}/{ines}/reset-two-step"), (HttpMethod.Post, $"{Accounts}/{ines}/clear-wait"), (HttpMethod.Put, $"{Accounts}/{siteAdmin}/sites/head-office"),
            (HttpMethod.Get, "/api/v1/instance/providers"), (HttpMethod.Post, "/api/v1/instance/providers"), (HttpMethod.Put, "/api/v1/instance/providers/x"), (HttpMethod.Delete, "/api/v1/instance/providers/x"),
            (HttpMethod.Post, "/api/v1/instance/providers/x/test"), (HttpMethod.Get, "/api/v1/instance/providers/x/mappings"), (HttpMethod.Post, "/api/v1/instance/providers/x/mappings"), (HttpMethod.Delete, $"/api/v1/instance/providers/x/mappings/{ines}"),
            (HttpMethod.Get, "/api/v1/instance/sign-in-policy"), (HttpMethod.Put, "/api/v1/instance/sign-in-policy"), (HttpMethod.Get, "/api/v1/instance/sites"), (HttpMethod.Post, "/api/v1/instance/sites"), (HttpMethod.Put, "/api/v1/instance/sites/head-office"),
            (HttpMethod.Get, "/api/v1/instance/audit-events"),
        })
            Assert.Equal("instance_administrator_needed", await sid.RefusedAsync(403, method, path, method == HttpMethod.Get || method == HttpMethod.Delete ? null : new { instanceAdministrator = true }));

        // An instance administrator manages ordinary accounts, and nothing above.
        var one = await _cove.SignInAsync("ines");
        await one.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{siteAdmin}", new { displayName = "Sid Changed", email = "sid@example.test" });
        Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Post, Accounts, new { username = "ally", displayName = "Ally", instanceAdministrator = true }));
        foreach (var target in new[] { siteAdmin, ines, iris, rootId }) Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Patch, $"{Accounts}/{target}", new { instanceAdministrator = true }));
        foreach (var target in new[] { ines, iris, rootId })
        {
            Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Patch, $"{Accounts}/{target}", new { disabled = true }));
            Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Delete, $"{Accounts}/{target}"));
            foreach (var act in new[] { "reset-password", "reset-two-step", "clear-wait" }) Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Post, $"{Accounts}/{target}/{act}"));
            Assert.Equal("root_needed", await one.RefusedAsync(403, HttpMethod.Put, $"{Accounts}/{target}/sites/head-office", new { roles = Array.Empty<string>(), entitlements = new { evidence = true, export = true, approval = true } }));
        }
        // Fields that do not exist change nothing.
        await one.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{siteAdmin}", new { root = true, isRoot = true, subject = "x", kind = "external" });
        await one.ExpectAsync(200, HttpMethod.Put, "/api/v1/profile", new { displayName = "Ines", email = (string?)null, instanceAdministrator = true, root = true });
        Assert.False((await one.GetAsync("/api/v1/profile")).GetProperty("account").GetProperty("root").GetBoolean());

        // Root stays, and cannot remove itself.
        Assert.Equal("root_protected", await root.RefusedAsync(409, HttpMethod.Patch, $"{Accounts}/{rootId}", new { disabled = true }));
        Assert.Equal("root_protected", await root.RefusedAsync(409, HttpMethod.Patch, $"{Accounts}/{rootId}", new { instanceAdministrator = false }));
        Assert.Equal("root_protected", await root.RefusedAsync(409, HttpMethod.Delete, $"{Accounts}/{rootId}"));
        // Taking the right away works at the next click.
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{ines}", new { instanceAdministrator = false });
        await one.GetAsync(Accounts, 403);
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Accounts}/{siteAdmin}");
        await sid.GetAsync("/api/v1/me", 401);
        Assert.Equal(0, await _cove.InSiteAsync("head-office", db => db.RoleBindings.CountAsync(b => b.Subject == Account.SubjectOf(siteAdmin))));
    }

    [Fact]
    public async Task Accounts_are_listed_in_pages_with_search_and_filters()
    {
        var root = await _cove.SetUpAsync();
        foreach (var name in new[] { "bo", "Al", "cy", "dee" }) await root.ExpectAsync(201, HttpMethod.Post, Accounts, new { username = "user." + name, displayName = name });
        List<string> names = [];
        string? cursor = null;
        do
        {
            var page = await root.GetAsync(Accounts + "?limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            Assert.Equal(5, page.GetProperty("total").GetInt32());
            names.AddRange(page.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("displayName").GetString()!));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);
        Assert.Equal(["Al", "bo", "cy", "dee", "Rowan Root"], names);
        Assert.Equal("dee", (await root.GetAsync(Accounts + "?search=USER.DEE")).GetProperty("items").EnumerateArray().Single().GetProperty("displayName").GetString());
        Assert.Equal(0, (await root.GetAsync(Accounts + "?status=disabled")).GetProperty("total").GetInt32());
        Assert.Equal(5, (await root.GetAsync(Accounts + "?kind=local&status=active")).GetProperty("total").GetInt32());
        await root.GetAsync(Accounts + "?kind=other", 422);
        await root.GetAsync(Accounts + "?cursor=x", 422);
    }

    [Fact]
    public async Task Roles_are_set_per_site_and_preferences_are_kept()
    {
        var root = await _cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/sites", new { code = "branch", name = "Branch" });
        var id = await _cove.AddPersonAsync(root, "ana", roles: Roles.Analyst);
        var ana = await _cove.SignInAsync("ana");
        await ana.GetAsync("/api/v1/me", 403, "branch");
        object Set(params string[] roles) => new { roles, entitlements = new { evidence = true, export = false, approval = false } };
        Assert.Equal("invalid_role", await root.RefusedAsync(422, HttpMethod.Put, $"{Accounts}/{id}/sites/branch", Set(Roles.Machine)));
        await root.RefusedAsync(404, HttpMethod.Put, $"{Accounts}/{id}/sites/nowhere", Set(Roles.Auditor));
        var detail = await root.ExpectAsync(200, HttpMethod.Put, $"{Accounts}/{id}/sites/branch", Set(Roles.Auditor, Roles.Reviewer));
        Assert.Equal(["branch", "head-office"], detail.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("site").GetProperty("code").GetString()));
        Assert.Equal([Roles.Auditor, Roles.Reviewer], (await ana.GetAsync("/api/v1/me", site: "branch")).GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        await root.ExpectAsync(200, HttpMethod.Put, $"{Accounts}/{id}/sites/branch", Set());
        await ana.GetAsync("/api/v1/me", 403, "branch");

        // The first save counts, also of the standard choices.
        async Task<bool> UnsetAsync() => (await ana.GetAsync("/auth/session")).GetProperty("preferencesUnset").GetBoolean();
        Assert.True(await UnsetAsync());
        await ana.ExpectAsync(200, HttpMethod.Put, "/api/v1/profile/preferences", new { theme = "dark", solidPanels = false, time = "utc", aiPill = true });
        Assert.False(await UnsetAsync());

        var wanted = new { theme = "light", solidPanels = true, time = "local", startSite = "head-office", startPage = "/systems", aiPill = false };
        await ana.ExpectAsync(200, HttpMethod.Put, "/api/v1/profile/preferences", wanted);
        foreach (var kept in new[] { (await (await _cove.SignInAsync("ana")).GetAsync("/auth/session")).GetProperty("preferences"), (await ana.GetAsync("/api/v1/profile")).GetProperty("preferences") })
            Assert.Equal(JsonSerializer.Serialize(wanted), JsonSerializer.Serialize(kept));
        foreach (var bad in new object[] { new { theme = "pink", solidPanels = true, time = "utc", aiPill = true }, new { theme = "dark", solidPanels = true, time = "utc", startPage = "https://elsewhere.example.test", aiPill = true }, new { theme = "dark", solidPanels = true, time = "utc", startPage = "//elsewhere", aiPill = true } })
            Assert.Equal("invalid_preferences", await ana.RefusedAsync(422, HttpMethod.Put, "/api/v1/profile/preferences", bad));
    }

    [Fact]
    public async Task Everything_is_in_the_audit_trail_and_no_secret_is_in_it_or_in_an_answer()
    {
        var code = (await _cove.SetupCodeAsync()).Out.Trim();
        var root = _cove.Open();
        await root.ExpectAsync(200, HttpMethod.Post, "/auth/setup", new { code, username = Installation.RootName, displayName = "Rowan Root", password = Installation.Password, siteName = "Head office" });
        var made = await root.ExpectAsync(201, HttpMethod.Post, Accounts, new { username = "ana", displayName = "Ana" });
        var (id, temporary) = (made.GetProperty("account").GetProperty("id").GetGuid(), made.GetProperty("temporaryPassword").GetString()!);
        await _cove.Open().RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "ana", password = "a wrong password" });
        var ana = _cove.Open();
        await ana.PasswordAsync("ana", temporary);
        await ana.ExpectAsync(200, HttpMethod.Post, "/auth/password/new", new { password = Installation.Password });
        var (secret, recovery) = await TwoStepAsync(ana);
        await ana.ExpectAsync(204, HttpMethod.Post, "/api/v1/profile/two-step/off", new { password = Installation.Password });
        await TwoStepAsync(ana);
        await root.ExpectAsync(204, HttpMethod.Post, $"{Accounts}/{id}/reset-two-step");
        await root.ExpectAsync(200, HttpMethod.Put, $"{Accounts}/{id}/sites/head-office", new { roles = new[] { Roles.Auditor }, entitlements = new { evidence = false, export = false, approval = false } });
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { displayName = "Ana Reyes" });
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { disabled = true });
        await root.ExpectAsync(200, HttpMethod.Patch, $"{Accounts}/{id}", new { disabled = false });
        var again = (await root.ExpectAsync(200, HttpMethod.Post, $"{Accounts}/{id}/reset-password")).GetProperty("temporaryPassword").GetString()!;
        await root.ExpectAsync(200, HttpMethod.Put, "/api/v1/instance/sign-in-policy", new { passwordSignIn = true, requireTwoStep = true });
        var secretOfProvider = "client-secret-made-up";
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/providers", new { code = "corp", name = "Corp", preset = "other", issuer = FakeProviders.Issuer("corp"), clientId = "cove", clientSecret = secretOfProvider, scopes = new[] { "openid" }, groupsClaim = "groups", nameClaim = "name", emailClaim = "email", enabled = true });
        var mapping = await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/providers/corp/mappings", new { group = "staff", site = "head-office", role = Roles.Auditor, entitlements = new { evidence = false, export = false, approval = false } });
        await root.ExpectAsync(204, HttpMethod.Delete, $"/api/v1/instance/providers/corp/mappings/{mapping.GetProperty("id").GetGuid()}");

        var hashes = await _cove.InSiteAsync(null, async db => await db.AccountSecrets.Select(s => s.PasswordHash).ToListAsync());
        var stored = await _cove.InSiteAsync(null, async db => await db.SignInProviders.Select(p => p.ClientSecret!).SingleAsync());
        Assert.DoesNotContain(secretOfProvider, stored, StringComparison.Ordinal);
        string[] secrets = [code, temporary, again, Installation.Password, secretOfProvider, stored, Totp.Base32(secret), .. recovery, .. hashes, .. recovery.Select(SecretCode.Hash)];
        var audit = await _cove.AuditTextAsync();
        // Every answer that an administrator can ask for.
        var answers = new List<string> { audit };
        foreach (var path in new[] { "/auth/session", "/auth/options", "/api/v1/me", "/api/v1/profile", Accounts, $"{Accounts}/{id}", "/api/v1/instance/providers", "/api/v1/instance/providers/corp/mappings", "/api/v1/instance/sign-in-policy", "/api/v1/instance/sites", "/api/v1/instance/audit-events?limit=200", "/api/v1/audit-events", "/api/v1/access/people" })
            answers.Add((await root.GetAsync(path)).GetRawText());
        Assert.All(answers, text => Assert.DoesNotContain(secrets, s => text.Contains(s, StringComparison.Ordinal)));

        // The activity of the installation comes in pages, newest first, each entry once.
        var whole = (await root.GetAsync("/api/v1/instance/audit-events?limit=200")).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        var (paged, cursor) = (new List<Guid>(), "");
        do
        {
            var page = await root.GetAsync($"/api/v1/instance/audit-events?limit=5{(cursor.Length > 0 ? "&cursor=" + Uri.EscapeDataString(cursor) : "")}");
            Assert.InRange(page.GetProperty("items").GetArrayLength(), 1, 5);
            paged.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString() ?? "";
        } while (cursor.Length > 0);
        Assert.True(whole.Count > 10);
        Assert.Equal(whole, paged);

        await root.ExpectAsync(204, HttpMethod.Delete, "/api/v1/instance/providers/corp");
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Accounts}/{id}");
        await root.ExpectAsync(204, HttpMethod.Post, "/auth/logout");
        audit = await _cove.AuditTextAsync();
        foreach (var action in new[]
        {
            "setup.code_made", "setup.completed", "session.signed_in", "session.signed_out", "session.failed", "account.created", "account.changed", "account.disabled", "account.enabled", "account.deleted", "account.password_changed", "account.password_reset",
            "twoStep.switched_on", "twoStep.switched_off", "twoStep.reset", "role.granted", "role.removed", "signInPolicy.changed", "provider.created", "provider.removed",
        })
            Assert.Contains($"\"Action\":\"{action}\"", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_address_limit_holds_and_plain_http_is_a_choice()
    {
        await using var strict = await Installation.StartAsync(fx, extra: new() { ["Cove__Limits__SignInsPerMinute"] = "3" });
        await strict.SetUpAsync(); // the first of the three
        var browser = strict.Open();
        for (var i = 0; i < 2; i++) await browser.RefusedAsync(422, HttpMethod.Post, "/auth/password", new { username = "x" + i, password = "x" });
        Assert.Equal("rate_limited", await browser.RefusedAsync(429, HttpMethod.Post, "/auth/password", new { username = "y", password = "x" }));

        async Task<(string Session, bool Hsts)> CookieAsync(Installation at, string address)
        {
            var http = at.Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri(address) });
            var csrf = (await http.GetAsync("/auth/options")).Headers.GetValues("Set-Cookie").First().Split(';')[0].Split('=')[1];
            var request = new HttpRequestMessage(HttpMethod.Post, "/auth/password") { Content = System.Net.Http.Json.JsonContent.Create(new { username = Installation.RootName, password = Installation.Password }) };
            request.Headers.Add("Cookie", "cove.csrf=" + csrf);
            request.Headers.Add("X-CSRF-Token", csrf);
            var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cove.session=", StringComparison.Ordinal)).ToLowerInvariant(), response.Headers.Contains("Strict-Transport-Security"));
        }
        await _cove.SetUpAsync();
        var (session, hsts) = await CookieAsync(_cove, "http://cove.example.test");
        Assert.Contains("; secure", session, StringComparison.Ordinal);
        Assert.False(hsts);
        Assert.True((await CookieAsync(_cove, "https://cove.example.test")).Hsts);

        await using var local = await Installation.StartAsync(fx, extra: new() { ["Cove__Identity__PlainHttpOnThisMachine"] = "true" });
        await local.SetUpAsync();
        (session, hsts) = await CookieAsync(local, "http://127.0.0.1");
        Assert.DoesNotContain("; secure", session, StringComparison.Ordinal);
        Assert.Contains("; httponly", session, StringComparison.Ordinal);
        Assert.False(hsts);
        Assert.Contains("; secure", (await CookieAsync(local, "https://cove.example.test")).Session, StringComparison.Ordinal);
    }
}
