namespace Cove.Data.Queries;

/// <summary>
/// A client's release ("product|release") for a reader who may not see programs. Inventory names a product that somebody installed, and every
/// role may see it. A release that repeats the program is the program's name: CloudTrail takes both from what the client says of itself.
/// </summary>
public static class ClientRelease
{
    /// <summary>In place of a release that names the program, where a list would otherwise call it unknown.</summary>
    public const string NotShown = "notShown";

    /// <param name="program">The program as it was seen.</param>
    /// <returns><paramref name="instead"/> when the release names the program.</returns>
    public static string? For(string? release, string? program, string? instead = null) => release is not null && program is not null && Names(release, program) ? instead : release;

    private static bool Names(string release, string program)
    {
        // "payroll-sync/1.2" as CloudTrail has it, and "C:\apps\payroll-sync.exe" as a sensor on the machine has it.
        if (string.Equals(release.Replace('|', '/'), program, StringComparison.OrdinalIgnoreCase)) return true;
        var file = program[(program.LastIndexOfAny(['/', '\\']) + 1)..];
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        return string.Equals(release.Split('|', 2)[0], file, StringComparison.OrdinalIgnoreCase);
    }
}
