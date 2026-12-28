using System.Text.Json;
using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>Gate G2 routes: scope metrics, source facts, findings, work, exceptions, policy, matching review, snapshots and connectors.</summary>
public static class WorkEndpoints
{
    /// <param name="Cut">The list stops at a fixed limit and reached it, so there may be more than it holds.</param>
    public sealed record ListDto<T>(IReadOnlyList<T> Items, int Total, bool Cut);
    /// <param name="OutlivingAuthorities">Only with the whole list, for readers of details, when a threat date is set.</param>
    /// <param name="PublicLifetimes">Only with the whole list. Owners only for those who may see them.</param>
    /// <param name="OnMachines">Only with the whole list, for readers of details: it names machines.</param>
    public sealed record CertificateListDto(IReadOnlyList<CertificateDto> Items, int Total, bool Cut, OutlivingAuthoritiesDto? OutlivingAuthorities, PublicLifetimesDto? PublicLifetimes, Cove.Data.Certificates.RootProgramsDto RootPrograms, InstalledCertificatesDto? OnMachines);
    public sealed record EvaluateBody(DateTimeOffset From, DateTimeOffset To, DateTimeOffset? AsOf, string? SnapshotId, bool Simulate);
    public sealed record PolicyDraftBody(string ProfileKey, string? Name, string? Description, string? OwnerName, string? Reference, bool Fictional, JsonElement Rules, string? Reasoning);
    public sealed record PolicyActionBody(string? Version, DateTimeOffset? EffectiveFrom, string? Reason);
    public sealed record MatchDecisionBody(string Decision, Guid? AssetId, Guid? EndpointId, string Reason);
    public sealed record MergeBody(Guid MergedAssetId, string Reason);
    public sealed record ReasonBody(string Reason);
    public sealed record DismissBody(string? Reason, bool? Whole);
    public sealed record SnapshotBody(string Name, DateTimeOffset From, DateTimeOffset To, DateTimeOffset? AsOf);
    public sealed record RunBody(bool Full);
    public sealed record RemoveBody(string? Name, string? Version);
    public sealed record ConnectorDto(Guid Id, string Code, string Name, string AdapterKind, string AdapterVersion, IReadOnlyList<string> PermittedEvidenceStates, bool Authoritative, bool Paused,
        int? ScheduleMinutes, DateTimeOffset? NextRunAt, int? FreshnessLimitMinutes, string Verification, JsonElement? Config, string? StoppedReason, bool Pull, string Version, AdapterDescriptor Adapter);
    public sealed record EvaluationDto(IReadOnlyList<AssessmentDto> Assessments, IReadOnlyList<AssessmentDto> PriorAssessments, string Note);

    private static ListDto<T> List<T>(IReadOnlyList<T> items, int limit = int.MaxValue) => new(items, items.Count, items.Count >= limit);

    /// <summary>With ?goal=, the IDs of what is left of it, so that a list is limited before it is cut. Null without one.</summary>
    private static async Task<(IReadOnlyCollection<Guid>? Among, IResult? Refused)> LeftOfGoalAsync(HttpContext http, GoalQueries goals, string measure, CancellationToken ct)
    {
        if (http.Request.Query["goal"].Count == 0) return default;
        if (!http.Access().Has(Permissions.ReadDetail)) return (null, Problems.Forbidden(http, "What is left of a goal needs a role that may see single systems."));
        return Guid.TryParse(http.Request.Query["goal"], out var id) && await goals.LeftAsync(id, ct) is { } left && left.Measure == measure ? (left.Items, null) : (null, Problems.NotFound(http));
    }

