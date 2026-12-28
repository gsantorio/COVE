using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Cove.Api.Tls;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Reporting;
using Cove.Data.Security;
using Cove.Domain.Vocabulary;
using Cove.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>COVE's own certificate and the trust list when something goes wrong, or someone means harm: faults that pass, two administrators at once, hostile systems.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ServerCertificateFaultTests(CoveFixture fx, Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private const string Own = "/api/v1/instance/server-certificate", Trust = "/api/v1/instance/trusted-authorities", Name = "cove.example.test";
    private readonly ThrowawayAuthority _authority = new();
    public void Dispose() => _authority.Dispose();

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue($"{logLevel}: {formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    /// <summary>A key ring that cannot be read the first few times.</summary>
    private sealed class Flaky(IDataProtectionProvider inner) : IDataProtectionProvider
    {
        public int Faults;
        public IDataProtector CreateProtector(string purpose) => new Protector(inner.CreateProtector(purpose), this);

        private sealed class Protector(IDataProtector inner, Flaky owner) : IDataProtector
        {
            public IDataProtector CreateProtector(string purpose) => new Protector(inner.CreateProtector(purpose), owner);
            public byte[] Protect(byte[] plaintext) => inner.Protect(plaintext);
            public byte[] Unprotect(byte[] protectedData) => owner.Faults-- > 0 ? throw new CryptographicException("The key ring could not be read.") : inner.Unprotect(protectedData);
        }
    }

    private static ServerTls Replica(IServiceProvider from, IDataProtectionProvider keys, ILoggerFactory logs) => new(from.GetRequiredService<IServiceScopeFactory>(), keys, from.GetRequiredService<IServer>(), from.GetRequiredService<IConfiguration>(),
        from.GetRequiredService<IHostEnvironment>(), from.GetRequiredService<TimeProvider>(), logs.CreateLogger<ServerTls>());

    /// <summary>A certificate of the authority, stored. Assigned in the database, because these installations answer behind a proxy.</summary>
    private async Task<Guid> StoreAsync(Installation cove, Browser root, bool assign)
    {
        var request = await root.ExpectAsync(201, HttpMethod.Post, Own + "/requests", new { names = new[] { Name }, keyType = "ecdsa-p256" });
        var stored = await root.ExpectAsync(201, HttpMethod.Post, Own + "/certificates", new { certificatePem = _authority.Sign(request.GetProperty("requestPem").GetString()!) + _authority.ChainPem });
        var id = stored.GetProperty("stored").GetProperty("id").GetGuid();
        if (assign) await cove.SqlAsync($"UPDATE \"InstanceState\" SET \"ServerCertificateId\" = '{id}', \"CertificatesVersion\" = gen_random_uuid()");
        return id;
    }

    [Fact]
    public async Task A_key_that_could_not_be_opened_for_a_moment_is_tried_again()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        var id = await StoreAsync(cove, root, assign: true);
        var services = cove.Factory.Services;
        var lines = new Lines();
        using var logs = LoggerFactory.Create(b => b.AddProvider(lines));
        var keys = new Flaky(services.GetRequiredService<IDataProtectionProvider>()) { Faults = 3 };
        using var replica = Replica(services, keys, logs);
        await replica.RefreshAsync(default);
        Assert.Equal((true, null), (replica.AssignedIsUnusable, replica.InUseId));
        await replica.RefreshAsync(default);
        // Something else about certificates changes meanwhile.
        await cove.SqlAsync("UPDATE \"InstanceState\" SET \"CertificatesVersion\" = gen_random_uuid()");
        await replica.RefreshAsync(default);
        Assert.Single(lines.All, l => l.StartsWith("Error", StringComparison.Ordinal)); // said once, not every three seconds
        await replica.RefreshAsync(default);
        Assert.Equal((false, id), (replica.AssignedIsUnusable, replica.InUseId));
        Assert.Contains(lines.All, l => l.StartsWith("Information: COVE answers with the certificate", StringComparison.Ordinal));
    }

    /// <summary>Two replicas start on an empty key ring at the same moment, and each makes a key and does not know the other's.</summary>
    [Fact]
    public async Task Two_replicas_that_each_made_a_key_ring_find_each_others_keys()
    {
        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__Identity__SessionKeyRing"] = "Database", ["Cove__Identity__SessionKeyRingPath"] = "" });
        // This one reads and fills the ring; then the other starts, and reads it as it was before, empty.
        cove.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("x").Protect([1]);
        await cove.SqlAsync("CREATE TABLE public.aside AS SELECT * FROM \"ProtectionKeys\"; DELETE FROM \"ProtectionKeys\"");
        var other = cove.StartHost();
        other.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("x").Protect([1]);
        await cove.SqlAsync("INSERT INTO \"ProtectionKeys\" SELECT * FROM public.aside ON CONFLICT DO NOTHING; DROP TABLE public.aside");
        var root = await cove.SetUpAsync();
        var id = await StoreAsync(cove, root, assign: true);
        var there = other.Services.GetRequiredService<ServerTls>();
        for (var i = 0; i < 40 && there.InUseId != id; i++) await Task.Delay(250);
        Assert.Equal(id, there.InUseId);
    }

    /// <summary>A system on a port of this machine that shows this certificate and sends none of the authorities above it.</summary>
    private static async Task<(WebApplication App, int Port)> ShowingAsync(X509Certificate2 certificate, RequestDelegate answer, params X509Certificate2[] above)
    {
        // Built offline: this side downloads nothing either.
        var context = SslStreamCertificateContext.Create(certificate, new X509Certificate2Collection(above), offline: true);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("urls", "");
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(new TlsHandshakeCallbackOptions { OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = context }) })));
        var app = builder.Build();
        app.Run(answer);
        await app.StartAsync();
        return (app, PortOf(app));
    }

    private static int PortOf(WebApplication app) => new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;

    [Fact]
    public async Task Checking_a_certificate_asks_no_address_that_the_certificate_names()
    {
        var asked = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var issuers = builder.Build();
        issuers.Run(http => { Interlocked.Increment(ref asked); return http.Response.Body.WriteAsync(_authority.Issuing.RawData).AsTask(); });
        await issuers.StartAsync();

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(ThrowawayAuthority.Names(["localhost"]));
        using var certificate = X509Certificate2.CreateFromPem(_authority.Sign(request.CreateSigningRequestPem(), more: new X509AuthorityInformationAccessExtension(null, [$"http://127.0.0.1:{PortOf(issuers)}/issuing.cer"])), key.ExportPkcs8PrivateKeyPem());
        var (app, port) = await ShowingAsync(certificate, http => http.Response.WriteAsync("here"));
        await using var _ = app;

        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        async Task<bool> WorksAsync()
        {
            using var http = new HttpClient(cove.Factory.Services.GetRequiredService<IOutgoingHttp>().Handler());
            try { return await http.GetStringAsync($"https://localhost:{port}") == "here"; }
            catch (HttpRequestException) { return false; }
        }
        Assert.Equal((false, 0), (await WorksAsync(), asked));
        // The root alone: the authority between is missing, and is not fetched.
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.Root.ExportCertificatePem() });
        Assert.Equal((false, 0), (await WorksAsync(), asked));
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.Issuing.ExportCertificatePem() });
        Assert.Equal((true, 0), (await WorksAsync(), asked));
    }

    /// <summary>COVE's way to every made-up provider: to one port of this machine, with the real check of the real name.</summary>
    private static HttpMessageHandler To(IServiceProvider services, Func<int> port) => services.GetRequiredService<IOutgoingHttp>().Handler(h => h.ConnectCallback = async (_, ct) =>
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, port(), ct);
        return new NetworkStream(socket, ownsSocket: true);
    });

    [Fact]
    public async Task A_bearer_token_counts_only_while_COVE_trusts_the_authority_of_its_provider()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (pem, keyPem) = _authority.Issue(key, "settings.idp.example.test");
        using var certificate = X509Certificate2.CreateFromPem(pem, keyPem);
        FakeProviders? idp = null;
        var (app, port) = await ShowingAsync(certificate, async http =>
        {
            using var to = new HttpMessageInvoker(idp!, disposeHandler: false);
            using var answer = await to.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"https://{http.Request.Host}{http.Request.Path}"), http.RequestAborted);
            http.Response.StatusCode = (int)answer.StatusCode;
            await answer.Content.CopyToAsync(http.Response.Body);
        }, _authority.Issuing);
        await using var _ = app;
        await using var cove = await Installation.StartAsync(fx, settingsProvider: true, toProviders: sp => To(sp, () => port));
        idp = cove.Idp;
        var root = await cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        var other = cove.StartHost();
        async Task<HttpStatusCode> AskAsync(WebApplicationFactory<Program> host)
        {
            using var http = host.CreateClient(new() { HandleCookies = false, BaseAddress = new Uri("https://cove.example.test") });
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", idp.BearerFor("settings", new() { ["sub"] = "script" }));
            return (await http.GetAsync("/api/v1/me")).StatusCode;
        }
        // Known and without a role; a token that does not count gets 401.
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (await AskAsync(cove.Factory), await AskAsync(other)));

        foreach (var a in (await root.GetAsync(Trust)).GetProperty("items").EnumerateArray()) await root.ExpectAsync(204, HttpMethod.Delete, $"{Trust}/{a.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(cove.Factory));
        for (var i = 0; i < 40 && await AskAsync(other) != HttpStatusCode.Unauthorized; i++) await Task.Delay(250);
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(other));

        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(cove.Factory));
    }

    /// <summary>Does something at the moment before the next save, as another administrator would.</summary>
    internal sealed class Meanwhile : SaveChangesInterceptor
    {
        public Func<Task>? Next;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref Next, null) is { } act) await act();
            return result;
        }
    }

    [Fact]
    public async Task Two_administrators_at_once_lose_no_certificate()
    {
        var meanwhile = new Meanwhile();
        await using var cove = await Installation.StartAsync(fx, services: s => s.ConfigureDbContext<CoveDbContext>(o => o.AddInterceptors(meanwhile)));
        var root = await cove.SetUpAsync();
        async Task<(Guid Id, string Pem)> RequestAsync()
        {
            var made = await root.ExpectAsync(201, HttpMethod.Post, Own + "/requests", new { names = new[] { Name }, keyType = "ecdsa-p256" });
            return (made.GetProperty("id").GetGuid(), made.GetProperty("requestPem").GetString()!);
        }

        // One discards the request while the other's certificate for it is being saved.
        var (id, pem) = await RequestAsync();
        meanwhile.Next = () => cove.SqlAsync($"UPDATE \"ServerCertificates\" SET \"CertificatePem\" = '{_authority.Sign(pem)}', \"Fingerprint\" = 'x', \"StoredAt\" = now() WHERE \"Id\" = '{id}'");
        await root.ExpectAsync(404, HttpMethod.Delete, $"{Own}/requests/{id}");
        Assert.NotNull((await cove.InSiteAsync(null, db => db.ServerCertificates.SingleAsync(c => c.Id == id))).CertificatePem);
        Assert.DoesNotContain("request_discarded", await cove.AuditTextAsync(), StringComparison.Ordinal);

        // The other way round: the request is gone when its certificate is saved.
        (id, pem) = await RequestAsync();
        meanwhile.Next = () => cove.SqlAsync($"DELETE FROM \"ServerCertificates\" WHERE \"Id\" = '{id}'");
        Assert.Equal("other_key", await root.RefusedAsync(422, HttpMethod.Post, Own + "/certificates", new { certificatePem = _authority.Sign(pem) }));
    }

    [Fact]
    public async Task Another_instance_administrators_way_in_is_not_handed_to_a_new_authority()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await cove.AddPersonAsync(root, "ines.instance", instanceAdministrator: true);
        var other = await cove.AddPersonAsync(root, "olga.other", instanceAdministrator: true);
        var ines = await cove.SignInAsync("ines.instance");
        using var stranger = new ThrowawayAuthority("Stranger");
        // Everybody signs in with a password, so nothing depends on a provider's certificate.
        await ines.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = stranger.ChainPem });
        await cove.SqlAsync($"UPDATE \"Accounts\" SET \"Kind\" = 'external', \"Provider\" = 'corp' WHERE \"Id\" = '{other}'");
        Assert.Equal("root_needed", await ines.RefusedAsync(403, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem }));
        Assert.Equal(2, (await ines.GetAsync(Trust)).GetProperty("items").GetArrayLength());
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
    }

    [Fact]
    public async Task A_servers_own_certificate_is_an_authority_only_when_someone_says_so()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var own = ThrowawayAuthority.Alone("files.example.test", key, r => r.CertificateExtensions.Add(ThrowawayAuthority.Names(["files.example.test"])));
        var refused = await root.ExpectAsync(409, HttpMethod.Post, Trust, new { certificatePem = own.ExportCertificatePem() });
        Assert.Equal("server_certificate", refused.GetProperty("code").GetString());
        Assert.Contains("Trusting it would let whoever holds its key answer as any system this server calls.", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = own.ExportCertificatePem(), confirmed = true });
        // Nothing is noted where nothing had to be confirmed.
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem, confirmed = true });
        var added = (await cove.AuditTextAsync()).Split('\n').Where(l => l.Contains("\"trustedAuthority.added\"", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, added.Count);
        Assert.Contains("files.example.test", Assert.Single(added, l => l.Contains("confirmed", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Many_authorities_of_one_name_do_not_hold_the_list_up()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        static string Made(int name, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => { using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var c = ThrowawayAuthority.Alone($"Same {name}", key); return c.ExportCertificatePem() + "\n"; }));
        Assert.Equal("too_many_stored", await root.RefusedAsync(409, HttpMethod.Post, Trust, new { certificatePem = Made(0, 11) }));
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = Made(0, 10) });
        Assert.Equal("too_many_stored", await root.RefusedAsync(409, HttpMethod.Post, Trust, new { certificatePem = Made(0, 1) }));
        // The most work there can be: as many as fit, and for each of them ten that might have signed it and did not.
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        for (var part = 0; part < 2; part++)
        {
            var below = Enumerable.Range(part * 95, 95).Select(i =>
            {
                var request = new CertificateRequest($"CN=Below {i / 10}", signer, HashAlgorithmName.SHA256);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                using var c = request.Create(new X500DistinguishedName("CN=Same 0"), X509SignatureGenerator.CreateForECDsa(signer), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(300), [(byte)(i + 1)]);
                return c.ExportCertificatePem() + "\n";
            });
            await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = string.Concat(below) });
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var items = (await root.GetAsync(Trust)).GetProperty("items");
        output.WriteLine($"200 authorities: {watch.ElapsedMilliseconds} ms");
        Assert.Equal((200, 190), (items.GetArrayLength(), items.EnumerateArray().Count(i => i.GetProperty("missingIssuer").ValueKind == JsonValueKind.String)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task The_reporting_login_reads_neither_table()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await StoreAsync(cove, root, assign: false);
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        var (login, password) = ("tls_report_" + Guid.NewGuid().ToString("N")[..8], "T!a1" + Guid.NewGuid().ToString("N"));
        await cove.SqlAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}' IN ROLE {BiViewsSql.Role}");
        try
        {
            await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fx.AdminConnectionString) { Database = new NpgsqlConnectionStringBuilder(cove.Options.Database.ConnectionString).Database, Username = login, Password = password, Pooling = false }.ConnectionString);
            await conn.OpenAsync();
            async Task RunAsync(string sql) { await using var cmd = new NpgsqlCommand(sql, conn); await cmd.ExecuteScalarAsync(); }
            foreach (var site in new[] { "", Guid.NewGuid().ToString() })
            {
                await RunAsync($"SELECT set_config('cove.site_id', '{site}', false)");
                foreach (var table in ServerCertificateSql.Hidden)
                    Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => RunAsync($"SELECT count(*) FROM public.\"{table}\""))).SqlState);
            }
        }
        finally { await cove.SqlAsync($"DROP ROLE {login}"); }
    }

    /// <summary>Someone sends a private key where a certificate belongs, in every way a page or a script might.</summary>
    [Fact]
    public async Task A_key_in_the_wrong_place_is_in_no_log()
    {
        var lines = new Lines();
        await using var cove = await Installation.StartAsync(fx, services: s => s.AddLogging(b => b.AddProvider(lines).AddFilter<Lines>(_ => true).SetMinimumLevel(LogLevel.Trace)));
        var root = await cove.SetUpAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var der = Convert.ToBase64String(key.ExportPkcs8PrivateKey());
        var pem = key.ExportPkcs8PrivateKeyPem();
        foreach (var path in new[] { Own + "/certificates", Trust })
        {
            Assert.Equal("private_key_here", await root.RefusedAsync(422, HttpMethod.Post, path, new { certificatePem = pem }));
            Assert.Equal("unreadable", await root.RefusedAsync(422, HttpMethod.Post, path, new { certificatePem = $"-----BEGIN CERTIFICATE-----\n{der}\n-----END CERTIFICATE-----" }));
            foreach (var body in new[] { $"{{\"certificatePem\": \"{der}", $"{{\"certificatePem\": {{\"{der}\": 1}}}}", der })
                Assert.Equal(HttpStatusCode.BadRequest, (await root.SendAsync(HttpMethod.Post, path, new StringContent(body, System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        }
        Assert.Equal("no_certificate", await root.RefusedAsync(422, HttpMethod.Post, Own + "/certificates/brought", new { keyPem = pem }));
        var parts = new[] { der[60..90], pem.Split('\n')[1][..30] };
        Assert.True(lines.All.Count > 100);
        Assert.DoesNotContain(lines.All, l => parts.Any(p => l.Contains(p, StringComparison.Ordinal)));
        var audit = await cove.AuditTextAsync();
        Assert.All(parts, p => Assert.DoesNotContain(p, audit, StringComparison.Ordinal));
    }
}
