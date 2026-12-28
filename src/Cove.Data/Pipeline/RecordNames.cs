using Cove.Domain.Normalized;

namespace Cove.Data.Pipeline;

/// <summary>What a person calls a record, for the check of a file before it is saved.</summary>
public static class RecordNames
{
    /// <summary>The code of the outcome rows that hold the names. They are not diagnostics and are left out of the row list.</summary>
    public const string Code = "would_add";
    public const int Kept = 10;

    public static string Of(NormalizedRecord record)
    {
        var name = record switch
        {
            SystemRecord r => r.Name,
            ServiceRecord r => r.Name,
            AssetRecord r => r.Name,
            ServiceSegmentRecord r => r.Name,
            DeploymentRecord r => Join(r.Product, r.Release),
            FlowRecord r => $"{r.SourceAddress ?? r.Computer} to {Place(r.Sni ?? r.DestinationAddress, r.DestinationPort)}",
            ScanResultRecord r => Place(r.TargetHostname ?? r.TargetAddress, r.Port),
            CipherInventoryRecord r => Place(r.TargetHostname ?? r.TargetAddress, r.Port),
            CertificateRecord r => r.SubjectCommonName ?? r.SubjectAlternativeNames.FirstOrDefault() ?? r.SerialNumber,
            CertificateUseRecord r => Place(r.Hostname, r.Port),
            BomDocumentRecord r => Join(r.RootName, r.RootVersion),
            BomComponentRecord r => Join(r.Name, r.Version),
            SupplierStatementRecord r => $"{r.Supplier}: {Join(r.Product, r.Release)}",
            EvidenceFactRecord { FactKind: FactKinds.VpnTunnel } r => $"{r.SubjectKey}: {r.Attributes.GetValueOrDefault("tunnelName")}",
            EvidenceFactRecord { FactKind: FactKinds.CryptographicKey } r => r.Attributes.GetValueOrDefault("keyName"),
            EvidenceFactRecord { FactKind: FactKinds.InstalledCertificate } r => $"{r.Attributes.GetValueOrDefault("subjectCommonName") ?? "Certificate " + r.SubjectKey} on {r.Attributes["machine"]}",
            EvidenceFactRecord r => r.Product is { } product && product != r.SubjectKey ? $"{r.SubjectKey}: {Join(product, r.Release)}" : r.SubjectKey,
            EndpointReportRecord r => r.Computer,
            CaptureHealthRecord r => r.Computer,
            UpstreamPolicyRecord r => r.PolicyName,
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(name)) name = "No name in the file";
        return name.Length <= 200 ? name : name[..199] + "…";
    }

    private static string? Join(string? name, string? version) => version is null ? name : $"{name} {version}";
    private static string Place(string? host, int? port) => port is null ? host ?? "an unnamed server" : $"{host ?? "an unnamed server"}:{port}";
}
