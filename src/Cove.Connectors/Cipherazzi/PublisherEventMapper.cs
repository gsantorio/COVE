using System.Globalization;
using System.Net;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Cipherazzi;

/// <summary>Validates one <c>cipherazzi.event/1</c> envelope and maps its type-specific payload.</summary>
internal sealed class PublisherEventMapper(AdapterLimits limits, IReadOnlySet<string>? expectedDatabases)
{
    private const int MaxConfirmations = 16;
    private const int MaxPolicyIssues = 16;

    private static readonly string[] HealthCounters =
    [
        "packets", "bytes", "capture_lost", "queue_lost", "storage_lost", "process_events_lost", "telemetry_lost",
        "truncated", "malformed", "unsupported", "flow_limit", "reassembly_limit", "active_flows", "buffered_bytes",
    ];

    public static readonly IReadOnlyList<string> FieldAllowlist =
    [
        "schema", "id", "database_id", "revision", "type", "timestamp_us", "computer", "truncated",
        .. Prefixed("connection", "run_id", "flow_id", "first_us", "last_us", "source_address", "source_port",
            "destination_address", "destination_port", "tls_version", "protocol", "cipher_id", "cipher_name", "sni",
            "selected_alpn", "state", "group_name", "key_exchange", "encryption", "key_bits", "authentication",
            "certificate_sha256", "alert", "source_pid", "source_process", "source_path", "destination_pid",
            "destination_process", "destination_path", "metadata_unavailable", "evidence.transport",
            "evidence.dtls_version", "evidence.selected_group_id", "evidence.group_id", "evidence.handshake_signature",
            "evidence.signature_scheme", "evidence.handshake_confirmation", "evidence.endpoint_confirmations[].success",
            "evidence.endpoint_confirmations[].protocol", "evidence.endpoint_confirmations[].local_role",
            "evidence.endpoint_confirmations[].peer_verified", "evidence.peer_verified"),
        .. Prefixed("endpoint", "run_id", "id", "provider", "kind", "result", "peer", "port", "protocol", "cipher",
            "metadata_unavailable", "evidence.success", "evidence.peer_verified", "evidence.group_id",
            "evidence.selected_group_id", "evidence.signature_scheme"),
        .. Prefixed("health", ["run_id", "source", "process_status", "status", "started_us", "stopped_us", .. HealthCounters]),
        .. Prefixed("policy", "run_id", "flow_id", "endpoint_event_id", "policy", "status", "issue_count",
            "issues[].status", "issues[].message"),
    ];

    private static IEnumerable<string> Prefixed(string type, params string[] fields) => fields.Select(f => $"{type}.payload.{f}");

    private sealed record Envelope(string Id, string DatabaseId, long Revision, DateTimeOffset Timestamp, string Computer,
        bool Truncated, string Locator, FieldReader Payload)
    {
        public string RevisionText => Revision.ToString(CultureInfo.InvariantCulture);
        public List<string> Uncertainty => Payload.Uncertainty;
    }

    public static bool IsDatabaseId(string text) => text.Length is >= 32 and <= 38 && Guid.TryParse(text, out _);

    public NormalizedRecord Map(JsonElement root, string locator)
    {
        var row = new FieldReader(root, limits);
        if (row.RequiredText("schema") != PublisherJsonlAdapter.Schema)
            throw new RowRejectedException(ErrorCodes.UnsupportedSchema, "The event schema version is not supported.", "schema");
        var id = row.RequiredText("id");
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw RowRejectedException.Invalid("id", "is not a SHA-256 event identifier");
        var database = row.RequiredText("database_id");
        if (!IsDatabaseId(database)) throw RowRejectedException.Invalid("database_id", "is not a journal database identifier");
        if (expectedDatabases is not null && !expectedDatabases.Contains(database))
            throw new RowRejectedException(ErrorCodes.SourceIdentityChanged, "The event comes from a journal that is not registered for this source.", "database_id");
        var revision = row.RequiredInteger("revision");
        var type = row.RequiredText("type");
        var timestamp = SourceTime.FromMicroseconds(row, "timestamp_us") ?? throw RowRejectedException.Missing("timestamp_us");
        var computer = row.RequiredText("computer", 256);
        var truncated = row.Boolean("truncated") ?? false;
        var envelope = new Envelope(id.ToUpperInvariant(), database, revision, timestamp, computer, truncated, locator, row.RequiredObject("payload"));
        if (truncated) envelope.Uncertainty.Add("event: the publisher clipped or omitted metadata to fit its size limit");
        return type switch
        {
            "connection" => Connection(envelope),
            "endpoint" => Endpoint(envelope),
            "health" => Health(envelope),
            "policy" => Policy(envelope),
            _ => throw RowRejectedException.Invalid("type", "is not a supported event type"),
        };
    }

