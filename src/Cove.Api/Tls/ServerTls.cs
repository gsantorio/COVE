using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Data.Tls;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Tls;

/// <summary>
/// The certificate this process answers with. Kestrel starts with the one from the installer's file and asks here at each new connection: an assigned one
/// takes its place, from memory. Every replica looks for a change every few seconds, and the one that made the change at once.
/// </summary>
public sealed class ServerTls(IServiceScopeFactory scopes, IDataProtectionProvider protection, IServer server, IConfiguration configuration, IHostEnvironment host, TimeProvider clock, ILogger<ServerTls> log) : BackgroundService, IOwnCertificate
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Assigned? _assigned;
    private volatile Shown? _installer;

    /// <param name="Above">The authorities that COVE sends with it.</param>
    public sealed record Shown(X509Certificate2 Certificate, IReadOnlyList<X509Certificate2> Above);

    /// <param name="Id">Null: none is assigned.</param>
    /// <param name="Context">Null while one is assigned: it cannot be used now, and the installer's file goes on.</param>
    private sealed record Assigned(Guid Version, Guid? Id, SslStreamCertificateContext? Context, Shown? Shown);

    /// <summary>Whether COVE itself answers on HTTPS. Behind an ingress or a proxy it does not, and the certificate is theirs.</summary>
    public bool AnswersOnHttps => server.Features.Get<IServerAddressesFeature>()?.Addresses.Any(a => a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) == true;
    /// <summary>The one in the installer's file, without its key.</summary>
    public Shown? Installer => _installer;
    /// <summary>One is assigned, but its key cannot be read, so COVE answers with the installer's.</summary>
    public bool AssignedIsUnusable => _assigned is { Id: not null, Context: null };
    /// <summary>The assigned certificate that is in use, or null when it is the installer's.</summary>
    public Guid? InUseId => _assigned is { Context: not null } one ? one.Id : null;
    public Shown? InUse => !AnswersOnHttps ? null : _assigned?.Shown ?? _installer;
    /// <summary>When browsers begin to refuse it: it or an authority above it has ended.</summary>
    public DateTimeOffset? NotAfter => InUse is { } one ? ServerCertificates.To(Ending(one)) : null;

    /// <summary>For Kestrel, at each new connection.</summary>
    public void Choose(SslServerAuthenticationOptions options)
    {
        if ((options.ServerCertificateContext?.TargetCertificate ?? options.ServerCertificate as X509Certificate2) is { } own && !ReferenceEquals(own, _installer?.Certificate))
            _installer = new(own, options.ServerCertificateContext?.IntermediateCertificates.ToList() ?? []);
        if (_assigned?.Context is { } context) options.ServerCertificateContext = context;
    }

    // ---------- Keys ----------

    private IDataProtector Protector(Guid row) => protection.CreateProtector("cove.server-certificate.key.v1", row.ToString());

    /// <summary>The key, encrypted for this row alone.</summary>
    public string Protect(Guid row, AsymmetricAlgorithm key)
    {
        var clear = key.ExportPkcs8PrivateKey();
        try { return Convert.ToBase64String(Protector(row).Protect(clear)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    /// <summary>The same key for another row.</summary>
    public string? ProtectAgain(ServerCertificate from, Guid to)
    {
        if (Clear(from) is not { } clear) return null;
        try { return Convert.ToBase64String(Protector(to).Protect(clear)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private byte[]? Clear(ServerCertificate row)
    {
        try { return Protector(row.Id).Unprotect(Convert.FromBase64String(row.KeyProtected)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    /// <summary>What a connection needs, or null when the key cannot be read: a database that was moved without its key ring.</summary>
    /// <param name="pem">The certificate and its chain, when it is not in the row yet.</param>
    public SslStreamCertificateContext? Open(ServerCertificate row, string? pem = null)
    {
        if (Clear(row) is not { } clear) return null;
        try
        {
            var all = new X509Certificate2Collection();
            all.ImportFromPem(pem ?? row.CertificatePem);
            var own = ServerCertificates.WithKey(all[0], clear);
            all.RemoveAt(0);
            // Offline: COVE asks no address that a certificate names.
            return SslStreamCertificateContext.Create(own, all, offline: true);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or NotSupportedException) { return null; }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    // ---------- Following the database ----------

    public async Task RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); // no site is in scope: the tables answer only then
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var state = await db.InstanceState.AsNoTracking().Select(s => new { s.CertificatesVersion, s.ServerCertificateId }).SingleAsync(ct);
            // One that could not be used is tried again each time: the key ring may have been out of reach for a moment, or made by another replica just now.
            var failed = AssignedIsUnusable && _assigned!.Id == state.ServerCertificateId;
            if (!failed && _assigned is { } known && known.Version == state.CertificatesVersion) return;
            if (!failed && state.ServerCertificateId == _assigned?.Id && _assigned is { } same) { _assigned = same with { Version = state.CertificatesVersion }; return; }
            SslStreamCertificateContext? context = null;
            Shown? shown = null;
            if (state.ServerCertificateId is { } id)
            {
                var row = await db.ServerCertificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
                context = row is null ? null : Open(row);
                if (context is not null) shown = Read(row!.CertificatePem!);
                if (context is null && failed) return; // said already
                if (context is null) log.LogError("The certificate assigned in the console cannot be used: this server's key ring does not open its key. COVE answers with the certificate from the installer's file, and keeps trying.");
                else log.LogInformation("COVE answers with the certificate {Fingerprint} from now on.", ServerCertificates.Fingerprint(context.TargetCertificate));
            }
            else if (_assigned?.Id is not null) log.LogInformation("COVE answers with the certificate from the installer's file from now on.");
            _assigned = new(state.CertificatesVersion, state.ServerCertificateId, context, shown);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Before Kestrel takes the first connection. A database that is slow to answer does not hold the start up for long.</summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (configuration["Kestrel:Certificates:Default:Path"] is { Length: > 0 } path)
        {
            // Kestrel reads the file itself and refuses to start without it. This is only to know it before anyone connects.
            try { _installer = Read(await File.ReadAllTextAsync(Path.Combine(host.ContentRootPath, path), cancellationToken)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException) { }
        }
        await TryAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(Every, stoppingToken); }
            catch (OperationCanceledException) { return; }
            await TryAsync(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task TryAsync(TimeSpan limit, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(limit);
        try
        {
            // A database that waits for its update may lack what is read here. DatabaseVersion says so, once.
            await using (var scope = scopes.CreateAsyncScope())
                if (await scope.ServiceProvider.GetRequiredService<DatabaseVersion>().CurrentAsync(bounded.Token) == DatabaseFit.DatabaseOlder) return;
            await RefreshAsync(bounded.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException) { log.LogWarning("COVE could not read which certificate it should answer with: {Error}. It goes on with the one it has.", e.GetType().Name); }
        catch (OperationCanceledException) { }
    }

    // ---------- In words ----------

    /// <summary>A certificate and the authorities after it, as they are stored.</summary>
    public static Shown Read(string pem)
    {
        var all = new X509Certificate2Collection();
        all.ImportFromPem(pem);
        return all.Count == 0 ? throw new CryptographicException("There is no certificate here.") : new(all[0], [.. all.Skip(1)]);
    }

    /// <summary>The one whose end is the end of all: the certificate, or an authority above it.</summary>
    private static X509Certificate2 Ending(Shown one) => ServerCertificates.EndsFirst(one.Certificate, one.Above) ?? one.Certificate;
    public static int DaysLeft(Shown one, DateTimeOffset now) => ServerCertificates.DaysLeft(Ending(one), now);

    /// <summary>What to say about a certificate first. In this order, because the first one is the reason a browser gives.</summary>
    /// <param name="address">The host in the browser's address. Null: not asked about.</param>
    public static string Judge(Shown one, string? address, DateTimeOffset now) =>
        ServerCertificates.To(Ending(one)) <= now ? "expired"
        : ServerCertificates.From(one.Certificate) > now ? "notYetValid"
        : address is not null && !ServerCertificates.Covers(one.Certificate, address) ? "otherAddress"
        : ServerCertificates.IsSelfSigned(one.Certificate) ? "selfSigned"
        : DaysLeft(one, now) < ServerCertificates.ExpiringDays ? "expiring"
        : "fine";

    /// <summary>For scripts and probes that hold no session: nothing here that a connection would not show.</summary>
    public HealthDto Health()
    {
        if (InUse is not { } one) return new("none", null, null, null);
        var (now, selfSigned) = (clock.GetUtcNow(), ServerCertificates.IsSelfSigned(one.Certificate));
        var judgment = Judge(one, null, now);
        // Self-signed says nothing about the end, so the two are told apart here.
        var status = judgment == "selfSigned" ? DaysLeft(one, now) < ServerCertificates.ExpiringDays ? "expiring" : "ok" : judgment == "fine" ? "ok" : judgment;
        return new(status, DaysLeft(one, now), InUseId is null ? "installer" : "console", selfSigned);
    }

    /// <param name="Status">ok, expiring (fewer than 30 days left), expired, notYetValid, or none where COVE does not answer on HTTPS.</param>
    public sealed record HealthDto(string Status, int? DaysLeft, string? Source, bool? SelfSigned);

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }
}
