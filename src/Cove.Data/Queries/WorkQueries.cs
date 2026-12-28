using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <param name="Note">Why the value is the last one known instead of a current one.</param>
public sealed record PriorityFactorDto(string Factor, string? Value, bool Missing, string? Note = null);
public sealed record PriorityOverrideDto(Guid Id, string Placement, string Reason, string DecidedBy, DateTimeOffset DecidedAt, DateOnly? ReviewDate);
/// <param name="Override">A dated, attributed decision that moves this finding out of the published ordering. The factors are still shown.</param>
public sealed record PriorityDto(int Rank, IReadOnlyList<PriorityFactorDto> Factors, string Ordering, PriorityOverrideDto? Override = null);
public sealed record ExceptionDto(Guid Id, string PublicId, Guid FindingId, string FindingPublicId, string Status, string RequestedBy, DateTimeOffset RequestedAt, string Justification,
    string? CompensatingMeasures, string? ResidualExposure, string? ApprovalReference, string? DecisionMaker, DateTimeOffset? DecidedAt, DateOnly? ReviewDate,
    DateTimeOffset? ExpiresAt, DateTimeOffset? ExpiredAt, string Version, string UnderlyingResult);
public sealed record WorkItemRefDto(Guid Id, string PublicId, string Status, string? Assignee, string? AssigneeName, DateOnly? DueDate);
public sealed record FindingSummaryDto(Guid Id, string PublicId, string Title, string Status, string CurrentResult, string Purpose, string RuleKey, string PolicyFamily, string ProfileKey,
    bool FictionalPolicy, Guid? ServiceId, string? ServiceName, Guid? SegmentId, string? SegmentName, string? ClientGroup, OwnerDto? Owner, DateTimeOffset FirstDetectedAt,
    DateTimeOffset LastAssessedAt, DateTimeOffset? LastFailureObservedAt, int SupportingCount, int ReopenCount, WorkItemRefDto? WorkItem, string? ExceptionStatus,
    DateOnly? Deadline, bool Overdue, PriorityDto Priority, IReadOnlyList<string> ReviewReasons,
    DateOnly? PolicyDeadline = null, IReadOnlyList<string>? DateWarnings = null)
{
    /// <summary>The system of the service, as the Systems page names it. Null when the service belongs to none.</summary>
    public string? SystemName { get; init; }
}
public sealed record AssessmentDto(Guid Id, int PolicyVersion, Guid PolicyVersionId, string RuleKey, string Purpose, string Result, string Reason, IReadOnlyList<Guid> SupportingFlowIds,
    IReadOnlyList<string> Gaps, int SampleCount, int FailingCount, DateTimeOffset WindowFrom, DateTimeOffset WindowTo, DateTimeOffset DataCutoff, string? SnapshotId, bool Simulated,
    string Trigger, string CreatedBy, DateTimeOffset CreatedAt, Guid? ServiceId, Guid? SegmentId, string? ClientGroup, Guid? FindingId, bool DeadlineNotProven, IReadOnlyList<EvidenceItem> OtherEvidence);
public sealed record PolicyTemplateDto(string Key, int Version, string Name, string Summary, string Notice, DateOnly PreparedOn, IReadOnlyList<PolicyTemplateSource> Sources,
    IReadOnlyList<PolicyTemplateStatement> Statements, IReadOnlyList<string> NotCovered, JsonElement Rules);
public sealed record FindingEventDto(DateTimeOffset At, string Actor, string Kind, string? FromStatus, string? ToStatus, string? Note, DateTimeOffset? KnownAsOf, JsonElement? Details);
public sealed record FindingDetailDto(FindingSummaryDto Summary, JsonElement? NextAction, IReadOnlyList<AssessmentDto> Assessments, IReadOnlyList<FindingEventDto> History,
    IReadOnlyList<ExceptionDto> Exceptions, DateTimeOffset? EvidenceFloor, string Version)
{
    /// <summary>The machines to change, as the last failing check saw them. Null for a role that may not read details.</summary>
    public IReadOnlyList<FindingMachineDto>? Machines { get; init; }
    /// <summary>How many there are: the list stops at <see cref="WorkQueries.MaxMachines"/>.</summary>
    public int? MachineCount { get; init; }
    /// <summary>The text of a ticket about this finding, written from its own fields. For a person to copy.</summary>
    public FindingTicketDto? Ticket { get; init; }
}
/// <param name="Role">client when its own software chose the method, server when the setting or the certificate is the server's.</param>
/// <param name="Connections">Those that broke the rule in that check. 0 for a server that only a scan or a certificate describes.</param>
/// <param name="ObservationId">The newest of them, to open its evidence.</param>
public sealed record FindingMachineDto(string Name, string Role, string? Program, string? Release, int Connections, DateTimeOffset? LastSeenAt, Guid? ObservationId);
public sealed record FindingTicketDto(string Title, string Body);
public sealed record WorkItemEventDto(DateTimeOffset At, string Actor, string Action, string? FromStatus, string? ToStatus, string? Note);
public sealed record WorkItemDto(Guid Id, string PublicId, string Type, string Title, string Status, string? Assignee, string? AssigneeName, DateOnly? DueDate, bool Overdue, string? Blockers,
    string? ChangeReference, DateTimeOffset? ChangeRecordedAt, string? Implementer, string? VerifiedBy, DateTimeOffset? VerifiedAt, string CreatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, string Version, IReadOnlyList<FindingRefDto> Findings, IReadOnlyList<WorkItemEventDto> History, IReadOnlyList<string> AllowedTransitions,
    IReadOnlyList<ServiceConstraintDto>? Constraints = null, IReadOnlyList<string>? DateWarnings = null)
{
    /// <summary>The system this work was started from, as the Systems page names it. Null for work requested for a finding.</summary>
    public string? SystemName { get; init; }
    /// <summary>The text of a ticket about this work, when it started from a system and something is left to fix. For one item only, never in a list.</summary>
    public FindingTicketDto? Ticket { get; init; }
}
public sealed record FindingRefDto(Guid Id, string PublicId, string Title, string Status, string CurrentResult);
public sealed record PolicyVersionDto(Guid Id, int Number, string Status, JsonElement Rules, string? Reasoning, string RegistryVersion, DateTimeOffset? EffectiveFrom, DateTimeOffset? EffectiveTo,
    string CreatedBy, DateTimeOffset CreatedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt, DateTimeOffset? ActivatedAt, DateTimeOffset? RetiredAt, string Version,
    string? RetireRequestedBy, DateTimeOffset? RetireRequestedAt, string? RetireReason);
