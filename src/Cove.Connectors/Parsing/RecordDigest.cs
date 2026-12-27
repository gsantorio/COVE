using Cove.Domain.Normalized;

namespace Cove.Connectors.Parsing;

/// <summary>
/// Content digests over mapped fields in a fixed order. Delivery details (event ID, revision, locator) and
/// uncertainty wording are left out, so the same content always has the same digest. Append new fields at the end.
/// </summary>
public static class RecordDigest
{
    public static string Flow(FlowRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Flow), ("nativeKey", r.NativeKey), ("computer", r.Computer), ("observedAt", r.ObservedAt),
        ("firstSeen", r.FirstSeen), ("lastSeen", r.LastSeen), ("sourceAddress", r.SourceAddress), ("sourcePort", r.SourcePort),
        ("destinationAddress", r.DestinationAddress), ("destinationPort", r.DestinationPort), ("transport", r.Transport),
        ("protocol", r.Protocol), ("protocolVersion", r.ProtocolVersion), ("sni", r.Sni), ("alpn", r.Alpn),
        ("connectionState", r.ConnectionState), ("cipherSuiteId", r.CipherSuiteId), ("cipherSuiteName", r.CipherSuiteName),
        ("selectedGroup", r.SelectedGroup), ("selectedGroupId", r.SelectedGroupId), ("keyExchange", r.KeyExchange),
        ("encryption", r.Encryption), ("keyBits", r.KeyBits), ("authentication", r.Authentication),
        ("handshakeSignature", r.HandshakeSignature), ("certificateSha256", r.CertificateSha256),
        ("sourceProcess", Process(r.SourceProcess)), ("destinationProcess", Process(r.DestinationProcess)),
        ("handshakeCompletion", r.HandshakeCompletion), ("peerVerification", r.PeerVerification),
        ("observedRole", r.ObservedRole), ("captureQuality", r.CaptureQuality), ("evidenceState", r.EvidenceState),
        ("method", r.Method));

    public static string EndpointReport(EndpointReportRecord r) => Canonical.Digest(
        ("kind", RecordKinds.EndpointReport), ("nativeKey", r.NativeKey), ("computer", r.Computer), ("observedAt", r.ObservedAt),
        ("provider", r.Provider), ("reportKind", r.ReportKind), ("result", r.Result), ("success", r.Success),
        ("peerVerified", r.PeerVerified), ("peer", r.Peer), ("port", r.Port), ("protocol", r.Protocol), ("cipher", r.Cipher),
        ("selectedGroup", r.SelectedGroup), ("signatureScheme", r.SignatureScheme), ("captureQuality", r.CaptureQuality));

    public static string CaptureHealth(CaptureHealthRecord r, IReadOnlyList<string> counterOrder) => Canonical.Digest(
        ("kind", RecordKinds.CaptureHealth), ("nativeKey", r.NativeKey), ("computer", r.Computer), ("observedAt", r.ObservedAt),
        ("captureSource", r.CaptureSource), ("status", r.Status), ("processStatus", r.ProcessStatus),
        ("startedAt", r.StartedAt), ("stoppedAt", r.StoppedAt),
        ("counters", counterOrder.Where(r.Counters.ContainsKey).Select(name => FormattableString.Invariant($"{name}:{r.Counters[name]}"))));

    public static string UpstreamPolicy(UpstreamPolicyRecord r) => Canonical.Digest(
        ("kind", RecordKinds.UpstreamPolicy), ("nativeKey", r.NativeKey), ("computer", r.Computer), ("observedAt", r.ObservedAt),
        ("runId", r.RunId), ("flowId", r.FlowId), ("endpointEventId", r.EndpointEventId), ("policyName", r.PolicyName),
        ("status", r.Status), ("issueCount", r.IssueCount), ("issues", r.Issues));

    public static string System(SystemRecord r) => Canonical.Digest(
        ("kind", RecordKinds.System), ("nativeKey", r.NativeKey), ("name", r.Name), ("systemClass", r.SystemClass),
        ("environment", r.Environment), ("lifecycle", r.Lifecycle), ("criticality", r.Criticality), ("highValue", r.HighValue),
        ("dataSensitivityEndDate", r.DataSensitivityEndDate), ("ownerName", r.Owner?.Name), ("ownerReference", r.Owner?.Reference),
        ("supportGroup", r.Owner?.SupportGroup), ("statedSiteCode", r.StatedSiteCode));

    public static string Service(ServiceRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Service), ("nativeKey", r.NativeKey), ("name", r.Name), ("systemNativeKey", r.SystemNativeKey),
        ("businessImpact", r.BusinessImpact), ("environment", r.Environment), ("lifecycle", r.Lifecycle),
        ("ownerName", r.Owner?.Name), ("ownerReference", r.Owner?.Reference), ("supportGroup", r.Owner?.SupportGroup),
        ("statedSiteCode", r.StatedSiteCode));

    public static string Asset(AssetRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Asset), ("nativeKey", r.NativeKey), ("name", r.Name), ("assetClass", r.AssetClass),
        ("operatingSystem", r.OperatingSystem), ("systemNativeKey", r.SystemNativeKey), ("clientGroup", r.ClientGroup),
        ("hostnames", r.Hostnames), ("addresses", r.Addresses), ("endpoints", r.Endpoints.Select(Endpoint)),
        ("statedSiteCode", r.StatedSiteCode));

    public static string Deployment(DeploymentRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Deployment), ("nativeKey", r.NativeKey), ("assetNativeKey", r.AssetNativeKey), ("product", r.Product),
        ("release", r.Release), ("provider", r.Provider), ("processNames", r.ProcessNames), ("evidenceState", r.EvidenceState),
        ("artifactDigest", r.ArtifactDigest));

    public static string Relationship(RelationshipRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Relationship), ("nativeKey", r.NativeKey), ("parentNativeKey", r.ParentNativeKey),
        ("childNativeKey", r.ChildNativeKey), ("relationType", r.RelationType));

    public static string ServiceSegment(ServiceSegmentRecord r) => Canonical.Digest(
        ("kind", RecordKinds.ServiceSegment), ("nativeKey", r.NativeKey), ("serviceNativeKey", r.ServiceNativeKey),
        ("sequence", r.Sequence), ("name", r.Name), ("initiatorAssetNativeKey", r.InitiatorAssetNativeKey),
        ("initiatorClientGroup", r.InitiatorClientGroup), ("targetAssetNativeKey", r.TargetAssetNativeKey),
        ("targetEndpoint", Endpoint(r.TargetEndpoint)), ("customerResponsibility", r.CustomerResponsibility),
        ("providerResponsibility", r.ProviderResponsibility));

    public static string Certificate(CertificateRecord r) => Canonical.Digest(
        ("kind", RecordKinds.Certificate), ("nativeKey", r.NativeKey), ("sha256", r.Sha256), ("subjectCommonName", r.SubjectCommonName),
        ("subjectAlternativeNames", r.SubjectAlternativeNames), ("issuerCommonName", r.IssuerCommonName), ("serialNumber", r.SerialNumber),
        ("notBefore", r.NotBefore), ("notAfter", r.NotAfter), ("subjectKeyAlgorithm", r.SubjectKeyAlgorithm), ("subjectKeyBits", r.SubjectKeyBits),
        ("subjectKeyParameters", r.SubjectKeyParameters), ("signatureAlgorithm", r.SignatureAlgorithm), ("origin", r.Origin), ("evidenceState", r.EvidenceState));

    private static string Endpoint(EndpointSpec e) => FormattableString.Invariant($"{e.Hostname}|{e.Port}|{e.Transport}|{e.Protocol}");
    private static string? Process(ProcessRef? p) => p is null ? null : FormattableString.Invariant($"{p.Name}|{p.Path}|{p.Pid}");
}
