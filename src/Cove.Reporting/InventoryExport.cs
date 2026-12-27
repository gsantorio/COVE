using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Reporting.Writers;

namespace Cove.Reporting;

/// <summary>Everything the inventory export contains. Query-layer DTOs plus the rows that carry identity links.</summary>
public sealed record InventoryData
{
    public required ReportMetadata Metadata { get; init; }
    public IReadOnlyList<ApplicationDto> Systems { get; init; } = [];
    public IReadOnlyList<ServiceSummaryDto> Services { get; init; } = [];
    public IReadOnlyDictionary<Guid, Guid?> ServiceSystems { get; init; } = new Dictionary<Guid, Guid?>();
    public IReadOnlyList<ServiceSegment> Segments { get; init; } = [];
    public IReadOnlyList<AssetDto> Assets { get; init; } = [];
    public IReadOnlyList<Endpoint> Endpoints { get; init; } = [];
    public IReadOnlyList<Deployment> Software { get; init; } = [];
    public IReadOnlyList<CertificateDto> Certificates { get; init; } = [];
    public IReadOnlyList<CryptoUseDto> CryptoUses { get; init; } = [];
    public IReadOnlyList<BomSummaryDto> Boms { get; init; } = [];
    /// <summary>BOM document to the deployed release it was matched to.</summary>
    public IReadOnlyDictionary<Guid, Guid> BomDeployments { get; init; } = new Dictionary<Guid, Guid>();
    public IReadOnlyList<SupplierStatementDto> Suppliers { get; init; } = [];
    public IReadOnlyList<Relationship> SourceRelationships { get; init; } = [];
    /// <summary>Current evidence (source record revision) of systems, services and assets.</summary>
    public IReadOnlyDictionary<Guid, Guid?> Evidence { get; init; } = new Dictionary<Guid, Guid?>();
}

/// <summary>Writes <c>cove.inventory-export/1</c> (contracts/schemas/cove.inventory-export-1.schema.json).</summary>
public static class InventoryExport
{
    public const string SchemaId = "cove.inventory-export/1";

    private sealed record RelationshipRow(string Id, string Type, string FromKind, string FromId, string ToKind, string ToId, Guid? EvidenceId);

