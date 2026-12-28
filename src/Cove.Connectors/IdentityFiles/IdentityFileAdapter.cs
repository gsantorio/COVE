using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CertificateFiles;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.IdentityFiles;

/// <summary>What one provider, service or domain says in the file: its entries, and the certificates that came with them.</summary>
internal sealed record IdentityDocument(string Origin, string Name, string Locator, IReadOnlyList<IdentityItem> Items, IReadOnlyList<byte[]> Certificates, IReadOnlyList<string> Uncertainty);

/// <summary>
/// Reads what signs outside TLS, from public files a person saved: SAML metadata, an OpenID configuration, its key set, and the DNSKEY and
/// DS records of a domain. The content decides which it is. Nothing is fetched: an address inside a file is text.
/// See docs/connectors/identity-files.md.
/// </summary>
public sealed partial class IdentityFileAdapter : IFileAdapter
{
    public const string Kind = "identity.public-files";
    public const string PrivateKeyMessage = "This file contains a private or shared key. Those are never accepted. Save the public file only, and replace a key that was sent by mistake.";
    /// <summary>More than any provider or domain states. A longer list is refused, not cut.</summary>
    public const int MaxItems = 500;
    private const int MaxName = 1024;
    private const int MaxSubject = 300;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["SAML 2.0 metadata", "OpenID Connect Discovery 1.0", "JSON Web Key Set (RFC 7517)", "DNSKEY and DS records (RFC 4034)"],
        AcceptedContentTypes = ["application/samlmetadata+xml", "application/xml", "text/xml", "application/json", "application/jwk-set+json", "text/dns", "text/plain", "application/octet-stream"],
        RecordKinds = [RecordKinds.EvidenceFact, RecordKinds.Certificate],
        EvidenceStates = [EvidenceState.Declared],
        IdStrategy = "One record for each provider, service or domain, from the kind of file and its name. Revision is a digest of what was read; savedAt orders two versions.",
        DeletionSemantics = "none",
        MinimumPrivileges = "None. Every one of these files is public. A file that holds a private or shared key is refused.",
        HealthCheck = "The file is parsed whole before anything is stored. Freshness follows from savedAt.",
        FieldAllowlist =
        [
            "EntityDescriptor.entityID", "KeyDescriptor.use", "KeyDescriptor.KeyInfo", "KeyDescriptor.EncryptionMethod", "SigningMethod.Algorithm", "DigestMethod.Algorithm",
            "issuer", .. OpenIdFiles.Lists.Select(l => l.Name), "keys[].kty", "keys[].use", "keys[].alg", "keys[].crv", "keys[].kid", "keys[].n", "keys[].x5c", "DNSKEY", "DS",
        ],
    };

    /// <summary>The private half of a DNSSEC key as BIND writes it, and the shared key of a TSIG statement.</summary>
    [GeneratedRegex(@"^\s*Private-key-format:|^\s*PrivateKey:|\bsecret\s+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DnsSecret();

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, ["system", "provider", "savedAt"], (name, value) =>
        value.ValueKind != JsonValueKind.String ? new ConfigIssue(name, ErrorCodes.InvalidValue, $"'{name}' must be text.")
        : name == "savedAt" ? SourceTime.TryParseIso(value.GetString()!, out _, out _) ? null : new ConfigIssue(name, ErrorCodes.InvalidValue, "'savedAt' must be a time with a zone, such as 2026-12-01T18:00:00Z.")
        : Name(value.GetString()) is { Length: <= MaxSubject } ? null : new ConfigIssue(name, ErrorCodes.InvalidValue, $"'{name}' must be a name of 1 to {MaxSubject} characters without a credential."));

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..]) throw new AdapterDocumentException(ErrorCodes.InvalidValue, issue.SafeMessage);
        string? Option(string name) => manifest.Options is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value.GetString()!.Trim() : null;
        if (Option("savedAt") is not { } saved || !SourceTime.TryParseIso(saved, out var savedAt, out _))
            throw new AdapterDocumentException(ErrorCodes.MissingField, "State when the file was saved (savedAt). It decides which of two versions is newer.");
        if (savedAt > DateTimeOffset.UtcNow.AddDays(1)) throw new AdapterDocumentException(ErrorCodes.InvalidValue, "'savedAt' lies in the future.");

        var file = await CertificateBundleAdapter.LoadAsync(content, manifest, limits, cancellationToken).ConfigureAwait(false);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var certificates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in Read(file, Option("provider"), limits))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var der in document.Certificates.Where(c => certificates.Add(Canonical.Sha256Hex(c))))
                if (run.Begin(out var at)) yield return DocumentRun.Map(at, document.Locator + "/certificate", () => CertificateBundleAdapter.Certificate(der, document.Locator + "/certificate"));
            if (run.Begin(out var offset)) yield return DocumentRun.Map(offset, document.Locator, () => Fact(document, Option("system"), savedAt));
        }
        if (run.Count == 0) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file names no provider, service or domain.");
    }

    private static IEnumerable<IdentityDocument> Read(byte[] file, string? provider, AdapterLimits limits)
    {
        if (CertificateBundleAdapter.HoldsPrivateKey(file)) throw Prohibited();
        string text;
        // A byte order mark selects UTF-16, which Windows tools write.
        using (var reader = new StreamReader(new MemoryStream(file), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true)) text = reader.ReadToEnd();
        if (CertificateBundleAdapter.KeyArmour().IsMatch(text) || DnsSecret().IsMatch(text)) throw Prohibited();
        return text.AsSpan().TrimStart() switch
        {
            ['<', ..] => SamlMetadata.Read(file, limits),
            ['{' or '[', ..] => [OpenIdFiles.Read(text, provider, limits)],
            _ => ZoneRecords.Read(text, provider),
        };
    }

    internal static AdapterDocumentException Prohibited() => new(ErrorCodes.ProhibitedContent, PrivateKeyMessage);

    /// <summary>Text that may be kept as a name, or null.</summary>
    internal static string? Name(string? text) =>
        text?.Trim() is { Length: > 0 and <= MaxName } name && !name.Any(char.IsControl) && !SensitiveText.IsSensitivePlace(name) ? name : null;

    /// <summary>A certificate as an entry. One that cannot be read is an entry without an algorithm, and its own row is rejected.</summary>
    internal static IdentityItem OfCertificate(byte[] der, string use, string? role, string? algorithm = null, string? keyId = null)
    {
        if (CertificateBundleAdapter.HoldsPrivateKey(der)) throw Prohibited();
        try
        {
            var c = CertificateBundleAdapter.Certificate(der, "");
            return new(IdentityKind.Certificate, use, role, algorithm, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SubjectKeyParameters, keyId, c.Sha256, c.SubjectCommonName, c.SignatureAlgorithm, c.NotAfter);
        }
        catch (RowRejectedException)
        {
            return new(IdentityKind.Certificate, use, role, algorithm, KeyId: keyId);
        }
    }

    private static EvidenceFactRecord Fact(IdentityDocument document, string? system, DateTimeOffset savedAt)
    {
        if (Name(document.Name) is not { } name) throw RowRejectedException.Invalid("name", "is empty, too long or holds text that is not allowed in a name");
        // Two keys without a name of their own look alike and are still two keys.
        var seen = new HashSet<IdentityItem>();
        var items = document.Items.Where(i => i is { Kind: IdentityKind.Key, KeyId: null } || seen.Add(i)).ToList();
        if (items.Count == 0) throw new RowRejectedException(ErrorCodes.MissingField, "No key, certificate or algorithm is stated here.");
        if (items.Count > MaxItems) throw new RowRejectedException(ErrorCodes.LimitExceeded, $"More than {MaxItems} keys and algorithms are stated here.");
        var attributes = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["origin"] = document.Origin, ["name"] = name, ["items"] = JsonSerializer.Serialize(items, Canonical.Json) };
        var key = $"identity/{document.Origin}/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))}";
        var (type, subject) = system is null ? (FactSubjects.Identity, name.Length <= MaxSubject ? name : name[..MaxSubject]) : (FactSubjects.Service, system);
        var digest = Canonical.Digest(("kind", FactKinds.IdentitySignatures), ("nativeKey", key), ("subjectType", type), ("subjectKey", subject), ("name", name), ("items", attributes["items"]));
        return new EvidenceFactRecord
        {
            NativeKey = key,
            SourceRevision = digest,
            RevisionMethod = "digest",
            ContentDigest = digest,
            ObservedAt = savedAt,
            RowLocator = document.Locator,
            FactKind = FactKinds.IdentitySignatures,
            SubjectType = type,
            SubjectKey = subject,
            Attributes = attributes,
            EvidenceState = EvidenceState.Declared,
            Uncertainty = [.. document.Uncertainty, "use: the file says what is offered or published, not what signed a given token or answer"],
        };
    }
}
