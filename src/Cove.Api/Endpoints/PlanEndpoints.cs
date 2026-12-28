using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Cove.Domain.Vocabulary;

namespace Cove.Api.Endpoints;

/// <summary>Gate G3 routes: owner-supplied facts, obligations, responsibility, ordering overrides, schedule, shared upgrades, budget and the portable plan.</summary>
public static class PlanEndpoints
{
    public sealed record ListDto<T>(IReadOnlyList<T> Items, int Total);
    public sealed record ReasonBody(string? Reason);
    public sealed record SlipBody(DateOnly ForecastDate);

    private static ListDto<T> List<T>(IReadOnlyList<T> items) => new(items, items.Count);
    private static Guid? Id(HttpContext http, string name) => Guid.TryParse(http.Request.Query[name], out var id) ? id : null;
    private static DateOnly? Day(HttpContext http, string name) => DateOnly.TryParseExact(http.Request.Query[name], "yyyy-MM-dd", out var d) ? d : null;

    private static bool Names(HttpContext http) => http.Access().Has(Permissions.ReadDetail);

    public static void Map(RouteGroupBuilder root)
    {
        var api = root.MapGroup("").AddEndpointFilter(async (ctx, next) =>
        {
            try { return await next(ctx); }
            catch (WorkflowException ex) { return Problems.Create(ctx.HttpContext, ex.Status, ex.Code, ex.Status switch { 404 => "The resource was not found.", 409 => "The request conflicts with the current state.", 403 => "Forbidden.", _ => "The request is invalid." }, ex.Message); }
        });

        // ---------- Facts ----------
        api.MapGet("/facts/kinds", () => Results.Ok(FactKinds.All.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new { kind = k.Key, attributes = k.Value }))).Require(Permissions.ReadDetail);
        api.MapGet("/facts", async (HttpContext http, PlanningQueries q, CancellationToken ct) =>
        {
            var kind = Common.Bounded(http.Request.Query["kind"], 40);
            if (kind is not null && !FactKinds.All.ContainsKey(kind)) return Problems.Invalid(http, "unknown_kind", "This fact kind is not known.");
            return Results.Ok(List(await q.FactsAsync(new FactFilter(kind, Common.Bounded(http.Request.Query["subjectType"], 20), Common.Bounded(http.Request.Query["subjectKey"], 300), Common.Bounded(http.Request.Query["product"], 200),
                Id(http, "serviceId"), Id(http, "systemId"), Id(http, "assetId"), http.Request.Query["unresolved"] == "true"), 2000, ct)));
        }).Require(Permissions.ReadDetail);
        api.MapGet("/designations", async (HttpContext http, PlanningQueries q, CancellationToken ct) =>
            Results.Ok(List(await q.DesignationsAsync(new DesignationFilter(Common.Bounded(http.Request.Query["highValue"], 5), Common.Bounded(http.Request.Query["mission"], 200), Common.Bounded(http.Request.Query["environment"], 100),
                Common.Bounded(http.Request.Query["impact"], 100), Day(http, "sensitivityEndsAfter"), Day(http, "sensitivityEndsBefore")), ct)))).Require(Permissions.ReadDetail);
        api.MapGet("/training", async (PlanningQueries q, CancellationToken ct) => Results.Ok(await q.TrainingAsync(ct))).Require(Permissions.ReadDetail);
        api.MapGet("/lifecycle", async (PlanningQueries q, CancellationToken ct) => Results.Ok(List(await q.LifecycleAsync(ct)))).Require(Permissions.ReadDetail);
        // "asOf" is the day a fix would start; "knownAt" is the moment whose threat date applies.
        api.MapGet("/exposure", async (HttpContext http, PlanningQueries q, TimeProvider clock, CancellationToken ct) =>
            !Common.TryTime(http.Request.Query["knownAt"], out var knownAt) ? Problems.Invalid(http, "invalid_time", "knownAt must be an ISO 8601 timestamp with an explicit offset or Z.")
                : Results.Ok(await q.ExposureAsync(Day(http, "asOf") ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), knownAt?.ToUniversalTime(), ct, http.Access().Has(Permissions.ReadDetail)))).Require(Permissions.ReadPlan);
        // Numbers for everybody who reads the plan; the statements and keys themselves only for a role that sees single records.
        api.MapGet("/stored-protection", async (HttpContext http, Data.Queries.StoredProtectionQueries q, CancellationToken ct) =>
        {
            var given = http.Request.Query["serviceId"];
            if (given.Count > 0 && Id(http, "serviceId") is null) return Problems.Invalid(http, "invalid_id", "serviceId must be a UUID.");
            return await q.ReadAsync(Id(http, "serviceId"), Names(http), ct) is { } found ? Results.Ok(found) : Problems.NotFound(http);
        }).Require(Permissions.ReadPlan);
        // One date for the site and no names, so people who read the plan may see it. The site comes from the session, as everywhere.
        api.MapGet("/threat-date", async (PlanningQueries q, CancellationToken ct) => Results.Ok(await q.ThreatDatesAsync(ct))).Require(Permissions.ReadPlan);
        api.MapPut("/threat-date", async (ThreatDateChange body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            await plan.SetThreatDateAsync(body, ct);
            return Results.Ok(await q.ThreatDatesAsync(ct));
        }).Require(Permissions.WritePlan);
        api.MapGet("/installed-software", async (HttpContext http, PlanningQueries q, CancellationToken ct) =>
        {
            var installed = await q.InstalledSoftwareAsync(Id(http, "serviceId"), ct);
            return Results.Ok(new WorkEndpoints.ListDto<InstalledSoftwareDto>(installed, installed.Count, installed.Count >= PlanningQueries.MaxFacts));
        }).Require(Permissions.ReadDetail);
        api.MapGet("/tunnels", async (Cove.Data.Queries.TunnelQueries q, CancellationToken ct) => Results.Ok(await q.ListAsync(ct))).Require(Permissions.ReadDetail);
        api.MapGet("/build-dependencies", async (PlanningQueries q, CancellationToken ct) =>
        {
            var built = await q.BuildDependenciesAsync(ct);
            return Results.Ok(new WorkEndpoints.ListDto<BuildDependencyDto>(built, built.Count, built.Count >= PlanningQueries.MaxFacts));
        }).Require(Permissions.ReadDetail);

        // ---------- Obligations ----------
        api.MapGet("/obligations", async (PlanningQueries q, CancellationToken ct) => Results.Ok(await q.ObligationsAsync(ct))).Require(Permissions.ReadPlan);
        api.MapGet("/obligations/library", () => Results.Ok(ObligationLibrary.Current)).Require(Permissions.ReadPlan);
        api.MapPost("/obligations/library/{key}/adopt", async (string key, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var o = await plan.AdoptObligationAsync(key, ct);
            return Results.Json((await q.ObligationsAsync(ct)).Items.First(x => x.Id == o.Id), statusCode: 201);
        }).Require(Permissions.WritePolicy);
        api.MapPost("/obligations", async (ObligationDraft body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var o = await plan.SaveObligationDraftAsync(body, ct);
            return Results.Json((await q.ObligationsAsync(ct)).Items.First(x => x.Id == o.Id), statusCode: 201);
        }).Require(Permissions.WritePolicy);
        api.MapPost("/obligations/{id:guid}/decisions", async (Guid id, ObligationDecision body, HttpContext http, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            if (!http.Access().Approval) return Problems.Forbidden(http, "Deciding an obligation needs an account that may approve.");
            await plan.DecideObligationAsync(id, body, ct);
            return Results.Ok((await q.ObligationsAsync(ct)).Items.First(x => x.Id == id));
        }).Require(Permissions.ReadPlan);
        api.MapPost("/obligations/scope", async (ScopeProposal body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var s = await plan.ProposeScopeAsync(body, ct);
            return Results.Json((await q.ObligationsAsync(ct)).Scope.First(x => x.Id == s.Id), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPost("/obligations/scope/{id:guid}/decisions", async (Guid id, ScopeDecision body, HttpContext http, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            if (!http.Access().Approval) return Problems.Forbidden(http, "Confirming scope needs an account that may approve.");
            await plan.DecideScopeAsync(id, body, ct);
            return Results.Ok((await q.ObligationsAsync(ct)).Scope.First(x => x.Id == id));
        }).Require(Permissions.ReadPlan);

        // ---------- Responsibility ----------
        api.MapGet("/responsibilities", async (HttpContext http, PlanningQueries q, CancellationToken ct) =>
        {
            var kind = http.Request.Query["subjectKind"].ToString();
            if (kind is not ("system" or "service") || Id(http, "subjectId") is not { } id) return Problems.Invalid(http, "invalid_subject", "State subjectKind (system or service) and subjectId.");
            return Results.Ok(List(await q.AssignmentsAsync(kind, id, ct)));
        }).Require(Permissions.ReadDetail);
        api.MapPost("/responsibilities", async (Reassignment body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var a = await plan.ReassignAsync(body, ct);
            return Results.Json((await q.AssignmentsAsync(body.SubjectKind, body.SubjectId, ct)).First(x => x.Id == a.Id), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapGet("/services/{id:guid}/responsibilities", async (Guid id, PlanningQueries q, CancellationToken ct) => Results.Ok(await q.SegmentResponsibilitiesAsync(id, ct))).Require(Permissions.ReadDetail);
        api.MapGet("/services/{id:guid}/constraints", async (Guid id, PlanningQueries q, CancellationToken ct) => Results.Ok(List(await q.ConstraintsAsync(id, ct)))).Require(Permissions.ReadDetail);
        api.MapGet("/services/{id:guid}/agility", async (Guid id, HttpContext http, AgilityQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            return (await q.ServicesAsync(id, w.Value!, http.Access().Has(Permissions.ReadCode), ct)).FirstOrDefault() is { } found ? Results.Ok(found) : throw WorkflowException.NotFound("Service");
        }).Require(Permissions.ReadDetail);

        // ---------- Ordering overrides ----------
        api.MapPost("/findings/{id}/priority-override", async (string id, OverrideRequest body, PlanningService plan, Cove.Data.Queries.WorkQueries work, CancellationToken ct) =>
        {
            var finding = await work.FindFindingAsync(id, ct) ?? throw WorkflowException.NotFound("Finding");
            var o = await plan.SetOverrideAsync(finding.Id, body, ct);
            return Results.Json(new { o.Id, o.Placement, o.Reason, o.DecidedBy, o.DecidedAt, o.ReviewDate }, statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPost("/priority-overrides/{id:guid}/end", async (Guid id, ReasonBody body, PlanningService plan, CancellationToken ct) =>
        {
            var o = await plan.EndOverrideAsync(id, body.Reason, ct);
            return Results.Ok(new { o.Id, o.EndedAt, o.EndedBy, o.EndReason });
        }).Require(Permissions.WritePlan);

        // ---------- Schedule ----------
        api.MapGet("/milestones", async (PlanningQueries q, CancellationToken ct) => Results.Ok(await q.ScheduleAsync(ct))).Require(Permissions.ReadPlan);
        api.MapPost("/milestones", async (MilestoneCreate body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var m = await plan.CreateMilestoneAsync(body, ct);
            return Results.Json((await q.ScheduleAsync(ct)).Milestones.First(x => x.Id == m.Id), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPatch("/milestones/{id:guid}", async (Guid id, MilestoneUpdate body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            // The effect on everything that waits for this milestone is returned with the change.
            var effects = body.ForecastDate is { } forecast ? await q.SlipAsync(id, forecast, ct) : [];
            await plan.UpdateMilestoneAsync(id, body, q, ct);
            return Results.Ok(new { milestone = (await q.ScheduleAsync(ct)).Milestones.First(x => x.Id == id), affected = effects });
        }).Require(Permissions.WritePlan);
        api.MapPost("/milestones/{id:guid}/slip-preview", async (Guid id, SlipBody body, PlanningQueries q, CancellationToken ct) => Results.Ok(List(await q.SlipAsync(id, body.ForecastDate, ct)))).Require(Permissions.ReadPlan);
        api.MapPost("/milestones/{id:guid}/prerequisites", async (Guid id, MilestoneLinkRequest body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            await plan.LinkMilestoneAsync(id, body, ct);
            return Results.Json((await q.ScheduleAsync(ct)).Milestones.First(x => x.Id == id), statusCode: 201);
        }).Require(Permissions.WritePlan);

        api.MapDelete("/milestones/{id:guid}/prerequisites/{prerequisiteId:guid}", async (Guid id, Guid prerequisiteId, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            await plan.UnlinkMilestoneAsync(id, prerequisiteId, ct);
            return Results.Ok((await q.ScheduleAsync(ct)).Milestones.First(x => x.Id == id));
        }).Require(Permissions.WritePlan);

        // ---------- Goals ----------
        // Progress is counts, which everyone who reads the plan may see. The names of the chosen systems need detail access.
        api.MapGet("/goals", async (HttpContext http, GoalQueries q, CancellationToken ct) => Results.Ok(List(await q.ListAsync(null, Names(http), ct)))).Require(Permissions.ReadPlan);
        api.MapGet("/goals/pressing", async (HttpContext http, GoalQueries q, CancellationToken ct) => Results.Ok(await q.PressingAsync(Names(http), ct))).Require(Permissions.ReadPlan);
        api.MapPost("/goals", async (GoalDraft body, HttpContext http, PlanningService plan, GoalQueries q, CancellationToken ct) =>
        {
            var g = await plan.CreateGoalAsync(body, http.Access().DisplayName, ct);
            return Results.Json((await q.ListAsync(g.Id, Names(http), ct)).First(), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPut("/goals/{id:guid}", async (Guid id, GoalDraft body, HttpContext http, PlanningService plan, GoalQueries q, CancellationToken ct) =>
        {
            await plan.ChangeGoalAsync(id, body, ct);
            return Results.Ok((await q.ListAsync(id, Names(http), ct)).First());
        }).Require(Permissions.WritePlan);
        api.MapDelete("/goals/{id:guid}", async (Guid id, HttpContext http, PlanningService plan, CancellationToken ct) =>
        {
            await plan.DeleteGoalAsync(id, Common.Bounded(http.Request.Query["version"], 40), ct);
            return Results.NoContent();
        }).Require(Permissions.WritePlan);
        api.MapGet("/goals/{id:guid}/left", async (Guid id, HttpContext http, GoalQueries q, CancellationToken ct) =>
            await q.LeftAsync(id, ct) is { } left ? Results.Ok(left) : Problems.NotFound(http)).Require(Permissions.ReadDetail);

        // ---------- Shared upgrades ----------
        api.MapGet("/upgrades", async (PlanningQueries q, CancellationToken ct) => Results.Ok(List(await q.UpgradesAsync(ct)))).Require(Permissions.ReadPlan);
        api.MapPost("/upgrades", async (UpgradeCreate body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var u = await plan.CreateUpgradeAsync(body, ct);
            return Results.Json((await q.UpgradesAsync(ct)).First(x => x.Id == u.Id), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPut("/upgrades/{id:guid}/consumers", async (Guid id, ConsumerRequest body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            await plan.SetConsumerAsync(id, body, ct);
            return Results.Ok((await q.UpgradesAsync(ct)).First(x => x.Id == id));
        }).Require(Permissions.WritePlan);

        // ---------- Budget ----------
        api.MapGet("/budget", async (HttpContext http, PlanningQueries q, CancellationToken ct) =>
            Results.Ok(await q.BudgetAsync(Common.Bounded(http.Request.Query["from"], 7), Common.Bounded(http.Request.Query["to"], 7), http.Request.Query["includeWithdrawn"] == "true", ct))).Require(Permissions.ReadPlan);
        api.MapPost("/budget/lines", async (BudgetLineCreate body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            var line = await plan.AddBudgetLineAsync(body, ct);
            return Results.Json((await q.BudgetAsync(null, null, true, ct)).Lines.First(x => x.Id == line.Id), statusCode: 201);
        }).Require(Permissions.WritePlan);
        api.MapPost("/budget/lines/{id:guid}/withdraw", async (Guid id, ReasonBody body, PlanningService plan, PlanningQueries q, CancellationToken ct) =>
        {
            await plan.WithdrawBudgetLineAsync(id, body.Reason, ct);
            return Results.Ok((await q.BudgetAsync(null, null, true, ct)).Lines.First(x => x.Id == id));
        }).Require(Permissions.WritePlan);

        // ---------- Scoped notices (mock delivery) ----------
        // A caller with detail access sees the site's notices; anyone else sees only those addressed to them.
        api.MapGet("/notices", async (HttpContext http, NoticeService notices, CancellationToken ct) =>
            Results.Ok(List(await notices.ListAsync(http.Access().Has(Permissions.ReadDetail) && http.Request.Query["mine"] != "true" ? null : http.Access().Subject, ct)))).Require(Permissions.ReadPlan);
        api.MapPost("/notices/run", async (HttpContext http, NoticeService notices, TimeProvider clock, CancellationToken ct) =>
        {
            var asOf = Day(http, "asOf") ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var (raised, existing) = await notices.RaiseAsync(asOf, int.TryParse(http.Request.Query["dueWithinDays"], out var d) ? Math.Clamp(d, 0, 365) : 30, ct);
            var (delivered, failed, undeliverable) = await notices.DeliverAsync(ct);
            return Results.Ok(new NoticeRunDto(raised, existing, delivered, failed, undeliverable));
        }).Require(Permissions.WritePlan);

        // ---------- Portable plan ----------
        api.MapGet("/plan/export", async (HttpContext http, PlanningQueries q, GoalQueries goals, CoveDbContext db, ISiteContext site, TimeProvider clock, Cove.Domain.Configuration.CoveOptions options, CancellationToken ct) =>
        {
            var access = http.Access();
            // An auditor checks the plan outside COVE, so the role itself allows this one download. Every download is audited.
            if (!access.Export && !access.Roles.Contains(Roles.Auditor)) return Problems.Forbidden(http, "Downloading the plan needs the role auditor, or an account that may create and download reports.");
            var plan = (await q.PlanAsync(access.ActiveSite.Code, options.Demo.SampleDataEnabled, 2000, ct)) with { Goals = [.. (await goals.ListAsync(null, Names(http), ct)).Select(GoalWords.ForPlan)] };
            var bytes = PlanReader.Write(plan);
            db.AuditEvents.Add(Cove.Data.Pipeline.Audit.Event(site, clock.GetUtcNow(), "plan.exported", "plan", access.ActiveSite.Code, http.TraceIdentifier, new { bytes = bytes.Length, plan.AsOf }));
            await db.SaveChangesAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(bytes, "application/json", $"cove-plan-{access.ActiveSite.Code}-{plan.AsOf:yyyy-MM-dd}.json");
        }).Require(Permissions.ReadPlan);
    }
}
