using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Cipherazzi;
using Cove.Connectors.Cmdb;
using Cove.Connectors.Observations;

namespace Cove.ConnectorTests;

public class ContractTests
{
    private static readonly IFileAdapter[] All = [new PublisherJsonlAdapter(), new CmdbSnapshotAdapter(), new ObservationBatchAdapter()];

    [Fact]
    public void Descriptors_are_complete_and_register_under_unique_kinds()
    {
        var registry = new AdapterRegistry(All);
        Assert.Equal(["cipherazzi.publisher-jsonl", "cmdb.snapshot", "cove.observations"], registry.List().Select(d => d.Kind));
        Assert.All(registry.List(), d =>
        {
            Assert.NotEmpty(d.SupportedSchemaVersions);
            Assert.NotEmpty(d.AcceptedContentTypes);
            Assert.NotEmpty(d.RecordKinds);
            Assert.NotEmpty(d.EvidenceStates);
            Assert.NotEmpty(d.MinimumPrivileges);
            Assert.NotEmpty(d.HealthCheck);
            Assert.Equal(d.FieldAllowlist.Distinct().Count(), d.FieldAllowlist.Count);
            Assert.NotEmpty(d.FieldAllowlist);
        });
        Assert.Equal(["observed"], registry.Find("cipherazzi.publisher-jsonl")!.Describe().EvidenceStates);
        Assert.Equal(["installed"], registry.Find("cmdb.snapshot")!.Describe().EvidenceStates);
    }

    [Theory]
    [InlineData("cove.observations-1.schema.json")]
    [InlineData("cove.cmdb-snapshot-1.schema.json")]
    [InlineData("cipherazzi.event-1.cove-profile.schema.json")]
    public void Schemas_are_2020_12_and_self_contained(string file)
    {
        var schema = Schema(file);
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema.GetProperty("$schema").GetString());
        var definitions = schema.GetProperty("$defs").EnumerateObject().Select(d => "#/$defs/" + d.Name).ToHashSet();
        Assert.All(References(schema), reference => Assert.Contains(reference, definitions));
    }

    [Fact]
    public void Every_allowlisted_field_is_described_by_its_schema()
    {
        var profile = Schema("cipherazzi.event-1.cove-profile.schema.json");
        foreach (var field in new PublisherJsonlAdapter().Describe().FieldAllowlist)
        {
            var parts = field.Replace("[]", "").Split('.');
            var node = parts.Length == 1 ? profile : profile.GetProperty("$defs").GetProperty(parts[0]);
            AssertPath(node, parts.Length == 1 ? parts : parts[2..], field);
        }
        var batch = Schema("cove.observations-1.schema.json");
        foreach (var field in new ObservationBatchAdapter().Describe().FieldAllowlist)
            if (field.StartsWith("records[].", StringComparison.Ordinal)) AssertPath(batch.GetProperty("$defs").GetProperty("record"), field[10..].Split('.'), field);
            else AssertPath(batch, [field], field);
        var snapshot = Schema("cove.cmdb-snapshot-1.schema.json").GetProperty("$defs");
        foreach (var (table, columns) in CmdbCsvMapping.Tables)
            Assert.All(columns, c => AssertPath(snapshot.GetProperty(table), [c.Field.Split('.')[0]], c.Field));
    }

    private static void AssertPath(JsonElement node, string[] path, string field)
    {
        foreach (var part in path)
        {
            if (node.TryGetProperty("items", out var items)) node = items;
            Assert.True(node.GetProperty("properties").TryGetProperty(part, out node), $"{field} is not in the schema");
        }
    }

    private static JsonElement Schema(string file) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas", file))).RootElement;

    private static IEnumerable<string> References(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.Object => node.EnumerateObject().SelectMany(p => p.Name == "$ref" ? [p.Value.GetString()!] : References(p.Value)),
        JsonValueKind.Array => node.EnumerateArray().SelectMany(References),
        _ => [],
    };
}
