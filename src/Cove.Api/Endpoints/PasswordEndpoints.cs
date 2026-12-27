using System.Text.Json;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// First launch, and signing in with an account of COVE's own. A sign-in that is not finished lives in a cookie of its own for ten minutes. That cookie is no
/// session: it opens nothing but the step it names, and it dies with the account's stamp.
/// </summary>
public static class PasswordEndpoints
{
    public sealed record SetUpRequest(string? Code, string? Username, string? DisplayName, string? Password, string? SiteName);
    public sealed record SignInRequest(string? Username, string? Password);
    public sealed record SecondStepRequest(string? Code, string? RecoveryCode);
    public sealed record CodeRequest(string? Code);
    public sealed record NewPasswordRequest(string? Password);
    public sealed record StepDto(string Next);
    public sealed record TwoStepStartDto(string Secret, string Uri);
    public sealed record TwoStepRecoveryDto(string Next, IReadOnlyList<string> RecoveryCodes);

    private const string Done = "done", TwoStep = "twoStep", NewPassword = "newPassword", TwoStepSetup = "twoStepSetup";
    private const string PendingCookie = "cove.signin", BrowserCookie = "cove.browser";
    private static readonly TimeSpan PendingFor = TimeSpan.FromMinutes(10), BrowserFor = TimeSpan.FromDays(180);

    /// <param name="Step">The one step this may be used for.</param>
    private sealed record Pending(Guid Account, Guid Stamp, string Step, bool UsedTwoStep);
    /// <summary>A browser that this account signed in from before.</summary>
    private sealed record KnownBrowser(Guid Account, Guid Id);

