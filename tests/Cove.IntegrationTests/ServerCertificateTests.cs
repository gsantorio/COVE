using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Api.Hosting;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Security;
using Cove.Data.Storage;
using Cove.Data.Tls;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Testing;
using Cove.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>COVE's own certificate and the authorities it trusts, over real TLS connections. Every client here checks the certificate it gets.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ServerCertificateTests(CoveFixture fx) : IDisposable
{
    private const string Own = "/api/v1/instance/server-certificate", Trust = "/api/v1/instance/trusted-authorities", Name = "cove.example.test";
    private readonly string _dir = Directory.CreateTempSubdirectory("cove-tls-").FullName;
    private readonly ThrowawayAuthority _authority = new();
    private readonly List<string> _answers = [];

    public void Dispose()
    {
        _authority.Dispose();
        Directory.Delete(_dir, true);
    }

    private static string Print(string pem) => Convert.ToHexStringLower(X509Certificate2.CreateFromPem(pem).GetCertHash(HashAlgorithmName.SHA256));

    /// <summary>An installation as the installer leaves it: HTTPS with a certificate from two files.</summary>
    private async Task<(Installation Cove, X509Certificate2 Installer)> StartAsync(Action<IServiceCollection>? services = null)
    {
        var (certificate, key) = ThrowawayAuthority.SelfSigned(Name, "localhost");
        File.WriteAllText(Path.Combine(_dir, "tls_certificate"), certificate);
        File.WriteAllText(Path.Combine(_dir, "tls_key"), key);
        var cove = await Installation.StartAsync(fx, kestrel: true, services: services, extra: new()
        {
            ["ASPNETCORE_URLS"] = "https://127.0.0.1:0",
            ["ASPNETCORE_Kestrel__Certificates__Default__Path"] = Path.Combine(_dir, "tls_certificate"),
            ["ASPNETCORE_Kestrel__Certificates__Default__KeyPath"] = Path.Combine(_dir, "tls_key"),
        });
        return (cove, X509Certificate2.CreateFromPem(certificate));
    }

    private static int Port(WebApplicationFactory<Program> host) => new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(a => a.StartsWith("https:", StringComparison.Ordinal))).Port;
    private static X509ChainPolicy Trusting(params X509Certificate2[] roots)
    {
        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
        policy.CustomTrustStore.AddRange(roots);
        return policy;
    }

    /// <summary>What a new connection is shown: the fingerprint, after the certificate was checked against the root alone.</summary>
    private static async Task<string> PresentedAsync(WebApplicationFactory<Program> host, X509Certificate2 root, string name = Name)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port(host));
        await using var tls = new SslStream(tcp.GetStream());
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name, CertificateChainPolicy = Trusting(root) });
        return Convert.ToHexStringLower(tls.RemoteCertificate!.GetCertHash(HashAlgorithmName.SHA256));
    }

    private static async Task<bool> SoonAsync(Func<Task<bool>> holds)
    {
        for (var i = 0; i < 40; i++) { if (await holds()) return true; await Task.Delay(250); }
        return false;
    }

    /// <summary>A browser on the real port, which trusts these roots and no other.</summary>
    private static Browser Open(WebApplicationFactory<Program> host, string name, params X509Certificate2[] roots) => new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        CookieContainer = new CookieContainer(),
        PooledConnectionLifetime = TimeSpan.Zero, // each request looks at the certificate again
        SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = Trusting(roots) },
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        },
    })
    { BaseAddress = new Uri($"https://{name}:{Port(host)}") });

    private async Task<Browser> SetUpAsync(Installation cove, params X509Certificate2[] roots)
    {
        var root = Open(cove.Factory, Name, roots);
        await root.ExpectAsync(200, HttpMethod.Post, "/auth/setup", new { code = (await cove.SetupCodeAsync()).Out.Trim(), username = Installation.RootName, displayName = "Rowan Root", password = Installation.Password, siteName = "Head office" });
        return root;
    }

    /// <summary>As ExpectAsync, and keeps what came back, to look for keys in it at the end.</summary>
    private async Task<JsonElement> AskAsync(Browser browser, int status, HttpMethod method, string path, object? body = null)
    {
        var answer = await browser.ExpectAsync(status, method, path, body);
        _answers.Add(answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText());
        return answer;
    }

    private async Task<string> RefusedAsync(Browser browser, int status, string path, object body) => (await AskAsync(browser, status, HttpMethod.Post, path, body)).GetProperty("code").GetString()!;

    [Fact]
    public async Task A_request_becomes_the_certificate_in_use_without_a_restart_and_there_is_a_way_back()
    {
        var (cove, installer) = await StartAsync();
        await using var _ = cove;
        var own = installer.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
        var root = await SetUpAsync(cove, installer, _authority.Root);
        var other = cove.StartHost();

        var page = await AskAsync(root, 200, HttpMethod.Get, Own);
        Assert.Equal((Name, true, "installer"), (page.GetProperty("address").GetString(), page.GetProperty("answersOnHttps").GetBoolean(), page.GetProperty("source").GetString()));
        Assert.Equal((own, "selfSigned"), (page.GetProperty("inUse").GetProperty("fingerprint").GetString(), page.GetProperty("inUse").GetProperty("judgment").GetString()));
        Assert.Equal([Name], page.GetProperty("suggestedNames").EnumerateArray().Select(n => n.GetString()));
        Assert.Equal(own, await PresentedAsync(cove.Factory, installer));

        // The request, and what does not answer it.
        var request = await AskAsync(root, 201, HttpMethod.Post, Own + "/requests", new { names = new[] { Name, "10.20.0.8" }, keyType = "ecdsa-p256", organization = "Example Ltd", country = "US" });
        var pem = request.GetProperty("requestPem").GetString()!;
        using var elsewhere = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var stranger = new ThrowawayAuthority("Stranger");
        var put = Own + "/certificates";
        Assert.Equal("other_key", await RefusedAsync(root, 422, put, new { certificatePem = _authority.Issue(elsewhere, Name).CertificatePem }));
        Assert.Equal("other_names", await RefusedAsync(root, 422, put, new { certificatePem = _authority.Sign(pem, ["else.example.test"]) }));
        Assert.Equal("expired", await RefusedAsync(root, 422, put, new { certificatePem = _authority.Sign(pem, from: DateTimeOffset.UtcNow.AddDays(-9), to: DateTimeOffset.UtcNow.AddDays(-1)) }));
        Assert.Equal("not_for_servers", await RefusedAsync(root, 422, put, new { certificatePem = _authority.Sign(pem, use: ThrowawayAuthority.ClientUse) }));
        Assert.Equal("broken_chain", await RefusedAsync(root, 422, put, new { certificatePem = _authority.Sign(pem) + stranger.ChainPem }));
        Assert.Equal("is_authority", await RefusedAsync(root, 422, put, new { certificatePem = _authority.ChainPem }));
        Assert.Equal("request_here", await RefusedAsync(root, 422, put, new { certificatePem = pem }));

        // The right one: kept, and nothing changes yet.
        var signed = _authority.Sign(pem);
        var stored = await AskAsync(root, 201, HttpMethod.Post, put, new { certificatePem = signed + _authority.ChainPem });
        var id = stored.GetProperty("stored").GetProperty("id").GetGuid();
        Assert.Equal(0, stored.GetProperty("notes").GetArrayLength());
        Assert.Equal(own, await PresentedAsync(cove.Factory, installer));
        Assert.Equal("already_stored", await RefusedAsync(root, 409, put, new { certificatePem = signed + _authority.ChainPem }));

        // Assigned: this replica at once, the other within seconds. A client that knows the root alone gets the rest of the chain with it.
        page = await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = id });
        Assert.Equal(("console", "fine", Print(signed)), (page.GetProperty("source").GetString(), page.GetProperty("inUse").GetProperty("judgment").GetString(), page.GetProperty("inUse").GetProperty("fingerprint").GetString()));
        Assert.Equal(Print(signed), await PresentedAsync(cove.Factory, _authority.Root));
        Assert.Equal(Print(signed), await PresentedAsync(cove.Factory, _authority.Root, "10.20.0.8"));
        await Assert.ThrowsAsync<AuthenticationException>(() => PresentedAsync(cove.Factory, _authority.Root, "else.example.test"));
        Assert.True(await SoonAsync(async () => { try { return await PresentedAsync(other, _authority.Root) == Print(signed); } catch (AuthenticationException) { return false; } }));
        var health = await root.GetAsync("/health/certificate");
        Assert.Equal(("ok", 299, "console", false), (health.GetProperty("status").GetString(), health.GetProperty("daysLeft").GetInt32(), health.GetProperty("source").GetString(), health.GetProperty("selfSigned").GetBoolean()));
        Assert.Equal("in_use", (await AskAsync(root, 409, HttpMethod.Delete, $"{put}/{id}")).GetProperty("code").GetString());

        // A replica that starts now shows it to its first caller.
        Assert.Equal(Print(signed), await PresentedAsync(cove.StartHost(), _authority.Root));

        // Back with one action, and forward again.
        Assert.Equal(JsonValueKind.Null, page.GetProperty("wayBack").GetProperty("certificateId").ValueKind);
        page = await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = (Guid?)null });
        Assert.Equal((own, id), (await PresentedAsync(cove.Factory, installer), page.GetProperty("wayBack").GetProperty("certificateId").GetGuid()));
        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = id });
        Assert.Equal(Print(signed), await PresentedAsync(cove.Factory, _authority.Root));

        // From the server, when nobody gets in any more.
        var reset = await Installation.CommandAsync(() => TlsResetCommand.RunAsync(cove.Factory.Services, ["tls-reset"], default));
        Assert.Equal((0, ""), (reset.Exit, reset.Error));
        Assert.True(await SoonAsync(async () => { try { return await PresentedAsync(cove.Factory, installer) == own; } catch (AuthenticationException) { return false; } }));
        Assert.Equal(3, (await Installation.CommandAsync(() => TlsResetCommand.RunAsync(cove.Factory.Services, ["tls-reset"], default))).Exit);
        Assert.Equal(64, (await Installation.CommandAsync(() => TlsResetCommand.RunAsync(cove.Factory.Services, ["tls-reset", "--all"], default))).Exit);

        // Removed, with its key.
        await AskAsync(root, 204, HttpMethod.Delete, $"{put}/{id}");
        Assert.Equal(0, await cove.InSiteAsync(null, db => db.ServerCertificates.CountAsync()));
        Assert.Equal(JsonValueKind.Null, (await AskAsync(root, 200, HttpMethod.Get, Own)).GetProperty("wayBack").ValueKind);

        var audit = await cove.AuditTextAsync();
        foreach (var action in new[] { "requested", "stored", "assigned", "reset", "removed" }) Assert.Contains("\"serverCertificate." + action + "\"", audit, StringComparison.Ordinal);
        Assert.Contains(Print(signed), audit, StringComparison.Ordinal);
        Assert.All(_answers.Append(audit), text => { Assert.DoesNotContain("PRIVATE", text, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("protected", text, StringComparison.OrdinalIgnoreCase); });
    }

    [Fact]
    public async Task A_certificate_and_key_from_elsewhere_are_checked_the_same_way()
    {
        var (cove, installer) = await StartAsync();
        await using var _ = cove;
        var root = await SetUpAsync(cove, installer, _authority.Root);
        const string bring = Own + "/certificates/brought";
        using var rsa = RSA.Create(2048);
        var (certificate, key) = _authority.Issue(rsa, "other.example.test");
        Assert.Equal("other_key", await RefusedAsync(root, 422, bring, new { certificatePem = certificate, keyPem = ThrowawayAuthority.SelfSigned("x.example.test").KeyPem }));
        Assert.Equal("no_key", await RefusedAsync(root, 422, bring, new { certificatePem = certificate, keyPem = "" }));
        var other = await AskAsync(root, 201, HttpMethod.Post, bring, new { certificatePem = certificate + _authority.ChainPem, keyPem = key });
        var id = other.GetProperty("stored").GetProperty("id").GetGuid();
        Assert.True(other.GetProperty("stored").GetProperty("brought").GetBoolean());

        // For another address: COVE says so first, and does it when told to.
        var refused = await AskAsync(root, 409, HttpMethod.Put, Own + "/assignment", new { certificateId = id });
        Assert.Equal("other_address", refused.GetProperty("code").GetString());
        Assert.Equal(installer.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), await PresentedAsync(cove.Factory, installer));
        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = id, acceptOtherAddress = true });
        Assert.Equal(Print(certificate), await PresentedAsync(cove.Factory, _authority.Root, "other.example.test"));

        // PKCS #12, from the address that is right now.
        root = Open(cove.Factory, "other.example.test", _authority.Root);
        Assert.Equal("done", await root.PasswordAsync(Installation.RootName, Installation.Password));
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var second = _authority.Issue(ec, Name);
        using var together = X509Certificate2.CreateFromPem(second.CertificatePem, second.KeyPem);
        var file = Convert.ToBase64String(new X509Certificate2Collection { together, X509CertificateLoader.LoadCertificate(_authority.Issuing.RawData) }.Export(X509ContentType.Pkcs12, "open sesame")!);
        Assert.Equal("unreadable", await RefusedAsync(root, 422, bring, new { pkcs12 = file, passphrase = "wrong" }));
        Assert.Equal("unreadable", await RefusedAsync(root, 422, bring, new { pkcs12 = "%%%", passphrase = "wrong" }));
        var brought = await AskAsync(root, 201, HttpMethod.Post, bring, new { pkcs12 = file, passphrase = "open sesame" });
        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = brought.GetProperty("stored").GetProperty("id").GetGuid(), acceptOtherAddress = true });
        Assert.Equal(Print(second.CertificatePem), await PresentedAsync(cove.Factory, _authority.Root));

        // It ran out while another was in use. No way back to it, but always to the installer's file.
        root = Open(cove.Factory, Name, installer, _authority.Root);
        Assert.Equal("done", await root.PasswordAsync(Installation.RootName, Installation.Password));
        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = (Guid?)null });
        cove.Time.Ahead = TimeSpan.FromDays(301);
        Assert.Equal("done", await root.PasswordAsync(Installation.RootName, Installation.Password));
        Assert.Equal("expired", (await AskAsync(root, 409, HttpMethod.Put, Own + "/assignment", new { certificateId = id, acceptOtherAddress = true })).GetProperty("code").GetString());
        cove.Time.Ahead = TimeSpan.Zero;

        // More than the routes take: refused before it is read, by the real server.
        var large = new { certificatePem = new string('A', 300 * 1024) };
        var tooLarge = await AskAsync(root, 413, HttpMethod.Post, Own + "/certificates", new StringContent(JsonSerializer.Serialize(large), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(("payload_too_large", "The limit is 262144 bytes."), (tooLarge.GetProperty("code").GetString(), tooLarge.GetProperty("detail").GetString()));
        // JsonContent does not say its size beforehand, so this one is cut off while it is read.
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await root.SendAsync(HttpMethod.Post, Own + "/certificates", large)).StatusCode);

        // A database that came without its key ring: COVE says so, and goes on with the installer's certificate.
        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = brought.GetProperty("stored").GetProperty("id").GetGuid() });
        await cove.SqlAsync("UPDATE \"ServerCertificates\" SET \"KeyProtected\" = 'AAAA'");
        var moved = cove.StartHost();
        Assert.Equal(installer.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), await PresentedAsync(moved, installer));
        root = Open(moved, Name, installer);
        Assert.Equal("done", await root.PasswordAsync(Installation.RootName, Installation.Password));
        var page = await AskAsync(root, 200, HttpMethod.Get, Own);
        Assert.Equal((true, "installer"), (page.GetProperty("assignedUnusable").GetBoolean(), page.GetProperty("source").GetString()));
        Assert.Contains(page.GetProperty("stored").EnumerateArray(), c => c.GetProperty("id").GetGuid() == page.GetProperty("unusableId").GetGuid());
        Assert.All(_answers.Append(await cove.AuditTextAsync()), text => { Assert.DoesNotContain(@"PRIVATE KEY-----\n", text, StringComparison.Ordinal); Assert.DoesNotContain(key.Split('\n')[1], text, StringComparison.Ordinal); Assert.DoesNotContain("open sesame", text, StringComparison.Ordinal); });
    }

    [Fact]
    public async Task An_authority_that_ends_before_the_certificate_counts_as_its_end()
    {
        using var short_ = new ThrowawayAuthority("Short", DateTimeOffset.UtcNow.AddDays(10).AddHours(1));
        var (cove, installer) = await StartAsync();
        await using var _ = cove;
        var root = await SetUpAsync(cove, installer, short_.Root);
        var request = await AskAsync(root, 201, HttpMethod.Post, Own + "/requests", new { names = new[] { Name }, keyType = "ecdsa-p256" });
        var stored = await AskAsync(root, 201, HttpMethod.Post, Own + "/certificates", new { certificatePem = short_.Sign(request.GetProperty("requestPem").GetString()!) + short_.ChainPem });
        Assert.Contains("\"Short Issuing\" ends", stored.GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
        var id = stored.GetProperty("stored").GetProperty("id").GetGuid();
        var inUse = (await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = id })).GetProperty("inUse");
        Assert.Equal(("expiring", 10, "Short Issuing"), (inUse.GetProperty("judgment").GetString(), inUse.GetProperty("daysLeft").GetInt32(), inUse.GetProperty("endsFirst").GetProperty("subject").GetString()));
        Assert.True(inUse.GetProperty("notAfter").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddDays(290)); // the certificate's own end stays what it is
        var health = await root.GetAsync("/health/certificate");
        Assert.Equal(("expiring", 10), (health.GetProperty("status").GetString(), health.GetProperty("daysLeft").GetInt32()));
        Assert.Equal(short_.Issuing.NotAfter.ToUniversalTime(), cove.Factory.Services.GetRequiredService<Cove.Data.Telemetry.IOwnCertificate>().NotAfter!.Value.UtcDateTime); // the metric and its alert

        await AskAsync(root, 200, HttpMethod.Put, Own + "/assignment", new { certificateId = (Guid?)null });
        cove.Time.Ahead = TimeSpan.FromDays(11);
        Assert.Equal("done", await root.PasswordAsync(Installation.RootName, Installation.Password));
        var refused = await AskAsync(root, 409, HttpMethod.Put, Own + "/assignment", new { certificateId = id });
        Assert.Equal("expired", refused.GetProperty("code").GetString());
        Assert.Contains("\"Short Issuing\"", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_certificate_removed_while_it_is_being_assigned_is_not_found()
    {
        var meanwhile = new ServerCertificateFaultTests.Meanwhile();
        var (cove, installer) = await StartAsync(s => s.ConfigureDbContext<CoveDbContext>(o => o.AddInterceptors(meanwhile)));
        await using var _ = cove;
        var root = await SetUpAsync(cove, installer);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (certificate, pem) = _authority.Issue(key, Name);
        var id = (await AskAsync(root, 201, HttpMethod.Post, Own + "/certificates/brought", new { certificatePem = certificate, keyPem = pem })).GetProperty("stored").GetProperty("id").GetGuid();
        meanwhile.Next = () => cove.SqlAsync($"DELETE FROM \"ServerCertificates\" WHERE \"Id\" = '{id}'");
        Assert.Equal("not_found", (await AskAsync(root, 404, HttpMethod.Put, Own + "/assignment", new { certificateId = id })).GetProperty("code").GetString());
        Assert.Equal("installer", (await AskAsync(root, 200, HttpMethod.Get, Own)).GetProperty("source").GetString());
        Assert.DoesNotContain("serverCertificate.assigned", await cove.AuditTextAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_instance_administrators_reach_it_and_a_site_in_scope_sees_none_of_it()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        // Behind a proxy, as here: requests and trust work, the switch does not exist.
        var page = await root.GetAsync(Own);
        Assert.Equal((false, JsonValueKind.Null, JsonValueKind.Null), (page.GetProperty("answersOnHttps").GetBoolean(), page.GetProperty("source").ValueKind, page.GetProperty("inUse").ValueKind));
        Assert.Equal("none", (await root.GetAsync("/health/certificate")).GetProperty("status").GetString());
        var made = await root.ExpectAsync(201, HttpMethod.Post, Own + "/requests", new { names = new[] { Name }, keyType = "rsa-3072" });
        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        Assert.Equal("no_https", await root.RefusedAsync(409, HttpMethod.Put, Own + "/assignment", new { certificateId = (Guid?)null }));

        await cove.AddPersonAsync(root, "pat.platform", false, Roles.PlatformAdministrator, Roles.IntegrationOperator);
        await cove.AddPersonAsync(root, "ines.instance", instanceAdministrator: true);
        var pat = await cove.SignInAsync("pat.platform");
        var nobody = cove.Open();
        var id = Guid.NewGuid();
        foreach (var (method, path) in new[] { (HttpMethod.Get, Own), (HttpMethod.Post, Own + "/requests"), (HttpMethod.Delete, $"{Own}/requests/{made.GetProperty("id").GetGuid()}"), (HttpMethod.Post, Own + "/certificates"), (HttpMethod.Post, Own + "/certificates/brought"),
            (HttpMethod.Put, Own + "/assignment"), (HttpMethod.Delete, $"{Own}/certificates/{id}"), (HttpMethod.Get, Trust), (HttpMethod.Post, Trust), (HttpMethod.Delete, $"{Trust}/{id}") })
        {
            Assert.Equal("instance_administrator_needed", await pat.RefusedAsync(403, method, path, method == HttpMethod.Get ? null : new { }));
            await nobody.ExpectAsync(401, method, path, method == HttpMethod.Get ? null : new { });
            if (method != HttpMethod.Get) Assert.Equal(HttpStatusCode.Forbidden, (await root.Http.SendAsync(new HttpRequestMessage(method, path) { Content = JsonContent.Create(new { }) })).StatusCode); // no anti-forgery token
        }
        await (await cove.SignInAsync("ines.instance")).GetAsync(Own);

        // As the application's own login, no ORM in the way.
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionStrings.Build(cove.Options.Database)) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        async Task<object?> SqlAsync(string sql) { await using var cmd = new NpgsqlCommand(sql, conn); return await cmd.ExecuteScalarAsync(); }
        Assert.Equal("cove_service", await SqlAsync("SELECT current_user::text"));
        var site = await SqlAsync("SELECT \"Id\" FROM \"Sites\"");
        foreach (var table in ServerCertificateSql.Hidden) Assert.True((long)(await SqlAsync($"SELECT count(*) FROM \"{table}\""))! > 0, table);
        // What is stored is not the key itself.
        Assert.False(((string)(await SqlAsync("SELECT \"KeyProtected\" FROM \"ServerCertificates\""))!).StartsWith("MI", StringComparison.Ordinal));
        await SqlAsync($"SELECT set_config('cove.site_id', '{site}', false)");
        foreach (var table in ServerCertificateSql.Hidden)
        {
            Assert.Equal(0L, await SqlAsync($"SELECT count(*) FROM \"{table}\""));
            Assert.Equal(0L, await SqlAsync($"WITH x AS (DELETE FROM \"{table}\" RETURNING 1) SELECT count(*) FROM x"));
        }
        Assert.Equal(0L, await SqlAsync("WITH x AS (UPDATE \"ServerCertificates\" SET \"KeyProtected\" = 'x' RETURNING 1) SELECT count(*) FROM x"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => SqlAsync("INSERT INTO \"TrustedAuthorities\" (\"Id\", \"CertificatePem\", \"Fingerprint\", \"AddedAt\", \"AddedBy\") VALUES (gen_random_uuid(), 'x', 'x', now(), 'x')"))).SqlState);
        await root.ExpectAsync(204, HttpMethod.Delete, $"{Own}/requests/{made.GetProperty("id").GetGuid()}");
        Assert.Equal(0, (await root.GetAsync(Own)).GetProperty("requests").GetArrayLength());
    }

    /// <summary>A system of the organization, whose certificate its own authority signed. It counts who gets through to it.</summary>
    private sealed class PrivateSystem(WebApplication app, int port) : IAsyncDisposable
    {
        public int Calls;
        public int Port => port;
        public string At(string host = "localhost") => $"https://{host}:{port}";
        public static async Task<PrivateSystem> StartAsync(ThrowawayAuthority authority, string name = "localhost", RequestDelegate? answer = null)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var (certificate, pem) = authority.Issue(key, name);
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseSetting("urls", "");
            builder.WebHost.UseKestrelHttpsConfiguration();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(h =>
            {
                h.ServerCertificate = X509Certificate2.CreateFromPem(certificate, pem);
                h.ServerCertificateChain = [X509CertificateLoader.LoadCertificate(authority.Issuing.RawData)];
            })));
            var app = builder.Build();
            PrivateSystem? made = null;
            app.Run(http => { Interlocked.Increment(ref made!.Calls); if (answer is not null) return answer(http); http.Response.StatusCode = 404; return http.Response.WriteAsync("{}"); });
            await app.StartAsync();
            return made = new PrivateSystem(app, new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port);
        }
        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    [Fact]
    public async Task An_authority_added_in_the_console_counts_from_the_next_call_and_so_does_its_removal()
    {
        await using var cove = await Installation.StartAsync(fx);
        var root = await cove.SetUpAsync();
        await using var system = await PrivateSystem.StartAsync(_authority);
        using var here = new HttpClient(cove.Factory.Services.GetRequiredService<IOutgoingHttp>().Handler());
        using var there = new HttpClient(cove.StartHost().Services.GetRequiredService<IOutgoingHttp>().Handler());
        static async Task<string> TryAsync(HttpClient http, string address)
        {
            try { using var answer = await http.GetAsync(address); return ((int)answer.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture); }
            catch (HttpRequestException e) { return SignInFailure.From(e)?.Reason ?? "?"; }
        }
        const string untrusted = "the identity provider's certificate is not trusted. Add the certificate authority that signed it.";
        Assert.Equal((untrusted, untrusted, 0), (await TryAsync(here, system.At()), await TryAsync(there, system.At()), system.Calls));

        // Not an authority, and one that ends nowhere.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal("not_an_authority", await root.RefusedAsync(422, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem + _authority.Issue(key, Name).CertificatePem }));
        var lone = await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.Issuing.ExportCertificatePem() });
        Assert.Equal("Example Root", lone.GetProperty("items")[0].GetProperty("missingIssuer").GetString());
        Assert.Equal(untrusted, await TryAsync(here, system.At()));

        // The root as well: the call works, here at once and on the other replica within seconds.
        var added = await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        Assert.Equal((1, 2), (added.GetProperty("added").GetInt32(), added.GetProperty("items").GetArrayLength()));
        Assert.All(added.GetProperty("items").EnumerateArray(), a => Assert.Equal((JsonValueKind.Null, "Rowan Root"), (a.GetProperty("missingIssuer").ValueKind, a.GetProperty("addedBy").GetString())));
        Assert.Equal("404", await TryAsync(here, system.At()));
        Assert.True(await SoonAsync(async () => await TryAsync(there, system.At()) == "404"));
        Assert.Equal("already_there", await root.RefusedAsync(409, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem }));

        // Trust in the authority is not trust in any name.
        Assert.Equal("the identity provider's certificate is for another host name.", await TryAsync(here, system.At("127.0.0.1")));
        using var stranger = new ThrowawayAuthority(); // the same names, other keys
        await using var impostor = await PrivateSystem.StartAsync(stranger);
        Assert.Equal((untrusted, 0), (await TryAsync(here, impostor.At()), impostor.Calls));

        // Gone again, although a good connection was open.
        foreach (var a in added.GetProperty("items").EnumerateArray().Where(a => a.GetProperty("subject").GetString() == "Example Root")) await root.ExpectAsync(204, HttpMethod.Delete, $"{Trust}/{a.GetProperty("id").GetGuid()}");
        var before = system.Calls;
        Assert.Equal((untrusted, before), (await TryAsync(here, system.At()), system.Calls));
        Assert.True(await SoonAsync(async () => await TryAsync(there, system.At()) == untrusted));
        var audit = await cove.AuditTextAsync();
        Assert.Contains("\"trustedAuthority.added\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"trustedAuthority.removed\"", audit, StringComparison.Ordinal);
    }

    /// <summary>
    /// A whole sign-in at a provider with a certificate of the organization's own authority. COVE keeps for a while what a provider published, and that it failed: neither may outlive
    /// a change of the list. The address leads to a port of this machine; the name, the certificate and COVE's check of it are as in real life.
    /// </summary>
    [Fact]
    public async Task People_sign_in_at_a_private_provider_from_the_moment_its_authority_is_added_until_it_is_removed()
    {
        const string host = "corp.idp.example.test";
        FakeProviders? idp = null;
        await using var system = await PrivateSystem.StartAsync(_authority, host, async http =>
        {
            using var to = new HttpMessageInvoker(idp!, disposeHandler: false);
            using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), $"https://{http.Request.Host}{http.Request.Path}{http.Request.QueryString}") { Content = new StreamContent(http.Request.Body) };
            if (http.Request.Headers.Authorization.ToString() is { Length: > 0 } token) request.Headers.TryAddWithoutValidation("Authorization", token);
            using var answer = await to.SendAsync(request, http.RequestAborted);
            (http.Response.StatusCode, http.Response.ContentType) = ((int)answer.StatusCode, answer.Content.Headers.ContentType?.ToString());
            await answer.Content.CopyToAsync(http.Response.Body);
        });
        await using var cove = await Installation.StartAsync(fx, toProviders: sp => sp.GetRequiredService<IOutgoingHttp>().Handler(h => h.ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, system.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }));
        idp = cove.Idp;
        var root = await cove.SetUpAsync();
        await root.ExpectAsync(201, HttpMethod.Post, "/api/v1/instance/providers", new { code = "corp", name = "Corp", preset = "other", issuer = FakeProviders.Issuer("corp"), clientId = FakeProviders.ClientId, clientSecret = FakeProviders.Secret, scopes = Array.Empty<string>(), nameClaim = "name", emailClaim = "email", enabled = true });
        var other = cove.StartHost();
        Task<string> SignInAsync(WebApplicationFactory<Program>? on = null) => cove.Open(on).ThroughAsync(cove.Idp, "corp", "eve");

        Assert.Equal(("/?signin=certificate", "/?signin=certificate", 0), (await SignInAsync(), await SignInAsync(other), system.Calls));

        await root.ExpectAsync(201, HttpMethod.Post, Trust, new { certificatePem = _authority.ChainPem });
        Assert.Equal("/", await SignInAsync());
        Assert.True(await SoonAsync(async () => await SignInAsync(other) == "/"));

        // The person is at the provider while the authority goes: the code is not handed over.
        var waiting = cove.Open();
        var (callback, form) = cove.Idp.Authorize((await waiting.SendAsync(HttpMethod.Get, "/auth/login/corp")).Headers.Location!, "eve", []);
        foreach (var a in (await root.GetAsync(Trust)).GetProperty("items").EnumerateArray()) await root.ExpectAsync(204, HttpMethod.Delete, $"{Trust}/{a.GetProperty("id").GetGuid()}");
        var before = system.Calls;
        Assert.Equal("/?signin=certificate", (await waiting.Http.PostAsync(callback, new FormUrlEncodedContent(form))).Headers.Location!.OriginalString);
        Assert.Equal(("/?signin=certificate", before), (await SignInAsync(), system.Calls));
        Assert.True(await SoonAsync(async () => await SignInAsync(other) == "/?signin=certificate"));
    }

    /// <summary>The services as the API and the worker register them, each through its own class, against one system.</summary>
    [Fact]
    public async Task Every_way_out_uses_the_list()
    {
        await using var system = await PrivateSystem.StartAsync(_authority);
        var services = fx.Factory.Services;
        var address = system.At();
        File.WriteAllText(Path.Combine(_dir, "s3"), "made-up");
        var options = new CoveOptions { Database = fx.Options.Database, EvidenceStore = { Kind = "S3", S3Endpoint = address, S3Bucket = "cove-it", S3AccessKeyFile = Path.Combine(_dir, "s3"), S3SecretKeyFile = Path.Combine(_dir, "s3") } };
        await using var withS3 = new ServiceCollection().AddLogging().AddCoveData(options).BuildServiceProvider();
        var notices = (HttpClient)typeof(Notifier).GetField("_http", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(services.GetRequiredService<Notifier>())!;
        var tenable = services.GetServices<ISourceAdapter>().Single(a => a.GetType().Name == "SecurityCenterAdapter");
        var config = JsonSerializer.SerializeToElement(new { baseUrl = address, repositoryIds = new[] { 1 }, accessKeyRef = "relay-reader", secretKeyRef = "relay-reader" });
        using var provider = new HttpClient(services.GetRequiredService<ProviderBackchannel>().Open());
        var ways = new (string Name, Func<Task> Call)[]
        {
            ("sign-in providers", () => provider.GetAsync(address)),
            ("the evidence store", () => withS3.GetRequiredService<S3Client>().GetAsync("a", default)),
            ("notices", () => notices.GetAsync(address)),
            ("Security Center", () => ((IPullAdapter)tenable).TestConnectionAsync(new SourceConnection(config, (_, _) => Task.FromResult<string?>("0123456789abcdef0123456789abcdef")))),
            ("COVE AI", () => services.GetRequiredService<AssistantClient>().AskAsync(new AssistantConnection { Provider = "openai-compatible", BaseUrl = address, Model = "m", ChangedBy = "test" }, "x", [new("user", "x")], default)),
        };
        async Task<int> CallsAsync((string, Func<Task> Call) way)
        {
            var before = system.Calls;
            try { await way.Call(); } catch (Exception e) when (e is HttpRequestException or AssistantException) { }
            return system.Calls - before;
        }
        foreach (var way in ways) Assert.True(await CallsAsync(way) == 0, way.Name + " trusted an unknown authority");

        async Task SetAsync(Func<CoveDbContext, Task> change)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            await change(db);
            (await db.InstanceState.SingleAsync()).CertificatesVersion = Guid.NewGuid();
            await db.SaveChangesAsync();
        }
        var fingerprint = Convert.ToHexStringLower(_authority.Root.GetCertHash(HashAlgorithmName.SHA256));
        await SetAsync(db => { db.TrustedAuthorities.Add(new TrustedAuthority { CertificatePem = _authority.Root.ExportCertificatePem(), Fingerprint = fingerprint, AddedAt = DateTimeOffset.UtcNow, AddedBy = "test" }); return Task.CompletedTask; });
        try { foreach (var way in ways) Assert.True(await SoonAsync(async () => await CallsAsync(way) > 0), way.Name + " does not use the list"); }
        finally { await SetAsync(async db => db.TrustedAuthorities.Remove(await db.TrustedAuthorities.SingleAsync(a => a.Fingerprint == fingerprint))); }
        foreach (var way in ways) Assert.True(await SoonAsync(async () => await CallsAsync(way) == 0), way.Name + " goes on after the removal");
    }
}
