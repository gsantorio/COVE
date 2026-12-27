using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// Reads the names and versions a dependency file declares. The file is anyone's: nothing in it is run, resolved or fetched, every reader
/// goes forward once, and each asks <c>stop</c> as it goes. What cannot be read gives nothing.
/// </summary>
internal static partial class DependencyFiles
{
    private const int MaxName = 200;
    private const int MaxVersion = 60;
    private static readonly JsonDocumentOptions Json = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 64 };
    private static readonly string[] NpmSections = ["dependencies", "devDependencies", "optionalDependencies", "peerDependencies"];

    /// <summary>One line of a dependency file. The version is as written, or null.</summary>
    internal sealed record Declared(string Name, string? Version);

    /// <summary>The ecosystem of a dependency file by its name and the folder it is in, or null when the file is none.</summary>
    public static string? EcosystemOf(string file, string? folder)
    {
        bool Is(string name) => file.Equals(name, StringComparison.OrdinalIgnoreCase);
        var requirements = file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && (file.StartsWith("requirements", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith("-requirements.txt", StringComparison.OrdinalIgnoreCase) || "requirements".Equals(folder, StringComparison.OrdinalIgnoreCase));
        if (Is("package.json")) return CodeEcosystem.Npm;
        if (Is("pyproject.toml") || Is("Pipfile") || requirements) return CodeEcosystem.PyPi;
        if (Is("pom.xml") || Is("build.gradle") || Is("build.gradle.kts")) return CodeEcosystem.Maven;
        if (Is("go.mod")) return CodeEcosystem.Go;
        return Is("packages.config") || Is("Directory.Packages.props") || Is("Directory.Build.props") || file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? CodeEcosystem.NuGet : null;
    }

    /// <summary>What the file declares, or null when it is not the kind of file its name says.</summary>
    public static IReadOnlyList<Declared>? Read(string file, string text, Func<bool> stop)
    {
        var found = new List<Declared>();
        try
        {
            var all = file.ToLowerInvariant() switch
            {
                "package.json" => Npm(text),
                "pyproject.toml" or "pipfile" => Toml(text),
                "pom.xml" => Pom(text),
                "build.gradle" or "build.gradle.kts" => Gradle(text, stop),
                "go.mod" => GoMod(text),
                "packages.config" or "directory.packages.props" or "directory.build.props" => MsBuild(text),
                var name when name.EndsWith(".csproj", StringComparison.Ordinal) => MsBuild(text),
                _ => Requirements(text),
            };
            foreach (var declared in all)
            {
                if (stop()) break;
                if (declared.Name.Length is > 0 and <= MaxName) found.Add(declared with { Version = Version(declared.Version) });
            }
        }
        // The third is a text in JSON that is no valid Unicode.
        catch (Exception ex) when (ex is JsonException or XmlException or FormatException or InvalidOperationException) { return null; }
        return found;
    }

    /// <summary>A version, a range or the name of a variable. An address is not kept: it can hold a password.</summary>
    private static string? Version(string? written)
    {
        written = written?.Trim();
        return written is { Length: > 0 and <= MaxVersion } && VersionText().IsMatch(written) && !SourceText.LooksLikeKey(written) ? written : null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9 .*^~<>=!|,+_()\[\]${}-]+\z", RegexOptions.NonBacktracking)]
    private static partial Regex VersionText();

    private static IEnumerable<Declared> Npm(string text)
    {
        using var document = JsonDocument.Parse(text, Json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("A package.json is an object.");
        // A section can stand twice. All of them are read.
        foreach (var section in document.RootElement.EnumerateObject())
        {
            if (!NpmSections.Contains(section.Name, StringComparer.Ordinal)) continue;
            // An empty list or null stands for "none" in some old files.
            if (section.Value.ValueKind == JsonValueKind.Null || section.Value.ValueKind == JsonValueKind.Array && section.Value.GetArrayLength() == 0) continue;
            if (section.Value.ValueKind != JsonValueKind.Object) throw new JsonException("The dependencies are not an object.");
            foreach (var entry in section.Value.EnumerateObject())
            {
                var version = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;
                // "tokens": "npm:jose@^5" is jose under another name.
                if (version?.StartsWith("npm:", StringComparison.Ordinal) == true)
                {
                    var at = version.LastIndexOf('@');
                    yield return at > "npm:@".Length ? new(version[4..at], version[(at + 1)..]) : new(version[4..], null);
                }
                else yield return new(entry.Name, version);
            }
        }
    }

    // ---- Python ----

    private static IEnumerable<Declared> Requirements(string text)
    {
        foreach (var line in Lines(text))
            if (Requirement(line) is { } declared) yield return declared;
    }

    /// <summary>"name[extra] >=1,&lt;2 ; marker # note". Null for an option, an address and an empty line.</summary>
    private static Declared? Requirement(string line)
    {
        line = line.Trim();
        var end = 0;
        while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] is '-' or '_' or '.')) end++;
        if (end == 0 || !char.IsAsciiLetterOrDigit(line[0])) return null;
        var rest = line[end..].TrimStart();
        if (rest.StartsWith('[')) rest = rest.IndexOf(']') is var close and > 0 ? rest[(close + 1)..].TrimStart() : "";
        // An address or a path, not a name.
        if (rest.StartsWith(':') || rest.StartsWith('/') || rest.StartsWith('\\')) return null;
        foreach (var mark in new[] { ";", "#", "--", "\\" })
            if (rest.IndexOf(mark, StringComparison.Ordinal) is var at and >= 0) rest = rest[..at];
        // A sentence that starts with the name, as in a text beside the lists.
        if (rest.Length > 0 && rest[0] is not ('=' or '<' or '>' or '!' or '~' or '@' or '(')) return null;
        return new(line[..end], rest);
    }

    /// <summary>pyproject.toml, with the tables of the standard, Poetry and uv, and Pipfile.</summary>
    private static IEnumerable<Declared> Toml(string text)
    {
        foreach (var (path, value) in TomlText.Read(text))
        {
            if (path is ["project", "dependencies"] or ["project", "optional-dependencies", ..] or ["dependency-groups", ..] or ["tool", "uv", "dev-dependencies"])
            {
                foreach (var item in TomlText.Strings(value))
                    if (Requirement(item) is { } declared) yield return declared;
                continue;
            }
            var named = path switch
            {
                ["packages" or "dev-packages", .. var rest] => rest,
                ["tool", "poetry", "dependencies" or "dev-dependencies", .. var rest] => rest,
                ["tool", "poetry", "group", _, "dependencies", .. var rest] => rest,
                _ => [],
            };
            if (named is [var name]) yield return new(name, value.StartsWith('{') || value.StartsWith('[') ? InlineVersion().Match(value).Groups["version"].Value : TomlText.Strings(value).FirstOrDefault());
            else if (named is [var table, var key]) yield return new(table, key == "version" ? TomlText.Strings(value).FirstOrDefault() : null);
        }
    }

    [GeneratedRegex("""\bversion\s*=\s*["'](?<version>[^"'\n]*)["']""", RegexOptions.NonBacktracking)]
    private static partial Regex InlineVersion();

    // ---- Java and Kotlin ----

    private static XmlReader Xml(string text) => XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')), new XmlReaderSettings
    {
        // No document type: with none there is no entity to expand and nothing to fetch.
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    });

    private static IEnumerable<Declared> Pom(string text)
    {
        using var reader = Xml(text);
        // The depth of the dependency being read. Only its own children count: an exclusion below it names what is left out.
        var depth = -1;
        string? field = null, group = null, artifact = null, version = null;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                field = depth >= 0 && reader.Depth == depth + 1 ? reader.LocalName : null;
                if (depth < 0 && reader is { LocalName: "dependency", IsEmptyElement: false }) (depth, group, artifact, version) = (reader.Depth, null, null, null);
            }
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && field is not null && reader.Depth == depth + 2)
            {
                if (field == "groupId") group = reader.Value.Trim();
                else if (field == "artifactId") artifact = reader.Value.Trim();
                else if (field == "version") version = reader.Value;
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                depth = -1;
                if (group is not null && artifact is not null) yield return new($"{group}:{artifact}", version);
            }
        }
    }

    private static IEnumerable<Declared> Gradle(string text, Func<bool> stop)
    {
        if (SourceText.WithoutComments(text, "slashes", "kotlin", stop).Text is not { } code) yield break;
        foreach (var pattern in new[] { Coordinates(), NamedCoordinates() })
            for (var match = pattern.Match(code); match.Success && !stop(); match = match.NextMatch())
                yield return new($"{match.Groups["group"].Value}:{match.Groups["name"].Value}", match.Groups["version"].Value);
    }

    /// <summary>"group:name:version", as in implementation("…").</summary>
    [GeneratedRegex("""["'](?<group>[A-Za-z0-9._-]+):(?<name>[A-Za-z0-9._-]+)(?::(?<version>[^"'\n:@]*)(?:[:@][^"'\n]*)?)?["']""", RegexOptions.NonBacktracking)]
    private static partial Regex Coordinates();
    /// <summary>group: '…', name: '…', version: '…', with = in Kotlin.</summary>
    [GeneratedRegex("""\bgroup\s*[:=]\s*["'](?<group>[A-Za-z0-9._-]+)["']\s*,\s*name\s*[:=]\s*["'](?<name>[A-Za-z0-9._-]+)["'](?:\s*,\s*version\s*[:=]\s*["'](?<version>[^"'\n]*)["'])?""", RegexOptions.NonBacktracking)]
    private static partial Regex NamedCoordinates();

    // ---- Go ----

    private static IEnumerable<Declared> GoMod(string text)
    {
        var inside = false;
        foreach (var whole in Lines(text))
        {
            // Another library brought this one in.
            if (Indirect().IsMatch(whole)) continue;
            var line = (whole.IndexOf("//", StringComparison.Ordinal) is var note and >= 0 ? whole[..note] : whole).Trim();
            if (inside && line.StartsWith(')')) inside = false;
            else if (!inside && line.StartsWith("require", StringComparison.Ordinal) && line[7..].Trim() == "(") inside = true;
            else if (line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is var words && (inside ? words : words is ["require", ..] ? words[1..] : []) is [var name, var version]) yield return new(name.Trim('"'), version);
        }
    }

    /// <summary>The note Go itself writes. "// indirect; why" counts too, as in Go.</summary>
    [GeneratedRegex(@"//[ \t]*indirect[ \t]*(;|\z)", RegexOptions.NonBacktracking)]
    private static partial Regex Indirect();

    // ---- .NET ----

    private static IEnumerable<Declared> MsBuild(string text)
    {
        using var reader = Xml(text);
        (string Name, string? Version, int Depth)? open = null;
        var inVersion = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                inVersion = open is { } parent && reader.Depth == parent.Depth + 1 && reader.LocalName is "Version" or "VersionOverride";
                if (reader.LocalName is not ("PackageReference" or "PackageVersion" or "GlobalPackageReference" or "package")) continue;
                if ((reader.GetAttribute("Include") ?? reader.GetAttribute("id")) is not { } name) continue;
                var version = reader.GetAttribute("Version") ?? reader.GetAttribute("VersionOverride") ?? reader.GetAttribute("version");
                if (reader.IsEmptyElement) yield return new(name.Trim(), version);
                else open = (name.Trim(), version, reader.Depth);
            }
            else if (reader.NodeType == XmlNodeType.Text && inVersion && open is { } waiting) open = waiting with { Version = reader.Value };
            else if (reader.NodeType == XmlNodeType.EndElement && open is { } ended && reader.Depth == ended.Depth)
            {
                yield return new(ended.Name, ended.Version);
                open = null;
            }
        }
    }

    private static IEnumerable<string> Lines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) yield return line;
    }
}

