using System.Globalization;

namespace Cove.Reporting.Writers;

/// <summary>Lays a report out for people: title and scope, the front page if there is one, one block per section, the metadata, and the data sources as an appendix.</summary>
public sealed class PdfReportWriter
{
    private const double Left = 48, Right = PdfCanvas.Width - 48, Top = 64, Bottom = PdfCanvas.Height - 56;
    private const int MaxCellLines = 24;
    private static readonly (double, double, double) Navy = (0.063, 0.157, 0.239), Teal = (0.031, 0.467, 0.435), Ink = (0.13, 0.17, 0.21), Muted = (0.33, 0.38, 0.43), Shade = (0.90, 0.93, 0.95), Amber = (0.80, 0.52, 0.10), Pale = (0.66, 0.71, 0.76);

    private readonly PdfCanvas _canvas = new();
    private double _y;

    private PdfReportWriter() { }

    public static byte[] Write(ReportDocument document) => new PdfReportWriter().Render(document);

    private byte[] Render(ReportDocument document)
    {
        var m = document.Metadata;
        NewPage();
        Paragraph(m.Title, PdfFont.Bold, 20, Navy, 6);
        Paragraph(m.Site.Name, PdfFont.Regular, 12, Ink, 2);
        Paragraph($"Connections seen from {When(m.Window.From)} to {When(m.Window.To)}. Data known by {ReportWords.Time(m.DataCutoff)}.", PdfFont.Regular, 9, Muted, 3);
        if (m.Notice is not null) Paragraph(m.Notice, PdfFont.Bold, 10, Teal, 2);

        foreach (var section in document.Sections)
        {
            if (section is FrontPageSection front) { FrontPage(front); NewPage(); continue; }
            // A short list of figures stays on one page with its heading; a table keeps its first rows.
            Heading(section.Title, section is MetricSection s ? Math.Min(400, 80 + (s.Metrics.Count * 17.5)) : 120);
            if (section.Note is { Length: > 0 } note) Paragraph(note, PdfFont.Regular, 9, Muted, 4);
            if (section is MetricSection metrics) Pairs(metrics.Metrics.Select(x => (x.Label, x.Text ?? (x.Value is null ? CellText.NotKnown : ReportWords.Cell(x.Value)))));
            else if (section is TableSection table) Table(table);
        }

        Heading("About this report");
        Pairs(ReportText.About(m));
        var sources = ReportText.Sources(m);
        Heading(sources.Title, 120);
        Paragraph(sources.Note!, PdfFont.Regular, 9, Muted, 4);
        Table(sources);

        for (var i = 0; i < _canvas.PageCount; i++)
        {
            _canvas.Mark(Left, 25, 12, i);
            _canvas.Text(Left + 16, 36, m.Notice is null ? "COVE" : "COVE - " + m.Notice, PdfFont.Bold, 8, Muted, i);
            _canvas.Line(Left, 42, Right, 42, page: i);
            _canvas.Line(Left, PdfCanvas.Height - 40, Right, PdfCanvas.Height - 40, page: i);
            _canvas.Text(Left, PdfCanvas.Height - 28, $"{m.Title} | {m.Site.Code} | {m.ReportId}", PdfFont.Regular, 8, Muted, i);
            var number = string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {_canvas.PageCount}");
            _canvas.Text(Right - PdfCanvas.Measure(number, PdfFont.Regular, 8), PdfCanvas.Height - 28, number, PdfFont.Regular, 8, Muted, i);
        }
        return _canvas.Finish($"{m.Title} - {m.Site.Name} - {m.ReportId}", m.Generator, m.GeneratedAt);
    }

    private static string When(DateTimeOffset? t) => t is { } v ? ReportWords.Time(v) : "the beginning";
    /// <summary>The standard PDF fonts have no arrows, and a question mark in a path name reads like a gap.</summary>
    private static string Plain(string text) => text.Replace(" → ", " to ", StringComparison.Ordinal).Replace("→", " to ", StringComparison.Ordinal);

    /// <summary>One page: the answer first, large; then one labeled row per question; then what is not known and what COVE cannot see.</summary>
    private void FrontPage(FrontPageSection f)
    {
        _y += 4;
        Paragraph(f.Headline, PdfFont.Bold, 20, Navy, 6);
        Bar(f.Parts);
        Paragraph(f.HeadlineNote, PdfFont.Regular, 9, Ink, 6);
        foreach (var item in f.Items) Block(item.Label, item.Value, item.Details);
        Block("What is not known", null, f.NotKnown);
        Block("What this report cannot tell", null, f.Limits);
    }

