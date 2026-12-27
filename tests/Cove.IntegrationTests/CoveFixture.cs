using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Domain.Configuration;
using Cove.Worker;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cove.IntegrationTests;

/// <summary>
/// Real PostgreSQL in a disposable container, the real API in-process and the real worker roles.
/// The application connects as the least-privilege login, so row-level security is exercised as deployed.
/// </summary>
public sealed class CoveFixture : IAsyncLifetime
{
    public const string Window = "from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z";
    private const string AppPassword = "It-App-Login-0nly-For-Tests!";
    private PostgreSqlContainer _sql = null!;
    private string _dir = null!;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public CoveOptions Options { get; private set; } = null!;
    public string RepoRoot { get; } = FindRepoRoot();
    public string AppConnectionString { get; private set; } = "";
    public string AdminConnectionString { get; private set; } = "";
    /// <summary>The same image, by digest, as compose.yaml.</summary>
    public const string PostgresImage = "postgres:18@sha256:5bf055c7e002b432aea71501b03b09c53097f68e4456a87529efb48637fae579";
    public const string OfflineInstance = "cove-it";
    /// <summary>Directory the API reads trusted offline package keys from. Tests write public keys here.</summary>
    public string OfflineTrustPath => Path.Combine(_dir, "offline-trust");
    public string ConnectionKeysPath => Path.Combine(_dir, "connection-keys");
    public string OfflineStagingPath => Path.Combine(_dir, "offline-staging");

