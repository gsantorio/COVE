using System.Globalization;
using System.Text.Json;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;
using Cove.Reporting.Writers;

namespace Cove.Reporting;

/// <summary>Latest known results of one rule, by outcome. Outcomes are never merged into one verdict.</summary>
public sealed record PolicyRuleResults(string Profile, int Version, bool Fictional, string RuleKey, string RuleTitle, string Purpose, int Pass, int Fail, int InsufficientEvidence, int ConflictingEvidence,
    int NotApplicable, int ApplicabilityPending, DateTimeOffset? EvaluatedFrom, DateTimeOffset? EvaluatedTo);
/// <summary>Connections by the class of the handshake signature they reported.</summary>
public sealed record AuthenticationCounts(int Total, int PostQuantum, int Classical, int ReportedUnrecognized);
public sealed record ExecutiveData(ReadinessDto Readiness, CoverageDto Coverage, CapabilityDto Capability, AuthenticationCounts Authentication, IReadOnlyList<PolicyRuleResults> Policy,
    IReadOnlyList<FindingSummaryDto> Findings, IReadOnlyList<ExceptionDto> Exceptions, IReadOnlyList<CertificateDto> Certificates, IReadOnlyList<ExposureDto> Exposure, BudgetDto Budget, ScheduleDto Schedule, DateOnly PlanDate, bool Synthetic,
    ThreatDateDto? ThreatDate = null, ExposureSummaryDto? Threat = null)
{
    /// <summary>The recorded days of the server figure in the report's window, oldest first.</summary>
    public IReadOnlyList<CapabilityDayDto> ServerDays { get; init; } = [];
    /// <summary>Read without the names of systems. Null when the report looks at an earlier day, for which COVE has no progress of a goal.</summary>
    public IReadOnlyList<GoalDto>? Goals { get; init; } = [];
}
public sealed record EvidenceRegisterData(IReadOnlyList<ObservationSummaryDto> Observations, int Total, CapabilityDto Capability, IReadOnlyDictionary<Guid, string> ServiceNames, IReadOnlyDictionary<Guid, string> SegmentNames);
public sealed record RejectedRow(string ImportId, string Source, DateTimeOffset ReceivedAt, RowDiagnosticDto Row);
public sealed record DataQualityData(ReadinessDto Readiness, IReadOnlyList<MatchCandidateDto> Matches, IReadOnlyList<RejectedRow> Rejected, int RejectedTotal, IReadOnlyList<ConnectorHealthDto> Connectors);
public sealed record ComparisonData(SnapshotDto Baseline, SnapshotDto Current, SnapshotComparison Comparison, IReadOnlyDictionary<Guid, string> ServiceNames, IReadOnlyDictionary<Guid, string> SegmentNames);

/// <summary>
/// Shapes query-layer results into sections. Nothing here computes a metric: counts and rates are copied from the DTOs
/// the API returns. Ordering is ordinal with IDs as the last key, so equal data gives equal output.
/// </summary>
public static class ReportBuilders
{
    private const int SummaryRows = 50;
    private const int GoalRows = 5;

    private static ReportMetric M(string key, string label, object? value) => new(key, label, value);
    private static TableSection T(string key, string title, string? note, ReportColumn[] columns, IEnumerable<object?[]> rows, int? total = null)
    {
        var list = rows.ToList();
        return new TableSection(key, title, note, columns, list, Math.Max(total ?? 0, list.Count));
    }

    /// <summary>A rate over things that reported nothing is not zero, it is unknown: its value becomes null while its counts stay.</summary>
    internal static Rate Reported(Rate rate, int reported) => reported == 0 && rate.Denominator > 0 ? rate with { Value = null } : rate;

    // ---------- Executive readiness (aggregate) ----------

