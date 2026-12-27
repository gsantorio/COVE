using System.Globalization;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Adcs;

/// <summary>
/// Reads <c>cove.adcs-export/1</c>: metadata of certificates that an AD CS authority issued. An issued certificate is a
/// declared fact and says nothing about deployment, so it is kept unbound unless the export lists a binding of its own.
/// See docs/connectors/adcs.md.
/// </summary>
public sealed class AdcsExportAdapter : IFileAdapter
{
    public const string Kind = "adcs.export";
    public const string Schema = "cove.adcs-export/1";

    internal const string Certificates = "certificates";
    internal const string Bindings = "bindings";
    private const int MaxNames = 200;
    private const int MaxText = 400;

    private static readonly string[] Statuses = ["issued", "revoked"];
    private static readonly string[] Reasons =
    [
        "unspecified", "keyCompromise", "cACompromise", "affiliationChanged", "superseded", "cessationOfOperation",
        "certificateHold", "removeFromCRL", "privilegeWithdrawn", "aACompromise",
    ];
    private static readonly string[] Roles = ["serverLeaf", "clientLeaf", "intermediate", "root"];

    internal static readonly ExportLayout Layout = new(Schema, ["schema", "exportedAt"], new Dictionary<string, IReadOnlyList<ExportColumn>>(StringComparer.Ordinal)
    {
        [Certificates] =
        [
            new("caName", Required: true), new("requestId"), new("serialNumber", Required: true), new("sha256", Required: true),
            new("subjectCommonName"), new("subject"), new("subjectAlternativeNames", IsList: true), new("issuerCommonName"), new("issuer"), new("issuerSha256"),
            new("subjectKeyAlgorithm"), new("subjectKeyBits"), new("subjectKeyParameters"), new("signatureAlgorithm"),
            new("notBefore"), new("notAfter"), new("template"), new("status"), new("revokedAt"), new("revocationReason"),
        ],
        [Bindings] = [new("sha256", Required: true), new("hostname", Required: true), new("port"), new("role", Required: true)],
    });

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["application/json", "text/csv"],
        RecordKinds = [RecordKinds.Certificate, RecordKinds.CertificateUse],
        EvidenceStates = [EvidenceState.Declared],
        IdStrategy = "Certificate key from CA name and serial number, binding key from fingerprint, host, port and role. Revision is a digest of the exported fields, including revocation.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read permission on the certification authority, for the export only. Nothing connects to the authority.",
        HealthCheck = "Layout validation of every file. Freshness follows from exportedAt.",
        FieldAllowlist = Layout.FieldAllowlist,
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>Settings for a CSV file: the envelope fields <c>schema</c> and <c>exportedAt</c>, and the <c>table</c> it holds.</summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ExportEnvelope.Validate(Layout, config, (_, _) => false);

