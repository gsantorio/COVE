using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>Tells a key that is written down from a setting about one, such as its size, its name or the file it is in.</summary>
internal static partial class KeyNames
{
    /// <summary>Words after which the value is about a key and is not one.</summary>
    private static readonly HashSet<string> About = new(StringComparer.OrdinalIgnoreCase)
    {
        "pub", "public", "id", "ids", "name", "size", "sizes", "length", "len", "bits", "count", "type", "types", "kind", "alg", "algs", "algo", "algorithm", "algorithms", "format", "version",
        "path", "paths", "file", "filename", "dir", "folder", "location", "store", "url", "uri", "endpoint", "issuer", "audience", "alias", "provider", "class", "serializer", "deserializer", "expiry", "expires", "ttl",
    };

    // A name is short. The run of letters is split where a small letter or digit meets a capital, as in jwtSecretKey.
    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex Word();
    [GeneratedRegex("""^(?:[a-z]+:|[~.]{0,2}/|[A-Za-z]:\\)|\.[A-Za-z][A-Za-z0-9]{1,4}$""", RegexOptions.NonBacktracking)]
    private static partial Regex Location();
    [GeneratedRegex("""://[^/\s@:]*:[^/\s@]+@""", RegexOptions.NonBacktracking)]
    private static partial Regex Login();

    public static bool SaysKey(string name)
    {
        if (name.Length > 200) return false;
        var words = Word().Matches(name).Select(w => w.Value).ToList();
        return !words.Any(About.Contains) && words.Any(w => w.EndsWith("key", StringComparison.OrdinalIgnoreCase) || w.EndsWith("secret", StringComparison.OrdinalIgnoreCase) || w.EndsWith("token", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether a value can be a key: not a reference such as ${NAME}, a path, or an address without a password in it.</summary>
    public static bool IsValue(string value)
    {
        if (value.Contains("://", StringComparison.Ordinal)) return Login().IsMatch(value);
        if (value[0] is '$' or '%' or '<' || value.Contains("${", StringComparison.Ordinal) || value.Contains("{{", StringComparison.Ordinal)) return false;
        // Base64 has slashes too, but no dot, dash or underscore beside them, and often ends with =.
        if (value.EndsWith('=')) return true;
        return !Location().IsMatch(value) && !(value.Contains('/') && value.AsSpan().ContainsAny('.', '-', '_'));
    }
}
