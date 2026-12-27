using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cove.Reporting.Writers;

internal enum PdfFont { Regular, Bold }

/// <summary>
/// Smallest useful PDF 1.7 writer: A4 pages, the standard Helvetica fonts (never embedded, so no font file is needed),
/// text, rules and the COVE mark. It cannot write scripts, links, attachments or forms. Coordinates are points from the top left.
/// Text outside WinAnsi is shown as '?'. The document carries title and language but no structure tags.
/// </summary>
internal sealed class PdfCanvas
{
    internal const double Width = 595, Height = 842;
    private readonly List<StringBuilder> _pages = [];

    internal int PageCount => _pages.Count;
    internal void AddPage() => _pages.Add(new StringBuilder());

    internal void Text(double x, double y, string text, PdfFont font, double size, (double R, double G, double B) color, int? page = null) =>
        Page(page).Append(N(color.R)).Append(' ').Append(N(color.G)).Append(' ').Append(N(color.B)).Append(" rg BT /").Append(font == PdfFont.Bold ? "F2" : "F1").Append(' ').Append(N(size))
            .Append(" Tf ").Append(N(x)).Append(' ').Append(N(Height - y)).Append(" Td (").Append(Escape(text)).Append(") Tj ET\n");

    internal void Line(double x1, double y1, double x2, double y2, double gray = 0.75, int? page = null) =>
        Page(page).Append(N(gray)).Append(" G 0.5 w ").Append(N(x1)).Append(' ').Append(N(Height - y1)).Append(" m ").Append(N(x2)).Append(' ').Append(N(Height - y2)).Append(" l S\n");

    internal void Fill(double x, double y, double width, double height, (double R, double G, double B) color) =>
        Page(null).Append(N(color.R)).Append(' ').Append(N(color.G)).Append(' ').Append(N(color.B)).Append(" rg ").Append(N(x)).Append(' ').Append(N(Height - y - height)).Append(' ').Append(N(width)).Append(' ').Append(N(height)).Append(" re f\n");

    /// <summary>
    /// The COVE mark in a square of the given size with its top left corner at (x, y): the outlines of the brand file
    /// (docs/web/design/Brand/Orbit), filled in its two colors. The matrix is the drawing's own placement (centerd,
    /// turned by -30 degrees, flattened), scaled, with y turned to count upwards as a page does.
    /// </summary>
    internal void Mark(double x, double y, double size, int? page = null)
    {
        const double Cos = 0.8660254, Sin = -0.5, Wide = 0.52, High = 0.37;
        var k = size / 100;
        Page(page).Append("q ").Append(Fine(k * Wide * Cos)).Append(' ').Append(Fine(-k * Wide * Sin)).Append(' ').Append(Fine(-k * High * Sin)).Append(' ').Append(Fine(-k * High * Cos)).Append(' ')
            .Append(N(x + (50 * k))).Append(' ').Append(N(Height - y - (50 * k))).Append(" cm 0.063 0.137 0.22 rg ").Append(MarkBands).Append(" f 0.957 0.357 0.176 rg ").Append(MarkFold).Append(" f Q\n");
    }

    private const string MarkBands = "-82.904 55.919 m -99.476 31.35 -104.297 0.696 -96.066 -27.773 c -87.835 -56.243 -67.4 -79.596 -40.275 -91.531 c -13.149 -103.467 17.874 -102.756 44.424 -89.591 c 70.975 -76.425 90.319 -52.161 97.237 -23.345 c 86 -49 55 -64 20 -64 c -27 -64 -89 -30 -89 21 c -89 33 -86 46 -82.904 55.919 c h 99.255 -12.187 m 101.286 4.355 99.15 21.143 93.042 36.65 c 86.933 52.157 77.046 65.891 64.279 76.604 c 52.787 86.246 39.5 92 26 92 c -3 92 -34 59 -43 26 c -19 58.5 23 67 58 49 c 83.3 35.989 97.1 12.85 99.255 -12.187 c h -42 -32 m -61 -13 -59 9 -50 35 c -38 69.667 -12 96 13.917 99.027 c -6.995 101.966 -28.301 98.209 -46.947 88.295 c -66.1 78.116 -76.2 60 -76.2 37 c -76.2 8 -62 -19 -42 -32 c h";
    private const string MarkFold = "-34 -38 m 7 -65 89 -55 89 -11 c 89 13.1 55 44 9 49 c 38 33 60 0 32.5 -25 c 16 -40 -11.5 -43 -34 -38 c h";

