using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Planning;

/// <summary>
/// The dated, portable plan (<c>cove.plan/1</c>). Everything is referred to by portable IDs: inventory by
/// "sourceCode:nativeKey", plan items by their keys, findings by their public IDs. No database identifier appears,
/// so a reader with only this document can rebuild a service view (see <see cref="PlanReader"/>).
/// </summary>
public sealed record PlanDocument
{
    public string Schema { get; init; } = PlanReader.SchemaId;
    public required string Site { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public required DateOnly AsOf { get; init; }
    public bool Synthetic { get; init; }
    /// <summary>What must be quantum-safe by when, and how far it was when the plan was made. A plan from before goals has none.</summary>
    public IReadOnlyList<PlanGoal> Goals { get; init; } = [];
    public IReadOnlyList<PlanService> Services { get; init; } = [];
    public IReadOnlyList<PlanObligation> Obligations { get; init; } = [];
    public IReadOnlyList<PlanMilestone> Milestones { get; init; } = [];
    public IReadOnlyList<PlanLink> Links { get; init; } = [];
    public IReadOnlyList<PlanUpgrade> Upgrades { get; init; } = [];
    public IReadOnlyList<PlanBudgetLine> Budget { get; init; } = [];
    public IReadOnlyList<PlanFinding> Findings { get; init; } = [];
    /// <summary>What suppliers promised and how much notice a change takes, for the products each service uses.</summary>
    public IReadOnlyList<PlanConstraint> Constraints { get; init; } = [];
    public IReadOnlyList<PlanChangeEntry> ChangeLog { get; init; } = [];
    /// <summary>Inputs the owners have not supplied. A plan with gaps says so.</summary>
    public IReadOnlyList<string> MissingInputs { get; init; } = [];
}

/// <param name="Scope">"Whole site", the chosen systems by name, or how many were chosen when the reader may not see names.</param>
/// <param name="Rule">The title of the rule, for the measure of one rule.</param>
/// <param name="Progress">The count in words, or why there is none.</param>
/// <param name="DaysLeft">Negative once the target date has passed. <paramref name="Due"/> says it in words.</param>
/// <param name="Notes">What the count leaves out.</param>
public sealed record PlanGoal(string Name, string Scope, string Measure, string? Rule, string Progress, int Done, int NotDone, int NotKnown, int Total, DateOnly TargetDate, int DaysLeft, string Due, string? Owner, bool Met,
    DateOnly? MetOn = null, IReadOnlyList<string>? Notes = null);
public sealed record PlanService(string Ref, string Name, string? System, string? Owner, string? EscalationContact, IReadOnlyList<PlanSegment> Segments);
public sealed record PlanSegment(string Ref, int Sequence, string Name, string? Initiator, string Target, string? Customer, string? Provider);
public sealed record PlanObligation(string Key, int Version, string Title, string Status, string? Authority, string? ContractBasis, DateOnly? EffectiveFrom, DateOnly? EffectiveTo, IReadOnlyList<PlanScope> Scope);
/// <param name="Status">pending, confirmed or notApplicable.</param>
public sealed record PlanScope(string SubjectKind, string SubjectRef, string Status);
/// <param name="Completion">Who marked the milestone done, and what the evidence says about it.</param>
/// <param name="Warnings">Dates that contradict each other.</param>
public sealed record PlanMilestone(string Key, string Title, string Track, string? ServiceRef, string? Owner, DateOnly TargetDate, DateOnly ForecastDate, DateOnly EarliestDate, int DurationDays, string Status, string? DrivenBy,
    string? Completion = null, IReadOnlyList<string>? Warnings = null);
public sealed record PlanLink(string Prerequisite, string Dependent, int LagDays);
public sealed record PlanUpgrade(string Key, string Title, string? Product, string? TargetRelease, string Status, IReadOnlyList<PlanConsumer> Consumers);
public sealed record PlanConsumer(string ServiceRef, DateTimeOffset? WindowStart, DateTimeOffset? WindowEnd);
public sealed record PlanBudgetLine(string Key, string Period, string Category, string Description, decimal? Hours, decimal? Rate, decimal Amount, string Currency, string? Milestone, string? Upgrade, string? ServiceRef, string? Basis);
public sealed record PlanFinding(string Id, string Title, string Status, string Purpose, string? ServiceRef, string? SegmentRef, DateOnly? Deadline);
/// <param name="Kind">supplierResponse or changePath.</param>
public sealed record PlanConstraint(string ServiceRef, string Kind, string Product, string? Release, string Summary, DateOnly? CommittedDate, int? LeadDays, string? Reference);
public sealed record PlanChangeEntry(DateTimeOffset At, string By, string SubjectKind, string SubjectKey, string Field, string? From, string? To, string? Reason);

/// <summary>One service as rebuilt from a plan document alone.</summary>
public sealed record PlanServiceView(string Ref, string Name, string? Owner, IReadOnlyList<PlanSegment> Path, IReadOnlyList<PlanObligation> Obligations,
    IReadOnlyList<PlanMilestone> Milestones, IReadOnlyList<PlanUpgrade> Upgrades, IReadOnlyList<PlanFinding> Findings, decimal DirectBudget, IReadOnlyList<string> UnassignedSegments);

public static class PlanReader
{
    public const string SchemaId = "cove.plan/1";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Write(PlanDocument plan) => JsonSerializer.SerializeToUtf8Bytes(plan, Json);

