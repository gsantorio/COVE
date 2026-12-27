using System.Globalization;
using Cove.Data.Planning;
using Cove.Data.Queries;
using Cove.Domain.Planning;
using Cove.Reporting.Writers;
using FactDto = Cove.Data.Planning.FactDto;

namespace Cove.Reporting;

/// <summary>Everything the plan report shows, exactly as the query layer returned it. No other input exists.</summary>
public sealed record MigrationPlanData(PlanDocument Plan, ObligationsDto Obligations, CoverageDto Coverage, IReadOnlyList<FindingSummaryDto> Findings, IReadOnlyList<ExposureDto> Exposure,
    IReadOnlyList<UpgradeDto> Upgrades, IReadOnlyList<LifecycleDto> Lifecycle, ScheduleDto Schedule, BudgetDto Budget, IReadOnlyList<FactDto> Pilots, TrainingDto Training,
    IReadOnlyList<ExceptionDto> Exceptions, IReadOnlyList<ServiceConstraintDto>? Constraints = null, ThreatDateDto? ThreatDate = null);

/// <summary>
/// The dated migration plan (COVE-Build.md §9). Dates, totals and orderings are copied from the DTOs the API returns.
/// TLS, key establishment and signature have a table each; no section gives one date for more than one of them.
/// </summary>
public static class MigrationPlanReport
{
    /// <summary>The query layer cuts a fact list here.</summary>
    public const int PilotLimit = 2000;

    private static readonly (string Track, string Key, string Title)[] TrackTitles =
    [
        ("tls", "milestonesTls", "Milestones: TLS"),
        ("keyEstablishment", "milestonesKeyEstablishment", "Milestones: key exchange"),
        ("signature", "milestonesSignature", "Milestones: signature"),
        ("serviceClosure", "milestonesServiceClosure", "Milestones: service closure"),
        ("other", "milestonesOther", "Milestones: other work"),
    ];

    private static ReportMetric M(string key, string label, object? value) => new(key, label, value);
    private static TableSection T(string key, string title, string? note, ReportColumn[] columns, IEnumerable<object?[]> rows)
    {
        var list = rows.ToList();
        return new TableSection(key, title, note, columns, list, list.Count);
    }

    public static IReadOnlyList<ReportSection> Build(MigrationPlanData d) =>
    [
        new MetricSection("planDate", "Plan date", "The plan is a dated statement. Dates and amounts are the owners' inputs and what follows from them; nothing is filled in for an owner.",
        [
            M("planAsOf", "Plan as of", d.Plan.AsOf), M("services", "Services in the plan", d.Plan.Services.Count), M("milestones", "Milestones", d.Schedule.Milestones.Count),
            M("missingInputs", "Missing inputs listed at the end", d.Plan.MissingInputs.Count),
        ]),
        .. Obligations(d.Obligations), .. Governance(d.Plan), .. ReportBuilders.Coverage(d.Coverage), .. Risk(d), .. Dependencies(d), .. Milestones(d.Schedule), .. Costs(d.Budget), .. Pilots(d.Pilots),
        .. Training(d.Training), .. Unresolved(d),
    ];