    public static void Map(RouteGroupBuilder root)
    {
        // Refusals from the workflow layer become Problem Details with their stable code.
        var api = root.MapGroup("").AddEndpointFilter(async (ctx, next) =>
        {
            try { return await next(ctx); }
            catch (WorkflowException ex) { return Problems.Create(ctx.HttpContext, ex.Status, ex.Code, ex.Status switch { 404 => "The resource was not found.", 409 => "The request conflicts with the current state.", 403 => "Forbidden.", _ => "The request is invalid." }, ex.Message); }
        });

        // ---------- Scope metrics ----------
        api.MapGet("/coverage", async (HttpContext http, ScopeQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var dto = await q.CoverageAsync(w.Value!, ct);
            // Aggregate viewers get counts and system names; per-area detail needs detail access.
            return Results.Ok(http.Access().Has(Permissions.ReadDetail) ? dto : dto with { DetailHidden = true, Systems = [.. dto.Systems.Select(s => s with { Areas = [], Gaps = [] })] });
        }).Require(Permissions.ReadAggregates);

        api.MapGet("/capability", async (HttpContext http, ScopeQueries q, WhatItTakesQueries takes, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            var dto = await takes.AddAsync(await q.CapabilityAsync(w.Value!, ct), ct);
            // Whose certificate it is belongs to those who read certificates. Everyone may know whether it is quantum-safe.
            if (!http.Access().Has(Permissions.ReadCertificates)) dto = dto with { Endpoints = [.. dto.Endpoints.Select(e => e with { Authentication = e.Authentication?.StateOnly() })] };
            return Results.Ok(http.Access().Has(Permissions.ReadDetail) ? dto : dto.WithoutDetail());
        }).Require(Permissions.ReadHome);

        api.MapGet("/capability/history", async (HttpContext http, CapabilityHistory history, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            return w.Error ?? Results.Ok(await history.ReadAsync(w.Value!, ct));
        }).Require(Permissions.ReadHome);

        api.MapGet("/scope/exclusions", async (WorkQueries q, CancellationToken ct) => Results.Ok(List(await q.ExclusionsAsync(null, ct), WorkQueries.MaxRows))).Require(Permissions.ReadDetail);
        api.MapPost("/scope/exclusions", async (ExclusionRequest body, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            var e = await work.RequestExclusionAsync(body, ct);
            return Results.Json((await q.ExclusionsAsync(e.Id, ct))[0], statusCode: 201);
        }).Require(Permissions.WriteScope);
        api.MapPost("/scope/exclusions/{id:guid}/decisions", async (Guid id, DecisionRequest body, HttpContext http, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            if (!http.Access().Approval) return Problems.Forbidden(http, "Deciding a scope exclusion needs an account that may approve.");
            await work.DecideExclusionAsync(id, body, ct);
            return Results.Ok((await q.ExclusionsAsync(id, ct))[0]);
        }).Require(Permissions.ReadDetail);

        // ---------- Inventory and source facts ----------
        api.MapGet("/assets", async (HttpContext http, InventoryQueries q, CancellationToken ct) =>
            !Common.TryId(http, "systemId", out var s, out var refused) ? refused! : Results.Ok(List(await q.AssetsAsync(Common.Bounded(http.Request.Query["search"], 200), s, http.Request.Query["includeRetired"] == "true", 1000, ct), 1000))).Require(Permissions.ReadDetail);
        api.MapGet("/applications", async (HttpContext http, InventoryQueries q, CancellationToken ct) =>
            Results.Ok(List(await q.ApplicationsAsync(Common.Bounded(http.Request.Query["search"], 200), ct), InventoryQueries.MaxRows))).Require(Permissions.ReadDetail);
        // Scanned servers that match nothing in inventory. Without this they would only be a number on one import.
        api.MapGet("/scan-results/not-in-inventory", async (HttpContext http, InventoryQueries q, CancellationToken ct) =>
            !Common.TryId(http, "connectorId", out var s, out var refused) ? refused! : Results.Ok(await q.ScannedOutsideInventoryAsync(s, null, ct))).Require(Permissions.ReadDetail);
        api.MapGet("/certificates", async (HttpContext http, InventoryQueries q, AuthorityQueries authorities, LifetimeQueries lifetimes, GoalQueries goals, WhereQueries where, CancellationToken ct) =>
        {
            var (among, refused) = await LeftOfGoalAsync(http, goals, GoalMeasure.Certificates, ct);
            if (refused is not null) return refused;
            var fewer = false;
            if (Common.Bounded(http.Request.Query["uses"], 100) is { } asked)
            {
                var (matches, _, cut) = await where.CertificatesOfAsync(CryptoSubject.Read(asked), ct);
                // Chosen from a part of the certificates, so there may be more, however short the list is after the other filters.
                fewer = cut;
                among = among is null ? matches.Keys : [.. among.Intersect(matches.Keys)];
            }
            var search = Common.Bounded(http.Request.Query["search"], 200);
            int? within = int.TryParse(http.Request.Query["expiringWithinDays"], out var d) ? Math.Clamp(d, 0, 36500) : null;
            var list = List(await q.CertificatesAsync(search, within, null, ct, among), InventoryQueries.MaxRows);
            // The long list is cut at those that end last, which is where authorities stand, so they come beside the whole list.
            var whole = search is not { Length: > 0 } && within is null && among is null;
            return Results.Ok(new CertificateListDto(list.Items, list.Total, list.Cut || fewer, whole && http.Access().Has(Permissions.ReadDetail) ? await authorities.OutlivingAsync(ct) : null,
                whole ? await lifetimes.OfAsync(list.Cut ? await q.RenewedAsync(ct) : list.Items, http.Access().Has(Permissions.ReadAggregates), ct) : null, Cove.Data.Certificates.RootProgramsDto.Current,
                whole && http.Access().Has(Permissions.ReadDetail) ? await q.InstalledAsync(ct) : null));
        }).Require(Permissions.ReadCertificates);
        api.MapGet("/boms", async (InventoryQueries q, CancellationToken ct) => Results.Ok(List(await q.BomsAsync(null, ct), 1000))).Require(Permissions.ReadDetail);
        api.MapGet("/boms/{id:guid}", async (Guid id, HttpContext http, InventoryQueries q, CancellationToken ct) =>
            await q.BomAsync(id, ct) is { } dto ? Results.Ok(dto) : Problems.NotFound(http)).Require(Permissions.ReadDetail);
        api.MapGet("/boms/{id:guid}/export", async (Guid id, HttpContext http, InventoryQueries q, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (!http.Access().Export) return Problems.Forbidden(http, "Exporting a bill of materials needs an account that may create and download reports.");
            var spec = http.Request.Query["specVersion"].ToString() is { Length: > 0 } v ? v : "1.6";
            Cove.Connectors.CycloneDx.BomExport? export;
            try { export = await q.ExportBomAsync(id, spec, clock.GetUtcNow(), ct); }
            catch (Cove.Connectors.CycloneDx.BomExportException ex) { return Problems.Invalid(http, "bom_not_exportable", ex.Message); }
            if (export is null) return Problems.NotFound(http);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "bom.exported", "bom", id.ToString(), http.TraceIdentifier, new { spec, bytes = export.Json.Length, notes = export.Report.Notes.Count }));
            await db.SaveChangesAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            // What the derived document lost or changed against its source, so the reader is not left to guess.
            http.Response.Headers["X-Cove-Export-Notes"] = string.Join(',', export.Report.Notes.Select(n => n.Code).Distinct());
            return Results.File(export.Json, "application/vnd.cyclonedx+json", $"cove-bom-{id:N}-{spec}.cdx.json");
        }).Require(Permissions.ReadDetail);
        api.MapGet("/suppliers", async (HttpContext http, InventoryQueries q, CancellationToken ct) =>
            Results.Ok(List(await q.SuppliersAsync(Common.Bounded(http.Request.Query["search"], 200), ct), InventoryQueries.MaxRows))).Require(Permissions.ReadDetail);
        api.MapGet("/suppliers/waiting", async (SupplierWaits q, CancellationToken ct) => Results.Ok(await q.LoadAsync(ct))).Require(Permissions.ReadDetail);
        api.MapPut("/suppliers/{id:guid}/follow-up", async (Guid id, FollowUpChange body, PlanningService plan, SupplierWaits q, CancellationToken ct) =>
        {
            await plan.SetFollowUpAsync(id, body, ct);
            return Results.Ok(await q.LoadAsync(ct));
        }).Require(Permissions.WritePlan).Require(Permissions.ReadDetail);
        api.MapGet("/crypto-uses", async (HttpContext http, InventoryQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            if (!Common.TryId(http, "serviceId", out var s, out var refused)) return refused!;
            var seenIn = Common.Bounded(http.Request.Query["seenIn"], 40);
            if (seenIn is not null && !CryptoUseSource.All.Contains(seenIn)) return Problems.Invalid(http, "invalid_filter", "seenIn is not a known value.");
            return Results.Ok(List(await q.CryptoUsesAsync(w.Value!, Common.Bounded(http.Request.Query["function"], 40), Common.Bounded(http.Request.Query["classification"], 40),
                s, ct, Common.Bounded(http.Request.Query["algorithm"], 100) is { } asked ? CryptoSubject.Read(asked) : null, seenIn)));
        }).Require(Permissions.ReadDetail);

        api.MapGet("/identity-signatures", async (HttpContext http, IdentityQueries q, TimeProvider clock, CancellationToken ct) =>
        {
            var w = Common.Window(http, clock);
            if (w.Error is not null) return w.Error;
            return !Common.TryId(http, "serviceId", out var s, out var refused) ? refused! : Results.Ok(await q.ListAsync(w.Value!.AsOf, s, ct));
        }).Require(Permissions.ReadDetail);

        // ---------- Findings and work ----------
        api.MapGet("/findings", async (HttpContext http, WorkQueries q, WorkflowService work, GoalQueries goals, CancellationToken ct) =>
        {
            var (among, refused) = await LeftOfGoalAsync(http, goals, GoalMeasure.Rule, ct);
            if (refused is not null || !Common.TryId(http, "serviceId", out var s, out refused)) return refused!;
            await work.ExpireDueAsync(ct);
            var query = http.Request.Query;
            return Results.Ok(List(await q.FindingsAsync(new FindingFilter(Common.Bounded(query["status"], 40), s, Common.Bounded(query["purpose"], 40),
                Common.Bounded(query["result"], 40), query["overdue"].Count == 0 ? null : query["overdue"] == "true")
            { Among = among }, ct), WorkQueries.MaxRows));
        }).Require(Permissions.ReadFindings);
        api.MapGet("/findings/{id}", async (string id, HttpContext http, WorkQueries q, WorkflowService work, TicketDrafts tickets, CancellationToken ct) =>
        {
            await work.ExpireDueAsync(ct);
            return await q.FindingAsync(id, ct) is { } dto ? Results.Ok(await tickets.WithTicketAsync(http.Access(), dto, ct)) : Problems.NotFound(http);
        }).Require(Permissions.ReadFindings);
        api.MapPost("/findings/{id}/work-items", async (string id, WorkItemRequest body, HttpContext http, WorkQueries q, WorkflowService work, CancellationToken ct) =>
        {
            var finding = await q.FindFindingAsync(id, ct);
            if (finding is null) return Problems.NotFound(http);
            var (item, created) = await work.RequestWorkItemAsync(finding.Id, body, ct);
            var dto = (await q.WorkItemsAsync(null, null, item.Id, ct))[0];
            http.Response.Headers.Location = "/api/v1/work-items/" + dto.PublicId;
            return Results.Json(dto, statusCode: created ? 201 : 200);
        }).Require(Permissions.WriteWork);
        api.MapGet("/work-items", async (HttpContext http, WorkQueries q, CancellationToken ct) =>
            Results.Ok(List(await q.WorkItemsAsync(Common.Bounded(http.Request.Query["status"], 40), Common.Bounded(http.Request.Query["assignee"], 256), null, ct), WorkQueries.MaxRows))).Require(Permissions.ReadFindings);
        // Work on a system that a test found not quantum-safe and that no rule covers.
        api.MapPost("/work-items", async (SystemWorkRequest body, HttpContext http, WorkQueries q, WorkflowService work, CancellationToken ct) =>
        {
            var (item, created) = await work.StartSystemWorkAsync(body, ct);
            var dto = (await q.WorkItemsAsync(null, null, item.Id, ct))[0];
            http.Response.Headers.Location = "/api/v1/work-items/" + dto.PublicId;
            return Results.Json(dto, statusCode: created ? 201 : 200);
        }).Require(Permissions.WriteWork).Require(Permissions.ReadDetail);
        api.MapGet("/work-items/{id}", async (string id, HttpContext http, WorkQueries q, TicketDrafts tickets, CancellationToken ct) =>
            await q.FindWorkItemAsync(id, ct) is { } item ? Results.Ok(await tickets.WithTicketAsync(http.Access(), item, (await q.WorkItemsAsync(null, null, item.Id, ct))[0], ct)) : Problems.NotFound(http)).Require(Permissions.ReadFindings);
        api.MapPost("/work-items/{id}/transitions", async (string id, TransitionRequest body, HttpContext http, WorkQueries q, WorkflowService work, CancellationToken ct) =>
        {
            var item = await q.FindWorkItemAsync(id, ct);
            if (item is null) return Problems.NotFound(http);
            var access = http.Access();
            await work.TransitionAsync(item.Id, body, access.Approval && access.Roles.Contains(Roles.Reviewer), ct);
            return Results.Ok((await q.WorkItemsAsync(null, null, item.Id, ct))[0]);
        }).Require(Permissions.WriteWork);

        api.MapGet("/exceptions", async (HttpContext http, WorkQueries q, WorkflowService work, CancellationToken ct) =>
        {
            await work.ExpireDueAsync(ct);
            return Results.Ok(List(await q.ExceptionsAsync(null, Common.Bounded(http.Request.Query["status"], 40), ct), WorkQueries.MaxRows));
        }).Require(Permissions.ReadFindings);
        api.MapPost("/exceptions", async (ExceptionRequest body, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            var e = await work.RequestExceptionAsync(body, ct);
            return Results.Json((await q.ExceptionsAsync(e.FindingId, null, ct)).First(x => x.Id == e.Id), statusCode: 201);
        }).Require(Permissions.RequestException);
        api.MapPost("/exceptions/{id:guid}/decisions", async (Guid id, DecisionRequest body, HttpContext http, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            if (!http.Access().Approval) return Problems.Forbidden(http, "Deciding an exception needs an account that may approve.");
            var e = await work.DecideExceptionAsync(id, body, ct);
            return Results.Ok((await q.ExceptionsAsync(e.FindingId, null, ct)).First(x => x.Id == e.Id));
        }).Require(Permissions.ReadFindings);

        // ---------- Policy ----------
        api.MapGet("/policies", async (WorkQueries q, CancellationToken ct) => Results.Ok(List(await q.PoliciesAsync(null, ct)))).Require(Permissions.ReadFindings);
        api.MapPost("/policies", async (PolicyDraftBody body, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            if (body.Rules.ValueKind == JsonValueKind.Undefined) throw WorkflowException.Invalid("invalid_rules", "Give the rules of the policy.");
            var (profile, _) = await work.SaveDraftAsync(body.ProfileKey, body.Name, body.Description, body.OwnerName, body.Reference, body.Fictional, body.Rules.GetRawText(), body.Reasoning, ct);
            return Results.Json((await q.PoliciesAsync(profile.Id, ct))[0], statusCode: 201);
        }).Require(Permissions.WritePolicy);
        api.MapGet("/policy-templates", () => Results.Ok(List(WorkQueries.Templates()))).Require(Permissions.ReadFindings);
        api.MapPost("/policy-templates/{key}/draft", async (string key, WorkflowService work, WorkQueries q, CancellationToken ct) =>
        {
            var (profile, _) = await work.DraftFromTemplateAsync(key, ct);
            return Results.Json((await q.PoliciesAsync(profile.Id, ct))[0], statusCode: 201);
        }).Require(Permissions.WritePolicy);
        foreach (var action in new[] { "approve", "activate", "retire", "keep" })
            api.MapPost("/policies/{id:guid}/" + action, async (Guid id, PolicyActionBody body, HttpContext http, WorkflowService work, CancellationToken ct) =>
            {
                var access = http.Access();
                if (!access.Approval && !(action is "retire" or "keep" && access.Has(Permissions.WritePolicy)))
                    return Problems.Forbidden(http, "Approving, activating or retiring a policy version needs an account that may approve.");
                return Results.Ok(WorkQueries.ToDto(await work.DecidePolicyAsync(id, action, body.Version, body.EffectiveFrom, body.Reason, access.Approval, ct)));
            }).Require(Permissions.ReadFindings);
        api.MapPost("/policies/{id:guid}/evaluate", async (Guid id, EvaluateBody body, HttpContext http, PolicyEvaluator evaluator, WorkQueries q, CoveDbContext db, CancellationToken ct) =>
        {
            Guid? snapshotId = null;
            if (body.SnapshotId is { Length: > 0 })
            {
                var snapshot = await q.FindSnapshotAsync(body.SnapshotId, ct);
                if (snapshot is null) return Problems.NotFound(http);
                snapshotId = snapshot.Id;
            }
            // What the snapshot was assessed as before this run stays untouched; it is returned next to the new result.
            var prior = snapshotId is null ? [] : await q.AssessmentsAsync(db.Assessments.AsNoTracking().Where(a => a.SnapshotId == snapshotId), ct);
            var created = await evaluator.EvaluateAsync(new EvaluationRequest(id, body.From.ToUniversalTime(), body.To.ToUniversalTime(), body.AsOf?.ToUniversalTime(), snapshotId, body.Simulate), ct);
            var ids = created.Select(a => a.Id).ToList();
            var dto = await q.AssessmentsAsync(db.Assessments.AsNoTracking().Where(a => ids.Contains(a.Id)), ct);
            return Results.Ok(new EvaluationDto(dto, prior, body.Simulate ? "Simulation: no finding was created or changed, and earlier assessments of this snapshot are preserved." : "Findings were created or updated from failing results. Missing evidence is never a pass."));
        }).Require(Permissions.Evaluate);
        api.MapGet("/assessments", async (HttpContext http, WorkQueries q, CoveDbContext db, CancellationToken ct) =>
        {
            var query = db.Assessments.AsNoTracking().AsQueryable();
            if (!Common.TryId(http, "policyVersionId", out var v, out var refused) || !Common.TryId(http, "serviceId", out var s, out refused)) return refused!;
            if (v is not null) query = query.Where(a => a.PolicyVersionId == v);
            if (s is not null) query = query.Where(a => a.ServiceId == s);
            if (http.Request.Query["snapshotId"].ToString() is { Length: > 0 } sid)
            {
                var snapshot = await q.FindSnapshotAsync(sid, ct);
                if (snapshot is null) return Problems.NotFound(http);
                query = query.Where(a => a.SnapshotId == snapshot.Id);
            }
            if (http.Request.Query["result"].ToString() is { Length: > 0 } result) query = query.Where(a => a.Result == result);
            return Results.Ok(List(await q.AssessmentsAsync(query, ct), WorkQueries.MaxAssessments));
        }).Require(Permissions.ReadFindings);

        // ---------- Matching review ----------
        api.MapGet("/matches", async (HttpContext http, WorkQueries q, CancellationToken ct) =>
            Results.Ok(List(await q.MatchesAsync(Common.Bounded(http.Request.Query["status"], 40) ?? "open", null, ct), WorkQueries.MaxRows))).Require(Permissions.ReadDetail);
        api.MapPost("/matches/{id:guid}/decisions", async (Guid id, MatchDecisionBody body, WorkflowService work, WorkQueries q, Correlator correlator, IdentityReview identity, CancellationToken ct) =>
        {
            if (await identity.AsksAsync(id, ct)) await identity.DecideAsync(id, body.Decision, body.AssetId, body.Reason, ct);
            else await work.DecideMatchAsync(id, body.Decision, body.AssetId, body.EndpointId, body.Reason, correlator, ct);
            // Confirming resolves the problem and may remove the open candidate; answer with whatever remains under that ID.
            return Results.Ok(List(await q.MatchesAsync(null, id, ct)));
        }).Require(Permissions.DecideMatch);
        api.MapGet("/asset-merges", async (CoveDbContext db, CancellationToken ct) =>
            Results.Ok(List(await db.AssetMerges.AsNoTracking().OrderByDescending(m => m.DecidedAt).Take(1000).ToListAsync(ct), WorkQueries.MaxRows))).Require(Permissions.ReadDetail);
        api.MapPost("/assets/{id:guid}/merge", async (Guid id, MergeBody body, WorkflowService work, Correlator correlator, CancellationToken ct) =>
            Results.Json(await work.MergeAssetsAsync(id, body.MergedAssetId, body.Reason, correlator, ct), statusCode: 201)).Require(Permissions.DecideMatch);
        // Something COVE added automatically from traffic is wrong or not wanted: retire it, and do not add it again.
        api.MapPost("/assets/{id:guid}/dismiss", async (Guid id, DismissBody body, Cove.Data.Pipeline.TrafficDiscovery discovery, Correlator correlator, TimeProvider clock, CancellationToken ct) =>
        {
            await discovery.DismissAsync(id, body.Whole ?? false, body.Reason ?? "", clock.GetUtcNow(), ct);
            await correlator.CorrelateAsync(await correlator.PendingFlowIdsAsync(ct), clock.GetUtcNow(), ct);
            return Results.NoContent();
        }).Require(Permissions.DecideMatch);
        api.MapPost("/asset-merges/{id:guid}/reverse", async (Guid id, ReasonBody body, WorkflowService work, Correlator correlator, CancellationToken ct) =>
            Results.Ok(await work.ReverseMergeAsync(id, body.Reason, correlator, ct))).Require(Permissions.DecideMatch);

        // ---------- Snapshots ----------
        api.MapGet("/snapshots", async (WorkQueries q, CancellationToken ct) => Results.Ok(List(await q.SnapshotsAsync(null, ct), 500))).Require(Permissions.ReadAggregates);
        api.MapPost("/snapshots", async (SnapshotBody body, HttpContext http, SnapshotService snapshots, CancellationToken ct) =>
        {
            var s = await snapshots.CreateAsync(body.Name, body.From.ToUniversalTime(), body.To.ToUniversalTime(), body.AsOf?.ToUniversalTime(), ct);
            http.Response.Headers.Location = "/api/v1/snapshots/" + s.PublicId;
            return Results.Json(WorkQueries.ToDto(s), statusCode: 201);
        }).Require(Permissions.WriteSnapshots);
        api.MapGet("/snapshots/compare", async (HttpContext http, WorkQueries q, SnapshotService snapshots, CancellationToken ct) =>
        {
            var a = await q.FindSnapshotAsync(http.Request.Query["baseline"].ToString(), ct);
            var b = await q.FindSnapshotAsync(http.Request.Query["current"].ToString(), ct);
            return a is null || b is null ? Problems.NotFound(http) : Results.Ok(await snapshots.CompareAsync(a.Id, b.Id, ct));
        }).Require(Permissions.ReadDetail);
        api.MapGet("/snapshots/{id}", async (string id, HttpContext http, WorkQueries q, CancellationToken ct) =>
            await q.FindSnapshotAsync(id, ct) is { } s ? Results.Ok(WorkQueries.ToDto(s)) : Problems.NotFound(http)).Require(Permissions.ReadAggregates);

        // ---------- Connectors ----------
        api.MapGet("/connectors", async (HttpContext http, CoveDbContext db, IAdapterRegistry adapters, CancellationToken ct) =>
        {
            // Connection settings (host names, account and secret reference names) are shown only to those who operate connectors.
            var operate = http.Access().Has(Permissions.WriteConnectors);
            return Results.Ok(List([.. (await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null).OrderBy(s => s.Code).ToListAsync(ct)).Select(s => ToDto(s, adapters)).Select(d => operate ? d : d with { Config = null })]));
        }).Require(Permissions.ReadConnectors);
        api.MapGet("/connectors/adapters", (IAdapterRegistry adapters) => Results.Ok(List(adapters.List()))).Require(Permissions.ReadConnectors);
        // Schedule, lease, checkpoint age and last-run detail. The compact per-source freshness stays at /connectors/health.
        api.MapGet("/connectors/status", async (InventoryQueries q, CancellationToken ct) => Results.Ok(List(await q.ConnectorHealthAsync(null, ct)))).Require(Permissions.ReadConnectors);
        api.MapPost("/connectors", async (ConnectorCreate body, HttpContext http, ConnectorService connectors, IAdapterRegistry adapters, CancellationToken ct) =>
        {
            // Creating a source is an administrator action in the site in scope.
            if (!http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator creates connections.");
            return Results.Json(ToDto(await connectors.CreateAsync(body, ct), adapters), statusCode: 201);
        }).Require(Permissions.WriteConnectors);
        api.MapPatch("/connectors/{id:guid}", async (Guid id, ConnectorUpdate body, HttpContext http, ConnectorService connectors, IAdapterRegistry adapters, IdentityReview identity, TimeProvider clock, CancellationToken ct) =>
        {
            if ((body.Config is not null || body.Name is not null || body.Authoritative is not null) && !http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator changes a connection's name or settings.");
            var updated = ToDto(await connectors.UpdateAsync(id, body, ct), adapters);
            // The names it gave are approved now, so connections that waited for them can be matched.
            if (body.Authoritative == true) await identity.SettleAsync([], clock.GetUtcNow(), ct);
            return Results.Ok(updated);
        }).Require(Permissions.WriteConnectors);
        // What would leave the figures, and what would stay because another connection has it too. Changes nothing.
        api.MapGet("/connectors/{id:guid}/removal", async (Guid id, HttpContext http, ConnectionRemoval removal, CancellationToken ct) =>
            http.Access().Roles.Contains(Roles.PlatformAdministrator) ? Results.Ok(await removal.PreviewAsync(id, ct)) : Problems.Forbidden(http, "Only a platform administrator removes a connection.")).Require(Permissions.WriteConnectors);
        api.MapPost("/connectors/{id:guid}/removal", async (Guid id, RemoveBody body, HttpContext http, ConnectionRemoval removal, CancellationToken ct) =>
            http.Access().Roles.Contains(Roles.PlatformAdministrator) ? Results.Ok(await removal.RemoveAsync(id, body.Name, body.Version, ct)) : Problems.Forbidden(http, "Only a platform administrator removes a connection.")).Require(Permissions.WriteConnectors);
        api.MapPost("/connectors/{id:guid}/test", async (Guid id, ConnectorService connectors, CancellationToken ct) => Results.Ok(await connectors.TestAsync(id, ct))).Require(Permissions.WriteConnectors);
        api.MapPost("/connectors/{id:guid}/runs", async (Guid id, RunBody? body, HttpContext http, ConnectorService connectors, CancellationToken ct) =>
        {
            var (run, _) = await connectors.RequestRunAsync(id, body?.Full ?? false, "manual", ct);
            var url = "/api/v1/imports/" + run.PublicId;
            http.Response.Headers.Location = url;
            return Results.Json(new ImportEndpoints.AcceptedDto(run.PublicId, run.Status, url), statusCode: 202);
        }).Require(Permissions.WriteConnectors);
        // Job state is the import run behind it; access is rechecked on every poll.
        api.MapGet("/jobs/{id}", (string id) => Results.Redirect("/api/v1/imports/" + Uri.EscapeDataString(id), permanent: false, preserveMethod: true)).Require(Permissions.ReadImports);
    }

    private static ConnectorDto ToDto(Domain.Entities.SourceInstance s, IAdapterRegistry adapters)
    {
        var adapter = adapters.Find(s.AdapterKind);
        var descriptor = adapter?.Describe() ?? new AdapterDescriptor { Kind = s.AdapterKind, AdapterVersion = "unavailable", SupportedSchemaVersions = [], AcceptedContentTypes = [], RecordKinds = [], EvidenceStates = [], IdStrategy = "", DeletionSemantics = "none", MinimumPrivileges = "", HealthCheck = "" };
        return new ConnectorDto(s.Id, s.Code, s.Name, s.AdapterKind, descriptor.AdapterVersion, s.PermittedEvidenceStates.Split(',', StringSplitOptions.RemoveEmptyEntries), s.Authoritative, s.Paused, s.ScheduleMinutes, s.NextRunAt,
            s.FreshnessLimitMinutes, s.Verification, string.IsNullOrEmpty(s.ConfigJson) ? null : ConnectionSettings.ForReading(s.ConfigJson), s.StoppedReason, adapter is IPullAdapter, WorkflowService.Version(s.RowVersion), descriptor);
    }
}