    private void Bar(IReadOnlyList<FrontPagePart> parts)
    {
        const double height = 14;
        (double, double, double)[] colors = [Teal, Amber, Muted, Pale];
        var total = parts.Sum(p => p.Count);
        if (total == 0) return;
        double x = Left, legend = Left;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Count == 0) continue;
            var width = (double)parts[i].Count / total * (Right - Left);
            // A white edge keeps the parts apart when the page is printed in gray.
            _canvas.Fill(x, _y, Math.Max(1, width - 1.5), height, colors[i]);
            x += width;
            _canvas.Fill(legend, _y + height + 7, 7, 7, colors[i]);
            var words = string.Create(CultureInfo.InvariantCulture, $"{parts[i].Label}: {parts[i].Count}");
            _canvas.Text(legend + 11, _y + height + 13.5, words, PdfFont.Regular, 9, Ink);
            legend += 11 + PdfCanvas.Measure(words, PdfFont.Regular, 9) + 18;
        }
        _y += height + 20;
    }

    /// <summary>A row of the front page: the question on the left, the answer and its explanation on the right. Never split over pages.</summary>
    private void Block(string label, string? value, IReadOnlyList<string> details)
    {
        const double column = 132;
        var labels = PdfCanvas.Wrap(label, PdfFont.Bold, 9.5, column - 12);
        var lines = new List<(string Text, PdfFont Font, double Size)>();
        void Add(string text, PdfFont font, double size) => lines.AddRange(PdfCanvas.Wrap(Plain(text), font, size, Right - Left - column).Select(l => (l, font, size)));
        if (value is not null) Add(value, PdfFont.Bold, 11.5);
        foreach (var detail in details) Add(detail, PdfFont.Regular, 9);
        var height = Math.Max(labels.Count * 12.5, lines.Sum(l => l.Size * 1.32)) + 10;
        Ensure(height);
        _canvas.Line(Left, _y, Right, _y);
        for (var i = 0; i < labels.Count; i++) _canvas.Text(Left, _y + 14 + (i * 12.5), labels[i], PdfFont.Bold, 9.5, Navy);
        var y = _y + 3;
        foreach (var (text, font, size) in lines)
        {
            y += size * 1.32;
            _canvas.Text(Left + column, y - (size * 0.18), text, font, size, Ink);
        }
        _y += height;
    }

    private void NewPage() { _canvas.AddPage(); _y = Top; }
    private void Ensure(double height) { if (_y + height > Bottom) NewPage(); }

    private void Heading(string text, double keep = 64)
    {
        // Keep a heading with the start of what follows it.
        Ensure(keep);
        _y += 12;
        Paragraph(text, PdfFont.Bold, 13, Navy, 4);
    }

    private void Paragraph(string text, PdfFont font, double size, (double, double, double) color, double after)
    {
        foreach (var line in PdfCanvas.Wrap(Plain(text), font, size, Right - Left))
        {
            Ensure(size * 1.35);
            _y += size * 1.35;
            _canvas.Text(Left, _y - (size * 0.3), line, font, size, color);
        }
        _y += after;
    }

    private void Pairs(IEnumerable<(string Label, string Value)> pairs) =>
        Rows([2, 3], pairs.Select(p => new[] { p.Label, p.Value }).ToList(), header: null);

    private void Table(TableSection table)
    {
        if (table.Rows.Count == 0) { Paragraph("No rows.", PdfFont.Regular, 9, Ink, 4); return; }
        var across = table.Columns.Select((c, i) => (Column: c, i)).Where(c => !c.Column.Below).ToList();
        var below = table.Columns.Select((c, i) => (Column: c, i)).Where(c => c.Column.Below).ToList();
        string Cell(object?[] row, int i) => Plain(ReportWords.Cell(row[i], table.Columns[i].Key));
        Rows([.. across.Select(c => c.Column.Weight)], [.. table.Rows.Select(r => across.Select(c => Cell(r, c.i)).ToArray())], [.. across.Select(c => c.Column.Header)],
            [.. table.Rows.Select(r => (IReadOnlyList<string>)[.. below.Where(c => Cell(r, c.i).Length > 0).Select(c => c.Column.Header + ": " + Cell(r, c.i))])]);
        if (table.Total > table.Rows.Count) Paragraph(ReportText.Cut(table.Title, table.Rows.Count, table.Total), PdfFont.Bold, 9, Ink, 4);
    }

    private void Rows(double[] weights, IReadOnlyList<string[]> rows, string[]? header, IReadOnlyList<IReadOnlyList<string>>? below = null)
    {
        const double pad = 3;
        var (size, widths) = Columns(weights, rows, header, pad);
        var step = size * 1.3;

        (List<string>[] Lines, List<string> Notes, double Height) Lay(string[] cells, PdfFont font, IReadOnlyList<string> notes)
        {
            var lines = cells.Select((c, i) => PdfCanvas.Wrap(c, font, size, widths[i] - (2 * pad))).ToArray();
            foreach (var cell in lines)
                Limit(cell);
            var under = notes.SelectMany(n => PdfCanvas.Wrap(n, PdfFont.Regular, size, Right - Left - (6 * pad))).ToList();
            Limit(under);
            return (lines, under, ((lines.Max(l => l.Count) + under.Count) * step) + (2 * pad));
        }

        static void Limit(List<string> lines)
        {
            if (lines.Count <= MaxCellLines) return;
            lines.RemoveRange(MaxCellLines - 1, lines.Count - MaxCellLines + 1);
            lines.Add("[more text not shown]");
        }

        void Draw(string[] cells, bool head, IReadOnlyList<string> notes)
        {
            var font = head ? PdfFont.Bold : PdfFont.Regular;
            var (lines, under, height) = Lay(cells, font, notes);
            // A heading is never left alone at the end of a page.
            var needed = head && rows.Count > 0 ? height + Lay(rows[0], PdfFont.Regular, below?[0] ?? []).Height : height;
            if (_y + needed > Bottom && _y > Top)
            {
                NewPage();
                if (header is not null && !head) Draw(header, true, []);
            }
            if (head) _canvas.Fill(Left, _y, Right - Left, height, Shade);
            var x = Left;
            for (var i = 0; i < cells.Length; i++)
            {
                for (var n = 0; n < lines[i].Count; n++) _canvas.Text(x + pad, _y + pad + (step * (n + 1)) - 2.5, lines[i][n], font, size, Ink);
                x += widths[i];
            }
            var first = lines.Max(l => l.Count);
            for (var n = 0; n < under.Count; n++) _canvas.Text(Left + (3 * pad), _y + pad + (step * (first + n + 1)) - 2.5, under[n], PdfFont.Regular, size, Muted);
            _y += height;
            _canvas.Line(Left, _y, Right, _y);
        }

        if (header is not null) Draw(header, true, []);
        for (var i = 0; i < rows.Count; i++) Draw(rows[i], false, below?[i] ?? []);
        _y += 6;
    }

    /// <summary>
    /// Column widths that never break a heading inside a word. A table whose words do not fit is set in smaller type, down to
    /// 7 points. If long words still do not fit, the short ones (dates, states) stay whole and the longest break.
    /// </summary>
    internal static (double Size, double[] Widths) Columns(double[] weights, IReadOnlyList<string[]> rows, string[]? header, double pad)
    {
        const double available = Right - Left, longest = 90, smallest = 7;
        for (var size = 8.5; ; size -= 0.5)
        {
            double Word(string text, PdfFont font) => text.Split(' ', '\n').Max(w => PdfCanvas.Measure(w, font, size)) + (2 * pad) + 0.1;
            var least = weights.Select((_, i) => header is null ? 0 : Word(header[i], PdfFont.Bold)).ToArray();
            var wanted = least.Select((w, i) => Math.Max(w, Math.Min(longest, rows.Count == 0 ? 0 : rows.Max(r => Word(r[i], PdfFont.Regular))))).ToArray();
            if (wanted.Sum() > available)
            {
                if (size > smallest || (least.Sum() > available && size > 5)) continue;
                var left = available - least.Sum();
                foreach (var i in Enumerable.Range(0, weights.Length).OrderBy(i => wanted[i] - least[i]).ToList())
                {
                    var more = Math.Clamp(wanted[i] - least[i], 0, Math.Max(0, left));
                    least[i] += more;
                    left -= more;
                }
                return (size, least);
            }
            // Share by weight, but never below what a column's words need.
            var held = new HashSet<int>();
            while (true)
            {
                var (room, shares) = (available - held.Sum(i => wanted[i]), weights.Where((_, i) => !held.Contains(i)).Sum());
                var small = Enumerable.Range(0, weights.Length).Where(i => !held.Contains(i) && weights[i] / shares * room < wanted[i]).ToList();
                if (small.Count == 0) return (size, [.. weights.Select((w, i) => held.Contains(i) ? wanted[i] : w / shares * room)]);
                held.UnionWith(small);
            }
        }
    }
}
