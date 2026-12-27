using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// A browser session names an account and carries its stamp. The account is read again on every request, so a disabled account, a changed
/// password or a reset ends its sessions at the next click, on every replica.
/// </summary>
public sealed class AccountSessions(CoveDbContext db, TimeProvider clock, ProviderCache providers)
{
    /// <summary>What kind of session this is. The cookie handler alone writes it; a bearer token cannot say it.</summary>
    public const string AccountType = "cove.account", DemoType = "cove.demo";
    private const string IdClaim = "cove_account", StampClaim = "cove_stamp", SinceClaim = "cove_since", SessionClaim = "cove_session";
    /// <summary>
    /// A session ends 8 hours after its last use, and in any case after this time: a provider is asked about the person's groups only when they sign in.
    /// </summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(12);

    private (Guid Session, Guid Stamp, Account? Account)? _read;

    /// <summary>The account behind this session, or null when there is none that may still do anything. Read once per request.</summary>
    public async Task<Account?> CurrentAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.Identity is not { IsAuthenticated: true, AuthenticationType: AccountType }) return null;
        if (!Guid.TryParse(user.FindFirstValue(IdClaim), out var id) || !Guid.TryParse(user.FindFirstValue(StampClaim), out var stamp) || !Guid.TryParse(user.FindFirstValue(SessionClaim), out var session)) return null;
        if (End(user) is not { } end || clock.GetUtcNow() > end) return null;
        if (_read?.Session != session || _read?.Stamp != stamp)
            _read = (session, stamp, await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.SessionStamp == stamp && !a.Disabled && !db.EndedSessions.Any(e => e.Id == session)
                && (a.Provider == Account.OwnProvider || a.Provider == Account.SettingsProvider || db.SignInProviders.Any(p => p.Code == a.Provider && p.Enabled && p.RemovedAt == null)), ct));
        // The provider was taken out of the settings file: its people have no way in any more.
        return _read.Value.Account is { } account && (account.Provider != Account.SettingsProvider || providers.FromSettings is not null) ? account : null;
    }

    /// <summary>When this session ends whatever happens.</summary>
    private static DateTimeOffset? End(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue(SinceClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var since) ? DateTimeOffset.FromUnixTimeSeconds(since) + Longest : null;

    /// <summary>Ends this one session for good: the cookie is taken from the browser, but a copy of it could still be somewhere.</summary>
    public async Task EndAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        _read = null;
        if (user.Identity?.AuthenticationType != AccountType || !Guid.TryParse(user.FindFirstValue(SessionClaim), out var session) || End(user) is not { } end) return;
        var now = clock.GetUtcNow();
        await db.EndedSessions.Where(e => e.Until < now).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlAsync($"""INSERT INTO "EndedSessions" ("Id", "Until") VALUES ({session}, {end.ToUniversalTime()}) ON CONFLICT DO NOTHING""", ct);
    }

    public ClaimsPrincipal Principal(Account account) => new(new ClaimsIdentity(
    [
        new("sub", account.Subject), new("name", account.DisplayName), new(IdClaim, account.Id.ToString()), new(StampClaim, account.SessionStamp.ToString()), new(SessionClaim, Guid.NewGuid().ToString()),
        new(SinceClaim, clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
    ], AccountType, "name", null));

    /// <summary>Opens a session in this browser. Also used to keep this one after the account's stamp changed.</summary>
    public Task OpenAsync(HttpContext http, Account account)
    {
        _read = null;
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(account));
    }

    /// <summary>Cookie handler event. Cookies of COVE 0.2.0 have another type and end here: those people sign in once more.</summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var valid = context.Principal?.Identity?.AuthenticationType switch
        {
            AccountType => await services.GetRequiredService<AccountSessions>().CurrentAsync(context.Principal, context.HttpContext.RequestAborted) is not null,
            DemoType => services.GetRequiredService<CoveOptions>().Demo.Accounts,
            _ => false,
        };
        if (!valid) context.RejectPrincipal();
    }

    public static IReadOnlyList<string> Groups(Account account) => account.GroupsJson is null ? [] : JsonSerializer.Deserialize<List<string>>(account.GroupsJson) ?? [];

    /// <summary>Adds the entry of a sign-in and notes the time. The caller saves.</summary>
    public void Record(ISiteContext context, Account account, string way, string? provider, string requestId)
    {
        var now = clock.GetUtcNow();
        account.LastSignInAt = now;
        db.AuditEvents.Add(Audit.Event(context, now, "session.signed_in", "session", null, requestId, new { way, provider }));
    }
}
