using System.Text.RegularExpressions;

namespace Cove.Data.Telemetry;

/// <summary>
/// Removes secrets and content from log text. It recognizes secrets by the name of the field that carries them and by their
/// shape. It cannot recognize file content in free text, so code must never put content in a message; fields with a
/// content-like name and all exception messages are withheld as a second barrier.
/// </summary>
public static partial class LogRedactor
{
    public const string Redacted = "[redacted]";
    public const string Withheld = "[withheld]";
    public const int MaxLength = 4096;

    private static readonly string[] SecretWords = ["password", "passwd", "pwd", "secret", "token", "apikey", "accesskey", "privatekey", "sharedkey", "credential", "cookie", "authorization", "connectionstring", "session"];
    private static readonly HashSet<string> ContentNames = new(StringComparer.OrdinalIgnoreCase)
        { "content", "contents", "body", "payload", "file", "filecontent", "row", "line", "record", "extract", "document", "manifest", "config", "configuration", "data", "parameters", "value", "values" };

    /// <summary>Null when a field of this name may be logged, otherwise the text to log in place of its value.</summary>
    public static string? ForField(string name, object? value)
    {
        var plain = new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToLowerInvariant();
        if (SecretWords.Any(plain.Contains)) return Redacted;
        if (ContentNames.Contains(plain) || plain.EndsWith("json", StringComparison.Ordinal) || plain.EndsWith("content", StringComparison.Ordinal) || value is byte[] or Stream or ReadOnlyMemory<byte> or Memory<byte>) return Withheld;
        return null;
    }

    /// <summary>Redacts every recognizable secret in the text and limits its length.</summary>
    public static string Text(string text)
    {
        // Cut first: the patterns then run on bounded input. What is cut off is not logged at all.
        var cut = text.Length > MaxLength;
        if (cut) text = text[..MaxLength];
        text = Pem().Replace(text, Redacted);
        text = Header().Replace(text, m => m.Groups[1].Value + Redacted);
        text = ConnectionString().Replace(text, Redacted);
        text = UserInfo().Replace(text, m => m.Groups[1].Value + Redacted + "@");
        text = Jwt().Replace(text, Redacted);
        text = Scheme().Replace(text, m => m.Groups[1].Value + " " + Redacted);
        text = Query().Replace(text, m => m.Groups[1].Value + Redacted);
        text = Pair().Replace(text, m => m.Groups[1].Value + Redacted);
        return cut ? text + " [cut]" : text;
    }

    private const RegexOptions Common = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // A block that was cut off has no end marker: everything after the start goes.
    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]+-----.*?(?:-----END [A-Z0-9 ]+-----|\z)", Common | RegexOptions.Singleline)]
    private static partial Regex Pem();

    // Header values run to the end of the line.
    [GeneratedRegex(@"(\b(?:proxy-)?authorization""?\s*[:=]\s*|\b(?:set-)?cookie""?\s*[:=]\s*|\bx-csrf-token""?\s*[:=]\s*)[^\r\n]+", Common)]
    private static partial Regex Header();

    // Two or more connection settings in a row, whatever their order, up to the end of the last one.
    [GeneratedRegex(@"\b(?:(?:server|data source|address|addr|network address|initial catalog|database|user id|uid|user|password|pwd|encrypt|trustservercertificate|trust server certificate|integrated security|application name|host|port|username|accountname|accountkey|endpoint|defaultendpointsprotocol|multipleactiveresultsets|connect timeout|persist security info)\s*=\s*(?:""[^""]*""|'[^']*'|[^;\r\n""']*)(?:;\s*|(?=[""'\r\n]|\z))){2,}", Common)]
    private static partial Regex ConnectionString();

    [GeneratedRegex(@"(\b[a-z][a-z0-9+.\-]{1,20}://)[^\s/@""']+@", Common)]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"\beyJ[\w\-]{5,}\.[\w\-]*(?:\.[\w\-]*){0,3}", RegexOptions.CultureInvariant)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"\b(bearer|basic|negotiate|digest)\s+[\w\-.~+/=]{6,}", Common)]
    private static partial Regex Scheme();

    // Sign-in redirects carry one-time codes in the query.
    [GeneratedRegex(@"([?&](?:code|state|nonce|id_token|sig|signature)=)[^&\s""']+", Common)]
    private static partial Regex Query();

    [GeneratedRegex(@"((?:password|passwd|pwd|secret|token|api[_\-]?key|access[_\-]?key|private[_\-]?key|shared[_\-]?key|credential|session|csrf)[\w.\-]{0,40}[""']?\s{0,5}[:=]\s{0,5})(?:""(?:[^""\\]|\\.)*""?|'[^']*'?|[^\s,;&}]+)", Common)]
    private static partial Regex Pair();
}
