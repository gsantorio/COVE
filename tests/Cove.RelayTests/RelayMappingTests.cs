using Cove.Connectors.Abstractions;
using Cove.Connectors.Relay;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.RelayTests;

/// <summary>Row mapping without a database.</summary>
public sealed class RelayMappingTests
{
    private const string Run = "1796104800000000-7011-510011";
    private static readonly string Fingerprint = new('a', 64);
    private static readonly RelayRowMapper Mapper = new(new Guid("5b0c7e52-1f0e-4d1c-9a57-c0fe00000001"), AdapterLimits.Default);

    private static Dictionary<string, object?> Connection() => new()
    {
        ["id"] = 7L,
        ["run_id"] = Run,
        ["flow_id"] = 3L,
        ["computer_name"] = "ws-011",
        ["first_us"] = 1796112312104211L,
        ["last_us"] = 1796112314104336L,
        ["source_address"] = "192.0.2.11",
        ["source_port"] = 50001L,
        ["destination_address"] = "198.51.100.20",
        ["destination_port"] = 443L,
        ["tls_version"] = 772L,
        ["tls_name"] = "TLS 1.3",
        ["cipher_id"] = 4866L,
        ["cipher_name"] = "TLS_AES_256_GCM_SHA384",
        ["sni"] = "payroll.example.test",
        ["state"] = "hellos_observed",
        ["group_name"] = "X25519MLKEM768",
        ["authentication"] = "Encrypted; unknown",
        ["certificate_sha256"] = "",
        ["alert"] = "",
        ["transport"] = "TCP",
        ["handshake_confirmation"] = "Not confirmed by endpoint",
        ["crypto_json"] = """{"transport":"TCP","offered_groups":"X25519MLKEM768, X25519, 0x2A2A","selected_group_id":4588}""",
    };

    private static Dictionary<string, object?> Event(string detail) => new()
    {
        ["id"] = "event-1",
        ["run_id"] = Run,
        ["computer_name"] = "ws-011",
        ["timestamp_us"] = 1796112312146211L,
        ["provider"] = "Example reporter",
        ["kind"] = "TLS endpoint",
        ["result"] = "Endpoint reported handshake completion",
        ["peer"] = "payroll.example.test",
        ["port"] = 443L,
        ["protocol"] = "TLS 1.3",
        ["cipher"] = "TLS_AES_256_GCM_SHA384",
        ["detail_json"] = detail,
    };

    private static AdapterRow Map(string table, Dictionary<string, object?> row, long revision = 5) =>
        Mapper.Map(RelayTable.Find(table)!, new RelayRow(row), revision,
            [.. RelayTable.Find(table)!.Keys.Select(k => row.GetValueOrDefault(k.Name)?.ToString() ?? "")], 0);

    private static T Accept<T>(string table, Dictionary<string, object?> row, long revision = 5) where T : NormalizedRecord
    {
        var mapped = Map(table, row, revision);
        Assert.Null(mapped.Rejection);
        return Assert.IsType<T>(mapped.Record);
    }

