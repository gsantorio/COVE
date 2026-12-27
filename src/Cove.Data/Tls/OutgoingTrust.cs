using System.Diagnostics;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cove.Connectors.Abstractions;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Tls;

public sealed record AddedAuthority(string Sha256, string Name);

/// <summary>
/// The certificate authorities COVE trusts when it calls another system: those of its image and of ./trusted-ca, which .NET checks by itself, and those that
/// an administrator added in the console. A certificate is always checked in full. The console's authorities only get a say when the one thing wrong was
/// the chain, and then the whole check runs again with them; a certificate for another name is never accepted.
/// Read again at most every few seconds, by the call that needs it, so a change needs no restart in the API or in the worker.
/// </summary>
public sealed class OutgoingTrust(IServiceScopeFactory scopes, ILogger<OutgoingTrust> log) : IOutgoingHttp, IDisposable
{
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(3), Limit = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Authorities _now = new(null, []);
    private long _checkedAt;

    /// <summary>One set of authorities. Another set is another object, and so gets connections of its own.</summary>
    private sealed record Authorities(Guid? Version, IReadOnlyList<X509Certificate2> Added);

    public HttpMessageHandler Handler(Action<SocketsHttpHandler>? shape = null) => new Following(this, shape);

    /// <summary>Call it after a change, so that this process uses it at the next call.</summary>
    public void Expire() => Volatile.Write(ref _checkedAt, 0);

    /// <summary>Another value means that the authorities may have changed, so what was learned with the ones before is worth asking again.</summary>
    public async ValueTask<Guid?> VersionAsync(CancellationToken ct) => (await CurrentAsync(ct)).Version;

    /// <summary>The authorities an administrator added as the organization's own, by SHA-256 and common name. Only that they were added; nothing else of the table leaves it.</summary>
    public async ValueTask<IReadOnlyList<AddedAuthority>> AddedAsync(CancellationToken ct) =>
        [.. (await CurrentAsync(ct)).Added.Select(c => new AddedAuthority(ServerCertificates.Fingerprint(c), c.GetNameInfo(X509NameType.SimpleName, false)))];

    private bool Fresh() => Volatile.Read(ref _checkedAt) is var at && at != 0 && Stopwatch.GetElapsedTime(at) < Recheck;

    private async ValueTask<Authorities> CurrentAsync(CancellationToken ct)
    {
        if (Fresh()) return _now;
        await _gate.WaitAsync(ct);
        try
        {
            if (Fresh()) return _now;
            var started = Stopwatch.GetTimestamp();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            try
            {
                await using var scope = scopes.CreateAsyncScope(); // no site is in scope: the table answers only then
                var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
                var version = await db.InstanceState.AsNoTracking().Select(s => s.CertificatesVersion).SingleAsync(limit.Token);
                if (version != _now.Version)
                    _now = new(version, [.. (await db.TrustedAuthorities.AsNoTracking().OrderBy(a => a.AddedAt).Select(a => a.CertificatePem).ToListAsync(limit.Token)).Select(pem => X509Certificate2.CreateFromPem(pem))]);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
            {
                // The last known set stays. Without one, only the authorities of the image are trusted, so nothing is accepted that should not be.
                log.LogWarning("The trusted certificate authorities could not be read: {Error}", e.GetType().Name);
            }
            Volatile.Write(ref _checkedAt, started);
            return _now;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The check for one connection. Throws, with the reason, instead of answering false: SignInFailure tells people which it was.</summary>
    private static bool Accept(Authorities trusted, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || chain is null)
            throw new AuthenticationException($"The remote certificate was not accepted: {errors}.");
        var why = Statuses(chain);
        if (trusted.Added.Count > 0)
        {
            using var again = new X509Chain();
            var policy = again.ChainPolicy;
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.RevocationMode = chain.ChainPolicy.RevocationMode;
            policy.RevocationFlag = chain.ChainPolicy.RevocationFlag;
            policy.DisableCertificateDownloads = true;
            policy.ApplicationPolicy.Add(new Oid(ServerCertificates.ServerAuthentication));
            policy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore); // what the other side sent
            foreach (var one in trusted.Added.Concat(OfThisMachine())) (IsSelfIssued(one) ? policy.CustomTrustStore : policy.ExtraStore).Add(one);
            using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            if (again.Build(leaf)) return true;
            why |= Statuses(again);
        }
        throw new AuthenticationException($"The remote certificate was not accepted because of errors in the certificate chain: {why}.");
    }

    private static X509ChainStatusFlags Statuses(X509Chain chain) => chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status);
    private static bool IsSelfIssued(X509Certificate2 c) => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData);

    /// <summary>The authorities of the image and of ./trusted-ca, so that one of the console can stand below one of them or the other way round.</summary>
    public static List<X509Certificate2> OfThisMachine()
    {
        var found = new List<X509Certificate2>();
        foreach (var name in new[] { StoreName.Root, StoreName.CertificateAuthority })
        {
            using var store = new X509Store(name, StoreLocation.LocalMachine);
            try { store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly); found.AddRange(store.Certificates); }
            catch (CryptographicException) { } // this machine has none
        }
        return found;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// Sends through connections that were made with the present set of authorities. A connection is checked when it is made, and it is used again afterwards; so a new set starts
    /// with new ones. The ones before are not cut: a call may be under way on them. They close when they have been idle for a minute.
    /// </summary>
    private sealed class Following(OutgoingTrust trust, Action<SocketsHttpHandler>? shape) : HttpMessageHandler
    {
        private (Authorities For, HttpMessageInvoker Invoker)? _current;
        private readonly Lock _lock = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = await trust.CurrentAsync(cancellationToken);
            return await Using(now).SendAsync(request, cancellationToken);
        }

        private HttpMessageInvoker Using(Authorities now)
        {
            lock (_lock)
            {
                if (_current is { } known && ReferenceEquals(known.For, now)) return known.Invoker;
                var handler = new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1) };
                shape?.Invoke(handler);
                handler.SslOptions = new SslClientAuthenticationOptions
                {
                    // The framework's own check, but it fetches nothing from addresses that the certificate names: it would do so before anything is trusted.
                    CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
                    RemoteCertificateValidationCallback = (_, certificate, chain, errors) => Accept(now, certificate, chain, errors),
                };
                var made = new HttpMessageInvoker(handler);
                _current = (now, made);
                return made;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) lock (_lock) _current?.Invoker.Dispose();
            base.Dispose(disposing);
        }
    }
}
