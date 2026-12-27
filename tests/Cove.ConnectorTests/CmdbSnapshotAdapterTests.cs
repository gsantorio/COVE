using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Cmdb;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests;

public class CmdbSnapshotAdapterTests
{
    private static readonly CmdbSnapshotAdapter Adapter = new();

    private static string Document(string table, string row, string complete = "true") =>
        $$$"""{"schema":"cove.cmdb-snapshot/1","instance":"cmdb.example.test","exportedAt":"2026-12-01T05:30:00Z","complete":{{{complete}}},"site":"west","tables":{"{{{table}}}":[{{{row}}}]}}""";

    /// <summary>The shape tools/export/cmdb-export.sh writes: references with id and name, every other field plain.</summary>
    [Fact]
    public async Task Output_of_the_export_script_is_read_whole()
    {
        var rows = await Adapters.ReadFixture("cmdb/table-api-export.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var records = rows.Select(r => r.Record!).ToList();
        var asset = records.OfType<AssetRecord>().Single();
        Assert.Equal(("server", "West campus"), (asset.AssetClass, asset.StatedSiteCode));
        Assert.Equal("Dana Example", records.OfType<SystemRecord>().Single().Owner!.Name);
        Assert.Equal(asset.NativeKey, records.OfType<DeploymentRecord>().Single().AssetNativeKey);
        Assert.Equal("Depends on::Used by", records.OfType<RelationshipRecord>().Single().RelationType);
    }

    [Fact]
    public async Task West_snapshot_maps_all_tables()
    {
        var records = (await Adapters.ReadFixture("payroll/west/cmdb-snapshot.json")).Select(r => r.Record!).ToList();
        var system = records.OfType<SystemRecord>().Single(s => s.Name == "Payroll");
        Assert.Equal(("Dana Whitfield", "Payroll Platform", true, "west"), (system.Owner!.Name, system.Owner.SupportGroup, system.HighValue, system.StatedSiteCode));
        Assert.Equal(32, system.Owner.Reference!.Length);
        Assert.Equal(("14", "source", 14L), (system.SourceRevision, system.RevisionMethod, system.RevisionOrder));
        Assert.Equal(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero), system.ObservedAt);

        var service = records.OfType<ServiceRecord>().Single(s => s.Name == "Payroll");
        Assert.Equal(system.NativeKey, service.SystemNativeKey);
        var assets = records.OfType<AssetRecord>().ToDictionary(a => a.Name);
        var gateway = assets["gw-payroll-01"];
        Assert.Equal("gateway", gateway.AssetClass);
        Assert.Equal(new EndpointSpec("payroll.example.test", 443, "TCP", "TLS"), Assert.Single(gateway.Endpoints));
        Assert.Equal(["gw-payroll-01.west.example.test"], gateway.Hostnames);
        Assert.Equal(10, assets.Values.Count(a => a is { AssetClass: "workstation", ClientGroup: "payroll-clients" }));

        var segments = records.OfType<ServiceSegmentRecord>().Where(s => s.ServiceNativeKey == service.NativeKey).OrderBy(s => s.Sequence).ToList();
        Assert.Equal(("payroll-clients", null, gateway.NativeKey), (segments[0].InitiatorClientGroup, segments[0].InitiatorAssetNativeKey, segments[0].TargetAssetNativeKey));
        Assert.Equal((null, gateway.NativeKey, assets["app-payroll-01"].NativeKey), (segments[1].InitiatorClientGroup, segments[1].InitiatorAssetNativeKey, segments[1].TargetAssetNativeKey));
        Assert.Equal(new EndpointSpec("app-payroll-01.west.example.test", 8443, "TCP", "TLS"), segments[1].TargetEndpoint);

        var java17 = records.OfType<DeploymentRecord>().Where(d => d.Release == "17.0.9").Select(d => d.AssetNativeKey);
        Assert.Equal(new[] { "ws-017", "ws-018", "ws-019" }.Select(n => assets[n].NativeKey), java17);
        Assert.All(records.OfType<DeploymentRecord>(), d => Assert.Equal(EvidenceState.Installed, d.EvidenceState));
        Assert.Equal("Depends on::Used by", records.OfType<RelationshipRecord>().First().RelationType);
    }

    [Fact]
    public async Task Sites_do_not_share_any_native_key()
    {
        var west = (await Adapters.ReadFixture("payroll/west/cmdb-snapshot.json")).Select(r => r.Record!.NativeKey);
        var east = (await Adapters.ReadFixture("payroll/east/cmdb-snapshot.json")).Select(r => r.Record!.NativeKey);
        Assert.Empty(west.Intersect(east));
    }

