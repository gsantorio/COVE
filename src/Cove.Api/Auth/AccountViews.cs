using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

public sealed record ProviderRefDto(string Code, string Name);
public sealed record AccountIdentityDto(Guid Id, string Kind, string? Username, ProviderRefDto? Provider, bool Root, bool InstanceAdministrator, bool TwoStep);
public sealed record NamedSiteDto(string Code, string Name);
public sealed record GroupRoleDto(string Group, string? DisplayName, string Role, AccountEntitlementsDto Entitlements);
/// <param name="Roles">Every role, whichever way it comes. The same for <paramref name="Entitlements"/>: only for showing, never to be sent back.</param>
/// <param name="Own">Given to the account itself. With <paramref name="OwnEntitlements"/> this is all that the write route sets.</param>
public sealed record SiteRolesDto(NamedSiteDto Site, IReadOnlyList<string> Roles, AccountEntitlementsDto Entitlements, IReadOnlyList<string> Own, AccountEntitlementsDto OwnEntitlements, IReadOnlyList<string> Groups, IReadOnlyList<GroupRoleDto> FromGroups);
/// <summary>An account's roles in short, for the list.</summary>
public sealed record RoleSummaryDto(int Sites, IReadOnlyList<string> Own, IReadOnlyList<string> FromGroups);

/// <summary>What the API says about an account. Every read runs in no site, with a connection of its own, because a caller may be working in one.</summary>
public sealed class AccountViews(SiteWork work, ProviderCache cache)
{
    /// <summary>The names on the buttons, by code. Removed providers are left out.</summary>
    public Task<IReadOnlyDictionary<string, string>> ProviderNamesAsync(CancellationToken ct) => work.InAsync<IReadOnlyDictionary<string, string>>(null, "system", "system", async (db, _) =>
    {
        var names = await db.SignInProviders.AsNoTracking().Where(p => p.RemovedAt == null).ToDictionaryAsync(p => p.Code, p => p.Name, ct);
        if (cache.FromSettings is { } own) names[own.Code] = own.Name;
        return names;
    });

    public static ProviderRefDto? Provider(Account account, IReadOnlyDictionary<string, string> names) =>
        account.Kind == Account.Local ? null : new(account.Provider, names.GetValueOrDefault(account.Provider, account.Provider));

    public async Task<AccountIdentityDto?> IdentityAsync(Account? account, CancellationToken ct)
    {
        if (account is null) return null;
        if (account.Kind != Account.Local) return Identity(account, false, await ProviderNamesAsync(ct));
        return Identity(account, await work.InAsync(null, "system", "system", (db, _) => db.AccountSecrets.AnyAsync(s => s.AccountId == account.Id && s.TwoStepSecret != null, ct)), new Dictionary<string, string>());
    }

    public static AccountIdentityDto Identity(Account a, bool twoStep, IReadOnlyDictionary<string, string> names) =>
        new(a.Id, a.Kind, a.Username, Provider(a, names), a.IsRoot, a.IsRoot || a.IsInstanceAdministrator, twoStep);

    /// <summary>The roles this account has, by site, and where they come from. Call it with no site in scope.</summary>
    public static async Task<IReadOnlyList<SiteRolesDto>> SitesAsync(CoveDbContext db, Account account, CancellationToken ct)
    {
        var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(ct);
        if (account.IsRoot)
            return [.. sites.Select(s => new SiteRolesDto(new(s.Code, s.Name), [.. SiteWork.HumanRoles.Order(StringComparer.Ordinal)], new(true, true, true), [], new(false, false, false), [], []))];
        var bindings = await db.RoleBindingsOfAsync("user", account.Subject, AccountSessions.Groups(account), account.Provider, ct);
        return [.. sites.Select(s => (Site: s, All: bindings.Where(b => b.SiteId == s.Id).ToList())).Where(x => x.All.Count > 0).Select(x =>
        {
            var (own, groups) = (x.All.Where(b => b.SubjectKind == "user").ToList(), x.All.Where(b => b.SubjectKind == "group").OrderBy(b => b.Subject, StringComparer.Ordinal).ThenBy(b => b.Role, StringComparer.Ordinal).ToList());
            return new SiteRolesDto(new(x.Site.Code, x.Site.Name), RolesIn(x.All), EntitlementsIn(x.All), RolesIn(own), EntitlementsIn(own),
                [.. groups.Select(b => b.Subject).Distinct()], [.. groups.Select(b => new GroupRoleDto(b.Subject, b.DisplayName, b.Role, EntitlementsIn([b])))]);
        })];
    }

    private static IReadOnlyList<string> RolesIn(IReadOnlyList<RoleBinding> bindings) => [.. bindings.Select(b => b.Role).Distinct().Order(StringComparer.Ordinal)];
    private static AccountEntitlementsDto EntitlementsIn(IReadOnlyList<RoleBinding> bindings) => new(bindings.Any(b => b.EvidenceEntitlement), bindings.Any(b => b.ExportEntitlement), bindings.Any(b => b.ApprovalEntitlement));

    private sealed record RoleOf(Guid Account, Guid Site, string Kind, string Role);

    /// <summary>The roles of a page of accounts, in one question to the database. Root is left out: it has every role. Call it with no site in scope.</summary>
    public static async Task<IReadOnlyDictionary<Guid, RoleSummaryDto>> SummariesAsync(CoveDbContext db, IReadOnlyList<Account> accounts, CancellationToken ct)
    {
        var asked = accounts.Where(a => !a.IsRoot).ToList();
        if (asked.Count == 0) return new Dictionary<Guid, RoleSummaryDto>();
        Guid[] ids = [.. asked.Select(a => a.Id)];
        string[] subjects = [.. asked.Select(a => a.Subject)], providers = [.. asked.Select(a => a.Provider)], groups = [.. asked.Select(a => a.GroupsJson ?? "[]")];
        var found = await db.Database.SqlQuery<RoleOf>($"""
            SELECT DISTINCT a.id AS "Account", b."SiteId" AS "Site", b."SubjectKind" AS "Kind", b."Role"
            FROM unnest({ids}, {subjects}, {providers}, {groups}) AS a(id, subject, provider, groups)
            CROSS JOIN LATERAL public."RoleBindingsOf"('user', a.subject, ARRAY(SELECT jsonb_array_elements_text(a.groups::jsonb)), a.provider) AS b
            """).ToListAsync(ct);
        return found.GroupBy(r => r.Account).ToDictionary(g => g.Key, g => new RoleSummaryDto(g.Select(r => r.Site).Distinct().Count(),
            [.. g.Where(r => r.Kind == "user").Select(r => r.Role).Distinct().Order(StringComparer.Ordinal)], [.. g.Where(r => r.Kind == "group").Select(r => r.Role).Distinct().Order(StringComparer.Ordinal)]));
    }
}
