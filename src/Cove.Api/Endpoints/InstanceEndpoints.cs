using System.Globalization;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// Accounts, the sign-in policy and sites, for root and instance administrators; SiteScopeMiddleware lets nobody else in. Only root touches root and other
/// instance administrators, so no instance administrator can make themselves more or push the others out. Root always exists, so there is always someone who can.
/// </summary>
public static class InstanceEndpoints
{
    public sealed record InstanceAccountDto(Guid Id, string Subject, string Kind, string? Username, ProviderRefDto? Provider, string DisplayName, string? Email, bool Root, bool InstanceAdministrator, bool Disabled, bool TwoStep, bool TemporaryPassword,
        DateTimeOffset? WaitingUntil, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt, RoleSummaryDto RoleSummary);
    public sealed record AccountPageDto(IReadOnlyList<InstanceAccountDto> Items, string? NextCursor, int Total);
    public sealed record AccountDetailDto(InstanceAccountDto Account, IReadOnlyList<SiteRolesDto> Sites);
    public sealed record AccountCreateRequest(string? Username, string? DisplayName, string? Email, bool InstanceAdministrator = false);
    public sealed record AccountChangeRequest(string? DisplayName, string? Email, bool? Disabled, bool? InstanceAdministrator);
    public sealed record NewAccountDto(InstanceAccountDto Account, string TemporaryPassword);
    public sealed record TemporaryPasswordDto(string TemporaryPassword);
    public sealed record RoleAssignmentRequest(IReadOnlyList<string>? Roles, AccountEntitlementsDto? Entitlements);
    public sealed record PolicyDto(bool PasswordSignIn, bool RequireTwoStep);
    /// <summary>Null: left out, which is refused. Read as "no" it would close sign-in or switch two-step off.</summary>
    public sealed record PolicyRequest(bool? PasswordSignIn, bool? RequireTwoStep);
    public sealed record SiteDto(string Code, string Name, DateTimeOffset CreatedAt);
    public sealed record SiteCreateRequest(string? Code, string? Name);
    public sealed record SiteChangeRequest(string? Name);

    public static IResult RootNeeded(HttpContext http) => Problems.Create(http, 403, "root_needed", "Forbidden.", "Only the root administrator can do this.");
    public static IResult OwnAccount(HttpContext http) => Problems.Conflict(http, "own_account", "You cannot do this to your own account.");
    private static IResult RootProtected(HttpContext http) => Problems.Conflict(http, "root_protected", "The root administrator cannot be disabled or deleted, and has every role.");
    private static IResult FromProvider(HttpContext http) => Problems.Conflict(http, "provider_account", "This account signs in through a provider. Change this at the provider.");
    public static IResult ValueRequired(HttpContext http, string field) => Problems.Invalid(http, "value_required", $"State {field} as true or false.");
    public static bool IsDuplicate(DbUpdateException e) => e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    /// <summary>The account in the address, and the refusal when this caller may not change it.</summary>
    private static async Task<(Account Account, IResult? Refusal)> ToChangeAsync(HttpContext http, CoveDbContext db, Guid id, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return (null!, Problems.NotFound(http));
        return (account, (account.IsRoot || account.IsInstanceAdministrator) && !http.Account().IsRoot ? RootNeeded(http) : null);
    }

    /// <summary>The refusal when this caller may not close a way in, or change what keeps it working: no instance administrator pushes another one out, or shuts the door behind themselves.</summary>
    /// <param name="provider">OwnProvider: signing in with a password.</param>
    /// <param name="closing">Nobody gets in this way afterwards.</param>
    public static async Task<IResult?> WayInRefusalAsync(HttpContext http, CoveDbContext db, string provider, bool closing, CancellationToken ct)
    {
        var caller = http.Account();
        if (caller.IsRoot) return null;
        if (closing && caller.Provider == provider) return OwnAccount(http);
        return await db.Accounts.AnyAsync(a => a.Provider == provider && a.IsInstanceAdministrator && !a.IsRoot && a.Id != caller.Id, ct) ? RootNeeded(http) : null;
    }

