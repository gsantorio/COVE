using System.Text;
using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>Reads a source file as text: leaves comments out, finds lines, and cleans a line before it is kept.</summary>
public static partial class SourceText
{
    public const int MaxLine = 240;
    /// <summary>How much of a cleaned line the patterns look at. Nothing past it can be kept.</summary>
    private const int Window = 2000;
    private const int CutTail = 200;
    private const int CheckEvery = 4096;
    private const string Hidden = "…";

    /// <summary>
    /// The same text with every comment blanked, so offsets and line numbers stay as they are, and how many lines held a comment.
    /// The text is null when <paramref name="stop"/> said so. The pass only goes forward: a delimiter that is never closed is looked for
    /// once, and then is code. So an odd comment mark never hides the rest of the file.
    /// </summary>
    public static (string? Text, int CommentLines) WithoutComments(string text, string style, string kind = "", Func<bool>? stop = null)
    {
        if (style == "none") return (text, 0);
        var result = new StringBuilder(text.Length);
        var open = new Unclosed();
        var (lines, i, check) = (0, 0, 0);
        while (i < text.Length)
        {
            if (i >= check)
            {
                if (stop?.Invoke() == true) return (null, lines);
                check = i + CheckEvery;
            }
            var end = CommentEnd(text, i, style, open);
            if (end > i)
            {
                lines++;
                for (var j = i; j < end; j++)
                {
                    result.Append(text[j] == '\n' ? '\n' : ' ');
                    if (text[j] == '\n' && j + 1 < end) lines++;
                }
            }
            else
            {
                end = style == "hash" ? i + 1 : AfterLiteral(text, i, kind, open);
                result.Append(text, i, end - i);
            }
            i = end;
        }
        return (result.ToString(), lines);
    }

    /// <summary>What was looked for up to the end of the file, or of a line, and not found. It is not looked for again.</summary>
    internal sealed class Unclosed
    {
        private readonly HashSet<string> _marks = [];
        /// <summary>Up to here no regular expression of JavaScript ends.</summary>
        public int NoRegexBefore;

        /// <summary>The position after the next <paramref name="mark"/>, or -1.</summary>
        public int After(string text, string mark, int from)
        {
            if (_marks.Contains(mark)) return -1;
            var at = from > text.Length ? -1 : text.IndexOf(mark, from, StringComparison.Ordinal);
            if (at < 0) _marks.Add(mark);
            return at < 0 ? -1 : at + mark.Length;
        }

        public bool Gone(string mark) => _marks.Contains(mark);
        public void Lose(string mark) => _marks.Add(mark);
    }

    private static bool Has(string text, int i, string mark) => string.CompareOrdinal(text, i, mark, 0, mark.Length) == 0;

    /// <summary>Where the comment that starts here ends, or the same position when none starts here.</summary>
    private static int CommentEnd(string text, int i, string style, Unclosed open)
    {
        int Line() => text.IndexOf('\n', i) is var at && at < 0 ? text.Length : at;
        int Until(string mark, int length) => open.After(text, mark, i + length) is var at && at < 0 ? i : at;
        var c = text[i];
        if (style == "slashes")
            // After a backslash it is part of a pattern, as in /\/*$/.
            return c != '/' || (i > 0 && text[i - 1] == '\\') ? i : Has(text, i, "//") ? Line() : Has(text, i, "/*") ? Until("*/", 2) : i;
        if (style == "python")
            // A text in triple quotes is almost always documentation.
            return c == '#' ? Line() : Has(text, i, "\"\"\"") ? Until("\"\"\"", 3) : Has(text, i, "'''") ? Until("'''", 3) : i;
        // Configuration: # starts a comment at the start of a line, after a space or after a ;. A ; does so only at the start of a line.
        var first = i == 0 || text[i - 1] == '\n';
        return (c == '#' && (first || char.IsWhiteSpace(text[i - 1]) || text[i - 1] == ';')) || (c == ';' && first) ? Line() : i;
    }

