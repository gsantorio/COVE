using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Cove.Api.Auth;

/// <summary>How COVE talks to providers. Tests put their own in its place.</summary>
public sealed class ProviderBackchannel
{
    /// <summary>In COVE it follows the list of trusted authorities, see <see cref="Data.Tls.OutgoingTrust"/>.</summary>
    public required Func<HttpMessageHandler> Handler { get; init; }

    /// <summary>For one client. It sends nothing over plain HTTP, whichever address the provider published for whatever.</summary>
    public HttpMessageHandler Open() => new HttpsOnly { InnerHandler = Handler() };

    private sealed class HttpsOnly : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri?.Scheme == Uri.UriSchemeHttps ? base.SendAsync(request, cancellationToken) : throw new PlainAddressException();
    }
}

/// <summary>The provider published an address without https. A client secret or a token would go there readable for everyone on the way, or COVE would call an inner server for somebody.</summary>
public sealed class PlainAddressException() : Exception("The provider published an address that does not start with https.");

/// <summary>The provider could not be used a moment ago and was not asked again.</summary>
public sealed class ProviderStillFailingException(Exception cause) : Exception("The provider could not be used a moment ago.", cause);

/// <summary>
/// A provider's published settings. They are kept for as long as the framework keeps them. A failure is kept too, for half a minute: the sign-in button and the
/// health page answer strangers, and each of them would otherwise make COVE call an address that does not work.
/// </summary>
public sealed class PublishedSettings(IConfigurationManager<OpenIdConnectConfiguration> inner, TimeProvider clock) : BaseConfigurationManager, IConfigurationManager<OpenIdConnectConfiguration>, IDisposable
{
    public static readonly TimeSpan KeepFailure = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _one = new(1);
    private volatile Tuple<Exception, DateTimeOffset>? _failed;

    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        ThrowIfStillFailing();
        await _one.WaitAsync(cancel); // those who came while it was being asked get the same answer
        try
        {
            ThrowIfStillFailing();
            var found = await inner.GetConfigurationAsync(cancel);
            _failed = null;
            return found;
        }
        catch (Exception e) when (e is not ProviderStillFailingException && !cancel.IsCancellationRequested) { _failed = new(e, clock.GetUtcNow() + KeepFailure); throw; }
        finally { _one.Release(); }
    }

    private void ThrowIfStillFailing()
    {
        if (_failed is { } failed && failed.Item2 > clock.GetUtcNow()) throw new ProviderStillFailingException(failed.Item1);
    }

    public override async Task<BaseConfiguration> GetBaseConfigurationAsync(CancellationToken cancel) => await GetConfigurationAsync(cancel);
    public override void RequestRefresh() => inner.RequestRefresh();
    public void Dispose() => _one.Dispose();
}

/// <summary>
/// The published settings and signing keys that bearer tokens are checked with. The framework keeps them for half a day. When the authorities that COVE trusts change they are
/// asked for again: keys that came from a system whose certificate no longer counts do not count either.
/// </summary>
public sealed class TrustedSettings : BaseConfigurationManager, IConfigurationManager<OpenIdConnectConfiguration>
{
    private readonly Func<ConfigurationManager<OpenIdConnectConfiguration>> _make;
    private readonly Data.Tls.OutgoingTrust _trust;
    private volatile Tuple<Guid?, ConfigurationManager<OpenIdConnectConfiguration>> _now;

    public TrustedSettings(string authority, ProviderBackchannel backchannel, Data.Tls.OutgoingTrust trust)
    {
        var http = new HttpDocumentRetriever(new HttpClient(backchannel.Open()) { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = 10 << 20 }) { RequireHttps = true };
        _make = () => new(authority.TrimEnd('/') + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(), http);
        (_trust, _now) = (trust, Tuple.Create((Guid?)null, _make()));
        UseLastKnownGoodConfiguration = false; // the ones before may be those that count no more
    }

    private async Task<ConfigurationManager<OpenIdConnectConfiguration>> CurrentAsync(CancellationToken cancel)
    {
        var version = await _trust.VersionAsync(cancel);
        // Two at once make two; the later one stays, and each of them is new.
        if (_now is var known && known.Item1 != version) _now = known = Tuple.Create(version, _make());
        return known.Item2;
    }

    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => await (await CurrentAsync(cancel)).GetConfigurationAsync(cancel);
    public override async Task<BaseConfiguration> GetBaseConfigurationAsync(CancellationToken cancel) => await GetConfigurationAsync(cancel);
    public override void RequestRefresh() => _now.Item2.RequestRefresh();
}
