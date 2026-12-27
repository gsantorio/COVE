using System.Globalization;
using System.Text.Json.Nodes;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;

namespace Cove.Connectors.CycloneDx;

/// <summary>Reads the typed record fields from a component that has already been sanitized.</summary>
internal static class ComponentFields
{
    public static BomComponentRecord Read(JsonObject component, BomComponentRecord record, List<string> notes)
    {
        var crypto = component["cryptoProperties"] as JsonObject;
        var algorithm = crypto?["algorithmProperties"] as JsonObject;
        var certificate = crypto?["certificateProperties"] as JsonObject;
        var protocol = crypto?["protocolProperties"] as JsonObject;
        var material = crypto?["relatedCryptoMaterialProperties"] as JsonObject;

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var hash in Items(component, "hashes"))
            if (!hashes.TryAdd(Text(hash, "alg")!, Text(hash, "content")!)) notes.Add("hashes: an algorithm is listed twice; the first digest is used");
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in Items(component, "properties"))
            if (!properties.TryAdd(Text(property, "name")!, Text(property, "value") ?? "")) notes.Add("properties: a name is repeated; the first value is used and the permitted JSON keeps all of them");

        var places = Items(component["evidence"] as JsonObject, "occurrences").ToList();
        return record with
        {
            Version = Text(component, "version"),
            Group = Text(component, "group"),
            Purl = Text(component, "purl"),
            Cpe = Text(component, "cpe"),
            Hashes = hashes,
            CryptoAssetType = Text(crypto, "assetType"),
            Oid = Text(crypto, "oid"),
            Primitive = Text(algorithm, "primitive"),
            ParameterSetIdentifier = Text(algorithm, "parameterSetIdentifier"),
            Curve = Text(algorithm, "curve") ?? Text(algorithm, "ellipticCurve"),
            Mode = Text(algorithm, "mode"),
            Padding = Text(algorithm, "padding"),
            CryptoFunctions = Texts(algorithm, "cryptoFunctions"),
            ClassicalSecurityLevel = Whole(algorithm, "classicalSecurityLevel", notes),
            NistQuantumSecurityLevel = Whole(algorithm, "nistQuantumSecurityLevel", notes),
            ProtocolType = Text(protocol, "type"),
            ProtocolVersion = Text(protocol, "version"),
            CipherSuites = [.. Items(protocol, "cipherSuites").Select(s => Text(s, "name") ?? string.Join(",", Texts(s, "identifiers"))).Where(s => s.Length > 0)],
            CertificateSubject = Text(certificate, "subjectName"),
            CertificateIssuer = Text(certificate, "issuerName"),
            CertificateNotBefore = Time(certificate, "notValidBefore", notes),
            CertificateNotAfter = Time(certificate, "notValidAfter", notes),
            SignatureAlgorithmRef = Text(certificate, "signatureAlgorithmRef") ?? Related(certificate, "algorithm"),
            SubjectPublicKeyRef = Text(certificate, "subjectPublicKeyRef") ?? Related(certificate, "publicKey"),
            RelatedMaterialType = Text(material, "type"),
            RelatedMaterialId = Text(material, "id"),
            RelatedMaterialSize = Whole(material, "size", notes),
            RelatedMaterialAlgorithmRef = Text(material, "algorithmRef") ?? Related(material, "algorithm"),
            FirstPlace = places.Count == 0 ? null : Text(places[0], "location") + (places[0]["line"]?.ToJsonString() is { } line and not "0" ? ":" + line : ""),
            Places = places.Count,
            SafeProperties = properties,
        };
    }

    /// <summary>
    /// CycloneDX 1.7 replaced the single references by one list that says what each entry is. With two of a kind, which one is meant is not known.
    /// </summary>
    private static string? Related(JsonObject? node, string type) =>
        Items(node, "relatedCryptographicAssets").Where(a => string.Equals(Text(a, "type")?.Replace("-", ""), type, StringComparison.OrdinalIgnoreCase)).Select(a => Text(a, "ref")).OfType<string>().Distinct().Take(2).ToList() is [var only] ? only : null;

    /// <summary>
    /// The kept fields that count for the digest: those of release 0.6.0. A bill keeps its version number until it changes, so a digest that covered
    /// a field kept later would turn a bill that is sent again unchanged into a conflict. A field that is kept from now on is taken out here too.
    /// Changes <paramref name="permitted"/>.
    /// </summary>
    public static JsonObject InDigest(JsonObject permitted)
    {
        permitted.Remove("evidence");
        if (permitted["cryptoProperties"] is JsonObject crypto && crypto["relatedCryptoMaterialProperties"] is JsonObject material)
        {
            material.Remove("algorithmRef");
            material.Remove("relatedCryptographicAssets");
            if (material.Count == 0) crypto.Remove("relatedCryptoMaterialProperties");
        }
        return permitted;
    }

    /// <summary>Every bom-ref that the cryptographic properties point to, in document order.</summary>
    public static IEnumerable<string> CryptoRefs(JsonObject component) =>
        component["cryptoProperties"] is JsonObject crypto ? Refs(crypto, "") : [];

    private static IEnumerable<string> Refs(JsonNode? node, string name) => node switch
    {
        JsonObject o => o.SelectMany(p => Refs(p.Value, p.Key is "algorithms" or "cryptoRefArray" || name == "ikev2TransformTypes" ? "ref" : p.Key)),
        // Items of a reference list are plain refs or, in 1.7 IKEv2 transforms, objects with an algorithm ref.
        JsonArray a => a.SelectMany(item => Refs(item, name)),
        JsonValue v when name is "ref" or "algorithm" or "signatureAlgorithmRef" or "subjectPublicKeyRef" or "algorithmRef" && v.TryGetValue<string>(out var text) => [text],
        _ => [],
    };

    public static string? Text(JsonObject? node, string name) =>
        node?[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    public static IEnumerable<JsonObject> Items(JsonObject? node, string name) => (node?[name] as JsonArray)?.OfType<JsonObject>() ?? [];

    private static IReadOnlyList<string> Texts(JsonObject? node, string name) =>
        [.. (node?[name] as JsonArray)?.Select(i => i!.GetValue<string>()) ?? []];

    private static int? Whole(JsonObject? node, string name, List<string> notes)
    {
        if (node?[name] is not { } value) return null;
        if (int.TryParse(value.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return number;
        notes.Add($"{name}: the stated number is out of range");
        return null;
    }

    private static DateTimeOffset? Time(JsonObject? node, string name, List<string> notes)
    {
        if (Text(node, name) is not { } text) return null;
        if (SourceTime.TryParseIso(text, out var utc, out _)) return utc;
        notes.Add($"{name}: the stated time has no usable zone or too many fractional digits");
        return null;
    }
}
