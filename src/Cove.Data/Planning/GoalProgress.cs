using System.Text.Json.Serialization;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.Data.Planning;

public static class GoalMeasure
{
    /// <summary>Server addresses that are quantum-safe: the figure on Home.</summary>
    public const string Servers = "servers";
    /// <summary>Systems without an open finding of one active rule.</summary>
    public const string Rule = "rule";
    /// <summary>Certificates in use that are quantum-safe: the figure on Home.</summary>
    public const string Certificates = "certificates";
    public static readonly IReadOnlyList<string> All = [Servers, Rule, Certificates];
}

public enum GoalState { Done, NotDone, NotKnown }

/// <summary>One thing a goal counts: a server address, a system or a certificate.</summary>
/// <param name="Stale">Not known because its last test is too old.</param>
public sealed record GoalItem(Guid Id, string Name, GoalState State, bool Stale = false);

/// <param name="Known">False when the count would read as a result and is none: nothing is known, or half of the tests are out of date.</param>
/// <param name="Cut">The list the count rests on reached its limit, so something is not in it.</param>
public sealed record GoalCountDto(int Done, int NotDone, int NotKnown, bool Known, bool Cut)
{
    public int Total => Done + NotDone + NotKnown;
    /// <summary>Every item counts as done. Never with nothing to count, and never while something was left out.</summary>
    [JsonIgnore] public bool Met => Total > 0 && Done == Total && !Cut;
}

/// <summary>
/// How a goal is counted. Every state here comes from a figure COVE already has; a goal is never a second way to judge a system.
/// What is not known counts as not done.
/// </summary>
public static class GoalProgress
{
    public static GoalCountDto Count(IReadOnlyCollection<GoalItem> items, bool cut = false)
    {
        int Of(GoalState state) => items.Count(i => i.State == state);
        var (unknown, stale) = (Of(GoalState.NotKnown), items.Count(i => i.Stale));
        return new(Of(GoalState.Done), Of(GoalState.NotDone), unknown, CapabilityCountsDto.IsKnown(items.Count, unknown, stale), cut);
    }

    /// <summary>The server addresses of these systems, or of the whole site. An address that several systems share counts for each goal that chose one of them.</summary>
    public static List<GoalItem> Servers(IEnumerable<EndpointCapabilityDto> rows, IReadOnlySet<Guid>? systems) =>
        [.. rows.Where(r => systems is null || r.SystemIds.Any(systems.Contains)).Select(r => new GoalItem(r.EndpointId, $"{r.Hostname ?? r.AssetName}:{r.Port}",
            r.Status switch { "offered" => GoalState.Done, "untested" => GoalState.NotKnown, _ => GoalState.NotDone }, r is { Status: "untested", LastTestedAt: not null }))];

    /// <summary>Both its own key and its issuer's signature have to be quantum-safe, and one classical half settles it, as on Home.</summary>
    public static GoalState Certificate(AlgorithmClass key, AlgorithmClass signature) => Certificate(AlgorithmRegistry.Verdict(key.Classification, key.Weakness is not null), AlgorithmRegistry.Verdict(signature.Classification, signature.Weakness is not null));
    /// <param name="keyVerdict">As <see cref="AlgorithmRegistry.Verdict"/> gives it.</param>
    /// <param name="signatureVerdict">The same.</param>
    public static GoalState Certificate(string keyVerdict, string signatureVerdict) =>
        keyVerdict == CryptoClass.Classical || signatureVerdict == CryptoClass.Classical ? GoalState.NotDone
            : AlgorithmRegistry.IsPqSelection(keyVerdict) && AlgorithmRegistry.IsPqSelection(signatureVerdict) ? GoalState.Done : GoalState.NotKnown;

    /// <summary>Whether the rule speaks about this path step. The same test as in <see cref="PolicyEvaluator"/>.</summary>
    public static bool Covers(PolicyRule rule, string serviceName, string? clientGroup) =>
        rule.Scope.Services?.Contains(serviceName, StringComparer.OrdinalIgnoreCase) != false
        && (rule.Scope.ClientGroups is not { } groups || (clientGroup is not null && groups.Contains(clientGroup, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// False when the rule's own scope leaves the system out: it is then not part of the count. A service that the rule names and
    /// that has no fitting path step stays in it, because the check itself calls that pending.
    /// </summary>
    public static bool Applies(PolicyRule rule, IEnumerable<string> services, int coveredSteps) =>
        coveredSteps > 0 || rule.Scope is { Services: null, ClientGroups: null } || (rule.Scope.Services is { } named && services.Any(s => named.Contains(s, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// A system without an open finding of the rule is done, but only when the rule was checked there: a finding that was never
    /// opened because nobody looked, or because the evidence was missing, is not known.
    /// </summary>
    /// <param name="steps">
    /// For each path step the rule covers: whether its finding of this very rule is closed, and the result of the newest check of the
    /// active version, null when there was none. A closed finding stands until a check reopens it, but not in place of a check.
    /// </param>
    public static GoalState Rule(bool openFinding, IReadOnlyCollection<(bool Closed, string? Result)> steps) =>
        openFinding ? GoalState.NotDone
            : steps.Count > 0 && steps.All(s => s.Result is AssessmentResult.Pass or AssessmentResult.NotApplicable || (s.Result is not null && s.Closed)) ? GoalState.Done : GoalState.NotKnown;

    /// <summary>
    /// The chosen systems that gave nothing to count, each as one item that is not known: a goal must not be met while COVE has no
    /// server address, or no certificate, of a system somebody chose.
    /// </summary>
    public static List<GoalItem> Silent(IEnumerable<GoalSystemDto> chosen, IEnumerable<Guid> heard)
    {
        var known = heard.ToHashSet();
        return [.. chosen.Where(s => s.State == "counted" && !known.Contains(s.Id)).Select(s => new GoalItem(s.Id, s.Name, GoalState.NotKnown))];
    }

    /// <summary>
    /// What still has an open finding and is no longer part of the inventory, such as a retired system. Nothing checks it any more,
    /// so the finding stays open on Findings, and it counts here for as long as it does.
    /// </summary>
    public static List<GoalItem> Elsewhere(IEnumerable<(Guid Id, string Name)> withFinding, IReadOnlySet<Guid> counted, IReadOnlySet<Guid> excluded) =>
        [.. withFinding.Where(o => !counted.Contains(o.Id) && !excluded.Contains(o.Id)).DistinctBy(o => o.Id).Select(o => new GoalItem(o.Id, o.Name, GoalState.NotDone))];

    /// <summary>Negative once the date has passed.</summary>
    public static int DaysLeft(DateOnly target, DateOnly today) => target.DayNumber - today.DayNumber;

    /// <summary>
    /// The day the whole site became quantum-safe, for a goal that is met today. Read from the daily record, and only when the
    /// record shows both the first full day and the day before it: with a gap between them COVE does not know which day it was.
    /// </summary>
    public static DateOnly? MetOn(IEnumerable<(DateOnly Day, bool Met)> record, DateOnly today)
    {
        var first = today;
        foreach (var (day, met) in record.Where(r => r.Day < today).OrderByDescending(r => r.Day))
        {
            if (!met) return day.DayNumber == first.DayNumber - 1 ? first : null;
            first = day;
        }
        return null;
    }
}
