using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Context;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Normalized;

namespace Cove.BomTests;

internal static class Repo
{
    public static string Root { get; } = Find();
    public static byte[] Fixture(string path) => File.ReadAllBytes(Path.Combine(Root, "fixtures", path));

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Cove.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

internal static class Read
{
    public static async Task<List<AdapterRow>> Rows(IFileAdapter adapter, Stream content, AdapterLimits? limits = null, string? options = null,
        long? resumeAfter = null, string? sha256 = null, int? expectedRecords = null)
    {
        var manifest = new FileManifest
        {
            SourceCode = "test",
            Options = options is null ? null : JsonDocument.Parse(options).RootElement,
            ExpectedSha256 = sha256,
            ExpectedRecords = expectedRecords,
        };
        var rows = new List<AdapterRow>();
        await foreach (var row in adapter.ReadAsync(content, manifest, limits ?? AdapterLimits.Default, resumeAfter)) rows.Add(row);
        return rows;
    }

    public static Task<List<AdapterRow>> Bom(byte[] json, AdapterLimits? limits = null, string? options = null, long? resumeAfter = null) =>
        Rows(new CycloneDxAdapter(), new MemoryStream(json), limits, options, resumeAfter);

    public static Task<List<AdapterRow>> Bom(string fixture, AdapterLimits? limits = null, string? options = null) =>
        Bom(Repo.Fixture("cyclonedx/" + fixture), limits, options);

    public static Task<List<AdapterRow>> Bom(JsonNode document, AdapterLimits? limits = null, string? options = null) =>
        Bom(Encoding.UTF8.GetBytes(document.ToJsonString()), limits, options);

    public static async Task<BomModel> Model(byte[] json) => Model(await Bom(json));
    public static async Task<BomModel> Model(string fixture) => Model(await Bom(fixture));
    public static BomModel Model(IEnumerable<AdapterRow> rows) => BomModel.From(rows.Select(r => r.Record).OfType<NormalizedRecord>());

    public static Task<List<AdapterRow>> Context(string fixture) =>
        Rows(new ContextFileAdapter(), new MemoryStream(Repo.Fixture("context/" + fixture)));

    /// <summary>Runs a read that must refuse the whole document and returns the error.</summary>
    public static async Task<AdapterDocumentException> Refused(Func<Task> read) => await Assert.ThrowsAsync<AdapterDocumentException>(read);

    public static BomComponentRecord Component(this BomModel model, string bomRef) => model.Components.Single(c => c.BomRef == bomRef);

    /// <summary>A small valid 1.6 document around the given components.</summary>
    public static JsonObject Small(string components, string spec = "1.6", string dependencies = "[]") => JsonNode.Parse($$"""
        { "bomFormat": "CycloneDX", "specVersion": "{{spec}}", "serialNumber": "urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a1ffff", "version": 1,
          "metadata": { "timestamp": "2026-11-15T09:30:00Z", "component": { "type": "application", "bom-ref": "app", "name": "App" } },
          "components": {{components}}, "dependencies": {{dependencies}} }
        """)!.AsObject();

    /// <summary>Everything the adapter produced, as text, for absence checks.</summary>
    public static string Everything(IEnumerable<AdapterRow> rows) => string.Join("\n", rows.Select(r =>
        $"{r.RowLocator}|{r.Rejection}|{(r.Record is { } record ? Canonical.Serialize(record) : "")}|{r.Record}"));
}