    /// <summary>The position after the string or the JavaScript pattern that starts here, or the next position.</summary>
    private static int AfterLiteral(string text, int i, string kind, Unclosed open)
    {
        var quote = text[i];
        if (quote == '/' && kind == "javascript" && i >= open.NoRegexBefore && MayStartRegex(text, i)) return AfterRegex(text, i, open) is var end && end < 0 ? i + 1 : end;
        if (quote == '`')
        {
            if (open.Gone("`")) return i + 1;
            var after = Close(text, i + 1, '`', escapes: kind != "go", wholeFile: true);
            if (after < 0) open.Lose("`");
            return after < 0 ? i + 1 : after;
        }
        if (quote is not ('"' or '\'')) return i + 1;
        if (IsVerbatim(text, i, kind) && open.After(text, "\"", i + 1) is var closed and > 0) return closed;
        return Close(text, i + 1, quote, escapes: true, wholeFile: false) is var at && at >= 0 ? at : text.IndexOf('\n', i) is var line && line < 0 ? text.Length : line;
    }

    /// <summary>The position after the closing quote, or -1 when the line, or the file, ends first.</summary>
    private static int Close(string text, int from, char quote, bool escapes, bool wholeFile)
    {
        for (var j = from; j < text.Length; j++)
        {
            if (text[j] == quote) return j + 1;
            if (text[j] == '\n' && !wholeFile) return -1;
            if (text[j] == '\\' && escapes) j++;
        }
        return -1;
    }

    /// <summary>C# @"..." has no escapes: a backslash before the closing quote belongs to the text.</summary>
    private static bool IsVerbatim(string text, int i, string kind) =>
        kind == "csharp" && text[i] == '"' && i > 0 && (text[i - 1] == '@' || (text[i - 1] == '$' && i > 1 && text[i - 2] == '@'));

    /// <summary>Whether a / is the start of a pattern and not a division: it follows an operator, an opening bracket or a word such as return.</summary>
    internal static bool MayStartRegex(string text, int i)
    {
        var j = i - 1;
        while (j >= 0 && char.IsWhiteSpace(text[j])) j--;
        if (j < 0 || "(,=:[!&|?{;+~^%*".Contains(text[j]) || (text[j] == '>' && j > 0 && text[j - 1] == '=')) return true;
        var word = j;
        while (word >= 0 && j - word < 8 && char.IsAsciiLetter(text[word])) word--;
        return text[(word + 1)..(j + 1)] is "return" or "typeof" or "case" or "in" or "of" or "else" or "do" or "void" or "await" or "yield";
    }

    internal static int AfterRegex(string text, int i, Unclosed open)
    {
        var inClass = false;
        var j = i + 1;
        // Two slashes are a comment, which was looked for before.
        for (; j < text.Length && text[j] != '\n'; j++)
        {
            if (text[j] == '\\') j++;
            else if (text[j] == '[') inClass = true;
            else if (text[j] == ']') inClass = false;
            else if (text[j] == '/' && !inClass) return j + 1;
        }
        open.NoRegexBefore = j;
        return -1;
    }