/// <summary>
/// As much of TOML as a list of dependencies needs: tables, keys, and the texts in a value. It goes forward once. A line that is none of
/// these, and a text or a list that is never closed, is a <see cref="FormatException"/>: what follows can no longer be told apart.
/// </summary>
internal static class TomlText
{
    /// <summary>More parts than any table COVE looks for has. The rest of a longer name is dropped, so that no key carries it along.</summary>
    private const int MaxParts = 8;

    /// <summary>Every key with its table in front, and its value as it stands in the file.</summary>
    public static IEnumerable<(string[] Path, string Value)> Read(string text)
    {
        string[] table = [];
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var line = LineEnd(text, i);
            if (text[i] == '[')
            {
                var start = i;
                while (start < line && text[start] == '[') start++;
                (table, var closed) = Names(text, start, line, ']');
                if (closed < 0) throw new FormatException("The name of a table is not closed.");
                i = line;
                continue;
            }
            if (text[i] == '#') { i = line; continue; }
            var (names, equals) = Names(text, i, line, '=');
            if (equals < 0) throw new FormatException("A line is no key.");
            var end = ValueEnd(text, equals + 1);
            yield return ([.. table, .. names], text[(equals + 1)..end].Trim());
            i = end;
        }
    }

    /// <summary>The texts in quotes, without those in a comment.</summary>
    public static IEnumerable<string> Strings(string value)
    {
        for (var i = 0; i < value.Length;)
        {
            if (value[i] == '#') i = LineEnd(value, i);
            else if (value[i] is '"' or '\'')
            {
                var (from, to, after) = Quoted(value, i);
                yield return value[from..to];
                i = after;
            }
            else i++;
        }
    }

    private static int LineEnd(string text, int i) => text.IndexOf('\n', i) is var at && at < 0 ? text.Length : at;

    /// <summary>The parts of a dotted name up to <paramref name="end"/>, and where that stands, or -1.</summary>
    private static (string[] Names, int End) Names(string text, int i, int line, char end)
    {
        var names = new List<string>();
        var name = new System.Text.StringBuilder();
        for (; i < line; i++)
        {
            if (text[i] is '"' or '\'')
            {
                var (from, to, after) = Quoted(text, i);
                name.Append(text, from, to - from);
                i = after - 1;
            }
            else if (text[i] == end)
            {
                Add();
                return ([.. names], i);
            }
            else if (text[i] == '.') Add();
            else if (!char.IsWhiteSpace(text[i])) name.Append(text[i]);
        }
        return ([], -1);

        void Add()
        {
            if (names.Count < MaxParts) names.Add(name.ToString());
            name.Clear();
        }
    }

    /// <summary>The end of the line on which no bracket and no text is open.</summary>
    private static int ValueEnd(string text, int i)
    {
        var depth = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n' && depth <= 0) return i;
            if (c == '#') { i = LineEnd(text, i); continue; }
            if (c is '"' or '\'') { i = Quoted(text, i).After; continue; }
            if (c is '[' or '{') depth++;
            else if (c is ']' or '}') depth--;
            i++;
        }
        return depth <= 0 ? i : throw new FormatException("A list is not closed.");
    }

    /// <summary>A text that starts at a quote. A long one can end in quotes of its own.</summary>
    private static (int From, int To, int After) Quoted(string text, int i)
    {
        var quote = text[i];
        if (i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote)
        {
            var close = i + 3;
            while (close < text.Length && !(text[close] == quote && close + 2 < text.Length && text[close + 1] == quote && text[close + 2] == quote)) close += text[close] == '\\' && quote == '"' ? 2 : 1;
            if (close >= text.Length) throw new FormatException("A text is not closed.");
            var after = close + 3;
            while (after < text.Length && after < close + 5 && text[after] == quote) after++;
            return (i + 3, after - 3, after);
        }
        for (var j = i + 1; j < text.Length; j++)
        {
            if (text[j] == quote) return (i + 1, j, j + 1);
            if (text[j] == '\n') break;
            if (text[j] == '\\' && quote == '"' && j + 1 < text.Length && text[j + 1] != '\n') j++;
        }
        throw new FormatException("A text is not closed.");
    }
}
