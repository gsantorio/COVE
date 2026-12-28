using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Connectors.IdentityFiles;
using Cove.Data;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Sign-in and domain files, from the upload to every page that shows them.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class IdentityFileTests(CoveFixture fx) : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;
    /// <summary>The tests share one database, and others count what Payroll has. So what was added about it goes again.</summary>
    public Task DisposeAsync() => InWestAsync(db => db.EvidenceFacts.Where(f => f.FactKind == FactKinds.IdentitySignatures && f.RetiredAt == null).ExecuteUpdateAsync(u => u.SetProperty(f => f.RetiredAt, DateTimeOffset.UtcNow)));

    private const string Route = "/api/v1/identity-signatures";

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static List<JsonElement> Items(JsonElement page, string name = "items") => [.. page.GetProperty(name).EnumerateArray()];
    private async Task<T> InWestAsync<T>(Func<CoveDbContext, Task<T>> read)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var id = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "test", "system");
        return await read(db);
    }
    private Task<Guid> PayrollAsync() => InWestAsync(db => db.Services.Where(s => s.Name == "Payroll" && s.RetiredAt == null).Select(s => s.Id).SingleAsync());
    private byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures", "identity", name));

    private async Task<string> ConnectAsync(CoveClient admin, string site)
    {
        var code = "identity-" + Guid.NewGuid().ToString("N")[..8];
        var created = await admin.SendAsync(HttpMethod.Post, site, "/api/v1/connectors", JsonContent.Create(new { code, name = code, adapterKind = IdentityFileAdapter.Kind }));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return code;
    }

    private static async Task<JsonElement> SendAsync(CoveClient client, string site, string code, byte[] file, string savedAt, string? system = null, string? provider = null, string expect = "succeeded")
    {
        var options = new Dictionary<string, string> { ["savedAt"] = savedAt };
        if (system is not null) options["system"] = system;
        if (provider is not null) options["provider"] = provider;
        var form = new MultipartFormDataContent { { new StringContent(JsonSerializer.Serialize(new { sourceCode = code, options }), Encoding.UTF8, "application/json"), "manifest" }, { new ByteArrayContent(file), "file", "file.txt" } };
        async Task<string> Run(string path, HttpContent? content)
        {
            var response = await client.SendAsync(HttpMethod.Post, site, path, content);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            return Text(await response.Content.ReadFromJsonAsync<JsonElement>(), "id");
        }
        var id = await Run("/api/v1/imports/preview", form);
        var status = await client.WaitAsync(site, id);
        if (status == "previewed") status = await client.WaitAsync(site, id = await Run($"/api/v1/imports/{id}/commit", null));
        Assert.Equal(expect, status);
        return await client.GetAsync(site, "/api/v1/imports/" + id);
    }

    private static byte[] Configuration(string issuer, params string[] algorithms) => JsonSerializer.SerializeToUtf8Bytes(new { issuer, id_token_signing_alg_values_supported = algorithms });

    [Fact]
    public async Task A_file_about_a_system_shows_on_its_page_and_in_its_list_and_leaves_its_key_exchange_as_it_was()
    {
        var (admin, ops, ana) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"));
        var payroll = await PayrollAsync();
        const string Window = "from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z";
        (string Url, string Part)[] figures = [($"/api/v1/capability?{Window}", "endpoints"), ($"/api/v1/services/{payroll}?{Window}", "segments"), ($"/api/v1/crypto-uses?{Window}&function=keyEstablishment", "items")];
        async Task<string[]> Figures()
        {
            var all = new List<string>();
            foreach (var (url, part) in figures) all.Add((await ana.GetAsync("west", url)).GetProperty(part).GetRawText());
            Assert.All(all, a => Assert.NotEqual("[]", a));
            return [.. all];
        }
        var before = await Figures();

        // A list shows the same algorithm of two files about a system once, so this one names two that no other test does.
        var issuer = $"https://{Guid.NewGuid():N}.example.test";
        await SendAsync(ops, "west", await ConnectAsync(admin, "west"), Configuration(issuer, "PS512", "ML-DSA-87"), "2026-12-01T00:00:00Z", system: "Payroll");
        Assert.Equal(before, await Figures());

        var source = Items(await ana.GetAsync("west", $"{Route}?serviceId={payroll}")).Single(i => Text(i, "name") == issuer);
        Assert.Equal(("Payroll", "declared", "openIdConfiguration"), (Text(source.GetProperty("system"), "name"), Text(source, "evidenceState"), Text(source, "origin")));
        Assert.Equal([("PS512", "classical"), ("ML-DSA-87", "postQuantum")], Items(source, "uses").Select(u => (Text(u, "name"), Text(u, "classification"))));

        var uses = Items(await ana.GetAsync("west", "/api/v1/crypto-uses?function=identitySignature")).Where(u => Text(u, "subject") == issuer).ToList();
        Assert.Equal(["ML-DSA-87", "PS512"], uses.Select(u => Text(u, "algorithm")).Order(StringComparer.Ordinal));
        Assert.All(uses, u => Assert.Equal(("declared", "identity"), (Text(u, "evidenceState"), Text(u, "subjectKind"))));

        var list = await ana.GetAsync("west", $"/api/v1/cboms/system/{payroll}");
        Assert.Contains("identity", Items(list.GetProperty("summary"), "origins").Select(o => o.GetString()));
        Assert.Equal(2, Items(list, "assets").Count(a => Text(a, "origin") == "identity" && Text(a, "where") == issuer && Text(a, "evidenceState") == "declared"));
        // Owner statements are a list of their own.
        Assert.DoesNotContain(issuer, (await ana.GetAsync("west", "/api/v1/facts")).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_newer_file_replaces_the_older_one_and_an_older_file_replaces_nothing()
    {
        var (admin, ops, ana) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"));
        var code = await ConnectAsync(admin, "west");
        var issuer = $"https://{Guid.NewGuid():N}.example.test";
        async Task<string[]> Now() => [.. Items(Items(await ana.GetAsync("west", Route)).Single(i => Text(i, "name") == issuer), "uses").Select(u => Text(u, "name"))];
        await SendAsync(ops, "west", code, Configuration(issuer, "RS256"), "2026-12-01T00:00:00Z");
        await SendAsync(ops, "west", code, Configuration(issuer, "ES256"), "2026-12-05T00:00:00Z");
        Assert.Equal(["ES256"], await Now());
        await SendAsync(ops, "west", code, Configuration(issuer, "PS256"), "2026-12-03T00:00:00Z");
        Assert.Equal(["ES256"], await Now());
    }

    [Fact]
    public async Task A_system_that_does_not_exist_is_said_and_a_certificate_joins_the_others()
    {
        var (admin, ops, ana) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"));
        await SendAsync(ops, "west", await ConnectAsync(admin, "west"), Fixture("saml-metadata.xml"), "2026-12-01T00:00:00Z", system: "No such system");
        var source = Items(await ana.GetAsync("west", Route)).Single(i => Text(i, "name") == "https://login.example.test/saml");
        Assert.Equal(JsonValueKind.Null, source.GetProperty("system").ValueKind);
        Assert.Contains("name", Text(source, "unresolvedReason"), StringComparison.Ordinal);
        var sha = Items(source, "uses").Select(u => u.GetProperty("certificateSha256").GetString()).Single(s => s is not null)!;
        Assert.Contains(sha, (await ana.GetAsync("west", "/api/v1/certificates")).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_set_with_a_private_part_leaves_nothing_behind()
    {
        var (admin, ops) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"));
        var file = Encoding.UTF8.GetBytes("""{"keys":[{"kty":"EC","crv":"P-256","kid":"planted-id"},{"kty":"EC","d":"planted-secret"}]}""");
        var run = await SendAsync(ops, "west", await ConnectAsync(admin, "west"), file, "2026-12-01T00:00:00Z", provider: "https://planted.example.test", expect: "failed");
        Assert.DoesNotContain("planted-secret", run.GetRawText(), StringComparison.Ordinal);
        Assert.False(await InWestAsync(db => db.EvidenceFacts.AnyAsync(f => f.AttributesJson.Contains("planted-id") || f.AttributesJson.Contains("planted-secret"))));
    }

    [Fact]
    public async Task It_needs_the_permission_and_never_crosses_a_site()
    {
        var (admin, ops) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"));
        var issuer = $"https://{Guid.NewGuid():N}.example.test";
        await SendAsync(ops, "west", await ConnectAsync(admin, "west"), Configuration(issuer, "RS256"), "2026-12-01T00:00:00Z", system: "Payroll");
        var payroll = await PayrollAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.AnonymousClient().SendAsync(HttpMethod.Get, "west", Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:exec.west")).SendAsync(HttpMethod.Get, "west", Route)).StatusCode);
        // The operator works in both sites and reads imports, not details. Whoever reads details in the east gets nothing of the west.
        var east = await fx.SignInAsync("demo:eli.east");
        foreach (var url in (string[])[Route, $"{Route}?serviceId={payroll}", "/api/v1/crypto-uses?function=identitySignature"])
            Assert.DoesNotContain(issuer, (await east.GetAsync("east", url)).GetRawText(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await east.SendAsync(HttpMethod.Get, "west", Route)).StatusCode);
    }
}
