using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Writes a derived CycloneDX BOM from imported records. Pure: no clock, database, randomness or network. It never invents
/// a component or an edge, and it never returns a document that fails the bundled schema.
/// </summary>
public static class CycloneDxExporter
{
    private static readonly JsonWriterOptions Format = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static BomExport Export(BomModel model, ExportOptions options)
    {
        if (!CycloneDxSchemas.IsSupported(options.TargetSpecVersion)) throw new BomExportException("Only CycloneDX specification versions 1.6 and 1.7 can be exported.");
        if (string.IsNullOrWhiteSpace(options.IdentitySeed)) throw new BomExportException("An export needs an identity seed.");
        RequireConsistent(model);

        var source = model.Document;
        var serial = MintSerial(source, options);
        var notes = new List<ExportNote>
        {
            new(ExportCodes.IdentityMinted, false, null, "The derived BOM has a new serial number and starts at version 1. Its metadata names the source document."),
        };
        if (source.HadSignature) notes.Add(new(ExportCodes.SignatureDropped, true, null, "The source document was signed. The signature does not cover the derived BOM and was dropped."));
        notes.AddRange(ImportNotes(null, source.Uncertainty));
        if (model.Components.Count < source.ComponentCount)
            notes.Add(new(ExportCodes.RecordsMissing, true, null, $"{source.ComponentCount - model.Components.Count} of {source.ComponentCount} components are not available."));
        if (model.Dependencies.Count < source.DependencyCount)
            notes.Add(new(ExportCodes.RecordsMissing, true, null, $"{source.DependencyCount - model.Dependencies.Count} of {source.DependencyCount} dependency entries are not available."));

        var (rootNode, components) = Tree(model, options, notes);
        var defined = model.Components.Select(c => c.BomRef).ToHashSet(StringComparer.Ordinal);
        Unresolved(model, defined, notes);

        var metadata = new JsonObject { ["timestamp"] = options.CreatedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture) };
        if (options.Tool is { } tool) metadata["tools"] = new JsonObject { ["components"] = new JsonArray(new JsonObject { ["type"] = "application", ["name"] = tool }) };
        if (rootNode is not null) metadata["component"] = rootNode;
        if (source.SupplierName is { } supplier) metadata["supplier"] = new JsonObject { ["name"] = supplier };
        metadata["properties"] = SourceProperties(source);
        var root = new JsonObject
        {
            ["$schema"] = $"http://cyclonedx.org/schema/bom-{options.TargetSpecVersion}.schema.json",
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = options.TargetSpecVersion,
            ["serialNumber"] = serial,
            ["version"] = 1,
            ["metadata"] = metadata,
            ["components"] = components,
            ["dependencies"] = new JsonArray([.. model.Dependencies.Select(Dependency)]),
        };