    public static IReadOnlyList<ReportSection> Executive(ExecutiveData d)
    {
        var c = d.Coverage;
        var k = d.Capability;
        var o = d.Readiness.ObservedPqKeySelection;
        var f = d.Readiness.ConfirmedPqKeyEstablishment;
        var a = d.Authentication;
        var active = d.Findings.Where(x => x.Status != FindingStatus.VerifiedClosed).ToList();
        int Status(string s) => d.Findings.Count(x => x.Status == s);
        int Result(string s) => active.Count(x => x.CurrentResult == s);
        return
        [
            ExecutiveFrontPage.Build(d),
            .. Goals(d),
            .. Coverage(c),
            new MetricSection("serviceCapability", "Servers that accept quantum-safe key exchange", "What each server address agreed to when it was last tested. Every address your computers connect to is counted, tested or not. Services of other companies are left out. Accepting it does not mean that every connection uses it.",
            [
                M("offeredRate", "Server addresses that accept it", Reported(k.OfferedRate, k.Offered + k.Negative + k.Conflicting)), M("offered", "Accept it", k.Offered), M("negative", "Do not accept it", k.Negative),
                M("conflicting", "Tests disagree", k.Conflicting), M("untested", "No current test", k.Untested), M("total", "Server addresses counted", k.Total),
            ]),
            new MetricSection("observedAdoption", "Key exchange that connections used", "Connections to known systems seen in the period. Hybrid means a quantum-safe method and a classical one together. Both hybrid and post-quantum count as quantum-safe. Choosing a method does not prove that the connection was completed.",
            [
                M("pqRate", "Used quantum-safe key exchange", Reported(o.PqRate, o.Total - o.Unknown)), M("hybrid", "Hybrid", o.Hybrid), M("postQuantum", "Post-quantum only", o.PostQuantum),
                M("classical", "Not quantum-safe", o.Classical), M("unknown", "Method not read", o.Unknown), M("total", "Connections counted", o.Total),
            ]),
            new MetricSection("confirmedEstablishment", "Key exchange confirmed as completed", "Only connections that one of the two computers confirmed as completed. The unconfirmed and failed ones are not in the share; they are shown below it.",
            [
                M("pqRate", "Completed with quantum-safe key exchange", Reported(f.PqRate, f.Total - f.Unknown)), M("hybrid", "Hybrid", f.Hybrid), M("postQuantum", "Post-quantum only", f.PostQuantum), M("classical", "Not quantum-safe", f.Classical),
                M("unknown", "Method not read", f.Unknown), M("total", "Confirmed connections", f.Total), M("unconfirmed", "Unconfirmed", f.Unconfirmed), M("failed", "Failed", f.Failed),
            ]),
            new MetricSection("authentication", "Quantum-safe proof of identity", "At the start of a connection a computer signs to prove who it is. These are the signatures that were reported. The sources do not say which side signed. Certificates are not counted here.",
            [
                new("pqRate", "Connections with a quantum-safe signature", Reported(Rate.Of(a.PostQuantum, a.Total), a.PostQuantum + a.Classical), a.ReportedUnrecognized > 0 && a.PostQuantum + a.Classical == 0 ? FormattableString.Invariant($"Not known ({a.ReportedUnrecognized} of {a.Total} reported, none recognized)") : null),
                M("postQuantum", "Quantum-safe", a.PostQuantum), M("classical", "Not quantum-safe", a.Classical),
                M("unrecognized", "Reported but not recognized", a.ReportedUnrecognized), M("unknown", "Not reported", a.Total - a.PostQuantum - a.Classical - a.ReportedUnrecognized), M("total", "Connections counted", a.Total),
            ]),
            T("policyResults", "Policy results", "The newest result of each rule in the policies that are switched on. A result can come from another period than this report. Missing evidence is not a pass. A fictional policy is an example, not a real obligation.",
                [new("policy", "Policy", 2), new("version", "Version", 0.9), new("fictional", "Fictional"), new("rule", "Rule", 2), new("purpose", "About", 1.3), new("pass", "Pass", 0.7), new("fail", "Fail", 0.7), new("insufficientEvidence", "Not enough evidence", 1.1),
                    new("conflictingEvidence", "Evidence disagrees", 1.1), new("notApplicable", "Does not apply", 0.9), new("applicabilityPending", "Scope not decided", 1)],
                d.Policy.Select(p => new object?[] { p.Profile, p.Version, p.Fictional, p.RuleTitle, p.Purpose, p.Pass, p.Fail, p.InsufficientEvidence, p.ConflictingEvidence, p.NotApplicable, p.ApplicabilityPending })),
            new MetricSection("findings", "Findings and exceptions", "As they stood when the report was made. A finding is a rule that failed. An approved exception accepts the risk for a time; it never turns a failure into a pass.",
            [
                M("active", "Findings not closed yet", active.Count), M("open", "Open", Status(FindingStatus.Open)), M("assigned", "Assigned", Status(FindingStatus.Assigned)), M("inProgress", "In progress", Status(FindingStatus.InProgress)),
                M("awaitingVerification", "Waiting for a check", Status(FindingStatus.AwaitingVerification)), M("verifiedClosed", "Closed and checked", Status(FindingStatus.VerifiedClosed)),
                M("activeFailing", "Open findings that fail now", Result(AssessmentResult.Fail)), M("overdue", "Overdue", active.Count(x => x.Overdue)),
                M("approvedExceptions", "Approved exceptions in force", d.Exceptions.Count(e => e.Status == "approved")), M("requestedExceptions", "Exceptions awaiting a decision", d.Exceptions.Count(e => e.Status == "requested")),
            ]),
            T("servicesNeedingAction", "Services that need action", "Services with the most connections that are not quantum-safe come first. A path step is one hop on the way from client to server.",
                [new("service", "Service", 2), new("owner", "Owner", 1.5), new("classical", "Not quantum-safe", 1), new("unknown", "Method not read", 1), new("total", "Connections seen", 1.2), new("unobservedSegments", "Path steps not seen", 1), new("lastObservedAt", "Last seen", 1.4), new("reasons", "Why it is listed", 3)],
                d.Readiness.ServicesNeedingAction.Take(SummaryRows).Select(s => new object?[] { s.Name, s.Owner?.Name, s.KeySelection.Classical, s.KeySelection.Unknown, s.KeySelection.Total, s.UnobservedSegments, s.LastObservedAt, Reasons(s) }), d.Readiness.ServicesNeedingAction.Count),
            new MetricSection("dataQuality", "Gaps in the data", "Read every number above together with these counts.",
            [
                M("unresolvedObservations", "Connections not matched to a system", d.Readiness.UnresolvedObservations),
                M("sources", "Data sources", d.Readiness.Freshness.Sources.Count),
                M("sourcesNotFresh", "Data sources that are not up to date", d.Readiness.Freshness.Sources.Count(s => s.Status != "fresh")),
            ]),
        ];
    }

