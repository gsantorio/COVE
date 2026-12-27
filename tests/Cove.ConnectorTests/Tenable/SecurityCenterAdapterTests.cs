using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using Cove.Connectors;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Tenable;
using Cove.Domain.Normalized;
using Microsoft.Extensions.DependencyInjection;
using static Cove.ConnectorTests.Tenable.TenableFixtures;

namespace Cove.ConnectorTests.Tenable;

public class SecurityCenterAdapterTests
{
    private const string Config = """{"baseUrl":"https://sc.example.test","repositoryIds":[7],"accessKeyRef":"west-sc-access","secretKeyRef":"west-sc-secret"}""";
    private readonly SecurityCenterStub _stub = new();
    private readonly FixedClock _clock = new(ScanStart.AddDays(1));
    private readonly SecurityCenterAdapter _adapter;

    public SecurityCenterAdapterTests() => _adapter = new SecurityCenterAdapter(_stub, _clock);

    private static SourceConnection Connection(string config = Config, string? secret = SecurityCenterStub.SecretKey) =>
        new(JsonDocument.Parse(config).RootElement, (name, _) => Task.FromResult(name switch
        {
            "west-sc-access" => SecurityCenterStub.AccessKey,
            "west-sc-secret" => secret,
            _ => null,
        }));

    private async Task<(List<AdapterRow> Rows, List<SourcePage> Pages)> Run(Checkpoint? from = null, int pageSize = 100, bool full = false, string config = Config)
    {
        var pages = new List<SourcePage>();
        do
        {
            pages.Add(await _adapter.ReadPageAsync(Connection(config), from, pageSize, full));
            from = pages[^1].Next;
            Assert.True(pages.Count < 50, "The run does not end.");
        }
        while (pages[^1].More);
        return ([.. pages.SelectMany(p => p.Rows)], pages);
    }

    private IEnumerable<JsonElement> Analyses => _stub.Requests.Where(r => r.PathAndQuery == "/rest/analysis").Select(r => r.Body!.Value);
    private static string Filter(JsonElement body, string name) =>
        body.GetProperty("query").GetProperty("filters").EnumerateArray().Single(f => f.GetProperty("filterName").GetString() == name).GetProperty("value").ToString();

    [Fact]
    public async Task The_same_scan_by_file_and_by_api_has_the_same_identity()
    {
        var api = (await Run()).Rows.Records<ScanResultRecord>().Where(r => r.State == "current").ToList();
        var file = (await Read("payroll/west-weekly-tls.nessus")).Records<ScanResultRecord>().Where(r => r.PluginId != "56984").ToList();
        Assert.Equal(4, api.Count);
        Assert.Equal(file.Select(r => (r.ScanId, r.NativeKey, r.ResultKind, r.EvidenceState)), api.Select(r => (r.ScanId, r.NativeKey, r.ResultKind, r.EvidenceState)));
        Assert.Equal(file[0].OfferedGroups, api[0].OfferedGroups);

        var uploaded = (await Read("payroll/payroll-443.cipher-inventory.json")).Single<CipherInventoryRecord>();
        var pulled = Assert.Single((await Run()).Rows.Records<CipherInventoryRecord>());
        Assert.Equal((uploaded.NativeKey, uploaded.ContentDigest), (pulled.NativeKey, pulled.ContentDigest));
    }