    [Fact]
    public void Flow_keeps_offers_and_revision()
    {
        var flow = Accept<FlowRecord>("connections", Connection());
        Assert.Equal(["X25519MLKEM768", "X25519", "0x2A2A"], flow.OfferedGroups);
        Assert.Equal(("X25519MLKEM768", "0x11EC"), (flow.SelectedGroup, flow.SelectedGroupId));
        Assert.Equal(("5", 5L, "source"), (flow.SourceRevision, flow.RevisionOrder, flow.RevisionMethod));
        Assert.Equal("cipherazzi.connections@5:7", flow.RowLocator);
        Assert.Equal(HandshakeCompletion.Unconfirmed, flow.HandshakeCompletion);
        Assert.Contains(CaptureQualityFlag.EncryptedAuthentication, flow.CaptureQuality);
        Assert.DoesNotContain(flow.Uncertainty, u => u.Contains("publish", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Digest_covers_offers_but_not_the_revision()
    {
        var flow = Accept<FlowRecord>("connections", Connection());
        Assert.Equal(flow.ContentDigest, Accept<FlowRecord>("connections", Connection(), 9).ContentDigest);
        var other = Connection();
        other["crypto_json"] = """{"transport":"TCP","offered_groups":"X25519","selected_group_id":4588}""";
        Assert.NotEqual(flow.ContentDigest, Accept<FlowRecord>("connections", other).ContentDigest);
    }

    [Fact]
    public void Non_tls_protocol_name_stays_verbatim()
    {
        var row = Connection();
        row["tls_name"] = "SSH 2.0";
        row["tls_version"] = null;
        var flow = Accept<FlowRecord>("connections", row);
        Assert.Equal("SSH 2.0", flow.Protocol);
        Assert.Null(flow.ProtocolVersion);
        Assert.DoesNotContain(CaptureQualityFlag.PartialNegotiation, flow.CaptureQuality);
    }

    [Theory]
    [InlineData("not json", false)]
    [InlineData("[1]", false)]
    [InlineData(null, false)]
    [InlineData("oversized", true)]
    public void Unreadable_metadata_keeps_the_flow_and_its_indexed_confirmation(string? json, bool truncated)
    {
        var row = Connection();
        row["crypto_json"] = json == "oversized" ? "{\"a\":\"" + new string('x', RelayTable.MaxJsonCharacters) + "\"}" : json;
        row["handshake_confirmation"] = "Endpoint confirmed completion";
        var flow = Accept<FlowRecord>("connections", row);
        Assert.Equal((HandshakeCompletion.EndpointConfirmed, "TCP"), (flow.HandshakeCompletion, flow.Transport));
        Assert.Contains(CaptureQualityFlag.MetadataUnavailable, flow.CaptureQuality);
        Assert.Equal(truncated, flow.CaptureQuality.Contains(CaptureQualityFlag.Truncated));
        Assert.Empty(flow.OfferedGroups);
        Assert.Contains(flow.Uncertainty, u => u.StartsWith("offeredGroups:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("run_id", null, ErrorCodes.MissingField)]
    [InlineData("run_id", " ", ErrorCodes.MissingField)]
    [InlineData("flow_id", -4L, ErrorCodes.InvalidValue)]
    [InlineData("flow_id", "SENTINEL", ErrorCodes.InvalidValue)]
    [InlineData("computer_name", null, ErrorCodes.MissingField)]
    [InlineData("first_us", long.MaxValue, ErrorCodes.InvalidValue)]
    [InlineData("destination_port", 65536L, ErrorCodes.InvalidValue)]
    [InlineData("certificate_sha256", "SENTINEL", ErrorCodes.InvalidValue)]
    [InlineData("crypto_json", "{\"offered_groups\":\"a\",\"offered_groups\":\"SENTINEL\"}", ErrorCodes.MalformedRow)]
    [InlineData("crypto_json", "{\"offered_groups\":[\"SENTINEL\"]}", ErrorCodes.InvalidValue)]
    [InlineData("crypto_json", "{\"endpoint_confirmations\":\"SENTINEL\"}", ErrorCodes.InvalidValue)]
    [InlineData("source_process", 1.5, ErrorCodes.InvalidValue)]
    public void Bad_values_are_refused_without_being_repeated(string column, object? value, string code)
    {
        var row = Connection();
        row[column] = value;
        var mapped = Map("connections", row);
        Assert.Equal(code, mapped.Rejection?.Code);
        Assert.DoesNotContain("SENTINEL", mapped.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_key_is_not_repeated_in_the_locator()
    {
        var mapped = Map("certificates", new() { ["sha256"] = "SENTINEL", ["metadata_json"] = "{}" });
        Assert.Equal(ErrorCodes.InvalidValue, mapped.Rejection!.Code);
        Assert.DoesNotContain("SENTINEL", mapped.Dump(), StringComparison.Ordinal);
        Assert.StartsWith("cipherazzi.certificates@5:sha256-", mapped.RowLocator, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($$"""{"matched_run_id":"{{Run}}","matched_flow_id":3}""", "3")]
    [InlineData("""{"matched_run_id":"another-run","matched_flow_id":3}""", null)]
    [InlineData("""{"matched_flow_id":3}""", null)]
    [InlineData("""{"correlation":"Exact socket, process lifetime, timing, and parameters"}""", null)]
    public void Correlation_needs_the_collectors_own_match(string detail, string? flow)
    {
        var report = Accept<EndpointReportRecord>("endpoint_events", Event(detail));
        Assert.Equal(flow, report.CorrelatedFlowId);
        Assert.Equal(flow is null ? 1 : 0, report.Uncertainty.Count(u => u.StartsWith("correlatedFlowId:", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("server_certificates", 0, "serverLeaf", "payroll.example.test")]
    [InlineData("server_certificates", 1, "intermediate", "payroll.example.test")]
    [InlineData("client_certificates", 0, "clientLeaf", null)]
    public void Endpoint_certificate_role_comes_from_the_reports_chains(string chain, int position, string role, string? host)
    {
        var others = string.Concat(Enumerable.Repeat($"\"{new string('b', 64)}\",", position));
        var row = Event($$"""{"role":"client","matched_run_id":"{{Run}}","matched_flow_id":3,"{{chain}}":[{{others}}"{{Fingerprint}}"]}""");
        (row["event_id"], row["sha256"]) = ("event-1", Fingerprint);
        var use = Accept<CertificateUseRecord>("endpoint_certificates", row);
        Assert.Equal((role, position, host), (use.Role, use.ChainPosition, use.Hostname));
        Assert.Equal((ObservationMethod.EndpointReport, "3", "event-1"), (use.Method, use.FlowId, use.EndpointEventId));
    }

    [Fact]
    public void Endpoint_certificate_without_a_stated_chain_is_refused()
    {
        var row = Event("{}");
        (row["event_id"], row["sha256"]) = ("event-1", Fingerprint);
        Assert.Equal((ErrorCodes.MissingField, "role"), (Map("endpoint_certificates", row).Rejection!.Code, Map("endpoint_certificates", row).Rejection!.Field));
    }

    [Fact]
    public void Certificate_carries_public_metadata_only()
    {
        var record = Accept<CertificateRecord>("certificates", new()
        {
            ["sha256"] = Fingerprint.ToUpperInvariant(),
            ["metadata_json"] = """{"subject":"C=US, O=\"Example, Inc.\", CN=payroll.example.test","issuer":"CN=Example CA","serial":"0A","not_before_us":1788220800000000,"not_after_us":1819756800000000,"public_key_type":"RSA","public_key_bits":3072,"signature_algorithm":"sha256RSA","dns_names":["payroll.example.test","bad\u0007name"],"unlisted":"SENTINEL"}""",
        });
        Assert.Equal((Fingerprint, "payroll.example.test", "Example CA", "0A"), (record.Sha256, record.SubjectCommonName, record.IssuerCommonName, record.SerialNumber));
        Assert.Equal(("RSA", 3072, "sha256RSA"), (record.SubjectKeyAlgorithm, record.SubjectKeyBits, record.SignatureAlgorithm));
        Assert.Equal(["payroll.example.test"], record.SubjectAlternativeNames);
        Assert.Contains(record.Uncertainty, u => u.StartsWith("subjectAlternativeNames:", StringComparison.Ordinal));
        Assert.Equal("observed", record.Origin);
        Assert.Null(record.ObservedAt);
        Assert.DoesNotContain("SENTINEL", Canonical.Serialize(record), StringComparison.Ordinal);
    }

    [Fact]
    public void Certificate_with_unreadable_metadata_keeps_its_fingerprint_and_contradictory_dates_are_withheld()
    {
        var bare = Accept<CertificateRecord>("certificates", new() { ["sha256"] = Fingerprint, ["metadata_json"] = "oops" });
        Assert.Null(bare.SubjectCommonName);
        Assert.Contains(bare.Uncertainty, u => u.StartsWith("certificate:", StringComparison.Ordinal));
        var reversed = Accept<CertificateRecord>("certificates", new() { ["sha256"] = Fingerprint, ["metadata_json"] = """{"not_before_us":2000000,"not_after_us":1000000}""" });
        Assert.Equal((null, null), (reversed.NotBefore, reversed.NotAfter));
    }

    [Theory]
    [InlineData("CN=host", "host")]
    [InlineData("C=US, O=\"Example, CN=Fake\", CN=real", "real")]
    [InlineData("CN=\"a \"\"quoted\"\" name\"", "a \"quoted\" name")]
    [InlineData("CN=first + OU=x, CN=last", "last")]
    [InlineData("CN=a+b", "a+b")]
    [InlineData("O=only", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Common_name_is_read_from_the_recorded_name(string? name, string? expected) =>
        Assert.Equal(expected, DistinguishedName.CommonName(name));

    [Fact]
    public void Queries_only_select_and_never_name_certificate_bytes_or_packet_data()
    {
        foreach (var sql in RelayTable.All.SelectMany(t => new[] { t.PageSql(false), t.PageSql(true) }))
        {
            Assert.StartsWith("SELECT ", sql, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"(?i)\b(insert|update|delete|merge|create|alter|drop|exec|into|der|nolock)\b|\*|;", sql);
        }
    }
}
