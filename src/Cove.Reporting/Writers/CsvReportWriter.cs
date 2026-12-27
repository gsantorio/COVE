using System.Text;
using System.Text.Json;

namespace Cove.Reporting.Writers;

/// <summary>
/// RFC 4180 quoting with LF line endings, UTF-8 without a byte order mark. Each table is its own file; the window,
/// filters and all other context are in metadata.json beside it, so every CSV parses without skipping lines.
/// </summary>
public static class CsvReportWriter
{
    public static byte[] Write(ReportDocument document)
    {
        var entries = document.Sections.Select(CellText.AsTable).Select(t => (t.Key + ".csv", Archives.Utf8.GetBytes(Table(t)))).ToList();
        entries.Add(("metadata.json", JsonSerializer.SerializeToUtf8Bytes(document.Metadata, ReportJson.Options)));
        return Archives.Zip(entries);
    }

    public static string Table(TableSection table)
    {
        var sb = new StringBuilder();
        Line(sb, table.Columns.Select(c => c.Key));
        foreach (var row in table.Rows) Line(sb, row.Select(CellText.SpreadsheetText));
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, IEnumerable<string> cells) => sb.AppendJoin(',', cells.Select(Quote)).Append('\n');

    public static string Quote(string text) =>
        text.AsSpan().IndexOfAny("\",\r\n") >= 0 || text.StartsWith(' ') || text.EndsWith(' ') ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
}
