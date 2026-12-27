using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Cove.Testing;

/// <summary>A small certificate authority that lives as long as a test: a root, and an issuing authority below it. Shared with the integration tests.</summary>
public sealed class ThrowawayAuthority : IDisposable
{
    public const string ServerUse = "1.3.6.1.5.5.7.3.1", ClientUse = "1.3.6.1.5.5.7.3.2";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    public X509Certificate2 Root { get; }
    public X509Certificate2 Issuing { get; }
    /// <summary>The issuing authority, then the root.</summary>
    public string ChainPem => Issuing.ExportCertificatePem() + "\n" + Root.ExportCertificatePem() + "\n";

    public ThrowawayAuthority(string name = "Example", DateTimeOffset? issuingUntil = null)
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new CertificateRequest($"CN={name} Root", rootKey, HashAlgorithmName.SHA256);
        Authority(root);
        Root = root.CreateSelfSigned(Now.AddYears(-2), Now.AddYears(8));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuing = new CertificateRequest($"CN={name} Issuing", key, HashAlgorithmName.SHA256);
        Authority(issuing);
        using var made = issuing.Create(Root, Now.AddYears(-1), issuingUntil ?? Now.AddYears(5), RandomNumberGenerator.GetBytes(8));
        Issuing = made.CopyWithPrivateKey(key);
    }

    /// <summary>One authority that signed itself.</summary>
    /// <param name="shape">Adds to what every authority has.</param>
    public static X509Certificate2 Alone(string name, AsymmetricAlgorithm key, Action<CertificateRequest>? shape = null)
    {
        var request = key is RSA rsa ? new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest($"CN={name}", (ECDsa)key, HashAlgorithmName.SHA256);
        Authority(request);
        shape?.Invoke(request);
        return request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(800));
    }

    private static void Authority(CertificateRequest request)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
    }

    /// <summary>Signs a request as a careful authority does: the key and the names come from the request, the rest from here.</summary>
    /// <param name="names">Null: the names in the request. Otherwise these instead.</param>
    public string Sign(string requestPem, string[]? names = null, string? use = ServerUse, X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature, DateTimeOffset? from = null, DateTimeOffset? to = null, X509Certificate2? by = null, X509Extension? more = null)
    {
        var asked = CertificateRequest.LoadSigningRequestPem(requestPem, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
        var request = new CertificateRequest(asked.SubjectName, asked.PublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        if (use is not null) request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(use)], false));
        if (names is null) request.CertificateExtensions.Add(asked.CertificateExtensions.Single(e => e.Oid!.Value == "2.5.29.17"));
        else if (names.Length > 0) request.CertificateExtensions.Add(Names(names));
        if (more is not null) request.CertificateExtensions.Add(more);
        using var issuerKey = (by ?? Issuing).GetECDsaPrivateKey()!;
        using var made = request.Create((by ?? Issuing).SubjectName, X509SignatureGenerator.CreateForECDsa(issuerKey), from ?? Now.AddDays(-1), to ?? Now.AddDays(300), RandomNumberGenerator.GetBytes(8));
        return made.ExportCertificatePem() + "\n";
    }

    /// <summary>A key made elsewhere, and its certificate.</summary>
    public (string CertificatePem, string KeyPem) Issue(AsymmetricAlgorithm key, params string[] names)
    {
        var request = key is RSA rsa ? new CertificateRequest("CN=" + names[0], rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest("CN=" + names[0], (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(Names(names));
        return (Sign(request.CreateSigningRequestPem()), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>As the installer makes it when a site gives none.</summary>
    public static (string CertificatePem, string KeyPem) SelfSigned(params string[] names)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + names[0], key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(Names(names));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerUse)], false));
        using var made = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(800));
        return (made.ExportCertificatePem() + "\n", key.ExportPkcs8PrivateKeyPem());
    }

    public static X509Extension Names(string[] names)
    {
        var alternative = new SubjectAlternativeNameBuilder();
        foreach (var n in names) { if (System.Net.IPAddress.TryParse(n, out var ip)) alternative.AddIpAddress(ip); else alternative.AddDnsName(n); }
        return alternative.Build();
    }

    public void Dispose() { Root.Dispose(); Issuing.Dispose(); }
}
