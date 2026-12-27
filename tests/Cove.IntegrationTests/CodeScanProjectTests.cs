using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Connectors.CodeScan;
using Cove.Data;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Reviews of one project belong together, findings link to their lines, and the routes for code sources hold their rights.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CodeScanProjectTests(CoveFixture fx)
{
    private const string Route = "/api/v1/code-scans";
    private const string Rsa = "Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");\n";
    private const string Hash = "MessageDigest.getInstance(\"SHA-256\");\n";
    private const string Kem = "KEM.getInstance(\"ML-KEM-768\");\n";
    private const string Pem = "-----BEGIN " + "PRIVATE KEY-----\nbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBhbWFkZSB1cCBh\n";

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    /// <summary>A project name no other test uses: they share one database.</summary>
    private static string Name() => "Example " + Guid.NewGuid().ToString("N");

    private static Task<HttpResponseMessage> SendAsync(CoveClient client, string name, byte[] zip, string site = "west", string? repository = null, string? reference = null, string? systemId = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(name), "name" }, { new ByteArrayContent(zip), "file", "example.zip" } };
        foreach (var (part, value) in new[] { ("repository", repository), ("ref", reference), ("systemId", systemId) }) if (value is not null) form.Add(new StringContent(value), part);
        return client.SendAsync(HttpMethod.Post, site, Route, form);
    }

    private static async Task<JsonElement> UploadAsync(CoveClient client, string name, byte[] zip, string site = "west", string? repository = null, string? reference = null, string? systemId = null)
    {
        var response = await SendAsync(client, name, zip, site, repository, reference, systemId);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Id(JsonElement scan) => scan.GetProperty("id").GetString()!;
    private static int Int(JsonElement of, string name) => of.GetProperty(name).GetInt32();
    private static List<JsonElement> Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private async Task<T> InWestAsync<T>(Func<CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var west = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(west, "test", "system");
        return await work(db);
    }

    [Fact]
    public async Task Reviews_with_the_same_name_are_one_project_and_the_newest_says_what_changed()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        var first = await UploadAsync(ops, name, Zip(("a.java", Rsa + Hash), ("b.java", Rsa)));
        Assert.Equal((0, "upload", JsonValueKind.Null), (Int(first, "earlier"), first.GetProperty("source").GetString(), first.GetProperty("repository").ValueKind));
        var second = await UploadAsync(ops, name.ToUpperInvariant() + " ", Zip(("a.java", "\n\n" + Rsa + Hash), ("c.java", Kem)));
        Assert.Equal(1, Int(second, "earlier"));
        // Another site's review with the same name is another project.
        Assert.Equal(0, Int(await UploadAsync(ops, name, Zip(("a.java", Rsa), ("b.java", Hash)), "east"), "earlier"));

        var listed = Assert.Single(Items(await ana.GetAsync("west", Route)), s => string.Equals(s.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase));
        Assert.Equal((Id(second), 1), (Id(listed), Int(listed, "earlier")));
        foreach (var any in new[] { first, second })
            Assert.Equal([(Id(second), 0), (Id(first), 0)], Items(await ana.GetAsync("west", $"{Route}?project={Id(any)}")).Select(s => (Id(s), Int(s, "earlier"))));
        Assert.Equal(404, await ana.StatusAsync("west", $"{Route}?project={Guid.NewGuid()}"));

        var oldest = await ana.GetAsync("west", $"{Route}/{Id(first)}");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 0), (oldest.GetProperty("previous").ValueKind, oldest.GetProperty("change").ValueKind, Int(oldest, "earlier")));
        var detail = await ana.GetAsync("west", $"{Route}/{Id(second)}");
        Assert.Equal((Id(first), 2, 1), (Id(detail.GetProperty("previous")), Int(detail.GetProperty("previous").GetProperty("counts"), "classical"), Int(detail, "earlier")));
        // a.java moved by two lines, which is no change. b.java went, c.java came.
        var change = detail.GetProperty("change");
        Assert.Equal((1, 1, -1, false), (Int(change, "new"), Int(change, "gone"), Int(change, "notQuantumSafe"), change.GetProperty("inexact").GetBoolean()));
        var gone = await ana.GetAsync("west", $"{Route}/{Id(second)}/gone");
        Assert.Equal(1, Int(gone, "total"));
        Assert.Equal("""{"path":"b.java","function":"encryption","algorithm":"RSA/ECB/PKCS1Padding","classification":"classical","weak":false}""", Assert.Single(Items(gone)).GetRawText());
        Assert.Equal(0, Int(await ana.GetAsync("west", $"{Route}/{Id(first)}/gone"), "total"));
        Assert.Equal([("a.java", false), ("a.java", false), ("c.java", true)], Items(await ana.GetAsync("west", $"{Route}/{Id(second)}/findings")).Select(f => (f.GetProperty("path").GetString(), f.GetProperty("isNew").GetBoolean())));
        Assert.All(Items(await ana.GetAsync("west", $"{Route}/{Id(first)}/findings")), f => Assert.False(f.GetProperty("isNew").GetBoolean()));

        // Without the newest, the one before stands in the list again.
        Assert.Equal(HttpStatusCode.NoContent, (await ops.SendAsync(HttpMethod.Delete, "west", $"{Route}/{Id(second)}")).StatusCode);
        Assert.Contains(Items(await ana.GetAsync("west", Route)), s => Id(s) == Id(first) && Int(s, "earlier") == 0);
    }

    [Fact]
    public async Task A_change_matches_by_path_what_it_is_and_algorithm_also_without_one()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        const string Variable = "Signature.getInstance(name);\n";
        await UploadAsync(ana, name, Zip(("a.java", Rsa + Variable), ("b.java", Variable), ("server.pem", Pem), ("c.java", Hash)));
        var id = Id(await UploadAsync(ana, name, Zip(
            // The same three, moved, and one of them twice: nothing new.
            ("a.java", "\n" + Variable + Rsa + Rsa), ("server.pem", "\n" + Pem),
            // The same algorithm in another file, another algorithm in the same file, and another use without a name.
            ("c.java", Rsa), ("d.java", "Cipher.getInstance(name);\n"))));
        Assert.Equal([("a.java", false), ("a.java", false), ("a.java", false), ("c.java", true), ("d.java", true), ("server.pem", false)],
            Items(await ana.GetAsync("west", $"{Route}/{id}/findings")).Select(f => (f.GetProperty("path").GetString(), f.GetProperty("isNew").GetBoolean())));
        var change = (await ana.GetAsync("west", $"{Route}/{id}")).GetProperty("change");
        Assert.Equal((2, 2, 2, false), (Int(change, "new"), Int(change, "gone"), Int(change, "notQuantumSafe"), change.GetProperty("inexact").GetBoolean()));
        Assert.Equal([("b.java", "signature", JsonValueKind.Null), ("c.java", "hash", JsonValueKind.String)],
            Items(await ana.GetAsync("west", $"{Route}/{id}/gone")).Select(f => (f.GetProperty("path").GetString(), f.GetProperty("function").GetString(), f.GetProperty("algorithm").ValueKind)));
    }

    [Fact]
    public async Task Two_reviews_at_the_findings_limit_are_compared_quickly_and_the_change_is_called_inexact()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        static byte[] Many(string folder) => Zip([.. Enumerable.Range(0, 5200).Select(i => ($"{folder}/{i:0000}.java", Rsa)), ("a.java", Rsa)]);
        await UploadAsync(ana, name, Many("one"));
        var id = Id(await UploadAsync(ana, name, Many("two")));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var change = (await ana.GetAsync("west", $"{Route}/{id}")).GetProperty("change");
        var gone = await ana.GetAsync("west", $"{Route}/{id}/gone");
        Assert.All(Items(await ana.GetAsync("west", $"{Route}/{id}/findings?limit=200")), f => Assert.True(f.GetProperty("isNew").GetBoolean()));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
        Assert.Equal((5000, 5000, 0, true), (Int(change, "new"), Int(change, "gone"), Int(change, "notQuantumSafe"), change.GetProperty("inexact").GetBoolean()));
        Assert.Equal((200, 5000, "one/0000.java"), (Items(gone).Count, Int(gone, "total"), Items(gone)[0].GetProperty("path").GetString()));
        // A complete review after one that was cut.
        change = (await ana.GetAsync("west", $"{Route}/{Id(await UploadAsync(ana, name, Zip(("a.java", Rsa))))}")).GetProperty("change");
        Assert.True(change.GetProperty("inexact").GetBoolean());
    }

    [Fact]
    public async Task The_two_versions_the_demo_uploads_show_a_history_a_change_and_links()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        Task<JsonElement> SentAsync(string file) => UploadAsync(ana, name, File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures/code", file)), repository: "https://github.com/example/payroll");
        await SentAsync("example-payroll-earlier.zip");
        var scan = await SentAsync("example-payroll.zip");
        Assert.Equal(1, Int(scan, "earlier"));
        var change = (await ana.GetAsync("west", $"{Route}/{Id(scan)}")).GetProperty("change");
        Assert.Equal((2, 1, -1, false), (Int(change, "new"), Int(change, "gone"), Int(change, "notQuantumSafe"), change.GetProperty("inexact").GetBoolean()));
        var commit = string.Concat(Enumerable.Repeat("c0de", 10));
        Assert.All(Items(await ana.GetAsync("west", $"{Route}/{Id(scan)}/findings")), f => Assert.StartsWith($"https://github.com/example/payroll/blob/{commit}/", f.GetProperty("link").GetString()));
    }

    private const string Package = """{"dependencies":{"jose":"^5.9.6","@noble/post-quantum":"0.2.1","bcryptjs":"2.4.3"}}""";

    [Fact]
    public async Task A_review_lists_the_libraries_and_the_list_counts_each_once()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var scan = await UploadAsync(ana, Name(), Zip(("web/package.json", Package), ("admin/package.json", Package), ("a.java", Rsa)));
        var listed = Assert.Single(Items(await ana.GetAsync("west", Route)), s => Id(s) == Id(scan)).GetProperty("libraries");
        Assert.Equal((1, 1, 1), (Int(listed, "publicKey"), Int(listed, "postQuantum"), Int(listed, "notAtRisk")));
        var detail = await ana.GetAsync("west", $"{Route}/{Id(scan)}");
        Assert.Equal(6, detail.GetProperty("libraries").GetArrayLength());
        Assert.Equal("""{"ecosystem":"npm","name":"jose","version":"^5.9.6","declaredIn":"admin/package.json","kind":"publicKey","purpose":"Signs and checks tokens (JWT)"}""", detail.GetProperty("libraries")[0].GetRawText());
        Assert.Equal(CodeLibraries.Current.Version, detail.GetProperty("libraryListVersion").GetString());
    }

    [Fact]
    public async Task A_download_holds_the_findings_and_the_libraries_and_is_recorded_by_counts()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Id(await UploadAsync(ana, Name(), Zip(("web/package.json", Package), ("=cmd.java", Rsa + Hash), ("server.pem", Pem)), repository: "https://github.com/example/payroll", reference: "v7"));
        async Task<(HttpResponseMessage Response, string Text)> GetAsync(string format)
        {
            var response = await ana.SendAsync(HttpMethod.Get, "west", $"{Route}/{id}/export?format={format}");
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
            return (response, await response.Content.ReadAsStringAsync());
        }
        var (csv, table) = await GetAsync("csv");
        Assert.Equal($"cove-code-review-{Guid.Parse(id):N}.csv", csv.Content.Headers.ContentDisposition!.FileName);
        var lines = table.TrimEnd('\n').Split('\n');
        Assert.Equal("row,path,line,what,algorithm,keyBits,verdict,reason,problem,advice,standard,link,library,version,ecosystem,purpose", lines[0]);
        Assert.Equal(["finding", "finding", "finding", "library", "library", "library"], lines[1..].Select(l => l.Split(',')[0]));
        // A path that a spreadsheet would run is made harmless.
        Assert.StartsWith("finding,'=cmd.java,1,Encryption,RSA/ECB/PKCS1Padding,,Not quantum-safe,,This uses RSA encryption. A quantum computer can break it.,\"Agree on a key with ML-KEM, then encrypt with AES-256.\",FIPS 203,https://", lines[1]);
        // Nothing is wrong with SHA-256.
        Assert.StartsWith("finding,'=cmd.java,2,Hash,SHA-256,,Not at risk,,,,,https://", lines[2]);
        Assert.Contains("https://github.com/example/payroll/blob/v7/%3Dcmd.java#L1", lines[1]);
        Assert.StartsWith("finding,server.pem,1,Key in the code,,,Replace this key,,", lines[3]);
        Assert.Equal("library,web/package.json,,,,,Needs a look,,,,,,jose,^5.9.6,npm,Signs and checks tokens (JWT)", lines[4]);
        Assert.DoesNotContain("bWFkZSB1cCBh", table);

        var (sarif, log) = await GetAsync("sarif");
        Assert.Equal(("application/sarif+json", $"cove-code-review-{Guid.Parse(id):N}.sarif"), (sarif.Content.Headers.ContentType!.MediaType, sarif.Content.Headers.ContentDisposition!.FileName));
        using var run = JsonDocument.Parse(log);
        // SHA-256 is no result.
        Assert.Equal([("warning", "%3Dcmd.java"), ("error", "server.pem")], run.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().Select(r => (r.GetProperty("level").GetString(), r.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString())));
        // The files name the place and hold no line of the code.
        Assert.All(new[] { table, log }, text => { Assert.DoesNotContain("bWFkZSB1cCBh", text); Assert.DoesNotContain("getInstance", text); });

        var (_, bom) = await GetAsync("cbom");
        using (var newer = JsonDocument.Parse((await GetAsync("cbom&specVersion=1.7")).Text)) Assert.True(Cove.Connectors.CycloneDx.CycloneDxSchemas.For("1.7").IsValid(newer.RootElement));
        Assert.Equal(422, await ana.StatusAsync("west", $"{Route}/{id}/export?format=cbom&specVersion=1.5"));
        using var document = JsonDocument.Parse(bom);
        Assert.True(Cove.Connectors.CycloneDx.CycloneDxSchemas.For("1.6").IsValid(document.RootElement));
        Assert.Equal(["cryptographic-asset", "cryptographic-asset", "library", "library", "library"], document.RootElement.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("type").GetString()));
        Assert.Equal(422, await ana.StatusAsync("west", $"{Route}/{id}/export?format=pdf"));
        Assert.Equal(404, await ana.StatusAsync("west", $"{Route}/{Guid.NewGuid()}/export?format=csv"));

        var events = await InWestAsync(db => db.AuditEvents.AsNoTracking().Where(e => e.Action == "codeScan.exported" && e.ResourceId == id).OrderBy(e => e.At).ToListAsync());
        Assert.All(events, e => Assert.Equal("demo:ana.west", e.Actor));
        Assert.Equal([("csv", 3), ("sarif", 3), ("cbom", 3), ("cbom", 3)], events.Select(e => JsonDocument.Parse(e.DetailsJson!).RootElement).Select(d => { Assert.Equal(2, d.EnumerateObject().Count()); return (d.GetProperty("format").GetString(), Int(d, "findings")); }));
    }

    [Fact]
    public async Task A_download_needs_both_rights_and_another_site_gets_nothing()
    {
        var id = Id(await UploadAsync(await fx.SignInAsync("demo:ana.west"), Name(), Zip(("a.java", Rsa))));
        foreach (var format in new[] { "csv", "sarif", "cbom" })
        {
            var export = $"{Route}/{id}/export?format={format}";
            // These read the review and may not download it.
            foreach (var reader in new[] { "demo:audit.west", "demo:owner.west", "demo:admin" })
            {
                var client = await fx.SignInAsync(reader);
                Assert.Equal((200, 403), (await client.StatusAsync("west", $"{Route}/{id}"), await client.StatusAsync("west", export)));
            }
            Assert.Equal(404, await (await fx.SignInAsync("demo:eli.east")).StatusAsync("east", export));
        }
        Assert.Equal(404, await (await fx.SignInAsync("demo:eli.east")).StatusAsync("east", $"{Route}/{id}/gone"));
        Assert.Equal(0, await InWestAsync(db => db.AuditEvents.CountAsync(e => e.Action == "codeScan.exported" && e.ResourceId == id)));
    }

    [Fact]
    public async Task The_list_can_be_of_one_system()
    {
        var system = await InWestAsync(async db =>
        {
            var row = new SystemRecordEntity { NativeKey = Guid.NewGuid().ToString("N"), Name = "Example clock" };
            db.Systems.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        var tied = await UploadAsync(ana, name, Zip(("a.java", Rsa)), systemId: system.ToString());
        await UploadAsync(ana, name, Zip(("a.java", Rsa)));
        Assert.Equal([Id(tied)], Items(await ana.GetAsync("west", $"{Route}?systemId={system}")).Select(Id));
        Assert.Empty(Items(await ana.GetAsync("west", $"{Route}?systemId={Guid.NewGuid()}")));
        // Other tests count the systems. The review outlives its system.
        await InWestAsync(db => db.Systems.Where(s => s.Id == system).ExecuteDeleteAsync());
        Assert.Equal(JsonValueKind.Null, (await ana.GetAsync("west", $"{Route}/{Id(tied)}")).GetProperty("summary").GetProperty("system").ValueKind);
    }

    [Fact]
    public async Task A_group_holds_what_needs_work_with_the_keys_and_the_rest_apart()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Id(await UploadAsync(ana, Name(), Zip(("a.java", Rsa + Hash + Kem + "Signature.getInstance(name);\n"), ("server.pem", Pem))));
        var groups = (await ana.GetAsync("west", $"{Route}/{id}")).GetProperty("groups");
        Assert.Equal((3, 1, 1), (Int(groups, "attention"), Int(groups, "quantumSafe"), Int(groups, "notAtRisk")));
        async Task<List<string>> OfAsync(string group) => [.. Items(await ana.GetAsync("west", $"{Route}/{id}/findings?group={group}")).Select(f => f.GetProperty("function").GetString()!)];
        Assert.Equal(["encryption", "signature", "hardCodedKey"], await OfAsync("attention"));
        Assert.Equal(["keyExchange"], await OfAsync("quantumSafe"));
        Assert.Equal(["hash"], await OfAsync("notAtRisk"));
        Assert.Equal(422, await ana.StatusAsync("west", $"{Route}/{id}/findings?group=other"));
        // What needs work says what to use instead, and the rest says nothing.
        foreach (var f in Items(await ana.GetAsync("west", $"{Route}/{id}/findings")))
            foreach (var said in new[] { "problem", "advice" })
                Assert.Equal(f.GetProperty("function").GetString() is "encryption" or "signature" or "hardCodedKey", f.GetProperty(said).ValueKind == JsonValueKind.String);
    }

    [Fact]
    public async Task What_is_weak_today_needs_work_and_is_counted_the_same_everywhere()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        const string Md5 = "MessageDigest.getInstance(\"MD5\");\n", TripleDes = "Cipher.getInstance(\"DESede/CBC/PKCS5Padding\");\n", OldRsa = "Signature.getInstance(\"SHA1withRSA\");\n";
        var sent = await UploadAsync(ana, name, Zip(("a.java", Md5 + TripleDes + OldRsa + Hash + Kem)));
        var id = Id(sent);
        var detail = await ana.GetAsync("west", $"{Route}/{id}");
        var listed = Items(await ana.GetAsync("west", Route)).Single(s => Id(s) == id);
        // The signature is weak too, and stays with what is not quantum-safe.
        foreach (var counts in new[] { sent, listed, detail.GetProperty("summary") }.Select(s => s.GetProperty("counts")))
            Assert.Equal((2, 1, 1, 2, 5), (Int(counts, "weak"), Int(counts, "classical"), Int(counts, "symmetric"), Int(counts, "hash"), Int(counts, "total")));
        var groups = detail.GetProperty("groups");
        Assert.Equal((3, 1, 1), (Int(groups, "attention"), Int(groups, "quantumSafe"), Int(groups, "notAtRisk")));
        async Task<List<(int, string?)>> OfAsync(string query) => [.. Items(await ana.GetAsync("west", $"{Route}/{id}/findings?{query}")).Select(f => (Int(f, "line"), f.GetProperty("advice").GetString()))];
        Assert.Equal([(1, "Use SHA-256 or SHA-3."), (2, "Use AES-256-GCM."), (3, "Sign with ML-DSA. SLH-DSA also works.")], await OfAsync("group=attention"));
        var signature = Items(await ana.GetAsync("west", $"{Route}/{id}/findings?function=signature")).Single();
        Assert.Equal(("This uses RSA signatures. A quantum computer can forge them, and the algorithm is weak today: it uses SHA-1 or MD5.", "FIPS 204, FIPS 205"), (signature.GetProperty("problem").GetString(), signature.GetProperty("standard").GetString()));
        Assert.Equal([(5, null)], await OfAsync("group=quantumSafe"));
        Assert.Equal([(4, null)], await OfAsync("group=notAtRisk"));
        // How the console asks for these alone.
        Assert.Equal([1, 2], (await OfAsync("group=attention&classification=symmetric&classification=hash")).Select(f => f.Item1));
        Assert.Equal(["DESede/CBC/PKCS5Padding", "MD5"], detail.GetProperty("algorithms").EnumerateArray().Where(a => a.GetProperty("weak").GetBoolean()).Select(a => a.GetProperty("algorithm").GetString()));

        var table = (await (await ana.SendAsync(HttpMethod.Get, "west", $"{Route}/{id}/export?format=csv")).Content.ReadAsStringAsync()).Split('\n');
        Assert.Equal(["Weak today", "Weak today", "Not quantum-safe", "Not at risk", "Quantum-safe"], table[1..6].Select(l => l.Split(',')[6]));

        var next = Id(await UploadAsync(ana, name, Zip(("a.java", OldRsa + Hash + Kem))));
        Assert.Equal(2, Int((await ana.GetAsync("west", $"{Route}/{next}")).GetProperty("previous").GetProperty("counts"), "weak"));
        Assert.Equal([true, true], Items(await ana.GetAsync("west", $"{Route}/{next}/gone")).Select(f => f.GetProperty("weak").GetBoolean()));
    }

    [Fact]
    public async Task Each_kind_of_use_is_counted_by_what_is_wrong_with_it_and_the_rows_add_up()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        const string Other = "MessageDigest.getInstance(\"MD5\");\nMessageDigest.getInstance(name);\nCipher.getInstance(\"AES/GCM/NoPadding\");\nCipher.getInstance(name);\nSignature.getInstance(\"SHA1withRSA\");\n";
        var id = Id(await UploadAsync(ana, Name(), Zip(("a.java", Rsa + Hash + Kem + Other), ("nginx.conf", "ssl_ecdh_curve X25519MLKEM768:X25519;\n"), ("server.pem", Pem))));
        var detail = await ana.GetAsync("west", $"{Route}/{id}");
        var rows = detail.GetProperty("byFunction").EnumerateArray().Select(r => (r.GetProperty("function").GetString(), Int(r, "notQuantumSafe"), Int(r, "weak"), Int(r, "unknown"), Int(r, "quantumSafe"), Int(r, "notAtRisk"))).ToList();
        // In the order of the contract. No key is made here, so that kind has no row. An old signature is not quantum-safe, and is counted once.
        Assert.Equal([("keyExchange", 0, 0, 0, 1, 0), ("signature", 1, 0, 0, 0, 0), ("encryption", 1, 0, 1, 0, 1), ("hash", 0, 1, 0, 0, 2), ("tlsSetting", 1, 0, 0, 1, 0), ("hardCodedKey", 1, 0, 0, 0, 0)], rows);
        foreach (var (function, a, b, c, d, e) in rows) Assert.Equal(a + b + c + d + e, Int(await ana.GetAsync("west", $"{Route}/{id}/findings?function={function}"), "total"));
        Assert.Equal(Int(detail, "findingsKept"), rows.Sum(r => r.Item2 + r.Item3 + r.Item4 + r.Item5 + r.Item6));
        var counts = detail.GetProperty("summary").GetProperty("counts");
        Assert.Equal((Int(counts, "classical") + Int(counts, "keys"), Int(counts, "weak"), Int(counts, "unknown")), (rows.Sum(r => r.Item2), rows.Sum(r => r.Item3), rows.Sum(r => r.Item4)));
    }

    [Fact]
    public async Task The_history_is_of_this_project_up_to_this_review_oldest_first()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        async Task<List<JsonElement>> OfAsync(string id) => [.. (await ana.GetAsync("west", $"{Route}/{id}")).GetProperty("history").EnumerateArray()];
        var ids = new List<string> { Id(await UploadAsync(ana, name, Zip(("a.java", Rsa + Rsa + "MessageDigest.getInstance(\"MD5\");\nCipher.getInstance(name);\n"), ("server.pem", Pem)), repository: "https://github.com/example/payroll", reference: "v1")) };
        var only = Assert.Single(await OfAsync(ids[0]));
        Assert.Equal((ids[0], "v1", 2, 1, 1, 1, 5, true), (Id(only), only.GetProperty("ref").GetString(), Int(only, "notQuantumSafe"), Int(only, "keys"), Int(only, "weak"), Int(only, "unknown"), Int(only, "total"), only.GetProperty("complete").GetBoolean()));
        // Another project, and another site's project with the same name, are not in it.
        await UploadAsync(ana, Name(), Zip(("a.java", Rsa)));
        await UploadAsync(await fx.SignInAsync("demo:eli.east"), name, Zip(("a.java", Rsa)), "east");
        for (var i = 0; i < 13; i++) ids.Add(Id(await UploadAsync(ana, name.ToUpperInvariant(), Zip(("a.java", string.Concat(Enumerable.Repeat(Rsa, i)))))));
        await InWestAsync(db => db.CodeScans.Where(s => s.Id == Guid.Parse(ids[12])).ExecuteUpdateAsync(s => s.SetProperty(x => x.CutReason, "Example")));
        var newest = await OfAsync(ids[^1]);
        Assert.Equal(ids[^12..], newest.Select(Id));
        Assert.Equal(Enumerable.Range(1, 12), newest.Select(p => Int(p, "notQuantumSafe")));
        Assert.Equal([ids[12]], newest.Where(p => !p.GetProperty("complete").GetBoolean()).Select(Id));
        Assert.All(newest, p => Assert.Equal(JsonValueKind.Null, p.GetProperty("ref").ValueKind));
        // The code itself was read in full: a dependency file that could not be read makes no count a lower bound.
        await InWestAsync(db => db.CodeScans.Where(s => s.Id == Guid.Parse(ids[12])).ExecuteUpdateAsync(s => s.SetProperty(x => x.CutReason, "1 dependency file could not be read, so libraries can be missing.")));
        Assert.All(await OfAsync(ids[^1]), p => Assert.True(p.GetProperty("complete").GetBoolean()));
        // Each point says which rules read it, so a step that comes from new rules can be told from one in the code.
        Assert.Equal([CodeRules.Current.Version], newest.Select(p => p.GetProperty("ruleSetVersion").GetString()).Distinct());
        await InWestAsync(db => db.CodeScans.Where(s => s.Id == Guid.Parse(ids[5])).ExecuteUpdateAsync(s => s.SetProperty(x => x.RuleSetVersion, "2026.12-5")));
        Assert.Equal("2026.12-5", (await OfAsync(ids[^1])).Single(p => Id(p) == ids[5]).GetProperty("ruleSetVersion").GetString());
        // An older review does not know what came after it.
        Assert.Equal(ids[..3], (await OfAsync(ids[2])).Select(Id));
    }

    [Fact]
    public async Task A_review_from_before_says_that_its_libraries_were_not_read_and_that_the_change_is_not_exact()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var name = Name();
        var old = Id(await UploadAsync(ana, name, Zip(("a.java", Rsa))));
        async Task<string?> ListVersionAsync(string id) => Items(await ana.GetAsync("west", Route)).Single(s => Id(s) == id).GetProperty("libraryListVersion").GetString();
        Assert.Equal(CodeLibraries.Current.Version, await ListVersionAsync(old));
        await InWestAsync(db => db.CodeScans.Where(s => s.Id == Guid.Parse(old)).ExecuteUpdateAsync(s => s.SetProperty(x => x.LibraryListVersion, (string?)null).SetProperty(x => x.RuleSetVersion, "2026.12-1")));
        Assert.Null(await ListVersionAsync(old));
        var change = (await ana.GetAsync("west", $"{Route}/{Id(await UploadAsync(ana, name, Zip(("a.java", Rsa))))}")).GetProperty("change");
        Assert.Equal((0, 0, true), (Int(change, "new"), Int(change, "gone"), change.GetProperty("inexact").GetBoolean()));
        // Another list of algorithms can judge the same code differently, so that is not exact either.
        var other = Name();
        var first = Id(await UploadAsync(ana, other, Zip(("a.java", Rsa))));
        await InWestAsync(db => db.CodeScans.Where(s => s.Id == Guid.Parse(first)).ExecuteUpdateAsync(s => s.SetProperty(x => x.RegistryVersion, "2026.12-g0")));
        Assert.True((await ana.GetAsync("west", $"{Route}/{Id(await UploadAsync(ana, other, Zip(("a.java", Rsa))))}")).GetProperty("change").GetProperty("inexact").GetBoolean());
    }

    [Fact]
    public async Task Whoever_sends_code_can_name_its_system_and_learns_only_names()
    {
        var (name, retired) = ("Example clock " + Guid.NewGuid().ToString("N"), "Example old " + Guid.NewGuid().ToString("N"));
        var id = await InWestAsync(async db =>
        {
            var row = new SystemRecordEntity { NativeKey = Guid.NewGuid().ToString("N"), Name = name };
            db.Systems.AddRange(row, new SystemRecordEntity { NativeKey = Guid.NewGuid().ToString("N"), Name = retired, RetiredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return row.Id;
        });
        try
        {
            foreach (var user in new[] { "demo:ops", "demo:admin", "demo:ana.west" })
            {
                var client = await fx.SignInAsync(user);
                var items = Items(await client.GetAsync("west", Route + "/systems"));
                Assert.Equal($$"""{"id":"{{id}}","name":"{{name}}"}""", items.Single(s => Id(s) == id.ToString()).GetRawText());
                Assert.DoesNotContain(items, s => s.GetProperty("name").GetString() == retired);
            }
            // The operator may not open the systems themselves, and another site has none of these.
            var ops = await fx.SignInAsync("demo:ops");
            Assert.Equal(403, await ops.StatusAsync("west", "/api/v1/applications"));
            Assert.DoesNotContain(Items(await ops.GetAsync("east", Route + "/systems")), s => Id(s) == id.ToString());
            Assert.Equal(id.ToString(), Id((await UploadAsync(ops, Name(), Zip(("a.java", Rsa)), systemId: id.ToString())).GetProperty("system")));
        }
        finally { await InWestAsync(db => db.Systems.Where(s => s.Name == name || s.Name == retired).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task Keys_in_the_code_can_be_read_first_among_what_needs_work()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Id(await UploadAsync(ana, Name(), Zip(("a.java", Rsa + Hash), ("other.pem", Pem), ("server.pem", Pem))));
        var findings = $"{Route}/{id}/findings?function=hardCodedKey&group=";
        var keys = await ana.GetAsync("west", findings + "attention");
        Assert.Equal((2, "other.pem", "server.pem"), (Int(keys, "total"), Items(keys)[0].GetProperty("path").GetString(), Items(keys)[1].GetProperty("path").GetString()));
        Assert.All(Items(keys), k => Assert.Equal("hardCodedKey", k.GetProperty("function").GetString()));
        Assert.Equal(0, Int(await ana.GetAsync("west", findings + "notAtRisk"), "total"));
    }

    [Fact]
    public async Task Advice_knows_the_quantum_safe_group_of_the_same_line_whatever_the_filter_and_the_page()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Id(await UploadAsync(ana, Name(), Zip(("nginx.conf", "ssl_ecdh_curve X25519MLKEM768:X25519;\n"), ("other.conf", "ssl_ecdh_curve X25519;\n"))));
        const string Remove = "Remove X25519 once every client supports the quantum-safe group.";
        async Task<List<string?>> OfAsync(string query) => [.. Items(await ana.GetAsync("west", $"{Route}/{id}/findings?{query}")).Select(f => f.GetProperty("advice").GetString())];
        var filtered = await OfAsync("group=attention");
        Assert.Equal(2, filtered.Count);
        Assert.Equal(Remove, filtered[0]);
        Assert.StartsWith("Add the hybrid group", filtered[1]);
        Assert.Equal([Remove], await OfAsync("classification=classical&limit=1"));
        var csv = await (await ana.SendAsync(HttpMethod.Get, "west", $"{Route}/{id}/export?format=csv")).Content.ReadAsStringAsync();
        Assert.Equal(["finding,nginx.conf", "finding,other.conf"], csv.Split('\n').Where(l => l.Contains(",Not quantum-safe,")).Select(l => string.Join(',', l.Split(',')[..2])));
        Assert.Contains(Remove, csv.Split('\n').Single(l => l.StartsWith("finding,nginx.conf") && l.Contains(",Not quantum-safe,")));
        Assert.Contains("Add the hybrid group", csv.Split('\n').Single(l => l.StartsWith("finding,other.conf")));
    }

    [Fact]
    public async Task A_finding_links_to_its_line_where_COVE_knows_the_host()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var own = $"git-{Guid.NewGuid():N}.example.test";
        await InWestAsync(async db =>
        {
            db.CodeHosts.Add(new CodeHost { Name = own, Kind = CodeHostKind.GitLab, BaseUrl = $"https://{own}", ChangedBy = "test", ChangedByName = "Test", ChangedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        // One stored in a form that cannot be read stops nobody.
        await InWestAsync(async db =>
        {
            db.CodeHosts.Add(new CodeHost { Name = "!" + own, Kind = CodeHostKind.GitHub, BaseUrl = "https://2001:db8::1", ChangedBy = "test", ChangedByName = "Test", ChangedAt = DateTimeOffset.UtcNow, RemovedAt = null });
            return await db.SaveChangesAsync();
        });
        const string Commit = "0123456789abcdef0123456789abcdef01234567";
        async Task<(string? Url, string? Kind, string? Ref, string? Link)> SentAsync(string repository, string? reference = null, string folder = "payroll-main")
        {
            var scan = await UploadAsync(ana, Name(), Zip(($"{folder}/src/my pay.java", "\n" + Rsa), ($"{folder}/b.java", "")), repository: repository, reference: reference);
            var kept = scan.GetProperty("repository");
            var finding = Assert.Single(Items(await ana.GetAsync("west", $"{Route}/{Id(scan)}/findings")));
            return (kept.GetProperty("url").GetString(), kept.GetProperty("kind").GetString(), kept.GetProperty("ref").GetString(), finding.GetProperty("link").GetString());
        }
        Assert.Equal(("https://github.com/example/payroll", "github", "release/7", "https://github.com/example/payroll/blob/release/7/src/my%20pay.java#L2"), await SentAsync("https://github.com/example/payroll.git", "release/7"));
        Assert.Equal(("https://github.com/example/payroll", "github", null, "https://github.com/example/payroll/blob/HEAD/src/my%20pay.java#L2"), await SentAsync("https://github.com/example/payroll/"));
        // A folder that is not named after the repository is part of it.
        Assert.Equal("https://github.com/example/payroll/blob/HEAD/app/src/my%20pay.java#L2", (await SentAsync("https://github.com/example/payroll", folder: "app")).Link);
        // The wrapping folder of an archive names its commit.
        Assert.Equal(Commit, (await SentAsync("https://github.com/example/payroll", folder: "example-payroll-" + Commit)).Ref);
        Assert.Equal(("https://gitlab.com/example/hr/payroll", "gitlab", "v7", "https://gitlab.com/example/hr/payroll/-/blob/v7/src/my%20pay.java#L2"), await SentAsync("https://gitlab.com/example/hr/payroll", "v7"));
        Assert.Equal("gitlab", (await SentAsync($"https://{own}/example/payroll")).Kind);
        Assert.Equal(("https://code.example.test/payroll", null, "v7", null), await SentAsync("https://code.example.test/payroll", "v7"));
        await InWestAsync(db => db.CodeHosts.Where(h => h.Name == "!" + own).ExecuteDeleteAsync());
    }

    [Theory]
    [InlineData("http://github.com/example/payroll", null)]
    [InlineData("github.com/example/payroll", null)]
    [InlineData("https://someone:secret@github.com/example/payroll", null)]
    [InlineData("https://github.com/example/payroll?tab=readme", null)]
    [InlineData("https://github.com/example/payroll/tree/main", null)]
    [InlineData("https://github.com/example/payroll", "../main")]
    [InlineData("https://github.com/example/payroll", "-main")]
    [InlineData(null, "main")]
    public async Task A_repository_that_cannot_be_linked_to_is_refused(string? repository, string? reference)
    {
        var response = await SendAsync(await fx.SignInAsync("demo:ana.west"), Name(), Zip(("a.java", Rsa)), repository: repository, reference: reference);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("invalid_repository", body);
        Assert.DoesNotContain("secret", body);
    }

    /// <summary>Only who is refused, whatever the route does for the others.</summary>
    [Theory]
    [InlineData("GET", "/api/v1/code-hosts", "demo:ana.west,demo:ops,demo:admin", "demo:audit.west,demo:exec.west")]
    [InlineData("POST", "/api/v1/code-hosts", "demo:admin", "demo:ops,demo:ana.west")]
    [InlineData("PUT", "/api/v1/code-hosts/{id}", "demo:admin", "demo:ops,demo:ana.west")]
    [InlineData("DELETE", "/api/v1/code-hosts/{id}", "demo:admin", "demo:ops,demo:ana.west")]
    [InlineData("POST", "/api/v1/code-hosts/{id}/test", "demo:admin,demo:ops", "demo:ana.west")]
    [InlineData("POST", "/api/v1/code-scans/from-repository", "demo:ana.west,demo:ops", "demo:admin,demo:audit.west")]
    [InlineData("GET", "/api/v1/code-scans/systems", "demo:ana.west,demo:ops,demo:admin", "demo:audit.west,demo:exec.west")]
    [InlineData("GET", "/api/v1/code-upload-keys", "demo:ops,demo:admin", "demo:ana.west,demo:audit.west")]
    [InlineData("POST", "/api/v1/code-upload-keys", "demo:ops,demo:admin", "demo:ana.west")]
    [InlineData("POST", "/api/v1/code-upload-keys/{id}/revoke", "demo:ops,demo:admin", "demo:ana.west")]
    [InlineData("GET", "/api/v1/code-scans/{id}/gone", "demo:ana.west,demo:admin", "demo:ops,demo:exec.west")]
    [InlineData("GET", "/api/v1/code-scans/{id}/export?format=csv", "demo:ana.west", "demo:ops,demo:exec.west")]
    public async Task The_routes_for_code_sources_are_closed_to_other_roles(string method, string path, string open, string closed)
    {
        path = path.Replace("{id}", Guid.NewGuid().ToString(), StringComparison.Ordinal);
        foreach (var (user, refused) in open.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(u => (u, false)).Concat(closed.Split(',').Select(u => (u, true))))
        {
            var response = await (await fx.SignInAsync(user)).SendAsync(new(method), "west", path, method is "POST" or "PUT" ? JsonContent.Create(new { }) : null);
            Assert.True(refused == (response.StatusCode == HttpStatusCode.Forbidden), $"{user} {method} {path}: {(int)response.StatusCode}");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer west.00000000000040008000000000000001.made-up")]
    [InlineData("Diver west.00000000000040008000000000000001.made-up")]
    public async Task The_pipeline_route_opens_to_no_unknown_key(string? authorization)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/pipeline/code-scans") { Content = new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "x.zip" } } };
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        var response = await fx.Factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("unauthenticated", await response.Content.ReadAsStringAsync());
    }
}