    public static (byte[] Content, int Rows) Write(InventoryData d)
    {
        Guid? Evidence(Guid id) => d.Evidence.GetValueOrDefault(id);
        var systems = d.Systems.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
        var services = d.Services.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
        var segments = d.Segments.OrderBy(s => s.ServiceNativeKey, StringComparer.Ordinal).ThenBy(s => s.Sequence).ThenBy(s => s.Id).ToList();
        var assets = d.Assets.OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Id).ToList();
        var endpoints = d.Endpoints.OrderBy(e => e.Hostname, StringComparer.Ordinal).ThenBy(e => e.Port).ThenBy(e => e.Id).ToList();
        var software = d.Software.OrderBy(s => s.Product, StringComparer.Ordinal).ThenBy(s => s.Release, StringComparer.Ordinal).ThenBy(s => s.AssetNativeKey, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
        var certificates = d.Certificates.OrderBy(c => c.Sha256, StringComparer.Ordinal)
            .Select(c => c with { Uses = [.. c.Uses.OrderBy(u => u.ObservedAt).ThenBy(u => u.Role, StringComparer.Ordinal).ThenBy(u => u.ObservationId).ThenBy(u => u.Hostname, StringComparer.Ordinal)] }).ToList();
        var uses = d.CryptoUses.OrderBy(u => u.Function, StringComparer.Ordinal).ThenBy(u => u.EvidenceState, StringComparer.Ordinal).ThenBy(u => u.Subject, StringComparer.Ordinal).ThenBy(u => u.Algorithm, StringComparer.Ordinal)
            .ThenBy(u => u.RawId, StringComparer.Ordinal).ThenBy(u => u.Provider, StringComparer.Ordinal).ThenBy(u => u.Peer, StringComparer.Ordinal).ThenBy(u => u.Method, StringComparer.Ordinal).ThenBy(u => u.SegmentId).ToList();
        var boms = d.Boms.OrderBy(b => b.RootName, StringComparer.Ordinal).ThenBy(b => b.RootVersion, StringComparer.Ordinal).ThenBy(b => b.Id).ToList();
        var suppliers = d.Suppliers.OrderBy(s => s.Supplier, StringComparer.Ordinal).ThenBy(s => s.Product, StringComparer.Ordinal).ThenBy(s => s.Release, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();

        var links = new List<RelationshipRow>();
        void Link(string type, string fromKind, Guid from, string toKind, Guid? to, Guid? evidence)
        {
            if (to is { } target) links.Add(new RelationshipRow($"{type}:{from}:{target}", type, fromKind, from.ToString(), toKind, target.ToString(), evidence));
        }
        foreach (var s in services) Link("serviceOfSystem", "service", s.Id, "system", d.ServiceSystems.GetValueOrDefault(s.Id), Evidence(s.Id));
        foreach (var a in assets) Link("assetOfSystem", "asset", a.Id, "system", a.SystemId, Evidence(a.Id));
        foreach (var a in assets) Link("mergedInto", "asset", a.Id, "asset", a.MergedInto, null);
        foreach (var g in segments)
        {
            Link("segmentOfService", "segment", g.Id, "service", g.ServiceId, g.CurrentRevisionId);
            Link("segmentInitiator", "segment", g.Id, "asset", g.InitiatorAssetId, g.CurrentRevisionId);
            Link("segmentTargetAsset", "segment", g.Id, "asset", g.TargetAssetId, g.CurrentRevisionId);
            Link("segmentTargetEndpoint", "segment", g.Id, "endpoint", g.TargetEndpointId, g.CurrentRevisionId);
        }
        foreach (var e in endpoints) Link("endpointOnAsset", "endpoint", e.Id, "asset", e.AssetId, null);
        foreach (var s in software) Link("installedOn", "software", s.Id, "asset", s.AssetId, s.CurrentRevisionId);
        foreach (var c in certificates) foreach (var o in c.Uses.Select(u => u.ObservationId).Distinct()) Link("certificateObservedIn", "certificate", c.Id, "observation", o, null);
        foreach (var b in boms) if (d.BomDeployments.TryGetValue(b.Id, out var deployment)) Link("bomDescribes", "bom", b.Id, "software", deployment, b.EvidenceId);
        // Relationships a source stated itself keep that source's own record keys.
        foreach (var r in d.SourceRelationships) links.Add(new RelationshipRow(r.Id.ToString(), "source:" + r.RelationType, "sourceRecord", r.ParentNativeKey, "sourceRecord", r.ChildNativeKey, r.CurrentRevisionId));

        var root = new JsonObject
        {
            ["schema"] = SchemaId,
            ["metadata"] = Node(d.Metadata),
            ["systems"] = Array(systems, s => With(s, "evidenceId", Evidence(s.Id))),
            ["services"] = Array(services, s => With(s, "evidenceId", Evidence(s.Id))),
            ["segments"] = Array(segments, g => Node(new
            {
                g.Id,
                g.ServiceId,
                g.Sequence,
                g.Name,
                g.InitiatorAssetId,
                g.InitiatorClientGroup,
                g.TargetAssetId,
                g.TargetEndpointId,
                g.TargetHostname,
                g.TargetPort,
                g.TargetTransport,
                g.TargetProtocol,
                evidenceId = g.CurrentRevisionId,
            })),
            ["assets"] = Array(assets, a => With(a, "evidenceId", Evidence(a.Id))),
            ["endpoints"] = Array(endpoints, e => Node(new { e.Id, e.AssetId, e.Hostname, e.Port, e.Transport, e.Protocol })),
            ["software"] = Array(software, s => Node(new { s.Id, s.AssetId, s.Product, s.Release, s.Provider, s.EvidenceState, s.ObservedAt, s.ArtifactDigest, evidenceId = s.CurrentRevisionId })),
            ["certificates"] = Array(certificates, Node),
            ["cryptoUses"] = Array(uses, Node),
            ["boms"] = Array(boms, Node),
            ["supplierStatements"] = Array(suppliers, Node),
            ["relationships"] = Array(links.OrderBy(l => l.Type, StringComparer.Ordinal).ThenBy(l => l.FromId, StringComparer.Ordinal).ThenBy(l => l.ToId, StringComparer.Ordinal).ThenBy(l => l.Id, StringComparer.Ordinal), Node),
        };
        var rows = systems.Count + services.Count + segments.Count + assets.Count + endpoints.Count + software.Count + certificates.Count + uses.Count + boms.Count + suppliers.Count;
        return (JsonReportWriter.Bytes(root), rows);
    }

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, ReportJson.Options);
    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> map) => new([.. items.Select(map)]);
    private static JsonObject With<T>(T value, string name, Guid? extra)
    {
        var node = JsonSerializer.SerializeToNode(value, ReportJson.Options)!.AsObject();
        node[name] = extra is { } id ? JsonValue.Create(id) : null;
        return node;
    }
}
