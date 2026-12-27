using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Zeek;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Zeek;

public class ZeekLogAdapterTests
{
    private static readonly ZeekLogAdapter Adapter = new();
    private static readonly string Tsv = File.ReadAllText(Repo.Fixture("zeek/ssl.tsv"));
    private static readonly string Json = File.ReadAllText(Repo.Fixture("zeek/ssl.jsonl"));
    private const string Row = """{"ts":1795143600.5,"uid":"C1","id.orig_h":"198.51.100.1","id.orig_p":5000,"id.resp_h":"192.0.2.1","id.resp_p":443,"version":"TLSv13","cipher":"TLS_AES_128_GCM_SHA256","curve":"x25519","server_name":"a.example.test","resumed":false,"established":true}""";

    private static async Task<FlowRecord> Flow(string line) => (await Adapter.ReadText(line + "\n")).Single<FlowRecord>();

    private static async Task<RowRejection> Refused(string line)
    {
        // A good first line, so that the row and not the document is judged.
        var rows = await Adapter.ReadText(Row + "\n" + line + "\n");
        Assert.NotNull(rows[0].Record);
        return Assert.IsType<RowRejection>(rows[1].Rejection);
    }

    [Fact]
    public async Task Logs_written_by_a_real_zeek_sensor_are_read_as_they_are()
    {
        // fixtures/zeek/real: Zeek 9.0.2 watching five test handshakes with OpenSSL 3.5, one of them quantum-safe.
        var flows = (await Adapter.ReadText(await File.ReadAllTextAsync(Repo.Fixture("zeek/real/ssl.tsv")))).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        Assert.Equal(["X25519MLKEM768", "x25519", "secp256r1", "x25519", null], flows.Select(f => f.SelectedGroup));
        Assert.Equal([CryptoClass.Hybrid, CryptoClass.Classical, CryptoClass.Classical, CryptoClass.Classical, CryptoClass.Unknown],
            flows.Select(f => AlgorithmRegistry.ClassifyGroup(f.SelectedGroup, f.SelectedGroupId).Classification));
        Assert.Equal(["1.3", "1.3", "1.3", "1.2", "1.2"], flows.Select(f => f.ProtocolVersion));
        Assert.All(flows, f => Assert.Equal(("zeek-test.example", HandshakeCompletion.Unconfirmed), (f.Sni, f.HandshakeCompletion)));
        // TLS 1.3 hides the certificate from a sensor. Under TLS 1.2 it is seen, and x509.log describes it.
        Assert.Null(flows[0].CertificateSha256);
        var certificate = (await Adapter.ReadText(await File.ReadAllTextAsync(Repo.Fixture("zeek/real/x509.tsv")))).Single<CertificateRecord>();
        Assert.Equal(flows[3].CertificateSha256, certificate.Sha256);
        Assert.Equal(("zeek-test.example", "rsa", 2048), (certificate.SubjectCommonName, certificate.SubjectKeyAlgorithm, certificate.SubjectKeyBits));
        // RSA key transport: the last handshake used no key-exchange group at all, and the record says why none is known.
        Assert.Equal("TLS_RSA_WITH_AES_256_GCM_SHA384", flows[4].CipherSuiteName);
    }

