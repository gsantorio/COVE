using System.Globalization;
using System.Text;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Configuration;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Cove.Reporting.Writers;

namespace Cove.Api.Endpoints;

public static class ReadEndpoints
{
    public sealed record MeDto(string Subject, string DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<SiteRef> Sites, SiteRef ActiveSite, EntitlementsDto Entitlements, bool Demo, string Environment, AccountIdentityDto? Account, PreferencesDto? Preferences, bool PreferencesUnset);
    public sealed record EntitlementsDto(bool Evidence, bool Export, bool Approval);

    public static MeDto Me(Access a, CoveOptions o, AccountIdentityDto? account) => new(a.Subject, a.DisplayName, a.Roles, [.. a.Sites.Select(s => new SiteRef(s.Code, s.Name))],
        new SiteRef(a.ActiveSite.Code, a.ActiveSite.Name), new EntitlementsDto(a.Evidence, a.Export, a.Approval), o.Demo.SampleDataEnabled, o.Environment, account, a.Account is null ? null : PreferencesDto.Of(a.Account), a.Account is { PreferencesJson: null });

    /// <summary>The most rows one downloaded list holds. The page says so next to the button.</summary>
    public const int ExportLimit = 10_000;

    private static string? Contains(HttpContext http) => Common.Bounded(http.Request.Query["contains"].ToString().Trim(), 200);

