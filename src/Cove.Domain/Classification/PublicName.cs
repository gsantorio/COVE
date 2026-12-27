namespace Cove.Domain.Classification;

/// <summary>
/// A host name a person may list for the scan diver to test by name (owner's decision, 2026-12-24). The name is
/// written into a shell command on the diver's host, so only plain host names pass: lower-case letters, digits,
/// hyphens and dots, at least two labels, and a last label made of letters. An IP address or a wildcard is not a name.
/// </summary>
public static class PublicName
{
    public const int MaxPerDiver = 50;

    /// <summary>The name in the one form COVE keeps: trimmed, lower case, without a closing dot.</summary>
    public static string Normalize(string? text) => (text ?? "").Trim().TrimEnd('.').ToLowerInvariant();

    public static bool IsValid(string name)
    {
        if (name.Length is < 4 or > 253 || name != Normalize(name)) return false;
        var labels = name.Split('.');
        if (labels.Length < 2 || labels[^1] == "localhost") return false;
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-') return false;
            if (!label.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')) return false;
        }
        return labels[^1].Length >= 2 && labels[^1].All(c => c is >= 'a' and <= 'z');
    }
}
