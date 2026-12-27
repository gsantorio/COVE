using System.Diagnostics.Tracing;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Context;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Normalized;
using Json.Schema;

namespace Cove.BomTests;

public class SchemaBundleTests
{
    private static readonly string Folder = Path.Combine(Repo.Root, "contracts/schemas/cyclonedx");

    public static TheoryData<string> Versions => [.. CycloneDxSchemas.SupportedVersions];

    [Fact]
    public void Bundled_files_match_the_recorded_hashes()
    {
        var recorded = Regex.Matches(File.ReadAllText(Path.Combine(Folder, "README.md")), @"\| `([^`]+)` \| `([0-9a-f]{64})` \|")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var expected = CycloneDxSchemas.Files.SelectMany(v => v.Value.Select(f => $"{v.Key}/{f}")).Append("LICENSE").Order(StringComparer.Ordinal);
        Assert.Equal(expected, recorded.Keys.Order(StringComparer.Ordinal));
        Assert.All(recorded, r => Assert.Equal(r.Value, Canonical.Sha256Hex(File.ReadAllBytes(Path.Combine(Folder, r.Key)))));
    }

    [Theory, MemberData(nameof(Versions))]
    public void Embedded_copies_are_the_checked_in_files(string version) =>
        Assert.All(CycloneDxSchemas.Files[version], file =>
            Assert.Equal(File.ReadAllText(Path.Combine(Folder, version, file)), CycloneDxSchemas.ReadResource(version, file)));

    [Theory]
    [InlineData("payroll-client-1.6.cdx.json", "1.6")]
    [InlineData("payroll-client-1.7.cdx.json", "1.7")]
    public void Payroll_fixtures_satisfy_the_official_schema(string fixture, string version)
    {
        using var document = JsonDocument.Parse(Repo.Fixture("cyclonedx/" + fixture));
        Assert.True(CycloneDxSchemas.For(version).IsValid(document.RootElement));
    }

    [Theory]
    [InlineData("1.6", """{"type":"zzz","name":"x"}""", false)]
    [InlineData("1.6", """{"type":"library"}""", false)]
    [InlineData("1.6", """{"type":"library","name":"x","unknown":1}""", false)]
    [InlineData("1.6", """{"type":"library","name":"x","licenses":[{"license":{"id":"No-Such-License"}}]}""", false)]
    [InlineData("1.6", """{"type":"library","name":"x","isExternal":true}""", false)]
    [InlineData("1.7", """{"type":"library","name":"x","isExternal":true}""", true)]
    [InlineData("1.7", """{"type":"library","name":"x","version":"1","versionRange":"vers:generic/1"}""", false)]
    [InlineData("1.6", """{"type":"cryptographic-asset","name":"x","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"algorithmFamily":"AES"}}}""", false)]
    [InlineData("1.7", """{"type":"cryptographic-asset","name":"x","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"algorithmFamily":"AES"}}}""", true)]
    [InlineData("1.7", """{"type":"cryptographic-asset","name":"x","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"algorithmFamily":"No-Such-Family"}}}""", false)]
    public void Validation_follows_local_references_and_each_version(string version, string component, bool valid)
    {
        using var document = JsonDocument.Parse(Read.Small($"[{component}]", version).ToJsonString());
        Assert.Equal(valid, CycloneDxSchemas.For(version).IsValid(document.RootElement));
    }

    [Theory, MemberData(nameof(Versions))]
    public void Bundles_resolve_without_asking_for_anything_remote(string version)
    {
        var asked = new List<Uri>();
        var bundle = CycloneDxSchemas.Build(version, file => CycloneDxSchemas.ReadResource(version, file), uri =>
        {
            asked.Add(uri);
            return null;
        });
        using var document = JsonDocument.Parse(Repo.Fixture($"cyclonedx/payroll-client-{version}.cdx.json"));
        Assert.True(bundle.IsValid(document.RootElement));
        Assert.Empty(asked);
    }

    [Fact]
    public void A_reference_outside_the_bundle_fails_instead_of_being_fetched()
    {
        // Proves that the hook the previous test relies on does fire.
        var asked = new List<Uri>();
        IBaseDocument? Refuse(Uri uri)
        {
            asked.Add(uri);
            throw new InvalidOperationException("refused");
        }
        Assert.ThrowsAny<Exception>(() =>
        {
            var bundle = CycloneDxSchemas.Build("1.6", file => CycloneDxSchemas.ReadResource("1.6", file)
                .Replace("\"jsf-0.82.schema.json#/definitions/signature\"", "\"https://schemas.example.test/remote.json\"", StringComparison.Ordinal), Refuse);
            using var document = JsonDocument.Parse("""{"bomFormat":"CycloneDX","specVersion":"1.6","signature":{}}""");
            bundle.IsValid(document.RootElement);
        });
        Assert.Contains(asked, uri => uri.Host == "schemas.example.test");
    }