    private static FlowRecord Connection(Envelope e)
    {
        var p = e.Payload;
        var reasons = e.Uncertainty;
        var runId = p.RequiredText("run_id");
        var flowId = p.RequiredInteger("flow_id").ToString(CultureInfo.InvariantCulture);
        var firstSeen = SourceTime.FromMicroseconds(p, "first_us");
        var lastSeen = SourceTime.FromMicroseconds(p, "last_us");
        if (firstSeen is null) reasons.Add("observedAt: first-seen time not reported; the event time is used");
        var evidence = Evidence(p, out var metadataUnavailable);

        var protocol = p.Text("protocol");
        var wireVersion = p.Integer("tls_version", 0, 0xFFFF);
        var dtlsVersion = evidence?.Integer("dtls_version", 0, 0xFFFF);
        var isTls = wireVersion > 0 || StartsWithAny(protocol, "TLS", "SSL", "DTLS");
        var cipherId = p.Integer("cipher_id", 0, 0xFFFF);
        var cipherName = p.Text("cipher_name");
        var group = p.Text("group_name");
        var groupId = evidence?.Integer("selected_group_id", -1, 0xFFFF) ?? evidence?.Integer("group_id", -1, 0xFFFF);
        var keyExchange = p.Text("key_exchange");
        var state = p.Text("state");

        var transport = evidence?.Text("transport");
        if (transport is null) reasons.Add("transport: not reported by the publisher");

        // A session that selected a pre-shared key without a group, or a legacy key exchange, never had a group to report.
        var groupMissing = group is null && groupId is not >= 0;
        var pskSelected = StartsWithAny(keyExchange, "PSK");
        var groupNotUsed = keyExchange is not null && (keyExchange == "PSK only" ||
            (wireVersion is > 0 and < 0x0304 && !keyExchange.Contains("ECDH", StringComparison.Ordinal)));
        if (groupMissing)
            reasons.Add(groupNotUsed
                ? "selectedGroup: none reported; the reported key exchange does not select a named group"
                : "selectedGroup: not visible in the captured negotiation");

        var authentication = p.Text("authentication");
        var encryptedAuthentication = StartsWithAny(authentication, "Encrypted");
        if (encryptedAuthentication)
        {
            authentication = null;
            reasons.Add("authentication: encrypted on the wire and not visible to packet capture");
        }
        else if (authentication is null) reasons.Add("authentication: not reported by the publisher");

        var signature = evidence?.Text("handshake_signature") ?? Hex(evidence?.Integer("signature_scheme", -1, 0xFFFF));
        if (signature is null)
            reasons.Add(encryptedAuthentication || wireVersion >= 0x0304
                ? "handshakeSignature: encrypted in this protocol version and not visible to packet capture"
                : "handshakeSignature: not reported by the publisher");
        if (pskSelected) reasons.Add("session: a pre-shared key was selected; resumption and external keys cannot be told apart");

        var quality = new List<string>();
        if (e.Truncated) quality.Add(CaptureQualityFlag.Truncated);
        if (metadataUnavailable) quality.Add(CaptureQualityFlag.MetadataUnavailable);
        if (isTls && ((groupMissing && !groupNotUsed) || (cipherId is null && cipherName is null)))
            quality.Add(CaptureQualityFlag.PartialNegotiation);
        if (pskSelected) quality.Add(CaptureQualityFlag.ResumedSession);
        if (encryptedAuthentication) quality.Add(CaptureQualityFlag.EncryptedAuthentication);

        var sourceProcess = Process(p, "source");
        var destinationProcess = Process(p, "destination");
        if (sourceProcess is not null || destinationProcess is not null) quality.Add(CaptureQualityFlag.ProcessBestEffort);
        var role = (sourceProcess, destinationProcess) switch
        {
            (not null, null) => ObservedRole.Client,
            (null, not null) => ObservedRole.Server,
            _ => ObservedRole.Unknown,
        };
        if (role == ObservedRole.Unknown) reasons.Add("observedRole: the sensor could not attribute exactly one side to a local process");

        var negotiated = state is "hellos_observed" or "server_hello_only" || cipherId is not null || cipherName is not null || !groupMissing;
        var (completion, peerVerification) = CompletionEvidence.Evaluate(evidence, p.Text("alert"), state, negotiated, MaxConfirmations, reasons);

        var flow = new FlowRecord
        {
            NativeKey = $"{e.DatabaseId}/{runId}/{flowId}",
            SourceRevision = e.RevisionText,
            RevisionMethod = "source",
            RevisionOrder = e.Revision,
            ObservedAt = firstSeen ?? e.Timestamp,
            ContentDigest = "",
            RowLocator = e.Locator,
            Lineage = e.DatabaseId,
            RunId = runId,
            FlowId = flowId,
            Computer = e.Computer,
            FirstSeen = firstSeen,
            LastSeen = lastSeen,
            SourceAddress = Address(p, "source_address"),
            SourcePort = Port(p, "source_port"),
            DestinationAddress = Address(p, "destination_address"),
            DestinationPort = Port(p, "destination_port"),
            Transport = transport,
            Protocol = protocol,
            ProtocolVersion = VersionName(dtlsVersion is > 0 ? dtlsVersion : wireVersion),
            Sni = p.Text("sni"),
            Alpn = p.Text("selected_alpn"),
            ConnectionState = state,
            CipherSuiteId = Hex(cipherId),
            CipherSuiteName = cipherName,
            SelectedGroup = group,
            SelectedGroupId = Hex(groupId),
            KeyExchange = keyExchange,
            Encryption = p.Text("encryption"),
            KeyBits = (int?)p.Integer("key_bits", 0, 65536),
            Authentication = authentication,
            HandshakeSignature = signature,
            CertificateSha256 = Fingerprint(p, "certificate_sha256"),
            SourceProcess = sourceProcess,
            DestinationProcess = destinationProcess,
            HandshakeCompletion = completion,
            PeerVerification = peerVerification,
            ObservedRole = role,
            CaptureQuality = quality,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.Packet,
            Uncertainty = reasons,
        };
        return flow with { ContentDigest = RecordDigest.Flow(flow) };
    }