    private StringBuilder Page(int? index) => _pages[index ?? _pages.Count - 1];
    private static string Fine(double v) => Math.Round(v, 5).ToString("0.#####", CultureInfo.InvariantCulture);
    private static string N(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

    internal byte[] Finish(string title, string producer, DateTimeOffset created)
    {
        // 1 catalog, 2 page tree, 3-4 fonts, 5 information, then a page and its content for each page.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /Lang (en-US) /ViewerPreferences << /DisplayDocTitle true >> >>",
            $"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(' ', _pages.Select((_, i) => $"{6 + (i * 2)} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            $"<< /Title ({Escape(title)}) /Producer ({Escape(producer)}) /CreationDate (D:{created.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}Z) >>",
        };
        for (var i = 0; i < _pages.Count; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {7 + (i * 2)} 0 R >>");
            objects.Add($"<< /Length {_pages[i].Length} >>\nstream\n{_pages[i]}\nendstream");
        }

        // Everything written is ASCII, so character counts are byte offsets.
        var body = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(body.Length);
            body.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var id = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(body.ToString())))[..32];
        var xref = body.Length;
        body.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) body.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        body.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info 5 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(body.ToString());
    }

    /// <summary>A PDF literal string body: delimiters escaped, every non-ASCII WinAnsi byte as an octal escape, controls as spaces.</summary>
    internal static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var b = WinAnsi(rune.Value);
            if (b is '(' or ')' or '\\') sb.Append('\\').Append((char)b);
            else if (b < 0x80) sb.Append((char)b);
            else sb.Append('\\').Append(Convert.ToString(b, 8));
        }
        return sb.ToString();
    }

    private static int WinAnsi(int rune) => rune switch
    {
        < 0x20 or 0x7F => ' ',
        < 0x7F => rune,
        >= 0xA0 and <= 0xFF => rune,
        0x20AC => 0x80,
        0x2026 => 0x85,
        0x2018 => 0x91,
        0x2019 => 0x92,
        0x201C => 0x93,
        0x201D => 0x94,
        0x2022 => 0x95,
        0x2013 => 0x96,
        0x2014 => 0x97,
        0x2122 => 0x99,
        _ => '?',
    };

    internal static double Measure(string text, PdfFont font, double size)
    {
        var table = font == PdfFont.Bold ? BoldWidths : RegularWidths;
        // Characters outside ASCII use a wide estimate: a line may break early but never overruns its column.
        return text.EnumerateRunes().Sum(r => r.Value is >= 0x20 and < 0x7F ? table[r.Value - 0x20] : 1000) * size / 1000;
    }

    internal static List<string> Wrap(string text, PdfFont font, double size, double width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (Measure(next, font, size) <= width) { line = next; continue; }
                if (line.Length > 0) lines.Add(line);
                line = "";
                // A word wider than the column (an identifier, a digest) is split rather than cut.
                foreach (var rune in word.EnumerateRunes())
                {
                    if (line.Length > 0 && Measure(line + rune, font, size) > width) { lines.Add(line); line = ""; }
                    line += rune.ToString();
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    // Advance widths of the standard Helvetica fonts for 0x20-0x7E, in thousandths of an em (Adobe font metrics).
    private static readonly int[] RegularWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];
    private static readonly int[] BoldWidths =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    ];
}