    [Fact]
    public async Task Results_keep_repository_scan_host_and_time_and_drop_everything_else()
    {
        var (rows, _) = await Run();
        Assert.Equal(6, rows.Count);
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var offer = rows.Records<ScanResultRecord>()[0];
        Assert.Equal(("West", "west-weekly-tls", "info", "tcp", 443), (offer.Repository, offer.ScanName, offer.Severity, offer.Transport, offer.Port));
        Assert.Equal(ScanStart.AddMinutes(2), offer.ObservedAt);
        Assert.Contains("scan result 101", offer.TestContext);
        Assert.Contains("host 00000000-0000-4000-8000-000000000020", offer.TestContext);
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Fact]
    public async Task Mitigated_records_come_from_a_second_pass_and_order_after_the_sighting()
    {
        var mitigated = Assert.Single((await Run()).Rows.Records<ScanResultRecord>(), r => r.State == "mitigated");
        Assert.Equal(("west-weekly-tls@2026-11-24T03:00:00Z", "pqcNotOffered"), (mitigated.ScanId, mitigated.ResultKind));
        Assert.Equal(["cumulative", "patched"], Analyses.Select(b => b.GetProperty("sourceType").GetString()));
        Assert.All(Analyses, b =>
        {
            Assert.Equal(("vuln", "vulndetails"), (b.GetProperty("type").GetString(), b.GetProperty("query").GetProperty("tool").GetString()));
            Assert.Equal(b.GetProperty("sourceType").GetString(), b.GetProperty("query").GetProperty("sourceType").GetString());
            Assert.Equal(string.Join(',', TenablePlugins.All), Filter(b, "pluginID"));
            Assert.Equal("all", Filter(b, "acceptRiskStatus"));
        });

        // The same finding, first current and later mitigated: one key, and the mitigation is the newer revision.
        _stub.Results["patched"] = [_stub.Results["cumulative"][3]];
        var both = (await Run()).Rows.Records<ScanResultRecord>().Where(r => r.PluginId == "277650").ToList();
        Assert.Equal(["current", "mitigated"], both.Select(r => r.State));
        Assert.Equal(both[0].NativeKey, both[1].NativeKey);
        Assert.NotEqual(both[0].ContentDigest, both[1].ContentDigest);
        Assert.True(both[1].RevisionOrder > both[0].RevisionOrder);
    }

    [Fact]
    public async Task Paging_covers_every_record_once_and_a_checkpoint_replays_the_same_rows()
    {
        var whole = (await Run()).Rows.Records<NormalizedRecord>().Select(r => r.NativeKey);
        var (rows, pages) = await Run(pageSize: 1);
        Assert.Equal(whole, rows.Records<NormalizedRecord>().Select(r => r.NativeKey));
        Assert.Equal(6, pages.Count); // one page that opens the window, four current records, one mitigated
        Assert.Empty(pages[0].Rows);
        Assert.Equal([false, false, false, false, false, true], pages.Select(p => p.WindowComplete));
        Assert.All(pages, p => Assert.Equal(Enumerable.Range(0, p.Rows.Count).Select(n => (long)n), p.Rows.Select(r => r.Offset)));

        // Replaying hours later gives the same page and the same next checkpoint.
        _clock.Now = _clock.Now.AddHours(30);
        for (var i = 1; i < pages.Count; i++)
        {
            var replay = await _adapter.ReadPageAsync(Connection(), pages[i - 1].Next, 1, false);
            Assert.Equal(Dump(pages[i].Rows), Dump(replay.Rows));
            Assert.Equal(pages[i].Next, replay.Next);
        }
    }

    [Fact]
    public async Task Incremental_runs_overlap_and_full_reconciliation_reads_all_history()
    {
        var (_, first) = await Run();
        Assert.All(Analyses, b => Assert.Equal("0:all", Filter(b, b.GetProperty("sourceType").GetString() == "patched" ? "lastMitigated" : "lastSeen")));

        // Two days later. The 48 hour overlap reaches back before the end of the last window.
        _clock.Now = _clock.Now.AddDays(2);
        _stub.Requests.Clear();
        var late = SecurityCenterStub.Change(_stub.Results["cumulative"][0], ("dnsName", "late.example.test"));
        var old = SecurityCenterStub.Change(late, ("dnsName", "old.example.test"), ("lastSeen", ScanStart.AddDays(-30).ToUnixTimeSeconds().ToString()));
        var future = SecurityCenterStub.Change(late, ("dnsName", "future.example.test"), ("lastSeen", _clock.Now.AddHours(1).ToUnixTimeSeconds().ToString()));
        _stub.Results["cumulative"].AddRange([late, old, future]);
        var (rows, second) = await Run(first[^1].Next);
        Assert.Equal(["0:5", "0:5"], Analyses.Select(b => Filter(b, b.GetProperty("sourceType").GetString() == "patched" ? "lastMitigated" : "lastSeen")));
        var names = rows.Records<ScanResultRecord>().Select(r => r.TargetHostname).ToList();
        Assert.Contains("late.example.test", names);
        Assert.DoesNotContain("old.example.test", names);
        Assert.DoesNotContain("future.example.test", names);

        _stub.Requests.Clear();
        var (everything, _) = await Run(second[^1].Next, full: true);
        Assert.All(Analyses, b => Assert.Equal("0:all", Filter(b, b.GetProperty("sourceType").GetString() == "patched" ? "lastMitigated" : "lastSeen")));
        Assert.Contains("old.example.test", everything.Records<ScanResultRecord>().Select(r => r.TargetHostname));
    }

