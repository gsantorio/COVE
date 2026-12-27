using System.Buffers;
using System.Text;
using System.Text.Json;
using Cove.Domain.Normalized;

namespace Cove.Data.Pipeline;

/// <summary>
/// COVE's own template files (owner facts, context, observations) carry a <c>sourceId</c>: the code of the connection they belong to.
/// Which connection a file goes to is decided by the request that brought it, and the site by the session; the file decides neither.
/// So the code in the file can only be a label, and it is replaced by the code of the connection the file was sent to.
/// </summary>
public static class FileSource
{
    public static bool Names(string adapterKind) => adapterKind is "cove.context" or "cove.facts" or "cove.observations";

    /// <summary>What the file says, and where that value stands in it. Null when it is not a JSON object COVE can read: the adapter then reports why.</summary>
    public sealed record Declared(string? Code, int Start, int Length, bool Missing);

    public static Declared? Read(ReadOnlySpan<byte> document, int maxDepth)
    {
        var skipped = document.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var reader = new Utf8JsonReader(document[skipped..], new JsonReaderOptions { MaxDepth = maxDepth });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            var start = skipped + (int)reader.BytesConsumed;
            var empty = true;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                empty = false;
                var found = reader.ValueTextEquals("sourceId");
                reader.Read();
                if (found)
                {
                    if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.Null)) return null;
                    var at = skipped + (int)reader.TokenStartIndex;
                    return new Declared(reader.GetString(), at, skipped + (int)reader.BytesConsumed - at, false);
                }
                reader.Skip();
            }
            return empty ? null : new Declared(null, start, 0, true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The same bytes with the connection's code in place of what the file said.</summary>
    public static byte[] Write(byte[] document, Declared declared, string code)
    {
        var value = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(code, Canonical.Json));
        var output = new ArrayBufferWriter<byte>(document.Length + value.Length + 16);
        output.Write(document.AsSpan(0, declared.Start));
        if (declared.Missing) output.Write("\"sourceId\":"u8);
        output.Write(value);
        if (declared.Missing) output.Write(","u8);
        output.Write(document.AsSpan(declared.Start + declared.Length));
        return output.WrittenSpan.ToArray();
    }
}
