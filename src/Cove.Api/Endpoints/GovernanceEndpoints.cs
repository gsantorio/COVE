using System.Globalization;
using Cove.Api.Auth;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;

namespace Cove.Api.Endpoints;

/// <summary>Who may do what in the site, and what was done. Read only.</summary>
public static class GovernanceEndpoints
{
    public sealed record PermissionDto(string Code, string Text, IReadOnlyList<string> Roles);
    public sealed record RolesDto(IReadOnlyList<string> Roles, IReadOnlyList<PermissionDto> Permissions);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/audit-events", async (HttpContext http, GovernanceQueries q, Cursors cursors, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var kind = Common.Bounded(http.Request.Query["kind"], 40);
            if (kind is not null && !GovernanceQueries.Kinds.ContainsKey(kind)) return Problems.Invalid(http, "invalid_filter", "kind is not a known value.");
            var access = http.Access();
            var key = Common.QueryKey(http, "audit-events");
            if (!cursors.TryUnprotect(access, key, http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            Keyset? after = null;
            if (raw is not null) { var parts = raw.Split('|'); after = new Keyset(long.Parse(parts[0], CultureInfo.InvariantCulture), Guid.Parse(parts[1])); }
            return Results.Ok(await q.AuditAsync(w.Value!.From, w.Value.To, Common.Bounded(http.Request.Query["who"], 200)?.Trim(), kind, after, Common.Limit(http),
                (at, id) => cursors.Protect(access, key, at.UtcTicks.ToString(CultureInfo.InvariantCulture) + "|" + id), ct));
        }).Require(Permissions.ReadAudit);

        api.MapGet("/access/people", async (GovernanceQueries q, AccountViews views, CancellationToken ct) =>
            Results.Ok(await q.PeopleAsync(await views.ProviderNamesAsync(ct), ct))).Require(Permissions.ReadPeople);

        // The rules, not the people: every signed-in person may read what each role allows.
        api.MapGet("/access/roles", () => Results.Ok(new RolesDto([.. Roles.All.Where(r => r != Roles.Machine)],
            [.. Permissions.All.Select(p => new PermissionDto(p.Code, p.Text, p.Roles))]))).Require(Permissions.ReadAggregates);
    }
}
