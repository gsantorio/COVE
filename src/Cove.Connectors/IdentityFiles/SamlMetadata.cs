using System.Xml;
using System.Xml.Linq;
using Cove.Connectors.Abstractions;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.IdentityFiles;

/// <summary>
/// SAML 2.0 metadata (saml-metadata-2.0-os) with the algorithm extension (sstc-saml-metadata-algsupport-v1.0). A document type definition is
/// refused, so no entity is ever expanded and nothing outside the file is opened.
/// </summary>
internal static class SamlMetadata
{
    private static readonly XNamespace Md = "urn:oasis:names:tc:SAML:2.0:metadata";
    private static readonly XNamespace Alg = "urn:oasis:names:tc:SAML:metadata:algsupport";
    private static readonly XNamespace Ds = "http://www.w3.org/2000/09/xmldsig#";
    private static readonly XNamespace Ds11 = "http://www.w3.org/2009/xmldsig11#";

    private static XmlReader Open(byte[] file, AdapterLimits limits) => XmlReader.Create(new MemoryStream(file), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = limits.MaxBytes,
        MaxCharactersFromEntities = 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
    });

    public static IReadOnlyList<IdentityDocument> Read(byte[] file, AdapterLimits limits)
    {
        try
        {
            // The whole file is checked before a tree is built from any part of it.
            using (var check = Open(file, limits))
            {
                check.MoveToContent();
                if (check.NamespaceURI != Md.NamespaceName || check.LocalName is not ("EntityDescriptor" or "EntitiesDescriptor"))
                    throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The XML file is not SAML 2.0 metadata. Its first element must be EntityDescriptor or EntitiesDescriptor.");
                do if (check.Depth >= limits.MaxJsonDepth) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file is nested too deeply.");
                while (check.Read());
            }
            var documents = new List<IdentityDocument>();
            using var reader = Open(file, limits);
            for (reader.MoveToContent(); !reader.EOF;)
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "EntityDescriptor" || reader.NamespaceURI != Md.NamespaceName) { reader.Read(); continue; }
                if (documents.Count >= limits.MaxRecords) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file describes more providers and services than permitted.");
                // Moves the reader behind the element.
                documents.Add(Entity((XElement)XNode.ReadFrom(reader), $"entity:{documents.Count + 1}"));
            }
            return documents;
        }
        catch (XmlException)
        {
            // The parser's own message can quote the file.
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not well-formed XML, or it holds a document type definition (DOCTYPE), which is not accepted.");
        }
    }

    private static IdentityDocument Entity(XElement entity, string locator)
    {
        var items = new List<IdentityItem>();
        var certificates = new List<byte[]>();
        var reasons = new List<string>();
        void Stated(XElement at, string? role)
        {
            foreach (var extensions in at.Elements(Md + "Extensions"))
            {
                items.AddRange(Algorithms(extensions.Elements(Alg + "SigningMethod"), IdentityUse.Signing, role));
                items.AddRange(Algorithms(extensions.Elements(Alg + "DigestMethod"), IdentityUse.Digest, role));
            }
        }
        Stated(entity, null);
        foreach (var descriptor in entity.Elements())
        {
            var role = descriptor.Name.LocalName switch { "IDPSSODescriptor" => "identityProvider", "SPSSODescriptor" => "serviceProvider", _ => null };
            Stated(descriptor, role);
            foreach (var key in descriptor.Elements(Md + "KeyDescriptor"))
            {
                var use = key.Attribute("use")?.Value switch { "signing" => IdentityUse.Signing, "encryption" => IdentityUse.Encryption, _ => IdentityUse.Any };
                var before = items.Count;
                foreach (var info in key.Elements(Ds + "KeyInfo"))
                {
                    foreach (var text in info.Elements(Ds + "X509Data").Elements(Ds + "X509Certificate"))
                    {
                        var der = Base64(text.Value);
                        if (der is null) reasons.Add("certificate: one is not valid Base64");
                        else certificates.Add(der);
                        items.Add(IdentityFileAdapter.OfCertificate(der ?? [], use, role));
                    }
                    if (items.Count == before) items.Add(BareKey(info, use, role));
                }
                items.AddRange(Algorithms(key.Elements(Md + "EncryptionMethod"), IdentityUse.Encryption, role));
            }
        }
        if (!items.Exists(i => i is { Kind: IdentityKind.Algorithm, Use: IdentityUse.Signing })) reasons.Add("signingMethod: the metadata does not state which signature algorithms are used");
        return new(IdentityOrigin.Saml, entity.Attribute("entityID")?.Value ?? "", locator, items, certificates, reasons);
    }

    private static IEnumerable<IdentityItem> Algorithms(IEnumerable<XElement> elements, string use, string? role) =>
        elements.Select(e => IdentityFileAdapter.Name(e.Attribute("Algorithm")?.Value)).OfType<string>().Where(a => a.Length <= 200).Select(a => new IdentityItem(IdentityKind.Algorithm, use, role, a));

    /// <summary>A key without a certificate: its size from the public number, or only its name.</summary>
    private static IdentityItem BareKey(XElement info, string use, string? role)
    {
        var name = IdentityFileAdapter.Name(info.Element(Ds + "KeyName")?.Value);
        var value = info.Element(Ds + "KeyValue");
        if (value?.Element(Ds + "RSAKeyValue")?.Element(Ds + "Modulus")?.Value is { } modulus && Base64(modulus) is { } number)
            return new(IdentityKind.Key, use, role, KeyAlgorithm: "RSA", KeyBits: KeySize.Bits(number), KeyId: name);
        if (value?.Element(Ds11 + "ECKeyValue")?.Element(Ds11 + "NamedCurve")?.Attribute("URI")?.Value is { Length: < 100 } curve && curve.StartsWith("urn:oid:", StringComparison.Ordinal)
            && AlgorithmRegistry.CurveName(curve[8..]) is var known && known != curve[8..])
            return new(IdentityKind.Key, use, role, KeyAlgorithm: "ECDSA", KeyParameters: known, KeyId: name);
        return new(IdentityKind.Key, use, role, KeyId: name);
    }

    internal static byte[]? Base64(string text)
    {
        var bytes = new byte[text.Length];
        return Convert.TryFromBase64String(text, bytes, out var length) && length > 0 ? bytes[..length] : null;
    }
}

internal static class KeySize
{
    /// <summary>The size of a number written with its highest byte first.</summary>
    public static int? Bits(ReadOnlySpan<byte> number)
    {
        number = number.TrimStart((byte)0);
        return number.Length == 0 ? null : number.Length * 8 - (System.Numerics.BitOperations.LeadingZeroCount(number[0]) - 24);
    }
}
