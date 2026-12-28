using System.Globalization;
using Cove.Connectors.Readiness;
using Cove.Data.Planning;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Planning;
using Cove.Domain.Vocabulary;

namespace Cove.Reporting;

/// <summary>
/// The first page of the executive report, for a reader with one minute. It words figures the query layer returned, and
/// says "Not known" with the reason where there is none. An unknown is never written as a zero.
/// </summary>
public static class ExecutiveFrontPage
{
    private const int MaxRisks = 3;
    private static readonly string[] Rank = ["Largest gap", "Second", "Third"];
    private const int CertificateLimit = 2000;
    private const string NotKnown = "Not known";

    // One date per kind of work: the plan never folds them into a single finish date.
    private static readonly (string Track, string Name)[] Tracks =
        [("keyEstablishment", "Key exchange"), ("signature", "Signatures"), ("tls", "TLS upgrades"), ("serviceClosure", "Closing finished services"), ("other", "Other work")];

    public static FrontPageSection Build(ExecutiveData d)
    {
        var k = d.Capability;
        var known = k.Offered + k.Negative + k.Conflicting;
        var headline = k.Total == 0 ? "Not known: no server addresses found yet"
            : known == 0 ? $"Not known: {(k.Total == 1 ? "the only server address has no" : FormattableString.Invariant($"none of the {k.Total} server addresses has a"))} current test"
            : FormattableString.Invariant($"{k.Offered} of {k.Total} server {(k.Total == 1 ? "address accepts" : "addresses accept")} quantum-safe key exchange");
        var risks = Risks(d.Exposure);
        return new FrontPageSection("frontPage", "At a glance", null, headline,
            Change(d) + "Quantum-safe means built to resist quantum computers. Key exchange is how two computers agree on a secret key. This figure is about key exchange only, not about certificates. " + Classical(k),
            [new("Accept it", k.Offered), new("Do not accept it", k.Negative), new("Tests disagree", k.Conflicting), new("No current test", k.Untested)],
            [Certificates(d.Certificates), Connections(d.Readiness.ObservedPqKeySelection), risks with { Details = [.. risks.Details, Threat(d.ThreatDate, d.Threat)] }, Cost(d.Budget, d.PlanDate), Finish(d.Schedule)],
            Unknowns(d),
            ["These figures cover only what is connected to COVE. What no data source reports is not in them.", Origin(d)]);
    }

    /// <summary>How many of the servers that accept it also accept classical key exchange. Without a test that says so, the warning in general.</summary>
    private static string Classical(CapabilityDto k)
    {
        int Count(string state) => k.Endpoints.Count(e => e is { Status: "offered", Classical: { } c } && c.State == state);
        var (also, required) = (Count(ClassicalState.AlsoClassical), Count(ClassicalState.Required));
        return also + required == 0 ? "A server that accepts it can still talk to some clients without it."
            : FormattableString.Invariant($"Of the {k.Offered} that accept it, {also} still accept classical key exchange too, {required} require quantum-safe, and for {k.Offered - also - required} it is not known.");
    }

    /// <summary>What the figure was at the start of the report's window, when COVE has a record of an earlier day in it.</summary>
    private static string Change(ExecutiveData d)
    {
        static bool Known(CapabilityCountsDto c) => CapabilityCountsDto.IsKnown(c.Total, c.Untested, c.Stale);
        var k = d.Capability;
        if (k.Total == k.Untested || d.ServerDays.Count < 2 || d.ServerDays.SkipLast(1).FirstOrDefault(x => Known(x.All)) is not { } first) return "";
        var before = first.All;
        return before.Offered == k.Offered && before.Total == k.Total ? $"The figure was the same on {Day(first.Day)}. "
            : FormattableString.Invariant($"The figure was {before.Offered} of {before.Total} on {Day(first.Day)}. ");
    }

