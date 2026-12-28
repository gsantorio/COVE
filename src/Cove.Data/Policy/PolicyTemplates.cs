using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cove.Data.Policy;

/// <param name="Read">False when the document could not be opened. Nothing is taken from it as checked.</param>
public sealed record PolicyTemplateSource(string Publisher, string Title, string Status, DateOnly? Published, string Url, DateOnly? ReadOn, bool Read);
/// <param name="Verified">True when COVE's makers read this in a source on the date given there. No rule rests on one that is false.</param>
public sealed record PolicyTemplateStatement(string Text, string Where, bool Verified);

/// <summary>
/// A starting point for a policy, prepared from published guidance. The files in Policy/Templates hold them, one each, schema
/// <c>cove.policy-template/1</c>. A template judges nothing: using one saves a draft, which people review, change, approve and activate.
/// </summary>
public sealed record PolicyTemplate(string Schema, string Key, int Version, string Name, string Summary, DateOnly PreparedOn, IReadOnlyList<PolicyTemplateSource> Sources,
    IReadOnlyList<PolicyTemplateStatement> Statements, IReadOnlyList<string> NotCovered, PolicyRuleSet Rules)
{
    public const string SchemaId = "cove.policy-template/1";

    /// <summary>Where it comes from. The console says once, above the list, that no starting point is advice; a draft says it in its own reasoning.</summary>
    [JsonIgnore]
    public string Notice => string.Create(CultureInfo.InvariantCulture, $"Prepared {PreparedOn:MMMM d, yyyy} from {string.Join("; ", Sources.Where(s => s.Read).Select(s => s.Title))}.");
}

public static class PolicyTemplates
{
    private static readonly JsonSerializerOptions Json = new(PolicyRuleSet.Json) { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };

    public static IReadOnlyList<PolicyTemplate> All { get; } = Load();

    public static PolicyTemplate? Find(string key) => All.FirstOrDefault(t => t.Key == key);

    private static List<PolicyTemplate> Load()
    {
        var assembly = typeof(PolicyTemplates).Assembly;
        var templates = new List<PolicyTemplate>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Cove.PolicyTemplates.", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var template = JsonSerializer.Deserialize<PolicyTemplate>(stream, Json)!;
            if (template.Schema != PolicyTemplate.SchemaId || template.Rules.Validate() is { Count: > 0 }) throw new InvalidOperationException($"Policy template {name} is not valid.");
            templates.Add(template);
        }
        return templates;
    }

    private const string NotAdvice = "This starting point is not advice, and meeting it is not a statement of compliance.";

    /// <summary>The reasoning saved with a draft, which stays with the policy after it leaves this list: where it came from, what was not checked and what it leaves out.</summary>
    public static string Reasoning(PolicyTemplate t)
    {
        var lines = new List<string> { $"{t.Notice} {NotAdvice}", "Sources: " + string.Join("; ", t.Sources.Select(s => $"{s.Title}, {s.Url} ({(s.Read ? string.Create(CultureInfo.InvariantCulture, $"read on {s.ReadOn:MMMM d, yyyy}") : "not read")})")) + "." };
        if (t.Statements.Where(s => !s.Verified).ToList() is { Count: > 0 } open) lines.Add("Not verified: " + string.Join(" ", open.Select(s => s.Text)));
        lines.Add("Before you activate: " + string.Join(" ", t.NotCovered));
        return string.Join("\n\n", lines);
    }
}
