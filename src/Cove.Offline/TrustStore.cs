using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cove.Offline;

/// <summary>The trust store cannot be used. Nothing is verified against a store that is partly readable.</summary>
public sealed class TrustStoreException(string message) : Exception(message);

/// <summary>One public key and what it may sign for.</summary>
public sealed record TrustedKey
{
    public required string KeyId { get; init; }
    public required string Algorithm { get; init; }
    /// <summary>SubjectPublicKeyInfo DER, base64.</summary>
    public required byte[] PublicKey { get; init; }
    public required IReadOnlyList<string> OriginSites { get; init; }
    public required IReadOnlyList<PackageDestination> Destinations { get; init; }
    /// <summary>First moment the key is valid.</summary>
    [JsonConverter(typeof(UtcTimestampConverter))]
    public required DateTimeOffset NotBefore { get; init; }
    /// <summary>First moment the key is no longer valid.</summary>
    [JsonConverter(typeof(UtcTimestampConverter))]
    public required DateTimeOffset NotAfter { get; init; }
    public required bool Revoked { get; init; }
    public string? Comment { get; init; }
}

public sealed record TrustStoreDocument
{
    public const string SchemaId = "cove.offline-trust-store/1";
    public required string Schema { get; init; }
    public required IReadOnlyList<TrustedKey> Keys { get; init; }
}

/// <summary>An immutable set of public keys. Load it again to pick up a revocation.</summary>
public sealed class TrustStore
{
    private const long MaxFileBytes = 1 << 20;
    private static readonly string[] KeyFileExtensions = [".pem", ".key", ".pfx", ".p12", ".p8", ".der"];
    private readonly Dictionary<string, TrustedKey> _keys = new(StringComparer.Ordinal);

    public TrustStore(IEnumerable<TrustedKey> keys, SignatureAlgorithms? algorithms = null)
    {
        algorithms ??= SignatureAlgorithms.Default;
        foreach (var key in keys)
        {
            if (key is null || !PackageRules.IsKeyId(key.KeyId)) throw new TrustStoreException("A trust store entry has no valid key ID.");
            var problem = Problem(key, algorithms);
            if (problem is not null) throw new TrustStoreException($"Trust store key '{key.KeyId}' {problem}");
            if (!_keys.TryAdd(key.KeyId, key)) throw new TrustStoreException($"Trust store key '{key.KeyId}' is listed twice.");
        }
    }

    public IReadOnlyCollection<TrustedKey> Keys => _keys.Values;

    public TrustedKey? Find(string keyId) => _keys.GetValueOrDefault(keyId);

    /// <summary>Loads one JSON file, or every <c>*.json</c> file directly inside a directory.</summary>
    public static TrustStore Load(string path, SignatureAlgorithms? algorithms = null)
    {
        string[] files;
        if (Directory.Exists(path))
        {
            var all = Directory.GetFiles(path);
            if (all.Any(f => KeyFileExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
                throw new TrustStoreException("The trust store directory contains a key file. Only JSON entries with public keys belong there; keep private keys elsewhere.");
            files = [.. all.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)];
        }
        else
        {
            files = File.Exists(path) ? [path] : throw new TrustStoreException("The trust store does not exist.");
        }
        return new TrustStore(files.SelectMany(ReadFile).ToList(), algorithms);
    }

    public static string Serialize(IEnumerable<TrustedKey> keys) =>
        JsonSerializer.Serialize(new TrustStoreDocument { Schema = TrustStoreDocument.SchemaId, Keys = [.. keys] }, OfflineJson.Options) + "\n";

    private static IReadOnlyList<TrustedKey> ReadFile(string path)
    {
        var name = Path.GetFileName(path);
        if (new FileInfo(path).Length > MaxFileBytes) throw new TrustStoreException($"Trust store file '{name}' is too large.");
        var bytes = File.ReadAllBytes(path);
        if (Encoding.UTF8.GetString(bytes).Contains("PRIVATE KEY-----", StringComparison.Ordinal))
            throw new TrustStoreException($"Trust store file '{name}' contains a private key. Remove it and treat that key as exposed.");
        try
        {
            var document = JsonSerializer.Deserialize<TrustStoreDocument>(bytes, OfflineJson.Options);
            if (document?.Schema == TrustStoreDocument.SchemaId) return document.Keys;
        }
        catch (JsonException) { }
        throw new TrustStoreException($"Trust store file '{name}' is not a valid {TrustStoreDocument.SchemaId} document.");
    }

    private static string? Problem(TrustedKey key, SignatureAlgorithms algorithms)
    {
        if (algorithms.Find(key.Algorithm) is not { } algorithm) return "uses an algorithm this release does not support.";
        if (!algorithm.IsValidPublicKey(key.PublicKey)) return "does not hold a public key for its algorithm.";
        if (key.OriginSites.Count == 0 || !key.OriginSites.All(PackageRules.IsCode)) return "needs at least one valid origin site code.";
        if (key.Destinations.Count == 0 || !key.Destinations.All(d => d is not null && PackageRules.IsCode(d.Instance) && PackageRules.IsCode(d.Site)))
            return "needs at least one valid destination.";
        return key.NotAfter <= key.NotBefore ? "expires before it becomes valid." : null;
    }
}
