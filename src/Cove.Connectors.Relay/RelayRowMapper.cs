using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Cipherazzi;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Relay;

/// <summary>
/// Maps Relay rows to normalized records. Flows, endpoint reports and capture health go through the Publisher mapper,
/// because the Relay columns carry the same facts and must be interpreted identically.
/// </summary>
internal sealed class RelayRowMapper(Guid databaseId, AdapterLimits limits)
{
    private const int MaxOfferedGroups = 512;
    private const int MaxNames = 256;
    private const int MaxChain = 16;

    private static readonly string[] HealthColumns =
    [
        "source", "process_status", "status", "started_us", "stopped_us", "packets", "bytes", "capture_lost", "queue_lost",
        "storage_lost", "process_events_lost", "telemetry_lost", "truncated", "malformed", "unsupported", "flow_limit",
        "reassembly_limit", "active_flows", "buffered_bytes",
    ];
    private static readonly string[] ConnectionColumns =
    [
        "run_id", "flow_id", "first_us", "last_us", "source_address", "source_port", "destination_address", "destination_port",
        "tls_version", "cipher_id", "cipher_name", "sni", "selected_alpn", "state", "group_name", "key_exchange", "encryption",
        "key_bits", "authentication", "certificate_sha256", "alert", "source_pid", "source_process", "source_path",
        "destination_pid", "destination_process", "destination_path",
    ];
    private static readonly string[] EndpointColumns =
        ["run_id", "id", "provider", "kind", "result", "peer", "port", "protocol", "cipher"];
    private static readonly string[] ConnectionEvidence =
        ["dtls_version", "selected_group_id", "group_id", "handshake_signature", "signature_scheme", "peer_verified"];
    private static readonly string[] ConfirmationEvidence = ["success", "protocol", "local_role", "peer_verified"];
    private static readonly string[] EndpointEvidence =
        ["success", "peer_verified", "group_id", "selected_group_id", "signature_scheme"];
    private static readonly string[] CertificateEvidence =
    [
        "subject", "issuer", "serial", "not_before_us", "not_after_us", "public_key_type", "public_key_bits", "signature_algorithm",
    ];

    /// <summary>Every column and JSON property that can reach a record.</summary>
    public static readonly IReadOnlyList<string> FieldAllowlist =
    [
        "metadata.database_id", "metadata.schema_version", "metadata.revision",
        .. Of("capture_sessions", ["id", "computer_name", "updated_us", .. HealthColumns, "change_revision"]),
        .. Of("connections", ["id", .. ConnectionColumns, "tls_name", "transport", "handshake_confirmation", "change_revision"]),
        .. Of("connections.crypto_json", ["offered_groups", "transport", "handshake_confirmation", .. ConnectionEvidence,
            .. ConfirmationEvidence.Select(name => "endpoint_confirmations[]." + name)]),
        .. Of("endpoint_events", [.. EndpointColumns, "timestamp_us", "change_revision"]),
        .. Of("endpoint_events.detail_json", [.. EndpointEvidence, "matched_run_id", "matched_flow_id", "role",
            "server_certificates[]", "client_certificates[]"]),
        .. Of("certificates", ["sha256", "change_revision"]),
        .. Of("certificates.metadata_json", [.. CertificateEvidence, "dns_names[]"]),
        .. Of("connection_certificates", ["run_id", "flow_id", "role", "chain_index", "sha256", "change_revision"]),
        .. Of("endpoint_certificates", ["event_id", "sha256"]),
    ];

    private readonly string _lineage = databaseId.ToString("D");
    private readonly PublisherEventMapper _events = new(limits, null);

    private static IEnumerable<string> Of(string owner, IEnumerable<string> fields) => fields.Select(f => $"{owner}.{f}");

