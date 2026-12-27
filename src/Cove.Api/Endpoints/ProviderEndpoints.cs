using System.Text.RegularExpressions;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>Sign-in providers and which of their groups give which role. A client secret goes in here and never comes out.</summary>
public static partial class ProviderEndpoints
{
    public sealed record PresetDto(string Code, string Name, string IssuerHint, IReadOnlyList<string> Scopes, string? GroupsClaim, string NameClaim, string EmailClaim, IReadOnlyList<string> Register, bool AsksHostedDomain = false);
    public sealed record ProviderDto(string Code, string Name, string Preset, string Issuer, string ClientId, bool SecretSet, IReadOnlyList<string> Scopes, string? GroupsClaim, string NameClaim, string EmailClaim, string? HostedDomain, bool Enabled, bool FromSettings,
        string RedirectAddress, int Accounts, int Mappings, DateTimeOffset? ChangedAt);
    public sealed record ProviderRequest(string? Code, string? Name, string? Preset, string? Issuer, string? ClientId, string? ClientSecret, IReadOnlyList<string>? Scopes, string? GroupsClaim, string? NameClaim, string? EmailClaim, string? HostedDomain, bool? Enabled);
    public sealed record MappingDto(Guid Id, string Group, string? DisplayName, NamedSiteDto Site, string Role, AccountEntitlementsDto Entitlements, DateTimeOffset CreatedAt);
    public sealed record MappingRequest(string? Group, string? DisplayName, string? Site, string? Role, AccountEntitlementsDto? Entitlements);

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{1,31}\z")]
    private static partial Regex Code();
    /// <summary>A scope as RFC 6749 allows it, and the claim names providers use: printable ASCII without spaces, quotes and backslashes.</summary>
    [GeneratedRegex(@"\A[\x21\x23-\x5B\x5D-\x7E]{1,200}\z")]
    private static partial Regex Word();
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*(\.[a-z0-9][a-z0-9-]*)+\z")]
    private static partial Regex Domain();
    /// <summary>They mean something else in COVE: where a role or a person belongs, or the start of a subject.</summary>
    private static readonly string[] Reserved = [Account.SettingsProvider, Account.OwnProvider, "demo", "account"];

    private static readonly PresetDto[] Presets =
    [
        new("entra", "Microsoft Entra ID", "https://login.microsoftonline.com/<tenant ID>/v2.0", ["openid", "profile", "email"], "groups", "name", "email",
        [
            "In the Entra admin center, open App registrations and add a registration for this organization only.",
            "Under Authentication, add the platform Web and enter the redirect address shown here.",
            "Under Certificates & secrets, make a client secret and copy its value, not its ID. Note the day it runs out.",
            "Under Token configuration, add a groups claim. \"Groups assigned to the application\" keeps the list short.",
            "Entra sends the object ID of a group, not its name. Use that ID in the group mapping.",
        ]),
        new("adfs", "AD FS", "https://adfs.example.test/adfs", ["openid", "profile", "email", "allatclaims"], "groups", "name", "email",
        [
            "In AD FS Management, open Application Groups and add \"Server application accessing a web API\". This needs AD FS 2016 or later.",
            "Enter the redirect address shown here, make a shared secret, and copy the client identifier.",
            "Give the web API the same identifier as the client identifier.",
            "Under Issuance Transform Rules, send the claims \"name\", \"email\" and \"groups\", the last one with the group names.",
            "Under Client Permissions, allow openid, profile, email and allatclaims.",
        ]),
        new("okta", "Okta", "https://example.okta.com", ["openid", "profile", "email", "groups"], "groups", "name", "email",
        [
            "In the Okta admin console, add an app integration: OIDC, Web Application.",
            "Enter the redirect address shown here as the sign-in redirect address.",
            "Under Sign On, add a groups claim filter with the name \"groups\" that matches the groups for COVE.",
            "Assign the people or groups who may use COVE.",
        ]),
        new("keycloak", "Keycloak", "https://idp.example.test/realms/cove", ["openid", "profile", "email"], "groups", "name", "email",
        [
            "In the realm, add an OpenID Connect client with client authentication and the standard flow on.",
            "Enter the redirect address shown here as the valid redirect address.",
            "Copy the client secret from the Credentials tab.",
            "In the client's own scope, add a mapper \"Group Membership\" with the claim name \"groups\", added to the ID token. Without the full path, the value is the group's name.",
        ]),
        new("google", "Google", "https://accounts.google.com", ["openid", "profile", "email"], null, "name", "email",
        [
            "In the Google Cloud console, set the consent screen to Internal, so that only your organization can sign in.",
            "Enter your organization's domain here as the allowed domain. Everyone else is then refused, whatever the consent screen says.",
            "Under Credentials, make an OAuth client ID for a web application.",
            "Enter the redirect address shown here as an authorized redirect address.",
            "Google sends no groups. Give each person their roles here after their first sign-in.",
        ], AsksHostedDomain: true),
        new("other", "Other OpenID Connect", "https://idp.example.test", ["openid", "profile", "email"], "groups", "name", "email",
        [
            "Register COVE as a web application (a confidential client) that uses the authorization code flow.",
            "Enter the redirect address shown here.",
            "Have the provider send the person's groups in the ID token, and enter that claim's name here.",
        ]),
    ];

