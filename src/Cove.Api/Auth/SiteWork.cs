using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// Accounts and providers belong to no site, and their tables cannot be changed while one is in scope; role bindings belong to one, and cannot be
/// changed without it. Work that touches both does the part in a site here, with a connection of its own.
/// </summary>
public sealed class SiteWork(IServiceScopeFactory scopes)
{
    public static readonly IReadOnlyList<string> HumanRoles = [.. Roles.All.Where(r => r != Roles.Machine)];

    /// <param name="site">Null: in no site.</param>
    public async Task<T> InAsync<T>(Guid? site, string actor, string actorKind, Func<CoveDbContext, ISiteContext, Task<T>> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SiteContext>();
        context.Set(site, actor, actorKind);
        return await work(scope.ServiceProvider.GetRequiredService<CoveDbContext>(), context);
    }

    /// <summary>
    /// What every new site starts with. The console has no page for the coverage rule, and without one no system could ever count as covered: a system is
    /// covered while its newest scan is under a week old. Safe to repeat.
    /// </summary>
    public async Task PrepareAsync(Guid site, string actor, string actorKind, DateTimeOffset now, CancellationToken ct)
    {
        var root = await InAsync(null, actor, actorKind, (db, _) => db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.IsRoot, ct)); // a site does not know who that is
        await InAsync(site, actor, actorKind, async (db, _) =>
        {
            if (!await db.CoverageRequirements.AnyAsync(ct)) db.CoverageRequirements.Add(new CoverageRequirement { Area = "scanner", FreshnessHours = 7 * 24 });
            if (root is not null) await AddRootAsync(db, root, site, now, ct);
            return await db.SaveChangesAsync(ct);
        });
    }

    /// <summary>
    /// Root has every role in every site by right (AccessResolver). The bindings written here say the same for those who read bindings: the People page of the site,
    /// and the worker that checks whether someone may still have a report.
    /// </summary>
    private static async Task AddRootAsync(CoveDbContext db, Account root, Guid site, DateTimeOffset now, CancellationToken ct)
    {
        var has = await db.RoleBindings.Where(b => b.SiteId == site && b.Provider == root.Provider && b.SubjectKind == "user" && b.Subject == root.Subject).Select(b => b.Role).ToListAsync(ct);
        foreach (var role in HumanRoles.Except(has))
            db.RoleBindings.Add(new RoleBinding { SiteId = site, Provider = root.Provider, SubjectKind = "user", Subject = root.Subject, DisplayName = root.DisplayName, Role = role, EvidenceEntitlement = true, ExportEntitlement = true, ApprovalEntitlement = true, CreatedAt = now });
    }

    /// <summary>For root's sign-in: a site that was made in another way, by <c>grant</c> for example, gets its bindings too.</summary>
    public async Task PrepareAllAsync(IReadOnlyList<Guid> sites, string actor, string actorKind, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var site in sites) await PrepareAsync(site, actor, actorKind, now, ct);
    }

    /// <summary>For an account that is being deleted: takes its roles away and stops its report schedules, in every site, and records it there.</summary>
    public async Task RemoveFromSitesAsync(IReadOnlyList<Guid> sites, string provider, string subject, string actor, DateTimeOffset now, string? requestId, TimeProvider clock, CancellationToken ct)
    {
        foreach (var site in sites)
            await InAsync(site, actor, "user", async (db, context) =>
            {
                var bindings = await CoveDbContext.BindingsOf(db.RoleBindings.Where(b => b.SiteId == site), provider, "user", subject).ToListAsync(ct);
                foreach (var b in bindings)
                {
                    db.RoleBindings.Remove(b);
                    db.AuditEvents.Add(Audit.Event(context, now, "role.removed", "role", $"{b.Role} for user {subject}", requestId, new { kind = "user", role = b.Role, subject, provider }));
                }
                await new Cove.Reporting.ReportSchedules(db, context, clock).StopAllOfAsync(subject, ct);
                return await db.SaveChangesAsync(ct);
            });
    }
}
