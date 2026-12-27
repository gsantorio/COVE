using System.Globalization;

namespace Cove.Domain.Planning;

/// <summary>
/// Whether traffic recorded today still matters on the day somebody can read it. Traffic is recorded until a fix is in place,
/// becomes readable on the threat date, and matters until the data no longer has to be secret.
/// </summary>
public static class ThreatExposure
{
    /// <summary>The data stops being secret on or before the threat date, or never travels where it could be recorded.</summary>
    public const string Safe = "safe";
    public const string Exposed = "exposed";
    public const string CannotSay = "cannotSay";

    /// <param name="SecretAfterThreat">Null when the threat date or the end of secrecy is not known.</param>
    /// <param name="Months">Whole months of exposure. Null unless exposed; zero means less than a month.</param>
    /// <param name="Missing">threatDate, secrecyDate, fixDate or exposedPath: what is needed before COVE can say.</param>
    public sealed record Verdict(string State, bool? SecretAfterThreat, int? Months, int? Days, IReadOnlyList<string> Missing);

    public static Verdict Judge(DateOnly? threat, DateOnly? secretUntil, DateOnly? earliestFix, string? exposedPath)
    {
        bool? after = threat is { } t && secretUntil is { } s ? s > t : null;
        // Data that is no longer secret by then is safe whatever the fix date is, so nothing more is asked for.
        if (after == false || (threat is not null && exposedPath == "none")) return new(Safe, after, null, null, []);
        var missing = new List<string>();
        if (threat is null) missing.Add("threatDate");
        if (secretUntil is null) missing.Add("secrecyDate");
        if (earliestFix is null) missing.Add("fixDate");
        if (exposedPath is null) missing.Add("exposedPath");
        return missing.Count > 0 ? new(CannotSay, after, null, null, missing)
            : new(Exposed, after, Months(threat!.Value, secretUntil!.Value), secretUntil.Value.DayNumber - threat.Value.DayNumber, []);
    }

    private static int Months(DateOnly from, DateOnly to)
    {
        var months = ((to.Year - from.Year) * 12) + to.Month - from.Month;
        return from.AddMonths(months) > to ? months - 1 : months;
    }

    /// <summary>"6 years and 11 months", or days when it is less than a month.</summary>
    public static string Span(int months, int days)
    {
        static string Count(int n, string one) => string.Create(CultureInfo.InvariantCulture, $"{n} {one}{(n == 1 ? "" : "s")}");
        var (years, rest) = (months / 12, months % 12);
        return months == 0 ? Count(days, "day") : years == 0 ? Count(rest, "month") : rest == 0 ? Count(years, "year") : $"{Count(years, "year")} and {Count(rest, "month")}";
    }

    /// <summary>
    /// Reads "2035" or "2035-06-30". A year alone counts from its first day, which is the careful reading.
    /// </summary>
    public static bool TryParse(string? text, out DateOnly date, out bool yearOnly)
    {
        text = text?.Trim();
        yearOnly = text?.Length == 4;
        return DateOnly.TryParseExact(yearOnly ? text + "-01-01" : text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
