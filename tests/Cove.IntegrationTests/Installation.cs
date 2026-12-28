using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Api.Hosting;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Domain.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>
/// An installation for real use: Production, no sample data, a database of its own in the container of <see cref="CoveFixture"/>, and providers played by
/// <see cref="FakeProviders"/>. The API runs as the service login, over https, as in a real one.
/// </summary>
public sealed class Installation : IAsyncDisposable
{
    public const string Password = "a made-up password", RootName = "rowan.root";
    private const string Template = "cove_install_template";
    private readonly Dictionary<string, string> _settings;
    private readonly string _admin;
    private readonly List<WebApplicationFactory<Program>> _hosts = [];
    private bool _kestrel;
    private Func<IServiceProvider, HttpMessageHandler>? _toProviders;
    private Action<IServiceCollection>? _services;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public FakeProviders Idp { get; } = new();
    public Clock Time { get; } = new();
    public CoveOptions Options { get; private set; } = null!;
    public string Database { get; }

    /// <summary>The system's clock, moved on by a test instead of waiting.</summary>
    public sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }
        public override DateTimeOffset GetUtcNow()
        {
            var now = System.GetUtcNow() + Ahead;
            return new(now.Ticks - now.Ticks % 10, TimeSpan.Zero); // what PostgreSQL keeps
        }
    }

    private Installation(string admin, string database, Dictionary<string, string> settings) => (_admin, Database, _settings) = (admin, database, settings);

    private static async Task ExecuteAsync(string connection, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string In(string connection, string database) => new NpgsqlConnectionStringBuilder(connection) { Database = database, Pooling = false }.ConnectionString;

    /// <param name="settingsProvider">Also set a provider in the settings file, as an installation of 0.2.0 had to.</param>
    /// <param name="template">A database to start from. Left out: an empty one of this version.</param>
    /// <param name="kestrel">Answer on a real port, on HTTPS with the certificate that <paramref name="extra"/> names, instead of in memory.</param>
    /// <param name="toProviders">How COVE reaches the providers. Left out: <see cref="Idp"/> answers in memory, without a certificate.</param>
    /// <param name="services">What a test puts beside or in place of COVE's own services.</param>
    public static async Task<Installation> StartAsync(CoveFixture fx, bool settingsProvider = false, string? template = null, Dictionary<string, string>? extra = null, bool kestrel = false, Func<IServiceProvider, HttpMessageHandler>? toProviders = null, Action<IServiceCollection>? services = null)
    {
        await using (var probe = new NpgsqlConnection(In(fx.AdminConnectionString, "postgres")))
        {
            await probe.OpenAsync();
            await using var exists = new NpgsqlCommand($"SELECT 1 FROM pg_database WHERE datname = '{Template}'", probe);
            if (template is null && await exists.ExecuteScalarAsync() is null)
            {
                await ExecuteAsync(In(fx.AdminConnectionString, "postgres"), $"CREATE DATABASE {Template}");
                Assert.Equal(0, await Commands.MigrateAsync(new CoveOptions { Database = { ConnectionString = In(fx.AdminConnectionString, Template) } }, default));
            }
        }
        var name = "cove_install_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(In(fx.AdminConnectionString, "postgres"), $"CREATE DATABASE {name} TEMPLATE {template ?? Template}");

        var settings = new Dictionary<string, string>
        {
            ["Cove__Environment"] = "Production",
            ["Cove__Database__ConnectionString"] = new NpgsqlConnectionStringBuilder(fx.Options.Database.ConnectionString) { Database = name }.ConnectionString,
            ["Cove__Database__MigratorConnectionString"] = "",
            ["Cove__Database__ProvisionApplicationLogin"] = "false",
            ["Cove__Demo__SignInEnabled"] = "false",
            ["Cove__Demo__SampleDataEnabled"] = "false",
            ["Cove__Demo__MachineTokenKeyFile"] = "",
            ["Cove__Identity__Authority"] = settingsProvider ? FakeProviders.Issuer("settings") : "",
            ["Cove__Identity__ClientId"] = settingsProvider ? FakeProviders.ClientId : "",
            ["Cove__Identity__Audience"] = settingsProvider ? "cove-api" : "",
            ["Cove__Limits__SignInsPerMinute"] = "10000",
        };
        foreach (var (key, value) in extra ?? []) settings[key] = value;
        var made = new Installation(fx.AdminConnectionString, name, settings) { _kestrel = kestrel, _toProviders = toProviders, _services = services };
        made.Factory = made.StartHost();
        return made;
    }

    /// <summary>Another setting for the hosts and commands started from now on. Empty: not set.</summary>
    public void Change(string key, string value) => _settings[key] = value;

    /// <summary>One more replica on the same database.</summary>
    public WebApplicationFactory<Program> StartHost()
    {
        // COVE reads its settings from the environment while it starts. Every test of this collection runs alone, so they can be lent to it.
        var before = _settings.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (key, value) in _settings) Environment.SetEnvironmentVariable(key, value.Length == 0 ? null : value);
            Options = new ConfigurationBuilder().AddEnvironmentVariables().Build().GetSection(CoveOptions.Section).Get<CoveOptions>()!;
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton<TimeProvider>(Time);
                s.AddSingleton(sp => new ProviderBackchannel { Handler = () => _toProviders?.Invoke(sp) ?? Idp });
                _services?.Invoke(s);
            }));
            if (_kestrel) { factory.UseKestrel(); factory.StartServer(); }
            _ = factory.Services;
            _hosts.Add(factory);
            return factory;
        }
        finally { foreach (var (key, value) in before) Environment.SetEnvironmentVariable(key, value); }
    }

    public Browser Open(WebApplicationFactory<Program>? host = null) => new((host ?? Factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://cove.example.test") }));

    /// <summary>What a command prints and answers, on both outputs.</summary>
    public static async Task<(int Exit, string Out, string Error)> CommandAsync(Func<Task<int>> run)
    {
        var (output, error) = (Console.Out, Console.Error);
        using StringWriter one = new(), two = new();
        Console.SetOut(one); Console.SetError(two);
        try { return (await run(), one.ToString(), two.ToString()); }
        finally { Console.SetOut(output); Console.SetError(error); }
    }

    public Task<(int Exit, string Out, string Error)> SetupCodeAsync() => CommandAsync(() => RootCommands.SetupCodeAsync(Factory.Services, ["setup-code"], default));

    /// <summary>First launch, done: root is signed in here, and there is one site, head-office.</summary>
    public async Task<Browser> SetUpAsync()
    {
        var code = (await SetupCodeAsync()).Out.Trim();
        var root = Open();
        await root.ExpectAsync(200, HttpMethod.Post, "/auth/setup", new { code, username = RootName, displayName = "Rowan Root", password = Password, siteName = "Head office" });
        return root;
    }

    /// <summary>A person with a password of their own, made the way an administrator does it. Not signed in.</summary>
    public async Task<Guid> AddPersonAsync(Browser root, string username, bool instanceAdministrator = false, params string[] roles)
    {
        var made = await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/accounts", new { username, displayName = "Person " + username, instanceAdministrator });
        var id = made.GetProperty("account").GetProperty("id").GetGuid();
        if (roles.Length > 0) await root.ExpectAsync(200, HttpMethod.Put, $"/api/v1/instance/accounts/{id}/sites/head-office", new { roles, entitlements = new { evidence = false, export = false, approval = false } });
        var first = Open();
        Assert.Equal("newPassword", await first.PasswordAsync(username, made.GetProperty("temporaryPassword").GetString()!));
        await first.ExpectAsync(200, HttpMethod.Post, "/auth/password/new", new { password = Password });
        return id;
    }

    public async Task<Browser> SignInAsync(string username, string password = Password, WebApplicationFactory<Program>? host = null)
    {
        var browser = Open(host);
        Assert.Equal("done", await browser.PasswordAsync(username, password));
        return browser;
    }

    public async Task<T> InSiteAsync<T>(string? code, Func<CoveDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        if (code is not null) scope.ServiceProvider.GetRequiredService<SiteContext>().Set(db.Sites.Single(s => s.Code == code).Id, "test", "system");
        return await read(db);
    }

    public async Task SqlAsync(string sql) => await ExecuteAsync(In(_admin, Database), sql);

    /// <summary>Every audit entry, with its details, as one text.</summary>
    public async Task<string> AuditTextAsync()
    {
        await using var conn = new NpgsqlConnection(In(_admin, Database));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""SELECT string_agg(row_to_json(e)::text, E'\n' ORDER BY e."At") FROM "AuditEvents" e""", conn);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
        await ExecuteAsync(In(_admin, "postgres"), $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
    }
}

/// <summary>One person's browser: keeps cookies and sends the anti-forgery token as the console does.</summary>
public sealed class Browser(HttpClient http)
{
    private string? _csrf;
    public HttpClient Http { get; } = http;

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? site = null)
    {
        if (_csrf is null && method != HttpMethod.Get)
        {
            await SendAsync(HttpMethod.Get, "/auth/options");
        }
        var request = new HttpRequestMessage(method, path) { Content = body as HttpContent ?? (body is null ? null : JsonContent.Create(body)) };
        if (site is not null) request.Headers.Add("X-Cove-Site", site);
        if (method != HttpMethod.Get) request.Headers.Add("X-CSRF-Token", _csrf);
        var response = await Http.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.FirstOrDefault(c => c.StartsWith("cove.csrf=", StringComparison.Ordinal)) is { } csrf) _csrf = csrf.Split(';')[0]["cove.csrf=".Length..] is { Length: > 0 } value ? value : null;
        return response;
    }

    public async Task<JsonElement> ExpectAsync(int status, HttpMethod method, string path, object? body = null, string? site = null)
    {
        var response = await SendAsync(method, path, body, site);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == (int)response.StatusCode, $"{method} {path} -> {(int)response.StatusCode} {(status < 400 ? text : "")}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    public Task<JsonElement> GetAsync(string path, int status = 200, string? site = null) => ExpectAsync(status, HttpMethod.Get, path, null, site);

    /// <summary>The problem's code.</summary>
    public async Task<string> RefusedAsync(int status, HttpMethod method, string path, object? body = null) => (await ExpectAsync(status, method, path, body)).GetProperty("code").GetString()!;

    /// <summary>What the first step answers next.</summary>
    public async Task<string> PasswordAsync(string username, string password) => (await ExpectAsync(200, HttpMethod.Post, "/auth/password", new { username, password })).GetProperty("next").GetString()!;

    /// <summary>What the provider's button does: there, sign in as this person, and back. Answers where the browser ends up.</summary>
    public async Task<string> ThroughAsync(FakeProviders idp, string provider, string sub, params string[] groups)
    {
        var start = await SendAsync(HttpMethod.Get, "/auth/login/" + provider);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        if (start.Headers.Location!.OriginalString.StartsWith('/')) return start.Headers.Location.OriginalString;
        var (callback, form) = idp.Authorize(start.Headers.Location, sub, groups);
        // From the provider's own page, so without the anti-forgery token.
        var back = await Http.PostAsync(callback, new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        return back.Headers.Location!.OriginalString;
    }
}
