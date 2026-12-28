using System.Buffers;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>What a use of cryptography does. The same words go to the database, the contract and the console.</summary>
public static class CodeFunction
{
    public const string KeyExchange = "keyExchange";
    public const string Signature = "signature";
    public const string Encryption = "encryption";
    public const string Hash = "hash";
    public const string TlsSetting = "tlsSetting";
    public const string KeyGeneration = "keyGeneration";
    /// <summary>A key written in the file. The line is never kept.</summary>
    public const string HardCodedKey = "hardCodedKey";
    public static readonly IReadOnlyList<string> All = [KeyExchange, Signature, Encryption, Hash, TlsSetting, KeyGeneration, HardCodedKey];
}

/// <summary>A kind of file the scanner reads. A file belongs to the first kind whose ending it has.</summary>
public sealed record CodeKind(string Name, IReadOnlyList<string> Endings, string Comments);

/// <summary>
/// One thing to look for. <paramref name="Algorithm"/> is a fixed name, or a template with "{alg}". <paramref name="Read"/> says how a
/// name is looked up when it is not an algorithm: "suite" for a cipher suite, "protocol" for a TLS version.
/// <paramref name="Symmetric"/> is true for a call that takes only symmetric encryption, whichever name it is given.
/// <paramref name="Imported"/> finds the import statements a name must stand in, in the group list, before the rule believes it: a plain
/// variable can have the name of a hash too. Any rule can also have a group skip, for text it passes over and that is no use.
/// <paramref name="Named"/> is true for a rule that finds a name and not a whole call: it reads the code without what <see cref="CodeRules.Aside"/> finds.
/// <paramref name="Hmac"/> is true for a rule that finds HMACs: the hash it names is the one inside.
/// <paramref name="Each"/> finds every name in what <paramref name="Pattern"/> matched: a call with two names is two uses.
/// <paramref name="Needs"/> lists texts, in any letter case, of which every match holds one, so that a file without them is not searched.
/// <paramref name="Asked"/> is true for a rule that passes over a call that only asks about a name, and <paramref name="Row"/> for one that
/// passes over a name alone in a row of a table.
/// </summary>
public sealed record CodeRule(string Id, IReadOnlyList<string> Kinds, string Function, string Pattern, string? Algorithm = null, string? Read = null, string? Drop = null, bool Raw = false, bool Symmetric = false, string? Imported = null, bool Named = false, bool Hmac = false,
    string? Each = null, IReadOnlyList<string>? Needs = null, bool Asked = false, bool Row = false)
{
    // Linear time whatever the file holds, and a file has a size limit. No match timeout: with one, .NET 10.0.16 loses matches in this
    // mode past about 100,000 characters, without an error.
    // It also loses the name in a match that has a \b and ends with the last line break of the text, so no pattern should end on one.
    internal const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private readonly Lazy<Regex> _pattern = new(() => new Regex(Pattern, Options));
    private readonly Lazy<Regex?> _drop = new(() => Drop is null ? null : new Regex(Drop, Options));
    private readonly Lazy<Regex?> _imported = new(() => Imported is null ? null : new Regex(Imported, Options));

    private readonly Lazy<Regex?> _each = new(() => Each is null ? null : new Regex(Each, Options));
    private readonly Lazy<SearchValues<string>?> _needs = new(() => Needs is null ? null : SearchValues.Create([.. Needs], StringComparison.OrdinalIgnoreCase));

    public Regex Matcher => _pattern.Value;
    internal Regex? EachName => _each.Value;
    /// <summary>False when no match can be in this code. It costs a small part of what looking for one does.</summary>
    internal bool MayBeIn(string code) => _needs.Value is not { } needs || code.AsSpan().ContainsAny(needs);
    internal string Without(string name) => _drop.Value is { } drop ? drop.Replace(name, "") : name;

    /// <summary>The names this file imports from the library of the rule, or null when the rule needs no import. An import under another name is none.</summary>
    internal IReadOnlySet<string>? ImportedBy(string code) => _imported.Value is not { } imported ? null
        : imported.Matches(code).SelectMany(m => m.Groups["list"].Value.Split(',')).Select(name => name.Split([' ', '\t', '\r', '\n', '\\'], StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length == 1).Select(words => words[0]).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// The embedded rule set. A new library is a new line in code-rules.json, not a change to the scanner. <paramref name="Aside"/> finds the
/// places that name an algorithm and do not choose it, such as a comparison, and those that a rule for the whole call reads.
/// <paramref name="ScriptAside"/> does so for Python and JavaScript, by the kind of the file: there a call has the same form as a name, so
/// <see cref="AsideIn"/> gives the places, and what is called in one is still a use. <paramref name="NotBare"/> finds where a word is not
/// the name a file imported: in quotes, as a member of something else, and in the import itself. <paramref name="Tables"/> finds tables of
/// names by the kind of the file, and what only converts a name. The group keep in a match stays.
/// </summary>
public sealed partial record CodeRules(string Version, string Aside, IReadOnlyDictionary<string, string> ScriptAside, IReadOnlyDictionary<string, string> NotBare, IReadOnlyDictionary<string, string> Tables, IReadOnlyDictionary<string, CodeKind> Kinds, IReadOnlyDictionary<string, string[]> Skip, IReadOnlyDictionary<string, string> Names, IReadOnlyList<CodeRule> Rules)
{
    private readonly Lazy<Regex> _aside = new(() => new Regex(Aside, CodeRule.Options));
    private readonly Lazy<Dictionary<string, Regex>> _scriptAside = new(() => ScriptAside.ToDictionary(a => a.Key, a => new Regex(a.Value, CodeRule.Options)));
    private readonly Lazy<Dictionary<string, Regex>> _notBare = new(() => NotBare.ToDictionary(a => a.Key, a => new Regex(a.Value, CodeRule.Options)));
    private readonly Lazy<Dictionary<string, Regex>> _tables = new(() => Tables.ToDictionary(a => a.Key, a => new Regex(a.Value, CodeRule.Options)));
    private readonly Lazy<HashSet<string>> _hmac = new(() => [.. Rules.Where(r => r.Hmac).Select(r => r.Id)]);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<CodeRules> Embedded = new(() =>
    {
        using var stream = typeof(CodeRules).Assembly.GetManifestResourceStream("code-rules.json") ?? throw new InvalidOperationException("The code rules are not embedded.");
        return JsonSerializer.Deserialize<CodeRules>(stream, Json) ?? throw new InvalidOperationException("The code rules are empty.");
    });

    public static CodeRules Current => Embedded.Value;

    /// <summary>The same code with those places blanked, so offsets and lines stay as they are.</summary>
    public string WithoutAside(string code) => Blanked(_aside.Value, code);

    /// <summary>The same code without its tables of names.</summary>
    internal string WithoutTables(string kind, string code) => _tables.Value.TryGetValue(kind, out var tables) ? Blanked(tables, code) : code;

    /// <summary>The same code, blanked but for what can be an imported name.</summary>
    internal string BareIn(string kind, string code) => _notBare.Value.TryGetValue(kind, out var notBare) ? Blanked(notBare, code) : code;

    private static string Blanked(Regex places, string code)
    {
        char[]? text = null;
        for (var match = places.Match(code); match.Success; match = match.NextMatch())
        {
            text ??= code.ToCharArray();
            var keep = match.Groups["keep"];
            for (var i = match.Index; i < match.Index + match.Length; i++)
                if (text[i] != '\n' && !(keep.Success && i >= keep.Index && i < keep.Index + keep.Length)) text[i] = ' ';
        }
        return text is null ? code : new(text);
    }

    /// <summary>Where a script names algorithms and does not choose them, in order.</summary>
    internal IReadOnlyList<(int Start, int End)> AsideIn(string kind, string code) =>
        [.. _scriptAside.Value[kind].Matches(code).Select(m => m.Groups["aside"] is { Success: true } part ? part : (Capture)m).Select(c => (c.Index, c.Index + c.Length))];

    /// <summary>The variables a Python file sets itself. A plain name among them is no longer what was imported.</summary>
    internal static HashSet<string> SetIn(string code) =>
        Assignment().Matches(code).SelectMany(m => m.Groups["list"].Value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"(?m:^)[ \t]*(?:for[ \t]+)?(?<list>\w+(?:[ \t]*,[ \t]*\w+)*)[ \t]*(?::[^=\n]*)?(?:=[^=]|[ \t]in\b)", CodeRule.Options)]
    private static partial Regex Assignment();

    private static readonly HashSet<string> Settings = new(StringComparer.Ordinal) { "ssh", "config", "data", "key" };

    /// <summary>Whether a finding names its algorithm in a program, where only a new version changes it. A settings file and a TLS version are not that.</summary>
    public bool IsFixedInCode(string path, string ruleId) =>
        KindOf(path[(path.LastIndexOf('/') + 1)..]) is { } kind && !Settings.Contains(kind) && Rules.FirstOrDefault(r => r.Id == ruleId)?.Read != "protocol";

    /// <summary>The kind of a file by its name, or null when COVE does not read such files. ".env.*" stands for every name that starts with ".env.".</summary>
    internal string? KindOf(string fileName) =>
        Kinds.FirstOrDefault(k => k.Value.Endings.Any(e => e.EndsWith('*') ? fileName.StartsWith(e[..^1], StringComparison.OrdinalIgnoreCase) : e.StartsWith('.') ? fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase) : fileName.Equals(e, StringComparison.OrdinalIgnoreCase))).Key;

    /// <summary>Whether a name has one of the forms of a group, where * is any text. Letter case counts: "Latest.java" is no "*Test.java".</summary>
    internal bool Matches(string group, string name) => Skip[group].Any(form => FileSystemName.MatchesSimpleExpression(form, name, ignoreCase: false));

    /// <summary>Whether the rule with this ID finds HMACs. An older review can have an ID that is no longer in the list.</summary>
    internal bool FindsHmac(string ruleId) => _hmac.Value.Contains(ruleId);

    internal IReadOnlyList<CodeRule> For(string kind) => [.. Rules.Where(r => r.Kinds.Contains("*") || r.Kinds.Contains(kind))];
}