        var bytes = Write(root);
        using (var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 }))
            if (!CycloneDxSchemas.For(options.TargetSpecVersion).IsValid(document.RootElement))
                throw new BomExportException($"The result does not satisfy the bundled CycloneDX {options.TargetSpecVersion} schema and was discarded.");
        return new BomExport(bytes, new ExportReport
        {
            SourceSpecVersion = source.SpecVersion,
            TargetSpecVersion = options.TargetSpecVersion,
            SerialNumber = serial,
            ComponentCount = model.Components.Count,
            DependencyCount = model.Dependencies.Count,
            Notes = notes,
        });
    }

    private static void RequireConsistent(BomModel model)
    {
        var key = model.Document.NativeKey;
        if (model.Components.Any(c => c.DocumentKey != key) || model.Dependencies.Any(d => d.DocumentKey != key))
            throw new BomExportException("The records belong to more than one BOM document.");
        if (model.Components.DistinctBy(c => c.BomRef, StringComparer.Ordinal).Count() != model.Components.Count ||
            model.Dependencies.DistinctBy(d => d.Ref, StringComparer.Ordinal).Count() != model.Dependencies.Count)
            throw new BomExportException("The records contain the same bom-ref more than once.");
    }

    /// <summary>A version 8 (application-defined) UUID over the seed and the exact source revision.</summary>
    private static string MintSerial(BomDocumentRecord source, ExportOptions options)
    {
        var name = string.Join('\n', "cove-derived-bom/1", options.IdentitySeed, source.NativeKey, source.ContentDigest, options.TargetSpecVersion);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return $"urn:uuid:{new Guid(hash, bigEndian: true):D}";
    }

    private static IEnumerable<ExportNote> ImportNotes(string? bomRef, IEnumerable<string> uncertainty) =>
        uncertainty.Select(text => new ExportNote(ExportCodes.NotedAtImport, text.Contains(CycloneDxAdapter.NotRetained, StringComparison.Ordinal), bomRef, text));

    private static (JsonObject? Root, JsonArray Components) Tree(BomModel model, ExportOptions options, List<ExportNote> notes)
    {
        var byRef = model.Components.ToDictionary(c => c.BomRef, StringComparer.Ordinal);
        var children = model.Components.ToLookup(c => c.ParentBomRef is { } parent && byRef.ContainsKey(parent) ? parent : null);
        var written = 0;
        JsonObject? root = null;
        var top = new JsonArray();
        foreach (var component in children[null])
        {
            if (component.ParentBomRef is not null)
                notes.Add(new(ExportCodes.ParentMissing, true, component.BomRef, "The parent component is not available. The component moved to the top level."));
            var node = Node(component, 1);
            if (component.BomRef == model.Document.RootBomRef) root = node;
            else top.Add(node);
        }
        // Components whose parents form a loop are reachable from nowhere.
        if (written != model.Components.Count) throw new BomExportException("The component records do not form a tree.");
        if (root is null) notes.Add(new(ExportCodes.RootMissing, true, null, "The described root component is not available."));
        return (root, top);

        JsonObject Node(BomComponentRecord component, int depth)
        {
            if (depth > CycloneDxAdapter.MaxComponentDepth) throw new BomExportException("Components are nested too deeply.");
            written++;
            var json = Component(component, model.Document.SpecVersion, options.TargetSpecVersion, notes);
            if (options.Places?.GetValueOrDefault(component.BomRef) is { Count: > 0 } places)
                json["evidence"] = new JsonObject { ["occurrences"] = new JsonArray([.. places.Select(p => (JsonNode)Object(("location", p.Location), ("line", p.Line), ("additionalContext", p.Context)))]) };
            var nested = children[component.BomRef].Select(c => (JsonNode)Node(c, depth + 1)).ToArray();
            if (nested.Length > 0) json["components"] = new JsonArray(nested);
            return json;
        }
    }

    private static JsonObject Component(BomComponentRecord record, string source, string target, List<ExportNote> notes)
    {
        void Note(string code, bool loss, string detail) => notes.Add(new(code, loss, record.BomRef, detail));

        notes.AddRange(ImportNotes(record.BomRef, record.Uncertainty));
        JsonObject component;
        if (record.PermittedJson is { } permitted) component = JsonNode.Parse(permitted)!.AsObject();
        else
        {
            component = Rebuild(record);
            Note(ExportCodes.RebuiltFromFields, false, "The component has no permitted source JSON and was rebuilt from its record fields.");
        }
        if (component["bom-ref"] is null)
        {
            component["bom-ref"] = record.BomRef;
            Note(ExportCodes.BomRefMinted, false, "The source component had no bom-ref. The one assigned on import is written out.");
        }
        SpecConversion.Apply(component, source, target, Note);

        // The same allowlist and secret checks as on import, for the target version.
        var context = new CopyContext(int.MaxValue, null);
        try
        {
            using var parsed = JsonDocument.Parse(component.ToJsonString());
            component = ComponentShapes.For(target).Copy(parsed.RootElement, "", context) as JsonObject ?? throw new BomExportException("A component record is empty.");
        }
        catch (RowRejectedException refused)
        {
            throw new BomExportException($"A component record holds content that must not be exported. {refused.Message}");
        }
        foreach (var (path, _, _) in context.Omitted) Note(ExportCodes.FieldNotInTarget, true, $"{path}: not available in CycloneDX {target}, or not permitted");
        return component;
    }

    /// <summary>Uses only what the record states. Unknown fields stay out.</summary>
    internal static JsonObject Rebuild(BomComponentRecord r)
    {
        var json = Object(("type", r.ComponentType), ("bom-ref", r.BomRef), ("group", r.Group), ("name", r.Name), ("version", r.Version),
            ("hashes", r.Hashes.Count == 0 ? null : new JsonArray([.. r.Hashes.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => (JsonNode)Object(("alg", h.Key), ("content", h.Value)))])),
            ("cpe", r.Cpe), ("purl", r.Purl));
        if (r.CryptoAssetType is { } asset)
            json["cryptoProperties"] = Object(("assetType", asset),
                ("algorithmProperties", asset != "algorithm" ? null : Object(("primitive", r.Primitive), ("parameterSetIdentifier", r.ParameterSetIdentifier), ("curve", r.Curve),
                    ("mode", r.Mode), ("padding", r.Padding), ("cryptoFunctions", Texts(r.CryptoFunctions)),
                    ("classicalSecurityLevel", r.ClassicalSecurityLevel), ("nistQuantumSecurityLevel", r.NistQuantumSecurityLevel))),
                ("certificateProperties", asset != "certificate" ? null : Object(("subjectName", r.CertificateSubject), ("issuerName", r.CertificateIssuer),
                    ("notValidBefore", Time(r.CertificateNotBefore)), ("notValidAfter", Time(r.CertificateNotAfter)),
                    ("signatureAlgorithmRef", r.SignatureAlgorithmRef), ("subjectPublicKeyRef", r.SubjectPublicKeyRef))),
                ("relatedCryptoMaterialProperties", asset != "related-crypto-material" ? null : Object(("type", r.RelatedMaterialType), ("id", r.RelatedMaterialId), ("size", r.RelatedMaterialSize))),
                ("protocolProperties", asset != "protocol" ? null : Object(("type", r.ProtocolType), ("version", r.ProtocolVersion),
                    ("cipherSuites", r.CipherSuites.Count == 0 ? null : new JsonArray([.. r.CipherSuites.Select(s => (JsonNode)Object(("name", s)))])))),
                ("oid", r.Oid));
        if (r.SafeProperties.Count > 0)
            json["properties"] = new JsonArray([.. r.SafeProperties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (JsonNode)Object(("name", p.Key), ("value", p.Value)))]);
        return json;
    }

    private static JsonNode Dependency(BomDependencyRecord d) => Object(("ref", d.Ref), ("dependsOn", Texts(d.DependsOn)), ("provides", Texts(d.Provides)));

    private static void Unresolved(BomModel model, HashSet<string> defined, List<ExportNote> notes)
    {
        void Report(string from, string kind, IEnumerable<string> refs)
        {
            foreach (var missing in refs.Where(r => !defined.Contains(r)).Distinct(StringComparer.Ordinal))
                notes.Add(new(ExportCodes.UnresolvedReference, false, from, $"{kind} points to '{missing}', which no available component defines. The reference is kept."));
        }

        foreach (var dependency in model.Dependencies)
        {
            Report(dependency.Ref, "ref", [dependency.Ref]);
            Report(dependency.Ref, "dependsOn", dependency.DependsOn);
            Report(dependency.Ref, "provides", dependency.Provides);
        }
        foreach (var component in model.Components)
            if (component.PermittedJson is { } json) Report(component.BomRef, "cryptoProperties", ComponentFields.CryptoRefs(JsonNode.Parse(json)!.AsObject()));
    }

    private static JsonArray SourceProperties(BomDocumentRecord source) => new([.. new (string Name, string? Value)[]
        {
            ("cove:source:documentKey", source.NativeKey),
            ("cove:source:serialNumber", source.SerialNumber),
            ("cove:source:version", source.DocumentVersion?.ToString(CultureInfo.InvariantCulture)),
            ("cove:source:specVersion", source.SpecVersion),
            ("cove:source:timestamp", Time(source.CreatedAt)),
        }.Where(p => p.Value is not null).Select(p => (JsonNode)Object(("name", p.Name), ("value", p.Value)))]);

    private static JsonObject Object(params (string Name, JsonNode? Value)[] fields)
    {
        var result = new JsonObject();
        foreach (var (name, value) in fields)
            if (value is not null and not JsonObject { Count: 0 }) result[name] = value;
        return result;
    }

    private static JsonArray? Texts(IReadOnlyList<string> values) => values.Count == 0 ? null : new JsonArray([.. values.Select(v => (JsonNode)v)]);

    private static string? Time(DateTimeOffset? time) => time?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    private static byte[] Write(JsonObject root)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Format)) root.WriteTo(writer);
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }
}
