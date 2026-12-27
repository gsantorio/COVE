using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cove.Domain.Normalized;

/// <summary>Canonical JSON and digests shared by adapters and the pipeline, so replays deduplicate regardless of upload ID.</summary>
public static class Canonical
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>SHA-256 over ordered "name=value" pairs. Null values are skipped; order is the caller's and must be fixed.</summary>
    public static string Digest(params (string Name, object? Value)[] fields)
    {
        var sb = new StringBuilder();
        foreach (var (name, value) in fields)
        {
            if (value is null) continue;
            var text = value switch
            {
                string s => s,
                DateTimeOffset d => d.ToUniversalTime().ToString("O"),
                DateOnly d => d.ToString("O"),
                bool b => b ? "true" : "false",
                IEnumerable<string> list => string.Join("\u001f", list),
                IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => JsonSerializer.Serialize(value, Json),
            };
            sb.Append(name).Append('=').Append(text).Append('\u001e');
        }
        return Sha256Hex(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Exact conversion of Unix microseconds to a UTC timestamp (100 ns ticks, no rounding).</summary>
    public static DateTimeOffset FromUnixMicroseconds(long us) => DateTimeOffset.UnixEpoch.AddTicks(checked(us * 10));

    public static string Serialize(NormalizedRecord record) => JsonSerializer.Serialize(record, Json);
    public static NormalizedRecord Deserialize(string json) =>
        JsonSerializer.Deserialize<NormalizedRecord>(json, Json) ?? throw new JsonException("Empty normalized record.");
}
