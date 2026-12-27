using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Tenable;
using Cove.Domain.Normalized;
using static Cove.ConnectorTests.Tenable.TenableFixtures;

namespace Cove.ConnectorTests.Tenable;

public class CipherInventoryAttachmentAdapterTests
{
    private const string Attachment = "payroll/payroll-443.cipher-inventory.json";
    private readonly CipherInventoryAttachmentAdapter _adapter = new();

    private Task<List<AdapterRow>> ReadJson(string json, AdapterLimits? limits = null) => _adapter.ReadText(json, Association(), limits);

    [Fact]
    public async Task The_synthetic_attachment_becomes_one_labelled_inventory()
    {
        var record = (await Read(Attachment)).Single<CipherInventoryRecord>();
        Assert.Equal(("synthetic", "synthetic-1", "offered", "scanner"), (record.FormatStatus, record.ParserVersion, record.EvidenceState, record.Method));
        Assert.Equal((ScanId, "payroll.example.test", "198.51.100.20", 443, ScanStart),
            (record.ScanId, record.TargetHostname, record.TargetAddress, record.Port, record.ObservedAt));
        var group = record.Items[2];
        Assert.Equal("keyEstablishment", group.Function);
        Assert.Equal(("X25519MLKEM768", "0x11EC", "TLSv1.3"), (group.Name, group.RawId, group.ProtocolVersion));
        Assert.Contains(record.Uncertainty, u => u.Contains("not verified", StringComparison.Ordinal));

        var again = (await Read(Attachment)).Single<CipherInventoryRecord>();
        Assert.Equal((record.NativeKey, record.SourceRevision, record.ContentDigest), (again.NativeKey, again.SourceRevision, again.ContentDigest));
        // It names the scan result it belongs to without taking over that record's key.
        var result = (await Read("payroll/west-weekly-tls.nessus")).Records<ScanResultRecord>().Single(r => r.PluginId == "277652");
        Assert.Equal(result.NativeKey + "/attachment", record.NativeKey);
        Assert.Equal(result.ScanId, record.ScanId);
    }

    [Theory]
    [InlineData("""{"ciphers":["PLANTED"]}""")]
    [InlineData("""{"layout":"tenable/9","entries":[{"function":"hash","name":"PLANTED"}]}""")]
    [InlineData("""{"entries":[],"layout":"cove.tenable-cipher-inventory/synthetic-1"}""")]
    [InlineData("""{"layout":{"x":[1,2,{"y":"PLANTED"}]}}""")]
    [InlineData("""[{"function":"hash","name":"PLANTED"}]""")]
    [InlineData("{}")]
    [InlineData("\"PLANTED\"")]
    [InlineData("12")]
    public async Task Unknown_layouts_stay_pending_with_nothing_extracted(string json)
    {
        var rows = await ReadJson(json + "\n");
        var record = rows.Single<CipherInventoryRecord>();
        Assert.Equal(("pending", "none", "tested"), (record.FormatStatus, record.ParserVersion, record.EvidenceState));
        Assert.Empty(record.Items);
        Assert.Contains(record.Uncertainty, u => u.StartsWith("items:", StringComparison.Ordinal));
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Theory]
    [InlineData("scanId")]
    [InlineData("port")]
    [InlineData("target")]
    [InlineData(null)]
    public async Task A_document_without_a_stated_association_is_refused(string? missing)
    {
        var options = JsonSerializer.Deserialize<Dictionary<string, object>>(Expected.GetProperty("attachmentOptions").GetRawText())!;
        foreach (var key in options.Keys.Where(k => missing is null || k.StartsWith(missing, StringComparison.Ordinal)).ToList()) options.Remove(key);
        await using var file = File.OpenRead(Repo.Fixture("tenable/" + Attachment));
        var manifest = missing is null ? Adapters.Manifest() : Adapters.Manifest(JsonSerializer.Serialize(options));
        Assert.Equal("missing_field", await Adapters.DocumentError(() => _adapter.ReadAll(file, manifest)));
    }

