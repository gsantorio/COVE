using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <summary>Allowlisted scalar fields that precede the rows of a streamed JSON document.</summary>
public sealed class EnvelopeText(AdapterLimits limits)
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public void Set(string name, JsonElement value)
    {
        string? text = null;
        try
        {
            text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!.Trim(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };
        }
        catch (InvalidOperationException)
        {
            // Not valid Unicode. Handled with the other unusable values.
        }
        if (text is null || text.Length > limits.MaxStringLength || text.Any(char.IsControl))
            throw new AdapterDocumentException(ErrorCodes.InvalidValue, $"Document field '{name}' is not usable text.");
        if (!_values.TryAdd(name, text))
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"Document field '{name}' is repeated.");
    }

    public string? Get(string name) => _values.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    public string Require(string name) => Get(name) ??
        throw new AdapterDocumentException(ErrorCodes.MissingField, $"Document field '{name}' is missing, or appears after the rows it describes.");

    public void RequireSchema(string expected)
    {
        if (Get("schema") != expected)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, $"The document does not declare schema {expected} before its rows.");
    }
}
