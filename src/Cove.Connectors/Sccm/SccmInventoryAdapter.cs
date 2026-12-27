using System.Globalization;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Adcs;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Sccm;

/// <summary>
/// Reads <c>cove.sccm-inventory/1</c>: rows exported from approved Configuration Manager hardware inventory views.
/// An installed product is never runtime use, and an inventory class without data is reported as a gap, not as
/// "nothing installed". See docs/connectors/sccm.md.
/// </summary>
public sealed class SccmInventoryAdapter : IFileAdapter
{
    public const string Kind = "sccm.inventory-export";
    public const string Schema = "cove.sccm-inventory/1";

    /// <summary>Row code for an inventory class without data. It is a gap in coverage and never means that nothing is installed.</summary>
    public const string ClassUnavailable = "inventory_class_unavailable";

    public const string OperatingSystemClass = "v_GS_OPERATING_SYSTEM";
    public const string InstalledSoftwareClass = "v_GS_INSTALLED_SOFTWARE";
    /// <summary>Not a Configuration Manager default. A site must define this inventory extension itself.</summary>
    public const string CryptoProviderClass = "v_GS_COVE_CRYPTO_PROVIDER";

    private const string Items = "items";
    private const string Collected = "collectedClasses";
    private const string Unavailable = "unavailableClasses";

    private static readonly string[] Classes = [OperatingSystemClass, InstalledSoftwareClass, CryptoProviderClass];
    private static readonly string[] ProductFields = ["groupId", "productName", "release", "publisher", "provider", "edition", "architecture", "installDate"];