    [Theory]
    [InlineData("""{"scanId":""}""")]
    [InlineData("""{"port":"443"}""")]
    [InlineData("""{"port":70000}""")]
    [InlineData("""{"targetHostname":"PLANTED name"}""")]
    [InlineData("""{"targetAddress":"1"}""")]
    [InlineData("""{"observedAt":"2026-12-01T03:00:00"}""")]
    [InlineData("""{"PLANTED":"x"}""")]
    public void Unusable_options_are_reported_without_their_values(string json)
    {
        var issue = Assert.Single(_adapter.ValidateConfig(JsonDocument.Parse(json).RootElement));
        Assert.Equal("invalid_value", issue.Code);
        Assert.DoesNotContain(Planted, issue.ToString());
    }

    [Fact]
    public async Task The_scan_time_comes_from_the_attachment_or_manifest_and_is_otherwise_unknown()
    {
        const string json = """{"layout":"cove.tenable-cipher-inventory/synthetic-1","entries":[]}""";
        var unknown = (await ReadJson(json)).Single<CipherInventoryRecord>();
        Assert.Null(unknown.ObservedAt);
        Assert.Contains(unknown.Uncertainty, u => u.StartsWith("observedAt:", StringComparison.Ordinal));
        var stated = (await _adapter.ReadText(json, Adapters.Manifest("""{"scanId":"s","targetAddress":"198.51.100.20","port":0,"observedAt":"2026-12-01T05:00:00+02:00"}"""))).Single<CipherInventoryRecord>();
        Assert.Equal((ScanStart, "+02:00", null), (stated.ObservedAt!.Value, stated.OriginalOffset, stated.Port));
    }

    [Theory]
    [InlineData("", "malformed_document")]
    [InlineData("{\"a\":1", "interrupted_transfer")]
    [InlineData("{\"a\":}", "malformed_document")]
    [InlineData("{} {}", "malformed_document")]
    [InlineData("""{"layout":"cove.tenable-cipher-inventory/synthetic-1"}""", "missing_field")]
    [InlineData("""{"layout":"cove.tenable-cipher-inventory/synthetic-1","entries":[],"entries":[]}""", "malformed_document")]
    [InlineData("""{"layout":"cove.tenable-cipher-inventory/synthetic-1","entries":{}}""", "invalid_value")]
    [InlineData("""{"layout":"cove.tenable-cipher-inventory/synthetic-1","pluginId":"1","entries":[]}""", "invalid_value")]
    public async Task Broken_documents_are_refused(string json, string code) =>
        Assert.Equal(code, await Adapters.DocumentError(() => ReadJson(json)));

    [Fact]
    public async Task Limits_hold_for_known_and_unknown_layouts()
    {
        var deep = new string('[', 40) + new string(']', 40);
        Assert.Equal("limit_exceeded", await Adapters.DocumentError(() => ReadJson(deep)));
        Assert.Equal("limit_exceeded", await Adapters.DocumentError(() => ReadJson("{}" + new string(' ', 100), AdapterLimits.Default with { MaxBytes = 50 })));
        Assert.Equal("limit_exceeded", await Adapters.DocumentError(() => ReadJson($"[\"{new string('x', 60_000)}\"]", AdapterLimits.Default with { MaxLineBytes = 20_000 })));
        Assert.Equal("limit_exceeded", await Adapters.DocumentError(() => ReadJson(Text(Attachment), AdapterLimits.Default with { MaxRecords = 5 })));
        var rows = await _adapter.ReadAll(new TrickleStream(Encoding.UTF8.GetBytes(Text(Attachment)), 1), Association());
        Assert.Equal(Dump(await Read(Attachment)), Dump(rows));
    }

    [Fact]
    public void The_schema_is_titled_synthetic_and_covers_the_allowlist()
    {
        var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas/cove.tenable-cipher-inventory.synthetic-1.schema.json"))).RootElement;
        Assert.StartsWith("SYNTHETIC", schema.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Equal(_adapter.Describe().SupportedSchemaVersions, [schema.GetProperty("properties").GetProperty("layout").GetProperty("const").GetString()!]);
        foreach (var field in _adapter.Describe().FieldAllowlist)
        {
            var parts = field.Split('.');
            var owner = parts.Length == 1 ? schema : schema.GetProperty("$defs").GetProperty(parts[0] == "target" ? "target" : "entry");
            Assert.True(owner.GetProperty("properties").TryGetProperty(parts[^1], out _), field);
        }
    }
}