    /// <summary>
    /// The refusal when this caller may not add an authority: whoever has one that COVE trusts can stand in for every provider. So it needs root as soon as changing one of the
    /// providers would, because another instance administrator comes in through it.
    /// </summary>
    public static async Task<IResult?> AnyWayInRefusalAsync(HttpContext http, CoveDbContext db, CancellationToken ct)
    {
        var caller = http.Account();
        return !caller.IsRoot && await db.Accounts.AnyAsync(a => a.Provider != Account.OwnProvider && a.IsInstanceAdministrator && !a.IsRoot && a.Id != caller.Id, ct) ? RootNeeded(http) : null;
    }

    private static async Task<IReadOnlyList<InstanceAccountDto>> ShowAsync(CoveDbContext db, AccountViews views, IReadOnlyList<Account> accounts, DateTimeOffset now, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        var secrets = await db.AccountSecrets.AsNoTracking().Where(s => ids.Contains(s.AccountId)).Select(s => new { s.AccountId, TwoStep = s.TwoStepSecret != null, Temporary = s.TemporaryUntil != null }).ToDictionaryAsync(s => s.AccountId, ct);
        var waits = await db.SignInWaits.AsNoTracking().Where(w => w.AccountId != null && ids.Contains(w.AccountId.Value) && w.WaitUntil > now).GroupBy(w => w.AccountId!.Value).Select(g => new { g.Key, Until = g.Max(w => w.WaitUntil) }).ToDictionaryAsync(g => g.Key, g => g.Until, ct);
        var names = await views.ProviderNamesAsync(ct);
        var roles = await AccountViews.SummariesAsync(db, accounts, ct);
        var everywhere = accounts.Any(a => a.IsRoot) ? await db.Sites.CountAsync(ct) : 0;
        return [.. accounts.Select(a => new InstanceAccountDto(a.Id, a.Subject, a.Kind, a.Username, AccountViews.Provider(a, names), a.DisplayName, a.Email, a.IsRoot, a.IsRoot || a.IsInstanceAdministrator, a.Disabled,
            secrets.GetValueOrDefault(a.Id)?.TwoStep ?? false, secrets.GetValueOrDefault(a.Id)?.Temporary ?? false, waits.GetValueOrDefault(a.Id), a.CreatedAt, a.LastSignInAt,
            a.IsRoot ? new(everywhere, [], []) : roles.GetValueOrDefault(a.Id) ?? new(0, [], [])))];
    }

    private static async Task<AccountDetailDto> DetailAsync(CoveDbContext db, AccountViews views, Account account, DateTimeOffset now, CancellationToken ct) =>
        new((await ShowAsync(db, views, [account], now, ct))[0], await AccountViews.SitesAsync(db, account, ct));

