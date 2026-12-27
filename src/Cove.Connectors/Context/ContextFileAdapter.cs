using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Context;

/// <summary>
/// Reads COVE's own <c>cove.context/1</c> file: supplier statements and public certificate metadata that no connector
/// supplies yet. A statement stays a claim, and a listed certificate implies no deployment. See docs/connectors/context.md.
/// </summary>
public sealed class ContextFileAdapter : IFileAdapter
{
    public const string Kind = "cove.context";
    public const string Schema = "cove.context/1";

    private const string Statements = "supplierStatements";
    private const string Certificates = "certificates";
    private const int MaxNames = 200;
    private const int MaxText = 400;

    private static readonly string[] StatementFields =
        ["statementId", "supplier", "product", "release", "statementKind", "targetRelease", "committedDate", "capability", "reference", "followUpDate"];
    private static readonly string[] CertificateFields =
    [
        "sha256", "origin", "subjectCommonName", "subjectAlternativeNames", "issuerCommonName", "issuerSha256", "serialNumber", "notBefore",
        "notAfter", "subjectKeyAlgorithm", "subjectKeyBits", "subjectKeyParameters", "signatureAlgorithm", "template",
    ];
    private static readonly string[] StatementKinds = ["plannedUpgrade", "supported", "notSupported", "noResponse", "other"];
    private static readonly string[] Origins = ["issued", "declared"];

    /// <summary>Names that announce key material or an encoded certificate, compared in lower case without punctuation.</summary>
    private static readonly string[] MaterialNames = ["der", "key", "body", "raw", "content", "value"];
    private static readonly string[] MaterialNameParts = ["pem", "privatekey", "publickey", "keymaterial", "pkcs", "pfx", "p12", "base64", "encoded", "certificatebody", "certificatedata"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.SupplierStatement, RecordKinds.Certificate],
        EvidenceStates = [EvidenceState.Claimed, EvidenceState.Declared],
        IdStrategy = "Statement key from sourceId and statementId, certificate key from sourceId and SHA-256 fingerprint. Revision is a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the prepared context file only. Public certificate metadata, never key material.",
        HealthCheck = "Schema validation of every file. Freshness follows from generatedAt.",
        FieldAllowlist =
        [
            "schema", "sourceId", "generatedAt",
            .. StatementFields.Select(f => $"{Statements}[].{f}"),
            .. CertificateFields.Select(f => $"{Certificates}[].{f}"),
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var cursor = new JsonStreamCursor(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var header = new EnvelopeText(limits);
        var lists = new HashSet<string>(StringComparer.Ordinal);

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (property is "schema" or "sourceId" or "generatedAt")
            {
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                header.Set(property, value!.RootElement);
                if (property == "schema") header.RequireSchema(Schema);
                continue;
            }
            if (property is not (Statements or Certificates))
                throw NamesMaterial(property)
                    ? new AdapterDocumentException(ErrorCodes.ProhibitedContent, "The document has a field for key or certificate material. Only public metadata is accepted.")
                    : new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The document has a field that {Schema} does not define.");
            if (!lists.Add(property)) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The document repeats its {property}.");
            var context = Header(header);
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            for (var index = 0; await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item; index++)
            {
                using (item)
                {
                    if (!run.Begin(out var offset)) continue;
                    var locator = $"$.{property}[{index}]";
                    yield return DocumentRun.Map(offset, locator, () => property == Statements
                        ? Statement(Row(item.RootElement, StatementFields, limits), context, locator)
                        : Certificate(Row(item.RootElement, CertificateFields, limits), context, locator));
                }
            }
        }
        header.RequireSchema(Schema);
        if (lists.Count == 0) throw new AdapterDocumentException(ErrorCodes.MissingField, "The document has neither supplier statements nor certificates.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    private sealed record FileContext(string SourceId, DateTimeOffset GeneratedAt);

    private static FileContext Header(EnvelopeText header)
    {
        header.RequireSchema(Schema);
        var sourceId = header.Require("sourceId");
        if (sourceId.Length > 64) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "Document field 'sourceId' is too long.");
        if (SensitiveText.IsSensitive(sourceId)) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, "Document field 'sourceId' looks like a secret.");
        var stated = header.Require("generatedAt");
        return stated.EndsWith('Z') && SourceTime.TryParseIso(stated, out var generatedAt, out _) ? new FileContext(sourceId, generatedAt)
            : throw new AdapterDocumentException(ErrorCodes.InvalidValue, "Document field 'generatedAt' is not a UTC time ending in Z.");
    }

