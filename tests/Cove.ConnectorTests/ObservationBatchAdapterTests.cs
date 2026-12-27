using System.Text.Json.Nodes;
using Cove.Connectors.Observations;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests;

public class ObservationBatchAdapterTests
{
    private static readonly ObservationBatchAdapter Adapter = new();
    private static readonly string Example = File.ReadAllText(Repo.Fixture("payroll/west/observations-flow-042.json"));

    private static string Record(Action<JsonObject> change)
    {
        var batch = JsonNode.Parse(Example)!;
        change(batch["records"]![0]!.AsObject());
        return batch.ToJsonString();
    }

    [Fact]
    public async Task Documented_example_maps_to_the_expected_flow()
    {
        var flow = (await Adapter.ReadText(Example)).Single<FlowRecord>();
        Assert.Equal(("west-lab/flow-042", "cove:west-lab", "-", "flow-042"), (flow.NativeKey, flow.Lineage, flow.RunId, flow.FlowId));
        Assert.Equal(("1", "source", 1L), (flow.SourceRevision, flow.RevisionMethod, flow.RevisionOrder));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), flow.ObservedAt);
        Assert.Null(flow.OriginalOffset);
        Assert.Equal(("ws-017", "java.exe"), (flow.Computer, flow.SourceProcess!.Name));
        Assert.Equal(("payroll.example.test", 443), (flow.Sni, flow.DestinationPort));
        Assert.Equal(("TCP", "TLS", "1.3"), (flow.Transport, flow.Protocol, flow.ProtocolVersion));
        Assert.Equal("X25519", flow.SelectedGroup);
        Assert.Equal((HandshakeCompletion.Unknown, PeerVerification.Unknown), (flow.HandshakeCompletion, flow.PeerVerification));
        Assert.Equal((EvidenceState.Observed, ObservationMethod.Packet), (flow.EvidenceState, flow.Method));
        Assert.Null(flow.HandshakeSignature);
        Assert.Equal("$.records[0]", flow.RowLocator);
    }

    [Fact]
    public async Task A_new_batch_id_does_not_change_the_record()
    {
        var original = (await Adapter.ReadText(Example)).Single<FlowRecord>();
        var again = (await Adapter.ReadText(Example.Replace("payroll-west-20261201-01", "another-batch"))).Single<FlowRecord>();
        Assert.Equal(Canonical.Serialize(original), Canonical.Serialize(again));
    }

    [Theory]
    [InlineData("function", "issuerSignature", ErrorCodes.InvalidValue)]
    [InlineData("evidenceState", "Observed", ErrorCodes.InvalidValue)]
    [InlineData("method", "guess", ErrorCodes.InvalidValue)]
    [InlineData("handshakeCompletion", "yes", ErrorCodes.InvalidValue)]
    [InlineData("peerVerification", "yes", ErrorCodes.InvalidValue)]
    [InlineData("observedAt", "2026-12-01T15:00:00", ErrorCodes.InvalidValue)]
    [InlineData("observedAt", "2026-12-01T15:00:00.12345678Z", ErrorCodes.InvalidValue)]
    [InlineData("observedAt", null, ErrorCodes.MissingField)]
    [InlineData("client", null, ErrorCodes.MissingField)]
    [InlineData("server", null, ErrorCodes.MissingField)]
    [InlineData("revision", null, ErrorCodes.MissingField)]
    public async Task Invalid_records_are_rejected(string field, string? value, string code)
    {
        var rejection = Assert.Single(await Adapter.ReadText(Record(r => r[field] = value))).Rejection!;
        Assert.Equal((code, field), (rejection.Code, rejection.Field));
    }

    [Fact]
    public async Task Offsets_and_precision_are_preserved()
    {
        var flow = (await Adapter.ReadText(Record(r => r["observedAt"] = "2026-12-01T17:30:00.1234567+02:30"))).Single<FlowRecord>();
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero).AddTicks(1_234_567), flow.ObservedAt);
        Assert.Equal("+02:30", flow.OriginalOffset);
    }

    [Fact]
    public async Task A_missing_group_is_unknown_with_a_reason()
    {
        var flow = (await Adapter.ReadText(Record(r => r.Remove("selectedGroup")))).Single<FlowRecord>();
        Assert.Null(flow.SelectedGroup);
        Assert.Contains(flow.Uncertainty, r => r.StartsWith("selectedGroup:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_envelope_must_be_complete_and_come_first()
    {
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Adapters.DocumentError(() => Adapter.ReadText("""{"records":[]}""")));
        Assert.Equal(ErrorCodes.MissingField, await Adapters.DocumentError(() => Adapter.ReadText("""{"schema":"cove.observations/1","records":[],"sourceId":"a","batchId":"b"}""")));
        Assert.Equal(ErrorCodes.MissingField, await Adapters.DocumentError(() => Adapter.ReadText("""{"schema":"cove.observations/1","sourceId":"a","batchId":"b"}""")));
        Assert.Empty(await Adapter.ReadText("""{"schema":"cove.observations/1","sourceId":"a","batchId":"b","records":[]}"""));
    }
}
