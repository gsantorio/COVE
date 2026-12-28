namespace Cove.Data.Queries;

/// <summary>
/// The steps of time left that the Certificates page counts in, for COVE AI. The page has its own copy, TIME_LEFT in
/// src/Cove.Web/src/lib/certificates.ts, and a test holds both to fixtures/certificates/time-left.json.
/// </summary>
public static class CertificateTimeLeft
{
    public const string Expired = "expired", Month = "month", Quarter = "quarter", Year = "year", Later = "later", Renews = "renews";

    /// <summary>Null when its end is not known.</summary>
    public static string? Of(CertificateDto c) => c.DaysToExpiry switch
    {
        null => null,
        _ when RenewsItself(c) => Renews,
        < 0 => Expired,
        <= 30 => Month,
        <= 90 => Quarter,
        < 365 => Year,
        _ => Later,
    };

    /// <summary>Issued for ten days or fewer, and not seen in use past its end: software renews it, not a person.</summary>
    private static bool RenewsItself(CertificateDto c) =>
        c.NotAfter - c.NotBefore <= TimeSpan.FromDays(10) && !c.Uses.Any(u => CertificateSightings.IsSeen(u.EvidenceState) && u.ObservedAt > c.NotAfter);
}
