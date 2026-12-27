using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.BomTests;

public class CycloneDxImportTests
{
    private const string Key16 = "urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a16001/1";
    private const string RootRef = "pkg:generic/payroll-client@4.2.0";
    private const string CryptRef = "pkg:generic/examplecrypt@3.1.0";

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task Payroll_document_identity_and_counts(string spec)
    {
        var rows = await Read.Bom($"payroll-client-{spec}.cdx.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (long)i), rows.Select(r => r.Offset));
        Assert.IsType<BomDocumentRecord>(rows[0].Record);

        var model = Read.Model(rows);
        var document = model.Document;
        Assert.Equal(document.SerialNumber + "/1", document.NativeKey);
        Assert.Equal(("1", "source", 1L), (document.SourceRevision, document.RevisionMethod, document.RevisionOrder));
        Assert.Equal((spec, 1), (document.SpecVersion, document.DocumentVersion));
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 9, 30, 0, TimeSpan.Zero), document.CreatedAt);
        Assert.Equal((RootRef, "Payroll Client", "4.2.0", "Example Payroll Software"), (document.RootBomRef, document.RootName, document.RootVersion, document.SupplierName));
        Assert.Equal("sha256:" + Canonical.Sha256Hex(Encoding.UTF8.GetBytes("cove-fixture|artifact|payroll-client-4.2.0")), document.ArtifactDigest);
        Assert.Equal((14, 5), (document.ComponentCount, document.DependencyCount));
        Assert.Equal((14, 5), (model.Components.Count, model.Dependencies.Count));
        Assert.Equal(["pkg:generic/example-entropy@1.0.0"], document.UnresolvedReferences);
        Assert.False(document.HadSignature);
        Assert.Empty(document.Uncertainty);
        Assert.Equal(["declared"], model.Components.Select(c => c.EvidenceState).Append(document.EvidenceState).Distinct());
        Assert.All(model.Components, c => Assert.Equal($"{document.NativeKey}#{c.BomRef}", c.NativeKey));
        Assert.Equal(rows.Count, rows.Select(r => r.Record!.NativeKey).Distinct().Count());
    }

    /// <summary>
    /// The digests that release 0.6.0 gave to these two bills, taken from its own code. A bill imported then and sent again unchanged has to be a
    /// duplicate, so a field that is kept since then stays out of the digest. Never change a value here to make the test pass.
    /// </summary>
    [Fact]
    public async Task An_unchanged_bill_keeps_the_digests_that_release_0_6_0_gave_it()
    {
        var small = Read.Model(await Read.Bom(Encoding.UTF8.GetBytes(Pinned)));
        // The places are read, and are no part of the digest.
        Assert.Contains("src/Pay.java", small.Component("rsa").PermittedJson, StringComparison.Ordinal);
        Assert.Equal("11211844579dea5cf18cf0b69f5031131cde723fe33ea1f875d376f30ab536c5", small.Document.ContentDigest);
        Assert.Equal("d2f5250f5315bbecd578011b886cd9d6162bedf63c17424274a05e4e625eb485", small.Component("app").ContentDigest);
        Assert.Equal("b3a84d6111f98342b1773c0818bd0f1cf91d7d47a92f31c56f029413e2dc7689", small.Component("rsa").ContentDigest);
        Assert.Equal("e841354859170fe258893f37076f99b55fec5bc6474c01572b74fb390dc4951e", small.Component("key").ContentDigest);
        Assert.Equal("0ed10824f87469cc4f8a90b66dbe96da12c0f6daf7d0a0375a8442dc2571afb4", small.Dependencies.Single(d => d.Ref == "app").ContentDigest);

        var payroll = await Read.Model("payroll-client-1.6.cdx.json");
        Assert.Equal("9975b8e73e16d86bf7f3f2412cc8ffb7c4b41334b4e3a1a4dcf2c3e203bb55bd", payroll.Document.ContentDigest);
        Assert.Equal("b4d14a35262c384325dde96332c5ef9223d7d41ca0ad681844187d1076bf4271", payroll.Component("crypto/algorithm/rsa-2048").ContentDigest);
        Assert.Equal("3eca4ed42402d3f3a506c69da86dbcda5c847821b2e03e31b196c8d0b9da002a", payroll.Component("crypto/material/payroll-public").ContentDigest);
        Assert.Equal("a7aeabe5f5b3a4781822415e6e92debdd8115e062f45b217efeb06919e7c7f73", payroll.Component("crypto/certificate/payroll").ContentDigest);
        Assert.Equal("6f2614d70aafeb216b28436534accee4879f11b986c137d2e19fff3d21a67f3c", payroll.Component("crypto/protocol/tls-1.3").ContentDigest);
    }

    /// <summary>One component with a place, a private key that names algorithms, and a public key with its value, which 0.6.0 refused.</summary>
    private const string Pinned = """
        {
          "bomFormat": "CycloneDX", "specVersion": "1.7", "serialNumber": "urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a1ffff", "version": 1,
          "metadata": { "timestamp": "2026-11-15T09:30:00Z", "component": { "type": "application", "bom-ref": "app", "name": "App" } },
          "components": [
            { "type": "cryptographic-asset", "bom-ref": "rsa", "name": "RSA-2048", "evidence": { "occurrences": [ { "location": "src/Pay.java", "line": 12 } ] },
              "cryptoProperties": { "assetType": "algorithm", "algorithmProperties": { "primitive": "pke", "parameterSetIdentifier": "2048" } } },
            { "type": "cryptographic-asset", "bom-ref": "key", "name": "Signing key",
              "cryptoProperties": { "assetType": "related-crypto-material", "relatedCryptoMaterialProperties": { "type": "private-key", "id": "k-1", "size": 2048, "algorithmRef": "gone",
                "relatedCryptographicAssets": [ { "type": "algorithm", "ref": "rsa" } ] } } },
            { "type": "cryptographic-asset", "bom-ref": "public", "name": "Public key",
              "cryptoProperties": { "assetType": "related-crypto-material", "relatedCryptoMaterialProperties": { "type": "public-key", "size": 2048, "value": "made-up", "algorithmRef": "rsa" } } }
          ],
          "dependencies": [ { "ref": "app", "dependsOn": [ "rsa", "public" ] } ]
        }
        """;

    [Fact]
    public async Task Nesting_ordinary_components_and_edges_are_preserved()
    {
        var model = await Read.Model("payroll-client-1.6.cdx.json");
        Assert.Null(model.Component(RootRef).ParentBomRef);
        Assert.Equal(RootRef, model.Component("payroll-client/sync").ParentBomRef);
        var transport = model.Component("payroll-client/sync/transport");
        Assert.Equal("payroll-client/sync", transport.ParentBomRef);
        Assert.Equal("$.metadata.component.components[1].components[0]", transport.RowLocator);

        var plain = model.Component("pkg:generic/examplejson@2.4.1");
        Assert.Equal(("library", "examplejson", "2.4.1", "pkg:generic/examplejson@2.4.1"), (plain.ComponentType, plain.Name, plain.Version, plain.Purl));
        Assert.StartsWith("cpe:2.3:a:example:examplejson", plain.Cpe);
        Assert.Null(plain.CryptoAssetType);

        var crypt = model.Dependencies.Single(d => d.Ref == CryptRef);
        Assert.Equal(["pkg:generic/example-entropy@1.0.0"], crypt.DependsOn);
        Assert.Equal(6, crypt.Provides.Count);
        Assert.Equal($"{Key16}/dependencies#{CryptRef}", crypt.NativeKey);
        Assert.Equal("stable", model.Component(RootRef).SafeProperties["cove:release-channel"]);
    }

    [Theory]
    [InlineData("1.6", "Curve25519")]
    [InlineData("1.7", "other/Curve25519")]
    public async Task Cryptographic_assets_are_mapped(string spec, string curve)
    {
        var model = await Read.Model($"payroll-client-{spec}.cdx.json");
        var kem = model.Component("crypto/algorithm/ml-kem-768");
        Assert.Equal(("algorithm", "kem", "768", "2.16.840.1.101.3.4.4.2"), (kem.CryptoAssetType, kem.Primitive, kem.ParameterSetIdentifier, kem.Oid));
        Assert.Equal((192, 3), (kem.ClassicalSecurityLevel, kem.NistQuantumSecurityLevel));
        Assert.Equal(["keygen", "encapsulate", "decapsulate"], kem.CryptoFunctions);
        Assert.Equal(curve, model.Component("crypto/algorithm/x25519").Curve);
        Assert.Equal("pkcs1v15", model.Component("crypto/algorithm/rsa-2048").Padding);
        Assert.Equal("gcm", model.Component("crypto/algorithm/aes-256-gcm").Mode);

        var tls = model.Component("crypto/protocol/tls-1.3");
        Assert.Equal(("protocol", "tls", "1.3"), (tls.CryptoAssetType, tls.ProtocolType, tls.ProtocolVersion));
        Assert.Equal(["TLS_AES_256_GCM_SHA384", "TLS_AES_128_GCM_SHA256"], tls.CipherSuites);

        var certificate = model.Component("crypto/certificate/payroll");
        Assert.Equal(("CN=payroll.example.test", "CN=Example Test Issuing CA"), (certificate.CertificateSubject, certificate.CertificateIssuer));
        Assert.Equal((new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero)),
            (certificate.CertificateNotBefore, certificate.CertificateNotAfter));
        Assert.Equal(("crypto/algorithm/rsa-2048", "crypto/material/payroll-public"), (certificate.SignatureAlgorithmRef, certificate.SubjectPublicKeyRef));

        var key = model.Component("crypto/material/payroll-public");
        Assert.Equal(("public-key", "payroll-subject-2026", 2048), (key.RelatedMaterialType, key.RelatedMaterialId, key.RelatedMaterialSize));
    }

    [Theory]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task The_list_of_a_scanner_of_images_is_read_in_full(string spec)
    {
        var rows = await Read.Bom($"image-scan-{spec}.cdx.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        // The value of the public key and what stood beside a place are nowhere in what is kept.
        Assert.DoesNotContain("PLANTED", Read.Everything(rows));
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes("PLANTED"))[..6], Read.Everything(rows));

        var model = Read.Model(rows);
        Assert.Equal((14, 5), (model.Components.Count, model.Dependencies.Count));
        Assert.Empty(model.Document.UnresolvedReferences);
        Assert.Null(model.Document.RootName);
        Assert.Contains("rootComponent: not stated by the document", model.Document.Uncertainty);
        BomComponentRecord Of(string? bomRef) => model.Component(bomRef!);

        var certificate = model.Components.Single(c => c.Name.StartsWith("CN=shop.", StringComparison.Ordinal));
        Assert.Equal(("RSA-PKCS1-1.5-SHA-256-2048", "public-key"), (Of(certificate.SignatureAlgorithmRef).Name, Of(certificate.SubjectPublicKeyRef).RelatedMaterialType));
        Assert.Equal(("algorithm", "RSA-2048", "pke"), (Of(Of(certificate.SubjectPublicKeyRef).RelatedMaterialAlgorithmRef).CryptoAssetType, Of(Of(certificate.SubjectPublicKeyRef).RelatedMaterialAlgorithmRef).Name, Of(Of(certificate.SubjectPublicKeyRef).RelatedMaterialAlgorithmRef).Primitive));
        Assert.Equal(("etc/ssl/certs/shop.crt", 2), (certificate.FirstPlace, certificate.Places));
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), certificate.CertificateNotAfter);
        Assert.Contains("cryptoProperties.relatedCryptoMaterialProperties.value: not retained (the value of a public-key is not needed)", Of(certificate.SubjectPublicKeyRef).Uncertainty);

        var code = model.Components.Single(c => c.Name.StartsWith("ECDSA", StringComparison.Ordinal));
        Assert.EndsWith("/ReceiptSigner.java:41", code.FirstPlace);
        Assert.Equal((3, "secp256r1"), (code.Places, code.Curve));
        Assert.Equal(("tls", "1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256"), model.Components.Where(c => c.CryptoAssetType == "protocol").Select(c => (c.ProtocolType!, c.ProtocolVersion!, Assert.Single(c.CipherSuites))).Single());
        // It goes out again in either version, and the import of that is the same.
        foreach (var target in new[] { "1.6", "1.7" })
        {
            var again = await Read.Model(CycloneDxExporter.Export(model, new(target, "seed", DateTimeOffset.UnixEpoch)).Json);
            Assert.Equal(model.Components.Select(c => (c.BomRef, c.Name, c.FirstPlace, c.Places)).Order(), again.Components.Select(c => (c.BomRef, c.Name, c.FirstPlace, c.Places)).Order());
            if (target == spec) Assert.True(BomComparer.Compare(model, again).IsEquivalent);
        }
    }

    [Theory]
    [InlineData("private-key", "QUJD", true)]
    [InlineData("secret-key", "QUJD", true)]
    [InlineData("unknown", "QUJD", true)]
    [InlineData("public-key", "-----BEGIN PRIVATE KEY-----", true)]
    [InlineData("public-key", "QUJD", false)]
    public async Task Only_the_value_of_a_public_key_is_left_out_and_any_other_refused(string type, string value, bool refused)
    {
        var rows = await Read.Bom(Read.Small($$$$"""[{"type":"cryptographic-asset","bom-ref":"k","name":"k","cryptoProperties":{"assetType":"related-crypto-material","relatedCryptoMaterialProperties":{"type":"{{{{type}}}}","value":"{{{{value}}}}"}}}]"""));
        Assert.Equal(refused ? ErrorCodes.ProhibitedContent : null, rows[2].Rejection?.Code);
        Assert.DoesNotContain(value, Read.Everything(rows));
    }

    [Fact]
    public async Task Of_the_places_an_odd_one_is_left_out_and_a_very_long_list_is_cut()
    {
        var places = string.Join(",", Enumerable.Range(1, 700).Select(i => $$"""{"location":"src/a{{i}}.c","line":{{i}}}"""));
        var model = Read.Model(await Read.Bom(Read.Small($$$$"""[{"type":"library","bom-ref":"a","name":"a","evidence":{"occurrences":[{"location":"password=PLANTED"},{"location":"{{{{new string('x', 401)}}}}"},{{{{places}}}}]}}]""")));
        var component = model.Component("a");
        Assert.Equal(("src/a1.c:1", 500), (component.FirstPlace, component.Places));
        Assert.Equal(["evidence.occurrences: not retained (looks like a secret)", "evidence.occurrences: not retained (not a usable place)", "evidence.occurrences: not retained (only the first 500 are kept, 200 occurrences)"], component.Uncertainty);
    }

    [Theory]
    [InlineData("malformed/duplicate-bom-ref.cdx.json", ErrorCodes.MalformedDocument)]
    [InlineData("malformed/unsupported-spec-1.4.cdx.json", ErrorCodes.UnsupportedSchema)]
    [InlineData("malformed/unsupported-spec-2.0.cdx.json", ErrorCodes.UnsupportedSchema)]
    [InlineData("malformed/wrong-bom-format.cdx.json", ErrorCodes.UnsupportedSchema)]
    [InlineData("malformed/schema-invalid.cdx.json", ErrorCodes.MalformedDocument)]
    [InlineData("malformed/excessive-nesting.cdx.json", ErrorCodes.LimitExceeded)]
    [InlineData("malformed/interrupted-truncated.cdx.json", ErrorCodes.InterruptedTransfer)]
    public async Task Bad_documents_are_refused_as_a_whole(string fixture, string code) =>
        Assert.Equal(code, (await Read.Refused(() => Read.Bom(fixture))).Code);

    [Theory]
    [InlineData("", ErrorCodes.InterruptedTransfer)]
    [InlineData("[]", ErrorCodes.MalformedDocument)]
    [InlineData("{}", ErrorCodes.UnsupportedSchema)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":1.6}", ErrorCodes.UnsupportedSchema)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\"} {}", ErrorCodes.MalformedDocument)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"version\":1,\"version\":2}", ErrorCodes.MalformedDocument)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"version\":99999999999}", ErrorCodes.InvalidValue)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"components\":[{\"type\":\"library\",\"name\":\"\\ud800\"}]}", ErrorCodes.MalformedDocument)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"components\":[7]}", ErrorCodes.MalformedDocument)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"metadata\":[],\"dependencies\":{}}", ErrorCodes.MalformedDocument)]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"dependencies\":[{\"ref\":\"a\"},{\"ref\":\"a\",\"dependsOn\":[\"b\"]}]}", ErrorCodes.MalformedDocument)]
    public async Task Odd_documents_are_refused_with_a_stable_code(string json, string code) =>
        Assert.Equal(code, (await Read.Refused(() => Read.Bom(Encoding.UTF8.GetBytes(json)))).Code);

    [Fact]
    public async Task Limits_refuse_oversize_documents()
    {
        const string fixture = "malformed/oversize.cdx.json";
        Assert.Equal(202, (await Read.Bom(fixture)).Count);
        Assert.Equal(202, (await Read.Bom(fixture, AdapterLimits.Default with { MaxRecords = 202 })).Count);
        foreach (var limits in new[] { AdapterLimits.Default with { MaxBytes = 10_000 }, AdapterLimits.Default with { MaxRecords = 201 }, AdapterLimits.Default with { MaxJsonDepth = 3 } })
            Assert.Equal(ErrorCodes.LimitExceeded, (await Read.Refused(() => Read.Bom(fixture, limits))).Code);
    }

    [Fact]
    public async Task Component_nesting_has_its_own_limit()
    {
        static JsonObject Nested(int depth)
        {
            var component = new JsonObject { ["type"] = "library", ["name"] = "leaf" };
            for (var i = 1; i < depth; i++) component = new JsonObject { ["type"] = "library", ["name"] = "n" + i, ["components"] = new JsonArray(component) };
            return Read.Small($"[{component.ToJsonString()}]");
        }
        var deep = AdapterLimits.Default with { MaxJsonDepth = 200 };
        Assert.Equal(18, (await Read.Bom(Nested(CycloneDxAdapter.MaxComponentDepth), deep)).Count);
        Assert.Equal(ErrorCodes.LimitExceeded, (await Read.Refused(() => Read.Bom(Nested(CycloneDxAdapter.MaxComponentDepth + 1), deep))).Code);
    }

    [Theory]
    [InlineData("name", 401)]
    [InlineData("bom-ref", 321)]
    [InlineData("purl", 1001)]
    [InlineData("publisher", 4097)]
    public async Task Overlong_text_rejects_only_its_component(string field, int length)
    {
        var document = Read.Small("""[{"type":"library","bom-ref":"a","name":"a"},{"type":"library","bom-ref":"b","name":"b"}]""");
        document["components"]![0]![field] = string.Concat(Enumerable.Repeat("ab.", length))[..length];
        var rows = await Read.Bom(document);
        Assert.Equal((ErrorCodes.LimitExceeded, field, "$.components[0]"), (rows[2].Rejection!.Code, rows[2].Rejection!.Field, rows[2].RowLocator));
        Assert.Equal("b", Assert.IsType<BomComponentRecord>(rows[3].Record).BomRef);
    }

    [Fact]
    public async Task Dependency_cycles_import_and_are_noted()
    {
        var model = await Read.Model("malformed/dependency-cycle.cdx.json");
        Assert.Equal((4, 4), (model.Components.Count, model.Dependencies.Count));
        Assert.Contains("dependencies: the dependency graph contains a cycle", model.Document.Uncertainty);
        Assert.Equal(["dependsOn: the component lists itself"], model.Dependencies.Single(d => d.Ref == "c").Uncertainty);
        Assert.DoesNotContain((await Read.Model("payroll-client-1.6.cdx.json")).Document.Uncertainty, u => u.Contains("cycle"));
    }

    [Fact]
    public async Task A_very_long_dependency_chain_does_not_exhaust_the_stack()
    {
        var entries = Enumerable.Range(0, 50_000).Select(i => $$"""{"ref":"n{{i}}","dependsOn":["n{{i + 1}}"]}""");
        var rows = await Read.Bom(Read.Small("[]", dependencies: $"[{string.Join(",", entries)}]"));
        Assert.Equal(50_002, rows.Count);
        Assert.DoesNotContain(((BomDocumentRecord)rows[0].Record!).Uncertainty, u => u.Contains("cycle"));
    }

    [Fact]
    public async Task Planted_secrets_never_leave_the_adapter()
    {
        var rows = await Read.Bom("malformed/embedded-secret.cdx.json");
        Assert.DoesNotContain("PLANTED", Read.Everything(rows));

        Assert.Equal(
            [
                ("$.components[0]", ErrorCodes.ProhibitedContent, "cryptoProperties.relatedCryptoMaterialProperties.value"),
                ("$.components[1]", ErrorCodes.ProhibitedContent, "properties[].value"),
                ("$.components[2]", ErrorCodes.ProhibitedContent, "purl"),
                ("$.components[3]", ErrorCodes.ProhibitedContent, "bom-ref"),
                ("$.dependencies[1]", ErrorCodes.ProhibitedContent, "ref"),
            ],
            rows.Where(r => r.Rejection is not null).Select(r => (r.RowLocator, r.Rejection!.Code, r.Rejection.Field)));

        var model = Read.Model(rows);
        Assert.True(model.Document.HadSignature);
        Assert.Equal((8, 2), (model.Document.ComponentCount, model.Document.DependencyCount));
        Assert.Equal(["secret-material"], model.Document.UnresolvedReferences);
        Assert.Contains("annotations: not retained (outside the field allowlist)", model.Document.Uncertainty);

        var orphan = model.Component("child-of-rejected");
        Assert.Null(orphan.ParentBomRef);
        Assert.Equal(["parentBomRef: the parent component was rejected"], orphan.Uncertainty);

        var kept = model.Component("dropped-fields");
        Assert.Equal(["cove:kept"], kept.SafeProperties.Keys);
        Assert.Equal("""{"type":"library","bom-ref":"dropped-fields","name":"dropped-fields","version":"1.0.0","licenses":[{"license":{"name":"Example Licence"}}],"properties":[{"name":"cove:kept","value":"yes"}]}""",
            kept.PermittedJson);
        Assert.Contains("properties: not retained (outside the extension property allowlist, 2 occurrences)", kept.Uncertainty);
        Assert.Contains("signature: not retained (outside the field allowlist)", kept.Uncertainty);

        var material = model.Component("kept-material");
        Assert.Equal(("secret-key", "k2", 256), (material.RelatedMaterialType, material.RelatedMaterialId, material.RelatedMaterialSize));
        Assert.Equal("""{"assetType":"related-crypto-material","relatedCryptoMaterialProperties":{"type":"secret-key","id":"k2","size":256}}""",
            JsonNode.Parse(material.PermittedJson!)!["cryptoProperties"]!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"PLANTED"}""")]
    [InlineData("""{"bomFormat":"PLANTED","specVersion":"1.6"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","PLANTED":"PLANTED"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"PLANTED","name":"PLANTED"}]}""")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","PLANTED":1,"PLANTED":2}""")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"a","bom-ref":"PLANTED"},{"type":"library","name":"b","bom-ref":"PLANTED"}]}""")]
    public async Task Refusals_never_repeat_document_content(string json) =>
        Assert.DoesNotContain("PLANTED", (await Read.Refused(() => Read.Bom(Encoding.UTF8.GetBytes(json)))).ToString());

    [Fact]
    public async Task External_references_stay_inert_text()
    {
        var model = await Read.Model("malformed/external-references.cdx.json");
        var component = model.Component("a");
        var kept = JsonNode.Parse(component.PermittedJson!)!["externalReferences"]!.AsArray().Select(r => r!["url"]!.GetValue<string>());
        Assert.Equal(["https://bom.example.test/a.cdx.json", "urn:cdx:5f1c0e52-6a34-4c1b-9d27-0c0be0a16001/1#crypto/algorithm/x25519"], kept);
        Assert.Contains("externalReferences: not retained (not a plain web address or BOM-Link)", component.Uncertainty);
        Assert.Contains("externalReferences: not retained (outside the field allowlist)", model.Document.Uncertainty);
        Assert.Equal(2, model.Components.Count);
    }

    [Fact]
    public async Task Missing_identity_is_derived_and_recorded()
    {
        var bytes = Repo.Fixture("cyclonedx/malformed/no-identity.cdx.json");
        var model = await Read.Model(bytes);
        var document = model.Document;
        Assert.Equal("sha256:" + Canonical.Sha256Hex(bytes), document.NativeKey);
        Assert.Null(document.SerialNumber);
        Assert.Null(document.CreatedAt);
        Assert.Equal(("digest", document.ContentDigest, 1), (document.RevisionMethod, document.SourceRevision, document.DocumentVersion));
        Assert.Contains("serialNumber: not stated; the file digest identifies the document", document.Uncertainty);

        var unlabeled = model.Component("cove-synthetic:$.components[0]");
        Assert.Contains("bom-ref: not stated; one was assigned from the position in the document", unlabeled.Uncertainty);
        Assert.Equal(unlabeled.BomRef, model.Component("cove-synthetic:$.components[0].components[0]").ParentBomRef);
    }

    [Fact]
    public async Task A_synthetic_ref_never_takes_an_existing_one()
    {
        var model = Read.Model(await Read.Bom(Read.Small("""[{"type":"library","name":"a"},{"type":"library","bom-ref":"cove-synthetic:$.components[0]","name":"b"}]""")));
        Assert.Equal("a", model.Component("cove-synthetic:$.components[0]~").Name);
        Assert.Equal("b", model.Component("cove-synthetic:$.components[0]").Name);
    }

    [Fact]
    public async Task The_same_document_has_the_same_keys_and_digests()
    {
        static IEnumerable<(string, string, string)> Identity(List<AdapterRow> rows) => rows.Select(r => (r.Record!.NativeKey, r.Record.SourceRevision, r.Record.ContentDigest));
        var first = await Read.Bom("payroll-client-1.6.cdx.json");
        Assert.Equal(Identity(first), Identity(await Read.Bom("payroll-client-1.6.cdx.json")));
        Assert.Equal(Identity(first), Identity(await Read.Bom("duplicate.cdx.json")));
    }

    [Fact]
    public async Task A_late_correction_is_a_new_document_version()
    {
        var (first, second) = (await Read.Model("payroll-client-1.6.cdx.json"), await Read.Model("late-correction.cdx.json"));
        Assert.Equal(first.Document.SerialNumber, second.Document.SerialNumber);
        Assert.Equal((Key16, Key16[..^1] + "2", 2L), (first.Document.NativeKey, second.Document.NativeKey, second.Document.RevisionOrder));
        Assert.Empty(first.Components.Select(c => c.NativeKey).Intersect(second.Components.Select(c => c.NativeKey)));
        var difference = Assert.Single(BomComparer.Compare(first, second).Identities);
        Assert.Equal(new BomDifference("pkg:generic/examplejson@2.4.1", "version", "\"2.4.1\"", "\"2.4.2\""), difference);
    }

    [Fact]
    public async Task Resume_and_manifest_checks()
    {
        var bytes = Repo.Fixture("cyclonedx/payroll-client-1.6.cdx.json");
        Assert.Equal([18L, 19L], (await Read.Bom(bytes, resumeAfter: 17)).Select(r => r.Offset));
        Task<List<AdapterRow>> With(string? sha256 = null, int? records = null) =>
            Read.Rows(new CycloneDxAdapter(), new MemoryStream(bytes), sha256: sha256, expectedRecords: records);
        Assert.Equal(20, (await With(Canonical.Sha256Hex(bytes), 20)).Count);
        Assert.Equal(ErrorCodes.InterruptedTransfer, (await Read.Refused(() => With(new string('0', 64)))).Code);
        Assert.Equal(ErrorCodes.InterruptedTransfer, (await Read.Refused(() => With(records: 21))).Code);
    }

    [Fact]
    public async Task Extension_prefixes_can_be_added_by_configuration()
    {
        var document = Read.Small("""[{"type":"library","bom-ref":"a","name":"a","properties":[{"name":"example:tier","value":"gold"},{"name":"example:password","value":"x"},{"name":"other:x","value":"y"}]}]""");
        Assert.Empty(Read.Model(await Read.Bom(document)).Component("a").SafeProperties);
        var added = await Read.Bom(document, options: """{"allowedPropertyPrefixes":["example:"]}""");
        Assert.Equal(new Dictionary<string, string> { ["example:tier"] = "gold" }, Read.Model(added).Component("a").SafeProperties);
        Assert.Equal(ErrorCodes.InvalidValue, (await Read.Refused(() => Read.Bom(document, options: """{"allowedPropertyPrefixes":[""]}"""))).Code);
    }

    [Theory]
    [InlineData("""{"allowedPropertyPrefixes":["example:","a:b:"]}""", 0)]
    [InlineData("""{"allowedPropertyPrefixes":["example"]}""", 1)]
    [InlineData("""{"allowedPropertyPrefixes":"example:"}""", 1)]
    [InlineData("""{"somethingElse":true}""", 1)]
    public void Configuration_is_validated(string config, int issues) =>
        Assert.Equal(issues, new CycloneDxAdapter().ValidateConfig(JsonDocument.Parse(config).RootElement).Count);

    [Theory]
    [InlineData("pkg:maven/org.example/some-library-with-a-long-name@1.2.3?type=jar", false)]
    [InlineData("https://example.test/a/b?c=d", false)]
    [InlineData("password policy library", false)]
    [InlineData("password = x", true)]
    [InlineData("https://user@example.test/", true)]
    [InlineData("-----BEGIN CERTIFICATE-----", true)]
    public void Sensitive_text_is_recognized(string text, bool sensitive) => Assert.Equal(sensitive, SensitiveText.IsSensitive(text));

    [Fact]
    public void Encoded_blobs_are_recognized_but_digests_are_not()
    {
        Assert.False(SensitiveText.IsSensitive("sha512:" + new string('a', 128)));
        Assert.True(SensitiveText.IsSensitive(new string('a', 129)));
        Assert.True(SensitiveText.IsSensitive(string.Concat(Enumerable.Repeat("Xy1+", 30))));
        Assert.True(SensitiveText.IsSensitive("MII" + new string('B', 40)));
    }
}
