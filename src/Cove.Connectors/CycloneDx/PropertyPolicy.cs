using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>Which extension properties a BOM import keeps, by name prefix.</summary>
public sealed class PropertyPolicy
{
    /// <summary>Version of the built-in list. Change it whenever <see cref="DefaultPrefixes"/> changes.</summary>
    public const string Version = "cove.cyclonedx-properties/1";
    public const string Option = "allowedPropertyPrefixes";
    public static readonly IReadOnlyList<string> DefaultPrefixes = ["cdx:", "cove:"];

    private const int MaxAdditions = 20;
    private static readonly Regex Prefix = new("^[A-Za-z][A-Za-z0-9._:-]{0,62}:$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private readonly IReadOnlyList<string> _prefixes;

    private PropertyPolicy(IReadOnlyList<string> prefixes) => _prefixes = prefixes;

    public static PropertyPolicy Default { get; } = new(DefaultPrefixes);

    /// <summary>A name must match a prefix and must not announce a secret.</summary>
    public bool Allows(string name) =>
        _prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) && !SensitiveText.NamesSecret(name);

    public static IReadOnlyList<ConfigIssue> Validate(JsonElement? options) => ConfigCheck.Object(options, [Option], (_, value) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= MaxAdditions &&
        value.EnumerateArray().All(p => p.ValueKind == JsonValueKind.String && Prefix.IsMatch(p.GetString()!))
            ? null
            : new ConfigIssue(Option, ErrorCodes.InvalidValue, $"Setting '{Option}' must list at most {MaxAdditions} name prefixes, each ending with a colon."));

    public static PropertyPolicy From(JsonElement? options)
    {
        if (Validate(options) is [var issue, ..]) throw new AdapterDocumentException(issue.Code, issue.SafeMessage);
        if (options is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty(Option, out var added)) return Default;
        return new PropertyPolicy([.. DefaultPrefixes, .. added.EnumerateArray().Select(p => p.GetString()!)]);
    }
}