    /// <summary>
    /// Refuses a row with any field outside the allowlist. The field name is not repeated, because it is the sender's text.
    /// Material is looked for first, so that a row is never reported as merely malformed when it carries a key.
    /// </summary>
    private static FieldReader Row(JsonElement item, string[] allowed, AdapterLimits limits)
    {
        var reader = new FieldReader(item, limits);
        var unknown = false;
        foreach (var property in item.EnumerateObject())
        {
            var known = allowed.Contains(property.Name, StringComparer.Ordinal);
            if (!known && NamesMaterial(property.Name))
                throw new RowRejectedException(ErrorCodes.ProhibitedContent, "The row has a field for key or certificate material. Only public metadata is accepted.");
            if (HoldsMaterial(property.Value))
                throw new RowRejectedException(ErrorCodes.ProhibitedContent, "The row contains what looks like a secret, or encoded key or certificate material.", known ? property.Name : null);
            unknown |= !known;
        }
        return unknown ? throw new RowRejectedException(ErrorCodes.InvalidValue, $"The row has a field that {Schema} does not define.") : reader;
    }

    private static bool HoldsMaterial(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => SensitiveText.IsSensitive(value.GetString()!),
        JsonValueKind.Array => value.EnumerateArray().Any(HoldsMaterial),
        JsonValueKind.Object => value.EnumerateObject().Any(p => NamesMaterial(p.Name) || HoldsMaterial(p.Value)),
        _ => false,
    };

    private static bool NamesMaterial(string name)
    {
        if (SensitiveText.NamesSecret(name)) return true;
        var plain = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return MaterialNames.Contains(plain, StringComparer.Ordinal) || MaterialNameParts.Any(p => plain.Contains(p, StringComparison.Ordinal));
    }

