using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Json.Schema;

[assembly: InternalsVisibleTo("Cove.BomTests")]

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Pinned CycloneDX JSON schemas, embedded in this assembly. Every version has its own registry because the shared
/// files differ between releases. References resolve inside the bundle or fail; nothing is ever fetched.
/// </summary>
public sealed class CycloneDxSchemas
{
    public const string V16 = "1.6";
    public const string V17 = "1.7";
    public static readonly IReadOnlyList<string> SupportedVersions = [V16, V17];

    /// <summary>Files of each bundle, dependencies first.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Files = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [V16] = ["spdx.schema.json", "jsf-0.82.schema.json", "bom-1.6.schema.json"],
        [V17] = ["spdx.schema.json", "jsf-0.82.schema.json", "cryptography-defs.schema.json", "bom-1.7.schema.json"],
    };

    private static readonly ConcurrentDictionary<string, Lazy<CycloneDxSchemas>> Bundles = new(StringComparer.Ordinal);

    private readonly JsonSchema _schema;

    private CycloneDxSchemas(string version, JsonSchema schema, IReadOnlySet<string> spdxIds) =>
        (Version, _schema, SpdxIds) = (version, schema, spdxIds);

    public string Version { get; }

    /// <summary>License identifiers this version accepts.</summary>
    public IReadOnlySet<string> SpdxIds { get; }

    public static bool IsSupported(string? version) => version is not null && Files.ContainsKey(version);

    public static CycloneDxSchemas For(string version) =>
        Bundles.GetOrAdd(version, v => new Lazy<CycloneDxSchemas>(() => Build(v, file => ReadResource(v, file), RefuseFetch))).Value;

    /// <summary>Validates a whole document, including string formats. Gives no details, because a detail could repeat a rejected value.</summary>
    public bool IsValid(JsonElement document) =>
        _schema.Evaluate(document, new EvaluationOptions { OutputFormat = OutputFormat.Flag, RequireFormatValidation = true }).IsValid;

    internal static CycloneDxSchemas Build(string version, Func<string, string> read, Func<Uri, IBaseDocument?> onUnknownReference)
    {
        var options = new BuildOptions
        {
            SchemaRegistry = new SchemaRegistry { Fetch = (uri, _) => onUnknownReference(uri) },
            Dialect = Dialect.Draft07,
        };
        JsonSchema? schema = null;
        IReadOnlySet<string> spdx = new HashSet<string>();
        foreach (var file in Files[version])
        {
            var text = read(file);
            // Building registers the schema under its $id, so later files find it by reference.
            schema = JsonSchema.FromText(text, options);
            if (file != "spdx.schema.json") continue;
            using var parsed = JsonDocument.Parse(text);
            spdx = parsed.RootElement.GetProperty("enum").EnumerateArray().Select(id => id.GetString()!).ToHashSet(StringComparer.Ordinal);
        }
        return new CycloneDxSchemas(version, schema!, spdx);
    }

    internal static string ReadResource(string version, string file)
    {
        using var stream = typeof(CycloneDxSchemas).Assembly.GetManifestResourceStream($"cyclonedx/{version}/{file}")
            ?? throw new InvalidOperationException($"The CycloneDX {version} schema bundle is incomplete.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static IBaseDocument? RefuseFetch(Uri uri) =>
        throw new InvalidOperationException("A schema reference is not in the bundled CycloneDX schemas. Remote schemas are never fetched.");
}
