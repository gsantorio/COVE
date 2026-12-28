using System.Globalization;
using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Policy;

public sealed record EvaluationRequest(Guid PolicyVersionId, DateTimeOffset From, DateTimeOffset To, DateTimeOffset? AsOf = null, Guid? SnapshotId = null,
    bool Simulate = false, string Trigger = "manual", IReadOnlyCollection<Guid>? OnlySegments = null)
{
    /// <summary>The oldest scan that still speaks for a server. Null: the start of the window, like every other evidence.</summary>
    public DateTimeOffset? ScansFrom { get; init; }
    /// <summary>Leaves out the rules that only connections can answer. For new scan results, which say nothing about those.</summary>
    public bool ScanRulesOnly { get; init; }
}

/// <summary>One flow sample as the evaluator sees it, from the live as-of query or from a frozen snapshot.</summary>
public sealed record Sample(Guid FlowId, Guid? SegmentId, string? ClientGroup, string? ClientRelease, DateTimeOffset? ObservedAt,
    string? SelectedGroup, string KeyClass, string Completion, string? HandshakeSignature, bool Conflicted = false,
    string? SelectedGroupId = null, string? CipherSuite = null, string? Protocol = null, string? ProtocolVersion = null, string? CertificateSha256 = null)
{
    /// <summary>Set when this sample is a certificate and not a connection.</summary>
    public Certificate? Certificate { get; init; }
    /// <summary>Set when this sample is a scan result: the TLS versions and cipher suites the server accepted.</summary>
    public IReadOnlyList<string>? Offered { get; init; }
    /// <summary>Set when this sample is what an SSH server offers besides its key exchange methods, as a scan read it.</summary>
    public IReadOnlyList<InventoryItem>? SshLists { get; init; }
    /// <summary>Set when this sample is the test connection of a scan. Its <see cref="HandshakeSignature"/> is how the server answered.</summary>
    public bool Tested { get; init; }
    /// <summary>The certificate or scan result this sample is. Null for a connection.</summary>
    public EvidenceItem? Other { get; init; }
    /// <summary>The connections that showed this certificate.</summary>
    public IReadOnlyList<Guid> ShownBy { get; init; } = [];

    /// <summary>
    /// What this connection used for a rule's purpose, or null when the evidence does not show it. A code point the registry
    /// knows is given its name. A TLS 1.2 connection with no logged group is judged by the key exchange its cipher suite proves.
    /// </summary>
    public string? Used(PolicyRule rule)
    {
        if (rule.Purpose == CryptoFunction.HandshakeAuthentication)
            return HandshakeSignature?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true ? AlgorithmRegistry.ClassifySignature(HandshakeSignature).Identity ?? HandshakeSignature : HandshakeSignature;
        if (KeyClass == CryptoClass.Unknown) return null;
        if (SelectedGroup is not null) return SelectedGroup.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? AlgorithmRegistry.ClassifyGroup(SelectedGroup).Identity ?? SelectedGroup : SelectedGroup;
        var used = AlgorithmRegistry.ClassifyKeyExchange(null, SelectedGroupId, CipherSuite);
        // "ECDHE" does not say which curve. When the rule accepts a classical group, that could be the one, so nothing is proven.
        var curveMissing = SelectedGroupId is null && used.Family != AlgorithmRegistry.RsaTransport && !rule.Accepts(used.Identity);
        return curveMissing && rule.AcceptedAlgorithms.Any(a => !AlgorithmRegistry.IsPostQuantumKeyExchange(a)) ? null : used.Identity;
    }
}