    private static IEnumerable<ReportSection> Obligations(ObligationsDto o) =>
    [
        T("obligations", "Obligations", o.Items.Count == 0 ? "No obligation is recorded. That is a gap in the record, not a statement that none applies." : "Every version on record. A draft has not been approved and binds nobody.",
            [new("key", "Obligation", 1.4), new("version", "Version", 0.7), new("title", "Title", 2.2), new("status", "Status", 0.9), new("authority", "Authority", 1.4), new("contractBasis", "Basis", 1.4), new("effectiveFrom", "Effective from", 1.1), new("effectiveTo", "Effective to", 1.1), new("fictional", "Fictional", 0.8)],
            o.Items.Select(i => new object?[] { i.Key, i.Version, i.Title, i.Status, i.Authority, i.ContractBasis, i.EffectiveFrom, i.EffectiveTo, i.Fictional })),
        new MetricSection("scopeCounts", "Scope decisions", "A pending entry is a proposal. It is counted neither as in scope nor as out of scope.",
            [M("pending", "Pending confirmation", o.Pending), M("confirmed", "Confirmed", o.Confirmed), M("notApplicable", "Not applicable", o.NotApplicable)]),
        T("obligationScope", "Scope of each obligation", "Pending entries come first.",
            [new("obligation", "Obligation", 1.4), new("subjectKind", "Kind", 0.8), new("subject", "Subject", 1.6), new("status", "Status", 1.1), new("proposedBy", "Proposed by", 1.3), new("decidedBy", "Decided by", 1.3), new("decidedAt", "Decided at", 1.4)],
            o.Scope.OrderBy(s => s.Status == "pending" ? 0 : 1).ThenBy(s => s.ObligationKey, StringComparer.Ordinal).ThenBy(s => s.SubjectName, StringComparer.Ordinal).ThenBy(s => s.Id)
                .Select(s => new object?[] { s.ObligationKey, s.SubjectKind, s.SubjectName, s.Status, s.ProposedBy, s.DecidedBy, s.DecidedAt })),
    ];

