using System.Globalization;
using System.Net;
using System.Text.Json;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Cmdb;

/// <summary>Maps ServiceNow-native rows. Reports the site a row states and never decides which site it belongs to.</summary>
internal sealed class CmdbRowMapper(string? documentSite)
{
    private const int MaxListItems = 64;

    public static readonly IReadOnlyList<string> FieldAllowlist =
    [
        "schema", "instance", "exportedAt", "complete", "site",
        .. CmdbCsvMapping.Tables.SelectMany(t => t.Value.Select(c => c.Type == "endpoints" ? c.Field + "[].{hostname,port,transport,protocol}" : c.Field)
            .Distinct(StringComparer.Ordinal).Select(f => $"{t.Key}.{f}")),
        "cmdb_ci_service.busines_criticality",
    ];

    public NormalizedRecord Map(string table, FieldReader row, string locator)
    {
        if (table == "service_segments") return Segment(row, locator);
        var key = Reference(row, "sys_id") ?? throw RowRejectedException.Missing("sys_id");
        return table switch
        {
            "cmdb_ci_business_app" => System(row, key, locator),
            "cmdb_ci_service" => Service(row, key, locator),
            "cmdb_ci" => Asset(row, key, locator),
            "cmdb_sam_sw_install" => Deployment(row, key, locator),
            "cmdb_rel_ci" => Relationship(row, key, locator),
            _ => throw new RowRejectedException(ErrorCodes.UnsupportedSchema, "The table is not mapped."),
        };
    }

    private SystemRecord System(FieldReader row, string key, string locator)
    {
        DateOnly? sensitivityEnd = null;
        if (row.Text("u_data_sensitivity_end_date") is { } date)
            sensitivityEnd = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : throw RowRejectedException.Invalid("u_data_sensitivity_end_date", "is not a date in the form yyyy-MM-dd");
        var record = new SystemRecord
        {
            NativeKey = key,
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            Name = row.RequiredText("name"),
            SystemClass = row.Text("sys_class_name"),
            Environment = row.Text("used_for"),
            Lifecycle = row.Text("install_status"),
            Criticality = row.Text("business_criticality"),
            HighValue = row.Boolean("u_high_value", allowText: true),
            DataSensitivityEndDate = sensitivityEnd,
            Owner = Owner(row),
            StatedSiteCode = StatedSite(row),
        };
        return Stamp(record, row, RecordDigest.System(record));
    }

    private ServiceRecord Service(FieldReader row, string key, string locator)
    {
        var application = Reference(row, "u_business_app");
        if (application is null) row.Uncertainty.Add("systemNativeKey: the service row does not name its business application");
        var record = new ServiceRecord
        {
            NativeKey = key,
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            Name = row.RequiredText("name"),
            SystemNativeKey = application,
            // The native service column is spelled "busines_criticality" in ServiceNow.
            BusinessImpact = row.Text("business_criticality") ?? row.Text("busines_criticality"),
            Environment = row.Text("used_for"),
            Lifecycle = row.Text("install_status"),
            Owner = Owner(row),
            StatedSiteCode = StatedSite(row),
        };
        return Stamp(record, row, RecordDigest.Service(record));
    }

    private AssetRecord Asset(FieldReader row, string key, string locator)
    {
        var address = row.Text("ip_address");
        if (address is not null && !IPAddress.TryParse(address, out _)) throw RowRejectedException.Invalid("ip_address", "is not an IP address");
        var record = new AssetRecord
        {
            NativeKey = key,
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            Name = row.RequiredText("name"),
            AssetClass = AssetClass(row),
            OperatingSystem = row.Text("os"),
            SystemNativeKey = Reference(row, "u_business_app"),
            ClientGroup = row.Text("u_client_group"),
            Hostnames = row.Text("fqdn") is { } fqdn ? [fqdn] : [],
            Addresses = address is null ? [] : [address],
            Endpoints = [.. row.Objects("u_endpoints", MaxListItems).Select(e => Endpoint(e, "hostname", "port", "transport", "protocol"))],
            StatedSiteCode = StatedSite(row),
        };
        return Stamp(record, row, RecordDigest.Asset(record));
    }

    /// <summary>A 64-digit hex SHA-256 of the installed artifact, normalized to "sha256:...". Anything else is left unknown.</summary>
    private static string? ArtifactDigest(FieldReader row)
    {
        var text = row.Text("u_artifact_sha256")?.Trim().ToLowerInvariant();
        if (text is null) return null;
        if (text.StartsWith("sha256:", StringComparison.Ordinal)) text = text[7..];
        if (text.Length == 64 && text.All(Uri.IsHexDigit)) return "sha256:" + text;
        row.Uncertainty.Add("artifactDigest: the inventory value is not a SHA-256 digest");
        return null;
    }

    private static DeploymentRecord Deployment(FieldReader row, string key, string locator)
    {
        var release = row.Text("version");
        if (release is null) row.Uncertainty.Add("release: the inventory does not state a version");
        var processes = row.Texts("u_process_names", MaxListItems);
        if (processes.Count == 0) row.Uncertainty.Add("processNames: the inventory does not state which processes this product runs as");
        var record = new DeploymentRecord
        {
            NativeKey = key,
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            AssetNativeKey = RequiredReference(row, "installed_on"),
            Product = row.RequiredText("display_name"),
            Release = release,
            Provider = row.Text("publisher"),
            ProcessNames = processes,
            EvidenceState = EvidenceState.Installed,
            ArtifactDigest = ArtifactDigest(row),
        };
        return Stamp(record, row, RecordDigest.Deployment(record));
    }