    public AdapterRow Map(RelayTable table, RelayRow row, long revision, IReadOnlyList<string> key, long offset)
    {
        var locator = Locator(table, revision, key);
        return DocumentRun.Map(offset, locator, () => table.Name switch
        {
            "capture_sessions" => Session(row, revision, locator),
            "connections" => Connection(row, revision, locator),
            "endpoint_events" => EndpointEvent(row, revision, locator),
            "certificates" => Certificate(row, revision, locator),
            "connection_certificates" => ConnectionCertificate(row, revision, locator),
            "endpoint_certificates" => EndpointCertificate(row, revision, locator),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        });
    }

    /// <summary>
    /// Locates a row without repeating its text: a key can itself be the malformed value. Numeric keys are shown;
    /// other keys are the first 16 hexadecimal digits of the SHA-256 of the key columns joined with U+001F.
    /// </summary>
    public static string Locator(RelayTable table, long revision, IReadOnlyList<string> key)
    {
        var id = table.Keys is [{ Numeric: true }] ? key[0]
            : "sha256-" + Canonical.Sha256Hex(Encoding.UTF8.GetBytes(string.Join('\u001f', key)))[..16];
        return FormattableString.Invariant($"cipherazzi.{table.Name}@{revision}:{id}");
    }

    private CaptureHealthRecord Session(RelayRow row, long revision, string locator) =>
        Reworded((CaptureHealthRecord)MapEvent("health", row, revision, "updated_us", locator, payload =>
        {
            payload.WriteColumn(row, "id", "run_id");
            foreach (var column in HealthColumns) payload.WriteColumn(row, column);
        }));

    private FlowRecord Connection(RelayRow row, long revision, string locator)
    {
        using var metadata = RelayMetadata.Parse(row, "crypto_json");
        var flow = (FlowRecord)MapEvent("connection", row, revision, "last_us", locator, payload =>
        {
            foreach (var column in ConnectionColumns) payload.WriteColumn(row, column);
            payload.WriteColumn(row, "tls_name", "protocol");
            if (!metadata.Available) payload.WriteBoolean("metadata_unavailable", true);
            payload.WriteStartObject("evidence");
            // The Relay keeps these two facts in columns as well, so they survive unreadable metadata.
            foreach (var name in (ReadOnlySpan<string>)["transport", "handshake_confirmation"])
                if (metadata.Find(name) is not null) metadata.CopyTo(payload, name);
                else payload.WriteColumn(row, name);
            metadata.CopyTo(payload, ConnectionEvidence);
            metadata.CopyListTo(payload, "endpoint_confirmations", ConfirmationEvidence);
            payload.WriteEndObject();
        }, metadata.Oversized);

        List<string> reasons = [.. flow.Uncertainty];
        flow = Reworded(flow with { OfferedGroups = OfferedGroups(metadata, reasons), Uncertainty = reasons });
        return flow with
        {
            // The shared flow digest does not cover offers, which only this path carries.
            ContentDigest = Canonical.Digest(("flow", flow.ContentDigest), ("offeredGroups", flow.OfferedGroups)),
        };
    }

    private EndpointReportRecord EndpointEvent(RelayRow row, long revision, string locator)
    {
        using var metadata = RelayMetadata.Parse(row, "detail_json");
        var report = (EndpointReportRecord)MapEvent("endpoint", row, revision, "timestamp_us", locator, payload =>
        {
            foreach (var column in EndpointColumns) payload.WriteColumn(row, column);
            if (!metadata.Available) payload.WriteBoolean("metadata_unavailable", true);
            payload.WriteStartObject("evidence");
            metadata.CopyTo(payload, EndpointEvidence);
            payload.WriteEndObject();
        }, metadata.Oversized);

        List<string> reasons = [.. report.Uncertainty.Where(r => !r.StartsWith("correlatedFlowId:", StringComparison.Ordinal))];
        report = Reworded(report with { CorrelatedFlowId = MatchedFlow(metadata, report.RunId, reasons), Uncertainty = reasons });
        return report with
        {
            ContentDigest = Canonical.Digest(("endpointReport", report.ContentDigest), ("correlatedFlowId", report.CorrelatedFlowId)),
        };
    }

