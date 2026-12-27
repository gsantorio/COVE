using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Imports CycloneDX JSON 1.6 and 1.7 bills of materials (COVE-Build.md §4.3). Everything in a BOM is a declaration:
/// a listed library is a dependency, never proof of execution or negotiation. See docs/connectors/cyclonedx.md.
/// </summary>
public sealed class CycloneDxAdapter : IFileAdapter
{
    public const string Kind = "cyclonedx.json";
    public const string SyntheticRefPrefix = "cove-synthetic:";

    /// <summary>Deepest accepted nesting of components.</summary>
    public const int MaxComponentDepth = 16;

    /// <summary>Marks an uncertainty note that describes content left out by the import.</summary>
    internal const string NotRetained = "not retained";

    private static readonly string[] KeptDocumentFields = ["$schema", "bomFormat", "specVersion", "serialNumber", "version", "metadata", "components", "dependencies", "signature"];
    private static readonly string[] KeptMetadataFields = ["timestamp", "component", "supplier"];
    /// <summary>Digests strong enough to identify an artifact, preferred first.</summary>
    private static readonly string[] ArtifactAlgorithms = ["SHA-256", "SHA-384", "SHA-512", "SHA3-256", "SHA3-384", "SHA3-512"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.1.0",
        SupportedSchemaVersions = ["CycloneDX 1.6", "CycloneDX 1.7"],
        AcceptedContentTypes = ["application/vnd.cyclonedx+json", "application/json"],
        RecordKinds = [RecordKinds.BomDocument, RecordKinds.BomComponent, RecordKinds.BomDependency],
        EvidenceStates = [EvidenceState.Declared],
        IdStrategy = "Document key from serialNumber and version, otherwise the SHA-256 of the file. Component key from the document key and bom-ref. " +
            "Revision is the stated document version, otherwise a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported BOM file only.",
        HealthCheck = "Validation against the bundled CycloneDX schema and manifest checks for every file.",
        FieldAllowlist =
        [
            "bomFormat", "specVersion", "serialNumber", "version", "metadata.timestamp", "metadata.supplier.name",
            "dependencies[].ref", "dependencies[].dependsOn[]", "dependencies[].provides[]",
            .. ComponentShapes.V17.Paths("components[]"),
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>Accepts <c>allowedPropertyPrefixes</c>, which adds to the default extension allowlist.</summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => PropertyPolicy.Validate(config);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var policy = PropertyPolicy.From(manifest.Options);
        var bytes = await BomDocumentReader.ReadAsync(content, limits, manifest.ExpectedSha256, cancellationToken).ConfigureAwait(false);
        List<AdapterRow> rows;
        using (var document = BomDocumentReader.Parse(bytes, limits))
            rows = new Import(document.RootElement, policy, limits, cancellationToken).Run(bytes);
        if (manifest.ExpectedRecords is { } expected && rows.Count < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file contains fewer rows than its manifest states. The transfer was interrupted.");
        foreach (var row in rows)
            if (resumeAfterOffset is not { } last || row.Offset > last) yield return row;
    }

    private static AdapterDocumentException Malformed(string message) => new(ErrorCodes.MalformedDocument, message);

    private sealed record Node(JsonElement Element, string Locator, Node? Parent)
    {
        public string Ref { get; set; } = "";
        public bool Synthetic { get; set; }
        /// <summary>Release 0.6.0 refused it, because it holds the value of a public key.</summary>
        public bool AcceptedSince { get; set; }
        public BomComponentRecord? Record { get; set; }
        public RowRejection? Rejection { get; set; }
    }

    private sealed class Import(JsonElement root, PropertyPolicy policy, AdapterLimits limits, CancellationToken cancellationToken)
    {
        private readonly List<Node> _nodes = [];
        private readonly HashSet<string> _definedRefs = new(StringComparer.Ordinal);
        private string _key = "";
        private string? _revision;
        private int? _version;
        private DateTimeOffset? _createdAt;
        private string? _originalOffset;

        public List<AdapterRow> Run(byte[] bytes)
        {
            var spec = Envelope();
            // Counted before validation, so an oversized graph is refused cheaply.
            var rootNode = Collect();
            var dependencies = Array(root, "dependencies");
            if (1L + _nodes.Count + dependencies.Count > limits.MaxRecords)
                throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document contains more components and dependencies than permitted.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!CycloneDxSchemas.For(spec).IsValid(root)) throw Malformed($"The document does not satisfy the bundled CycloneDX {spec} schema.");
            cancellationToken.ThrowIfCancellationRequested();

            RequireUniqueRefs(root);
            RequireUniqueDependencies(dependencies);
            var notes = new List<string>();
            Identify(bytes, notes);
            AssignRefs();
            var shape = ComponentShapes.For(spec);
            foreach (var node in _nodes) MapComponent(node, shape);

            var edges = new List<AdapterRow>();
            foreach (var (item, index) in dependencies.Select((d, i) => (d, i)))
            {
                var offset = 1 + _nodes.Count + index;
                var locator = $"$.dependencies[{index}]";
                edges.Add(DocumentRun.Map(offset, locator, () => MapDependency(item, locator)));
            }

            var document = MapDocument(spec, rootNode, [.. edges.Select(e => e.Record).OfType<BomDependencyRecord>()], dependencies.Count, notes);
            var rows = new List<AdapterRow>(1 + _nodes.Count + edges.Count) { AdapterRow.Accept(0, document) };
            foreach (var node in _nodes)
                rows.Add(node.Record is { } record ? AdapterRow.Accept(rows.Count, record)
                    : new AdapterRow { Offset = rows.Count, RowLocator = node.Locator, Rejection = node.Rejection });
            rows.AddRange(edges);
            return rows;
        }

        private string Envelope()
        {
            if (root.ValueKind != JsonValueKind.Object) throw Malformed("The document is not a JSON object.");
            if (Scalar(root, "bomFormat") != "CycloneDX")
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The document does not declare bomFormat CycloneDX.");
            var spec = Scalar(root, "specVersion");
            return CycloneDxSchemas.IsSupported(spec) ? spec!
                : throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "Only CycloneDX specification versions 1.6 and 1.7 are supported.");
        }

        /// <summary>Lists components depth first. Runs before validation, so it skips anything of the wrong kind.</summary>
        private Node? Collect()
        {
            Node? rootNode = null;
            if (root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
                metadata.TryGetProperty("component", out var described) && described.ValueKind == JsonValueKind.Object)
                Visit(rootNode = new Node(described, "$.metadata.component", null), 1);
            foreach (var (item, index) in Array(root, "components").Select((c, i) => (c, i)))
                Visit(new Node(item, $"$.components[{index}]", null), 1);
            return rootNode;

            void Visit(Node node, int depth)
            {
                if (depth > MaxComponentDepth) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "Components are nested too deeply.");
                if (_nodes.Count >= limits.MaxRecords) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document contains more components than permitted.");
                _nodes.Add(node);
                foreach (var (item, index) in Array(node.Element, "components").Select((c, i) => (c, i)))
                    Visit(new Node(item, $"{node.Locator}.components[{index}]", node), depth + 1);
            }
        }

