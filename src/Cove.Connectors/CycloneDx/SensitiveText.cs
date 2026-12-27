using System.Text.RegularExpressions;

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Recognizes text that looks like a secret or like encoded key or certificate material. This is a best-effort second
/// line of defense. The field allowlist is the first one: a short key pasted into a name cannot be recognized.
/// </summary>
public static class SensitiveText
{
    private const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;

    private static readonly Regex Known = new(
        @"-----BEGIN|PRIVATE KEY|AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{20}|github_pat_|xox[abprs]-|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.|://[^/\s@]+@",
        Options);

    private static readonly Regex Assignment = new(
        @"(password|passwd|pwd|passphrase|secret|api[-_]?key|access[-_]?token|private[-_]?key)\s*[=:]\s*\S",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex SensitiveName = new(
        @"password|passwd|passphrase|secret|token|credential|api[-_.: ]?key|private[-_.: ]?key", Options | RegexOptions.IgnoreCase);

    public static bool IsSensitive(string text) => Known.IsMatch(text) || Assignment.IsMatch(text) || HasEncodedBlob(text);

    /// <summary>The same for a path or an address. The slashes of a long path hold names and no encoded text, so each part is looked at by itself.</summary>
    public static bool IsSensitivePlace(string text) => Known.IsMatch(text) || Assignment.IsMatch(text) || text.Split('/').Any(HasEncodedBlob);

    /// <summary>True when a property name announces a secret, whatever its value looks like.</summary>
    public static bool NamesSecret(string name) => SensitiveName.IsMatch(name);

    /// <summary>
    /// Finds long base64 or hexadecimal runs. Digests up to 512 bits (128 hexadecimal digits) are allowed.
    /// "MII" starts almost every base64 DER certificate and key.
    /// </summary>
    private static bool HasEncodedBlob(string text)
    {
        for (var start = 0; start < text.Length; start++)
        {
            var end = start;
            var hex = true;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '+' or '/'))
                hex &= char.IsAsciiHexDigit(text[end++]);
            var length = end - start;
            if (length > 128 || (length >= 120 && !hex) || (length >= 40 && text.AsSpan(start).StartsWith("MII"))) return true;
            start = end;
        }
        return false;
    }
}
