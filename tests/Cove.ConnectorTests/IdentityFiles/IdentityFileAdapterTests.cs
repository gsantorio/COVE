using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.IdentityFiles;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.IdentityFiles;

public sealed class IdentityFileAdapterTests
{
    private const string Saved = "2026-12-01T18:00:00Z";
    private const string Provider = "https://login.example.test";
    // In parts, so that no scanner takes this file for one that holds a key.
    private const string Armour = "-----BEGIN " + "PRIVATE KEY-----";

    private static FileManifest With(string? provider = null, string? system = null, string? saved = Saved) => Adapters.Manifest(
        JsonSerializer.Serialize(new Dictionary<string, string?> { ["savedAt"] = saved, ["provider"] = provider, ["system"] = system }.Where(o => o.Value is not null).ToDictionary()));

    private static Task<List<AdapterRow>> Read(string text, FileManifest? manifest = null, AdapterLimits? limits = null) => new IdentityFileAdapter().ReadText(text, manifest ?? With(), limits);
    private static async Task<AdapterDocumentException> Refused(string text, FileManifest? manifest = null) => await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(text, manifest));
    private static string Fixture(string name) => File.ReadAllText(Repo.Fixture("identity/" + name));
    private static List<EvidenceFactRecord> Facts(List<AdapterRow> rows) => [.. rows.Select(r => r.Record).OfType<EvidenceFactRecord>()];
    private static List<IdentityItem> Items(EvidenceFactRecord fact) => JsonSerializer.Deserialize<List<IdentityItem>>(fact.Attributes["items"], Canonical.Json)!;
    private static List<string> Named(EvidenceFactRecord fact) => [.. Items(fact).Select(i => AlgorithmRegistry.ClassifyIdentity(fact.Attributes["origin"], i)).Select(c => $"{c.Function}: {c.Name}")];

    private static string Saml(string inside, string before = "") =>
        $"""<?xml version="1.0"?>{before}<md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://a.example.test">{inside}</md:EntityDescriptor>""";
    private static string Key(string info) => $"<md:IDPSSODescriptor><md:KeyDescriptor use=\"signing\"><ds:KeyInfo>{info}</ds:KeyInfo></md:KeyDescriptor></md:IDPSSODescriptor>";

    [Fact]
    public async Task Saml_metadata_gives_the_certificates_and_the_algorithms_of_each_provider_and_service()
    {
        var rows = await Read(Fixture("saml-metadata.xml"));
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var certificate = Assert.Single(rows.Select(r => r.Record).OfType<CertificateRecord>());
        Assert.Equal(EvidenceState.Declared, certificate.EvidenceState);
        var facts = Facts(rows);
        Assert.Equal(["https://login.example.test/saml", "https://payroll.example.test/saml"], facts.Select(f => f.Attributes["name"]));
        Assert.All(facts, f => Assert.Equal((FactKinds.IdentitySignatures, EvidenceState.Declared, DateTimeOffset.Parse(Saved, System.Globalization.CultureInfo.InvariantCulture)), (f.FactKind, f.EvidenceState, f.ObservedAt)));
        Assert.Equal(["identitySignature: rsa-sha256", "identitySignature: rsa-sha1", "hash: sha256", "identitySignature: ECDSA P-256"], Named(facts[0]));
        var read = Items(facts[0])[^1];
        Assert.Equal((IdentityKind.Certificate, IdentityUse.Signing, "identityProvider", certificate.Sha256, certificate.NotAfter, certificate.SignatureAlgorithm),
            (read.Kind, read.Use, read.For, read.CertificateSha256, read.NotAfter, read.SignatureAlgorithm));
        Assert.Equal(["identityEncryption: RSA 3072", "dataProtection: aes256-gcm", "identityEncryption: rsa-oaep-mgf1p"], Named(facts[1]));
        // Missing algorithms are said to be missing.
        Assert.Contains(facts[1].Uncertainty, u => u.StartsWith("signingMethod:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_openid_configuration_gives_the_algorithms_for_each_token()
    {
        var fact = Assert.Single(Facts(await Read(Fixture("openid-configuration.json"))));
        Assert.Equal((IdentityOrigin.OpenId, Provider), (fact.Attributes["origin"], fact.Attributes["name"]));
        Assert.Equal(["identitySignature: RS256", "identitySignature: ES256", "identitySignature: ML-DSA-65", "identityEncryption: RSA-OAEP-256", "identityEncryption: ECDH-ES", "dataProtection: A256GCM",
            "identitySignature: HS256", "identitySignature: PS256"], Named(fact));
        Assert.Equal(["idToken", "clientSignIn"], Items(fact).Select(i => i.For).Distinct());
    }

    [Fact]
    public async Task A_key_set_gives_the_kind_the_size_and_the_use_of_each_key()
    {
        var fact = Assert.Single(Facts(await Read(Fixture("jwks.json"), With(Provider))));
        Assert.Equal(["identitySignature: RS256, RSA 2048", "identitySignature: ES256, ECDSA P-256", "identityEncryption: ECDH-ES, X25519", "identitySignature: ML-DSA-65"], Named(fact));
        Assert.Equal(["2026-rsa", "2026-ec", "2026-x", "2026-pq"], Items(fact).Select(i => i.KeyId));
        Assert.Equal(ErrorCodes.MissingField, (await Refused(Fixture("jwks.json"))).Code);
    }

    [Theory]
    [InlineData("d")]
    [InlineData("p")]
    [InlineData("q")]
    [InlineData("dp")]
    [InlineData("dq")]
    [InlineData("qi")]
    [InlineData("oth")]
    [InlineData("k")]
    [InlineData("priv")]
    public async Task One_private_part_refuses_the_whole_key_set(string part)
    {
        const string Value = "planted-value";
        foreach (var file in (string[])[
            $$$"""{"keys":[{"kty":"RSA","n":"gAAA","e":"AQAB"},{"kty":"RSA","{{{part}}}":"{{{Value}}}"}]}""",
            $$$"""{"keys":[{"{{{part}}}":"{{{Value}}}"}]}""",
            $$$"""{"kty":"RSA","{{{part}}}":"{{{Value}}}"}""",
            $$$"""{"issuer":"https://a.example.test","id_token_signing_alg_values_supported":["RS256"],"jwks":{"keys":[{"kty":"RSA","{{{part}}}":"{{{Value}}}"}]}}"""])
        {
            var refused = await Refused(file, With(Provider));
            Assert.Equal(ErrorCodes.ProhibitedContent, refused.Code);
            Assert.DoesNotContain(Value, refused.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"issuer":"https://a.example.test","client_secret":"x","id_token_signing_alg_values_supported":["RS256"]}""")]
    [InlineData("example.test. IN DNSKEY 257 3 13 AAAA\n" + Armour)]
    [InlineData("Private-key-format: v1.3\nAlgorithm: 13 (ECDSAP256SHA256)\n")]
    [InlineData("key \"transfer\" { algorithm hmac-sha256; secret \"eA==\"; };\nexample.test. IN DS 1 13 2 AA")]
    public async Task A_file_with_a_secret_is_refused_whole(string file) => Assert.Equal(ErrorCodes.ProhibitedContent, (await Refused(file)).Code);

    [Fact]
    public async Task A_private_key_in_place_of_a_certificate_is_refused_whole()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var secret = Convert.ToBase64String(key.ExportPkcs8PrivateKey());
        Assert.Equal(ErrorCodes.ProhibitedContent, (await Refused(Saml(Key($"<ds:X509Data><ds:X509Certificate>{secret}</ds:X509Certificate></ds:X509Data>")))).Code);
        Assert.Equal(ErrorCodes.ProhibitedContent, (await Refused(JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", x5c = new[] { secret } } } }), With(Provider))).Code);
    }

    [Fact]
    public async Task Xml_that_expands_entities_is_refused()
    {
        var bomb = "<!DOCTYPE md [<!ENTITY a \"aaaaaaaaaa\">" + string.Concat("bcdefghi".Select(c => $"<!ENTITY {c} \"{string.Concat(Enumerable.Repeat($"&{(char)(c - 1)};", 10))}\">")) + "]>";
        var refused = await Refused(Saml(Key("<ds:KeyName>&i;</ds:KeyName>"), bomb));
        Assert.Equal(ErrorCodes.MalformedDocument, refused.Code);
        Assert.Contains("DOCTYPE", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xml_that_points_outside_the_file_is_refused_and_nothing_is_opened()
    {
        var path = Path.Combine(Path.GetTempPath(), "cove-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "outside-the-file");
        try
        {
            foreach (var before in (string[])[$"<!DOCTYPE md [<!ENTITY x SYSTEM \"file://{path}\">]>", $"<!DOCTYPE md SYSTEM \"file://{path}\">"])
            {
                var refused = await Refused(Saml(Key("<ds:KeyName>&x;</ds:KeyName>"), before));
                Assert.Equal(ErrorCodes.MalformedDocument, refused.Code);
                Assert.DoesNotContain("outside-the-file", refused.Message, StringComparison.Ordinal);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Xml_that_is_too_deep_or_something_else_is_refused()
    {
        Assert.Equal(ErrorCodes.LimitExceeded, (await Refused(Saml(string.Concat(Enumerable.Repeat("<a>", 60)) + string.Concat(Enumerable.Repeat("</a>", 60))))).Code);
        Assert.Equal(ErrorCodes.UnsupportedSchema, (await Refused("<feed/>")).Code);
        Assert.Equal(ErrorCodes.MalformedDocument, (await Refused(Saml("<open>"))).Code);
    }

    [Fact]
    public async Task A_certificate_that_cannot_be_read_stays_visible_as_not_known()
    {
        var rows = await Read(Saml(Key("<ds:X509Data><ds:X509Certificate>AAAA</ds:X509Certificate></ds:X509Data>")));
        Assert.NotNull(rows[0].Rejection);
        var item = Assert.Single(Items(Assert.Single(Facts(rows))));
        Assert.Equal(CryptoClass.Unknown, AlgorithmRegistry.ClassifyIdentity(IdentityOrigin.Saml, item).Algorithm.Classification);
    }

    [Fact]
    public async Task Dns_records_give_the_numbers_the_roles_and_the_digests()
    {
        var fact = Assert.Single(Facts(await Read(Fixture("dnssec.txt"))));
        Assert.Equal((IdentityOrigin.Dnssec, "example.test"), (fact.Attributes["origin"], fact.Attributes["name"]));
        Assert.Equal(["identitySignature: 13 (ECDSAP256SHA256)", "identitySignature: 8 (RSASHA256)", "identitySignature: 13 (ECDSAP256SHA256)", "hash: 2 (SHA-256)", "hash: 1 (SHA-1)"], Named(fact));
        Assert.Equal(["keySigningKey", "zoneSigningKey", "parentRecord"], Items(fact).Select(i => i.For).Distinct());
        Assert.Equal(2048, Items(fact)[1].KeyBits);
    }

    [Fact]
    public async Task The_key_tag_is_the_one_of_the_example_in_rfc_4034()
    {
        // Section 5.4 of the RFC, as printed there: over several lines, with a comment.
        const string Zone = """
            dskey.example.com. 86400 IN DNSKEY 256 3 5 ( AQOeiiR0GOMYkDshWoSKz9Xz
                                                         fwJr1AYtsmx3TGkJaNXVbfi/
                                                         2pHm822aJ5iI9BMzNXxeYCmZ
                                                         DRD99WYwYqUSdjMmmAphXdvx
                                                         egXd/M5+X7OrzKBaMbCVdFLU
                                                         Uh6DhweJBjEVv5f2wwjM9Xzc
                                                         nOf+EPbtG9DMBmADjFDc2w/r
                                                         ljwvFw==
                                                         ) ;  key id = 60485
            """;
        var item = Assert.Single(Items(Assert.Single(Facts(await Read(Zone)))));
        Assert.Equal(("60485", 1024, "zoneSigningKey"), (item.KeyId, item.KeyBits, item.For));
    }

    [Fact]
    public async Task A_zone_file_is_read_with_its_origin_and_its_shortened_names_and_nothing_else_is_kept()
    {
        const string Zone = """
            $ORIGIN Example.Test.
            $TTL 1h
            $INCLUDE other.zone
            @   IN SOA ns admin ( 1 2 3 4 5 )
                IN DNSKEY 385 3 ED25519 AAAA ; withdrawn
            child 300 IN DS 7 18 2 AABB
            hidden-host IN A 192.0.2.7
            note IN TXT "a ; b DNSKEY 1 3 5 (" "c"
            """;
        var rows = await Read(Zone);
        var facts = Facts(rows);
        Assert.Equal(["example.test", "child.example.test"], facts.Select(f => f.Attributes["name"]));
        Assert.Equal(("15", "revokedKey"), (Items(facts[0])[0].Algorithm, Items(facts[0])[0].For));
        Assert.Equal("identitySignature: 18 (MLDSA44)", Named(facts[1])[0]);
        Assert.All(facts, f => Assert.Contains(f.Uncertainty, u => u.StartsWith("include:", StringComparison.Ordinal)));
        Assert.DoesNotContain("hidden-host", JsonSerializer.Serialize(facts), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@ IN DS 7 13 2 AABB", ErrorCodes.MissingField)]
    [InlineData("example.test. IN A 192.0.2.7", ErrorCodes.UnsupportedSchema)]
    [InlineData("257 3 13 AAAA", ErrorCodes.UnsupportedSchema)]
    [InlineData("example.test. IN DNSKEY 257 3 13", ErrorCodes.MalformedDocument)]
    [InlineData("example.test. IN DNSKEY 257 3 13 ( AAAA", ErrorCodes.MalformedDocument)]
    [InlineData("example.test. IN DS 7 NOSUCH 2 AABB", ErrorCodes.MalformedDocument)]
    public async Task Dns_text_that_does_not_answer_is_refused(string text, string code) => Assert.Equal(code, (await Refused(text)).Code);

    [Fact]
    public async Task The_day_it_was_saved_is_needed_and_cannot_lie_ahead()
    {
        var file = Fixture("openid-configuration.json");
        Assert.Equal(ErrorCodes.MissingField, (await Refused(file, With(saved: null))).Code);
        Assert.Equal(ErrorCodes.InvalidValue, (await Refused(file, With(saved: "2099-01-01T00:00:00Z"))).Code);
        Assert.Equal(ErrorCodes.InvalidValue, (await Refused(file, With(saved: "yesterday"))).Code);
        Assert.Equal(ErrorCodes.InvalidValue, (await Refused(file, With(system: "a\u0007b"))).Code);
    }

    [Fact]
    public async Task A_system_that_was_named_is_what_the_file_is_about_and_the_same_content_is_the_same_revision()
    {
        var file = Fixture("openid-configuration.json");
        var tied = Assert.Single(Facts(await Read(file, With(system: "Payroll"))));
        Assert.Equal((FactSubjects.Service, "Payroll"), (tied.SubjectType, tied.SubjectKey));
        var (one, later) = (Assert.Single(Facts(await Read(file))), Assert.Single(Facts(await Read(file, With(saved: "2026-12-02T00:00:00Z")))));
        Assert.Equal(FactSubjects.Identity, one.SubjectType);
        Assert.Equal((one.NativeKey, one.SourceRevision), (later.NativeKey, later.SourceRevision));
        Assert.Equal(one.NativeKey, tied.NativeKey);
        Assert.NotEqual(one.SourceRevision, tied.SourceRevision);
    }

    [Fact]
    public async Task Too_many_entries_are_refused_and_not_cut()
    {
        var file = JsonSerializer.Serialize(new { keys = Enumerable.Range(0, IdentityFileAdapter.MaxItems + 1).Select(i => new { kty = "EC", crv = "P-256", kid = "k" + i }) });
        Assert.Equal(ErrorCodes.LimitExceeded, Assert.Single(await Read(file, With(Provider))).Rejection!.Code);
    }

    [Fact]
    public async Task Text_from_windows_in_utf_16_is_read()
    {
        byte[] file = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Fixture("jwks.json"))];
        Assert.Single(Facts(await new IdentityFileAdapter().ReadAll(new MemoryStream(file), With(Provider))));
    }
}