    [Fact]
    public async Task Both_forms_of_a_log_give_the_same_connections()
    {
        var tsv = (await Adapter.ReadText(Tsv)).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        var json = (await Adapter.ReadText(Json)).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        Assert.Equal(10, tsv.Count);
        Assert.Equal(tsv.Select(f => (f.NativeKey, f.ContentDigest)), json.Select(f => (f.NativeKey, f.ContentDigest)));

        var first = tsv[0];
        Assert.Equal(("zeek:test/CZk1aaaaaaaaaaaa01", "zeek:test", "CZk1aaaaaaaaaaaa01"), (first.NativeKey, first.Computer, first.FlowId));
        Assert.Equal(("198.51.100.21", 50101, "192.0.2.10", 443), (first.SourceAddress, first.SourcePort, first.DestinationAddress, first.DestinationPort));
        Assert.Equal(("TLS 1.3", "1.3", "TLS_AES_256_GCM_SHA384", "zeek-shop.example.test", "h2"), (first.Protocol, first.ProtocolVersion, first.CipherSuiteName, first.Sni, first.Alpn));
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 3, 0, 0, TimeSpan.Zero).AddMicroseconds(123456), first.ObservedAt);
        Assert.Equal((EvidenceState.Observed, ObservationMethod.Packet, ObservedRole.Unknown), (first.EvidenceState, first.Method, first.ObservedRole));
        Assert.Null(first.SourceProcess);
        // Established is the sensor's reading. No endpoint confirmed it.
        Assert.Equal(HandshakeCompletion.Unconfirmed, first.HandshakeCompletion);
        Assert.Equal(HandshakeCompletion.Failed, tsv[5].HandshakeCompletion);
        Assert.Equal(("UDP", "1.2"), (tsv[7].Transport, tsv[7].ProtocolVersion));
        Assert.Null(first.Transport);
        Assert.Equal("a78d225858e4610f5c107e13bea89ec7f5215a9ddb428bd3dd4cb93a091f8eca", tsv[4].CertificateSha256);
    }

    [Fact]
    public async Task A_group_is_named_or_numbered_and_an_absent_one_is_explained()
    {
        var flows = (await Adapter.ReadText(Tsv)).Select(r => (FlowRecord)r.Record!).ToList();
        Assert.Equal(("X25519MLKEM768", null), (flows[0].SelectedGroup, flows[0].SelectedGroupId));
        Assert.Equal(("X25519MLKEM768", "0x11EC"), (flows[1].SelectedGroup, flows[1].SelectedGroupId));
        Assert.Equal(("unknown-9999", "0x270F"), (flows[7].SelectedGroup, flows[7].SelectedGroupId));
        Assert.Equal([CryptoClass.Hybrid, CryptoClass.Hybrid, CryptoClass.Classical, CryptoClass.Unknown, CryptoClass.Classical, CryptoClass.Unknown, CryptoClass.Unknown, CryptoClass.Unknown, CryptoClass.Unknown, CryptoClass.Unknown],
            flows.Select(f => AlgorithmRegistry.ClassifyGroup(f.SelectedGroup, f.SelectedGroupId).Classification));

        Assert.Null(flows[3].SelectedGroup);
        Assert.Contains(flows[3].Uncertainty, u => u.StartsWith("selectedGroup: the session was resumed", StringComparison.Ordinal));
        Assert.Contains(CaptureQualityFlag.ResumedSession, flows[3].CaptureQuality);
        Assert.Contains(flows[5].Uncertainty, u => u.StartsWith("selectedGroup: not logged", StringComparison.Ordinal));
        Assert.Contains(CaptureQualityFlag.PartialNegotiation, flows[5].CaptureQuality);
        Assert.Contains(flows[6].Uncertainty, u => u.StartsWith("selectedGroup: the cipher suite uses no elliptic curve", StringComparison.Ordinal));
        Assert.DoesNotContain(CaptureQualityFlag.PartialNegotiation, flows[6].CaptureQuality);
    }

    [Fact]
    public async Task A_cipher_suite_that_proves_the_key_exchange_is_used_when_no_group_was_logged()
    {
        var flows = (await Adapter.ReadText(Tsv)).Select(r => (FlowRecord)r.Record!).ToList();
        AlgorithmClass Exchange(int row) => AlgorithmRegistry.ClassifyKeyExchange(flows[row].SelectedGroup, flows[row].SelectedGroupId, flows[row].CipherSuiteName);
        string Answer(int row) => Protection.Of(Exchange(row).Classification, flows[row].Protocol);
        // TLS_RSA, TLS_DHE_RSA, and a resumed TLS 1.2 session whose suite names ECDHE.
        Assert.Equal([Protection.NotQuantumSafe, Protection.NotQuantumSafe, Protection.NotQuantumSafe], new[] { 6, 8, 3 }.Select(Answer));
        Assert.Equal([AlgorithmRegistry.RsaTransport, "DHE", "ECDHE"], new[] { 6, 8, 3 }.Select(row => Exchange(row).Family));
        Assert.Contains(flows[6].Uncertainty, u => u == "keyExchange: read from the cipher suite (RSA key transport)");
        // A failed handshake, a group nobody knows, and a resumed TLS 1.3 session prove nothing. The last one says it was resumed.
        Assert.Equal([Protection.Unreadable, Protection.Unreadable, Protection.Unreadable], new[] { 5, 7, 9 }.Select(Answer));
        Assert.Contains(CaptureQualityFlag.ResumedSession, flows[9].CaptureQuality);
        Assert.Contains(flows[9].Uncertainty, u => u.StartsWith("selectedGroup: the session was resumed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("unknown-26", "brainpoolP256r1")]
    [InlineData("unknown-4591", "MLKEM1024X448")]
    [InlineData("X25519", "x25519")]
    [InlineData("P-256", "secp256r1")]
    [InlineData("x25519_mlkem768", "X25519MLKEM768")]
    [InlineData("SECP256R1MLKEM768", "SecP256r1MLKEM768")]
    [InlineData("brainpoolP256r1", "brainpoolP256r1")]
    public async Task Spellings_become_the_registry_name_and_an_unlisted_name_is_kept(string logged, string expected) =>
        Assert.Equal(expected, (await Flow(Row.Replace("\"curve\":\"x25519\"", $"\"curve\":\"{logged}\"", StringComparison.Ordinal))).SelectedGroup);

    [Theory]
    [InlineData("1795143600.5")]
    [InlineData("1795143600500")]
    [InlineData("\"2026-11-20T03:00:00.500000Z\"")]
    public async Task Every_time_format_of_the_json_writer_is_read(string ts) =>
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 3, 0, 0, 500, TimeSpan.Zero), (await Flow(Row.Replace("1795143600.5", ts, StringComparison.Ordinal))).ObservedAt);

    [Fact]
    public async Task Columns_are_found_by_name_and_escapes_and_a_repeated_header_are_honoured()
    {
        var log = "#separator \\x09\n#unset_field\tNONE\n#fields\testablished\tid.resp_p\tserver_name\tid.resp_h\tts\n" +
                  "T\t443\tx\\x5cy.example.test\t192.0.2.1\t1795143600.000001\n" +
                  "#fields\tts\tid.resp_h\tid.resp_p\testablished\tversion\n1795143601.0\t192.0.2.2\t8443\tNONE\tTLSv99\n";
        var rows = await Adapter.ReadText(log);
        var first = Assert.IsType<FlowRecord>(rows[0].Record);
        Assert.Equal(("192.0.2.1", 443, "x\\y.example.test", "line:4"), (first.DestinationAddress, first.DestinationPort, first.Sni, first.RowLocator));
        // Without a uid the connection is still one connection when it is read again.
        Assert.Contains(first.Uncertainty, u => u.StartsWith("flowId:", StringComparison.Ordinal));
        Assert.Equal(first.NativeKey, ((FlowRecord)(await Adapter.ReadText(log))[0].Record!).NativeKey);
        var second = Assert.IsType<FlowRecord>(rows[1].Record);
        Assert.Equal(("192.0.2.2", HandshakeCompletion.Unknown, "TLSv99", null), (second.DestinationAddress, second.HandshakeCompletion, second.Protocol, second.ProtocolVersion));
    }

    [Fact]
    public async Task A_certificate_entry_is_public_metadata()
    {
        var text = await File.ReadAllTextAsync(Repo.Fixture("zeek/x509.jsonl"));
        var certificate = (await Adapter.ReadText(text)).Single<CertificateRecord>();
        Assert.Equal(("zeek-files.example.test", "Synthetic Test CA", "0a1b2c", "rsa", 2048, "sha256WithRSAEncryption", "observed"),
            (certificate.SubjectCommonName, certificate.IssuerCommonName, certificate.SerialNumber, certificate.SubjectKeyAlgorithm, certificate.SubjectKeyBits, certificate.SignatureAlgorithm, certificate.Origin));
        Assert.Equal(["zeek-files.example.test", "files2.example.test", "192.0.2.11"], certificate.SubjectAlternativeNames);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), certificate.NotAfter);
        // The alternative mail address is personal and not read.
        Assert.DoesNotContain("nobody", Canonical.Serialize(certificate), StringComparison.Ordinal);
        // The same certificate logged on another day is not a new revision.
        Assert.Equal(certificate.ContentDigest, (await Adapter.ReadText(text.Replace("\"ts\":17951", "\"ts\":17952", StringComparison.Ordinal))).Single<CertificateRecord>().ContentDigest);
        // A comma inside a value cannot pass for a common name.
        Assert.Null((await Adapter.ReadText(text.Replace("CN=zeek-files.example.test,O=Synthetic", "O=x\\\\,CN=forged", StringComparison.Ordinal))).Single<CertificateRecord>().SubjectCommonName);
        var sha1 = text.Replace("a78d225858e4610f5c107e13", "", StringComparison.Ordinal);
        Assert.Equal("fingerprint", Assert.Single(await Adapter.ReadText(sha1)).Rejection!.Field);
    }

    [Theory]
    [InlineData("\"id.resp_h\":\"192.0.2.1\"", "\"id.resp_h\":\"not-an-address\"", ErrorCodes.InvalidValue, "id.resp_h")]
    [InlineData("\"id.resp_h\":\"192.0.2.1\"", "\"id.resp_h\":null", ErrorCodes.MissingField, "id.resp_h")]
    [InlineData("\"id.resp_p\":443", "\"id.resp_p\":70000", ErrorCodes.InvalidValue, "id.resp_p")]
    [InlineData("1795143600.5", "-1", ErrorCodes.InvalidValue, "ts")]
    [InlineData("1795143600.5", "1e400", ErrorCodes.InvalidValue, "ts")]
    [InlineData("1795143600.5", "\"yesterday\"", ErrorCodes.InvalidValue, "ts")]
    [InlineData("\"ts\":1795143600.5,", "", ErrorCodes.MissingField, "ts")]
    [InlineData("\"uid\":\"C1\"", "\"uid\":\"../C1\"", ErrorCodes.InvalidValue, "uid")]
    [InlineData("\"established\":true", "\"established\":\"perhaps\"", ErrorCodes.InvalidValue, "established")]
    [InlineData("\"established\":true", "\"established\":true,\"established\":false", ErrorCodes.MalformedRow, null)]
    [InlineData("\"resumed\":false,\"established\":true", "\"uri\":\"/\"", ErrorCodes.UnsupportedSchema, null)]
    public async Task A_row_that_cannot_be_read_says_which_field(string from, string to, string code, string? field)
    {
        var refused = await Refused(Row.Replace(from, to, StringComparison.Ordinal));
        Assert.Equal((code, field), (refused.Code, refused.Field));
    }

    [Fact]
    public async Task Oversized_and_forged_values_are_refused_or_withheld()
    {
        var name = Row.Replace("a.example.test", new string('a', 300), StringComparison.Ordinal);
        Assert.Equal((ErrorCodes.LimitExceeded, "server_name"), ((await Refused(name)).Code, (await Refused(name)).Field));
        Assert.Equal(ErrorCodes.LimitExceeded, (await Refused(Row.Replace("a.example.test", new string('a', 70_000), StringComparison.Ordinal))).Code);
        Assert.Equal(ErrorCodes.MalformedRow, (await Refused("not json")).Code);
        var forged = await Flow(Row.Replace("a.example.test", "a\\u0000b", StringComparison.Ordinal));
        Assert.Null(forged.Sni);
        Assert.Contains(forged.Uncertainty, u => u.StartsWith("server_name: withheld", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_line_with_the_wrong_column_count_is_one_rejected_row()
    {
        var lines = Tsv.Split('\n');
        lines[9] = lines[9][..lines[9].LastIndexOf('\t')];
        lines[10] += "\textra";
        var rows = await Adapter.ReadText(string.Join('\n', lines));
        Assert.Equal([ErrorCodes.MalformedRow, ErrorCodes.MalformedRow], rows.Where(r => r.Rejection is not null).Select(r => r.Rejection!.Code));
        Assert.Equal(8, rows.Count(r => r.Record is not null));
    }

    [Theory]
    [InlineData("ts,uid\n1,2\n", ErrorCodes.MalformedDocument)]
    [InlineData("#separator \\x09\n1\t2\n", ErrorCodes.MissingField)]
    [InlineData("# only a comment\n", ErrorCodes.MissingField)]
    [InlineData("#separator ab\n", ErrorCodes.MalformedDocument)]
    [InlineData("#fields\tts\tts\n", ErrorCodes.MalformedDocument)]
    [InlineData("#fields\tts\tuid\tid.resp_h\tid.resp_p\tproto\n", ErrorCodes.UnsupportedSchema)]
    [InlineData("{\"ts\":1,\"id.resp_h\":\"192.0.2.1\",\"proto\":\"tcp\"}\n", ErrorCodes.UnsupportedSchema)]
    [InlineData("{\"ts\":1,\"id.re", ErrorCodes.InterruptedTransfer)]
    [InlineData("#fields\tts\tid.resp_h\tid.resp_p\testablished\n1795143600.0\t192.0.2.1\t443\tT\n17951436", ErrorCodes.InterruptedTransfer)]
    public async Task A_file_that_is_not_a_zeek_tls_log_is_refused_whole(string content, string code) =>
        Assert.Equal(code, await Adapters.DocumentError(() => Adapter.ReadText(content)));

    [Fact]
    public async Task Binary_content_and_the_document_limits_are_refused()
    {
        var junk = new byte[4096];
        new Random(7).NextBytes(junk);
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadAll(new MemoryStream(junk))));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(Tsv, limits: AdapterLimits.Default with { MaxRecords = 3 })));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(Tsv, limits: AdapterLimits.Default with { MaxBytes = 500 })));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(Tsv, Adapters.Manifest() with { ExpectedRecords = 11 })));
    }

    [Fact]
    public async Task Damaged_logs_never_fail_in_an_unplanned_way()
    {
        var random = new Random(11);
        foreach (var text in new[] { Tsv, Json, await File.ReadAllTextAsync(Repo.Fixture("zeek/x509.jsonl")) })
            for (var i = 0; i < 400; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                for (var n = 0; n < 6; n++) bytes[random.Next(bytes.Length)] = (byte)random.Next(128);
                try { await Adapter.ReadAll(new MemoryStream(bytes)); }
                catch (AdapterDocumentException) { }
            }
    }

    [Fact]
    public async Task Reading_again_gives_the_same_revisions_and_a_resumed_read_skips_what_was_read()
    {
        var all = await Adapter.ReadText(Tsv);
        Assert.Equal(all.Select(r => (r.Record!.NativeKey, r.Record.SourceRevision, r.Record.ContentDigest)), (await Adapter.ReadText(Tsv)).Select(r => (r.Record!.NativeKey, r.Record.SourceRevision, r.Record.ContentDigest)));
        Assert.Equal(all.Skip(3).Select(r => (r.Offset, r.RowLocator)), (await Adapter.ReadText(Tsv, resumeAfter: 2)).Select(r => (r.Offset, r.RowLocator)));
    }

    [Fact]
    public void Descriptor_says_what_the_adapter_does()
    {
        var descriptor = Adapter.Describe();
        Assert.Equal(("zeek.ssl-log", "1.0.0", "none"), (descriptor.Kind, descriptor.AdapterVersion, descriptor.DeletionSemantics));
        Assert.Equal([RecordKinds.Flow, RecordKinds.Certificate], descriptor.RecordKinds);
        Assert.Equal([EvidenceState.Observed], descriptor.EvidenceStates);
        Assert.Equal(descriptor.FieldAllowlist.Distinct().Count(), descriptor.FieldAllowlist.Count);
    }
}