public sealed record PolicyProfileDto(Guid Id, string Key, string Name, string? Description, string? OwnerName, string? Reference, bool Fictional, int? ActiveVersion, IReadOnlyList<PolicyVersionDto> Versions);
public sealed record MatchCandidateDto(Guid Id, Guid? ObservationId, string Aspect, string Status, IReadOnlyList<string> Reasons, JsonElement? Candidates, DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt, string? DecidedBy, string? DecisionReason, string Computer, string? ServerName, DateTimeOffset? ObservedAt);
public sealed record ExclusionDto(Guid Id, Guid SystemId, string SystemName, string Reason, string Status, string RequestedBy, DateTimeOffset RequestedAt, string? DecidedBy, DateTimeOffset? DecidedAt,
    string? ApprovalReference, DateTimeOffset? EffectiveFrom, DateTimeOffset? ExpiresAt, string Version);
public sealed record SnapshotDto(Guid Id, string PublicId, string Name, DateTimeOffset WindowFrom, DateTimeOffset WindowTo, DateTimeOffset DataCutoff, string Status, string CreatedBy,
    DateTimeOffset CreatedAt, JsonElement? Metadata, JsonElement? Summary, string? ContentDigest);

public sealed record FindingFilter(string? Status, Guid? ServiceId, string? Purpose, string? Result, bool? Overdue)
{
    /// <summary>Only these findings, applied before the list is cut.</summary>
    public IReadOnlyCollection<Guid>? Among { get; init; }
}

public sealed class WorkQueries(CoveDbContext db, TimeProvider clock)
{
    private static JsonElement? Parse(string? json) => string.IsNullOrEmpty(json) ? null : JsonDocument.Parse(json).RootElement.Clone();
    private static IReadOnlyList<T> List<T>(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, Canonical.Json) ?? [];

    /// <summary>
    /// The findings the list shows. One about a service that only a removed connection described has nothing left to be about;
    /// its page still opens by its number.
    /// </summary>
    internal static IQueryable<Finding> Listed(CoveDbContext db) =>
        db.Findings.AsNoTracking().Where(f => f.SegmentId == null || !db.ServiceSegments.Any(g => g.Id == f.SegmentId && g.RetiredAt != null && g.SupersededById == null
            && db.SourceInstances.Any(s => s.Id == g.SourceInstanceId && s.RemovedAt != null)));

    public async Task<IReadOnlyList<FindingSummaryDto>> FindingsAsync(FindingFilter filter, CancellationToken ct)
    {
        var q = Listed(db);
        if (filter.Among is { } among) q = q.Where(f => among.Contains(f.Id));
        if (filter.Status is { Length: > 0 }) q = filter.Status == "active" ? q.Where(f => f.Status != FindingStatus.VerifiedClosed) : q.Where(f => f.Status == filter.Status);
        if (filter.ServiceId is { } serviceId) q = q.Where(f => f.ServiceId == serviceId);
        if (filter.Purpose is { Length: > 0 }) q = q.Where(f => f.Purpose == filter.Purpose);
        if (filter.Result is { Length: > 0 }) q = q.Where(f => f.CurrentResult == filter.Result);
        var findings = await q.OrderBy(f => f.Number).Take(MaxRows).ToListAsync(ct);
        var rows = await SummariesAsync(findings, ct);
        if (filter.Overdue is { } overdue) rows = [.. rows.Where(r => r.Overdue == overdue)];
        return rows;
    }

