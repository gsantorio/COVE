using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Tenable;
using Cove.Domain.Normalized;
using static Cove.ConnectorTests.Tenable.TenableFixtures;

namespace Cove.ConnectorTests.Tenable;

public class NessusXmlAdapterTests
{
    private readonly NessusXmlAdapter _adapter = new();

    public static TheoryData<string> Files() => new(Expected.GetProperty("files").EnumerateObject().Select(p => p.Name));

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Every_fixture_has_its_documented_outcome(string path)
    {
        var expected = Expected.GetProperty("files").GetProperty(path);
        var manifest = IsAttachment(path) ? Association() : Adapters.Manifest();
        if (expected.TryGetProperty("expectedRecords", out var count)) manifest = manifest with { ExpectedRecords = count.GetInt32() };
        if (expected.TryGetProperty("documentError", out var error))
        {
            var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(path, manifest));
            Assert.Equal(error.GetString(), refused.Code);
            Assert.DoesNotContain(Planted, refused.ToString());
            return;
        }
        var rows = await Read(path, manifest);
        var records = rows.Records<NormalizedRecord>();
        Assert.Equal(expected.GetProperty("accepted").GetInt32(), records.Count);
        Assert.Equal(expected.GetProperty("rejected").EnumerateArray().Select(r => (r.GetProperty("code").GetString(), r.GetProperty("field").GetString())),
            rows.Where(r => r.Rejection is not null).Select(r => ((string?)r.Rejection!.Code, r.Rejection.Field)));
        Assert.Equal(Enumerable.Range(0, rows.Count).Select(n => (long)n), rows.Select(r => r.Offset));
        if (expected.TryGetProperty("distinctRevisions", out var distinct))
            Assert.Equal(distinct.GetInt32(), records.Select(r => (r.NativeKey, r.SourceRevision, r.ContentDigest)).Distinct().Count());
        if (expected.TryGetProperty("items", out var items))
            Assert.Equal(items.GetInt32(), Assert.IsType<CipherInventoryRecord>(Assert.Single(records)).Items.Count);
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Fact]
    public async Task Payroll_scan_keeps_offers_negatives_and_the_untested_host_apart()
    {
        var counts = new NessusReadCounts();
        var rows = new List<AdapterRow>();
        await using (var file = File.OpenRead(Repo.Fixture("tenable/payroll/west-weekly-tls.nessus")))
            await foreach (var row in _adapter.ReadAsync(file, Adapters.Manifest(), AdapterLimits.Default, counts)) rows.Add(row);
        var results = rows.Records<ScanResultRecord>();

        Assert.Equal((3, 7, 2), (counts.Hosts, counts.ReportItems, counts.SkippedPlugins));
        Assert.Equal(
        [
            ("payroll.example.test", "277653", "pqcOffered", "offered"),
            ("payroll.example.test", "277652", "cipherInventory", "tested"),
            ("payroll.example.test", "56984", "other", "tested"),
            ("timekeeping.example.test", "277653", "pqcOffered", "offered"),
            ("hr-portal.example.test", "277650", "pqcNotOffered", "tested"),
        ], results.Select(r => (r.TargetHostname!, r.PluginId, r.ResultKind, r.EvidenceState)));
        Assert.All(results, r =>
        {
            Assert.Equal(("west-weekly-tls@2026-12-01T03:00:00Z", "west-weekly-tls", ScanStart), (r.ScanId, r.ScanName, r.ObservedAt));
            Assert.Equal((443, "tcp", "scanner", "info"), (r.Port, r.Transport, r.Method, r.Severity));
            Assert.Null(r.State);
        });

        var offer = results[0];
        Assert.Equal("west-weekly-tls@2026-12-01T03:00:00Z/payroll.example.test/443/tcp/277653", offer.NativeKey);
        Assert.Equal(["X25519MLKEM768", "X25519", "secp256r1"], offer.OfferedGroups);
        Assert.Equal(("198.51.100.20", "www", "1.1"), (offer.TargetAddress, offer.Service, offer.PluginVersion));
        Assert.Contains("ended at 2026-12-01T03:06:00Z", offer.TestContext);
        Assert.Contains(offer.Uncertainty, u => u.Contains("synthetic-1", StringComparison.Ordinal));

        var negative = results[4];
        Assert.Contains("only the tested service, network path and time", negative.TestContext);
        Assert.Contains(negative.Uncertainty, u => u.Contains("limited to the tested path and time", StringComparison.Ordinal));

        var other = results[2];
        Assert.Null(other.PluginName ?? other.Service ?? other.TestContext ?? other.PluginVersion);

        // Not scanned is not the same as scanned with a negative result.
        Assert.DoesNotContain(Expected.GetProperty("untestedHost").GetString()!, Dump(rows));
    }

    [Fact]
    public async Task A_missing_attachment_is_a_gap_and_a_named_one_is_not_assumed_present()
    {
        var named = (await Read("payroll/west-weekly-tls.nessus")).Records<ScanResultRecord>().Single(r => r.PluginId == "277652");
        Assert.Equal(("cipher-inventory.synthetic.json", false), (named.AttachmentName, named.AttachmentPresent));
        Assert.Contains(named.Uncertainty, u => u.StartsWith("attachment: evidence gap", StringComparison.Ordinal));

        var missing = (await Read("payroll/west-weekly-tls.missing-attachment.nessus")).Records<ScanResultRecord>().Single(r => r.PluginId == "277652");
        Assert.Null(missing.AttachmentName);
        Assert.Null(missing.AttachmentPresent);
        Assert.Contains(missing.Uncertainty, u => u.StartsWith("attachment: evidence gap", StringComparison.Ordinal));

        var embedded = (await _adapter.ReadText(Report(Item("277652", "<attachment name=\"a.json\">UExBTlRFRA==</attachment>")))).Single<ScanResultRecord>();
        Assert.True(embedded.AttachmentPresent);
        Assert.DoesNotContain("UExBTlRFRA", Canonical.Serialize(embedded));
    }

    [Fact]
    public async Task Replay_is_deterministic_and_a_late_correction_is_a_new_revision_of_the_same_result()
    {
        var first = (await Read("payroll/west-weekly-tls.nessus")).Records<ScanResultRecord>();
        var second = (await Read("payroll/west-weekly-tls.nessus")).Records<ScanResultRecord>();
        Assert.Equal(first.Select(Canonical.Serialize), second.Select(Canonical.Serialize));

        var corrected = (await Read("malformed/late-correction.nessus")).Single<ScanResultRecord>();
        Assert.Equal(first[0].NativeKey, corrected.NativeKey);
        Assert.NotEqual(first[0].SourceRevision, corrected.SourceRevision);
        Assert.NotEqual(first[0].ContentDigest, corrected.ContentDigest);
        Assert.Contains("SecP256r1MLKEM768", corrected.OfferedGroups);
    }

    [Fact]
    public async Task Resuming_skips_accounted_rows_without_changing_the_scan_identity()
    {
        var all = await Read("payroll/west-weekly-tls.nessus");
        var rest = await Read("payroll/west-weekly-tls.nessus", resumeAfter: 2);
        Assert.Equal(all.Skip(3).Select(r => Canonical.Serialize(r.Record!)), rest.Select(r => Canonical.Serialize(r.Record!)));
    }

    [Fact]
    public async Task The_scan_start_is_the_earliest_host_start_whatever_the_host_order()
    {
        static string Host(int n, long start) => $"<ReportHost name=\"h{n}.example.test\"><HostProperties><tag name=\"HOST_START_TIMESTAMP\">{start}</tag></HostProperties>{Item("277650")}</ReportHost>";
        static string Doc(params string[] hosts) => $"<NessusClientData_v2><Report name=\"s\">{string.Concat(hosts)}</Report></NessusClientData_v2>";
        var forward = (await _adapter.ReadText(Doc(Host(1, 1796094000), Host(2, 1796094060)))).Records<ScanResultRecord>();
        var reverse = (await _adapter.ReadText(Doc(Host(2, 1796094060), Host(1, 1796094000)))).Records<ScanResultRecord>();
        Assert.Equal(forward.Select(r => r.NativeKey).Order(), reverse.Select(r => r.NativeKey).Order());
        Assert.Equal(["s@2026-12-01T03:00:00Z"], forward.Select(r => r.ScanId).Distinct());
        // Each host keeps its own observation time.
        Assert.Equal([ScanStart, ScanStart.AddMinutes(1)], forward.Select(r => r.ObservedAt!.Value));
    }

    [Fact]
    public async Task A_supplied_scan_id_wins_and_streams_rows_before_the_document_ends()
    {
        var text = Report(Item("277650") + string.Concat(Enumerable.Repeat(Item("1", new string('x', 1000)), 500)), name: null);
        var stream = new TrickleStream(Encoding.UTF8.GetBytes(text), 4096);
        await foreach (var row in _adapter.ReadAsync(stream, Adapters.Manifest("""{"scanId":"explicit/1"}"""), AdapterLimits.Default))
        {
            var record = Assert.IsType<ScanResultRecord>(row.Record);
            Assert.Equal(("explicit/1", "explicit%2F1/198.51.100.9/443/tcp/277650"), (record.ScanId, record.NativeKey));
            break;
        }
        Assert.True(stream.Served < text.Length / 4);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("scan", "<tag name=\"HOST_START\">Tue Dec  1 03:00:00 2026</tag>")]
    public async Task Without_a_name_or_a_zoned_start_the_scan_id_must_be_supplied(string? name, string? properties)
    {
        var text = Report(Item("277650"), properties, name);
        Assert.Equal("missing_field", await Adapters.DocumentError(() => _adapter.ReadText(text)));
        var record = (await _adapter.ReadText(text, Adapters.Manifest("""{"scanId":"x"}"""))).Single<ScanResultRecord>();
        // Scanner-local text has no zone, so it is unknown rather than guessed or replaced by the ingest time.
        Assert.Equal(properties is null ? ScanStart : null, record.ObservedAt);
        Assert.Equal(properties is not null, record.Uncertainty.Any(u => u.StartsWith("observedAt:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_zoned_text_start_is_accepted_with_its_offset()
    {
        var record = (await _adapter.ReadText(Report(Item("277650"), "<tag name=\"HOST_START\">2026-12-01T05:00:00+02:00</tag>"))).Single<ScanResultRecord>();
        Assert.Equal((ScanStart, "+02:00", "scan@2026-12-01T03:00:00Z"), (record.ObservedAt!.Value, record.OriginalOffset, record.ScanId));
    }

    [Theory]
    [InlineData("277653", "pqcOffered", "Post-quantum: X25519MLKEM768")]
    [InlineData("277653", "pqcOffered", "")]
    [InlineData("277650", "pqcNotOffered", "X25519MLKEM768 is offered")]
    [InlineData("277653", "pqcOffered", "COVE-SYNTHETIC-LAYOUT synthetic-1\nOffered groups:\n  - X25519 and more")]
    [InlineData("277653", "pqcOffered", "COVE-SYNTHETIC-LAYOUT synthetic-2\nOffered groups:\n  - X25519")]
    public async Task Unknown_output_yields_no_names_and_never_changes_the_result_kind(string plugin, string kind, string output)
    {
        var record = (await _adapter.ReadText(Report(Item(plugin, $"<plugin_output>{output}</plugin_output>")))).Single<ScanResultRecord>();
        Assert.Equal(kind, record.ResultKind);
        Assert.Empty(record.OfferedGroups);
        Assert.Contains(record.Uncertainty, u => u.StartsWith("offeredGroups:", StringComparison.Ordinal));
        if (output.Length > 0) Assert.DoesNotContain(output.Split('\n')[^1], Canonical.Serialize(record));
    }

    [Fact]
    public async Task Policy_content_and_unread_elements_never_surface_even_when_rows_or_documents_are_refused()
    {
        const string secret = "PLANTED-credential";
        const string policy = $"<Policy><Preferences><value>{secret}</value><ReportItem pluginID=\"277653\">{secret}</ReportItem></Preferences></Policy>";
        var text = Report(Item("277653", $"<description>{secret}</description><plugin_output>{secret}</plugin_output>") + Item("277653", port: secret) +
            Item("19506", $"<plugin_output>{secret}</plugin_output>"), policy: policy);
        var rows = await _adapter.ReadText(text);
        Assert.Equal(2, rows.Count);
        Assert.Equal(("invalid_value", "port"), (rows[1].Rejection!.Code, rows[1].Rejection!.Field));
        Assert.DoesNotContain(secret, Dump(rows));

        foreach (var broken in (string[])[text.Replace("</Policy>", "<x></Policy>"), text[..^20], text.Replace("<Report ", $"<{secret} ")])
            Assert.DoesNotContain(secret, (await Assert.ThrowsAsync<AdapterDocumentException>(() => _adapter.ReadText(broken))).ToString());
        var options = Adapters.Manifest(JsonSerializer.Serialize(new Dictionary<string, string> { [secret] = secret }));
        Assert.DoesNotContain(secret, (await Assert.ThrowsAsync<AdapterDocumentException>(() => _adapter.ReadText(text, options))).ToString());
    }

    [Fact]
    public async Task Entities_and_external_references_are_refused_and_never_resolved()
    {
        var secretFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(secretFile, "PLANTED-file");
            foreach (var definition in (string[])[$"<!ENTITY e SYSTEM \"file://{secretFile}\">", "<!ENTITY e \"x\"><!ENTITY f \"&e;&e;&e;\">", ""])
            {
                var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => _adapter.ReadText(
                    $"<!DOCTYPE NessusClientData_v2 [{definition}]>" + Report(Item("277653", "<plugin_output>&e;</plugin_output>"))));
                Assert.Equal("malformed_document", refused.Code);
                Assert.DoesNotContain("PLANTED", refused.ToString());
            }
            Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadText(Report(Item("277653", "<plugin_output>&e;</plugin_output>")))));
        }
        finally
        {
            File.Delete(secretFile);
        }
    }

    [Fact]
    public async Task Limits_are_enforced()
    {
        var offer = Report(Item("277653"));
        async Task<string> Code(string text, AdapterLimits limits) => await Adapters.DocumentError(() => _adapter.ReadText(text, limits: limits));
        Assert.Equal("limit_exceeded", await Code(offer, AdapterLimits.Default with { MaxBytes = 200 }));
        Assert.Equal("limit_exceeded", await Code(Report(Item("277653") + Item("277653")), AdapterLimits.Default with { MaxRecords = 1 }));
        // Depth is checked inside content that is otherwise ignored.
        var deep = string.Concat(Enumerable.Repeat("<a>", 40)) + string.Concat(Enumerable.Repeat("</a>", 40));
        Assert.Equal("limit_exceeded", await Code(Report("", policy: $"<Policy>{deep}</Policy>"), AdapterLimits.Default));

        var longOutput = (await _adapter.ReadText(Report(Item("277653", $"<plugin_output>{new string('x', 70_000)}</plugin_output>")))).Single<ScanResultRecord>();
        Assert.Contains(longOutput.Uncertainty, u => u.Contains("longer than permitted", StringComparison.Ordinal));
        var longProperty = await _adapter.ReadText(Report(Item("277653"), $"<tag name=\"host-ip\">{new string('1', 5000)}</tag><tag name=\"HOST_START_TIMESTAMP\">1796094000</tag>"));
        Assert.Equal("limit_exceeded", Assert.Single(longProperty).Rejection!.Code);
    }

    [Fact]
    public async Task Integrity_encoding_and_structure_problems_refuse_the_document()
    {
        var good = Report(Item("277653"));
        Assert.Equal("interrupted_transfer", await Adapters.DocumentError(() => _adapter.ReadText(good, Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) })));
        Assert.Single(await _adapter.ReadText(good + "\n", Adapters.Manifest() with { ExpectedSha256 = Canonical.Sha256Hex(Encoding.UTF8.GetBytes(good + "\n")) }));
        Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadAll(new MemoryStream(Encoding.Latin1.GetBytes(good.Replace("www", "\u00e9"))))));
        Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadAll(new MemoryStream([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(good)]))));
        Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadText("")));
        Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadText(good.Replace("</HostProperties>", "</Wrong>"))));
        Assert.Equal("malformed_document", await Adapters.DocumentError(() => _adapter.ReadText(good + "<more/>")));
        Assert.Equal("missing_field", await Adapters.DocumentError(() => _adapter.ReadText("<NessusClientData_v2/>")));
        Assert.Empty(await _adapter.ReadText("<NessusClientData_v2><Report name=\"empty\"/></NessusClientData_v2>"));
        // A byte order mark and tiny reads change nothing.
        var trickled = await _adapter.ReadAll(new TrickleStream([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(good)], 1));
        Assert.Equal(Dump(await _adapter.ReadText(good)), Dump(trickled));
    }

    [Theory]
    [InlineData("<ReportItem svc_name=\"www\" port=\"443\" protocol=\"tcp\" severity=\"0\"/>", "missing_field", "pluginID")]
    [InlineData("<ReportItem pluginID=\"277653\" port=\"443\" severity=\"0\"/>", "missing_field", "protocol")]
    [InlineData("<ReportItem pluginID=\"277653\" port=\"443\" protocol=\"PLANTED\"/>", "invalid_value", "protocol")]
    [InlineData("<ReportItem pluginID=\"277653\" port=\"-1\" protocol=\"tcp\"/>", "invalid_value", "port")]
    public async Task Unusable_items_are_rejected_by_field_name_only(string item, string code, string field)
    {
        var rows = await _adapter.ReadText(Report(item));
        var rejection = Assert.Single(rows).Rejection!;
        Assert.Equal((code, field), (rejection.Code, rejection.Field));
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Fact]
    public async Task A_host_level_result_has_no_port()
    {
        var record = (await _adapter.ReadText(Report(Item("277652", port: "0")))).Single<ScanResultRecord>();
        Assert.Null(record.Port);
        Assert.EndsWith("/198.51.100.9/0/tcp/277652", record.NativeKey, StringComparison.Ordinal);
    }

    [Fact]
    public void The_synthetic_plugin_output_schema_matches_the_parser()
    {
        var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas/cove.tenable-plugin-output.synthetic-1.schema.json"))).RootElement;
        Assert.StartsWith("SYNTHETIC", schema.GetProperty("title").GetString(), StringComparison.Ordinal);
        var pattern = schema.GetProperty("pattern").GetString()!;
        var layout = Assert.Single(PluginOutputLayouts.Known);
        Assert.Equal("synthetic", layout.FormatStatus);
        foreach (var (text, valid) in ((string, bool)[])[($"{SyntheticPluginOutputLayout1.Marker}\nOffered groups:\n  - X25519", true),
            ($"{SyntheticPluginOutputLayout1.Marker}\nOffered groups:", false), ("Offered groups:\n  - X25519", false)])
        {
            Assert.Equal(valid, System.Text.RegularExpressions.Regex.IsMatch(text, pattern));
            Assert.Equal(valid, layout.ReadGroups(text) is not null);
        }
    }
}