    private static RelationshipRecord Relationship(FieldReader row, string key, string locator)
    {
        var record = new RelationshipRecord
        {
            NativeKey = key,
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            ParentNativeKey = RequiredReference(row, "parent"),
            ChildNativeKey = RequiredReference(row, "child"),
            RelationType = Display(row, "type") ?? throw RowRejectedException.Missing("type"),
        };
        return Stamp(record, row, RecordDigest.Relationship(record));
    }

    private static ServiceSegmentRecord Segment(FieldReader row, string locator)
    {
        var service = RequiredReference(row, "service");
        var sequence = (int)row.RequiredInteger("sequence", 1, 1000, allowText: true);
        var initiator = Reference(row, "initiator_ci");
        var group = row.Text("initiator_client_group");
        if (initiator is null && group is null) throw RowRejectedException.Missing("initiator_ci");
        if (initiator is not null && group is not null)
            throw RowRejectedException.Invalid("initiator_client_group", "must be empty when initiator_ci is set");
        var record = new ServiceSegmentRecord
        {
            NativeKey = $"{service}/segment/{sequence}",
            SourceRevision = "",
            RevisionMethod = "",
            ContentDigest = "",
            RowLocator = locator,
            ServiceNativeKey = service,
            Sequence = sequence,
            Name = row.RequiredText("name"),
            InitiatorAssetNativeKey = initiator,
            InitiatorClientGroup = group,
            TargetAssetNativeKey = RequiredReference(row, "target_ci"),
            TargetEndpoint = Endpoint(row, "target_hostname", "target_port", "target_transport", "target_protocol"),
            CustomerResponsibility = row.Text("customer_responsibility"),
            ProviderResponsibility = row.Text("provider_responsibility"),
        };
        return Stamp(record, row, RecordDigest.ServiceSegment(record));
    }

    private static T Stamp<T>(T record, FieldReader row, string digest) where T : NormalizedRecord
    {
        DateTimeOffset? observedAt = null;
        string? offset = null;
        if (row.Text("sys_updated_on") is not { } updated) row.Uncertainty.Add("observedAt: the row does not state when it was last updated");
        else if (SourceTime.TryParseServiceNow(updated, out var parsed, out offset)) observedAt = parsed;
        else throw RowRejectedException.Invalid("sys_updated_on", "is not a UTC time in the form yyyy-MM-dd HH:mm:ss");
        var revision = row.Integer("sys_mod_count", allowText: true);
        return record with
        {
            SourceRevision = revision?.ToString(CultureInfo.InvariantCulture) ?? digest,
            RevisionMethod = revision is null ? "digest" : "source",
            RevisionOrder = revision,
            ObservedAt = observedAt,
            OriginalOffset = offset,
            ContentDigest = digest,
            Uncertainty = row.Uncertainty,
        };
    }

    private static EndpointSpec Endpoint(FieldReader row, string host, string port, string transport, string protocol) =>
        new(row.Text(host), (int)row.RequiredInteger(port, 1, 65535, allowText: true), row.RequiredText(transport).ToUpperInvariant(), row.Text(protocol));

    private static OwnerRef? Owner(FieldReader row)
    {
        var (name, reference, group) = (DisplayOnly(row, "owned_by"), Reference(row, "owned_by"), Display(row, "support_group"));
        if (name is null && reference is null) row.Uncertainty.Add("owner: the row does not name an owner");
        return name is null && reference is null && group is null ? null : new OwnerRef(name, reference, group);
    }

    /// <summary>The row's own site code wins, then the export's. A location name is used only when neither exists.</summary>
    private string? StatedSite(FieldReader row) => row.Text("u_site") ?? documentSite ?? Display(row, "location");

    // ServiceNow writes a reference as its sys_id, or as {"value": sys_id, "display_value": name}.
    private static string? Reference(FieldReader row, string name) =>
        row.KindOf(name) == JsonValueKind.Object ? row.Object(name)!.Text("value") : row.Text(name);

    private static string RequiredReference(FieldReader row, string name) => Reference(row, name) ?? throw RowRejectedException.Missing(name);

    private static string? DisplayOnly(FieldReader row, string name) =>
        row.KindOf(name) == JsonValueKind.Object ? row.Object(name)!.Text("display_value") : null;

    private static string? Display(FieldReader row, string name) => DisplayOnly(row, name) ?? Reference(row, name);

    private static string? AssetClass(FieldReader row)
    {
        var native = row.Text("sys_class_name");
        string? mapped = native switch
        {
            null => null,
            "cmdb_ci_computer" or "cmdb_ci_pc_hardware" => "workstation",
            "cmdb_ci_server" or "cmdb_ci_win_server" or "cmdb_ci_linux_server" or "cmdb_ci_unix_server" => "server",
            "u_cmdb_ci_gateway" => "gateway",
            "cmdb_ci_lb" or "cmdb_ci_lb_appliance" or "cmdb_ci_lb_bigip" => "loadBalancer",
            _ when native.StartsWith("cmdb_ci_db_", StringComparison.Ordinal) => "database",
            _ => "other",
        };
        if (mapped is null or "other") row.Uncertainty.Add("assetClass: the CMDB class is absent or has no specific mapping");
        return mapped;
    }
}
