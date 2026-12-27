using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Reads a bounded BOM into memory. A BOM is a graph whose references can point anywhere in the file, so it cannot be
/// judged row by row. Size, depth and token count are checked before anything is materialized.
/// </summary>
internal static class BomDocumentReader
{
    /// <summary>Upper bound for a BOM, below the general upload limit because the document is held in memory.</summary>
    public const long MaxDocumentBytes = 32L * 1024 * 1024;
    /// <summary>Bounds parser and validator memory for documents made of very many tiny values.</summary>
    public const int MaxTokens = 4_000_000;

    public static async Task<byte[]> ReadAsync(Stream content, AdapterLimits limits, string? expectedSha256, CancellationToken cancellationToken)
    {
        using var source = new BoundedByteSource(content, limits with { MaxBytes = Math.Min(limits.MaxBytes, MaxDocumentBytes) }, expectedSha256);
        var buffer = new byte[64 * 1024];
        var length = 0;
        while (true)
        {
            if (buffer.Length - length < 3) Array.Resize(ref buffer, buffer.Length * 2);
            var read = await source.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
        }
        source.VerifyDigest();
        return buffer[..length];
    }

    public static JsonDocument Parse(byte[] bytes, AdapterLimits limits)
    {
        Scan(bytes, limits.MaxJsonDepth);
        try
        {
            return JsonDocument.Parse(bytes, SafeJson.Options(limits.MaxJsonDepth));
        }
        catch (JsonException)
        {
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document repeats a property name within one object.");
        }
    }

    private static void Scan(byte[] bytes, int maxDepth)
    {
        // The reader's own depth guard stays above ours so that ours decides, and reports the limit as a limit.
        var reader = new Utf8JsonReader(bytes, isFinalBlock: false, new JsonReaderState(new JsonReaderOptions { MaxDepth = maxDepth + 8 }));
        var tokens = 0;
        var complete = false;
        try
        {
            while (reader.Read())
            {
                if (++tokens > MaxTokens) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document contains too many values.");
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && reader.CurrentDepth >= maxDepth)
                    throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document is nested too deeply.");
                // An escaped lone surrogate is valid JSON syntax but not valid text.
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped) _ = reader.GetString();
                complete = reader.CurrentDepth == 0 && reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document is not valid JSON.");
        }
        if (!complete) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The document ends before it is complete.");
    }
}