    private static FrontPageItem Certificates(IReadOnlyList<CertificateDto> held)
    {
        const string label = "Quantum-safe certificates";
        // One that a newer certificate has replaced is no longer on a server, so it is not part of the figure.
        var all = held.Where(c => !c.Replaced).ToList();
        if (all.Count == 0) return new("certificates", label, NotKnown, ["This site has no certificate on record yet."]);
        var safe = all.Count(c => AlgorithmRegistry.IsPqSelection(KeyOf(c)) && AlgorithmRegistry.IsPqSelection(SignatureOf(c)));
        var unknown = all.Count(Unread);
        return new("certificates", label, unknown == all.Count ? FormattableString.Invariant($"Not known (0 of {all.Count} reported)") : FormattableString.Invariant($"{safe} of {all.Count}"),
        [
            "A certificate counts when both its own key and its signature are quantum-safe." + (unknown > 0 && unknown < all.Count ? FormattableString.Invariant($" {unknown} of them could not be judged.") : "")
                + (held.Count >= CertificateLimit ? FormattableString.Invariant($" Only the first {CertificateLimit} were counted; there may be more.") : ""),
        ]);
    }

    /// <summary>One classical half settles it: such a certificate is not quantum-safe, whatever the other half is.</summary>
    private static bool Unread(CertificateDto c) => KeyOf(c) != CryptoClass.Classical && SignatureOf(c) != CryptoClass.Classical && !(AlgorithmRegistry.IsPqSelection(KeyOf(c)) && AlgorithmRegistry.IsPqSelection(SignatureOf(c)));
    private static string KeyOf(CertificateDto c) => AlgorithmRegistry.Verdict(c.SubjectKeyClassification, c.SubjectKeyWeaknessReason is not null);
    private static string SignatureOf(CertificateDto c) => AlgorithmRegistry.Verdict(c.SignatureClassification, c.SignatureWeaknessReason is not null);

    private static FrontPageItem Connections(KeySelectionCounts o)
    {
        const string label = "Connections that used quantum-safe key exchange";
        if (o.Total == 0) return new("connections", label, NotKnown, ["No connection to a known system was seen in this period."]);
        return new("connections", label, Writers.CellText.Display(ReportBuilders.Reported(o.PqRate, o.Total - o.Unknown)),
            [FormattableString.Invariant($"Of {o.Total} seen, {o.Classical} did not use it and {o.Unknown} did not show their method.")]);
    }

    private static FrontPageItem Risks(IReadOnlyList<ExposureDto> exposure)
    {
        const string label = "Biggest risks";
        var top = exposure.Where(e => e is { LongLivedExposure: true, ProtectUntil: not null, EarliestReplacement: not null, MarginDays: not null }).GroupBy(e => e.SubjectName, StringComparer.Ordinal)
            .Select(g => g.MaxBy(e => e.MarginDays)!).OrderByDescending(e => e.MarginDays).ThenBy(e => e.SubjectName, StringComparer.Ordinal).ToList();
        if (top.Count == 0)
        {
            var missing = exposure.Count(e => e.LongLivedExposure is null);
            return exposure.Count == 0 ? new("risks", label, NotKnown, ["Nobody has stated how long the data of any system must stay secret."])
                : missing > 0 ? new("risks", label, NotKnown, [FormattableString.Invariant($"Something needed to judge the risk is missing for {missing} of {exposure.Count} entries about how long data must stay secret.")])
                : new("risks", label, "None found", ["Where an owner stated how long data must stay secret, the fix can come first. Systems without such a statement are not judged."]);
        }
        // This page goes to readers who may not open the list of systems, so it gives the size of the risk and no names.
        // The names are in the migration plan report, which needs the right to read details.
        return new("risks", label, "Data that must stay secret long after the earliest fix",
        [
            .. top.Take(MaxRisks).Select((e, i) => $"{Rank[i]}: secret until {Day(e.ProtectUntil!.Value)}, {Span(e.MarginDays!.Value)} after the earliest fix ({Day(e.EarliestReplacement!.Value)})."),
            FormattableString.Invariant($"{top.Count} {(top.Count == 1 ? "system holds" : "systems hold")} such data. The migration plan report names them. ") + "Traffic copied today could be read later with a quantum computer.",
        ]);
    }

