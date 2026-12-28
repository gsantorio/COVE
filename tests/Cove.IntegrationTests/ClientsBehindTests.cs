using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Which clients do not use the quantum-safe key exchange their server accepts, from every kind of evidence, and who may read it.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ClientsBehindTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Site = "east";
    // The day the fixtures report. No other test looks at it.
    private const string Day = "from=2026-12-08T00:00:00Z&to=2026-12-09T00:00:00Z";
    private readonly List<Guid> _made = [];
    private CoveClient _admin = null!;
    private CoveClient _all = null!;

    public async Task InitializeAsync() => (_admin, _all) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:all"));

    public async Task DisposeAsync()
    {
        foreach (var id in Enumerable.Reverse(_made))
        {
            var preview = await _admin.GetAsync(Site, $"/api/v1/connectors/{id}/removal");
            var removed = await _admin.SendAsync(HttpMethod.Post, Site, $"/api/v1/connectors/{id}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
            Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        }
    }

    private async Task ConnectAsync(string code, string kind)
    {
        var response = await _admin.SendAsync(HttpMethod.Post, Site, "/api/v1/connectors", JsonContent.Create(new { code, name = code, adapterKind = kind, authoritative = kind == "cmdb.snapshot" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        _made.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private Task<JsonElement> SendAsync(string code, string content, bool complete = false, string expect = "succeeded", string file = "file.json") =>
        _all.ImportFileAsync(Site, code, "/upload/" + file, complete, expect, Encoding.UTF8.GetBytes(content));

    private static async Task<string> ServiceAsync(CoveClient client, string site, string name, string window) =>
        (await client.GetAsync(site, "/api/v1/services?limit=200&" + window)).GetProperty("items").EnumerateArray().Single(s => s.GetProperty("name").GetString() == name).GetProperty("id").GetString()!;

    private static List<JsonElement> List(JsonElement e, string name) => [.. e.GetProperty(name).EnumerateArray()];
    private static string? Text(JsonElement e, string name) => e.GetProperty(name).GetString();
    private static int Number(JsonElement e, string name) => e.GetProperty(name).GetInt32();

    [Fact]
    public async Task Three_machines_with_one_program_version_are_one_group_and_only_readers_of_details_get_their_names()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var payroll = await ServiceAsync(ana, "west", "Payroll", CoveFixture.Window);
        var path = $"/api/v1/services/{payroll}/clients?{CoveFixture.Window}";
        var full = await ana.GetAsync("west", path);
        Assert.False(full.GetProperty("detailHidden").GetBoolean());
        // The gateway accepts it: other clients used it. The step behind the gateway had no traffic, so nothing is said of it.
        var server = Assert.Single(List(full, "servers"));
        Assert.Equal(("payroll.example.test", 443, 3, 3), (Text(server, "hostname"), Number(server, "port"), Number(server, "notQuantumSafe"), Number(server, "machines")));
        var program = Assert.Single(List(server, "programs"));
        Assert.Equal(("OpenJDK|17.0.9", 3), (Text(program, "release"), Number(program, "machines")));
        Assert.NotNull(Text(program, "program"));
        Assert.StartsWith("Upgrade to Java", Text(program, "step"), StringComparison.Ordinal);
        Assert.Equal(["ws-017", "ws-018", "ws-019"], List(program, "seen").Select(m => Text(m, "name")!.ToLowerInvariant()).Order());

        var viewer = await fx.SignInAsync("demo:exec.west");
        var raw = await (await viewer.SendAsync(HttpMethod.Get, "west", path)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("ws-01", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Text(program, "program")!, raw, StringComparison.OrdinalIgnoreCase);
        var part = JsonDocument.Parse(raw).RootElement;
        Assert.True(part.GetProperty("detailHidden").GetBoolean());
        var own = Assert.Single(List(part, "servers"));
        Assert.Equal(("payroll.example.test", 3), (Text(own, "hostname"), Number(own, "machines")));
        Assert.Empty(List(Assert.Single(List(own, "programs")), "seen"));

        Assert.Equal(403, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", path));
        // Another site's service is not there, and its own service of the same name shows nothing of West.
        Assert.Equal(404, await _all.StatusAsync(Site, path));
        Assert.Equal(404, await ana.StatusAsync("west", $"/api/v1/services/{Guid.NewGuid()}/clients?{CoveFixture.Window}"));
    }

    private static string Cmdb()
    {
        const string When = "2026-11-21 09:00:00";
        static string Id(string text) => Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes("behind" + text)));
        object Machine(string name, string address, object[] endpoints) => new { sys_id = Id(name), name, sys_class_name = endpoints.Length > 0 ? "cmdb_ci_server" : "cmdb_ci_computer", fqdn = name + ".example.test", ip_address = address, u_business_app = endpoints.Length > 0 ? Id("app") : null, u_endpoints = endpoints, sys_updated_on = When, sys_mod_count = "1" };
        object Step(int sequence, string host, int port, string protocol) => new { service = Id("service"), sequence, name = protocol, initiator_ci = protocol == "TLS" ? Id("behind-known") : null, initiator_client_group = protocol == "TLS" ? null : "behind-clients", target_ci = Id("login-01"), target_hostname = host, target_port = port, target_transport = "TCP", target_protocol = protocol, sys_updated_on = When, sys_mod_count = "1" };
        return JsonSerializer.Serialize(new
        {
            schema = "cove.cmdb-snapshot/1",
            instance = "behind.example.test",
            exportedAt = "2026-12-01T05:30:00Z",
            complete = true,
            site = Site,
            tables = new Dictionary<string, object[]>
            {
                ["cmdb_ci_business_app"] = [new { sys_id = Id("app"), name = "Behind Login", sys_class_name = "cmdb_ci_business_app", used_for = "Production", install_status = "Installed", sys_updated_on = When, sys_mod_count = "1" }],
                ["cmdb_ci_service"] = [new { sys_id = Id("service"), name = "Behind Login", sys_class_name = "cmdb_ci_service", u_business_app = Id("app"), used_for = "Production", install_status = "Installed", sys_updated_on = When, sys_mod_count = "1" }],
                ["cmdb_ci"] =
                [
                    Machine("login-01", "10.77.8.1", [new { hostname = "behind.example.test", port = 443, transport = "TCP", protocol = "TLS" }, new { hostname = "login-01.example.test", port = 22, transport = "TCP", protocol = "SSH" }]),
                    Machine("behind-known", "198.51.100.50", []),
                    Machine("behind-cloud", "198.51.100.41", []),
                ],
                ["cmdb_sam_sw_install"] = [],
                ["cmdb_rel_ci"] = [],
                ["service_segments"] = [Step(1, "behind.example.test", 443, "TLS"), Step(2, "login-01.example.test", 22, "SSH")],
            },
        });
    }

    private static string Sensed(string uid, int second, string address, string group, string version = "TLSv13") =>
        $$"""{"ts":{{1796731200 + second}}.5,"uid":"{{uid}}","id.orig_h":"{{address}}","id.orig_p":5{{second:0000}},"id.resp_h":"10.77.8.1","id.resp_p":443,"version":"{{version}}","cipher":"TLS_AES_128_GCM_SHA256","curve":"{{group}}","server_name":"behind.example.test","established":true}""";

    [Fact]
    public async Task A_sensor_the_logs_of_an_ssh_server_and_cloudtrail_name_the_clients_by_the_addresses_inventory_holds()
    {
        await ConnectAsync("behind-cmdb", "cmdb.snapshot");
        await SendAsync("behind-cmdb", Cmdb(), complete: true);

        // Zeek: until somebody uses it, nothing shows that the server accepts it, so the clients are not to blame.
        await ConnectAsync("behind-zeek", "zeek.ssl-log");
        await SendAsync("behind-zeek", Sensed("CBehind1", 1, "198.51.100.50", "x25519") + "\n" + Sensed("CBehind2", 2, "198.51.100.77", "x25519") + "\n", file: "ssl.log");
        var service = await ServiceAsync(_all, Site, "Behind Login", Day);
        async Task<List<JsonElement>> ServersAsync() => List(await _all.GetAsync(Site, $"/api/v1/services/{service}/clients?{Day}"), "servers");
        Assert.Empty(await ServersAsync());
        await SendAsync("behind-zeek", Sensed("CBehind3", 3, "198.51.100.77", "X25519MLKEM768") + "\n", file: "ssl.log");
        var web = Assert.Single(await ServersAsync());
        Assert.Equal(("traffic", 3, 2, 2), (Text(web, "acceptedBy"), Number(web, "connections"), Number(web, "notQuantumSafe"), Number(web, "machines")));
        var seen = List(Assert.Single(List(web, "programs")), "seen");
        // Inventory has one machine with the first address and none with the second, which has used it since.
        Assert.Equal([("behind-known", "198.51.100.50", false), (null, "198.51.100.77", true)], seen.Select(m => (Text(m, "name"), Text(m, "address")!, m.GetProperty("alsoQuantumSafe").GetBoolean())));

        // OpenSSH: a scan has to show that the server accepts it, because the log holds only the others.
        var share = (await _all.GetAsync(Site, $"/api/v1/services/{service}?{Day}")).GetProperty("keySelection").GetRawText();
        await ConnectAsync("behind-sshd", "openssh.sshd-journal");
        var log = await SendAsync("behind-sshd", File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures/sshd/journal.jsonl")), expect: "partial", file: "journal.jsonl");
        Assert.Equal((3, 2), (Number(log.GetProperty("counts"), "accepted"), Number(log.GetProperty("counts"), "rejected")));
        Assert.Single(await ServersAsync());
        await ConnectAsync("behind-scan", "cove.tls-scan");
        await SendAsync("behind-scan", """{"schema":"cove.tls-scan/1","scanId":"behind-1","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.77.8.0/24","startedAt":"2026-12-08T03:00:00Z","hosts":[{"address":"10.77.8.1","hostname":"login-01.example.test","endpoints":[],"ssh":[{"port":22,"observedAt":"2026-12-08T03:00:00Z","banner":"SSH-2.0-OpenSSH_10.6","kex":["mlkem768x25519-sha256","curve25519-sha256"],"hostKeys":["ssh-ed25519"]}]}]}""");
        var ssh = Assert.Single(await ServersAsync(), s => Text(s, "protocol") == "SSH");
        Assert.Equal(("test", 22, 3, 3), (Text(ssh, "acceptedBy"), Number(ssh, "port"), Number(ssh, "notQuantumSafe"), Number(ssh, "machines")));
        // No share is worked out from a log that names one side only, here or on the service's page.
        Assert.Equal(JsonValueKind.Null, ssh.GetProperty("connections").ValueKind);
        Assert.Equal(share, (await _all.GetAsync(Site, $"/api/v1/services/{service}?{Day}")).GetProperty("keySelection").GetRawText());
        var logins = Assert.Single(List(ssh, "programs"));
        Assert.Equal("Update the SSH client. OpenSSH uses quantum-safe key exchange by default from version 9.0.", Text(logins, "step"));
        Assert.Contains(List(logins, "seen"), m => Text(m, "name") == "behind-known");
        Assert.Contains(List(logins, "seen"), m => Text(m, "name") is null && Text(m, "address") == "2001:db8::52");

        // Only a machine is known to connect to the first address, so without details that address is not named either.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(x => x.Code == Site).Select(x => x.Id).FirstAsync(), "test", "system");
        var day = new QueryWindow(new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.UtcNow.AddYears(1));
        var stripped = (await scope.ServiceProvider.GetRequiredService<ReadQueries>().ClientsAsync(Guid.Parse(service), day, detail: false, CancellationToken.None))!;
        Assert.Equal(["login-01.example.test", null], stripped.Servers.OrderBy(x => x.Port).Select(x => x.Hostname));
        Assert.DoesNotContain("198.51.100.77", JsonSerializer.Serialize(stripped), StringComparison.Ordinal);
        Assert.DoesNotContain("behind-known", JsonSerializer.Serialize(stripped), StringComparison.Ordinal);
    }

    private static (int Lose, int NotKnown, int Keep) Counts(JsonElement of) => (Number(of, "lose"), Number(of, "notKnown"), Number(of, "keep"));

    [Fact]
    public async Task What_a_stricter_server_would_do_to_the_clients_seen_is_judged_and_named_only_to_readers_of_details()
    {
        await ConnectAsync("strict-cmdb", "cmdb.snapshot");
        await SendAsync("strict-cmdb", Cmdb(), complete: true);
        await ConnectAsync("strict-zeek", "zeek.ssl-log");
        // Before anything shows that the server speaks TLS 1.3, an old version may be the server's doing.
        await SendAsync("strict-zeek", Sensed("CStrict1", 5, "198.51.100.41", "x25519", "TLSv12") + "\n", file: "ssl.log");
        var service = await ServiceAsync(_all, Site, "Behind Login", Day);
        async Task<JsonElement> ServerAsync() => Assert.Single(List(await _all.GetAsync(Site, $"/api/v1/services/{service}/clients?{Day}"), "ifRequired"));
        var alone = await ServerAsync();
        Assert.Equal((false, (0, 1, 0), (0, 1, 0)), (alone.GetProperty("accepts").GetBoolean(), Counts(alone.GetProperty("quantumSafe")), Counts(alone.GetProperty("tls13"))));

        await SendAsync("strict-zeek", Sensed("CStrict2", 1, "198.51.100.50", "x25519") + "\n" + Sensed("CStrict3", 2, "198.51.100.77", "X25519MLKEM768") + "\n", file: "ssl.log");
        var server = await ServerAsync();
        Assert.True(server.GetProperty("accepts").GetBoolean());
        // Old version: lost either way. Classical in TLS 1.3: it may support more than it chose. Quantum-safe: kept.
        Assert.Equal(((1, 1, 1), (1, 0, 2)), (Counts(server.GetProperty("quantumSafe")), Counts(server.GetProperty("tls13"))));
        var groups = List(server.GetProperty("quantumSafe"), "groups");
        Assert.Equal([("lose", "behind-cloud"), ("notKnown", "behind-known"), ("keep", "198.51.100.77")], groups.Select(g => (Text(g, "verdict")!, Assert.Single(List(g, "seen")) is var m ? Text(m, "name") ?? Text(m, "address")! : "")));

        // The same counts without details, and nothing that names a machine.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(x => x.Code == Site).Select(x => x.Id).FirstAsync(), "test", "system");
            var day = new QueryWindow(new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.UtcNow.AddYears(1));
            var stripped = Assert.Single((await scope.ServiceProvider.GetRequiredService<ReadQueries>().ClientsAsync(Guid.Parse(service), day, detail: false, CancellationToken.None))!.IfRequired);
            Assert.Equal((1, 1, 1), (stripped.QuantumSafe.Lose, stripped.QuantumSafe.NotKnown, stripped.QuantumSafe.Keep));
            Assert.All(stripped.QuantumSafe.Groups, g => Assert.Empty(g.Seen));
            var text = JsonSerializer.Serialize(stripped);
            foreach (var name in (string[])["behind-cloud", "behind-known", "198.51.100", "behind.example.test"]) Assert.DoesNotContain(name, text, StringComparison.Ordinal);
        }

        // Another site: neither the service nor its clients.
        Assert.Equal(404, await _all.StatusAsync("west", $"/api/v1/services/{service}/clients?{Day}"));
    }

    [Fact]
    public async Task A_client_that_used_it_with_another_server_would_keep_the_connection_and_another_site_is_no_evidence()
    {
        static object Call(int n, string address, string service, string group) => new
        {
            eventVersion = "1.11",
            eventTime = $"2026-12-08T{n:00}:05:00Z",
            eventSource = service + ".amazonaws.com",
            eventName = "Read",
            awsRegion = "us-west-2",
            sourceIPAddress = address,
            userAgent = "aws-cli/2.40.1 os/linux",
            eventID = $"strict-{service}-{n}",
            eventType = "AwsApiCall",
            eventCategory = "Management",
            tlsDetails = new { tlsVersion = "TLSv1.3", cipherSuite = "TLS_AES_128_GCM_SHA256", clientProvidedHostHeader = service + ".us-west-2.amazonaws.com", keyExchange = group },
        };
        static string Trail(params object[] calls) => JsonSerializer.Serialize(new { Records = calls });
        // On the other site the second client did use it. That belongs to the other site.
        var made = await _admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code = "strict-elsewhere", name = "strict-elsewhere", adapterKind = "aws.cloudtrail", authoritative = false }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var other = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        try
        {
            await _all.ImportFileAsync("west", "strict-elsewhere", "/upload/trail.json", false, "succeeded", Encoding.UTF8.GetBytes(Trail(Call(1, "198.51.100.92", "sts", "X25519MLKEM768"))));
            await ConnectAsync("strict-trail", "aws.cloudtrail");
            await SendAsync("strict-trail", Trail(Call(2, "198.51.100.91", "kms", "x25519"), Call(3, "198.51.100.91", "sts", "X25519MLKEM768"), Call(4, "198.51.100.92", "kms", "x25519")));
            var service = await ServiceAsync(_all, Site, "amazonaws.com", Day);
            var kms = Assert.Single(List(await _all.GetAsync(Site, $"/api/v1/services/{service}/clients?{Day}"), "ifRequired"), s => Text(s, "hostname") == "kms.us-west-2.amazonaws.com");
            Assert.Equal((0, 1, 1), Counts(kms.GetProperty("quantumSafe")));
            var kept = Assert.Single(List(kms.GetProperty("quantumSafe"), "groups"), g => Text(g, "verdict") == "keep");
            Assert.Equal(("198.51.100.91", "Used quantum-safe key exchange with another server."), (Text(Assert.Single(List(kept, "seen")), "address"), Text(kept, "reason")));
        }
        finally
        {
            var preview = await _admin.GetAsync("west", $"/api/v1/connectors/{other}/removal");
            await _admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/connectors/{other}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
        }
    }

    [Fact]
    public async Task A_program_that_names_itself_is_hidden_from_roles_without_details_on_every_page()
    {
        const string Own = "ledger-sync";
        static object Call(int n, string address, string agent, string group) => new
        {
            eventVersion = "1.11",
            eventTime = $"2026-12-08T{n:00}:05:00Z",
            eventSource = "kms.amazonaws.com",
            eventName = "Read",
            awsRegion = "us-west-2",
            sourceIPAddress = address,
            userAgent = agent,
            eventID = $"own-words-{n}",
            eventType = "AwsApiCall",
            eventCategory = "Management",
            tlsDetails = new { tlsVersion = "TLSv1.3", cipherSuite = "TLS_AES_128_GCM_SHA256", clientProvidedHostHeader = "kms.us-west-2.amazonaws.com", keyExchange = group },
        };
        var made = await _admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code = "own-words", name = "own-words", adapterKind = "aws.cloudtrail", authoritative = false }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var source = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        try
        {
            await _all.ImportFileAsync("west", "own-words", "/upload/trail.json", false, "succeeded", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                Records = new[] { Call(1, "198.51.100.93", Own + "/1.2", "X25519MLKEM768"), Call(2, "198.51.100.93", Own + "/1.2", "x25519"), Call(3, "198.51.100.94", Own + "/1.2", "X25519MLKEM768") },
            })));
            var ana = await fx.SignInAsync("demo:ana.west");
            var service = await ServiceAsync(ana, "west", "amazonaws.com", Day);
            string[] pages = [$"/api/v1/services/{service}?{Day}", $"/api/v1/services/{service}/clients?{Day}", $"/api/v1/fell-back?serviceId={service}&{Day}"];
            foreach (var page in pages)
            {
                Assert.Contains(Own, (await ana.GetAsync("west", page)).GetRawText(), StringComparison.Ordinal);
                foreach (var user in (string[])["demo:exec.west", "demo:admin", "demo:ops"])
                    Assert.DoesNotContain(Own, (await (await fx.SignInAsync(user)).GetAsync("west", page)).GetRawText(), StringComparison.OrdinalIgnoreCase);
            }
            var viewer = await fx.SignInAsync("demo:exec.west");
            Assert.DoesNotContain(Own, (await viewer.GetAsync("west", $"/api/v1/where?algorithm=X25519&{Day}")).GetRawText(), StringComparison.OrdinalIgnoreCase);
            // The connections still count, under a name that says they are hidden and not unknown, and asking for the release by name confirms nothing.
            var hidden = Assert.Single(List(await viewer.GetAsync("west", pages[0]), "clientReleases"));
            Assert.Equal(("notShown", 3), (Text(hidden, "key"), Number(hidden, "flows")));
            int Total(JsonElement of) => Number(of.GetProperty("keySelection"), "total");
            Assert.Equal(3, Total(await ana.GetAsync("west", pages[0] + "&clientRelease=" + Uri.EscapeDataString(Own + "|1.2"))));
            Assert.Equal(0, Total(await viewer.GetAsync("west", pages[0] + "&clientRelease=" + Uri.EscapeDataString(Own + "|1.2"))));
            Assert.Equal(3, Total(await viewer.GetAsync("west", pages[0] + "&clientRelease=notShown")));
        }
        finally
        {
            var preview = await _admin.GetAsync("west", $"/api/v1/connectors/{source}/removal");
            await _admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/connectors/{source}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
        }
    }

    [Theory]
    [InlineData("""["X25519MLKEM768","X25519"]""", """["secp256r1"]""", "alsoClassical", "Also accepts X25519.")]
    [InlineData("""["X25519MLKEM768"]""", """["X25519","secp256r1"]""", "notKnown", "Refused X25519, secp256r1 in TLS 1.3. Not tested:")]
    [InlineData("""["X25519MLKEM768"]""", "[]", "notKnown", "Not tested:")]
    [InlineData("""["X25519"]""", """["X25519MLKEM768"]""", null, null)]
    public async Task A_scan_says_whether_a_server_still_accepts_classical_key_exchange(string accepted, string refused, string? state, string? reason)
    {
        await ConnectAsync("strict-scan", "cove.tls-scan");
        await SendAsync("strict-scan", $$"""{"schema":"cove.tls-scan/1","scanId":"strict-1","scanner":"COVE TLS scan diver 5","tls":"OpenSSL 3.5.0","range":"10.79.9.0/24","startedAt":"2026-12-08T03:00:00Z","hosts":[{"address":"10.79.9.1","hostname":"strict.example.test","endpoints":[{"port":443,"observedAt":"2026-12-08T03:00:00Z","protocol":"TLSv1.3","cipher":"TLS_AES_256_GCM_SHA384","groupsAccepted":{{accepted}},"groupsRefused":{{refused}}}]}]}""");
        var capability = await _all.GetAsync(Site, "/api/v1/capability?" + Day);
        var server = Assert.Single(List(capability, "endpoints"), e => Text(e, "hostname") == "strict.example.test");
        var classical = server.GetProperty("classical");
        Assert.Equal(state is null ? "negative" : "offered", Text(server, "status"));
        if (state is null) { Assert.Equal(JsonValueKind.Null, classical.ValueKind); return; }
        Assert.Equal(state, Text(classical, "state"));
        Assert.StartsWith(reason!, Text(classical, "reason"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CloudTrail_shows_which_clients_of_aws_are_behind_and_stores_nothing_else()
    {
        await ConnectAsync("behind-inventory", "cmdb.snapshot");
        await SendAsync("behind-inventory", Cmdb(), complete: true);
        await ConnectAsync("behind-cloudtrail", "aws.cloudtrail");
        // An account number and a marker of this test's own: the key lists of another test name the fixture's account in key ARNs, where it
        // belongs, and other tests leave their own "planted" names. The search below is of the whole database, in any letter case.
        const string Account = "777788889999";
        const string Marker = "SOWN7731CT";
        var fixture = File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures/cloudtrail/cloudtrail.json")).Replace("111122223333", Account, StringComparison.Ordinal).Replace("PLANTED", Marker, StringComparison.Ordinal);
        var run = await SendAsync("behind-cloudtrail", fixture, expect: "partial");
        // Eight calls: one repeated within its hour, one that a service of AWS made.
        Assert.Equal((6, 1, 1), (Number(run.GetProperty("counts"), "accepted"), Number(run.GetProperty("counts"), "duplicate"), Number(run.GetProperty("counts"), "rejected")));
        Assert.Equal(0, Number((await SendAsync("behind-cloudtrail", fixture, expect: "partial")).GetProperty("counts"), "accepted"));

        // AWS is an outside service, added by itself, and the log is not taken for a computer.
        var service = await ServiceAsync(_all, Site, "amazonaws.com", Day);
        Assert.DoesNotContain("cloudtrail:", (await _all.GetAsync(Site, "/api/v1/assets?limit=500")).GetRawText(), StringComparison.Ordinal);
        var servers = List(await _all.GetAsync(Site, $"/api/v1/services/{service}/clients?{Day}"), "servers");
        var kms = Assert.Single(servers);
        Assert.Equal(("kms.us-west-2.amazonaws.com", "traffic", 5, 3, 1), (Text(kms, "hostname"), Text(kms, "acceptedBy"), Number(kms, "connections"), Number(kms, "notQuantumSafe"), Number(kms, "notRead")));
        var cli = Assert.Single(List(kms, "programs"), p => Text(p, "release") == "aws-cli|2.40.1");
        Assert.Equal(["behind-cloud"], List(cli, "seen").Select(m => Text(m, "name")));
        Assert.Equal("Update aws-cli 2.40.1, or the TLS library it uses, to a version that offers quantum-safe key exchange.", Text(cli, "step"));
        // Nobody is asked about a connection that a log named.
        Assert.DoesNotContain("cloudtrail:", (await _all.GetAsync(Site, "/api/v1/matches?status=open&limit=200")).GetRawText(), StringComparison.Ordinal);

        // Every table of the database as text, and every file: nothing of who made the calls stays.
        Assert.Contains(Marker, fixture, StringComparison.Ordinal);
        await using var connection = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var command = new Npgsql.NpgsqlCommand("SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        // The tables that hold the text, so that a failure names where it is.
        async Task<List<string>> HoldingAsync(string text)
        {
            var holding = new List<string>();
            foreach (var table in tables)
            {
                await using var command = new Npgsql.NpgsqlCommand($"SELECT count(*) FROM {table} t WHERE t::text ILIKE @text", connection);
                command.Parameters.AddWithValue("text", $"%{text}%");
                if ((long)(await command.ExecuteScalarAsync())! > 0) holding.Add(table);
            }
            return holding;
        }
        Assert.NotEmpty(await HoldingAsync("kms.us-west-2.amazonaws.com"));
        Assert.Empty(await HoldingAsync(Marker));
        Assert.Contains(Account, fixture, StringComparison.Ordinal);
        Assert.Empty(await HoldingAsync(Account));
        Assert.DoesNotContain(Directory.GetFiles(fx.Options.EvidenceStore.DirectoryPath!, "*", SearchOption.AllDirectories), path => File.ReadAllText(path).Contains(Marker, StringComparison.OrdinalIgnoreCase));
    }
}