    /// <summary>
    /// The goals of the plan, the most pressing first. Nothing when the site has none. The page goes to readers who may not open the
    /// list of systems, so the scope is a number and a rule is its title.
    /// </summary>
    private static IEnumerable<ReportSection> Goals(ExecutiveData d)
    {
        if (d.Goals is null)
        {
            yield return new MetricSection("goalsNotShown", "Goals", "Goals are left out, because this report shows what was known on an earlier day, and the progress of goals is not kept for past days.", []);
            yield break;
        }
        if (d.Goals.Count == 0) yield break;
        var shown = GoalWords.ByUrgency(d.Goals).Take(GoalRows).ToList();
        var more = d.Goals.Count - shown.Count;
        yield return T("goals", "Goals", "What must be quantum-safe by when, as it stood when the report was made. What is not known counts as not done."
                + (more > 0 ? FormattableString.Invariant($" These are the {GoalRows} most pressing, and {more} more {(more == 1 ? "is" : "are")} on the Plan page.") : ""),
            [new("goal", "Goal", 2.4), new("scope", "Where", 1.1), new("progress", "How far", 2.2), new("notKnown", "Not known", 0.7), new("targetDate", "Target date", 1), new("due", "Time left", 1), new("met", "Met", 0.5),
                new("rule", "Rule", 2, Below: true), new("notes", "Note", 2, Below: true)],
            shown.Select(g => new object?[] { g.Name, GoalWords.Scope(g), GoalWords.Progress(g), g.Progress.NotKnown, g.TargetDate, GoalWords.Due(g), g.Met, g.Rule?.Title, GoalWords.Notes(g) }), d.Goals.Count);
    }

    private static List<string> Reasons(ServiceSummaryDto s)
    {
        var (k, reasons) = (s.KeySelection, new List<string>());
        if (k.Classical > 0) reasons.Add(k.Classical == 1 ? "1 connection is not quantum-safe" : FormattableString.Invariant($"{k.Classical} connections are not quantum-safe"));
        if (k.Unknown > 0) reasons.Add(FormattableString.Invariant($"{k.Unknown} {(k.Unknown == 1 ? "method" : "methods")} not read"));
        if (s.SegmentCount == 0) reasons.Add("no path from client to server is recorded");
        else if (s.UnobservedSegments > 0) reasons.Add(FormattableString.Invariant($"{s.UnobservedSegments} of {s.SegmentCount} path steps not seen"));
        return reasons;
    }

    /// <summary>Discovery coverage and the systems behind it, the same in every report that shows them.</summary>
    internal static IReadOnlyList<ReportSection> Coverage(CoverageDto c)
    {
        var gaps = c.Systems.Where(s => s.Excluded || s.Status != "full").OrderBy(s => s.Excluded).ThenBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
        return
        [
            new MetricSection("discoveryCoverage", "How much COVE can see", "A system is fully seen when every kind of evidence it needs is there and up to date. Systems taken out with an approval are not counted.",
            [
                M("fullCoverage", "Systems fully seen", c.FullCoverage), M("population", "Systems known", c.Population), M("excluded", "Taken out with an approval", c.Excluded),
                M("eligible", "Systems counted", c.Eligible), M("full", "Fully seen", c.Full), M("partial", "Partly seen", c.Partial), M("stale", "Evidence out of date", c.Stale), M("unseen", "No evidence", c.Unseen),
            ]),
            T("coverageGaps", "Systems not fully seen", "Systems taken out with an approval stay listed.",
                [new("system", "System", 2), new("status", "Evidence"), new("excluded", "Taken out"), new("approval", "Approval reference", 1.5), new("owner", "Owner", 1.5)],
                gaps.Take(SummaryRows).Select(s => new object?[] { s.Name, s.Status, s.Excluded, s.ExclusionReference, s.Owner?.Name }), gaps.Count),
        ];
    }

    // ---------- Detail registers ----------

