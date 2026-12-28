using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Sshd;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Sshd;

public class SshdJournalAdapterTests
{
    private static readonly SshdJournalAdapter Adapter = new();
    private static readonly string Fixture = File.ReadAllText(Repo.Fixture("sshd/journal.jsonl"));
    private const string Good = "WARNING: connection from 198.51.100.50 port 50001 is not using a post-quantum key exchange algorithm: \"curve25519-sha256\"";

    private static string Line(object? message, string program = "sshd-session") =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["__REALTIME_TIMESTAMP"] = "1796731200000000", ["_HOSTNAME"] = "login-01", ["SYSLOG_IDENTIFIER"] = program, ["MESSAGE"] = message }) + "\n";

    [Fact]
    public async Task The_warning_gives_time_server_client_and_algorithm()
    {
        var rows = await Adapter.ReadText(Fixture);
        Assert.Equal(5, rows.Count);
        var flows = rows.Take(3).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        Assert.Equal([("198.51.100.50", 50001, "curve25519-sha256"), ("198.51.100.51", 50002, "ecdh-sha2-nistp256"), ("2001:db8::52", 50003, "curve25519-sha256")],
            flows.Select(f => (f.SourceAddress!, f.SourcePort!.Value, f.SelectedGroup!)));
        Assert.All(flows, f => Assert.Equal(CryptoClass.Classical, AlgorithmRegistry.ClassifyKeyExchange(f.SelectedGroup, f.SelectedGroupId, f.CipherSuiteName).Classification));
        Assert.All(flows, f => Assert.Equal(("login-01.example.test", null, "SSH", "sshd:test"), (f.Sni, f.DestinationPort, f.Protocol, f.Computer)));
        Assert.All(flows, f => Assert.Equal((EvidenceState.Observed, ObservationMethod.EndpointReport, ObservedRole.Server), (f.EvidenceState, f.Method, f.ObservedRole)));
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), flows[0].ObservedAt);
        Assert.Contains(flows[2].Uncertainty, u => u.StartsWith("rekeyed: ", StringComparison.Ordinal));
        Assert.All(rows.Skip(3), r => Assert.Equal(ErrorCodes.UnsupportedSchema, r.Rejection!.Code));
    }

    [Fact]
    public async Task No_user_name_and_nothing_else_of_the_line_is_kept()
    {
        var kept = string.Join('\n', (await Adapter.ReadText(Fixture)).Select(r => r.Record is { } record ? Canonical.Serialize(record) : r.Rejection!.ToString()));
        Assert.Contains("PLANTED", Fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("PLANTED", kept, StringComparison.Ordinal);
        // The address a user name tried to pass for.
        Assert.DoesNotContain("203.0.113.9", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Invalid user " + Good)]
    [InlineData(Good + " and more")]
    [InlineData("WARNING: connection is not using a post-quantum key exchange algorithm: \"curve25519-sha256\"")]
    [InlineData("WARNING: connection from UNKNOWN port 65535 is not using a post-quantum key exchange algorithm: \"curve25519-sha256\"")]
    [InlineData(null)]
    public async Task Any_other_message_is_refused(string? message)
    {
        var rows = await Adapter.ReadText(Line(Good) + Line(message));
        Assert.NotNull(rows[0].Record);
        Assert.NotNull(rows[1].Rejection);
    }

    [Fact]
    public async Task Files_that_are_not_such_a_journal_are_refused()
    {
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadText("Dec 08 12:00:00 login-01 sshd[1]: " + Good + "\n")));
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Adapters.DocumentError(() => Adapter.ReadText(Line("Server listening on 0.0.0.0 port 22."))));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(Fixture[..^20])));
        // The journal writes a message with other bytes as a list of numbers.
        Assert.NotNull((await Adapter.ReadText(Line(Good) + Line(new[] { 87, 65 })))[1].Rejection);
    }
}
