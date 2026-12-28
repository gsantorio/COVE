using System.Text;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Reporting;
using Cove.Reporting.Writers;

namespace Cove.Api.Endpoints;

/// <summary>"Where do we use X?": one question over every kind of record. Each kind is answered only with the permission its own page needs.</summary>
public static class WhereEndpoints
{
    private const int Shown = 5, OpenGroup = 500;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/where", async (HttpContext http, WhereQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var asked = Asked(http);
            if (asked.Error is not null) return asked.Error;
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var group = Common.Bounded(http.Request.Query["group"], 40);
            if (group is not null && !WhereGroup.All.Contains(group)) return Problems.Invalid(http, "invalid_group", "This group is not known.");
            return Results.Ok(await q.ReadAsync(asked.Value!, Rights(http), w.Value!, group is null ? Shown : OpenGroup, group, ct));
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/where/export", ExportAsync).Require(Permissions.ReadAggregates);
    }

    private static WhereRights Rights(HttpContext http)
    {
        var access = http.Access();
        return new(access.Has(Permissions.ReadDetail), access.Has(Permissions.ReadCertificates), access.Has(Permissions.ReadCode), access.Has(Permissions.ReadPlan));
    }

    private static Common.ParseResult<string> Asked(HttpContext http)
    {
        var text = http.Request.Query["algorithm"].ToString().Trim();
        return text.Length is < 2 or > 100 ? new(null, Problems.Invalid(http, "invalid_question", "algorithm must have 2 to 100 characters: an algorithm, a curve, a key size, a protocol version, a library or a certificate authority."))
            : new(text, null);
    }

    /// <summary>The list for a response plan: one row for each place, then one for each kind of record that was not looked at, so that a file without rows is not read as "not used".</summary>
    private static async Task<IResult> ExportAsync(HttpContext http, WhereQueries q, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        var access = http.Access();
        if (!access.Export) return Problems.Forbidden(http, "Exporting this list needs an account that may create and download reports.");
        var asked = Asked(http);
        if (asked.Error is not null) return asked.Error;
        var w = Common.Window(http, clock);
        if (w.Error is not null) return w.Error;
        var answer = await q.ReadAsync(asked.Value!, Rights(http), w.Value!, ReadEndpoints.ExportLimit, null, ct);

        string[] columns = ["subject", "record", "answer", "evidenceState", "place", "detail", "usedAs", "count", "systems", "owners", "lastSeen"];
        string? Joined(IEnumerable<string?> parts) => string.Join("; ", parts.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } text ? text : null;
        var rows = answer.Groups.SelectMany(g => g.Items.Select(i => new object?[]
            {
                answer.Subject.Name, g.Key, i.Stated ? "used" : "notStatedWhichOne", i.EvidenceState, i.Name, i.Detail, Joined(i.Uses), i.Count, Joined(i.Systems.Select(s => s.Name)), Joined(i.Systems.Select(s => s.Owner)), i.LastSeen,
            })).Take(ReadEndpoints.ExportLimit).ToList();
        var count = rows.Count;
        object?[] Note(string group, string said, string why) => [answer.Subject.Name, group, said, null, null, why, null, null, null, null, null];
        rows.AddRange(answer.Groups.Where(g => g.Status != WhereStatus.Looked).Select(g => Note(g.Key, "notLookedAt", g.Reason!)));
        rows.AddRange(answer.Groups.Where(g => g is { Status: WhereStatus.Looked, Reason: not null }).Select(g => Note(g.Key, "incomplete", g.Reason!)));
        rows.AddRange(answer.Groups.Where(g => g.NamesHidden).Select(g => Note(g.Key, "numbersOnly", $"{g.Count} used, {g.NotStated} not stated which one. Your role does not show the names.")));
        if (answer.Groups.Any(g => g.Cut) || answer.Groups.Sum(g => g.Items.Count) > count) rows.Add(Note("all", "incomplete", "More is on record than this list holds."));
        rows.Add(Note("all", "notLookedAt", "What no connection reads yet: see Not covered yet on the page for this question."));

        var csv = CsvReportWriter.Table(new TableSection("where", "Where it is used", null, [.. columns.Select(c => new ReportColumn(c, c))], rows, rows.Count));
        var now = clock.GetUtcNow();
        db.AuditEvents.Add(Audit.Event(site, now, "where.exported", "where", access.ActiveSite.Code, http.TraceIdentifier, new { subject = answer.Subject.Name, count, format = "csv" }));
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"cove-where-{access.ActiveSite.Code}-{now:yyyyMMdd-HHmm}.csv");
    }
}
