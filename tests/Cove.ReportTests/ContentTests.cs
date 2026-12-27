using System.Text.Json;
using Cove.Data.Queries;
using Cove.Reporting;
using Cove.Reporting.Writers;
using Json.Schema;

namespace Cove.ReportTests;

public sealed class ContentTests
{
    private static JsonElement Json(byte[] bytes) => JsonDocument.Parse(bytes).RootElement;
    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Cove.sln"))) dir = dir.Parent;
        return Path.Combine(dir.FullName, relative);
    }

    [Fact]
    public void Json_keeps_metrics_apart_and_writes_null_for_a_rate_without_a_denominator()
    {
        var root = Json(JsonReportWriter.Write(new ReportDocument(TestData.Metadata(ReportKinds.ExecutiveReadiness, "json"), ReportBuilders.Executive(TestData.Executive(flows: 0)), null)));
        var sections = root.GetProperty("sections").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!);
        Assert.Equal("cove.report/1", root.GetProperty("schema").GetString());
        foreach (var (section, metric) in new[] { ("discoveryCoverage", "fullCoverage"), ("serviceCapability", "offeredRate"), ("observedAdoption", "pqRate"), ("confirmedEstablishment", "pqRate"), ("authentication", "pqRate") })
        {
            var rate = sections[section].GetProperty("metrics").GetProperty(metric);
            Assert.Equal(JsonValueKind.Null, rate.GetProperty("rate").ValueKind);
            Assert.Equal(0, rate.GetProperty("denominator").GetInt32());
        }
        Assert.True(sections.ContainsKey("policyResults"));
    }

    [Fact]
    public void Every_format_carries_complete_metadata()
    {
        var metadata = Json(JsonReportWriter.Write(TestData.Document("json"))).GetProperty("metadata");
        foreach (var name in new[] { "reportId", "kind", "site", "window", "dataCutoff", "sources", "policies", "registryVersion", "audience", "exclusions", "filters", "stateBasis", "generatedAt", "generator", "notice", "truncated" })
            Assert.True(metadata.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null, name);
        Assert.Equal("UTC", metadata.GetProperty("window").GetProperty("timezone").GetString());
        Assert.Equal("synthetic demo data", metadata.GetProperty("notice").GetString());
        // A source that never ran is listed with no date, not left out.
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("sources")[1].GetProperty("lastGoodRunAt").ValueKind);
    }

    [Fact]
    public void Untested_endpoints_and_unknown_selections_are_listed()
    {
        var window = new WindowDto(TestData.From, TestData.To, TestData.To);
        var capability = new CapabilityDto(window, 0, 0, 0, 1, 1, Rate.Of(0, 1), [new(TestData.Id(30), "benefits.example.test", 443, "gw", null, null, "untested", [], [], "No scan has tested this server address yet.")], "Definition.");
        var sections = ReportBuilders.EvidenceRegister(new EvidenceRegisterData([], 0, capability, new Dictionary<Guid, string>(), new Dictionary<Guid, string>()));
        var scanner = (TableSection)sections.Single(s => s.Key == "scannerEvidence");
        Assert.Equal("untested", scanner.Rows.Single()[5]);
        Assert.Equal(0, ((MetricSection)sections.Single(s => s.Key == "observationCounts")).Metrics.Single(m => m.Key == "unknown").Value);
    }

    [Fact]
    public void Inventory_matches_its_published_schema_and_is_stable()
    {
        var (content, rows) = InventoryExport.Write(TestData.Inventory());
        var schema = JsonSchema.FromFile(RepoFile("contracts/schemas/cove.inventory-export-1.schema.json"));
        var result = schema.Evaluate(Json(content), new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        Assert.True(result.IsValid, string.Join("\n", result.Details!.Where(d => d.Errors is not null).SelectMany(d => d.Errors!.Select(e => d.InstanceLocation + ": " + e.Value))));
        Assert.Equal(11, rows);
        // The order in which rows were loaded does not matter.
        var data = TestData.Inventory();
        Assert.Equal(content, InventoryExport.Write(data with { Assets = [.. data.Assets.Reverse()] }).Content);
    }

    [Fact]
    public void Inventory_relationships_resolve_and_carry_evidence()
    {
        var root = Json(InventoryExport.Write(TestData.Inventory()).Content);
        var ids = new[] { "systems", "services", "segments", "assets", "endpoints", "software", "certificates", "boms" }.SelectMany(k => root.GetProperty(k).EnumerateArray()).Select(x => x.GetProperty("id").GetString()).ToHashSet();
        var links = root.GetProperty("relationships").EnumerateArray().ToList();
        foreach (var link in links.Where(l => l.GetProperty("fromKind").GetString() != "sourceRecord"))
        {
            Assert.Contains(link.GetProperty("fromId").GetString(), ids);
            if (link.GetProperty("toKind").GetString() != "observation") Assert.Contains(link.GetProperty("toId").GetString(), ids);
        }
        Assert.Equal(links.Count, links.Select(l => l.GetProperty("id").GetString()).Distinct().Count());
        Assert.Equal(TestData.Id(300).ToString(), links.First(l => l.GetProperty("type").GetString() == "segmentOfService").GetProperty("evidenceId").GetString());
    }

    [Fact]
    public void File_names_come_from_the_catalogue_and_the_job_number_only()
    {
        Assert.Equal("cove-executive-readiness-rpt-000042.pdf", ReportCatalog.FileName(ReportKinds.ExecutiveReadiness, "pdf", 42));
        foreach (var kind in ReportCatalog.All) foreach (var format in kind.Formats) Assert.Matches("^[a-z0-9-]+\\.(pdf|xlsx|zip|json)$", ReportCatalog.FileName(kind.Kind, format, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportCatalog.FileName("../../etc/passwd", "pdf", 1));
    }

    [Fact]
    public void Filters_are_allowlisted_per_kind()
    {
        Assert.Equal("invalid_filter", Assert.Throws<ReportException>(() => ReportCatalog.NormalizeFilters(ReportKinds.Inventory, new Dictionary<string, string?> { ["search"] = "x" })).Code);
        Assert.Equal("invalid_filter", Assert.Throws<ReportException>(() => ReportCatalog.NormalizeFilters(ReportKinds.EvidenceRegister, new Dictionary<string, string?> { ["serviceId"] = "not-a-guid" })).Code);
        Assert.Equal("active", ReportCatalog.NormalizeFilters(ReportKinds.OwnerActions, null)["status"]);
        Assert.Equal("all", ReportCatalog.NormalizeFilters(ReportKinds.OwnerActions, new Dictionary<string, string?> { ["status"] = "all", ["result"] = "" })["status"]);
    }

    [Fact]
    public async Task Store_keeps_sites_apart_and_refuses_paths()
    {
        var root = Directory.CreateTempSubdirectory("cove-reports-").FullName;
        try
        {
            var store = new DirectoryReportStore(root);
            var saved = await store.SaveAsync(TestData.Id(1), [1, 2, 3], CancellationToken.None);
            Assert.Equal([1, 2, 3], await store.ReadAsync(TestData.Id(1), saved.Reference, CancellationToken.None));
            Assert.Null(await store.ReadAsync(TestData.Id(2), saved.Reference, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => store.ReadAsync(TestData.Id(1), "../" + saved.Reference[3..], CancellationToken.None));
            Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            Assert.StartsWith(Path.Combine(root, "reports"), Directory.GetFiles(root, "*", SearchOption.AllDirectories)[0], StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }
}
