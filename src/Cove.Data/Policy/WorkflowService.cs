using System.Text.Json;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

public sealed record WorkItemRequest(string? Type, string? Title, string? Assignee, string? AssigneeName, DateOnly? DueDate, string? RequestKey);
/// <param name="EndpointId">One server address of the system, as the capability list names it.</param>
public sealed record SystemWorkRequest(Guid EndpointId, string? Type, string? Title, string? Assignee, string? AssigneeName, DateOnly? DueDate);
public sealed record TransitionRequest(string To, string? Version, string? Note, string? Assignee, string? AssigneeName, DateOnly? DueDate, string? Blockers,
    string? ChangeReference, DateTimeOffset? ChangeRecordedAt);
public sealed record ExceptionRequest(Guid FindingId, string Justification, string? CompensatingMeasures, string? ResidualExposure, DateOnly? ReviewDate, DateTimeOffset ExpiresAt);
public sealed record DecisionRequest(string Decision, string? ApprovalReference, string? Note, string? Version);
public sealed record ExclusionRequest(Guid SystemId, string Reason, DateTimeOffset? EffectiveFrom, DateTimeOffset ExpiresAt);

/// <summary>
/// Case lifecycle: work items, verification, exceptions and scope exclusions. Every rule that protects the record
/// (no self-approval, fresh evidence after the change, one current decision) is enforced here and again by
/// database constraints, not only in the console.
/// </summary>
public sealed class WorkflowService(CoveDbContext db, ISiteContext site, TimeProvider clock, PolicyEvaluator evaluator, ScopeQueries scope)
{
    /// <summary>The longest an exception or a scope exclusion may last before someone has to look at it again.</summary>
    private const int MaxDays = 366;
    private static readonly string[] WorkTypes = ["investigation", "configurationChange", "upgrade", "replacement", "retirement", "riskReview"];
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        [FindingStatus.Open] = [FindingStatus.Assigned],
        [FindingStatus.Assigned] = [FindingStatus.InProgress, FindingStatus.Open],
        [FindingStatus.InProgress] = [FindingStatus.AwaitingVerification, FindingStatus.Assigned],
        [FindingStatus.AwaitingVerification] = [FindingStatus.VerifiedClosed, FindingStatus.InProgress],
        [FindingStatus.VerifiedClosed] = [],
    };

    public static string Version(uint rowVersion) => rowVersion.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);

    private static void CheckVersion(uint current, string? supplied, string what)
    {
        if (supplied is null) throw WorkflowException.Invalid("version_required", $"State the version of the {what} you are changing, as returned when you last read it.");
        if (!string.Equals(Version(current), supplied, StringComparison.OrdinalIgnoreCase))
            throw WorkflowException.Conflict("stale_version", $"The {what} changed after you read it. Read it again and retry.");
    }

    private async Task SaveAsync(string what, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw WorkflowException.Conflict("stale_version", $"The {what} changed while your request was being applied. Read it again and retry."); }
    }

    private void Audit(string action, string kind, string id, object? details = null) =>
        db.AuditEvents.Add(Pipeline.Audit.Event(site, clock.GetUtcNow(), action, kind, id, null, details));

    // ---------- Work items ----------

    /// <summary>
    /// Requests the corrective work for a finding. A finding has one active item: asking again, with the same or
    /// a different request key, returns the existing item instead of creating another.
    /// </summary>
    public async Task<(WorkItem Item, bool Created)> RequestWorkItemAsync(Guid findingId, WorkItemRequest request, CancellationToken ct)
    {
        var finding = await db.Findings.FirstOrDefaultAsync(f => f.Id == findingId, ct) ?? throw WorkflowException.NotFound("Finding");
        var type = request.Type ?? "investigation";
        if (!WorkTypes.Contains(type)) throw WorkflowException.Invalid("invalid_type", "Work type must be one of: " + string.Join(", ", WorkTypes) + ".");
        if (request.RequestKey is { Length: > 128 }) throw WorkflowException.Invalid("invalid_request_key", "The request key holds 128 characters at most.");
        if (WorkSubjects.Parse(request.RequestKey) is not null) throw WorkflowException.Invalid("invalid_request_key", "This request key is kept for work that starts from a system. Use another one.");

        async Task<WorkItem?> ExistingAsync()
        {
            var link = await db.WorkItemFindings.AsNoTracking().FirstOrDefaultAsync(l => l.FindingId == findingId && l.Active, ct);
            if (link is not null) return await db.WorkItems.FirstAsync(w => w.Id == link.WorkItemId, ct);
            var asked = request.RequestKey is null ? null : await db.WorkItems.FirstOrDefaultAsync(w => w.RequestKey == request.RequestKey, ct);
            // A closed item takes no more work, so a finding tied to it could never be worked on.
            return asked is { Status: FindingStatus.VerifiedClosed } ? throw WorkflowException.Conflict("work_item_closed", "The work item with this request key is closed. Use a new request key.") : asked;
        }
        if (await ExistingAsync() is { } existing)
        {
            await LinkAsync(existing, finding, ct);
            return (existing, false);
        }

        var now = clock.GetUtcNow();
        var item = new WorkItem
        {
            Type = type,
            Title = Trim(request.Title, 400) ?? finding.Title,
            Status = FindingStatus.Open,
            RequestKey = request.RequestKey,
            CreatedBy = site.Actor,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.WorkItems.Add(item);
        db.WorkItemFindings.Add(new WorkItemFinding { WorkItemId = item.Id, FindingId = finding.Id, LinkedAt = now });
        db.WorkItemEvents.Add(new WorkItemEvent { WorkItemId = item.Id, At = now, Actor = site.Actor, Action = "created", ToStatus = item.Status, Note = "Requested for " + finding.PublicId + "." });
        Audit("workItem.created", "workItem", item.Id.ToString(), new { findingId });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // A concurrent retry created it first; the unique indexes guarantee there is exactly one.
            db.ChangeTracker.Clear();
            var winner = await ExistingAsync() ?? throw WorkflowException.Conflict("conflict", "The work item could not be created. Retry.");
            return (winner, false);
        }
        if (Trim(request.Assignee, 256) is not null)
            item = await TransitionAsync(item.Id, new TransitionRequest(FindingStatus.Assigned, Version(item.RowVersion), null, request.Assignee, request.AssigneeName, request.DueDate, null, null, null), false, ct);
        return (item, true);
    }

    /// <summary>
    /// Starts work on a system that a test found not quantum-safe, where no rule has opened a finding. It is an ordinary work item without
    /// a finding, and it closes only on a new test. A system has one at a time: asking again returns it.
    /// </summary>
    public async Task<(WorkItem Item, bool Created)> StartSystemWorkAsync(SystemWorkRequest request, CancellationToken ct)
    {
        var type = request.Type ?? "investigation";
        if (!WorkTypes.Contains(type)) throw WorkflowException.Invalid("invalid_type", "Work type must be one of: " + string.Join(", ", WorkTypes) + ".");
        // Before anything is written: the item would otherwise be left behind without its assignee.
        if (Trim(request.Assignee, 256) is not null && request.DueDate is null) throw WorkflowException.Invalid("due_date_required", "Set a due date.");
        var now = clock.GetUtcNow();
        var window = new QueryWindow(null, null, now);
        var chosen = (await scope.CapabilityAsync(window, ct, p => p.EndpointIds.Contains(request.EndpointId))).Endpoints.FirstOrDefault() ?? throw WorkflowException.NotFound("Server address");
        var subject = WorkSubjects.Of(chosen);
        var prefix = subject.Prefix;

        Task<WorkItem?> ActiveAsync() => db.WorkItems.Where(w => w.RequestKey != null && w.RequestKey.StartsWith(prefix) && w.Status != FindingStatus.VerifiedClosed).OrderBy(w => w.Number).FirstOrDefaultAsync(ct);
        if (await ActiveAsync() is { } existing) return (existing, false);
        if (!(await scope.CapabilityAsync(window, ct, p => WorkSubjects.Of(p) == subject)).Endpoints.Any(e => e.Status is "negative" or "conflicting"))
            throw WorkflowException.Conflict("nothing_to_fix", "No current test shows that this system is not quantum-safe, so there is nothing to start work on.");

        var item = new WorkItem
        {
            Type = type,
            Title = Trim(request.Title, 400) ?? Trim($"Make {chosen.SystemName ?? chosen.AssetName} quantum-safe", 400)!,
            Status = FindingStatus.Open,
            // The number makes the key of each round of work its own, and the unique index keeps two people from starting the same round.
            RequestKey = prefix + (await db.WorkItems.CountAsync(w => w.RequestKey != null && w.RequestKey.StartsWith(prefix), ct) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            CreatedBy = site.Actor,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.WorkItems.Add(item);
        db.WorkItemEvents.Add(new WorkItemEvent { WorkItemId = item.Id, At = now, Actor = site.Actor, Action = "created", ToStatus = item.Status, Note = Trim($"Started from the system {chosen.SystemName ?? chosen.AssetName}.", 2000) });
        Audit("workItem.created", "workItem", item.Id.ToString(), new { subject.Kind, subject.Id });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return (await ActiveAsync() ?? throw WorkflowException.Conflict("conflict", "The work item could not be created. Retry."), false);
        }
        if (Trim(request.Assignee, 256) is not null)
            item = await TransitionAsync(item.Id, new TransitionRequest(FindingStatus.Assigned, Version(item.RowVersion), null, request.Assignee, request.AssigneeName, request.DueDate, null, null, null), false, ct);
        return (item, true);
    }

    /// <summary>
    /// Work that started from a system closes when a scan made after the change finds every server address of that system quantum-safe.
    /// One that was retired closes when nothing connects to it any more.
    /// </summary>
    private async Task VerifySystemAsync(WorkItem item, WorkSubject subject, DateTimeOffset changedAt, DateTimeOffset now, CancellationToken ct)
    {
        subject = await WorkSubjects.CurrentAsync(db, subject, ct);
        var servers = (await scope.CapabilityAsync(new QueryWindow(null, null, now), ct, p => WorkSubjects.Of(p) == subject)).Endpoints;
        if (servers.Count == 0 && item.Type == "retirement") return;
        if (servers.Count == 0) throw WorkflowException.Conflict("stale_evidence", "This system has no server address in scope any more, so no test can confirm the change.");
        static string Named(EndpointCapabilityDto e) => PolicyEvidence.Address(e.Hostname ?? e.AssetName, e.Port);
        var after = servers.ToLookup(e => e.Evidence.Count > 0 && e.Evidence[0].ObservedAt > changedAt);
        if (after[true].Where(e => e.Status != "offered").Select(Named).ToList() is { Count: > 0 } failing)
            throw WorkflowException.Conflict("verification_failed", $"The newest scan after the change does not find quantum-safe key exchange on {string.Join(", ", failing)}.");
        if (after[false].Select(Named).ToList() is { Count: > 0 } untested)
            throw WorkflowException.Conflict("stale_evidence", $"No scan made after the change has tested {string.Join(", ", untested)}.");
    }

    private async Task LinkAsync(WorkItem item, Finding finding, CancellationToken ct)
    {
        if (await db.WorkItemFindings.AnyAsync(l => l.FindingId == finding.Id && l.Active, ct)) return;
        db.WorkItemFindings.Add(new WorkItemFinding { WorkItemId = item.Id, FindingId = finding.Id, LinkedAt = clock.GetUtcNow() });
        db.WorkItemEvents.Add(new WorkItemEvent { WorkItemId = item.Id, At = clock.GetUtcNow(), Actor = site.Actor, Action = "findingLinked", Note = finding.PublicId + " shares this corrective change." });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Moves a work item, and the findings that share it, through the lifecycle with optimistic concurrency.</summary>
    public async Task<WorkItem> TransitionAsync(Guid workItemId, TransitionRequest request, bool callerMayVerify, CancellationToken ct)
    {
        var item = await db.WorkItems.FirstOrDefaultAsync(w => w.Id == workItemId, ct) ?? throw WorkflowException.NotFound("Work item");
        CheckVersion(item.RowVersion, request.Version, "work item");
        if (!Allowed.TryGetValue(item.Status, out var next) || !next.Contains(request.To))
            throw WorkflowException.Conflict("invalid_transition", $"A work item cannot move from {item.Status} to {request.To}.");
        var now = clock.GetUtcNow();
        var from = item.Status;
        var findings = await (from l in db.WorkItemFindings where l.WorkItemId == item.Id && l.Active join f in db.Findings on l.FindingId equals f.Id select f).ToListAsync(ct);

        switch (request.To)
        {
            case FindingStatus.Assigned:
                item.Assignee = Trim(request.Assignee, 256) ?? item.Assignee ?? throw WorkflowException.Invalid("assignee_required", "Name the person who will do the work.");
                item.AssigneeName = Trim(request.AssigneeName, 256) ?? item.AssigneeName;
                item.DueDate = request.DueDate ?? item.DueDate ?? throw WorkflowException.Invalid("due_date_required", "Set a due date.");
                break;
            case FindingStatus.AwaitingVerification:
                item.ChangeReference = Trim(request.ChangeReference, 400) ?? throw WorkflowException.Invalid("change_reference_required", "Give the change record this work was done under.");
                item.ChangeRecordedAt = request.ChangeRecordedAt ?? throw WorkflowException.Invalid("change_time_required", "State when the change took effect.");
                if (item.ChangeRecordedAt > now) throw WorkflowException.Invalid("change_time_in_future", "The change time cannot be in the future.");
                item.Implementer = site.Actor;
                foreach (var f in findings) f.EvidenceFloor = item.ChangeRecordedAt;
                break;
            case FindingStatus.VerifiedClosed:
                await VerifyAsync(item, findings, callerMayVerify, now, ct);
                break;
        }
        if (request.Blockers is not null) item.Blockers = Trim(request.Blockers, 2000);
        item.Status = request.To;
        item.UpdatedAt = now;
        db.WorkItemEvents.Add(new WorkItemEvent { WorkItemId = item.Id, At = now, Actor = site.Actor, Action = "transition", FromStatus = from, ToStatus = request.To, Note = Trim(request.Note, 2000) });
        // A check of the evidence may have run meanwhile and written lines of its own. This one comes after them.
        var recorded = clock.GetUtcNow();
        foreach (var f in findings.Where(f => f.Status != request.To))
        {
            db.FindingEvents.Add(new FindingEvent { FindingId = f.Id, At = recorded, Actor = site.Actor, Kind = request.To == FindingStatus.VerifiedClosed ? "verified" : "statusChanged", FromStatus = f.Status, ToStatus = request.To, Note = Trim(request.Note, 2000), KnownAsOf = now });
            f.Status = request.To;
            if (request.To == FindingStatus.VerifiedClosed) f.ClosedAt = now;
        }
        Audit("workItem.transition", "workItem", item.Id.ToString(), new { from, to = request.To });
        await SaveAsync("work item", ct);
        return item;
    }

    /// <summary>
    /// Closure needs an authorized reviewer who did not implement the change, and fresh evidence for the affected
    /// scope collected after the recorded change that satisfies the rule. A ticket closure alone is not validation.
    /// </summary>
    private async Task VerifyAsync(WorkItem item, List<Finding> findings, bool callerMayVerify, DateTimeOffset now, CancellationToken ct)
    {
        if (!callerMayVerify) throw WorkflowException.Forbidden("not_authorized_to_verify", "Verifying needs the role reviewer and an account that may approve.");
        if (string.Equals(item.Implementer, site.Actor, StringComparison.OrdinalIgnoreCase) || string.Equals(item.Assignee, site.Actor, StringComparison.OrdinalIgnoreCase))
            throw WorkflowException.Conflict("self_approval", "The person who implemented or was assigned the change cannot verify it.");
        if (item.ChangeRecordedAt is not { } changedAt) throw WorkflowException.Conflict("change_not_recorded", "No change has been recorded for this work item.");
        if (WorkSubjects.Parse(item.RequestKey) is { } subject) await VerifySystemAsync(item, subject, changedAt, now, ct);
        foreach (var finding in findings)
        {
            var versionId = await (from v in db.PolicyVersions where v.ProfileId == finding.ProfileId && v.Status == "active" select (Guid?)v.Id).FirstOrDefaultAsync(ct)
                ?? throw WorkflowException.Conflict("policy_not_active", "The policy this finding was raised under has no active version to verify against.");
            var assessments = await evaluator.EvaluateAsync(new EvaluationRequest(versionId, changedAt, now.AddMicroseconds(1), Trigger: "verification", OnlySegments: [finding.SegmentId!.Value]), ct);
            var result = assessments.FirstOrDefault(a => a.SubjectKey == finding.Key);
            if (result is null || result.Result != AssessmentResult.Pass)
            {
                var reason = result?.Result == AssessmentResult.Fail ? "verification_failed" : "stale_evidence";
                throw WorkflowException.Conflict(reason, result?.Result == AssessmentResult.Fail
                    ? "Evidence collected after the change still contradicts the rule. " + result.Reason
                    : "There is not enough fresh evidence collected after the recorded change to verify it. " + (result?.Reason ?? ""));
            }
        }
        item.VerifiedBy = site.Actor;
        item.VerifiedAt = now;
    }

    // ---------- Exceptions ----------

    public async Task<ExceptionDecision> RequestExceptionAsync(ExceptionRequest request, CancellationToken ct)
    {
        var finding = await db.Findings.FirstOrDefaultAsync(f => f.Id == request.FindingId, ct) ?? throw WorkflowException.NotFound("Finding");
        var now = clock.GetUtcNow();
        if (string.IsNullOrWhiteSpace(request.Justification)) throw WorkflowException.Invalid("justification_required", "Explain why the exception is needed.");
        if (string.IsNullOrWhiteSpace(request.CompensatingMeasures)) throw WorkflowException.Invalid("compensating_measures_required", "Say what limits the risk while the exception is in force.");
        if (string.IsNullOrWhiteSpace(request.ResidualExposure)) throw WorkflowException.Invalid("residual_exposure_required", "Say what risk is left while the exception is in force.");
        if (request.ExpiresAt <= now) throw WorkflowException.Invalid("expiry_in_past", "An exception must expire in the future.");
        if (request.ExpiresAt > now.AddDays(MaxDays)) throw WorkflowException.Invalid("expiry_too_far", "An exception lasts one year at most; request a new one after review.");
        if (await db.Exceptions.AnyAsync(e => e.FindingId == finding.Id && (e.Status == "requested" || e.Status == "approved"), ct))
            throw WorkflowException.Conflict("exception_exists", "This finding already has a requested or approved exception.");
        var exception = new ExceptionDecision
        {
            FindingId = finding.Id,
            Status = "requested",
            RequestedBy = site.Actor,
            RequestedAt = now,
            Justification = Trim(request.Justification, 2000)!,
            CompensatingMeasures = Trim(request.CompensatingMeasures, 2000),
            ResidualExposure = Trim(request.ResidualExposure, 2000),
            ReviewDate = request.ReviewDate,
            ExpiresAt = request.ExpiresAt,
        };
        db.Exceptions.Add(exception);
        db.FindingEvents.Add(new FindingEvent { FindingId = finding.Id, At = now, Actor = site.Actor, Kind = "exceptionRequested", FromStatus = finding.Status, ToStatus = finding.Status, Note = exception.Justification, KnownAsOf = now });
        Audit("exception.requested", "exception", exception.Id.ToString(), new { findingId = finding.Id });
        await db.SaveChangesAsync(ct);
        return exception;
    }

    public async Task<ExceptionDecision> DecideExceptionAsync(Guid exceptionId, DecisionRequest request, CancellationToken ct)
    {
        var exception = await db.Exceptions.FirstOrDefaultAsync(e => e.Id == exceptionId, ct) ?? throw WorkflowException.NotFound("Exception");
        CheckVersion(exception.RowVersion, request.Version, "exception");
        var now = clock.GetUtcNow();
        var finding = await db.Findings.FirstAsync(f => f.Id == exception.FindingId, ct);
        switch (request.Decision)
        {
            case "approve" or "reject":
                if (exception.Status != "requested") throw WorkflowException.Conflict("already_decided", "This exception has already been decided.");
                if (string.Equals(exception.RequestedBy, site.Actor, StringComparison.OrdinalIgnoreCase))
                    throw WorkflowException.Conflict("self_approval", "The person who requested an exception cannot decide it.");
                if (request.Decision == "approve" && exception.ExpiresAt <= now) throw WorkflowException.Conflict("expiry_in_past", "The requested expiry has already passed.");
                if (request.Decision == "approve" && string.IsNullOrWhiteSpace(request.ApprovalReference)) throw WorkflowException.Invalid("approval_reference_required", "Give the approval reference for this decision.");
                exception.Status = request.Decision == "approve" ? "approved" : "rejected";
                exception.DecisionMaker = site.Actor;
                exception.DecidedAt = now;
                exception.ApprovalReference = Trim(request.ApprovalReference, 400);
                break;
            case "revoke":
                if (exception.Status != "approved") throw WorkflowException.Conflict("not_approved", "Only an approved exception can be revoked.");
                exception.Status = "revoked";
                exception.ExpiredAt = now;
                break;
            default:
                throw WorkflowException.Invalid("invalid_decision", "Decision must be approve, reject or revoke.");
        }
        db.FindingEvents.Add(new FindingEvent { FindingId = finding.Id, At = now, Actor = site.Actor, Kind = "exception" + char.ToUpperInvariant(exception.Status[0]) + exception.Status[1..], FromStatus = finding.Status, ToStatus = finding.Status, Note = Trim(request.Note, 2000) ?? "The underlying result is unchanged and stays visible.", KnownAsOf = now });
        Audit("exception." + exception.Status, "exception", exception.Id.ToString(), new { findingId = finding.Id });
        await SaveAsync("exception", ct);
        return exception;
    }

    /// <summary>Returns expired exceptions and exclusions to review. Safe to run from any replica at any time.</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var count = 0;
        // Time ran out; whoever happened to open the page did not do this.
        void Expired(string kind, Guid id) => db.AuditEvents.Add(new AuditEvent { SiteId = site.SiteId, Actor = "system", ActorKind = "system", Action = kind + ".expired", ResourceKind = kind, ResourceId = id.ToString(), At = now });
        foreach (var exception in await db.Exceptions.Where(e => e.Status == "approved" && e.ExpiresAt <= now).ToListAsync(ct))
        {
            exception.Status = "expired";
            exception.ExpiredAt = now;
            var finding = await db.Findings.FirstAsync(f => f.Id == exception.FindingId, ct);
            db.FindingEvents.Add(new FindingEvent { FindingId = finding.Id, At = now, Actor = "system", Kind = "exceptionExpired", FromStatus = finding.Status, ToStatus = finding.Status, Note = $"{exception.PublicId} expired and the finding is back in review.", KnownAsOf = now });
            Expired("exception", exception.Id);
            count++;
        }
        foreach (var exclusion in await db.ScopeExclusions.Where(e => e.Status == "approved" && e.ExpiresAt <= now).ToListAsync(ct))
        {
            exclusion.Status = "expired";
            Expired("scopeExclusion", exclusion.Id);
            count++;
        }
        if (count > 0)
        {
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); /* another replica expired them first */ }
        }
        return count;
    }

    // ---------- Scope exclusions ----------

    public async Task<ScopeExclusion> RequestExclusionAsync(ExclusionRequest request, CancellationToken ct)
    {
        if (!await db.Systems.AnyAsync(s => s.Id == request.SystemId, ct)) throw WorkflowException.NotFound("System");
        var now = clock.GetUtcNow();
        if (string.IsNullOrWhiteSpace(request.Reason)) throw WorkflowException.Invalid("reason_required", "Explain why the system should be excluded.");
        if (request.ExpiresAt <= now) throw WorkflowException.Invalid("expiry_in_past", "An exclusion must expire in the future.");
        if (request.ExpiresAt > now.AddDays(MaxDays)) throw WorkflowException.Invalid("expiry_too_far", "An exclusion lasts one year at most; request a new one after review.");
        if (await db.ScopeExclusions.AnyAsync(e => e.SystemId == request.SystemId && (e.Status == "requested" || e.Status == "approved"), ct))
            throw WorkflowException.Conflict("exclusion_exists", "This system already has a requested or approved exclusion.");
        var exclusion = new ScopeExclusion { SystemId = request.SystemId, Reason = Trim(request.Reason, 1000)!, Status = "requested", RequestedBy = site.Actor, RequestedAt = now, EffectiveFrom = request.EffectiveFrom, ExpiresAt = request.ExpiresAt };
        db.ScopeExclusions.Add(exclusion);
        Audit("scopeExclusion.requested", "scopeExclusion", exclusion.Id.ToString(), new { request.SystemId });
        await db.SaveChangesAsync(ct);
        return exclusion;
    }

    public async Task<ScopeExclusion> DecideExclusionAsync(Guid id, DecisionRequest request, CancellationToken ct)
    {
        var exclusion = await db.ScopeExclusions.FirstOrDefaultAsync(e => e.Id == id, ct) ?? throw WorkflowException.NotFound("Scope exclusion");
        CheckVersion(exclusion.RowVersion, request.Version, "exclusion");
        var now = clock.GetUtcNow();
        switch (request.Decision)
        {
            case "approve" or "reject":
                if (exclusion.Status != "requested") throw WorkflowException.Conflict("already_decided", "This exclusion has already been decided.");
                if (string.Equals(exclusion.RequestedBy, site.Actor, StringComparison.OrdinalIgnoreCase)) throw WorkflowException.Conflict("self_approval", "The person who requested an exclusion cannot decide it.");
                if (request.Decision == "approve" && exclusion.ExpiresAt <= now) throw WorkflowException.Conflict("expiry_in_past", "The requested expiry has already passed.");
                if (request.Decision == "approve" && string.IsNullOrWhiteSpace(request.ApprovalReference)) throw WorkflowException.Invalid("approval_reference_required", "Give the approval reference for this decision.");
                exclusion.Status = request.Decision == "approve" ? "approved" : "rejected";
                exclusion.DecidedBy = site.Actor;
                exclusion.DecidedAt = now;
                exclusion.ApprovalReference = Trim(request.ApprovalReference, 400);
                exclusion.EffectiveFrom ??= DateTimeOffset.MinValue;
                break;
            case "revoke":
                if (exclusion.Status != "approved") throw WorkflowException.Conflict("not_approved", "Only an approved exclusion can be revoked.");
                exclusion.Status = "revoked";
                exclusion.ExpiresAt = now;
                break;
            default:
                throw WorkflowException.Invalid("invalid_decision", "Decision must be approve, reject or revoke.");
        }
        Audit("scopeExclusion." + exclusion.Status, "scopeExclusion", exclusion.Id.ToString(), new { exclusion.SystemId });
        await SaveAsync("exclusion", ct);
        return exclusion;
    }

    // ---------- Policy versions ----------

    public async Task<(PolicyProfile Profile, PolicyVersion Version)> SaveDraftAsync(string profileKey, string? name, string? description, string? ownerName, string? reference, bool fictional,
        string rulesJson, string? reasoning, CancellationToken ct)
    {
        var rules = PolicyRuleSet.Parse(rulesJson);
        if (string.IsNullOrWhiteSpace(profileKey) || profileKey.Length > 100 || !profileKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw WorkflowException.Invalid("invalid_profile_key", "A profile key is 1-100 letters, digits, '-', '_' or '.'.");
        var now = clock.GetUtcNow();
        var profile = await db.PolicyProfiles.FirstOrDefaultAsync(p => p.Key == profileKey, ct);
        if (profile is null)
        {
            profile = new PolicyProfile { Key = profileKey, Name = Trim(name, 400) ?? profileKey, Description = Trim(description, 2000), OwnerName = Trim(ownerName, 400), Reference = Trim(reference, 400), Fictional = fictional, CreatedBy = site.Actor, CreatedAt = now };
            db.PolicyProfiles.Add(profile);
        }
        var last = await db.PolicyVersions.Where(v => v.ProfileId == profile.Id).MaxAsync(v => (int?)v.Number, ct) ?? 0;
        var version = new PolicyVersion
        {
            ProfileId = profile.Id,
            Number = last + 1,
            Status = "draft",
            RulesJson = JsonSerializer.Serialize(rules, PolicyRuleSet.Json),
            Reasoning = Trim(reasoning, 4000),
            RegistryVersion = AlgorithmRegistry.Version,
            CreatedBy = site.Actor,
            CreatedAt = now,
        };
        db.PolicyVersions.Add(version);
        Audit("policy.drafted", "policyVersion", version.Id.ToString(), new { profile = profile.Key, version.Number });
        await db.SaveChangesAsync(ct);
        return (profile, version);
    }

    /// <summary>Saves a template as a draft. It takes the same path as a draft a person writes, so nothing is judged until others approve and activate it.</summary>
    public async Task<(PolicyProfile Profile, PolicyVersion Version)> DraftFromTemplateAsync(string templateKey, CancellationToken ct)
    {
        var template = PolicyTemplates.Find(templateKey) ?? throw WorkflowException.NotFound("Policy template");
        var rules = JsonSerializer.Serialize(template.Rules, PolicyRuleSet.Json);
        if (await (from v in db.PolicyVersions join p in db.PolicyProfiles on v.ProfileId equals p.Id where p.Key == template.Key && v.Status == "draft" && v.RulesJson == rules select v.Id).AnyAsync(ct))
            throw WorkflowException.Conflict("draft_exists", "A draft of this template is already waiting in this site. Review or change that one.");
        var source = template.Sources.First(s => s.Read);
        return await SaveDraftAsync(template.Key, template.Name, template.Notice + " " + template.Summary, null, source.Title + ", " + source.Url, false, rules, PolicyTemplates.Reasoning(template), ct);
    }

    /// <summary>
    /// approve (by someone other than the author), activate (retires the profile's previous active version), retire or keep.
    /// Retiring the active version stops its checks, so it takes two people like approving one: the first gives the reason,
    /// and a different person who may approve confirms. "keep" ends such a request and the version stays active.
    /// </summary>
    public async Task<PolicyVersion> DecidePolicyAsync(Guid versionId, string action, string? version, DateTimeOffset? effectiveFrom, string? reason, bool mayApprove, CancellationToken ct)
    {
        var v = await db.PolicyVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw WorkflowException.NotFound("Policy version");
        CheckVersion(v.RowVersion, version, "policy version");
        var now = clock.GetUtcNow();
        var done = action;
        // Asking for the active version to be retired is the one step a policy author may take without the approval right.
        if (!mayApprove && !(action == "retire" && v is { Status: "active", RetireRequestedBy: null }) && !(action == "keep" && Mine(v.RetireRequestedBy)))
            throw WorkflowException.Forbidden("approval_required", "This step needs an account that may approve.");
        switch (action)
        {
            case "approve":
                if (v.Status != "draft") throw WorkflowException.Conflict("invalid_transition", "Only a draft can be approved.");
                if (string.Equals(v.CreatedBy, site.Actor, StringComparison.OrdinalIgnoreCase)) throw WorkflowException.Conflict("self_approval", "The author of a policy version cannot approve it.");
                v.Status = "approved"; v.ApprovedBy = site.Actor; v.ApprovedAt = now;
                break;
            case "activate":
                if (v.Status != "approved") throw WorkflowException.Conflict("invalid_transition", "Only an approved version can be activated.");
                foreach (var previous in await db.PolicyVersions.Where(x => x.ProfileId == v.ProfileId && x.Status == "active").ToListAsync(ct))
                {
                    previous.Status = "retired"; previous.RetiredAt = now; previous.EffectiveTo = effectiveFrom ?? now;
                }
                v.Status = "active"; v.ActivatedAt = now; v.EffectiveFrom = effectiveFrom ?? now;
                break;
            case "retire":
                if (v.Status is not ("active" or "approved" or "draft")) throw WorkflowException.Conflict("invalid_transition", "This version is already retired.");
                if (v is { Status: "active", RetireRequestedBy: null })
                {
                    if (string.IsNullOrWhiteSpace(reason)) throw WorkflowException.Invalid("reason_required", "Say why this policy should be retired.");
                    v.RetireRequestedBy = site.Actor; v.RetireRequestedAt = now; v.RetireReason = Trim(reason, 1000);
                    done = "retireRequested";
                    break;
                }
                if (v.Status == "active" && Mine(v.RetireRequestedBy)) throw WorkflowException.Conflict("self_approval", "The person who asked to retire a policy cannot confirm it.");
                v.Status = "retired"; v.RetiredAt = now; v.EffectiveTo ??= now;
                break;
            case "keep":
                if (v is not { Status: "active", RetireRequestedBy: not null }) throw WorkflowException.Conflict("nothing_to_reverse", "Nobody has asked to retire this version.");
                v.RetireRequestedBy = null; v.RetireRequestedAt = null; v.RetireReason = null;
                done = "kept";
                break;
            default:
                throw WorkflowException.Invalid("invalid_action", "Action must be approve, activate, retire or keep.");
        }
        Audit("policy." + done, "policyVersion", v.Id.ToString(), new { v.Number });
        await SaveAsync("policy version", ct);
        return v;
    }

    private bool Mine(string? subject) => string.Equals(subject, site.Actor, StringComparison.OrdinalIgnoreCase);

    // ---------- Matching review ----------

    public async Task<MatchCandidate> DecideMatchAsync(Guid candidateId, string decision, Guid? assetId, Guid? endpointId, string reason, Pipeline.Correlator correlator, CancellationToken ct)
    {
        var candidate = await db.MatchCandidates.FirstOrDefaultAsync(m => m.Id == candidateId, ct) ?? throw WorkflowException.NotFound("Match candidate");
        if (string.IsNullOrWhiteSpace(reason)) throw WorkflowException.Invalid("reason_required", "Record the reason for this decision.");
        if (decision is not ("confirm" or "reject" or "reverse")) throw WorkflowException.Invalid("invalid_decision", "Decision must be confirm, reject or reverse.");
        var flow = await db.Flows.AsNoTracking().FirstOrDefaultAsync(f => f.Id == candidate.SubjectId, ct) ?? throw WorkflowException.NotFound("Observation");
        var now = clock.GetUtcNow();
        if (decision == "confirm")
        {
            if (candidate.Aspect == "clientAsset" && (assetId is null || !await db.Assets.AnyAsync(a => a.Id == assetId && a.RetiredAt == null, ct))) throw WorkflowException.Invalid("asset_required", "Choose a machine from this site.");
            if (candidate.Aspect == "endpoint" && (endpointId is null || !await db.Endpoints.AnyAsync(e => e.Id == endpointId && e.RetiredAt == null, ct))) throw WorkflowException.Invalid("endpoint_required", "Choose an endpoint from this site.");
            if (candidate.Aspect is not ("clientAsset" or "endpoint")) throw WorkflowException.Invalid("not_decidable", "This kind of candidate is resolved by correcting inventory, not by a match decision.");
        }
        if (decision == "reverse" && candidate.Status is not ("confirmed" or "rejected")) throw WorkflowException.Conflict("nothing_to_reverse", "There is no decision to reverse.");
        var key = Pipeline.Correlator.SubjectKey(flow);
        foreach (var previous in await db.MatchDecisions.Where(d => d.SubjectKey == key && d.Aspect == candidate.Aspect && d.SupersededAt == null).ToListAsync(ct)) previous.SupersededAt = now;
        db.MatchDecisions.Add(new MatchDecision { MatchCandidateId = candidate.Id, SubjectKey = key, Aspect = candidate.Aspect, Decision = decision, ChosenAssetId = decision == "confirm" ? assetId : null, ChosenEndpointId = decision == "confirm" ? endpointId : null, Reviewer = site.Actor, Reason = Trim(reason, 1000)!, At = now });
        candidate.Status = decision switch { "confirm" => "confirmed", "reject" => "rejected", _ => "open" };
        candidate.DecidedAt = now;
        candidate.DecidedBy = site.Actor;
        candidate.DecisionReason = Trim(reason, 1000);
        Audit("match." + decision, "matchCandidate", candidate.Id.ToString(), new { flowId = flow.Id, candidate.Aspect });
        await db.SaveChangesAsync(ct);
        await correlator.CorrelateAsync([flow.Id], now, ct);
        await evaluator.OnFlowsChangedAsync([flow.Id], ct);
        return await db.MatchCandidates.AsNoTracking().FirstAsync(m => m.Id == candidateId, ct);
    }

    /// <summary>Treats two inventory records as one asset. Neither source record is changed or lost.</summary>
    public async Task<AssetMerge> MergeAssetsAsync(Guid survivingId, Guid mergedId, string reason, Pipeline.Correlator correlator, CancellationToken ct)
    {
        if (survivingId == mergedId) throw WorkflowException.Invalid("same_asset", "Choose two different machines.");
        if (string.IsNullOrWhiteSpace(reason)) throw WorkflowException.Invalid("reason_required", "Record the reason for this merge.");
        return await WithInventoryAsync(() => MergeLockedAsync(survivingId, mergedId, reason, correlator, ct), ct);
    }

    private async Task<AssetMerge> MergeLockedAsync(Guid survivingId, Guid mergedId, string reason, Pipeline.Correlator correlator, CancellationToken ct)
    {
        if (await db.Assets.CountAsync(a => (a.Id == survivingId || a.Id == mergedId) && a.RetiredAt == null, ct) != 2) throw WorkflowException.NotFound("Asset");
        if (await db.AssetMerges.AnyAsync(m => m.Status == "active" && (m.MergedAssetId == mergedId || m.MergedAssetId == survivingId || m.SurvivingAssetId == mergedId), ct))
            throw WorkflowException.Conflict("merge_exists", "One of these machines is already part of an active merge.");
        var merge = new AssetMerge { SurvivingAssetId = survivingId, MergedAssetId = mergedId, Status = "active", DecidedBy = site.Actor, DecidedAt = clock.GetUtcNow(), Reason = Trim(reason, 1000)! };
        db.AssetMerges.Add(merge);
        Audit("asset.merged", "assetMerge", merge.Id.ToString(), new { survivingId, mergedId });
        await db.SaveChangesAsync(ct);
        await RematchAsync(correlator, survivingId, mergedId, ct);
        return merge;
    }

    public Task<AssetMerge> ReverseMergeAsync(Guid mergeId, string reason, Pipeline.Correlator correlator, CancellationToken ct) =>
        WithInventoryAsync(() => ReverseLockedAsync(mergeId, reason, correlator, ct), ct);

    private async Task<AssetMerge> ReverseLockedAsync(Guid mergeId, string reason, Pipeline.Correlator correlator, CancellationToken ct)
    {
        var merge = await db.AssetMerges.FirstOrDefaultAsync(m => m.Id == mergeId, ct) ?? throw WorkflowException.NotFound("Asset merge");
        if (merge.Status != "active") throw WorkflowException.Conflict("already_reversed", "This merge has already been reversed.");
        if (string.IsNullOrWhiteSpace(reason)) throw WorkflowException.Invalid("reason_required", "Record the reason for reversing this merge.");
        merge.Status = "reversed"; merge.ReversedBy = site.Actor; merge.ReversedAt = clock.GetUtcNow(); merge.ReverseReason = Trim(reason, 1000);
        Audit("asset.mergeReversed", "assetMerge", merge.Id.ToString());
        await db.SaveChangesAsync(ct);
        await RematchAsync(correlator, merge.SurvivingAssetId, merge.MergedAssetId, ct);
        return merge;
    }

    /// <summary>
    /// A merge and the connections it moves are one transaction, under the lock every import takes: a request that is given up
    /// leaves nothing behind, and no import writes the same connections meanwhile.
    /// </summary>
    private Task<T> WithInventoryAsync<T>(Func<Task<T>> work, CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Somebody is waiting for the answer.
        try { await db.LockInventoryAsync(site.SiteId, TimeSpan.FromSeconds(20), "An import is being published.", ct); }
        catch (InvalidOperationException) { throw WorkflowException.Conflict("import_running", "An import is being published, and this decision has to wait for it. Try again in a few minutes."); }
        var result = await work();
        await tx.CommitAsync(ct);
        return result;
    });

    /// <summary>Matches the connections of two machines again: those that have either as their client, and those a sensor reported under one of their names.</summary>
    private async Task RematchAsync(Pipeline.Correlator correlator, Guid one, Guid other, CancellationToken ct)
    {
        // A record of another connection may stand for either of them, or either may stand for such a record.
        var ids = await db.Assets.AsNoTracking().Where(a => a.Id == one || a.Id == other || a.SupersededById == one || a.SupersededById == other
            || db.Assets.Any(m => (m.Id == one || m.Id == other) && m.SupersededById == a.Id)).Select(a => a.Id).ToListAsync(ct);
        var names = await db.AssetAliases.AsNoTracking().Where(a => ids.Contains(a.AssetId) && (a.AliasKind == "computer" || a.AliasKind == "hostname")).Select(a => a.Value).Distinct().ToListAsync(ct);
        var flows = await db.Flows.AsNoTracking().Where(f => (f.ClientAssetId != null && ids.Contains(f.ClientAssetId.Value)) || names.Contains(f.Computer.Trim())).Select(f => f.Id).ToListAsync(ct);
        await correlator.CorrelateAsync(flows, clock.GetUtcNow(), ct);
    }

    private static string? Trim(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length > max ? text.Trim()[..max] : text.Trim();
}
