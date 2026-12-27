using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using Cove.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Cove.IntegrationTests;

/// <summary>
/// A sign-in that fails has a reason for the person and one for the log. The exceptions are shaped as they were seen
/// with a real provider; tests/install/idp/run.sh checks the same against one. No database is needed here.
/// </summary>
public sealed class SignInFailureTests
{
    private static InvalidOperationException Settings(Exception? cause) => new("IDX20803", new IOException("IDX20804", cause));
    private static HttpRequestException Tls(string why) => new("The SSL connection could not be established", new AuthenticationException("The remote certificate is invalid: " + why));
    private static OpenIdConnectProtocolException Provider(string? error)
    {
        var e = new OpenIdConnectProtocolException("text from outside");
        if (error is not null) e.Data["error"] = error;
        return e;
    }

    public static TheoryData<Exception, string, string> Known => new()
    {
        { Settings(Tls("UntrustedRoot")), "certificate", "is not trusted" },
        { Settings(Tls("RemoteCertificateNameMismatch")), "certificate", "another host name" },
        { Settings(Tls("NotTimeValid")), "certificate", "out of date" },
        { Settings(new HttpRequestException("refused", new SocketException(111))), "unreachable", "cannot be reached" },
        { Settings(new TaskCanceledException()), "unreachable", "cannot be reached" },
        { Settings(null), "settings", "Cove__Identity__Authority" },
        { Provider("invalid_request"), "settings", "(invalid_request)" },
        { Provider("access_denied"), "again", "access_denied" },
        { new AuthenticationFailureException("wrapped", new SecurityTokenInvalidIssuerException("x")), "settings", "a different issuer" },
        { new SecurityTokenExpiredException("x"), "settings", "clocks" },
        { new SecurityTokenInvalidAudienceException("x"), "settings", "token" },
        { new AuthenticationFailureException("Correlation failed."), "again", "too late" },
    };

    [Theory]
    [MemberData(nameof(Known))]
    public void A_known_cause_gets_a_code_and_a_plain_reason(Exception cause, string code, string words)
    {
        var failure = SignInFailure.From(cause);
        Assert.NotNull(failure);
        Assert.Equal(code, failure.Code);
        Assert.Contains(words, failure.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("text from outside", failure.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad\r\nline")]
    [InlineData("Bearer abc.def")]
    public void A_provider_error_code_that_is_not_a_plain_word_is_not_repeated(string? error) =>
        Assert.Contains("(no code given)", SignInFailure.From(Provider(error))!.Reason, StringComparison.Ordinal);

    [Fact]
    public void Anything_else_is_left_to_the_general_error_handling()
    {
        Assert.Null(SignInFailure.From(null));
        Assert.Null(SignInFailure.From(new InvalidOperationException("a fault of COVE's own")));
    }
}
