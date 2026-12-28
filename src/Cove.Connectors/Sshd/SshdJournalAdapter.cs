using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Sshd;

/// <summary>
/// Reads the warning that OpenSSH 10.6 and later writes when a client's key exchange is not quantum-safe, from the systemd journal as JSON lines.
/// Only time, server, client address and port and the algorithm are read, never the user name. See docs/connectors/sshd.md.
/// </summary>
public sealed partial class SshdJournalAdapter : IFileAdapter
{
    public const string Kind = "openssh.sshd-journal";
    private const int MaxLineBytes = 64 * 1024;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["journalctl -o json, the weak key exchange warning of sshd in OpenSSH 10.6"],
        AcceptedContentTypes = ["application/x-ndjson", "application/jsonl", "application/json", "text/plain", "application/octet-stream"],
        RecordKinds = [RecordKinds.Flow],
        EvidenceStates = [EvidenceState.Observed],
        IdStrategy = "Key from time, server, client address, client port and algorithm. Revision is a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported lines only. Nothing connects to the server.",
        HealthCheck = "Layout validation of every file. The log names no client that used a quantum-safe key exchange, so silence proves nothing.",
        FieldAllowlist = ["__REALTIME_TIMESTAMP", "_HOSTNAME", "SYSLOG_IDENTIFIER", "MESSAGE"],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var lines = new BoundedLineReader(source, Math.Min(limits.MaxLineBytes, MaxLineBytes));
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var supported = false;
        while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.IsBlank) continue;
            if (run.Count == 0 && !line.Oversized && line.Bytes.Span[0] != (byte)'{')
                throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not a journal in JSON: its first line is not a JSON object. Export it with journalctl -o json.");
            if (!run.Begin(out var offset))
            {
                // Accounted for by the earlier run.
                supported = true;
                continue;
            }
            var row = Read(line, offset, limits, manifest.SourceCode);
            supported |= row.Rejection?.Code != ErrorCodes.UnsupportedSchema;
            yield return row;
        }
        if (run.Count > 0 && !supported)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "No line is OpenSSH's warning about a key exchange that is not quantum-safe.");
        run.Complete(source);
    }

    private static AdapterRow Read(BoundedLine line, long offset, AdapterLimits limits, string sourceCode)
    {
        var locator = $"line:{line.Number}";
        if (line.Oversized) return AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The line exceeds the maximum length.");
        if (!SafeJson.TryParse(line.Bytes, limits.MaxJsonDepth, out var document, out var tooDeep))
        {
            if (tooDeep) return AdapterRow.Reject(offset, locator, ErrorCodes.LimitExceeded, "The entry is nested too deeply.");
            if (!line.Terminated) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final line is incomplete. The transfer was interrupted.");
            return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The line is not a valid JSON object.");
        }
        using (document)
            return DocumentRun.Map(offset, locator, () => Map(document!.RootElement, locator, limits, sourceCode));
    }

    private static FlowRecord Map(JsonElement root, string locator, AdapterLimits limits, string sourceCode)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new RowRejectedException(ErrorCodes.MalformedRow, "The line is not a valid JSON object.");
        var row = new FieldReader(root, limits);
        var reasons = row.Uncertainty;
        // Any program can write to the journal, so the text counts only from the server's own programs.
        // The journal writes a message that is not plain text as a list of bytes, and one that is too long as null.
        if (row.KindOf("SYSLOG_IDENTIFIER") != JsonValueKind.String || row.Text("SYSLOG_IDENTIFIER") is not ("sshd" or "sshd-session" or "sshd-auth")
            || row.KindOf("MESSAGE") != JsonValueKind.String || row.Text("MESSAGE") is not { } message || Warning().Match(message) is not { Success: true } said)
            throw new RowRejectedException(ErrorCodes.UnsupportedSchema, "The line is not OpenSSH's warning about a key exchange that is not quantum-safe.");
        if (!IPAddress.TryParse(said.Groups["address"].Value, out var client)) throw RowRejectedException.Invalid("MESSAGE", "names no client address");
        var at = (row.Integer("__REALTIME_TIMESTAMP", 0, SourceTime.MaxUnixMicroseconds, allowText: true) is { } us ? Canonical.FromUnixMicroseconds(us) : (DateTimeOffset?)null) ?? throw RowRejectedException.Missing("__REALTIME_TIMESTAMP");
        var server = row.RequiredText("_HOSTNAME", 253).Trim().TrimEnd('.').ToLowerInvariant();
        var clientPort = int.Parse(said.Groups["port"].Value, CultureInfo.InvariantCulture) is > 0 and < 65536 and var port ? port : (int?)null;
        var algorithm = said.Groups["kex"].Value;

        reasons.Add("serverName: the name of the machine that wrote the log, not a name the client asked for");
        reasons.Add("destinationPort: the message does not say which port the server listens on");
        reasons.Add("sourceProcess: the message does not name the client's program or version");
        reasons.Add("authentication: not part of the message");
        reasons.Add("share: the server logs only clients whose key exchange is not quantum-safe, so these entries are not counted in any share");
        reasons.Add("identity: a user name in the message is not read");
        if (said.Groups["rekeyed"].Success) reasons.Add("rekeyed: the connection began with a quantum-safe key exchange and changed its key with this one");

        var observer = LoggedBy.Sshd + sourceCode;
        var key = Canonical.Digest(("at", at), ("server", server), ("client", client.ToString()), ("clientPort", clientPort), ("kex", algorithm));
        var flow = new FlowRecord
        {
            NativeKey = $"{observer}/{key}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = at,
            ContentDigest = "",
            RowLocator = locator,
            Lineage = observer,
            RunId = "-",
            FlowId = key,
            Computer = observer,
            FirstSeen = at,
            SourceAddress = client.ToString(),
            SourcePort = clientPort,
            Transport = "TCP",
            Protocol = AlgorithmRegistry.Ssh,
            Sni = server,
            SelectedGroup = AlgorithmRegistry.ClassifyGroup(algorithm).Identity ?? algorithm,
            // The server writes the line after the key exchange is done. Whether the login then succeeded is not known, and not said here.
            HandshakeCompletion = HandshakeCompletion.EndpointConfirmed,
            PeerVerification = PeerVerification.Unknown,
            ObservedRole = ObservedRole.Server,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.EndpointReport,
            Uncertainty = reasons,
        };
        var digest = RecordDigest.Flow(flow);
        return flow with { SourceRevision = digest, ContentDigest = digest };
    }

    /// <summary>
    /// kex.c of OpenSSH 10.6: "WARNING: %sconnection%s%s is not using a post-quantum key exchange algorithm: \"%s\"", with the client as
    /// "[user, chosen by the client] address port number". The last address in the line is the real one, whatever a user name holds.
    /// </summary>
    [GeneratedRegex("^WARNING: (?<rekeyed>rekeyed )?connection from (?:.{0,400} )?(?<address>[0-9A-Fa-f:.]{2,45}(?:%[A-Za-z0-9_.-]{1,16})?) port (?<port>[0-9]{1,5}) is not using a post-quantum key exchange algorithm: \"(?<kex>[A-Za-z0-9@._+-]{1,100})\"(?: \\[(?:preauth|postauth)\\])?$", RegexOptions.CultureInvariant)]
    private static partial Regex Warning();
}
