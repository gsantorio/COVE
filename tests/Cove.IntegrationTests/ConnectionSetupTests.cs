using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Data;
using Cove.Data.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Setting a connection up, as the Connections page does it.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ConnectionSetupTests(CoveFixture fx)
{
    private const string Batch = "payroll/west/observations-flow-042.json";

    private static int Count(JsonElement run, string name) => run.GetProperty("counts").GetProperty(name).GetInt32();

    private static async Task<string> CreateAsync(CoveClient admin, string kind, string prefix, object? config = null)
    {
        var code = prefix + "-" + Guid.NewGuid().ToString("N")[..6];
        var made = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code, name = code + " (test)", adapterKind = kind, config }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        return code;
    }

    [Fact]
    public async Task A_typed_secret_is_neither_stored_nor_repeated_nor_audited()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        const string typed = "Zq7TypedByMistake";
        var code = await CreateAsync(admin, "cipherazzi.relay-sqlserver", "it-secret", new { server = "relay.example.test,1433", database = "relay", userName = "cove_reader", passwordSecret = "relay-reader" });
        var connector = (await ops.GetAsync("west", "/api/v1/connectors")).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("code").GetString() == code);

        object Relay(string server = "relay.example.test", string user = "cove_reader", string password = "relay-reader") => new { server, database = "relay", userName = user, passwordSecret = password };
        object Scanner(string url = "https://sc.example.test", string access = "relay-reader", string secret = "relay-reader") => new { baseUrl = url, repositoryIds = new[] { 1 }, accessKeyRef = access, secretKeyRef = secret };
        var attempts = new (string Kind, object Config, string Code)[]
        {
            // A password that has the form of a name can only be told by looking it up.
            ("cipherazzi.relay-sqlserver", Relay(password: typed), "credential_not_stored"),
            ("cipherazzi.relay-sqlserver", Relay(password: typed + "!"), "secret_in_configuration"),
            ("cipherazzi.relay-sqlserver", Relay(server: $"Server=relay.example.test;Password={typed}"), "secret_in_configuration"),
            ("cipherazzi.relay-sqlserver", Relay(user: $"cove_reader;pwd={typed}"), "secret_in_configuration"),
            ("tenable.security-center", Scanner(access: typed), "credential_not_stored"),
            ("tenable.security-center", Scanner(secret: typed), "credential_not_stored"),
            ("tenable.security-center", Scanner(url: $"https://reader:{typed}@sc.example.test"), "secret_in_configuration"),
            ("cmdb.snapshot", new Dictionary<string, string> { [typed + "password"] = "x" }, "secret_in_configuration"),
        };
        foreach (var (kind, config, expected) in attempts)
        {
            var name = "it-refused-" + Guid.NewGuid().ToString("N")[..6];
            var refused = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code = name, name, adapterKind = kind, config }));
            var text = await refused.Content.ReadAsStringAsync();
            Assert.Equal((HttpStatusCode.UnprocessableEntity, expected), (refused.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()));
            Assert.DoesNotContain(typed, text, StringComparison.Ordinal);
            if (expected == "credential_not_stored") Assert.Contains(".local/connection-keys", text, StringComparison.Ordinal);
        }
        // The same rule when the settings of an existing connection are changed.
        var changed = await admin.SendAsync(HttpMethod.Patch, "west", $"/api/v1/connectors/{connector.GetProperty("id").GetString()}",
            JsonContent.Create(new { config = Relay(password: typed), version = connector.GetProperty("version").GetString() }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        Assert.DoesNotContain(typed, await changed.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.DoesNotContain(typed, (await ops.GetAsync("west", "/api/v1/connectors")).GetRawText(), StringComparison.Ordinal);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var siteId = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "test", "system");
        Assert.False(await db.SourceInstances.AnyAsync(s => s.ConfigJson!.Contains(typed) || s.Name.Contains(typed)));
        Assert.False(await db.AuditEvents.AnyAsync(e => e.DetailsJson!.Contains(typed)));
    }

    [Fact]
    public async Task A_missing_credential_says_where_to_store_it_and_whether_the_address_answers()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var file = Path.Combine(fx.ConnectionKeysPath, "it-soon-gone");
        File.WriteAllText(file, "only-for-this-test");
        var code = await CreateAsync(admin, "cipherazzi.relay-sqlserver", "it-key", new { server = "relay.example.test", database = "relay", userName = "cove_reader", passwordSecret = "it-soon-gone" });
        File.Delete(file);
        var id = (await admin.GetAsync("west", "/api/v1/connectors")).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("code").GetString() == code).GetProperty("id").GetString();
        var test = await (await admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/connectors/{id}/test", JsonContent.Create(new { }))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((false, "credential_unavailable"), (test.GetProperty("ok").GetBoolean(), test.GetProperty("code").GetString()));
        var message = test.GetProperty("safeMessage").GetString();
        Assert.Contains(".local/connection-keys", message, StringComparison.Ordinal);
        Assert.Contains("does not answer", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_template_file_needs_no_connection_code_but_may_not_carry_that_of_another()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        byte[] Without(string path, string? code)
        {
            var document = JsonNode.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", path)))!.AsObject();
            document.Remove("sourceId");
            if (code is not null) document.Insert(1, "sourceId", code);
            // Saved below, so moved to a day and a server that no other test counts.
            if (path == Batch) { document["records"]![0]!["observedAt"] = "2026-11-14T15:00:00Z"; document["records"]![0]!["server"]!["name"] = "it-code.example.test"; }
            return Encoding.UTF8.GetBytes(document.ToJsonString());
        }
        async Task<(JsonElement Run, string Rows)> CheckAsync(string connection, byte[] bytes)
        {
            var id = (await (await ops.PreviewAsync("west", connection, "file.json", bytes: bytes)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            await ops.WaitAsync("west", id);
            return (await ops.GetAsync("west", "/api/v1/imports/" + id), (await ops.GetAsync("west", $"/api/v1/imports/{id}/errors")).GetRawText());
        }

        foreach (var (kind, path) in new[] { ("cove.context", "context/payroll-context-west.json"), ("cove.facts", "facts/west/facts.json"), ("cove.observations", Batch) })
        {
            var mine = await CreateAsync(admin, kind, "it-code");
            var other = await CreateAsync(admin, kind, "it-other");
            // No code, and the example code somebody left in: the file goes to the connection it was sent to.
            foreach (var code in new[] { null, "my-vpn-export" })
            {
                var (run, rows) = await CheckAsync(mine, Without(path, code));
                Assert.True(Count(run, "accepted") > 0 && !rows.Contains("site_mismatch", StringComparison.Ordinal), rows);
            }
            // The code of another connection here means the file went to the wrong one.
            var strayed = await CheckAsync(mine, Without(path, other));
            Assert.Equal(0, Count(strayed.Run, "accepted"));
            Assert.Contains("the code of another connection", strayed.Rows, StringComparison.Ordinal);
            if (path != Batch) continue;
            // Same connection, same records: the code in the file never becomes part of what a record is called.
            Assert.Equal(1, Count(await ops.ImportFileAsync("west", mine, "file.json", bytes: Without(path, null)), "accepted"));
            Assert.Equal(1, Count(await ops.ImportFileAsync("west", mine, "file.json", bytes: Without(path, "my-vpn-export")), "duplicate"));
        }

        // Nobody looks at a one-call upload first, so there a different code still stops the file.
        var target = await CreateAsync(admin, "cove.context", "it-direct");
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = target })), "manifest" },
            { new ByteArrayContent(Without("context/payroll-context-west.json", "my-export")), "file", "context.json" },
        };
        var sent = await (await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/context", form)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("failed", await ops.WaitAsync("west", sent.GetProperty("id").GetString()!));
    }

    [Fact]
    public async Task The_check_names_what_it_would_add_to_the_person_who_sent_the_file()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var code = await CreateAsync(admin, "x509.certificate-bundle", "it-sample");
        // Two certificates made here, so that saving them changes nothing another test counts.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = string.Join('\n', new[] { "it-sample-a", "it-sample-b" }.Select(name =>
        {
            using var certificate = new CertificateRequest($"CN={name}.example.test", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            return certificate.ExportCertificatePem();
        }));
        var preview = (await (await ops.PreviewAsync("west", code, "both.pem", bytes: Encoding.ASCII.GetBytes(file))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal("previewed", await ops.WaitAsync("west", preview));
        var names = (await ops.GetAsync("west", "/api/v1/imports/" + preview)).GetProperty("sample").EnumerateArray().Select(s => s.GetProperty("name").GetString()).ToList();
        Assert.Equal(["it-sample-a.example.test", "it-sample-b.example.test"], names);
        // An analyst may read details; an administrator who sent nothing may not. The names are not row diagnostics.
        Assert.Equal(2, (await ana.GetAsync("west", "/api/v1/imports/" + preview)).GetProperty("sample").GetArrayLength());
        Assert.DoesNotContain("it-sample-a.example.test", (await admin.GetAsync("west", "/api/v1/imports/" + preview)).GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, (await ops.GetAsync("west", $"/api/v1/imports/{preview}/errors")).GetProperty("items").GetArrayLength());
        // They go once the file is saved.
        Assert.Equal(HttpStatusCode.Accepted, (await ops.SendAsync(HttpMethod.Post, "west", $"/api/v1/imports/{preview}/commit")).StatusCode);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        Assert.False(await db.ImportRowOutcomes.AnyAsync(o => o.Code == RecordNames.Code && o.Message == "it-sample-a.example.test"));
    }

    [Fact]
    public async Task A_compressed_file_is_refused_with_what_to_do()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var code = await CreateAsync(admin, "zeek.ssl-log", "it-gz");
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionMode.Compress, leaveOpen: true)) gzip.Write(File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures", "zeek", "ssl.tsv")));
        var refused = await ops.PreviewAsync("west", code, "ssl.log.gz", bytes: packed.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Uncompress it first", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
