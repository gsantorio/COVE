namespace Cove.Domain.Entities;

/// <summary>
/// A key of COVE's own, and the certificate for it once there is one: what COVE can answer with on HTTPS. Not to be confused with
/// <see cref="Certificate"/>, which is one that COVE found on the network. Out of reach while a site is in scope (InstanceSql).
/// </summary>
public sealed class ServerCertificate : Entity
{
    /// <summary>SHA-256 of the public key. A signed certificate finds its request by this.</summary>
    public required string KeyFingerprint { get; set; }
    /// <summary>The private key (PKCS #8), encrypted with the server's key ring for this row. No route returns it.</summary>
    public required string KeyProtected { get; set; }
    /// <summary>The certificate request (PKCS #10, PEM). Null for a key that was brought from elsewhere.</summary>
    public string? RequestPem { get; set; }
    /// <summary>The names asked for, separated by spaces.</summary>
    public string RequestedNames { get; set; } = "";
    /// <summary>The certificate, then its chain (PEM). Null while the request waits for an answer.</summary>
    public string? CertificatePem { get; set; }
    /// <summary>SHA-256 of the certificate.</summary>
    public string? Fingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Who made the request or brought the key: a subject.</summary>
    public required string CreatedBy { get; set; }
    public DateTimeOffset? StoredAt { get; set; }
}

/// <summary>A certificate authority of the organization that COVE trusts when it calls other systems, next to the public ones of its image.</summary>
public sealed class TrustedAuthority : Entity
{
    public required string CertificatePem { get; set; }
    /// <summary>SHA-256 of the certificate.</summary>
    public required string Fingerprint { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public required string AddedBy { get; set; }
}
