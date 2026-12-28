using Cove.Connectors.Readiness;
using Cove.Connectors.TlsScan;
using Cove.Data.Queries;

namespace Cove.UnitTests;

public class IfRequiredTests
{
    private static DateTimeOffset At(int hour) => new(2026, 12, 1, hour, 0, 0, TimeSpan.Zero);
    private static IfRequired.Connection Safe(int hour) => new(true, "TLS 1.3", At(hour));
    private static IfRequired.Connection Classical(int hour, string? version = "TLS 1.3") => new(false, version, At(hour));
    private static string Judge(bool tls13, IfRequired.Connection[] here, bool program = true, bool elsewhere = false, int? since = 0) =>
        IfRequired.Judge(tls13, here, program, elsewhere, since is { } hour ? At(hour) : null).Verdict;

    [Fact]
    public void What_a_client_used_every_time_it_keeps()
    {
        Assert.Equal("keep", Judge(false, [Safe(1), Safe(2)], program: false));
        Assert.Equal("keep", Judge(true, [Classical(1)], program: false));
    }

    [Fact]
    public void A_classical_choice_alone_never_decides()
    {
        Assert.Equal("notKnown", Judge(false, [Classical(1)]));
        Assert.Equal("keep", Judge(false, [Classical(1)], elsewhere: true));
        // Without a program, what was seen elsewhere may be another one.
        Assert.Equal("notKnown", Judge(false, [Classical(1)], program: false, elsewhere: true));
        Assert.Equal("keep", Judge(false, [Safe(1), Classical(2)]));
        Assert.Equal("notKnown", Judge(false, [Safe(1), Classical(2)], program: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_older_version_is_lost_only_where_the_server_already_spoke_the_newer_one(bool tls13)
    {
        Assert.Equal("lose", Judge(tls13, [Classical(5, "TLS 1.2")], since: 4));
        Assert.Equal("notKnown", Judge(tls13, [Classical(5, "TLS 1.2")], since: 6));
        Assert.Equal("notKnown", Judge(tls13, [Classical(5, "TLS 1.2")], since: null));
        // One connection whose version nobody recorded leaves it open, and so does a newer version with another server.
        Assert.Equal("notKnown", Judge(tls13, [Classical(5, "TLS 1.2"), Classical(6, null)]));
        Assert.Equal("notKnown", Judge(tls13, [Classical(5, "TLS 1.2")], elsewhere: true));
        // Updated since, or gone back.
        Assert.Equal("keep", Judge(tls13, [Classical(5, "TLS 1.2"), Safe(6)]));
        Assert.Equal("notKnown", Judge(tls13, [Safe(5), Classical(6, "TLS 1.2")]));
    }

    private const string Context = "COVE TLS scan diver 5 (OpenSSL 3.5.0) opened TLS handshakes to 10.0.0.1 port 443 from inside 10.0.0.0/24, offering one key-exchange group at a time. Tested: X25519MLKEM768, X25519, secp256r1. Other groups were not tested. No name was sent.";

    [Fact]
    public void Only_a_full_list_shows_that_a_server_requires_quantum_safe()
    {
        Assert.Equal("required", ClassicalFallback.Of(TlsScanAdapter.SshPlugin, ["mlkem768x25519-sha256", "sntrup761x25519-sha512"], null).State);
        Assert.Equal("alsoClassical", ClassicalFallback.Of(TlsScanAdapter.SshPlugin, ["mlkem768x25519-sha256", "curve25519-sha256"], null).State);
        Assert.Equal("notKnown", ClassicalFallback.Of(TlsScanAdapter.SshPlugin, ["mlkem768x25519-sha256", "made-up-method"], null).State);
        // A TLS test tries some groups and never a client with TLS 1.2 only, so all of them refused is still not "required".
        var refused = ClassicalFallback.Of(TlsScanAdapter.GroupsPlugin, ["X25519MLKEM768"], Context);
        Assert.Equal("notKnown", refused.State);
        Assert.Equal(["X25519", "secp256r1"], refused.Refused);
        Assert.Equal(["X25519"], ClassicalFallback.Of(TlsScanAdapter.GroupsPlugin, ["X25519MLKEM768", "X25519"], Context).Accepted);
    }

    [Fact]
    public void A_scan_that_did_not_try_classical_says_not_tested()
    {
        Assert.Same(ClassicalFallback.NotTested, ClassicalFallback.Of(TlsScanAdapter.GroupsPlugin, ["X25519MLKEM768"], Context.Replace(", X25519, secp256r1", "", StringComparison.Ordinal)));
        Assert.Same(ClassicalFallback.NotTested, ClassicalFallback.Of(TlsScanAdapter.GroupsPlugin, ["X25519MLKEM768"], null));
        // Another scanner lists what it found quantum-safe, not what it tried.
        Assert.Same(ClassicalFallback.NotTested, ClassicalFallback.Of("277653", ["X25519MLKEM768"], Context));
    }
}