    public static IReadOnlyList<ReportSection> OwnerActions(IReadOnlyList<FindingSummaryDto> findings, IReadOnlyList<WorkItemDto> work, IReadOnlyList<WorkItemDto>? withoutFinding = null) =>
    [
        T("findings", "Findings in priority order", findings.Count == 0 ? "No finding matches the filters." : "Ordering: " + ReportWords.Sentence(findings[0].Priority.Ordering) + ".",
            [new("rank", "Rank", 0.7), new("findingId", "Finding"), new("title", "Title", 3), new("status", "Status"), new("currentResult", "Result"), new("purpose", "Purpose", 1.3), new("policyProfile", "Policy profile"), new("rule", "Rule"), new("fictionalPolicy", "Fictional policy"),
                new("service", "Service", 1.3), new("segment", "Path step", 1.5), new("clientGroup", "Client group"), new("owner", "Owner", 1.3), new("supportGroup", "Support group"), new("firstDetectedAt", "First detected", 1.3), new("lastAssessedAt", "Last assessed", 1.3),
                new("lastFailureObservedAt", "Last failure observed", 1.3), new("supportingCount", "Supporting observations"), new("reopenCount", "Reopened"), new("workItemId", "Work item"), new("workStatus", "Work status"), new("assignee", "Assignee", 1.3),
                new("dueDate", "Due date"), new("deadline", "Deadline"), new("overdue", "Overdue"), new("exceptionStatus", "Exception"), new("reviewReasons", "Review reasons", 3), new("missingPriorityInputs", "Missing priority inputs", 2)],
            findings.Select(f => new object?[] { f.Priority.Rank, f.PublicId, f.Title, f.Status, f.CurrentResult, f.Purpose, f.ProfileKey, f.RuleKey, f.FictionalPolicy, f.ServiceName, f.SegmentName, f.ClientGroup, f.Owner?.Name, f.Owner?.SupportGroup,
                f.FirstDetectedAt, f.LastAssessedAt, f.LastFailureObservedAt, f.SupportingCount, f.ReopenCount, f.WorkItem?.PublicId, f.WorkItem?.Status, f.WorkItem?.AssigneeName ?? f.WorkItem?.Assignee, f.WorkItem?.DueDate, f.Deadline, f.Overdue, f.ExceptionStatus,
                f.ReviewReasons, f.Priority.Factors.Where(x => x.Missing).Select(x => x.Factor).ToList() })),
        T("workItems", "Corrective work", "Work items behind the findings above. One item can cover several findings.",
            [new("workItemId", "Work item"), new("type", "Type", 1.3), new("title", "Title", 3), new("status", "Status", 1.3), new("assignee", "Assignee", 1.3), new("dueDate", "Due date"), new("overdue", "Overdue"), new("blockers", "Blockers", 2),
                new("changeReference", "Change reference", 1.3), new("changeRecordedAt", "Change recorded", 1.3), new("implementer", "Implementer", 1.3), new("verifiedBy", "Verified by", 1.3), new("verifiedAt", "Verified at", 1.3), new("findings", "Findings", 1.5)],
            work.OrderBy(w => w.PublicId, StringComparer.Ordinal).Select(w => new object?[] { w.PublicId, w.Type, w.Title, w.Status, w.AssigneeName ?? w.Assignee, w.DueDate, w.Overdue, w.Blockers, w.ChangeReference, w.ChangeRecordedAt, w.Implementer, w.VerifiedBy, w.VerifiedAt,
                w.Findings.Select(f => f.PublicId).ToList() })),
        T("workWithoutFinding", "Work without a finding", withoutFinding is null ? "Not listed: the filters by service, purpose and result compare findings, and this work has none." : "Work that belongs to no finding, most of it started from a system. Earliest due date first.",
            [new("workItemId", "Work item"), new("system", "Started from", 1.5), new("type", "Type", 1.3), new("title", "Title", 3), new("status", "Status", 1.3), new("assignee", "Assignee", 1.3), new("dueDate", "Due date"), new("overdue", "Overdue"), new("blockers", "Blockers", 2),
                new("changeReference", "Change reference", 1.3), new("changeRecordedAt", "Change recorded", 1.3), new("implementer", "Implementer", 1.3), new("verifiedBy", "Verified by", 1.3), new("verifiedAt", "Verified at", 1.3), new("createdAt", "Started", 1.3)],
            (withoutFinding ?? []).Select(w => new object?[] { w.PublicId, w.SystemName, w.Type, w.Title, w.Status, w.AssigneeName ?? w.Assignee, w.DueDate, w.Overdue, w.Blockers, w.ChangeReference, w.ChangeRecordedAt, w.Implementer, w.VerifiedBy, w.VerifiedAt, w.CreatedAt })),
    ];

    public static IReadOnlyList<ReportSection> EvidenceRegister(EvidenceRegisterData d)
    {
        int Class(string c) => d.Observations.Count(o => o.Classification == c);
        int hybrid = Class(CryptoClass.Hybrid), pq = Class(CryptoClass.PostQuantum), classical = Class(CryptoClass.Classical);
        var scans = d.Capability.Endpoints.OrderBy(e => e.Hostname, StringComparer.Ordinal).ThenBy(e => e.Port).ThenBy(e => e.EndpointId).SelectMany(e =>
            (e.Evidence.Count == 0 ? [null] : e.Evidence.OrderByDescending(x => x.ObservedAt).ThenBy(x => x.Id).Cast<ScanEvidenceDto?>())
            .Select(x => new object?[] { e.EndpointId, e.Hostname, e.Port, e.ServiceName, e.SystemName, e.Status, e.Reason, x?.Source, x?.ScanId, x?.PluginId, x?.ResultKind, x?.State, x?.ObservedAt, x?.OfferedGroups, x?.EvidenceId, Proof(e.Authentication), e.Authentication?.Signature, e.Authentication is { KeyBits: { } bits } known ? $"{known.KeyAlgorithm} {bits}" : e.Authentication?.KeyAlgorithm, x?.HostKeys, x?.Ciphers, x?.Macs }));
        return
        [
            T("observations", "Observations", "One row per connection, as last reported before the cutoff. Open the evidence ID in COVE to see the source extract; access is checked again there.",
                [new("observationId", "Observation ID", 2), new("observedAt", "Observed at", 1.3), new("ingestedAt", "Received at", 1.3), new("clientComputer", "Client computer", 1.3), new("clientAsset", "Client asset", 1.3), new("clientGroup", "Client group"), new("process", "Process"),
                    new("clientRelease", "Client release", 1.3), new("serverName", "Server name", 1.5), new("serverAddress", "Server address"), new("serverPort", "Port", 0.7), new("transport", "Transport"), new("protocol", "Protocol"), new("protocolVersion", "Version"),
                    new("selectedGroup", "Selected group", 1.3), new("classification", "Key class"), new("handshakeCompletion", "Completion", 1.3), new("peerVerification", "Peer verification", 1.3), new("captureQuality", "Capture quality", 1.3), new("source", "Source", 1.3),
                    new("matchStatus", "Match"), new("service", "Service", 1.3), new("serviceId", "Service ID", 2), new("segment", "Path step", 1.5), new("segmentId", "Path step ID", 2), new("revisions", "Revisions"), new("evidenceId", "Evidence ID", 2)],
                d.Observations.Select(o => new object?[] { o.Id, o.ObservedAt, o.IngestedAt, o.Client.Computer, o.Client.Name, o.Client.ClientGroup, o.Client.Process, o.Client.Release, o.Server.Name, o.Server.Address, o.Server.Port, o.Transport, o.Protocol, o.Version,
                    o.SelectedGroup, o.Classification, o.HandshakeCompletion, o.PeerVerification, o.CaptureQuality, o.Source.Code, o.MatchStatus, Name(d.ServiceNames, o.ServiceId), o.ServiceId, Name(d.SegmentNames, o.SegmentId), o.SegmentId, o.RevisionCount, o.EvidenceId }), d.Total),
            new MetricSection("observationCounts", "Observation counts", "Counts of the rows in the Observations table, matched to a service or not. The share of quantum-safe connections in other reports counts matched connections only.",
            [
                M("matching", "Observations that match the filters", d.Total), M("included", "Rows included", d.Observations.Count), M("hybrid", "Hybrid", hybrid), M("postQuantum", "Pure post-quantum", pq),
                M("classical", "Classical", classical), M("unknown", "Unknown", d.Observations.Count - hybrid - pq - classical), M("notMatched", "Not matched to a service", d.Observations.Count(o => o.ServiceId is null)),
            ]),
            T("scannerEvidence", "Scan results", d.Capability.Definition + " Report filters do not apply to this table. Untested server addresses have no scan columns.",
                [new("endpointId", "Server address ID", 2), new("hostname", "Hostname", 1.5), new("port", "Port", 0.7), new("service", "Service", 1.3), new("system", "System", 1.3), new("capability", "Capability"), new("reason", "Reason", 3), new("source", "Source", 1.5), new("scanId", "Scan ID"),
                    new("pluginId", "Plugin"), new("resultKind", "Result", 1.2), new("state", "State"), new("observedAt", "Tested at", 1.3), new("offeredGroups", "Offered groups", 2), new("evidenceId", "Evidence ID", 2),
                    new("authentication", "Certificate or host key", 1.5), new("handshakeSignature", "Handshake signature", 1.5), new("certificateKey", "Certificate key", 1.3), new("sshHostKeys", "SSH host keys", 2), new("sshCiphers", "SSH ciphers", 2), new("sshMacs", "SSH MACs", 2)], scans),
        ];
    }