    /// <summary>One line under the risks: the date the site assumes and how many systems it exposes. Like the rest of this page it names none.</summary>
    private static string Threat(ThreatDateDto? threat, ExposureSummaryDto? s)
    {
        if (threat?.Date is not { } date) return "No threat date is set (the day from which a quantum computer could read traffic recorded today), so it is not known which systems are exposed.";
        var assumed = $"Assumed threat date: {(threat.YearOnly ? date.Year.ToString(CultureInfo.InvariantCulture) : Day(date))}. ";
        if (s is null || s.Systems == 0) return assumed + "It is not known which systems are exposed.";
        if (s.CannotSay == s.Systems) return assumed + "Something needed to say which systems are exposed is missing for all of them.";
        return assumed + (s.Exposed > 0
                ? FormattableString.Invariant($"{s.Exposed} of {s.Systems} {(s.Systems == 1 ? "system" : "systems")} {(s.Exposed == 1 ? "is" : "are")} exposed: the data must still be secret then, for up to {ThreatExposure.Span(s.LongestMonths!.Value, s.LongestDays!.Value)}.")
                : s.Safe == 1 ? "The one system that could be judged is not exposed." : FormattableString.Invariant($"None of the {s.Safe} systems that could be judged is exposed."))
            + (s.CannotSay > 0 ? FormattableString.Invariant($" For {s.CannotSay} more, it is not known.") : "");
    }

    private static FrontPageItem Cost(BudgetDto budget, DateOnly today)
    {
        const string label = "Cost to finish";
        if (budget.Totals.Count == 0) return new("cost", label, NotKnown, ["The plan has no budget line."]);
        var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var left = budget.Periods.Where(p => string.CompareOrdinal(p.Period, month) >= 0).ToList();
        var total = string.Join(" and ", budget.Totals.Select(t => Money(t.Total, t.Currency)));
        if (left.Count == 0) return new("cost", label, NotKnown, [$"The plan has no budget line for {month} or later. Its earlier lines add up to {total}."]);
        var hours = left.Sum(p => p.Hours);
        return new("cost", label, string.Join(" and ", left.GroupBy(p => p.Currency, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => Money(g.Sum(p => p.Total), g.Key))),
        [
            $"The budget lines in the plan from {month} on" + (hours > 0 ? FormattableString.Invariant($", with {hours:0.##} hours of work") : "") + "."
                + (left.Count < budget.Periods.Count ? $" With earlier months the plan is {total}." : "") + " The plan does not show whether a cost is missing.",
        ]);
    }

    private static FrontPageItem Finish(ScheduleDto schedule)
    {
        const string label = "Finish date";
        var open = schedule.Milestones.Where(m => m.Status is "planned" or "inProgress").ToList();
        var unproven = schedule.Milestones.Count(m => m.Completion is { Evidence: not "supported" });
        var claims = unproven == 0 ? null : FormattableString.Invariant($"{unproven} {(unproven == 1 ? "step is" : "steps are")} marked done without full evidence.");
        if (open.Count == 0)
            return new("finish", label, NotKnown, [schedule.Milestones.Count == 0 ? "The plan has no steps with dates." : "The plan has no open step with a date." + (claims is null ? "" : " " + claims)]);
        static bool Doubtful(MilestoneDto m) => m.Warnings is { Count: > 0 };
        var dates = Tracks.Select(t => (t.Name, Steps: open.Where(m => m.Track == t.Track).ToList())).Where(t => t.Steps.Count > 0)
            .Select(t => $"{t.Name} {Day(t.Steps.Max(m => m.EarliestDate))}{(t.Steps.Any(Doubtful) ? " (in doubt)" : "")}");
        var doubtful = Tracks.SelectMany(t => open.Where(m => m.Track == t.Track && Doubtful(m))).ToList();
        return new("finish", label, string.Join("; ", dates),
        [
            "The earliest dates the plan allows, one for each kind of work.",
            .. doubtful.Count == 0 ? (string[])[] : [FormattableString.Invariant($"{doubtful.Count} of {open.Count} open steps {(doubtful.Count == 1 ? "has a date" : "have dates")} in doubt. {Short(doubtful[0].Title)}: {Why(doubtful[0].Warnings!)}")],
            .. claims is null ? (string[])[] : [claims],
        ]);
    }

