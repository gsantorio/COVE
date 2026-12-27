using System.Globalization;
using Cove.Api.Auth;
using Cove.Data.Queries;

namespace Cove.Api.Endpoints;

public static class Common
{
    public sealed record ParseResult<T>(T? Value, IResult? Error);

    /// <summary>Parses the shared window parameters. `from` is inclusive, `to` exclusive, both UTC. `asOf` defaults to now.</summary>
    public static ParseResult<QueryWindow> Window(HttpContext http, TimeProvider clock)
    {
        var q = http.Request.Query;
        if (!TryTime(q["from"], out var from) || !TryTime(q["to"], out var to) || !TryTime(q["asOf"], out var asOf))
            return new(null, Problems.Invalid(http, "invalid_time", "from, to and asOf must be ISO 8601 timestamps with an explicit offset or Z."));
        if (from is not null && to is not null && to <= from)
            return new(null, Problems.Invalid(http, "invalid_window", "to must be later than from."));
        return new(new QueryWindow(from?.ToUniversalTime(), to?.ToUniversalTime(), (asOf ?? clock.GetUtcNow()).ToUniversalTime()), null);
    }

    public static bool TryTime(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        // An explicit zone is required: a bare local time would be ambiguous.
        if (!(text.EndsWith('Z') || text.EndsWith('z') || text.LastIndexOfAny(['+', '-']) > text.IndexOf('T'))) return false;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) return false;
        value = parsed;
        return true;
    }

    /// <summary>An ID to filter by. A value that is no ID is refused: leaving the filter out would answer with everything.</summary>
    public static bool TryId(HttpContext http, string name, out Guid? id, out IResult? refused)
    {
        (id, refused) = (null, null);
        var text = http.Request.Query[name].ToString();
        if (text.Length == 0) return true;
        if (Guid.TryParse(text, out var parsed)) { id = parsed; return true; }
        refused = Problems.Invalid(http, "invalid_filter", name + " must be a UUID.");
        return false;
    }

    public static int Limit(HttpContext http) =>
        int.TryParse(http.Request.Query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 200) : 50;

    public static string? Bounded(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;

    /// <summary>Canonical text of the filters a cursor is bound to.</summary>
    public static string QueryKey(HttpContext http, string route) =>
        route + "?" + string.Join('&', http.Request.Query.Where(p => p.Key is not ("cursor" or "limit")).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));

    /// <summary>One of these is enough. The refusal names the first.</summary>
    public static RouteHandlerBuilder RequireAny(this RouteHandlerBuilder builder, params string[] permissions) =>
        builder.AddEndpointFilter(async (ctx, next) =>
            permissions.Any(ctx.HttpContext.Access().Has) ? await next(ctx) : Problems.Forbidden(ctx.HttpContext, Permissions.Needs(permissions[0])));

    public static RouteHandlerBuilder Require(this RouteHandlerBuilder builder, string permission) =>
        builder.AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.Access().Has(permission) ? await next(ctx) : Problems.Forbidden(ctx.HttpContext, Permissions.Needs(permission)));
}
