using System.Globalization;
using Cove.Domain.Vocabulary;

namespace Cove.Reporting;

public static class ReportFormats
{
    public const string Pdf = "pdf";
    public const string Xlsx = "xlsx";
    public const string Csv = "csv";
    public const string Json = "json";

    public static string ContentType(string format) => format switch
    {
        Pdf => "application/pdf",
        Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        // A CSV report is an archive: one plain CSV per table plus metadata.json, so nothing foreign is put inside a CSV.
        Csv => "application/zip",
        Json => "application/json",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    internal static string FileSuffix(string format) => format switch
    {
        Pdf => ".pdf",
        Xlsx => ".xlsx",
        Csv => "-csv.zip",
        Json => ".json",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}

public static class ReportKinds
{
    public const string ExecutiveReadiness = "executiveReadiness";
    public const string OwnerActions = "ownerActions";
    public const string EvidenceRegister = "evidenceRegister";
    public const string Certificates = "certificates";
    public const string Suppliers = "suppliers";
    public const string Exceptions = "exceptions";
    public const string DataQuality = "dataQuality";
    public const string ConnectorHealth = "connectorHealth";
    public const string BaselineComparison = "baselineComparison";
    public const string Inventory = "inventory";
    public const string MigrationPlan = "migrationPlan";
    public const string FederalPlan = "federalPlan";
    public const string FederalInventory = "federalInventory";
    public const string ProtocolRegister = "protocolRegister";
    public const string CertificateRegister = "certificateRegister";
}

/// <summary>Who may request and download a kind. Aggregate kinds never carry per-record detail, whoever asks for them.</summary>
public static class ReportAudience
{
    public const string Aggregate = "aggregate";
    public const string Detail = "detail";
}

public sealed record ReportKindInfo(string Kind, string Title, string Description, IReadOnlyList<string> Formats, string Audience);

public static class ReportCatalog
{
    private static readonly string[] Summary = [ReportFormats.Pdf, ReportFormats.Json];
    private static readonly string[] Tabular = [ReportFormats.Xlsx, ReportFormats.Csv, ReportFormats.Json];
    private static readonly string[] Every = [ReportFormats.Pdf, ReportFormats.Xlsx, ReportFormats.Csv, ReportFormats.Json];

    public static readonly IReadOnlyList<ReportKindInfo> All =
    [
        new(ReportKinds.ExecutiveReadiness, "Executive readiness", "One front page for leaders: how many servers accept quantum-safe key exchange, certificates, biggest risks, cost, finish dates and what is not known. The figures behind it follow.", Summary, ReportAudience.Aggregate),
        new(ReportKinds.BaselineComparison, "Baseline comparison", "Two dated snapshots compared: what is seen now and was not before, changed policies, and connections that behave differently.", Summary, ReportAudience.Aggregate),
        new(ReportKinds.OwnerActions, "Owner action list", "Findings in priority order with owner, corrective work, due dates and reasons for review. Work without a finding follows.", Tabular, ReportAudience.Detail),
        new(ReportKinds.EvidenceRegister, "Technical evidence register", "Every connection in the window with its evidence ID, and the scan results of each server address, untested ones included.", Tabular, ReportAudience.Detail),
        new(ReportKinds.Certificates, "Certificate usage and expiry", "Every known certificate: its key and signature, when it ends and where it was seen in use.", Tabular, ReportAudience.Detail),
        new(ReportKinds.Suppliers, "Supplier response tracker", "Release-specific supplier statements, commitments and follow-up dates.", Tabular, ReportAudience.Detail),
        new(ReportKinds.Exceptions, "Risk exceptions", "Risks accepted for a limited time, with the result that stands behind each, and systems left out of scope.", Tabular, ReportAudience.Detail),
        new(ReportKinds.DataQuality, "Data quality", "Connections that match no system, refused rows and how late each data source delivers.", Tabular, ReportAudience.Detail),
        new(ReportKinds.ConnectorHealth, "Connector health", "Each data source: its status, how fresh it is, what still waits and how its last delivery ended.", Tabular, ReportAudience.Detail),
        new(ReportKinds.Inventory, "Inventory export", "Versioned JSON inventory with relationship and evidence IDs (cove.inventory-export/1).", [ReportFormats.Json], ReportAudience.Detail),
        new(ReportKinds.MigrationPlan, "Migration plan", "Dated plan: obligations and pending scope, governance, coverage, risk ordering, shared upgrades, separate TLS, key exchange and signature milestones, staffing and cost, pilots, training and what is unresolved.", Every, ReportAudience.Detail),
        new(ReportKinds.FederalPlan, "Federal migration plan", "The migration plan in the nine parts OMB M-26-15 requires. Each missing part is named, with where to record it.", Every, ReportAudience.Detail),
        new(ReportKinds.FederalInventory, "Federal cryptographic inventory", "One row for each system and quantum-vulnerable algorithm, with the items OMB M-23-02 lists. Missing items are counted at the top.", Tabular, ReportAudience.Detail),
        new(ReportKinds.ProtocolRegister, "Protocol and cipher suite register", "Protocols and cipher suites in use, with purpose and place, for PCI DSS requirement 12.3.3.", Tabular, ReportAudience.Detail),
        new(ReportKinds.CertificateRegister, "Certificate and device register", "Certificates and the devices that present them, critical or important functions first, for the EU rules under DORA.", Tabular, ReportAudience.Detail),
    ];

    public static ReportKindInfo? Find(string? kind) => All.FirstOrDefault(k => k.Kind == kind);

    /// <summary>Built from the catalog and the server-issued job number only; nothing a user or an import supplied can reach a file name.</summary>
    public static string FileName(string kind, string format, long number)
    {
        var info = Find(kind) ?? throw new ArgumentOutOfRangeException(nameof(kind));
        var slug = string.Concat(info.Kind.Select(c => char.IsAsciiLetterUpper(c) ? "-" + char.ToLowerInvariant(c) : c.ToString()));
        return $"cove-{slug}-rpt-{number.ToString("D6", CultureInfo.InvariantCulture)}{ReportFormats.FileSuffix(format)}";
    }

    private static readonly Dictionary<string, string[]> FilterNames = new(StringComparer.Ordinal)
    {
        [ReportKinds.OwnerActions] = ["status", "serviceId", "purpose", "result", "overdue"],
        [ReportKinds.EvidenceRegister] = ["serviceId", "segmentId", "classification", "completion", "clientRelease", "process", "selectedGroup", "matchStatus"],
        [ReportKinds.Certificates] = ["search", "expiringWithinDays"],
        [ReportKinds.Suppliers] = ["search"],
        [ReportKinds.Exceptions] = ["status"],
    };

    public static IReadOnlyList<string> Filters(string kind) => FilterNames.GetValueOrDefault(kind) ?? [];

    /// <summary>Checks filters against the kind's allowlist, drops empty ones and applies the documented default. Refuses anything else.</summary>
    public static SortedDictionary<string, string> NormalizeFilters(string kind, IReadOnlyDictionary<string, string?>? filters)
    {
        var allowed = Filters(kind);
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, raw) in filters ?? new Dictionary<string, string?>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!allowed.Contains(name, StringComparer.Ordinal))
                throw ReportException.Invalid("invalid_filter", allowed.Count == 0 ? "This report kind takes no filters." : "This report kind accepts only these filters: " + string.Join(", ", allowed) + ".");
            var value = raw.Trim();
            var ok = value.Length <= 400 && !value.Any(char.IsControl) && name switch
            {
                "serviceId" or "segmentId" => Guid.TryParse(value, out _),
                "overdue" => value is "true" or "false",
                "expiringWithinDays" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= 36500,
                "classification" => value is CryptoClass.Classical or CryptoClass.Hybrid or CryptoClass.PostQuantum or CryptoClass.Unknown,
                "completion" => HandshakeCompletion.All.Contains(value),
                "matchStatus" => value is MatchStatus.Matched or MatchStatus.Unresolved or MatchStatus.Ambiguous,
                _ => true,
            };
            if (!ok) throw ReportException.Invalid("invalid_filter", $"The value of the filter '{name}' is not valid.");
            result[name] = value;
        }
        // An action list is about open work unless the caller asks otherwise. The default is written into the report.
        if (kind == ReportKinds.OwnerActions) result.TryAdd("status", "active");
        return result;
    }
}

/// <summary>A refusal or terminal failure with a stable code. The message is safe to show.</summary>
public sealed class ReportException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public static ReportException Invalid(string code, string message) => new(code, 422, message);
}
