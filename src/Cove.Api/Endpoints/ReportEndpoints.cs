using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>Report catalog, requests, job status and downloads. Access is decided again on every call, including each download.</summary>
public static class ReportEndpoints
{
    public sealed record ReportBody(string? Kind, string? Format, string? From, string? To, string? AsOf, string? SnapshotId, string? BaselineSnapshotId, Dictionary<string, JsonElement>? Filters);
    /// <param name="DailyAt">UTC, HH:mm.</param>
    /// <param name="Weekday">With dailyAt: run on this day only.</param>
    public sealed record ScheduleBody(string? Name, string? Kind, string? Format, Dictionary<string, JsonElement>? Filters, int? WindowMinutes, int? EveryMinutes, string? DailyAt, string? Weekday);
    public sealed record ScheduleChange(bool? Paused);
    public sealed record AcceptedDto(string Id, string Status, string StatusUrl);
    public sealed record ListDto<T>(IReadOnlyList<T> Items, int Total);
    /// <param name="Makers">Roles that somebody holds in this site together with the right to create reports, and that may read the reports for leaders. Roles only, never people.</param>
    public sealed record JobsDto(IReadOnlyList<ReportJobDto> Items, int Total, IReadOnlyList<string> Makers);

    /// <summary>A report shows nothing its reader could not read through the API, so each kind needs the permissions of the routes behind it.</summary>
    private static bool MayRead(Access access, ReportKindInfo kind) => access.Has(Permissions.ReadAggregates) && kind.Kind switch
    {
        // The executive front page holds the cost and dates of the plan.
        ReportKinds.ExecutiveReadiness => access.Has(Permissions.ReadPlan),
        // What /connectors/status answers, and nothing of a single machine: for who may open Connections.
        ReportKinds.ConnectorHealth => access.Has(Permissions.ReadConnectors),
        _ => kind.Audience == ReportAudience.Aggregate || (access.Has(Permissions.ReadDetail) && kind.Kind switch
        {
            ReportKinds.OwnerActions or ReportKinds.Exceptions => access.Has(Permissions.ReadFindings),
            // Its table of late sources holds what the freshness figures already give every reader of totals.
            ReportKinds.DataQuality => access.Has(Permissions.ReadImports),
            ReportKinds.MigrationPlan or ReportKinds.FederalPlan => access.Has(Permissions.ReadPlan) && access.Has(Permissions.ReadFindings),
            _ => true,
        }),
    };

    /// <summary>The two reports written for leaders, by name: a new kind made of totals does not join them by itself.</summary>
    private static bool ForLeaders(string kind) => kind is ReportKinds.ExecutiveReadiness or ReportKinds.BaselineComparison;

    /// <summary>The right to create reports covers fetching them. Without it, a leader may fetch the finished reports for leaders and no other.</summary>
    private static bool MayFetch(Access access, string kind) => access.Export || (ForLeaders(kind) && access.Has(Permissions.ReadLeadershipReports));

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/reports/kinds", () => Results.Ok(new ListDto<ReportKindInfo>(ReportCatalog.All, ReportCatalog.All.Count))).Require(Permissions.ReadAggregates);

