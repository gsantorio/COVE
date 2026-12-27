using Cove.Api.Auth;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;

namespace Cove.Api.Endpoints;

/// <summary>Cryptography lists (CBOMs) in one place: suppliers' bills, code reviews, and the list COVE makes for each system.</summary>
public static class CbomEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cboms", async (HttpContext http, CbomQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var query = http.Request.Query;
            var w = Window(http, clock);
            if (w.Error is not null) return w.Error;
            var kind = query["kind"].ToString() is { Length: > 0 } k ? k : null;
            if (kind is not null && !CbomKind.All.Contains(kind)) return UnknownKind(http);
            Guid? service = null;
            if (query["serviceId"].ToString() is { Length: > 0 } text)
            {
                if (!Guid.TryParse(text, out var id)) return Problems.Invalid(http, "invalid_filter", "serviceId is not an ID.");
                service = id;
            }
            return Results.Ok(await q.ListAsync(Rights(http), w.Value!, kind, service, Common.Bounded(query["search"], 200), ct));
        }).RequireAny(Permissions.ReadDetail, Permissions.ReadCode);

        api.MapGet("/cboms/compare", CompareAsync).RequireAny(Permissions.ReadDetail, Permissions.ReadCode);

        api.MapGet("/cboms/{kind}/{id:guid}", async (string kind, Guid id, HttpContext http, CbomQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            if (!CbomKind.All.Contains(kind)) return UnknownKind(http);
            var w = Window(http, clock);
            return w.Error ?? (await q.DetailAsync(Rights(http), kind, id, w.Value!, ct) is { } found ? Results.Ok(found) : Problems.NotFound(http));
        }).RequireAny(Permissions.ReadDetail, Permissions.ReadCode);

        api.MapGet("/cboms/{kind}/{id:guid}/export", ExportAsync).RequireAny(Permissions.ReadDetail, Permissions.ReadCode);
    }

    private static CbomRights Rights(HttpContext http) => new(http.Access().Has(Permissions.ReadDetail), http.Access().Has(Permissions.ReadCode), http.Access().Export);

    /// <summary>
    /// The window of a system's list as of a date. A window that goes on after that date ends there and keeps its length. So the same question on
    /// two dates looks at two stretches of time, and what was no longer seen in the later one is gone.
    /// </summary>
    private static QueryWindow Ending(QueryWindow w, DateTimeOffset? asOf, DateTimeOffset now)
    {
        if (asOf?.ToUniversalTime() is not { } end) return w;
        var to = w.To ?? now;
        return end >= to ? w with { AsOf = end } : new(w.From is { } from && to - from < end - DateTimeOffset.MinValue ? end - (to - from) : null, end, end);
    }

    private static Common.ParseResult<QueryWindow> Window(HttpContext http, TimeProvider clock)
    {
        var w = Common.Window(http, clock);
        // Common.Window has read asOf already, so it can be read here.
        return w.Error is not null || !Common.TryTime(http.Request.Query["asOf"], out var asOf) ? w : Possible(http, Ending(w.Value!, asOf, clock.GetUtcNow()));
    }

    /// <summary>A window without an end goes on until the knowledge date. One that starts after that holds nothing, and an empty list would read as an answer.</summary>
    private static Common.ParseResult<QueryWindow> Possible(HttpContext http, QueryWindow w) =>
        w.From >= (w.To ?? w.AsOf) ? new(null, Problems.Invalid(http, "invalid_window", "from must be before the end of the window, and before asOf when no end is given.")) : new(w, null);

    private static IResult UnknownKind(HttpContext http) => Problems.Invalid(http, "invalid_kind", "kind is supplier, code or system.");

    /// <summary>The CycloneDX version of a download. 1.6 when none is asked for: more tools read it.</summary>
    internal static bool TrySpec(HttpContext http, out string spec) => CycloneDxSchemas.IsSupported(spec = http.Request.Query["specVersion"].ToString() is { Length: > 0 } asked ? asked : CycloneDxSchemas.V16);
    internal static IResult UnknownSpec(HttpContext http) => Problems.Invalid(http, "bom_not_exportable", "Choose CycloneDX 1.6 or 1.7.");

    private static async Task<IResult> CompareAsync(HttpContext http, CbomQueries q, TimeProvider clock, CancellationToken ct)
    {
        var w = Common.Window(http, clock);
        if (w.Error is not null) return w.Error;
        var now = clock.GetUtcNow();
        var sides = new List<(string Kind, Guid Id, QueryWindow Window)>();
        foreach (var side in new[] { "left", "right" })
        {
            var kind = http.Request.Query[side + "Kind"].ToString();
            if (!CbomKind.All.Contains(kind)) return UnknownKind(http);
            if (!Guid.TryParse(http.Request.Query[side + "Id"], out var id)) return Problems.Invalid(http, "invalid_filter", $"{side}Id is not an ID.");
            if (!Common.TryTime(http.Request.Query[side + "AsOf"], out var asOf)) return Problems.Invalid(http, "invalid_time", $"{side}AsOf must be an ISO 8601 timestamp with an explicit offset or Z.");
            var ending = Possible(http, Ending(w.Value! with { AsOf = now }, asOf, now));
            if (ending.Error is not null) return ending.Error;
            sides.Add((kind, id, ending.Value!));
        }
        var rights = Rights(http);
        return await q.FindAsync(rights, sides[0].Kind, sides[0].Id, sides[0].Window, ct) is { } left && await q.FindAsync(rights, sides[1].Kind, sides[1].Id, sides[1].Window, ct) is { } right
            ? Results.Ok(CbomQueries.Compare(left, right)) : Problems.NotFound(http);
    }

    private static async Task<IResult> ExportAsync(string kind, Guid id, HttpContext http, CbomQueries q, InventoryQueries bills, CodeScanQueries reviews, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        if (!CbomKind.All.Contains(kind)) return UnknownKind(http);
        if (!http.Access().Export) return Problems.Forbidden(http, "Downloading a cryptography list needs an account that may create and download reports.");
        if (!TrySpec(http, out var spec)) return UnknownSpec(http);
        var w = Window(http, clock);
        if (w.Error is not null) return w.Error;
        // Whether the list exists for this caller is decided in one place, for the page and for the file.
        if (await q.FindAsync(Rights(http), kind, id, w.Value!, ct) is not { } found) return Problems.NotFound(http);
        var now = clock.GetUtcNow();
        BomExport? export;
        try
        {
            export = kind switch
            {
                CbomKind.Supplier => await bills.ExportBomAsync(id, spec, now, ct),
                CbomKind.Code => await reviews.ExportAsync(id, ct) is { } review ? CodeBom.Export(review.Review, $"{review.SiteId:N}/{id:N}/cbom", now, eachUse: true, spec) : null,
                _ => SystemCbom.Export(new(id, found.Summary.Name, found.Assets, w.Value!.From, w.Value.To, w.Value.AsOf, found.Summary.Complete, found.LeftOut), $"{site.SiteId:N}/{id:N}/cbom", now, spec),
            };
        }
        catch (BomExportException ex) { return Problems.Invalid(http, "bom_not_exportable", ex.Message); }
        if (export is null) return Problems.NotFound(http);
        db.AuditEvents.Add(Audit.Event(site, now, "cbom.exported", "cbom", id.ToString(), http.TraceIdentifier, new { kind, spec, assets = found.Assets.Count, bytes = export.Json.Length }));
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (kind == CbomKind.Supplier) http.Response.Headers["X-Cove-Export-Notes"] = string.Join(',', export.Report.Notes.Select(n => n.Code).Distinct());
        return Results.File(export.Json, "application/vnd.cyclonedx+json", $"cove-cbom-{kind}-{id:N}.cdx.json");
    }
}
