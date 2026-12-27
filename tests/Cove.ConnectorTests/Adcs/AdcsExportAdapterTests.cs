using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Adcs;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Adcs;

public class AdcsExportAdapterTests
{
    private static readonly AdcsExportAdapter Adapter = new();
    private static readonly DateTimeOffset Exported = new(2026, 12, 1, 4, 0, 0, TimeSpan.Zero);
    private const string Good = """{"caName":"West Lab Issuing CA (synthetic)","serialNumber":"5C01","sha256":"1111111111111111111111111111111111111111111111111111111111111111"}""";

    private static string Document(string rows, string table = "certificates") =>
        $$"""{"schema":"cove.adcs-export/1","exportedAt":"2026-12-01T04:00:00Z","{{table}}":[{{rows}}]}""";

    private static string With(string fields) => Good[..^1] + "," + fields + "}";

    private static string Fixture(string path) => File.ReadAllText(Repo.Fixture("adcs/" + path));

    private static Task<List<AdapterRow>> Read(string path)
    {
        var csv = path.EndsWith(".csv", StringComparison.Ordinal);
        var options = path.Contains("bindings", StringComparison.Ordinal) ? "west-bindings.options.json" : "west-certificates.options.json";
        return Adapter.ReadText(Fixture(path), csv ? Adapters.Manifest(Fixture(options)) with { Format = "csv" } : null);
    }

    private static List<CertificateRecord> Certificates(IEnumerable<AdapterRow> rows) => [.. rows.Select(r => r.Record).OfType<CertificateRecord>()];

    [Fact]
    public async Task Issued_certificates_are_declared_and_keep_the_authority_metadata()
    {
        var rows = await Read("west-issuing-ca.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var payroll = Certificates(rows)[0];
        Assert.Equal(("payroll.example.test", "West Lab Issuing CA (synthetic)", "RSA", 2048, "sha256RSA", "West Lab Web Server"),
            (payroll.SubjectCommonName, payroll.IssuerCommonName, payroll.SubjectKeyAlgorithm, payroll.SubjectKeyBits, payroll.SignatureAlgorithm, payroll.Template));
        Assert.Equal(["payroll.example.test"], payroll.SubjectAlternativeNames);
        Assert.Equal((new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 8, 0, 0, TimeSpan.Zero)), (payroll.NotBefore, payroll.NotAfter));
        Assert.Equal($"West Lab Issuing CA (synthetic)/{payroll.SerialNumber}", payroll.NativeKey);
        Assert.Equal((Exported, "digest", payroll.ContentDigest), (payroll.ObservedAt, payroll.RevisionMethod, payroll.SourceRevision));
        Assert.Contains(payroll.Uncertainty, u => u.StartsWith("requestId: 1041 ", StringComparison.Ordinal));
        Assert.Contains(payroll.Uncertainty, u => u.StartsWith("caName: West Lab Issuing CA (synthetic) ", StringComparison.Ordinal));
        Assert.Contains(payroll.Uncertainty, u => u.StartsWith("subject: CN=payroll.example.test, O=West Lab", StringComparison.Ordinal));
        Assert.All(Certificates(rows), c => Assert.Equal(("issued", EvidenceState.Declared), (c.Origin, c.EvidenceState)));
        Assert.Equal(("ECC", 256, "ECDSA_P256"), (Certificates(rows)[1].SubjectKeyAlgorithm, Certificates(rows)[1].SubjectKeyBits, Certificates(rows)[1].SubjectKeyParameters));
    }

    [Fact]
    public async Task Unbound_certificates_are_kept_and_only_a_stated_binding_becomes_a_use()
    {
        var rows = await Read("west-issuing-ca.json");
        Assert.Equal(3, Certificates(rows).Count);
        Assert.All(Certificates(rows), c => Assert.Contains(c.Uncertainty, u => u.StartsWith("binding:", StringComparison.Ordinal)));
        var use = Assert.Single(rows.Select(r => r.Record).OfType<CertificateUseRecord>());
        Assert.Equal((Certificates(rows)[0].Sha256, "payroll.example.test", 443, "serverLeaf"), (use.Sha256, use.Hostname, use.Port, use.Role));
        // A statement about a deployment is not an observation of it.
        Assert.Equal((EvidenceState.Declared, ObservationMethod.Statement), (use.EvidenceState, use.Method));
        Assert.Null(use.FlowId);

        Assert.IsType<CertificateRecord>(Assert.Single(await Adapter.ReadText(Document(Good))).Record);
    }

