using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Zeek;

internal enum ZeekLog { Other, Ssl, X509 }

/// <summary>Maps one entry of ssl.log or x509.log. Both file forms arrive here as named fields.</summary>
internal sealed class ZeekRowMapper(AdapterLimits limits, string sourceCode)
{
    private const int MaxName = 253;
    private const int MaxText = 400;
    private const int MaxAlternativeNames = 200;

    public static readonly IReadOnlyList<string> FieldAllowlist =
    [
        "ts", "uid", "id.orig_h", "id.orig_p", "id.resp_h", "id.resp_p", "version", "cipher", "curve", "server_name",
        "established", "resumed", "next_protocol", "cert_chain_fps",
        "fingerprint", "certificate.serial", "certificate.subject", "certificate.issuer", "certificate.not_valid_before",
        "certificate.not_valid_after", "certificate.key_alg", "certificate.key_type", "certificate.key_length",
        "certificate.curve", "certificate.sig_alg", "san.dns", "san.ip",
    ];
    public static readonly IReadOnlySet<string> Lists = new HashSet<string>(StringComparer.Ordinal) { "cert_chain_fps", "san.dns", "san.ip" };
    public static readonly IReadOnlySet<string> Flags = new HashSet<string>(StringComparer.Ordinal) { "established", "resumed" };

    private static readonly Dictionary<string, (string Protocol, string Version)> Versions = new(StringComparer.Ordinal)
    {
        ["SSLv2"] = ("SSL", "2.0"),
        ["SSLv3"] = ("SSL", "3.0"),
        ["TLSv10"] = ("TLS", "1.0"),
        ["TLSv11"] = ("TLS", "1.1"),
        ["TLSv12"] = ("TLS", "1.2"),
        ["TLSv13"] = ("TLS", "1.3"),
        ["DTLSv10"] = ("DTLS", "1.0"),
        ["DTLSv12"] = ("DTLS", "1.2"),
        ["DTLSv13"] = ("DTLS", "1.3"),
    };

    /// <summary>Other Zeek logs share names such as version and cipher. These columns belong to one log each.</summary>
    public static ZeekLog LogOf(Func<string, bool> has) =>
        has("certificate.serial") ? ZeekLog.X509 : has("id.resp_h") && (has("established") || has("resumed")) ? ZeekLog.Ssl : ZeekLog.Other;

    public NormalizedRecord Map(JsonElement root, ZeekLog log, string locator)
    {
        var row = new FieldReader(root, limits);
        return log switch
        {
            ZeekLog.Ssl => Handshake(root, row, locator),
            ZeekLog.X509 => Certificate(root, row, locator),
            _ => throw new RowRejectedException(ErrorCodes.UnsupportedSchema, "The line is not an entry of Zeek's ssl.log or x509.log."),
        };
    }