    [Fact]
    public async Task Without_a_modification_count_the_revision_is_the_content_digest()
    {
        var asset = (await Adapter.ReadText(Document("cmdb_ci", """{"sys_id":"a1","name":"host"}"""))).Single<AssetRecord>();
        Assert.Equal((asset.ContentDigest, "digest", null), (asset.SourceRevision, asset.RevisionMethod, asset.RevisionOrder));
        Assert.Null(asset.ObservedAt);
        Assert.Contains(asset.Uncertainty, r => r.StartsWith("observedAt:", StringComparison.Ordinal));
        Assert.Contains(asset.Uncertainty, r => r.StartsWith("assetClass:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Non_utc_update_times_keep_their_original_offset()
    {
        var asset = (await Adapter.ReadText(Document("cmdb_ci", """{"sys_id":"a1","name":"host","sys_updated_on":"2026-11-20T08:00:00.1234567-05:00"}"""))).Single<AssetRecord>();
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 13, 0, 0, TimeSpan.Zero).AddTicks(1_234_567), asset.ObservedAt);
        Assert.Equal("-05:00", asset.OriginalOffset);
    }

    [Theory]
    [InlineData("cmdb_ci", """{"sys_id":"a1"}""", "missing_field", "name")]
    [InlineData("cmdb_ci", """{"sys_id":"a1","name":"SENSITIVE","ip_address":"SENSITIVE"}""", "invalid_value", "ip_address")]
    [InlineData("cmdb_ci", """{"sys_id":"a1","name":"n","sys_updated_on":"2026-11-20T08:00:00"}""", "invalid_value", "sys_updated_on")]
    [InlineData("cmdb_ci", """{"sys_id":"a1","name":"n","u_endpoints":[{"hostname":"h","port":0,"transport":"TCP"}]}""", "invalid_value", "u_endpoints[0].port")]
    [InlineData("cmdb_sam_sw_install", """{"sys_id":"a1","display_name":"SENSITIVE"}""", "missing_field", "installed_on")]
    [InlineData("cmdb_rel_ci", """{"sys_id":"a1","parent":"p","child":"c"}""", "missing_field", "type")]
    [InlineData("service_segments", """{"service":"s","sequence":1,"name":"n","target_ci":"t","target_port":443,"target_transport":"TCP"}""", "missing_field", "initiator_ci")]
    [InlineData("service_segments", """{"service":"s","sequence":1,"name":"n","target_ci":"t","target_port":443,"target_transport":"TCP","initiator_ci":"i","initiator_client_group":"g"}""", "invalid_value", "initiator_client_group")]
    [InlineData("cmdb_ci", "7", "malformed_row", null)]
    public async Task Bad_rows_are_rejected_by_field_without_echoing_values(string table, string row, string code, string? field)
    {
        var rejection = Assert.Single(await Adapter.ReadText(Document(table, row))).Rejection!;
        Assert.Equal((code, field), (rejection.Code, rejection.Field));
        Assert.DoesNotContain("SENSITIVE", rejection.SafeMessage);
    }

    [Fact]
    public async Task Documents_that_cannot_be_trusted_as_a_whole_are_refused()
    {
        const string Row = """{"sys_id":"a1","name":"host"}""";
        Task<string> Error(string text, FileManifest? manifest = null, AdapterLimits? limits = null) =>
            Adapters.DocumentError(() => Adapter.ReadText(text, manifest, limits));
        var good = Document("cmdb_ci", Row);

        Assert.Equal(ErrorCodes.UnsupportedSchema, await Error(Document("sys_user", Row)));
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Error("""{"tables":{"cmdb_ci":[]},"schema":"cove.cmdb-snapshot/1"}"""));
        Assert.Equal(ErrorCodes.MissingField, await Error(good.Replace("\"instance\"", "\"other\"")));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error("[]"));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error(good + "{}"));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(""));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(good, Adapters.Manifest() with { ExpectedRecords = 2 }));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(good, Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(Document("cmdb_ci", Row + "," + Row), limits: AdapterLimits.Default with { MaxRecords = 1 }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(good.Replace("\"host\"", "[[[[[[1]]]]]]"), limits: AdapterLimits.Default with { MaxJsonDepth = 6 }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(good.Replace("host", new string('x', 60_000)), limits: AdapterLimits.Default with { MaxLineBytes = 1000 }));
        // An incomplete export must not be able to retire what it omits.
        Assert.Equal(ErrorCodes.InvalidValue, await Error(Document("cmdb_ci", Row, "false"), Adapters.Manifest() with { CompleteSnapshot = true }));
        Assert.Single(await Adapter.ReadText(Document("cmdb_ci", Row, "false")));
        Assert.Single(await Adapter.ReadText(good, Adapters.Manifest() with { CompleteSnapshot = true, ExpectedRecords = 1 }));
    }

    [Fact]
    public async Task Json_rows_are_yielded_while_the_document_is_still_arriving()
    {
        const string Row = """{"sys_id":"a1","name":"host","os":"Linux"}""";
        var content = Encoding.UTF8.GetBytes(Document("cmdb_ci", string.Join(',', Enumerable.Repeat(Row, 5000))));
        var stream = new TrickleStream(content, 100);
        await using var rows = Adapter.ReadAsync(stream, Adapters.Manifest(), AdapterLimits.Default).GetAsyncEnumerator();
        for (var row = 1; row <= 50; row++)
        {
            Assert.True(await rows.MoveNextAsync());
            Assert.InRange(stream.Served, 0, 400 + (row * (Row.Length + 1)));
        }
        Assert.InRange(stream.LargestRequest, 1, 64 * 1024);
        Assert.Equal(5000, (await Adapter.ReadAll(new TrickleStream(content, 7))).Count(r => r.Record is not null));
    }

    [Fact]
    public async Task Csv_rows_map_like_json_rows()
    {
        var manifest = Adapters.Manifest("""{"table":"cmdb_ci_business_app","mapping":"cove.cmdb-csv/1","site":"west"}""") with { ContentType = "text/csv" };
        var rows = await Adapter.ReadText("sys_id,name,owned_by,owned_by_name,support_group_name,sys_mod_count,ignored\n" +
            "a1,\"Payroll, \"\"West\"\"\nPrimary\",u1,Dana Whitfield,Payroll Platform,3,x\n" +
            "a2,Timekeeping,u2,,,,x", manifest);
        // A line break inside a quoted name is a control character, so the row is refused rather than altered.
        Assert.Equal((ErrorCodes.InvalidValue, "line:2"), (rows[0].Rejection!.Code, rows[0].RowLocator));
        var system = Assert.IsType<SystemRecord>(rows[1].Record);
        Assert.Equal(("line:4", "Timekeeping", "u2", "west"), (system.RowLocator, system.Name, system.Owner!.Reference, system.StatedSiteCode));

        var json = (await Adapter.ReadText(Document("cmdb_ci_business_app",
            """{"sys_id":"a1","name":"Payroll","owned_by":{"value":"u1","display_value":"Dana Whitfield"},"sys_mod_count":"3"}"""))).Single<SystemRecord>();
        var csv = (await Adapter.ReadText("sys_id,name,owned_by,owned_by_name,sys_mod_count\r\na1,Payroll,u1,Dana Whitfield,3\r\n", manifest)).Single<SystemRecord>();
        Assert.Equal(json.ContentDigest, csv.ContentDigest);
    }

    [Fact]
    public async Task Csv_document_errors()
    {
        var manifest = Adapters.Manifest("""{"table":"cmdb_rel_ci"}""") with { Format = "csv" };
        Task<string> Error(string text, FileManifest? m = null) => Adapters.DocumentError(() => Adapter.ReadText(text, m ?? manifest));
        const string Header = "sys_id,parent,child,type\n";
        Assert.Equal(ErrorCodes.MissingField, await Error("sys_id,parent,child\n"));
        Assert.Equal(ErrorCodes.MissingField, await Error(Header, manifest with { Options = null }));
        Assert.Equal(ErrorCodes.InvalidValue, await Error(Header, Adapters.Manifest("""{"table":"sys_user"}""") with { Format = "csv" }));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error("sys_id,sys_id,parent,child,type\n"));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error(""));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(Header + "a,b"));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(Header + "a,\"b"));
        Assert.Empty(await Adapter.ReadText(Header, manifest));
        Assert.Equal([ErrorCodes.MalformedRow, ErrorCodes.MalformedRow, null],
            (await Adapter.ReadText(Header + "a,b\"c,d,e\na,\"b\"c,d,e\na,b,c,d\n", manifest)).Select(r => r.Rejection?.Code));
        Assert.Equal([ErrorCodes.LimitExceeded, null],
            (await Adapter.ReadText(Header + $"a,\"{new string('x', 300)}\n\",c,d\na,b,c,d\n", manifest, AdapterLimits.Default with { MaxLineBytes = 100 })).Select(r => r.Rejection?.Code));
    }

    [Fact]
    public void Published_csv_mapping_matches_the_adapter()
    {
        var published = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/csv/cove.cmdb-csv-1.mapping.json"))).RootElement;
        Assert.Equal(CmdbCsvMapping.Version, published.GetProperty("mapping").GetString());
        var tables = published.GetProperty("tables").EnumerateObject().ToDictionary(t => t.Name, t => t.Value.EnumerateArray().Select(c =>
            new CsvColumn(c.GetProperty("column").GetString()!, c.GetProperty("field").GetString()!, c.GetProperty("type").GetString()!, c.GetProperty("required").GetBoolean())).ToList());
        Assert.Equal(CmdbCsvMapping.Tables.Keys, tables.Keys);
        foreach (var (table, columns) in CmdbCsvMapping.Tables) Assert.Equal(columns, tables[table]);
    }
}
