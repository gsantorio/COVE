using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Normalized;

namespace Cove.ConnectorTests;

/// <summary>Runs every file listed in fixtures/malformed/expected.json (COVE-Build.md §4 item 6).</summary>
public class MalformedFixtureTests
{
    private static readonly JsonElement Expected = JsonDocument.Parse(File.ReadAllText(Repo.Fixture("malformed/expected.json"))).RootElement;

    public static TheoryData<string> Files() => new(Expected.EnumerateObject().Select(p => p.Name));

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Malformed_input_has_its_documented_outcome(string path)
    {
        var expected = Expected.GetProperty(path);
        var manifest = new FileManifest
        {
            SourceCode = "test",
            Format = expected.TryGetProperty("format", out var format) ? format.GetString() : null,
            Options = expected.TryGetProperty("options", out var options) ? options : null,
            ExpectedRecords = expected.TryGetProperty("expectedRecords", out var count) ? count.GetInt32() : null,
        };
        if (expected.TryGetProperty("documentError", out var error))
        {
            Assert.Equal(error.GetString(), await Adapters.DocumentError(() => Adapters.ReadFixture("malformed/" + path, manifest)));
            return;
        }

        var rows = await Adapters.ReadFixture("malformed/" + path, manifest);
        var records = rows.Where(r => r.Record is not null).Select(r => r.Record!).ToList();
        Assert.Equal(expected.GetProperty("accepted").GetInt32(), records.Count);
        Assert.Equal(
            expected.GetProperty("rejected").EnumerateArray().Select(r => (r.GetProperty("code").GetString(),
                r.TryGetProperty("field", out var f) ? f.GetString()!.Split('.')[^1] : null)),
            rows.Where(r => r.Rejection is not null).Select(r => ((string?)r.Rejection!.Code, r.Rejection.Field?.Split('.')[^1])));
        if (expected.TryGetProperty("distinctRevisions", out var distinct))
        {
            Assert.Single(records.Select(r => r.NativeKey).Distinct());
            Assert.Equal(distinct.GetInt32(), records.Select(r => (r.SourceRevision, r.ContentDigest)).Distinct().Count());
        }
        Assert.Equal(Enumerable.Range(0, rows.Count).Select(n => (long)n), rows.Select(r => r.Offset));
        // Nothing planted in an unlisted field may surface in a record or a diagnostic.
        Assert.DoesNotContain("PLANTED", string.Concat(records.Select(Canonical.Serialize)) + JsonSerializer.Serialize(rows, Canonical.Json));
    }

    [Theory]
    [InlineData("cipherazzi/late-correction.jsonl")]
    [InlineData("cmdb/late-correction.json")]
    [InlineData("observations/late-correction.json")]
    public async Task A_late_correction_has_a_higher_revision_and_an_earlier_observation_time(string path)
    {
        var records = (await Adapters.ReadFixture("malformed/" + path)).Select(r => r.Record!).ToList();
        Assert.Equal(records[0].NativeKey, records[1].NativeKey);
        Assert.True(records[1].RevisionOrder > records[0].RevisionOrder);
        Assert.True(records[1].ObservedAt < records[0].ObservedAt);
    }

    [Theory]
    [InlineData("cipherazzi/prohibited-fields.jsonl")]
    [InlineData("cmdb/prohibited-fields.json")]
    [InlineData("cmdb/cmdb_ci.csv")]
    [InlineData("observations/prohibited-fields.json")]
    public void Prohibited_field_fixtures_really_contain_planted_values(string path) =>
        Assert.Contains("PLANTED-PROHIBITED-VALUE", File.ReadAllText(Repo.Fixture("malformed/" + path)));
}
