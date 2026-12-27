using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Connectors.CodeScan;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CycloneDx;

/// <summary>A system's list as its document needs it: every asset, not the first of them.</summary>
/// <param name="From">The start of the window what was observed is taken from. Null: no start was given.</param>
/// <param name="LeftOut">Origins that exist and whoever asked may not read.</param>
public sealed record SystemCbomSource(Guid Id, string Name, IReadOnlyList<CbomAsset> Assets, DateTimeOffset? From, DateTimeOffset? To, DateTimeOffset AsOf, bool Complete, IReadOnlyList<string> LeftOut);

/// <summary>
/// Writes a system's cryptography list as CycloneDX 1.6: one cryptographic asset for each row of the list, each with how COVE knows it and
/// where it comes from. The same algorithm known in two ways is two components, because one state is never promoted into another.
/// </summary>
public static class SystemCbom
{
    private const string Root = "system";

    public static BomExport Export(SystemCbomSource system, string identitySeed, DateTimeOffset createdAt)
    {
        var key = $"system/{system.Id:N}";
        var places = new Dictionary<string, IReadOnlyList<BomPlace>>(StringComparer.Ordinal);
        BomComponentRecord Record(string bomRef, string type, string name, string state) => new()
        {
            NativeKey = $"{key}#{bomRef}",
            SourceRevision = "1",
            RevisionMethod = "source",
            ContentDigest = "",
            RowLocator = bomRef,
            DocumentKey = key,
            BomRef = bomRef,
            ComponentType = type,
            Name = CodeBom.Safe(name) ?? "Name not shown",
            EvidenceState = state,
        };

        var components = new List<BomComponentRecord>
        {
            Record(Root, "application", system.Name, EvidenceState.Declared) with
            {
                SafeProperties = CodeBom.Properties(("cove:window:from", Time(system.From)), ("cove:window:to", Time(system.To)), ("cove:asOf", Time(system.AsOf)),
                    ("cove:complete", system.Complete ? "true" : "false"), ("cove:leftOut", system.LeftOut.Count == 0 ? null : string.Join(",", system.LeftOut))),
            },
        };
        foreach (var asset in system.Assets)
        {
            var bomRef = $"crypto:{components.Count}";
            var (type, certificate) = (asset.AssetType, asset.Certificate);
            components.Add(Record(bomRef, "cryptographic-asset", asset.Name, asset.EvidenceState) with
            {
                CryptoAssetType = type == CbomAssetType.Key ? "related-crypto-material" : type,
                RelatedMaterialType = type == CbomAssetType.Key ? "unknown" : null,
                ProtocolType = type == CbomAssetType.Protocol ? (asset.Name.Contains("TLS", StringComparison.OrdinalIgnoreCase) || asset.Name.StartsWith("SSL", StringComparison.OrdinalIgnoreCase) ? "tls" : "unknown") : null,
                Primitive = type == CbomAssetType.Algorithm ? CodeBom.Primitive(asset.Name, asset.Classification, [Cbom.Use(asset.Function) ?? ""]) : null,
                // Zero is the schema's word for "meets none of the levels". The other levels depend on more than a name says.
                NistQuantumSecurityLevel = asset.Classification == CryptoClass.Classical ? 0 : null,
                Hashes = certificate is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["SHA-256"] = certificate.Sha256 },
                CertificateSubject = Shown(certificate?.Subject),
                CertificateIssuer = Shown(certificate?.Issuer),
                CertificateNotBefore = certificate?.NotBefore,
                CertificateNotAfter = certificate?.NotAfter,
                SafeProperties = CodeBom.Properties(("cove:evidenceState", asset.EvidenceState), ("cove:origin", asset.Origin), ("cove:classification", asset.Classification), ("cove:weak", asset.Weak ? "true" : null),
                    ("cove:function", asset.Function), ("cove:places", asset.Places.ToString(CultureInfo.InvariantCulture)), ("cove:firstSeen", Time(asset.FirstSeen)), ("cove:lastSeen", Time(asset.LastSeen)),
                    ("cove:unknownReason", asset.UnknownReason), ("cove:source", asset.Source?.Name), ("cove:sourceId", asset.Source?.Id.ToString())),
            });
            // A file or an address may be named like a secret. The exporter does not check places.
            if (asset.Where.Length > 0 && !SensitiveText.IsSensitivePlace(asset.Where)) places[bomRef] = [new(asset.Where)];
        }

        // Without the time of the question: asking again for the same evidence gives the same document identity.
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { system.Name, system.From, system.To, system.Complete, system.LeftOut, system.Assets }, Canonical.Json))));
        var document = new BomDocumentRecord
        {
            NativeKey = key,
            SourceRevision = "1",
            RevisionMethod = "source",
            ContentDigest = digest,
            RowLocator = Root,
            SpecVersion = CycloneDxSchemas.V16,
            RootBomRef = Root,
            ComponentCount = components.Count,
            DependencyCount = 1,
            EvidenceState = EvidenceState.Declared,
        };
        var dependency = new BomDependencyRecord { NativeKey = key + "#uses", SourceRevision = "1", RevisionMethod = "source", ContentDigest = "", RowLocator = Root, DocumentKey = key, Ref = Root, DependsOn = [.. components.Skip(1).Select(c => c.BomRef)] };
        return CycloneDxExporter.Export(new(document, components, [dependency]), new(CycloneDxSchemas.V16, identitySeed, createdAt, places, Tool: "COVE"));
    }

    private static string? Shown(string? text) => text is null ? null : CodeBom.Safe(text);
    private static string? Time(DateTimeOffset? time) => time?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
}
