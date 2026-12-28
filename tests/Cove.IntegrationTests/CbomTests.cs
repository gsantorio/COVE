using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The one list of cryptography lists: every kind, who sees which, what differs between two, the file, and that nothing crosses a site.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CbomTests(CoveFixture fx, Xunit.Abstractions.ITestOutputHelper log)
{
    private const string Route = "/api/v1/cboms";
    private const string Rsa = "Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");\n";
    private const string Md5 = "MessageDigest.getInstance(\"MD5\");\n";
    private const string Kem = "KEM.getInstance(\"ML-KEM-768\");\n";
    private const string Variable = "Signature.getInstance(name);\n";
    private const string Pem = "-----BEGIN " + "PRIVATE KEY-----\nbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBh\n";

    private static string Name() => "Example " + Guid.NewGuid().ToString("N");
    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static int Int(JsonElement of, string name) => of.GetProperty(name).GetInt32();
    private static bool IsNull(JsonElement of, string name) => of.GetProperty(name).ValueKind == JsonValueKind.Null;
    private static List<JsonElement> Items(JsonElement page, string name = "items") => [.. page.GetProperty(name).EnumerateArray()];
    private static string[] Words(JsonElement of, string name) => [.. of.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];
    private static (int, int, int, int, int, int) Counts(JsonElement of) => (Int(of, "assets"), Int(of, "notQuantumSafe"), Int(of, "weak"), Int(of, "keys"), Int(of, "unknown"), Int(of, "quantumSafe"));
    /// <summary>The same numbers, counted by hand from rows: what each is, its verdict, whether it is weak.</summary>
    private static (int, int, int, int, int, int) Counted(IEnumerable<(string Type, string? Verdict, bool Weak)> rows)
    {
        var all = rows.ToList();
        int Of(Func<(string Type, string? Verdict, bool Weak), bool> which) => all.Count(which);
        return (all.Count, Of(a => a.Verdict == "classical"), Of(a => a.Weak && a.Verdict is not (null or "classical")), Of(a => a.Verdict is null), Of(a => a.Verdict == "unknown" && !a.Weak), Of(a => a.Verdict is "hybrid" or "postQuantum" && !a.Weak));
    }
    private static (int, int, int, int, int, int) Counted(List<JsonElement> assets) => Counted(assets.Select(a => (Text(a, "assetType"), a.GetProperty("classification").GetString(), a.GetProperty("weak").GetBoolean())));

    private async Task<T> InWestAsync<T>(Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var id = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "test", "system");
        return await work(scope.ServiceProvider, db);
    }

    private Task<(Guid Service, Guid System)> PayrollAsync() => InWestAsync(async (_, db) =>
    {
        var service = await db.Services.AsNoTracking().SingleAsync(s => s.Name == "Payroll" && s.RetiredAt == null);
        return (service.Id, service.SystemId!.Value);
    });

    private static async Task<string> UploadAsync(CoveClient client, string name, Guid? system, params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (file, text) in files)
            {
                using var entry = zip.CreateEntry(file).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        var form = new MultipartFormDataContent { { new StringContent(name), "name" }, { new ByteArrayContent(stream.ToArray()), "file", "example.zip" } };
        if (system is { } id) form.Add(new StringContent(id.ToString()), "systemId");
        var response = await client.SendAsync(HttpMethod.Post, "west", "/api/v1/code-scans", form);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return Text(await response.Content.ReadFromJsonAsync<JsonElement>(), "id");
    }

    private async Task IngestBillAsync(string file, byte[] bytes)
    {
        var ops = await fx.SignInAsync("demo:ops");
        var form = new MultipartFormDataContent { { new StringContent("""{"sourceCode":"west-sbom"}"""), "manifest" }, { new ByteArrayContent(bytes), "file", file } };
        var response = await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/cbom", form);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        Assert.Equal("succeeded", await ops.WaitAsync("west", Text(await response.Content.ReadFromJsonAsync<JsonElement>(), "id")));
    }

    /// <summary>The sample bill. The sample inventory has its product on Payroll's server, by the digest of the file.</summary>
    private Task SampleBillAsync() => IngestBillAsync("payroll-client-1.6.cdx.json", File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures/cyclonedx/payroll-client-1.6.cdx.json")));

    private Task BillAsync(string product, string version, params (string Name, string Primitive)[] parts) => PartsAsync(product, version, parts.Select(p => p.Primitive.Length == 0
        ? new Dictionary<string, object> { ["type"] = "library", ["bom-ref"] = "library/" + p.Name, ["name"] = p.Name } : Crypto(p.Name, p.Name, "algorithm", new { primitive = p.Primitive })));

    private static Dictionary<string, object> Crypto(string bomRef, string name, string type, object? properties = null)
    {
        var crypto = new Dictionary<string, object> { ["assetType"] = type };
        if (properties is not null) crypto[type == "related-crypto-material" ? "relatedCryptoMaterialProperties" : type + "Properties"] = properties;
        return new() { ["type"] = "cryptographic-asset", ["bom-ref"] = "crypto/" + bomRef, ["name"] = name, ["cryptoProperties"] = crypto };
    }

    private Task PartsAsync(string product, string version, IEnumerable<Dictionary<string, object>> parts) => IngestBillAsync("bill.cdx.json", JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        ["bomFormat"] = "CycloneDX",
        ["specVersion"] = "1.6",
        ["serialNumber"] = $"urn:uuid:{Guid.NewGuid()}",
        ["version"] = 1,
        ["metadata"] = new { timestamp = "2026-11-15T09:30:00Z", supplier = new { name = "Example Maker" }, component = new Dictionary<string, object> { ["type"] = "application", ["bom-ref"] = "app", ["name"] = product, ["version"] = version } },
        ["components"] = parts,
    }));

    private static async Task<JsonElement> DocumentAsync(CoveClient client, string path)
    {
        var response = await client.SendAsync(HttpMethod.Get, "west", path);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/vnd.cyclonedx+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(CycloneDxSchemas.For("1.6").IsValid(document));
        return document;
    }

    private static List<JsonElement> CryptoIn(JsonElement document)
    {
        static IEnumerable<JsonElement> All(JsonElement of) => of.TryGetProperty("components", out var list) ? list.EnumerateArray().SelectMany(c => All(c).Prepend(c)) : [];
        return [.. All(document).Where(c => Text(c, "type") == "cryptographic-asset")];
    }

    private static string Property(JsonElement component, string name) => component.GetProperty("properties").EnumerateArray().Where(p => Text(p, "name") == name).Select(p => Text(p, "value")).SingleOrDefault() ?? "";

    [Fact]
    public async Task A_system_shows_what_was_seen_what_its_code_names_and_what_its_supplier_declares_each_as_it_is_known()
    {
        var (payroll, system) = await PayrollAsync();
        await SampleBillAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        var project = Name();
        await UploadAsync(ana, project, system, ("old.java", Md5));
        var review = await UploadAsync(ana, project, system, ("a.java", "\n" + Rsa + Rsa), ("b.java", Variable), ("server.pem", Pem));

        var detail = await ana.GetAsync("west", $"{Route}/system/{payroll}?{CoveFixture.Window}");
        var (summary, assets) = (detail.GetProperty("summary"), Items(detail, "assets"));
        // Another test may have sent the owners' statements in before. StoredProtectionTests has the rows from those.
        Assert.Equal(["observed", "code", "supplier"], Words(summary, "origins").Where(o => o != "stated"));
        Assert.Equal(("system", payroll.ToString(), "Payroll", true, true), (Text(summary, "kind"), Text(summary, "id"), Text(summary, "name"), IsNull(summary, "version"), summary.GetProperty("mayExport").GetBoolean()));
        Assert.Equal("Payroll", Text(summary.GetProperty("system"), "name"));
        Assert.Empty(Words(detail, "leftOut"));
        Assert.Empty(Items(detail, "versions"));
        Assert.False(IsNull(detail, "window"));

        // Seen in traffic, and declared by the supplier: one key, two rows, neither made stronger.
        var x25519 = assets.Where(a => Text(a, "key") == "algorithm:x25519:keyExchange").Select(a => (Text(a, "origin"), Text(a, "evidenceState"))).ToList();
        Assert.Contains(("observed", "observed"), x25519);
        Assert.Contains(("supplier", "declared"), x25519);
        Assert.All(assets.Where(a => Text(a, "origin") != "observed"), a => Assert.Equal("declared", Text(a, "evidenceState")));
        Assert.All(assets.Where(a => Text(a, "origin") == "observed"), a => Assert.True(IsNull(a, "source") && !IsNull(a, "lastSeen")));
        Assert.Contains(assets, a => Text(a, "assetType") == "certificate" && Text(a, "origin") == "observed" && Text(a, "where") == "payroll.example.test:443");

        // Of this project only the newest review counts.
        var code = assets.Where(a => Text(a, "origin") == "code" && Text(a.GetProperty("source"), "name") == project).ToList();
        Assert.All(code, a => Assert.Equal(("code", review), (Text(a.GetProperty("source"), "kind"), Text(a.GetProperty("source"), "id"))));
        Assert.Equal(["Key written in the code server.pem:1 1", "RSA/ECB/PKCS1Padding a.java:2 2", "Algorithm not named b.java:1 1"], code.Select(a => $"{Text(a, "name")} {Text(a, "where")} {Int(a, "places")}"));
        Assert.Equal([("key", null), ("algorithm", "classical"), ("algorithm", "unknown")], code.Select(a => (Text(a, "assetType"), a.GetProperty("classification").GetString())));
        Assert.False(string.IsNullOrEmpty(Text(code[2], "unknownReason")));
        Assert.Contains(assets, a => Text(a, "origin") == "supplier" && Text(a.GetProperty("source"), "name") == "Payroll Client 4.2.0" && Text(a, "assetType") == "certificate");
        // The component that provides it, by name, and never the reference inside the bill.
        var placed = assets.Where(a => Text(a, "origin") == "supplier" && Text(a.GetProperty("source"), "name") == "Payroll Client 4.2.0").ToLookup(a => Text(a, "name"), a => Text(a, "where"));
        Assert.Equal(["examplecrypt 3.1.0"], placed["X25519"].Distinct());
        Assert.Equal([""], placed["payroll.example.test"].Distinct());
        // Only a key written in the code has no verdict. Other material of a bill is not known, and says why.
        Assert.All(assets.Where(a => IsNull(a, "classification")), a => Assert.Equal(("key", "code", false), (Text(a, "assetType"), Text(a, "origin"), a.GetProperty("weak").GetBoolean())));
        Assert.Contains(assets, a => Text(a, "assetType") == "key" && Text(a, "origin") == "supplier" && Text(a, "classification") == "unknown" && Text(a, "unknownReason").Length > 0);

        // The list, the page and the file say the same.
        var row = Assert.Single(Items(await ana.GetAsync("west", $"{Route}?kind=system&{CoveFixture.Window}")), r => Text(r, "id") == payroll.ToString());
        Assert.Equal(summary.GetRawText(), row.GetRawText());
        Assert.Equal(Counted(assets), Counts(summary));
        Assert.True(Int(summary, "keys") > 0);
        var document = await DocumentAsync(ana, $"{Route}/system/{payroll}/export?{CoveFixture.Window}");
        var components = CryptoIn(document);
        Assert.Equal(assets.Select(a => (Text(a, "name"), Text(a, "evidenceState"), Text(a, "origin"))), components.Select(c => (Text(c, "name"), Property(c, "cove:evidenceState"), Property(c, "cove:origin"))));
        Assert.Equal(Int(summary, "notQuantumSafe"), components.Count(c => Property(c, "cove:classification") == "classical"));
        Assert.Equal(Int(summary, "quantumSafe"), components.Count(c => Property(c, "cove:classification") is "hybrid" or "postQuantum"));
        Assert.DoesNotContain("bWFkZSB1cCBh", document.GetRawText());

        // Other systems are used from the same workstations. That does not put Payroll's software on them.
        Assert.All(Items(await ana.GetAsync("west", $"{Route}?kind=system&{CoveFixture.Window}")).Where(r => Text(r, "id") != payroll.ToString()), r => Assert.DoesNotContain("supplier", Words(r, "origins")));
        // Outside the window nothing was seen; what the code and the supplier say stays.
        Assert.Equal(["code", "supplier"], Words((await ana.GetAsync("west", $"{Route}/system/{payroll}?from=2020-01-01T00:00:00Z&to=2020-01-02T00:00:00Z")).GetProperty("summary"), "origins").Where(o => o != "stated"));
    }

    [Fact]
    public async Task A_system_at_two_dates_shows_what_became_known_between_them()
    {
        var (payroll, system) = await PayrollAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        await Task.Delay(20);
        var before = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));
        await Task.Delay(20);
        var review = await UploadAsync(ana, Name(), system, ("a.java", "Cipher.getInstance(\"Blowfish\");\n"));
        string Between(string dates) => $"{Route}/compare?leftKind=system&leftId={payroll}&rightKind=system&rightId={payroll}&{CoveFixture.Window}{dates}";
        var forward = await ana.GetAsync("west", Between("&leftAsOf=" + before));
        Assert.Contains(Items(forward, "added"), a => Text(a, "name") == "Blowfish" && Text(a.GetProperty("source"), "id") == review);
        Assert.Empty(Items(forward, "gone"));
        Assert.True(Int(forward, "same") > 0);
        Assert.True(Int(forward.GetProperty("left"), "assets") < Int(forward.GetProperty("right"), "assets"));
        Assert.Contains(Items(await ana.GetAsync("west", Between("&rightAsOf=" + before)), "gone"), a => Text(a, "name") == "Blowfish");

        // Before COVE knew anything there was nothing, and that is an answer and not an error.
        var never = await ana.GetAsync("west", $"{Route}/system/{payroll}?asOf=2020-01-01T00:00:00Z");
        Assert.Equal(((0, 0, 0, 0, 0, 0), 0), (Counts(never.GetProperty("summary")), Items(never, "assets").Count));
        Assert.DoesNotContain(Items(await ana.GetAsync("west", $"{Route}?kind=system&asOf=2020-01-01T00:00:00Z")), r => Text(r, "id") == payroll.ToString());
        Assert.Equal(200, await ana.StatusAsync("west", $"{Route}/system/{payroll}?from=0001-01-02T00:00:00Z&to=9999-01-01T00:00:00Z&asOf=2020-01-01T00:00:00Z"));
        Assert.Equal(422, await ana.StatusAsync("west", Between("&leftAsOf=2026-12-01T00:00:00")));
    }

    [Fact]
    public async Task A_scan_counts_as_it_was_known_at_that_date_and_in_that_window()
    {
        var at = new DateTimeOffset(2032, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var key = "scan/" + Guid.NewGuid().ToString("N");
        var payroll = await InWestAsync(async (_, db) =>
        {
            var service = await db.Services.AsNoTracking().SingleAsync(s => s.Name == "Payroll" && s.RetiredAt == null);
            var endpoint = await db.ServiceSegments.AsNoTracking().Where(s => s.ServiceId == service.Id && s.TargetEndpointId != null && s.InitiatorClientGroup != null).Select(s => s.TargetEndpointId).FirstAsync();
            var run = await db.ImportRuns.AsNoTracking().Where(r => r.SourceInstanceId == service.SourceInstanceId).FirstAsync();
            SourceRecordRevision Revision(string group, string state, int day)
            {
                var record = new ScanResultRecord
                {
                    NativeKey = key,
                    SourceRevision = day.ToString(CultureInfo.InvariantCulture),
                    RevisionMethod = "source",
                    ContentDigest = day.ToString(CultureInfo.InvariantCulture),
                    RowLocator = "1",
                    ObservedAt = at.AddDays(day),
                    ScanId = "example",
                    PluginId = "groups",
                    ResultKind = ScanResultKinds.PqcOffered,
                    OfferedGroups = [group],
                    // The signature of the handshake stands in the list beside the key exchange, as a use of its own.
                    Items = state == EvidenceState.Tested ? [new(CryptoFunction.HandshakeAuthentication, "mldsa65", null, null)] : [],
                    TargetHostname = "payroll.example.test",
                    Port = 443,
                    EvidenceState = state,
                    Method = ObservationMethod.Scanner,
                };
                return new()
                {
                    SourceInstanceId = service.SourceInstanceId,
                    RecordKind = RecordKinds.ScanResult,
                    NativeKey = key,
                    SourceRevision = record.SourceRevision,
                    RevisionMethod = "source",
                    ContentDigest = record.ContentDigest,
                    ObservedAt = record.ObservedAt,
                    IngestedAt = at.AddDays(day),
                    ImportRunId = run.Id,
                    RowLocator = "1",
                    Retained = "extract",
                    ExtractJson = Canonical.Serialize(record),
                };
            }
            var (first, second) = (Revision("secp521r1", EvidenceState.Tested, 0), Revision("X448", EvidenceState.Offered, 10));
            db.SourceRecordRevisions.AddRange(first, second);
            db.ScanResults.Add(new()
            {
                SourceInstanceId = service.SourceInstanceId,
                NativeKey = key,
                RecordKind = RecordKinds.ScanResult,
                ScanId = "example",
                PluginId = "groups",
                ResultKind = ScanResultKinds.PqcOffered,
                OfferedGroupsJson = """["X448"]""",
                ItemsJson = """[{"function":"dataProtection","name":"TLS_AES_256_GCM_SHA384"},{"function":"protocolVersion","name":"TLSv1.0"},{"function":"protocolVersion","name":"TLSv1.3"}]""",
                TargetHostname = "payroll.example.test",
                Port = 443,
                EvidenceState = EvidenceState.Offered,
                ObservedAt = second.ObservedAt,
                FirstKnownAt = at,
                UpdatedAt = second.IngestedAt,
                CurrentRevisionId = second.Id,
                EndpointId = endpoint,
                MatchStatus = "matched",
            });
            await db.SaveChangesAsync();
            return service.Id;
        });
        try
        {
            var ana = await fx.SignInAsync("demo:ana.west");
            async Task<List<(string, string)>> SeenAsync(string query) => [.. Items(await ana.GetAsync("west", $"{Route}/system/{payroll}?{query}"), "assets").Where(a => Text(a, "origin") == "observed").Select(a => (Text(a, "name"), Text(a, "evidenceState")))];
            // A scanner names the whole suite. The list names its cipher, which COVE knows.
            const string March = "from=2032-03-01T00:00:00Z&to=2032-04-01T00:00:00Z&asOf=2032-05-01T00:00:00Z";
            Assert.Equal(new[] { ("AES-256-GCM", "offered"), ("TLSv1.0", "offered"), ("TLSv1.3", "offered"), ("X448", "offered") }, (await SeenAsync(March)).Order());
            // An old version of TLS cannot be quantum-safe. A new one does not say which algorithms are used.
            var versions = Items(await ana.GetAsync("west", $"{Route}/system/{payroll}?{March}"), "assets").Where(a => Text(a, "assetType") == "protocol" && Text(a, "origin") == "observed").ToDictionary(a => Text(a, "name")!, a => (Text(a, "classification"), a.GetProperty("weak").GetBoolean()));
            Assert.Equal((("classical", true), ("unknown", false)), (versions["TLSv1.0"], versions["TLSv1.3"]));
            Assert.Equal([("secp521r1", "tested"), ("mldsa65", "tested")], await SeenAsync("from=2032-03-01T00:00:00Z&to=2032-04-01T00:00:00Z&asOf=2032-03-05T00:00:00Z"));
            Assert.Equal([("secp521r1", "tested"), ("mldsa65", "tested")], await SeenAsync("from=2032-03-01T00:00:00Z&to=2032-03-05T00:00:00Z&asOf=2032-05-01T00:00:00Z"));
            Assert.Empty(await SeenAsync("from=2032-04-01T00:00:00Z&to=2032-05-01T00:00:00Z&asOf=2032-05-01T00:00:00Z"));

            // The page of servers reads the same earlier test from the history, with the signature it saw.
            var servers = (await ana.GetAsync("west", "/api/v1/capability?from=2032-03-01T00:00:00Z&to=2032-03-05T00:00:00Z&asOf=2032-05-01T00:00:00Z")).GetProperty("endpoints").EnumerateArray();
            Assert.Contains(servers, e => e.GetProperty("authentication") is { ValueKind: JsonValueKind.Object } proof && Text(proof, "signature") == "mldsa65");

            // Each side looks at the 30 days that end on its date. What the later 30 days no longer show is gone.
            static (DateTimeOffset, DateTimeOffset) Span(JsonElement w) => (w.GetProperty("from").GetDateTimeOffset(), w.GetProperty("to").GetDateTimeOffset());
            const string Days = "from=2032-04-01T00:00:00Z&to=2032-05-01T00:00:00Z";
            var compared = await ana.GetAsync("west", $"{Route}/compare?leftKind=system&leftId={payroll}&rightKind=system&rightId={payroll}&leftAsOf=2032-03-05T00:00:00Z&rightAsOf=2032-04-20T00:00:00Z&{Days}");
            Assert.Contains(Items(compared, "gone"), a => Text(a, "name") == "secp521r1");
            Assert.DoesNotContain(Items(compared, "added"), a => Text(a, "origin") == "observed");
            Assert.Equal((at.AddDays(4 - 30), at.AddDays(4)), Span(compared.GetProperty("leftWindow")));
            Assert.Equal((at.AddDays(50 - 30), at.AddDays(50)), Span(compared.GetProperty("rightWindow")));

            // The page, the list and the file of that date use the same days.
            var then = await ana.GetAsync("west", $"{Route}/system/{payroll}?{Days}&asOf=2032-03-05T00:00:00Z");
            Assert.Equal((at.AddDays(4 - 30), at.AddDays(4)), Span(then.GetProperty("window")));
            Assert.Contains(Items(then, "assets"), a => Text(a, "name") == "secp521r1");
            Assert.Equal(then.GetProperty("summary").GetRawText(), Items(await ana.GetAsync("west", $"{Route}?kind=system&{Days}&asOf=2032-03-05T00:00:00Z")).Single(r => Text(r, "id") == payroll.ToString()).GetRawText());
            var file = await DocumentAsync(ana, $"{Route}/system/{payroll}/export?{Days}&asOf=2032-03-05T00:00:00Z");
            Assert.Contains(CryptoIn(file), c => Text(c, "name") == "secp521r1");
            Assert.Equal("2032-03-05T00:00:00Z", Property(file.GetProperty("metadata").GetProperty("component"), "cove:window:to"));
        }
        finally
        {
            await InWestAsync((_, db) => db.ScanResults.Where(s => s.NativeKey == key).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task Two_reviews_of_a_project_are_compared_and_listed_as_its_versions()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        var first = await UploadAsync(ana, name, null, ("a.java", Rsa + Md5));
        var second = await UploadAsync(ana, name, null, ("moved.java", Rsa), ("b.java", Kem), ("server.pem", Pem));
        var row = Assert.Single(Items(await ana.GetAsync("west", $"{Route}?kind=code&search={Uri.EscapeDataString(name[..20].ToUpperInvariant())}")), r => Text(r, "name") == name);
        Assert.Equal((second, (3, 1, 0, 1, 0, 1), true, true), (Text(row, "id"), Counts(row), row.GetProperty("complete").GetBoolean(), IsNull(row, "system")));
        Assert.Equal(["code"], Words(row, "origins"));

        var detail = await ana.GetAsync("west", $"{Route}/code/{second}");
        Assert.Equal(row.GetRawText(), detail.GetProperty("summary").GetRawText());
        Assert.Equal([("key", "server.pem:1"), ("algorithm", "moved.java:1"), ("algorithm", "b.java:1")], Items(detail, "assets").Select(a => (Text(a, "assetType"), Text(a, "where"))));
        // A dependency file that could not be read leaves no cryptography of the code out. Files that were not read do.
        foreach (var (reason, complete) in new[] { ("1 dependency file could not be read, so libraries can be missing.", true), ("The scan stopped after 60 seconds, so some files were not read.", false) })
        {
            await InWestAsync((_, db) => db.CodeScans.Where(s => s.Id == Guid.Parse(second)).ExecuteUpdateAsync(s => s.SetProperty(x => x.CutReason, reason)));
            Assert.Equal(complete, (await ana.GetAsync("west", $"{Route}/code/{second}")).GetProperty("summary").GetProperty("complete").GetBoolean());
        }
        await InWestAsync((_, db) => db.CodeScans.Where(s => s.Id == Guid.Parse(second)).ExecuteUpdateAsync(s => s.SetProperty(x => x.CutReason, (string?)null)));
        Assert.Equal([first], Items(detail, "versions").Select(v => Text(v, "id")));
        Assert.Equal((true, false), (IsNull(detail, "window"), detail.GetProperty("cut").GetBoolean()));

        var compared = await ana.GetAsync("west", $"{Route}/compare?leftKind=code&leftId={first}&rightKind=code&rightId={second}");
        Assert.Equal((first, second, 1, false), (Text(compared.GetProperty("left"), "id"), Text(compared.GetProperty("right"), "id"), Int(compared, "same"), compared.GetProperty("cut").GetBoolean()));
        Assert.Equal(["Key written in the code", "ML-KEM-768"], Items(compared, "added").Select(a => Text(a, "name")));
        Assert.Equal(["MD5"], Items(compared, "gone").Select(a => Text(a, "name")));
        Assert.True(IsNull(compared, "leftWindow") && IsNull(compared, "rightWindow"));
        // Read with the same rules. With other rules on one side, a difference can come from the rules, and the answer says so.
        Assert.False(compared.GetProperty("readDifferently").GetBoolean());
        await InWestAsync((_, db) => db.CodeScans.Where(s => s.Id == Guid.Parse(first)).ExecuteUpdateAsync(s => s.SetProperty(x => x.RuleSetVersion, "2026.12-5")));
        Assert.True((await ana.GetAsync("west", $"{Route}/compare?leftKind=code&leftId={first}&rightKind=code&rightId={second}")).GetProperty("readDifferently").GetBoolean());
        Assert.Equal(3, CryptoIn(await DocumentAsync(ana, $"{Route}/code/{second}/export")).Count);
    }

    [Fact]
    public async Task Two_versions_of_a_product_are_compared_and_a_bill_without_cryptography_is_not_a_list()
    {
        var product = Name();
        await BillAsync(product, "1.0", ("X25519", "key-agree"), ("MD5", "hash"));
        await BillAsync(product, "2.0", ("curve25519", "key-agree"), ("ML-KEM-768", "kem"), ("Example-9", "kem"));
        await BillAsync(product, "0.1", ("example-library", ""));
        var ana = await fx.SignInAsync("demo:ana.west");
        var rows = Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search={Uri.EscapeDataString(product)}"));
        Assert.Equal([("2.0", (3, 1, 0, 0, 1, 1)), ("1.0", (2, 1, 1, 0, 0, 0))], rows.Select(r => (Text(r, "version"), Counts(r))));
        Assert.All(rows, r => Assert.Equal(("Example Maker", true), (Text(r, "supplierName"), IsNull(r, "system"))));
        var (newer, older) = (Text(rows[0], "id"), Text(rows[1], "id"));

        var detail = await ana.GetAsync("west", $"{Route}/supplier/{newer}");
        Assert.Equal(rows[0].GetRawText(), detail.GetProperty("summary").GetRawText());
        Assert.Equal([("supplier", older, "1.0")], Items(detail, "versions").Select(v => (Text(v, "kind"), Text(v, "id"), Text(v, "version"))));
        var compared = await ana.GetAsync("west", $"{Route}/compare?leftKind=supplier&leftId={older}&rightKind=supplier&rightId={newer}");
        Assert.Equal(1, Int(compared, "same"));
        Assert.Equal(["Example-9", "ML-KEM-768"], Items(compared, "added").Select(a => Text(a, "name")));
        Assert.Equal(["MD5"], Items(compared, "gone").Select(a => Text(a, "name")));
        Assert.Equal(3, CryptoIn(await DocumentAsync(ana, $"{Route}/supplier/{newer}/export")).Count);

        var bare = await InWestAsync((_, db) => db.BomDocuments.Where(d => d.RootName == product && d.RootVersion == "0.1").Select(d => d.Id).SingleAsync());
        foreach (var path in new[] { "", "/export" }) Assert.Equal(404, await ana.StatusAsync("west", $"{Route}/supplier/{bare}{path}"));
    }

    [Fact]
    public async Task Each_role_sees_the_kinds_it_may_read()
    {
        var (payroll, system) = await PayrollAsync();
        await SampleBillAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        var review = await UploadAsync(ana, Name(), system, ("a.java", Rsa));
        var page = await ana.GetAsync("west", $"{Route}?{CoveFixture.Window}&serviceId={payroll}");
        Assert.Equal(["code", "supplier", "system"], Words(page, "kinds").Order());
        var rows = Items(page);
        Assert.Equal(["code", "supplier", "system"], rows.Select(r => Text(r, "kind")).Distinct().Order());
        Assert.All(rows, r => Assert.Equal(payroll.ToString(), Text(r.GetProperty("system"), "id")));
        Assert.Contains(rows, r => Text(r, "id") == review);
        var bill = Text(rows.First(r => Text(r, "kind") == "supplier" && Text(r, "name") == "Payroll Client"), "id");
        var dates = rows.Select(r => r.GetProperty("asOf").GetDateTimeOffset()).ToList();
        Assert.Equal(dates.OrderDescending(), dates);
        Assert.Equal((rows.Count, false), (Int(page, "total"), page.GetProperty("cut").GetBoolean()));

        // A platform administrator reads code reviews and no other single record.
        var admin = await fx.SignInAsync("demo:admin");
        var theirs = await admin.GetAsync("west", Route);
        Assert.Equal(["code"], Words(theirs, "kinds"));
        Assert.All(Items(theirs), r => Assert.Equal(("code", false), (Text(r, "kind"), r.GetProperty("mayExport").GetBoolean())));
        Assert.Empty(Items(await admin.GetAsync("west", $"{Route}?kind=system")));
        Assert.Equal((200, 404, 404), (await admin.StatusAsync("west", $"{Route}/code/{review}"), await admin.StatusAsync("west", $"{Route}/system/{payroll}"), await admin.StatusAsync("west", $"{Route}/supplier/{bill}")));
        Assert.Equal(404, await admin.StatusAsync("west", $"{Route}/compare?leftKind=code&leftId={review}&rightKind=system&rightId={payroll}"));

        foreach (var user in new[] { "demo:exec.west", "demo:helpdesk.west", "demo:ops" })
        {
            var client = await fx.SignInAsync(user);
            foreach (var path in new[] { "", $"/system/{payroll}", $"/code/{review}", $"/supplier/{bill}/export", $"/compare?leftKind=code&leftId={review}&rightKind=code&rightId={review}" })
                Assert.Equal((user, path, 403), (user, path, await client.StatusAsync("west", Route + path)));
        }

        // Reads everything and may take nothing along.
        var auditor = await fx.SignInAsync("demo:audit.west");
        foreach (var path in new[] { $"/system/{payroll}", $"/code/{review}", $"/supplier/{bill}" })
            Assert.Equal((200, 403), (await auditor.StatusAsync("west", Route + path), await auditor.StatusAsync("west", Route + path + "/export")));

        // No role has the one right without the other today, so this asks the queries themselves.
        var (found, listed) = await InWestAsync(async (services, _) =>
        {
            var q = services.GetRequiredService<CbomQueries>();
            var (rights, w) = (new CbomRights(true, false, true), new QueryWindow(null, null, DateTimeOffset.UtcNow));
            Assert.Null(await q.FindAsync(rights, CbomKind.Code, Guid.Parse(review), w, default));
            return ((await q.DetailAsync(rights, CbomKind.System, payroll, w, default))!, await q.ListAsync(rights, w, null, null, null, default));
        });
        Assert.Equal(["code"], found.LeftOut);
        Assert.DoesNotContain(found.Assets, a => a.Origin == CbomOrigin.Code);
        Assert.DoesNotContain("code", found.Summary.Origins);
        Assert.Equal(["supplier", "system"], listed.Kinds.Order());
        Assert.DoesNotContain(listed.Items, r => r.Kind == CbomKind.Code);
        // Nor does the file or a comparison hold what the page leaves out.
        var whole = await InWestAsync(async (services, _) => (await services.GetRequiredService<CbomQueries>().FindAsync(new(true, false, true), CbomKind.System, payroll, new(null, null, DateTimeOffset.UtcNow), default))!);
        var file = JsonDocument.Parse(SystemCbom.Export(new(payroll, "Payroll", whole.Assets, null, null, DateTimeOffset.UtcNow, true, whole.LeftOut), "seed", DateTimeOffset.UtcNow).Json).RootElement;
        Assert.Equal("code", Property(file.GetProperty("metadata").GetProperty("component"), "cove:leftOut"));
        Assert.DoesNotContain(CryptoIn(file), c => Property(c, "cove:origin") == "code");
        var compared = CbomQueries.Compare(whole, whole);
        Assert.Equal((whole.Assets.Count, 0, 0), (compared.Same, compared.Added.Count, compared.Gone.Count));
        Assert.DoesNotContain("code", compared.Left.Origins.Concat(compared.Right.Origins));

        // A program delivers and reads no list.
        foreach (var path in new[] { "", $"/system/{payroll}", $"/code/{review}/export", $"/compare?leftKind=code&leftId={review}&rightKind=code&rightId={review}" })
            Assert.Equal((path, 403), (path, await fx.MachineClient("west-lab-agent").StatusAsync("west", Route + path)));
    }

    [Fact]
    public async Task A_download_is_recorded_by_kind_and_counts()
    {
        var (payroll, _) = await PayrollAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        await SampleBillAsync();
        var review = await UploadAsync(ana, Name(), null, ("a.java", Rsa));
        var bill = Text(Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search=Payroll%20Client"))[0], "id");
        var auditor = await fx.SignInAsync("demo:audit.west");
        async Task<List<JsonElement>> EventsAsync() => [.. Items(await auditor.GetAsync("west", "/api/v1/audit-events?kind=exports&limit=200")).Where(e => Text(e, "action") == "cbom.exported")];
        // A download that was refused is none.
        var before = (await EventsAsync()).Count;
        Assert.Equal((403, 403), (await auditor.StatusAsync("west", $"{Route}/code/{review}/export"), await auditor.StatusAsync("west", $"{Route}/supplier/{bill}/export")));
        Assert.Equal(404, await ana.StatusAsync("west", $"{Route}/code/{Guid.NewGuid()}/export"));
        Assert.Equal(before, (await EventsAsync()).Count);

        await DocumentAsync(ana, $"{Route}/code/{review}/export");
        var parts = CryptoIn(await DocumentAsync(ana, $"{Route}/supplier/{bill}/export")).Count;
        var assets = CryptoIn(await DocumentAsync(ana, $"{Route}/system/{payroll}/export?{CoveFixture.Window}")).Count;
        var events = await EventsAsync();
        Dictionary<string, string> Details(JsonElement e) => Items(e, "details").ToDictionary(d => Text(d, "name"), d => Text(d, "value"));
        var one = Details(events.Single(e => Text(e, "resourceId") == review));
        Assert.Equal(["assets", "bytes", "kind", "spec"], one.Keys.Order());
        Assert.Equal(("code", "1"), (one["kind"], one["assets"]));
        Assert.Contains(events.Where(e => Text(e, "resourceId") == bill).Select(Details), d => d["kind"] == "supplier" && d["assets"] == parts.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(events.Where(e => Text(e, "resourceId") == payroll.ToString()).Select(Details), d => d["kind"] == "system" && d["assets"] == assets.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Each_kind_is_written_as_1_6_and_on_request_as_1_7()
    {
        var (payroll, _) = await PayrollAsync();
        await SampleBillAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        var review = await UploadAsync(ana, Name(), null, ("a.java", Rsa));
        var bill = Text(Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search=Payroll%20Client"))[0], "id");
        foreach (var path in new[] { $"code/{review}", $"supplier/{bill}", $"system/{payroll}" })
        {
            var export = $"{Route}/{path}/export?{CoveFixture.Window}";
            var counts = new List<int>();
            foreach (var (query, version) in new[] { ("", "1.6"), ("&specVersion=1.6", "1.6"), ("&specVersion=1.7", "1.7") })
            {
                var response = await ana.SendAsync(HttpMethod.Get, "west", export + query);
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(version, Text(document.RootElement, "specVersion"));
                Assert.True(CycloneDxSchemas.For(version).IsValid(document.RootElement));
                counts.Add(CryptoIn(document.RootElement).Count);
            }
            Assert.Single(counts.Distinct());
            Assert.Equal(422, await ana.StatusAsync("west", export + "&specVersion=2.0"));
        }
    }

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task A_scan_of_an_image_gives_each_certificate_its_verdict_and_each_asset_its_place(string spec)
    {
        // A name of its own, as the guide has the pipeline add one: the file of the scanner names no product.
        var product = Name();
        var scan = JsonNode.Parse(File.ReadAllBytes(Path.Combine(fx.RepoRoot, $"fixtures/cyclonedx/image-scan-{spec}.cdx.json")))!;
        scan["metadata"]!["component"] = new JsonObject { ["type"] = "container", ["bom-ref"] = "image", ["name"] = product, ["version"] = "1.0" };
        scan["serialNumber"] = $"urn:uuid:{Guid.NewGuid()}";
        await IngestBillAsync($"scan-{spec}.cdx.json", JsonSerializer.SerializeToUtf8Bytes(scan));
        var ana = await fx.SignInAsync("demo:ana.west");
        var row = Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search={Uri.EscapeDataString(product)}")).Single();
        var assets = Items(await ana.GetAsync("west", $"{Route}/supplier/{Text(row, "id")}"), "assets");
        Assert.Equal(13, assets.Count);
        JsonElement Of(string start) => assets.First(a => Text(a, "name").StartsWith(start, StringComparison.Ordinal));
        // The certificate names its key, and the key its algorithm.
        Assert.Equal(("classical", "postQuantum"), (Text(Of("CN=shop."), "classification"), Text(Of("CN=next."), "classification")));
        Assert.Equal(("etc/ssl/certs/shop.crt", 2), (Text(Of("CN=shop."), "where"), Int(Of("CN=shop."), "places")));
        Assert.EndsWith("/ReceiptSigner.java:41", Text(Of("ECDSA"), "where"));
    }

    [Fact]
    public async Task Another_site_gets_nothing_whatever_it_asks_for()
    {
        var (payroll, system) = await PayrollAsync();
        await SampleBillAsync();
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        var review = await UploadAsync(ana, name, system, ("a.java", Rsa));
        var bill = Text(Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search=Payroll%20Client"))[0], "id");
        var eli = await fx.SignInAsync("demo:eli.east");
        // One side of a comparison is their own list. That opens nothing of the other site.
        var east = Text(Items(await eli.GetAsync("east", $"{Route}?kind=system"))[0], "id");
        Assert.Equal(200, await eli.StatusAsync("east", $"{Route}/compare?leftKind=system&leftId={east}&rightKind=system&rightId={east}"));
        foreach (var (kind, id) in new[] { ("system", payroll.ToString()), ("code", review), ("supplier", bill) })
        {
            Assert.Equal(200, await ana.StatusAsync("west", $"{Route}/{kind}/{id}"));
            Assert.Equal((404, 404), (await eli.StatusAsync("east", $"{Route}/{kind}/{id}"), await eli.StatusAsync("east", $"{Route}/{kind}/{id}/export")));
            // Naming the site does not help: the query is not where it comes from.
            Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/{kind}/{id}?site=west"));
            Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/compare?leftKind={kind}&leftId={id}&rightKind={kind}&rightId={id}"));
            Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/compare?leftKind=system&leftId={east}&rightKind={kind}&rightId={id}"));
            Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/compare?leftKind={kind}&leftId={id}&rightKind=system&rightId={east}"));
            Assert.DoesNotContain(Items(await eli.GetAsync("east", Route)), r => Text(r, "id") == id);
        }
        Assert.Equal(0, Int(await eli.GetAsync("east", $"{Route}?serviceId={payroll}"), "total"));
        Assert.Equal(0, Int(await eli.GetAsync("east", $"{Route}?search={Uri.EscapeDataString(name)}"), "total"));
    }

    [Fact]
    public async Task What_is_not_a_question_is_refused()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var none = Guid.NewGuid();
        foreach (var path in new[] { "?kind=everything", "?serviceId=payroll", "?from=yesterday", "?from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z", "?from=2099-01-01T00:00:00Z", "?from=2099-01-01T00:00:00Z&asOf=2026-12-01T00:00:00Z", $"/system/{none}?from=2099-01-01T00:00:00Z",
            $"/compare?leftKind=code&leftId={none}&rightKind=code&rightId={none}&from=2099-01-01T00:00:00Z", $"/everything/{none}", $"/everything/{none}/export", $"/system/{none}?asOf=now",
            $"/compare?leftKind=code&leftId={none}", $"/compare?leftKind=code&leftId=x&rightKind=code&rightId={none}" })
            Assert.Equal((path, 422), (path, await ana.StatusAsync("west", Route + path)));
        foreach (var kind in CbomKind.All) Assert.Equal((404, 404), (await ana.StatusAsync("west", $"{Route}/{kind}/{none}"), await ana.StatusAsync("west", $"{Route}/{kind}/{none}/export")));
        Assert.Equal(0, Int(await ana.GetAsync("west", $"{Route}?serviceId={none}"), "total"));
    }

    [Fact]
    public async Task Every_part_of_a_bill_counts_the_same_in_the_list_on_the_page_and_in_the_file()
    {
        var (payroll, system) = await PayrollAsync();
        var product = Name();
        Dictionary<string, object> Certificate(string bomRef, string? key, string? signature) => Crypto(bomRef, bomRef + ".example.test", "certificate",
            new Dictionary<string, string?> { ["subjectName"] = $"CN={bomRef}.example.test", ["subjectPublicKeyRef"] = key, ["signatureAlgorithmRef"] = signature }.Where(p => p.Value is not null).ToDictionary());
        await PartsAsync(product, "1.0",
        [
            Crypto("cbc", "AES-128", "algorithm", new { primitive = "block-cipher", mode = "cbc" }), Crypto("gcm", "AES-128", "algorithm", new { primitive = "block-cipher", mode = "gcm" }),
            Crypto("p256", "ECDSA", "algorithm", new { primitive = "signature", curve = "secp256r1" }), Crypto("p384", "ECDSA", "algorithm", new { primitive = "signature", curve = "secp384r1" }),
            Crypto("md5", "MD5", "algorithm", new { primitive = "hash" }), Crypto("sha", "SHA-256", "algorithm", new { primitive = "hash" }), Crypto("mldsa", "ML-DSA-65", "algorithm", new { primitive = "signature" }), Crypto("nine", "Example-9", "algorithm", new { primitive = "kem" }),
            Certificate("old", "crypto/p256", "crypto/mldsa"), Certificate("new", "crypto/mldsa", "crypto/mldsa"), Certificate("hash", "crypto/mldsa", "crypto/sha"), Certificate("bare", null, null),
            Crypto("tls", "TLS", "protocol", new { type = "tls", version = "1.3" }), Crypto("key", "Example key", "related-crypto-material", new { type = "public-key", id = "example-1" }),
        ]);
        await PartsAsync(product, "2.0", [Crypto("gcm", "AES-128", "algorithm", new { primitive = "block-cipher", mode = "gcm" }), Crypto("p384", "ECDSA", "algorithm", new { primitive = "signature", curve = "secp384r1" })]);
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<(JsonElement Row, List<JsonElement> Assets)> SameAsync(string kind, string id, string query = "")
        {
            var detail = await ana.GetAsync("west", $"{Route}/{kind}/{id}?{query}");
            var row = Items(await ana.GetAsync("west", $"{Route}?kind={kind}&{query}")).Single(r => Text(r, "id") == id);
            Assert.Equal(detail.GetProperty("summary").GetRawText(), row.GetRawText());
            Assert.Equal(Counted(Items(detail, "assets")), Counts(row));
            return (row, Items(detail, "assets"));
        }
        var ids = Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search={Uri.EscapeDataString(product)}")).ToDictionary(r => Text(r, "version"), r => Text(r, "id"));
        var (one, assets) = await SameAsync("supplier", ids["1.0"]);
        Assert.Equal((14, 3, 1, 0, 5, 2), Counts(one));
        Assert.Equal(14, CryptoIn(await DocumentAsync(ana, $"{Route}/supplier/{ids["1.0"]}/export")).Count);
        Assert.Equal(["AES-128-CBC", "AES-128-GCM", "ECDSA-secp256r1", "ECDSA-secp384r1", "TLS 1.3"], assets.Select(a => Text(a, "name")).Where(n => n.StartsWith("AES", StringComparison.Ordinal) || n.StartsWith("ECDSA", StringComparison.Ordinal) || n.StartsWith("TLS", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        // Another mode and another curve are another algorithm.
        var compared = await ana.GetAsync("west", $"{Route}/compare?leftKind=supplier&leftId={ids["1.0"]}&rightKind=supplier&rightId={ids["2.0"]}");
        Assert.Equal((2, 0), (Int(compared, "same"), Items(compared, "added").Count));
        Assert.Contains(Items(compared, "gone"), a => Text(a, "name") == "AES-128-CBC");
        Assert.Contains(Items(compared, "gone"), a => Text(a, "name") == "ECDSA-secp256r1");

        // The same bill once its product is installed on a server of Payroll.
        var (bill, future) = (Guid.Parse(ids["1.0"]), new DateTimeOffset(2033, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var (deployment, known) = await InWestAsync(async (_, db) =>
        {
            var installed = await db.Deployments.AsNoTracking().FirstAsync(d => d.RetiredAt == null
                && (db.ServiceSegments.Any(s => s.ServiceId == payroll && s.RetiredAt == null && (s.TargetAssetId == d.AssetId || s.InitiatorAssetId == d.AssetId)) || db.Assets.Any(a => a.Id == d.AssetId && a.SystemId == system && a.RetiredAt == null)));
            await db.BomDocuments.Where(d => d.Id == bill).ExecuteUpdateAsync(u => u.SetProperty(d => d.DeploymentId, installed.Id));
            return (installed, installed.FirstKnownAt);
        });
        Task<int> KnownSince(DateTimeOffset at) => InWestAsync((_, db) => db.Deployments.Where(d => d.Id == deployment.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.FirstKnownAt, at)));
        try
        {
            var (row, all) = await SameAsync("system", payroll.ToString(), CoveFixture.Window);
            var parts = all.Where(a => Text(a, "origin") == "supplier" && Text(a.GetProperty("source"), "id") == ids["1.0"]).ToList();
            Assert.Equal(Counts(one), Counted(parts));
            var file = CryptoIn(await DocumentAsync(ana, $"{Route}/system/{payroll}/export?{CoveFixture.Window}"));
            Assert.Equal(Counts(row), Counted(file.Select(c => (Property(c, "cove:origin"), Property(c, "cove:classification") is { Length: > 0 } v ? v : null, Property(c, "cove:weak") == "true"))));

            // COVE knew the bill then and not yet that its product is on this server.
            async Task<bool> ThereAsync(string asOf) => Items(await ana.GetAsync("west", $"{Route}/system/{payroll}?asOf={asOf}"), "assets").Exists(a => Text(a, "origin") == "supplier" && Text(a.GetProperty("source"), "id") == ids["1.0"]);
            Assert.True(await ThereAsync("2032-12-31T00:00:00Z"));
            await KnownSince(future);
            Assert.False(await ThereAsync("2032-12-31T00:00:00Z"));
            Assert.True(await ThereAsync("2033-01-02T00:00:00Z"));
            await KnownSince(known);
            // Nor that this server is one of Payroll's.
            var ties = await InWestAsync(async (_, db) => (await db.ServiceSegments.AsNoTracking().Where(s => s.ServiceId == payroll).Select(s => new { s.Id, s.FirstKnownAt }).ToListAsync(), await db.Assets.AsNoTracking().SingleAsync(a => a.Id == deployment.AssetId)));
            try
            {
                await InWestAsync(async (_, db) => await db.ServiceSegments.Where(s => s.ServiceId == payroll).ExecuteUpdateAsync(u => u.SetProperty(s => s.FirstKnownAt, future)) + await db.Assets.Where(a => a.Id == deployment.AssetId).ExecuteUpdateAsync(u => u.SetProperty(a => a.FirstKnownAt, future)));
                Assert.False(await ThereAsync("2032-12-31T00:00:00Z"));
                Assert.True(await ThereAsync("2033-01-02T00:00:00Z"));
            }
            finally
            {
                await InWestAsync(async (_, db) =>
                {
                    foreach (var tie in ties.Item1) await db.ServiceSegments.Where(s => s.Id == tie.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.FirstKnownAt, tie.FirstKnownAt));
                    return await db.Assets.Where(a => a.Id == ties.Item2.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.FirstKnownAt, ties.Item2.FirstKnownAt));
                });
            }
        }
        finally
        {
            await KnownSince(known);
            await InWestAsync((_, db) => db.BomDocuments.Where(d => d.Id == bill).ExecuteUpdateAsync(u => u.SetProperty(d => d.DeploymentId, (Guid?)null)));
        }
    }

    [Fact]
    public async Task A_long_list_is_cut_after_what_matters_most_and_still_counts_everything()
    {
        var product = Name();
        await BillAsync(product, "1.0", ("X25519", "key-agree"), ("MD5", "hash"), ("SHA-256", "hash"));
        await BillAsync(product, "0.9", ("Example-9", "kem"));
        var ana = await fx.SignInAsync("demo:ana.west");
        var ids = Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search={Uri.EscapeDataString(product)}")).ToDictionary(r => Text(r, "version"), r => Text(r, "id"));
        var bill = Guid.Parse(ids["1.0"]);
        await InWestAsync(async (_, db) =>
        {
            foreach (var (name, more) in new[] { ("SHA-256", 99), ("MD5", 1499), ("X25519", 699) })
            {
                var one = await db.BomComponents.AsNoTracking().SingleAsync(c => c.DocumentId == bill && c.Name == name);
                // Each stands in a library of its own, so that a part that came twice would show.
                db.BomComponents.AddRange(Enumerable.Range(0, more).Select(i => new BomComponent
                {
                    SourceInstanceId = one.SourceInstanceId,
                    NativeKey = $"{one.NativeKey}/{i}/library",
                    DocumentId = bill,
                    BomRef = $"library/{name}/{i:0000}",
                    ComponentType = "library",
                    Name = $"example-{name}-{i:0000}",
                    Version = "1.0",
                    DetailJson = one.DetailJson,
                    FirstKnownAt = one.FirstKnownAt,
                    UpdatedAt = one.UpdatedAt,
                    CurrentRevisionId = one.CurrentRevisionId,
                }));
                db.BomComponents.AddRange(Enumerable.Range(0, more).Select(i => new BomComponent
                {
                    ParentBomRef = $"library/{name}/{i:0000}",
                    SourceInstanceId = one.SourceInstanceId,
                    NativeKey = $"{one.NativeKey}/{i}",
                    DocumentId = bill,
                    BomRef = $"{one.BomRef}/{i:0000}",
                    ComponentType = one.ComponentType,
                    Name = name,
                    CryptoAssetType = one.CryptoAssetType,
                    Primitive = one.Primitive,
                    Classification = one.Classification,
                    DetailJson = one.DetailJson,
                    FirstKnownAt = one.FirstKnownAt,
                    UpdatedAt = one.UpdatedAt,
                    CurrentRevisionId = one.CurrentRevisionId,
                }));
            }
            return await db.SaveChangesAsync();
        });
        var detail = await ana.GetAsync("west", $"{Route}/supplier/{bill}");
        Assert.Equal((2300, 700, 1500, 0, 0, 0), Counts(detail.GetProperty("summary")));
        Assert.Equal(detail.GetProperty("summary").GetRawText(), Items(await ana.GetAsync("west", $"{Route}?kind=supplier&search={Uri.EscapeDataString(product)}")).Single(r => Text(r, "id") == bill.ToString()).GetRawText());
        Assert.True(detail.GetProperty("cut").GetBoolean());
        Assert.Equal([("X25519", 700), ("MD5", 1300)], Items(detail, "assets").GroupBy(a => Text(a, "name")).Select(g => (g.Key, g.Count())));
        // The bill itself names no place for its first X25519 and its first MD5.
        var places = Items(detail, "assets").Select(a => Text(a, "where")).Where(p => p.Length > 0).ToList();
        Assert.Equal((1998, 1998), (places.Count, places.Distinct().Count()));
        Assert.Contains("example-X25519-0000 1.0", places);
        // The limit is the database's: no more than that comes back.
        var few = await InWestAsync((services, _) => services.GetRequiredService<CbomQueries>().FindAsync(new(true, true, true), CbomKind.Supplier, bill, new(null, null, DateTimeOffset.UtcNow), default, 5));
        Assert.Equal((5, 2300), (few!.Assets.Count, few.Summary.Assets));

        var compared = await ana.GetAsync("west", $"{Route}/compare?leftKind=supplier&leftId={ids["0.9"]}&rightKind=supplier&rightId={bill}");
        Assert.Equal((2000, 1, 0, true), (Items(compared, "added").Count, Items(compared, "gone").Count, Int(compared, "same"), compared.GetProperty("cut").GetBoolean()));
        Assert.False((await ana.GetAsync("west", $"{Route}/supplier/{ids["0.9"]}")).GetProperty("cut").GetBoolean());
    }

    [Fact]
    public async Task More_lists_than_the_page_shows_are_counted_and_the_newest_are_shown()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var prefix = "cut/" + Guid.NewGuid().ToString("N");
        await InWestAsync(async (_, db) =>
        {
            db.CodeScans.AddRange(Enumerable.Range(0, 501).Select(i => new CodeScan { Name = $"{prefix}/{i}", FileName = "a.zip", UploadedBy = "test", UploadedByName = "test", UploadedAt = DateTimeOffset.UtcNow.AddDays(-i), LanguagesJson = "[]", SkippedJson = "[]", RuleSetVersion = "r", RegistryVersion = "g" }));
            return await db.SaveChangesAsync();
        });
        try
        {
            var page = await ana.GetAsync("west", $"{Route}?search={Uri.EscapeDataString(prefix)}");
            Assert.Equal((500, 501, true), (Items(page).Count, Int(page, "total"), page.GetProperty("cut").GetBoolean()));
            Assert.DoesNotContain(Items(page), r => Text(r, "name") == prefix + "/500");
        }
        finally { await InWestAsync((_, db) => db.CodeScans.Where(s => s.Name.StartsWith(prefix)).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task A_connection_without_a_reported_key_exchange_says_so()
    {
        var at = new DateTimeOffset(2034, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var key = "flow/" + Guid.NewGuid().ToString("N");
        var payroll = await InWestAsync(async (_, db) =>
        {
            var service = await db.Services.AsNoTracking().SingleAsync(s => s.Name == "Payroll" && s.RetiredAt == null);
            var run = await db.ImportRuns.AsNoTracking().Where(r => r.SourceInstanceId == service.SourceInstanceId).FirstAsync();
            void Connection(int day, string suite, string? group)
            {
                var raw = new SourceRecordRevision { SourceInstanceId = service.SourceInstanceId, ImportRunId = run.Id, RecordKind = "test", NativeKey = $"{key}/{day}", SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = at };
                var flow = new Flow { SourceInstanceId = service.SourceInstanceId, Lineage = "test", RunId = "run", FlowKey = raw.NativeKey, NativeKey = raw.NativeKey, Computer = "pc-01", MatchStatus = MatchStatus.Matched, ServiceId = service.Id, FirstIngestedAt = at };
                db.AddRange(raw, flow, new FlowRevision
                {
                    FlowId = flow.Id,
                    SourceRevisionId = raw.Id,
                    IngestedAt = at,
                    ObservedAt = at.AddDays(day),
                    Classification = CryptoClass.Unknown,
                    CipherSuiteName = suite,
                    SelectedGroup = group,
                    Sni = "payroll.example.test",
                    DestinationPort = 443,
                    HandshakeCompletion = HandshakeCompletion.EndpointConfirmed,
                    PeerVerification = "unknown",
                    ObservedRole = ObservedRole.Client,
                    EvidenceState = EvidenceState.Observed,
                    Method = ObservationMethod.Packet,
                });
            }
            Connection(0, "TLS_AES_256_GCM_SHA384", null);
            Connection(10, "TLS_AES_256_GCM_SHA384", "X25519MLKEM768");
            Connection(20, "ECDHE-RSA-AES256-GCM-SHA384", null);
            await db.SaveChangesAsync();
            return service.Id;
        });
        try
        {
            var ana = await fx.SignInAsync("demo:ana.west");
            async Task<List<JsonElement>> ExchangesAsync(int day) => [.. Items(await ana.GetAsync("west", $"{Route}/system/{payroll}?from={at.AddDays(day):yyyy-MM-dd}T00:00:00Z&to={at.AddDays(day + 1):yyyy-MM-dd}T00:00:00Z&asOf=2035-01-01T00:00:00Z"), "assets")
                .Where(a => Text(a, "origin") == "observed" && a.GetProperty("function").GetString() == "keyEstablishment")];
            var missing = Assert.Single(await ExchangesAsync(0));
            Assert.Equal(("Key exchange not reported", "unknown", "No key exchange method was reported for this connection.", "observed"), (Text(missing, "name"), Text(missing, "classification"), Text(missing, "unknownReason"), Text(missing, "evidenceState")));
            Assert.Equal("X25519MLKEM768", Text(Assert.Single(await ExchangesAsync(10)), "name"));
            // An older suite names it.
            Assert.Equal("classical", Text(Assert.Single(await ExchangesAsync(20)), "classification"));
        }
        finally
        {
            await InWestAsync(async (_, db) =>
            {
                await db.FlowRevisions.Where(r => db.Flows.Any(f => f.Id == r.FlowId && f.NativeKey.StartsWith(key))).ExecuteDeleteAsync();
                return await db.Flows.Where(f => f.NativeKey.StartsWith(key)).ExecuteDeleteAsync();
            });
        }
    }

    [Fact]
    public async Task What_the_filters_leave_out_is_not_read()
    {
        var (payroll, system) = await PayrollAsync();
        var review = Guid.Parse(await UploadAsync(await fx.SignInAsync("demo:ana.west"), Name(), system, ("a.java", Rsa)));
        Task<List<string>> ReadAsync(Func<CbomQueries, QueryWindow, Task> ask) => InWestAsync(async (services, db) =>
        {
            using var counter = new CommandCounter(db);
            using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);
            await ask(services.GetRequiredService<CbomQueries>(), new(null, null, DateTimeOffset.UtcNow));
            return counter.Texts;
        });
        var all = new CbomRights(true, true, true);
        // Only the names of the systems.
        Assert.Single(await ReadAsync((q, w) => q.ListAsync(all, w, CbomKind.System, null, "zzz-no-system", default)));
        var one = await ReadAsync(async (q, w) => Assert.Equal(payroll, (await q.FindAsync(all, CbomKind.Code, review, w, default))!.Summary.System!.Id));
        var codes = await ReadAsync((q, w) => q.ListAsync(all, w, CbomKind.Code, null, null, default));
        foreach (var table in new[] { "Assets", "Endpoints", "ServiceSegments", "Flows", "ScanResults", "BomComponents" })
            Assert.All(one.Concat(codes), t => Assert.DoesNotContain($"\"{table}\"", t));
    }

    [Fact]
    public async Task The_list_asks_the_database_as_often_with_many_systems_as_with_few()
    {
        Task<(int Commands, TimeSpan Took, int Systems)> ListAsync() => InWestAsync(async (services, db) =>
        {
            using var counter = new CommandCounter(db);
            using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);
            var clock = Stopwatch.StartNew();
            var page = await services.GetRequiredService<CbomQueries>().ListAsync(new(true, true, true), new(null, null, DateTimeOffset.UtcNow), CbomKind.System, null, null, default);
            var (took, commands) = (clock.Elapsed, counter.Commands);
            await services.GetRequiredService<CbomQueries>().ListAsync(new(true, true, true), new(null, null, DateTimeOffset.UtcNow), null, null, null, default);
            log.WriteLine($"{commands} queries for the systems, {counter.Commands - commands} for all kinds, {took.TotalMilliseconds:0} ms");
            return (counter.Commands - commands, took, page.Total);
        });
        // A site without any review has nothing to look up for it, so both lists start with one.
        await SampleBillAsync();
        await UploadAsync(await fx.SignInAsync("demo:ana.west"), Name(), (await PayrollAsync()).System, ("a.java", Rsa));
        var few = await ListAsync();
        var prefix = "many/" + Guid.NewGuid().ToString("N");
        await InWestAsync(async (_, db) =>
        {
            var source = await db.Services.AsNoTracking().Select(s => s.SourceInstanceId).FirstAsync();
            for (var i = 0; i < 300; i++)
            {
                var system = new SystemRecordEntity { SourceInstanceId = source, NativeKey = $"{prefix}/{i}", Name = $"Example many {i:000}" };
                db.Systems.Add(system);
                db.Services.Add(new() { SourceInstanceId = source, NativeKey = $"{prefix}/{i}", Name = system.Name, SystemId = system.Id });
                var scan = new CodeScan { Name = $"{prefix}/{i}", FileName = "a.zip", SystemId = system.Id, UploadedBy = "test", UploadedByName = "test", UploadedAt = DateTimeOffset.UtcNow.AddYears(-1), LanguagesJson = "[]", SkippedJson = "[]", RuleSetVersion = "r", RegistryVersion = "g" };
                db.CodeScans.Add(scan);
                db.CodeScanFindings.Add(new() { CodeScanId = scan.Id, Number = 1, Path = "a.java", Line = 1, RuleId = "x", Function = "signature", Algorithm = "RSA", Classification = "classical" });
            }
            return await db.SaveChangesAsync();
        });
        try
        {
            var many = await ListAsync();
            Assert.Equal(few.Systems + 300, many.Systems);
            Assert.Equal(few.Commands, many.Commands);
            // One of them looks up the keys that certificates of bills name. It is one, however many bills there are.
            // Another one reads the sign-in and domain files about systems, all at once.
            // Another one reads what owners state, with the names it needs. Another one reads the keys that key services list.
            Assert.True(many.Commands is > 5 and <= 20, $"{many.Commands} queries");
            Assert.True(many.Took < TimeSpan.FromSeconds(5), $"{many.Took}");
        }
        finally
        {
            await InWestAsync(async (_, db) =>
            {
                await db.CodeScans.Where(s => s.Name.StartsWith(prefix)).ExecuteDeleteAsync();
                await db.Services.Where(s => s.NativeKey.StartsWith(prefix)).ExecuteDeleteAsync();
                return await db.Systems.Where(s => s.NativeKey.StartsWith(prefix)).ExecuteDeleteAsync();
            });
        }
    }

    /// <summary>Counts what one context sends to the database.</summary>
    private sealed class CommandCounter(CoveDbContext db) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subscriptions = [];
        public int Commands => Texts.Count;
        public List<string> Texts { get; } = [];
        public void OnNext(DiagnosticListener listener) { if (listener.Name == DbLoggerCategory.Name) _subscriptions.Add(listener.Subscribe(this)); }
        public void OnNext(KeyValuePair<string, object?> e) { if (e.Key == RelationalEventId.CommandExecuted.Name && e.Value is CommandExecutedEventData data && data.Context == db) Texts.Add(data.Command.CommandText); }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() => _subscriptions.ForEach(s => s.Dispose());
    }
}