    public IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default) =>
        ExportFile.ReadAsync(Layout, envelope => new Mapper(envelope.RequireUtc("exportedAt")), content, manifest, limits, resumeAfterOffset, cancellationToken);

    private sealed class Mapper(DateTimeOffset exportedAt) : IExportMapper
    {
        public void Inspect(string table, JsonElement row) { }

        public IEnumerable<(string Locator, RowRejection Rejection)> Gaps() => [];

        public NormalizedRecord Map(string table, FieldReader row, string locator) => table == Bindings ? Binding(row, locator) : Certificate(row, locator);

        private CertificateRecord Certificate(FieldReader row, string locator)
        {
            var authority = row.RequiredText("caName", 200);
            var serial = RequiredHex(row, "serialNumber", 1);
            var requestId = row.Integer("requestId", 1, allowText: true);
            var (subject, issuer) = (ExportFile.Text(row, "subject", 1000), ExportFile.Text(row, "issuer", 1000));
            var status = ExportFile.OneOf(row, "status", Statuses);
            var revokedAt = ExportFile.Time(row, "revokedAt")?.Utc;
            var reason = ExportFile.OneOf(row, "revocationReason", Reasons);
            if (status != "revoked" && (revokedAt is not null || reason is not null))
                throw RowRejectedException.Invalid("status", "is not 'revoked', although the row has revocation details");

            var record = new CertificateRecord
            {
                NativeKey = $"{authority}/{serial}",
                SourceRevision = "",
                RevisionMethod = "digest",
                ObservedAt = exportedAt,
                ContentDigest = "",
                RowLocator = locator,
                Sha256 = RequiredHex(row, "sha256"),
                SubjectCommonName = ExportFile.Text(row, "subjectCommonName", MaxText),
                SubjectAlternativeNames = row.Texts("subjectAlternativeNames", MaxNames),
                IssuerCommonName = ExportFile.Text(row, "issuerCommonName", MaxText),
                IssuerSha256 = Hex(row, "issuerSha256"),
                SerialNumber = serial,
                NotBefore = ExportFile.Time(row, "notBefore")?.Utc,
                NotAfter = ExportFile.Time(row, "notAfter")?.Utc,
                SubjectKeyAlgorithm = ExportFile.Text(row, "subjectKeyAlgorithm", MaxText),
                SubjectKeyBits = (int?)row.Integer("subjectKeyBits", 1, 1_000_000, allowText: true),
                SubjectKeyParameters = ExportFile.Text(row, "subjectKeyParameters", MaxText),
                SignatureAlgorithm = ExportFile.Text(row, "signatureAlgorithm", MaxText),
                Template = ExportFile.Text(row, "template", MaxText),
                Origin = "issued",
                EvidenceState = EvidenceState.Declared,
            };
            if (record.NotAfter < record.NotBefore) throw RowRejectedException.Invalid("notAfter", "is earlier than 'notBefore'");

            // The shared record has no field for these. They stay readable here, and the digest covers them.
            void Keep(string name, string? value) { if (value is not null) row.Uncertainty.Add($"{name}: {value} (kept as text, the record has no field for it)"); }
            Keep("caName", authority);
            Keep("requestId", requestId?.ToString(CultureInfo.InvariantCulture));
            Keep("subject", subject);
            Keep("issuer", issuer);
            row.Uncertainty.Add(status switch
            {
                null => "revocation: the export does not state whether the certificate was revoked",
                "issued" => "revocation: the authority had no revocation on record at the time of the export",
                _ => $"revocation: revoked by the authority, date {revokedAt?.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture) ?? "not stated"}, reason {reason ?? "not stated"}",
            });
            foreach (var (name, absent) in new[] { ("notAfter", record.NotAfter is null), ("subjectKeyAlgorithm", record.SubjectKeyAlgorithm is null), ("subjectKeyBits", record.SubjectKeyBits is null), ("signatureAlgorithm", record.SignatureAlgorithm is null) })
                if (absent) row.Uncertainty.Add($"{name}: not stated");
            row.Uncertainty.Add("binding: the authority's record does not say where this certificate is deployed or used");

            var digest = Canonical.Digest(("kind", RecordKinds.Certificate), ("nativeKey", record.NativeKey), ("sha256", record.Sha256),
                ("subjectCommonName", record.SubjectCommonName), ("subjectAlternativeNames", record.SubjectAlternativeNames),
                ("issuerCommonName", record.IssuerCommonName), ("issuerSha256", record.IssuerSha256), ("serialNumber", record.SerialNumber),
                ("notBefore", record.NotBefore), ("notAfter", record.NotAfter), ("subjectKeyAlgorithm", record.SubjectKeyAlgorithm),
                ("subjectKeyBits", record.SubjectKeyBits), ("subjectKeyParameters", record.SubjectKeyParameters), ("signatureAlgorithm", record.SignatureAlgorithm),
                ("template", record.Template), ("origin", record.Origin), ("evidenceState", record.EvidenceState), ("caName", authority), ("requestId", requestId),
                ("subject", subject), ("issuer", issuer), ("status", status), ("revokedAt", revokedAt), ("revocationReason", reason));
            return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = row.Uncertainty };
        }

        private CertificateUseRecord Binding(FieldReader row, string locator)
        {
            var (sha256, host) = (RequiredHex(row, "sha256"), row.RequiredText("hostname", 253));
            var port = (int?)row.Integer("port", 1, 65535, allowText: true);
            var role = ExportFile.OneOf(row, "role", Roles) ?? throw RowRejectedException.Missing("role");
            if (port is null) row.Uncertainty.Add("port: not stated");
            row.Uncertainty.Add("binding: stated by the export, not observed in use");
            var record = new CertificateUseRecord
            {
                NativeKey = FormattableString.Invariant($"{sha256}/{host.ToLowerInvariant()}/{port}/{role}"),
                SourceRevision = "",
                RevisionMethod = "digest",
                ObservedAt = exportedAt,
                ContentDigest = "",
                RowLocator = locator,
                Sha256 = sha256,
                Role = role,
                Hostname = host,
                Port = port,
                EvidenceState = EvidenceState.Declared,
                Method = ObservationMethod.Statement,
                Uncertainty = row.Uncertainty,
            };
            var digest = Canonical.Digest(("kind", RecordKinds.CertificateUse), ("nativeKey", record.NativeKey), ("sha256", sha256), ("role", role),
                ("hostname", host), ("port", port), ("evidenceState", record.EvidenceState), ("method", record.Method));
            return record with { SourceRevision = digest, ContentDigest = digest };
        }

        private static string RequiredHex(FieldReader row, string name, int minDigits = 64, int maxDigits = 64) =>
            Hex(row, name, minDigits, maxDigits) ?? throw RowRejectedException.Missing(name);

        private static string? Hex(FieldReader row, string name, int minDigits = 64, int maxDigits = 64)
        {
            if (ExportFile.Text(row, name, 200) is not { } text) return null;
            return text.Length >= minDigits && text.Length <= maxDigits && text.All(char.IsAsciiHexDigit) ? text.ToLowerInvariant()
                : throw RowRejectedException.Invalid(name, minDigits == 64 ? "is not a SHA-256 fingerprint of 64 hexadecimal digits" : "is not a hexadecimal number");
        }
    }
}
