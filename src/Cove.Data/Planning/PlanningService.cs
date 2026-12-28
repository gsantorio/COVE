using System.Text.Json;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

public sealed record ObligationDraft(string Key, string Title, string? Description, string? Authority, string? ContractBasis, DateOnly? EffectiveFrom, DateOnly? EffectiveTo, bool Fictional);
public sealed record ObligationDecision(string Action, string? ApprovalReference, string? Version);
public sealed record ScopeProposal(string ObligationKey, string SubjectKind, Guid SubjectId);
public sealed record ScopeDecision(string Decision, string? Reason, string? Version);
public sealed record Reassignment(string SubjectKind, Guid SubjectId, string Responsibility, string OwnerName, string? OwnerReference, string? SupportGroup, string? EscalationContact, DateTimeOffset? EffectiveFrom, string Reason);
public sealed record OverrideRequest(string Placement, string Reason, DateOnly? ReviewDate);
public sealed record MilestoneCreate(string Key, string Title, string Track, Guid? ServiceId, string? OwnerName, DateOnly TargetDate, DateOnly? ForecastDate, int DurationDays);
public sealed record MilestoneUpdate(string? Version, DateOnly? ForecastDate, DateOnly? TargetDate, string? Status, string? OwnerName, int? DurationDays, string? Reason);
public sealed record MilestoneLinkRequest(Guid PrerequisiteId, int LagDays);
/// <param name="SystemIds">The chosen systems. Ignored for the whole site.</param>
/// <param name="ProfileId">With <paramref name="RuleKey"/>: the policy and its rule, for the measure "rule" only.</param>
/// <param name="Version">When changing a goal: the version last read.</param>
/// <param name="Reason">Needed when a change moves the target date.</param>
public sealed record GoalDraft(string? Name, string? Measure, Guid? ProfileId, string? RuleKey, bool WholeSite, IReadOnlyList<Guid>? SystemIds, DateOnly? TargetDate, string? OwnerName, string? Version, string? Reason);
/// <param name="Date">A year ("2035") or a day ("2035-06-30"). Null takes the date away.</param>
/// <param name="Version">The version last read, 0 when no date was ever set.</param>
public sealed record ThreatDateChange(string? Date, string? Basis, int? Version);
/// <param name="FollowUpDate">Null takes the date away.</param>
/// <param name="Was">The date the person saw, so that a change by somebody else is not lost.</param>
public sealed record FollowUpChange(DateOnly? FollowUpDate, DateOnly? Was);
public sealed record UpgradeCreate(string Key, string Title, string? Product, string? TargetRelease, string? OwnerName);
public sealed record ConsumerRequest(Guid ServiceId, DateTimeOffset? WindowStart, DateTimeOffset? WindowEnd, string? OwnerName, string? Note);
public sealed record BudgetLineCreate(string Key, string Period, string Category, string Description, decimal? Hours, decimal? Rate, decimal? Amount, string Currency, Guid? MilestoneId, Guid? UpgradeId, Guid? ServiceId, string? Basis);

