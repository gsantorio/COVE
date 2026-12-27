using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Scan and target identity shared by every Tenable route, so one scan result has one key however it arrives.
/// The rule is documented in docs/connectors/tenable.md.
/// </summary>
public static partial class TenableIdentity
{
    public const int MaxScanIdLength = 200;
    private const int MaxNativeKeyLength = 400;

    /// <summary>Scan name and scan start, for example "west-weekly-tls@2026-12-01T03:00:00Z". Null when either is unusable.</summary>
    public static string? ScanId(string? scanName, DateTimeOffset? scanStart)
    {
        if (scanStart is not { } start || scanName?.Trim() is not { Length: > 0 } name) return null;
        var id = $"{name}@{start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";
        return IsScanId(id) ? id : null;
    }

    public static bool IsScanId(string? text) =>
        text is { Length: > 0 and <= MaxScanIdLength } && text.Trim().Length == text.Length && !text.Any(char.IsControl);

    /// <summary>scanId/host/port/protocol/pluginId. The host is the DNS name when known, otherwise the address.</summary>
    public static string NativeKey(string scanId, string? hostname, string? address, int port, string transport, string pluginId)
    {
        var host = hostname?.ToLowerInvariant() ?? address ?? throw RowRejectedException.Missing("host");
        var key = string.Create(CultureInfo.InvariantCulture, $"{Escape(scanId)}/{host}/{port}/{transport}/{pluginId}");
        return key.Length <= MaxNativeKeyLength ? key
            : throw new RowRejectedException(ErrorCodes.LimitExceeded, "The scan, host and plugin identity is too long.");
    }

    private static string Escape(string text) => text.Replace("%", "%25", StringComparison.Ordinal).Replace("/", "%2F", StringComparison.Ordinal);

    /// <summary>A DNS name without its trailing dot, or null. An address is not a name.</summary>
    public static string? Hostname(string? text)
    {
        var name = text?.Trim().TrimEnd('.');
        return name is { Length: > 0 and <= 253 } && HostnamePattern().IsMatch(name) && !IPAddress.TryParse(name, out _) ? name : null;
    }

    public static string? Address(string? text) =>
        text?.Trim() is { Length: > 0 and <= 45 } value && (value.Contains(':') || value.Count(c => c == '.') == 3) &&
        IPAddress.TryParse(value, out var address) ? address.ToString() : null;

    public static string? Transport(string? text) =>
        text?.Trim().ToLowerInvariant() is { } value && value is "tcp" or "udp" or "icmp" ? text.Trim().ToLowerInvariant() : null;

    [GeneratedRegex(@"\A[A-Za-z0-9_]([A-Za-z0-9_-]{0,62})(\.[A-Za-z0-9_][A-Za-z0-9_-]{0,62})*\z")]
    private static partial Regex HostnamePattern();
}
