using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Code reviews over HTTP: who may upload, read and delete, what another site sees, and what is kept.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CodeScanTests(CoveFixture fx)
{
    private const string Route = "/api/v1/code-scans";
    /// <summary>Made up: counting in base 16, twice. Only its shape is that of a key.</summary>
    private const string Planted = "0123456789abcdef" + "0123456789abcdef";

    private static byte[] Code()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in new[]
            {
                ("example-payroll/src/Pay.java", $"Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");\nMessageDigest.getInstance(\"SHA-256\"); f(\"{Planted}\");\nKEM.getInstance(\"ML-KEM-768\");\nSignature.getInstance(name);\n"),
                ("example-payroll/server.pem", "-----BEGIN " + "PRIVATE KEY-----\n" + string.Concat(Enumerable.Repeat("bWFkZSB1cCBh", 5)) + "\n"),
                ("example-payroll/node_modules/x.js", "createHash('md5')"),
            })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    private static Task<HttpResponseMessage> UploadAsync(CoveClient client, string site = "west", byte[]? bytes = null, string name = "Example payroll", string? systemId = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(name), "name" }, { new ByteArrayContent(bytes ?? Code()), "file", "example-payroll.zip" } };
        if (systemId is not null) form.Add(new StringContent(systemId), "systemId");
        return client.SendAsync(HttpMethod.Post, site, Route, form);
    }

    private static async Task<JsonElement> UploadedAsync(CoveClient client, string name = "Example payroll", string? systemId = null)
    {
        var response = await UploadAsync(client, name: name, systemId: systemId);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static string Id(JsonElement scan) => scan.GetProperty("id").GetString()!;

    [Theory]
    [InlineData("demo:ana.west", 201)]
    [InlineData("demo:owner.west", 201)]
    [InlineData("demo:ops", 201)]
    [InlineData("demo:exec.west", 403)]
    [InlineData("demo:helpdesk.west", 403)]
    [InlineData("demo:audit.west", 403)]
    [InlineData("demo:admin", 403)]
    public async Task Only_the_three_roles_upload(string user, int expected) =>
        Assert.Equal(expected, (int)(await UploadAsync(await fx.SignInAsync(user))).StatusCode);

    [Fact]
    public async Task A_review_gives_counts_findings_filters_and_pages()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        Guid system;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var west = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(west, "test", "system");
            system = await db.Systems.Where(s => s.RetiredAt == null).Select(s => s.Id).FirstOrDefaultAsync();
        }
        var scan = await UploadedAsync(ana, systemId: system == Guid.Empty ? null : system.ToString());
        var counts = scan.GetProperty("counts");
        Assert.Equal((1, 1, 1, 1, 1, 5), (counts.GetProperty("classical").GetInt32(), counts.GetProperty("postQuantum").GetInt32(), counts.GetProperty("hash").GetInt32(), counts.GetProperty("unknown").GetInt32(), counts.GetProperty("keys").GetInt32(), counts.GetProperty("total").GetInt32()));
        Assert.Equal((2, 1), (scan.GetProperty("filesRead").GetInt32(), scan.GetProperty("filesSkipped").GetInt32()));

        Assert.Contains((await ana.GetAsync("west", Route)).GetProperty("items").EnumerateArray(), s => Id(s) == Id(scan));
        var detail = await ana.GetAsync("west", $"{Route}/{Id(scan)}");
        Assert.Equal("libraries", detail.GetProperty("skipped")[0].GetProperty("name").GetString());
        Assert.Equal(5, detail.GetProperty("findingsKept").GetInt32());

        var findings = $"{Route}/{Id(scan)}/findings";
        var all = await ana.GetAsync("west", findings);
        Assert.Equal(5, all.GetProperty("total").GetInt32());
        Assert.DoesNotContain(Planted, all.GetRawText());
        var key = Assert.Single(all.GetProperty("items").EnumerateArray(), f => f.GetProperty("function").GetString() == "hardCodedKey");
        Assert.Equal(JsonValueKind.Null, key.GetProperty("text").ValueKind);
        Assert.Equal(2, (await ana.GetAsync("west", findings + "?classification=classical&classification=postQuantum")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await ana.GetAsync("west", findings + "?function=signature")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await ana.GetAsync("west", findings + "?path=server.pem")).GetProperty("total").GetInt32());
        Assert.Equal(422, await ana.StatusAsync("west", findings + "?function=other"));

        var first = await ana.GetAsync("west", findings + "?limit=3");
        var rest = await ana.GetAsync("west", findings + "?limit=3&cursor=" + Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!));
        Assert.Equal((3, 2), (first.GetProperty("items").GetArrayLength(), rest.GetProperty("items").GetArrayLength()));
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Another_site_does_not_see_the_review()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var id = Id(await UploadedAsync(ops));
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/{id}"));
        Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/{id}/findings"));
        Assert.DoesNotContain((await eli.GetAsync("east", Route)).GetProperty("items").EnumerateArray(), s => Id(s) == id);
        // The same person, in the other site.
        Assert.Equal(HttpStatusCode.NotFound, (await ops.SendAsync(HttpMethod.Delete, "east", $"{Route}/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("demo:ana.west", 200)]
    [InlineData("demo:audit.west", 200)]
    [InlineData("demo:ops", 403)]
    [InlineData("demo:admin", 200)]
    [InlineData("demo:exec.west", 403)]
    [InlineData("demo:helpdesk.west", 403)]
    public async Task Reading_needs_its_own_permission(string user, int expected)
    {
        var id = Id(await UploadedAsync(await fx.SignInAsync("demo:ana.west")));
        var client = await fx.SignInAsync(user);
        foreach (var path in new[] { Route, $"{Route}/{id}", $"{Route}/{id}/findings" }) Assert.Equal(expected, await client.StatusAsync("west", path));
    }

    /// <summary>The owner's decision of 2026-12-25: administrators see code reviews, and still no other single record.</summary>
    [Fact]
    public async Task An_administrator_lists_opens_reads_and_deletes_a_review_and_reads_no_other_record()
    {
        var id = Id(await UploadedAsync(await fx.SignInAsync("demo:ana.west"), "For the administrator"));
        var admin = await fx.SignInAsync("demo:admin");
        var listed = Assert.Single((await admin.GetAsync("west", Route)).GetProperty("items").EnumerateArray(), s => Id(s) == id);
        Assert.True(listed.GetProperty("mayDelete").GetBoolean());
        Assert.Equal("For the administrator", (await admin.GetAsync("west", $"{Route}/{id}")).GetProperty("summary").GetProperty("name").GetString());
        var findings = await admin.GetAsync("west", $"{Route}/{id}/findings");
        Assert.Equal(5, findings.GetProperty("total").GetInt32());
        Assert.Contains(findings.GetProperty("items").EnumerateArray(), f => f.GetProperty("text").GetString() == "KEM.getInstance(\"ML-KEM-768\");");
        Assert.Equal(403, await admin.StatusAsync("west", "/api/v1/boms"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Delete, "west", $"{Route}/{id}")).StatusCode);
        Assert.Equal(404, await admin.StatusAsync("west", $"{Route}/{id}"));
    }

    [Fact]
    public async Task Only_the_uploader_and_an_administrator_delete_and_the_findings_go_too()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var ops = await fx.SignInAsync("demo:ops");
        var admin = await fx.SignInAsync("demo:admin");
        var (mine, other) = (Id(await UploadedAsync(ana)), Id(await UploadedAsync(ana)));
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Delete, "west", $"{Route}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:audit.west")).SendAsync(HttpMethod.Delete, "west", $"{Route}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ana.SendAsync(HttpMethod.Delete, "west", $"{Route}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Delete, "west", $"{Route}/{other}")).StatusCode);
        Assert.Equal(404, await ana.StatusAsync("west", $"{Route}/{mine}"));

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var west = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(west, "test", "system");
        var gone = new[] { Guid.Parse(mine), Guid.Parse(other) };
        Assert.Equal(0, await db.CodeScanFindings.CountAsync(f => gone.Contains(f.CodeScanId)));
    }

    [Fact]
    public async Task The_audit_trail_says_who_and_how_many_and_holds_no_code()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Id(await UploadedAsync(ana, "Audited review"));
        await ana.SendAsync(HttpMethod.Delete, "west", $"{Route}/{id}");
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.ResourceKind == "codeScan" && e.ResourceId == id).OrderBy(e => e.At).ToListAsync();
        Assert.Equal(["codeScan.uploaded", "codeScan.deleted"], events.Select(e => e.Action));
        foreach (var e in events)
        {
            Assert.Equal("demo:ana.west", e.Actor);
            using var details = JsonDocument.Parse(e.DetailsJson!);
            Assert.Equal(e.Action == "codeScan.uploaded" ? ["filesRead", "filesSkipped", "findings", "name", "source"] : ["filesRead", "filesSkipped", "findings", "name"], details.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(("Audited review", 5), (details.RootElement.GetProperty("name").GetString(), details.RootElement.GetProperty("findings").GetInt32()));
        }
    }

    [Fact]
    public async Task A_bad_upload_is_refused_with_a_plain_reason()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task RefusedAsync(Task<HttpResponseMessage> sent, string code)
        {
            var response = await sent;
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        await RefusedAsync(UploadAsync(ana, bytes: Encoding.UTF8.GetBytes("not a zip")), "not_a_zip");
        await RefusedAsync(UploadAsync(ana, name: " "), "invalid_name");
        await RefusedAsync(UploadAsync(ana, systemId: Guid.NewGuid().ToString()), "unknown_system");
        var form = new MultipartFormDataContent { { new StringContent("x"), "name" }, { new ByteArrayContent(Code()), "file", "x.zip" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", Route, form, csrf: false)).StatusCode);
    }

    [Fact]
    public async Task An_upload_over_the_limit_is_refused_by_size()
    {
        var limit = fx.Options.CodeScan.MaxUploadBytes;
        var response = await UploadAsync(await fx.SignInAsync("demo:ana.west"), bytes: new byte[limit + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("50 MB", await response.Content.ReadAsStringAsync());
    }
}