    private static EndpointReportRecord Endpoint(Envelope e)
    {
        var p = e.Payload;
        var reasons = e.Uncertainty;
        var runId = p.RequiredText("run_id");
        var eventId = p.RequiredText("id");
        var evidence = Evidence(p, out var metadataUnavailable);
        var success = evidence?.Boolean("success");
        if (success is null) reasons.Add("success: no machine-readable outcome was published; the result text is not interpreted");
        var peerVerified = CompletionEvidence.PeerVerified(evidence);
        if (peerVerified is null) reasons.Add("peerVerified: not reported by the endpoint provider");
        var groupId = Hex(evidence?.Integer("group_id", -1, 0xFFFF) ?? evidence?.Integer("selected_group_id", -1, 0xFFFF));
        if (groupId is null) reasons.Add("selectedGroup: not reported by the endpoint provider");
        var signature = Hex(evidence?.Integer("signature_scheme", -1, 0xFFFF));
        if (signature is null) reasons.Add("signatureScheme: not reported by the endpoint provider");
        reasons.Add("correlatedFlowId: the publisher does not export the matched flow identifier");

        var quality = new List<string>();
        if (e.Truncated) quality.Add(CaptureQualityFlag.Truncated);
        if (metadataUnavailable) quality.Add(CaptureQualityFlag.MetadataUnavailable);

        var report = new EndpointReportRecord
        {
            NativeKey = $"{e.DatabaseId}/{runId}/endpoint/{eventId}",
            SourceRevision = e.RevisionText,
            RevisionMethod = "source",
            RevisionOrder = e.Revision,
            ObservedAt = e.Timestamp,
            ContentDigest = "",
            RowLocator = e.Locator,
            Lineage = e.DatabaseId,
            RunId = runId,
            EventId = eventId,
            Computer = e.Computer,
            Provider = p.Text("provider"),
            ReportKind = p.Text("kind"),
            Result = p.Text("result"),
            Success = success,
            PeerVerified = peerVerified,
            Peer = p.Text("peer"),
            Port = Port(p, "port"),
            Protocol = p.Text("protocol"),
            Cipher = p.Text("cipher"),
            // Only the numeric identifier is published. The registry supplies its public name; unknown IDs stay numeric.
            SelectedGroup = groupId is null ? null : AlgorithmRegistry.ClassifyGroup(null, groupId) is { RawName.Length: > 0 } known ? known.RawName : groupId,
            SignatureScheme = signature,
            CaptureQuality = quality,
            Uncertainty = reasons,
        };
        return report with { ContentDigest = RecordDigest.EndpointReport(report) };
    }

