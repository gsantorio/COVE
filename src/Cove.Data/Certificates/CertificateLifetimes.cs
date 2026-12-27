namespace Cove.Data.Certificates;

/// <param name="From">The first day of issue it applies to (UTC).</param>
/// <param name="Days">The longest a public TLS certificate may be valid.</param>
public sealed record LifetimeStep(DateOnly From, int Days);

/// <summary>
/// The longest life of a publicly trusted TLS certificate, by the day it is issued. A certificate keeps the life it was issued with: a step
/// changes the next one, never one that exists. Source: CA/Browser Forum, Baseline Requirements for TLS server certificates 2.3.2
/// (2026-12-03), section 6.3.2, set by ballot SC-081v3. Read on 2026-12-27.
/// </summary>
public static class CertificateLifetimes
{
    public const string SourceTitle = "CA/Browser Forum, Baseline Requirements 2.3.2, section 6.3.2";
    public const string SourceUrl = "https://cabforum.org/working-groups/server/baseline-requirements/requirements/";
    public static readonly DateOnly ReadOn = new(2026, 12, 27);

    private const int BeforeSteps = 398;

    public static readonly IReadOnlyList<LifetimeStep> Steps = [new(new(2026, 3, 15), 200), new(new(2027, 3, 15), 100), new(new(2029, 3, 15), 47)];

    public static int LongestOn(DateTimeOffset issued) => Steps.LastOrDefault(s => s.From <= DateOnly.FromDateTime(issued.UtcDateTime))?.Days ?? BeforeSteps;

    /// <summary>A day is 86,400 seconds and any part of one counts in full.</summary>
    public static int DaysOf(DateTimeOffset notBefore, DateTimeOffset notAfter) => (int)Math.Ceiling((notAfter - notBefore).TotalDays);

    /// <summary>The limit that the next certificate meets, when this one was issued for longer. Null when it was not. It is renewed at its end, or now if that has passed.</summary>
    public static int? ShorterNext(DateTimeOffset notBefore, DateTimeOffset notAfter, DateTimeOffset now) =>
        LongestOn(notAfter > now ? notAfter : now) is var limit && DaysOf(notBefore, notAfter) > limit ? limit : null;

    /// <summary>How often a year one certificate is renewed when none may last longer than this. One that is already shorter stays as it is.</summary>
    public static int RenewalsPerYear(int? ownDays, int limit) => (int)Math.Ceiling(365.0 / Math.Max(1, Math.Min(ownDays ?? limit, limit)));
}