    [Fact]
    public async Task Import_and_export_open_no_connection()
    {
        using var network = new NetworkListener();
        var model = await Read.Model("payroll-client-1.7.cdx.json");
        await Read.Bom("malformed/external-references.cdx.json");
        CycloneDxExporter.Export(model, new ExportOptions("1.6", "network-test", DateTimeOffset.UnixEpoch));
        Assert.Empty(network.Events);

        // Control: the listener does see a name lookup.
        System.Net.Dns.GetHostAddresses("localhost");
        Assert.NotEmpty(network.Events);
    }

    [Fact]
    public async Task Validation_is_safe_in_parallel()
    {
        var bytes = Repo.Fixture("cyclonedx/payroll-client-1.7.cdx.json");
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => Read.Bom(bytes))));
        Assert.Single(results.Select(Read.Everything).Distinct());
    }

    [Theory]
    [InlineData("payroll-context-west.json", true)]
    [InlineData("late-correction.json", true)]
    [InlineData("malformed/duplicate.json", true)]
    [InlineData("malformed/pem-body.json", false)]
    [InlineData("malformed/private-key-field.json", false)]
    [InlineData("malformed/prohibited-document-field.json", false)]
    [InlineData("malformed/bad-date.json", false)]
    [InlineData("malformed/missing-field.json", false)]
    [InlineData("malformed/unlisted-field.json", false)]
    [InlineData("malformed/incompatible-version.json", false)]
    public void Context_schema_agrees_with_the_adapter(string fixture, bool valid)
    {
        var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas/cove.context-1.schema.json")),
            new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        using var document = JsonDocument.Parse(Repo.Fixture("context/" + fixture));
        Assert.Equal(valid, schema.Evaluate(document.RootElement, new EvaluationOptions { RequireFormatValidation = true }).IsValid);
    }

    [Fact]
    public void Context_allowlist_and_schema_list_the_same_fields()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas/cove.context-1.schema.json")));
        var definitions = schema.RootElement.GetProperty("$defs");
        IEnumerable<string> Names(string definition, string list) =>
            definitions.GetProperty(definition).GetProperty("properties").EnumerateObject().Select(p => $"{list}[].{p.Name}");
        var expected = new[] { "schema", "sourceId", "generatedAt" }
            .Concat(Names("supplierStatement", "supplierStatements")).Concat(Names("certificate", "certificates"));
        Assert.Equal(expected.Order(StringComparer.Ordinal), new ContextFileAdapter().Describe().FieldAllowlist.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_allowlisted_component_field_exists_in_the_official_1_7_schema()
    {
        using var schema = JsonDocument.Parse(CycloneDxSchemas.ReadResource("1.7", "bom-1.7.schema.json"));
        var definitions = schema.RootElement.GetProperty("definitions");
        foreach (var field in new CycloneDxAdapter().Describe().FieldAllowlist.Where(f => f.StartsWith("components[].", StringComparison.Ordinal)))
            Assert.True(Exists(definitions.GetProperty("component"), field.Replace("[]", "").Split('.')[1..]), field);

        bool Exists(JsonElement node, ReadOnlySpan<string> path)
        {
            if (node.TryGetProperty("$ref", out var reference) && reference.GetString() is { } target && target.StartsWith("#/definitions/", StringComparison.Ordinal))
                node = definitions.GetProperty(target["#/definitions/".Length..]);
            if (path.Length == 0) return true;
            if (node.TryGetProperty("items", out var items) && Exists(items, path)) return true;
            foreach (var union in new[] { "oneOf", "anyOf" })
                if (node.TryGetProperty(union, out var options))
                    foreach (var option in options.EnumerateArray())
                        if (Exists(option, path)) return true;
            return node.TryGetProperty("properties", out var properties) && properties.TryGetProperty(path[0], out var next) && Exists(next, path[1..]);
        }
    }

    [Fact]
    public void Descriptors_are_complete()
    {
        ISourceAdapter[] adapters = [new CycloneDxAdapter(), new ContextFileAdapter()];
        Assert.Equal(["cove.context", "cyclonedx.json"], new AdapterRegistry(adapters).List().Select(d => d.Kind));
        Assert.All(adapters.Select(a => a.Describe()), d =>
        {
            Assert.NotEmpty(d.SupportedSchemaVersions);
            Assert.NotEmpty(d.RecordKinds);
            Assert.Equal("none", d.DeletionSemantics);
            Assert.Equal(d.FieldAllowlist.Distinct().Count(), d.FieldAllowlist.Count);
        });
        Assert.Equal(["declared"], adapters[0].Describe().EvidenceStates);
        Assert.Equal(["claimed", "declared"], adapters[1].Describe().EvidenceStates);
    }

    /// <summary>Records name lookups, sockets and HTTP requests started by this process while it is active.</summary>
    private sealed class NetworkListener : EventListener
    {
        private List<string>? _events;
        public IReadOnlyList<string> Events => _events ?? [];

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets") EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            if (data.EventName is "RequestStart" or "ResolutionStart" or "ConnectStart") (_events ??= []).Add($"{data.EventSource.Name}/{data.EventName}");
        }
    }
}
