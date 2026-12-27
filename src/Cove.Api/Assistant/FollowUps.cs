namespace Cove.Api.Assistant;

/// <summary>
/// Questions a person could ask next. The model is asked to end its answer with them in a marked block, so they cost no
/// second request. What comes back is a model's text: anything that is not a short, single question is dropped, never cut.
/// </summary>
public static class FollowUps
{
    public const int Max = 3;
    public const int MaxLength = 90;
    private const string Open = "<follow-ups>";
    private const string Close = "</follow-ups>";

    public const string Instruction =
        "End the answer with up to three short questions this person could ask next, in exactly this form, one question on each line:\n" +
        Open + "\nfirst question\nsecond question\n" + Close + "\n" +
        "COVE shows them as buttons, so do not write them, or a heading for them, anywhere else in the answer, and write nothing after the block. " +
        "Each must be one that the data or the product guide can answer, such as one about source code, CBOMs or goals when the data holds them, or a general question about cryptography. Each must be shorter than 90 characters. Leave the block out when nothing useful comes to mind.";

    /// <summary>
    /// The answer without its questions, and the questions. They are taken from the marked block and, because a model
    /// sometimes writes them out as well, from a closing section headed "Follow-ups". An answer cut off inside the block
    /// loses the rest of it.
    /// </summary>
    public static (string Reply, IReadOnlyList<string> Questions) Split(string answer)
    {
        var (reply, marked) = CutBlock(answer);
        var (rest, written) = CutSection(reply);
        return (rest, Clean(marked.Concat(written)));
    }

    private static (string Reply, IEnumerable<string> Lines) CutBlock(string answer)
    {
        var start = answer.LastIndexOf(Open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return (answer, []);
        var from = start + Open.Length;
        var end = answer.IndexOf(Close, from, StringComparison.OrdinalIgnoreCase);
        var inside = end < 0 ? answer[from..] : answer[from..end];
        var reply = (answer[..start].TrimEnd() + (end < 0 ? "" : "\n\n" + answer[(end + Close.Length)..].Trim())).Trim();
        // Only questions and no answer: show what there is, as the answer.
        return reply.Length == 0 ? (inside.Trim(), []) : (reply, inside.Split('\n'));
    }

    /// <summary>A last section that is nothing but a heading such as "Follow-ups:" and a few short lines under it.</summary>
    private static (string Reply, IEnumerable<string> Lines) CutSection(string reply)
    {
        var lines = reply.Split('\n');
        var heading = Array.FindLastIndex(lines, IsHeading);
        if (heading <= 0) return (reply, []);
        var under = lines[(heading + 1)..].Where(line => line.Trim().Length > 0).ToList();
        if (under.Count > 6 || under.Any(line => line.Trim().Length > 2 * MaxLength)) return (reply, []);
        var before = string.Join('\n', lines[..heading]).TrimEnd();
        return before.Length == 0 ? (reply, []) : (before, under);
    }

    private static bool IsHeading(string line)
    {
        var words = line.Trim().Trim('#', '*', '_', ':', ' ').Replace('-', ' ').Trim();
        return words.Equals("follow ups", StringComparison.OrdinalIgnoreCase) || words.Equals("followups", StringComparison.OrdinalIgnoreCase) ||
            words.Equals("follow up questions", StringComparison.OrdinalIgnoreCase) || words.Equals("questions to ask next", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Clean(IEnumerable<string> lines) => lines
        .Select(line => line.Trim().TrimStart('-', '*', '•', ' ').Trim())
        .Select(line => line.Length > 2 && char.IsAsciiDigit(line[0]) && line[1] is '.' or ')' ? line[2..].Trim() : line)
        .Where(line => line.Length is > 0 and <= MaxLength && !line.Any(c => char.IsControl(c) || c is '<' or '>'))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(Max)
        .ToList();
}
