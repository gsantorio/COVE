using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.IdentityFiles;

/// <summary>An OpenID configuration (OpenID Connect Discovery 1.0, section 3), or a JSON Web Key Set (RFC 7517).</summary>
internal static class OpenIdFiles
{
    /// <summary>The algorithm lists of the configuration, what each is about and what it is for.</summary>
    public static readonly IReadOnlyList<(string Name, string For, string Use)> Lists =
    [
        ("id_token_signing_alg_values_supported", "idToken", IdentityUse.Signing),
        ("id_token_encryption_alg_values_supported", "idToken", IdentityUse.Encryption),
        ("id_token_encryption_enc_values_supported", "idToken", IdentityUse.ContentEncryption),
        ("userinfo_signing_alg_values_supported", "userInfo", IdentityUse.Signing),
        ("userinfo_encryption_alg_values_supported", "userInfo", IdentityUse.Encryption),
        ("userinfo_encryption_enc_values_supported", "userInfo", IdentityUse.ContentEncryption),
        ("request_object_signing_alg_values_supported", "requestObject", IdentityUse.Signing),
        ("request_object_encryption_alg_values_supported", "requestObject", IdentityUse.Encryption),
        ("request_object_encryption_enc_values_supported", "requestObject", IdentityUse.ContentEncryption),
        ("token_endpoint_auth_signing_alg_values_supported", "clientSignIn", IdentityUse.Signing),
    ];

    /// <summary>
    /// Every parameter IANA registers as private (https://www.iana.org/assignments/jose/web-key-parameters.csv, read on 2026-12-27), and the
    /// names of a client's secret.
    /// </summary>
    private static readonly HashSet<string> KeySecrets = new(["d", "p", "q", "dp", "dq", "qi", "oth", "k", "priv"], StringComparer.Ordinal);
    private static readonly HashSet<string> Secrets = new(["client_secret", "clientSecret", "private_key", "privateKey"], StringComparer.Ordinal);

    public static IdentityDocument Read(string text, string? provider, AdapterLimits limits)
    {
        if (!SafeJson.TryParse(Encoding.UTF8.GetBytes(text), limits.MaxJsonDepth, out var parsed, out var tooDeep))
            throw tooDeep ? new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file is nested too deeply.")
                : new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not valid JSON, or it names a field twice.");
        using (parsed)
        {
            var root = parsed!.RootElement;
            RefuseSecrets(root, false);
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Array)
                return KeySet(keys, provider ?? throw new AdapterDocumentException(ErrorCodes.MissingField, "A key set does not say whose it is. Enter the provider, as its configuration names it (issuer)."));
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("issuer", out var issuer) && issuer.ValueKind == JsonValueKind.String && Lists.Any(l => root.TryGetProperty(l.Name, out _)))
                return Configuration(root, issuer.GetString()!);
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The JSON file is neither an OpenID configuration with an issuer and its algorithms nor a key set with \"keys\".");
        }
    }

    /// <summary>One private part refuses the whole file, wherever it stands.</summary>
    private static void RefuseSecrets(JsonElement node, bool inKeys)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray()) RefuseSecrets(item, inKeys);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;
        var key = inKeys || node.TryGetProperty("kty", out _);
        foreach (var property in node.EnumerateObject())
        {
            if (Secrets.Contains(property.Name) || key && KeySecrets.Contains(property.Name)) throw IdentityFileAdapter.Prohibited();
            RefuseSecrets(property.Value, property.Name == "keys");
        }
    }

    private static IdentityDocument Configuration(JsonElement root, string issuer)
    {
        var items = new List<IdentityItem>();
        foreach (var (name, about, use) in Lists)
        {
            if (!root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            items.AddRange(list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => Word(v.GetString())).OfType<string>().Select(v => new IdentityItem(IdentityKind.Algorithm, use, about, v)));
        }
        return new(IdentityOrigin.OpenId, issuer, "$", items, [], ["keys: the configuration names an address for its keys. Save that file too"]);
    }

    private static IdentityDocument KeySet(JsonElement keys, string provider)
    {
        var items = new List<IdentityItem>();
        var certificates = new List<byte[]>();
        foreach (var key in keys.EnumerateArray())
        {
            if (key.ValueKind != JsonValueKind.Object) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "An entry of \"keys\" is not a key.");
            string? Text(string name) => key.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var use = Text("use") switch { "sig" => IdentityUse.Signing, "enc" => IdentityUse.Encryption, _ => IdentityUse.Any };
            var algorithm = Word(Text("alg"));
            var id = IdentityFileAdapter.Name(Text("kid")) is { Length: <= 200 } kid ? kid : null;
            // RFC 7517, section 4.7: plain Base64, the key's own certificate first.
            if (key.TryGetProperty("x5c", out var chain) && chain.ValueKind == JsonValueKind.Array && chain.GetArrayLength() > 0 && chain[0].ValueKind == JsonValueKind.String && SamlMetadata.Base64(chain[0].GetString()!) is { } der)
            {
                certificates.Add(der);
                if (IdentityFileAdapter.OfCertificate(der, use, null, algorithm, id) is { KeyAlgorithm: not null } read) { items.Add(read); continue; }
            }
            var curve = Word(Text("crv"));
            var (type, bits, set) = Text("kty") switch
            {
                "RSA" => ("RSA", Text("n") is { } n && Url(n) is { } modulus ? KeySize.Bits(modulus) : null, null),
                "EC" => ("ECDSA", (int?)null, curve),
                // Ed25519 and Ed448 sign. X25519 and X448 agree on a key. The curve says which.
                "OKP" => (curve, null, null),
                _ => ((string?)null, null, null),
            };
            items.Add(new(IdentityKind.Key, use, null, algorithm, type, bits, set, id));
        }
        return new(IdentityOrigin.KeySet, provider, "$.keys", items, certificates, []);
    }

    private static string? Word(string? text) => text is { Length: > 0 and <= 60 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '+' or '_' or '.') ? text : null;

    private static byte[]? Url(string text)
    {
        try { return Base64Url.DecodeFromChars(text); }
        catch (FormatException) { return null; }
    }
}