    private static CaptureHealthRecord Health(Envelope e)
    {
        var p = e.Payload;
        var runId = p.RequiredText("run_id");
        var counters = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in HealthCounters)
            if (p.Integer(name) is { } value) counters[name] = value;
            else e.Uncertainty.Add($"{name}: counter not reported; loss cannot be ruled out");
        var health = new CaptureHealthRecord
        {
            NativeKey = $"{e.DatabaseId}/{runId}/health",
            SourceRevision = e.RevisionText,
            RevisionMethod = "source",
            RevisionOrder = e.Revision,
            ObservedAt = e.Timestamp,
            ContentDigest = "",
            RowLocator = e.Locator,
            Lineage = e.DatabaseId,
            RunId = runId,
            Computer = e.Computer,
            CaptureSource = p.Text("source"),
            Status = p.RequiredText("status", 1024),
            ProcessStatus = p.Text("process_status"),
            StartedAt = SourceTime.FromMicroseconds(p, "started_us"),
            StoppedAt = SourceTime.FromMicroseconds(p, "stopped_us"),
            Counters = counters,
            Uncertainty = e.Uncertainty,
        };
        return health with { ContentDigest = RecordDigest.CaptureHealth(health, HealthCounters) };
    }

    private static UpstreamPolicyRecord Policy(Envelope e)
    {
        var p = e.Payload;
        var name = p.RequiredText("policy", 1024);
        var status = PolicyStatus(p);
        var endpointEvent = p.Text("endpoint_event_id");
        var flowId = p.Integer("flow_id");
        var policy = new UpstreamPolicyRecord
        {
            // The upstream event ID already covers the snapshot, the policy file fingerprint and the policy name.
            NativeKey = $"{e.DatabaseId}/policy/{e.Id}",
            SourceRevision = e.RevisionText,
            RevisionMethod = "source",
            RevisionOrder = e.Revision,
            ObservedAt = e.Timestamp,
            ContentDigest = "",
            RowLocator = e.Locator,
            Lineage = e.DatabaseId,
            Computer = e.Computer,
            RunId = p.Text("run_id"),
            // Endpoint-only assessments carry flow 0, which is not a flow.
            FlowId = flowId is null || (flowId == 0 && endpointEvent is not null) ? null : flowId.Value.ToString(CultureInfo.InvariantCulture),
            EndpointEventId = endpointEvent,
            PolicyName = name,
            Status = status,
            IssueCount = (int?)p.Integer("issue_count", 0, int.MaxValue),
            Issues = [.. p.Objects("issues", MaxPolicyIssues).Select(issue => $"{PolicyStatus(issue)}: {issue.RequiredText("message")}")],
            Uncertainty = e.Uncertainty,
        };
        return policy with { ContentDigest = RecordDigest.UpstreamPolicy(policy) };
    }

    private static string PolicyStatus(FieldReader row) => row.RequiredText("status") is "Pass" or "Violation" or "Insufficient evidence"
        ? row.RequiredText("status")
        : throw RowRejectedException.Invalid(row.PathOf("status"), "is not a known policy outcome");

    private static FieldReader? Evidence(FieldReader payload, out bool metadataUnavailable)
    {
        metadataUnavailable = payload.Boolean("metadata_unavailable") ?? false;
        var evidence = payload.Object("evidence");
        if (metadataUnavailable) payload.Uncertainty.Add("evidence: the publisher could not read the collector's metadata");
        else if (evidence is null) payload.Uncertainty.Add("evidence: no selected evidence was published with this event");
        return evidence;
    }

    private static ProcessRef? Process(FieldReader p, string side)
    {
        var name = p.Text(side + "_process");
        var path = p.Text(side + "_path");
        var pid = p.Integer(side + "_pid", 0, uint.MaxValue);
        if (pid == 0) pid = null;
        return name is null && path is null && pid is null ? null : new ProcessRef(name, path, pid);
    }

    private static string? Address(FieldReader p, string name)
    {
        var text = p.Text(name);
        if (text is null || IPAddress.TryParse(text, out _)) return text;
        p.Uncertainty.Add($"{name}: withheld because the source value is not an IP address");
        return null;
    }

    /// <summary>Port 0 marks a protocol without ports.</summary>
    private static int? Port(FieldReader p, string name) => p.Integer(name, 0, 65535) is > 0 and var port ? (int)port : null;

    private static string? Fingerprint(FieldReader p, string name)
    {
        if (p.Text(name) is not { } text) return null;
        return text.Length == 64 && text.All(char.IsAsciiHexDigit) ? text.ToLowerInvariant()
            : throw RowRejectedException.Invalid(p.PathOf(name), "is not a SHA-256 fingerprint");
    }

    /// <summary>Upstream uses -1 for "not reported".</summary>
    private static string? Hex(long? id) => id is >= 0 ? $"0x{id:X4}" : null;

    private static string? VersionName(long? wire) => wire switch
    {
        null or 0 => null,
        0x0002 => "2.0",
        0x0300 => "3.0",
        0x0301 or 0xFEFF => "1.0",
        0x0302 => "1.1",
        0x0303 or 0xFEFD => "1.2",
        0x0304 or 0xFEFC => "1.3",
        _ => Hex(wire),
    };

    private static bool StartsWithAny(string? text, params ReadOnlySpan<string> prefixes)
    {
        if (text is null) return false;
        foreach (var prefix in prefixes)
            if (text.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }
}