    /// <summary>Where each line starts.</summary>
    public static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) starts.Add(i + 1);
        return [.. starts];
    }

    public static int LineOf(int[] starts, int offset) => Array.BinarySearch(starts, offset) is var at && at >= 0 ? at + 1 : ~at;

    public static string LineAt(string text, int[] starts, int line) =>
        text[starts[line - 1]..(line < starts.Length ? starts[line] : text.Length)];

    // Safe on a line cut to the window: see CodeRule for what a timeout does to longer texts.
    private const int PatternTime = 1000;
    [GeneratedRegex("""[A-Za-z0-9+/=_-]{24,}""", RegexOptions.NonBacktracking, PatternTime)]
    private static partial Regex LongRun();
    /// <summary>A setting with a name such as password, in a file where values stand without quotes. Everything after it goes.</summary>
    [GeneratedRegex("""(?i)(?<name>(?:pass|pwd|secret|token|credential|auth|api[_.-]?key|private[_.-]?key|access[_.-]?key)[\w.-]*["']?(?:\s*[=:>]\s*|\s+))(?<value>[^\s=:>].*)""", RegexOptions.NonBacktracking, PatternTime)]
    private static partial Regex NamedValue();
    /// <summary>Eight or more numbers in a row: a key can be written as its bytes. It must not start with something optional, such as a
    /// sign: .NET 10.0.16 then finds only the last of several rows in this mode.</summary>
    [GeneratedRegex("""[0-9]\w*(?:\.to\w+\(\))?(?:\s*,\s*(?:\(\s*\w+(?:\s+\w+)?\s*\)\s*)?[-+~]?[0-9]\w*(?:\.to\w+\(\))?){7,}""", RegexOptions.NonBacktracking, PatternTime)]
    private static partial Regex Numbers();
    [GeneratedRegex("""://[^\s/@]+@""", RegexOptions.NonBacktracking, PatternTime)]
    private static partial Regex Login();

    /// <summary>A run of 24 or more characters of hex or base64.</summary>
    public static bool LooksLikeKey(string text) => text.Length >= 24 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=' or '_' or '-');

    /// <summary>
    /// The line as it may be kept, at most <see cref="MaxLine"/> long: every text in quotes is replaced, except one that
    /// <paramref name="isName"/> says is the name of an algorithm. Outside quotes, values of settings such as password, long rows of numbers
    /// and what looks like a key go too. Null when the line could not be cleaned in time: then it is not kept.
    /// </summary>
    public static string? Clean(string line, Func<string, bool> isName, string kind = "")
    {
        var text = WithoutQuoted(new string([.. line.Select(c => char.IsControl(c) ? ' ' : c)]).Trim(), isName, kind);
        // WithoutQuoted stops at the window too, so a text of that length was cut.
        var cut = text.Length >= Window;
        if (cut) text = text[..Window];
        try
        {
            if (kind is "config" or "ssh" or "data" or "key") text = NamedValue().Replace(text, m => m.Groups["name"].Value + Hidden);
            text = Numbers().Replace(text, Hidden);
            text = Login().Replace(text, "://" + Hidden + "@");
            // A long run is mostly a name in the code. It is key material when it is hex, or mixes cases and digits as base64 does.
            text = LongRun().Replace(text, m => LooksRandom(m.Value) && !isName(m.Value) ? Hidden : m.Value);
        }
        catch (RegexMatchTimeoutException) { return null; }
        // What stands at the cut may be the start of a key, too short to be seen as one.
        if (cut) text = text[..Math.Max(0, text.Length - CutTail)] + Hidden;
        return text.Length <= MaxLine ? text : text[..(MaxLine - 1)] + Hidden;
    }

    /// <summary>All that is kept of a line that may hold more than code: the names of the algorithms on it. Null when it names none.</summary>
    public static string? OnlyNames(IEnumerable<string> names) =>
        string.Join(' ', names.Select(name => name + " " + Hidden)) is { Length: > 0 } all ? Hidden + " " + (all.Length <= MaxLine - 2 ? all : all[..(MaxLine - 3)] + Hidden) : null;

    private static string WithoutQuoted(string text, Func<string, bool> isName, string kind)
    {
        var result = new StringBuilder(Math.Min(text.Length, Window * 2));
        var open = new Unclosed();
        var first = -1;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '/' && kind == "javascript" && i >= open.NoRegexBefore && MayStartRegex(text, i) && AfterRegex(text, i, open) is var after and > 0)
            {
                Append("/" + Hidden + "/");
                i = after;
                continue;
            }
            if (c is not ('"' or '\'' or '`'))
            {
                if (result.Length < Window) result.Append(c);
                i++;
                continue;
            }
            var size = i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c ? 3 : 1;
            var mark = new string(c, size);
            var end = size == 3 || IsVerbatim(text, i, kind) ? open.After(text, mark, i + size) : Close(text, i + 1, c, escapes: c != '`' || kind != "go", wholeFile: true);
            if (first < 0) first = Math.Min(result.Length, Window);
            if (end < 0)
            {
                // A text that goes on below. When it is an odd quote instead, what was taken for code and for text may be the wrong way round.
                if (size == 1 && c != '`') result.Length = first;
                Append(mark + Hidden);
                break;
            }
            var inside = text[(i + size)..(end - size)];
            Append(mark + (inside.Length == 0 || (result.Length < Window && inside.Length <= CodeScanner.MaxAlgorithm && isName(inside)) ? inside : Hidden) + mark);
            i = end;
        }
        return result.ToString();

        void Append(string part)
        {
            if (result.Length < Window) result.Append(part);
        }
    }

    private static bool LooksRandom(string run)
    {
        var digits = run.Count(char.IsAsciiDigit);
        return (digits > 0 && run.All(char.IsAsciiHexDigit)) || (digits >= 4 && run.Any(char.IsAsciiLetterUpper) && run.Any(char.IsAsciiLetterLower) && !run.Contains('_'));
    }
}