    private FlowRecord Handshake(JsonElement root, FieldReader row, string locator)
    {
        var reasons = row.Uncertainty;
        var at = Time(root, "ts") ?? throw RowRejectedException.Missing("ts");
        var server = Address(row, "id.resp_h") ?? throw RowRejectedException.Missing("id.resp_h");
        var serverPort = (int)row.RequiredInteger("id.resp_p", 1, 65535, allowText: true);
        var client = Address(row, "id.orig_h");
        int? clientPort = row.Integer("id.orig_p", 0, 65535, allowText: true) is > 0 and var port ? (int)port : null;
        if (client is null) reasons.Add("sourceAddress: not logged");

        string flowId;
        if (row.Has("uid"))
        {
            flowId = row.RequiredText("uid", 64);
            if (!flowId.All(char.IsAsciiLetterOrDigit)) throw RowRejectedException.Invalid("uid", "is not a Zeek connection identifier");
        }
        else
        {
            flowId = Canonical.Digest(("at", at), ("client", client), ("clientPort", clientPort), ("server", server), ("serverPort", serverPort));
            reasons.Add("flowId: the log has no uid, so the connection is identified by its time, addresses and ports");
        }

        var versionText = Bounded(row, "version", 64);
        var (protocol, version) = versionText is null ? (null, null)
            : Versions.TryGetValue(versionText, out var known) ? ($"{known.Protocol} {known.Version}", known.Version)
            : (versionText, Number(versionText) is { } wire ? Hex(wire) : null);
        if (versionText is null) reasons.Add("protocolVersion: not logged; no server answer was seen");
        else if (version is null) reasons.Add("protocolVersion: Zeek's name for the version is not one this adapter knows");
        var datagram = versionText?.StartsWith("DTLS", StringComparison.Ordinal) == true;
        if (!datagram) reasons.Add("transport: ssl.log does not say, and Zeek logs a QUIC handshake the same way as one over TCP");

        var cipher = Bounded(row, "cipher", 200);
        if (cipher is null) reasons.Add("cipherSuite: not logged; no server answer was seen");
        var resumed = row.Boolean("resumed", allowText: true);
        var (group, groupId) = Group(Bounded(row, "curve", 64));
        // Up to TLS 1.2 the suite names the key exchange. Only the elliptic-curve ones select a group that Zeek logs.
        var cipherId = cipher is null ? null : Number(cipher);
        var noCurve = cipher is not null && cipherId is null && version is not (null or "1.3") && !cipher.Contains("ECDH", StringComparison.Ordinal);
        if (group is null)
        {
            reasons.Add(resumed == true ? "selectedGroup: the session was resumed, so this handshake made no new key exchange to report"
                : noCurve ? "selectedGroup: the cipher suite uses no elliptic curve, and Zeek logs a group only for those"
                : "selectedGroup: not logged; the sensor did not see one selected");
            if (AlgorithmRegistry.ClassifyKeyExchange(null, null, cipher) is { ParameterSet: { } exchange })
                reasons.Add($"keyExchange: read from the cipher suite ({exchange})");
        }

        var hidden = version == "1.3";
        reasons.Add(hidden ? "authentication: encrypted in this protocol version and not visible to a network sensor" : "authentication: not part of ssl.log");
        reasons.Add(hidden ? "handshakeSignature: encrypted in this protocol version and not visible to a network sensor" : "handshakeSignature: not part of ssl.log");
        reasons.Add("peerVerification: a network sensor cannot see whether the client accepted the certificate");
        reasons.Add("observedRole: seen from the network, not from either computer; no computer name or process is known");

        var completion = row.Boolean("established", allowText: true) switch
        {
            true => HandshakeCompletion.Unconfirmed,
            false => HandshakeCompletion.Failed,
            null => HandshakeCompletion.Unknown,
        };
        reasons.Add(completion switch
        {
            HandshakeCompletion.Unconfirmed => "handshakeCompletion: Zeek logged the session as established; neither endpoint confirmed it",
            HandshakeCompletion.Failed => "handshakeCompletion: Zeek logged the session as not established",
            _ => "handshakeCompletion: not logged",
        });

        var quality = new List<string>();
        if (cipher is null || (group is null && resumed != true && !noCurve)) quality.Add(CaptureQualityFlag.PartialNegotiation);
        if (resumed == true) quality.Add(CaptureQualityFlag.ResumedSession);
        if (hidden) quality.Add(CaptureQualityFlag.EncryptedAuthentication);

        var sensor = $"zeek:{sourceCode}";
        var flow = new FlowRecord
        {
            NativeKey = $"{sensor}/{flowId}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = at,
            ContentDigest = "",
            RowLocator = locator,
            Lineage = sensor,
            RunId = "-",
            FlowId = flowId,
            // The sensor, never the client: a passive sensor is not the computer that opened the connection.
            Computer = sensor,
            FirstSeen = at,
            SourceAddress = client,
            SourcePort = clientPort,
            DestinationAddress = server,
            DestinationPort = serverPort,
            Transport = datagram ? "UDP" : null,
            Protocol = protocol,
            ProtocolVersion = version,
            Sni = Bounded(row, "server_name", MaxName),
            Alpn = Bounded(row, "next_protocol", 255),
            CipherSuiteId = cipherId is { } id ? Hex(id) : null,
            CipherSuiteName = cipher,
            SelectedGroup = group,
            SelectedGroupId = groupId,
            // The chain is logged leaf first. A client certificate has a column of its own, which is not read.
            CertificateSha256 = row.Texts("cert_chain_fps", 32) is [var leaf, ..] && IsSha256(leaf) ? leaf.ToLowerInvariant() : null,
            HandshakeCompletion = completion,
            PeerVerification = PeerVerification.Unknown,
            ObservedRole = ObservedRole.Unknown,
            CaptureQuality = quality,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.Packet,
            Uncertainty = reasons,
        };
        var digest = RecordDigest.Flow(flow);
        return flow with { SourceRevision = digest, ContentDigest = digest };
    }