    internal static readonly ExportLayout Layout = new(Schema, ["schema", "exportedAt", Collected, Unavailable],
        new Dictionary<string, IReadOnlyList<ExportColumn>>(StringComparer.Ordinal)
        {
            [Items] =
            [
                new("inventoryClass", Required: true), new("resourceId", Required: true), new("deviceName", Required: true), new("siteCode"), new("groupId"),
                new("productName"), new("release"), new("publisher"), new("provider"), new("edition"), new("architecture"), new("installDate"), new("lastInventoryAt"),
            ],
        });

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["application/json", "text/csv"],
        RecordKinds = [RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Installed],
        IdStrategy = "ResourceID, inventory class and GroupID (the instance number of the class on that device). Revision is a digest of the exported fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read-only access to the approved inventory views, for the export only. Nothing connects to the site database.",
        HealthCheck = "Layout validation of every file. Freshness follows from lastInventoryAt. Inventory classes without data are reported as rejected rows.",
        FieldAllowlist = Layout.FieldAllowlist,
    };

    public AdapterDescriptor Describe() => Descriptor;

    /// <summary>Settings for a CSV file: the envelope fields of the JSON document.</summary>
    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ExportEnvelope.Validate(Layout, config, (_, value) =>
        value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String && Classes.Contains(i.GetString())));

    public IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default) =>
        ExportFile.ReadAsync(Layout, envelope => new Mapper(envelope), content, manifest, limits, resumeAfterOffset, cancellationToken);

    private sealed class Mapper : IExportMapper
    {
        private readonly IReadOnlyList<string> _collected;
        private readonly IReadOnlyList<string> _unavailable;
        /// <summary>Per ResourceID, one bit for every class that has a row. Bounded by the record limit.</summary>
        private readonly SortedDictionary<long, int> _devices = [];

        public Mapper(ExportEnvelope envelope)
        {
            envelope.RequireUtc("exportedAt");
            _collected = envelope.List(Collected, Classes);
            _unavailable = envelope.List(Unavailable, Classes);
            if (_collected.Intersect(_unavailable).Any())
                throw new AdapterDocumentException(ErrorCodes.InvalidValue, "An inventory class is listed both as collected and as unavailable.");
        }

        public void Inspect(string table, JsonElement row)
        {
            if (!row.TryGetProperty("inventoryClass", out var name) || name.ValueKind != JsonValueKind.String || Array.IndexOf(Classes, name.GetString()!.Trim()) is not (>= 0 and var index)) return;
            if (!row.TryGetProperty("resourceId", out var id) || ResourceId(id) is not { } device) return;
            _devices[device] = _devices.GetValueOrDefault(device) | (1 << index);
        }

        private static long? ResourceId(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };

        public IEnumerable<(string Locator, RowRejection Rejection)> Gaps()
        {
            for (var index = 0; index < Classes.Length; index++)
            {
                var (name, bit) = (Classes[index], 1 << index);
                var locator = $"inventoryClass:{name}";
                if (_unavailable.Contains(name)) yield return (locator, Gap($"The export states that inventory class {name} was not collected."));
                else if (!_collected.Contains(name)) yield return (locator, Gap($"The export does not state whether inventory class {name} was collected."));
                else if (_devices.Values.All(seen => (seen & bit) == 0)) yield return (locator, Gap($"Inventory class {name} is listed as collected, but the export has no row for it."));
                else
                    foreach (var (device, _) in _devices.Where(d => (d.Value & bit) == 0))
                        yield return (FormattableString.Invariant($"{locator}/resourceId:{device}"), Gap($"The device has no row for inventory class {name}, although the class was collected."));
            }
        }

        private static RowRejection Gap(string finding) =>
            new(ClassUnavailable, finding + " What is installed is unknown. It does not mean that nothing is installed.", "inventoryClass");

        public NormalizedRecord Map(string table, FieldReader row, string locator)
        {
            var inventoryClass = ExportFile.OneOf(row, "inventoryClass", Classes) ?? throw RowRejectedException.Missing("inventoryClass");
            if (_unavailable.Contains(inventoryClass)) throw RowRejectedException.Invalid("inventoryClass", "is listed as unavailable, although the export has a row for it");
            var device = row.RequiredInteger("resourceId", 1, allowText: true);
            var host = row.RequiredText("deviceName", 255);
            // An outer join from the device list gives such a row for a device without inventory.
            if (!ProductFields.Any(f => row.Has(f)))
                throw new RowRejectedException(ClassUnavailable, "The device returned no data for this inventory class. What is installed is unknown. It does not mean that nothing is installed.", "productName");

            var group = row.RequiredInteger("groupId", 0, allowText: true);
            var product = row.RequiredText("productName", 200);
            var release = ExportFile.Text(row, "release", 100);
            if (release is not null && (release.IndexOfAny(['*', '<', '>', '~', '^', '|']) >= 0 || release.EndsWith(".x", StringComparison.OrdinalIgnoreCase)))
                throw RowRejectedException.Invalid("release", "is a range. An exact release is required");
            if (release is null) row.Uncertainty.Add("release: the inventory does not state a version");
            var inventoried = ExportFile.Time(row, "lastInventoryAt");
            if (inventoried is null) row.Uncertainty.Add("observedAt: the export does not state when the device last reported inventory");

            var attributes = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["category"] = inventoryClass switch { OperatingSystemClass => "operatingSystem", CryptoProviderClass => "cryptographicProvider", _ => "product" },
                ["inventoryClass"] = inventoryClass,
                ["deviceId"] = device.ToString(CultureInfo.InvariantCulture),
            };
            foreach (var name in new[] { "publisher", "provider", "edition", "architecture", "siteCode" })
                if (ExportFile.Text(row, name, 200) is { } value) attributes[name] = value;
            if (inventoried is { } at) attributes["lastInventoryAt"] = ExportFile.UtcText(at.Utc, row.RequiredText("lastInventoryAt"));
            if (ExportFile.Text(row, "installDate", 64) is { } installed)
            {
                // The source column is free text that installers fill in, so an unusable date must not cost the whole row.
                if (DateOnly.TryParseExact(installed, ["yyyy-MM-dd", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    attributes["installDate"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                else row.Uncertainty.Add("installDate: withheld because the source value is not a date in the form yyyy-MM-dd or yyyyMMdd");
            }
            row.Uncertainty.Add("runtime: inventory shows an installation only. It does not show that the product runs or which cryptography it uses");

            var record = new EvidenceFactRecord
            {
                NativeKey = FormattableString.Invariant($"{device}/{inventoryClass}/{group}"),
                SourceRevision = "",
                RevisionMethod = "digest",
                ObservedAt = inventoried?.Utc,
                OriginalOffset = inventoried?.Offset,
                ContentDigest = "",
                RowLocator = locator,
                FactKind = FactKinds.SoftwareInstall,
                SubjectType = FactSubjects.Asset,
                SubjectKey = host,
                Product = product,
                Release = release,
                Attributes = attributes,
                EvidenceState = EvidenceState.Installed,
                Uncertainty = row.Uncertainty,
            };
            var digest = Canonical.Digest(("kind", RecordKinds.EvidenceFact), ("nativeKey", record.NativeKey), ("factKind", record.FactKind),
                ("subjectType", record.SubjectType), ("subjectKey", host), ("product", product), ("release", release),
                ("attributes", attributes.Select(a => $"{a.Key}:{a.Value}")), ("evidenceState", record.EvidenceState));
            return record with { SourceRevision = digest, ContentDigest = digest };
        }
    }
}
