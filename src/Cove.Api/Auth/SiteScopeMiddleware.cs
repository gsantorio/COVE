using System.Security.Cryptography;
using System.Text;
using Cove.Data;

namespace Cove.Api.Auth;

/// <summary>
/// For every /api request: authenticate, resolve the caller's site memberships, bind the site to the unit of work
/// (and thereby to the SQL session), and enforce CSRF protection for cookie sessions. Deny by default.
/// </summary>
public sealed class SiteScopeMiddleware(RequestDelegate next, SetupState setup)
{
    public const string AccessItem = "cove.access";
    public const string AccountItem = "cove.instance-account";
    public const string CsrfCookie = "cove.csrf";
    public const string CsrfHeader = "X-CSRF-Token";

    public async Task InvokeAsync(HttpContext http, AccessResolver resolver, AccountSessions sessions, CoveDbContext db, SiteContext site)
    {
        var path = http.Request.Path;
        var isApi = path.StartsWithSegments("/api");
        var isAuth = path.StartsWithSegments("/auth");
        // A diver's routes check its own key or token each time. They answer before setup too, so that a diver enrolled
        // before an update goes on delivering while COVE waits for its root administrator.
        if (!isApi && !isAuth) { await next(http); return; }

        // No root administrator yet: only what the setup page needs answers. The session route says that nobody is signed in.
        if (path != "/auth/options" && path != "/auth/setup" && path != "/auth/session" && await setup.ReadAsync(db, http.RequestAborted) == SetupState.Required)
        {
            await Problems.Create(http, 403, "setup_required", "COVE is not set up yet.", "Open COVE in a browser and make the root administrator first.").ExecuteAsync(http);
            return;
        }

        var bearer = http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
        // A provider posts its answer from its own page: the state it brings back and the cookie of the sign-in that was started here protect that one.
        if (!bearer && !path.StartsWithSegments("/auth/callback") && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !HttpMethods.IsOptions(http.Request.Method))
        {
            // Double-submit token: required for every state-changing browser request, including sign-in.
            var cookie = http.Request.Cookies[CsrfCookie];
            var header = http.Request.Headers[CsrfHeader].ToString();
            if (string.IsNullOrEmpty(cookie) || !FixedEquals(cookie, header))
            {
                await Problems.Create(http, 403, "csrf_failed", "The anti-forgery token is missing or invalid.").ExecuteAsync(http);
                return;
            }
        }

        if (isAuth) { await next(http); return; }

        if (http.User.Identity?.IsAuthenticated != true) { await Problems.Unauthorized(http).ExecuteAsync(http); return; }
        if (path.StartsWithSegments("/api/v1/profile") || path.StartsWithSegments("/api/v1/instance"))
        {
            // These belong to no site and stay out of all: with a site in scope the tables behind them do not answer.
            if (bearer || await sessions.CurrentAsync(http.User, http.RequestAborted) is not { } account)
            {
                await Problems.Create(http, 403, "no_account", "Forbidden.", "Only people with an account of their own have a profile. Sample accounts and programs have none.").ExecuteAsync(http);
                return;
            }
            if (path.StartsWithSegments("/api/v1/instance") && !(account.IsRoot || account.IsInstanceAdministrator))
            {
                await Problems.Create(http, 403, "instance_administrator_needed", "Forbidden.", "Only the root administrator and instance administrators can do this.").ExecuteAsync(http);
                return;
            }
            http.Items[AccountItem] = account;
            site.Set(null, account.Subject, "user");
            await next(http);
            return;
        }

        var (access, forbiddenSite) = await resolver.ResolveAsync(http.User, http.Request.Headers[AccessResolver.SiteHeader].ToString(), http.RequestAborted);
        if (forbiddenSite) { await Problems.Forbidden(http, "You are not a member of the requested site.").ExecuteAsync(http); return; }
        if (access is null) { await Problems.NoRole(http).ExecuteAsync(http); return; }
        http.Items[AccessItem] = access;
        site.Set(access.ActiveSite.Id, access.Subject, access.Kind);
        await next(http);
    }

    public static void EnsureCsrfCookie(HttpContext http)
    {
        if (!string.IsNullOrEmpty(http.Request.Cookies[CsrfCookie])) return;
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        // Readable by the same-origin console script by design (double-submit); it carries no authority by itself.
        http.Response.Cookies.Append(CsrfCookie, token, new CookieOptions { HttpOnly = false, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}

public static class HttpContextAccessExtensions
{
    /// <summary>The caller of a /profile or /instance route, as read at the start of this request.</summary>
    public static Domain.Entities.Account Account(this HttpContext http) => (Domain.Entities.Account)http.Items[SiteScopeMiddleware.AccountItem]!;
    public static Access Access(this HttpContext http) => (Access)http.Items[SiteScopeMiddleware.AccessItem]!;
}
