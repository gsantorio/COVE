using System.Formats.Asn1;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CertificateFiles;

/// <summary>
/// Reads a file of PEM certificates, or one DER certificate, and keeps public metadata only. A file that holds a
/// private key anywhere is refused before any certificate in it is parsed. See docs/connectors/certificate-files.md.
/// </summary>
public sealed partial class CertificateBundleAdapter : IFileAdapter
{
    public const string Kind = "x509.certificate-bundle";
    public const string PrivateKeyMessage = "This file contains a private key. Private keys are never accepted. Export certificates only.";
    /// <summary>Held in memory, because the whole file is searched for a private key before a row is given out.</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;
    /// <summary>The largest standard post-quantum signature is about 50 KB.</summary>
    public const int MaxCertificateBytes = 256 * 1024;
    private const int MaxNames = 200;
    private const int MaxText = 400;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["X.509 v3 certificates, PEM", "X.509 v3 certificate, DER"],
        AcceptedContentTypes = ["application/x-pem-file", "application/pem-certificate-chain", "application/x-x509-ca-cert", "application/pkix-cert", "text/plain", "application/octet-stream"],
        RecordKinds = [RecordKinds.Certificate],
        EvidenceStates = [EvidenceState.Declared],
        IdStrategy = "Certificate key from its SHA-256 fingerprint. Revision is a digest of the public fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to public certificates, for the export only. No access to private keys is needed, and a file that holds one is refused.",
        HealthCheck = "Each certificate is parsed. A certificate file does not say when it was exported.",
        FieldAllowlist = ["fingerprint", "subject", "subjectAltName", "issuer", "serialNumber", "validity.notBefore", "validity.notAfter", "subjectPublicKeyInfo.algorithm", "subjectPublicKeyInfo.keySize", "signatureAlgorithm"],
    };

    /// <summary>Fixed names, so that a revision does not change with the platform. Any other algorithm keeps its OID.</summary>
    private static readonly Dictionary<string, string> Algorithms = new(StringComparer.Ordinal)
    {
        ["1.2.840.113549.1.1.1"] = "rsaEncryption",
        ["1.2.840.113549.1.1.4"] = "md5WithRSAEncryption",
        ["1.2.840.113549.1.1.5"] = "sha1WithRSAEncryption",
        ["1.2.840.113549.1.1.10"] = "RSASSA-PSS",
        ["1.2.840.113549.1.1.11"] = "sha256WithRSAEncryption",
        ["1.2.840.113549.1.1.12"] = "sha384WithRSAEncryption",
        ["1.2.840.113549.1.1.13"] = "sha512WithRSAEncryption",
        ["1.2.840.10045.2.1"] = "ECDSA",
        ["1.2.840.10045.4.1"] = "ecdsa-with-SHA1",
        ["1.2.840.10045.4.3.2"] = "ecdsa-with-SHA256",
        ["1.2.840.10045.4.3.3"] = "ecdsa-with-SHA384",
        ["1.2.840.10045.4.3.4"] = "ecdsa-with-SHA512",
        ["1.2.840.10040.4.1"] = "DSA",
        ["2.16.840.1.101.3.4.3.2"] = "dsa-with-SHA256",
        ["1.3.101.112"] = "Ed25519",
        ["1.3.101.113"] = "Ed448",
    };

    private static readonly Dictionary<string, string> Curves = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.3.1.7"] = "P-256",
        ["1.3.132.0.34"] = "P-384",
        ["1.3.132.0.35"] = "P-521",
    };

    /// <summary>Any armour line that names a private key or a PKCS#12 container, whatever the tool that wrote it.</summary>
    [GeneratedRegex(@"--\s?(BEGIN|END)[^\r\n]{0,64}?(PRIVATE KEY|PKCS ?#?12)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyArmour();

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var file = await LoadAsync(content, manifest, limits, cancellationToken).ConfigureAwait(false);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var items = Split(file);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (run.Begin(out var offset))
                yield return DocumentRun.Map(offset, item.Locator, () => item.Der is null ? throw new RowRejectedException(item.Code!, item.Problem!) : Certificate(item.Der, item.Locator));
        }
        if (manifest.ExpectedRecords is { } expected && run.Count < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file contains fewer certificates than its manifest states. The transfer was interrupted.");
    }

    /// <summary>One block of the file: its bytes, or why it has none.</summary>
    private sealed record Item(string Locator, byte[]? Der, string? Code = null, string? Problem = null);

    private static async Task<byte[]> LoadAsync(Stream content, FileManifest manifest, AdapterLimits limits, CancellationToken cancellationToken)
    {
        var max = Math.Min(limits.MaxBytes, MaxFileBytes);
        using var file = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var read)
        {
            if (file.Length + read > max) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file exceeds the maximum permitted size for certificates.");
            file.Write(buffer, 0, read);
        }
        var bytes = file.ToArray();
        if (!string.IsNullOrWhiteSpace(manifest.ExpectedSha256) && !string.Equals(Canonical.Sha256Hex(bytes), manifest.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file does not match the SHA-256 digest in its manifest. The transfer was incomplete or altered.");
        return bytes;
    }

    private static List<Item> Split(byte[] file)
    {
        // Every byte is a character here, so binary content cannot hide a key block. A byte order mark selects UTF-16, which Windows tools write.
        using var reader = new StreamReader(new MemoryStream(file), Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        if (KeyArmour().IsMatch(text) || HoldsPrivateKey(file)) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, PrivateKeyMessage);

        const string Begin = "-----BEGIN ", Dashes = "-----";
        var items = new List<Item>();
        for (var at = text.IndexOf(Begin, StringComparison.Ordinal); at >= 0;)
        {
            var locator = $"certificate:{items.Count + 1}";
            var next = text.IndexOf(Begin, at + Begin.Length, StringComparison.Ordinal);
            var block = text.AsSpan(at + Begin.Length, (next < 0 ? text.Length : next) - at - Begin.Length);
            at = next;
            var labelEnd = block.IndexOf(Dashes, StringComparison.Ordinal);
            var body = labelEnd < 0 ? default : block[(labelEnd + Dashes.Length)..];
            var close = body.IndexOf(Dashes, StringComparison.Ordinal);
            if (labelEnd < 0 || close < 0 || !body[close..].StartsWith($"-----END {block[..labelEnd]}-----", StringComparison.Ordinal))
            {
                items.Add(new Item(locator, null, ErrorCodes.MalformedRow, "The block has no matching end line. It was cut off or altered."));
                continue;
            }
            body = body[..close];
            if (body.Length > MaxCertificateBytes * 2)
            {
                items.Add(new Item(locator, null, ErrorCodes.LimitExceeded, "The block is larger than a certificate can be."));
                continue;
            }
            var der = new byte[body.Length];
            var decoded = Convert.TryFromBase64Chars(body, der, out var length) && length > 0;
            if (decoded && HoldsPrivateKey(der.AsMemory(0, length))) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, PrivateKeyMessage);
            items.Add(block[..labelEnd] is not ("CERTIFICATE" or "X509 CERTIFICATE") ? new Item(locator, null, ErrorCodes.InvalidValue, "The block is not a certificate.")
                : decoded ? new Item(locator, der[..length])
                : new Item(locator, null, ErrorCodes.MalformedRow, "The certificate is not valid Base64."));
        }
        if (items.Count > 0) return items;
        if (!IsOneSequence(file))
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file holds no PEM certificate and is not a single DER certificate.");
        return [new Item("certificate:1", file)];
    }

    /// <summary>
    /// Recognizes the outer shape of PKCS#8 (plain and encrypted), PKCS#1 and SEC 1 private keys and of PKCS#12, whatever
    /// the block around them is called. A certificate starts with a sequence that does not start with an identifier.
    /// </summary>
    private static bool HoldsPrivateKey(ReadOnlyMemory<byte> der)
    {
        try
        {
            var outer = new AsnReader(der, AsnEncodingRules.BER);
            while (outer.HasData)
            {
                var item = outer.ReadSequence();
                if (!item.HasData) continue;
                // A key or container starts with a small version number. A bare public key starts with its long modulus.
                if (item.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) { if (item.ReadIntegerBytes().Length == 1) return true; continue; }
                if (!item.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)) continue;
                var first = item.ReadSequence();
                if (first.HasData && first.PeekTag().HasSameClassAndValue(Asn1Tag.ObjectIdentifier) && item.HasData && item.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString)) return true;
            }
        }
        catch (AsnContentException)
        {
            // Not ASN.1 from here on, so there is no key structure to recognize.
        }
        return false;
    }

    private static bool IsOneSequence(byte[] der) =>
        AsnDecoder.TryReadEncodedValue(der, AsnEncodingRules.DER, out var tag, out _, out _, out var consumed) && consumed == der.Length && tag.HasSameClassAndValue(Asn1Tag.Sequence);

    private static CertificateRecord Certificate(byte[] der, string locator)
    {
        if (der.Length > MaxCertificateBytes) throw new RowRejectedException(ErrorCodes.LimitExceeded, "The certificate is larger than permitted.");
        if (!IsOneSequence(der)) throw Unreadable();
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificate(der);
            return Record(certificate, der, locator);
        }
        // Parsing is partly lazy, so a damaged field can surface at any property.
        catch (Exception error) when (error is CryptographicException or AsnContentException or ArgumentException or FormatException or InvalidOperationException)
        {
            throw Unreadable();
        }
    }

    private static RowRejectedException Unreadable() => new(ErrorCodes.MalformedRow, "The block is not a readable X.509 certificate.");

    private static CertificateRecord Record(X509Certificate2 certificate, byte[] der, string locator)
    {
        var reasons = new List<string>();
        var sha = Canonical.Sha256Hex(der);
        var key = certificate.PublicKey;
        var (bits, parameters) = KeyDetails(key, reasons);
        var record = new CertificateRecord
        {
            NativeKey = $"certificate/{sha}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha,
            SubjectCommonName = CommonName(certificate.SubjectName, "subject", reasons),
            SubjectAlternativeNames = AlternativeNames(certificate, reasons),
            IssuerCommonName = CommonName(certificate.IssuerName, "issuer", reasons),
            SerialNumber = certificate.SerialNumber.ToLowerInvariant(),
            NotBefore = new DateTimeOffset(certificate.NotBefore).ToUniversalTime(),
            NotAfter = new DateTimeOffset(certificate.NotAfter).ToUniversalTime(),
            SubjectKeyAlgorithm = Name(key.Oid.Value, "subjectKeyAlgorithm", reasons),
            SubjectKeyBits = bits,
            SubjectKeyParameters = parameters,
            SignatureAlgorithm = Name(certificate.SignatureAlgorithm.Value, "signatureAlgorithm", reasons),
            Origin = "declared",
            EvidenceState = EvidenceState.Declared,
        };
        if (record.SerialNumber.Length > MaxText) throw new RowRejectedException(ErrorCodes.LimitExceeded, "Field 'serialNumber' is too long.", "serialNumber");
        if (record.NotAfter < record.NotBefore) throw RowRejectedException.Invalid("validity.notAfter", "is earlier than 'validity.notBefore'");
        reasons.Add("observedAt: a certificate file does not say when it was exported");
        reasons.Add("binding: the file does not say where this certificate is deployed or used");
        reasons.Add("revocation: the file does not say whether the certificate was revoked");
        var digest = RecordDigest.Certificate(record);
        return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = reasons };
    }

    private static string? Name(string? oid, string field, List<string> reasons)
    {
        if (string.IsNullOrEmpty(oid)) { reasons.Add($"{field}: not stated"); return null; }
        if (Algorithms.TryGetValue(oid, out var name)) return name;
        // The post-quantum and hybrid algorithms are named by the registry, from the lists NIST and IANA keep.
        if (AlgorithmRegistry.ClassifySignature(oid).Identity is { } known) return known;
        reasons.Add($"{field}: kept as its object identifier, because this adapter has no name for it");
        return oid.Length <= MaxText ? oid : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{field}' is too long.", field);
    }

    private static (int? Bits, string? Parameters) KeyDetails(PublicKey key, List<string> reasons)
    {
        var oid = key.Oid.Value ?? "";
        try
        {
            switch (oid)
            {
                case "1.2.840.113549.1.1.1":
                    using (var rsa = key.GetRSAPublicKey()) return (rsa!.KeySize, null);
                case "1.2.840.10045.2.1":
                    var curve = AsnDecoder.ReadObjectIdentifier(key.EncodedParameters?.RawData, AsnEncodingRules.DER, out _);
                    using (var ec = key.GetECDsaPublicKey()) return (ec!.KeySize, Curves.GetValueOrDefault(curve, curve));
            }
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException or PlatformNotSupportedException)
        {
            reasons.Add("subjectKeyBits: the public key could not be read");
            return (null, null);
        }
        reasons.Add("subjectKeyBits: not derived for this key algorithm");
        return (null, null);
    }

    private static string? CommonName(X500DistinguishedName name, string field, List<string> reasons)
    {
        var full = name.Name;
        if (full.Length is > 0 and <= 1000 && !full.Any(char.IsControl)) reasons.Add($"{field}: {full} (kept as text, the record has no field for it)");
        // Most specific part first.
        foreach (var part in name.EnumerateRelativeDistinguishedNames())
        {
            if (part.HasMultipleElements || part.GetSingleElementType()?.Value != "2.5.4.3" || part.GetSingleElementValue() is not { Length: > 0 } text) continue;
            if (text.Length > MaxText) throw new RowRejectedException(ErrorCodes.LimitExceeded, $"The common name in '{field}' is too long.", field);
            if (!text.Any(char.IsControl)) return text;
            reasons.Add($"{field}CommonName: withheld because the source value contains control characters");
            return null;
        }
        reasons.Add($"{field}CommonName: not stated");
        return null;
    }

    private static List<string> AlternativeNames(X509Certificate2 certificate, List<string> reasons)
    {
        var names = new List<string>();
        foreach (var extension in certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>())
        {
            names.AddRange(extension.EnumerateDnsNames());
            names.AddRange(extension.EnumerateIPAddresses().Select(address => address.ToString()));
        }
        if (names.Count > MaxNames) throw new RowRejectedException(ErrorCodes.LimitExceeded, "The certificate has too many alternative names.", "subjectAltName");
        if (names.RemoveAll(name => name.Length is 0 or > 253 || name.Any(char.IsControl)) > 0) reasons.Add("subjectAlternativeNames: a value that cannot be a host name was withheld");
        return names;
    }
}
