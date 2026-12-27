using System.Text.Json;

namespace Cove.Connectors.Parsing;

/// <summary>JSON parsing settings for untrusted rows. No comments, trailing commas or duplicate property names.</summary>
public static class SafeJson
{
    public static JsonDocumentOptions Options(int maxDepth) => new() { MaxDepth = maxDepth, AllowDuplicateProperties = false };

    /// <summary>Parses one row. On failure, states whether nesting was the cause so the caller can report a limit.</summary>
    public static bool TryParse(ReadOnlyMemory<byte> bytes, int maxDepth, out JsonDocument? document, out bool tooDeep)
    {
        tooDeep = false;
        try
        {
            document = JsonDocument.Parse(bytes, Options(maxDepth));
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            document = null;
            tooDeep = ExceedsDepth(bytes.Span, maxDepth);
            return false;
        }
    }

    private static bool ExceedsDepth(ReadOnlySpan<byte> bytes, int maxDepth)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = maxDepth + 8 });
        try
        {
            while (reader.Read())
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && reader.CurrentDepth >= maxDepth)
                    return true;
        }
        catch (JsonException)
        {
            // Malformed before the limit was reached.
        }
        return false;
    }
}
