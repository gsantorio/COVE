using System.Text.RegularExpressions;

namespace Cove.Connectors.Tenable;

/// <summary>
/// One known text layout of <c>plugin_output</c> for plugins 277650 and 277653. A layout must recognize its own
/// text without doubt and refuse everything else. It never guesses.
/// </summary>
public interface IPluginOutputLayout
{
    /// <summary>Versioned name, for example "synthetic-1".</summary>
    string Name { get; }
    /// <summary>"synthetic" for a COVE-owned example, "verified" once derived from a sanitized real sample.</summary>
    string FormatStatus { get; }
    /// <summary>Group names exactly as written, or null when the text is not in this layout.</summary>
    IReadOnlyList<string>? ReadGroups(string text);
}

public static class PluginOutputLayouts
{
    /// <summary>Layouts tried in order. No real Tenable layout is here, because none has been verified.</summary>
    public static IReadOnlyList<IPluginOutputLayout> Known { get; } = [new SyntheticPluginOutputLayout1()];
}

/// <summary>
/// COVE's own example text, NOT Tenable's. The first line is a marker that no real export contains, so real
/// output can never be mistaken for it. Described by contracts/schemas/cove.tenable-plugin-output.synthetic-1.schema.json.
/// </summary>
public sealed partial class SyntheticPluginOutputLayout1 : IPluginOutputLayout
{
    public const string Marker = "COVE-SYNTHETIC-LAYOUT synthetic-1";
    private const string Heading = "Offered groups:";
    private const string Bullet = "  - ";
    private const int MaxGroups = 64;

    public string Name => "synthetic-1";
    public string FormatStatus => TenableFormat.Synthetic;

    public IReadOnlyList<string>? ReadGroups(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Trim().Split('\n');
        if (lines.Length < 3 || lines.Length > MaxGroups + 2 || lines[0] != Marker || lines[1] != Heading) return null;
        var groups = new List<string>();
        foreach (var line in lines[2..])
        {
            if (!line.StartsWith(Bullet, StringComparison.Ordinal) || !GroupName().IsMatch(line[Bullet.Length..])) return null;
            groups.Add(line[Bullet.Length..]);
        }
        return groups;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_.+-]{0,63}\z")]
    private static partial Regex GroupName();
}

/// <summary>Values of <c>CipherInventoryRecord.FormatStatus</c>.</summary>
public static class TenableFormat
{
    public const string Synthetic = "synthetic";
    public const string Verified = "verified";
    public const string Pending = "pending";
}