    internal static IEnumerable<ReportSection> Governance(PlanDocument p) =>
    [
        T("governance", "Governance", "The service owner in force and the contact to escalate to. An empty cell means nobody is recorded.",
            [new("service", "Service", 2), new("owner", "Service owner", 2), new("escalationContact", "Escalation contact", 2), new("segments", "Path steps", 0.8), new("unassignedSegments", "Path steps nobody is responsible for", 3)],
            p.Services.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Ref, StringComparer.Ordinal)
                .Select(s => new object?[] { s.Name, s.Owner, s.EscalationContact, s.Segments.Count, s.Segments.Where(g => g.Customer is null || g.Provider is null).Select(g => g.Name).ToList() })),
    ];

    internal static IEnumerable<ReportSection> Risk(MigrationPlanData d)
    {
        var active = d.Findings.OrderBy(f => f.Priority.Rank).ToList();
        yield return T("exposure", "Risk ordering: data that must outlast the change", (d.ThreatDate is null ? "Long-lived exposure first" : "Data exposed after the threat date first, the longest exposure on top") + ", then subjects whose inputs are missing, then the rest. The margin is the number of days the data needs protection after the earliest possible replacement. "
            + (d.ThreatDate?.Date is { } threat ? $"This site assumes that a quantum computer can read recorded traffic from {(d.ThreatDate.YearOnly ? threat.Year.ToString(CultureInfo.InvariantCulture) : threat.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}{(d.ThreatDate.Basis is { } basis ? $" ({basis.TrimEnd('.')})" : "")}. Data that must still be secret then is exposed." : "No threat date is set, so the table cannot say what is exposed."),
            [new("subject", "Subject", 1.5), new("dataSet", "Data", 1.4), new("exposedPath", "Exposed path", 1.1), new("protectUntil", "Protect until", 1.1), new("earliestReplacement", "Earliest replacement", 1.2), new("marginDays", "Margin (days)", 0.9), new("longLivedExposure", "Long-lived exposure", 1.2), new("afterThreat", "After the threat date", 1.6), new("missingInputs", "Missing inputs", 2.2)],
            d.Exposure.Select(e => new object?[] { e.SubjectName, e.DataSet, e.ExposedPath, e.ProtectUntil, e.EarliestReplacement, e.MarginDays, e.LongLivedExposure is { } l ? (l ? "yes" : "no") : "not determined", AfterThreat(e), e.MissingInputs }));
        yield return T("findingOrder", "Risk ordering: open findings", active.Count == 0 ? "No finding is open." : "Ordering: " + ReportWords.Sentence(active[0].Priority.Ordering) + ". An override is an attributed decision; the factors behind the order are unchanged.",
            [new("rank", "Rank", 0.6), new("findingId", "Finding", 1.1), new("title", "Title", 2.6), new("purpose", "Purpose", 1.3), new("service", "Service", 1.2), new("status", "Status", 1.1), new("deadline", "Deadline", 1), new("override", "Override", 0.9), new("missingInputs", "Missing inputs", 1.6), new("dateConflicts", "Date conflicts", 2.4, Below: true)],
            active.Select(f => new object?[] { f.Priority.Rank, f.PublicId, f.Title, f.Purpose, f.ServiceName, f.Status, f.Deadline, f.Priority.Override?.Placement, f.Priority.Factors.Where(x => x.Missing).Select(x => x.Factor).ToList(), f.DateWarnings ?? [] }));
    }

    private static string AfterThreat(ExposureDto e) => e.ThreatState switch
    {
        ThreatExposure.Exposed => "exposed for " + ThreatExposure.Span(e.ExposedMonths!.Value, e.ExposedDays!.Value),
        ThreatExposure.Safe => "safe before the threat date",
        _ => "cannot say",
    };

    internal static IEnumerable<ReportSection> Dependencies(MigrationPlanData d) =>
    [
        T("upgrades", "Shared upgrades", "One upgrade serves every service listed. A common window exists only when all stated windows overlap.",
            [new("key", "Upgrade", 1.4), new("title", "Title", 2), new("product", "Product", 1.3), new("targetRelease", "Target release", 1), new("status", "Status", 0.9), new("services", "Services", 1.6), new("commonWindowStart", "Common window from", 1.4), new("commonWindowEnd", "Common window to", 1.4), new("withoutWindow", "No window stated", 1.4), new("dateConflicts", "Date conflicts", 3, Below: true)],
            d.Upgrades.Select(u => new object?[] { u.Key, u.Title, u.Product, u.TargetRelease, u.Status, u.Consumers.Select(c => c.ServiceName).ToList(), u.CommonWindowStart, u.CommonWindowEnd, u.ConsumersWithoutWindow, u.Warnings ?? [] })),
        T("supplierCommitments", "What suppliers promise and how long changes take", d.Constraints is not { Count: > 0 } ? "Nothing is stated about a product that inventory or a shared upgrade ties to a service. That is a gap in the record, not a statement that nothing stands in the way."
            : "For the products each service uses. A supplier's answer is a claim, not a test. The earliest date is the promised date, or the plan date plus the stated notice.",
            [new("service", "Service", 1.2), new("product", "Product", 1.5), new("release", "Release", 0.8), new("statement", "Statement", 3.4, Below: true), new("supplier", "Supplier", 1.3), new("response", "Answer", 1.1), new("targetRelease", "Needs release", 0.9), new("committedDate", "Promised for", 1), new("leadDays", "Notice (days)", 0.8), new("earliestDate", "Earliest", 1), new("linkedBy", "Tied by", 1), new("reference", "Reference", 1.1)],
            (d.Constraints ?? []).Select(c => new object?[] { c.ServiceName, c.Product, c.Release, c.Summary, c.Supplier, c.Response, c.TargetRelease, c.CommittedDate, c.LeadDays, c.EarliestDate, c.LinkedBy == "installed" ? "inventory" : "shared upgrade", c.Reference })),
        T("windowConflicts", "Maintenance window conflicts", "Pairs of services that share an upgrade and have no overlapping window.",
            [new("upgrade", "Upgrade", 1.4), new("serviceA", "Service", 1.5), new("serviceB", "Service", 1.5), new("detail", "Detail", 3)],
            d.Upgrades.SelectMany(u => u.Conflicts.Select(c => new object?[] { u.Key, c.ServiceA, c.ServiceB, c.Detail }))),
        T("lifecycle", "Products and their support", "Deployed products and products with a lifecycle statement. A support commitment nobody stated is unknown, not absent.",
            [new("product", "Product", 1.8), new("release", "Release", 1.2), new("devices", "Devices", 0.7), new("endOfSupportDate", "End of support", 1.1), new("endOfLifeDate", "End of life", 1.1), new("supportCommitment", "Support commitment", 2)],
            d.Lifecycle.Select(l => new object?[] { l.Product, l.Release, l.Devices, l.EndOfSupportDate, l.EndOfLifeDate, l.SupportCommitmentKnown ? l.SupportCommitment : "unknown" })),
    ];

    /// <summary>"done" is kept for work the evidence shows. A person's word alone reads as what it is.</summary>
    private static string Status(MilestoneDto m) => m.Completion?.Evidence switch
    {
        "none" => "marked done, no evidence",
        "partial" => "marked done, partly shown",
        "contradicted" => "marked done, evidence disagrees",
        _ => m.Status,
    };

    internal static IEnumerable<ReportSection> Milestones(ScheduleDto s)
    {
        foreach (var (track, key, title) in TrackTitles)
        {
            var t = s.Tracks.FirstOrDefault(x => x.Track == track);
            var rows = s.Milestones.Where(m => m.Track == track).ToList();
            var conflicts = rows.Count(m => m.Warnings is { Count: > 0 });
            var unproven = rows.Count(m => m.Completion is { Evidence: not "supported" });
            var note = rows.Count == 0 ? "No milestone is recorded on this track."
                : $"{t?.Milestones ?? 0} not cancelled, {t?.Late ?? 0} expected later than the target or a policy deadline, {conflicts} with dates that conflict, {unproven} marked done without full evidence. The target date is the commitment; the earliest date follows from forecasts, prerequisites, supplier dates and notice. A minus sign in Days late means early. This table says nothing about the other tracks.";
            yield return T(key, title, note,
                [new("key", "Milestone", 1.5), new("title", "Title", 2.2), new("service", "Service", 1.2), new("owner", "Owner", 1.2), new("targetDate", "Target", 1), new("forecastDate", "Forecast", 1), new("earliestDate", "Earliest", 1), new("slipDays", "Days late", 0.7), new("status", "Status", 1), new("waitsFor", "Waits for", 1.6), new("dateConflicts", "Date conflicts", 2.4, Below: true), new("completion", "Completion", 2.4, Below: true)],
                rows.Select(m => new object?[] { m.Key, m.Title, m.ServiceName, m.OwnerName, m.TargetDate, m.ForecastDate, m.EarliestDate, m.SlipDays, Status(m), m.Prerequisites, m.Warnings ?? [],
                    m.Completion is { } c ? string.Join(" ", [c.Statement, .. c.Gaps]) : null }));
        }
    }

    internal static IEnumerable<ReportSection> Costs(BudgetDto b)
    {
        ReportColumn[] amounts = [new("currency", "Currency", 0.8), new("hours", "Labor hours", 1), new("labour", "Labor", 1.2), new("purchases", "Purchases", 1.2), new("total", "Total", 1.2)];
        yield return T("costTotals", "Staffing and cost in total", "A shared upgrade is counted once, however many services use it. Currencies are never added together. Withdrawn lines are left out.", amounts,
            b.Totals.Select(t => new object?[] { t.Currency, t.Hours, t.Labour, t.Purchases, t.Total }));
        yield return T("costPeriods", "Staffing and cost by period", "Calendar months.", [new("period", "Period", 1), .. amounts],
            b.Periods.Select(p => new object?[] { p.Period, p.Currency, p.Hours, p.Labour, p.Purchases, p.Total }));
        yield return T("costServices", "Cost by service", "Shared cost is shown for information beside each service that uses the upgrade. Do not add that column up: it repeats the same money.",
            [new("service", "Service", 2), new("currency", "Currency", 0.8), new("direct", "Direct cost", 1.2), new("shared", "Shared upgrades used", 1.4)],
            b.Services.Select(s => new object?[] { s.ServiceName, s.Currency, s.Direct, s.Shared }));
        yield return T("costLines", "Budget lines", null,
            [new("key", "Line", 1.4), new("period", "Period", 0.8), new("category", "Category", 0.9), new("description", "Description", 2.2), new("hours", "Hours", 0.7), new("amount", "Amount", 1), new("currency", "Currency", 0.8), new("chargedTo", "Upgrade, milestone or service", 1.6), new("basis", "Basis", 2)],
            b.Lines.Where(l => !l.Withdrawn).Select(l => new object?[] { l.Key, l.Period, l.Category, l.Description, l.Hours, l.Amount, l.Currency, l.UpgradeKey ?? l.MilestoneKey ?? l.ServiceName, l.Basis }));
    }

    internal static IEnumerable<ReportSection> Pilots(IReadOnlyList<FactDto> pilots)
    {
        static string? A(FactDto f, string name) => f.Attributes.GetValueOrDefault(name);
        int Outcome(string o) => pilots.Count(p => A(p, "outcome") == o);
        int passed = Outcome("passed"), failed = Outcome("failed"), inconclusive = Outcome("inconclusive");
        yield return new MetricSection("pilotCounts", "Pilot outcomes", "Counts of the results below, over all pilots on record. A pilot covers one client build and one server build and says nothing about other builds.",
        [
            M("passedRate", "Pilots that passed", ReportBuilders.Reported(Rate.Of(passed, pilots.Count), passed + failed + inconclusive)), M("passed", "Passed", passed), M("failed", "Failed", failed), M("inconclusive", "Inconclusive", inconclusive),
            M("notStated", "Outcome not stated", pilots.Count - passed - failed - inconclusive),
        ]);
        yield return T("pilotResults", "Pilot results", "The evidence state is the one the owner's template gave.",
            [new("subject", "Subject", 1.1), new("clientBuild", "Client build", 1.5), new("serverBuild", "Server build", 1.5), new("algorithm", "Algorithm", 1.5), new("outcome", "Outcome", 1), new("latencyMsP95", "Slowest 5% (ms)", 0.9), new("fallbackObserved", "Fallback", 0.9), new("rolledBack", "Rolled back", 0.8), new("testedAt", "Tested", 1), new("evidenceState", "Evidence", 0.9)],
            pilots.OrderBy(p => p.SubjectKey, StringComparer.Ordinal).ThenBy(p => A(p, "testedAt"), StringComparer.Ordinal).ThenBy(p => p.Id)
                .Select(p => new object?[] { p.SubjectKey, A(p, "clientBuild"), A(p, "serverBuild"), A(p, "algorithm"), A(p, "outcome") ?? "not stated", A(p, "latencyMsP95"), A(p, "fallbackObserved"), A(p, "rolledBack"), A(p, "testedAt"), p.EvidenceState }));
    }

    private static IEnumerable<ReportSection> Training(TrainingDto t) =>
    [
        new MetricSection("trainingCounts", "Training", "People with a recorded role or attendance.",
            [M("gapRate", "People missing a required course", ReportBuilders.Reported(Rate.Of(t.WithMissingCourses, t.People), t.Items.Count(i => i.Required.Count > 0))), M("people", "People on record", t.People), M("rolesWithoutRequirements", "Roles with no stated requirement", t.RolesWithoutRequirements)]),
        T("trainingGaps", "Training gaps", "Only people with a missing course are listed.", [new("person", "Person", 1.5), new("roles", "Roles", 2), new("missing", "Missing courses", 3)],
            t.Items.Where(i => i.Missing.Count > 0).Select(i => new object?[] { i.Person, i.Roles, i.Missing })),
    ];

    private static IEnumerable<ReportSection> Unresolved(MigrationPlanData d) =>
    [
        T("unresolvedDecisions", "Unresolved decisions", "Each of these waits for a person.", [new("decision", "Decision", 1.6), new("subject", "Subject", 2), new("detail", "Detail", 3)],
        [
            .. d.Obligations.Items.Where(i => i.Status == "draft").Select(i => new object?[] { "Approve obligation", i.Key, FormattableString.Invariant($"Version {i.Version} is a draft.") }),
            .. d.Obligations.Scope.Where(s => s.Status == "pending").Select(s => new object?[] { "Confirm scope", s.SubjectName, $"Obligation {s.ObligationKey} is proposed for this {s.SubjectKind}." }),
            .. d.Upgrades.SelectMany(u => u.Conflicts.Select(c => new object?[] { "Agree a maintenance window", u.Key, $"{c.ServiceA} and {c.ServiceB} have no overlapping window." })),
            .. d.Exceptions.Where(e => e.Status == "requested").Select(e => new object?[] { "Decide risk exception", e.PublicId, $"Requested for {e.FindingPublicId}." }),
        ]),
        T("missingInputs", "Missing inputs", "What the owners have not supplied. The plan does not guess any of it.", [new("input", "Missing input")], d.Plan.MissingInputs.Select(m => new object?[] { m })),
    ];
}
