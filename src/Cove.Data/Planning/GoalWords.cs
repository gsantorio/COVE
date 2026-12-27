using System.Globalization;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Planning;

namespace Cove.Data.Planning;

/// <summary>
/// A goal in words, for files that leave COVE. The figures are those of <see cref="GoalQueries"/>, and the words are those of the Plan
/// page (src/Cove.Web/src/lib/goals.ts), so a file and the page cannot tell two stories.
/// </summary>
public static class GoalWords
{
    private static string N(int count) => count.ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>The open goals come first, the earliest date on top, so one that is past its date leads. Then the ones that are met.</summary>
    public static IReadOnlyList<GoalDto> ByUrgency(IEnumerable<GoalDto> goals) =>
        [.. goals.OrderBy(g => g.Met).ThenBy(g => g.TargetDate).ThenBy(g => g.Name, StringComparer.Ordinal).ThenBy(g => g.Id)];

    /// <summary>"Whole site" or how many systems were chosen. It names none, so any reader of the plan may see it.</summary>
    public static string Scope(GoalDto g) => g.WholeSite ? "Whole site" : Said.Of(g.SystemCount, "chosen system");

    public static string Measure(GoalDto g) => g.Measure switch
    {
        GoalMeasure.Servers => "Every server address accepts quantum-safe key exchange",
        GoalMeasure.Certificates => "Every certificate in use is quantum-safe",
        _ => "No system has an open finding of one rule",
    };

    /// <summary>The count first, or one sentence that says why there is none. A figure nobody knows is never written as a zero.</summary>
    public static string Progress(GoalDto g)
    {
        if (g.Rule is { Active: false }) return "Not known: the rule is no longer active.";
        var p = g.Progress;
        if (p.Total == 0)
            return g.Measure switch
            {
                GoalMeasure.Servers => "No server address to count yet.",
                GoalMeasure.Certificates => "No certificate to count yet.",
                _ => "No system to count yet.",
            };
        if (!p.Known)
            return g.Measure switch
            {
                GoalMeasure.Servers => "Not known: too few server addresses have a test that is up to date.",
                GoalMeasure.Certificates => "Not known: no certificate can be judged yet.",
                _ => "Not known: the rule has no result for any system yet.",
            };
        return $"{N(p.Done)} of {N(p.Total)} " + g.Measure switch
        {
            GoalMeasure.Servers => "server addresses quantum-safe",
            GoalMeasure.Certificates => "certificates quantum-safe",
            _ => "systems without an open finding",
        };
    }

    /// <summary>"12 days left", "Due today", "12 days over" or "Met".</summary>
    public static string Due(GoalDto g) => g.Met ? "Met" : g.DaysLeft switch
    {
        0 => "Due today",
        > 0 => Said.Of(g.DaysLeft, "day") + " left",
        _ => Said.Of(-g.DaysLeft, "day") + " over",
    };

    /// <summary>What the count leaves out or cannot judge. Counts only, no names.</summary>
    public static IReadOnlyList<string> Notes(GoalDto g)
    {
        var (left, notes) = (g.LeftOut, new List<string>());
        if (g.Progress.Cut) notes.Add("Only the certificates closest to their end date are counted.");
        if (left.Removed > 0) notes.Add($"{Said.Of(left.Removed, "chosen system")} no longer in the inventory and not counted.");
        if (left.Silent > 0) notes.Add($"{Said.Of(left.Silent, "chosen system")} {Said.Verb(left.Silent, "has", "have")} no known {(g.Measure == GoalMeasure.Servers ? "server address" : "certificate")}.");
        if (left.Excluded > 0) notes.Add($"{Said.Of(left.Excluded, "system")} left out by an approved exclusion.");
        if (left.OutsideRule > 0) notes.Add($"{Said.Of(left.OutsideRule, "system")} not covered by this rule.");
        return notes;
    }

    /// <summary>One goal of the portable plan. The chosen systems are named only when the goal was read for somebody who may see them.</summary>
    public static PlanGoal ForPlan(GoalDto g) => new(g.Name, g.Systems is { Count: > 0 } named ? string.Join(", ", named.Select(s => s.Name)) : Scope(g), Measure(g), g.Rule?.Title, Progress(g),
        g.Progress.Done, g.Progress.NotDone, g.Progress.NotKnown, g.Progress.Total, g.TargetDate, g.DaysLeft, Due(g), g.OwnerName, g.Met, g.MetOn, Notes(g) is { Count: > 0 } notes ? notes : null);

    /// <summary>
    /// The change log knows a goal by its database ID, and the portable plan holds none, so it says the name. The name of a goal
    /// that was deleted is in the entry that deleted it.
    /// </summary>
    public static string LogKey(string key, IReadOnlyDictionary<string, string> names) => names.GetValueOrDefault(key) ?? (Guid.TryParse(key, out _) ? "deleted goal" : key);
}