    private static SupplierStatementRecord Statement(FieldReader row, FileContext file, string locator)
    {
        var id = row.RequiredText("statementId", 256);
        var record = new SupplierStatementRecord
        {
            NativeKey = $"{file.SourceId}/{Statements}/{id}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = file.GeneratedAt,
            ContentDigest = "",
            RowLocator = locator,
            Supplier = row.RequiredText("supplier", MaxText),
            Product = row.RequiredText("product", MaxText),
            Release = Text(row, "release"),
            StatementKind = OneOf(row, "statementKind", StatementKinds),
            TargetRelease = Text(row, "targetRelease"),
            CommittedDate = Date(row, "committedDate"),
            Capability = Text(row, "capability"),
            Reference = Text(row, "reference"),
            FollowUpDate = Date(row, "followUpDate"),
            EvidenceState = EvidenceState.Claimed,
        };
        if (record.Release is null) row.Uncertainty.Add("release: the statement names no release");
        if (record is { StatementKind: "plannedUpgrade", CommittedDate: null }) row.Uncertainty.Add("committedDate: the supplier gave no date for the planned upgrade");
        var digest = Canonical.Digest(("kind", RecordKinds.SupplierStatement), ("nativeKey", record.NativeKey), ("supplier", record.Supplier),
            ("product", record.Product), ("release", record.Release), ("statementKind", record.StatementKind), ("targetRelease", record.TargetRelease),
            ("committedDate", record.CommittedDate), ("capability", record.Capability), ("reference", record.Reference),
            ("followUpDate", record.FollowUpDate), ("evidenceState", record.EvidenceState));
        return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = row.Uncertainty };
    }

    private static CertificateRecord Certificate(FieldReader row, FileContext file, string locator)
    {
        var sha256 = Fingerprint(row, "sha256") ?? throw RowRejectedException.Missing("sha256");
        var record = new CertificateRecord
        {
            NativeKey = $"{file.SourceId}/{Certificates}/{sha256}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = file.GeneratedAt,
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha256,
            SubjectCommonName = Text(row, "subjectCommonName"),
            SubjectAlternativeNames = row.Texts("subjectAlternativeNames", MaxNames),
            IssuerCommonName = Text(row, "issuerCommonName"),
            IssuerSha256 = Fingerprint(row, "issuerSha256"),
            SerialNumber = Text(row, "serialNumber"),
            NotBefore = Time(row, "notBefore"),
            NotAfter = Time(row, "notAfter"),
            SubjectKeyAlgorithm = Text(row, "subjectKeyAlgorithm"),
            SubjectKeyBits = (int?)row.Integer("subjectKeyBits", 1, 1_000_000),
            SubjectKeyParameters = Text(row, "subjectKeyParameters"),
            SignatureAlgorithm = Text(row, "signatureAlgorithm"),
            Template = Text(row, "template"),
            Origin = OneOf(row, "origin", Origins),
            EvidenceState = EvidenceState.Declared,
        };
        if (record.NotAfter < record.NotBefore) throw RowRejectedException.Invalid("notAfter", "is earlier than 'notBefore'");
        if (record.NotAfter is null) row.Uncertainty.Add("notAfter: not stated");
        row.Uncertainty.Add("binding: the file does not say where this certificate is deployed or used");
        var digest = Canonical.Digest(("kind", RecordKinds.Certificate), ("nativeKey", record.NativeKey), ("subjectCommonName", record.SubjectCommonName),
            ("subjectAlternativeNames", record.SubjectAlternativeNames), ("issuerCommonName", record.IssuerCommonName), ("issuerSha256", record.IssuerSha256),
            ("serialNumber", record.SerialNumber), ("notBefore", record.NotBefore), ("notAfter", record.NotAfter),
            ("subjectKeyAlgorithm", record.SubjectKeyAlgorithm), ("subjectKeyBits", record.SubjectKeyBits), ("subjectKeyParameters", record.SubjectKeyParameters),
            ("signatureAlgorithm", record.SignatureAlgorithm), ("template", record.Template), ("origin", record.Origin), ("evidenceState", record.EvidenceState));
        return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = row.Uncertainty };
    }

    private static string? Text(FieldReader row, string name) => row.Has(name) ? row.RequiredText(name, MaxText) : null;

    private static string OneOf(FieldReader row, string name, string[] allowed)
    {
        var value = row.RequiredText(name);
        return allowed.Contains(value, StringComparer.Ordinal) ? value : throw RowRejectedException.Invalid(name, $"is not one of: {string.Join(", ", allowed)}");
    }

    private static DateOnly? Date(FieldReader row, string name)
    {
        if (!row.Has(name)) return null;
        return DateOnly.TryParseExact(row.RequiredText(name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
            : throw RowRejectedException.Invalid(name, "is not a calendar date in the form yyyy-MM-dd");
    }

    private static DateTimeOffset? Time(FieldReader row, string name)
    {
        if (!row.Has(name)) return null;
        return SourceTime.TryParseIso(row.RequiredText(name), out var time, out _) ? time
            : throw RowRejectedException.Invalid(name, "is not an ISO 8601 time with a zone");
    }

    private static string? Fingerprint(FieldReader row, string name)
    {
        if (!row.Has(name)) return null;
        var text = row.RequiredText(name);
        return text.Length == 64 && text.All(char.IsAsciiHexDigit) ? text.ToLowerInvariant()
            : throw RowRejectedException.Invalid(name, "is not a SHA-256 fingerprint of 64 hexadecimal digits");
    }
}
