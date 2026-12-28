using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// One real thing is counted once, however many connections report it, and a connection can be removed. Every test makes
/// its own connections in the East site and removes them, which is also what proves that a removal leaves nothing behind.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class IdentityTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Site = "east";
    // The days these tests report traffic for. No other test looks at them.
    private const string Days = "from=2026-12-06T00:00:00Z&to=2026-12-08T00:00:00Z";
    private readonly List<Guid> _made = [];
    private CoveClient _admin = null!;
    private CoveClient _all = null!;
    private string _before = "";

    public async Task InitializeAsync()
    {
        _admin = await fx.SignInAsync("demo:admin");
        _all = await fx.SignInAsync("demo:all");
        _before = await FiguresAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var id in Enumerable.Reverse(_made)) if (await _admin.StatusAsync(Site, $"/api/v1/connectors/{id}/removal") == 200) await RemoveAsync(id);
        Assert.Equal(_before, await FiguresAsync());
    }

    /// <summary>What the site holds and counts, to compare before and after.</summary>
    private async Task<string> FiguresAsync()
    {
        var assets = await ItemsAsync("/api/v1/assets?limit=500");
        var systems = (await ItemsAsync("/api/v1/applications")).Where(a => a.GetProperty("retiredAt").ValueKind == JsonValueKind.Null).ToList();
        var capability = await _all.GetAsync(Site, "/api/v1/capability?" + CoveFixture.Window);
        var coverage = await _all.GetAsync(Site, "/api/v1/coverage?" + CoveFixture.Window);
        var flows = await _all.GetAsync(Site, "/api/v1/observations?limit=1");
        return JsonSerializer.Serialize(new
        {
            assets = assets.Select(a => a.GetProperty("name").GetString()).Order(),
            systems = systems.Select(a => $"{a.GetProperty("name").GetString()} {a.GetProperty("services")} {a.GetProperty("assets")}").Order(),
            addresses = capability.GetProperty("endpoints").EnumerateArray().Select(e => $"{e.GetProperty("hostname")}:{e.GetProperty("port")} {e.GetProperty("status")}").Order(),
            population = coverage.GetProperty("population").GetInt32(),
            flows = flows.GetProperty("total").GetInt32(),
            open = (await ItemsAsync("/api/v1/matches")).Count,
            certificates = (await ItemsAsync("/api/v1/certificates")).Count,
        });
    }

    private async Task<List<JsonElement>> ItemsAsync(string path) => [.. (await _all.GetAsync(Site, path)).GetProperty("items").EnumerateArray()];
    private static bool Named(JsonElement e, string name) => e.GetProperty("name").GetString() == name;
    private static List<string> SeenBy(JsonElement e) => [.. e.GetProperty("seenBy").EnumerateArray().Select(s => s.GetString()!)];

    private async Task<Guid> ConnectAsync(string name, string kind, bool authoritative = false)
    {
        var response = await _admin.SendAsync(HttpMethod.Post, Site, "/api/v1/connectors", JsonContent.Create(new { code = Code(name), name, adapterKind = kind, authoritative }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        _made.Add(id);
        return id;
    }

    private static string Code(string name) => name.ToLowerInvariant().Replace(' ', '-');

    private Task<JsonElement> SendAsync(string name, string content, bool complete = false, string expect = "succeeded", string extension = "json") =>
        _all.ImportFileAsync(Site, Code(name), "/upload/file." + extension, complete, expect, Encoding.UTF8.GetBytes(content));

    private async Task<JsonElement> RemoveAsync(Guid id)
    {
        var preview = await _admin.GetAsync(Site, $"/api/v1/connectors/{id}/removal");
        var removed = await _admin.SendAsync(HttpMethod.Post, Site, $"/api/v1/connectors/{id}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
        Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        return await removed.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Sys(string text) => Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>One system with one service, one server and one server address, as a CMDB exports it.</summary>
    private static string Cmdb(string system, string server, string address, string host, string ids, bool withServer = true)
    {
        const string When = "2026-11-21 09:00:00";
        var (app, service, ci) = (Sys(ids + "app"), Sys(ids + "service"), Sys(ids + "ci"));
        return JsonSerializer.Serialize(new
        {
            schema = "cove.cmdb-snapshot/1",
            instance = "cmdb.example.test",
            exportedAt = "2026-12-01T05:30:00Z",
            complete = true,
            site = Site,
            tables = new Dictionary<string, object[]>
            {
                ["cmdb_ci_business_app"] = [new { sys_id = app, name = system, sys_class_name = "cmdb_ci_business_app", used_for = "Production", install_status = "Installed", sys_updated_on = When, sys_mod_count = "1" }],
                ["cmdb_ci_service"] = [new { sys_id = service, name = system, sys_class_name = "cmdb_ci_service", u_business_app = app, used_for = "Production", install_status = "Installed", sys_updated_on = When, sys_mod_count = "1" }],
                ["cmdb_ci"] =
                [
                    .. withServer ? new object[] { new { sys_id = ci, name = server, sys_class_name = "cmdb_ci_server", fqdn = server + ".example.test", ip_address = address, u_business_app = app, u_endpoints = new[] { new { hostname = host, port = 443, transport = "TCP", protocol = "TLS" } }, sys_updated_on = When, sys_mod_count = "1" } } : [],
                    new { sys_id = Sys(ids + "ws"), name = "ws-" + Sys(ids)[..6], sys_class_name = "cmdb_ci_computer", ip_address = "", u_client_group = "", sys_updated_on = When, sys_mod_count = "1" },
                ],
                ["cmdb_sam_sw_install"] = [],
                ["cmdb_rel_ci"] = [],
                ["service_segments"] = withServer ? [new { service, sequence = 1, name = "Clients to " + server, initiator_client_group = "twin-clients", target_ci = ci, target_hostname = host, target_port = 443, target_transport = "TCP", target_protocol = "TLS", sys_updated_on = When, sys_mod_count = "1" }] : [],
            },
        });
    }

    private static string Scan(string id, string address, string hostname, string at, bool offered, string extra = "") =>
        $$"""{"schema":"cove.tls-scan/1","scanId":"{{id}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.77.0.0/24","startedAt":"{{at}}","hosts":[{"address":"{{address}}","hostname":"{{hostname}}","endpoints":[{"port":443,"observedAt":"{{at}}","protocol":"TLSv1.3","groupsAccepted":[{{(offered ? "\"X25519MLKEM768\"," : "")}}"X25519"],"groupsRefused":[{{(offered ? "" : "\"X25519MLKEM768\"")}}]}{{extra}}]}]}""";

    private async Task<List<JsonElement>> AddressesAsync(string host) =>
        [.. (await _all.GetAsync(Site, "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().Where(e => e.GetProperty("hostname").GetString() == host)];

    [Fact]
    public async Task The_same_inventory_from_two_connections_is_one_system_one_asset_and_one_address_credited_to_both()
    {
        await ConnectAsync("Twin CMDB one", "cmdb.snapshot", authoritative: true);
        await ConnectAsync("Twin CMDB two", "cmdb.snapshot");
        var file = Cmdb("Twin Orders", "twin-srv-01", "10.77.0.10", "orders.twin.example.test", "a");
        await SendAsync("Twin CMDB one", file, complete: true);
        await SendAsync("Twin CMDB two", file, complete: true);

        string[] both = ["Twin CMDB one", "Twin CMDB two"];
        async Task CheckAsync()
        {
            var system = Assert.Single(await ItemsAsync("/api/v1/applications"), a => Named(a, "Twin Orders"));
            Assert.Equal(both, SeenBy(system));
            Assert.Equal((1, 1), (system.GetProperty("services").GetInt32(), system.GetProperty("assets").GetInt32()));
            var asset = Assert.Single(await ItemsAsync("/api/v1/assets"), a => Named(a, "twin-srv-01"));
            Assert.Equal(both, SeenBy(asset));
            Assert.Single(asset.GetProperty("endpoints").EnumerateArray());
            Assert.Single((await _all.GetAsync(Site, "/api/v1/coverage?" + CoveFixture.Window)).GetProperty("systems").EnumerateArray(), s => Named(s, "Twin Orders"));
        }
        await CheckAsync();
        Assert.Equal(both, SeenBy(Assert.Single(await AddressesAsync("orders.twin.example.test"))));

        // The same file again, and with other sys_ids but the same names and addresses: still one of each.
        await SendAsync("Twin CMDB two", file, complete: true);
        await CheckAsync();
        await ConnectAsync("Twin CMDB three", "cmdb.snapshot");
        await SendAsync("Twin CMDB three", Cmdb("Twin Orders", "twin-srv-01", "10.77.0.10", "orders.twin.example.test", "b"), complete: true);
        both = [.. both, "Twin CMDB three"];
        Array.Sort(both, StringComparer.OrdinalIgnoreCase);
        await CheckAsync();

        // Two scans of that server disagree. The newest result decides and both stay as evidence under the one address.
        await ConnectAsync("Twin scan one", "cove.tls-scan");
        await ConnectAsync("Twin scan two", "cove.tls-scan");
        await SendAsync("Twin scan one", Scan("twin-1", "10.77.0.10", "twin-srv-01.example.test", "2026-12-01T03:00:00Z", offered: true));
        Assert.Equal("offered", Assert.Single(await AddressesAsync("orders.twin.example.test")).GetProperty("status").GetString());
        await SendAsync("Twin scan two", Scan("twin-2", "10.77.0.10", "10.77.0.10", "2026-12-01T04:00:00Z", offered: false));
        var address = Assert.Single(await AddressesAsync("orders.twin.example.test"));
        Assert.Equal("negative", address.GetProperty("status").GetString());
        Assert.Equal(["Twin scan one", "Twin scan two"], address.GetProperty("evidence").EnumerateArray().Select(e => e.GetProperty("source").GetString()).Distinct().Order());
        Assert.Equal(5, SeenBy(address).Count);
        Assert.Empty(await AddressesAsync("twin-srv-01.example.test"));
        Assert.Empty(await AddressesAsync("10.77.0.10"));
        Assert.Single(await ItemsAsync("/api/v1/applications"), a => Named(a, "Twin Orders"));
        Assert.DoesNotContain(await ItemsAsync("/api/v1/applications"), a => a.GetProperty("name").GetString() is "twin-srv-01.example.test" or "10.77.0.10");
    }

    [Fact]
    public async Task A_scan_that_came_first_gives_way_to_the_inventory_and_comes_back_when_the_inventory_is_removed()
    {
        await ConnectAsync("First scan", "cove.tls-scan");
        await SendAsync("First scan", Scan("first-1", "10.77.0.20", "first-srv.example.test", "2026-12-01T03:00:00Z", offered: false));
        Assert.Single(await ItemsAsync("/api/v1/applications"), a => Named(a, "first-srv.example.test"));
        Assert.Single(await AddressesAsync("first-srv.example.test"));

        var cmdb = await ConnectAsync("Later CMDB", "cmdb.snapshot", authoritative: true);
        await SendAsync("Later CMDB", Cmdb("Later Orders", "first-srv", "10.77.0.20", "later.example.test", "c"), complete: true);
        Assert.DoesNotContain(await ItemsAsync("/api/v1/applications"), a => Named(a, "first-srv.example.test"));
        Assert.Equal(["First scan", "Later CMDB"], SeenBy(Assert.Single(await ItemsAsync("/api/v1/assets"), a => Named(a, "first-srv"))));
        // The scan's result moved with the server address.
        Assert.Empty(await AddressesAsync("first-srv.example.test"));
        Assert.Equal("negative", Assert.Single(await AddressesAsync("later.example.test")).GetProperty("status").GetString());

        var preview = await _admin.GetAsync(Site, $"/api/v1/connectors/{cmdb}/removal");
        Assert.True(preview.GetProperty("counts").GetProperty("shared").GetInt32() >= 1);
        await RemoveAsync(cmdb);
        Assert.Single(await ItemsAsync("/api/v1/applications"), a => Named(a, "first-srv.example.test"));
        Assert.Equal("negative", Assert.Single(await AddressesAsync("first-srv.example.test")).GetProperty("status").GetString());
        Assert.Empty(await AddressesAsync("later.example.test"));
    }

    [Fact]
    public async Task A_result_of_testssl_joins_the_server_that_inventory_describes_as_a_scan_does()
    {
        await ConnectAsync("Tool CMDB", "cmdb.snapshot", authoritative: true);
        await SendAsync("Tool CMDB", Cmdb("Tool Orders", "tool-srv", "10.77.0.21", "tool-orders.example.test", "t"), complete: true);
        await ConnectAsync("Tool results", "tls.test-tools");
        var file = await File.ReadAllTextAsync(Path.Combine(fx.RepoRoot, "fixtures/tls-tools/testssl-pretty.json"));
        await SendAsync("Tool results", file.Replace("10.20.0.31", "10.77.0.21", StringComparison.Ordinal).Replace("1796119200", "1796094000", StringComparison.Ordinal));

        // The file calls the machine by another name. The address is the same, so it is the same machine and the same system.
        Assert.Equal(["Tool CMDB", "Tool results"], SeenBy(Assert.Single(await ItemsAsync("/api/v1/assets"), a => Named(a, "tool-srv"))));
        Assert.DoesNotContain(await ItemsAsync("/api/v1/applications"), a => Named(a, "intranet.example.test"));
        Assert.Equal("negative", Assert.Single(await AddressesAsync("tool-orders.example.test")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_same_name_with_another_address_is_a_question_and_the_answer_is_kept()
    {
        await ConnectAsync("Ask CMDB one", "cmdb.snapshot", authoritative: true);
        await ConnectAsync("Ask CMDB two", "cmdb.snapshot", authoritative: true);
        await SendAsync("Ask CMDB one", Cmdb("Ask Alpha", "ask-srv", "10.77.0.30", "alpha.example.test", "d"), complete: true);
        await SendAsync("Ask CMDB two", Cmdb("Ask Beta", "ask-srv", "10.77.0.31", "beta.example.test", "e"), complete: true);

        async Task<List<JsonElement>> TwinsAsync(string status = "open") => [.. (await ItemsAsync("/api/v1/matches?status=" + status)).Where(m => m.GetProperty("aspect").GetString() == "sameAsset" && m.GetProperty("computer").GetString()!.StartsWith("ask-srv", StringComparison.Ordinal))];
        async Task<int> CountAsync() => (await ItemsAsync("/api/v1/assets")).Count(a => Named(a, "ask-srv"));
        var question = Assert.Single(await TwinsAsync());
        Assert.Equal(2, await CountAsync());
        var id = question.GetProperty("id").GetString();
        var other = Assert.Single(question.GetProperty("candidates").EnumerateArray()).GetProperty("assetId").GetGuid();
        async Task<HttpStatusCode> DecideAsync(object body) => (await _all.SendAsync(HttpMethod.Post, Site, $"/api/v1/matches/{id}/decisions", JsonContent.Create(body))).StatusCode;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, await DecideAsync(new { decision = "confirm", reason = "Same machine", assetId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.OK, await DecideAsync(new { decision = "confirm", reason = "It has two network cards", assetId = other }));
        Assert.Equal(1, await CountAsync());
        // The answer holds when the file is sent again, and can be taken back.
        await SendAsync("Ask CMDB two", Cmdb("Ask Beta", "ask-srv", "10.77.0.31", "beta.example.test", "e"), complete: true);
        Assert.Equal(1, await CountAsync());
        Assert.Equal(HttpStatusCode.OK, await DecideAsync(new { decision = "reverse", reason = "Wrong" }));
        Assert.Equal(2, await CountAsync());
        Assert.Single(await TwinsAsync());
        Assert.Equal(HttpStatusCode.OK, await DecideAsync(new { decision = "reject", reason = "Two machines" }));
        await SendAsync("Ask CMDB two", Cmdb("Ask Beta", "ask-srv", "10.77.0.31", "beta.example.test", "e"), complete: true);
        Assert.Equal(2, await CountAsync());
        Assert.Empty(await TwinsAsync());
        Assert.Single(await TwinsAsync("rejected"));
    }

    private static string Micros(string at, int milliseconds = 0) => ((DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds() + milliseconds) * 1000).ToString(CultureInfo.InvariantCulture);

    private string Reported(string computer, string at, int port, string group)
    {
        var line = File.ReadLines(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "cipherazzi-baseline-a.jsonl")).First();
        using var doc = JsonDocument.Parse(line);
        var node = System.Text.Json.Nodes.JsonNode.Parse(line)!;
        node["id"] = Sys(computer + port + at).ToUpperInvariant() + Sys(at).ToUpperInvariant();
        node["database_id"] = Sys("identity" + computer);
        node["computer"] = computer;
        node["timestamp_us"] = long.Parse(Micros(at, 900), CultureInfo.InvariantCulture);
        var p = node["payload"]!;
        p["flow_id"] = port;
        p["first_us"] = long.Parse(Micros(at), CultureInfo.InvariantCulture);
        p["last_us"] = long.Parse(Micros(at, 900), CultureInfo.InvariantCulture);
        (p["source_address"], p["source_port"], p["destination_address"], p["sni"]) = ("10.77.1.5", port, "10.77.0.40", "flows.twin.example.test");
        (p["group_name"], p["key_exchange"]) = (group, group);
        p["evidence"]!["selected_group_id"] = group == "X25519" ? 29 : 4588;
        p["evidence"]!["group_class"] = group == "X25519" ? "Classical" : "Hybrid";
        return node.ToJsonString();
    }

    private static string Sensed(string uid, string at, int port, string group) =>
        $$"""{"ts":{{(DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds() / 1000.0).ToString("F3", CultureInfo.InvariantCulture)}},"uid":"{{uid}}","id.orig_h":"10.77.1.5","id.orig_p":{{port}},"id.resp_h":"10.77.0.40","id.resp_p":443,"version":"TLSv13","cipher":"TLS_AES_256_GCM_SHA384","curve":"{{group}}","server_name":"flows.twin.example.test","resumed":false,"established":true,"ssl_history":"CsiI"}""";

    [Fact]
    public async Task One_connection_event_from_two_sources_is_counted_once_and_both_records_stay()
    {
        var own = await ConnectAsync("Event publisher", "cipherazzi.publisher-jsonl");
        await ConnectAsync("Event sensor", "zeek.ssl-log");
        await SendAsync("Event sensor", string.Join('\n', Sensed("CEv1", "2026-12-06T10:00:01Z", 50501, "x25519"), Sensed("CEv2", "2026-12-06T11:00:00Z", 50502, "x25519"), Sensed("CEv3", "2026-12-06T12:00:00Z", 50503, "x25519")) + "\n", extension: "jsonl");
        async Task<List<JsonElement>> EventsAsync() => [.. (await _all.GetAsync(Site, "/api/v1/observations?limit=100&" + Days)).GetProperty("items").EnumerateArray()];
        Assert.Equal(3, (await EventsAsync()).Count);

        // The first is the same event a second apart. The second is a later connection from the same port, and in the
        // third the two sources read different key exchanges: neither is the same event.
        await SendAsync("Event publisher", string.Join('\n', Reported("ws-ev", "2026-12-06T10:00:00Z", 50501, "X25519"), Reported("ws-ev", "2026-12-06T11:10:00Z", 50502, "X25519"), Reported("ws-ev", "2026-12-06T12:00:00Z", 50503, "X25519MLKEM768")) + "\n", extension: "jsonl");
        var events = await EventsAsync();
        Assert.Equal(5, events.Count);
        Assert.Equal(5, (await _all.GetAsync(Site, "/api/v1/observations?limit=1&" + Days)).GetProperty("total").GetInt32());
        // The computer's own report counts, and names the sensor's record, which still opens.
        var counted = Assert.Single(events, e => e.GetProperty("observedAt").GetDateTimeOffset() < DateTimeOffset.Parse("2026-12-06T10:30:00Z", CultureInfo.InvariantCulture));
        Assert.Equal("Event publisher", counted.GetProperty("source").GetProperty("name").GetString());
        var detail = await _all.GetAsync(Site, "/api/v1/observations/" + counted.GetProperty("id").GetString());
        var twin = Assert.Single(detail.GetProperty("alsoReportedBy").EnumerateArray());
        Assert.Equal("Event sensor", twin.GetProperty("source").GetString());
        Assert.Equal("countedElsewhere", (await _all.GetAsync(Site, "/api/v1/observations/" + twin.GetProperty("id").GetString())).GetProperty("counting").GetString());

        // Without the publisher the sensor's record of that event counts again.
        await RemoveAsync(own);
        events = await EventsAsync();
        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal("Event sensor", e.GetProperty("source").GetProperty("name").GetString()));
        Assert.Equal("connectionRemoved", (await _all.GetAsync(Site, "/api/v1/observations/" + counted.GetProperty("id").GetString())).GetProperty("counting").GetString());
    }

    [Fact]
    public async Task What_an_owner_stated_keeps_its_last_value_when_another_import_makes_the_name_ambiguous()
    {
        await ConnectAsync("Stated CMDB", "cmdb.snapshot", authoritative: true);
        await SendAsync("Stated CMDB", Cmdb("Stated System", "stated-srv", "10.77.0.50", "stated.example.test", "f"), complete: true);
        await ConnectAsync("Stated facts", "cove.facts");
        await SendAsync("Stated facts", """{"schema":"cove.facts/1","sourceId":"stated-facts","generatedAt":"2026-12-01T18:00:00Z","facts":[{"kind":"designation","id":"st-1","subjectType":"system","subjectKey":"Stated System","reference":"GOV-1","evidenceState":"declared","attributes":{"highValue":"true","sensitivityEndDate":"2041-12-31"}}]}""");

        // A finding about that system's service, as an active policy would have opened it.
        Guid finding;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = await InSiteAsync(scope);
            var segment = await db.ServiceSegments.FirstAsync(s => s.Name == "Clients to stated-srv");
            var profile = new PolicyProfile { Key = "identity-fictional", Name = "Fictional (identity test)", Fictional = true, CreatedBy = "test", CreatedAt = DateTimeOffset.UtcNow };
            var f = new Finding { Key = "identity-fictional/x/x/x/segment:" + segment.Id.ToString("N"), ProfileId = profile.Id, RuleKey = "x", PolicyFamily = "x", Purpose = "keyEstablishment", ServiceId = segment.ServiceId, SegmentId = segment.Id, Title = "Identity test", Status = FindingStatus.Open, CurrentResult = "fail" };
            db.AddRange(profile, f);
            await db.SaveChangesAsync();
            finding = f.Id;
        }
        async Task<JsonElement> FactorAsync(string factor) => (await _all.GetAsync(Site, $"/api/v1/findings/{finding}")).GetProperty("summary").GetProperty("priority").GetProperty("factors").EnumerateArray().First(f => f.GetProperty("factor").GetString() == factor);
        Assert.Equal("2041-12-31", (await FactorAsync("longLivedSensitivity")).GetProperty("value").GetString());
        Assert.Equal(JsonValueKind.Null, (await FactorAsync("longLivedSensitivity")).GetProperty("note").ValueKind);

        // Another inventory has a system of the same name and no server in common with this one.
        var second = await ConnectAsync("Stated CMDB two", "cmdb.snapshot", authoritative: true);
        await SendAsync("Stated CMDB two", Cmdb("Stated System", "other-srv", "10.77.0.51", "other.example.test", "g"), complete: true);
        foreach (var (name, value) in new[] { ("longLivedSensitivity", "2041-12-31"), ("highValue", "yes") })
        {
            var factor = await FactorAsync(name);
            Assert.Equal((value, false), (factor.GetProperty("value").GetString(), factor.GetProperty("missing").GetBoolean()));
            Assert.Contains("2 inventory records in this site share this name", factor.GetProperty("note").GetString());
        }
        Assert.Contains(await ItemsAsync("/api/v1/matches"), m => m.GetProperty("aspect").GetString() == "sameSystem" && m.GetProperty("computer").GetString()!.StartsWith("Stated System", StringComparison.Ordinal));
        await RemoveAsync(second);
        Assert.Equal(JsonValueKind.Null, (await FactorAsync("longLivedSensitivity")).GetProperty("note").ValueKind);

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = await InSiteAsync(scope);
            await db.Findings.Where(f => f.Id == finding).ExecuteDeleteAsync();
            await db.PolicyProfiles.Where(p => p.Key == "identity-fictional").ExecuteDeleteAsync();
        }
    }

    private static async Task<CoveDbContext> InSiteAsync(AsyncServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set((await db.Sites.AsNoTracking().FirstAsync(s => s.Code == Site)).Id, "test", "system");
        return db;
    }

    private static string Nessus(params string[] addresses) => """<?xml version="1.0" encoding="UTF-8" ?><NessusClientData_v2><Report name="identity">""" + string.Concat(addresses.Select(a =>
        $"""<ReportHost name="{a}"><HostProperties><tag name="host-ip">{a}</tag><tag name="HOST_START_TIMESTAMP">1796094000</tag><tag name="HOST_END_TIMESTAMP">1796094360</tag></HostProperties><ReportItem port="443" svc_name="www" protocol="tcp" severity="0" pluginID="277650" pluginName="Remote Services Not Using Post-Quantum Ciphers" pluginFamily="General"><plugin_modification_date>2025/12/08</plugin_modification_date><script_version>1.1</script_version></ReportItem></ReportHost>""")) + "</Report></NessusClientData_v2>";

    [Fact]
    public async Task Scanned_servers_that_inventory_does_not_hold_are_listed_and_each_import_counts_its_own()
    {
        await ConnectAsync("Unknown scan one", "tenable.nessus-xml");
        var second = await ConnectAsync("Unknown scan two", "tenable.nessus-xml");
        var one = await SendAsync("Unknown scan one", Nessus("10.77.0.60", "10.77.0.61"), extension: "nessus");
        Assert.Equal(2, one.GetProperty("counts").GetProperty("unresolved").GetInt32());
        Assert.Equal(2, one.GetProperty("notInInventory").GetProperty("total").GetInt32());
        // The next import does not carry what was already waiting.
        var two = await SendAsync("Unknown scan two", Nessus("10.77.0.62"), extension: "nessus");
        Assert.Equal(1, two.GetProperty("counts").GetProperty("unresolved").GetInt32());
        Assert.Equal("10.77.0.62", Assert.Single(two.GetProperty("notInInventory").GetProperty("items").EnumerateArray()).GetProperty("address").GetString());

        var all = await _all.GetAsync(Site, "/api/v1/scan-results/not-in-inventory");
        foreach (var address in new[] { "10.77.0.60", "10.77.0.61", "10.77.0.62" }) Assert.Single(all.GetProperty("items").EnumerateArray(), s => s.GetProperty("address").GetString() == address);
        Assert.Equal(1, (await _all.GetAsync(Site, "/api/v1/scan-results/not-in-inventory?connectorId=" + second)).GetProperty("total").GetInt32());

        // An inventory that holds the address takes the server off the list.
        await ConnectAsync("Unknown CMDB", "cmdb.snapshot", authoritative: true);
        await SendAsync("Unknown CMDB", Cmdb("Unknown Orders", "unknown-srv", "10.77.0.62", "unknown.example.test", "h"), complete: true);
        Assert.Equal(0, (await _all.GetAsync(Site, "/api/v1/scan-results/not-in-inventory?connectorId=" + second)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_file_sent_again_with_the_same_known_gaps_is_delivered_not_rejecting()
    {
        var id = await ConnectAsync("Repeat sensor", "zeek.ssl-log");
        var file = Sensed("CRp1", "2026-12-07T10:00:00Z", 50601, "x25519") + "\n{\"ts\":\"not a time\",\"uid\":\"CRp2\"}\n";
        await SendAsync("Repeat sensor", file, expect: "partial", extension: "jsonl");
        var again = await SendAsync("Repeat sensor", file, expect: "partial", extension: "jsonl");
        Assert.Equal((0, 1, 1), (again.GetProperty("counts").GetProperty("accepted").GetInt32(), again.GetProperty("counts").GetProperty("duplicate").GetInt32(), again.GetProperty("counts").GetProperty("rejected").GetInt32()));
        Assert.Equal("ok", Assert.Single(await ItemsAsync("/api/v1/connectors/status"), s => s.GetProperty("id").GetGuid() == id).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_connection_is_renamed_made_the_system_of_record_and_removed_with_what_only_it_brought()
    {
        var id = await ConnectAsync("Page CMDB", "cmdb.snapshot");
        await ConnectAsync("Other CMDB", "cmdb.snapshot");
        async Task<JsonElement> ReadAsync(Guid of) => Assert.Single(await ItemsAsync("/api/v1/connectors"), c => c.GetProperty("id").GetGuid() == of);
        async Task<HttpResponseMessage> PatchAsync(CoveClient who, object body) => await who.SendAsync(HttpMethod.Patch, Site, $"/api/v1/connectors/{id}", JsonContent.Create(body));
        async Task<string> VersionAsync() => (await ReadAsync(id)).GetProperty("version").GetString()!;
        var ops = await fx.SignInAsync("demo:ops");

        Assert.Equal(HttpStatusCode.Forbidden, (await PatchAsync(ops, new { name = "Mine", version = await VersionAsync() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchAsync(_admin, new { name = "Other CMDB", version = await VersionAsync() })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PatchAsync(_admin, new { name = "  ", version = await VersionAsync() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(_admin, new { name = "Page CMDB renamed", authoritative = true, version = await VersionAsync() })).StatusCode);
        Assert.Equal(("Page CMDB renamed", true), ((await ReadAsync(id)).GetProperty("name").GetString(), (await ReadAsync(id)).GetProperty("authoritative").GetBoolean()));

        // A system of record retires what a later complete file no longer carries.
        await SendAsync("Page CMDB", Cmdb("Page Orders", "page-srv", "10.77.0.70", "page.example.test", "i"), complete: true);
        await SendAsync("Page CMDB", Cmdb("Page Orders", "page-srv", "10.77.0.70", "page.example.test", "i", withServer: false), complete: true);
        Assert.DoesNotContain(await ItemsAsync("/api/v1/assets"), a => Named(a, "page-srv"));
        await SendAsync("Page CMDB", Cmdb("Page Orders", "page-srv", "10.77.0.70", "page.example.test", "i"), complete: true);
        await SendAsync("Other CMDB", Cmdb("Page Orders", "page-srv", "10.77.0.70", "page.example.test", "i"), complete: true);

        // Removal needs an administrator, the exact name and the version that was read.
        var path = $"/api/v1/connectors/{id}/removal";
        async Task<HttpStatusCode> TryAsync(CoveClient who, string name, string version) => (await who.SendAsync(HttpMethod.Post, Site, path, JsonContent.Create(new { name, version }))).StatusCode;
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(ops, "Page CMDB renamed", await VersionAsync()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await TryAsync(_admin, "Page CMDB", await VersionAsync()));
        Assert.Equal(HttpStatusCode.Conflict, await TryAsync(_admin, "Page CMDB renamed", "00"));
        var counts = await RemoveAsync(id);
        // Everything but nothing of its own: the other connection holds the same system, service and machines.
        Assert.Equal((0, 0, 0), (counts.GetProperty("systems").GetInt32(), counts.GetProperty("services").GetInt32(), counts.GetProperty("assets").GetInt32()));
        Assert.True(counts.GetProperty("shared").GetInt32() >= 4);

        Assert.Equal(["Other CMDB"], SeenBy(Assert.Single(await ItemsAsync("/api/v1/assets"), a => Named(a, "page-srv"))));
        Assert.Single(await AddressesAsync("page.example.test"));
        foreach (var list in new[] { "/api/v1/connectors", "/api/v1/connectors/status" }) Assert.DoesNotContain(await ItemsAsync(list), c => c.GetProperty("id").GetGuid() == id);
        Assert.Equal(404, await _admin.StatusAsync(Site, path));
        Assert.NotEqual(HttpStatusCode.Accepted, (await _all.PreviewAsync(Site, "page-cmdb", "/upload/file.json", bytes: "{}"u8.ToArray())).StatusCode);
        // The rows, revisions and audit trail are all still there, and the name is free.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = await InSiteAsync(scope);
            Assert.True(await db.SourceRecordRevisions.AnyAsync(r => r.SourceInstanceId == id));
            Assert.True(await db.Assets.AnyAsync(a => a.SourceInstanceId == id && a.RetiredAt != null));
            var audit = await db.AuditEvents.SingleAsync(e => e.Action == "connector.removed" && e.ResourceId == id.ToString());
            Assert.Contains("\"shared\":", audit.DetailsJson);
            Assert.Contains("Page CMDB renamed", audit.DetailsJson);
            Assert.Contains(await db.AuditEvents.Where(e => e.Action == "connector.updated" && e.ResourceId == id.ToString()).Select(e => e.DetailsJson).ToListAsync(), d => d!.Contains("\"previousName\":\"Page CMDB\"", StringComparison.Ordinal));
        }
        await ConnectAsync("Page CMDB renamed", "cmdb.snapshot");
    }

    [Fact]
    public async Task Revoking_a_diver_frees_its_name_for_the_one_that_takes_its_place()
    {
        async Task<HttpResponseMessage> AskAsync(string kind, string target) => await _admin.SendAsync(HttpMethod.Post, Site, "/api/v1/divers", JsonContent.Create(new { kind, name = "Name scan", target }));
        var first = (await (await AskAsync("tls-scan", "10.78.0.0/28")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("diver");
        Assert.Equal(HttpStatusCode.Conflict, (await AskAsync("tls-scan", "10.78.0.0/28")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(HttpMethod.Post, Site, $"/api/v1/divers/{first.GetProperty("id").GetString()}/revoke")).StatusCode);
        // Another range is another connection, and needs a name of its own.
        Assert.Equal(HttpStatusCode.Conflict, (await AskAsync("tls-scan", "10.79.0.0/28")).StatusCode);
        var again = await AskAsync("tls-scan", "10.78.0.0/28");
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        var second = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("diver");
        Assert.NotEqual(first.GetProperty("id").GetString(), second.GetProperty("id").GetString());
        // It delivers to the same connection, so there is one of that name.
        var connection = Assert.Single(await ItemsAsync("/api/v1/connectors"), c => Named(c, "Name scan"));
        _made.Add(connection.GetProperty("id").GetGuid());
    }
}