    private CertificateRecord Certificate(RelayRow row, long revision, string locator)
    {
        using var metadata = RelayMetadata.Parse(row, "metadata_json");
        using var json = RelayJson.Build(writer =>
        {
            writer.WriteColumn(row, "sha256");
            metadata.CopyTo(writer, CertificateEvidence);
        });
        var fields = new FieldReader(json.RootElement, limits);
        var reasons = fields.Uncertainty;
        var sha256 = Fingerprint(fields);
        if (!metadata.Available) reasons.Add("certificate: the recorded metadata could not be read; only the fingerprint is known");
        reasons.Add("observedAt: the relay database does not date certificates; see the linked uses");

        var notBefore = SourceTime.FromMicroseconds(fields, "not_before_us");
        var notAfter = SourceTime.FromMicroseconds(fields, "not_after_us");
        if (notBefore > notAfter)
        {
            (notBefore, notAfter) = (null, null);
            reasons.Add("validity: withheld because the recorded dates contradict each other");
        }
        var subject = fields.Text("subject");
        var issuer = fields.Text("issuer");
        var subjectName = DistinguishedName.CommonName(subject);
        var issuerName = DistinguishedName.CommonName(issuer);
        if (metadata.Available && subjectName is null) reasons.Add("subjectCommonName: no common name in the recorded subject");
        if (metadata.Available && issuerName is null) reasons.Add("issuerCommonName: no common name in the recorded issuer");
        var bits = (int?)fields.Integer("public_key_bits", 0, 1 << 20);

        var record = new CertificateRecord
        {
            NativeKey = $"{_lineage}/certificate/{sha256}",
            SourceRevision = revision.ToString(CultureInfo.InvariantCulture),
            RevisionMethod = "source",
            RevisionOrder = revision,
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha256,
            SubjectCommonName = subjectName,
            SubjectAlternativeNames = DnsNames(metadata, reasons),
            IssuerCommonName = issuerName,
            SerialNumber = fields.Text("serial"),
            NotBefore = notBefore,
            NotAfter = notAfter,
            SubjectKeyAlgorithm = fields.Text("public_key_type"),
            SubjectKeyBits = bits is > 0 ? bits : null,
            SignatureAlgorithm = fields.Text("signature_algorithm"),
            Origin = "observed",
            EvidenceState = EvidenceState.Observed,
            Uncertainty = reasons,
        };
        return record with
        {
            ContentDigest = Canonical.Digest(
                ("kind", RecordKinds.Certificate), ("nativeKey", record.NativeKey), ("sha256", record.Sha256),
                ("subjectCommonName", record.SubjectCommonName), ("subjectAlternativeNames", record.SubjectAlternativeNames),
                ("issuerCommonName", record.IssuerCommonName), ("serialNumber", record.SerialNumber),
                ("notBefore", record.NotBefore), ("notAfter", record.NotAfter),
                ("subjectKeyAlgorithm", record.SubjectKeyAlgorithm), ("subjectKeyBits", record.SubjectKeyBits),
                ("signatureAlgorithm", record.SignatureAlgorithm), ("origin", record.Origin), ("evidenceState", record.EvidenceState)),
        };
    }