    [Fact]
    public async Task Csv_and_json_give_the_same_records()
    {
        var json = await Read("west-issuing-ca.json");
        List<AdapterRow> csv = [.. await Read("west-certificates.csv"), .. await Read("west-bindings.csv")];
        Assert.Equal(json.Select(r => (r.Record!.NativeKey, r.Record.ContentDigest)), csv.Select(r => (r.Record!.NativeKey, r.Record.ContentDigest)));
        Assert.Equal(json.Select(r => string.Join('\n', r.Record!.Uncertainty)), csv.Select(r => string.Join('\n', r.Record!.Uncertainty)));
        Assert.Equal("line:2", csv[0].RowLocator);
    }

    [Fact]
    public async Task Reimport_repeats_keys_and_digests_and_a_revocation_is_a_new_revision()
    {
        var first = Certificates(await Read("west-issuing-ca.json"));
        Assert.Equal(first.Select(Canonical.Serialize), Certificates(await Read("west-issuing-ca.json")).Select(Canonical.Serialize));

        var later = Certificates(await Read("west-issuing-ca.revoked-later.json"));
        Assert.Equal(first.Select(c => c.NativeKey), later.Select(c => c.NativeKey));
        Assert.Equal([true, true, false], first.Zip(later, (a, b) => a.SourceRevision == b.SourceRevision));
        Assert.True(later[2].ObservedAt > first[2].ObservedAt);
        Assert.Contains("revocation: revoked by the authority, date 2026-12-03T14:05:09.25Z, reason superseded", later[2].Uncertainty);
        Assert.Contains(first[2].Uncertainty, u => u.StartsWith("revocation: the authority had no revocation on record", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_revocation_and_key_details_stay_unknown_with_a_reason()
    {
        var record = (await Adapter.ReadText(Document(Good))).Single<CertificateRecord>();
        Assert.Equal((null, null, null, null), (record.NotAfter, record.SubjectKeyAlgorithm, record.SubjectKeyBits, record.SignatureAlgorithm));
        foreach (var name in new[] { "revocation: the export does not state", "notAfter:", "subjectKeyAlgorithm:", "subjectKeyBits:", "signatureAlgorithm:" })
            Assert.Contains(record.Uncertainty, u => u.StartsWith(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Times_are_converted_to_utc_with_their_precision()
    {
        var record = (await Adapter.ReadText(Document(With("\"notBefore\":\"2026-06-01T08:00:00.1234567+02:00\"")))).Single<CertificateRecord>();
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 6, 0, 0, TimeSpan.Zero).AddTicks(1_234_567), record.NotBefore);
    }

    [Theory]
    [InlineData("malformed/private-key-field.json", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/private-key-column.csv", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/request-body-field.json", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/unlisted-column.csv", ErrorCodes.MalformedDocument)]
    [InlineData("malformed/incompatible-version.json", ErrorCodes.UnsupportedSchema)]
    [InlineData("malformed/interrupted-truncated.json", ErrorCodes.InterruptedTransfer)]
    public async Task Files_are_refused_as_a_whole(string path, string code)
    {
        var error = await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(path));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("PLANTED", error.Message);
    }

    [Fact]
    public async Task Bad_rows_are_rejected_without_echoing_values_and_good_rows_survive()
    {
        var bad = await Read("malformed/bad-rows.json");
        Assert.Equal([null, "missing_field:sha256", "invalid_value:sha256", "invalid_value:notAfter", "invalid_value:notAfter", "invalid_value:status", "invalid_value:", "malformed_row:"],
            bad.Select(r => r.Rejection is null ? null : $"{r.Rejection.Code}:{r.Rejection.Field}"));
        var secret = await Read("malformed/secret-value.json");
        Assert.Equal([null, "prohibited_content:template", "prohibited_content:subject"], secret.Select(r => r.Rejection is null ? null : $"{r.Rejection.Code}:{r.Rejection.Field}"));
        Assert.DoesNotContain("PLANTED", JsonSerializer.Serialize(bad.Concat(secret).Select(r => r.Rejection)));
    }

    [Fact]
    public async Task Invalid_unicode_rejects_the_row_only()
    {
        var rows = await Adapter.ReadText(Document(With("\"template\":\"\\ud800\"") + "," + Good));
        Assert.Equal([ErrorCodes.MalformedRow, null], rows.Select(r => r.Rejection?.Code));
    }

    [Fact]
    public async Task Limits_and_manifest_checks_apply()
    {
        Task<string> Error(string text, FileManifest? manifest = null, AdapterLimits? limits = null) => Adapters.DocumentError(() => Adapter.ReadText(text, manifest, limits));
        var good = Document(Good);
        var limits = AdapterLimits.Default;
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(good, limits: limits with { MaxBytes = 100 }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(Document(Good + "," + Good), limits: limits with { MaxRecords = 1 }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(Document(With($"\"template\":\"{new string('x', 60_000)}\"")), limits: limits with { MaxLineBytes = 1000 }));
        Assert.Equal(ErrorCodes.LimitExceeded, Assert.Single(await Adapter.ReadText(Document(With($"\"template\":\"{string.Concat(Enumerable.Repeat("x ", 201))}y\"")))).Rejection!.Code);
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(good, Adapters.Manifest() with { ExpectedRecords = 2 }));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(good, Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) }));
        Assert.Equal(ErrorCodes.InvalidValue, await Error(good.Replace("04:00:00Z", "04:00:00")));
        Assert.Equal(ErrorCodes.MissingField, await Error("""{"schema":"cove.adcs-export/1","exportedAt":"2026-12-01T04:00:00Z"}"""));
        Assert.Equal(ErrorCodes.ProhibitedContent, await Error(good.Replace("{\"schema\"", "{\"password\":\"x\",\"schema\"")));
        Assert.Equal(1, Assert.Single(await Adapter.ReadText(Document(Good + "," + Good), resumeAfter: 0)).Offset);
    }

    [Fact]
    public async Task Csv_document_and_row_errors()
    {
        var manifest = Adapters.Manifest(Fixture("west-certificates.options.json")) with { ContentType = "text/csv" };
        Task<string> Error(string text, FileManifest? m = null) => Adapters.DocumentError(() => Adapter.ReadText(text, m ?? manifest));
        const string Header = "caName,serialNumber,sha256\n";
        var row = "CA,01," + new string('a', 64);
        Assert.Equal(ErrorCodes.MissingField, await Error("caName,serialNumber\n"));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error("caName,caName,serialNumber,sha256\n"));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error(""));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Error(Header + "CA,01"));
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Error(Header + row, manifest with { Options = null }));
        Assert.Equal(ErrorCodes.MissingField, await Error(Header + row, Adapters.Manifest("""{"schema":"cove.adcs-export/1","exportedAt":"2026-12-01T04:00:00Z"}""") with { Format = "csv" }));
        Assert.Equal([ErrorCodes.MalformedRow, null], (await Adapter.ReadText(Header + "CA,01\n" + row, manifest)).Select(r => r.Rejection?.Code));
    }

    [Fact]
    public void Descriptor_configuration_and_schema_agree()
    {
        var descriptor = Adapter.Describe();
        Assert.Equal("adcs.export", descriptor.Kind);
        Assert.Equal([EvidenceState.Declared], descriptor.EvidenceStates);
        Assert.Empty(Adapter.ValidateConfig(null));
        Assert.Empty(Adapter.ValidateConfig(JsonDocument.Parse(Fixture("west-bindings.options.json")).RootElement));
        Assert.Equal(2, Adapter.ValidateConfig(JsonDocument.Parse("""{"table":"requests","password":"x"}""").RootElement).Count);
        ExportSchemas.AssertMatches("cove.adcs-export-1.schema.json", descriptor.FieldAllowlist, new() { ["certificates"] = "certificate", ["bindings"] = "binding" });
    }

    [Fact]
    public void Export_helper_names_no_column_that_holds_a_request_or_an_archived_key()
    {
        // The helper cannot run here. This only checks its text.
        var script = File.ReadAllText(Path.Combine(Repo.Root, "tools/export/adcs-export.ps1"));
        Assert.Contains("UNTESTED", script);
        Assert.DoesNotContain("RawRequest", script);
        Assert.DoesNotContain("RawArchivedKey", script);
        Assert.Contains(AdcsExportAdapter.Schema, script);
    }
}

internal static class ExportSchemas
{
    /// <summary>The published schema must define exactly the fields that the adapter allows.</summary>
    public static void AssertMatches(string file, IReadOnlyList<string> allowlist, Dictionary<string, string> tables)
    {
        var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo.Root, "contracts/schemas", file))).RootElement;
        var fields = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Where(p => !tables.ContainsKey(p))
            .Concat(tables.SelectMany(t => schema.GetProperty("$defs").GetProperty(t.Value).GetProperty("properties").EnumerateObject().Select(p => $"{t.Key}[].{p.Name}")));
        Assert.Equal(allowlist.Order(StringComparer.Ordinal), fields.Order(StringComparer.Ordinal));
    }
}
