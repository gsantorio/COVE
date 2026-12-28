using Cove.Connectors.Abstractions;
using Cove.Connectors.CloudTrail;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.CloudTrail;

public class CloudTrailAdapterTests
{
    private static readonly CloudTrailAdapter Adapter = new();
    private static readonly string Fixture = File.ReadAllText(Repo.Fixture("cloudtrail/cloudtrail.json"));

    private static string Event(string tls = """{"tlsVersion":"TLSv1.3","cipherSuite":"TLS_AES_128_GCM_SHA256","clientProvidedHostHeader":"kms.us-west-2.amazonaws.com","keyExchange":"x25519"}""",
        string agent = "aws-cli/2.40.1 md/x", string address = "198.51.100.1", string time = "2026-12-08T09:00:00Z") =>
        $$"""{"eventTime":"{{time}}","eventSource":"kms.amazonaws.com","sourceIPAddress":"{{address}}","userAgent":"{{agent}}","tlsDetails":{{tls}}}""";

    private static Task<List<AdapterRow>> Read(params string[] events) => Adapter.ReadText($$"""{"Records":[{{string.Join(',', events)}}]}""");
    private static async Task<FlowRecord> Flow(string text) => (await Read(text)).Single<FlowRecord>();
    private static string Host(string name) => $$"""{"tlsVersion":"TLSv1.3","cipherSuite":"TLS_AES_128_GCM_SHA256","clientProvidedHostHeader":"{{name}}","keyExchange":"x25519"}""";

