using Cove.Domain.Normalized;

namespace Cove.Connectors.Tenable;

/// <summary>
/// The scanner plugins COVE reads. Everything else is skipped. Adding or removing an ID needs a new
/// <see cref="AllowlistVersion"/>, a test and an entry in docs/connectors/tenable.md.
/// </summary>
public static class TenablePlugins
{
    public const string AllowlistVersion = "cove.tenable-plugins/1";

    public const string PqcNotOffered = "277650";
    public const string CipherInventory = "277652";
    public const string PqcOffered = "277653";

    private static readonly Dictionary<string, string> Kinds = new(StringComparer.Ordinal)
    {
        [PqcNotOffered] = ScanResultKinds.PqcNotOffered,
        [CipherInventory] = ScanResultKinds.CipherInventory,
        [PqcOffered] = ScanResultKinds.PqcOffered,
        ["10863"] = ScanResultKinds.Other,  // SSL Certificate Information
        ["21643"] = ScanResultKinds.Other,  // SSL Cipher Suites Supported
        ["56984"] = ScanResultKinds.Other,  // SSL / TLS Versions Supported
        ["57041"] = ScanResultKinds.Other,  // SSL Perfect Forward Secrecy Cipher Suites Supported
        ["104743"] = ScanResultKinds.Other, // TLS Version 1.0 Protocol Detection
        ["136318"] = ScanResultKinds.Other, // TLS Version 1.2 Protocol Detection
        ["138330"] = ScanResultKinds.Other, // TLS Version 1.3 Protocol Detection
    };

    public static IReadOnlyList<string> All { get; } = [.. Kinds.Keys.OrderBy(int.Parse)];

    /// <summary>The result kind for an allowlisted plugin, or null when COVE does not read the plugin.</summary>
    public static string? KindOf(string pluginId) => Kinds.GetValueOrDefault(pluginId);

    /// <summary>Output text is read only for the two post-quantum plugins.</summary>
    public static bool ReadsOutput(string pluginId) => pluginId is PqcOffered or PqcNotOffered;
}