    private async Task<List<FindingSummaryDto>> SummariesAsync(List<Finding> findings, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var ids = findings.Select(f => f.Id).ToList();
        var profiles = await db.PolicyProfiles.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var activeRules = (await db.PolicyVersions.AsNoTracking().Where(v => v.Status == "active").ToListAsync(ct)).ToDictionary(v => v.ProfileId, v => PolicyRuleSet.Parse(v.RulesJson));
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var segments = await db.ServiceSegments.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var serviceIds = findings.Where(f => f.ServiceId != null).Select(f => f.ServiceId!.Value).Distinct().ToList();
        var owners = (await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == "service" && serviceIds.Contains(o.SubjectId) && o.Responsibility == "service" && o.EffectiveTo == null).ToListAsync(ct))
            .GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).Select(o => new OwnerDto(o.OwnerName ?? o.OwnerReference ?? "Unnamed owner", o.OwnerReference, o.SupportGroup, null)).First());
        var links = await (from l in db.WorkItemFindings.AsNoTracking() where l.Active && ids.Contains(l.FindingId) join w in db.WorkItems.AsNoTracking() on l.WorkItemId equals w.Id select new { l.FindingId, Item = w }).ToListAsync(ct);
        var exceptions = await db.Exceptions.AsNoTracking().Where(e => ids.Contains(e.FindingId)).OrderByDescending(e => e.RequestedAt).ToListAsync(ct);
        // Supporting flows of the most recent failing assessment: the last known failure is kept when later evidence is missing.
        // A check of a window that ended before the recorded change counts only when nothing later failed.
        // Only its count is read. The list of connections behind it can be megabytes, and there is one for every import.
        var supporting = await (from f in db.Findings.AsNoTracking()
                                where ids.Contains(f.Id)
                                from a in db.Assessments.Where(a => a.FindingId == f.Id && a.Result == AssessmentResult.Fail)
                                    .OrderByDescending(a => f.EvidenceFloor == null || a.WindowTo > f.EvidenceFloor).ThenByDescending(a => a.CreatedAt).Take(1)
                                select new { f.Id, a.FailingCount }).ToDictionaryAsync(x => x.Id, x => x.FailingCount, ct);

        // An owner's designation goes before the inventory record, as on the designations page; a statement about the service before one about its system.
        var designations = (await db.EvidenceFacts.AsNoTracking().Where(d => d.RetiredAt == null && d.FactKind == FactKinds.Designation && (d.SystemId != null || d.ServiceId != null)).OrderByDescending(d => d.ObservedAt)
            .Select(d => new { d.SystemId, d.ServiceId, d.AttributesJson, d.UnresolvedReason }).ToListAsync(ct)).Select(d => (Subject: d.SystemId ?? d.ServiceId!.Value, Values: JsonSerializer.Deserialize<Dictionary<string, string>>(d.AttributesJson, Canonical.Json) ?? [],
                // The statement no longer fits exactly one record. Its last value is still shown, with the reason.
                Note: d.UnresolvedReason is { } why ? "Last known value. It is now ambiguous: " + why : null))
            .GroupBy(d => d.Subject).ToDictionary(g => g.Key, g => (g.First().Values, g.First().Note));
        string? Designated(Guid? subject, string attribute) => subject is { } id && designations.TryGetValue(id, out var d) ? d.Values.GetValueOrDefault(attribute) : null;
        // The note of the statement a value came from: the first of these subjects that states the attribute.
        string? NoteOf(string attribute, params Guid?[] subjects) => subjects.FirstOrDefault(s => Designated(s, attribute) is not null) is { } id ? designations[id].Note : null;
        var live = findings.Any(f => f.Status != FindingStatus.VerifiedClosed);
        var constraints = (live ? await ServiceConstraints.LoadAsync(db, today, ct) : []).ToLookup(c => c.ServiceId);
        var milestones = (live ? await db.Milestones.AsNoTracking().Where(m => m.ServiceId != null && (m.Status == "planned" || m.Status == "inProgress")).OrderBy(m => m.TargetDate).ToListAsync(ct) : []).ToLookup(m => m.ServiceId);

        var rows = findings.Select(f =>
        {
            profiles.TryGetValue(f.ProfileId, out var profile);
            var rule = activeRules.GetValueOrDefault(f.ProfileId)?.Rules.FirstOrDefault(r => r.Key == f.RuleKey);
            services.TryGetValue(f.ServiceId ?? Guid.Empty, out var service);
            var system = service?.SystemId is { } systemId ? systems.GetValueOrDefault(systemId) : null;
            var item = links.FirstOrDefault(l => l.FindingId == f.Id)?.Item;
            var exception = exceptions.FirstOrDefault(e => e.FindingId == f.Id);
            var deadline = item?.DueDate ?? rule?.Deadline;
            var closed = f.Status == FindingStatus.VerifiedClosed;
            var review = new List<string>();
            if (exception?.Status == "expired") review.Add($"{exception.PublicId} expired on {(exception.ExpiredAt is { } ended ? DateChecks.D(DateOnly.FromDateTime(ended.UtcDateTime)) : "an unknown day")}; the risk decision is back in review.");
            if (f.ReopenCount > 0 && !closed) review.Add("Reopened after a verified regression.");
            if (!closed && item is null) review.Add("No corrective work has been requested.");
            var changeRecorded = f.Status == FindingStatus.AwaitingVerification;
            var warnings = closed || deadline is not { } by ? new List<string>() :
            [
                .. DateChecks.Finding(today, by, rule?.Deadline, rule?.ChangeLeadDays, changeRecorded),
                .. changeRecorded ? [] : ServiceConstraints.TooLateFor(constraints[f.ServiceId ?? Guid.Empty], f.Purpose, by),
                .. milestones[f.ServiceId].Where(m => DateChecks.Purpose(m.Track) == f.Purpose && m.TargetDate > by).Select(m => $"The plan has '{m.Title}' for {DateChecks.D(m.TargetDate)}, after the due date of {DateChecks.D(by)}."),
            ];
            var highValue = (Designated(f.ServiceId, "highValue") ?? Designated(system?.Id, "highValue")) is { } stated ? stated == "true" : system?.HighValue;
            var sensitiveUntil = Designated(f.ServiceId, "sensitivityEndDate") ?? Designated(system?.Id, "sensitivityEndDate") ?? system?.DataSensitivityEndDate?.ToString("O");
            var rated = highValue is not null || system?.Criticality is not null;
            var factors = new List<PriorityFactorDto>
            {
                new(PriorityFactors.HighValue, !rated ? null : highValue == true || (system?.Criticality?.StartsWith('1') ?? false) ? "yes" : "no", !rated, NoteOf("highValue", f.ServiceId, system?.Id)),
                new(PriorityFactors.LongLivedSensitivity, sensitiveUntil, sensitiveUntil is null, NoteOf("sensitivityEndDate", f.ServiceId, system?.Id)),
                new(PriorityFactors.IdentityDependency, f.Purpose == Domain.Vocabulary.CryptoFunction.HandshakeAuthentication || PolicyPurposes.IsCertificate(f.Purpose) ? "yes" : "no", false),
                new(PriorityFactors.AffectedServices, service is null ? null : "1", service is null),
                new(PriorityFactors.DeadlineSlack, deadline is { } d ? (d.DayNumber - today.DayNumber).ToString(System.Globalization.CultureInfo.InvariantCulture) + " days" : null, deadline is null),
                new(PriorityFactors.ChangeLeadTime, rule?.ChangeLeadDays is { } lead ? lead + " days" : null, rule?.ChangeLeadDays is null),
            };
            return (Finding: f, Dto: new FindingSummaryDto(f.Id, f.PublicId, f.Title, f.Status, f.CurrentResult, f.Purpose, f.RuleKey, f.PolicyFamily, profile?.Key ?? "", profile?.Fictional ?? false,
                f.ServiceId, service?.Name, f.SegmentId, f.SegmentId is { } sid ? segments.GetValueOrDefault(sid) : null, f.ClientGroup, owners.GetValueOrDefault(f.ServiceId ?? Guid.Empty),
                f.FirstDetectedAt, f.LastAssessedAt, f.LastFailureObservedAt, supporting.GetValueOrDefault(f.Id), f.ReopenCount,
                item is null ? null : new WorkItemRefDto(item.Id, item.PublicId, item.Status, item.Assignee, item.AssigneeName, item.DueDate),
                exception?.Status, deadline, !closed && deadline is { } due && due < today, new PriorityDto(0, factors, "highValue, longLivedSensitivity, identityDependency, affectedServices, deadlineSlack, changeLeadTime; ties by finding number"), review, rule?.Deadline, warnings)
            { SystemName = system?.Name },
                Slack: deadline is { } dl ? dl.DayNumber - today.DayNumber : int.MaxValue, Lead: rule?.ChangeLeadDays ?? 0);
        }).ToList();

        // Published ordering: each factor in turn, ties falling through, finally the finding number. Missing inputs sort last and are shown as missing.
        static int Yes(PriorityFactorDto f) => f.Value == "yes" ? 0 : f.Missing ? 2 : 1;
        // An override in force places a finding before or after all others; within each group the published ordering still decides.
        var overrides = (await db.PriorityOverrides.AsNoTracking().Where(o => o.EndedAt == null).ToListAsync(ct)).ToDictionary(o => o.FindingId);
        int Placed(Guid id) => overrides.TryGetValue(id, out var o) ? o.Placement == "first" ? 0 : 2 : 1;
        var ordered = rows.Where(r => r.Finding.Status != FindingStatus.VerifiedClosed)
            .OrderBy(r => Placed(r.Finding.Id)).ThenBy(r => Yes(r.Dto.Priority.Factors[0])).ThenBy(r => r.Dto.Priority.Factors[1].Missing ? 1 : 0).ThenByDescending(r => r.Dto.Priority.Factors[1].Value, StringComparer.Ordinal)
            .ThenBy(r => Yes(r.Dto.Priority.Factors[2])).ThenBy(r => r.Slack).ThenByDescending(r => r.Lead).ThenBy(r => r.Finding.Number)
            .Concat(rows.Where(r => r.Finding.Status == FindingStatus.VerifiedClosed).OrderBy(r => r.Finding.Number)).ToList();
        return [.. ordered.Select((r, i) => r.Dto with
        {
            Priority = r.Dto.Priority with
            {
                Rank = i + 1,
                Override = overrides.TryGetValue(r.Finding.Id, out var o) ? new PriorityOverrideDto(o.Id, o.Placement, o.Reason, o.DecidedBy, o.DecidedAt, o.ReviewDate) : null,
            },
        })];
    }

    public async Task<Finding?> FindFindingAsync(string id, CancellationToken ct)
    {
        if (Guid.TryParse(id, out var guid)) return await db.Findings.AsNoTracking().FirstOrDefaultAsync(f => f.Id == guid, ct);
        return id.StartsWith("fnd-", StringComparison.Ordinal) && long.TryParse(id.AsSpan(4), out var n) ? await db.Findings.AsNoTracking().FirstOrDefaultAsync(f => f.Number == n, ct) : null;
    }

    public async Task<FindingDetailDto?> FindingAsync(string id, CancellationToken ct)
    {
        var finding = await FindFindingAsync(id, ct);
        if (finding is null) return null;
        var summary = (await SummariesAsync([finding], ct))[0];
        var assessments = await AssessmentsAsync(db.Assessments.AsNoTracking().Where(a => a.FindingId == finding.Id), ct);
        var history = await db.FindingEvents.AsNoTracking().Where(e => e.FindingId == finding.Id).OrderBy(e => e.At).ThenBy(e => e.Id)
            .Select(e => new { e.At, e.Actor, e.Kind, e.FromStatus, e.ToStatus, e.Note, e.KnownAsOf, e.DetailsJson }).ToListAsync(ct);
        var exceptions = await ExceptionsAsync(finding.Id, null, ct);
        var machines = await MachinesAsync(finding, assessments, ct);
        return new FindingDetailDto(summary, Parse(await WithKnownGoodAsync(finding, ct)), assessments,
            [.. history.Select(e => new FindingEventDto(e.At, e.Actor, e.Kind, e.FromStatus, e.ToStatus, e.Note, e.KnownAsOf, Parse(e.DetailsJson)))], exceptions, finding.EvidenceFloor, WorkflowService.Version(finding.RowVersion))
        {
            Machines = [.. machines.Take(MaxMachines)],
            MachineCount = machines.Count,
        };
    }

    public const int MaxMachines = 50;

    /// <summary>
    /// Whose software or settings the finding is about. A certificate, a signature, a TLS version and a cipher are the server's. Key
    /// exchange is the choice of the client that connects, and of the server too when its newest scan offers nothing quantum-safe.
    /// The clients are those of the last failing check, after the recorded change when one failed there.
    /// </summary>
    private async Task<List<FindingMachineDto>> MachinesAsync(Finding finding, IReadOnlyList<AssessmentDto> assessments, CancellationToken ct)
    {
        var failed = assessments.Where(a => a.Result == AssessmentResult.Fail).ToList();
        var last = failed.LastOrDefault(a => finding.EvidenceFloor is null || a.WindowTo > finding.EvidenceFloor) ?? failed.LastOrDefault();
        if (last is null) return [];
        var clients = finding.Purpose == Domain.Vocabulary.CryptoFunction.KeyEstablishment;
        var ids = last.SupportingFlowIds;
        List<FindingMachineDto> servers = [];
        if (!clients || await ServerCannotAsync(finding, ct))
        {
            var server = await (from g in db.ServiceSegments.AsNoTracking()
                                where g.Id == finding.SegmentId
                                from e in db.Endpoints.AsNoTracking().Where(e => e.Id == g.TargetEndpointId).DefaultIfEmpty()
                                from a in db.Assets.AsNoTracking().Where(a => a.Id == (g.TargetAssetId ?? e.AssetId)).DefaultIfEmpty()
                                select a.Name ?? g.TargetHostname ?? e.Hostname).FirstOrDefaultAsync(ct);
            if (server is not null) servers.Add(new(server, "server", null, null, ids.Count, finding.LastFailureObservedAt, ids.Count == 0 ? null : ids[0]));
            if (!clients) return servers;
        }
        var seen = await (from f in db.Flows.AsNoTracking()
                          where ids.Contains(f.Id)
                          from a in db.Assets.AsNoTracking().Where(a => a.Id == f.ClientAssetId).DefaultIfEmpty()
                          from r in db.FlowRevisions.AsNoTracking().Where(r => r.Id == f.CurrentRevisionId).DefaultIfEmpty()
                          select new { f.Id, Name = a.Name ?? f.Computer, Program = r.ProcessName, f.ClientRelease, f.ObservedAt }).ToListAsync(ct);
        // One machine can run two programs that both have to change, so each stands on its own line.
        return [.. servers, .. seen.GroupBy(f => (Name: f.Name.ToLowerInvariant(), Program: f.Program?.ToLowerInvariant(), f.ClientRelease)).Select(g => (Rows: g.Count(), Newest: g.OrderByDescending(f => f.ObservedAt).ThenBy(f => f.Id).First()))
            .OrderByDescending(m => m.Rows).ThenBy(m => m.Newest.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Newest.Program, StringComparer.Ordinal).ThenBy(m => m.Newest.ClientRelease, StringComparer.Ordinal)
            .Select(m => new FindingMachineDto(m.Newest.Name, "client", m.Newest.Program, m.Newest.ClientRelease, m.Rows, m.Newest.ObservedAt, m.Newest.Id))];
    }

    /// <summary>Whether the newest scan of the server behind this finding says that it offers no quantum-safe key exchange. Not tested is not "cannot", and neither are scans that disagree.</summary>
    private async Task<bool> ServerCannotAsync(Finding finding, CancellationToken ct)
    {
        if (await db.ServiceSegments.AsNoTracking().Where(g => g.Id == finding.SegmentId).Select(g => g.TargetEndpointId).FirstOrDefaultAsync(ct) is not { } endpoint) return false;
        return (await new ScopeQueries(db).CapabilityAsync(new QueryWindow(null, null, clock.GetUtcNow()), ct, p => p.EndpointIds.Contains(endpoint))).Endpoints.Any(e => e.Status == "negative");
    }

    /// <summary>
    /// The stored next step was written from the failing window alone, which after a regression holds no good client. The releases
    /// known to work are read from everything observed on the segment: accepted at least once, and nothing else selected
    /// since the recorded change. What was selected before that change is history here, as it is for the finding itself.
    /// </summary>
    private async Task<string?> WithKnownGoodAsync(Finding finding, CancellationToken ct)
    {
        if (finding.NextActionJson is null || JsonNode.Parse(finding.NextActionJson) is not JsonObject next || finding.SegmentId is not { } segment) return finding.NextActionJson;
        var rules = await db.PolicyVersions.AsNoTracking().Where(v => v.ProfileId == finding.ProfileId && v.Status == "active").Select(v => v.RulesJson).FirstOrDefaultAsync(ct);
        if (rules is null || PolicyRuleSet.Parse(rules).Rules.FirstOrDefault(r => r.Key == finding.RuleKey) is not { } rule) return finding.NextActionJson;
        // A certificate, a TLS version and a cipher are the server's, so no client release is "known to work" for them.
        if (PolicyPurposes.IsBeyondHandshake(rule.Purpose)) return finding.NextActionJson;
        var signature = rule.Purpose == Domain.Vocabulary.CryptoFunction.HandshakeAuthentication;
        var seen = await (from f in db.Flows.AsNoTracking()
                          where f.SegmentId == segment && f.ClientRelease != null
                          join r in db.FlowRevisions.AsNoTracking() on f.CurrentRevisionId equals r.Id
                          where r.HandshakeCompletion != Domain.Vocabulary.HandshakeCompletion.Failed && (signature ? r.HandshakeSignature != null : r.SelectedGroup != null)
                          select new { f.ClientRelease, Value = signature ? r.HandshakeSignature : r.SelectedGroup, History = finding.EvidenceFloor != null && r.ObservedAt <= finding.EvidenceFloor }).Distinct().ToListAsync(ct);
        var affected = (next["impactedVersions"] as JsonArray)?.Select(v => v?.GetValue<string>()).ToHashSet() ?? [];
        next["knownGoodVersions"] = new JsonArray([.. seen.GroupBy(s => s.ClientRelease!, StringComparer.Ordinal).Where(g => !affected.Contains(g.Key) && g.Any(s => rule.Accepts(s.Value)) && g.All(s => s.History || rule.Accepts(s.Value)))
            .Select(g => g.Key).Order(StringComparer.Ordinal).Select(v => (JsonNode?)JsonValue.Create(v))]);
        return next.ToJsonString();
    }

    public const int MaxAssessments = 2000;
    /// <summary>The most rows the lists of findings, work items, exceptions, matches and exclusions hold.</summary>
    public const int MaxRows = 1000;

    public async Task<List<AssessmentDto>> AssessmentsAsync(IQueryable<Assessment> q, CancellationToken ct)
    {
        // The newest when there are more than the limit, in the order they were made.
        var rows = await q.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(MaxAssessments).ToListAsync(ct);
        rows.Reverse();
        var versions = await db.PolicyVersions.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.Number, ct);
        var snapshots = await db.Snapshots.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Number, ct);
        return [.. rows.Select(a => new AssessmentDto(a.Id, versions.GetValueOrDefault(a.PolicyVersionId), a.PolicyVersionId, a.RuleKey, a.Purpose, a.Result, a.Reason, List<Guid>(a.SupportingJson), List<string>(a.GapsJson),
            a.SampleCount, a.FailingCount, a.WindowFrom, a.WindowTo, a.DataCutoff, a.SnapshotId is { } sid && snapshots.TryGetValue(sid, out var n) ? "snp-" + n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture) : null,
            a.Simulated, a.Trigger, a.CreatedBy, a.CreatedAt, a.ServiceId, a.SegmentId, a.ClientGroup, a.FindingId, a.Reason.StartsWith(PolicyEvaluator.DeadlineNotProven, StringComparison.Ordinal), List<EvidenceItem>(a.EvidenceJson)))];
    }

    public async Task<List<ExceptionDto>> ExceptionsAsync(Guid? findingId, string? status, CancellationToken ct)
    {
        var q = from e in db.Exceptions.AsNoTracking() join f in db.Findings.AsNoTracking() on e.FindingId equals f.Id select new { e, f.Number, f.CurrentResult };
        if (findingId is { } id) q = q.Where(x => x.e.FindingId == id);
        if (status is { Length: > 0 }) q = q.Where(x => x.e.Status == status);
        var rows = await q.OrderByDescending(x => x.e.Number).Take(MaxRows).ToListAsync(ct);
        return [.. rows.Select(x => ToDto(x.e, x.Number, x.CurrentResult))];
    }

    public static ExceptionDto ToDto(ExceptionDecision e, long findingNumber, string underlying) => new(e.Id, e.PublicId, e.FindingId, "fnd-" + findingNumber.ToString("D6", System.Globalization.CultureInfo.InvariantCulture),
        e.Status, e.RequestedBy, e.RequestedAt, e.Justification, e.CompensatingMeasures, e.ResidualExposure, e.ApprovalReference, e.DecisionMaker, e.DecidedAt, e.ReviewDate, e.ExpiresAt, e.ExpiredAt,
        WorkflowService.Version(e.RowVersion), underlying);

    public async Task<WorkItem?> FindWorkItemAsync(string id, CancellationToken ct)
    {
        if (Guid.TryParse(id, out var guid)) return await db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.Id == guid, ct);
        return id.StartsWith("wk-", StringComparison.Ordinal) && long.TryParse(id.AsSpan(3), out var n) ? await db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.Number == n, ct) : null;
    }

    /// <summary>Work that no finding stands behind, such as work started from a system, in the order of <see cref="WorkItemsAsync"/>.</summary>
    public async Task<List<WorkItemDto>> WorkWithoutFindingAsync(string? status, bool? overdue, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var q = db.WorkItems.AsNoTracking().Where(w => !db.WorkItemFindings.Any(l => l.Active && l.WorkItemId == w.Id));
        if (overdue is { } late) q = q.Where(w => (w.Status != FindingStatus.VerifiedClosed && w.DueDate != null && w.DueDate < today) == late);
        var ids = await q.Select(w => w.Id).ToListAsync(ct);
        return ids.Count == 0 ? [] : await WorkItemsAsync(status, null, null, ct, ids);
    }

    /// <param name="among">Only these work items, applied before the list is cut.</param>
    public async Task<List<WorkItemDto>> WorkItemsAsync(string? status, string? assignee, Guid? only, CancellationToken ct, IReadOnlyCollection<Guid>? among = null)
    {
        var q = db.WorkItems.AsNoTracking().AsQueryable();
        if (among is not null) q = q.Where(w => among.Contains(w.Id));
        if (only is { } id) q = q.Where(w => w.Id == id);
        if (status is { Length: > 0 }) q = status == "active" ? q.Where(w => w.Status != FindingStatus.VerifiedClosed) : q.Where(w => w.Status == status);
        if (assignee is { Length: > 0 }) q = q.Where(w => w.Assignee == assignee);
        var items = await q.OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenBy(w => w.Number).Take(MaxRows).ToListAsync(ct);
        var ids = items.Select(w => w.Id).ToList();
        var findings = await (from l in db.WorkItemFindings.AsNoTracking()
                              where l.Active && ids.Contains(l.WorkItemId)
                              join f in db.Findings.AsNoTracking() on l.FindingId equals f.Id
                              select new { l.WorkItemId, f.Id, f.Number, f.Title, f.Status, f.CurrentResult, f.ServiceId, Finding = f }).ToListAsync(ct);
        var events = await db.WorkItemEvents.AsNoTracking().Where(e => ids.Contains(e.WorkItemId)).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var live = findings.Where(f => f.Status != FindingStatus.VerifiedClosed).ToList();
        var warnings = live.Count == 0 ? [] : (await SummariesAsync([.. live.Select(f => f.Finding).DistinctBy(f => f.Id)], ct)).ToDictionary(f => f.Id, f => f.DateWarnings ?? []);
        var constraints = (live.Count == 0 ? [] : await ServiceConstraints.LoadAsync(db, today, ct)).Where(c => c.HoldsUp).ToLookup(c => c.ServiceId);
        var startedFrom = await WorkSubjects.NamesAsync(db, items, ct);
        string[] Next(string s) => s switch
        {
            FindingStatus.Open => [FindingStatus.Assigned],
            FindingStatus.Assigned => [FindingStatus.InProgress, FindingStatus.Open],
            FindingStatus.InProgress => [FindingStatus.AwaitingVerification, FindingStatus.Assigned],
            FindingStatus.AwaitingVerification => [FindingStatus.VerifiedClosed, FindingStatus.InProgress],
            _ => [],
        };
        return [.. items.Select(w => new WorkItemDto(w.Id, w.PublicId, w.Type, w.Title, w.Status, w.Assignee, w.AssigneeName, w.DueDate, w.Status != FindingStatus.VerifiedClosed && w.DueDate is { } d && d < today,
            w.Blockers, w.ChangeReference, w.ChangeRecordedAt, w.Implementer, w.VerifiedBy, w.VerifiedAt, w.CreatedBy, w.CreatedAt, w.UpdatedAt, WorkflowService.Version(w.RowVersion),
            [.. findings.Where(f => f.WorkItemId == w.Id).OrderBy(f => f.Number).Select(f => new FindingRefDto(f.Id, "fnd-" + f.Number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), f.Title, f.Status, f.CurrentResult))],
            [.. events.Where(e => e.WorkItemId == w.Id).Select(e => new WorkItemEventDto(e.At, e.Actor, e.Action, e.FromStatus, e.ToStatus, e.Note))], Next(w.Status),
            [.. live.Where(f => f.WorkItemId == w.Id && f.ServiceId != null).Select(f => f.ServiceId!.Value).Distinct().SelectMany(s => constraints[s])],
            [.. live.Where(f => f.WorkItemId == w.Id).SelectMany(f => warnings[f.Id]).Distinct()])
        { SystemName = startedFrom.GetValueOrDefault(w.Id) })];
    }

    public async Task<List<PolicyProfileDto>> PoliciesAsync(Guid? profileId, CancellationToken ct)
    {
        var profiles = await db.PolicyProfiles.AsNoTracking().Where(p => profileId == null || p.Id == profileId).OrderBy(p => p.Key).ToListAsync(ct);
        var ids = profiles.Select(p => p.Id).ToList();
        var versions = await db.PolicyVersions.AsNoTracking().Where(v => ids.Contains(v.ProfileId)).OrderBy(v => v.Number).ToListAsync(ct);
        return [.. profiles.Select(p => new PolicyProfileDto(p.Id, p.Key, p.Name, p.Description, p.OwnerName, p.Reference, p.Fictional,
            versions.Where(v => v.ProfileId == p.Id && v.Status == "active").Select(v => (int?)v.Number).FirstOrDefault(),
            [.. versions.Where(v => v.ProfileId == p.Id).Select(ToDto)]))];
    }

    public static List<PolicyTemplateDto> Templates() => [.. PolicyTemplates.All.Select(t => new PolicyTemplateDto(t.Key, t.Version, t.Name, t.Summary, t.Notice, t.PreparedOn, t.Sources, t.Statements, t.NotCovered,
        JsonSerializer.SerializeToElement(t.Rules, PolicyRuleSet.Json)))];

    public static PolicyVersionDto ToDto(PolicyVersion v) => new(v.Id, v.Number, v.Status, JsonDocument.Parse(v.RulesJson).RootElement.Clone(), v.Reasoning, v.RegistryVersion, v.EffectiveFrom, v.EffectiveTo,
        v.CreatedBy, v.CreatedAt, v.ApprovedBy, v.ApprovedAt, v.ActivatedAt, v.RetiredAt, WorkflowService.Version(v.RowVersion),
        v.RetireRequestedBy, v.RetireRequestedAt, v.RetireReason);

    public async Task<List<MatchCandidateDto>> MatchesAsync(string? status, Guid? only, CancellationToken ct)
    {
        // Two records of different connections that may be one thing. These come first: one answer changes what is counted.
        var twins = await (from m in db.MatchCandidates.AsNoTracking()
                           where (m.SubjectKind == "asset" || m.SubjectKind == "system") && (only == null || m.Id == only) && (status == null || status == "" || m.Status == status)
                           from a in db.Assets.AsNoTracking().Where(a => m.SubjectKind == "asset" && a.Id == m.SubjectId).DefaultIfEmpty()
                           from y in db.Systems.AsNoTracking().Where(y => m.SubjectKind == "system" && y.Id == m.SubjectId).DefaultIfEmpty()
                           join s in db.SourceInstances.AsNoTracking() on (a != null ? a.SourceInstanceId : y.SourceInstanceId) equals s.Id
                           where s.RemovedAt == null
                           orderby m.CreatedAt, m.Id
                           select new { m, Name = a != null ? a.Name : y.Name, Source = s.Name }).Take(1000).ToListAsync(ct);
        var asked = twins.Select(x => new MatchCandidateDto(x.m.Id, null, x.m.Aspect, x.m.Status, List<string>(x.m.ReasonsJson), Parse(x.m.CandidatesJson), x.m.CreatedAt, x.m.DecidedAt, x.m.DecidedBy, x.m.DecisionReason,
            $"{x.Name} from {x.Source}", null, null)).ToList();
        var q = from m in db.MatchCandidates.AsNoTracking()
                where m.SubjectKind == "flow" && (only == null || m.Id == only)
                join f in db.Flows.AsNoTracking() on m.SubjectId equals f.Id
                join r in db.FlowRevisions.AsNoTracking() on f.CurrentRevisionId equals r.Id into jr
                from r in jr.DefaultIfEmpty()
                select new { m, f.Computer, r.Sni, f.ObservedAt };
        if (status is { Length: > 0 }) q = q.Where(x => x.m.Status == status);
        var rows = await q.OrderBy(x => x.m.CreatedAt).ThenBy(x => x.m.Id).Take(MaxRows).ToListAsync(ct);
        return [.. asked, .. rows.Take(MaxRows - asked.Count).Select(x => new MatchCandidateDto(x.m.Id, x.m.SubjectId, x.m.Aspect, x.m.Status, List<string>(x.m.ReasonsJson), Parse(x.m.CandidatesJson), x.m.CreatedAt, x.m.DecidedAt, x.m.DecidedBy, x.m.DecisionReason, x.Computer, x.Sni, x.ObservedAt))];
    }

    public async Task<List<ExclusionDto>> ExclusionsAsync(Guid? only, CancellationToken ct)
    {
        var rows = await (from e in db.ScopeExclusions.AsNoTracking() where only == null || e.Id == only join s in db.Systems.AsNoTracking() on e.SystemId equals s.Id orderby e.RequestedAt descending select new { e, s.Name }).Take(MaxRows).ToListAsync(ct);
        return [.. rows.Select(x => new ExclusionDto(x.e.Id, x.e.SystemId, x.Name, x.e.Reason, x.e.Status, x.e.RequestedBy, x.e.RequestedAt, x.e.DecidedBy, x.e.DecidedAt, x.e.ApprovalReference,
            x.e.EffectiveFrom == DateTimeOffset.MinValue ? null : x.e.EffectiveFrom, x.e.ExpiresAt, WorkflowService.Version(x.e.RowVersion)))];
    }

    public async Task<List<SnapshotDto>> SnapshotsAsync(Guid? only, CancellationToken ct)
    {
        var rows = await db.Snapshots.AsNoTracking().Where(s => only == null || s.Id == only).OrderByDescending(s => s.Number).Take(500).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public static SnapshotDto ToDto(Snapshot s) => new(s.Id, s.PublicId, s.Name, s.WindowFrom, s.WindowTo, s.DataCutoff, s.Status, s.CreatedBy, s.CreatedAt, Parse(s.MetadataJson), Parse(s.SummaryJson), s.ContentDigest);

    public async Task<Snapshot?> FindSnapshotAsync(string id, CancellationToken ct)
    {
        if (Guid.TryParse(id, out var guid)) return await db.Snapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == guid, ct);
        return id.StartsWith("snp-", StringComparison.Ordinal) && long.TryParse(id.AsSpan(4), out var n) ? await db.Snapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Number == n, ct) : null;
    }
}