    [Fact]
    public async Task A_log_file_gives_who_connected_to_which_service_with_which_key_exchange()
    {
        var rows = await Adapter.ReadText(Fixture);
        Assert.Equal(8, rows.Count);
        var flows = rows.Take(7).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        Assert.Equal(["X25519MLKEM768", "x25519", "x25519", "x25519", null, null, "x25519"], flows.Select(f => f.SelectedGroup));
        Assert.Equal([CryptoClass.Hybrid, CryptoClass.Classical, CryptoClass.Classical, CryptoClass.Classical, CryptoClass.Classical, CryptoClass.Unknown, CryptoClass.Classical],
            flows.Select(f => AlgorithmRegistry.ClassifyKeyExchange(f.SelectedGroup, f.SelectedGroupId, f.CipherSuiteName).Classification));
        var safe = flows[0];
        Assert.Equal(("198.51.100.40", "kms.us-west-2.amazonaws.com", 443, "aws-sdk-java/2.30.22"), (safe.SourceAddress, safe.Sni, safe.DestinationPort, safe.SourceProcess?.Name));
        Assert.Equal(("TLS 1.3", "1.3", "TLS_AES_256_GCM_SHA384"), (safe.Protocol, safe.ProtocolVersion, safe.CipherSuiteName));
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 9, 5, 0, TimeSpan.Zero), safe.ObservedAt);
        Assert.Equal(("cloudtrail:test", null), (safe.Computer, safe.DestinationAddress));
        // The service itself says the call arrived. It saw no more of the client than an address and what the client says of itself.
        Assert.Equal((EvidenceState.Observed, ObservationMethod.EndpointReport, HandshakeCompletion.EndpointConfirmed, ObservedRole.Unknown), (safe.EvidenceState, safe.Method, safe.HandshakeCompletion, safe.ObservedRole));
        Assert.Null(flows[4].SourceProcess);
        // AWS leaves TLS details out when its own service made the call. The row is counted, with the reason.
        Assert.Equal((ErrorCodes.MissingField, "tlsDetails"), (rows[7].Rejection!.Code, rows[7].Rejection!.Field));
    }

    [Fact]
    public async Task Calls_of_one_client_in_one_hour_are_one_entry()
    {
        var flows = (await Adapter.ReadText(Fixture)).Select(r => r.Record).OfType<FlowRecord>().ToList();
        Assert.Equal((flows[1].NativeKey, flows[1].ContentDigest, flows[1].ObservedAt), (flows[2].NativeKey, flows[2].ContentDigest, flows[2].ObservedAt));
        Assert.NotEqual(flows[1].NativeKey, flows[3].NativeKey);
        // Anything that tells two clients apart keeps them apart.
        var different = (await Read(Event(), Event(address: "198.51.100.2"), Event(agent: "aws-cli/2.41.0"), Event(Host("sts.amazonaws.com")))).Select(r => r.Record!.NativeKey);
        Assert.Equal(4, different.Distinct().Count());
    }

    [Fact]
    public async Task Who_made_the_call_and_with_what_never_leaves_the_adapter()
    {
        var rows = await Adapter.ReadText(Fixture);
        var kept = string.Join('\n', rows.Select(r => r.Record is { } record ? Canonical.Serialize(record) : r.Rejection!.ToString()));
        Assert.Contains("PLANTED", Fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("planted", kept, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("111122223333", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("Decrypt", kept, StringComparison.Ordinal);
        Assert.Contains(((FlowRecord)rows[0].Record!).Uncertainty, u => u.StartsWith("identity: ", StringComparison.Ordinal));
        Assert.All(Adapter.Describe().FieldAllowlist, field => Assert.DoesNotContain("userIdentity", field, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("aws-cli/2.40.1 md/awscrt#0.27", "aws-cli/2.40.1")]
    [InlineData("[aws-cli/1.16.0 Python/3.6]", "aws-cli/1.16.0")]
    [InlineData("Boto3/1.40.0", "Boto3/1.40.0")]
    [InlineData("AWS Internal", null)]
    [InlineData("lambda.amazonaws.com", null)]
    [InlineData("backup-111122223333/1.0", null)]
    [InlineData("tool/1.0-111122223333", null)]
    [InlineData("AEXAMPLEEXAMPLE12345/1.0", null)]
    [InlineData("someone@example.test/1.0", null)]
    [InlineData("", null)]
    public async Task Only_a_program_and_its_version_are_kept_of_the_user_agent(string agent, string? kept) =>
        Assert.Equal(kept, (await Flow(Event(agent: agent))).SourceProcess?.Name);

    [Theory]
    [InlineData("KMS.us-west-2.amazonaws.com", "kms.us-west-2.amazonaws.com", 443)]
    [InlineData("vpce-1.kms.us-west-2.vpce.amazonaws.com:8443", "vpce-1.kms.us-west-2.vpce.amazonaws.com", 8443)]
    [InlineData("point-111122223333.s3-accesspoint.us-west-2.amazonaws.com", "s3-accesspoint.us-west-2.amazonaws.com", 443)]
    [InlineData("111122223333", "kms.amazonaws.com", 443)]
    [InlineData("a name with spaces", "kms.amazonaws.com", 443)]
    [InlineData("", "kms.amazonaws.com", 443)]
    public async Task The_service_is_named_without_an_account_number(string header, string host, int port)
    {
        var flow = await Flow(Event(Host(header)));
        Assert.Equal((host, port), (flow.Sni, flow.DestinationPort));
    }

    [Fact]
    public async Task A_client_without_an_address_and_a_name_nobody_knows_stay_unknown()
    {
        var flow = await Flow(Event("""{"tlsVersion":"TLSv9","keyExchange":"future-group-7"}""", address: "cloudformation.amazonaws.com"));
        Assert.Null(flow.SourceAddress);
        Assert.DoesNotContain("cloudformation", Canonical.Serialize(flow), StringComparison.Ordinal);
        Assert.Equal((null, "future-group-7"), (flow.ProtocolVersion, flow.SelectedGroup));
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyKeyExchange(flow.SelectedGroup, null, flow.CipherSuiteName).Classification);
    }

    [Fact]
    public async Task Rows_and_files_that_cannot_be_read_are_refused()
    {
        var rows = await Read(Event(), Event(time: "yesterday"), "7", Event(tls: "\"x\""));
        Assert.NotNull(rows[0].Record);
        Assert.All(rows.Skip(1), r => Assert.NotNull(r.Rejection));
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Adapters.DocumentError(() => Adapter.ReadText("""{"events":[]}""")));
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadText("[]")));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(Fixture[..^40])));
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadAll(new MemoryStream([0x1f, 0x8b, 8, 0]))));
        var resumed = await Adapter.ReadText(Fixture, resumeAfter: 1);
        Assert.Equal([2, 3, 4, 5, 6, 7], resumed.Select(r => r.Offset));
        // The first call of the hour is still the one that counts.
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 9, 10, 0, TimeSpan.Zero), resumed[0].Record!.ObservedAt);
    }
}
