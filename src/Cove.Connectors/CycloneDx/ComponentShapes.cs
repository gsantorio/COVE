using System.Text.Json;
using static Cove.Connectors.CycloneDx.PermittedShape;

namespace Cove.Connectors.CycloneDx;

/// <summary>The component fields COVE keeps, per specification version. See docs/connectors/cyclonedx.md.</summary>
internal static class ComponentShapes
{
    /// <summary>Longest accepted bom-ref. With the document key it must fit COVE's 400-character native key.</summary>
    public const int MaxRef = 320;
    public const int MaxName = 400;
    public const int MaxPurl = 1000;
    /// <summary>Of an algorithm that stands in thousands of files, the first places are enough.</summary>
    public const int MaxPlaces = 500;

    /// <summary>Reference types kept as inert text. COVE never opens them.</summary>
    public static readonly IReadOnlyList<string> ReferenceTypes =
    [
        "advisories", "attestation", "bom", "certification-report", "distribution", "documentation", "exploitability-statement",
        "issue-tracker", "license", "release-notes", "source-distribution", "support", "vcs", "vulnerability-assertion", "website",
    ];

    private static readonly PermittedShape Reference = Text(MaxRef);
    private static readonly PermittedShape References = List(Reference);
    private static readonly PermittedShape Named = Object(("name", Text(MaxName)));
    private static readonly PermittedShape Hash = Object(("alg", Value), ("content", Value));
    private static readonly PermittedShape RelatedAssets = List(Object(("type", Value), ("ref", Reference)));

    public static readonly PermittedShape V16 = Build(false);
    public static readonly PermittedShape V17 = Build(true);

    public static PermittedShape For(string version) => version == CycloneDxSchemas.V17 ? V17 : V16;

    private static PermittedShape Build(bool v17)
    {
        (string, PermittedShape)[] Only17(params (string, PermittedShape)[] fields) => v17 ? fields : [];
        PermittedShape Transform(params string[] details) =>
            v17 ? List(ValueOr([.. details.Select(d => (d, Value)), ("algorithm", Reference)])) : References;

        var algorithm = Object([("primitive", Value), .. Only17(("algorithmFamily", Value)), ("parameterSetIdentifier", Text(MaxName)),
            ("curve", Value), .. Only17(("ellipticCurve", Value)), ("executionEnvironment", Value), ("implementationPlatform", Value),
            ("certificationLevel", List(Value)), ("mode", Value), ("padding", Value), ("cryptoFunctions", List(Value)),
            ("classicalSecurityLevel", Value), ("nistQuantumSecurityLevel", Value)]);
        var certificate = Object([.. Only17(("serialNumber", Value)), ("subjectName", Value), ("issuerName", Value), ("notValidBefore", Value),
            ("notValidAfter", Value), ("signatureAlgorithmRef", Reference), ("subjectPublicKeyRef", Reference), ("certificateFormat", Value),
            ("certificateExtension", Value),
            .. Only17(("certificateFileExtension", Value), ("fingerprint", Hash), ("certificateState", List(Object(("state", Value), ("name", Value)))),
                ("creationDate", Value), ("activationDate", Value), ("deactivationDate", Value), ("revocationDate", Value),
                ("destructionDate", Value), ("relatedCryptographicAssets", RelatedAssets))]);
        var protocol = Object([("type", Value), ("version", Value),
            ("cipherSuites", List(Object([("name", Value), ("algorithms", References), ("identifiers", List(Value)),
                .. Only17(("tlsGroups", List(Value)), ("tlsSignatureSchemes", List(Value)))]))),
            ("ikev2TransformTypes", Object(("encr", Transform("name", "keyLength")), ("prf", Transform("name")), ("integ", Transform("name")),
                ("ke", Transform("group")), ("esn", Value), ("auth", Transform("name")))),
            ("cryptoRefArray", References), .. Only17(("relatedCryptographicAssets", RelatedAssets))]);

        return Object([("type", Value), ("mime-type", Value), ("bom-ref", Reference), ("supplier", Named), ("manufacturer", Named),
            ("publisher", Value), ("group", Text(MaxName)), ("name", Text(MaxName)), ("version", Text(MaxName)),
            .. Only17(("versionRange", Value), ("isExternal", Value)), ("scope", Value), ("hashes", List(Hash)),
            ("licenses", List(Object(("license", Object(("id", Value), ("name", Value), ("acknowledgement", Value))),
                ("expression", Value), ("acknowledgement", Value)))),
            ("cpe", Value), ("purl", Text(MaxPurl)), ("omniborId", List(Value)), ("swhid", List(Value)),
            ("swid", Object(("tagId", Value), ("name", Value), ("version", Value), ("tagVersion", Value), ("patch", Value))),
            ("externalReferences", List(Object(("url", Value), ("type", Value), ("hashes", List(Hash))), RefuseReference)),
            ("components", Elsewhere),
            ("cryptoProperties", Object(("assetType", Value), ("algorithmProperties", algorithm), ("certificateProperties", certificate),
                ("relatedCryptoMaterialProperties", Object([("type", Value), ("id", Value), ("size", Value), ("algorithmRef", Reference),
                    .. Only17(("relatedCryptographicAssets", RelatedAssets)), ("value", ProhibitedUnless("type", "public-key"))])),
                ("protocolProperties", protocol), ("oid", Value))),
            ("properties", List(Object(("name", Value), ("value", Value)), RefuseProperty)), ("tags", List(Value)),
            ("evidence", Object(("occurrences", List(Object(("location", Place), ("line", Value)), RefusePlace, MaxPlaces))))]);
    }

    private static string? RefuseProperty(JsonElement item, CopyContext context)
    {
        var name = item.GetProperty("name").GetString()!;
        // On export the import policy has been applied already, but a secret is refused at every step.
        var allowed = context.Properties?.Allows(name) ?? !SensitiveText.NamesSecret(name);
        return allowed ? null : "outside the extension property allowlist";
    }

    /// <summary>A place is left out by itself: one odd path is no reason to lose the asset.</summary>
    private static string? RefusePlace(JsonElement item, CopyContext context)
    {
        var location = item.GetProperty("location").GetString()!;
        return location.Length is 0 or > MaxName || location.Any(char.IsControl) ? "not a usable place" : SensitiveText.IsSensitivePlace(location) ? "looks like a secret" : null;
    }

    /// <summary>Keeps plain http(s) addresses and BOM-Links. User information and queries can carry credentials.</summary>
    private static string? RefuseReference(JsonElement item, CopyContext context)
    {
        if (!ReferenceTypes.Contains(item.GetProperty("type").GetString(), StringComparer.Ordinal)) return "outside the reference type allowlist";
        var url = item.GetProperty("url").GetString()!;
        if (url.StartsWith("urn:cdx:", StringComparison.Ordinal)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !url.Contains('@') && !url.Contains('?')
            ? null : "not a plain web address or BOM-Link";
    }
}
