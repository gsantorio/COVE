using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// Finds the lines on which reading one line alone cannot tell code from text: a line inside a text that runs over several lines, a line
/// with a text inside another text, as in <c>"${f("x")}"</c>, a raw text whose quotes mean nothing, and text between the tags of a page.
/// What stands on such a line may be a password, so only the names the rules matched are kept of it. When in doubt, a line is one of them.
/// </summary>
internal static partial class TextLines
{
    /// <summary>What the position is in: code, a text, the inside of a tag, or what stands between two tags.</summary>
    private enum In { Code, Text, Tag, Between }

    /// <param name="Close">What ends a text.</param>
    /// <param name="Hole">What starts code inside a text, such as <c>${</c>. Null when nothing does.</param>
    /// <param name="Name">The element of a tag. For code, the element whose end it ends with, such as script.</param>
    private sealed record Part(In Kind, string Close = "", string? Hole = null, bool Escapes = false, bool ManyLines = false, string? Name = null)
    {
        /// <summary>How many braces are open in this code.</summary>
        public int Depth { get; set; }
    }

    [GeneratedRegex(@"</\s*(?<name>[\w.:-]*)\s*>", RegexOptions.NonBacktracking)]
    private static partial Regex EndTag();

    /// <summary>The lines, from 1. The pass only goes forward, so its time grows with the length of the file and no faster.</summary>
    public static IReadOnlySet<int> Of(string text, string kind)
    {
        var lines = new HashSet<int>();
        if (kind is not ("java" or "kotlin" or "csharp" or "go" or "c" or "python" or "javascript")) return lines;
        var parts = new Stack<Part>();
        parts.Push(new(In.Code));
        var open = new SourceText.Unclosed();
        var ends = new Dictionary<string, int>(StringComparer.Ordinal);
        if (kind == "javascript") foreach (Match end in EndTag().Matches(text)) ends[end.Groups["name"].Value] = end.Index;
        // The last position that is no space and no comment: it decides whether a / starts a pattern and a < a tag.
        var (line, before, i) = (1, -1, 0);
        // Where each text starts that the position is in.
        var texts = new Stack<int>();

        bool Has(int at, string mark) => string.CompareOrdinal(text, at, mark, 0, mark.Length) == 0;
        void Step(int to)
        {
            for (; i < to && i < text.Length; i++)
                if (text[i] == '\n')
                {
                    line++;
                    if (texts.Count > 0) lines.Add(line);
                }
        }
        void Open(Part text)
        {
            // A text in a text: both are unsure from where they start. The ones further out were noted when the outer one opened.
            if (texts.TryPeek(out var outer)) lines.UnionWith([outer, line]);
            parts.Push(text);
            texts.Push(line);
        }
        void Shut()
        {
            if (parts.Pop().Kind == In.Text) texts.Pop();
        }

        while (i < text.Length)
        {
            var part = parts.Peek();
            var c = text[i];
            if (part.Kind == In.Text)
            {
                if (part.Escapes && c == '\\') Step(i + (Has(i + 1, "\r\n") ? 3 : 2));
                else if (Has(i, part.Close))
                {
                    // Two quotes are one in @"...", and one more can stand before the end of """...""".
                    if (part.Name == "@" && Has(i + 1, "\"")) { Step(i + 2); continue; }
                    if (part.Close.Length >= 3) while (Has(i + 1, part.Close)) i++;
                    Step(i + part.Close.Length);
                    Shut();
                    before = i - 1;
                }
                else if (part.Hole is { } hole && Has(i, hole))
                {
                    // {{ is a brace and no hole.
                    if (hole == "{" && Has(i + 1, "{")) { Step(i + 2); continue; }
                    Step(i + hole.Length);
                    before = i - 1;
                    parts.Push(new(In.Code, new string('}', Math.Max(1, hole.Count(b => b == '{')))));
                }
                else if (c == '\n' && !part.ManyLines) Shut();
                else Step(i + 1);
                continue;
            }
            if (part.Kind == In.Between)
            {
                if (Has(i, "</"))
                {
                    var end = open.After(text, ">", i);
                    Step(end < 0 ? text.Length : end);
                    Shut();
                    before = i - 1;
                }
                else if (Has(i, "<!--"))
                {
                    var end = open.After(text, "-->", i);
                    lines.Add(line);
                    texts.Push(line);
                    Step(end < 0 ? i + 4 : end);
                    texts.Pop();
                }
                else if (c == '<' && Tag() is { } inner) { Step(i + 1 + inner.Length); parts.Push(new(In.Tag, Name: inner)); }
                else if (c == '{') { Step(i + 1); before = i - 1; parts.Push(new(In.Code, "}")); }
                else
                {
                    if (!char.IsWhiteSpace(c)) lines.Add(line);
                    Step(i + 1);
                }
                continue;
            }
            if (part.Kind == In.Tag)
            {
                if (c is '"' or '\'') { Open(new(In.Text, c.ToString(), ManyLines: true)); Step(i + 1); }
                else if (c == '{') { Step(i + 1); before = i - 1; parts.Push(new(In.Code, "}")); }
                else if (c == '>')
                {
                    var whole = text[i - 1] == '/' || !ends.TryGetValue(part.Name!, out var end) || end < i;
                    Step(i + 1);
                    Shut();
                    before = i - 1;
                    if (!whole) parts.Push(part.Name == "script" ? new(In.Code, Name: "script") : new(In.Between));
                }
                else Step(i + 1);
                continue;
            }

            // Code.
            if (kind == "python" ? c == '#' : Has(i, "//")) { Step(text.IndexOf('\n', i) is var end && end < 0 ? text.Length : end); continue; }
            if (kind != "python" && Has(i, "/*") && open.After(text, "*/", i + 2) is var after and > 0) { Step(after); continue; }
            if (part.Name is not null && Has(i, "</script")) { Step(open.After(text, ">", i) is var end && end < 0 ? text.Length : end); Shut(); before = i - 1; continue; }
            if (char.IsWhiteSpace(c)) { Step(i + 1); continue; }
            if (c == '{') part.Depth++;
            else if (c == '}')
            {
                if (part.Depth > 0) part.Depth--;
                else if (part.Close.Length > 0)
                {
                    Step(i + (Has(i, part.Close) ? part.Close.Length : 1));
                    Shut();
                    before = i - 1;
                    continue;
                }
            }
            else if (kind == "javascript" && c == '/' && i >= open.NoRegexBefore && SourceText.MayStartRegex(text, before + 1) && SourceText.AfterRegex(text, i, open) is var pattern and > 0)
            {
                Step(pattern);
                before = i - 1;
                continue;
            }
            else if (kind == "javascript" && c == '<' && Tag() is { } tag && (before < 0 || text[before] == '>' || SourceText.MayStartRegex(text, before + 1)))
            {
                Step(i + 1 + tag.Length);
                parts.Push(new(In.Tag, Name: tag));
                continue;
            }
            else if (c is '"' or '\'' or '`' && Literal() is { } literal)
            {
                Open(literal.Text);
                Step(i + literal.Start);
                continue;
            }
            before = i;
            Step(i + 1);
        }
        // A mark that is never closed may be an odd one. Then code and text are the wrong way round from there on, or were before it.
        if (parts.Any(p => p.ManyLines)) lines.UnionWith(Enumerable.Range(texts.Last() + 1, line - texts.Last()));
        return lines;

        // The element of a tag that starts here and has an end further on: "<" alone is a comparison, and "<string>" a type.
        string? Tag()
        {
            var end = i + 1;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || end > i + 1 && text[end] is '.' or ':' or '-' or '_')) end++;
            var name = text[(i + 1)..end];
            return name.Length > 0 ? char.IsAsciiLetter(name[0]) ? parts.Peek().Kind == In.Between || ends.TryGetValue(name, out var last) && last > i || SelfClosed(end) ? name : null : null
                : Has(end, ">") && ends.TryGetValue("", out var closed) && closed > i ? name : null;
        }

        // <Icon name="x" /> has no end tag. Its texts are as any others, so it is enough to look for its end on this line.
        bool SelfClosed(int from)
        {
            for (var at = from; at < text.Length && at < from + 200 && text[at] is not ('\n' or '<' or ';'); at++)
                if (text[at] == '>') return text[at - 1] == '/';
            return false;
        }

        (int Start, Part Text)? Literal()
        {
            var c = text[i];
            string Before(int count) => text[Math.Max(0, i - count)..i];
            if (c == '`') return kind is "javascript" ? (1, new(In.Text, "`", "${", Escapes: true, ManyLines: true)) : kind is "go" ? (1, new(In.Text, "`", ManyLines: true)) : null;
            // 1'000'000 in C++.
            if (c == '\'' && kind == "c" && i > 0 && char.IsAsciiHexDigit(text[i - 1]) && i + 2 < text.Length && char.IsAsciiHexDigit(text[i + 1]) && text[i + 2] != '\'') return null;
            var marks = 1;
            while (i + marks < text.Length && text[i + marks] == c && (marks < 3 || kind == "csharp" && c == '"')) marks++;
            if (kind == "python")
            {
                var prefix = Before(2);
                var hole = prefix.EndsWith('f') || prefix.EndsWith('F') || prefix.Length == 2 && prefix[0] is 'f' or 'F' && prefix[1] is 'r' or 'R' or 'b' or 'B' ? "{" : null;
                return marks >= 3 ? (3, new(In.Text, new string(c, 3), hole, Escapes: true, ManyLines: true)) : (1, new(In.Text, c.ToString(), hole, Escapes: true));
            }
            if (c == '"' && kind == "c" && i > 0 && text[i - 1] == 'R' && text.IndexOf('(', i, Math.Min(18, text.Length - i)) is var bracket and > 0)
            {
                lines.Add(line);
                return (bracket - i + 1, new(In.Text, ")" + text[(i + 1)..bracket] + "\"", ManyLines: true));
            }
            if (c == '"' && kind == "csharp")
            {
                var at = i - 1;
                var verbatim = false;
                var dollars = 0;
                for (; at >= 0 && text[at] is '$' or '@'; at--)
                {
                    if (text[at] == '@') verbatim = true;
                    else dollars++;
                }
                var hole = dollars == 0 ? null : new string('{', dollars);
                if (marks >= 3 && !verbatim)
                {
                    // Longer marks than three are not known where a single line is read.
                    if (marks > 3) lines.Add(line);
                    return (marks, new(In.Text, new string('"', marks), hole, ManyLines: true));
                }
                return (1, new(In.Text, "\"", hole, Escapes: !verbatim, ManyLines: verbatim, Name: verbatim ? "@" : null));
            }
            if (c == '"' && marks == 3 && kind is "java" or "kotlin") return (3, new(In.Text, "\"\"\"", kind == "kotlin" ? "${" : null, Escapes: kind == "java", ManyLines: true));
            return (1, new(In.Text, c.ToString(), kind == "kotlin" && c == '"' ? "${" : null, Escapes: true));
        }
    }
}