    /// <summary>How the server proves who it is, in the words of the console. It is not part of the capability column.</summary>
    private static string Proof(ServerAuthenticationDto? a) => a?.State switch { ServerAuthenticationDto.QuantumSafe => "Quantum-safe", ServerAuthenticationDto.NotQuantumSafe => "Not quantum-safe", _ => "Not known" };

    public static IReadOnlyList<ReportSection> Certificates(IReadOnlyList<CertificateDto> certificates, PublicLifetimesDto lifetimes)
    {
        var ordered = certificates.OrderBy(c => c.NotAfter is null).ThenBy(c => c.NotAfter).ThenBy(c => c.Sha256, StringComparer.Ordinal).ToList();
        return
        [
            T("certificates", "Certificates", "A certificate key or signature says nothing about the handshake that used it. Not seen in use does not mean unused.",
                [new("sha256", "SHA-256", 3), new("subject", "Subject", 1.5), new("alternativeNames", "Alternative names", 2), new("issuer", "Issuer", 1.5), new("serialNumber", "Serial number", 1.3), new("notBefore", "Not before", 1.3), new("notAfter", "Not after", 1.3), new("daysToExpiry", "Days to expiry"),
                    new("keyAlgorithm", "Key algorithm"), new("keyBits", "Key bits", 0.7), new("keyClassification", "Key class"), new("signatureAlgorithm", "Signature algorithm", 1.3), new("signatureClassification", "Signature class"), new("origin", "Origin"), new("evidenceState", "Evidence state"),
                    new("observedUses", "Observed uses"), new("binding", "Binding", 3), new("source", "Source", 1.5), new("evidenceId", "Evidence ID", 2),
                    new("authority", "Public or your own", 1.5), new("authorityBasis", "What that rests on", 3), new("renewalLimitDays", "Next one lasts at most (days)")],
                ordered.Select(c => new object?[] { c.Sha256, c.SubjectCommonName, c.SubjectAlternativeNames, c.IssuerCommonName, c.SerialNumber, c.NotBefore, c.NotAfter, c.DaysToExpiry, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SubjectKeyClassification,
                    c.SignatureAlgorithm, c.SignatureClassification, c.Origin, c.EvidenceState, c.ObservedUses, c.Binding, c.Source, c.EvidenceId, c.Issuer?.Words, c.Issuer?.Basis, c.RenewalLimitDays })),
            T("renewals", "Renewals a year by owner", $"Certificates in use from public authorities. Certificates already issued stay valid; the limit counts from the day the next one is issued. Automate renewal, with ACME or the tool you have. Source: {lifetimes.Source.Title}, {lifetimes.Source.Url}, read on {lifetimes.Source.ReadOn:yyyy-MM-dd}.",
                [new("owner", "Owner", 2), new("certificates", "Certificates"), .. lifetimes.Steps.Select(s => new ReportColumn($"atMost{s.Days}", $"At most {s.Days} days, from {s.From:yyyy-MM-dd}", 1.5))],
                (lifetimes.Owners ?? []).Select(o => new object?[] { o.Name ?? "No owner on record", o.Certificates }.Concat(o.RenewalsPerYear.Cast<object?>()).ToArray())),
            T("certificateUses", "Observed certificate uses", null,
                [new("sha256", "SHA-256", 3), new("role", "Role"), new("chainPosition", "Chain position"), new("hostname", "Hostname", 1.5), new("port", "Port", 0.7), new("evidenceState", "Evidence state"), new("method", "Method"), new("observedAt", "Observed at", 1.3), new("observationId", "Observation ID", 2)],
                ordered.SelectMany(c => c.Uses.OrderBy(u => u.ObservedAt).ThenBy(u => u.Role, StringComparer.Ordinal).ThenBy(u => u.ObservationId).ThenBy(u => u.Hostname, StringComparer.Ordinal)
                    .Select(u => new object?[] { c.Sha256, u.Role, u.ChainPosition, u.Hostname, u.Port, u.EvidenceState, u.Method, u.ObservedAt, u.ObservationId }))),
        ];
    }

