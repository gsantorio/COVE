using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CloudTrail;

/// <summary>
/// Reads the TLS details of AWS CloudTrail log files: which address and program called which AWS service, and how that connection agreed its key.
/// Who made the call, in which account and with what content is never read. See docs/connectors/cloudtrail.md.
/// </summary>
public sealed partial class CloudTrailAdapter : IFileAdapter
{
    public const string Kind = "aws.cloudtrail";
    private const string Records = "Records";

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["AWS CloudTrail log file (JSON with a Records list), events that have tlsDetails"],
        AcceptedContentTypes = ["application/json", "application/octet-stream"],
        RecordKinds = [RecordKinds.Flow],
        EvidenceStates = [EvidenceState.Observed],
        IdStrategy = "Key from the hour, client address, program, service name and TLS details, so repeated calls of one client count once an hour. Revision is a digest of the mapped fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported log files only. No AWS credentials are used and nothing connects to AWS.",
        HealthCheck = "Layout validation of every file. A file does not say which calls the trail leaves out.",
        FieldAllowlist = ["eventTime", "eventSource", "sourceIPAddress", "userAgent", "tlsDetails.tlsVersion", "tlsDetails.cipherSuite", "tlsDetails.clientProvidedHostHeader", "tlsDetails.keyExchange"],
    };

    private static readonly Dictionary<string, string> Versions = new(StringComparer.Ordinal) { ["TLSv1"] = "1.0", ["TLSv1.0"] = "1.0", ["TLSv1.1"] = "1.1", ["TLSv1.2"] = "1.2", ["TLSv1.3"] = "1.3" };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var cursor = new JsonStreamCursor(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        // The first call of each client in each hour. Every later one alike is the same entry again.
        var first = new Dictionary<string, FlowRecord>(StringComparer.Ordinal);
        var found = false;

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } name)
        {
            if (name != Records || found)
            {
                (await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false))?.Dispose();
                continue;
            }
            found = true;
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            while (await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } document)
                using (document)
                {
                    var selected = run.Begin(out var offset);
                    var locator = $"$.Records[{offset}]";
                    // Also mapped when a resumed run has it already: it may be the first of its hour.
                    var row = DocumentRun.Map(offset, locator, () => Map(document.RootElement, locator, limits, manifest.SourceCode, first));
                    if (selected) yield return row;
                }
        }
        if (!found) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The file is not a CloudTrail log file: it has no list named Records.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    private static FlowRecord Map(JsonElement root, string locator, AdapterLimits limits, string sourceCode, Dictionary<string, FlowRecord> first)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new RowRejectedException(ErrorCodes.MalformedRow, "The entry is not a JSON object.");
        var row = new FieldReader(root, limits);
        var reasons = row.Uncertainty;
        if (!row.Has("tlsDetails"))
            throw new RowRejectedException(ErrorCodes.MissingField, "The entry has no TLS details. AWS leaves them out when one of its own services made the call.", "tlsDetails");
        var tls = row.RequiredObject("tlsDetails");
        if (!SourceTime.TryParseIso(row.RequiredText("eventTime", 64), out var at, out _)) throw RowRejectedException.Invalid("eventTime", "is not a time with its offset");

        // A service of AWS is written by name here, or as "AWS Internal". Neither is an address, and neither is kept.
        var client = IPAddress.TryParse(row.Text("sourceIPAddress"), out var address) ? address.ToString() : null;
        if (client is null) reasons.Add("sourceAddress: the entry names no address, so the client is not known");
        var program = Program(row.Text("userAgent"));
        if (program is null) reasons.Add("sourceProcess: the user agent names no program and version that can be kept");
        else reasons.Add("sourceProcess: the first program the client names in its user agent; a client can write anything there");

        var (host, port) = Host(Bounded(tls, "clientProvidedHostHeader", 300));
        if (host is null)
        {
            host = Service(row.RequiredText("eventSource", 128));
            reasons.Add("serverName: the client's host name is not in the entry; this is AWS's name for the service");
        }
        else if (AccountNumber().IsMatch(host))
        {
            host = WithoutAccount(host) ?? Service(row.RequiredText("eventSource", 128));
            reasons.Add("serverName: shortened, because the full name holds an account number");
        }
        reasons.Add(port is null ? "destinationPort: the host name states no port, which means 443 for HTTPS" : "destinationPort: read from the host name the client sent");

        var versionText = Bounded(tls, "tlsVersion", 32);
        var version = versionText is null ? null : Versions.GetValueOrDefault(versionText);
        if (version is null) reasons.Add(versionText is null ? "protocolVersion: not logged" : "protocolVersion: not a name this adapter knows");
        var cipher = Bounded(tls, "cipherSuite", 200);
        if (cipher is null) reasons.Add("cipherSuite: not logged");
        var exchange = Bounded(tls, "keyExchange", 64);
        // The registry's spelling. A name it does not know is kept as AWS wrote it and stays unknown.
        var group = exchange is null ? null : AlgorithmRegistry.ClassifyGroup(exchange).Identity ?? exchange;
        if (group is null)
        {
            reasons.Add("selectedGroup: the entry has no keyExchange; not every AWS service writes it");
            if (AlgorithmRegistry.ClassifyKeyExchange(null, null, cipher) is { ParameterSet: { } suite }) reasons.Add($"keyExchange: read from the cipher suite ({suite})");
        }
        reasons.Add("authentication: not part of CloudTrail");
        reasons.Add("observedRole: the AWS service logged the call; only the address and the program the client named are known of the client");
        reasons.Add("connection: CloudTrail logs calls, and one connection can carry many; calls alike in the same hour are kept once");
        reasons.Add("identity: the entry also says who made the call, in which account and with what content; that part is not read");

        var observer = LoggedBy.CloudTrail + sourceCode;
        var hour = new DateTimeOffset(at.Year, at.Month, at.Day, at.Hour, 0, 0, TimeSpan.Zero);
        var key = Canonical.Digest(("hour", hour), ("client", client), ("program", program), ("server", host), ("port", port), ("version", versionText), ("cipher", cipher), ("group", group));
        if (first.TryGetValue(key, out var earlier)) return earlier with { RowLocator = locator };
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
            SourceAddress = client,
            DestinationPort = port ?? 443,
            Protocol = version is null ? "TLS" : $"TLS {version}",
            ProtocolVersion = version,
            Sni = host,
            CipherSuiteName = cipher,
            SelectedGroup = group,
            SourceProcess = program is null ? null : new ProcessRef(program, null, null),
            // The service answered a call that came over this connection, so the handshake had completed at its end.
            HandshakeCompletion = HandshakeCompletion.EndpointConfirmed,
            PeerVerification = PeerVerification.Unknown,
            ObservedRole = ObservedRole.Unknown,
            CaptureQuality = group is null ? [CaptureQualityFlag.PartialNegotiation] : [],
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.EndpointReport,
            Uncertainty = reasons,
        };
        var digest = RecordDigest.Flow(flow);
        return first[key] = flow with { SourceRevision = digest, ContentDigest = digest };
    }

    private static string? Bounded(FieldReader row, string name, int maxLength) => row.Text(name) is not { } text ? null
        : text.Length <= maxLength ? text : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{row.PathOf(name)}' is too long.", row.PathOf(name));

    /// <summary>"aws-cli/2.40.1" of "aws-cli/2.40.1 md/... lang/...". What follows describes the computer and can name an application, so it is dropped.</summary>
    private static string? Program(string? agent) =>
        agent is not null && FirstProduct().Match(agent) is { Success: true } match && !AccountNumber().IsMatch(match.Value) && !AwsIdentifier().IsMatch(match.Value) ? match.Groups["program"].Value : null;

    private static (string? Host, int? Port) Host(string? header)
    {
        if (header is null || HostHeader().Match(header.Trim()) is not { Success: true } match) return (null, null);
        return (match.Groups["host"].Value.TrimEnd('.').ToLowerInvariant(), match.Groups["port"] is { Success: true } p && int.Parse(p.Value, System.Globalization.CultureInfo.InvariantCulture) is > 0 and < 65536 and var port ? port : null);
    }

    private static string Service(string eventSource) => ServiceName().IsMatch(eventSource) && !AccountNumber().IsMatch(eventSource) ? eventSource
        : throw RowRejectedException.Invalid("eventSource", "is not the name of an AWS service");

    /// <summary>An access point is named "name-account.s3-accesspoint.region.amazonaws.com". Everything up to the last part with an account number goes.</summary>
    private static string? WithoutAccount(string host)
    {
        var labels = host.Split('.');
        var rest = labels[(Array.FindLastIndex(labels, l => AccountNumber().IsMatch(l)) + 1)..];
        return rest.Length >= 3 ? string.Join('.', rest) : null;
    }

    [GeneratedRegex(@"^\[?(?<program>[A-Za-z][A-Za-z0-9._-]{0,63}/[0-9][0-9A-Za-z.+_-]{0,39})(?=$|[\s\];,])", RegexOptions.CultureInvariant)]
    private static partial Regex FirstProduct();
    [GeneratedRegex(@"\d{12}", RegexOptions.CultureInvariant)]
    private static partial Regex AccountNumber();
    /// <summary>What an access key or another identifier of AWS looks like: four capitals that start with A, and sixteen more characters.</summary>
    [GeneratedRegex(@"A[A-Z0-9]{15,}", RegexOptions.CultureInvariant)]
    private static partial Regex AwsIdentifier();
    [GeneratedRegex(@"^(?<host>[A-Za-z0-9_]([A-Za-z0-9._-]{0,251}[A-Za-z0-9.])?)(:(?<port>\d{1,5}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex HostHeader();
    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceName();
}
