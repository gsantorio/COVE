using System.Buffers;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Relay;

/// <summary>One upstream row, by column name. Values are exactly what the query returned.</summary>
internal sealed class RelayRow(IReadOnlyDictionary<string, object?> values)
{
    public object? this[string column] => values.GetValueOrDefault(column);
}

/// <summary>
/// The collector JSON stored in one column. Only properties somebody asks for by name are read. Unreadable JSON is
/// "unavailable", as it is upstream, so the row's own columns still count.
/// </summary>
internal sealed class RelayMetadata : IDisposable
{
    private const int MaxDepth = 32;
    private readonly JsonDocument? _document;

    private RelayMetadata(JsonDocument? document, bool oversized) => (_document, Oversized) = (document, oversized);

    public bool Available => _document is not null;
    /// <summary>True when the text was longer than the bound and was therefore not read.</summary>
    public bool Oversized { get; }

    public static RelayMetadata Parse(RelayRow row, string column)
    {
        if (row[column] is not string text) return new(null, false);
        if (text.Length > RelayTable.MaxJsonCharacters) return new(null, true);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (!SafeJson.TryParse(bytes, MaxDepth, out var document, out _))
        {
            // Two different values for one name are ambiguous. Neither may be picked silently.
            if (IsReadableWithDuplicates(bytes))
                throw new RowRejectedException(ErrorCodes.MalformedRow, $"Column '{column}' contains duplicate property names.", column);
            return new(null, false);
        }
        if (document!.RootElement.ValueKind == JsonValueKind.Object) return new(document, false);
        document.Dispose();
        return new(null, false);
    }

    public JsonElement? Find(string name) =>
        _document is not null && _document.RootElement.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>Copies the listed properties, and nothing else, into <paramref name="writer"/>.</summary>
    public void CopyTo(Utf8JsonWriter writer, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
            if (Find(name) is { } value) CopyScalar(writer, name, value);
    }

    /// <summary>Copies a list of objects, keeping only the listed properties of each item.</summary>
    public void CopyListTo(Utf8JsonWriter writer, string list, params string[] names)
    {
        if (Find(list) is not { } items) return;
        if (items.ValueKind != JsonValueKind.Array) throw RowRejectedException.Invalid(list, "is not a list");
        writer.WriteStartArray(list);
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw RowRejectedException.Invalid(list, "contains an item that is not an object");
            writer.WriteStartObject();
            foreach (var name in names)
                if (item.TryGetProperty(name, out var value)) CopyScalar(writer, name, value);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public void Dispose() => _document?.Dispose();

    private static void CopyScalar(Utf8JsonWriter writer, string name, JsonElement value)
    {
        // An object or list where a single value belongs could smuggle in properties that are not on the allowlist.
        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) throw RowRejectedException.Invalid(name, "is not a single value");
        writer.WritePropertyName(name);
        writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
    }

    private static bool IsReadableWithDuplicates(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>Builds the small JSON objects that the shared field reader validates.</summary>
internal static class RelayJson
{
    public static JsonDocument Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    /// <summary>Writes a column under a new name, keeping its type so that a mistyped column is still noticed.</summary>
    public static void WriteColumn(this Utf8JsonWriter writer, RelayRow row, string column, string? name = null)
    {
        name ??= column;
        switch (row[column])
        {
            case null: break;
            case string text: writer.WriteString(name, text); break;
            case long number: writer.WriteNumber(name, number); break;
            case int number: writer.WriteNumber(name, number); break;
            default: throw RowRejectedException.Invalid(name, "has an unexpected column type");
        }
    }
}
