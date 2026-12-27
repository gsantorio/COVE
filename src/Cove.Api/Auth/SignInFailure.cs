using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Cove.Api.Auth;

/// <summary>
/// Why a sign-in at the identity provider did not work: a code the sign-in page turns into a sentence for the person,
/// and a sentence for the log that says what to look at. Exception messages never reach the log (JsonLogFormatter), so
/// without this both would see only "unexpected error".
/// </summary>
/// <param name="Repeated">The provider was not asked again: the log has the reason from the last time already.</param>
public sealed record SignInFailure(string Code, string Reason, bool Repeated = false)
{
    /// <summary>Null when the cause is not one of the known ones; the general error handling then applies.</summary>
    /// <param name="address">Where the provider's address is set, for the log.</param>
    public static SignInFailure? From(Exception? failure, string address = "Cove__Identity__Authority") =>
        failure is ProviderStillFailingException { InnerException: var first } ? Cause(first, address) is { } known ? known with { Repeated = true } : null : Cause(failure, address);

    private static SignInFailure? Cause(Exception? failure, string address)
    {
        var chain = new List<Exception>();
        for (var e = failure; e is not null && chain.Count < 10; e = e.InnerException) chain.Add(e);

        // The framework refuses a plain address of the signing keys by itself, before anything is sent, with a general exception and this number.
        if (chain.Exists(e => e is PlainAddressException || e is ArgumentException && e.Message.StartsWith("IDX20108", StringComparison.Ordinal)))
            return new("settings", "the identity provider's published settings name an address without https, and nothing is sent there.");
        if (chain.OfType<AuthenticationException>().FirstOrDefault() is { } tls)
            return new("certificate",
                tls.Message.Contains("NameMismatch", StringComparison.Ordinal) ? "the identity provider's certificate is for another host name."
                : tls.Message.Contains("NotTimeValid", StringComparison.Ordinal) ? "the identity provider's certificate, or one above it, is out of date, or this host's clock is wrong."
                : "the identity provider's certificate is not trusted. Add the certificate authority that signed it.");
        if (chain.Exists(e => e is SocketException or TaskCanceledException or HttpRequestException))
            return new("unreachable", "the identity provider cannot be reached. Check its name, its port and the network from this server.");
        if (chain.OfType<OpenIdConnectProtocolException>().FirstOrDefault() is { } refused)
        {
            // The provider's error code comes from outside: only a plain word is repeated.
            var code = refused.Data["error"] as string;
            if (code is null or { Length: 0 or > 64 } || !code.All(c => char.IsAsciiLetterLower(c) || c == '_')) code = "no code given";
            return code == "access_denied"
                ? new("again", "the identity provider did not let this person in (access_denied).")
                : new("settings", $"the identity provider refused the sign-in request ({code}). Check the client ID, the client secret and the registered redirect address.");
        }
        if (chain.Exists(e => e is SecurityTokenInvalidLifetimeException or SecurityTokenExpiredException or SecurityTokenNotYetValidException))
            return new("settings", "the identity provider's token is outside its valid time. Check the clocks of both hosts.");
        if (chain.Exists(e => e is SecurityTokenInvalidIssuerException))
            return new("settings", $"the identity provider names a different issuer than {address}.");
        if (chain.Exists(e => e is SecurityTokenException))
            return new("settings", "the identity provider's token could not be accepted.");
        if (chain.Exists(e => e is IOException or System.Text.Json.JsonException))
            return new("settings", $"there are no sign-in settings at the address in {address}. Check the whole address, path included.");
        // Correlation or state is missing: the page was left open, sent twice, or opened in another browser.
        if (chain.Exists(e => e is AuthenticationFailureException))
            return new("again", "the answer from the identity provider does not belong to a sign-in that was started here, or it came too late.");
        return null;
    }

    /// <summary>Logs the reason and sends the person back to the sign-in page, which says it in plain words.</summary>
    public void Answer(HttpContext http, string? authority)
    {
        http.RequestServices.GetRequiredService<ILogger<SignInFailure>>().Log(Repeated ? LogLevel.Debug : LogLevel.Warning, "Sign-in at {Authority} failed: {Reason}", authority, Reason);
        http.Response.Redirect("/?signin=" + Code);
    }
}