/// <summary>
/// Evaluates each rule on each applicable service segment and records an immutable assessment naming the policy version
/// and the supporting evidence. Missing data never passes. A failure opens or updates one finding per stable key.
/// </summary>
public sealed class PolicyEvaluator(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    public async Task<List<Assessment>> EvaluateAsync(EvaluationRequest request, CancellationToken ct)
    {
        var version = await db.PolicyVersions.FirstOrDefaultAsync(v => v.Id == request.PolicyVersionId, ct) ?? throw WorkflowException.NotFound("Policy version");
        var profile = await db.PolicyProfiles.FirstAsync(p => p.Id == version.ProfileId, ct);
        if (request.To <= request.From) throw WorkflowException.Invalid("invalid_window", "The window end must be after its start.");
        if (!request.Simulate && version.Status != "active")
            throw WorkflowException.Conflict("policy_not_active", "Only the active version of a profile produces findings. Test other versions against a saved snapshot.");
        if (request.Simulate && request.SnapshotId is null)
            throw WorkflowException.Invalid("snapshot_required", "A policy version is tested against a saved snapshot.");
        var rules = PolicyRuleSet.Parse(version.RulesJson);
        var now = clock.GetUtcNow();
        var cutoff = request.AsOf ?? now;

        List<Sample> samples;
        if (request.SnapshotId is { } snapshotId)
        {
            var snapshot = await db.Snapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == snapshotId && s.Status == "ready", ct) ?? throw WorkflowException.NotFound("Snapshot");
            cutoff = snapshot.DataCutoff;
            samples = await (from s in db.SnapshotFlows.AsNoTracking()
                             where s.SnapshotId == snapshotId && s.SegmentId != null && s.ObservedAt >= request.From && s.ObservedAt < request.To
                             join r in db.FlowRevisions.AsNoTracking() on s.FlowRevisionId equals r.Id into jr
                             from r in jr.DefaultIfEmpty()
                             select new Sample(s.FlowId, s.SegmentId, s.ClientGroup, s.ClientRelease, s.ObservedAt, s.SelectedGroup, s.KeyClass, s.Completion, s.HandshakeSignature, false, r.SelectedGroupId, r.CipherSuiteName, r.Protocol, r.ProtocolVersion, r.CertificateSha256)).ToListAsync(ct);
        }
        else samples = await LiveSamplesAsync(request.From, request.To, cutoff, request.OnlySegments, ct);

        var services = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).ToListAsync(ct);
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).OrderBy(s => s.Sequence).ToListAsync(ct);
        if (request.OnlySegments is { } only) segments = [.. segments.Where(s => only.Contains(s.Id))];
        var bySegment = samples.ToLookup(s => s.SegmentId!.Value);
        // Read only when a rule asks for it: most policies are about key exchange alone.
        var frozen = request.SnapshotId is not null;
        var beyond = rules.Rules.Any(r => PolicyPurposes.UsesScans(r.Purpose));
        var evidence = beyond ? await PolicyEvidence.LoadAsync(db, segments, samples, request.From, request.ScansFrom ?? request.From, request.To, cutoff, scans: !frozen, everywhere: request.OnlySegments is null, ct) : PolicyEvidence.None;
        // A scan from before a recorded change does not say how the server stands now.
        var changes = beyond && !request.Simulate ? await db.Findings.AsNoTracking().Where(f => f.ProfileId == profile.Id && f.EvidenceFloor != null && f.EvidenceFloor < request.To).ToDictionaryAsync(f => f.Key, f => f.EvidenceFloor!.Value, ct) : [];
        var results = new List<(Assessment Assessment, PolicyRule Rule, ServiceSegment? Segment, BusinessService? Service, List<Sample> Failing, List<Sample> Rows)>();

        Assessment New(PolicyRule rule, string subjectKey, Guid? serviceId, Guid? segmentId, string? clientGroup, string result, string reason,
            IEnumerable<Guid> supporting, IEnumerable<string> gaps, int sampleCount, int failingCount, IReadOnlyList<EvidenceItem>? other = null) => new()
            {
                PolicyVersionId = version.Id,
                RuleKey = rule.Key,
                Purpose = rule.Purpose,
                ServiceId = serviceId,
                SegmentId = segmentId,
                ClientGroup = clientGroup,
                SubjectKey = subjectKey,
                Result = result,
                Reason = reason,
                SupportingJson = JsonSerializer.Serialize(supporting, Canonical.Json),
                GapsJson = JsonSerializer.Serialize(gaps, Canonical.Json),
                EvidenceJson = other is { Count: > 0 } ? JsonSerializer.Serialize(other, Canonical.Json) : null,
                SampleCount = sampleCount,
                FailingCount = failingCount,
                WindowFrom = request.From,
                WindowTo = request.To,
                DataCutoff = cutoff,
                SnapshotId = request.SnapshotId,
                Simulated = request.Simulate,
                Trigger = request.Simulate ? "simulation" : request.Trigger,
                CreatedBy = site.Actor,
                CreatedAt = now,
            };

        foreach (var rule in rules.Rules)
        {
            var other = PolicyPurposes.UsesScans(rule.Purpose);
            if (request.ScanRulesOnly && !other) continue;
            var scoped = rule.Scope.Services is null ? services : [.. services.Where(s => rule.Scope.Services.Contains(s.Name, StringComparer.OrdinalIgnoreCase))];
            if (request.OnlySegments is null)
                foreach (var missing in (rule.Scope.Services ?? []).Where(n => !services.Any(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase))))
                    results.Add((New(rule, $"{profile.Key}/{rule.Key}/{rule.Purpose}/service-name:{missing.ToLowerInvariant()}", null, null, null, AssessmentResult.ApplicabilityPending,
                        "The rule names a service that is not in this site's inventory, so whether it applies is not decided yet.", [], [], 0, 0), rule, null, null, [], []));
            foreach (var service in scoped)
            {
                var segs = segments.Where(s => s.ServiceId == service.Id).ToList();
                if (rule.Scope.ClientGroups is { } groups) segs = [.. segs.Where(s => s.InitiatorClientGroup != null && groups.Contains(s.InitiatorClientGroup, StringComparer.OrdinalIgnoreCase))];
                if (segs.Count == 0 && request.OnlySegments is null && rule.Scope.Services is not null)
                {
                    results.Add((New(rule, $"{profile.Key}/{rule.Key}/{rule.Purpose}/service:{service.Id:N}", service.Id, null, null, AssessmentResult.ApplicabilityPending,
                        "No declared path step of this service fits the rule's scope, so whether it applies is not decided yet.", [], [], 0, 0), rule, null, service, [], []));
                    continue;
                }
                foreach (var seg in segs)
                {
                    var rows = bySegment[seg.Id].ToList();
                    if (other)
                    {
                        var key = FindingKey(profile, rule, seg);
                        var standing = evidence.BySegment[seg.Id].Where(s => !changes.TryGetValue(key, out var change) || s.ObservedAt > change).ToList();
                        var signature = rule.Purpose == CryptoFunction.HandshakeAuthentication;
                        var verdict = PolicyChecks.Judge(rule, rows, standing, request.To, frozen, seg.TargetProtocol);
                        // An import that brought nothing about this rule is no news, and must not replace the last answer with "not known".
                        // New connections are news for a rule about their signature, also when none shows it.
                        if (request.Trigger == "import" && (request.ScanRulesOnly || !signature) && verdict.Result is AssessmentResult.InsufficientEvidence or AssessmentResult.NotApplicable && !standing.Concat(rows).Any(s => PolicyChecks.Of(rule, s).Meets is not null)) continue;
                        results.Add((New(rule, key, service.Id, seg.Id, seg.InitiatorClientGroup, verdict.Result, verdict.Reason, verdict.Supporting, verdict.Gaps, verdict.Count, verdict.Failing.Count, verdict.Evidence), rule, seg, service, verdict.Failing, rows));
                        continue;
                    }
                    var (result, reason, supporting, gaps, failing) = Judge(rule, rows, request.To);
                    results.Add((New(rule, FindingKey(profile, rule, seg), service.Id, seg.Id, seg.InitiatorClientGroup, result, reason, supporting, gaps, rows.Count, failing.Count), rule, seg, service, failing, rows));
                }
            }
        }

        // A server that no declared service path reaches has nobody to give a finding to. What its certificate shows is still said.
        if (request.OnlySegments is null)
            foreach (var rule in rules.Rules.Where(r => PolicyPurposes.IsCertificate(r.Purpose) && r.Scope is { Services: null, ClientGroups: null }))
                if (evidence.Unlinked is { Count: > 0 } unlinked)
                {
                    var broken = unlinked.Select(s => (Sample: s, Check: PolicyChecks.Of(rule, s))).Where(x => x.Check.Meets == false).ToList();
                    results.Add((New(rule, $"{profile.Key}/{rule.Key}/{rule.Purpose}/certificates-without-service", null, null, null, AssessmentResult.ApplicabilityPending,
                        $"{Said.Of(unlinked.Count, "certificate")} {Said.Verb(unlinked.Count, "was", "were")} seen on servers that belong to no declared service path, so no finding is opened for {Said.Verb(unlinked.Count, "it", "them")}. "
                        + (broken.Count == 0 ? "None is known to break the rule." : $"{broken.Count} of {unlinked.Count} {Said.Verb(broken.Count, "does", "do")} not meet the rule: {PolicyChecks.Listed(broken.Select(b => b.Check.Shown!))}."),
                        [], ["Add the service and its path to the inventory to have these certificates checked."], unlinked.Count, broken.Count, [.. (broken.Count > 0 ? broken.Select(b => b.Sample) : unlinked).Select(s => s.Other!).Take(50)]), rule, null, null, [], []));
                }

        foreach (var (assessment, rule, _, _, _, _) in results) assessment.Reason = WithDeadline(rule, assessment.Result, assessment.Reason, cutoff);
        db.Assessments.AddRange(results.Select(r => r.Assessment));
        if (!request.Simulate)
            foreach (var r in results.Where(r => r.Segment is not null))
                await ApplyToFindingAsync(profile, r.Rule, r.Service!, r.Segment!, r.Assessment, r.Failing, r.Rows, now, ct);
        await SaveAsync(ct);
        return [.. results.Select(r => r.Assessment)];
    }

    /// <summary>
    /// A run can take minutes, and a reader of events may have passed the time it began. So its lines carry the time they are written, taken
    /// under a lock that a reader waits for. In an import, the time and the lock are those of the import.
    /// </summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) { await db.SaveChangesAsync(ct); return; }
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.LockFindingsAsync(site.SiteId, TimeSpan.FromMinutes(5), "Another policy run is still being saved.", ct);
            var at = clock.GetUtcNow();
            foreach (var added in db.ChangeTracker.Entries<FindingEvent>().Where(e => e.State == EntityState.Added)) added.Entity.At = at;
            await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
            await tx.CommitAsync(ct);
        });
        db.ChangeTracker.AcceptAllChanges();
    }

    /// <summary>Stable finding key: profile, logical rule, cryptographic purpose and service segment (which carries the client group).</summary>
    public static string FindingKey(PolicyProfile profile, PolicyRule rule, ServiceSegment segment) =>
        $"{profile.Key}/{rule.Family}/{rule.Key}/{rule.Purpose}/segment:{segment.Id:N}";

    private Task<List<Sample>> LiveSamplesAsync(DateTimeOffset from, DateTimeOffset to, DateTimeOffset cutoff, IReadOnlyCollection<Guid>? only, CancellationToken ct) =>
        (from f in only is null ? db.Flows : db.Flows.Where(f => only.Contains(f.SegmentId!.Value))
         where f.FirstIngestedAt <= cutoff && f.SegmentId != null
         from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= cutoff).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
             // A name lookup or plain HTTP has no key exchange for a rule to judge.
         where r.ObservedAt >= @from && r.ObservedAt < to && (r.Protocol == null || !Protection.Plain.Contains(r.Protocol))
         join a in db.Assets on f.ClientAssetId equals a.Id into ja
         from a in ja.DefaultIfEmpty()
         select new Sample(f.Id, f.SegmentId, a.ClientGroup, f.ClientRelease, r.ObservedAt, r.SelectedGroup, r.Classification, r.HandshakeCompletion, r.HandshakeSignature,
             db.SourceRecordRevisions.Any(x => x.SourceInstanceId == f.SourceInstanceId && x.SourceEpoch == f.SourceEpoch && x.RecordKind == "flow" && x.NativeKey == f.NativeKey && x.AmbiguousContent && x.IngestedAt <= cutoff), r.SelectedGroupId, r.CipherSuiteName, r.Protocol, r.ProtocolVersion, r.CertificateSha256)).ToListAsync(ct);

    public const string DeadlineNotProven = "Deadline passed, not proven";

    /// <summary>
    /// A deadline that has passed while the evidence says neither yes nor no is said out loud: it is not a failure, and it is
    /// not silence either. The date is judged at the data cutoff, so checking an old snapshot gives the answer of that day.
    /// </summary>
    public static string WithDeadline(PolicyRule rule, string result, string reason, DateTimeOffset cutoff) =>
        rule.Deadline is { } deadline && deadline < DateOnly.FromDateTime(cutoff.UtcDateTime) && result is AssessmentResult.InsufficientEvidence or AssessmentResult.ConflictingEvidence or AssessmentResult.ApplicabilityPending
            ? $"{DeadlineNotProven}. The rule had to be met by {deadline:yyyy-MM-dd}. {reason}" : reason;

    internal static string TooFew(PolicyRule rule, int seen, string noun) =>
        $"The rule needs {Said.Of(rule.MinimumSamples, noun)} that {Said.Verb(rule.MinimumSamples, "meets", "meet")} it, and there {Said.Verb(seen, "is", "are")} {(seen == 0 ? "none" : seen.ToString(CultureInfo.InvariantCulture))}. Missing evidence is not a pass.";

    /// <summary>The decision table for one rule on one segment. Pure, so it can be tested without a database.</summary>
    public static (string Result, string Reason, List<Guid> Supporting, List<string> Gaps, List<Sample> Failing) Judge(PolicyRule rule, IReadOnlyList<Sample> rows, DateTimeOffset windowEnd)
    {
        var gaps = new List<string>();
        var authentication = rule.Purpose == CryptoFunction.HandshakeAuthentication;
        string? Value(Sample s) => s.Used(rule);
        bool Counts(Sample s) => rule.RequiredCompletion == "any" || s.Completion == HandshakeCompletion.EndpointConfirmed;
        var freshFrom = rule.FreshnessHours is { } hours ? windowEnd.AddHours(-hours) : DateTimeOffset.MinValue;

        // A flow whose source sent two different contents under one revision cannot support either outcome until a reviewer resolves it.
        var conflicted = rows.Where(s => s.Conflicted).ToList();
        var evidenced = rows.Where(s => !s.Conflicted && Value(s) is not null).ToList();
        // A selection the rule does not accept is a failure whether or not the handshake was confirmed; only a failed handshake is left out.
        var failing = evidenced.Where(s => !rule.Accepts(Value(s)) && s.Completion != HandshakeCompletion.Failed).ToList();
        var accepted = evidenced.Where(s => rule.Accepts(Value(s)) && Counts(s)).ToList();
        var fresh = accepted.Where(s => s.ObservedAt >= freshFrom).ToList();
        var unknown = rows.Count - evidenced.Count - conflicted.Count;
        if (conflicted.Count > 0) gaps.Add($"{Said.Of(conflicted.Count, "connection")} arrived twice with different content and {Said.Verb(conflicted.Count, "waits", "wait")} for review.");
        var unconfirmed = evidenced.Count(s => rule.Accepts(Value(s)) && !Counts(s));
        var what = authentication ? "handshake signature" : "key exchange method";
        if (unknown > 0) gaps.Add(authentication
            ? $"{Said.Of(unknown, "connection")} {Said.Verb(unknown, "does", "do")} not show the handshake signature (encrypted or not reported)."
            : $"{Said.Of(unknown, "connection")} {Said.Verb(unknown, "shows", "show")} no known key exchange method.");
        if (evidenced.Count(s => !rule.Accepts(Value(s))) - failing.Count is > 0 and var broken) gaps.Add(Said.LeftOut(broken));
        if (unconfirmed > 0) gaps.Add($"{Said.Of(unconfirmed, "connection")} {Said.Verb(unconfirmed, "uses an accepted method but is not confirmed as completed, so it does", "use an accepted method but are not confirmed as completed, so they do")} not count toward a pass.");
        if (accepted.Count - fresh.Count is > 0 and var old) gaps.Add($"{Said.Of(old, "accepted connection")} {Said.Verb(old, "is", "are")} older than the rule's freshness limit.");

        if (failing.Count > 0)
        {
            var names = string.Join(", ", failing.Select(Value).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal));
            return (AssessmentResult.Fail, $"{Said.Seen(failing.Count, rows.Count, "connection", "uses", "use")} a {what} the rule does not accept ({names}).",
                [.. failing.Select(s => s.FlowId)], gaps, failing);
        }
        if (rows.Count == 0)
            return (AssessmentResult.InsufficientEvidence, "No connection was seen on this path step in the window.", [], gaps, failing);
        if (conflicted.Count > 0)
            return (AssessmentResult.ConflictingEvidence, $"{Said.Seen(conflicted.Count, rows.Count, "connection", "arrived", "arrived")} twice with different content. Neither version is used until the conflict is reviewed, so the rule can be neither passed nor failed.",
                [.. conflicted.Select(s => s.FlowId)], gaps, failing);
        if (fresh.Count >= rule.MinimumSamples)
            return (AssessmentResult.Pass, $"{Said.Of(fresh.Count, "accepted connection")} {Said.Verb(fresh.Count, "meets", "meet")} the rule (at least {rule.MinimumSamples} required) and no connection contradicts it.",
                [.. fresh.Select(s => s.FlowId)], gaps, failing);
        var reason = evidenced.Count == 0
            ? (authentication ? "The handshake signature was not visible in any connection, so authentication cannot be judged." : "No connection shows a known key exchange method.")
            : TooFew(rule, fresh.Count, "connection");
        return (AssessmentResult.InsufficientEvidence, reason, [.. fresh.Select(s => s.FlowId)], gaps, failing);
    }

    private async Task ApplyToFindingAsync(PolicyProfile profile, PolicyRule rule, BusinessService service, ServiceSegment segment, Assessment assessment,
        List<Sample> failing, List<Sample> rows, DateTimeOffset now, CancellationToken ct)
    {
        var finding = db.Findings.Local.FirstOrDefault(f => f.Key == assessment.SubjectKey) ?? await db.Findings.FirstOrDefaultAsync(f => f.Key == assessment.SubjectKey, ct);
        var newestFailure = failing.Count == 0 ? (DateTimeOffset?)null : failing.Max(s => s.ObservedAt);
        if (finding is null)
        {
            // Only a failure is actionable. Insufficient or pending results stay visible as evidence gaps on the assessment.
            if (assessment.Result != AssessmentResult.Fail) return;
            finding = new Finding
            {
                Key = assessment.SubjectKey,
                ProfileId = profile.Id,
                RuleKey = rule.Key,
                PolicyFamily = rule.Family,
                Purpose = rule.Purpose,
                ServiceId = service.Id,
                SegmentId = segment.Id,
                ClientGroup = segment.InitiatorClientGroup,
                Title = $"{rule.Title} — {service.Name}, {segment.Name}",
                Status = FindingStatus.Open,
                CurrentResult = assessment.Result,
                CurrentAssessmentId = assessment.Id,
                FirstDetectedAt = now,
                LastAssessedAt = now,
                LastFailureObservedAt = newestFailure,
                NextActionJson = NextAction(rule, service, segment, failing, rows),
            };
            db.Findings.Add(finding);
            assessment.FindingId = finding.Id;
            db.FindingEvents.Add(Event(finding, now, "detected", null, FindingStatus.Open, assessment.Reason, assessment, new { flows = PolicyChecks.FlowsOf(failing) }));
            return;
        }

        assessment.FindingId = finding.Id;
        if (finding.Status == FindingStatus.VerifiedClosed)
        {
            // After closure only evidence observed after the recorded change can reopen the case, and only a confirmed one.
            var floor = finding.EvidenceFloor ?? finding.ClosedAt ?? now;
            var regressions = failing.Where(s => s.ObservedAt > floor && PolicyChecks.Counts(rule, s)).ToList();
            if (regressions.Count == 0) return;
            finding.Status = FindingStatus.Open;
            finding.ReopenCount++;
            finding.ClosedAt = null;
            finding.CurrentResult = assessment.Result;
            finding.CurrentAssessmentId = assessment.Id;
            finding.LastAssessedAt = now;
            finding.LastFailureObservedAt = regressions.Max(s => s.ObservedAt);
            finding.NextActionJson = NextAction(rule, service, segment, regressions, rows);
            db.FindingEvents.Add(Event(finding, now, "reopened", FindingStatus.VerifiedClosed, FindingStatus.Open,
                PolicyPurposes.IsBeyondHandshake(rule.Purpose) || regressions.Exists(s => s.Other is not null) ? $"Regression after the recorded change. {assessment.Reason}"
                    : $"Regression: {Said.Of(regressions.Count, "connection")} after the recorded change, confirmed as completed, {Said.Verb(regressions.Count, "uses", "use")} a method the rule does not accept.", assessment,
                new { flows = PolicyChecks.FlowsOf(regressions), evidenceFloor = floor }));
            // The same corrective work is reopened; no second item is created.
            var link = await db.WorkItemFindings.FirstOrDefaultAsync(l => l.FindingId == finding.Id && l.Active, ct);
            if (link is not null && await db.WorkItems.FirstOrDefaultAsync(w => w.Id == link.WorkItemId, ct) is { Status: FindingStatus.VerifiedClosed } item)
            {
                db.WorkItemEvents.Add(new WorkItemEvent { WorkItemId = item.Id, At = now, Actor = site.Actor, Action = "reopened", FromStatus = item.Status, ToStatus = FindingStatus.Open, Note = "A verified regression reopened " + finding.PublicId + "." });
                item.Status = FindingStatus.Open;
                item.VerifiedBy = null;
                item.VerifiedAt = null;
                item.UpdatedAt = now;
            }
            return;
        }

        // Checking a window that ended before the recorded change again is history: only evidence after the change says how things stand now.
        if (finding.EvidenceFloor is { } change && assessment.WindowTo <= change) return;

        var changed = finding.CurrentResult != assessment.Result;
        var previous = finding.CurrentResult;
        finding.CurrentResult = assessment.Result;
        finding.CurrentAssessmentId = assessment.Id;
        finding.LastAssessedAt = now;
        // The last known failure is kept when later evidence is missing or has expired.
        if (newestFailure is not null && (finding.LastFailureObservedAt is null || newestFailure > finding.LastFailureObservedAt))
        {
            finding.LastFailureObservedAt = newestFailure;
            finding.NextActionJson = NextAction(rule, service, segment, failing, rows);
            changed = true;
        }
        if (changed)
            db.FindingEvents.Add(Event(finding, now, "assessed", finding.Status, finding.Status,
                previous == assessment.Result ? assessment.Reason : $"Result changed from {previous} to {assessment.Result}. {assessment.Reason}", assessment, new { flows = PolicyChecks.FlowsOf(failing) }));
    }

    private FindingEvent Event(Finding finding, DateTimeOffset at, string kind, string? from, string? to, string note, Assessment? assessment, object? details) => new()
    {
        FindingId = finding.Id,
        At = at,
        Actor = site.Actor,
        Kind = kind,
        FromStatus = from,
        ToStatus = to,
        Note = note.Length > 2000 ? note[..2000] : note,
        KnownAsOf = assessment?.DataCutoff,
        DetailsJson = JsonSerializer.Serialize(new { assessmentId = assessment?.Id, windowFrom = assessment?.WindowFrom, windowTo = assessment?.WindowTo, details }, Canonical.Json),
    };

    /// <summary>A practical next step. It names what to compare; it does not assert a root cause from a disagreement.</summary>
    private static string NextAction(PolicyRule rule, BusinessService service, ServiceSegment segment, List<Sample> failing, List<Sample> rows)
    {
        // A test connection has no client behind it, so nothing is left to compare: the answer is the server's own.
        if (PolicyPurposes.IsBeyondHandshake(rule.Purpose) || failing.Exists(s => s.Tested)) return NextStep(rule, service, segment, failing);
        var affected = failing.Select(s => s.ClientRelease ?? "unknown release").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var knownGood = rows.Where(s => rule.Accepts(s.Used(rule)))
            .Select(s => s.ClientRelease ?? "unknown release").Distinct(StringComparer.Ordinal).Except(affected).Order(StringComparer.Ordinal).ToList();
        var action = rule.Purpose == CryptoFunction.KeyEstablishment
            ? "Compare the affected client's supported groups, middleware route and release against a known-good client, then collect a new representative sample."
            : "Compare the certificate chain and signature configuration of the affected server against a known-good one, then collect a new representative sample.";
        return JsonSerializer.Serialize(new
        {
            action,
            rationale = $"{Said.Of(failing.Count, "connection")} on '{segment.Name}' of {service.Name} {Said.Verb(failing.Count, "uses", "use")} a method this rule does not accept. That shows what was used, not why.",
            impactedVersions = affected,
            knownGoodVersions = knownGood,
            changeOwner = "Owner of the affected client release or of the service, as recorded in inventory.",
            validation = $"After the change, at least {Said.Of(rule.MinimumSamples, "new connection")} from the same client group on the same path must use an accepted method" + (rule.RequiredCompletion == "any" ? "" : " and be confirmed as completed") + ", with none contradicting.",
            rollback = "If completed handshakes drop or failures appear after the change, restore the previous configuration and record what happened.",
        }, Canonical.Json);
    }

    /// <summary>The next step for what the server decides, whichever client connects: its certificate, signature, TLS versions, ciphers and SSH lists.</summary>
    private static string NextStep(PolicyRule rule, BusinessService service, ServiceSegment segment, List<Sample> failing)
    {
        var certificate = PolicyPurposes.IsCertificate(rule.Purpose);
        var newScan = PolicyPurposes.IsSsh(rule.Purpose);
        return JsonSerializer.Serialize(new
        {
            action = rule.Purpose switch
            {
                CryptoFunction.CertificateSubjectKey => "Plan a replacement certificate whose key and end date meet the rule. Check first that every client of this server can use it.",
                CryptoFunction.IssuerSignature => "Ask the authority that issues this certificate when it can sign with an algorithm the rule accepts, then plan the replacement.",
                CryptoFunction.ProtocolVersion => "Turn off the TLS versions the rule does not allow in the server's settings. Find the clients that still use them first, because they will stop connecting.",
                CryptoFunction.HandshakeAuthentication => "Plan a certificate with a key the rule accepts: a server signs with the key of its certificate. Check first that every client of this server can use it.",
                CryptoFunction.SshHostKeys => "Give the SSH server a host key the rule accepts and take the others out of its settings. Every client that knows the old key has to accept the new one first.",
                CryptoFunction.SshCiphers => "Take the ciphers the rule does not accept out of the SSH server's settings. Check first that every program that logs in supports one that stays.",
                CryptoFunction.SshMacs => "Take the MACs the rule does not accept out of the SSH server's settings. Check first that every program that logs in supports one that stays.",
                _ => "Take the ciphers the rule does not allow out of the server's settings. Find the clients that still use them first, because they will stop connecting.",
            },
            rationale = $"Evidence on '{segment.Name}' of {service.Name} does not meet this rule: {PolicyChecks.Listed(failing.Select(f => PolicyChecks.Of(rule, f).Shown ?? "not shown"))}.",
            impactedVersions = failing.Where(s => s.Other is null).Select(s => s.ClientRelease ?? "unknown release").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            knownGoodVersions = Array.Empty<string>(),
            changeOwner = "Owner of the server or of the service, as recorded in inventory.",
            validation = certificate ? "After the change, a connection or a new network scan must show a certificate on this server that meets the rule."
                : newScan ? "After the change, a new scan must show that the SSH server offers only what the rule accepts."
                : rule.Purpose == CryptoFunction.HandshakeAuthentication ? "After the change, a new scan or a connection must show that the server signs with a method the rule accepts."
                : $"After the change, at least {Said.Of(rule.MinimumSamples, "fresh connection")} must meet the rule, and no scan may show that the server still accepts what the rule does not allow.",
            rollback = "If clients can no longer connect after the change, restore the previous configuration and record what was seen.",
        }, Canonical.Json);
    }

    /// <summary>
    /// Checks certificates, signatures, TLS versions, ciphers and SSH lists again for the segments whose servers a scan or a certificate source has just
    /// described. The newest look at each server counts, whenever it was.
    /// </summary>
    public async Task OnScansChangedAsync(Guid importRunId, CancellationToken ct)
    {
        var versions = (await db.PolicyVersions.AsNoTracking().Where(v => v.Status == "active").ToListAsync(ct))
            .Where(v => PolicyRuleSet.Parse(v.RulesJson).Rules.Any(r => PolicyPurposes.UsesScans(r.Purpose))).ToList();
        if (versions.Count == 0) return;
        var revisions = db.SourceRecordRevisions.AsNoTracking().Where(r => r.ImportRunId == importRunId);
        var results = await (from r in revisions join s in db.ScanResults.AsNoTracking() on r.Id equals s.CurrentRevisionId where s.EndpointId != null && s.ObservedAt != null select new { EndpointId = s.EndpointId!.Value, s.TargetHostname, s.TargetAddress, s.Port, At = s.ObservedAt!.Value }).ToListAsync(ct);
        var uses = await (from r in revisions join u in db.CertificateUses.AsNoTracking() on r.Id equals u.SourceRevisionId where u.ObservedAt != null select new { u.FlowId, u.Hostname, u.Port, At = u.ObservedAt!.Value }).ToListAsync(ct);
        if (results.Count + uses.Count == 0) return;
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct);
        var names = (await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null && e.Hostname != null).ToListAsync(ct)).ToDictionary(e => e.Id, e => PolicyEvidence.Address(e.Hostname!, e.Port));
        var flowIds = uses.Select(u => u.FlowId).OfType<Guid>().Distinct().ToList();
        var flows = await db.Flows.AsNoTracking().Where(f => flowIds.Contains(f.Id) && f.SegmentId != null).ToDictionaryAsync(f => f.Id, f => f.SegmentId!.Value, ct);
        var scanned = results.Where(r => r.Port != null).SelectMany(r => new[] { r.TargetHostname, r.TargetAddress }.OfType<string>().Select(h => (Address: PolicyEvidence.Address(h, r.Port!.Value), r.EndpointId))).ToLookup(x => x.Address, x => x.EndpointId);

        var touched = new List<(Guid Segment, DateTimeOffset At)>();
        foreach (var r in results) touched.AddRange(segments.Where(s => s.TargetEndpointId == r.EndpointId).Select(s => (s.Id, r.At)));
        foreach (var u in uses)
        {
            if (u.FlowId is { } flow && flows.TryGetValue(flow, out var on)) touched.Add((on, u.At));
            if (u is not { Hostname: { } host, Port: { } port }) continue;
            var address = PolicyEvidence.Address(host, port);
            touched.AddRange(segments.Where(s => (s.TargetHostname is { } h && PolicyEvidence.Address(h, s.TargetPort) == address)
                || (s.TargetEndpointId is { } e && (names.GetValueOrDefault(e) == address || scanned[address].Contains(e)))).Select(s => (s.Id, u.At)));
        }
        await EvaluateImportAsync(versions, touched.GroupBy(t => t.Segment).Select(g => (g.Key,
            new DateTimeOffset(g.Min(t => t.At).UtcDateTime.Date, TimeSpan.Zero), new DateTimeOffset(g.Max(t => t.At).UtcDateTime.Date.AddDays(1), TimeSpan.Zero))), scanRulesOnly: true, ct);
    }

    /// <summary>How many path steps are read together: few enough to hold in memory, enough that an import does not read once per step.</summary>
    private const int Together = 50;

    /// <summary>Checks the path steps an import touched. Steps whose new evidence covers the same days are read together.</summary>
    private async Task EvaluateImportAsync(IReadOnlyList<PolicyVersion> versions, IEnumerable<(Guid Segment, DateTimeOffset From, DateTimeOffset To)> touched, bool scanRulesOnly, CancellationToken ct)
    {
        foreach (var window in touched.GroupBy(t => (t.From, t.To)))
            foreach (var segments in window.Select(t => t.Segment).Chunk(Together))
                foreach (var version in versions)
                    await EvaluateAsync(new EvaluationRequest(version.Id, window.Key.From, window.Key.To, Trigger: "import", OnlySegments: segments) { ScansFrom = DateTimeOffset.MinValue, ScanRulesOnly = scanRulesOnly }, ct);
    }

    /// <summary>
    /// Re-evaluates active policies for the segments new evidence touched. A record observed before a closed finding's
    /// recorded change is noted as late evidence and cannot reopen it.
    /// </summary>
    public async Task OnFlowsChangedAsync(IReadOnlyCollection<Guid> flowIds, CancellationToken ct)
    {
        if (flowIds.Count == 0) return;
        var versions = await db.PolicyVersions.AsNoTracking().Where(v => v.Status == "active").ToListAsync(ct);
        if (versions.Count == 0) return;
        var touched = await db.Flows.AsNoTracking().Where(f => flowIds.Contains(f.Id) && f.SegmentId != null && f.ObservedAt != null)
            .Select(f => new { f.Id, SegmentId = f.SegmentId!.Value, ObservedAt = f.ObservedAt!.Value }).ToListAsync(ct);
        if (touched.Count == 0) return;
        var now = clock.GetUtcNow();
        var segmentIds = touched.Select(t => t.SegmentId).Distinct().ToList();
        var closed = await db.Findings.Where(f => f.SegmentId != null && segmentIds.Contains(f.SegmentId.Value) && f.Status == FindingStatus.VerifiedClosed).ToListAsync(ct);

        var due = new List<(Guid, DateTimeOffset, DateTimeOffset)>();
        foreach (var group in touched.GroupBy(t => t.SegmentId))
        {
            var floor = closed.Where(f => f.SegmentId == group.Key).Select(f => f.EvidenceFloor).Where(f => f != null).Max();
            var late = floor is null ? [] : group.Where(t => t.ObservedAt <= floor).ToList();
            foreach (var finding in closed.Where(f => f.SegmentId == group.Key && late.Count > 0))
            {
                var known = await db.FindingEvents.AsNoTracking().Where(e => e.FindingId == finding.Id && e.Kind == "lateEvidence").Select(e => e.DetailsJson).ToListAsync(ct);
                var fresh = late.Where(l => !known.Any(k => k != null && k.Contains(l.Id.ToString(), StringComparison.Ordinal))).ToList();
                if (fresh.Count == 0) continue;
                db.FindingEvents.Add(new FindingEvent
                {
                    FindingId = finding.Id,
                    At = now,
                    Actor = site.Actor,
                    Kind = "lateEvidence",
                    FromStatus = finding.Status,
                    ToStatus = finding.Status,
                    KnownAsOf = now,
                    Note = $"{Said.Of(fresh.Count, "record")} observed before the recorded change arrived late. {Said.Verb(fresh.Count, "It belongs to the earlier baseline and does", "They belong to the earlier baseline and do")} not reopen this finding.",
                    DetailsJson = JsonSerializer.Serialize(new { flows = fresh.Select(f => f.Id), evidenceFloor = floor }, Canonical.Json),
                });
            }
            var current = floor is null ? group.ToList() : [.. group.Where(t => t.ObservedAt > floor)];
            if (current.Count == 0) continue;
            // Whole UTC days around the new evidence, never reaching back past a recorded change.
            var from = new DateTimeOffset(current.Min(t => t.ObservedAt).UtcDateTime.Date, TimeSpan.Zero);
            if (floor is not null && from < floor) from = floor.Value;
            var to = new DateTimeOffset(current.Max(t => t.ObservedAt).UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
            due.Add((group.Key, from, to));
        }
        await db.SaveChangesAsync(ct);
        await EvaluateImportAsync(versions, due, scanRulesOnly: false, ct);
    }
}
