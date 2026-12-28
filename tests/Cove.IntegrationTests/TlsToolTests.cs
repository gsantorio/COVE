using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Cove.Connectors.TlsTools;

namespace Cove.IntegrationTests;

/// <summary>Results of testssl.sh and sslyze, from the upload to the verdict of each server.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class TlsToolTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Site = "east";
    // December 14, 2026, 10:00 UTC. No other test looks at that day.
    private const string Day = "from=2026-12-14T00:00:00Z&to=2026-12-15T00:00:00Z", At = "1797242400";
    private readonly List<string> _made = [];
    private CoveClient _admin = null!, _all = null!;

    public async Task InitializeAsync() => (_admin, _all) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:all"));

    public async Task DisposeAsync()
    {
        foreach (var id in Enumerable.Reverse(_made))
        {
            var preview = await _admin.GetAsync(Site, $"/api/v1/connectors/{id}/removal");
            var removed = await _admin.SendAsync(HttpMethod.Post, Site, $"/api/v1/connectors/{id}/removal", JsonContent.Create(new { name = Text(preview, "name"), version = Text(preview, "version") }));
            Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        }
    }

    private static string? Text(JsonElement e, string name) => e.GetProperty(name).GetString();
    private async Task ConnectAsync(string code, string kind)
    {
        var response = await _admin.SendAsync(HttpMethod.Post, Site, "/api/v1/connectors", JsonContent.Create(new { code, name = code, adapterKind = kind }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _made.Add(Text(await response.Content.ReadFromJsonAsync<JsonElement>(), "id")!);
    }
    private Task<JsonElement> SendAsync(string code, string content, string expect = "succeeded") => _all.ImportFileAsync(Site, code, "/upload/results.json", expect: expect, bytes: Encoding.UTF8.GetBytes(content));
    /// <summary>The fixture, on addresses and a day of its own.</summary>
    private string Fixture(string name) => File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures/tls-tools", name)).Replace("10.20.0.", "10.77.9.", StringComparison.Ordinal)
        .Replace(".example.test", ".tools.example.test", StringComparison.Ordinal).Replace("1796119200", At, StringComparison.Ordinal);
    private static async Task<Dictionary<string, JsonElement>> ServersAsync(CoveClient client, string site) =>
        (await client.GetAsync(site, "/api/v1/capability?" + Day)).GetProperty("endpoints").EnumerateArray().Where(e => Text(e, "hostname")?.EndsWith(".tools.example.test", StringComparison.Ordinal) == true)
            .ToDictionary(e => $"{Text(e, "hostname")}:{e.GetProperty("port").GetInt32()}");

    [Fact]
    public async Task A_result_gives_a_verdict_what_it_takes_and_the_certificate_and_stays_in_its_site()
    {
        await ConnectAsync("tools-results", TlsToolAdapter.Kind);
        await SendAsync("tools-results", Fixture("testssl-pretty.json"));
        var servers = await ServersAsync(_all, Site);
        Assert.Equal([("intranet.tools.example.test:443", "negative"), ("old.tools.example.test:8443", "negative"), ("shop.tools.example.test:443", "offered")],
            servers.Select(s => (s.Key, Text(s.Value, "status")!)).Order());
        Assert.Equal(["quantumSafeNow", "notKnown"], new[] { "shop.tools.example.test:443", "old.tools.example.test:8443" }.Select(s => Text(servers[s].GetProperty("takes"), "verdict")));
        Assert.NotEqual(JsonValueKind.Null, servers["shop.tools.example.test:443"].GetProperty("authentication").ValueKind);

        // The diver tests the same address later. It is one server, not two, and the newer result counts.
        await ConnectAsync("tools-diver", "cove.tls-scan");
        await SendAsync("tools-diver", """{"schema":"cove.tls-scan/1","scanId":"tools-1","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.77.9.0/24","startedAt":"2026-12-14T12:00:00Z","hosts":[{"address":"10.77.9.31","hostname":"intranet.tools.example.test","endpoints":[{"port":443,"observedAt":"2026-12-14T12:00:00Z","protocol":"TLSv1.3","groupsAccepted":["X25519MLKEM768"],"groupsRefused":[]}]}]}""");
        servers = await ServersAsync(_all, Site);
        Assert.Equal((3, "offered"), (servers.Count, Text(servers["intranet.tools.example.test:443"], "status")));

        Assert.Empty(await ServersAsync(await fx.SignInAsync("demo:ana.west"), "west"));
    }

    [Fact]
    public async Task Two_certificates_of_one_server_are_both_in_use_after_a_later_upload()
    {
        static string Pem(string name)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var made = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-60), DateTimeOffset.UtcNow.AddDays(90));
            return made.ExportCertificatePem();
        }
        var (rsa, ecdsa) = (Pem("rsa.pair.tools.example.test"), Pem("ecdsa.pair.tools.example.test"));
        string File(string at, params (string Id, string Pem)[] certificates) => JsonSerializer.Serialize(new { version = "3.2.5", Invocation = "testssl.sh", startTime = at, scanResult = new[] { new { targetHost = "pair.tools.example.test", ip = "10.77.9.60", port = "443", serverDefaults = certificates.Select(c => new { id = c.Id, severity = "INFO", finding = c.Pem }) } } });
        await ConnectAsync("tools-pair", TlsToolAdapter.Kind);
        // The first test met the one with the RSA key only. Four weeks later the tool finds both.
        await SendAsync("tools-pair", File("1794823200", ("cert", rsa)));
        await SendAsync("tools-pair", File(At, ("cert <hostCert#1>", ecdsa), ("cert <hostCert#2>", rsa)));
        var rows = (await _all.GetAsync(Site, "/api/v1/certificates?contains=pair.tools.example.test")).GetProperty("items").EnumerateArray().ToDictionary(c => Text(c, "subjectCommonName")!, c => c.GetProperty("replaced").GetBoolean());
        Assert.Equal(new() { ["rsa.pair.tools.example.test"] = false, ["ecdsa.pair.tools.example.test"] = false }, rows);
    }

    [Fact]
    public async Task A_password_in_the_file_leaves_nothing_behind()
    {
        await ConnectAsync("tools-secret", TlsToolAdapter.Kind);
        var run = await SendAsync("tools-secret", Fixture("testssl-pretty.json").Replace("--file targets.txt", "--basicauth planted:tools-secret-word", StringComparison.Ordinal), "failed");
        Assert.DoesNotContain("tools-secret-word", run.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("password", run.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.GetFiles(fx.Options.EvidenceStore.DirectoryPath!, "*", SearchOption.AllDirectories), path => File.ReadAllText(path).Contains("tools-secret-word", StringComparison.Ordinal));
        Assert.Empty(await ServersAsync(_all, Site));
    }
}
