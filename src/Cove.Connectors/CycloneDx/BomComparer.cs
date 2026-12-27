using System.Text.Json.Nodes;
using Cove.Domain.Normalized;

namespace Cove.Connectors.CycloneDx;

/// <summary>One differing field. A null side means the field, or the whole entry, is absent there.</summary>
public sealed record BomDifference(string BomRef, string Field, string? Left, string? Right);

public sealed record BomDiff
{
    /// <summary>Component presence, type, name, version, package identifiers and digests, and which component is described.</summary>
    public required IReadOnlyList<BomDifference> Identities { get; init; }
    public required IReadOnlyList<BomDifference> CryptoProperties { get; init; }
    /// <summary>Nesting, dependency entries and their edges.</summary>
    public required IReadOnlyList<BomDifference> Relationships { get; init; }
    public required IReadOnlyList<BomDifference> Extensions { get; init; }
    /// <summary>Remaining permitted fields, such as licenses and external references.</summary>
    public required IReadOnlyList<BomDifference> Other { get; init; }

    /// <summary>True when nothing FR-18 asks to reconcile differs. <see cref="Other"/> is reported separately.</summary>
    public bool IsEquivalent => Identities.Count + CryptoProperties.Count + Relationships.Count + Extensions.Count == 0;
}

/// <summary>
/// Compares two imported BOMs by bom-ref. Document serial number, version, specification version and time are left out,
/// because a derived BOM always has its own. The order of components, edges and properties does not matter.
/// </summary>
public static class BomComparer
{
    private static readonly string[] IdentityFields = ["type", "name", "version", "group", "purl", "cpe", "hashes"];

    public static BomDiff Compare(BomModel left, BomModel right)
    {
        List<BomDifference> identities = [], crypto = [], relationships = [], extensions = [], other = [];
        static void Check(List<BomDifference> into, string bomRef, string field, string? a, string? b)
        {
            if (!string.Equals(a, b, StringComparison.Ordinal)) into.Add(new(bomRef, field, a, b));
        }

        Check(identities, "", "root", left.Document.RootBomRef, right.Document.RootBomRef);
        Check(identities, "", "artifactDigest", left.Document.ArtifactDigest, right.Document.ArtifactDigest);
        foreach (var (key, a, b) in Pairs(left.Components, right.Components, c => c.BomRef))
        {
            if (a is null || b is null)
            {
                identities.Add(new(key, "component", a?.Name, b?.Name));
                continue;
            }
            Check(relationships, key, "parent", a.ParentBomRef, b.ParentBomRef);
            var (first, second) = (Fields(a), Fields(b));
            foreach (var field in first.Keys.Union(second.Keys).Order(StringComparer.Ordinal))
                Check(IdentityFields.Contains(field) ? identities : field.StartsWith("cryptoProperties", StringComparison.Ordinal) ? crypto : field == "properties" ? extensions : other,
                    key, field, first.GetValueOrDefault(field), second.GetValueOrDefault(field));
        }
        foreach (var (key, a, b) in Pairs(left.Dependencies, right.Dependencies, d => d.Ref))
        {
            if (a is null || b is null) relationships.Add(new(key, "dependency", a?.Ref, b?.Ref));
            Check(relationships, key, "dependsOn", Set(a?.DependsOn), Set(b?.DependsOn));
            Check(relationships, key, "provides", Set(a?.Provides), Set(b?.Provides));
        }
        return new BomDiff { Identities = identities, CryptoProperties = crypto, Relationships = relationships, Extensions = extensions, Other = other };
    }

    private static IEnumerable<(string Key, T? Left, T? Right)> Pairs<T>(IEnumerable<T> left, IEnumerable<T> right, Func<T, string> key) where T : class
    {
        var (a, b) = (left.ToDictionary(key, StringComparer.Ordinal), right.ToDictionary(key, StringComparer.Ordinal));
        return a.Keys.Union(b.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(k => (k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)));
    }

    private static string? Set(IEnumerable<string>? values) =>
        values?.Order(StringComparer.Ordinal).ToList() is { Count: > 0 } list ? string.Join("\n", list) : null;

    /// <summary>Flattens permitted JSON to top-level fields, and the cryptographic properties to one entry per leaf.</summary>
    private static Dictionary<string, string> Fields(BomComponentRecord component)
    {
        var json = component.PermittedJson is { } permitted ? JsonNode.Parse(permitted)!.AsObject() : CycloneDxExporter.Rebuild(component);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in json)
        {
            if (name == "bom-ref" || value is null) continue;
            if (name == "cryptoProperties") Flatten(name, value, result);
            else result[name] = Canonical(value);
        }
        return result;
    }

    private static void Flatten(string path, JsonNode value, Dictionary<string, string> into)
    {
        if (value is not JsonObject o)
        {
            into[path] = value.ToJsonString();
            return;
        }
        foreach (var (name, field) in o)
            if (field is not null) Flatten($"{path}.{name}", field, into);
    }

    /// <summary>Lists such as hashes, licenses and properties are unordered sets of entries.</summary>
    private static string Canonical(JsonNode value) => value is JsonArray list
        ? "[" + string.Join(",", list.Select(i => i?.ToJsonString() ?? "null").Order(StringComparer.Ordinal)) + "]"
        : value.ToJsonString();
}
