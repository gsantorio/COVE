using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Cipherazzi;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests;

public class PublisherJsonlAdapterTests
{
    private static readonly PublisherJsonlAdapter Adapter = new();
    private static readonly string[] Baseline = File.ReadAllLines(Repo.Fixture("payroll/west/cipherazzi-baseline-a.jsonl"));

    private static string Event(string type, Action<JsonObject>? change = null)
    {
        var node = Baseline.Select(l => JsonNode.Parse(l)!.AsObject()).First(e => (string)e["type"]! == type);
        change?.Invoke(node);
        return node.ToJsonString();
    }

    private static string Connection(Action<JsonObject> payload) => Event("connection", e => payload(e["payload"]!.AsObject()));
    private static JsonObject Evidence(JsonObject payload) => payload["evidence"]!.AsObject();
    private static async Task<FlowRecord> Flow(Action<JsonObject> payload) => (await Adapter.ReadText(Connection(payload))).Single<FlowRecord>();

    [Fact]
    public async Task Connection_maps_every_documented_field()
    {
        var flow = (await Adapter.ReadText(Baseline[0])).Single<FlowRecord>();
        Assert.Equal($"{flow.Lineage}/{flow.RunId}/{flow.FlowId}", flow.NativeKey);
        Assert.Equal(("12", "source", 12L), (flow.SourceRevision, flow.RevisionMethod, flow.RevisionOrder));
        Assert.Equal("line:1", flow.RowLocator);
        Assert.Equal("ws-011", flow.Computer);
        // 08:05:12.104211 with every microsecond kept.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 5, 12, TimeSpan.Zero).AddTicks(1_042_110), flow.ObservedAt);
        Assert.Equal(flow.ObservedAt, flow.FirstSeen);
        Assert.Equal(TimeSpan.FromTicks(20_001_250), flow.LastSeen - flow.FirstSeen);
        Assert.Equal(("192.0.2.11", 50001, "198.51.100.20", 443), (flow.SourceAddress, flow.SourcePort, flow.DestinationAddress, flow.DestinationPort));
        Assert.Equal(("TCP", "TLS 1.3", "1.3", "payroll.example.test"), (flow.Transport, flow.Protocol, flow.ProtocolVersion, flow.Sni));
        Assert.Equal(("0x1302", "TLS_AES_256_GCM_SHA384"), (flow.CipherSuiteId, flow.CipherSuiteName));
        Assert.Equal(("X25519MLKEM768", "0x11EC"), (flow.SelectedGroup, flow.SelectedGroupId));
        Assert.Equal(("AES-256-GCM", 256), (flow.Encryption, flow.KeyBits));
        Assert.Equal(64, flow.CertificateSha256!.Length);
        Assert.Equal(new ProcessRef("java.exe", @"C:\Program Files\Payroll Client\bin\java.exe", 6011), flow.SourceProcess);
        Assert.Null(flow.DestinationProcess);
        Assert.Null(flow.Authentication);
        Assert.Null(flow.HandshakeSignature);
        Assert.Null(flow.Alpn);
        Assert.Equal(ObservedRole.Client, flow.ObservedRole);
        Assert.Equal((HandshakeCompletion.EndpointConfirmed, PeerVerification.Verified), (flow.HandshakeCompletion, flow.PeerVerification));
        Assert.Equal((EvidenceState.Observed, ObservationMethod.Packet), (flow.EvidenceState, flow.Method));
        Assert.Equal([CaptureQualityFlag.EncryptedAuthentication, CaptureQualityFlag.ProcessBestEffort], flow.CaptureQuality);
    }