    public static IReadOnlyList<ReportSection> Suppliers(IReadOnlyList<SupplierStatementDto> statements) =>
    [
        T("statements", "Supplier statements", "A supplier statement is a claim about a release. It changes no observed or tested result.",
            [new("statementId", "Statement ID", 2), new("supplier", "Supplier", 1.5), new("product", "Product", 1.5), new("release", "Release"), new("statementKind", "Statement", 1.3), new("targetRelease", "Target release"), new("committedDate", "Committed date"), new("capability", "Capability", 2),
                new("reference", "Reference", 1.5), new("followUpDate", "Follow-up date"), new("evidenceState", "Evidence state"), new("statedAt", "Stated at", 1.3), new("deployedOn", "Installed on (assets)"), new("source", "Source", 1.5), new("evidenceId", "Evidence ID", 2)],
            statements.OrderBy(s => s.Supplier, StringComparer.Ordinal).ThenBy(s => s.Product, StringComparer.Ordinal).ThenBy(s => s.Release, StringComparer.Ordinal).ThenBy(s => s.Id)
                .Select(s => new object?[] { s.Id, s.Supplier, s.Product, s.Release, s.StatementKind, s.TargetRelease, s.CommittedDate, s.Capability, s.Reference, s.FollowUpDate, s.EvidenceState, s.StatedAt, s.DeployedOn, s.Source, s.EvidenceId })),
    ];

    public static IReadOnlyList<ReportSection> Exceptions(IReadOnlyList<ExceptionDto> exceptions, IReadOnlyList<ExclusionDto> exclusions) =>
    [
        T("exceptions", "Risk exceptions", "An exception accepts a risk for a time. The underlying result is unchanged and shown beside it.",
            [new("exceptionId", "Exception"), new("findingId", "Finding"), new("status", "Status"), new("underlyingResult", "Underlying result", 1.3), new("requestedBy", "Requested by", 1.3), new("requestedAt", "Requested at", 1.3), new("justification", "Justification", 3), new("compensatingMeasures", "Compensating measures", 3),
                new("residualExposure", "Residual exposure", 3), new("approvalReference", "Approval reference", 1.3), new("decisionMaker", "Decision maker", 1.3), new("decidedAt", "Decided at", 1.3), new("reviewDate", "Review date"), new("expiresAt", "Expires at", 1.3), new("expiredAt", "Expired at", 1.3)],
            exceptions.OrderBy(e => e.PublicId, StringComparer.Ordinal).Select(e => new object?[] { e.PublicId, e.FindingPublicId, e.Status, e.UnderlyingResult, e.RequestedBy, e.RequestedAt, e.Justification, e.CompensatingMeasures, e.ResidualExposure, e.ApprovalReference, e.DecisionMaker,
                e.DecidedAt, e.ReviewDate, e.ExpiresAt, e.ExpiredAt })),
        T("scopeExclusions", "Scope exclusions", "Systems removed from the eligible population, and requests to do so. The report's status filter does not apply to this table.",
            [new("exclusionId", "Exclusion ID", 2), new("system", "System", 1.5), new("status", "Status"), new("reason", "Reason", 3), new("requestedBy", "Requested by", 1.3), new("requestedAt", "Requested at", 1.3), new("decidedBy", "Decided by", 1.3), new("decidedAt", "Decided at", 1.3),
                new("approvalReference", "Approval reference", 1.3), new("effectiveFrom", "Effective from", 1.3), new("expiresAt", "Expires at", 1.3)],
            exclusions.OrderBy(e => e.SystemName, StringComparer.Ordinal).ThenBy(e => e.RequestedAt).ThenBy(e => e.Id).Select(e => new object?[] { e.Id, e.SystemName, e.Status, e.Reason, e.RequestedBy, e.RequestedAt, e.DecidedBy, e.DecidedAt, e.ApprovalReference, e.EffectiveFrom, e.ExpiresAt })),
    ];

