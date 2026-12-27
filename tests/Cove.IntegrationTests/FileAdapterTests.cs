using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cove.IntegrationTests;

/// <summary>Zeek logs and certificate files through the real import route. Synthetic fixtures only.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class FileAdapterTests(CoveFixture fx)
{
    private static int Count(JsonElement run, string name) => run.GetProperty("counts").GetProperty(name).GetInt32();

    [Fact]
    public async Task Zeek_logs_and_certificate_files_are_imported_read_back_and_recognised_when_repeated()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        foreach (var (code, kind) in new[] { ("it-zeek", "zeek.ssl-log"), ("it-certificates", "x509.certificate-bundle") })
        {
            var created = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code, name = code + " (test)", adapterKind = kind }));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }
        string Fixture(string path) => Path.Combine(fx.RepoRoot, "fixtures", path);

        Assert.Equal(10, Count(await ops.ImportFileAsync("west", "it-zeek", Fixture("zeek/ssl.tsv")), "accepted"));
        // The JSON form of the same log holds the same connections.
        var repeated = await ops.ImportFileAsync("west", "it-zeek", Fixture("zeek/ssl.jsonl"));
        Assert.Equal((0, 10), (Count(repeated, "accepted"), Count(repeated, "duplicate")));
        Assert.Equal(1, Count(await ops.ImportFileAsync("west", "it-zeek", Fixture("zeek/x509.jsonl")), "accepted"));

        var seen = (await ana.GetAsync("west", "/api/v1/observations?from=2026-11-20T00:00:00Z&to=2026-11-21T00:00:00Z&limit=100")).GetProperty("items").EnumerateArray()
            .Where(o => o.GetRawText().Contains("zeek-shop.example.test", StringComparison.Ordinal)).ToList();
        Assert.Equal(["X25519MLKEM768", "X25519MLKEM768", "x25519", null], seen.OrderBy(o => o.GetProperty("observedAt").GetDateTimeOffset()).Select(o => o.GetProperty("selectedGroup").GetString()));
        Assert.Equal(["hybrid", "hybrid", "classical", "classical"], seen.OrderBy(o => o.GetProperty("observedAt").GetDateTimeOffset()).Select(o => o.GetProperty("classification").GetString()));
        Assert.All(seen, o => Assert.Equal("unconfirmed", o.GetProperty("handshakeCompletion").GetString()));

        // Old TLS has no group in the log. Its cipher suite proves the key exchange, and the page and the filter agree.
        const string Day = "/api/v1/observations?from=2026-11-20T00:00:00Z&to=2026-11-21T00:00:00Z&limit=100";
        async Task<JsonElement> Detail(string address, string version)
        {
            var row = (await ana.GetAsync("west", Day)).GetProperty("items").EnumerateArray()
                .Single(o => o.GetProperty("server").GetProperty("address").GetString() == address && o.GetProperty("version").GetString() == version);
            return await ana.GetAsync("west", "/api/v1/observations/" + row.GetProperty("id").GetString());
        }
        static JsonElement Exchange(JsonElement detail) => detail.GetProperty("facts").EnumerateArray().Single(f => f.GetProperty("function").GetString() == "keyEstablishment");
        var rsa = await Detail("2001:db8::11", "1.2");
        Assert.Equal(("notQuantumSafe", "RSA key transport", "disallowed"), (rsa.GetProperty("protection").GetString(), Exchange(rsa).GetProperty("value").GetString(), Exchange(rsa).GetProperty("weakness").GetString()));
        var dhe = await Detail("192.0.2.13", "1.2");
        Assert.Equal(("notQuantumSafe", "DHE"), (dhe.GetProperty("protection").GetString(), Exchange(dhe).GetProperty("value").GetString()));
        var resumed = await Detail("192.0.2.13", "1.3");
        Assert.Equal("unreadable", resumed.GetProperty("protection").GetString());
        Assert.StartsWith("This session was resumed", Exchange(resumed).GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Contains((await ana.GetAsync("west", Day + "&protection=notQuantumSafe")).GetProperty("items").EnumerateArray(), o => o.GetProperty("server").GetProperty("address").GetString() == "2001:db8::11");

        // A sensor on the network is at neither end. A connection it saw to an endpoint inventory describes is credited
        // to the service that owns the endpoint, and nobody is asked who "the sensor's computer" is.
        var header = string.Join('\n', File.ReadLines(Fixture("zeek/ssl.tsv")).TakeWhile(line => line.StartsWith('#')));
        var row = string.Join('\t', "1795147200.000001", "CZkPayroll0000001", "198.51.100.77", "50999", "192.0.2.99", "443", "TLSv13", "TLS_AES_256_GCM_SHA384", "x25519", "payroll.example.test", "F", "-", "h2", "T", "CsiI", "-", "-", "-");
        Assert.Equal(1, Count(await ops.ImportFileAsync("west", "it-zeek", "payroll.log", bytes: Encoding.ASCII.GetBytes(header + "\n" + row + "\n")), "accepted"));
        var toPayroll = (await ana.GetAsync("west", "/api/v1/observations?from=2026-11-20T00:00:00Z&to=2026-11-21T00:00:00Z&limit=100")).GetProperty("items").EnumerateArray()
            .Single(o => o.GetRawText().Contains("payroll.example.test", StringComparison.Ordinal));
        Assert.Equal("matched", toPayroll.GetProperty("matchStatus").GetString());
        var questions = (await (await fx.SignInAsync("demo:steward.west")).GetAsync("west", "/api/v1/matches?status=open&limit=200")).GetRawText();
        Assert.DoesNotContain("CZkPayroll0000001", questions, StringComparison.Ordinal);

        // The handshake that presented this certificate shows where it is used.
        var logged = (await ana.GetAsync("west", "/api/v1/certificates?search=zeek-files.example.test")).GetProperty("items")[0];
        Assert.Equal("zeek-files.example.test", logged.GetProperty("uses")[0].GetProperty("hostname").GetString());

        var bundle = Fixture("certificates/bundle.crt");
        Assert.Equal(2, Count(await ops.ImportFileAsync("west", "it-certificates", bundle), "accepted"));
        var again = await ops.ImportFileAsync("west", "it-certificates", bundle);
        Assert.Equal((0, 2), (Count(again, "accepted"), Count(again, "duplicate")));
        var leaf = (await ana.GetAsync("west", "/api/v1/certificates?search=bundle.example.test")).GetProperty("items")[0];
        Assert.Equal(("ECDSA", "classical", "declared", 0), (leaf.GetProperty("subjectKeyAlgorithm").GetString(), leaf.GetProperty("subjectKeyClassification").GetString(), leaf.GetProperty("evidenceState").GetString(), leaf.GetProperty("uses").GetArrayLength()));

        // A key made here for this test. The file is refused whole, and its bytes do not stay behind.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secret = key.ExportPkcs8PrivateKeyPem();
        var refused = await ops.ImportFileAsync("west", "it-certificates", bundle, expect: "failed", bytes: Encoding.ASCII.GetBytes(File.ReadAllText(bundle) + secret));
        Assert.Contains("This file contains a private key. Private keys are never accepted.", refused.GetRawText(), StringComparison.Ordinal);
        Assert.Equal((0, 0), (Count(refused, "accepted"), Count(refused, "total")));
        var staged = Directory.GetFiles(fx.Options.EvidenceStore.DirectoryPath!, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(staged, path => File.ReadAllText(path).Contains(secret[30..80], StringComparison.Ordinal));
    }
}
