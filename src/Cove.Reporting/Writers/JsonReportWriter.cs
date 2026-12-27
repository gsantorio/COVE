using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cove.Reporting.Writers;

/// <summary>
/// Generic JSON form, <c>cove.report/1</c>: metadata, then one object per section. Metrics are an object keyed by metric,
/// rows are objects keyed by column. A rate is <c>{ numerator, denominator, rate }</c>. The rate is null when there is no denominator, and
/// when nothing in the denominator reported, so the share is not known.
/// </summary>
public static class JsonReportWriter
{
    public const string SchemaId = "cove.report/1";

    public static byte[] Write(ReportDocument document)
    {
        var sections = new JsonArray();
        foreach (var section in document.Sections)
        {
            var node = new JsonObject { ["key"] = section.Key, ["title"] = section.Title, ["note"] = section.Note };
            if (section is MetricSection m)
            {
                var values = new JsonObject();
                foreach (var metric in m.Metrics) values[metric.Key] = Node(metric.Value);
                node["metrics"] = values;
            }
            else if (section is TableSection t)
            {
                node["total"] = t.Total;
                var rows = new JsonArray();
                foreach (var row in t.Rows)
                {
                    var item = new JsonObject();
                    for (var i = 0; i < t.Columns.Count; i++) item[t.Columns[i].Key] = Node(row[i]);
                    rows.Add((JsonNode)item);
                }
                node["rows"] = rows;
            }
            else if (section is FrontPageSection f)
            {
                foreach (var (name, value) in new (string, object)[] { ("headline", f.Headline), ("headlineNote", f.HeadlineNote), ("parts", f.Parts), ("items", f.Items), ("notKnown", f.NotKnown), ("limits", f.Limits) }) node[name] = Node(value);
            }
            sections.Add((JsonNode)node);
        }
        return Bytes(new JsonObject { ["schema"] = SchemaId, ["metadata"] = JsonSerializer.SerializeToNode(document.Metadata, ReportJson.Options), ["sections"] = sections });
    }

    internal static byte[] Bytes(JsonObject root) => Archives.Utf8.GetBytes(root.ToJsonString(ReportJson.Options) + "\n");

    private static JsonNode? Node(object? value) => value switch
    {
        null => null,
        DateTimeOffset t => JsonValue.Create(CellText.Time(t)),
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), ReportJson.Options),
    };
}