    private CertificateUseRecord ConnectionCertificate(RelayRow row, long revision, string locator)
    {
        using var json = RelayJson.Build(writer =>
        {
            foreach (var column in (ReadOnlySpan<string>)["run_id", "flow_id", "role", "chain_index", "sha256", "first_us", "sni", "destination_port"])
                writer.WriteColumn(row, column);
        });
        var fields = new FieldReader(json.RootElement, limits);
        var reasons = fields.Uncertainty;
        var runId = fields.RequiredText("run_id");
        var flowId = fields.RequiredInteger("flow_id").ToString(CultureInfo.InvariantCulture);
        var side = fields.RequiredText("role");
        if (side is not ("server" or "client")) throw RowRejectedException.Invalid("role", "is not a known certificate role");
        var position = (int)fields.RequiredInteger("chain_index", 0, 255);
        var observedAt = SourceTime.FromMicroseconds(fields, "first_us");
        if (observedAt is null) reasons.Add("observedAt: the linked connection is not available");

        return Use(new CertificateUseRecord
        {
            // The certificate at one chain position can be replaced upstream, so the fingerprint is content, not identity.
            NativeKey = $"{_lineage}/{runId}/{flowId}/certificate/{side}/{position.ToString(CultureInfo.InvariantCulture)}",
            SourceRevision = "",
            RevisionMethod = "source",
            ObservedAt = observedAt,
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = Fingerprint(fields),
            Role = Role(side, position, SelfIssued(row, position, reasons), reasons),
            ChainPosition = position,
            Lineage = _lineage,
            RunId = runId,
            FlowId = flowId,
            // The requested name and port describe the server, not a client that presented a certificate to it.
            Hostname = side == "server" ? fields.Text("sni") : null,
            Port = side == "server" && fields.Integer("destination_port", 0, 65535) is > 0 and var port ? (int)port : null,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.Packet,
            Uncertainty = reasons,
        }, revision);
    }

    private CertificateUseRecord EndpointCertificate(RelayRow row, long revision, string locator)
    {
        using var metadata = RelayMetadata.Parse(row, "detail_json");
        using var json = RelayJson.Build(writer =>
        {
            foreach (var column in (ReadOnlySpan<string>)["event_id", "sha256", "run_id", "timestamp_us", "peer", "port"])
                writer.WriteColumn(row, column);
            metadata.CopyTo(writer, "role");
        });
        var fields = new FieldReader(json.RootElement, limits);
        var reasons = fields.Uncertainty;
        var eventId = fields.RequiredText("event_id");
        var runId = fields.RequiredText("run_id");
        var sha256 = Fingerprint(fields);

        // The link table states neither role nor position. The report's own chains do.
        var server = PositionIn(metadata, "server_certificates", sha256);
        var client = PositionIn(metadata, "client_certificates", sha256);
        if ((server ?? client) is not { } position)
            throw new RowRejectedException(ErrorCodes.MissingField,
                "The endpoint report does not state in which chain it saw this certificate, so its role is unknown.", "role");
        if (server is not null && client is not null)
            reasons.Add("role: both sides presented this certificate; only the server's use is recorded");
        var side = server is not null ? "server" : "client";
        if (position > 0) reasons.Add("role: a self-issued root is not told apart from an intermediate in endpoint reports");
        var peerIsServer = side == "server" && fields.Text("role") == "client";
        var peer = peerIsServer ? fields.Text("peer") : null;

        return Use(new CertificateUseRecord
        {
            NativeKey = $"{_lineage}/{runId}/endpoint/{eventId}/certificate/{sha256}",
            SourceRevision = "",
            RevisionMethod = "source",
            ObservedAt = SourceTime.FromMicroseconds(fields, "timestamp_us"),
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha256,
            Role = Role(side, position, false, reasons),
            ChainPosition = position,
            Lineage = _lineage,
            RunId = runId,
            FlowId = MatchedFlow(metadata, runId, reasons),
            EndpointEventId = eventId,
            Hostname = IPAddress.TryParse(peer, out _) ? null : peer,
            Port = peerIsServer && fields.Integer("port", 0, 65535) is > 0 and var port ? (int)port : null,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.EndpointReport,
            Uncertainty = reasons,
        }, revision);
    }

