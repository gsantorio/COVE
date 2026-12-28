using System.Globalization;

namespace Cove.Connectors.Readiness;

/// <summary>What a recorded validation of a cryptographic module is worth today. The same words go to the contract and the console.</summary>
public static class ModuleVerdict
{
    /// <summary>On NIST's active list, by the record: for new and existing systems.</summary>
    public const string Active = "active";
    /// <summary>On the historical list: for existing systems only.</summary>
    public const string Historical = "historical";
    /// <summary>No longer valid.</summary>
    public const string Revoked = "revoked";
    /// <summary>The record does not settle it. Never "validated".</summary>
    public const string NotKnown = "notKnown";
}

/// <param name="Reason">One sentence: which fact gave the verdict.</param>
/// <param name="PostQuantum">The NIST post-quantum algorithms the certificate lists, by the record. Null when the record states no algorithms.</param>
public sealed record ModuleJudgment(string Verdict, string Reason, IReadOnlyList<string>? PostQuantum);

/// <summary>
/// Judges a recorded validation against the rules of NIST's Cryptographic Module Validation Program, read on <see cref="ReadOn"/>:
/// docs/operations/validated-modules.md has each page. NIST offers no list to download, so the certificate itself is never looked up: a
/// person copies its lines into the owner template, and the verdict is about that copy.
/// </summary>
public static class ModuleValidation
{
    public const string ReadOn = "2026-12-27";
    public const string Program = "https://csrc.nist.gov/projects/cryptographic-module-validation-program";
    /// <summary>The last day a FIPS 140-2 certificate could be active. After it, NIST moved all of them to the historical list.</summary>
    public static readonly DateOnly LastDayOf1402 = new(2026, 9, 21);

    private static readonly string[] PostQuantumNames = ["ML-KEM", "ML-DSA", "SLH-DSA"];

    public static ModuleJudgment Judge(string? certificate, string? standard, string? status, DateOnly? sunset, string? algorithms, DateOnly today)
    {
        var (verdict, reason) = Verdict(Blank(certificate), Blank(standard), Blank(status), sunset, today);
        return new(verdict, reason, PostQuantumOf(algorithms));
    }

    private static (string, string) Verdict(string? certificate, string? standard, string? status, DateOnly? sunset, DateOnly today)
    {
        // The worst word stands whatever else is missing.
        if (Is(status, "revoked")) return (ModuleVerdict.Revoked, "The certificate is recorded as revoked. NIST no longer permits use of the module.");
        if (Is(status, "historical")) return (ModuleVerdict.Historical, "The certificate is recorded as historical: for existing systems only.");
        if (!Is(status, "active")) return (ModuleVerdict.NotKnown, status is null ? "The status of the certificate is not on record." : $"The status on record is \"{status}\". Only active, historical and revoked say what a certificate is worth.");
        if (certificate is null) return (ModuleVerdict.NotKnown, "Recorded as active, without a certificate number.");
        var (old, current) = (standard?.Contains("140-2", StringComparison.Ordinal) == true, standard?.Contains("140-3", StringComparison.Ordinal) == true);
        if (old == current) return (ModuleVerdict.NotKnown, "Recorded as active, but the record does not name FIPS 140-2 or FIPS 140-3 as the standard.");
        if (old && today > LastDayOf1402) return (ModuleVerdict.Historical, $"Recorded as active, but no FIPS 140-2 certificate is active after {Day(LastDayOf1402)}: for existing systems only.");
        if (sunset < today) return (ModuleVerdict.NotKnown, $"Recorded as active until {Day(sunset!.Value)}. That day has passed, so look the certificate up again.");
        return (ModuleVerdict.Active, sunset is { } day ? $"Recorded as active until {Day(day)}." : "Recorded as active. Its sunset date is not on record.");
    }

    /// <summary>The names an entry of the list begins with, as NIST writes them: "ML-KEM KeyGen". A name inside a sentence is not an entry.</summary>
    private static List<string>? PostQuantumOf(string? algorithms)
    {
        if (Blank(algorithms) is not { } text) return null;
        var entries = text.Split([',', ';', '\n', '\r', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. PostQuantumNames.Where(name => entries.Any(e => e.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (e.Length == name.Length || !char.IsAsciiLetterOrDigit(e[name.Length]))))];
    }

    private static bool Is(string? status, string word) => string.Equals(status, word, StringComparison.OrdinalIgnoreCase);
    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    internal static string Day(DateOnly day) => day.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
}