    /// <summary>All the reasons when they are short; otherwise the last, which is what a supplier's notice adds after the calendar checks.</summary>
    private static string Why(IReadOnlyList<string> warnings) => string.Join(" ", warnings) is { Length: <= 240 } all ? all : warnings[^1];

    private static List<string> Unknowns(ExecutiveData d)
    {
        var (k, o, a, c) = (d.Capability, d.Readiness.ObservedPqKeySelection, d.Authentication, d.Coverage);
        var sources = d.Readiness.Freshness.Sources;
        var late = sources.Count(s => s.Status != "fresh");
        var result = new List<string>();
        void Add(int count, string one, string many) { if (count > 0) result.Add(count == 1 ? one : string.Format(CultureInfo.InvariantCulture, many, count)); }
        Add(k.Untested, "1 server address has no current test.", "{0} server addresses have no current test.");
        Add(o.Unknown, "The key exchange method of 1 connection was not read.", "The key exchange method of {0} connections was not read.");
        Add(d.Readiness.UnresolvedObservations, "1 more connection is not matched to a system, so it is not counted above.", "{0} more connections are not matched to a system, so they are not counted above.");
        if (a.Total > 0 && a.PostQuantum + a.Classical + a.ReportedUnrecognized == 0) result.Add("No connection reported how the server proved who it is.");
        Add(c.Unseen + c.Stale, "1 system has no current evidence.", "{0} systems have no current evidence.");
        if (late > 0) result.Add(FormattableString.Invariant($"{late} of {sources.Count} data sources are not up to date."));
        return result.Count == 0 ? ["The data shows no gap. What is not connected stays unseen."] : result;
    }

    private static string Origin(ExecutiveData d)
    {
        if (d.Synthetic) return "The figures come from made-up sample files, not from live evidence.";
        var delivered = d.Readiness.Freshness.Sources.Where(s => s.LastSuccessfulRunAt is not null).ToList();
        if (delivered.Count == 0) return "No data source has delivered live evidence yet.";
        var live = delivered.Count(s => s.Verification == "live");
        return FormattableString.Invariant($"The figures come from what {delivered.Count} data {(delivered.Count == 1 ? "source" : "sources")} delivered. ")
            + (live == delivered.Count ? "The reader for each was tried on the live product."
                : live == 0 ? "Their readers were tried on sample files only, or not at all." : FormattableString.Invariant($"The reader was tried on the live product for {live} of them, for the rest on sample files only or not at all."));
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Money(decimal amount, string currency) => amount.ToString(amount == decimal.Truncate(amount) ? "#,0" : "#,0.00", CultureInfo.InvariantCulture) + " " + currency;
    /// <summary>A long name must not push the page over its end; the full one is in the sections behind it.</summary>
    private static string Short(string name) => name.Length <= 60 ? name : name[..59].TrimEnd() + "…";
    private static string Span(int days) => days < 365 ? FormattableString.Invariant($"{days} {(days == 1 ? "day" : "days")}")
        : (days / 365.25).ToString("0", CultureInfo.InvariantCulture) is var years && years == "1" ? "about 1 year" : $"about {years} years";
}