    public static void Map(RouteGroupBuilder api)
    {
        var instance = api.MapGroup("/instance").LimitBody(RouteRules.SmallBody)
            .AnswerChangedAccount(3, http => Problems.Conflict(http, "account_changed", "This account changed at the same moment. Try again."));
        ProviderEndpoints.Map(instance);
        ServerCertificateEndpoints.Map(instance);

        instance.MapGet("/accounts", async (HttpContext http, CoveDbContext db, AccountViews views, Cursors cursors, TimeProvider clock, CancellationToken ct) =>
        {
            var query = http.Request.Query;
            string? kind = query["kind"], status = query["status"];
            if (!string.IsNullOrEmpty(kind) && kind is not (Account.Local or Account.External)) return Problems.Invalid(http, "invalid_filter", "kind is local or external.");
            if (!string.IsNullOrEmpty(status) && status is not ("active" or "disabled")) return Problems.Invalid(http, "invalid_filter", "status is active or disabled.");
            var key = Common.QueryKey(http, "accounts");
            if (!cursors.TryUnprotect(Guid.Empty, key, query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            var found = db.Accounts.AsNoTracking();
            if (Common.Bounded(query["search"], 200)?.Trim() is { Length: > 0 } search) found = found.Where(a => Search.Has(a.DisplayName, search) || Search.Has(a.Username, search) || Search.Has(a.Email, search));
            if (!string.IsNullOrEmpty(kind)) found = found.Where(a => a.Kind == kind);
            if (!string.IsNullOrEmpty(status)) { var disabled = status == "disabled"; found = found.Where(a => a.Disabled == disabled); }
            var total = await found.CountAsync(ct);
            if (raw is not null)
            {
                var (after, name) = (Guid.Parse(raw[..36]), raw[36..]);
                found = found.Where(a => string.Compare(a.DisplayName, name) > 0 || (a.DisplayName == name && a.Id.CompareTo(after) > 0));
            }
            var limit = Common.Limit(http);
            var rows = await found.OrderBy(a => a.DisplayName).ThenBy(a => a.Id).Take(limit + 1).ToListAsync(ct);
            var page = rows.Take(limit).ToList();
            return Results.Ok(new AccountPageDto(await ShowAsync(db, views, page, clock.GetUtcNow(), ct), rows.Count > limit ? cursors.Protect(Guid.Empty, key, page[^1].Id.ToString("D") + page[^1].DisplayName) : null, total));
        });

        instance.MapPost("/accounts", async (AccountCreateRequest body, HttpContext http, CoveDbContext db, SiteContext site, AccountViews views, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.InstanceAdministrator && !http.Account().IsRoot) return RootNeeded(http);
            var username = body.Username?.Trim();
            if (!AccountRules.IsUsername(username)) return Problems.Invalid(http, "invalid_username", AccountRules.UsernameWords);
            if (AccountRules.Name(body.DisplayName) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            if (!AccountRules.TryEmail(body.Email, out var email)) return Problems.Invalid(http, "invalid_email", AccountRules.EmailWords);
            IResult Taken() => Problems.Conflict(http, "username_taken", "Another account has this username.");
            if (await db.Accounts.AnyAsync(a => a.Username == username, ct)) return Taken();
            var (now, id, password) = (clock.GetUtcNow(), Guid.CreateVersion7(), SecretCode.New());
            var account = new Account { Id = id, Kind = Account.Local, Username = username, Provider = Account.OwnProvider, Subject = Account.SubjectOf(id), DisplayName = name, Email = email, IsInstanceAdministrator = body.InstanceAdministrator, CreatedAt = now };
            db.Accounts.Add(account);
            db.AccountSecrets.Add(new AccountSecret { AccountId = id, PasswordHash = Passwords.Hash(password), TemporaryUntil = now + AccountRules.TemporaryPassword });
            db.AuditEvents.Add(Audit.Event(site, now, "account.created", "account", id.ToString(), http.TraceIdentifier, new { kind = account.Kind, username, instanceAdministrator = account.IsInstanceAdministrator }));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicate(e)) { return Taken(); }
            return Results.Json(new NewAccountDto((await ShowAsync(db, views, [account], now, ct))[0], password), statusCode: 201);
        });

        instance.MapGet("/accounts/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, AccountViews views, TimeProvider clock, CancellationToken ct) =>
            await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } account ? Results.Ok(await DetailAsync(db, views, account, clock.GetUtcNow(), ct)) : Problems.NotFound(http));

        instance.MapPatch("/accounts/{id:guid}", async (Guid id, AccountChangeRequest body, HttpContext http, CoveDbContext db, SiteContext site, AccountViews views, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            if (body.InstanceAdministrator is not null && !http.Account().IsRoot) return RootNeeded(http);
            if (account.IsRoot && (body.Disabled == true || body.InstanceAdministrator == false)) return RootProtected(http);
            if (body.Disabled == true && account.Id == http.Account().Id) return OwnAccount(http);
            if (account.Kind != Account.Local && (body.DisplayName is not null || body.Email is not null)) return FromProvider(http);
            if (body.DisplayName is not null)
            {
                if (AccountRules.Name(body.DisplayName) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
                account.DisplayName = name;
            }
            if (body.Email is not null)
            {
                if (!AccountRules.TryEmail(body.Email, out var email)) return Problems.Invalid(http, "invalid_email", AccountRules.EmailWords);
                account.Email = email;
            }
            var changed = db.ChangeTracker.HasChanges();
            var now = clock.GetUtcNow();
            void Record(string action, object details) => db.AuditEvents.Add(Audit.Event(site, now, action, "account", id.ToString(), http.TraceIdentifier, details));
            if (changed) Record("account.changed", new { username = account.Username, name = account.DisplayName });
            if (body.Disabled is { } disabled && disabled != account.Disabled)
            {
                account.Disabled = disabled;
                account.SessionStamp = Guid.NewGuid(); // so that switching it on again does not bring an old session back
                Record(disabled ? "account.disabled" : "account.enabled", new { username = account.Username, name = account.DisplayName });
            }
            if (body.InstanceAdministrator is { } administrator && administrator != account.IsInstanceAdministrator)
            {
                account.IsInstanceAdministrator = administrator;
                Record("account.changed", new { username = account.Username, name = account.DisplayName, instanceAdministrator = administrator });
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(await DetailAsync(db, views, account, now, ct));
        });

        instance.MapDelete("/accounts/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, SiteWork work, Providers all, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            if (account.IsRoot) return RootProtected(http);
            if (account.Id == http.Account().Id) return OwnAccount(http);
            // The provider goes on letting this person in, and COVE makes an account for everyone it does not know: with this one gone, so is what keeps them out.
            if (account is { Kind: Account.External, Disabled: true } && await all.FindAsync(account.Provider, ct) is not null)
                return Problems.Conflict(http, "disabled_provider_account", "Keep this account disabled to keep this person out. Without it they could sign in through the provider again, as someone new.");
            await RemoveAsync(db, site, work, [account], clock, http, ct);
            return Results.NoContent();
        });

        instance.MapPost("/accounts/{id:guid}/reset-password", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            if (account.Kind != Account.Local) return FromProvider(http);
            if (account.Id == http.Account().Id) return OwnAccount(http);
            var password = await SetTemporaryPasswordAsync(db, account, clock.GetUtcNow(), ct);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.password_reset", "account", id.ToString(), http.TraceIdentifier, new { username = account.Username }));
            await db.SaveChangesAsync(ct);
            await waits.ClearAsync(id, ct);
            return Results.Ok(new TemporaryPasswordDto(password));
        });

        instance.MapPost("/accounts/{id:guid}/reset-two-step", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            if (account.Kind != Account.Local) return FromProvider(http);
            if (account.Id == http.Account().Id) return OwnAccount(http);
            var secret = await db.AccountSecrets.SingleAsync(s => s.AccountId == id, ct);
            if (secret.TwoStepSecret is null) return Problems.Conflict(http, "two_step_off", "Two-step sign-in is not on.");
            ProfileEndpoints.SwitchTwoStepOff(secret);
            account.SessionStamp = Guid.NewGuid();
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "twoStep.reset", "account", id.ToString(), http.TraceIdentifier, new { username = account.Username }));
            await db.SaveChangesAsync(ct);
            await waits.ClearAsync(id, ct);
            return Results.NoContent();
        });

        instance.MapPost("/accounts/{id:guid}/clear-wait", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, SignInWaits waits, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            var cleared = await waits.ClearAsync(id, ct);
            if (account.Username is { } username) cleared += await db.SignInWaits.Where(w => w.Key == SignInWaits.ForUsername(username)).ExecuteDeleteAsync(ct); // from before the account existed
            if (cleared > 0)
            {
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.wait_cleared", "account", id.ToString(), http.TraceIdentifier, new { username = account.Username }));
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });

        instance.MapPut("/accounts/{id:guid}/sites/{code}", async (Guid id, string code, RoleAssignmentRequest body, HttpContext http, CoveDbContext db, SiteWork work, AccountViews views, TimeProvider clock, CancellationToken ct) =>
        {
            var (account, refusal) = await ToChangeAsync(http, db, id, ct);
            if (refusal is not null) return refusal;
            if (account.IsRoot) return RootProtected(http);
            if (await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Code == code, ct) is not { } target) return Problems.NotFound(http);
            var roles = (body.Roles ?? []).Distinct(StringComparer.Ordinal).ToList();
            if (body.Roles is null || body.Entitlements is not { } wanted || roles.Exists(r => !SiteWork.HumanRoles.Contains(r, StringComparer.Ordinal))) return Problems.Invalid(http, "invalid_role", "One of these is not a role.");
            var now = clock.GetUtcNow();
            await work.InAsync(target.Id, http.Account().Subject, "user", async (inSite, context) =>
            {
                var has = await CoveDbContext.BindingsOf(inSite.RoleBindings.Where(b => b.SiteId == target.Id), account.Provider, "user", account.Subject).ToListAsync(ct);
                void Record(string action, string role) => inSite.AuditEvents.Add(Audit.Event(context, now, action, "role", $"{role} for user {account.Subject}", http.TraceIdentifier,
                    new { kind = "user", role, subject = account.Subject, name = account.DisplayName, provider = account.Provider, evidence = wanted.Evidence, export = wanted.Export, approval = wanted.Approval }));
                foreach (var old in has.Where(b => !roles.Contains(b.Role, StringComparer.Ordinal))) { inSite.RoleBindings.Remove(old); Record("role.removed", old.Role); }
                foreach (var role in roles)
                {
                    var binding = has.Find(b => b.Role == role);
                    if (binding is not null && (binding.EvidenceEntitlement, binding.ExportEntitlement, binding.ApprovalEntitlement) == (wanted.Evidence, wanted.Export, wanted.Approval)) continue;
                    Record(binding is null ? "role.granted" : "role.changed", role);
                    if (binding is null) inSite.RoleBindings.Add(binding = new RoleBinding { SiteId = target.Id, Provider = account.Provider, SubjectKind = "user", Subject = account.Subject, Role = role, CreatedAt = now });
                    (binding.DisplayName, binding.EvidenceEntitlement, binding.ExportEntitlement, binding.ApprovalEntitlement) = (account.DisplayName, wanted.Evidence, wanted.Export, wanted.Approval);
                }
                return await inSite.SaveChangesAsync(ct);
            });
            return Results.Ok(await DetailAsync(db, views, account, now, ct));
        });

        instance.MapGet("/sign-in-policy", async (CoveDbContext db, CancellationToken ct) => Results.Ok(await db.InstanceState.Select(s => new PolicyDto(s.PasswordSignIn, s.RequireTwoStep)).SingleAsync(ct)));
        instance.MapPut("/sign-in-policy", async (PolicyRequest body, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.PasswordSignIn is not { } passwords) return ValueRequired(http, "passwordSignIn");
            if (body.RequireTwoStep is not { } twoStep) return ValueRequired(http, "requireTwoStep");
            var state = await db.InstanceState.SingleAsync(ct);
            var switchedOff = state.PasswordSignIn && !passwords;
            if (switchedOff && await WayInRefusalAsync(http, db, Account.OwnProvider, true, ct) is { } refusal) return refusal;
            (state.PasswordSignIn, state.RequireTwoStep) = (passwords, twoStep);
            if (db.ChangeTracker.HasChanges()) db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "signInPolicy.changed", "signInPolicy", null, http.TraceIdentifier, new { passwordSignIn = passwords, requireTwoStep = twoStep }));
            await db.SaveChangesAsync(ct);
            if (switchedOff) await EndSessionsAsync(db, Account.OwnProvider, ct);
            return Results.Ok(new PolicyDto(passwords, twoStep));
        });

        instance.MapGet("/sites", async (CoveDbContext db, CancellationToken ct) => Results.Ok(new { items = await db.Sites.AsNoTracking().OrderBy(s => s.Code).Select(s => new SiteDto(s.Code, s.Name, s.CreatedAt)).ToListAsync(ct) }));
        instance.MapPost("/sites", async (SiteCreateRequest body, HttpContext http, CoveDbContext db, SiteContext site, SiteWork work, TimeProvider clock, CancellationToken ct) =>
        {
            if (!AccountRules.IsSiteCode(body.Code)) return Problems.Invalid(http, "invalid_site_code", "Use small letters, digits and hyphens, 63 at most.");
            if (AccountRules.Name(body.Name) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            IResult Exists() => Problems.Conflict(http, "site_exists", "There is a site with this code.");
            if (await db.Sites.AnyAsync(s => s.Code == body.Code, ct)) return Exists();
            var now = clock.GetUtcNow();
            var made = new Site { Code = body.Code!, Name = name, CreatedAt = now };
            db.Sites.Add(made);
            db.AuditEvents.Add(Audit.Event(site, now, "site.created", "site", made.Code, http.TraceIdentifier, new { code = made.Code, name }));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicate(e)) { return Exists(); }
            await work.PrepareAsync(made.Id, "system", "system", now, ct);
            return Results.Json(new NamedSiteDto(made.Code, made.Name), statusCode: 201);
        });
        instance.MapPut("/sites/{code}", async (string code, SiteChangeRequest body, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.Sites.FirstOrDefaultAsync(s => s.Code == code, ct) is not { } found) return Problems.NotFound(http);
            if (AccountRules.Name(body.Name) is not { } name) return Problems.Invalid(http, "invalid_name", AccountRules.NameWords);
            if (found.Name != name)
            {
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "site.renamed", "site", found.Code, http.TraceIdentifier, new { code = found.Code, name, previousName = found.Name }));
                found.Name = name;
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new NamedSiteDto(found.Code, found.Name));
        });

        instance.MapGet("/audit-events", async (HttpContext http, GovernanceQueries q, Cursors cursors, CancellationToken ct) =>
        {
            if (!cursors.TryUnprotect(Guid.Empty, "instance-audit", http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            Keyset? after = raw?.Split('|') is [var ticks, var id] ? new Keyset(long.Parse(ticks, CultureInfo.InvariantCulture), Guid.Parse(id)) : null;
            return Results.Ok(await q.InstanceAuditAsync(after, Common.Limit(http), (at, last) => cursors.Protect(Guid.Empty, "instance-audit", at.UtcTicks.ToString(CultureInfo.InvariantCulture) + "|" + last), ct));
        });
    }

    /// <summary>A password that COVE makes, that works for a week and that has to be replaced at the first sign-in. Ends the account's sessions. The caller saves.</summary>
    public static async Task<string> SetTemporaryPasswordAsync(CoveDbContext db, Account account, DateTimeOffset now, CancellationToken ct)
    {
        var password = SecretCode.New();
        var secret = await db.AccountSecrets.SingleAsync(s => s.AccountId == account.Id, ct);
        (secret.PasswordHash, secret.TemporaryUntil) = (Passwords.Hash(password), now + AccountRules.TemporaryPassword);
        account.SessionStamp = Guid.NewGuid();
        return password;
    }

    /// <summary>Of everyone who signs in this way, but not of root.</summary>
    public static Task EndSessionsAsync(CoveDbContext db, string provider, CancellationToken ct)
    {
        var stamp = Guid.NewGuid();
        return db.Accounts.Where(a => a.Provider == provider && !a.IsRoot).ExecuteUpdateAsync(s => s.SetProperty(a => a.SessionStamp, stamp), ct);
    }

    /// <summary>Switches the accounts off first, so that nothing half done lets anyone in, then takes the roles, the report schedules and the accounts away.</summary>
    public static async Task RemoveAsync(CoveDbContext db, SiteContext site, SiteWork work, IReadOnlyList<Account> accounts, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var account in accounts) (account.Disabled, account.SessionStamp) = (true, Guid.NewGuid());
        await db.SaveChangesAsync(ct);
        var sites = await db.Sites.Select(s => s.Id).ToListAsync(ct);
        foreach (var account in accounts) await work.RemoveFromSitesAsync(sites, account.Provider, account.Subject, http.Account().Subject, now, http.TraceIdentifier, clock, ct);
        var ids = accounts.Select(a => a.Id).ToList();
        await db.SignInWaits.Where(w => w.AccountId != null && ids.Contains(w.AccountId.Value)).ExecuteDeleteAsync(ct);
        db.AccountSecrets.RemoveRange(await db.AccountSecrets.Where(s => ids.Contains(s.AccountId)).ToListAsync(ct));
        foreach (var account in accounts)
        {
            db.Accounts.Remove(account);
            db.AuditEvents.Add(Audit.Event(site, now, "account.deleted", "account", account.Id.ToString(), http.TraceIdentifier, new { kind = account.Kind, username = account.Username, name = account.DisplayName, provider = account.Provider }));
        }
        await db.SaveChangesAsync(ct);
    }
}
