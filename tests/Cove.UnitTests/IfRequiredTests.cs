using Cove.Connectors.Readiness;
using Cove.Connectors.TlsScan;
using Cove.Data.Queries;

namespace Cove.UnitTests;

public class IfRequiredTests
{
    private static DateTimeOffset At(int hour) => new(2026, 12, 1, hour, 0, 0, TimeSpan.Zero);
    private static IfRequired.Connection Safe(int hour) => new(true, "TLS 1.3", At(hour));
    private static IfRequired.Connection Classical(int hour, string? version = "TLS 1.3") => new(false, version, At(hour));
    private static string Judge(bool tls13, IfRequired.Connection[] here, bool program = true, int? elsewhere = null, int? since = 0, int? without = null) =>
        IfRequired.Judge(tls13, here, program, new(Hour(elsewhere), Hour(without)), Hour(since)).Verdict;
    private static DateTimeOffset? Hour(int? hour) => hour is { } h ? At(h) : null;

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
        Assert.Equal("keep", Judge(false, [Classical(1)], elsewhere: 2));
        // Without a program, what was seen elsewhere may be another one.
        Assert.Equal("notKnown", Judge(false, [Classical(1)], program: false, elsewhere: 2));
        Assert.Equal("notKnown", Judge(false, [Safe(1), Classical(2)], program: false));
    }

    [Fact]
    public void A_client_that_went_without_since_cannot_be_judged()
    {
        // Fallen back: whatever was quantum-safe on this client may be gone.
        Assert.Equal("notKnown", Judge(false, [Safe(1), Classical(2)]));
        Assert.Equal("notKnown", Judge(true, [Safe(1), Classical(2, "TLS 1.2")]));
        // Classical in TLS 1.3 says nothing against TLS 1.3.
        Assert.Equal("keep", Judge(true, [Safe(1), Classical(2)]));
        // Updated since, both in one hour, and back and forth with a quantum-safe one last.
        Assert.Equal("keep", Judge(false, [Classical(1), Safe(2)]));
        Assert.Equal("keep", Judge(false, [Classical(2), Safe(2)]));
        Assert.Equal("keep", Judge(false, [Safe(1), Classical(2), Safe(3)]));
        // What nobody could read speaks neither for nor against it.
        Assert.Equal("keep", Judge(false, [Safe(1), new(false, null, At(2), Unread: true)]));
        // The same for another server: older than what it did here, or anywhere else.
        Assert.Equal("notKnown", Judge(false, [Classical(3)], elsewhere: 2));
        Assert.Equal("notKnown", Judge(false, [Classical(1)], elsewhere: 2, without: 3));
        Assert.Equal("notKnown", Judge(false, [Safe(1), new(false, "TLS 1.3", null)]));
    }

    [Fact]
    public void The_line_says_when_it_was_last_used()
    {
        var fell = IfRequired.Judge(false, [Safe(1), Classical(2)], true, null, null);
        Assert.Equal(At(1), fell.LastMet);
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("Used quantum-safe key exchange Dec 1, not since.", IfRequired.Dated(fell.Reason, [fell.LastMet], now));
        Assert.Equal("Used quantum-safe key exchange between Dec 1 and Dec 20, not since.", IfRequired.Dated(fell.Reason, [At(1), At(1).AddDays(19), At(1).AddDays(4)], now));
        Assert.Equal("Used quantum-safe key exchange Dec 1, 2026, not since.", IfRequired.Dated(fell.Reason, [fell.LastMet], now.AddDays(10)));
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
        Assert.Equal("notKnown", Judge(tls13, [Classical(5, "TLS 1.2")], elsewhere: 6));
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