    public static PlanDocument Read(ReadOnlySpan<byte> json)
    {
        var plan = JsonSerializer.Deserialize<PlanDocument>(json, Json) ?? throw new FormatException("The plan document is empty.");
        if (plan.Schema != SchemaId) throw new FormatException("Only cove.plan/1 documents can be read.");
        return plan;
    }

    /// <summary>Rebuilds one service from the document: its ordered path, what applies to it and what is planned for it.</summary>
    public static PlanServiceView? ServiceView(PlanDocument plan, string serviceRefOrName)
    {
        var service = plan.Services.FirstOrDefault(s => s.Ref == serviceRefOrName) ?? plan.Services.FirstOrDefault(s => string.Equals(s.Name, serviceRefOrName, StringComparison.OrdinalIgnoreCase));
        if (service is null) return null;
        var path = service.Segments.OrderBy(s => s.Sequence).ToList();
        return new PlanServiceView(service.Ref, service.Name, service.Owner, path,
            [.. plan.Obligations.Where(o => o.Scope.Any(s => s.SubjectKind == "service" && s.SubjectRef == service.Ref)).Select(o => o with { Scope = [.. o.Scope.Where(s => s.SubjectKind == "service" && s.SubjectRef == service.Ref)] })],
            [.. plan.Milestones.Where(m => m.ServiceRef == service.Ref).OrderBy(m => m.EarliestDate).ThenBy(m => m.Key, StringComparer.Ordinal)],
            [.. plan.Upgrades.Where(u => u.Consumers.Any(c => c.ServiceRef == service.Ref))],
            [.. plan.Findings.Where(f => f.ServiceRef == service.Ref).OrderBy(f => f.Id, StringComparer.Ordinal)],
            plan.Budget.Where(b => b.ServiceRef == service.Ref).Sum(b => b.Amount),
            [.. path.Where(s => s.Customer is null || s.Provider is null).Select(s => s.Name)]);
    }
}

/// <summary>Dates a set of milestones can be reached, given what each waits for. Pure, so the same rule serves the API, the export and tests.</summary>
public static class PlanSchedule
{
    /// <param name="NotBefore">The date before which a supplier or the notice a change needs makes it impossible, when one is stated.</param>
    public sealed record Item(string Key, DateOnly ForecastDate, int DurationDays, string Status, DateOnly? CompletedOn, DateOnly? NotBefore = null);
    public sealed record Edge(string Prerequisite, string Dependent, int LagDays);
    /// <param name="DrivenBy">The prerequisite that decides the earliest date, when one does.</param>
    public sealed record Result(string Key, DateOnly EarliestDate, string? DrivenBy);

