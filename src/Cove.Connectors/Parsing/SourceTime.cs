using System.Globalization;
using Cove.Domain.Normalized;

namespace Cove.Connectors.Parsing;

/// <summary>Strict timestamp conversion. A time without a stated zone is never guessed.</summary>
public static class SourceTime
{
    /// <summary>9999-12-31T23:59:59.999999Z, the last microsecond .NET can represent.</summary>
    public const long MaxUnixMicroseconds = 253_402_300_799_999_999;

    public static DateTimeOffset? FromMicroseconds(FieldReader row, string name) =>
        row.Integer(name, 0, MaxUnixMicroseconds) is { } us ? Canonical.FromUnixMicroseconds(us) : null;

    /// <summary>
    /// Parses ISO 8601 with "Z" or a numeric offset and at most 100 ns precision. Returns UTC, plus the original
    /// offset text when it was not UTC.
    /// </summary>
    public static bool TryParseIso(string text, out DateTimeOffset utc, out string? originalOffset)
    {
        originalOffset = null;
        utc = default;
        var zoned = text.EndsWith('Z') || (text.Length > 6 && text[^6] is '+' or '-' && text[^3] == ':');
        if (!zoned || !DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;
        if (parsed.Offset != TimeSpan.Zero) originalOffset = text[^6..];
        utc = parsed.ToUniversalTime();
        return true;
    }

    /// <summary>ServiceNow stores glide_date_time in UTC as "yyyy-MM-dd HH:mm:ss". ISO 8601 with a zone is also accepted.</summary>
    public static bool TryParseServiceNow(string text, out DateTimeOffset utc, out string? originalOffset)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plain))
        {
            originalOffset = null;
            utc = new DateTimeOffset(plain, TimeSpan.Zero);
            return true;
        }
        return TryParseIso(text, out utc, out originalOffset);
    }
}
