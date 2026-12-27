using System.Text.Json;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>What people do with their own account. Always the caller's: no route here takes an account's ID.</summary>
public static class ProfileEndpoints
{
    public sealed record ProfileTwoStepDto(bool On, bool Required, int RecoveryCodesLeft);
    public sealed record ProfileDto(AccountIdentityDto Account, string Subject, string DisplayName, string? Email, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt, ProfileTwoStepDto TwoStep, PreferencesDto Preferences, IReadOnlyList<SiteRolesDto> Sites);
    public sealed record ProfileChangeRequest(string? DisplayName, string? Email);
    public sealed record PasswordChangeRequest(string? Present, string? Password);
    public sealed record PasswordConfirmationRequest(string? Password);
    public sealed record RecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);

    private static IResult FromProvider(HttpContext http) => Problems.Conflict(http, "provider_account", "This account signs in through a provider. Change this at the provider.");
    private static IResult Off(HttpContext http) => Problems.Conflict(http, "two_step_off", "Two-step sign-in is not on.");

    public static void Map(RouteGroupBuilder api)
    {
        // A session whose account changed is an ended one, here as at the next request.
        var profile = api.MapGroup("/profile").LimitBody(RouteRules.SmallBody).AnswerChangedAccount(1, Problems.Unauthorized);

        profile.MapGet("", async (HttpContext http, CoveDbContext db, AccountViews views, CancellationToken ct) => Results.Ok(await ReadAsync(db, views, http.Account(), ct)));

        profile.MapPut("", async (ProfileChangeRequest body, HttpContext http, CoveDbContext db, SiteContext site, AccountViews views, TimeProvider clock, CancellationToken ct) =>
        {
            var account = await db.Accounts.SingleAsync(a => a.Id == http.Account().Id, ct);
            if (account.Kind != Account.Local) return FromProvider(http);
            if (AccountRules.Name(body.DisplayName) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            if (!AccountRules.TryEmail(body.Email, out var email)) return Problems.Invalid(http, "invalid_email", AccountRules.EmailWords);
            (account.DisplayName, account.Email) = (name, email);
            if (db.ChangeTracker.HasChanges()) db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.changed", "account", account.Id.ToString(), http.TraceIdentifier, new { name }));
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ReadAsync(db, views, account, ct));
        });

        // Not in the audit trail: a preference changes only what this person sees.
        profile.MapPut("/preferences", async (PreferencesDto body, HttpContext http, CoveDbContext db, CancellationToken ct) =>
        {
            if (!AccountRules.AreValid(body)) return Problems.Invalid(http, "invalid_preferences", "One of the preferences has a value that is not known. The first page must be a page of this app.");
            var text = JsonSerializer.Serialize(body);
            var id = http.Account().Id;
            await db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PreferencesJson, text), ct);
            return Results.Ok(body);
        });

        profile.MapPost("/password", async (PasswordChangeRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, AccountSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, secret) = await LocalAsync(http, db, ct);
            if (secret is null) return FromProvider(http);
            if (await RefusalAsync(http, db, site, waits, clock, account, secret, body.Present, ct) is { } refusal) return refusal;
            if (Passwords.Problem(body.Password, account.Username) is { } weak) return Problems.Invalid(http, "weak_password", weak);
            secret.PasswordHash = Passwords.Hash(body.Password!);
            secret.TemporaryUntil = null;
            account.SessionStamp = Guid.NewGuid();
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.password_changed", "account", account.Id.ToString(), http.TraceIdentifier));
            await db.SaveChangesAsync(ct);
            await sessions.OpenAsync(http, account); // this browser stays signed in, every other one does not
            return Results.NoContent();
        });

        profile.MapPost("/two-step", async (PasswordConfirmationRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, secret) = await LocalAsync(http, db, ct);
            if (secret is null) return FromProvider(http);
            if (await RefusalAsync(http, db, site, waits, clock, account, secret, body.Password, ct) is { } refusal) return refusal;
            if (secret.TwoStepSecret is not null) return Problems.Conflict(http, "two_step_on", "Two-step sign-in is on already. Switch it off first to use another app.");
            return Results.Ok(await PasswordEndpoints.StartTwoStepAsync(db, protection, account, secret, ct));
        });

        profile.MapPost("/two-step/confirm", async (PasswordEndpoints.CodeRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, SecondStep second, AccountSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, secret) = await LocalAsync(http, db, ct);
            if (secret is null) return FromProvider(http);
            if (secret.TwoStepPending is null || secret.TwoStepSecret is not null) return Problems.Conflict(http, "two_step_not_started", "Start the set-up again.");
            var door = SignInWaits.ForTwoStepSetup(account.Id);
            if (await waits.BeginAsync(door, account.Id, ct) is { } wait) return Problems.Wait(http, wait);
            if (PasswordEndpoints.ConfirmTwoStep(db, site, second, account, secret, body.Code, clock.GetUtcNow(), http.TraceIdentifier) is not { } codes)
            {
                await PasswordEndpoints.FailedAsync(http, db, site, clock, "two-step setup", ct);
                return PasswordEndpoints.WrongCode(http, false);
            }
            await db.SaveChangesAsync(ct);
            await waits.SucceededAsync(door, ct);
            await sessions.OpenAsync(http, account);
            return Results.Ok(new RecoveryCodesDto(codes));
        });

        profile.MapPost("/two-step/off", async (PasswordConfirmationRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, AccountSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, secret) = await LocalAsync(http, db, ct);
            if (secret is null) return FromProvider(http);
            if (await RefusalAsync(http, db, site, waits, clock, account, secret, body.Password, ct) is { } refusal) return refusal;
            if (secret.TwoStepSecret is null) return Off(http);
            if (await db.InstanceState.Select(s => s.RequireTwoStep).SingleAsync(ct)) return Problems.Conflict(http, "two_step_required", "Your administrator requires two-step sign-in, so it stays on.");
            SwitchTwoStepOff(secret);
            account.SessionStamp = Guid.NewGuid();
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "twoStep.switched_off", "account", account.Id.ToString(), http.TraceIdentifier));
            await db.SaveChangesAsync(ct);
            await sessions.OpenAsync(http, account);
            return Results.NoContent();
        });

        profile.MapPost("/two-step/recovery-codes", async (PasswordConfirmationRequest body, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, secret) = await LocalAsync(http, db, ct);
            if (secret is null) return FromProvider(http);
            if (await RefusalAsync(http, db, site, waits, clock, account, secret, body.Password, ct) is { } refusal) return refusal;
            if (secret.TwoStepSecret is null) return Off(http);
            (var shown, secret.RecoveryCodes) = AccountRules.RecoveryCodes();
            AccountRules.Guard(db, account);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "twoStep.recovery_codes_made", "account", account.Id.ToString(), http.TraceIdentifier));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new RecoveryCodesDto(shown));
        });
    }

    public static void SwitchTwoStepOff(AccountSecret secret) =>
        (secret.TwoStepSecret, secret.TwoStepPending, secret.TwoStepLastStep, secret.RecoveryCodes) = (null, null, 0, "");

    private static async Task<(Account Account, AccountSecret? Secret)> LocalAsync(HttpContext http, CoveDbContext db, CancellationToken ct)
    {
        var id = http.Account().Id;
        return (await db.Accounts.SingleAsync(a => a.Id == id, ct), await db.AccountSecrets.FirstOrDefaultAsync(s => s.AccountId == id, ct));
    }

    /// <summary>Asks for the present password once more: an open screen is not enough to take an account over. Null: it was right.</summary>
    private static async Task<IResult?> RefusalAsync(HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, TimeProvider clock, Account account, AccountSecret secret, string? present, CancellationToken ct)
    {
        var door = SignInWaits.ForPresentPassword(account.Id);
        if (await waits.BeginAsync(door, account.Id, ct) is { } wait) return Problems.Wait(http, wait);
        if (!Passwords.Verify(secret.PasswordHash, present ?? ""))
        {
            await PasswordEndpoints.FailedAsync(http, db, site, clock, "present password", ct);
            return Problems.Invalid(http, "password_wrong", "That is not your present password.");
        }
        await waits.SucceededAsync(door, ct);
        return null;
    }

    private static async Task<ProfileDto> ReadAsync(CoveDbContext db, AccountViews views, Account account, CancellationToken ct)
    {
        var secret = await db.AccountSecrets.AsNoTracking().FirstOrDefaultAsync(s => s.AccountId == account.Id, ct);
        var required = account.Kind == Account.Local && await db.InstanceState.Select(s => s.RequireTwoStep).SingleAsync(ct);
        return new((await views.IdentityAsync(account, ct))!, account.Subject, account.DisplayName, account.Email, account.CreatedAt, account.LastSignInAt,
            new(secret?.TwoStepSecret is not null, required, AccountRules.CodesLeft(secret?.RecoveryCodes ?? "")), PreferencesDto.Of(account), await AccountViews.SitesAsync(db, account, ct));
    }
}