    /// <summary>
    /// A milestone is reached no earlier than its own forecast, no earlier than suppliers and notice allow, and no earlier than each prerequisite's earliest date plus the lag
    /// plus its own duration. A finished milestone counts at its completion date; a cancelled one holds nothing up.
    /// </summary>
    public static IReadOnlyDictionary<string, Result> Compute(IEnumerable<Item> items, IEnumerable<Edge> edges)
    {
        var byKey = items.ToDictionary(i => i.Key, StringComparer.Ordinal);
        var waitsFor = edges.Where(e => byKey.ContainsKey(e.Prerequisite) && byKey.ContainsKey(e.Dependent)).ToLookup(e => e.Dependent, StringComparer.Ordinal);
        var done = new Dictionary<string, Result>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        Result Visit(string key)
        {
            if (done.TryGetValue(key, out var known)) return known;
            var item = byKey[key];
            if (!visiting.Add(key)) throw new InvalidOperationException("The milestones wait for each other.");
            Result result;
            if (item.Status == "done" && item.CompletedOn is { } completed) result = new(key, completed, null);
            else
            {
                var earliest = item.NotBefore > item.ForecastDate ? item.NotBefore.Value : item.ForecastDate;
                string? driver = null;
                foreach (var edge in waitsFor[key].OrderBy(e => e.Prerequisite, StringComparer.Ordinal))
                {
                    if (byKey[edge.Prerequisite].Status == "cancelled") continue;
                    var after = Visit(edge.Prerequisite).EarliestDate.AddDays(edge.LagDays + item.DurationDays);
                    if (after > earliest) { earliest = after; driver = edge.Prerequisite; }
                }
                result = new(key, earliest, driver);
            }
            visiting.Remove(key);
            done[key] = result;
            return result;
        }
        foreach (var key in byKey.Keys.Order(StringComparer.Ordinal)) Visit(key);
        return done;
    }
}

/// <summary>Dates that contradict each other, said in plain words. Pure, so every screen and report flags the same conflicts.</summary>
public static class DateChecks
{
    /// <summary>A date inside a sentence, month first: "Mar 31, 2027".</summary>
    public static string D(DateOnly date) => date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    public static string Days(int count) => count == 1 ? "1 day" : count.ToString(CultureInfo.InvariantCulture) + " days";
    /// <summary>Adds a stated number of days without running past the end of the calendar.</summary>
    public static DateOnly Add(DateOnly date, int days) => DateOnly.FromDayNumber((int)Math.Min((long)date.DayNumber + days, DateOnly.MaxValue.DayNumber));

    /// <summary>Whether a statement about one function bears on a purpose. An unstated side cannot rule the other out.</summary>
    public static bool Concerns(string? function, string? purpose) => function is null || purpose is null || function == purpose
        || (purpose is not (CryptoFunction.ProtocolVersion or CryptoFunction.DataProtection) && (function == CryptoFunction.KeyEstablishment) == (purpose == CryptoFunction.KeyEstablishment));

    /// <summary>The purpose a schedule track serves. The other tracks answer to no single rule.</summary>
    public static string? Purpose(string track) => track switch { "keyEstablishment" => CryptoFunction.KeyEstablishment, "signature" => CryptoFunction.HandshakeAuthentication, _ => null };

    /// <param name="Deadline">The earliest deadline of a policy rule this milestone serves, when there is one.</param>
    public static IReadOnlyList<string> Milestone(DateOnly today, DateOnly target, DateOnly earliest, int durationDays, bool started, DateOnly? deadline)
    {
        var warnings = new List<string>();
        if (deadline is { } d && target > d) warnings.Add($"The target date is {Days(target.DayNumber - d.DayNumber)} after the policy deadline of {D(d)}.");
        else if (deadline is { } e && earliest > e) warnings.Add($"Expected on {D(earliest)}, {Days(earliest.DayNumber - e.DayNumber)} after the policy deadline of {D(e)}.");
        var left = target.DayNumber - today.DayNumber;
        if (left < 0) warnings.Add($"The target date passed {Days(-left)} ago.");
        else if (!started && durationDays > left) warnings.Add($"Needs {Days(durationDays)} of work, but only {Days(left)} {(left == 1 ? "is" : "are")} left.");
        return warnings;
    }

    public static IReadOnlyList<string> Finding(DateOnly today, DateOnly due, DateOnly? policyDeadline, int? leadDays, bool changeRecorded)
    {
        var warnings = new List<string>();
        if (policyDeadline is { } d && due > d) warnings.Add($"The work is due {Days(due.DayNumber - d.DayNumber)} after the policy deadline of {D(d)}.");
        var left = due.DayNumber - today.DayNumber;
        if (!changeRecorded && left >= 0 && leadDays > left) warnings.Add($"Only {Days(left)} {(left == 1 ? "is" : "are")} left, but this kind of change needs {Days(leadDays.Value)}.");
        return warnings;
    }
}
