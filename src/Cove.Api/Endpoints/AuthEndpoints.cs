using System.Security.Claims;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>The session, the ways into it that need no password of COVE's own, and the way out. See also <see cref="PasswordEndpoints"/>.</summary>
public static class AuthEndpoints
{
    public sealed record DemoUserDto(string User, string DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<string> Sites);
    public sealed record DemoLoginRequest(string? User);
    public sealed record ProviderRef(string Code, string Name);
    public sealed record OptionsDto(string Setup, bool SetupNeedsSite, bool PasswordSignIn, IReadOnlyList<ProviderRef> Providers, bool SampleAccounts);

    public static void Map(WebApplication app)
    {
        var auth = app.MapGroup("/auth").LimitBody(RouteRules.ProviderBody); // what a provider posts back

        auth.MapGet("/options", async (HttpContext http, CoveDbContext db, SetupState setup, Providers providers, CoveOptions options, CancellationToken ct) =>
        {
            SiteScopeMiddleware.EnsureCsrfCookie(http);
            var sample = options.Demo.Accounts;
            var state = await setup.ReadAsync(db, ct);
            return Results.Ok(new OptionsDto(state, state != SetupState.Done && !await db.Sites.AnyAsync(ct),
                !sample && await db.InstanceState.Select(s => s.PasswordSignIn).SingleAsync(ct),
                state == SetupState.Required ? [] : [.. (await providers.ListAsync(ct)).Where(p => p.Enabled).Select(p => new ProviderRef(p.Code, p.Name))], sample));
        });

        auth.MapGet("/session", async (HttpContext http, AccessResolver resolver, AccountViews views, CoveOptions options, CancellationToken ct) =>
        {
            SiteScopeMiddleware.EnsureCsrfCookie(http);
            if (http.User.Identity?.IsAuthenticated != true) return Problems.Unauthorized(http);
            var (access, forbidden) = await resolver.ResolveAsync(http.User, http.Request.Headers[AccessResolver.SiteHeader].ToString(), ct);
            if (forbidden) return Problems.Forbidden(http, "You are not a member of the requested site.");
            return access is null ? Problems.NoRole(http) : Results.Ok(ReadEndpoints.Me(access, options, await views.IdentityAsync(access.Account, ct)));
        });

        auth.MapGet("/demo/users", async (HttpContext http, CoveDbContext db, SiteContext site, CoveOptions options, CancellationToken ct) =>
        {
            if (!options.Demo.Accounts) return Problems.NotFound(http);
            SiteScopeMiddleware.EnsureCsrfCookie(http);
            var rows = new List<(string Subject, string? DisplayName, string Role, string Code)>();
            foreach (var s in await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(ct))
            {
                site.Set(s.Id, "system", "system");
                rows.AddRange((await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == s.Id && b.SubjectKind == "user" && b.Subject.StartsWith("demo:")).ToListAsync(ct)).Select(b => (b.Subject, b.DisplayName, b.Role, s.Code)));
            }
            var users = rows.GroupBy(r => r.Subject).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new DemoUserDto(g.Key, g.First().DisplayName ?? g.Key, [.. g.Select(r => r.Role).Distinct().Order()], [.. g.Select(r => r.Code).Distinct().Order()]));
            // synthetic: whether this instance holds invented sample data, so the sign-in page can say what it is.
            return Results.Ok(new { users, synthetic = options.Demo.SampleDataEnabled });
        });

        auth.MapPost("/demo/login", async (DemoLoginRequest body, HttpContext http, CoveDbContext db, AccessResolver resolver, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            if (!options.Demo.Accounts) return Problems.NotFound(http);
            var subject = body.User?.Trim() ?? "";
            var binding = subject.StartsWith("demo:", StringComparison.Ordinal)
                ? (await db.RoleBindingsOfAsync("user", subject, [], Domain.Entities.Account.SettingsProvider, ct)).FirstOrDefault() : null;
            if (binding is null) return Problems.Invalid(http, "unknown_demo_user", "That synthetic user does not exist.");
            var identity = new ClaimsIdentity([new Claim("sub", subject), new Claim("name", binding.DisplayName ?? subject)], AccountSessions.DemoType, "name", null);
            var principal = new ClaimsPrincipal(identity);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
            var (access, _) = await resolver.ResolveAsync(principal, null, ct);
            db.AuditEvents.Add(new Domain.Entities.AuditEvent { Actor = subject, ActorKind = "user", Action = "session.demo_login", ResourceKind = "session", RequestId = http.TraceIdentifier, At = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ReadEndpoints.Me(access!, options, null));
        });

        // The address without a code is the one of 0.2.0: the provider in the settings file.
        auth.MapGet("/login", (HttpContext http, Providers providers, string? returnUrl) => LoginAsync(http, providers, Domain.Entities.Account.SettingsProvider, returnUrl));
        auth.MapGet("/login/{provider}", (string provider, HttpContext http, Providers providers, string? returnUrl) => LoginAsync(http, providers, provider, returnUrl));

        // Providers answer with a form post; a refusal can come as an ordinary address.
        auth.MapMethods("/callback/{provider?}", [HttpMethods.Get, HttpMethods.Post], async (string? provider, HttpContext http, Providers providers) =>
        {
            // The address with "settings" in it is registered nowhere, so it answers to nobody.
            if (provider == Domain.Entities.Account.SettingsProvider || await providers.FindAsync(provider ?? Domain.Entities.Account.SettingsProvider, http.RequestAborted) is not { } found) return Problems.NotFound(http);
            if (!found.Enabled) return Results.Redirect("/?signin=disabled");
            await providers.CallbackAsync(http, found);
            return Results.Empty;
        });

        auth.MapPost("/logout", async (HttpContext http, CoveDbContext db, SiteContext site, AccountSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            if (http.User.FindFirstValue("sub") is { } subject)
            {
                site.Set(null, subject, "user");
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "session.signed_out", "session", null, http.TraceIdentifier));
                await db.SaveChangesAsync(ct);
                await sessions.EndAsync(http.User, ct);
            }
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            http.Response.Cookies.Delete(SiteScopeMiddleware.CsrfCookie);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> LoginAsync(HttpContext http, Providers providers, string code, string? returnUrl)
    {
        if (await providers.FindAsync(code, http.RequestAborted) is not { } provider) return Problems.NotFound(http);
        if (!provider.Enabled) return Results.Redirect("/?signin=disabled");
        // Only same-origin relative return paths are honored.
        var target = returnUrl is { Length: > 0 } && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.Contains('\\') && !returnUrl.Any(char.IsControl) ? returnUrl : "/";
        await providers.ChallengeAsync(http, provider, target);
        return Results.Empty;
    }
}