    /// <summary>Name of the rate limit of the test action: each test makes COVE call an address that the caller chose.</summary>
    public const string TestLimit = "provider-test";

    private static IResult FromSettingsFile(HttpContext http) => Problems.Conflict(http, "provider_from_settings", "This provider is set in the settings file on the server. Change it there.");

    private static async Task<IReadOnlyList<ProviderDto>> ShowAsync(HttpContext http, CoveDbContext db, SiteWork work, IReadOnlyList<ProviderSettings> found, CancellationToken ct)
    {
        var rows = await db.SignInProviders.AsNoTracking().Where(p => p.RemovedAt == null).Select(p => new { p.Code, p.Preset, p.ChangedAt, Secret = p.ClientSecret != null }).ToDictionaryAsync(p => p.Code, ct);
        var accounts = await db.Accounts.GroupBy(a => a.Provider).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var mappings = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var site in await db.Sites.Select(s => s.Id).ToListAsync(ct))
            foreach (var (code, count) in await work.InAsync(site, "system", "system", (inSite, _) => inSite.RoleBindings.Where(b => b.SiteId == site && b.SubjectKind == "group").GroupBy(b => b.Provider).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct)))
                mappings[code] = mappings.GetValueOrDefault(code) + count;
        // The same words that the handler builds the address from, so what is shown here is what is sent.
        var start = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        return [.. found.Select(p => new ProviderDto(p.Code, p.Name, rows.GetValueOrDefault(p.Code)?.Preset ?? "other", p.Issuer, p.ClientId, p.FromSettings ? !string.IsNullOrEmpty(p.ClientSecret) : rows[p.Code].Secret, p.Scopes, p.GroupsClaim, p.NameClaim, p.EmailClaim, p.HostedDomain, p.Enabled, p.FromSettings,
            start + p.CallbackPath, accounts.GetValueOrDefault(p.Code), mappings.GetValueOrDefault(p.Code), rows.GetValueOrDefault(p.Code)?.ChangedAt))];
    }

    /// <summary>Checks everything but the code and the secret, and writes it into the row. Null: all is well.</summary>
    private static IResult? Fill(HttpContext http, ProviderRequest body, SignInProvider row)
    {
        if (AccountRules.Name(body.Name, 60) is not { } name) return Problems.Invalid(http, "invalid_name", "Give a name of 1 to 60 characters.");
        var issuer = body.Issuer?.Trim() ?? "";
        if (issuer.Length > 400 || !Uri.TryCreate(issuer, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0 || issuer.Any(c => char.IsWhiteSpace(c) || c is '?' or '#' or '<' or '>'))
            return Problems.Invalid(http, "invalid_issuer", "Give the address as https://, without a user name, a question mark or a #.");
        if (AccountRules.Name(body.ClientId, 256) is not { } client) return Problems.Invalid(http, "invalid_client", "Give the client ID, 256 characters at most.");
        if (body.ClientSecret is { Length: > 512 } || body.ClientSecret?.Any(char.IsControl) == true) return Problems.Invalid(http, "invalid_client", "The client secret is 512 characters at most.");
        if (body.Enabled is not { } enabled) return InstanceEndpoints.ValueRequired(http, "enabled");
        var domain = string.IsNullOrWhiteSpace(body.HostedDomain) ? null : body.HostedDomain.Trim().ToLowerInvariant();
        if (domain is not null && (domain.Length > 253 || !Domain().IsMatch(domain))) return Problems.Invalid(http, "invalid_domain", "Give the domain alone, like example.test.");
        var scopes = (body.Scopes ?? []).Select(s => s?.Trim() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (scopes.Count > 20 || string.Join(' ', scopes).Length > 1900 || !scopes.TrueForAll(Word().IsMatch)) return Problems.Invalid(http, "invalid_scopes", "Give at most 20 scopes, one word each.");
        var groups = string.IsNullOrWhiteSpace(body.GroupsClaim) ? null : body.GroupsClaim.Trim();
        var (nameClaim, emailClaim) = (body.NameClaim?.Trim() ?? "", body.EmailClaim?.Trim() ?? "");
        if ((groups is not null && !Word().IsMatch(groups)) || !Word().IsMatch(nameClaim) || !Word().IsMatch(emailClaim)) return Problems.Invalid(http, "invalid_claim", "Give each claim as one word, 200 characters at most.");
        (row.Name, row.Preset, row.Issuer, row.ClientId, row.Scopes) = (name, Presets.Any(p => p.Code == body.Preset) ? body.Preset! : "other", issuer, client, string.Join(' ', scopes.Prepend("openid").Distinct(StringComparer.Ordinal)));
        (row.GroupsClaim, row.NameClaim, row.EmailClaim, row.HostedDomain, row.Enabled) = (groups, nameClaim, emailClaim, domain, enabled);
        return null;
    }

    public static void Map(RouteGroupBuilder instance)
    {
        var providers = instance.MapGroup("/providers");

        providers.MapGet("", async (HttpContext http, CoveDbContext db, SiteWork work, Providers all, CancellationToken ct) =>
            Results.Ok(new { items = await ShowAsync(http, db, work, await all.ListAsync(ct), ct), presets = Presets }));

        providers.MapPost("", async (ProviderRequest body, HttpContext http, CoveDbContext db, SiteContext site, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.Code is null || !Code().IsMatch(body.Code) || Reserved.Contains(body.Code, StringComparer.Ordinal)) return Problems.Invalid(http, "invalid_code", "Use 2 to 32 small letters, digits and hyphens. \"settings\", \"cove\", \"demo\" and \"account\" are reserved.");
            IResult Taken() => Problems.Conflict(http, "code_taken", "Another provider has or had this code.");
            if (await db.SignInProviders.AnyAsync(p => p.Code == body.Code, ct)) return Taken();
            var now = clock.GetUtcNow();
            var row = new SignInProvider { Code = body.Code, Name = "", Preset = "", Issuer = "", ClientId = "", Scopes = "", NameClaim = "", EmailClaim = "", CreatedAt = now, ChangedAt = now };
            if (Fill(http, body, row) is { } refusal) return refusal;
            if (!string.IsNullOrEmpty(body.ClientSecret)) row.ClientSecret = all.Protect(row.Id, body.ClientSecret);
            db.SignInProviders.Add(row);
            db.AuditEvents.Add(Audit.Event(site, now, "provider.created", "provider", row.Code, http.TraceIdentifier, new { provider = row.Code, name = row.Name, enabled = row.Enabled, issuer = row.Issuer }));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (InstanceEndpoints.IsDuplicate(e)) { return Taken(); }
            return Results.Json((await ShowAsync(http, db, work, [(await all.FindAsync(row.Code, ct))!], ct))[0], statusCode: 201);
        });

        providers.MapPut("/{code}", async (string code, ProviderRequest body, HttpContext http, CoveDbContext db, SiteContext site, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            if (await all.FindAsync(code, ct) is not { } found) return Problems.NotFound(http);
            if (found.FromSettings) return FromSettingsFile(http);
            // One transaction with the row locked: a sign-in that is under way reads the row again before it lets anyone in (Providers.SignedInAsync), so it is either
            // finished before this, and its session ends here, or it finds what is written here.
            var refusal = await InTransactionAsync(db, ct, async () =>
            {
                if (await all.LockAsync(code, ct) is not { } row) return Problems.NotFound(http);
                var (issuer, client, scopes, domain, enabled) = (row.Issuer, row.ClientId, row.Scopes, row.HostedDomain, row.Enabled);
                if (Fill(http, body, row) is { } invalid) return invalid;
                var closing = enabled && !row.Enabled;
                if ((closing || body.ClientSecret is not null || (issuer, client, scopes, domain) != (row.Issuer, row.ClientId, row.Scopes, row.HostedDomain)) && await InstanceEndpoints.WayInRefusalAsync(http, db, code, closing, ct) is { } refused) return refused;
                if (row.Issuer != issuer)
                {
                    // A person is known by the provider's code and its name for them. Behind another address the same name can be someone else.
                    if (await db.Accounts.AnyAsync(a => a.Provider == code, ct)) return Problems.Conflict(http, "issuer_in_use", "People have signed in through this provider, so its address stays. Add another provider instead.");
                    // Otherwise whoever may change the address could have the secret sent to a server of their own.
                    if (row.ClientSecret is not null && body.ClientSecret is null) return Problems.Invalid(http, "secret_needed", "The address is new. Give the client secret again.");
                }
                if (body.ClientSecret is not null) row.ClientSecret = body.ClientSecret.Length == 0 ? null : all.Protect(row.Id, body.ClientSecret);
                if (db.ChangeTracker.HasChanges())
                {
                    (row.ChangedAt, row.Version) = (clock.GetUtcNow(), Guid.NewGuid());
                    db.AuditEvents.Add(Audit.Event(site, row.ChangedAt, "provider.changed", "provider", code, http.TraceIdentifier, new { provider = code, name = row.Name, enabled = row.Enabled, issuer = row.Issuer, secretChanged = body.ClientSecret is not null }));
                    await db.SaveChangesAsync(ct);
                }
                if (closing) await InstanceEndpoints.EndSessionsAsync(db, code, ct);
                return null;
            });
            return refusal ?? Results.Ok((await ShowAsync(http, db, work, [(await all.FindAsync(code, ct))!], ct))[0]);
        });

        providers.MapDelete("/{code}", async (string code, HttpContext http, CoveDbContext db, SiteContext site, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            if (await all.FindAsync(code, ct) is not { } found) return Problems.NotFound(http);
            if (found.FromSettings) return FromSettingsFile(http);
            var now = clock.GetUtcNow();
            List<Account> accounts = [];
            var refusal = await InTransactionAsync(db, ct, async () =>
            {
                if (await all.LockAsync(code, ct) is not { } row) return Problems.NotFound(http);
                if (await InstanceEndpoints.WayInRefusalAsync(http, db, code, true, ct) is { } refused) return refused;
                // Read after the row is locked: nobody can come in through this provider any more, so these are all there will ever be.
                accounts = await db.Accounts.Where(a => a.Provider == code).ToListAsync(ct);
                foreach (var account in accounts) (account.Disabled, account.SessionStamp) = (true, Guid.NewGuid());
                // The row stays, so that nobody can take over its people's names with a new provider of the same code. The secret goes.
                (row.Enabled, row.ClientSecret, row.RemovedAt, row.ChangedAt, row.Version) = (false, null, now, now, Guid.NewGuid());
                db.AuditEvents.Add(Audit.Event(site, now, "provider.removed", "provider", code, http.TraceIdentifier, new { provider = code, name = row.Name, count = accounts.Count }));
                await db.SaveChangesAsync(ct);
                return null;
            });
            if (refusal is not null) return refusal;
            foreach (var one in await db.Sites.Select(s => s.Id).ToListAsync(ct))
                await work.InAsync(one, http.Account().Subject, "user", async (inSite, context) =>
                {
                    var bindings = await inSite.RoleBindings.Where(b => b.SiteId == one && b.Provider == code && b.SubjectKind == "group").ToListAsync(ct);
                    foreach (var b in bindings) { inSite.RoleBindings.Remove(b); Record(inSite, context, "role.removed", b, now, http); }
                    return await inSite.SaveChangesAsync(ct);
                });
            await InstanceEndpoints.RemoveAsync(db, site, work, accounts, clock, http, ct);
            return Results.NoContent();
        });

        providers.MapPost("/{code}/test", async (string code, HttpContext http, Providers all, ProviderTest test, CancellationToken ct) =>
            await all.FindAsync(code, ct) is { } found ? Results.Ok(await test.RunAsync(found, $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{found.CallbackPath}", ct)) : Problems.NotFound(http)).RequireRateLimiting(TestLimit);

        providers.MapGet("/{code}/mappings", async (string code, HttpContext http, CoveDbContext db, SiteWork work, Providers all, CancellationToken ct) =>
        {
            if (await all.FindAsync(code, ct) is null) return Problems.NotFound(http);
            var items = new List<MappingDto>();
            foreach (var s in await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(ct))
                items.AddRange((await work.InAsync(s.Id, "system", "system", (inSite, _) => inSite.RoleBindings.AsNoTracking().Where(b => b.SiteId == s.Id && b.Provider == code && b.SubjectKind == "group").ToListAsync(ct))).Select(b => Show(b, s)));
            return Results.Ok(new { items = items.OrderBy(m => m.DisplayName ?? m.Group, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Site.Code, StringComparer.Ordinal).ThenBy(m => m.Role, StringComparer.Ordinal) });
        });

        providers.MapPost("/{code}/mappings", async (string code, MappingRequest body, HttpContext http, CoveDbContext db, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            if (await all.FindAsync(code, ct) is null) return Problems.NotFound(http);
            if (AccountRules.Name(body.Group, 256) is not { } group) return Problems.Invalid(http, "invalid_group", "Give the group as the provider sends it, 256 characters at most.");
            if (!string.IsNullOrWhiteSpace(body.DisplayName) && AccountRules.Name(body.DisplayName) is null) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            if (body.Role is null || !SiteWork.HumanRoles.Contains(body.Role, StringComparer.Ordinal)) return Problems.Invalid(http, "invalid_role", "That is not a role.");
            if (await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Code == body.Site, ct) is not { } target) return Problems.Invalid(http, "unknown_site", "There is no such site.");
            var now = clock.GetUtcNow();
            var binding = new RoleBinding
            {
                SiteId = target.Id,
                Provider = code,
                SubjectKind = "group",
                Subject = group,
                DisplayName = AccountRules.Name(body.DisplayName),
                Role = body.Role,
                EvidenceEntitlement = body.Entitlements?.Evidence ?? false,
                ExportEntitlement = body.Entitlements?.Export ?? false,
                ApprovalEntitlement = body.Entitlements?.Approval ?? false,
                CreatedAt = now,
            };
            try
            {
                await work.InAsync(target.Id, http.Account().Subject, "user", async (inSite, context) =>
                {
                    inSite.RoleBindings.Add(binding);
                    Record(inSite, context, "role.granted", binding, now, http);
                    return await inSite.SaveChangesAsync(ct);
                });
            }
            catch (DbUpdateException e) when (InstanceEndpoints.IsDuplicate(e)) { return Problems.Conflict(http, "mapping_exists", "This group has that role in this site already."); }
            return Results.Json(Show(binding, target), statusCode: 201);
        });

        providers.MapDelete("/{code}/mappings/{id:guid}", async (string code, Guid id, HttpContext http, CoveDbContext db, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            if (await all.FindAsync(code, ct) is null) return Problems.NotFound(http);
            foreach (var one in await db.Sites.Select(s => s.Id).ToListAsync(ct))
            {
                var removed = await work.InAsync(one, http.Account().Subject, "user", async (inSite, context) =>
                {
                    if (await inSite.RoleBindings.FirstOrDefaultAsync(b => b.Id == id && b.SiteId == one && b.Provider == code && b.SubjectKind == "group", ct) is not { } binding) return false;
                    inSite.RoleBindings.Remove(binding);
                    Record(inSite, context, "role.removed", binding, clock.GetUtcNow(), http);
                    await inSite.SaveChangesAsync(ct);
                    return true;
                });
                if (removed) return Results.NoContent();
            }
            return Problems.NotFound(http);
        });
    }

    /// <summary>Runs the steps in one transaction. A refusal takes back whatever they did.</summary>
    private static Task<IResult?> InTransactionAsync(CoveDbContext db, CancellationToken ct, Func<Task<IResult?>> steps) => db.Database.CreateExecutionStrategy().ExecuteAsync<IResult?>(async () =>
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await steps() is { } refusal) return refusal;
        await tx.CommitAsync(ct);
        return null;
    });

    private static MappingDto Show(RoleBinding b, Site s) =>
        new(b.Id, b.Subject, b.DisplayName, new(s.Code, s.Name), b.Role, new(b.EvidenceEntitlement, b.ExportEntitlement, b.ApprovalEntitlement), b.CreatedAt);

    private static void Record(CoveDbContext db, ISiteContext context, string action, RoleBinding b, DateTimeOffset now, HttpContext http) =>
        db.AuditEvents.Add(Audit.Event(context, now, action, "role", $"{b.Role} for group {b.Subject}", http.TraceIdentifier,
            new { kind = "group", role = b.Role, group = b.Subject, provider = b.Provider, evidence = b.EvidenceEntitlement, export = b.ExportEntitlement, approval = b.ApprovalEntitlement }));
}