    /// <summary>The filters of the traffic table, read once for the page and for its download so both select the same rows.</summary>
    private static Common.ParseResult<ObservationFilter> Filter(HttpContext http)
    {
        var query = http.Request.Query;
        Guid? serviceId = null, segmentId = null;
        if (query.ContainsKey("serviceId")) { if (!Guid.TryParse(query["serviceId"], out var g)) return new(null, Problems.Invalid(http, "invalid_filter", "serviceId must be a UUID.")); serviceId = g; }
        if (query.ContainsKey("segmentId")) { if (!Guid.TryParse(query["segmentId"], out var g)) return new(null, Problems.Invalid(http, "invalid_filter", "segmentId must be a UUID.")); segmentId = g; }
        string? classification = query["classification"], completion = query["completion"], match = query["matchStatus"];
        if (!string.IsNullOrEmpty(classification) && classification is not (CryptoClass.Classical or CryptoClass.Hybrid or CryptoClass.PostQuantum or CryptoClass.Unknown or CryptoClass.Symmetric or CryptoClass.HashFunction))
            return new(null, Problems.Invalid(http, "invalid_filter", "classification is not a known value."));
        if (!string.IsNullOrEmpty(completion) && !HandshakeCompletion.All.Contains(completion)) return new(null, Problems.Invalid(http, "invalid_filter", "completion is not a known value."));
        if (!string.IsNullOrEmpty(match) && match is not (MatchStatus.Matched or MatchStatus.Unresolved or MatchStatus.Ambiguous)) return new(null, Problems.Invalid(http, "invalid_filter", "matchStatus is not a known value."));
        string? protection = query["protection"], direction = query["direction"];
        if (!string.IsNullOrEmpty(protection) && !Protection.All.Contains(protection)) return new(null, Problems.Invalid(http, "invalid_filter", "protection is not a known value."));
        if (!string.IsNullOrEmpty(direction) && direction is not ("inbound" or "outbound")) return new(null, Problems.Invalid(http, "invalid_filter", "direction is inbound or outbound."));
        return new(new ObservationFilter(serviceId, segmentId, classification, completion, Common.Bounded(query["clientRelease"], 400), Common.Bounded(query["process"], 200), Common.Bounded(query["selectedGroup"], 100), match, protection, direction), null);
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/me", async (HttpContext http, CoveOptions o, AccountViews views, CancellationToken ct) => Results.Ok(Me(http.Access(), o, await views.IdentityAsync(http.Access().Account, ct))));

        api.MapGet("/readiness", async (HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            return w.Error ?? Results.Ok(await q.ReadinessAsync(w.Value!, ct));
        }).Require(Permissions.ReadHome);

        api.MapGet("/services", async (HttpContext http, ReadQueries q, Cursors cursors, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var key = Common.QueryKey(http, "services");
            if (!cursors.TryUnprotect(http.Access(), key, http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            Keyset? after = null; string? afterName = null;
            if (raw is not null) { var i = raw.IndexOf('|'); after = new Keyset(0, Guid.Parse(raw[..i])); afterName = raw[(i + 1)..]; }
            var access = http.Access();
            var page = await q.ListServicesAsync(w.Value!, Common.Bounded(http.Request.Query["search"], 200), Common.Bounded(http.Request.Query["owner"], 200), after, afterName,
                Common.Limit(http), s => cursors.Protect(access, key, s.Id + "|" + s.Name), ct);
            return Results.Ok(page);
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/services/{id:guid}", async (Guid id, HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var detail = http.Access().Has(Permissions.ReadDetail);
            var dto = await q.ServiceAsync(id, w.Value!, Common.Bounded(http.Request.Query["clientRelease"], 400), detail, ct);
            return dto is null ? Problems.NotFound(http) : Results.Ok(detail ? dto : dto.WithoutMachines());
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/services/{id:guid}/clients", async (Guid id, HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var dto = await q.ClientsAsync(id, w.Value!, http.Access().Has(Permissions.ReadDetail), ct);
            return dto is null ? Problems.NotFound(http) : Results.Ok(dto);
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/services/{id:guid}/dependencies", async (Guid id, HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var dto = await q.DependenciesAsync(id, w.Value!, ct);
            return dto is null ? Problems.NotFound(http) : Results.Ok(http.Access().Has(Permissions.ReadDetail) ? dto : dto.WithoutMachines());
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/observations", async (HttpContext http, ReadQueries q, Cursors cursors, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var f = Filter(http);
            if (f.Error is not null) return f.Error;
            var key = Common.QueryKey(http, "observations");
            if (!cursors.TryUnprotect(http.Access(), key, http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            Keyset? after = null;
            if (raw is not null) { var parts = raw.Split('|'); after = new Keyset(long.Parse(parts[0], CultureInfo.InvariantCulture), Guid.Parse(parts[1])); }
            var access = http.Access();
            var page = await q.ObservationsAsync(w.Value!, f.Value!, after, Common.Limit(http),
                (t, id) => cursors.Protect(access, key, (t?.UtcTicks ?? 0).ToString(CultureInfo.InvariantCulture) + "|" + id), ct, Contains(http));
            return Results.Ok(page);
        }).Require(Permissions.ReadDetail);

        api.MapGet("/observations/export", async (HttpContext http, ReadQueries q, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            if (!access.Export) return Problems.Forbidden(http, "Exporting this list needs an account that may create and download reports.");
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var f = Filter(http);
            if (f.Error is not null) return f.Error;
            var (rows, total) = await q.ObservationListAsync(w.Value!, f.Value!, Contains(http), ExportLimit, ct);
            string[] columns = ["observedAtUtc", "direction", "client", "clientAddress", "program", "clientRelease", "serverName", "serverAddress", "serverPort", "protection", "protocol", "protocolVersion", "keyExchange", "classification", "handshakeCompletion", "matchStatus", "reportedBy", "id"];
            var csv = CsvReportWriter.Table(new TableSection("traffic", "Traffic", null, [.. columns.Select(c => new ReportColumn(c, c))],
                [.. rows.Select(o => new object?[] { o.ObservedAt, o.Direction, o.Client.Name ?? o.Client.Computer, o.Client.Address, o.Client.Process, o.Client.Release, o.Server.Name, o.Server.Address, o.Server.Port, o.Protection, o.Protocol, o.Version, o.SelectedGroup, o.Classification, o.HandshakeCompletion, o.MatchStatus, o.Source.Name, o.Id.ToString() })], total));
            var now = clock.GetUtcNow();
            db.AuditEvents.Add(Audit.Event(site, now, "traffic.exported", "traffic", access.ActiveSite.Code, http.TraceIdentifier, new { count = rows.Count, total, format = "csv" }));
            await db.SaveChangesAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"cove-traffic-{access.ActiveSite.Code}-{now:yyyyMMdd-HHmm}.csv");
        }).Require(Permissions.ReadDetail);

        api.MapGet("/systems/evidence", async (HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            return w.Error ?? Results.Ok(new { items = await q.SystemEvidenceAsync(w.Value!, ct) });
        }).Require(Permissions.ReadDetail);

        api.MapGet("/changes", async (HttpContext http, ChangeQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var end = w.Value!.To is { } to && to < w.Value.AsOf ? to : w.Value.AsOf;
            if (end.Year < 2000) return Problems.Invalid(http, "invalid_window", "The time window must end in the year 2000 or later.");
            if (!Common.TryTime(http.Request.Query["since"], out var since)) return Problems.Invalid(http, "invalid_time", "since must be an ISO 8601 timestamp with an explicit offset or Z.");
            var from = since?.ToUniversalTime() ?? end.AddHours(-24);
            if (from >= end) return Problems.Invalid(http, "invalid_window", "since must be earlier than the end of the time window.");
            var access = http.Access();
            return Results.Ok(await q.ChangesAsync(from, end, w.Value.AsOf, access.Has(Permissions.ReadDetail), access.Has(Permissions.ReadConnectors), ct));
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/fell-back", async (HttpContext http, FellBackQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            if (!Common.TryId(http, "serviceId", out var service, out var refused)) return refused!;
            var dto = await q.ReadAsync(service, w.Value!, http.Access().Has(Permissions.ReadDetail), ct);
            return dto is null ? Problems.NotFound(http) : Results.Ok(dto);
        }).Require(Permissions.ReadAggregates);

        // For a SIEM or a data lake, which comes and asks. Nothing is sent anywhere.
        api.MapGet("/events", async (HttpContext http, EventQueries q, Cursors cursors, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var access = http.Access();
            if (!access.Export) return Problems.Forbidden(http, "Reading events needs an account that may create and download reports.");
            var query = http.Request.Query;
            if (!Common.TryTime(query["since"], out var since)) return Problems.Invalid(http, "invalid_time", "since must be an ISO 8601 timestamp with an explicit offset or Z.");
            if (since > clock.GetUtcNow()) return Problems.Invalid(http, "invalid_time", "since must not be in the future.");
            var limit = EventQueries.Limit;
            if (query.ContainsKey("limit") && (!int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > EventQueries.Limit))
                return Problems.Invalid(http, "invalid_limit", $"limit must be a number from 1 to {EventQueries.Limit}.");
            if (!cursors.TryUnprotect(access, "events", query["after"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this site or list.");
            if (raw is not null && since is not null) return Problems.Invalid(http, "invalid_filter", "Send since on the first call and after from then on, not both.");

            EventPage page;
            try { page = await q.ReadAsync(raw is null ? new EventPosition(since?.ToUniversalTime(), null, null) : EventPosition.Parse(raw), limit, access.ActiveSite.Code, ct); }
            catch (WorkflowException ex) when (ex.Code == "import_running") { return Problems.Conflict(http, ex.Code, ex.Message); }
            if (page.Lines.Count > 0)
            {
                db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "events.exported", "events", access.ActiveSite.Code, http.TraceIdentifier, new { count = page.Lines.Count, format = "jsonl" }));
                await db.SaveChangesAsync(ct);
            }
            var body = new StringBuilder();
            foreach (var line in page.Lines) body.Append(JsonSerializer.Serialize(line, JsonSerializerOptions.Web)).Append('\n');
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers["X-Cove-Cursor"] = cursors.Protect(access, "events", page.Next.ToString());
            http.Response.Headers["X-Cove-More"] = page.More ? "true" : "false";
            return Results.File(Encoding.UTF8.GetBytes(body.ToString()), "application/x-ndjson", $"cove-events-{access.ActiveSite.Code}.jsonl");
        }).Require(Permissions.ReadDetail).Require(Permissions.ReadFindings);

        api.MapGet("/traffic-groups", async (HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            Guid? from = null;
            if (http.Request.Query.ContainsKey("fromServiceId")) { if (!Guid.TryParse(http.Request.Query["fromServiceId"], out var id)) return Problems.Invalid(http, "invalid_filter", "fromServiceId must be a UUID."); from = id; }
            var detail = http.Access().Has(Permissions.ReadDetail);
            if (from is not null && !detail) return Problems.Forbidden(http, "What one service connects to needs a role that may see single connections.");
            var groups = await q.TrafficGroupsAsync(w.Value!, ct, from);
            return Results.Ok(detail ? groups : groups.OwnSystems());
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/observations/{id:guid}", async (Guid id, HttpContext http, ReadQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var dto = await q.ObservationAsync(id, w.Value!, ct);
            return dto is null ? Problems.NotFound(http) : Results.Ok(dto);
        }).Require(Permissions.ReadDetail);

        api.MapGet("/evidence/{id:guid}", async (Guid id, HttpContext http, ReadQueries q, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            // Permission is re-evaluated on every call, including deep links. Every access is audited.
            var access = http.Access();
            if (!access.Has(Permissions.ReadDetail) || !access.Evidence) return Problems.Forbidden(http, "Your account may not open source records.");
            var dto = await q.EvidenceAsync(id, ct);
            if (dto is null) return Problems.NotFound(http);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "evidence.read", "evidence", id.ToString(), http.TraceIdentifier, new { dto.RecordKind, source = dto.Source.Code }));
            await db.SaveChangesAsync(ct);
            return Results.Ok(dto);
        });

        api.MapGet("/connectors/health", async (ReadQueries q, CancellationToken ct) => Results.Ok(new { items = await q.SourcesAsync(ct) })).Require(Permissions.ReadConnectors);
    }
}
