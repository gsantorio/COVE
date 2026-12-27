using System.Security.Cryptography;

namespace Cove.Offline;

/// <summary>Verifies one named signature algorithm. Add an implementation to <see cref="SignatureAlgorithms"/> to support another.</summary>
public interface ISignatureAlgorithm
{
    /// <summary>The value of <c>signing.algorithm</c> in a manifest and <c>algorithm</c> in a trust store entry.</summary>
    string Id { get; }
    /// <summary>True when the bytes are one public key of exactly the type this algorithm needs, as SubjectPublicKeyInfo DER.</summary>
    bool IsValidPublicKey(ReadOnlySpan<byte> subjectPublicKeyInfo);
    /// <summary>False for any signature that does not verify, malformed ones included.</summary>
    bool Verify(ReadOnlySpan<byte> subjectPublicKeyInfo, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature);
}

/// <summary>Signs a manifest. A key held in a hardware module or a signing service implements this and never leaves it.</summary>
public interface IPackageSigner
{
    string KeyId { get; }
    string Algorithm { get; }
    ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default);
}

/// <summary>The algorithms a verifier accepts, by ID.</summary>
public sealed class SignatureAlgorithms
{
    private readonly Dictionary<string, ISignatureAlgorithm> _byId;

    public SignatureAlgorithms(params IEnumerable<ISignatureAlgorithm> algorithms) =>
        _byId = algorithms.ToDictionary(a => a.Id, StringComparer.Ordinal);

    public static SignatureAlgorithms Default { get; } = new(new EcdsaP384Sha384());

    public ISignatureAlgorithm? Find(string id) => _byId.GetValueOrDefault(id);
}

/// <summary>
/// ECDSA on P-384 with SHA-384, signatures as DER so that common tools can check them. This is a classical algorithm:
/// it gives no protection against an attacker with a cryptographically relevant quantum computer.
/// </summary>
public sealed class EcdsaP384Sha384 : ISignatureAlgorithm
{
    public const string AlgorithmId = "ecdsa-p384-sha384";
    private const string P384Oid = "1.3.132.0.34";

    public string Id => AlgorithmId;

    public bool IsValidPublicKey(ReadOnlySpan<byte> subjectPublicKeyInfo)
    {
        using var key = TryImport(subjectPublicKeyInfo);
        return key is not null;
    }

    public bool Verify(ReadOnlySpan<byte> subjectPublicKeyInfo, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        using var key = TryImport(subjectPublicKeyInfo);
        if (key is null) return false;
        try { return key.VerifyData(data, signature, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence); }
        catch (CryptographicException) { return false; }
    }

    internal static bool IsP384(ECDsa key) => key.KeySize == 384 && key.ExportParameters(false).Curve is { IsNamed: true } curve && curve.Oid.Value == P384Oid;

    private static ECDsa? TryImport(ReadOnlySpan<byte> subjectPublicKeyInfo)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out var read);
            if (read == subjectPublicKeyInfo.Length && IsP384(key)) return key;
        }
        catch (CryptographicException) { }
        key.Dispose();
        return null;
    }
}

/// <summary>Signs with a P-384 key the caller supplies and keeps ownership of.</summary>
public sealed class EcdsaP384Signer : IPackageSigner
{
    private readonly ECDsa _key;

    public EcdsaP384Signer(string keyId, ECDsa key)
    {
        if (!PackageRules.IsKeyId(keyId)) throw new ArgumentException("The key ID is not valid.", nameof(keyId));
        if (!EcdsaP384Sha384.IsP384(key)) throw new ArgumentException("A P-384 key is required.", nameof(key));
        KeyId = keyId;
        _key = key;
    }

    public string KeyId { get; }
    public string Algorithm => EcdsaP384Sha384.AlgorithmId;

    public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        ValueTask.FromResult(_key.SignData(data.Span, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence));
}
