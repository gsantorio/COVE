using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Cove.Data.Queries;
using Cove.Reporting;
using Cove.Reporting.Writers;

namespace Cove.ReportTests;

public sealed class SpreadsheetTests
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static Dictionary<string, byte[]> Unzip(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); });
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData(" padded", "\" padded\"")]
    [InlineData("", "")]
    public void Csv_quotes_what_needs_quoting(string text, string expected) => Assert.Equal(expected, CsvReportWriter.Quote(text));

    [Theory]
    [InlineData("=cmd|' /C calc'!A0")]
    [InlineData("+1+2")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1)")]
    [InlineData("\t=1")]
    [InlineData("\r=1")]
    [InlineData("\n=1")]
    public void Imported_text_never_starts_a_formula(string hostile)
    {
        var csv = Encoding.UTF8.GetString(Unzip(CsvReportWriter.Write(TestData.Document("csv", [hostile, 1, null])))["items.csv"]);
        var cell = csv.Split('\n', 2)[1].TrimStart('"');
        Assert.StartsWith("'", cell, StringComparison.Ordinal);

        var sheet = XDocument.Parse(Encoding.UTF8.GetString(Unzip(XlsxReportWriter.Write(TestData.Document("xlsx", [hostile, 1, null])))["xl/worksheets/sheet2.xml"]));
        Assert.Empty(sheet.Descendants(S + "f"));
        var name = sheet.Descendants(S + "c").First(c => c.Attribute("r")!.Value == "A2");
        Assert.Equal("inlineStr", name.Attribute("t")!.Value);
        Assert.StartsWith("'", name.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Numbers_stay_numbers_and_rates_without_a_denominator_print_not_applicable()
    {
        var files = Unzip(CsvReportWriter.Write(TestData.Document("csv", ["a", -5, TestData.From])));
        Assert.Equal("name,count,when\na,-5,2026-12-01T00:00:00Z\n", Encoding.UTF8.GetString(files["items.csv"]));
        var numbers = Encoding.UTF8.GetString(files["numbers.csv"]).Split('\n');
        Assert.Equal("some,Some rate,60.0%,6,10,0.6", numbers[1]);
        Assert.Equal("none,Empty rate,N/A,0,0,N/A", numbers[2]);
        Assert.DoesNotContain('\r', Encoding.UTF8.GetString(files["items.csv"]));

        var sheet = XDocument.Parse(Encoding.UTF8.GetString(Unzip(XlsxReportWriter.Write(TestData.Document("xlsx", ["a", -5, null])))["xl/worksheets/sheet2.xml"]));
        var cell = sheet.Descendants(S + "c").First(c => c.Attribute("r")!.Value == "B2");
        Assert.Null(cell.Attribute("t"));
        Assert.Equal("-5", cell.Element(S + "v")!.Value);
    }

    [Fact]
    public void Csv_archive_keeps_the_window_and_filters_beside_the_tables()
    {
        var document = TestData.Document("csv") with { Metadata = TestData.Metadata(ReportKinds.Certificates, "csv", filters: new Dictionary<string, string> { ["search"] = "payroll" }) };
        var files = Unzip(CsvReportWriter.Write(document));
        Assert.Equal(["items.csv", "metadata.json", "numbers.csv"], files.Keys.Order(StringComparer.Ordinal));
        using var metadata = JsonDocument.Parse(files["metadata.json"]);
        Assert.Equal("payroll", metadata.RootElement.GetProperty("filters").GetProperty("search").GetString());
        Assert.StartsWith("2026-12-01T00:00:00", metadata.RootElement.GetProperty("window").GetProperty("from").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Workbook_parts_are_well_formed_and_connected()
    {
        var files = Unzip(XlsxReportWriter.Write(TestData.Document("xlsx", ["bad \u0001 \uD800 <&>", 1, TestData.From], ["b", 2, null])));
        var parts = files.ToDictionary(f => f.Key, f => XDocument.Parse(Encoding.UTF8.GetString(f.Value)));
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types", rel = "http://schemas.openxmlformats.org/package/2006/relationships", r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        foreach (var part in parts["[Content_Types].xml"].Descendants(types + "Override")) Assert.Contains(part.Attribute("PartName")!.Value.TrimStart('/'), files.Keys);
        var targets = parts["xl/_rels/workbook.xml.rels"].Descendants(rel + "Relationship").ToDictionary(x => x.Attribute("Id")!.Value, x => "xl/" + x.Attribute("Target")!.Value);
        var sheets = parts["xl/workbook.xml"].Descendants(S + "sheet").ToList();
        Assert.Equal(["About this report", "Items", "Numbers", "Appendix data sources"], sheets.Select(s => s.Attribute("name")!.Value));
        foreach (var s in sheets) Assert.Contains(targets[s.Attribute(r + "id")!.Value], files.Keys);
        Assert.Contains("bad \uFFFD \uFFFD <&>", parts["xl/worksheets/sheet2.xml"].Root!.Value, StringComparison.Ordinal);

        var about = parts["xl/worksheets/sheet1.xml"].Root!.Value;
        foreach (var expected in new[] { "synthetic demo data", "2026-12-01 00:00 UTC to 2026-12-02 00:00 UTC", "FICTIONAL-EXC-014", "2026.12-test", "version 3" }) Assert.Contains(expected, about, StringComparison.Ordinal);
        Assert.Contains("Never run", parts["xl/worksheets/sheet4.xml"].Root!.Value, StringComparison.Ordinal);
        // People read the label; the internal key is in the machine formats only.
        Assert.StartsWith("Metric", parts["xl/worksheets/sheet3.xml"].Root!.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void Columns_are_named_like_a_spreadsheet(int index, string name)
    {
        var columns = Enumerable.Range(0, 703).Select(i => new ReportColumn("c" + i, "c" + i)).ToList();
        var document = new ReportDocument(TestData.Metadata(ReportKinds.Suppliers, "xlsx"), [new TableSection("wide", "Wide", null, columns, [], 0)], 0);
        var sheet = XDocument.Parse(Encoding.UTF8.GetString(Unzip(XlsxReportWriter.Write(document))["xl/worksheets/sheet2.xml"]));
        Assert.Equal(name + "1", sheet.Descendants(S + "c").ElementAt(index).Attribute("r")!.Value);
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("json")]
    [InlineData("xlsx")]
    [InlineData("pdf")]
    public void Equal_input_gives_equal_bytes_in_any_culture(string format)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var first = ReportRenderer.Render(TestData.Document(format, ["ä,b", 1234, TestData.From.AddTicks(1234567)]));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(first, ReportRenderer.Render(TestData.Document(format, ["ä,b", 1234, TestData.From.AddTicks(1234567)])));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void A_cut_table_says_how_much_is_missing()
    {
        var table = new TableSection("items", "Items", null, [new("name", "Name")], [["a"]], 12);
        Assert.Equal(["Items: 1 of 12 rows are included."], ReportBuilders.Truncations([table]));
    }
}
