using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Cove.IntegrationTests;

/// <summary>The obligation library and the registers for auditors, against real PostgreSQL, queue and worker.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class AuditRegisterTests(CoveFixture fx)
{
    private static async Task<JsonElement> SendAsync(CoveClient c, HttpMethod method, string site, string path, object? body, HttpStatusCode expect)
    {
        var response = await c.SendAsync(method, site, path, body is null ? null : JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"{method} {path} -> {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> ReportAsync(CoveClient c, string site, string kind, string format = "json")
    {
        var id = (await SendAsync(c, HttpMethod.Post, site, "/api/v1/reports", new { kind, format, from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, HttpStatusCode.Accepted)).GetProperty("id").GetString();
        for (var i = 0; i < 240; i++)
        {
            var job = await c.GetAsync(site, "/api/v1/reports/" + id);
            if (job.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                Assert.True(job.GetProperty("status").GetString() == "succeeded", job.GetRawText());
                return Encoding.UTF8.GetString(await (await c.SendAsync(HttpMethod.Get, site, $"/api/v1/reports/{id}/download")).Content.ReadAsByteArrayAsync());
            }
            await Task.Delay(250);
        }
        throw new TimeoutException("Report " + id + " did not finish.");
    }

    private static Dictionary<string, JsonElement> Sections(string json) => JsonDocument.Parse(json).RootElement.GetProperty("sections").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!);
    private static List<JsonElement> Rows(Dictionary<string, JsonElement> sections, string key) => [.. sections[key].GetProperty("rows").EnumerateArray()];
    private static string? Text(JsonElement row, string column) => row.GetProperty(column).GetString();

    [Fact]
    public async Task A_library_entry_becomes_a_draft_of_one_site_once_and_only_by_people_who_write_obligations()
    {
        const string key = "eu-dora-certificate-register", adopt = "/api/v1/obligations/library/" + key + "/adopt";
        var (ana, jordan, eli) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:steward.west"), await fx.SignInAsync("demo:eli.east"));
        var library = await ana.GetAsync("west", "/api/v1/obligations/library");
        Assert.True(library.GetProperty("items").GetArrayLength() > 15);
        // Reading the library adopts nothing.
        Assert.DoesNotContain((await ana.GetAsync("west", "/api/v1/obligations")).GetProperty("items").EnumerateArray(), o => o.GetProperty("key").GetString() == key);
        await SendAsync(ana, HttpMethod.Post, "west", adopt, null, HttpStatusCode.Forbidden);
        await SendAsync(jordan, HttpMethod.Post, "west", "/api/v1/obligations/library/no-such-entry/adopt", null, HttpStatusCode.NotFound);

        var draft = await SendAsync(jordan, HttpMethod.Post, "west", adopt, null, HttpStatusCode.Created);
        Assert.Equal(("draft", "European Commission", "2025-01-17", false), (Text(draft, "status"), Text(draft, "authority"), Text(draft, "effectiveFrom"), draft.GetProperty("fictional").GetBoolean()));
        Assert.Contains("https://eur-lex.europa.eu/", Text(draft, "description"), StringComparison.Ordinal);
        Assert.Contains("read December 27, 2026", Text(draft, "description"), StringComparison.Ordinal);
        Assert.Equal("already_exists", Text(await SendAsync(jordan, HttpMethod.Post, "west", adopt, null, HttpStatusCode.Conflict), "code"));
        Assert.Equal(0, (await eli.GetAsync("east", "/api/v1/obligations")).GetProperty("items").GetArrayLength());
    }

    /// <summary>Presented by one server of West: one certificate that a scan found, one that only traffic shows. No other test uses them.</summary>
    private const string Scanned = "4c7d0e1fa92b4836bd5e6071c8f39a24d1e0b7c65f48392a7b0cde1f23456789", Passed = "9e3b5c70d1f24a68b7c80e9f1a2d3c4b5e6f70819a2b3c4d5e6f708192a3b4c5";
    private const string Device = "app-payroll-01", Host = "app-payroll-01.west.example.test";

    /// <summary>Two connections of West with one file each, through the normal import, on a day no other test counts.</summary>
    private async Task WithCertificatesAsync(Func<Task> work)
    {
        var (admin, ops) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"));
        var scan = $$"""{"schema":"cove.tls-scan/1","scanId":"register-1","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"198.51.100.0/24","startedAt":"2026-11-19T03:00:00Z","hosts":[{"address":"198.51.100.21","hostname":"{{Host}}","endpoints":[{"port":8443,"observedAt":"2026-11-19T03:00:00Z","protocol":"TLSv1.3","groupsAccepted":["X25519"],"groupsRefused":[],"certificate":{"sha256":"{{Scanned}}","subject":"{{Host}}","issuer":"Example Test CA","notBefore":"2026-01-01T00:00:00Z","notAfter":"2027-06-01T00:00:00Z","serial":"0a","keyAlgorithm":"rsaEncryption","keyBits":2048,"signatureAlgorithm":"sha256WithRSAEncryption","names":[]} }]}]}""";
        var connection = $$"""{"ts":1795057200.1,"uid":"CRegister00000001","id.orig_h":"198.51.100.90","id.orig_p":50901,"id.resp_h":"198.51.100.21","id.resp_p":8443,"version":"TLSv13","cipher":"TLS_AES_256_GCM_SHA384","curve":"x25519","server_name":"{{Host}}","resumed":false,"established":true,"ssl_history":"CsiI","cert_chain_fps":["{{Passed}}"]}""";
        var certificate = $$"""{"ts":1795057200.2,"fingerprint":"{{Passed}}","certificate.version":3,"certificate.serial":"0B","certificate.subject":"CN=register-traffic.example.test","certificate.issuer":"CN=Example Test CA","certificate.not_valid_before":1795046400.0,"certificate.not_valid_after":1811808000.0,"certificate.key_alg":"rsaEncryption","certificate.sig_alg":"sha256WithRSAEncryption","certificate.key_type":"rsa","certificate.key_length":2048,"san.dns":["register-traffic.example.test"],"basic_constraints.ca":false,"host_cert":true,"client_cert":false}""";
        var made = new List<string>();
        try
        {
            foreach (var (code, kind, files) in new[] { ("register-scan", "cove.tls-scan", new[] { ("scan.json", scan) }), ("register-zeek", "zeek.ssl-log", [("ssl.jsonl", connection), ("x509.jsonl", certificate)]) })
            {
                made.Add(Text(await SendAsync(admin, HttpMethod.Post, "west", "/api/v1/connectors", new { code, name = code + " (test)", adapterKind = kind, authoritative = false }, HttpStatusCode.Created), "id")!);
                foreach (var (name, content) in files)
                    Assert.True((await ops.ImportFileAsync("west", code, "/upload/" + name, bytes: Encoding.UTF8.GetBytes(content + "\n"))).GetProperty("counts").GetProperty("accepted").GetInt32() > 0, name);
            }
            await work();
        }
        finally
        {
            foreach (var id in made)
            {
                var preview = await admin.GetAsync("west", $"/api/v1/connectors/{id}/removal");
                await admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/connectors/{id}/removal", JsonContent.Create(new { name = Text(preview, "name"), version = Text(preview, "version") }));
            }
        }
    }

    [Fact]
    public Task The_registers_hold_the_evidence_of_their_site_and_no_other() => WithCertificatesAsync(async () =>
    {
        var (ana, eli) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:eli.east"));
        var names = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToList();
        // East has its own connections to payroll.example.test, so a host name proves nothing. Names, devices and fingerprints do.
        var westOnly = new HashSet<string>(names, StringComparer.Ordinal);
        westOnly.ExceptWith((await eli.GetAsync("east", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("name").GetString()!));
        Assert.Contains("Payroll", westOnly);
        // Other certificates are no proof: the tests load the same made-up files into both sites.
        westOnly.UnionWith([Scanned, Passed, Device]);
        var payroll = "";
        foreach (var kind in new[] { "federalInventory", "protocolRegister", "certificateRegister", "federalPlan" })
        {
            var west = await ReportAsync(ana, "west", kind);
            var sections = Sections(west);
            switch (kind)
            {
                case "federalInventory":
                    var rows = Rows(sections, "inventory");
                    Assert.NotEmpty(rows);
                    Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(Text(r, "algorithm"))));
                    // One row for each system, algorithm, service and key length.
                    Assert.Equal(rows.Count, rows.Select(r => (Text(r, "systemRef"), Text(r, "algorithm"), Text(r, "service"), r.GetProperty("keyBits").GetRawText())).Distinct().Count());
                    payroll = Text(Rows(sections, "systems").Single(r => Text(r, "system") == "Payroll"), "systemRef")!;
                    Assert.Contains(rows, r => Text(r, "systemRef") == payroll);
                    Assert.DoesNotContain(rows, r => names.Any(n => r.GetRawText().Contains(n, StringComparison.Ordinal)));
                    break;
                case "protocolRegister":
                    Assert.Contains(Rows(sections, "inUse"), r => Text(r, "system") == "Payroll" && Text(r, "version") == "TLS 1.3");
                    break;
                case "certificateRegister":
                    foreach (var sha in new[] { Scanned, Passed })
                    {
                        var held = Rows(sections, "certificates").Where(r => Text(r, "sha256") == sha).ToList();
                        Assert.Contains(held, r => (Text(r, "device"), Text(r, "address"), Text(r, "system"), Text(r, "evidence")) == (Device, Host + ":8443", "Payroll", "Seen in use"));
                    }
                    break;
                default:
                    Assert.Equal(9, Rows(sections, "contents").Select(r => r.GetProperty("part").GetInt32()).Distinct().Count());
                    break;
            }
            // The same data gives the same sections; the request number and the time differ.
            Assert.Equal(JsonDocument.Parse(west).RootElement.GetProperty("sections").GetRawText(), JsonDocument.Parse(await ReportAsync(ana, "west", kind)).RootElement.GetProperty("sections").GetRawText());
            var east = await ReportAsync(eli, "east", kind);
            Assert.All(westOnly, value => Assert.DoesNotContain("\"" + value + "\"", east, StringComparison.Ordinal));
            Assert.All([Scanned, Passed, Host], value => Assert.DoesNotContain(value, east, StringComparison.OrdinalIgnoreCase));
            if (kind == "protocolRegister")
                Assert.Equal((await eli.GetAsync("east", "/api/v1/observations?" + CoveFixture.Window)).GetProperty("total").GetInt32(), Rows(Sections(east), "inUse").Sum(r => r.GetProperty("connections").GetInt32()));
        }
    });
}