        /// <summary>CycloneDX requires every bom-ref to be unique in the document, whatever kind of object carries it.</summary>
        private void RequireUniqueRefs(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) RequireUniqueRefs(item);
            if (element.ValueKind != JsonValueKind.Object) return;
            foreach (var property in element.EnumerateObject())
                if (property.Value.ValueKind != JsonValueKind.String) RequireUniqueRefs(property.Value);
                else if (property.NameEquals("bom-ref") && !_definedRefs.Add(property.Value.GetString()!))
                    throw Malformed("The document defines the same bom-ref more than once.");
        }

        private static void RequireUniqueDependencies(IReadOnlyList<JsonElement> dependencies)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (dependencies.Any(d => !seen.Add(d.GetProperty("ref").GetString()!)))
                throw Malformed("The document lists the dependencies of the same bom-ref more than once.");
        }

        private void Identify(byte[] bytes, List<string> notes)
        {
            if (root.TryGetProperty("version", out var version))
                _version = version.TryGetInt32(out var number) ? number
                    : throw new AdapterDocumentException(ErrorCodes.InvalidValue, "The document version is out of range.");
            if (Scalar(root, "serialNumber") is { } serial)
            {
                _key = $"{serial}/{(_version ?? 1).ToString(CultureInfo.InvariantCulture)}";
                // CycloneDX asks for a new version on every change, so the version is a real source revision.
                if (_version is { } stated) _revision = stated.ToString(CultureInfo.InvariantCulture);
                else notes.Add("documentVersion: not stated; CycloneDX defines 1 as the default");
            }
            else
            {
                _key = "sha256:" + Canonical.Sha256Hex(bytes);
                notes.Add("serialNumber: not stated; the file digest identifies the document");
            }
            var timestamp = root.TryGetProperty("metadata", out var metadata) ? Scalar(metadata, "timestamp") : null;
            if (timestamp is null) notes.Add("createdAt: not stated by the document");
            else if (SourceTime.TryParseIso(timestamp, out var created, out _originalOffset)) _createdAt = created;
            else notes.Add("createdAt: the stated time has no usable zone or too many fractional digits");
        }

        private void AssignRefs()
        {
            foreach (var node in _nodes)
            {
                if (Scalar(node.Element, "bom-ref") is { } stated)
                {
                    node.Ref = stated;
                    continue;
                }
                // The position is stable for a given document and cannot depend on its content.
                node.Ref = SyntheticRefPrefix + node.Locator;
                while (!_definedRefs.Add(node.Ref)) node.Ref += "~";
                node.Synthetic = true;
            }
        }

        private void MapComponent(Node node, PermittedShape shape)
        {
            var row = DocumentRun.Map(0, node.Locator, () => Component(node, shape));
            (node.Record, node.Rejection) = (row.Record as BomComponentRecord, row.Rejection);
        }

        private BomComponentRecord Component(Node node, PermittedShape shape)
        {
            var context = new CopyContext(limits.MaxStringLength, policy);
            var permitted = shape.Copy(node.Element, "", context) as JsonObject ?? throw RowRejectedException.Missing("name");
            var json = permitted.ToJsonString();
            if (json.Length > limits.MaxLineBytes) throw new RowRejectedException(ErrorCodes.LimitExceeded, "The component exceeds the maximum permitted size.");
            // A checked copy: the limit on synthetic refs also bounds deeply nested positions.
            var bomRef = PermittedShape.CheckText(node.Ref, "bom-ref", ComponentShapes.MaxRef);

            var notes = new List<string>();
            if (node.Synthetic) notes.Add("bom-ref: not stated; one was assigned from the position in the document");
            var parentRef = node.Parent?.Ref;
            if (node.Parent is { Record: null })
            {
                // The parent's ref may be the very reason for its rejection.
                parentRef = IsSafeRef(node.Parent.Ref) ? node.Parent.Ref : null;
                notes.Add("parentBomRef: the parent component was rejected");
            }
            foreach (var (path, why, count) in context.Omitted) notes.Add($"{path}: {NotRetained} ({why}{(count > 1 ? $", {count} occurrences" : "")})");
            var record = ComponentFields.Read(permitted, new BomComponentRecord
            {
                NativeKey = $"{_key}#{bomRef}",
                SourceRevision = _revision ?? "",
                RevisionMethod = _revision is null ? "digest" : "source",
                RevisionOrder = _revision is null ? null : _version,
                ObservedAt = _createdAt,
                OriginalOffset = _originalOffset,
                ContentDigest = "",
                RowLocator = node.Locator,
                DocumentKey = _key,
                BomRef = bomRef,
                ParentBomRef = parentRef,
                ComponentType = permitted["type"]!.GetValue<string>(),
                Name = permitted["name"]!.GetValue<string>() is { Length: > 0 } name ? name : throw RowRejectedException.Missing("name"),
                PermittedJson = json,
                EvidenceState = EvidenceState.Declared,
            }, notes);
            node.AcceptedSince = context.Omitted.Any(o => o.Path == "cryptoProperties.relatedCryptoMaterialProperties.value");
            var digest = Canonical.Digest(("kind", RecordKinds.BomComponent), ("nativeKey", record.NativeKey), ("parentBomRef", parentRef),
                ("permitted", ComponentFields.InDigest(permitted).ToJsonString()), ("evidenceState", record.EvidenceState));
            return record with { ContentDigest = digest, SourceRevision = _revision ?? digest, Uncertainty = notes };
        }

        private BomDependencyRecord MapDependency(JsonElement item, string locator)
        {
            var source = PermittedShape.CheckText(item.GetProperty("ref").GetString()!, "ref", ComponentShapes.MaxRef);
            var dependsOn = Targets("dependsOn");
            var provides = Targets("provides");
            var notes = new List<string>();
            if (dependsOn.Contains(source, StringComparer.Ordinal)) notes.Add("dependsOn: the component lists itself");
            var key = $"{_key}/dependencies#{source}";
            var digest = Canonical.Digest(("kind", RecordKinds.BomDependency), ("nativeKey", key), ("dependsOn", dependsOn), ("provides", provides));
            return new BomDependencyRecord
            {
                NativeKey = key,
                SourceRevision = _revision ?? digest,
                RevisionMethod = _revision is null ? "digest" : "source",
                RevisionOrder = _revision is null ? null : _version,
                ObservedAt = _createdAt,
                OriginalOffset = _originalOffset,
                ContentDigest = digest,
                RowLocator = locator,
                DocumentKey = _key,
                Ref = source,
                DependsOn = dependsOn,
                Provides = provides,
                Uncertainty = notes,
            };

            List<string> Targets(string name) =>
                [.. Array(item, name).Select(t => PermittedShape.CheckText(t.GetString()!, name, ComponentShapes.MaxRef))];
        }

        private BomDocumentRecord MapDocument(string spec, Node? rootNode, IReadOnlyList<BomDependencyRecord> dependencies, int dependencyCount, List<string> notes)
        {
            var rejected = _nodes.Count(n => n.Record is null);
            if (rejected > 0) notes.Add($"components: {rejected} rejected; references to them are listed as unresolved");
            if (dependencies.Count < dependencyCount) notes.Add($"dependencies: {dependencyCount - dependencies.Count} rejected");
            if (BomGraph.HasCycle(dependencies)) notes.Add("dependencies: the dependency graph contains a cycle");
            var hadSignature = root.TryGetProperty("signature", out _);
            if (hadSignature) notes.Add($"signature: {NotRetained} (it is not verified, and it cannot cover modified content)");
            foreach (var property in root.EnumerateObject())
                if (!KeptDocumentFields.Contains(property.Name)) notes.Add($"{property.Name}: {NotRetained} ({PermittedShape.NotAllowlisted})");
            root.TryGetProperty("metadata", out var metadata);
            if (metadata.ValueKind == JsonValueKind.Object)
                foreach (var property in metadata.EnumerateObject())
                    if (!KeptMetadataFields.Contains(property.Name)) notes.Add($"metadata.{property.Name}: {NotRetained} ({PermittedShape.NotAllowlisted})");

            // Only refs of accepted rows can appear here, so every one of them has passed the text checks.
            var accepted = _nodes.Where(n => n.Record is not null).Select(n => n.Ref).ToHashSet(StringComparer.Ordinal);
            var named = _nodes.Where(n => n.Record is not null).Select(n =>
            {
                var kept = JsonNode.Parse(n.Record!.PermittedJson!)!.AsObject();
                return (Node: n, All: ComponentFields.CryptoRefs(kept).ToList(), InDigest: ComponentFields.CryptoRefs(ComponentFields.InDigest(kept)).ToList());
            }).ToList();
            List<string> Unresolved(IEnumerable<string> refs, HashSet<string> known) =>
                [.. refs.Concat(dependencies.SelectMany(d => d.DependsOn.Concat(d.Provides).Prepend(d.Ref))).Where(r => !known.Contains(r)).Distinct(StringComparer.Ordinal)];
            var unresolved = Unresolved(named.SelectMany(n => n.All), accepted);
            // The digest counts what release 0.6.0 counted. See ComponentFields.InDigest.
            var then = named.Where(n => !n.Node.AcceptedSince).ToList();
            var unresolvedInDigest = Unresolved(then.SelectMany(n => n.InDigest), then.Select(n => n.Node.Ref).ToHashSet(StringComparer.Ordinal));

            var described = rootNode?.Record;
            if (rootNode is null) notes.Add("rootComponent: not stated by the document");
            else if (described is null) notes.Add("rootComponent: the described component was rejected");
            var digest = ArtifactAlgorithms.Select(a => described?.Hashes.GetValueOrDefault(a) is { } value ? $"{a.ToLowerInvariant().Replace("sha-", "sha")}:{value.ToLowerInvariant()}" : null)
                .FirstOrDefault(d => d is not null);
            if (described is not null && digest is null) notes.Add("artifactDigest: the root component has no SHA-2 or SHA-3 digest");

            var record = new BomDocumentRecord
            {
                NativeKey = _key,
                SourceRevision = _revision ?? "",
                RevisionMethod = _revision is null ? "digest" : "source",
                RevisionOrder = _revision is null ? null : _version,
                ObservedAt = _createdAt,
                OriginalOffset = _originalOffset,
                ContentDigest = "",
                RowLocator = "$",
                SerialNumber = Scalar(root, "serialNumber"),
                DocumentVersion = _version ?? 1,
                SpecVersion = spec,
                CreatedAt = _createdAt,
                RootBomRef = described?.BomRef,
                RootName = described?.Name,
                RootVersion = described?.Version,
                SupplierName = Supplier(metadata, described, notes),
                ArtifactDigest = digest,
                ComponentCount = _nodes.Count,
                DependencyCount = dependencyCount,
                UnresolvedReferences = unresolved,
                HadSignature = hadSignature,
                EvidenceState = EvidenceState.Declared,
            };
            var content = Canonical.Digest(("kind", RecordKinds.BomDocument), ("nativeKey", _key), ("specVersion", spec), ("createdAt", record.CreatedAt),
                ("rootBomRef", record.RootBomRef), ("rootName", record.RootName), ("rootVersion", record.RootVersion), ("supplierName", record.SupplierName),
                ("artifactDigest", record.ArtifactDigest), ("componentCount", record.ComponentCount), ("dependencyCount", record.DependencyCount),
                ("unresolvedReferences", unresolvedInDigest), ("hadSignature", hadSignature), ("evidenceState", record.EvidenceState));
            return record with { ContentDigest = content, SourceRevision = _revision ?? content, Uncertainty = notes };
        }

        private string? Supplier(JsonElement metadata, BomComponentRecord? described, List<string> notes)
        {
            if (metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty("supplier", out var supplier) && Scalar(supplier, "name") is { } name)
            {
                try
                {
                    return PermittedShape.CheckText(name, "metadata.supplier.name", ComponentShapes.MaxName);
                }
                catch (RowRejectedException refused)
                {
                    notes.Add($"supplierName: {NotRetained} ({refused.Code})");
                    return null;
                }
            }
            return described is null ? null : JsonNode.Parse(described.PermittedJson!)!["supplier"]?["name"]?.GetValue<string>();
        }

        private static bool IsSafeRef(string text)
        {
            try
            {
                PermittedShape.CheckText(text, "bom-ref", ComponentShapes.MaxRef);
                return true;
            }
            catch (RowRejectedException)
            {
                return false;
            }
        }

        private static string? Scalar(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static IReadOnlyList<JsonElement> Array(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
                ? [.. value.EnumerateArray()] : [];
    }
}
