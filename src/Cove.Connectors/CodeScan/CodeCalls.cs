using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>What stands around a name. A pattern reads forward only, so this looks back, and never far.</summary>
internal static partial class CodeCalls
{
    private const int Reach = 400;

    [GeneratedRegex(@"^(?i:set|with|add|use|put)", RegexOptions.NonBacktracking)]
    private static partial Regex Chooses();
    [GeneratedRegex(@"(?i:permit|allow|valid|match|support|contain|include|exist|equal|compare|indexof|startswith|endswith|prefix|remove)|(?:^|_)(?:has|is|can)(?:_|[A-Z]|$)|[a-z0-9](?:Has|Is|Can)[A-Z]", RegexOptions.NonBacktracking)]
    private static partial Regex Asks();
    [GeneratedRegex(@"^(?i:of|\w+Of|(?:as|new)?(?:list|set|array|slice)\w*|string|byte)$", RegexOptions.NonBacktracking)]
    private static partial Regex Collects();

    /// <summary>Whether the name is given to a call that only asks about it: hostKeyAllowed("ssh-rsa") does, and setAllowedKex("…") chooses.</summary>
    public static bool OnlyAsks(string code, int at)
    {
        var from = at;
        for (var depth = 0; depth < 5 && Around(code, from) is var (bracket, position); depth++)
        {
            from = position;
            if (bracket != '(') continue;
            var end = position;
            while (end > 0 && code[end - 1] is ' ' or '\t') end--;
            var start = end;
            while (start > 0 && end - start < Reach && (char.IsAsciiLetterOrDigit(code[start - 1]) || code[start - 1] == '_')) start--;
            var name = code[start..end];
            // List.of("…") says nothing, but what it is given to does.
            if (!Collects().IsMatch(name)) return Asks().IsMatch(name) && !Chooses().IsMatch(name);
        }
        return false;
    }

    /// <summary>Whether what stands from start to end is one entry of a table in braces, as in { "md5", 16, EVP_md5 } and not in { .hash = EVP_md5 }.</summary>
    public static bool IsRow(string code, int start, int end)
    {
        while (end < code.Length && char.IsWhiteSpace(code[end])) end++;
        if (end == code.Length || code[end] is not (',' or '}')) return false;
        var before = start - 1;
        while (before >= 0 && (char.IsWhiteSpace(code[before]) || code[before] == '&')) before--;
        return before >= 0 && code[before] is ',' or '{' && Around(code, start) is ('{', _);
    }

    /// <summary>The bracket that is open where the position is, and where it stands. Null when there is none near, or a statement ends before it.</summary>
    private static (char Bracket, int Position)? Around(string code, int at)
    {
        var closed = 0;
        for (var i = at - 1; i >= Math.Max(0, at - Reach); i--)
        {
            var c = code[i];
            if (c is '"')
            {
                // Over a text, whose brackets are no code.
                var open = code.LastIndexOf('"', Math.Max(0, i - 1), Math.Min(i, Reach));
                if (open < 0) return null;
                i = open;
            }
            else if (c is ')' or '}' or ']') closed++;
            else if (c is '(' or '{' or '[' && --closed < 0) return (c, i);
            else if (c == ';' && closed == 0) return null;
        }
        return null;
    }
}