    public async Task InitializeAsync()
    {
        _sql = new PostgreSqlBuilder(PostgresImage).WithDatabase("cove").WithUsername("postgres").Build();
        await _sql.StartAsync();

        _dir = Directory.CreateTempSubdirectory("cove-it-").FullName;
        File.WriteAllText(Path.Combine(_dir, "db"), AppPassword);
        File.WriteAllText(Path.Combine(_dir, "token"), "integration-test-demo-token-key-0123456789abcdef");
        // The credentials that connections name. A connection that names one not stored here is refused.
        Directory.CreateDirectory(ConnectionKeysPath);
        File.WriteAllText(Path.Combine(ConnectionKeysPath, "relay-reader"), "it-relay-reader-only-for-tests");
        AdminConnectionString = new NpgsqlConnectionStringBuilder(_sql.GetConnectionString()) { IncludeErrorDetail = true }.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(AdminConnectionString) { Username = "cove_service" };
        app.Remove("Password");
        var settings = new Dictionary<string, string>
        {
            ["Cove__Environment"] = "Demo",
            ["Cove__Database__ConnectionString"] = app.ConnectionString,
            ["Cove__Database__PasswordFile"] = Path.Combine(_dir, "db"),
            ["Cove__Database__MigratorConnectionString"] = AdminConnectionString,
            ["Cove__Database__ProvisionApplicationLogin"] = "true",
            ["Cove__EvidenceStore__Kind"] = "Directory",
            ["Cove__EvidenceStore__DirectoryPath"] = Path.Combine(_dir, "evidence"),
            ["Cove__Identity__SessionKeyRing"] = "Database",
            ["Cove__Demo__SignInEnabled"] = "true",
            ["Cove__Demo__SampleDataEnabled"] = "true",
            ["Cove__Demo__MachineTokenKeyFile"] = Path.Combine(_dir, "token"),
            ["Cove__Worker__OutboxPollMilliseconds"] = "100",
            ["Cove__Monitoring__Port"] = "0", // G4: any free port, so parallel runs do not collide
            ["Cove__Monitoring__SampleSeconds"] = "1",
            ["Cove__Secrets__DirectoryPath"] = ConnectionKeysPath,
            ["Cove__Offline__Instance"] = OfflineInstance,
            ["Cove__Offline__TrustStorePath"] = Path.Combine(_dir, "offline-trust"),
            ["Cove__Offline__StagingPath"] = Path.Combine(_dir, "offline-staging"),
        };
        foreach (var (k, v) in settings) Environment.SetEnvironmentVariable(k, v);
        Options = new ConfigurationBuilder().AddEnvironmentVariables().Build().GetSection(CoveOptions.Section).Get<CoveOptions>()!;
        AppConnectionString = ConnectionStrings.Build(Options.Database);

        Assert.Equal(0, await Commands.MigrateAsync(Options, CancellationToken.None));
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddCoveWorker(Options)));
        Assert.Equal(0, await Commands.SeedDemoAsync(Factory.Services, Options, CancellationToken.None));

        // Baseline A subset for G1, through the normal pipeline.
        var ops = await SignInAsync("demo:ops");
        await ops.ImportFileAsync("west", "west-cmdb", "west/cmdb-snapshot.json", complete: true);
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-baseline-a.jsonl");
        await ops.ImportFileAsync("east", "east-cmdb", "east/cmdb-snapshot.json", complete: true);
        await ops.ImportFileAsync("east", "east-cipherazzi", "east/cipherazzi-east.jsonl");
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-ambiguous.jsonl");
        var machine = MachineClient("west-lab-agent");
        var response = await machine.Http.PostAsync("/api/v1/ingest/observations", FixtureContent("west/observations-flow-042.json", "application/json", "payroll-west-20261201-01"));
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal("succeeded", await ops.WaitAsync("west", id));
    }

    public StringContent FixtureContent(string relative, string contentType, string? idempotencyKey = null)
    {
        var content = new StringContent(File.ReadAllText(Path.Combine(RepoRoot, "fixtures", "payroll", relative)));
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (idempotencyKey is not null) content.Headers.Add("Idempotency-Key", idempotencyKey);
        return content;
    }

    public async Task<CoveClient> SignInAsync(string user)
    {
        var client = new CoveClient(this, Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));
        await client.SignInAsync(user);
        return client;
    }

    public CoveClient AnonymousClient() => new(this, Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));

    public CoveClient MachineClient(string subject)
    {
        var writer = new StringWriter();
        var original = Console.Out;
        string token;
        lock (Console.Out) { Console.SetOut(writer); try { Assert.Equal(0, Commands.DemoToken(Options, ["demo-token", "--subject", subject])); } finally { Console.SetOut(original); } token = writer.ToString().Trim(); }
        var http = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new CoveClient(this, http);
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _sql.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cove.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

public sealed class CoveClient(CoveFixture fixture, HttpClient http)
{
    public HttpClient Http { get; } = http;
    private string _csrf = "";

    public async Task SignInAsync(string user)
    {
        var probe = await Http.GetAsync("/auth/demo/users");
        _csrf = probe.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).First(c => c.StartsWith("cove.csrf=", StringComparison.Ordinal))["cove.csrf=".Length..];
        var login = await SendAsync(HttpMethod.Post, null, "/auth/demo/login", JsonContent.Create(new { user }));
        Assert.Equal(System.Net.HttpStatusCode.OK, login.StatusCode);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string? site, string path, HttpContent? content = null, bool csrf = true)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (site is not null) request.Headers.Add("X-Cove-Site", site);
        if (csrf && method != HttpMethod.Get && _csrf.Length > 0) request.Headers.Add("X-CSRF-Token", _csrf);
        return Http.SendAsync(request);
    }

    public async Task<JsonElement> GetAsync(string? site, string path)
    {
        var response = await SendAsync(HttpMethod.Get, site, path);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} -> {(int)response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public async Task<int> StatusAsync(string? site, string path) => (int)(await SendAsync(HttpMethod.Get, site, path)).StatusCode;

    public async Task<string> WaitAsync(string site, string importId)
    {
        for (var i = 0; i < 240; i++)
        {
            var status = (await GetAsync(site, "/api/v1/imports/" + importId)).GetProperty("status").GetString()!;
            if (status is "succeeded" or "partial" or "failed" or "cancelled" or "previewed") return status;
            await Task.Delay(250);
        }
        return "timeout";
    }

    public async Task<HttpResponseMessage> PreviewAsync(string site, string source, string path, bool complete = false, byte[]? bytes = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = source, completeSnapshot = complete })), "manifest" },
            { new ByteArrayContent(bytes ?? File.ReadAllBytes(path)), "file", Path.GetFileName(path) },
        };
        return await SendAsync(HttpMethod.Post, site, "/api/v1/imports/preview", form);
    }

    /// <summary>Preview, commit and wait. Returns the finished commit run.</summary>
    public async Task<JsonElement> ImportFileAsync(string site, string source, string relative, bool complete = false, string expect = "succeeded", byte[]? bytes = null)
    {
        var path = Path.IsPathRooted(relative) ? relative : Path.Combine(fixture.RepoRoot, "fixtures", "payroll", relative);
        var preview = await PreviewAsync(site, source, path, complete, bytes);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, preview.StatusCode);
        var previewId = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var previewStatus = await WaitAsync(site, previewId);
        if (previewStatus != "previewed") { Assert.Equal(expect, previewStatus); return await GetAsync(site, "/api/v1/imports/" + previewId); }
        var commit = await SendAsync(HttpMethod.Post, site, $"/api/v1/imports/{previewId}/commit");
        Assert.Equal(System.Net.HttpStatusCode.Accepted, commit.StatusCode);
        var id = (await commit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal(expect, await WaitAsync(site, id));
        return await GetAsync(site, "/api/v1/imports/" + id);
    }
}

[CollectionDefinition("cove")]
public sealed class CoveCollection : ICollectionFixture<CoveFixture>;
