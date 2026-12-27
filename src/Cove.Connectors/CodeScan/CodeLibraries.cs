using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cove.Connectors.CodeScan;

/// <summary>A library COVE knows. A <paramref name="Name"/> that ends in * stands for every name that starts so.</summary>
public sealed record KnownLibrary(string Name, string Kind, string Purpose);

/// <summary>The embedded list of libraries that do cryptography. A new library is a new line in code-libraries.json.</summary>
public sealed partial class CodeLibraries
{
    private sealed record Content(string Version, IReadOnlyDictionary<string, KnownLibrary[]> Libraries);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<CodeLibraries> Embedded = new(() =>
    {
        using var stream = typeof(CodeLibraries).Assembly.GetManifestResourceStream("code-libraries.json") ?? throw new InvalidOperationException("The list of libraries is not embedded.");
        return new(JsonSerializer.Deserialize<Content>(stream, Json) ?? throw new InvalidOperationException("The list of libraries is empty."));
    });

    private readonly Dictionary<(string Ecosystem, string Key), KnownLibrary> _exact = [];
    private readonly ILookup<string, (string Start, KnownLibrary Library)> _families;

    private CodeLibraries(Content content)
    {
        (Version, All) = (content.Version, content.Libraries);
        var every = All.SelectMany(e => e.Value.Select(l => (Ecosystem: e.Key, Library: l))).ToList();
        foreach (var (ecosystem, library) in every.Where(l => !l.Library.Name.EndsWith('*'))) _exact.Add((ecosystem, KeyOf(ecosystem, library.Name)), library);
        _families = every.Where(l => l.Library.Name.EndsWith('*')).ToLookup(l => l.Ecosystem, l => (KeyOf(l.Ecosystem, l.Library.Name[..^1]), l.Library));
    }

    public static CodeLibraries Current => Embedded.Value;
    public string Version { get; }
    public IReadOnlyDictionary<string, KnownLibrary[]> All { get; }

    /// <summary>The library of this name, or null when it is not known to do cryptography.</summary>
    public KnownLibrary? Find(string ecosystem, string name)
    {
        var key = KeyOf(ecosystem, name);
        return _exact.TryGetValue((ecosystem, key), out var known) ? known : _families[ecosystem].FirstOrDefault(f => key.StartsWith(f.Start, StringComparison.Ordinal)).Library;
    }

    /// <summary>One spelling for what an ecosystem takes as the same name.</summary>
    public static string KeyOf(string ecosystem, string name) => ecosystem switch
    {
        CodeEcosystem.PyPi => Separators().Replace(name, "-").ToLowerInvariant(),
        CodeEcosystem.NuGet => name.ToLowerInvariant(),
        CodeEcosystem.Go => MajorVersion().Replace(name, ""),
        _ => name,
    };

    [GeneratedRegex("[-_.]+", RegexOptions.NonBacktracking)]
    private static partial Regex Separators();
    [GeneratedRegex(@"/v[0-9]+\z", RegexOptions.NonBacktracking)]
    private static partial Regex MajorVersion();
}