    [Fact]
    public async Task Records_that_move_while_paging_are_read_again_and_a_restless_source_does_not_advance_the_watermark()
    {
        var added = SecurityCenterStub.Change(_stub.Results["cumulative"][0], ("dnsName", "added.example.test"));
        var calls = 0;
        _stub.Intercept = r =>
        {
            if (r.PathAndQuery == "/rest/analysis" && ++calls == 2) _stub.Results["cumulative"].Insert(0, added);
            return null;
        };
        var (rows, pages) = await Run(pageSize: 2);
        Assert.Equal(5, rows.Records<ScanResultRecord>().Where(r => r.State == "current").Select(r => r.NativeKey).Distinct().Count());
        Assert.True(pages[^1].WindowComplete);

        _stub.Intercept = r =>
        {
            if (r.PathAndQuery == "/rest/analysis" && _stub.Results["cumulative"].Count < 40) _stub.Results["cumulative"].Add(added);
            return null;
        };
        (_, var restless) = await Run(pages[^1].Next, pageSize: 2);
        Assert.False(restless[^1].WindowComplete);
        Assert.Equal(pages[^1].Next, restless[^1].Next);
    }

    [Fact]
    public async Task A_changed_scope_starts_over_and_a_damaged_checkpoint_is_refused()
    {
        var (_, pages) = await Run();
        _stub.Requests.Clear();
        await Run(pages[^1].Next, config: Config.Replace("[7]", "[7,8]"));
        Assert.Equal(4, Analyses.Count());
        Assert.Equal("0:all", Filter(Analyses.First(), "lastSeen"));
        foreach (var json in (string[])["PLANTED", "{}", """{"version":9,"scope":"PLANTED"}"""])
        {
            var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => _adapter.ReadPageAsync(Connection(), new Checkpoint(json), 10, false));
            Assert.DoesNotContain(Planted, refused.ToString());
        }
    }

    [Fact]
    public async Task Attachments_use_the_scan_route_then_the_repository_route()
    {
        var result = (await Run()).Rows.Records<ScanResultRecord>().Single(r => r.PluginId == "277652");
        Assert.Equal(("501", "cipher-inventory.synthetic.json", true), (result.AttachmentId, result.AttachmentName, result.AttachmentPresent));
        Assert.Equal(["/rest/scanResult/101/attachment/501"], AttachmentRequests());

        _stub.Requests.Clear();
        _stub.Attachment = path => path.Contains("scanResult") ? new(HttpStatusCode.NotFound) : SecurityCenterStub.Ok(Text("payroll/payroll-443.cipher-inventory.json"));
        Assert.Single((await Run()).Rows.Records<CipherInventoryRecord>());
        Assert.Equal(["/rest/scanResult/101/attachment/501", "/rest/repository/7/attachment/501"], AttachmentRequests());
    }

    private IEnumerable<string> AttachmentRequests() => _stub.Requests.Select(r => r.PathAndQuery).Where(p => p.Contains("/attachment/"));

    [Theory]
    [InlineData("404", false)]
    [InlineData("403", null)]
    [InlineData("500", null)]
    [InlineData("throw", null)]
    [InlineData("timeout", null)]
    [InlineData("malformed", true)]
    [InlineData("none", null)]
    [InlineData("odd", null)]
    public async Task An_unavailable_attachment_is_a_recorded_gap_and_never_a_failure(string problem, bool? present)
    {
        if (problem is "none" or "odd")
            _stub.Results["cumulative"][1] = SecurityCenterStub.Change(_stub.Results["cumulative"][1], ("attachment", problem == "none" ? "" : "../PLANTED"));
        _stub.Attachment = _ => problem switch
        {
            "throw" => throw new HttpRequestException("PLANTED"),
            "timeout" => throw new TaskCanceledException("PLANTED"),
            "malformed" => SecurityCenterStub.Ok("PLANTED"),
            _ => new HttpResponseMessage((HttpStatusCode)int.Parse(problem)) { Content = new StringContent("PLANTED") },
        };
        var (rows, pages) = await Run();
        Assert.True(pages[^1].WindowComplete);
        Assert.Empty(rows.Records<CipherInventoryRecord>());
        var result = rows.Records<ScanResultRecord>().Single(r => r.PluginId == "277652");
        Assert.Equal(present, result.AttachmentPresent);
        Assert.Single(result.Uncertainty, u => u.StartsWith("attachment: evidence gap", StringComparison.Ordinal));
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Fact]
    public async Task An_attachment_in_an_unknown_layout_is_pending()
    {
        _stub.Attachment = _ => SecurityCenterStub.Ok("""{"tls":["PLANTED"]}""");
        var rows = (await Run()).Rows;
        Assert.Equal("pending", Assert.Single(rows.Records<CipherInventoryRecord>()).FormatStatus);
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("two")]
    [InlineData("refused")]
    public async Task A_scan_that_cannot_be_identified_is_never_guessed(string problem)
    {
        if (problem == "none") _stub.ScanResults = """{"response":{"usable":[]},"error_code":0}""";
        if (problem == "two") _stub.ScanResults = _stub.ScanResults.Replace("\"id\": \"8\"", "\"id\": \"7\"");
        if (problem == "refused") _stub.Intercept = r => r.PathAndQuery.Contains("scanResult?") ? new(HttpStatusCode.Forbidden) : null;
        var offer = (await Run()).Rows.Records<ScanResultRecord>()[0];
        Assert.Equal("security-center:repository-7@2026-12-01T03:02:00Z", offer.ScanId);
        Assert.Null(offer.ScanName);
        Assert.Contains(offer.Uncertainty, u => u.StartsWith("scanId:", StringComparison.Ordinal) && u.Contains("unknown", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("port", "PLANTED", "invalid_value", "port")]
    [InlineData("port", null, "missing_field", "port")]
    [InlineData("ip", "PLANTED", "invalid_value", "ip")]
    [InlineData("lastSeen", null, "missing_field", "lastSeen")]
    [InlineData("protocol", "PLANTED", "invalid_value", "protocol")]
    [InlineData("pluginName", "long", "limit_exceeded", "pluginName")]
    public async Task Unusable_records_are_rejected_without_their_values(string field, string? value, string code, string named)
    {
        _stub.Results["cumulative"][0] = SecurityCenterStub.Change(_stub.Results["cumulative"][0], (field, value == "long" ? new string('x', 5000) : value));
        var (rows, _) = await Run();
        var rejection = Assert.Single(rows, r => r.Rejection is not null).Rejection!;
        Assert.Equal((code, named), (rejection.Code, rejection.Field));
        Assert.Equal(5, rows.Count(r => r.Record is not null));
        Assert.DoesNotContain(Planted, Dump(rows));
    }

    [Theory]
    [InlineData("401", "source_unauthorized")]
    [InlineData("403", "source_unauthorized")]
    [InlineData("302", "source_unavailable")]
    [InlineData("503", "source_unavailable")]
    [InlineData("throw", "source_unavailable")]
    [InlineData("timeout", "source_unavailable")]
    [InlineData("tls", "source_certificate_untrusted")]
    [InlineData("json", "source_unexpected_response")]
    [InlineData("error", "source_unexpected_response")]
    [InlineData("shape", "source_unexpected_response")]
    [InlineData("short", "interrupted_transfer")]
    public async Task Source_failures_never_look_like_an_empty_feed_and_never_disclose_details(string problem, string code)
    {
        var opened = await _adapter.ReadPageAsync(Connection(), null, 10, false);
        _stub.Intercept = _ => problem switch
        {
            "throw" => throw new HttpRequestException("PLANTED"),
            "timeout" => throw new TaskCanceledException("PLANTED"),
            "tls" => throw new HttpRequestException("PLANTED", new AuthenticationException("PLANTED")),
            "json" => SecurityCenterStub.Ok("PLANTED"),
            "error" => SecurityCenterStub.Ok("""{"response":{},"error_code":146,"error_msg":"PLANTED"}"""),
            "shape" => SecurityCenterStub.Ok("""{"response":{"totalRecords":"0"},"error_code":0}"""),
            "short" => SecurityCenterStub.Ok("""{"response":{"totalRecords":"9","results":[]},"error_code":0}"""),
            _ => new HttpResponseMessage((HttpStatusCode)int.Parse(problem)) { Content = new StringContent("PLANTED") },
        };
        var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => _adapter.ReadPageAsync(Connection(), opened.Next, 10, false));
        Assert.Equal(code, refused.Code);
        Assert.DoesNotContain(Planted, refused.ToString());
        Assert.DoesNotContain("synthetic0", refused.ToString());
        var test = await _adapter.TestConnectionAsync(Connection());
        if (problem != "short") Assert.Equal((false, code), (test.Ok, test.Code));
    }

    [Fact]
    public async Task Keys_travel_only_in_the_header_and_every_request_is_a_read()
    {
        var (rows, pages) = await Run();
        await _adapter.TestConnectionAsync(Connection());
        Assert.All(_stub.Requests, r =>
        {
            Assert.Equal($"accesskey={SecurityCenterStub.AccessKey}; secretkey={SecurityCenterStub.SecretKey};", r.ApiKey);
            Assert.DoesNotContain("synthetic0", r.PathAndQuery + r.Body);
            Assert.True(r.Method == HttpMethod.Get || r.PathAndQuery == "/rest/analysis");
        });
        Assert.DoesNotContain("synthetic0", Dump(rows) + string.Concat(pages.Select(p => p.Next.Json)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PLANTED; x-other=1; secretkey")]
    public async Task An_unusable_key_is_refused_before_any_request(string? secret)
    {
        var test = await _adapter.TestConnectionAsync(Connection(secret: secret));
        Assert.Equal((false, "credential_unavailable"), (test.Ok, test.Code));
        Assert.DoesNotContain(Planted, test.SafeMessage);
        Assert.Empty(_stub.Requests);
    }

    [Theory]
    [InlineData("ok", "available")]
    [InlineData("404", "unavailable")]
    [InlineData("noReference", "noAttachmentReference")]
    [InlineData("noResults", "noInventoryResults")]
    public async Task The_connection_test_reports_attachment_collection(string situation, string expected)
    {
        if (situation == "404") _stub.Attachment = _ => new(HttpStatusCode.NotFound);
        if (situation == "noReference") _stub.Results["cumulative"][1] = SecurityCenterStub.Change(_stub.Results["cumulative"][1], ("attachment", ""));
        if (situation == "noResults") _stub.Results["cumulative"].Clear();
        var test = await _adapter.TestConnectionAsync(Connection());
        Assert.True(test.Ok);
        Assert.Equal((expected, "available", "1"), (test.Facts!["attachmentCollection"], test.Facts["scanResults"], test.Facts["repositories"]));
    }

    [Theory]
    [InlineData("baseUrl", "\"http://sc.example.test\"")]
    [InlineData("baseUrl", "\"https://PLANTED:x@sc.example.test\"")]
    [InlineData("repositoryIds", "[]")]
    [InlineData("repositoryIds", "[7,7]")]
    [InlineData("accessKeyRef", "\"0123456789abcdef0123456789abcdef\"")]
    [InlineData("secretKeyRef", "\"PLANTED value\"")]
    [InlineData("overlapHours", "0")]
    public void Unsafe_configuration_is_refused_without_repeating_it(string name, string value)
    {
        var config = JsonSerializer.Deserialize<Dictionary<string, object>>(Config)!;
        config[name] = JsonDocument.Parse(value).RootElement;
        var issue = Assert.Single(_adapter.ValidateConfig(JsonSerializer.SerializeToElement(config)));
        Assert.Equal(name, issue.Field);
        Assert.DoesNotContain(Planted, issue.ToString());
        Assert.DoesNotContain("abcdef", issue.ToString());
    }

    [Fact]
    public void Configuration_names_the_settings_that_are_missing()
    {
        Assert.Empty(_adapter.ValidateConfig(JsonDocument.Parse(Config).RootElement));
        Assert.Equal(["baseUrl", "repositoryIds", "accessKeyRef", "secretKeyRef"], _adapter.ValidateConfig(null).Select(i => i.Field));
    }

    [Fact]
    public void All_three_adapters_are_discovered_with_complete_descriptors()
    {
        // The registrations are created the way a container without an HTTP handler would: through the parameterless constructor.
        var registry = new AdapterRegistry(new ServiceCollection().AddCoveConnectors()
            .Where(s => s.ServiceType == typeof(ISourceAdapter)).Select(s => (ISourceAdapter)Activator.CreateInstance(s.ImplementationType!)!));
        Assert.IsAssignableFrom<IPullAdapter>(registry.Find("tenable.security-center"));
        Assert.IsAssignableFrom<IFileAdapter>(registry.Find("tenable.nessus-xml"));
        Assert.IsAssignableFrom<IFileAdapter>(registry.Find("tenable.cipher-inventory-attachment"));
        Assert.All(registry.List().Where(d => d.Kind.StartsWith("tenable.", StringComparison.Ordinal)), d =>
        {
            Assert.Equal(["offered", "tested"], d.EvidenceStates);
            Assert.Equal("none", d.DeletionSemantics);
            Assert.Equal(d.FieldAllowlist.Distinct().Count(), d.FieldAllowlist.Count);
        });
    }
}
