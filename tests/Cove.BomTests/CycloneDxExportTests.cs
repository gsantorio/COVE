using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.CycloneDx;

namespace Cove.BomTests;

public class CycloneDxExportTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static ExportOptions To(string version, string seed = "export-0001") => new(version, seed, At);

    private static IEnumerable<string> Codes(BomExport export) => export.Report.Notes.Select(n => n.Code);

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task Same_version_round_trip_keeps_everything_permitted(string version)
    {
        var original = await Read.Model($"payroll-client-{version}.cdx.json");
        var export = CycloneDxExporter.Export(original, To(version));
        using var document = JsonDocument.Parse(export.Json);
        Assert.True(CycloneDxSchemas.For(version).IsValid(document.RootElement));

        var again = await Read.Model(export.Json);
        var diff = BomComparer.Compare(original, again);
        Assert.True(diff.IsEquivalent);
        Assert.Empty(diff.Other);
        Assert.Equal(original.Components.Select(c => (c.BomRef, c.ParentBomRef, c.PermittedJson)), again.Components.Select(c => (c.BomRef, c.ParentBomRef, c.PermittedJson)));
        Assert.Equal(original.Document.UnresolvedReferences, again.Document.UnresolvedReferences);
        Assert.Equal(original.Document.SupplierName, again.Document.SupplierName);

        // The unresolved reference is reported, kept as an edge, and never turned into a component.
        Assert.Empty(export.Report.Losses);
        Assert.Equal([ExportCodes.IdentityMinted, ExportCodes.UnresolvedReference], Codes(export));
        Assert.Contains("example-entropy", export.Report.Notes[1].Detail);
        Assert.Equal((14, 5), (export.Report.ComponentCount, export.Report.DependencyCount));
    }

    [Fact]
    public async Task Derived_document_gets_its_own_reproducible_identity()
    {
        var model = await Read.Model("payroll-client-1.6.cdx.json");
        var export = CycloneDxExporter.Export(model, To("1.6"));
        Assert.Equal(export.Json, CycloneDxExporter.Export(model, To("1.6")).Json);
        Assert.NotEqual(export.Report.SerialNumber, CycloneDxExporter.Export(model, To("1.6", "export-0002")).Report.SerialNumber);
        Assert.NotEqual(export.Report.SerialNumber, CycloneDxExporter.Export(model, To("1.7")).Report.SerialNumber);

        var root = JsonNode.Parse(export.Json)!;
        Assert.Equal(export.Report.SerialNumber, root["serialNumber"]!.GetValue<string>());
        Assert.NotEqual(model.Document.SerialNumber, export.Report.SerialNumber);
        Assert.Matches("^urn:uuid:[0-9a-f]{8}-[0-9a-f]{4}-8[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", export.Report.SerialNumber);
        Assert.Equal(1, root["version"]!.GetValue<int>());
        Assert.Equal("2026-12-01T08:00:00Z", root["metadata"]!["timestamp"]!.GetValue<string>());
        var lineage = root["metadata"]!["properties"]!.AsArray().ToDictionary(p => p!["name"]!.GetValue<string>(), p => p!["value"]!.GetValue<string>());
        Assert.Equal(model.Document.SerialNumber, lineage["cove:source:serialNumber"]);
        Assert.Equal("1", lineage["cove:source:version"]);
        Assert.Equal("1.6", lineage["cove:source:specVersion"]);
    }

    [Fact]
    public async Task Upgrade_to_1_7_records_deprecated_fields_and_loses_nothing()
    {
        var original = await Read.Model("payroll-client-1.6.cdx.json");
        var export = CycloneDxExporter.Export(original, To("1.7"));
        Assert.Empty(export.Report.Losses);
        Assert.Equal(
            [
                ("crypto/algorithm/x25519", "cryptoProperties.algorithmProperties.curve"),
                ("crypto/certificate/payroll", "cryptoProperties.certificateProperties.signatureAlgorithmRef"),
                ("crypto/certificate/payroll", "cryptoProperties.certificateProperties.subjectPublicKeyRef"),
                ("crypto/certificate/payroll", "cryptoProperties.certificateProperties.certificateExtension"),
            ],
            export.Report.Notes.Where(n => n.Code == ExportCodes.DeprecatedInTarget).Select(n => (n.BomRef, n.Detail.Split(':')[0])));

        var again = await Read.Model(export.Json);
        Assert.Equal("1.7", again.Document.SpecVersion);
        Assert.True(BomComparer.Compare(original, again).IsEquivalent);
    }

    [Fact]
    public async Task Upgrade_of_a_signed_document_records_what_was_lost()
    {
        var model = await Read.Model("malformed/embedded-secret.cdx.json");
        var export = CycloneDxExporter.Export(model, To("1.7"));
        Assert.DoesNotContain("PLANTED", Encoding.UTF8.GetString(export.Json) + string.Join("\n", export.Report.Notes));
        Assert.Null(JsonNode.Parse(export.Json)!["signature"]);

        var losses = export.Report.Losses.ToList();
        Assert.Single(losses, l => l.Code == ExportCodes.SignatureDropped);
        Assert.Equal(["4 of 8 components are not available.", "1 of 2 dependency entries are not available."],
            losses.Where(l => l.Code == ExportCodes.RecordsMissing).Select(l => l.Detail));
        Assert.Contains(losses, l => l is { BomRef: "dropped-fields", Code: ExportCodes.NotedAtImport } && l.Detail.StartsWith("description: not retained", StringComparison.Ordinal));
        Assert.Contains(export.Report.Notes, n => n is { Code: ExportCodes.UnresolvedReference, BomRef: "app" } && n.Detail.Contains("'secret-material'"));
        Assert.False((await Read.Model(export.Json)).Document.HadSignature);
    }

    [Fact]
    public async Task Downgrade_to_1_6_records_every_loss()
    {
        var original = await Read.Model("payroll-client-1.7.cdx.json");
        var export = CycloneDxExporter.Export(original, To("1.6"));
        string[] certificate = ["certificateState", "fingerprint", "serialNumber"];
        Assert.Equal(
            new[] { "aes-256-gcm", "ml-kem-768", "rsa-2048", "sha-384" }.Select(a => ("crypto/algorithm/" + a, "cryptoProperties.algorithmProperties.algorithmFamily"))
                .Concat(certificate.Select(f => ("crypto/certificate/payroll", "cryptoProperties.certificateProperties." + f)))
                .Append(("crypto/protocol/tls-1.3", "cryptoProperties.protocolProperties.cipherSuites[].tlsGroups")),
            export.Report.Losses.Select(l => (l.BomRef!, l.Detail.Split(':')[0])).Order());
        Assert.All(export.Report.Losses, l => Assert.Equal(ExportCodes.FieldNotInTarget, l.Code));
        Assert.Equal(["crypto/algorithm/x25519", "crypto/certificate/payroll"], export.Report.Notes.Where(n => n.Code == ExportCodes.ValueChanged).Select(n => n.BomRef));

        var again = await Read.Model(export.Json);
        var diff = BomComparer.Compare(original, again);
        Assert.Empty(diff.Identities);
        Assert.Empty(diff.Relationships);
        Assert.Empty(diff.Extensions);
        // The losses (a fingerprint has two parts), and two moved values that differ under both field names.
        Assert.Equal(
            [
                "aes-256-gcm algorithmProperties.algorithmFamily", "ml-kem-768 algorithmProperties.algorithmFamily",
                "rsa-2048 algorithmProperties.algorithmFamily", "sha-384 algorithmProperties.algorithmFamily",
                "x25519 algorithmProperties.curve", "x25519 algorithmProperties.ellipticCurve",
                "payroll certificateProperties.certificateExtension", "payroll certificateProperties.certificateFileExtension",
                "payroll certificateProperties.certificateState", "payroll certificateProperties.fingerprint.alg",
                "payroll certificateProperties.fingerprint.content", "payroll certificateProperties.serialNumber",
                "tls-1.3 protocolProperties.cipherSuites",
            ],
            diff.CryptoProperties.Select(d => $"{d.BomRef.Split('/')[^1]} {d.Field["cryptoProperties.".Length..]}"));
        Assert.False(diff.IsEquivalent);
        Assert.Equal("other/Curve25519", again.Component("crypto/algorithm/x25519").Curve);
    }

    [Fact]
    public async Task Downgrade_replaces_values_that_1_6_does_not_know()
    {
        var model = Read.Model(await Read.Bom(Read.Small("""
            [
              {"type":"library","bom-ref":"lib","name":"lib","versionRange":"vers:generic/>=1","isExternal":true,
               "hashes":[{"alg":"BLAKE3","content":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}],
               "licenses":[{"license":{"id":"Aspell-RU"}},{"expression":"MIT OR Apache-2.0"}]},
              {"type":"cryptographic-asset","bom-ref":"wrap","name":"wrap","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"primitive":"key-wrap"}}},
              {"type":"cryptographic-asset","bom-ref":"quic","name":"quic","cryptoProperties":{"assetType":"protocol","protocolProperties":{"type":"quic"}}},
              {"type":"cryptographic-asset","bom-ref":"ike","name":"ike","cryptoProperties":{"assetType":"protocol","protocolProperties":{"type":"ike",
               "ikev2TransformTypes":{"encr":[{"name":"ENCR_AES_GCM_16","keyLength":256,"algorithm":"wrap"}],"ke":[{"group":31}],"esn":true}}}}
            ]
            """, "1.7")));
        var export = CycloneDxExporter.Export(model, To("1.6"));
        var components = JsonNode.Parse(export.Json)!["components"]!.AsArray().ToDictionary(c => c!["bom-ref"]!.GetValue<string>());
        Assert.Equal("""{"type":"library","bom-ref":"lib","name":"lib","hashes":[],"licenses":[{"license":{"name":"Aspell-RU"}}]}""", components["lib"]!.ToJsonString());
        Assert.Equal("other", components["wrap"]!["cryptoProperties"]!["algorithmProperties"]!["primitive"]!.GetValue<string>());
        Assert.Equal("other", components["quic"]!["cryptoProperties"]!["protocolProperties"]!["type"]!.GetValue<string>());
        Assert.Equal("""{"encr":["wrap"],"ke":[],"esn":true}""", components["ike"]!["cryptoProperties"]!["protocolProperties"]!["ikev2TransformTypes"]!.ToJsonString());
        Assert.Equal(6, export.Report.Losses.Count());
        Assert.Equal(3, Codes(export).Count(c => c == ExportCodes.ValueChanged));
    }

    [Fact]
    public async Task Missing_bom_refs_are_written_out_so_that_identity_survives()
    {
        var original = await Read.Model("malformed/no-identity.cdx.json");
        var export = CycloneDxExporter.Export(original, To("1.6"));
        Assert.Equal(2, Codes(export).Count(c => c == ExportCodes.BomRefMinted));
        Assert.True(BomComparer.Compare(original, await Read.Model(export.Json)).IsEquivalent);
    }

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task Components_can_be_rebuilt_from_their_fields_alone(string target)
    {
        var original = await Read.Model("payroll-client-1.6.cdx.json");
        var bare = original with { Components = [.. original.Components.Select(c => c with { PermittedJson = null })] };
        var export = CycloneDxExporter.Export(bare, To(target));
        Assert.Equal(14, Codes(export).Count(c => c == ExportCodes.RebuiltFromFields));
        var again = await Read.Model(export.Json);
        Assert.True(BomComparer.Compare(bare, again).IsEquivalent);
        Assert.Empty(BomComparer.Compare(original, again).Identities);
        Assert.Equal(original.Component("crypto/protocol/tls-1.3").CipherSuites, again.Component("crypto/protocol/tls-1.3").CipherSuites);
    }

    [Fact]
    public async Task Missing_records_are_reported_and_never_invented()
    {
        var model = await Read.Model("payroll-client-1.6.cdx.json");
        var partial = model with { Components = [.. model.Components.Where(c => c.BomRef is not ("payroll-client/sync" or "pkg:generic/payroll-client@4.2.0"))] };
        var export = CycloneDxExporter.Export(partial, To("1.6"));
        Assert.Equal(12, (await Read.Model(export.Json)).Components.Count);
        Assert.Null(JsonNode.Parse(export.Json)!["metadata"]!["component"]);
        Assert.Equal([ExportCodes.RecordsMissing, ExportCodes.ParentMissing, ExportCodes.ParentMissing, ExportCodes.RootMissing], export.Report.Losses.Select(l => l.Code));
    }

    [Fact]
    public async Task Inconsistent_or_unsafe_records_are_not_exported()
    {
        var model = await Read.Model("payroll-client-1.6.cdx.json");
        BomModel Change(int index, Func<Cove.Domain.Normalized.BomComponentRecord, Cove.Domain.Normalized.BomComponentRecord> change) =>
            model with { Components = [.. model.Components.Select((c, i) => i == index ? change(c) : c)] };
        void Refused(BomModel bad, ExportOptions? options = null)
        {
            var error = Assert.Throws<BomExportException>(() => CycloneDxExporter.Export(bad, options ?? To("1.6")));
            Assert.DoesNotContain("PLANTED", error.ToString());
        }

        Refused(model, To("1.5"));
        Refused(model, To("1.6", " "));
        Refused(Change(3, c => c with { DocumentKey = "another" }));
        Refused(Change(3, c => c with { BomRef = "payroll-client/ui" }));
        Refused(Change(2, c => c with { ParentBomRef = "payroll-client/sync/transport" }));
        // Schema-invalid and secret-bearing records are refused at the last step.
        Refused(Change(4, c => c with { PermittedJson = """{"type":"PLANTED","bom-ref":"x","name":"x"}""" }));
        Refused(Change(4, c => c with { PermittedJson = """{"type":"library","bom-ref":"x","name":"-----BEGIN PLANTED"}""" }));
    }

    [Fact]
    public async Task Comparer_sorts_differences_by_kind_and_ignores_order()
    {
        var left = Read.Model(await Read.Bom(Read.Small("""
            [{"type":"library","bom-ref":"a","name":"a","version":"1","properties":[{"name":"cove:x","value":"1"},{"name":"cove:y","value":"2"}],"tags":["t"]},
             {"type":"cryptographic-asset","bom-ref":"k","name":"k","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"primitive":"kem"}}},
             {"type":"library","bom-ref":"gone","name":"gone"}]
            """, dependencies: """[{"ref":"app","dependsOn":["a","k"]},{"ref":"a"}]""")));
        var right = Read.Model(await Read.Bom(Read.Small("""
            [{"type":"cryptographic-asset","bom-ref":"k","name":"k","cryptoProperties":{"assetType":"algorithm","algorithmProperties":{"primitive":"pke"}}},
             {"type":"library","bom-ref":"a","name":"a","version":"2","properties":[{"name":"cove:y","value":"2"},{"name":"cove:x","value":"3"}],"tags":["u"]}]
            """, dependencies: """[{"ref":"app","dependsOn":["k","a"]}]""")));
        var diff = BomComparer.Compare(left, right);
        Assert.Equal([("a", "version"), ("gone", "component")], diff.Identities.Select(d => (d.BomRef, d.Field)));
        Assert.Equal([new BomDifference("k", "cryptoProperties.algorithmProperties.primitive", "\"kem\"", "\"pke\"")], diff.CryptoProperties);
        Assert.Equal([new BomDifference("a", "dependency", "a", null)], diff.Relationships);
        Assert.Equal(["a"], diff.Extensions.Select(d => d.BomRef));
        Assert.Equal(["tags"], diff.Other.Select(d => d.Field));
        Assert.True(BomComparer.Compare(left, left).IsEquivalent);
    }
}
