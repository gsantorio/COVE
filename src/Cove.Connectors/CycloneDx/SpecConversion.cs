using System.Text.Json.Nodes;

namespace Cove.Connectors.CycloneDx;

/// <summary>
/// Adjusts one sanitized component to another specification version. Fields the target lacks are left to
/// <see cref="ComponentShapes"/>, which reports them; this class handles values that need a different form.
/// </summary>
internal static class SpecConversion
{
    private static readonly string[] Protocols16 = ["tls", "ssh", "ipsec", "ike", "sstp", "wpa", "other", "unknown"];
    private static readonly string[] HashesOnly17 = ["BLAKE3", "Streebog-256", "Streebog-512"];

    public static void Apply(JsonObject component, string source, string target, Action<string, bool, string> note)
    {
        if (source == target) return;
        if (target == CycloneDxSchemas.V17) Upgrade(component, note);
        else Downgrade(component, note);
    }

    /// <summary>1.7 accepts everything COVE keeps from 1.6. Fields it deprecates are kept, because the replacement may mean something else.</summary>
    private static void Upgrade(JsonObject component, Action<string, bool, string> note)
    {
        void Deprecated(JsonObject? holder, string path, string field)
        {
            if (holder?[field] is not null) note(ExportCodes.DeprecatedInTarget, false, $"{path}.{field}: deprecated in CycloneDX 1.7 and kept unchanged");
        }

        var crypto = component["cryptoProperties"] as JsonObject;
        Deprecated(crypto?["algorithmProperties"] as JsonObject, "cryptoProperties.algorithmProperties", "curve");
        foreach (var field in new[] { "signatureAlgorithmRef", "subjectPublicKeyRef", "certificateExtension" })
            Deprecated(crypto?["certificateProperties"] as JsonObject, "cryptoProperties.certificateProperties", field);
        Deprecated(crypto?["relatedCryptoMaterialProperties"] as JsonObject, "cryptoProperties.relatedCryptoMaterialProperties", "algorithmRef");
        var protocol = crypto?["protocolProperties"] as JsonObject;
        Deprecated(protocol, "cryptoProperties.protocolProperties", "cryptoRefArray");
        foreach (var field in new[] { "encr", "prf", "integ", "ke", "auth" })
            Deprecated(protocol?["ikev2TransformTypes"] as JsonObject, "cryptoProperties.protocolProperties.ikev2TransformTypes", field);
    }

    private static void Downgrade(JsonObject component, Action<string, bool, string> note)
    {
        Hashes(component, "hashes", note);
        foreach (var reference in ComponentFields.Items(component, "externalReferences")) Hashes(reference, "externalReferences[].hashes", note);
        Licenses(component, note);
        if (component["cryptoProperties"] is not JsonObject crypto) return;

        if (crypto["algorithmProperties"] is JsonObject algorithm)
        {
            if (ComponentFields.Text(algorithm, "primitive") == "key-wrap")
                Replace(algorithm, "primitive", "other", "cryptoProperties.algorithmProperties.primitive: 'key-wrap' does not exist in 1.6 and became 'other'", note);
            if (algorithm["curve"] is null && ComponentFields.Text(algorithm, "ellipticCurve") is { } curve)
                Replace(algorithm, "curve", curve, "cryptoProperties.algorithmProperties.ellipticCurve: moved to the free-text field 'curve'", note, "ellipticCurve");
        }
        if (crypto["certificateProperties"] is JsonObject certificate && certificate["certificateExtension"] is null &&
            ComponentFields.Text(certificate, "certificateFileExtension") is { } extension)
            Replace(certificate, "certificateExtension", extension, "cryptoProperties.certificateProperties.certificateFileExtension: moved to 'certificateExtension'", note, "certificateFileExtension");
        if (crypto["protocolProperties"] is not JsonObject protocol) return;
        if (ComponentFields.Text(protocol, "type") is { } type && !Protocols16.Contains(type))
            Replace(protocol, "type", "other", $"cryptoProperties.protocolProperties.type: '{type}' does not exist in 1.6 and became 'other'", note);
        if (protocol["ikev2TransformTypes"] is not JsonObject transforms) return;
        foreach (var name in transforms.Where(t => t.Value is JsonArray list && list.Any(i => i is JsonObject)).Select(t => t.Key).ToList())
        {
            var refs = transforms[name]!.AsArray().Select(i => i is JsonObject o ? ComponentFields.Text(o, "algorithm") : i!.GetValue<string>()).OfType<string>();
            transforms[name] = new JsonArray([.. refs.Select(r => (JsonNode)r)]);
            note(ExportCodes.FieldNotInTarget, true, $"cryptoProperties.protocolProperties.ikev2TransformTypes.{name}: 1.6 keeps only the algorithm references");
        }
    }

    private static void Replace(JsonObject holder, string field, string value, string detail, Action<string, bool, string> note, string? remove = null)
    {
        if (remove is not null) holder.Remove(remove);
        holder[field] = value;
        note(ExportCodes.ValueChanged, false, detail);
    }

    private static void Hashes(JsonObject holder, string path, Action<string, bool, string> note)
    {
        if (holder["hashes"] is not JsonArray hashes) return;
        foreach (var hash in hashes.OfType<JsonObject>().Where(h => HashesOnly17.Contains(ComponentFields.Text(h, "alg"))).ToList())
        {
            hashes.Remove(hash);
            note(ExportCodes.FieldNotInTarget, true, $"{path}: algorithm '{ComponentFields.Text(hash, "alg")}' does not exist in 1.6");
        }
    }

    private static void Licenses(JsonObject component, Action<string, bool, string> note)
    {
        if (component["licenses"] is not JsonArray licenses) return;
        var known = CycloneDxSchemas.For(CycloneDxSchemas.V16).SpdxIds;
        foreach (var license in licenses.OfType<JsonObject>().Select(l => l["license"]).OfType<JsonObject>())
            if (ComponentFields.Text(license, "id") is { } id && !known.Contains(id))
                Replace(license, "name", id, $"licenses: SPDX identifier '{id}' is not in the 1.6 list and became a license name", note, "id");
        // 1.6 allows a list of licenses or one single expression, never both.
        var expressions = licenses.OfType<JsonObject>().Where(l => l["expression"] is not null).ToList();
        if (expressions.Count == 0 || licenses.Count == 1) return;
        foreach (var expression in expressions) licenses.Remove(expression);
        if (licenses.Count == 0) licenses.Add(expressions[0]);
        note(ExportCodes.FieldNotInTarget, true, "licenses: 1.6 cannot combine a license expression with other licenses");
    }
}