    private static ITimeLimitedDataProtector Protector(HttpContext http, string purpose) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose).ToTimeLimitedDataProtector();

    private static T? Read<T>(HttpContext http, string cookie) where T : class
    {
        if (http.Request.Cookies[cookie] is not { Length: > 0 } text) return null;
        try { return JsonSerializer.Deserialize<T>(Protector(http, cookie).Unprotect(text)); }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException or FormatException) { return null; }
    }

    private static void Write<T>(HttpContext http, string cookie, T value, TimeSpan lifetime)
    {
        var options = http.RequestServices.GetRequiredService<CoveOptions>();
        http.Response.Cookies.Append(cookie, Protector(http, cookie).Protect(JsonSerializer.Serialize(value), lifetime), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = "/auth",
            MaxAge = lifetime,
            IsEssential = true,
            Secure = http.Request.IsHttps || !SessionCookies.MayFollowRequest(options),
        });
    }

    private static void Forget(HttpContext http, string cookie) => http.Response.Cookies.Delete(cookie, new CookieOptions { Path = "/auth" });

    /// <summary>The account of an unfinished sign-in at this step, still the same account in the same state. Null: start again.</summary>
    private static async Task<(Account Account, AccountSecret Secret, Pending Pending)?> UnfinishedAsync(HttpContext http, CoveDbContext db, string step, CancellationToken ct)
    {
        if (Read<Pending>(http, PendingCookie) is not { } pending || pending.Step != step) return null;
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == pending.Account && !a.Disabled && a.SessionStamp == pending.Stamp, ct);
        var secret = await db.AccountSecrets.FirstOrDefaultAsync(s => s.AccountId == pending.Account, ct);
        return account is null || secret is null ? null : (account, secret, pending);
    }

    private static IResult Expired(HttpContext http) => Problems.Conflict(http, "sign_in_expired", "This sign-in took too long, or something about the account changed. Start again.");

    /// <summary>Goes to the next step that is still missing, or opens the session.</summary>
    private static async Task<string> AdvanceAsync(HttpContext http, Account account, AccountSecret secret, bool usedTwoStep, CancellationToken ct)
    {
        var services = http.RequestServices;
        var db = services.GetRequiredService<CoveDbContext>();
        var policy = await db.InstanceState.AsNoTracking().SingleAsync(ct);
        var step = secret.TwoStepSecret is not null && !usedTwoStep ? TwoStep
            : secret.TemporaryUntil is not null ? NewPassword
            : policy.RequireTwoStep && secret.TwoStepSecret is null ? TwoStepSetup : Done;
        if (step != Done) { Write(http, PendingCookie, new Pending(account.Id, account.SessionStamp, step, usedTwoStep), PendingFor); return step; }

        var site = services.GetRequiredService<SiteContext>();
        site.Set(null, account.Subject, "user");
        var sessions = services.GetRequiredService<AccountSessions>();
        sessions.Record(site, account, usedTwoStep ? "password and code" : "password", null, http.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        if (account.IsRoot)
            await services.GetRequiredService<SiteWork>().PrepareAllAsync(await db.Sites.Select(s => s.Id).ToListAsync(ct), "system", "system", account.LastSignInAt!.Value, ct);
        Forget(http, PendingCookie);
        if (Read<KnownBrowser>(http, BrowserCookie)?.Account != account.Id) Write(http, BrowserCookie, new KnownBrowser(account.Id, Guid.NewGuid()), BrowserFor);
        await sessions.OpenAsync(http, account);
        return Done;
    }

    public static void Map(WebApplication app)
    {
        var auth = app.MapGroup("/auth").LimitBody(RouteRules.SmallBody).AnswerChangedAccount(1, Expired);

        auth.MapPost("/setup", async (SetUpRequest body, HttpContext http, CoveDbContext db, SetupState setup, SiteContext site, SiteWork work, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            if (await setup.ReadAsync(db, ct) == SetupState.Done) return Problems.Conflict(http, "already_set_up", "COVE is set up already. Sign in.");
            // Checked first and used up last, together with the account: a mistake in another field does not cost the code.
            var hash = SecretCode.Hash(body.Code ?? "");
            if (!await db.InstanceState.AnyAsync(s => s.SetupCodeHash == hash, ct)) return await WrongSetupCodeAsync(http, db, site, clock, ct);
            var username = body.Username?.Trim();
            if (!AccountRules.IsUsername(username)) return Problems.Invalid(http, "invalid_username", AccountRules.UsernameWords);
            if (AccountRules.Name(body.DisplayName) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            if (Passwords.Problem(body.Password, username) is { } weak) return Problems.Invalid(http, "weak_password", weak);
            var needsSite = !await db.Sites.AnyAsync(ct);
            var siteName = AccountRules.Name(body.SiteName);
            if (needsSite && siteName is null) return Problems.Invalid(http, "site_name_needed", "Give the first site a name of 1 to 200 characters.");

            var now = clock.GetUtcNow();
            var id = Guid.CreateVersion7();
            var root = new Account { Id = id, Kind = Account.Local, Username = username, Provider = Account.OwnProvider, Subject = Account.SubjectOf(id), DisplayName = name, IsRoot = true, IsInstanceAdministrator = true, CreatedAt = now };
            var secret = new AccountSecret { AccountId = id, PasswordHash = Passwords.Hash(body.Password!) };
            site.Set(null, root.Subject, "user");
            bool made;
            try
            {
                made = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    if (await db.InstanceState.Where(s => s.SetupCodeHash == hash).ExecuteUpdateAsync(s => s.SetProperty(x => x.SetupCodeHash, (string?)null), ct) == 0) return false;
                    db.Accounts.Add(root);
                    db.AccountSecrets.Add(secret);
                    if (needsSite) db.Sites.Add(new Site { Code = SiteCodeOf(siteName!), Name = siteName!, CreatedAt = now });
                    db.AuditEvents.Add(Audit.Event(site, now, "setup.completed", "account", id.ToString(), http.TraceIdentifier, new { username, name = needsSite ? siteName : null }));
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return true;
                });
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Accounts_IsRoot" })
            {
                return Problems.Conflict(http, "already_set_up", "COVE is set up already. Sign in.");
            }
            if (!made) return await WrongSetupCodeAsync(http, db, site, clock, ct);

            var sites = await db.Sites.Select(s => s.Id).ToListAsync(ct);
            // What an installation of 0.2.0 without a provider signed in with. It opens nothing any more, so it does not stay on the People page either.
            foreach (var one in sites) await RemoveBuiltInAsync(work, one, now, ct);
            return Results.Ok(new StepDto(await AdvanceAsync(http, root, secret, false, ct)));
        });

        auth.MapPost("/password", async (SignInRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, SetupState setup, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            if (options.Demo.Accounts) return Problems.NotFound(http);
            var username = body.Username?.Trim() ?? "";
            var known = Read<KnownBrowser>(http, BrowserCookie);
            // Only what can be a username is looked up. The database does not see invisible characters and takes full-width letters for ordinary ones, so "ana" with one
            // of those would find the account too, and each spelling would have tries of its own.
            var account = AccountRules.IsUsername(username) ? await db.Accounts.FirstOrDefaultAsync(a => a.Username == username, ct) : null;
            var id = account?.Id ?? Guid.Empty;
            var secret = await db.AccountSecrets.FirstOrDefaultAsync(s => s.AccountId == id, ct);
            var door = account is not null && known?.Account == account.Id ? SignInWaits.ForBrowser(known.Id) : SignInWaits.ForUsername(username);
            var wait = await waits.BeginAsync(door, account?.Id, ct);

            // The same work and the same answer, whatever is wrong.
            var right = Passwords.Verify(secret?.PasswordHash, body.Password ?? "");
            var open = await db.InstanceState.Select(s => s.PasswordSignIn).SingleAsync(ct);
            var allowed = account is { Disabled: false } && (account.IsRoot || open);
            // A temporary password is 80 random bits, which nobody guesses, so it works during a wait: otherwise a stranger could keep someone out who has no known browser yet.
            if (wait is { } left && !(right && allowed && secret?.TemporaryUntil > clock.GetUtcNow())) return Problems.Wait(http, left);
            if (account is null || secret is null || !right || !allowed)
            {
                // A username that does not exist is not written down: people type their password there by mistake.
                site.Set(null, account?.Subject ?? "unknown", "user");
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "session.failed", "session", null, http.TraceIdentifier, new { way = "password", known = account is not null, disabled = account?.Disabled }));
                await db.SaveChangesAsync(ct);
                return Problems.Invalid(http, "sign_in_failed", "The username or the password is not right.");
            }
            await waits.SucceededAsync(door, ct);
            if (secret.TemporaryUntil is { } until && until <= clock.GetUtcNow())
                return Problems.Invalid(http, "temporary_password_expired", "This temporary password has expired. Ask an administrator for a new one.");
            if (Passwords.IsOutdated(secret.PasswordHash))
            {
                secret.PasswordHash = Passwords.Hash(body.Password!);
                AccountRules.Guard(db, account);
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new StepDto(await AdvanceAsync(http, account, secret, false, ct)));
        });

        auth.MapPost("/password/two-step", async (SecondStepRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, SecondStep second, TimeProvider clock, CancellationToken ct) =>
        {
            if (await UnfinishedAsync(http, db, TwoStep, ct) is not var (account, secret, _)) return Expired(http);
            var door = SecondDoor(http, account);
            if (await waits.BeginAsync(door, account.Id, ct) is { } wait) return Problems.Wait(http, wait);
            var recovery = !string.IsNullOrWhiteSpace(body.RecoveryCode);
            var right = recovery ? await second.UseRecoveryCodeAsync(account.Id, body.RecoveryCode!, ct) : await second.UseCodeAsync(account.Id, body.Code, ct);
            site.Set(null, account.Subject, "user");
            if (!right)
            {
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "session.failed", "session", null, http.TraceIdentifier, new { way = recovery ? "recovery code" : "code", known = true }));
                await db.SaveChangesAsync(ct);
                return WrongCode(http, recovery);
            }
            await waits.SucceededAsync(door, ct);
            if (recovery)
            {
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "twoStep.recovery_code_used", "account", account.Id.ToString(), http.TraceIdentifier));
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new StepDto(await AdvanceAsync(http, account, secret, true, ct)));
        });

        auth.MapPost("/password/new", async (NewPasswordRequest body, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (await UnfinishedAsync(http, db, NewPassword, ct) is not var (account, secret, pending)) return Expired(http);
            if (Passwords.Problem(body.Password, account.Username) is { } weak) return Problems.Invalid(http, "weak_password", weak);
            if (Passwords.Verify(secret.PasswordHash, body.Password!)) return Problems.Invalid(http, "weak_password", "Choose a password other than the temporary one.");
            secret.PasswordHash = Passwords.Hash(body.Password!);
            secret.TemporaryUntil = null;
            account.SessionStamp = Guid.NewGuid();
            site.Set(null, account.Subject, "user");
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.password_changed", "account", account.Id.ToString(), http.TraceIdentifier, new { trigger = "temporary password" }));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new StepDto(await AdvanceAsync(http, account, secret, pending.UsedTwoStep, ct)));
        });

        auth.MapPost("/password/two-step-setup", async (HttpContext http, CoveDbContext db, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            if (await UnfinishedAsync(http, db, TwoStepSetup, ct) is not var (account, secret, _)) return Expired(http);
            return Results.Ok(await StartTwoStepAsync(db, protection, account, secret, ct));
        });

        auth.MapPost("/password/two-step-setup/confirm", async (CodeRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, SecondStep second, TimeProvider clock, CancellationToken ct) =>
        {
            if (await UnfinishedAsync(http, db, TwoStepSetup, ct) is not var (account, secret, _)) return Expired(http);
            var door = SecondDoor(http, account);
            if (await waits.BeginAsync(door, account.Id, ct) is { } wait) return Problems.Wait(http, wait);
            site.Set(null, account.Subject, "user");
            if (ConfirmTwoStep(db, site, second, account, secret, body.Code, clock.GetUtcNow(), http.TraceIdentifier) is not { } codes)
            {
                await FailedAsync(http, db, site, clock, "two-step setup", ct);
                return WrongCode(http, false);
            }
            await db.SaveChangesAsync(ct);
            await waits.SucceededAsync(door, ct);
            return Results.Ok(new TwoStepRecoveryDto(await AdvanceAsync(http, account, secret, true, ct), codes));
        });
    }

    /// <summary>The count that a code of the second step belongs to: the known browser's own, or the account's.</summary>
    private static string SecondDoor(HttpContext http, Account account) => SignInWaits.ForSecondStep(account.Id, Read<KnownBrowser>(http, BrowserCookie) is { } known && known.Account == account.Id ? known.Id : null);

    /// <summary>Records an attempt that failed. The site context says whose it was.</summary>
    public static Task FailedAsync(HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, string way, CancellationToken ct)
    {
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "session.failed", "session", null, http.TraceIdentifier, new { way }));
        return db.SaveChangesAsync(ct);
    }

    private static async Task<IResult> WrongSetupCodeAsync(HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        site.Set(null, "unknown", "user");
        await FailedAsync(http, db, site, clock, "setup code", ct);
        return Problems.Invalid(http, "setup_code_wrong", "That is not the setup code. Run the setup-code command on the server to get a new one.");
    }

    public static IResult WrongCode(HttpContext http, bool recovery) => Problems.Invalid(http, "code_wrong", recovery ? "That recovery code is not right, or it was used before." : "That code is not right. Wait for the next one and try again.");

    /// <summary>Hands out a new secret. Two-step stays as it is until a code proves that the app has it.</summary>
    public static async Task<TwoStepStartDto> StartTwoStepAsync(CoveDbContext db, IDataProtectionProvider protection, Account account, AccountSecret row, CancellationToken ct)
    {
        var secret = Totp.NewSecret();
        row.TwoStepPending = AccountRules.Protect(protection, account.Id, secret);
        AccountRules.Guard(db, account);
        await db.SaveChangesAsync(ct);
        return new(Totp.Base32(secret), Totp.Uri(secret, account.Username ?? account.DisplayName));
    }

    /// <summary>Switches two-step on when the code is right, and ends the account's other sessions. Null: wrong code. The caller saves.</summary>
    public static IReadOnlyList<string>? ConfirmTwoStep(CoveDbContext db, ISiteContext site, SecondStep second, Account account, AccountSecret row, string? code, DateTimeOffset now, string requestId)
    {
        if (row.TwoStepPending is null || second.Matched(account.Id, row.TwoStepPending, code, 0) is not { } step) return null;
        var (shown, stored) = AccountRules.RecoveryCodes();
        (row.TwoStepSecret, row.TwoStepPending, row.TwoStepLastStep, row.RecoveryCodes) = (row.TwoStepPending, null, step, stored);
        account.SessionStamp = Guid.NewGuid();
        db.AuditEvents.Add(Audit.Event(site, now, "twoStep.switched_on", "account", account.Id.ToString(), requestId));
        return shown;
    }

    private static Task<int> RemoveBuiltInAsync(SiteWork work, Guid site, DateTimeOffset now, CancellationToken ct) => work.InAsync(site, "system", "system", async (db, context) =>
    {
        var old = await db.RoleBindings.Where(b => b.SiteId == site && b.SubjectKind == "user" && b.Subject.StartsWith("demo:")).ToListAsync(ct);
        foreach (var subject in old.Select(b => b.Subject).Distinct())
            db.AuditEvents.Add(Audit.Event(context, now, "role.removed", "role", $"every role for user {subject}", null, new { kind = "user", subject }));
        db.RoleBindings.RemoveRange(old);
        return await db.SaveChangesAsync(ct);
    });

    /// <summary>A short code from the site's name: "Head office" becomes head-office.</summary>
    public static string SiteCodeOf(string name)
    {
        var plain = new string([.. name.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : char.IsWhiteSpace(c) || c is '-' or '_' ? '-' : '\0').Where(c => c != '\0')]);
        var code = string.Join('-', plain.Split('-', StringSplitOptions.RemoveEmptyEntries));
        code = (code.Length > 40 ? code[..40] : code).Trim('-');
        return AccountRules.IsSiteCode(code) ? code : "main";
    }
}

/// <summary>Whether COVE's cookies may go over plain HTTP.</summary>
public static class SessionCookies
{
    /// <summary>In the demo and in development, and where the installer says that COVE answers on this machine only. Otherwise the cookies are always Secure.</summary>
    public static bool MayFollowRequest(CoveOptions options) => options.Environment is "Demo" or "Development" || options.Identity.PlainHttpOnThisMachine;
}
