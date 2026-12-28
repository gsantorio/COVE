namespace Cove.Domain.Normalized;

/// <summary>The kind of file a statement about signatures outside TLS was read from.</summary>
public static class IdentityOrigin
{
    public const string Saml = "samlMetadata";
    public const string OpenId = "openIdConfiguration";
    public const string KeySet = "jsonWebKeySet";
    public const string Dnssec = "dnssec";
}

/// <summary>
/// What an entry is. A certificate, a key and a delegation are in the file themselves, so their algorithm and size are read from them.
/// An algorithm is only stated.
/// </summary>
public static class IdentityKind
{
    public const string Certificate = "certificate";
    public const string Key = "key";
    public const string Delegation = "delegation";
    public const string Algorithm = "algorithm";
}

public static class IdentityUse
{
    public const string Signing = "signing";
    public const string Encryption = "encryption";
    /// <summary>The file does not limit the key to one use.</summary>
    public const string Any = "signingAndEncryption";
    public const string ContentEncryption = "contentEncryption";
    public const string Digest = "digest";
}

/// <summary>One certificate, key, delegation or stated algorithm of a sign-in or domain file. Public values only.</summary>
/// <param name="For">What it protects or whose it is: the role in SAML, the kind of token in OpenID, the kind of key in DNSSEC.</param>
/// <param name="Algorithm">As the file writes it: a JOSE name, a URI or a DNSSEC number.</param>
/// <param name="KeyAlgorithm">Read from the key or certificate itself.</param>
/// <param name="KeyId">The name the file gives a key: a JWK "kid", a SAML key name or a DNSSEC key tag.</param>
public sealed record IdentityItem(string Kind, string Use, string? For = null, string? Algorithm = null, string? KeyAlgorithm = null, int? KeyBits = null, string? KeyParameters = null,
    string? KeyId = null, string? CertificateSha256 = null, string? CertificateName = null, string? SignatureAlgorithm = null, DateTimeOffset? NotAfter = null);
