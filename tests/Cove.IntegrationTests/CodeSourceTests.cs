using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Api.CodeReviews;
using Cove.Api.Endpoints;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>Code hosts, the fetch from one, and the keys with which a pipeline sends code, against the real database. The code host is a stand-in.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CodeSourceTests : IAsyncLifetime
{
    private const string Hosts = "/api/v1/code-hosts", Keys = "/api/v1/code-upload-keys", Fetch = "/api/v1/code-scans/from-repository", Pipeline = "/pipeline/code-scans";
    private const string Token = "made-up-token-ending-in-wxyz";
    private const string Rsa = "Cipher.getInstance(\"RSA/ECB/PKCS1Padding\");\n";
    private readonly CoveFixture _fx;
    private readonly StandInCodeHost _outside = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CodeSourceTests(CoveFixture fx)
    {
        _fx = fx;
        _factory = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IOutgoingHttp>(_outside)));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<CoveClient> SignInAsync(string user)
    {
        var client = new CoveClient(_fx, _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));
        await client.SignInAsync(user);
        return client;
    }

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

    /// <summary>A name no other test uses: they share one database.</summary>
    private static string Name(string start = "Example") => start + " " + Guid.NewGuid().ToString("N");

    private static async Task<(JsonElement Body, string Text)> ExpectAsync(int status, Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == (int)response.StatusCode, $"{(int)response.StatusCode} {text}");
        return (text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text), text);
    }

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static List<JsonElement> Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private static async Task<JsonElement> AddHostAsync(CoveClient admin, string name, string site = "west", string kind = "github", string baseUrl = "https://github.com", string? token = Token) =>
        (await ExpectAsync(201, admin.SendAsync(HttpMethod.Post, site, Hosts, JsonContent.Create(new { name, kind, baseUrl, token })))).Body;

    private async Task<T> InSiteAsync<T>(string code, Func<CoveDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var id = await db.Sites.Where(s => s.Code == code).Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "test", "system");
        return await work(db);
    }

    private Task<List<string>> AuditOfAsync(string id) => InSiteAsync("west", db => db.AuditEvents.Where(e => e.ResourceId == id).OrderBy(e => e.At).Select(e => e.Action + " " + e.Actor + " " + e.DetailsJson).ToListAsync());

    [Fact]
    public async Task A_token_is_kept_encrypted_never_returned_and_never_audited()
    {
        var admin = await SignInAsync("demo:admin");
        var ops = await SignInAsync("demo:ops");
        var name = Name("GitHub");
        var made = await AddHostAsync(admin, name);
        var id = Guid.Parse(Text(made, "id"));
        Assert.Equal((name, "github", "https://github.com", true, "wxyz"), (Text(made, "name"), Text(made, "kind"), Text(made, "baseUrl"), made.GetProperty("tokenSet").GetBoolean(), Text(made, "tokenEnding")));
        var answers = made.GetRawText();

        async Task<JsonElement> ListedAsync(CoveClient who)
        {
            var page = await who.GetAsync("west", Hosts);
            answers += page.GetRawText();
            return Items(page).Single(h => Text(h, "id") == id.ToString());
        }
        Assert.Equal("wxyz", Text(await ListedAsync(admin), "tokenEnding"));
        var seen = await ListedAsync(ops);
        Assert.Equal((true, JsonValueKind.Null), (seen.GetProperty("tokenSet").GetBoolean(), seen.GetProperty("tokenEnding").ValueKind));

        Task<HttpResponseMessage> Put(object body) => admin.SendAsync(HttpMethod.Put, "west", $"{Hosts}/{id}", JsonContent.Create(body));
        Task<CodeHost> Row() => InSiteAsync("west", db => db.CodeHosts.AsNoTracking().SingleAsync(h => h.Id == id));
        var stored = (await Row()).TokenProtected!;
        Assert.DoesNotContain(Token, stored, StringComparison.Ordinal);

        // Left out, the token stays; for a new address it has to be given again.
        var renamed = name + " 2";
        answers += (await ExpectAsync(200, Put(new { name = renamed, kind = "github", baseUrl = "https://github.com/" }))).Text;
        Assert.Equal(stored, (await Row()).TokenProtected);
        var moved = await ExpectAsync(422, Put(new { name = renamed, kind = "github", baseUrl = "https://github.example.test" }));
        Assert.Equal("token_needed", Text(moved.Body, "code"));
        Assert.Equal(("https://github.com", stored), ((await Row()).BaseUrl, (await Row()).TokenProtected));
        answers += moved.Text + (await ExpectAsync(200, Put(new { name = renamed, kind = "github", baseUrl = "https://github.example.test", token = Token }))).Text;

        // A paste gone wrong is refused without being repeated.
        foreach (var (body, code) in new (object, string)[]
        {
            (new { name, kind = "github", baseUrl = "https://github.com", token = "two words " + Token }, "invalid_token"),
            (new { name, kind = "github", baseUrl = $"https://someone:{Token}@github.com" }, "invalid_address"),
            (new { name, kind = "github", baseUrl = "https://[2001:db8::1]:8443", token = Token }, "invalid_address"),
            (new { name, kind = Token, baseUrl = "https://github.com" }, "invalid_kind"),
            (new { name = " ", kind = "github", baseUrl = "https://github.com", token = Token }, "invalid_name"),
        })
        {
            var refused = await ExpectAsync(422, admin.SendAsync(HttpMethod.Post, "west", Hosts, JsonContent.Create(body)));
            Assert.Equal(code, Text(refused.Body, "code"));
            answers += refused.Text;
        }
        Assert.Equal("name_taken", Text((await ExpectAsync(409, admin.SendAsync(HttpMethod.Post, "west", Hosts, JsonContent.Create(new { name = renamed.ToUpperInvariant(), kind = "github", baseUrl = "https://github.com" })))).Body, "code"));

        Assert.False((await ExpectAsync(200, Put(new { name = renamed, kind = "github", baseUrl = "https://github.example.test", token = "" }))).Body.GetProperty("tokenSet").GetBoolean());
        await ExpectAsync(200, Put(new { name = renamed, kind = "github", baseUrl = "https://github.example.test", token = Token }));
        await ExpectAsync(204, admin.SendAsync(HttpMethod.Delete, "west", $"{Hosts}/{id}"));
        var removed = await Row();
        Assert.Equal((true, null, null), (removed.RemovedAt is not null, removed.TokenProtected, removed.TokenEnding));
        Assert.DoesNotContain(Items(await admin.GetAsync("west", Hosts)), h => Text(h, "id") == id.ToString());
        await ExpectAsync(404, admin.SendAsync(HttpMethod.Delete, "west", $"{Hosts}/{id}"));
        await AddHostAsync(admin, renamed, token: null); // its name is free again

        Assert.DoesNotContain(Token, answers, StringComparison.Ordinal);
        var audit = await AuditOfAsync(id.ToString());
        Assert.Equal(["codeHost.created set", "codeHost.updated kept", "codeHost.updated set", "codeHost.updated removed", "codeHost.updated set", "codeHost.removed removed"],
            audit.Select(a => a.Split(' ')[0] + " " + Text(JsonSerializer.Deserialize<JsonElement>(a[a.IndexOf('{')..]), "token")));
        Assert.False(await InSiteAsync("west", db => db.AuditEvents.AnyAsync(e => e.DetailsJson!.Contains(Token) || e.DetailsJson!.Contains("wxyz"))));
        Assert.Empty(_outside.Seen);
    }

    [Fact]
    public async Task Another_site_cannot_see_or_use_a_code_host_or_a_key()
    {
        var admin = await SignInAsync("demo:admin");
        var ops = await SignInAsync("demo:ops");
        var host = Text(await AddHostAsync(admin, Name("GitHub")), "id");
        var key = Text((await ExpectAsync(201, ops.SendAsync(HttpMethod.Post, "west", Keys, JsonContent.Create(new { name = Name() })))).Body.GetProperty("item"), "id");
        Assert.DoesNotContain(host, (await admin.GetAsync("east", Hosts)).GetRawText());
        Assert.DoesNotContain(key, (await admin.GetAsync("east", Keys)).GetRawText());
        await ExpectAsync(404, admin.SendAsync(HttpMethod.Put, "east", $"{Hosts}/{host}", JsonContent.Create(new { name = "Taken over", kind = "github", baseUrl = "https://github.example.test", token = "" })));
        await ExpectAsync(404, admin.SendAsync(HttpMethod.Post, "east", $"{Hosts}/{host}/test"));
        await ExpectAsync(404, admin.SendAsync(HttpMethod.Delete, "east", $"{Hosts}/{host}"));
        Assert.Equal("unknown_code_host", Text((await ExpectAsync(404, ops.SendAsync(HttpMethod.Post, "east", Fetch, JsonContent.Create(new { codeHostId = host, repository = "example/payroll" })))).Body, "code"));
        await ExpectAsync(404, admin.SendAsync(HttpMethod.Post, "east", $"{Keys}/{key}/revoke"));
        Assert.Equal(JsonValueKind.Null, Items(await ops.GetAsync("west", Keys)).Single(k => Text(k, "id") == key).GetProperty("revokedAt").ValueKind);
        Assert.Empty(_outside.Seen);
    }

    [Fact]
    public async Task A_repository_is_fetched_reviewed_and_linked_to_its_commit()
    {
        var admin = await SignInAsync("demo:admin");
        var ana = await SignInAsync("demo:ana.west");
        var hostName = Name("GitHub");
        var host = Text(await AddHostAsync(admin, hostName), "id");
        // A short commit of digits only: COVE fetched it, so it is one.
        var archive = Zip(("example-payroll-1234567/src/pay.java", "\n" + Rsa), ("example-payroll-1234567/b.java", ""));
        Task<HttpResponseMessage> Ask(object body) => ana.SendAsync(HttpMethod.Post, "west", Fetch, JsonContent.Create(body));
        const string Full = "0123456789abcdef0123456789abcdef01234567";

        foreach (var (reference, linked) in new[] { ((string?)null, "1234567"), ("main", "1234567"), (Full, Full) })
        {
            _outside.Answers(StandInCodeHost.To("https://codeload.github.com/example/payroll/legacy.zip/main"), StandInCodeHost.Zip(archive));
            var scan = (await ExpectAsync(201, Ask(new { codeHostId = host, repository = "example/payroll", @ref = reference }))).Body;
            var repository = scan.GetProperty("repository");
            Assert.Equal(("payroll", "payroll.zip", "repository", "https://github.com/example/payroll", "github", linked),
                (Text(scan, "name"), Text(scan, "fileName"), Text(scan, "source"), Text(repository, "url"), Text(repository, "kind"), Text(repository, "ref")));
            var finding = Assert.Single(Items(await ana.GetAsync("west", $"/api/v1/code-scans/{Text(scan, "id")}/findings")));
            Assert.Equal($"https://github.com/example/payroll/blob/{linked}/src/pay.java#L2", Text(finding, "link"));
            var entry = Assert.Single(await AuditOfAsync(Text(scan, "id")));
            Assert.StartsWith("codeScan.uploaded demo:ana.west ", entry);
            var details = JsonSerializer.Deserialize<JsonElement>(entry[entry.IndexOf('{')..]);
            Assert.Equal((hostName, "example/payroll", "repository"), (Text(details, "codeHost"), Text(details, "repository"), Text(details, "source")));
            Assert.DoesNotContain(Token, entry);
        }
        Assert.Equal("Bearer " + Token, _outside.Seen[0].Headers.Authorization!.ToString());
        Assert.Null(_outside.Seen[1].Headers.Authorization);

        // Nothing is called for a request that is wrong already.
        _outside.Seen.Clear();
        foreach (var (body, code) in new (object, string)[]
        {
            (new { codeHostId = host, repository = "example" }, "invalid_repository"),
            (new { codeHostId = host, repository = "example/../payroll" }, "invalid_repository"),
            (new { codeHostId = host, repository = "example/payroll.git.git" }, "invalid_repository"),
            (new { codeHostId = host }, "invalid_repository"),
            (new { codeHostId = host, repository = "example/payroll", @ref = "../main" }, "invalid_repository"),
            (new { codeHostId = host, repository = "example/payroll", name = new string('n', 201) }, "invalid_name"),
            (new { codeHostId = host, repository = "example/payroll", systemId = Guid.NewGuid() }, "unknown_system"),
        })
            Assert.Equal(code, Text((await ExpectAsync(422, Ask(body))).Body, "code"));
        Assert.Empty(_outside.Seen);
        Assert.Single(await AuditOfAsync(host)); // only that the host was added

        // What goes wrong outside is told in COVE's own words.
        var wanted = new { codeHostId = host, repository = "example/payroll", name = Name() };
        async Task FailsAsync(int status, string code, HttpResponseMessage answer)
        {
            _outside.Answers(answer);
            var failed = await ExpectAsync(status, Ask(wanted));
            Assert.Equal(code, Text(failed.Body, "code"));
            foreach (var secret in new[] { StandInCodeHost.Said, Token, "evil" }) Assert.DoesNotContain(secret, failed.Text, StringComparison.Ordinal);
        }
        await FailsAsync(502, "code_host_refused", StandInCodeHost.Status(HttpStatusCode.Unauthorized));
        await FailsAsync(502, "code_host_refused", StandInCodeHost.Status(HttpStatusCode.NotFound));
        await FailsAsync(502, "code_host_unreachable", StandInCodeHost.Status(HttpStatusCode.BadGateway));
        await FailsAsync(502, "code_host_redirect_refused", StandInCodeHost.To("https://evil.example.test/a.zip"));
        var large = StandInCodeHost.Zip(archive);
        large.Content.Headers.ContentLength = _fx.Options.CodeScan.MaxUploadBytes + 1;
        await FailsAsync(413, "payload_too_large", large);
        await FailsAsync(422, "not_a_zip", StandInCodeHost.Zip("PK, but no zip"u8.ToArray()));
        Assert.DoesNotContain(wanted.name, (await ana.GetAsync("west", "/api/v1/code-scans")).GetRawText());

        using (CodeReviewIntake.Begin("demo:ana.west"))
            Assert.Equal("code_scan_busy", Text((await ExpectAsync(429, Ask(wanted))).Body, "code"));

        // Each time COVE asked the host in vain is recorded, in the name of the person, and holds nothing the host said.
        var refused = (await AuditOfAsync(host)).Skip(1).ToList();
        Assert.All(refused, a => Assert.StartsWith("codeScan.fetch_refused demo:ana.west ", a));
        Assert.Equal(["code_host_refused", "code_host_refused", "code_host_unreachable", "code_host_redirect_refused", "payload_too_large", "not_a_zip"], refused.Select(a =>
        {
            var details = JsonSerializer.Deserialize<JsonElement>(a[a.IndexOf('{')..]);
            Assert.Equal((hostName, "example/payroll", 3), (Text(details, "name"), Text(details, "repository"), details.EnumerateObject().Count()));
            return Text(details, "problem");
        }));
        Assert.DoesNotContain(Token, string.Concat(refused));
        Assert.DoesNotContain(StandInCodeHost.Said, string.Concat(refused));

        // The auditor sees who fetched what from where.
        var shown = Items(await (await SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?limit=200")).First(e => Text(e, "action") == "codeScan.uploaded" && e.GetRawText().Contains(hostName, StringComparison.Ordinal));
        Assert.Contains("example/payroll", shown.GetProperty("details").GetRawText());
        var failed = Items(await (await SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?limit=200&kind=sources")).First(e => Text(e, "action") == "codeScan.fetch_refused" && e.GetProperty("resourceId").GetString() == host);
        Assert.Equal([("name", hostName), ("problem", "not_a_zip"), ("repository", "example/payroll")], failed.GetProperty("details").EnumerateArray().Select(d => (Text(d, "name"), Text(d, "value"))).Order());
    }

    [Fact]
    public async Task A_fetch_that_the_person_gave_up_on_is_recorded()
    {
        var host = Text(await AddHostAsync(await SignInAsync("demo:admin"), Name("GitHub")), "id");
        using var http = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var ana = new CoveClient(_fx, http);
        await ana.SignInAsync("demo:ana.west");
        var asked = new TaskCompletionSource();
        _outside.Answer = async (_, ct) =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Never reached.");
        };
        var sending = ana.SendAsync(HttpMethod.Post, "west", Fetch, JsonContent.Create(new { codeHostId = host, repository = "example/payroll" }));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        http.CancelPendingRequests();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        List<string> audit = [];
        for (var i = 0; i < 100 && audit.Count < 2; i++)
        {
            await Task.Delay(100);
            audit = await AuditOfAsync(host);
        }
        Assert.StartsWith("codeScan.fetch_refused demo:ana.west ", audit[1]);
        Assert.Contains("canceled", audit[1]);
    }

    /// <summary>Holds the row, so that both requests have read it before either can write, and lets them go at once.</summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> AtOnceAsync(string id, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        await using var holder = new NpgsqlConnection(_fx.AdminConnectionString);
        await holder.OpenAsync();
        await using var held = await holder.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM \"CodeHosts\" WHERE \"Id\" = $1 FOR UPDATE", holder, held) { Parameters = { new() { Value = Guid.Parse(id) } } })
            Assert.NotNull(await hold.ExecuteScalarAsync());
        async Task WaitingAsync(int count)
        {
            await using var ask = new NpgsqlCommand("SELECT count(DISTINCT pid) FROM pg_locks WHERE NOT granted AND locktype IN ('tuple', 'transactionid')", holder, held);
            for (var tries = 0; (long)(await ask.ExecuteScalarAsync())! < count; tries++)
            {
                Assert.True(tries < 400, "The requests did not reach the row.");
                await Task.Delay(50);
            }
        }
        var one = first();
        await WaitingAsync(1);
        var two = second();
        await WaitingAsync(2);
        await held.RollbackAsync();
        return (await one, await two);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_two_changes_at_once_one_gets_a_conflict_and_a_token_stays_with_its_address(bool addressFirst)
    {
        var admin = await SignInAsync("demo:admin");
        var name = Name("GitHub");
        var id = Text(await AddHostAsync(admin, name, baseUrl: "https://one.example.test"), "id");
        Task<HttpResponseMessage> Put(object body) => admin.SendAsync(HttpMethod.Put, "west", $"{Hosts}/{id}", JsonContent.Create(body));
        Task<HttpResponseMessage> Address() => Put(new { name, kind = "github", baseUrl = "https://two.example.test", token = "" });
        Task<HttpResponseMessage> NewToken() => Put(new { name, kind = "github", baseUrl = "https://one.example.test", token = "made-up-token-ending-in-1111" });
        var (first, second) = await AtOnceAsync(id, addressFirst ? Address : NewToken, addressFirst ? NewToken : Address);
        Assert.Equal([200, 409], new[] { (int)first.StatusCode, (int)second.StatusCode }.Order());
        Assert.Contains("stale_version", await (first.IsSuccessStatusCode ? second : first).Content.ReadAsStringAsync());
        var row = await InSiteAsync("west", db => db.CodeHosts.AsNoTracking().SingleAsync(h => h.Id == Guid.Parse(id)));
        Assert.Equal(first.IsSuccessStatusCode == addressFirst ? ("https://two.example.test", null) : ("https://one.example.test", (string?)"1111"), (row.BaseUrl, row.TokenEnding));
        Assert.Equal(row.TokenEnding is null, row.TokenProtected is null);
        // The one that lost is not in the audit trail.
        Assert.Equal(["codeHost.created", "codeHost.updated"], (await AuditOfAsync(id)).Select(a => a.Split(' ')[0]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_removed_code_host_never_gets_a_token(bool removeFirst)
    {
        var admin = await SignInAsync("demo:admin");
        var name = Name("GitHub");
        var id = Text(await AddHostAsync(admin, name, token: null), "id");
        Task<HttpResponseMessage> Remove() => admin.SendAsync(HttpMethod.Delete, "west", $"{Hosts}/{id}");
        Task<HttpResponseMessage> Give() => admin.SendAsync(HttpMethod.Put, "west", $"{Hosts}/{id}", JsonContent.Create(new { name, kind = "github", baseUrl = "https://github.com", token = Token }));
        var (first, second) = await AtOnceAsync(id, removeFirst ? Remove : Give, removeFirst ? Give : Remove);
        Assert.Single(new[] { first, second }, r => (int)r.StatusCode == 409);
        var row = await InSiteAsync("west", db => db.CodeHosts.AsNoTracking().SingleAsync(h => h.Id == Guid.Parse(id)));
        Assert.Equal(first.IsSuccessStatusCode == removeFirst, row.RemovedAt is not null);
        Assert.Equal(row.RemovedAt is null, row.TokenProtected is not null);
    }

    [Fact]
    public async Task While_every_place_in_memory_is_taken_nothing_is_fetched_or_received()
    {
        var ana = await SignInAsync("demo:ana.west");
        var host = Text(await AddHostAsync(await SignInAsync("demo:admin"), Name("GitHub")), "id");
        var (key, _) = await MakeKeyAsync(await SignInAsync("demo:ops"), Name());
        var places = Enumerable.Range(0, CodeReviewIntake.MostInMemory).Select(_ => CodeReviewIntake.Enter()).ToList();
        try
        {
            Assert.DoesNotContain(null, places);
            foreach (var refused in new[] { await ana.SendAsync(HttpMethod.Post, "west", Fetch, JsonContent.Create(new { codeHostId = host, repository = "example/payroll" })), await SendAsync(key, Zip(("a.java", Rsa))) })
            {
                Assert.Equal((429, "60"), ((int)refused.StatusCode, refused.Headers.RetryAfter?.ToString()));
                Assert.Contains("code_scan_busy", await refused.Content.ReadAsStringAsync());
            }
            Assert.Empty(_outside.Seen);
        }
        finally { places.ForEach(p => p?.Dispose()); }
        await ExpectAsync(201, SendAsync(key, Zip(("a.java", Rsa))));
    }

    [Fact]
    public async Task A_person_fetches_twenty_times_a_minute()
    {
        var ana = await SignInAsync("demo:ana.west");
        var host = Text(await AddHostAsync(await SignInAsync("demo:admin"), Name("GitHub")), "id");
        Task<HttpResponseMessage> Ask(CoveClient who) => who.SendAsync(HttpMethod.Post, "west", Fetch, JsonContent.Create(new { codeHostId = host, repository = "example/payroll" }));
        _outside.Answer = (_, _) => Task.FromResult(StandInCodeHost.Status(HttpStatusCode.NotFound));
        for (var i = 0; i < CodeHostEndpoints.FetchesPerMinute; i++) await ExpectAsync(502, Ask(ana));
        var refused = await Ask(ana);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Contains("rate_limited", await refused.Content.ReadAsStringAsync());
        Assert.Equal(20, _outside.Seen.Count);
        // Someone else has their own, and the rest of COVE goes on.
        await ExpectAsync(502, Ask(await SignInAsync("demo:ops")));
        await ana.GetAsync("west", "/api/v1/code-scans");
    }

    [Fact]
    public async Task A_test_says_in_plain_words_whether_the_host_took_the_token()
    {
        var ops = await SignInAsync("demo:ops");
        var host = Text(await AddHostAsync(await SignInAsync("demo:admin"), Name("GitLab"), kind: "gitlab", baseUrl: "https://gitlab.example.test"), "id");
        async Task<(bool Ok, string Text)> TestedAsync(HttpStatusCode status)
        {
            _outside.Answers(StandInCodeHost.Status(status));
            var (body, text) = await ExpectAsync(200, ops.SendAsync(HttpMethod.Post, "west", $"{Hosts}/{host}/test"));
            Assert.DoesNotContain(Token, text);
            Assert.DoesNotContain(StandInCodeHost.Said, text);
            return (body.GetProperty("ok").GetBoolean(), Text(body, "message"));
        }
        Assert.True((await TestedAsync(HttpStatusCode.OK)).Ok);
        var refused = await TestedAsync(HttpStatusCode.Unauthorized);
        Assert.False(refused.Ok);
        Assert.Contains("refused the token", refused.Text);
        Assert.Equal(Token, _outside.Seen[0].Headers.GetValues("PRIVATE-TOKEN").Single());
        var audit = await AuditOfAsync(host);
        Assert.Equal(3, audit.Count);
        Assert.All(audit.Skip(1), a => Assert.StartsWith("codeHost.tested demo:ops ", a));
        Assert.DoesNotContain(Token, string.Concat(audit));
    }

    private async Task<HttpResponseMessage> SendAsync(string? key, byte[]? zip, (string Name, string Value)[]? parts = null, string? site = null, string scheme = "Bearer")
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in parts ?? []) form.Add(new StringContent(value), name);
        if (zip is not null) form.Add(new ByteArrayContent(zip), "file", "source.zip");
        else form.Add(new StringContent("x"), "other");
        var request = new HttpRequestMessage(HttpMethod.Post, Pipeline) { Content = form };
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", $"{scheme} {key}");
        if (site is not null) request.Headers.Add("X-Cove-Site", site);
        request.Headers.Add("X-Correlation-ID", "the-same"); // so that two equal answers are equal to the letter
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        return await client.SendAsync(request);
    }

    private static async Task<(string Key, Guid Id)> MakeKeyAsync(CoveClient who, string name, string site = "west", string? repository = null, Guid? systemId = null)
    {
        var made = (await ExpectAsync(201, who.SendAsync(HttpMethod.Post, site, Keys, JsonContent.Create(new { name, repository, systemId })))).Body;
        return (Text(made, "key"), Guid.Parse(Text(made.GetProperty("item"), "id")));
    }

    [Fact]
    public async Task A_pipeline_sends_code_with_its_key_until_the_key_is_revoked()
    {
        var ops = await SignInAsync("demo:ops");
        var ana = await SignInAsync("demo:ana.west");
        var name = Name();
        var (key, id) = await MakeKeyAsync(ops, name, repository: "https://github.com/example/payroll.git");
        Assert.Matches($@"\Awest\.{id:N}\.[A-Za-z0-9_-]{{43}}\z", key);
        async Task<JsonElement> ListedAsync()
        {
            var page = await ops.GetAsync("west", Keys);
            Assert.DoesNotContain(key.Split('.')[2], page.GetRawText());
            return Items(page).Single(k => Text(k, "id") == id.ToString());
        }
        var fresh = await ListedAsync();
        Assert.Equal((name, "https://github.com/example/payroll", JsonValueKind.Null, JsonValueKind.Null), (Text(fresh, "name"), Text(fresh.GetProperty("repository"), "url"), fresh.GetProperty("lastUsedAt").ValueKind, fresh.GetProperty("revokedAt").ValueKind));
        var row = await InSiteAsync("west", db => db.CodeUploadKeys.AsNoTracking().SingleAsync(k => k.Id == id));
        Assert.Matches(@"\A[0-9a-f]{64}\z", row.KeyHash!);

        // Whatever the request says about a site, a name or a system: the key decides.
        var (sent, _) = await ExpectAsync(201, SendAsync(key, Zip(("a.java", Rsa), ("b.java", "")), [("ref", "release/7"), ("site", "east"), ("name", "Another name"), ("systemId", Guid.NewGuid().ToString()), ("repository", "https://github.com/evil/evil")], site: "east"));
        var review = Text(sent, "id");
        Assert.Equal((name, "/code/" + review, 1, JsonValueKind.Null, JsonValueKind.Null), (Text(sent, "name"), Text(sent, "url"), sent.GetProperty("counts").GetProperty("classical").GetInt32(), sent.GetProperty("cutReason").ValueKind, sent.GetProperty("change").ValueKind));
        Assert.Equal(["publicKey", "postQuantum", "notAtRisk"], sent.GetProperty("libraries").EnumerateObject().Select(p => p.Name));
        var summary = (await ana.GetAsync("west", "/api/v1/code-scans/" + review)).GetProperty("summary");
        Assert.Equal(("pipeline", "Pipeline key " + name, "release/7", JsonValueKind.Null), (Text(summary, "source"), Text(summary, "uploadedBy"), Text(summary.GetProperty("repository"), "ref"), summary.GetProperty("system").ValueKind));
        Assert.False(await InSiteAsync("east", db => db.CodeScans.AnyAsync(s => s.UploadedBy == $"codekey:{id:N}" || s.Name == name)));
        Assert.Equal($"codekey:{id:N}", await InSiteAsync("west", db => db.CodeScans.Where(s => s.Id == Guid.Parse(review)).Select(s => s.UploadedBy).SingleAsync()));
        Assert.Equal(JsonValueKind.String, (await ListedAsync()).GetProperty("lastUsedAt").ValueKind);

        var again = (await ExpectAsync(201, SendAsync(key, Zip(("c.java", Rsa + "KeyPairGenerator.getInstance(\"EC\");\n"))))).Body.GetProperty("change");
        Assert.False(again.GetProperty("inexact").GetBoolean());
        Assert.Equal((2, 1, 1), (again.GetProperty("new").GetInt32(), again.GetProperty("gone").GetInt32(), again.GetProperty("notQuantumSafe").GetInt32()));
        Assert.Equal((2, 0, 0), Groups(again));

        static (int, int, int) Groups(JsonElement change) => (change.GetProperty("newGroups").GetProperty("attention").GetInt32(), change.GetProperty("newGroups").GetProperty("quantumSafe").GetInt32(), change.GetProperty("newGroups").GetProperty("notAtRisk").GetInt32());

        // What is weak today is counted for a build too.
        Assert.Equal((0, 1), (sent.GetProperty("counts").GetProperty("weak").GetInt32(), (await ExpectAsync(201, SendAsync(key, Zip(("d.java", "MessageDigest.getInstance(\"MD5\");\n"))))).Body.GetProperty("counts").GetProperty("weak").GetInt32()));

        // Refused like any upload.
        Assert.Equal("missing_part", Text((await ExpectAsync(422, SendAsync(key, null))).Body, "code"));
        Assert.Equal("not_a_zip", Text((await ExpectAsync(422, SendAsync(key, "no zip"u8.ToArray()))).Body, "code"));
        Assert.Equal("invalid_repository", Text((await ExpectAsync(422, SendAsync(key, Zip(("a.java", Rsa)), [("ref", "../main")]))).Body, "code"));
        using (CodeReviewIntake.Begin($"codekey:{id:N}"))
        {
            var busy = await SendAsync(key, Zip(("a.java", Rsa)));
            Assert.Equal((429, "60"), ((int)busy.StatusCode, busy.Headers.RetryAfter?.ToString()));
        }

        await ExpectAsync(204, ops.SendAsync(HttpMethod.Post, "west", $"{Keys}/{id}/revoke"));
        await ExpectAsync(204, ops.SendAsync(HttpMethod.Post, "west", $"{Keys}/{id}/revoke"));
        Assert.Equal(JsonValueKind.String, (await ListedAsync()).GetProperty("revokedAt").ValueKind);
        var (_, revoked) = await ExpectAsync(401, SendAsync(key, Zip(("a.java", Rsa))));
        await ana.GetAsync("west", "/api/v1/code-scans/" + review); // its reviews stay

        // Every other key that does not open gets the same answer, to the letter.
        var (other, _) = await MakeKeyAsync(ops, Name());
        var east = "east" + other[other.IndexOf('.')..];
        foreach (var bad in new[] { null, "", "x", "..", "west.x.y", other[..^1] + (other[^1] == 'A' ? 'B' : 'A'), other + ".x", east, "nowhere" + other[4..], $"west.{Guid.NewGuid():N}.made-up", new string('a', 5000) })
            Assert.Equal(revoked, (await ExpectAsync(401, SendAsync(bad, Zip(("a.java", Rsa))))).Text);
        Assert.Equal(revoked, (await ExpectAsync(401, SendAsync(other, null, scheme: "Diver"))).Text);
        // It opens this route and nothing else.
        var api = new HttpRequestMessage(HttpMethod.Get, "/api/v1/code-scans");
        api.Headers.TryAddWithoutValidation("Authorization", "Bearer " + other);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(api)).StatusCode);

        var audit = await AuditOfAsync(id.ToString());
        Assert.Equal(["codeUploadKey.created", "codeUploadKey.revoked"], audit.Select(a => a.Split(' ')[0]));
        Assert.False(await InSiteAsync("west", db => db.AuditEvents.AnyAsync(e => e.DetailsJson!.Contains(key.Split('.', 3)[2]) || e.DetailsJson!.Contains(row.KeyHash!))));
        Assert.StartsWith($"codeScan.uploaded codekey:{id:N} ", Assert.Single(await AuditOfAsync(review)));
        var shown = Items(await (await SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?limit=200")).Single(e => e.GetProperty("resourceId").GetString() == review);
        Assert.Contains("Pipeline key " + name, shown.GetRawText());
    }

    [Fact]
    public async Task A_key_learns_a_change_only_against_a_review_of_its_own()
    {
        var ops = await SignInAsync("demo:ops");
        var name = Name();
        var (key, _) = await MakeKeyAsync(ops, name);
        var (other, _) = await MakeKeyAsync(ops, name);
        async Task<JsonValueKind> ChangeAsync(string with) => (await ExpectAsync(201, SendAsync(with, Zip(("a.java", Rsa))))).Body.GetProperty("change").ValueKind;
        // A person's review of the same project comes first.
        await ExpectAsync(201, ops.SendAsync(HttpMethod.Post, "west", "/api/v1/code-scans", new MultipartFormDataContent { { new StringContent(name), "name" }, { new ByteArrayContent(Zip(("b.java", Rsa))), "file", "b.zip" } }));
        Assert.Equal([JsonValueKind.Null, JsonValueKind.Object, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Object],
            [await ChangeAsync(key), await ChangeAsync(key), await ChangeAsync(other), await ChangeAsync(key), await ChangeAsync(key)]);
    }

    /// <summary>A form whose last part waits until it is told to go on.</summary>
    private sealed class Interrupted(byte[] body, Task goOn) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(body.AsMemory(0, body.Length / 2));
            await stream.FlushAsync();
            await goOn;
            await stream.WriteAsync(body.AsMemory(body.Length / 2));
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Fact]
    public async Task A_key_that_is_revoked_while_its_code_arrives_adds_nothing()
    {
        var ops = await SignInAsync("demo:ops");
        var name = Name();
        var (key, id) = await MakeKeyAsync(ops, name);
        var form = new MultipartFormDataContent { { new ByteArrayContent(Zip(("a.java", Rsa))), "file", "source.zip" } };
        var goOn = new TaskCompletionSource();
        var content = new Interrupted(await form.ReadAsByteArrayAsync(), goOn.Task);
        content.Headers.ContentType = form.Headers.ContentType;
        var request = new HttpRequestMessage(HttpMethod.Post, Pipeline) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        request.Headers.Add("X-Correlation-ID", "the-same");
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var sending = client.SendAsync(request);
        // The key was good when it was shown: COVE notes its use before it reads the body.
        for (var tries = 0; await InSiteAsync("west", db => db.CodeUploadKeys.AnyAsync(k => k.Id == id && k.LastUsedAt == null)); tries++)
        {
            Assert.True(tries < 400, "The key was not taken.");
            await Task.Delay(50);
        }
        Assert.False(sending.IsCompleted);
        await ExpectAsync(204, ops.SendAsync(HttpMethod.Post, "west", $"{Keys}/{id}/revoke"));
        goOn.SetResult();
        Assert.Equal((await ExpectAsync(401, SendAsync(key, Zip(("a.java", Rsa))))).Text, (await ExpectAsync(401, sending)).Text);
        Assert.False(await InSiteAsync("west", db => db.CodeScans.AnyAsync(s => s.Name == name)));
    }

    [Fact]
    public async Task A_key_sends_thirty_uploads_an_hour()
    {
        var ops = await SignInAsync("demo:ops");
        var (key, _) = await MakeKeyAsync(ops, Name());
        for (var i = 0; i < CodeUploadKeyEndpoints.UploadsPerHour; i++) await ExpectAsync(422, SendAsync(key, null));
        var refused = await SendAsync(key, Zip(("a.java", Rsa)));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1));
        Assert.Contains("rate_limited", await refused.Content.ReadAsStringAsync());
        // Another key has its own.
        await ExpectAsync(201, SendAsync((await MakeKeyAsync(ops, Name())).Key, Zip(("a.java", Rsa))));
    }

    [Fact]
    public async Task A_key_is_made_only_for_a_project_that_can_be()
    {
        var ops = await SignInAsync("demo:ops");
        foreach (var (body, code) in new (object, string)[]
        {
            (new { name = "" }, "invalid_name"),
            (new { name = new string('n', 201) }, "invalid_name"),
            (new { name = "x", systemId = Guid.NewGuid() }, "unknown_system"),
            (new { name = "x", repository = "http://github.com/example/payroll" }, "invalid_repository"),
        })
            Assert.Equal(code, Text((await ExpectAsync(422, ops.SendAsync(HttpMethod.Post, "west", Keys, JsonContent.Create(body)))).Body, "code"));

        // A ref means nothing without the repository.
        var (key, _) = await MakeKeyAsync(ops, Name());
        Assert.Equal("invalid_repository", Text((await ExpectAsync(422, SendAsync(key, Zip(("a.java", Rsa)), [("ref", "main")]))).Body, "code"));
    }

    [Fact]
    public async Task Before_setup_and_without_the_identity_provider_the_pipeline_route_answers_401()
    {
        var asked = 0;
        await using var made = await Installation.StartAsync(_fx, settingsProvider: true, toProviders: _ => new Unreachable(() => asked++));
        using var client = made.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://cove.example.test") });
        var answers = new List<string>();
        foreach (var authorization in new[] { null, "Bearer x", $"Bearer head-office.{Guid.NewGuid():N}.made-up" })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Pipeline) { Content = new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "x.zip" } } };
            request.Headers.Add("X-Correlation-ID", "the-same");
            if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            answers.Add((await ExpectAsync(401, client.SendAsync(request))).Text);
        }
        Assert.Single(answers.Distinct());
        Assert.Contains("unauthenticated", answers[0]);
        Assert.Equal(0, asked);
    }

    private sealed class Unreachable(Action asked) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            asked();
            throw new HttpRequestException("There is no network here.");
        }
    }
}