        api.MapPost("/reports", async (ReportBody body, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            if (!access.Export) return Problems.Forbidden(http, "Creating a report needs an account that may create and download reports.");
            if (ReportCatalog.Find(body.Kind) is not { } kind) return Problems.Invalid(http, "unsupported_kind", "The report kind is not known. GET /api/v1/reports/kinds lists the kinds.");
            if (!MayRead(access, kind)) return Problems.Forbidden(http, "Your role does not allow this kind of report.");
            if (!TryTime(body.From, out var from) || !TryTime(body.To, out var to) || !TryTime(body.AsOf, out var asOf))
                return Problems.Invalid(http, "invalid_time", "from, to and asOf must be ISO 8601 timestamps with an explicit offset or Z.");
            if (!TryFilters(body.Filters, out var filters)) return Problems.Invalid(http, "invalid_filter", "Filter values must be text, numbers or true/false.");
            var key = http.Request.Headers["Idempotency-Key"].ToString();
            if (key.Length > 128) return Problems.Invalid(http, "invalid_idempotency_key", "Idempotency-Key is limited to 128 characters.");
            try
            {
                var request = new ReportRequest(kind.Kind, body.Format ?? "", from, to, asOf, body.SnapshotId, body.BaselineSnapshotId, filters);
                var job = await new ReportRequests(db, site, clock).AcceptAsync(request, await GrantAsync(http, access, db, ct), key.Length == 0 ? null : key, http.TraceIdentifier, ct);
                var url = "/api/v1/reports/" + job.PublicId;
                http.Response.Headers.Location = url;
                return Results.Json(new AcceptedDto(job.PublicId, job.Status, url), statusCode: 202);
            }
            catch (IdempotencyConflictException) { return Problems.Conflict(http, "idempotency_conflict", "This Idempotency-Key was already used with different content."); }
            catch (ReportException ex) { return ex.Status == 404 ? Problems.NotFound(http) : Problems.Create(http, ex.Status, ex.Code, "The report was not accepted.", ex.Message); }
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/reports", async (HttpContext http, CoveDbContext db, CancellationToken ct) =>
        {
            var access = http.Access();
            var kinds = ReportCatalog.All.Where(k => MayRead(access, k)).Select(k => k.Kind).ToList();
            var q = db.ReportJobs.AsNoTracking().Where(j => kinds.Contains(j.Kind));
            var total = await q.CountAsync(ct);
            var jobs = await q.OrderByDescending(j => j.Number).Take(200).ToListAsync(ct);
            var rights = await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == access.ActiveSite.Id && b.ExportEntitlement && b.Role != Roles.Machine).Select(b => b.Role).Distinct().ToListAsync(ct);
            var makers = rights.Where(r => Permissions.Allows(Permissions.ReadAggregates, [r]) && Permissions.Allows(Permissions.ReadPlan, [r])).Order(StringComparer.Ordinal).ToList();
            return Results.Ok(new JobsDto([.. jobs.Select(ReportJobDto.Of)], total, makers));
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/reports/{id}", async (string id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var job = await new ReportRequests(db, site, clock).FindAsync(id, ct);
            if (job is null) return Problems.NotFound(http);
            return MayRead(http.Access(), ReportCatalog.Find(job.Kind)!) ? Results.Ok(ReportJobDto.Of(job)) : Problems.Forbidden(http, "Your role does not allow this kind of report.");
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/reports/{id}/download", async (string id, HttpContext http, CoveDbContext db, ISiteContext site, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            var job = await new ReportRequests(db, site, clock).FindAsync(id, ct);
            if (job is null) return Problems.NotFound(http);
            if (!MayFetch(access, job.Kind)) return Problems.Forbidden(http, "Downloading this report needs an account that may create and download reports.");
            if (!MayRead(access, ReportCatalog.Find(job.Kind)!)) return Problems.Forbidden(http, "Your role does not allow this kind of report.");
            if (job.Status != ReportStatus.Succeeded) return Problems.Conflict(http, "report_not_ready", job.Status == ReportStatus.Failed ? "The report failed and has no file. Request it again." : "The report has not finished yet.");
            var content = await DirectoryReportStore.Open(options, http.RequestServices).ReadAsync(job.SiteId, job.ObjectRef!, ct);
            if (content is null) return Problems.Create(http, 410, "report_file_missing", "The report file is no longer available.", "Request the report again.");
            // What is served is exactly what was generated and recorded.
            if (Convert.ToHexStringLower(SHA256.HashData(content)) != job.Sha256) return Problems.Create(http, 500, "report_integrity_failed", "The stored report does not match its recorded digest.", "Request the report again and report this.");
            // The audit record is durable before the first byte leaves.
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "report.downloaded", "report", job.Id.ToString(), http.TraceIdentifier, new { report = job.PublicId, job.Kind, job.Format, job.Sha256 }));
            await db.SaveChangesAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(content, ReportFormats.ContentType(job.Format), ReportCatalog.FileName(job.Kind, job.Format, job.Number));
        }).Require(Permissions.ReadAggregates);

        MapSchedules(api);
    }

    private static void MapSchedules(RouteGroupBuilder api)
    {
        api.MapGet("/report-schedules", async (HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var kinds = ReportCatalog.All.Where(k => MayRead(http.Access(), k)).Select(k => k.Kind).ToList();
            var items = await new ReportSchedules(db, site, clock).ListAsync(kinds, ct);
            return Results.Ok(new ListDto<ReportScheduleDto>(items, items.Count));
        }).Require(Permissions.ReadAggregates);

        api.MapPost("/report-schedules", async (ScheduleBody body, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            if (!access.Export) return Problems.Forbidden(http, "Scheduling a report needs an account that may create and download reports.");
            if (ReportCatalog.Find(body.Kind) is not { } kind) return Problems.Invalid(http, "unsupported_kind", "The report kind is not known. GET /api/v1/reports/kinds lists the kinds.");
            if (!MayRead(access, kind)) return Problems.Forbidden(http, "Your role does not allow this kind of report.");
            if (!TryFilters(body.Filters, out var filters)) return Problems.Invalid(http, "invalid_filter", "Filter values must be text, numbers or true/false.");
            var schedules = new ReportSchedules(db, site, clock);
            try
            {
                var request = new ReportScheduleRequest(body.Name ?? "", kind.Kind, body.Format ?? "", filters, body.WindowMinutes, ReportCadence.Create(body.EveryMinutes, body.DailyAt, body.Weekday));
                var schedule = await schedules.CreateAsync(request, await GrantAsync(http, access, db, ct), http.TraceIdentifier, ct);
                return Results.Json((await schedules.DescribeAsync([schedule], ct))[0], statusCode: 201);
            }
            catch (ReportException ex) { return Problems.Create(http, ex.Status, ex.Code, "The schedule was not accepted.", ex.Message); }
        }).Require(Permissions.ReadAggregates);

        api.MapPatch("/report-schedules/{id:guid}", async (Guid id, ScheduleChange body, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            var schedules = new ReportSchedules(db, site, clock);
            if (await schedules.FindAsync(id, ct) is not { } schedule) return Problems.NotFound(http);
            if (body.Paused is not { } paused) return Problems.Invalid(http, "paused_required", "State paused as true or false.");
            if (paused)
            {
                if (!MayStop(access, schedule)) return Problems.Forbidden(http, "Only the owner or a platform administrator pauses a schedule.");
                await schedules.PauseAsync(schedule, http.TraceIdentifier, ct);
            }
            else
            {
                // Reports run with the owner's authority, so nobody else can start them, and the owner must still have it.
                if (schedule.CreatedBy != access.Subject) return Problems.Forbidden(http, "Only the owner resumes a schedule.");
                if (!access.Export || !MayRead(access, ReportCatalog.Find(schedule.Kind)!)) return Problems.Forbidden(http, "You may no longer create this report.");
                await schedules.ResumeAsync(schedule, await GrantAsync(http, access, db, ct), http.TraceIdentifier, ct);
            }
            return Results.Ok((await schedules.DescribeAsync([schedule], ct))[0]);
        }).Require(Permissions.ReadAggregates);

        api.MapDelete("/report-schedules/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var schedules = new ReportSchedules(db, site, clock);
            if (await schedules.FindAsync(id, ct) is not { } schedule) return Problems.NotFound(http);
            if (!MayStop(http.Access(), schedule)) return Problems.Forbidden(http, "Only the owner or a platform administrator deletes a schedule.");
            await schedules.DeleteAsync(schedule, http.TraceIdentifier, ct);
            return Results.NoContent();
        }).Require(Permissions.ReadAggregates);
    }

    /// <summary>Stopping needs no reading rights: an administrator can end a schedule whose reports the administrator may not see.</summary>
    private static bool MayStop(Access access, ReportDefinition schedule) => schedule.CreatedBy == access.Subject || access.Has(Permissions.StopAnySchedule);

    /// <summary>The role bindings behind this request, so the worker can check they still hold. Same selection as <see cref="AccessResolver"/>.</summary>
    private static async Task<ReportGrant> GrantAsync(HttpContext http, Access access, CoveDbContext db, CancellationToken ct)
    {
        var groups = access.Groups;
        var ids = await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == access.ActiveSite.Id && b.Provider == access.Provider && ((b.SubjectKind == access.Kind && b.Subject == access.Subject) || (b.SubjectKind == "group" && groups.Contains(b.Subject))))
            .OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(ct);
        return new ReportGrant(ids, access.Roles);
    }

    private static bool TryTime(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        // An explicit zone is required: a bare local time would be ambiguous.
        if (!(text.EndsWith('Z') || text.EndsWith('z') || text.LastIndexOfAny(['+', '-']) > text.IndexOf('T') && text.Contains('T'))) return false;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) return false;
        value = parsed.ToUniversalTime();
        return true;
    }

    private static bool TryFilters(Dictionary<string, JsonElement>? raw, out Dictionary<string, string?> filters)
    {
        filters = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in raw ?? [])
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Null: break;
                case JsonValueKind.String: filters[name] = value.GetString(); break;
                case JsonValueKind.Number: filters[name] = value.GetRawText(); break;
                case JsonValueKind.True: filters[name] = "true"; break;
                case JsonValueKind.False: filters[name] = "false"; break;
                default: return false;
            }
        }
        return true;
    }
}
