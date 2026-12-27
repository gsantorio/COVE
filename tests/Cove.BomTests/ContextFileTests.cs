using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Context;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.BomTests;

public class ContextFileTests
{
    [Fact]
    public async Task Payroll_context_has_one_claim_and_one_issued_certificate()
    {
        var rows = await Read.Context("payroll-context-west.json");
        Assert.Equal(2, rows.Count);

        var statement = Assert.IsType<SupplierStatementRecord>(rows[0].Record);
        Assert.Equal("west-context/supplierStatements/payroll-client-4.2.0-upgrade", statement.NativeKey);
        Assert.Equal(("Example Payroll Software", "Payroll Client", "4.2.0"), (statement.Supplier, statement.Product, statement.Release));
        Assert.Equal(("plannedUpgrade", "5.0.0", new DateOnly(2027, 3, 31), "SUP-EX-0001"), (statement.StatementKind, statement.TargetRelease, statement.CommittedDate, statement.Reference));
        Assert.Equal(EvidenceState.Claimed, statement.EvidenceState);
        Assert.Equal(("digest", statement.ContentDigest), (statement.RevisionMethod, statement.SourceRevision));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero), statement.ObservedAt);

        var certificate = Assert.IsType<CertificateRecord>(rows[1].Record);
        var sha256 = Canonical.Sha256Hex(Encoding.UTF8.GetBytes("cove-fixture|certificate|payroll-issued-2026"));
        Assert.Equal((sha256, "west-context/certificates/" + sha256), (certificate.Sha256, certificate.NativeKey));
        Assert.Equal(("payroll.example.test", "Example Test Issuing CA"), (certificate.SubjectCommonName, certificate.IssuerCommonName));
        Assert.Equal(["payroll.example.test"], certificate.SubjectAlternativeNames);
        Assert.Equal(("RSA", 2048), (certificate.SubjectKeyAlgorithm, certificate.SubjectKeyBits));
        Assert.Equal((new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero)), (certificate.NotBefore, certificate.NotAfter));
        Assert.Equal(("issued", EvidenceState.Declared), (certificate.Origin, certificate.EvidenceState));
        Assert.Contains("binding: the file does not say where this certificate is deployed or used", certificate.Uncertainty);
    }

    [Fact]
    public void No_flow_in_the_payroll_scenario_presents_the_issued_certificate()
    {
        var sha256 = Canonical.Sha256Hex(Encoding.UTF8.GetBytes("cove-fixture|certificate|payroll-issued-2026"));
        var files = Directory.GetFiles(Path.Combine(Repo.Root, "fixtures/payroll"), "*.json*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.DoesNotContain(sha256, File.ReadAllText(f)));
    }

    [Theory]
    [InlineData("pem-body", 1, "$.certificates[0]:prohibited_content", "$.certificates[1]:prohibited_content", "$.certificates[2]:prohibited_content")]
    [InlineData("private-key-field", 1, "$.supplierStatements[1]:prohibited_content", "$.certificates[0]:prohibited_content", "$.certificates[1]:prohibited_content")]
    [InlineData("bad-date", 1, "$.supplierStatements[0]:invalid_value", "$.certificates[0]:invalid_value", "$.certificates[1]:invalid_value")]
    [InlineData("missing-field", 1, "$.supplierStatements[0]:missing_field", "$.certificates[0]:missing_field", "$.certificates[1]:missing_field")]
    [InlineData("unlisted-field", 1, "$.supplierStatements[0]:invalid_value")]
    [InlineData("duplicate", 4)]
    public async Task Bad_rows_are_rejected_and_good_rows_survive(string fixture, int accepted, params string[] rejected)
    {
        var rows = await Read.Context($"malformed/{fixture}.json");
        Assert.Equal(accepted, rows.Count(r => r.Record is not null));
        Assert.Equal(rejected, rows.Where(r => r.Rejection is not null).Select(r => $"{r.RowLocator}:{r.Rejection!.Code}"));
        Assert.DoesNotContain("PLANTED", Read.Everything(rows));
        Assert.DoesNotContain("SyntheticSynthetic", Read.Everything(rows));
    }

    [Theory]
    [InlineData("incompatible-version", ErrorCodes.UnsupportedSchema)]
    [InlineData("interrupted-truncated", ErrorCodes.InterruptedTransfer)]
    [InlineData("prohibited-document-field", ErrorCodes.ProhibitedContent)]
    public async Task Bad_documents_are_refused_as_a_whole(string fixture, string code)
    {
        var error = await Read.Refused(() => Read.Context($"malformed/{fixture}.json"));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("PLANTED", error.ToString());
    }

    [Theory]
    [InlineData("""{"schema":"cove.context/1","sourceId":"s","generatedAt":"2026-11-30T16:00:00Z"}""", ErrorCodes.MissingField)]
    [InlineData("""{"sourceId":"s","generatedAt":"2026-11-30T16:00:00Z","certificates":[]}""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"schema":"cove.context/1","sourceId":"s","certificates":[],"generatedAt":"2026-11-30T16:00:00Z"}""", ErrorCodes.MissingField)]
    [InlineData("""{"schema":"cove.context/1","sourceId":"s","generatedAt":"2026-11-30T16:00:00+01:00","certificates":[]}""", ErrorCodes.InvalidValue)]
    [InlineData("""{"schema":"cove.context/1","sourceId":"s","generatedAt":"2026-11-30T16:00:00Z","certificates":[],"certificates":[]}""", ErrorCodes.MalformedDocument)]
    [InlineData("""{"schema":"cove.context/1","sourceId":"s","generatedAt":"2026-11-30T16:00:00Z","PLANTED":1}""", ErrorCodes.MalformedDocument)]
    public async Task Envelope_rules(string json, string code)
    {
        var error = await Read.Refused(() => Read.Rows(new ContextFileAdapter(), new MemoryStream(Encoding.UTF8.GetBytes(json))));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("PLANTED", error.ToString());
    }

    [Fact]
    public async Task Identity_is_stable_and_a_correction_is_a_new_revision()
    {
        var first = await Read.Context("payroll-context-west.json");
        var duplicate = await Read.Context("malformed/duplicate.json");
        static (string, string) Identity(AdapterRow row) => (row.Record!.NativeKey, row.Record.ContentDigest);
        Assert.Equal([Identity(first[0]), Identity(first[0]), Identity(first[1]), Identity(first[1])], duplicate.Select(Identity));

        var later = await Read.Context("late-correction.json");
        Assert.Equal(first.Select(r => r.Record!.NativeKey), later.Select(r => r.Record!.NativeKey));
        Assert.NotEqual(first[0].Record!.ContentDigest, later[0].Record!.ContentDigest);
        Assert.Equal(first[1].Record!.ContentDigest, later[1].Record!.ContentDigest);
        Assert.True(later[0].Record!.ObservedAt > first[0].Record!.ObservedAt);
    }

    [Fact]
    public async Task Limits_resume_and_manifest_checks()
    {
        var bytes = Repo.Fixture("context/payroll-context-west.json");
        Task<List<AdapterRow>> With(AdapterLimits? limits = null, long? resume = null, string? sha256 = null, int? records = null) =>
            Read.Rows(new ContextFileAdapter(), new MemoryStream(bytes), limits, null, resume, sha256, records);
        Assert.Equal(1, Assert.Single(await With(resume: 0)).Offset);
        Assert.Equal(2, (await With(sha256: Canonical.Sha256Hex(bytes), records: 2)).Count);
        Assert.Equal(ErrorCodes.LimitExceeded, (await Read.Refused(() => With(AdapterLimits.Default with { MaxBytes = 500 }))).Code);
        Assert.Equal(ErrorCodes.LimitExceeded, (await Read.Refused(() => With(AdapterLimits.Default with { MaxRecords = 1 }))).Code);
        Assert.Equal(ErrorCodes.InterruptedTransfer, (await Read.Refused(() => With(sha256: new string('0', 64)))).Code);
        Assert.Equal(ErrorCodes.InterruptedTransfer, (await Read.Refused(() => With(records: 3))).Code);
    }
}
