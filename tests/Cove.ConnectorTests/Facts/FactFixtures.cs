using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Facts;
using Cove.Domain.Normalized;

namespace Cove.ConnectorTests.Facts;

internal static class FactFixtures
{
    public const string Source = "west-facts";
    public static readonly JsonElement Expected = Parse("facts/expected.json");
    public static readonly JsonElement Malformed = Parse("facts/malformed/expected.json");
    public static readonly FileManifest Csv = new()
    {
        SourceCode = Source,
        Format = "csv",
        Options = JsonDocument.Parse("""{"generatedAt":"2026-12-01T18:00:00Z"}""").RootElement,
    };

    public static byte[] Bytes(string path) => File.ReadAllBytes(Repo.Fixture("facts/" + path));

    public static Task<List<AdapterRow>> Read(string path, AdapterLimits? limits = null, long? resumeAfter = null) =>
        new FactFileAdapter().ReadAll(new MemoryStream(Bytes(path)), path.EndsWith(".csv", StringComparison.Ordinal) ? Csv : null, limits, resumeAfter);

    public static Task<List<AdapterRow>> ReadCsv(string text) => new FactFileAdapter().ReadText(text, Csv);

    /// <summary>One fact in an otherwise valid document.</summary>
    public static Task<List<AdapterRow>> ReadFacts(params JsonNode[] facts) => new FactFileAdapter().ReadText(new JsonObject
    {
        ["schema"] = FactFileAdapter.Schema,
        ["sourceId"] = Source,
        ["generatedAt"] = "2026-12-01T18:00:00Z",
        ["facts"] = new JsonArray(facts),
    }.ToJsonString());

    /// <summary>The first fixture fact of a kind, as an editable copy.</summary>
    public static JsonNode Fact(string kind) => JsonNode.Parse(Bytes("west/facts.json"))!["facts"]!.AsArray()
        .First(f => (string)f!["kind"]! == kind)!.DeepClone();

    public static List<EvidenceFactRecord> Records(this IEnumerable<AdapterRow> rows) =>
        [.. rows.Select(r => Assert.IsType<EvidenceFactRecord>(r.Record))];

    public static RowRejection Rejected(this List<AdapterRow> rows) => Assert.Single(rows).Rejection ?? throw new InvalidOperationException("The row was accepted.");

    /// <summary>Everything the record says except where in the file it was found.</summary>
    public static string Content(NormalizedRecord record) => Canonical.Serialize(record with { RowLocator = "" });

    public static string CsvLine(IEnumerable<string> cells)
    {
        var line = new StringBuilder();
        foreach (var cell in cells) line.Append(line.Length == 0 ? "" : ",").Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
        return line.Append("\r\n").ToString();
    }

    private static JsonElement Parse(string path) => JsonDocument.Parse(File.ReadAllText(Repo.Fixture(path))).RootElement;
}
