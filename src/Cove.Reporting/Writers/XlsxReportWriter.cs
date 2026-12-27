using System.Globalization;
using System.Xml;

namespace Cove.Reporting.Writers;

/// <summary>
/// Minimal SpreadsheetML workbook: an "About this report" sheet with the scope, window and filters, then one sheet per
/// section. Text is always an inline string, never a formula; no macros, links or external parts.
/// </summary>
public static class XlsxReportWriter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const int MaxCell = 32_000;
    private const int Plain = 0, Header = 1, Percent = 2, Wrap = 3;

    public static byte[] Write(ReportDocument document)
    {
        var sheets = new List<(string Name, Action<XmlWriter> Body)> { ("About this report", w => Sheet(w, AboutColumns, AboutRows(document), filter: false)) };
        foreach (var table in Tables(document))
            sheets.Add((SheetName(table.Title), w => Sheet(w, table.Columns, table.Rows, filter: true)));

        var parts = new List<(string, byte[])>
        {
            ("[Content_Types].xml", Part(w =>
            {
                w.WriteStartElement("Types", ContentTypes);
                void Entry(string element, string attribute, string value, string type)
                {
                    w.WriteStartElement(element, ContentTypes);
                    w.WriteAttributeString(attribute, value);
                    w.WriteAttributeString("ContentType", type);
                    w.WriteEndElement();
                }
                Entry("Default", "Extension", "rels", "application/vnd.openxmlformats-package.relationships+xml");
                Entry("Default", "Extension", "xml", "application/xml");
                Entry("Override", "PartName", "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                Entry("Override", "PartName", "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
                Entry("Override", "PartName", "/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml");
                for (var i = 1; i <= sheets.Count; i++) Entry("Override", "PartName", $"/xl/worksheets/sheet{i}.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                w.WriteEndElement();
            })),
            ("_rels/.rels", Relationships([("rId1", Rel + "/officeDocument", "xl/workbook.xml"), ("rId2", PackageRel + "/metadata/core-properties", "docProps/core.xml")])),
            ("docProps/core.xml", Part(w =>
            {
                const string dc = "http://purl.org/dc/elements/1.1/", terms = "http://purl.org/dc/terms/", xsi = "http://www.w3.org/2001/XMLSchema-instance";
                w.WriteStartElement("cp", "coreProperties", "http://schemas.openxmlformats.org/package/2006/metadata/core-properties");
                w.WriteAttributeString("xmlns", "dcterms", null, terms);
                w.WriteElementString("dc", "title", dc, document.Metadata.Title);
                w.WriteElementString("dc", "creator", dc, document.Metadata.Generator);
                w.WriteElementString("dc", "language", dc, "en-US");
                w.WriteStartElement("dcterms", "created", terms);
                w.WriteAttributeString("xsi", "type", xsi, "dcterms:W3CDTF");
                w.WriteString(document.Metadata.GeneratedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                w.WriteEndElement();
                w.WriteEndElement();
            })),
            ("xl/workbook.xml", Part(w =>
            {
                w.WriteStartElement("workbook", Main);
                w.WriteAttributeString("xmlns", "r", null, Rel);
                w.WriteStartElement("sheets", Main);
                for (var i = 0; i < sheets.Count; i++)
                {
                    w.WriteStartElement("sheet", Main);
                    w.WriteAttributeString("name", sheets[i].Name);
                    w.WriteAttributeString("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteAttributeString("r", "id", Rel, "rId" + (i + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndElement();
            })),
            ("xl/_rels/workbook.xml.rels", Relationships([.. sheets.Select((_, i) => ($"rId{i + 1}", Rel + "/worksheet", $"worksheets/sheet{i + 1}.xml")), ($"rId{sheets.Count + 1}", Rel + "/styles", "styles.xml")])),
            ("xl/styles.xml", Archives.Utf8.GetBytes(Styles)),
        };
        for (var i = 0; i < sheets.Count; i++) parts.Add(($"xl/worksheets/sheet{i + 1}.xml", Part(sheets[i].Body)));
        return Archives.Zip(parts);
    }

    /// <summary>The internal metric key is for programs, which have CSV and JSON; a person reads the label.</summary>
    private static IEnumerable<TableSection> Tables(ReportDocument document) => document.Sections.Select(s => s is MetricSection && CellText.AsTable(s) is var t
        ? t with { Columns = [.. t.Columns.Skip(1)], Rows = [.. t.Rows.Select(r => r[1..])] } : CellText.AsTable(s)).Append(ReportText.Sources(document.Metadata));

    private const string Styles = $"""
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <styleSheet xmlns="{Main}"><numFmts count="1"><numFmt numFmtId="164" formatCode="0.0%"/></numFmts><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE6EDF3"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="4"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf></cellXfs></styleSheet>
        """;

    private static readonly ReportColumn[] AboutColumns = [new("item", "Item", 2), new("value", "Value", 5)];

    private static List<object?[]> AboutRows(ReportDocument document)
    {
        var rows = ReportText.About(document.Metadata).Select(x => new object?[] { x.Label, x.Value }).ToList();
        foreach (var section in document.Sections.Append(ReportText.Sources(document.Metadata))) rows.Add(["Sheet: " + SheetName(section.Title), section.Note ?? ""]);
        return rows;
    }

    /// <summary>Sheet names come from fixed section titles. Excel allows 31 characters and none of []:*?/\.</summary>
    internal static string SheetName(string title)
    {
        var clean = new string([.. title.Where(c => !"[]:*?/\\'".Contains(c))]);
        return clean.Length > 31 ? clean[..31].TrimEnd() : clean;
    }

    private static void Sheet(XmlWriter w, IReadOnlyList<ReportColumn> columns, IReadOnlyList<object?[]> rows, bool filter)
    {
        w.WriteStartElement("worksheet", Main);
        w.WriteStartElement("sheetViews", Main);
        w.WriteStartElement("sheetView", Main);
        w.WriteAttributeString("workbookViewId", "0");
        w.WriteStartElement("pane", Main);
        w.WriteAttributeString("ySplit", "1");
        w.WriteAttributeString("topLeftCell", "A2");
        w.WriteAttributeString("activePane", "bottomLeft");
        w.WriteAttributeString("state", "frozen");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("cols", Main);
        for (var i = 0; i < columns.Count; i++)
        {
            var n = (i + 1).ToString(CultureInfo.InvariantCulture);
            w.WriteStartElement("col", Main);
            w.WriteAttributeString("min", n);
            w.WriteAttributeString("max", n);
            w.WriteAttributeString("width", Math.Max(12, columns[i].Weight * 18).ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("customWidth", "1");
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteStartElement("sheetData", Main);
        Row(w, 1, [.. columns.Select(c => (object?)c.Header)], columns, Header);
        for (var r = 0; r < rows.Count; r++) Row(w, r + 2, rows[r], columns, filter ? Plain : Wrap);
        w.WriteEndElement();
        if (filter && rows.Count > 0)
        {
            w.WriteStartElement("autoFilter", Main);
            w.WriteAttributeString("ref", string.Create(CultureInfo.InvariantCulture, $"A1:{ColumnName(columns.Count - 1)}{rows.Count + 1}"));
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static void Row(XmlWriter w, int number, object?[] cells, IReadOnlyList<ReportColumn> columns, int style)
    {
        var line = number.ToString(CultureInfo.InvariantCulture);
        w.WriteStartElement("row", Main);
        w.WriteAttributeString("r", line);
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is null) continue;
            w.WriteStartElement("c", Main);
            w.WriteAttributeString("r", ColumnName(i) + line);
            if (CellText.IsNumber(cells[i]))
            {
                w.WriteAttributeString("s", (columns[i].Key == "rate" ? Percent : style).ToString(CultureInfo.InvariantCulture));
                w.WriteElementString("v", Main, CellText.Display(cells[i]));
            }
            else
            {
                var text = CellText.Neutralize(ReportWords.Cell(cells[i], style == Header ? null : columns[i].Key));
                if (text.Length > MaxCell) text = text[..MaxCell] + " [cut: cell limit]";
                w.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("t", "inlineStr");
                w.WriteStartElement("is", Main);
                w.WriteStartElement("t", Main);
                w.WriteAttributeString("xml", "space", null, "preserve");
                w.WriteString(CellText.XmlSafe(text));
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    internal static string ColumnName(int index)
    {
        var name = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + ((n - 1) % 26)) + name;
        return name;
    }

    private static byte[] Relationships(IEnumerable<(string Id, string Type, string Target)> items) => Part(w =>
    {
        w.WriteStartElement("Relationships", PackageRel);
        foreach (var (id, type, target) in items)
        {
            w.WriteStartElement("Relationship", PackageRel);
            w.WriteAttributeString("Id", id);
            w.WriteAttributeString("Type", type);
            w.WriteAttributeString("Target", target);
            w.WriteEndElement();
        }
        w.WriteEndElement();
    });

    private static byte[] Part(Action<XmlWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = Archives.Utf8, Indent = false, NewLineChars = "\n" }))
        {
            w.WriteStartDocument(true);
            body(w);
            w.WriteEndDocument();
        }
        return buffer.ToArray();
    }
}