    public static IReadOnlyList<ReportSection> DataQuality(DataQualityData d)
    {
        var o = d.Readiness.ObservedPqKeySelection;
        return
        [
            T("unresolvedMatches", "Unresolved matches", "Connections whose machine or server address could not be identified, waiting for a reviewer. They are outside service metrics until resolved. This lists every open case, not only the report window.",
                [new("matchId", "Match ID", 2), new("observationId", "Observation ID", 2), new("aspect", "Aspect"), new("status", "Status"), new("computer", "Computer", 1.3), new("serverName", "Server name", 1.5), new("observedAt", "Observed at", 1.3), new("createdAt", "Opened at", 1.3), new("reasons", "Reasons", 4)],
                d.Matches.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => new object?[] { m.Id, m.ObservationId, m.Aspect, m.Status, m.Computer, m.ServerName, m.ObservedAt, m.CreatedAt, m.Reasons })),
            T("rejectedRows", "Rejected rows", "Rows refused in deliveries received up to the cutoff. Rejected values are never kept or shown.",
                [new("importId", "Import"), new("source", "Source", 1.3), new("receivedAt", "Received at", 1.3), new("rowLocator", "Row", 1.3), new("code", "Code", 1.3), new("field", "Field"), new("message", "Message", 4)],
                d.Rejected.Select(r => new object?[] { r.ImportId, r.Source, r.ReceivedAt, r.Row.RowLocator, r.Row.Code, r.Row.Field, r.Row.Message }), d.RejectedTotal),
            T("sourceLag", "Source lag", "A source with no freshness limit cannot be judged stale; its lag is still shown.",
                [new("source", "Source", 1.3), new("name", "Name", 2.5), new("status", "Status"), new("lastSuccessfulRunAt", "Last good run", 1.3), new("lagMinutes", "Lag (minutes)"), new("freshnessLimitMinutes", "Limit (minutes)"), new("stale", "Stale"), new("lastOutcome", "Last outcome"),
                    new("total", "Rows"), new("accepted", "Accepted"), new("rejected", "Rejected"), new("duplicate", "Duplicate"), new("unresolved", "Unresolved")],
                d.Connectors.OrderBy(c => c.Code, StringComparer.Ordinal).Select(c => new object?[] { c.Code, c.Name, c.Status, c.LastSuccessfulRunAt, c.LagMinutes, c.FreshnessLimitMinutes, c.Stale, c.LastOutcome, c.LastRunCounts?.Total, c.LastRunCounts?.Accepted, c.LastRunCounts?.Rejected,
                    c.LastRunCounts?.Duplicate, c.LastRunCounts?.Unresolved })),
            new MetricSection("counts", "Counts in the window", "Unmatched connections are counted for the report window; the tables state their own scope.",
            [
                M("unresolvedObservations", "Connections not matched to a service", d.Readiness.UnresolvedObservations), M("inScopeFlows", "Connections to known services", o.Total), M("unknownKeySelection", "Of these, method not read", o.Unknown),
                M("unconfirmedCompletion", "Of these, not confirmed as completed", d.Readiness.ConfirmedPqKeyEstablishment.Unconfirmed), M("openMatches", "Open match cases", d.Matches.Count), M("rejectedRows", "Rejected rows", d.RejectedTotal),
            ]),
        ];
    }

    public static IReadOnlyList<ReportSection> ConnectorHealth(IReadOnlyList<ConnectorHealthDto> connectors) =>
    [
        T("connectors", "Connectors", "State when the report was generated. A failed or skipped feed is never shown as an empty success.",
            [new("source", "Source", 1.3), new("name", "Name", 2.5), new("adapterKind", "Adapter", 2), new("status", "Status"), new("verification", "Verification"), new("paused", "Paused"), new("scheduleMinutes", "Schedule (minutes)"), new("nextRunAt", "Next run", 1.3),
                new("lastSuccessfulRunAt", "Last good run", 1.3), new("lastAttemptAt", "Last attempt", 1.3), new("lastOutcome", "Last outcome"), new("lastFailure", "Last failure", 1.3), new("lastRunEmpty", "Last run empty"), new("freshnessLimitMinutes", "Freshness limit (minutes)"),
                new("lagMinutes", "Lag (minutes)"), new("stale", "Stale"), new("backlog", "Backlog"), new("total", "Rows"), new("accepted", "Accepted"), new("rejected", "Rejected"), new("duplicate", "Duplicate"), new("unresolved", "Unresolved"), new("stoppedReason", "Stopped reason", 2)],
            connectors.OrderBy(c => c.Code, StringComparer.Ordinal).Select(c => new object?[] { c.Code, c.Name, c.AdapterKind, c.Status, c.Verification, c.Paused, c.ScheduleMinutes, c.NextRunAt, c.LastSuccessfulRunAt, c.LastAttemptAt, c.LastOutcome, c.LastFailure, c.LastRunEmpty,
                c.FreshnessLimitMinutes, c.LagMinutes, c.Stale, c.Backlog, c.LastRunCounts?.Total, c.LastRunCounts?.Accepted, c.LastRunCounts?.Rejected, c.LastRunCounts?.Duplicate, c.LastRunCounts?.Unresolved, c.StoppedReason })),
    ];

    // ---------- Baseline comparison (aggregate) ----------

    private sealed record SnapshotFacts(string? RegistryVersion, SortedDictionary<string, int> Policies, int Exclusions, int? Flows)
    {
        public static SnapshotFacts Read(SnapshotDto s)
        {
            var policies = new SortedDictionary<string, int>(StringComparer.Ordinal);
            string? registry = null;
            int exclusions = 0;
            if (s.Metadata is { ValueKind: JsonValueKind.Object } m)
            {
                registry = m.TryGetProperty("registryVersion", out var r) ? r.GetString() : null;
                if (m.TryGetProperty("activePolicies", out var list)) foreach (var p in list.EnumerateArray()) policies[p.GetProperty("profile").GetString()!] = p.GetProperty("version").GetInt32();
                exclusions = m.TryGetProperty("exclusions", out var e) ? e.GetArrayLength() : 0;
            }
            return new SnapshotFacts(registry, policies, exclusions, s.Summary is { ValueKind: JsonValueKind.Object } y && y.TryGetProperty("flows", out var f) ? f.GetInt32() : null);
        }
    }

    public static IReadOnlyList<ReportSection> Baseline(ComparisonData d)
    {
        var c = d.Comparison;
        var (before, after) = (SnapshotFacts.Read(d.Baseline), SnapshotFacts.Read(d.Current));
        object?[] Describe(string role, SnapshotDto s, SnapshotFacts f) => [role, s.PublicId, s.Name, s.WindowFrom, s.WindowTo, s.DataCutoff, f.Flows, f.RegistryVersion, f.Exclusions, s.ContentDigest];
        var segments = c.Segments.Select(s => (Delta: s, Service: Name(d.ServiceNames, s.ServiceId) ?? (s.ServiceId is null ? "Not matched to a service" : "Unknown service"), Segment: Name(d.SegmentNames, s.SegmentId) ?? (s.SegmentId is null ? "No path step" : "Unknown path step")))
            .OrderBy(s => s.Service, StringComparer.Ordinal).ThenBy(s => s.Segment, StringComparer.Ordinal).ThenBy(s => s.Delta.SegmentId).ToList();
        var policies = before.Policies.Keys.Union(after.Policies.Keys).Order(StringComparer.Ordinal).Select(p =>
        {
            int? x = before.Policies.TryGetValue(p, out var v) ? v : null, y = after.Policies.TryGetValue(p, out var u) ? u : null;
            return new object?[] { p, x, y, x is null ? "added" : y is null ? "removed" : x == y ? "unchanged" : "changed" };
        }).ToList();
        ReportColumn[] scope = [new("service", "Service", 1.6), new("segment", "Path step", 2)];
        return
        [
            T("snapshots", "Snapshots compared", c.Notes.Count == 0 ? "Each snapshot is frozen: later deliveries and rematching do not change it." : string.Join(" ", c.Notes),
                [new("role", "Role"), new("snapshotId", "Snapshot", 1.2), new("name", "Name", 1.5), new("windowFrom", "From", 1.5), new("windowTo", "To", 1.5), new("dataCutoff", "Data known by", 1.5), new("flows", "Connections", 1), new("registryVersion", "Method list", 1), new("exclusions", "Systems taken out", 1), new("contentDigest", "Check value", 1.6)],
                [Describe("baseline", d.Baseline, before), Describe("current", d.Current, after)]),
            T("coverageChange", "Gained and lost coverage", "Gained: connections were seen only in the current snapshot. Lost: only in the baseline.",
                [.. scope, new("change", "Change"), new("baselineFlows", "Connections in baseline", 1.2), new("currentFlows", "Connections in current", 1.2)],
                segments.Where(s => s.Delta.Coverage != "both").Select(s => new object?[] { s.Service, s.Segment, s.Delta.Coverage, s.Delta.Baseline?.Total ?? 0, s.Delta.Current?.Total ?? 0 })),
            T("policyChange", "Changed policies", (c.PolicyChanges.Count == 0 ? "The active policy versions are the same in both snapshots." : "The active policy versions differ between the snapshots.")
                    + (before.RegistryVersion == after.RegistryVersion ? "" : " The list of encryption methods also changed, so a method may be judged differently for that reason alone."),
                [new("policy", "Policy profile", 2), new("baselineVersion", "Baseline version"), new("currentVersion", "Current version"), new("change", "Change")], policies),
            new MetricSection("populationChange", "Different connections seen", "Connections found in only one snapshot. This is a change in what was seen, not in how a connection behaves.",
            [
                M("onlyInBaseline", "Only in the baseline", c.FlowsOnlyInBaseline), M("onlyInCurrent", "Only in the current snapshot", c.FlowsOnlyInCurrent), M("inBoth", "In both", c.FlowsInBoth),
            ]),
            new MetricSection("observationChange", "Connections that changed", "The same connection, seen in both snapshots, now shows something different.",
            [
                M("selectionChanged", "Uses another key exchange", c.SelectionChanged), M("completionChanged", "Completed in one, not in the other", c.CompletionChanged), M("changedFlows", "Connections changed in total", c.ChangedFlowIds.Count),
            ]),
            T("segments", "Counts by path step", "Connections in both snapshots, side by side. A difference can come from other connections being seen or from a connection that changed.",
                [.. scope, new("snapshot", "Snapshot"), new("hybrid", "Hybrid", 0.9), new("postQuantum", "Post-quantum only", 1), new("classical", "Not quantum-safe", 1), new("unknown", "Method not read", 1), new("total", "Total", 0.8), new("confirmed", "Completed", 1.1), new("confirmedPq", "Completed and quantum-safe", 1.2)],
                segments.SelectMany(s => new[] { Side("baseline", s.Delta.Baseline), Side("current", s.Delta.Current) }.Select(row => (object?[])[s.Service, s.Segment, .. row]))),
        ];

        static object?[] Side(string role, SnapshotSegmentCounts? n) => [role, n?.Hybrid ?? 0, n?.PostQuantum ?? 0, n?.Classical ?? 0, n?.Unknown ?? 0, n?.Total ?? 0, n?.Confirmed ?? 0, n?.ConfirmedPq ?? 0];
    }

    private static string? Name(IReadOnlyDictionary<Guid, string> names, Guid? id) => id is { } g ? names.GetValueOrDefault(g) : null;

    /// <summary>States which tables were cut, for the metadata of every format.</summary>
    public static IReadOnlyList<string> Truncations(IEnumerable<ReportSection> sections) =>
        [.. sections.OfType<TableSection>().Where(t => t.Total > t.Rows.Count).Select(t => Writers.ReportText.Cut(t.Title, t.Rows.Count, t.Total))];
}
