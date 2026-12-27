using System.Text.Json;
using Cove.Connectors;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Facts;
using Cove.Domain.Normalized;
using Json.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.ConnectorTests.Facts;

/// <summary>Holds the shared allowlist, the adapter's rules, the JSON Schema and the CSV templates together.</summary>
public class FactContractTests
{
    private static readonly string SchemaText = File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas/cove.facts-1.schema.json"));
    private static readonly Lazy<JsonSchema> Schema = new(() => JsonSchema.FromText(SchemaText));
    private static readonly JsonElement Definitions = JsonDocument.Parse(SchemaText).RootElement.GetProperty("$defs");
    private static readonly string Templates = Path.Combine(Repo.Root, "contracts/templates/facts");

    public static TheoryData<string> Kinds() => new(FactKinds.Attributes.Keys);
    public static TheoryData<string, bool> SchemaCases()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var file in FactFixtures.Malformed.EnumerateObject())
            if (file.Name.EndsWith(".json", StringComparison.Ordinal) && file.Name != "truncated.json")
                cases.Add(file.Name, file.Value.TryGetProperty("schemaRejects", out var rejects) && rejects.GetBoolean());
        return cases;
    }

    private static bool Valid(string path) => Schema.Value.Evaluate(JsonDocument.Parse(FactFixtures.Bytes(path)).RootElement).IsValid;

    [Fact]
    public void The_schema_accepts_the_good_fixture() => Assert.True(Valid("west/facts.json"));

    [Theory]
    [MemberData(nameof(SchemaCases))]
    public void The_schema_refuses_what_it_can_express(string path, bool rejects) => Assert.Equal(!rejects, Valid("malformed/" + path));

    /// <summary>A file with several bad rows is refused for the first one, so each row is also tried alone.</summary>
    [Theory]
    [InlineData("key-material.json")]
    [InlineData("bad-values.json")]
    [InlineData("promoted-state.json")]
    public async Task The_schema_and_the_adapter_agree_on_each_bad_row(string path)
    {
        var rows = await FactFixtures.Read("malformed/" + path);
        var document = JsonDocument.Parse(FactFixtures.Bytes("malformed/" + path)).RootElement;
        var facts = document.GetProperty("facts").EnumerateArray().ToList();
        Assert.Equal(facts.Count, rows.Count);
        foreach (var (fact, row) in facts.Zip(rows))
        {
            // The schema knows the shape of a date, not the calendar.
            if (row.Rejection?.Field == "validFrom") continue;
            var alone = JsonSerializer.SerializeToElement(new { schema = "cove.facts/1", sourceId = "s", generatedAt = "2026-12-01T18:00:00Z", facts = new[] { fact } });
            Assert.Equal(row.Record is not null, Schema.Value.Evaluate(alone).IsValid);
        }
    }

    [Fact]
    public void There_is_one_definition_and_one_template_for_every_kind_and_no_other()
    {
        var kinds = FactKinds.Attributes.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(15, kinds.Count);
        Assert.Equal(kinds, FactTemplates.Rules.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(kinds.SelectMany(k => new[] { k + ".csv", k + ".example.csv" }).Order(StringComparer.Ordinal),
            Directory.GetFiles(Templates).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        var listed = JsonDocument.Parse(SchemaText).RootElement.GetProperty("properties").GetProperty("facts").GetProperty("items").GetProperty("oneOf");
        Assert.Equal(kinds.Select(k => "#/$defs/" + k), listed.EnumerateArray().Select(r => r.GetProperty("$ref").GetString()!).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Template_and_schema_carry_exactly_the_allowlist(string kind)
    {
        string[] header = ["kind", "id", "subjectType", "subjectKey", "product", "release", "validFrom", "validTo", "reference", "evidenceState", .. FactKinds.Attributes[kind]];
        Assert.Equal(string.Join(',', header) + "\r\n", File.ReadAllText(Path.Combine(Templates, kind + ".csv")));
        Assert.Equal(header, FactTemplates.Columns(kind));

        var definition = Definitions.GetProperty(kind);
        var attributes = definition.GetProperty("properties").GetProperty("attributes");
        Assert.False(definition.GetProperty("additionalProperties").GetBoolean());
        Assert.False(attributes.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(FactKinds.Attributes[kind], Names(attributes.GetProperty("properties")));
        Assert.Equal([.. FactTemplates.FixedColumns, "attributes"], Names(definition.GetProperty("properties")));
        Assert.Equal(kind, definition.GetProperty("properties").GetProperty("kind").GetProperty("const").GetString());

        var rule = FactTemplates.Rules[kind];
        Assert.Equal(rule.Subjects, Words(definition.GetProperty("properties").GetProperty("subjectType")));
        Assert.Equal(FactTemplates.PermittedStates(kind), Words(definition.GetProperty("properties").GetProperty("evidenceState")));
        var required = attributes.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(n => n.GetString()!) : [];
        Assert.Equal(rule.Required.Where(r => r is not ("product" or "release")), required);
        foreach (var name in FactKinds.Attributes[kind])
            Assert.Equal("#/$defs/" + (FactTemplates.Vocabularies.ContainsKey(name) ? name : FactTemplates.Dates.Contains(name) ? "date"
                : FactTemplates.Booleans.Contains(name) ? "trueOrFalse" : FactTemplates.WholeNumbers.Contains(name) ? "wholeNumber"
                : FactTemplates.Digests.Contains(name) ? "sha256" : FactTemplates.KeyReferences.Contains(name) ? "keyLocator" : "text"),
                attributes.GetProperty("properties").GetProperty(name).GetProperty("$ref").GetString());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task The_filled_in_example_is_accepted(string kind)
    {
        var rows = await FactFixtures.ReadCsv(await File.ReadAllTextAsync(Path.Combine(Templates, kind + ".example.csv")));
        Assert.Equal(kind, Assert.Single(rows.Records()).FactKind);
    }

    [Fact]
    public void Rules_name_only_allowlisted_attributes_and_vocabularies_match_the_schema()
    {
        var all = FactKinds.Attributes.Values.SelectMany(a => a).ToHashSet();
        Assert.All(FactTemplates.Vocabularies.Keys.Concat(FactTemplates.Dates).Concat(FactTemplates.Booleans).Concat(FactTemplates.WholeNumbers)
            .Concat(FactTemplates.Digests).Concat(FactTemplates.KeyReferences), name => Assert.Contains(name, all));
        foreach (var (kind, rule) in FactTemplates.Rules)
            Assert.All(rule.Required.Concat(rule.Discriminator).Concat(rule.Expected).Where(n => n is not ("product" or "release")), name => Assert.Contains(name, FactKinds.Attributes[kind]));
        foreach (var (name, words) in FactTemplates.Vocabularies) Assert.Equal(words, Words(Definitions.GetProperty(name)));
        Assert.DoesNotContain(all.Concat(FactTemplates.FixedColumns), FactKinds.LooksSecret);
    }

    [Fact]
    public void The_adapter_registers_itself_and_describes_every_field()
    {
        // The test project has no service container of its own, so the registrations are read instead of resolved.
        var services = new Registrations();
        services.AddCoveConnectors();
        Assert.Single(services, s => s.ServiceType == typeof(ISourceAdapter) && s.ImplementationType == typeof(FactFileAdapter));
        var descriptor = new FactFileAdapter().Describe();
        Assert.Equal(["claimed", "declared", "tested"], descriptor.EvidenceStates);
        Assert.Equal([RecordKinds.EvidenceFact], descriptor.RecordKinds);
        Assert.Equal(descriptor.FieldAllowlist.Distinct().Count(), descriptor.FieldAllowlist.Count);
        Assert.Equal("none", descriptor.DeletionSemantics);
    }

    private sealed class Registrations : List<ServiceDescriptor>, IServiceCollection;
    private static IEnumerable<string> Names(JsonElement node) => node.EnumerateObject().Select(p => p.Name);
    private static IEnumerable<string> Words(JsonElement node) => node.GetProperty("enum").EnumerateArray()
        .Where(v => v.ValueKind == JsonValueKind.String && v.GetString() != "").Select(v => v.GetString()!);
}