    private static CertificateRecord Certificate(JsonElement root, FieldReader row, string locator)
    {
        var reasons = row.Uncertainty;
        var sha = row.RequiredText("fingerprint", 128).ToLowerInvariant();
        if (!IsSha256(sha)) throw RowRejectedException.Invalid("fingerprint", "is not a SHA-256 fingerprint of 64 hexadecimal digits");
        var (subject, issuer) = (Bounded(row, "certificate.subject", 1000), Bounded(row, "certificate.issuer", 1000));
        if (subject is not null) reasons.Add($"subject: {subject} (kept as text, the record has no field for it)");
        if (issuer is not null) reasons.Add($"issuer: {issuer} (kept as text, the record has no field for it)");
        var record = new CertificateRecord
        {
            NativeKey = $"certificate/{sha}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = Time(root, "ts") ?? throw RowRejectedException.Missing("ts"),
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha,
            SubjectCommonName = CommonName(subject),
            SubjectAlternativeNames = [.. row.Texts("san.dns", MaxAlternativeNames), .. row.Texts("san.ip", MaxAlternativeNames)],
            IssuerCommonName = CommonName(issuer),
            SerialNumber = Bounded(row, "certificate.serial", 200)?.ToLowerInvariant(),
            NotBefore = Time(root, "certificate.not_valid_before"),
            NotAfter = Time(root, "certificate.not_valid_after"),
            // key_type says "ecdsa" where key_alg says only that the key is on a curve.
            SubjectKeyAlgorithm = Bounded(row, "certificate.key_type", MaxText) ?? Bounded(row, "certificate.key_alg", MaxText),
            SubjectKeyBits = (int?)row.Integer("certificate.key_length", 1, 1_000_000, allowText: true),
            SubjectKeyParameters = Bounded(row, "certificate.curve", MaxText),
            SignatureAlgorithm = Bounded(row, "certificate.sig_alg", MaxText),
            Origin = "observed",
            EvidenceState = EvidenceState.Observed,
        };
        if (record.NotAfter < record.NotBefore) throw RowRejectedException.Invalid("certificate.not_valid_after", "is earlier than 'certificate.not_valid_before'");
        foreach (var (name, absent) in new[] { ("subjectCommonName", record.SubjectCommonName is null), ("notAfter", record.NotAfter is null), ("subjectKeyAlgorithm", record.SubjectKeyAlgorithm is null), ("subjectKeyBits", record.SubjectKeyBits is null), ("signatureAlgorithm", record.SignatureAlgorithm is null) })
            if (absent) reasons.Add($"{name}: not logged");
        reasons.Add("binding: x509.log does not say which server presented the certificate; ssl.log does");
        var digest = RecordDigest.Certificate(record);
        return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = reasons };
    }

    private static (string? Name, string? Id) Group(string? curve)
    {
        if (curve is null) return (null, null);
        // The registry's spelling. A name or number it does not know is kept as Zeek wrote it.
        if (Number(curve) is { } id) return (AlgorithmRegistry.ClassifyGroup(null, Hex(id)).Identity ?? curve, Hex(id));
        return (AlgorithmRegistry.ClassifyGroup(curve).Identity ?? curve, null);
    }

    /// <summary>Zeek prints a value it has no name for as "unknown-" and the decimal number.</summary>
    private static int? Number(string text) =>
        text.StartsWith("unknown-", StringComparison.OrdinalIgnoreCase) && int.TryParse(text.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id <= 0xFFFF ? id : null;

    private static string Hex(int id) => $"0x{id:X4}";

    private static bool IsSha256(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private static string? Bounded(FieldReader row, string name, int maxLength) => row.Text(name) is not { } text ? null
        : text.Length <= maxLength ? text : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{name}' is too long.", name);

    private static string? Address(FieldReader row, string name) => row.Text(name) is not { } text ? null
        : IPAddress.TryParse(text, out var address) ? address.ToString() : throw RowRejectedException.Invalid(name, "is not an IP address");

    /// <summary>
    /// Seconds since 1970 with a fraction, which is what Zeek writes by default. Its JSON writer can also be set to
    /// whole milliseconds, which are over 100,000,000,000 for any date after 1973, or to ISO 8601.
    /// </summary>
    private static DateTimeOffset? Time(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        decimal number;
        if (value.ValueKind == JsonValueKind.String)
        {
            string text;
            try { text = value.GetString()!; }
            catch (InvalidOperationException) { throw RowRejectedException.Invalid(name, "is not valid Unicode text"); }
            if (SourceTime.TryParseIso(text, out var utc, out _)) return utc;
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number))
                throw RowRejectedException.Invalid(name, "is not a time");
        }
        else if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out number)) throw RowRejectedException.Invalid(name, "is not a time");
        var seconds = number >= 100_000_000_000m ? number / 1000 : number;
        return seconds >= 0 && seconds <= SourceTime.MaxUnixMicroseconds / 1_000_000 ? Canonical.FromUnixMicroseconds((long)(seconds * 1_000_000))
            : throw RowRejectedException.Invalid(name, "is out of range");
    }

    /// <summary>The first CN of an RFC 2253 name, which lists the most specific part first. A comma inside a value is escaped.</summary>
    private static string? CommonName(string? name)
    {
        if (name is null) return null;
        for (var start = 0; start < name.Length;)
        {
            var value = new StringBuilder();
            var i = start;
            for (; i < name.Length && name[i] is not (',' or '+'); i++)
            {
                if (name[i] == '\\' && i + 1 < name.Length) i++;
                value.Append(name[i]);
            }
            if (value.ToString().TrimStart() is { Length: > 3 and <= MaxText } part && part.StartsWith("CN=", StringComparison.Ordinal)) return part[3..];
            start = i + 1;
        }
        return null;
    }
}
