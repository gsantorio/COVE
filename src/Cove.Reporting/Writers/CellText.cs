using System.Globalization;
using System.Text;
using Cove.Data.Queries;

namespace Cove.Reporting.Writers;

/// <summary>One invariant text form per value, shared by every text format.</summary>
public static class CellText
{
    public const string NotApplicable = "N/A";
    public const string NotKnown = "Not known";

    public static string Time(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    public static string Percent(double? rate) => rate is { } r ? (r * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : NotApplicable;

    public static string Display(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        DateTimeOffset t => Time(t),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        // There were things to count, and none of them reported. Zero percent would be a claim nobody made.
        Rate { Value: null, Denominator: > 0 } r => $"{NotKnown} (0 of {r.Denominator.ToString(CultureInfo.InvariantCulture)} reported)",
        Rate r => $"{Percent(r.Value)} ({r.Numerator.ToString(CultureInfo.InvariantCulture)} of {r.Denominator.ToString(CultureInfo.InvariantCulture)})",
        IEnumerable<string> list => string.Join("; ", list),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new NotSupportedException("Unsupported cell type " + value.GetType().Name + "."),
    };

    public static bool IsNumber(object? value) => value is int or long or double or decimal;

    /// <summary>
    /// Text a spreadsheet could read as a formula gets a leading apostrophe. Applies to text only: a number COVE computed
    /// itself, such as -5 days to expiry, stays a number.
    /// </summary>
    public static string Neutralize(string text) => text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' ? "'" + text : text;

    public static string SpreadsheetText(object? value) => IsNumber(value) ? Display(value) : Neutralize(Display(value));

    /// <summary>Replaces characters XML 1.0 cannot carry, including unpaired surrogates.</summary>
    public static string XmlSafe(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            sb.Append(rune.Value is 0x9 or 0xA or 0xD or (>= 0x20 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or >= 0x10000 ? rune.ToString() : "\uFFFD");
        return sb.ToString();
    }

    /// <summary>A metric section as a table, so tabular formats keep numerator, denominator and rate apart.</summary>
    internal static TableSection AsTable(ReportSection section) => section switch
    {
        TableSection t => t,
        MetricSection m => new TableSection(m.Key, m.Title, m.Note,
            [new("key", "Key"), new("metric", "Metric", 2), new("value", "Value"), new("numerator", "Numerator"), new("denominator", "Denominator"), new("rate", "Rate")],
            [.. m.Metrics.Select(x => x.Value is Rate r
                ? new object?[] { x.Key, x.Label, x.Text ?? (r.Value is null && r.Denominator > 0 ? Display(r) : Percent(r.Value)), r.Numerator, r.Denominator, r.Value is { } v ? v : r.Denominator > 0 ? NotKnown : NotApplicable }
                : new object?[] { x.Key, x.Label, x.Value, null, null, null })], m.Metrics.Count),
        _ => throw new NotSupportedException(),
    };
}