/// <summary>
/// The migration plan: obligations and their confirmed scope, effective-dated responsibility, dated ordering overrides,
/// milestones with prerequisites, shared upgrades and budget lines. Every change is attributed and logged; nothing is overwritten silently.
/// </summary>
public sealed partial class PlanningService(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    public static readonly string[] Tracks = ["tls", "keyEstablishment", "signature", "serviceClosure", "other"];
    private static readonly string[] Statuses = ["planned", "inProgress", "done", "cancelled"];
    private static readonly string[] Responsibilities = ["service", "technical", "program"];

    private static string? Trim(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length > max ? text.Trim()[..max] : text.Trim();
    private static string Key(string? key) => key is { Length: > 0 and <= 64 } k && k.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
        ? k : throw WorkflowException.Invalid("invalid_key", "A key is 1 to 64 letters, digits, dots, dashes or underscores.");
    private static string Required(string? text, string code, string message, int max = 400) => Trim(text, max) ?? throw WorkflowException.Invalid(code, message);

    private static void CheckVersion(uint current, string? supplied, string what)
    {
        if (supplied is null) throw WorkflowException.Invalid("version_required", $"State the version of the {what} you are changing, as returned when you last read it.");
        if (!string.Equals(WorkflowService.Version(current), supplied, StringComparison.OrdinalIgnoreCase))
            throw WorkflowException.Conflict("stale_version", $"The {what} changed after you read it. Read it again and retry.");
    }

    private async Task SaveAsync(string what, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw WorkflowException.Conflict("stale_version", $"The {what} changed while your request was being applied. Read it again and retry."); }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_", StringComparison.Ordinal) == true)
        { throw WorkflowException.Conflict("already_exists", $"A {what} with this key already exists in this site."); }
    }

    private void Audit(string action, string kind, string? id, object? details = null) =>
        db.AuditEvents.Add(Pipeline.Audit.Event(site, clock.GetUtcNow(), action, kind, id, null, details));

    private void Log(string subjectKind, string subjectKey, string field, string? oldValue, string? newValue, string? reason) =>
        db.PlanChanges.Add(new PlanChange { SubjectKind = subjectKind, SubjectKey = subjectKey, Field = field, OldValue = oldValue, NewValue = newValue, Reason = Trim(reason, 1000), ChangedBy = site.Actor, ChangedAt = clock.GetUtcNow() });

    private static string D(DateOnly? d) => d?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private async Task RequireSubjectAsync(string kind, Guid id, CancellationToken ct)
    {
        var exists = kind switch
        {
            "system" => await db.Systems.AnyAsync(s => s.Id == id && s.RetiredAt == null, ct),
            "service" => await db.Services.AnyAsync(s => s.Id == id && s.RetiredAt == null, ct),
            _ => throw WorkflowException.Invalid("invalid_subject", "The subject must be a system or a service."),
        };
        if (!exists) throw WorkflowException.NotFound(kind == "system" ? "System" : "Service");
    }

    // ---------- Threat date (FR-22) ----------

    private const int LastThreatYear = 2100;

    /// <summary>
    /// Records when to ask a supplier again. The date is the site's own plan and no part of what the supplier said. A letter that came
    /// both ways, in the context file and in the owner template, is one statement, so both of its rows get the date. What the same letter says
    /// about another release is another statement, with a date of its own.
    /// </summary>
    public async Task SetFollowUpAsync(Guid statementId, FollowUpChange change, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var shown = (await ServiceConstraints.StatementsAsync(db, today, ct)).Find(s => s.Id == statementId && s.Kind == FactKinds.SupplierResponse) ?? throw WorkflowException.NotFound("Supplier statement");
        if (change.FollowUpDate < today) throw WorkflowException.Invalid("invalid_date", "The follow-up date must be today or later.");
        if (shown.FollowUpDate != change.Was) throw WorkflowException.Conflict("stale_version", "The follow-up date changed after you read it. Read it again and retry.");
        if (shown.FollowUpDate == change.FollowUpDate) return;

        bool Same(Guid id, string? product, string? release, string? reference) => id == statementId || (reference is not null && product is not null
            && ServiceConstraints.SameLetter(product, reference) == ServiceConstraints.SameLetter(shown.Product, shown.Reference) && ServiceConstraints.SameRelease(release, shown.Release));
        var letter = shown.Reference;
        var facts = (await db.EvidenceFacts.Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SupplierResponse && (f.Id == statementId || (letter != null && f.Reference == letter))).ToListAsync(ct)).Where(f => Same(f.Id, f.Product, f.Release, f.Reference)).ToList();
        foreach (var fact in facts)
        {
            var said = JsonSerializer.Deserialize<SortedDictionary<string, string>>(fact.AttributesJson, Canonical.Json) ?? [];
            if (change.FollowUpDate is { } day) said[SupplierFollowUp.Attribute] = D(day);
            else said.Remove(SupplierFollowUp.Attribute);
            fact.AttributesJson = JsonSerializer.Serialize(said, Canonical.Json);
        }
        foreach (var statement in (await db.SupplierStatements.Where(s => s.RetiredAt == null && (s.Id == statementId || (letter != null && s.Reference == letter))).ToListAsync(ct)).Where(s => Same(s.Id, s.Product, s.Release, s.Reference)))
            // A row that names no release would lend the date to the letter's other releases, so there the fact alone keeps it.
            statement.FollowUpDate = facts.Count > 0 && statement.Release is null && shown.Release is not null ? null : change.FollowUpDate;
        var (before, after) = (shown.FollowUpDate is { } b ? D(b) : null, change.FollowUpDate is { } a ? D(a) : null);
        Audit("supplier.followUpSet", "supplier", statementId.ToString(), new { shown.Supplier, product = shown.Name, previousDate = before ?? "not set", newDate = after ?? "not set" });
        Log("supplier", shown.Name, "followUpDate", before, after, null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Records what the site assumes from now on. The earlier dates stay, so a past view can show the one that applied then.</summary>
    public async Task SetThreatDateAsync(ThreatDateChange change, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        DateOnly? date = null;
        var yearOnly = false;
        if (!string.IsNullOrWhiteSpace(change.Date))
        {
            if (!ThreatExposure.TryParse(change.Date, out var parsed, out yearOnly)) throw WorkflowException.Invalid("invalid_date", "Give a year, like 2035, or a date, like 2035-06-30.");
            if (parsed <= DateOnly.FromDateTime(now.UtcDateTime) || parsed.Year > LastThreatYear)
                throw WorkflowException.Invalid("invalid_date", $"The threat date must be after today and not after {LastThreatYear}. A year counts from its first day.");
            date = parsed;
        }
        if (change.Basis?.Trim().Length > 500) throw WorkflowException.Invalid("basis_too_long", "Keep the reason under 500 characters.");
        var basis = Trim(change.Basis, 500);
        var last = await db.ThreatDates.AsNoTracking().OrderByDescending(t => t.Number).FirstOrDefaultAsync(ct);
        if (change.Version is not { } version) throw WorkflowException.Invalid("version_required", "State the version of the threat date you are changing, as returned when you last read it.");
        if (version != (last?.Number ?? 0)) throw WorkflowException.Conflict("stale_version", "The threat date changed after you read it. Read it again and retry.");
        if (last?.Date == date && (last?.YearOnly ?? false) == yearOnly && last?.Basis == basis) return;

        db.ThreatDates.Add(new ThreatDate { Number = version + 1, Date = date, YearOnly = yearOnly, Basis = basis, SetBy = site.Actor, SetAt = now });
        static string? Shown(DateOnly? d, bool year) => d is null ? null : year ? D(d)[..4] : D(d);
        var (before, after) = (Shown(last?.Date, last?.YearOnly ?? false), Shown(date, yearOnly));
        Audit(date is null ? "threatDate.removed" : "threatDate.set", "threatDate", null,
            new { previousThreatDate = before ?? "not set", newThreatDate = after ?? "not set", previousBasis = last?.Basis, newBasis = basis });
        Log("threatDate", "site", "date", before, after, basis);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_ThreatDates", StringComparison.Ordinal) == true)
        { throw WorkflowException.Conflict("stale_version", "Somebody else changed the threat date at the same moment. Read it again and retry."); }
    }

    // ---------- Obligations (FR-02) ----------

    /// <summary>Saves a draft. An approved version is never edited: a draft with the same key becomes the next version.</summary>
    public async Task<Obligation> SaveObligationDraftAsync(ObligationDraft draft, CancellationToken ct)
    {
        var key = Key(draft.Key);
        var title = Required(draft.Title, "title_required", "Give the obligation a title.");
        if (draft.EffectiveFrom is { } from && draft.EffectiveTo is { } to && to < from) throw WorkflowException.Invalid("invalid_period", "The end of the effective period is before its start.");
        var versions = await db.Obligations.Where(o => o.Key == key).OrderByDescending(o => o.Version).ToListAsync(ct);
        var o = versions.FirstOrDefault(v => v.Status == "draft");
        if (o is null)
        {
            o = new Obligation { Key = key, Version = (versions.FirstOrDefault()?.Version ?? 0) + 1, Title = title, Status = "draft", CreatedBy = site.Actor, CreatedAt = clock.GetUtcNow() };
            db.Obligations.Add(o);
        }
        o.Title = title; o.Description = Trim(draft.Description, 2000); o.Authority = Trim(draft.Authority, 400); o.ContractBasis = Trim(draft.ContractBasis, 400);
        o.EffectiveFrom = draft.EffectiveFrom; o.EffectiveTo = draft.EffectiveTo; o.Fictional = draft.Fictional;
        Audit("obligation.drafted", "obligation", $"{key}/v{o.Version}");
        await SaveAsync("obligation", ct);
        return o;
    }

    public async Task<Obligation> DecideObligationAsync(Guid id, ObligationDecision decision, CancellationToken ct)
    {
        var o = await db.Obligations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw WorkflowException.NotFound("Obligation");
        CheckVersion(o.RowVersion, decision.Version, "obligation");
        var now = clock.GetUtcNow();
        switch (decision.Action)
        {
            case "approve":
                if (o.Status != "draft") throw WorkflowException.Conflict("invalid_transition", "Only a draft can be approved.");
                if (o.Authority is null || o.ContractBasis is null || o.EffectiveFrom is null)
                    throw WorkflowException.Invalid("incomplete_obligation", "An obligation needs its approving authority, its contract or policy basis and its effective date before it can be approved.");
                if (string.Equals(o.CreatedBy, site.Actor, StringComparison.OrdinalIgnoreCase)) throw WorkflowException.Forbidden("self_approval", "The author of an obligation cannot approve it.");
                var reference = Required(decision.ApprovalReference, "approval_reference_required", "Record the reference of the approval.");
                foreach (var previous in await db.Obligations.Where(x => x.Key == o.Key && x.Status == "approved").ToListAsync(ct))
                {
                    previous.Status = "retired";
                    previous.EffectiveTo ??= o.EffectiveFrom;
                    Log("obligation", $"{o.Key}/v{previous.Version}", "status", "approved", "retired", $"Superseded by version {o.Version}.");
                }
                o.Status = "approved"; o.ApprovedBy = site.Actor; o.ApprovedAt = now; o.ApprovalReference = reference;
                Log("obligation", $"{o.Key}/v{o.Version}", "status", "draft", "approved", reference);
                break;
            case "retire":
                if (o.Status == "retired") throw WorkflowException.Conflict("invalid_transition", "This version is already retired.");
                Log("obligation", $"{o.Key}/v{o.Version}", "status", o.Status, "retired", decision.ApprovalReference);
                o.Status = "retired"; o.EffectiveTo ??= DateOnly.FromDateTime(now.UtcDateTime);
                break;
            default: throw WorkflowException.Invalid("invalid_action", "Action must be approve or retire.");
        }
        Audit("obligation." + decision.Action, "obligation", $"{o.Key}/v{o.Version}");
        await SaveAsync("obligation", ct);
        return o;
    }

    /// <summary>Proposes that an obligation applies to a subject. The proposal is pending and counts for nothing until decided.</summary>
    public async Task<ObligationScope> ProposeScopeAsync(ScopeProposal proposal, CancellationToken ct)
    {
        var key = Key(proposal.ObligationKey);
        if (!await db.Obligations.AnyAsync(o => o.Key == key, ct)) throw WorkflowException.NotFound("Obligation");
        await RequireSubjectAsync(proposal.SubjectKind, proposal.SubjectId, ct);
        var existing = await db.ObligationScopes.FirstOrDefaultAsync(s => s.ObligationKey == key && s.SubjectKind == proposal.SubjectKind && s.SubjectId == proposal.SubjectId, ct);
        if (existing is not null) return existing;
        var scope = new ObligationScope { ObligationKey = key, SubjectKind = proposal.SubjectKind, SubjectId = proposal.SubjectId, Status = "pending", ProposedBy = site.Actor, ProposedAt = clock.GetUtcNow() };
        db.ObligationScopes.Add(scope);
        Audit("obligation.scopeProposed", "obligationScope", scope.Id.ToString(), new { key, proposal.SubjectKind, proposal.SubjectId });
        await SaveAsync("scope entry", ct);
        return scope;
    }

    public async Task<ObligationScope> DecideScopeAsync(Guid id, ScopeDecision decision, CancellationToken ct)
    {
        var scope = await db.ObligationScopes.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw WorkflowException.NotFound("Scope entry");
        CheckVersion(scope.RowVersion, decision.Version, "scope entry");
        if (decision.Decision is not ("confirmed" or "notApplicable" or "pending")) throw WorkflowException.Invalid("invalid_decision", "Decision must be confirmed, notApplicable or pending.");
        var reason = Required(decision.Reason, "reason_required", "Record the reason for this decision.", 1000);
        if (decision.Decision == "confirmed" && !await db.Obligations.AnyAsync(o => o.Key == scope.ObligationKey && o.Status == "approved", ct))
            throw WorkflowException.Conflict("obligation_not_approved", "Scope can be confirmed only against an approved version of the obligation.");
        Log("obligation", scope.ObligationKey, "scope", $"{scope.Status} ({scope.SubjectKind} {scope.SubjectId:N})", decision.Decision, reason);
        scope.Status = decision.Decision; scope.DecidedBy = site.Actor; scope.DecidedAt = clock.GetUtcNow(); scope.Reason = reason;
        Audit("obligation.scopeDecided", "obligationScope", scope.Id.ToString(), new { decision.Decision });
        await SaveAsync("scope entry", ct);
        return scope;
    }

    // ---------- Responsibility (FR-05) ----------

    /// <summary>Hands one kind of responsibility to a new owner from a date. The previous assignment is closed at that date, not replaced.</summary>
    public async Task<OwnerAssignment> ReassignAsync(Reassignment request, CancellationToken ct)
    {
        await RequireSubjectAsync(request.SubjectKind, request.SubjectId, ct);
        if (!Responsibilities.Contains(request.Responsibility)) throw WorkflowException.Invalid("invalid_responsibility", "Responsibility must be service, technical or program.");
        var owner = Required(request.OwnerName, "owner_required", "Name the new owner.");
        var reason = Required(request.Reason, "reason_required", "Record the reason for the reassignment.", 1000);
        var now = clock.GetUtcNow();
        var from = request.EffectiveFrom ?? now;
        // Readers take the open assignment as the one in force, so a handover is recorded when it takes effect, not ahead of time.
        if (from > now.AddMinutes(5)) throw WorkflowException.Invalid("future_effective_date", "Record a reassignment when it takes effect. A date in the future is not accepted.");
        var current = await db.OwnerAssignments.Where(o => o.SubjectKind == request.SubjectKind && o.SubjectId == request.SubjectId && o.Responsibility == request.Responsibility && o.EffectiveTo == null)
            .OrderByDescending(o => o.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (current is not null)
        {
            if (from <= current.EffectiveFrom) throw WorkflowException.Invalid("invalid_effective_date", "The new assignment must start after the current one started.");
            current.EffectiveTo = from;
        }
        var next = new OwnerAssignment
        {
            SubjectKind = request.SubjectKind,
            SubjectId = request.SubjectId,
            Responsibility = request.Responsibility,
            OwnerName = owner,
            OwnerReference = Trim(request.OwnerReference, 400),
            SupportGroup = Trim(request.SupportGroup, 400),
            EscalationContact = Trim(request.EscalationContact, 400),
            EffectiveFrom = from,
            KnownAt = now,
            AssignedBy = site.Actor,
            Reason = reason,
        };
        db.OwnerAssignments.Add(next);
        Log("responsibility", $"{request.SubjectKind}:{request.SubjectId:N}:{request.Responsibility}", "owner", current?.OwnerName, owner, reason);
        Audit("responsibility.reassigned", request.SubjectKind, request.SubjectId.ToString(), new { request.Responsibility, effectiveFrom = from });
        await SaveAsync("assignment", ct);
        return next;
    }

    // ---------- Ordering overrides (FR-23) ----------

    public async Task<PriorityOverride> SetOverrideAsync(Guid findingId, OverrideRequest request, CancellationToken ct)
    {
        if (!await db.Findings.AnyAsync(f => f.Id == findingId, ct)) throw WorkflowException.NotFound("Finding");
        if (request.Placement is not ("first" or "last")) throw WorkflowException.Invalid("invalid_placement", "Placement must be first or last.");
        var reason = Required(request.Reason, "reason_required", "Record the reason for the override.", 1000);
        var now = clock.GetUtcNow();
        foreach (var previous in await db.PriorityOverrides.Where(o => o.FindingId == findingId && o.EndedAt == null).ToListAsync(ct))
        {
            previous.EndedAt = now; previous.EndedBy = site.Actor; previous.EndReason = "Replaced by a newer override.";
        }
        // The earlier override must be closed before the new one is inserted: one is in force per finding.
        await db.SaveChangesAsync(ct);
        var o = new PriorityOverride { FindingId = findingId, Placement = request.Placement, Reason = reason, DecidedBy = site.Actor, DecidedAt = now, ReviewDate = request.ReviewDate };
        db.PriorityOverrides.Add(o);
        Audit("priority.overridden", "finding", findingId.ToString(), new { request.Placement });
        await SaveAsync("override", ct);
        return o;
    }

    public async Task<PriorityOverride> EndOverrideAsync(Guid id, string? reason, CancellationToken ct)
    {
        var o = await db.PriorityOverrides.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw WorkflowException.NotFound("Override");
        if (o.EndedAt is not null) throw WorkflowException.Conflict("already_ended", "This override has already ended.");
        o.EndedAt = clock.GetUtcNow(); o.EndedBy = site.Actor; o.EndReason = Required(reason, "reason_required", "Record the reason for ending the override.", 1000);
        Audit("priority.overrideEnded", "finding", o.FindingId.ToString());
        await SaveAsync("override", ct);
        return o;
    }

    // ---------- Milestones (FR-27, FR-32) ----------

    public async Task<Milestone> CreateMilestoneAsync(MilestoneCreate request, CancellationToken ct)
    {
        var key = Key(request.Key);
        if (!Tracks.Contains(request.Track)) throw WorkflowException.Invalid("invalid_track", "Track must be tls, keyEstablishment, signature, serviceClosure or other.");
        if (request.DurationDays is < 0 or > 3650) throw WorkflowException.Invalid("invalid_duration", "Duration is between 0 and 3650 days.");
        if (request.ServiceId is { } sid) await RequireSubjectAsync("service", sid, ct);
        if (request.Track == "serviceClosure" && request.ServiceId is null) throw WorkflowException.Invalid("service_required", "A service closure milestone belongs to a service.");
        var m = new Milestone
        {
            Key = key,
            Title = Required(request.Title, "title_required", "Give the milestone a title."),
            Track = request.Track,
            ServiceId = request.ServiceId,
            OwnerName = Trim(request.OwnerName, 400),
            TargetDate = request.TargetDate,
            ForecastDate = request.ForecastDate ?? request.TargetDate,
            DurationDays = request.DurationDays,
            Status = "planned",
            CreatedBy = site.Actor,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Milestones.Add(m);
        Log("milestone", key, "created", null, D(m.TargetDate), null);
        Audit("milestone.created", "milestone", key);
        await SaveAsync("milestone", ct);
        return m;
    }

    /// <summary>
    /// Changes a milestone. A new forecast never moves the target date; the target moves only when it is stated, with a reason.
    /// A service cannot be closed while one of its segments lacks a customer or a provider responsibility.
    /// </summary>
    public async Task<Milestone> UpdateMilestoneAsync(Guid id, MilestoneUpdate request, PlanningQueries queries, CancellationToken ct)
    {
        var m = await db.Milestones.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw WorkflowException.NotFound("Milestone");
        CheckVersion(m.RowVersion, request.Version, "milestone");
        var reason = Trim(request.Reason, 1000);
        if (request.TargetDate is { } target && target != m.TargetDate)
        {
            if (reason is null) throw WorkflowException.Invalid("reason_required", "Moving a target date needs a reason.");
            Log("milestone", m.Key, "targetDate", D(m.TargetDate), D(target), reason);
            m.TargetDate = target;
        }
        if (request.ForecastDate is { } forecast && forecast != m.ForecastDate)
        {
            if (reason is null) throw WorkflowException.Invalid("reason_required", "Changing a forecast needs a reason.");
            Log("milestone", m.Key, "forecastDate", D(m.ForecastDate), D(forecast), reason);
            m.ForecastDate = forecast;
        }
        if (request.DurationDays is { } days && days != m.DurationDays)
        {
            if (days is < 0 or > 3650) throw WorkflowException.Invalid("invalid_duration", "Duration is between 0 and 3650 days.");
            Log("milestone", m.Key, "durationDays", m.DurationDays.ToString(System.Globalization.CultureInfo.InvariantCulture), days.ToString(System.Globalization.CultureInfo.InvariantCulture), reason);
            m.DurationDays = days;
        }
        if (request.OwnerName is not null && Trim(request.OwnerName, 400) != m.OwnerName)
        {
            Log("milestone", m.Key, "owner", m.OwnerName, Trim(request.OwnerName, 400), reason);
            m.OwnerName = Trim(request.OwnerName, 400);
        }
        if (request.Status is { } status && status != m.Status)
        {
            if (!Statuses.Contains(status)) throw WorkflowException.Invalid("invalid_status", "Status must be planned, inProgress, done or cancelled.");
            if (status == "done")
            {
                var open = await (from l in db.MilestoneLinks join p in db.Milestones on l.PrerequisiteId equals p.Id where l.DependentId == m.Id && p.Status != "done" && p.Status != "cancelled" select p.Key).ToListAsync(ct);
                if (open.Count > 0) throw WorkflowException.Conflict("prerequisite_open", "These prerequisites are not done: " + string.Join(", ", open.Order(StringComparer.Ordinal)) + ".");
                if (m.Track == "serviceClosure")
                {
                    var missing = (await queries.SegmentResponsibilitiesAsync(m.ServiceId!.Value, ct)).Segments.Where(s => !s.Complete).Select(s => s.Name).ToList();
                    if (missing.Count > 0) throw WorkflowException.Conflict("responsibility_unassigned", "Assign a customer and a provider responsibility to every path step before closing the service. Missing: " + string.Join(", ", missing) + ".");
                }
                m.CompletedOn = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            }
            else m.CompletedOn = null;
            Log("milestone", m.Key, "status", m.Status, status, reason);
            m.Status = status;
        }
        Audit("milestone.updated", "milestone", m.Key);
        await SaveAsync("milestone", ct);
        return m;
    }

    public async Task<MilestoneLink> LinkMilestoneAsync(Guid dependentId, MilestoneLinkRequest request, CancellationToken ct)
    {
        if (request.LagDays is < 0 or > 3650) throw WorkflowException.Invalid("invalid_lag", "Lag is between 0 and 3650 days.");
        var all = await db.Milestones.AsNoTracking().Select(m => new { m.Id, m.Key }).ToListAsync(ct);
        var dependent = all.FirstOrDefault(m => m.Id == dependentId) ?? throw WorkflowException.NotFound("Milestone");
        var prerequisite = all.FirstOrDefault(m => m.Id == request.PrerequisiteId) ?? throw WorkflowException.NotFound("Prerequisite milestone");
        if (dependent.Id == prerequisite.Id) throw WorkflowException.Invalid("self_link", "A milestone cannot depend on itself.");
        var links = await db.MilestoneLinks.AsNoTracking().ToListAsync(ct);
        if (links.Any(l => l.PrerequisiteId == prerequisite.Id && l.DependentId == dependent.Id)) throw WorkflowException.Conflict("already_exists", "This dependency is already recorded.");
        // Would the prerequisite come to depend on the dependent? Walk what the prerequisite already waits for.
        var waitsFor = links.ToLookup(l => l.DependentId, l => l.PrerequisiteId);
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>([prerequisite.Id]);
        while (stack.Count > 0)
        {
            var at = stack.Pop();
            if (at == dependent.Id) throw WorkflowException.Conflict("dependency_cycle", "This dependency would make the two milestones wait for each other.");
            if (seen.Add(at)) foreach (var p in waitsFor[at]) stack.Push(p);
        }
        var link = new MilestoneLink { PrerequisiteId = prerequisite.Id, DependentId = dependent.Id, LagDays = request.LagDays };
        db.MilestoneLinks.Add(link);
        Log("milestone", dependent.Key, "prerequisite", null, prerequisite.Key, null);
        Audit("milestone.linked", "milestone", dependent.Key, new { prerequisite = prerequisite.Key });
        await SaveAsync("dependency", ct);
        return link;
    }

    /// <summary>Takes a dependency back. The change log keeps both the link and its removal.</summary>
    public async Task UnlinkMilestoneAsync(Guid dependentId, Guid prerequisiteId, CancellationToken ct)
    {
        var link = await db.MilestoneLinks.FirstOrDefaultAsync(l => l.DependentId == dependentId && l.PrerequisiteId == prerequisiteId, ct) ?? throw WorkflowException.NotFound("Dependency");
        var keys = await db.Milestones.AsNoTracking().Where(m => m.Id == dependentId || m.Id == prerequisiteId).ToDictionaryAsync(m => m.Id, m => m.Key, ct);
        db.MilestoneLinks.Remove(link);
        Log("milestone", keys[dependentId], "prerequisite", keys[prerequisiteId], null, null);
        Audit("milestone.unlinked", "milestone", keys[dependentId], new { prerequisite = keys[prerequisiteId] });
        await SaveAsync("dependency", ct);
    }

    // ---------- Goals ----------

    private const int MaxGoals = 50;
    private const int MaxGoalSystems = 1000;
    private const int MaxGoalName = 200;
    private static readonly DateOnly LastGoalDate = new(LastThreatYear, 12, 31);

    /// <param name="creator">The name people know the caller by.</param>
    public async Task<Goal> CreateGoalAsync(GoalDraft draft, string creator, CancellationToken ct)
    {
        var (name, target) = CheckGoal(draft, null);
        var systems = await GoalSystemsAsync(draft, [], ct);
        await RequireRuleAsync(draft, null, ct);
        if (await db.Goals.CountAsync(ct) >= MaxGoals) throw WorkflowException.Invalid("too_many_goals", $"This site has {MaxGoals} goals. Delete one before adding another.");
        var goal = new Goal { Name = name, Measure = draft.Measure!, WholeSite = draft.WholeSite, TargetDate = target, OwnerName = Trim(draft.OwnerName, 400), CreatedBy = site.Actor, CreatedByName = Trim(creator, 400) ?? site.Actor, CreatedAt = clock.GetUtcNow() };
        if (draft.Measure == GoalMeasure.Rule) (goal.ProfileId, goal.RuleKey) = (draft.ProfileId, draft.RuleKey);
        db.Goals.Add(goal);
        db.GoalSystems.AddRange(systems.Select(id => new GoalSystem { GoalId = goal.Id, SystemId = id }));
        LogGoal(goal, "created", null, $"{name}, by {D(target)}", null);
        Audit("goal.created", "goal", goal.Id.ToString(), new { goal.Name });
        await SaveAsync("goal", ct);
        return goal;
    }

    /// <summary>Takes the whole goal as it should be from now on. Moving the target date needs a reason, as for a milestone.</summary>
    public async Task<Goal> ChangeGoalAsync(Guid id, GoalDraft draft, CancellationToken ct)
    {
        var goal = await db.Goals.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw WorkflowException.NotFound("Goal");
        CheckVersion(goal.RowVersion, draft.Version, "goal");
        var (name, target) = CheckGoal(draft, goal);
        var rows = await db.GoalSystems.Where(s => s.GoalId == id).ToListAsync(ct);
        var systems = await GoalSystemsAsync(draft, [.. rows.Select(r => r.SystemId)], ct);
        await RequireRuleAsync(draft, goal, ct);
        var reason = Trim(draft.Reason, 1000);
        if (target != goal.TargetDate)
        {
            if (reason is null) throw WorkflowException.Invalid("reason_required", "Moving a target date needs a reason.");
            LogGoal(goal, "targetDate", D(goal.TargetDate), D(target), reason);
            goal.TargetDate = target;
        }
        if (Trim(draft.OwnerName, 400) is var owner && owner != goal.OwnerName)
        {
            LogGoal(goal, "owner", goal.OwnerName, owner, reason);
            goal.OwnerName = owner;
        }
        var rule = draft.Measure == GoalMeasure.Rule ? (draft.ProfileId, draft.RuleKey) : (null, null);
        if (draft.Measure != goal.Measure || rule != (goal.ProfileId, goal.RuleKey))
        {
            static string Said(string measure, string? key) => key is null ? measure : $"{measure}: {key}";
            LogGoal(goal, "measure", Said(goal.Measure, goal.RuleKey), Said(draft.Measure!, rule.Item2), reason);
            (goal.Measure, goal.ProfileId, goal.RuleKey) = (draft.Measure!, rule.Item1, rule.Item2);
        }
        var before = rows.Select(r => r.SystemId).ToHashSet();
        if (draft.WholeSite != goal.WholeSite || !before.SetEquals(systems))
        {
            static string Said(bool whole, int count) => whole ? "whole site" : Policy.Said.Of(count, "system");
            LogGoal(goal, "scope", Said(goal.WholeSite, before.Count), Said(draft.WholeSite, systems.Count), reason);
            goal.WholeSite = draft.WholeSite;
            db.GoalSystems.RemoveRange(rows.Where(r => !systems.Contains(r.SystemId)));
            db.GoalSystems.AddRange(systems.Where(s => !before.Contains(s)).Select(s => new GoalSystem { GoalId = id, SystemId = s }));
        }
        if (name != goal.Name)
        {
            LogGoal(goal, "name", goal.Name, name, reason);
            goal.Name = name;
        }
        // The chosen systems are rows of their own. Writing the goal as well gives it a new version, so two people cannot change them at once unseen.
        db.Entry(goal).Property(g => g.Name).IsModified = true;
        Audit("goal.updated", "goal", id.ToString(), new { goal.Name });
        await SaveAsync("goal", ct);
        return goal;
    }

    public async Task DeleteGoalAsync(Guid id, string? version, CancellationToken ct)
    {
        var goal = await db.Goals.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw WorkflowException.NotFound("Goal");
        CheckVersion(goal.RowVersion, version, "goal");
        db.Goals.Remove(goal);
        LogGoal(goal, "deleted", $"{goal.Name}, by {D(goal.TargetDate)}", null, null);
        Audit("goal.deleted", "goal", id.ToString(), new { goal.Name });
        await SaveAsync("goal", ct);
    }

    /// <summary>By its ID, because a name can change and two goals may share one. What was made and deleted says the name.</summary>
    private void LogGoal(Goal goal, string field, string? oldValue, string? newValue, string? reason) => Log("goal", goal.Id.ToString(), field, oldValue, newValue, reason);

    private (string Name, DateOnly Target) CheckGoal(GoalDraft draft, Goal? goal)
    {
        var name = Required(draft.Name, "name_required", "Give the goal a name.", int.MaxValue);
        if (name.Length > MaxGoalName) throw WorkflowException.Invalid("name_too_long", $"The name of a goal has at most {MaxGoalName} characters.");
        if (draft.Measure is null || !GoalMeasure.All.Contains(draft.Measure)) throw WorkflowException.Invalid("invalid_measure", "Measure must be servers, rule or certificates.");
        if (draft.TargetDate is not { } target) throw WorkflowException.Invalid("target_date_required", "Give the goal a target date.");
        // A goal that is already past its date can still be changed otherwise.
        if (target != goal?.TargetDate && (target < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) || target > LastGoalDate))
            throw WorkflowException.Invalid("invalid_target_date", $"The target date must be today or later, and not after {LastThreatYear}.");
        return (name, target);
    }

    private async Task<HashSet<Guid>> GoalSystemsAsync(GoalDraft draft, HashSet<Guid> already, CancellationToken ct)
    {
        if (draft.WholeSite) return [];
        var wanted = (draft.SystemIds ?? []).ToHashSet();
        if (wanted.Count == 0) throw WorkflowException.Invalid("systems_required", "Choose at least one system, or the whole site.");
        if (wanted.Count > MaxGoalSystems) throw WorkflowException.Invalid("too_many_systems", $"Choose at most {MaxGoalSystems} systems, or the whole site.");
        // One that left the inventory after it was chosen may stay: the goal says what became of it.
        var added = wanted.Except(already).ToList();
        if (await db.Systems.CountAsync(s => added.Contains(s.Id) && s.RetiredAt == null && s.SystemClass != Pipeline.TrafficDiscovery.OutsideClass, ct) != added.Count) throw WorkflowException.NotFound("System");
        return wanted;
    }

    private async Task RequireRuleAsync(GoalDraft draft, Goal? goal, CancellationToken ct)
    {
        if (draft.Measure != GoalMeasure.Rule) return;
        if (draft.ProfileId is not { } profile || draft.RuleKey is not { Length: > 0 } key) throw WorkflowException.Invalid("rule_required", "Choose one of the active rules.");
        // A goal whose rule was retired since keeps it until another is chosen.
        if (goal is not null && goal.ProfileId == profile && goal.RuleKey == key) return;
        var active = await db.PolicyVersions.AsNoTracking().Where(v => v.ProfileId == profile && v.Status == "active").Select(v => v.RulesJson).FirstOrDefaultAsync(ct);
        if (active is null || PolicyRuleSet.Parse(active).Rules.All(r => r.Key != key)) throw WorkflowException.Invalid("rule_not_active", "This rule is not active. Choose one that is.");
    }

    // ---------- Shared upgrades (FR-30) ----------

    public async Task<SharedUpgrade> CreateUpgradeAsync(UpgradeCreate request, CancellationToken ct)
    {
        var u = new SharedUpgrade
        {
            Key = Key(request.Key),
            Title = Required(request.Title, "title_required", "Give the upgrade a title."),
            Product = Trim(request.Product, 200),
            TargetRelease = Trim(request.TargetRelease, 100),
            OwnerName = Trim(request.OwnerName, 400),
            Status = "planned",
            CreatedBy = site.Actor,
            CreatedAt = clock.GetUtcNow(),
        };
        db.SharedUpgrades.Add(u);
        Log("upgrade", u.Key, "created", null, u.Title, null);
        Audit("upgrade.created", "upgrade", u.Key);
        await SaveAsync("upgrade", ct);
        return u;
    }

    /// <summary>Adds a consuming service, or changes its maintenance window.</summary>
    public async Task<UpgradeConsumer> SetConsumerAsync(Guid upgradeId, ConsumerRequest request, CancellationToken ct)
    {
        var upgrade = await db.SharedUpgrades.AsNoTracking().FirstOrDefaultAsync(u => u.Id == upgradeId, ct) ?? throw WorkflowException.NotFound("Upgrade");
        await RequireSubjectAsync("service", request.ServiceId, ct);
        if (request.WindowStart is null != request.WindowEnd is null) throw WorkflowException.Invalid("invalid_window", "State both ends of the maintenance window, or neither.");
        if (request.WindowStart is { } start && request.WindowEnd is { } end && end <= start) throw WorkflowException.Invalid("invalid_window", "The maintenance window ends before it starts.");
        var c = await db.UpgradeConsumers.FirstOrDefaultAsync(x => x.UpgradeId == upgradeId && x.ServiceId == request.ServiceId, ct);
        if (c is null) db.UpgradeConsumers.Add(c = new UpgradeConsumer { UpgradeId = upgradeId, ServiceId = request.ServiceId });
        Log("upgrade", upgrade.Key, "window:" + request.ServiceId.ToString("N"), c.WindowStart is null ? null : $"{c.WindowStart:O}/{c.WindowEnd:O}", request.WindowStart is null ? null : $"{request.WindowStart:O}/{request.WindowEnd:O}", request.Note);
        c.WindowStart = request.WindowStart; c.WindowEnd = request.WindowEnd; c.OwnerName = Trim(request.OwnerName, 400); c.Note = Trim(request.Note, 1000);
        Audit("upgrade.consumerSet", "upgrade", upgrade.Key, new { request.ServiceId });
        await SaveAsync("consumer", ct);
        return c;
    }

    // ---------- Budget (FR-33) ----------

    public async Task<BudgetLine> AddBudgetLineAsync(BudgetLineCreate request, CancellationToken ct)
    {
        var key = Key(request.Key);
        if (request.Period is not { Length: 7 } period || !DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", out _)) throw WorkflowException.Invalid("invalid_period", "Period is a calendar month written yyyy-MM.");
        if (request.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper)) throw WorkflowException.Invalid("invalid_currency", "Currency is a three-letter code in capitals.");
        var labour = request.Category switch { "labour" => true, "purchase" => false, _ => throw WorkflowException.Invalid("invalid_category", "Category must be labour or purchase.") };
        if (labour && (request.Hours is not >= 0 || request.Rate is not >= 0 || request.Amount is not null)) throw WorkflowException.Invalid("invalid_amount", "A labor line states hours and a rate, and no amount.");
        if (!labour && (request.Amount is not >= 0 || request.Hours is not null || request.Rate is not null)) throw WorkflowException.Invalid("invalid_amount", "A purchase line states an amount, and no hours or rate.");
        if (request.UpgradeId is not null && request.ServiceId is not null) throw WorkflowException.Invalid("shared_or_service", "A line belongs to a shared upgrade or to one service, not both. A shared upgrade is counted once.");
        if (request.MilestoneId is { } mid && !await db.Milestones.AnyAsync(m => m.Id == mid, ct)) throw WorkflowException.NotFound("Milestone");
        if (request.UpgradeId is { } uid && !await db.SharedUpgrades.AnyAsync(u => u.Id == uid, ct)) throw WorkflowException.NotFound("Upgrade");
        if (request.ServiceId is { } sid) await RequireSubjectAsync("service", sid, ct);
        var line = new BudgetLine
        {
            Key = key,
            Period = period,
            Category = request.Category,
            Description = Required(request.Description, "description_required", "Describe the line."),
            Hours = request.Hours,
            Rate = request.Rate,
            Amount = request.Amount,
            Currency = currency,
            MilestoneId = request.MilestoneId,
            UpgradeId = request.UpgradeId,
            ServiceId = request.ServiceId,
            Basis = Trim(request.Basis, 1000),
            CreatedBy = site.Actor,
            CreatedAt = clock.GetUtcNow(),
        };
        db.BudgetLines.Add(line);
        Log("budgetLine", key, "created", null, (labour ? request.Hours * request.Rate : request.Amount)?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " " + currency, line.Basis);
        Audit("budget.lineAdded", "budgetLine", key);
        await SaveAsync("budget line", ct);
        return line;
    }

    public async Task<BudgetLine> WithdrawBudgetLineAsync(Guid id, string? reason, CancellationToken ct)
    {
        var line = await db.BudgetLines.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw WorkflowException.NotFound("Budget line");
        if (line.WithdrawnAt is not null) throw WorkflowException.Conflict("already_withdrawn", "This line has already been withdrawn.");
        line.WithdrawnAt = clock.GetUtcNow();
        Log("budgetLine", line.Key, "withdrawn", null, "yes", Required(reason, "reason_required", "Record the reason for withdrawing the line.", 1000));
        Audit("budget.lineWithdrawn", "budgetLine", line.Key);
        await SaveAsync("budget line", ct);
        return line;
    }
}
