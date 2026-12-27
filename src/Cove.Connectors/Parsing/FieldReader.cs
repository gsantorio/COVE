using System.Globalization;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <summary>Rejects the current row. The message names the field and never contains the offending value.</summary>
public sealed class RowRejectedException(string code, string safeMessage, string? field = null) : Exception(safeMessage)
{
    public string Code { get; } = code;
    public string? Field { get; } = field;

    public static RowRejectedException Missing(string field) =>
        new(ErrorCodes.MissingField, $"Required field '{field}' is missing or empty.", field);
    public static RowRejectedException Invalid(string field, string expectation) =>
        new(ErrorCodes.InvalidValue, $"Field '{field}' {expectation}.", field);
}

/// <summary>
/// Reads named, allowlisted fields of one JSON object. A field nobody asks for is never looked at,
/// so it cannot reach a record or a message.
/// </summary>
public sealed class FieldReader
{
    private readonly JsonElement _element;
    private readonly string _path;
    private readonly int _maxStringLength;

    /// <summary>Reasons collected for the record under construction. Shared with nested readers.</summary>
    public List<string> Uncertainty { get; }

    public FieldReader(JsonElement element, AdapterLimits limits) : this(element, "", limits.MaxStringLength, []) { }

    private FieldReader(JsonElement element, string path, int maxStringLength, List<string> uncertainty)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new RowRejectedException(ErrorCodes.MalformedRow, "The row is not a JSON object.");
        (_element, _path, _maxStringLength, Uncertainty) = (element, path, maxStringLength, uncertainty);
    }

    public string PathOf(string name) => _path + name;

    /// <summary>True when the field exists and is not null.</summary>
    public bool Has(string name) => Find(name) is not null;

    public string RequiredText(string name, int maxLength = 512)
    {
        var text = Raw(name) ?? throw RowRejectedException.Missing(PathOf(name));
        if (text.Length > maxLength)
            throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{PathOf(name)}' is too long.", PathOf(name));
        return HasControlCharacters(text) ? throw RowRejectedException.Invalid(PathOf(name), "contains control characters") : text;
    }

    /// <summary>Empty text is unknown. Text with control characters is withheld with a reason, so the row still counts.</summary>
    public string? Text(string name)
    {
        var text = Raw(name);
        if (text is null || !HasControlCharacters(text)) return text;
        Uncertainty.Add($"{PathOf(name)}: withheld because the source value contains control characters");
        return null;
    }

    public long? Integer(string name, long min = 0, long max = long.MaxValue, bool allowText = false)
    {
        if (Find(name) is not { } value) return null;
        long number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetInt64(out number)) throw RowRejectedException.Invalid(PathOf(name), "is not a whole number in range");
        }
        else if (allowText && value.ValueKind == JsonValueKind.String)
        {
            if (Raw(name) is not { } text) return null;
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number))
                throw RowRejectedException.Invalid(PathOf(name), "is not a whole number in range");
        }
        else throw RowRejectedException.Invalid(PathOf(name), "is not a whole number");
        return number >= min && number <= max ? number : throw RowRejectedException.Invalid(PathOf(name), "is out of range");
    }

    public long RequiredInteger(string name, long min = 0, long max = long.MaxValue, bool allowText = false) =>
        Integer(name, min, max, allowText) ?? throw RowRejectedException.Missing(PathOf(name));

    public bool? Boolean(string name, bool allowText = false)
    {
        if (Find(name) is not { } value) return null;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        if (allowText && value.ValueKind == JsonValueKind.String)
            return Raw(name) switch
            {
                null => null,
                "true" or "1" => true,
                "false" or "0" => false,
                _ => throw RowRejectedException.Invalid(PathOf(name), "is not true or false"),
            };
        throw RowRejectedException.Invalid(PathOf(name), "is not true or false");
    }

    public FieldReader? Object(string name)
    {
        if (Find(name) is not { } value) return null;
        return value.ValueKind == JsonValueKind.Object
            ? new FieldReader(value, PathOf(name) + ".", _maxStringLength, Uncertainty)
            : throw RowRejectedException.Invalid(PathOf(name), "is not an object");
    }

    public FieldReader RequiredObject(string name) => Object(name) ?? throw RowRejectedException.Missing(PathOf(name));

    /// <summary>Reads an array of objects. More than <paramref name="maxItems"/> rejects the row.</summary>
    public IReadOnlyList<FieldReader> Objects(string name, int maxItems) =>
        [.. Items(name, maxItems).Select((item, index) => item.ValueKind == JsonValueKind.Object
            ? new FieldReader(item, $"{PathOf(name)}[{index}].", _maxStringLength, Uncertainty)
            : throw RowRejectedException.Invalid(PathOf(name), "contains an item that is not an object"))];

    public IReadOnlyList<string> Texts(string name, int maxItems)
    {
        var result = new List<string>();
        foreach (var item in Items(name, maxItems))
        {
            var text = item.ValueKind == JsonValueKind.String ? Decode(item, name) : null;
            if (string.IsNullOrWhiteSpace(text) || HasControlCharacters(text))
                throw RowRejectedException.Invalid(PathOf(name), "contains an item that is not plain text");
            result.Add(text);
        }
        return result;
    }

    /// <summary>The JSON kind of a field, for the few source fields that come in two documented shapes.</summary>
    public JsonValueKind KindOf(string name) => Find(name)?.ValueKind ?? JsonValueKind.Undefined;

    private IEnumerable<JsonElement> Items(string name, int maxItems)
    {
        if (Find(name) is not { } value) return [];
        if (value.ValueKind != JsonValueKind.Array) throw RowRejectedException.Invalid(PathOf(name), "is not a list");
        return value.GetArrayLength() <= maxItems ? value.EnumerateArray()
            : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{PathOf(name)}' has too many items.", PathOf(name));
    }

    private JsonElement? Find(string name) =>
        _element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private string? Raw(string name)
    {
        if (Find(name) is not { } value) return null;
        if (value.ValueKind != JsonValueKind.String) throw RowRejectedException.Invalid(PathOf(name), "is not text");
        var text = Decode(value, name).Trim();
        return text.Length == 0 ? null : text;
    }

    private string Decode(JsonElement value, string name)
    {
        string text;
        try
        {
            text = value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // An escaped lone surrogate is valid JSON syntax but not valid text.
            throw RowRejectedException.Invalid(PathOf(name), "is not valid Unicode text");
        }
        return text.Length <= _maxStringLength ? text
            : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{PathOf(name)}' is too long.", PathOf(name));
    }

    private static bool HasControlCharacters(string text)
    {
        foreach (var c in text)
            if (char.IsControl(c)) return true;
        return false;
    }
}