    private static CertificateUseRecord Use(CertificateUseRecord use, long revision) => use with
    {
        SourceRevision = revision.ToString(CultureInfo.InvariantCulture),
        RevisionOrder = revision,
        ContentDigest = Canonical.Digest(
            ("kind", RecordKinds.CertificateUse), ("nativeKey", use.NativeKey), ("observedAt", use.ObservedAt), ("sha256", use.Sha256),
            ("role", use.Role), ("chainPosition", use.ChainPosition), ("runId", use.RunId), ("flowId", use.FlowId),
            ("endpointEventId", use.EndpointEventId), ("hostname", use.Hostname), ("port", use.Port),
            ("evidenceState", use.EvidenceState), ("method", use.Method)),
    };

    /// <summary>Wraps a row's columns in a Publisher-shaped event, so that one mapper decides what they mean.</summary>
    private NormalizedRecord MapEvent(string type, RelayRow row, long revision, string timeColumn, string locator,
        Action<Utf8JsonWriter> payload, bool truncated = false)
    {
        using var json = RelayJson.Build(writer =>
        {
            writer.WriteString("schema", PublisherJsonlAdapter.Schema);
            // Required by the event shape. It does not reach flow, endpoint or health records.
            writer.WriteString("id", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(locator))));
            writer.WriteString("database_id", _lineage);
            writer.WriteNumber("revision", revision);
            writer.WriteString("type", type);
            writer.WriteColumn(row, timeColumn, "timestamp_us");
            writer.WriteColumn(row, "computer_name", "computer");
            if (truncated) writer.WriteBoolean("truncated", true);
            writer.WriteStartObject("payload");
            payload(writer);
            writer.WriteEndObject();
        });
        return _events.Map(json.RootElement, locator);
    }

    /// <summary>The shared mapper explains gaps in terms of the Publisher. Here the source is the Relay database.</summary>
    private static T Reworded<T>(T record) where T : NormalizedRecord => record with
    {
        Uncertainty = [.. record.Uncertainty.Select(reason => reason
            .Replace("the publisher clipped or omitted metadata to fit its size limit", "the collector metadata exceeds the size limit and was not read", StringComparison.Ordinal)
            .Replace("the publisher could not read the collector's metadata", "the collector metadata in the relay database is missing or unreadable", StringComparison.Ordinal)
            .Replace("the publisher", "the relay database", StringComparison.Ordinal)
            .Replace("was published", "was recorded", StringComparison.Ordinal))],
    };

    private IReadOnlyList<string> OfferedGroups(RelayMetadata metadata, List<string> reasons)
    {
        if (!metadata.Available)
        {
            reasons.Add("offeredGroups: the collector metadata is unavailable");
            return [];
        }
        if (metadata.Find("offered_groups") is { } value && value.ValueKind != JsonValueKind.String)
            throw RowRejectedException.Invalid("offered_groups", "is not text");
        var text = metadata.Find("offered_groups")?.GetString() ?? "";
        var groups = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (groups.Length == 0)
        {
            reasons.Add("offeredGroups: no offer was visible to the collector");
            return [];
        }
        if (groups.Length > MaxOfferedGroups || groups.Any(g => g.Length > 128 || g.Any(char.IsControl)))
        {
            reasons.Add("offeredGroups: withheld because the recorded list is not a plausible list of group names");
            return [];
        }
        return groups;
    }

    /// <summary>
    /// The flow that the collector itself matched to an endpoint report. Both fields are written together and only for
    /// a unique match. COVE never derives a match from addresses or times.
    /// </summary>
    private string? MatchedFlow(RelayMetadata metadata, string runId, List<string> reasons)
    {
        using var json = RelayJson.Build(writer => metadata.CopyTo(writer, "matched_run_id", "matched_flow_id"));
        var fields = new FieldReader(json.RootElement, limits);
        var run = fields.Text("matched_run_id");
        var flow = fields.Integer("matched_flow_id", 1);
        if (flow is not null && run == runId) return flow.Value.ToString(CultureInfo.InvariantCulture);
        reasons.Add(run is null && flow is null
            ? "correlatedFlowId: the collector recorded no unique match to a captured connection"
            : "correlatedFlowId: the recorded match is incomplete or names another capture run");
        return null;
    }

    private string Fingerprint(FieldReader fields)
    {
        var text = fields.RequiredText("sha256");
        return text.Length == 64 && text.All(char.IsAsciiHexDigit) ? text.ToLowerInvariant()
            : throw RowRejectedException.Invalid("sha256", "is not a SHA-256 fingerprint");
    }

    private static IReadOnlyList<string> DnsNames(RelayMetadata metadata, List<string> reasons)
    {
        if (metadata.Find("dns_names") is not { } names) return [];
        if (names.ValueKind != JsonValueKind.Array) throw RowRejectedException.Invalid("dns_names", "is not a list");
        if (names.GetArrayLength() > MaxNames)
            throw new RowRejectedException(ErrorCodes.LimitExceeded, "Field 'dns_names' has too many items.", "dns_names");
        var kept = new List<string>();
        var withheld = false;
        foreach (var item in names.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 512 } name && !name.Any(char.IsControl)) kept.Add(name);
            else withheld = true;
        if (withheld) reasons.Add("subjectAlternativeNames: at least one recorded name was withheld because it is not plain text");
        return kept;
    }

    private static int? PositionIn(RelayMetadata metadata, string chain, string sha256)
    {
        if (metadata.Find(chain) is not { } items) return null;
        if (items.ValueKind != JsonValueKind.Array) throw RowRejectedException.Invalid(chain, "is not a list");
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (index >= MaxChain) break;
            if (item.ValueKind == JsonValueKind.String && string.Equals(item.GetString(), sha256, StringComparison.OrdinalIgnoreCase)) return index;
            index++;
        }
        return null;
    }

    private static string Role(string side, int position, bool selfIssued, List<string> reasons)
    {
        if (position == 0) return side + "Leaf";
        reasons.Add($"role: part of the chain presented by the {side}");
        return selfIssued ? "root" : "intermediate";
    }

    private bool SelfIssued(RelayRow row, int position, List<string> reasons)
    {
        if (position == 0) return false;
        using var metadata = RelayMetadata.Parse(row, "metadata_json");
        using var json = RelayJson.Build(writer => metadata.CopyTo(writer, "subject", "issuer"));
        var fields = new FieldReader(json.RootElement, limits);
        var (subject, issuer) = (fields.Text("subject"), fields.Text("issuer"));
        if (subject is null || issuer is null)
        {
            reasons.Add("role: subject or issuer unknown, so a root cannot be told apart from an intermediate");
            return false;
        }
        return subject == issuer;
    }
}

/// <summary>Reads the common name from a Windows X.500 name string such as <c>C=US, O="Example, Inc.", CN=host</c>.</summary>
internal static class DistinguishedName
{
    /// <summary>The last common name is the most specific one. Null when there is none.</summary>
    public static string? CommonName(string? name)
    {
        string? found = null;
        foreach (var part in Parts(name ?? ""))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0 && part.AsSpan(0, separator).Trim().Equals("CN", StringComparison.OrdinalIgnoreCase) &&
                Unquote(part[(separator + 1)..].Trim()) is { Length: > 0 } value)
                found = value;
        }
        return found;
    }

    private static IEnumerable<string> Parts(string name)
    {
        var start = 0;
        var quoted = false;
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '"') quoted = !quoted;
            // Attributes are separated by ", "; a multi-valued one uses " + ". A bare plus belongs to the value.
            else if (!quoted && (name[i] is ',' or ';' || (name[i] == '+' && i > 0 && name[i - 1] == ' ' && i + 1 < name.Length && name[i + 1] == ' ')))
            {
                yield return name[start..i];
                start = i + 1;
            }
        }
        yield return name[start..];
    }

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"'
        ? value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal).Trim() : value;
}