    [Fact]
    public async Task Truncated_negotiation_stays_unknown_and_flagged()
    {
        var flow = (await Adapter.ReadText(Baseline.Single(l => l.Contains("\"ws-020\"") && l.Contains("\"connection\"")))).Single<FlowRecord>();
        Assert.Null(flow.SelectedGroup);
        Assert.Null(flow.SelectedGroupId);
        Assert.Equal(HandshakeCompletion.Unconfirmed, flow.HandshakeCompletion);
        Assert.Contains(CaptureQualityFlag.Truncated, flow.CaptureQuality);
        Assert.Contains(CaptureQualityFlag.PartialNegotiation, flow.CaptureQuality);
        Assert.Contains(flow.Uncertainty, r => r.StartsWith("selectedGroup:", StringComparison.Ordinal));
        Assert.Contains(flow.Uncertainty, r => r.StartsWith("handshakeCompletion:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Endpoint confirmed completion", null, "", "endpointConfirmed")]
    [InlineData("Endpoint confirmed completion", null, "handshake_failure", "endpointConfirmed")]
    [InlineData("Endpoint confirmed failure", null, "", "failed")]
    [InlineData("Conflicting endpoint outcomes", null, "", "unknown")]
    [InlineData("Not confirmed by endpoint", null, "", "unconfirmed")]
    [InlineData("Not confirmed by endpoint", null, "handshake_failure", "failed")]
    [InlineData("Not confirmed by endpoint", null, "close_notify", "unconfirmed")]
    [InlineData("Endpoint reported encryption", """[{"success":true,"protocol":"Raw"}]""", "", "unconfirmed")]
    [InlineData("Some later wording", null, "", "unconfirmed")]
    [InlineData(null, """[{"success":true}]""", "", "endpointConfirmed")]
    [InlineData(null, """[{"success":false}]""", "", "failed")]
    [InlineData(null, """[{"success":true},{"success":false}]""", "", "unknown")]
    [InlineData("Not confirmed by endpoint", """[{"success":true}]""", "", "unknown")]
    [InlineData(null, null, "", "unconfirmed")]
    public async Task Only_a_matched_endpoint_report_confirms_completion(string? summary, string? reports, string alert, string expected)
    {
        var flow = await Flow(p =>
        {
            Evidence(p)["handshake_confirmation"] = summary;
            Evidence(p)["endpoint_confirmations"] = reports is null ? null : JsonNode.Parse(reports);
            p["alert"] = alert;
        });
        Assert.Equal(expected, flow.HandshakeCompletion);
        Assert.Equal(expected == "endpointConfirmed", !flow.Uncertainty.Any(r => r.StartsWith("handshakeCompletion:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Client_offer_without_a_server_selection_has_unknown_completion()
    {
        var flow = await Flow(p =>
        {
            foreach (var name in new[] { "cipher_id", "cipher_name", "group_name", "tls_version", "evidence" }) p.Remove(name);
            p["state"] = "client_hello_only";
        });
        Assert.Equal(HandshakeCompletion.Unknown, flow.HandshakeCompletion);
        Assert.Contains(CaptureQualityFlag.PartialNegotiation, flow.CaptureQuality);
    }

    [Theory]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":1}]""", "verified")]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":0}]""", "notVerified")]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":-1}]""", "unknown")]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":true}]""", "verified")]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":1},{"success":true,"local_role":"Server","peer_verified":0}]""", "verified")]
    [InlineData("""[{"success":true,"local_role":"Client","peer_verified":1},{"success":true,"local_role":"Client","peer_verified":0}]""", "unknown")]
    public async Task Peer_verification_uses_the_clients_decision(string reports, string expected) =>
        Assert.Equal(expected, (await Flow(p => Evidence(p)["endpoint_confirmations"] = JsonNode.Parse(reports))).PeerVerification);

    [Theory]
    [InlineData(true, false, "client")]
    [InlineData(false, true, "server")]
    [InlineData(true, true, "unknown")]
    [InlineData(false, false, "unknown")]
    public async Task Role_follows_the_locally_attributed_process(bool source, bool destination, string expected)
    {
        var flow = await Flow(p =>
        {
            (p["source_process"], p["source_path"], p["source_pid"]) = (source ? "java.exe" : "", "", null);
            (p["destination_process"], p["destination_path"], p["destination_pid"]) = (destination ? "httpd.exe" : "", "", null);
        });
        Assert.Equal(expected, flow.ObservedRole);
        Assert.Equal(source || destination, flow.CaptureQuality.Contains(CaptureQualityFlag.ProcessBestEffort));
    }

    [Fact]
    public async Task Legacy_key_exchange_without_a_group_is_not_a_partial_negotiation()
    {
        var flow = await Flow(p =>
        {
            (p["tls_version"], p["protocol"], p["group_name"], p["key_exchange"], p["authentication"]) = (0x0303, "TLS 1.2", "", "RSA", "RSA");
            Evidence(p)["selected_group_id"] = null;
        });
        Assert.Equal(("1.2", "RSA", "RSA"), (flow.ProtocolVersion, flow.KeyExchange, flow.Authentication));
        Assert.DoesNotContain(CaptureQualityFlag.PartialNegotiation, flow.CaptureQuality);
        Assert.Null(flow.SelectedGroup);
    }

    [Fact]
    public async Task Pre_shared_key_sessions_are_flagged()
    {
        var flow = await Flow(p => (p["key_exchange"], p["authentication"]) = ("PSK + X25519", "PSK selected"));
        Assert.Contains(CaptureQualityFlag.ResumedSession, flow.CaptureQuality);
        Assert.Contains(flow.Uncertainty, r => r.StartsWith("session:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Protocols_other_than_tls_keep_their_upstream_name()
    {
        var flow = await Flow(p => (p["protocol"], p["tls_version"], p["cipher_id"], p["group_name"], p["state"]) = ("SSH 2.0", null, null, "curve25519-sha256", "ssh_kex_selection"));
        Assert.Equal("SSH 2.0", flow.Protocol);
        Assert.Null(flow.ProtocolVersion);
        Assert.DoesNotContain(CaptureQualityFlag.PartialNegotiation, flow.CaptureQuality);
    }

    [Fact]
    public async Task Hostile_text_is_withheld_and_the_flow_still_counts()
    {
        var flow = await Flow(p => (p["sni"], p["source_address"]) = ("a.example.test\r\n<132>1 forged", "not-an-address"));
        Assert.Null(flow.Sni);
        Assert.Null(flow.SourceAddress);
        Assert.DoesNotContain("forged", Canonical.Serialize(flow));
        Assert.Contains(flow.Uncertainty, r => r.StartsWith("payload.sni:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Endpoint_health_and_policy_events_map_to_their_own_records()
    {
        var report = (await Adapter.ReadText(Event("endpoint"))).Single<EndpointReportRecord>();
        Assert.Equal($"{report.Lineage}/{report.RunId}/endpoint/{report.EventId}", report.NativeKey);
        Assert.Equal((true, true, "X25519MLKEM768"), (report.Success, report.PeerVerified, report.SelectedGroup));
        Assert.Null(report.SignatureScheme);
        Assert.Null(report.CorrelatedFlowId);

        var health = (await Adapter.ReadText(Baseline.Single(l => l.Contains("\"ws-020\"") && l.Contains("\"health\"")))).Single<CaptureHealthRecord>();
        Assert.Equal((3L, 1L, 0L), (health.Counters["capture_lost"], health.Counters["truncated"], health.Counters["queue_lost"]));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), health.StartedAt);
        Assert.Null(health.StoppedAt);

        var policy = (await Adapter.ReadText(Event("policy"))).Single<UpstreamPolicyRecord>();
        Assert.Equal(("Require hybrid key exchange", "Violation", 1, "1"), (policy.PolicyName, policy.Status, policy.IssueCount, policy.FlowId));
        Assert.Equal(["Violation: Classical key exchange selected"], policy.Issues);
    }

    [Fact]
    public async Task Endpoint_result_text_is_never_turned_into_an_outcome()
    {
        var report = (await Adapter.ReadText(Event("endpoint", e => e["payload"]!.AsObject().Remove("evidence")))).Single<EndpointReportRecord>();
        Assert.Null(report.Success);
        Assert.Equal("Endpoint reported handshake completion", report.Result);
    }

    [Fact]
    public async Task Digest_ignores_delivery_identity_and_follows_content()
    {
        var original = await Flow(_ => { });
        var redelivered = (await Adapter.ReadText(Event("connection", e => (e["id"], e["revision"]) = (new string('A', 64), 99)))).Single<FlowRecord>();
        Assert.Equal(original.ContentDigest, redelivered.ContentDigest);
        Assert.NotEqual(original.SourceRevision, redelivered.SourceRevision);
        Assert.NotEqual(original.ContentDigest, (await Flow(p => p["group_name"] = "X25519")).ContentDigest);
    }

    [Theory]
    [InlineData("flow_id", "\"7\"", ErrorCodes.InvalidValue)]
    [InlineData("flow_id", "1.5", ErrorCodes.InvalidValue)]
    [InlineData("flow_id", "null", ErrorCodes.MissingField)]
    [InlineData("destination_port", "70000", ErrorCodes.InvalidValue)]
    [InlineData("first_us", "-1", ErrorCodes.InvalidValue)]
    [InlineData("first_us", "9223372036854775807", ErrorCodes.InvalidValue)]
    [InlineData("certificate_sha256", "\"abc\"", ErrorCodes.InvalidValue)]
    [InlineData("sni", "[]", ErrorCodes.InvalidValue)]
    [InlineData("sni", "\"\\ud800\"", ErrorCodes.InvalidValue)]
    [InlineData("evidence", "7", ErrorCodes.InvalidValue)]
    public async Task Payload_types_and_ranges_are_checked(string field, string value, string code)
    {
        // Spliced as text because JsonNode cannot hold a lone surrogate.
        var line = Connection(p => p[field] = "@@").Replace("\"@@\"", value);
        var rejection = Assert.Single(await Adapter.ReadText(line)).Rejection!;
        Assert.Equal((code, "payload." + field), (rejection.Code, "payload." + rejection.Field!.Split('.')[^1]));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("database_id")]
    [InlineData("revision")]
    [InlineData("type")]
    [InlineData("timestamp_us")]
    [InlineData("computer")]
    [InlineData("payload")]
    public async Task Envelope_fields_are_required(string field)
    {
        var rejection = Assert.Single(await Adapter.ReadText(Event("connection", e => e.Remove(field)))).Rejection!;
        Assert.Equal((ErrorCodes.MissingField, field), (rejection.Code, rejection.Field));
    }

    [Theory]
    [InlineData("not json", ErrorCodes.MalformedDocument)]
    [InlineData("[1]", ErrorCodes.MalformedDocument)]
    [InlineData("{\"schema\":\"other.event/1\"}", ErrorCodes.UnsupportedSchema)]
    [InlineData("{\"id\":\"x\"}", ErrorCodes.UnsupportedSchema)]
    public async Task A_file_of_another_kind_is_refused(string first, string code) =>
        Assert.Equal(code, await Adapters.DocumentError(() => Adapter.ReadText(first + "\n" + Baseline[0] + "\n")));

    [Fact]
    public async Task Duplicate_property_names_are_refused()
    {
        var line = Baseline[0].Insert(1, "\"computer\":\"other\",");
        Assert.Equal(ErrorCodes.MalformedRow, (await Adapter.ReadText(Baseline[0] + "\n" + line + "\n"))[1].Rejection!.Code);
    }

    [Fact]
    public async Task Blank_lines_crlf_and_a_byte_order_mark_are_tolerated()
    {
        var rows = await Adapter.ReadText("\uFEFF\r\n" + Baseline[0] + "\r\n\r\n" + Baseline[1]);
        Assert.Equal([(0L, "line:2"), (1L, "line:4")], rows.Select(r => (r.Offset, r.RowLocator)));
        Assert.All(rows, r => Assert.NotNull(r.Record));
    }

    [Fact]
    public async Task Limits_apply_to_lines_records_strings_depth_and_size()
    {
        var two = Baseline[0] + "\n" + Baseline[1] + "\n";
        var limits = AdapterLimits.Default;
        Assert.All(await Adapter.ReadText(two, limits: limits with { MaxLineBytes = 200 }), r => Assert.Equal(ErrorCodes.LimitExceeded, r.Rejection!.Code));
        Assert.Equal(ErrorCodes.LimitExceeded, (await Adapter.ReadText(two, limits: limits with { MaxStringLength = 32 }))[0].Rejection!.Code);
        Assert.Equal(ErrorCodes.LimitExceeded, (await Adapter.ReadText(two, limits: limits with { MaxJsonDepth = 2 }))[0].Rejection!.Code);
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(two, limits: limits with { MaxRecords = 1 })));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(two, limits: limits with { MaxBytes = 500 })));
    }

    [Fact]
    public async Task Manifest_digest_is_checked_at_the_end()
    {
        var text = Baseline[0] + "\n";
        var good = Canonical.Sha256Hex(Encoding.UTF8.GetBytes(text));
        Assert.Single(await Adapter.ReadText(text, Adapters.Manifest() with { ExpectedSha256 = good, ExpectedRecords = 1 }));
        Assert.Equal(ErrorCodes.InterruptedTransfer,
            await Adapters.DocumentError(() => Adapter.ReadText(text, Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) })));
    }

    [Fact]
    public async Task Rows_are_yielded_while_the_file_is_still_arriving()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Baseline[0] + "\n", 2000)));
        var stream = new TrickleStream(content, 700);
        await using var rows = Adapter.ReadAsync(stream, Adapters.Manifest(), AdapterLimits.Default).GetAsyncEnumerator();
        for (var row = 1; row <= 50; row++)
        {
            Assert.True(await rows.MoveNextAsync());
            Assert.InRange(stream.Served, 0, (row * (Baseline[0].Length + 1)) + 700);
        }
        Assert.InRange(stream.LargestRequest, 1, 64 * 1024);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1000)]
    public async Task Chunking_does_not_change_the_result(int chunk)
    {
        var content = Encoding.UTF8.GetBytes("\uFEFF" + Baseline[0].Replace("java.exe", "jävä€😀.exe") + "\r\n" + Baseline[1]);
        var whole = await Adapter.ReadAll(new MemoryStream(content));
        var pieces = await Adapter.ReadAll(new TrickleStream(content, chunk));
        Assert.Equal(whole.Select(r => Canonical.Serialize(r.Record!)), pieces.Select(r => Canonical.Serialize(r.Record!)));
    }

    [Fact]
    public async Task Registered_databases_can_be_enforced()
    {
        const string Options = """{"databaseIds":["00000000000000000000000000000001"]}""";
        Assert.Empty(Adapter.ValidateConfig(JsonDocument.Parse(Options).RootElement));
        Assert.Equal(ErrorCodes.SourceIdentityChanged, Assert.Single(await Adapter.ReadText(Baseline[0], Adapters.Manifest(Options))).Rejection!.Code);
        Assert.Empty(Adapter.ValidateConfig(null));
        Assert.Single(Adapter.ValidateConfig(JsonDocument.Parse("""{"databaseIds":["x"]}""").RootElement));
        Assert.Single(Adapter.ValidateConfig(JsonDocument.Parse("""{"unexpected":1}""").RootElement));
        Assert.Single(Adapter.ValidateConfig(JsonDocument.Parse("[]").RootElement));
    }
}
