using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>State of one sanitizing copy: limits, policy and what was left out. Paths hold schema field names only.</summary>
internal sealed class CopyContext(int maxStringLength, PropertyPolicy? properties)
{
    private readonly Dictionary<(string Path, string Why), int> _omitted = [];

    public int MaxStringLength { get; } = maxStringLength;

    /// <summary>Null on export, where the import has already applied the policy.</summary>
    public PropertyPolicy? Properties { get; } = properties;

    public void Omit(string path, string why) => _omitted[(path, why)] = _omitted.GetValueOrDefault((path, why)) + 1;

    public IEnumerable<(string Path, string Why, int Count)> Omitted => _omitted.Select(o => (o.Key.Path, o.Key.Why, o.Value));
}

/// <summary>
/// Declarative allowlist for one JSON value. Copying keeps only listed fields, in the listed order, so the result does
/// not depend on the sender's property order. Every retained string is checked for length, control characters and secrets.
/// </summary>
internal sealed class PermittedShape
{
    public const string NotAllowlisted = "outside the field allowlist";

    private readonly bool _scalar;
    private readonly int _maxLength;
    private readonly PermittedShape? _items;
    private readonly (string Name, PermittedShape Shape)[] _fields;
    private readonly bool _prohibited;
    private readonly bool _elsewhere;
    private readonly int _maxItems;
    private readonly (string Field, string Value)? _harmlessWhen;
    private readonly bool _place;
    private readonly Func<JsonElement, CopyContext, string?>? _refuseItem;

    private PermittedShape(bool scalar = false, int maxLength = int.MaxValue, PermittedShape? items = null,
        (string, PermittedShape)[]? fields = null, bool prohibited = false, bool elsewhere = false,
        Func<JsonElement, CopyContext, string?>? refuseItem = null, int maxItems = int.MaxValue, (string, string)? harmlessWhen = null, bool place = false) =>
        (_scalar, _maxLength, _items, _fields, _prohibited, _elsewhere, _refuseItem, _maxItems, _harmlessWhen, _place) =
        (scalar, maxLength, items, fields ?? [], prohibited, elsewhere, refuseItem, maxItems, harmlessWhen, place);

    public static readonly PermittedShape Value = new(scalar: true);

    /// <summary>The presence of this field refuses the whole row.</summary>
    public static readonly PermittedShape Prohibited = new(prohibited: true);

    /// <summary>As <see cref="Prohibited"/>, but only left out where the field beside it has this value.</summary>
    public static PermittedShape ProhibitedUnless(string field, string value) => new(prohibited: true, harmlessWhen: (field, value));

    /// <summary>Handled by the caller, so it is neither copied nor reported as left out.</summary>
    public static readonly PermittedShape Elsewhere = new(elsewhere: true);

    public static PermittedShape Text(int maxLength) => new(scalar: true, maxLength: maxLength);
    /// <summary>A path or an address that the caller has checked with <see cref="SensitiveText.IsSensitivePlace"/>: its slashes hold names and no encoded text.</summary>
    public static readonly PermittedShape Place = new(scalar: true, place: true);
    public static PermittedShape List(PermittedShape items, Func<JsonElement, CopyContext, string?>? refuseItem = null, int maxItems = int.MaxValue) =>
        new(items: items, refuseItem: refuseItem, maxItems: maxItems);
    public static PermittedShape Object(params (string, PermittedShape)[] fields) => new(fields: fields);
    /// <summary>A value that is either a plain reference or an object, as in IKEv2 transforms.</summary>
    public static PermittedShape ValueOr(params (string, PermittedShape)[] fields) => new(scalar: true, fields: fields);

    /// <summary>Paths of every field this shape can keep, for the adapter descriptor.</summary>
    public IEnumerable<string> Paths(string prefix)
    {
        if (_scalar) yield return prefix;
        if (_items is not null)
            foreach (var path in _items.Paths(prefix + "[]")) yield return path;
        foreach (var (name, shape) in _fields)
            foreach (var path in shape.Paths(prefix + "." + name)) yield return path;
    }

    /// <summary>Returns null when nothing in the value is permitted.</summary>
    public JsonNode? Copy(JsonElement value, string path, CopyContext context)
    {
        if (_prohibited)
            throw new RowRejectedException(ErrorCodes.ProhibitedContent, $"Field '{path}' holds cryptographic material. Only its type, identifier and size are accepted.", path);
        switch (value.ValueKind)
        {
            case JsonValueKind.Object when _fields.Length > 0:
                return CopyObject(value, path, context);
            case JsonValueKind.Array when _items is not null:
                return CopyList(value, path, context);
            case JsonValueKind.String when _place:
                return JsonValue.Create(value.GetString()!);
            case JsonValueKind.String when _scalar:
                return JsonValue.Create(CheckText(value.GetString()!, path, Math.Min(_maxLength, context.MaxStringLength)));
            case JsonValueKind.Number when _scalar:
                if (value.GetRawText().Length > 32) throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{path}' is too long.", path);
                return JsonValue.Create(value.Clone());
            case JsonValueKind.True or JsonValueKind.False when _scalar:
                return JsonValue.Create(value.GetBoolean());
            default:
                context.Omit(path, NotAllowlisted);
                return null;
        }
    }

    /// <summary>Refuses text that must not be stored. The message never contains the text.</summary>
    public static string CheckText(string text, string path, int maxLength)
    {
        if (text.Length > maxLength) throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{path}' is too long.", path);
        if (text.Any(char.IsControl)) throw RowRejectedException.Invalid(path, "contains control characters");
        return SensitiveText.IsSensitive(text)
            ? throw new RowRejectedException(ErrorCodes.ProhibitedContent, $"Field '{path}' looks like a secret or encoded key material.", path)
            : text;
    }

    private JsonObject? CopyObject(JsonElement value, string path, CopyContext context)
    {
        var result = new JsonObject();
        foreach (var (name, shape) in _fields)
        {
            if (shape._elsewhere || !value.TryGetProperty(name, out var field)) continue;
            if (shape._harmlessWhen is { } when && value.TryGetProperty(when.Field, out var beside) && beside.ValueKind == JsonValueKind.String && beside.ValueEquals(when.Value) && !NamesPrivateKey(field))
                context.Omit(Join(path, name), $"the value of a {when.Value} is not needed");
            else if (shape.Copy(field, Join(path, name), context) is { } copy) result[name] = copy;
        }
        foreach (var property in value.EnumerateObject())
            if (!_fields.Any(f => f.Name == property.Name)) context.Omit(Join(path, property.Name), NotAllowlisted);
        return result.Count > 0 ? result : null;
    }

    /// <summary>A private key that calls itself public is still refused.</summary>
    private static bool NamesPrivateKey(JsonElement value) => value.ValueKind != JsonValueKind.String || value.GetString()!.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase);

    private JsonArray? CopyList(JsonElement value, string path, CopyContext context)
    {
        var result = new JsonArray();
        foreach (var item in value.EnumerateArray())
        {
            if (result.Count >= _maxItems) context.Omit(path, $"only the first {_maxItems} are kept");
            else if (_refuseItem?.Invoke(item, context) is { } why) context.Omit(path, why);
            else if (_items!.Copy(item, path + "[]", context) is { } copy) result.Add(copy);
        }
        return result.Count > 0 || value.GetArrayLength() == 0 ? result : null;
    }

    private static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;
}
