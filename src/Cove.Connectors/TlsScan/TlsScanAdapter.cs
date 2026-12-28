using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Connectors.Tenable;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.TlsScan;

/// <summary>
/// Reads a <c>cove.tls-scan/1</c> document written by COVE's own TLS scan diver: the hosts in a stated range that
/// answered a TLS handshake, the key-exchange groups each endpoint accepted or refused when offered alone, and public
/// metadata of the certificate it presented. A discovered host becomes a system, a service, an asset with its
/// endpoints, one path step per endpoint, a scan result and a certificate. Nothing is inferred about who uses it.
/// Since diver 2 the document also lists SSH servers: the identification line each sent before any login, which
/// names its software and often its operating system, and the key exchange methods it offered.
/// Since diver 4 a host may be a public name a person listed for the diver (<c>public: true</c>). Such a host is
/// known by its name, not by the address it answered from, and may carry one TLS endpoint on port 443 and nothing else.
/// Since diver 5 an endpoint may state the signature of its handshake, and an SSH server its ciphers and MACs. Both are
/// read from what the diver received anyway, and both are optional: a document of an older diver has neither.
/// </summary>
public sealed partial class TlsScanAdapter : IFileAdapter
{
    public const string Kind = "cove.tls-scan";
    public const string Schema = "cove.tls-scan/1";
    /// <summary>The client group every discovered endpoint is reachable by: whoever is on the scanned network.</summary>
    public const string NetworkClients = "network-clients";
    public const string GroupsPlugin = "cove.tls-scan/groups";
    private const int MaxEndpoints = 64;
    // sslyze 7 tries 44 groups.
    private const int MaxGroups = 64;
    public const string SshPlugin = "cove.tls-scan/ssh-kex";
    private const int MaxSshServers = 8;
    private const int MaxSshNames = 128;
    private const int MaxChain = 4;
    /// <summary>The one port tested for a public name (owner's decision, 2026-12-24).</summary>
    public const int PublicPort = 443;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.4.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.System, RecordKinds.Service, RecordKinds.Asset, RecordKinds.ServiceSegment, RecordKinds.ScanResult, RecordKinds.Certificate, RecordKinds.CertificateUse],
        EvidenceStates = [EvidenceState.Offered, EvidenceState.Tested, EvidenceState.Observed],
        IdStrategy = "Native key from the scanned address, and the port for an endpoint. A later scan revises the same record; revision is a digest.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Network reach to the stated range. The diver opens TLS handshakes and reads what an SSH server sends before login; it does not log in to anything.",
        HealthCheck = "Document schema validation. Freshness follows from the newest scan.",
        FieldAllowlist =
        [
            "schema", "scanId", "scanner", "tls", "range", "startedAt", "hosts[].address", "hosts[].hostname", "hosts[].hostnameSource",
            "hosts[].openUnread", "hosts[].public",
            "hosts[].endpoints[].port", "hosts[].endpoints[].observedAt", "hosts[].endpoints[].protocol",
            "hosts[].endpoints[].cipher", "hosts[].endpoints[].group", "hosts[].endpoints[].signature", "hosts[].endpoints[].starttls", "hosts[].endpoints[].sni",
            "hosts[].endpoints[].chain[].sha256", "hosts[].endpoints[].chain[].subject", "hosts[].endpoints[].chain[].issuer",
            "hosts[].endpoints[].chain[].notBefore", "hosts[].endpoints[].chain[].notAfter", "hosts[].endpoints[].chain[].keyAlgorithm",
            "hosts[].endpoints[].chain[].keyBits", "hosts[].endpoints[].chain[].signatureAlgorithm", "hosts[].endpoints[].chain[].serial",
            "hosts[].endpoints[].groupsAccepted", "hosts[].endpoints[].groupsRefused",
            "hosts[].endpoints[].certificate.sha256", "hosts[].endpoints[].certificate.subject",
            "hosts[].endpoints[].certificate.issuer", "hosts[].endpoints[].certificate.notBefore",
            "hosts[].endpoints[].certificate.notAfter", "hosts[].endpoints[].certificate.keyAlgorithm",
            "hosts[].endpoints[].certificate.keyBits", "hosts[].endpoints[].certificate.signatureAlgorithm",
            "hosts[].endpoints[].certificate.serial", "hosts[].endpoints[].certificate.names",
            "hosts[].ssh[].port", "hosts[].ssh[].observedAt", "hosts[].ssh[].banner", "hosts[].ssh[].kex", "hosts[].ssh[].hostKeys",
            "hosts[].ssh[].ciphers", "hosts[].ssh[].macs",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var cursor = new JsonStreamCursor(source, limits);
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        var header = new EnvelopeText(limits);
        var hostsSeen = false;

        await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
        while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
        {
            if (property != "hosts")
            {
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                if (property is "schema" or "scanId" or "scanner" or "tls" or "range") header.Set(property, value!.RootElement);
                if (property == "schema") header.RequireSchema(Schema);
                continue;
            }
            if (hostsSeen) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The scan repeats its hosts.");
            hostsSeen = true;
            header.RequireSchema(Schema);
            var scan = new Scan(header.Require("scanId"), header.Require("scanner"), header.Require("tls"), header.Require("range"));
            await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            var index = 0;
            while (await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item)
            {
                using (item)
                {
                    var at = $"$.hosts[{index++}]";
                    // One host yields several records. Each takes its own offset, so a resumed run skips exactly what it had.
                    foreach (var (locator, map) in Records(new FieldReader(item.RootElement, limits), scan, at))
                    {
                        if (!run.Begin(out var offset)) continue;
                        yield return DocumentRun.Map(offset, locator, map);
                    }
                }
            }
        }
        header.RequireSchema(Schema);
        if (!hostsSeen) throw new AdapterDocumentException(ErrorCodes.MissingField, "The scan has no hosts list.");
        await cursor.EndAsync(cancellationToken).ConfigureAwait(false);
        run.Complete(source);
    }

    /// <param name="Tool">Set when a person's own tool did the testing and only its result file came here.</param>
    internal sealed record Scan(string Id, string Scanner, string Tls, string Range, ToolRun? Tool = null);

    /// <summary>What is different when testssl.sh or sslyze did the testing.</summary>
    /// <param name="Version">As the file states it. Null when it does not.</param>
    /// <param name="NotTested">Why there is no answer about quantum-safe groups, and which version and check gives one.</param>
    internal sealed record ToolRun(string Plugin, string? Version, string NotTested);

    /// <summary>The records of one host, in the order the pipeline needs them: what exists before what refers to it.</summary>
    internal static IEnumerable<(string Locator, Func<NormalizedRecord> Map)> Records(FieldReader host, Scan scan, string at)
    {
        // A host whose own fields are unusable is one rejected row; its endpoints cannot be placed without it.
        string address; string? hostname; var named = ""; var listed = false; IReadOnlyList<FieldReader> endpoints; IReadOnlyList<FieldReader> ssh; IReadOnlyList<string> unread = [];
        RowRejectedException? refused = null;
        try
        {
            // A tool that went through a proxy knows the name and not the address.
            address = scan.Tool is not null && !host.Has("address") ? "" : host.RequiredText("address", 64);
            if (address.Length > 0) address = IPAddress.TryParse(address, out var parsed) ? parsed.ToString() : throw RowRejectedException.Invalid("address", "is not an IP address");
            hostname = host.Text("hostname")?.TrimEnd('.').ToLowerInvariant();
            if (hostname is { Length: > 253 }) throw RowRejectedException.Invalid("hostname", "is longer than a host name can be");
            // A name read off the host's certificate and confirmed by a forward lookup; there was no reverse record.
            if (hostname is not null && host.Text("hostnameSource") == "certificate") named = " Its name was read from the certificate it presented and resolves to this address; there is no reverse DNS record.";
            endpoints = host.Objects("endpoints", MaxEndpoints);
            ssh = host.Objects("ssh", MaxSshServers);
            unread = [.. host.Texts("openUnread", MaxEndpoints).Where(p => p.Length is > 0 and <= 5 && p.All(char.IsAsciiDigit))];
            // A host is worth a record when it answered TLS or SSH. One that did neither should not be in the scan.
            if (endpoints.Count == 0 && ssh.Count == 0) throw RowRejectedException.Missing("endpoints");
            listed = host.Boolean("public") == true;
            if (listed && scan.Tool is null)
            {
                // A public name is tested on one port, by TLS only. Anything more is not what a person approved.
                if (hostname is null || !PublicName.IsValid(hostname)) throw RowRejectedException.Invalid("hostname", "is not a full public host name");
                if (ssh.Count > 0) throw RowRejectedException.Invalid("ssh", "is not read for a public name");
                if (endpoints.Any(e => e.Integer("port") != PublicPort) || unread.Any(p => p != "443")) throw RowRejectedException.Invalid("endpoints", "may only hold port 443 for a public name");
            }
        }
        catch (RowRejectedException e) { refused = e; address = ""; hostname = null; endpoints = []; ssh = []; listed = false; }
        if (refused is not null)
        {
            yield return (at, () => throw refused);
            yield break;
        }

        var name = hostname ?? address;
        // What the host's records are keyed by. A public name answers from addresses that change and that other sites
        // may share, so the name is its identity and the address is only stated as what answered this time.
        var answeredFrom = address;
        if (listed) address = name;
        // Host records take the time of the host's newest handshake, so a later scan outranks an earlier one.
        DateTimeOffset? seen = null;
        foreach (var e in endpoints.Concat(ssh))
            if (e.Text("observedAt") is { } text && SourceTime.TryParseIso(text, out var t, out _) && (seen is null || t > seen)) seen = t;
        var ports = endpoints.Select((e, i) => (Reader: e, Port: (int)e.RequiredIntegerOr(i), Index: i)).ToList();
        var sshPorts = ssh.Select((e, i) => (Reader: e, Port: (int)e.RequiredIntegerOr(i), Index: i)).ToList();
        // A port that answered both ways is listed once, as TLS, which is how it was found first.
        var specs = ports.Where(p => p.Port > 0).Select(p => new EndpointSpec(name, p.Port, "TCP", "TLS"))
            .Concat(sshPorts.Where(p => p.Port > 0).Select(p => new EndpointSpec(name, p.Port, "TCP", "SSH"))).DistinctBy(s => s.Port).ToList();
        string[] discovered = scan.Tool is not null
            ? [$"Found in the results of {scan.Scanner}, a test tool that a person ran.{(listed ? $" It is known by its name{(answeredFrom.Length > 0 ? $"; it answered from {answeredFrom}, and that address can change and may be shared with other sites" : "")}." : "")} Owner, purpose and criticality are not known from a test."]
            : listed
            ? [$"A public name that a person listed for this scan, stating that the organization owns it or may test it. It answered from {answeredFrom} this time; that address can change and may be shared with other sites. Owner, purpose and criticality are not known from a scan."]
            : [$"Discovered by a scan of {scan.Range}. Owner, purpose and criticality are not known from a scan.{named}"];
        // A port that answered and completed no TLS handshake is named, so it does not pass for "nothing there".
        string[] silent = unread.Count == 0 ? [] : [$"ports: {string.Join(", ", unread)} answered the scan but completed no TLS handshake. Nothing is known about what runs there or how it is protected."];
        var banner = ssh.Select(e => e.Text("banner")).FirstOrDefault(b => b is { Length: > 0 });
        var system = SshBanner.OperatingSystem(banner);
        string[] platform = banner is null ? [] : [system is null
            ? $"operating system: the SSH server calls itself '{SshBanner.Software(banner)}' and does not name its operating system."
            : $"operating system: read from the line the SSH server sends before login ('{SshBanner.Software(banner)}'). A server can be set to say something else."];

        yield return (at, () =>
        {
            var r = new SystemRecord { NativeKey = $"system/{address}", SourceRevision = "", RevisionMethod = "digest", ObservedAt = seen, ContentDigest = "", RowLocator = at, Name = name, SystemClass = "Discovered host", Uncertainty = discovered };
            return Stamp(r, RecordDigest.System(r));
        }
        );
        yield return (at, () =>
        {
            var r = new ServiceRecord { NativeKey = $"service/{address}", SourceRevision = "", RevisionMethod = "digest", ObservedAt = seen, ContentDigest = "", RowLocator = at, Name = name, SystemNativeKey = $"system/{address}", Uncertainty = discovered };
            return Stamp(r, RecordDigest.Service(r));
        }
        );
        yield return (at, () =>
        {
            var r = new AssetRecord
            {
                NativeKey = $"asset/{address}",
                SourceRevision = "",
                RevisionMethod = "digest",
                ObservedAt = seen,
                ContentDigest = "",
                RowLocator = at,
                Name = name,
                AssetClass = "server",
                OperatingSystem = system,
                SystemNativeKey = $"system/{address}",
                Hostnames = hostname is null ? [] : [hostname],
                Addresses = listed ? [] : [address],
                Endpoints = specs,
                Uncertainty = [.. discovered, .. platform, .. silent],
            };
            return Stamp(r, RecordDigest.Asset(r));
        }
        );

        foreach (var (reader, port, i) in ports)
        {
            var locator = $"{at}.endpoints[{i}]";
            if (port <= 0)
            {
                yield return (locator, () => throw RowRejectedException.Invalid(reader.PathOf("port"), "is not a port from 1 to 65535"));
                continue;
            }
            var spec = new EndpointSpec(name, port, "TCP", "TLS");
            yield return (locator, () =>
            {
                var r = new ServiceSegmentRecord
                {
                    NativeKey = $"segment/{address}/{port}",
                    SourceRevision = "",
                    RevisionMethod = "digest",
                    ObservedAt = seen,
                    ContentDigest = "",
                    RowLocator = locator,
                    ServiceNativeKey = $"service/{address}",
                    Sequence = port,
                    Name = $"Network → {name}:{port}",
                    InitiatorClientGroup = NetworkClients,
                    TargetAssetNativeKey = $"asset/{address}",
                    TargetEndpoint = spec,
                    Uncertainty = [scan.Tool is not null ? "initiator: any client that can reach this address. The test does not know which clients connect." : listed ? "initiator: anyone on the internet. The scan does not know which clients connect." : "initiator: any client that can reach this address. The scan does not know which clients connect."],
                };
                return Stamp(r, RecordDigest.ServiceSegment(r));
            }
            );
            yield return (locator, () => Result(reader, scan, address, name, port, locator, listed ? answeredFrom : null));
            // A scan sees the one certificate the server gave it. A test tool asks for every kind and can find several.
            var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var shown in scan.Tool is null ? [reader] : reader.Objects("certificates", MaxEndpoints))
            {
                if (shown.Object("certificate") is { } certificate)
                {
                    said.Add(certificate.Text("sha256") ?? "");
                    yield return ($"{locator}.certificate", () => Certificate(certificate, reader, $"{locator}.certificate", scan.Tool is not null));
                    yield return ($"{locator}.certificate", () => Use(certificate, reader, address, name, port, $"{locator}.certificate"));
                }
                // The rest of the chain the server sent: the authorities that signed its certificate. They live far longer
                // than a server certificate, which is why they matter first when signatures have to change.
                var links = shown.Objects("chain", MaxChain);
                for (var c = 0; c < links.Count; c++)
                {
                    var (link, position, where) = (links[c], c + 1, $"{locator}.chain[{c}]");
                    // Two certificates of one server often share their authorities.
                    if (scan.Tool is not null && !said.Add(link.Text("sha256") ?? "")) continue;
                    yield return (where, () => Certificate(link, reader, where, scan.Tool is not null));
                    yield return (where, () => Use(link, reader, address, name, port, where, position));
                }
            }
        }

        var tlsPorts = ports.Select(p => p.Port).ToHashSet();
        foreach (var (reader, port, i) in sshPorts)
        {
            var locator = $"{at}.ssh[{i}]";
            if (port <= 0)
            {
                yield return (locator, () => throw RowRejectedException.Invalid(reader.PathOf("port"), "is not a port from 1 to 65535"));
                continue;
            }
            if (tlsPorts.Contains(port)) continue;
            var spec = new EndpointSpec(name, port, "TCP", "SSH");
            yield return (locator, () =>
            {
                var r = new ServiceSegmentRecord
                {
                    NativeKey = $"segment/{address}/{port}",
                    SourceRevision = "",
                    RevisionMethod = "digest",
                    ObservedAt = seen,
                    ContentDigest = "",
                    RowLocator = locator,
                    ServiceNativeKey = $"service/{address}",
                    Sequence = port,
                    Name = $"Network → {name}:{port} (SSH)",
                    InitiatorClientGroup = NetworkClients,
                    TargetAssetNativeKey = $"asset/{address}",
                    TargetEndpoint = spec,
                    Uncertainty = ["initiator: any client that can reach this address. The scan does not know who logs in."],
                };
                return Stamp(r, RecordDigest.ServiceSegment(r));
            }
            );
            yield return (locator, () => SshResult(reader, scan, address, name, port, locator));
        }
    }

    private static T Stamp<T>(T record, string digest) where T : NormalizedRecord => record with { SourceRevision = digest, ContentDigest = digest };

    /// <summary>What an SSH server offered for key exchange, as it announced it to every caller before login.</summary>
    private static ScanResultRecord SshResult(FieldReader server, Scan scan, string address, string name, int port, string locator)
    {
        var observedAt = ObservedAt(server, out var offset);
        var banner = server.Text("banner");
        // The list also carries markers that are not methods (strict key exchange, extension info). They are left out.
        var methods = SshNames(server, "kex").Where(m => !m.StartsWith("kex-strict-", StringComparison.Ordinal) && !m.StartsWith("ext-info-", StringComparison.Ordinal)).ToList();
        var hostKeys = SshNames(server, "hostKeys");
        var ciphers = SshNames(server, "ciphers");
        var macs = SshNames(server, "macs");
        List<InventoryItem> items = [.. Listed(CryptoFunction.HandshakeAuthentication, hostKeys), .. Listed(CryptoFunction.DataProtection, ciphers), .. Listed(CryptoFunction.Hash, macs)];
        var offered = methods.Any(IsPostQuantum);
        var kind = methods.Count == 0 ? ScanResultKinds.Other : offered ? ScanResultKinds.PqcOffered : ScanResultKinds.PqcNotOffered;

        var reasons = new List<string>(server.Uncertainty);
        if (offered) reasons.Add("result: an offer is not evidence that any client negotiated it. An SSH client and server use the first method on the client's list that both support");
        if (kind == ScanResultKinds.PqcNotOffered) reasons.Add("result: this is the server's full list at the time it was read. None of the methods on it is post-quantum");
        if (kind == ScanResultKinds.Other) reasons.Add("result: the server identified itself but its key exchange offer was not read, so nothing is known about its methods");
        var weak = methods.Where(m => m.Contains("sha1", StringComparison.OrdinalIgnoreCase)).ToList();
        if (weak.Count > 0) reasons.Add($"weak: the server still offers {string.Join(", ", weak)}, which rest on SHA-1 and should be switched off whatever else is done");
        if (Weak(CryptoFunction.HandshakeAuthentication, hostKeys) is { } oldKeys) reasons.Add($"weak: host key method {oldKeys}");
        if (Weak(CryptoFunction.DataProtection, ciphers) is { } oldCiphers) reasons.Add($"weak: cipher {oldCiphers}");
        if (Weak(CryptoFunction.Hash, macs) is { } oldMacs) reasons.Add($"weak: MAC {oldMacs}");
        if (hostKeys.Count > 0)
        {
            var quantumSafeKeys = hostKeys.Where(SshBanner.PostQuantumHostKey).ToList();
            reasons.Add(quantumSafeKeys.Count > 0
                ? $"authentication: the server proves who it is with {string.Join(", ", hostKeys)}. Of these, {string.Join(", ", quantumSafeKeys)} is post-quantum"
                : $"authentication: the server proves who it is with {string.Join(", ", hostKeys)}. None of these is post-quantum. Recorded sessions are not at risk from this: forging a host key needs a quantum computer at the moment of the login. Plan the change: OpenSSH 10.6 and later support ssh-mldsa44-ed25519");
        }
        if (SshBanner.Advice(banner, methods) is { } advice) reasons.Add("advice: " + advice);

        var context = string.Create(CultureInfo.InvariantCulture,
            $"{scan.Scanner} connected to {address} port {port} from inside {scan.Range}, read the identification line and key exchange offer that an SSH server sends before any login, and hung up. It did not start a key exchange or a login. The server said: {banner ?? "nothing readable"}. Methods offered: {(methods.Count == 0 ? "not read" : string.Join(", ", methods))}.");
        var record = new ScanResultRecord
        {
            NativeKey = $"ssh/{address}/{port}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = observedAt,
            OriginalOffset = offset,
            ContentDigest = "",
            RowLocator = locator,
            ScanId = scan.Id,
            ScanName = $"Scan of {scan.Range}",
            Scanner = scan.Scanner,
            TargetHostname = name,
            TargetAddress = address,
            Port = port,
            Transport = "TCP",
            Service = "SSH",
            Items = items,
            PluginId = SshPlugin,
            PluginName = "SSH key exchange methods offered",
            PluginVersion = "1",
            ResultKind = kind,
            OfferedGroups = methods,
            TestContext = context.Length > 3900 ? context[..3900] : context,
            EvidenceState = offered ? EvidenceState.Offered : EvidenceState.Tested,
            Method = ObservationMethod.Scanner,
            Uncertainty = reasons,
        };
        return Stamp(record, TenableDigest.ScanResult(record));
    }

    private static IEnumerable<InventoryItem> Listed(string function, IEnumerable<string> names) => names.Distinct(StringComparer.Ordinal).Select(n => new InventoryItem(function, n, null, AlgorithmRegistry.Ssh));

    /// <summary>The names on a list that are a problem today, each group with its reason. Null when none is.</summary>
    private static string? Weak(string function, IReadOnlyList<string> names)
    {
        var weak = names.Distinct(StringComparer.Ordinal).Select(n => (Name: n, Reason: AlgorithmRegistry.ClassifySsh(function, n).WeaknessReason)).Where(n => n.Reason is not null)
            .GroupBy(n => n.Reason).Select(g => $"{string.Join(", ", g.Select(n => n.Name))}. {g.Key}").ToList();
        return weak.Count == 0 ? null : string.Join(" Also ", weak);
    }

    private static IReadOnlyList<string> SshNames(FieldReader server, string name)
    {
        var names = server.Texts(name, MaxSshNames);
        foreach (var n in names)
            if (n.Length > 64 || !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '@' or '+'))
                throw RowRejectedException.Invalid(server.PathOf(name), "holds something that is not a method name");
        return names;
    }

    private static DateTimeOffset ObservedAt(FieldReader endpoint, out string? offset)
    {
        if (!SourceTime.TryParseIso(endpoint.RequiredText("observedAt"), out var at, out offset))
            throw RowRejectedException.Invalid(endpoint.PathOf("observedAt"), "is not an ISO 8601 time with a zone");
        return at;
    }

    /// <summary>The signature the server made in the handshake: a TLS name (rsa_pss_rsae_sha256), or a kind and a hash (RSA-PSS+SHA256).</summary>
    private static string? Signature(FieldReader endpoint)
    {
        var name = endpoint.Text("signature");
        if (name is null) return null;
        return name.Length <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+') ? name : throw RowRejectedException.Invalid(endpoint.PathOf("signature"), "is not the name of a signature");
    }

    /// <summary>
    /// Before TLS 1.3 a handshake shows only how large a Diffie-Hellman group is. Divers up to version 4 called every such group
    /// ffdhe and its size, which names one exact group; it is read as the size it is.
    /// </summary>
    private static string? Group(string? chosen, bool older) =>
        older && chosen is not null && chosen.StartsWith("ffdhe", StringComparison.OrdinalIgnoreCase) && chosen[5..].All(char.IsAsciiDigit) ? "DH-" + chosen[5..] : chosen;

    /// <summary>SSL 2.0 to TLS 1.1 and DTLS 1.0: RFC 6176, RFC 7568 and RFC 8996 end their use.</summary>
    private static bool Deprecated(string? protocol) => AlgorithmRegistry.TlsVersion(protocol, null) is "SSL 2.0" or "SSL 3.0" or "TLS 1.0" or "TLS 1.1";

    private static IReadOnlyList<string> Groups(FieldReader endpoint, string name)
    {
        var groups = endpoint.Texts(name, MaxGroups);
        foreach (var group in groups)
            if (group.Length > 64 || !group.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                throw RowRejectedException.Invalid(endpoint.PathOf(name), "holds something that is not a group name");
        return groups;
    }

    /// <summary>
    /// The registry's one rule for "is this key exchange post-quantum": ML-KEM alone or in a hybrid, in SSH also
    /// Streamlined NTRU Prime (sntrup761), and the obsolete Kyber drafts. Which of those follows a standard is a
    /// separate question, answered by the registry's standing of the name.
    /// </summary>
    public static bool IsPostQuantum(string group) => AlgorithmRegistry.IsPostQuantumKeyExchange(group);

    /// <param name="publicFrom">For a public name, the address that answered; the record is then keyed by the name.</param>
    private static ScanResultRecord Result(FieldReader endpoint, Scan scan, string address, string name, int port, string locator, string? publicFrom = null)
    {
        var observedAt = ObservedAt(endpoint, out var offset);
        var accepted = Groups(endpoint, "groupsAccepted");
        var refused = Groups(endpoint, "groupsRefused");
        var protocol = endpoint.Text("protocol");
        var cipher = endpoint.Text("cipher");
        var starttls = endpoint.Text("starttls");
        var sni = endpoint.Text("sni");
        // Only TLS 1.3 can carry a quantum-safe group. A scan that reports one accepted under an older version was
        // answered with a key exchange that used no group at all (RSA key transport, or plain Diffie-Hellman), so the
        // claim is dropped and the server is recorded as not accepting it.
        var older = protocol is not null && protocol != "TLSv1.3";
        var chosen = Group(endpoint.Text("group"), older);
        var signature = Signature(endpoint);
        if (older)
        {
            refused = [.. refused.Concat(accepted.Where(IsPostQuantum)).Distinct(StringComparer.OrdinalIgnoreCase)];
            accepted = [.. accepted.Where(g => !IsPostQuantum(g))];
        }
        var tested = accepted.Concat(refused).ToList();
        var testedPq = tested.Any(IsPostQuantum);
        var offered = accepted.Any(IsPostQuantum);
        // A negative needs a test, or a server that cannot speak the one version that carries post-quantum groups.
        var kind = offered ? ScanResultKinds.PqcOffered : testedPq || older ? ScanResultKinds.PqcNotOffered : ScanResultKinds.Other;

        var reasons = new List<string>(endpoint.Uncertainty);
        if (scan.Tool is not null) reasons.AddRange(endpoint.Texts("notes", 16));
        if (offered) reasons.Add("result: an offer is not evidence that any client negotiated it");
        if (offered && chosen is not null) reasons.Add(IsPostQuantum(chosen)
            ? $"preference: offered the scanner's usual list of groups, the server chose {chosen}, a quantum-safe one"
            : $"preference: offered the scanner's usual list of groups, the server chose {chosen}, a classical one. A client that offers both may still get a classical connection");
        if (offered && accepted.Any(g => !IsPostQuantum(g))) reasons.Add("classical: the server also still accepts classical groups, which every client without quantum-safe support will use");
        if (older) reasons.Add($"result: the server speaks {protocol} at most. Quantum-safe key exchange needs TLS 1.3, so this server cannot accept it the way it runs now");
        else if (kind == ScanResultKinds.PqcNotOffered) reasons.Add("result: a scanner negative is limited to the tested path and time. It does not show that post-quantum key exchange is unsupported elsewhere");
        if (older && cipher is not null && KeyTransport(cipher)) reasons.Add($"key exchange: the server chose {cipher}, which uses RSA key transport. There is no forward secrecy: whoever gets the server's key later, or a quantum computer, can read every recorded connection");
        var agreed = chosen is null ? null : AlgorithmRegistry.ClassifyGroup(chosen);
        if (agreed?.WeaknessReason is { } small) reasons.Add($"weak: the server agreed its key with {chosen}. {small}");
        if (signature is not null)
        {
            var signed = AlgorithmRegistry.ClassifySignature(signature);
            if (signed.WeaknessReason is { } old) reasons.Add($"weak: the server signed the handshake with {signature}. {old}");
            reasons.Add($"authentication: the server proved who it is with {signature}, which is " + (signed.Classification switch
            {
                CryptoClass.Classical => "not quantum-safe. Recorded traffic is not at risk from this: forging it needs a quantum computer at the moment of the connection",
                CryptoClass.Unknown => "a signature that is not known here",
                _ when signed.Weakness is not null => "not quantum-safe: it is a withdrawn draft or broken",
                _ => "quantum-safe",
            }));
        }
        if (Deprecated(protocol)) reasons.Add($"weak: {protocol} is no longer considered safe, quantum computers aside");
        if (kind == ScanResultKinds.Other) reasons.Add(scan.Tool is not null ? "result: " + scan.Tool.NotTested : "result: the scanner's TLS library could not offer a post-quantum group, so this endpoint was not tested for one");
        if (protocol is null) reasons.Add(scan.Tool is not null ? "protocol: the file does not settle which version of TLS is the newest this server speaks" : "protocol: the handshake did not report a protocol version");
        // What the owner of the server can do, in one sentence. Key exchange is a setting of the server's TLS software;
        // the certificate plays no part in it.
        if (older) reasons.Add("advice: turn on TLS 1.3 on this server first, since quantum-safe key exchange exists only there. Then let it offer X25519MLKEM768");
        else if (kind == ScanResultKinds.PqcNotOffered && protocol is null) reasons.Add("advice: check that the server speaks TLS 1.3, then let it offer X25519MLKEM768. Its certificate does not have to change for this");
        else if (kind == ScanResultKinds.PqcNotOffered) reasons.Add("advice: the server speaks TLS 1.3 and refused every quantum-safe group it was offered. Update its TLS software or add X25519MLKEM768 to its list of groups; OpenSSL offers it from version 3.5. Its certificate does not have to change for this");
        else if (offered && chosen is not null && !IsPostQuantum(chosen)) reasons.Add("advice: put a quantum-safe group such as X25519MLKEM768 first in the server's list of groups, so that clients which support it use it");

        // A group the test did not offer alone, such as plain Diffie-Hellman, is on no other list.
        List<InventoryItem> items = [];
        if (signature is not null) items.Add(new(CryptoFunction.HandshakeAuthentication, signature, null, null));
        if (chosen is not null && agreed!.Family == "DH" && !accepted.Contains(chosen, StringComparer.OrdinalIgnoreCase)) items.Add(new(CryptoFunction.KeyEstablishment, chosen, null, null));

        var tests = tested.Count == 0 ? "none" : string.Join(", ", tested);
        var context = scan.Tool is not null
            ? FormattableString.Invariant($"A person ran {scan.Scanner} against {name} port {port}{(string.IsNullOrEmpty(publicFrom) ? "" : ", which answered from " + publicFrom)}, and sent the result as a file. Key-exchange groups with a result: {tests}. No other group has one.")
              + (starttls is null ? "" : $" The service was first asked to switch to TLS, the way a {starttls} client does (STARTTLS).") + (sni is null ? "" : $" The name {sni} was sent, as a client would send it.")
            : (
            publicFrom is null
                ? FormattableString.Invariant($"{scan.Scanner} ({scan.Tls}) opened TLS handshakes to {address} port {port} from inside {scan.Range}, offering one key-exchange group at a time. {Tested(tested)}")
                : FormattableString.Invariant($"{scan.Scanner} ({scan.Tls}) opened TLS handshakes to the public name {name} on port {port}, which answered from {publicFrom}, offering one key-exchange group at a time. A person listed this name for the scan. {Tested(tested)}"))
            + " Other groups were not tested."
            + (starttls is null ? "" : $" The service was first asked to switch to TLS, the way a {starttls} client does (STARTTLS).")
            + (sni is null ? " No name was sent, so a server that chooses its certificate by name answered with its default." : $" The name {sni} was sent, as a client would send it.");
        var record = new ScanResultRecord
        {
            NativeKey = $"tls/{address}/{port}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = observedAt,
            OriginalOffset = offset,
            ContentDigest = "",
            RowLocator = locator,
            ScanId = scan.Id,
            ScanName = scan.Tool is not null ? $"Results of {scan.Scanner}" : publicFrom is null ? $"TLS scan of {scan.Range}" : "TLS test of listed public names",
            Scanner = scan.Scanner,
            TargetHostname = name,
            TargetAddress = publicFrom is null ? address : null,
            Port = port,
            Transport = "TCP",
            Service = protocol,
            Items = items,
            PluginId = scan.Tool?.Plugin ?? GroupsPlugin,
            PluginName = "Key-exchange groups accepted",
            PluginVersion = scan.Tool is null ? "1" : scan.Tool.Version,
            ResultKind = kind,
            OfferedGroups = accepted,
            TestContext = context,
            EvidenceState = offered ? EvidenceState.Offered : EvidenceState.Tested,
            Method = ObservationMethod.Scanner,
            Uncertainty = reasons,
        };
        return Stamp(record, TenableDigest.ScanResult(record));
    }

    /// <summary>What stands before and after the groups with a result in the context of a TLS test: our own scan's, then a tool's. Older records hold these words, so they stay.</summary>
    public static readonly (string Before, string After) ScanTried = (" Tested: ", ". Other groups were not tested."), ToolTried = (" Key-exchange groups with a result: ", ". No other group has one.");

    private static string Tested(IReadOnlyList<string> groups) => $"Tested: {(groups.Count == 0 ? "none" : string.Join(", ", groups))}.";

    [GeneratedRegex(@" Tested: ([A-Za-z0-9_-]+(?:, [A-Za-z0-9_-]+)*)\. Other groups were not tested\.")]
    private static partial Regex TestedText();

    /// <summary>The groups a scan offered one at a time, read back from the context it stored. Those it did not accept, it refused.</summary>
    public static IReadOnlyList<string> TestedGroups(string? testContext) =>
        testContext is not null && TestedText().Match(testContext) is { Success: true } match && match.Groups[1].Value is not "none" and var groups ? groups.Split(", ") : [];

    /// <summary>
    /// Whether a cipher suite of TLS 1.2 or older uses RSA key transport: it names no Diffie-Hellman exchange.
    /// Both ways of writing a suite are read: ECDHE-RSA-AES256-GCM-SHA384 and TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384.
    /// </summary>
    public static bool KeyTransport(string cipher) =>
        AlgorithmRegistry.ClassifyKeyExchange(null, null, cipher).Family == AlgorithmRegistry.ClassifyKeyExchange("rsa").Family;

    private static string Fingerprint(FieldReader certificate)
    {
        var sha = certificate.RequiredText("sha256", 128).Replace(":", "", StringComparison.Ordinal).ToLowerInvariant();
        return sha.Length == 64 && sha.All(Uri.IsHexDigit) ? sha : throw RowRejectedException.Invalid(certificate.PathOf("sha256"), "is not a SHA-256 fingerprint");
    }

    /// <summary>The endpoint presented this certificate in a handshake: an observed use, by the scanner.</summary>
    private static CertificateUseRecord Use(FieldReader certificate, FieldReader endpoint, string address, string name, int port, string locator, int position = 0)
    {
        var sha = Fingerprint(certificate);
        var at = ObservedAt(endpoint, out var offset);
        var digest = Canonical.Digest(("kind", RecordKinds.CertificateUse), ("sha256", sha), ("address", address), ("port", port), ("observedAt", at));
        return new CertificateUseRecord
        {
            NativeKey = $"use/{address}/{port}/{sha}",
            SourceRevision = digest,
            RevisionMethod = "digest",
            ObservedAt = at,
            OriginalOffset = offset,
            ContentDigest = digest,
            RowLocator = locator,
            Sha256 = sha,
            // A certificate that names itself as its issuer is a root; anything else above the server's own is an intermediate.
            Role = position == 0 ? "serverLeaf" : certificate.Text("subject") is { } subject && subject == certificate.Text("issuer") ? "root" : "intermediate",
            ChainPosition = position,
            Hostname = name,
            Port = port,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.Scanner,
        };
    }

    private static CertificateRecord Certificate(FieldReader certificate, FieldReader endpoint, string locator, bool curve)
    {
        var sha = Fingerprint(certificate);
        DateTimeOffset? Time(string name) => certificate.Text(name) is { } text && SourceTime.TryParseIso(text, out var at, out _) ? at : null;
        var record = new CertificateRecord
        {
            NativeKey = $"certificate/{sha}",
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = ObservedAt(endpoint, out var offset),
            OriginalOffset = offset,
            ContentDigest = "",
            RowLocator = locator,
            Sha256 = sha,
            SubjectCommonName = certificate.Text("subject"),
            SubjectAlternativeNames = certificate.Texts("names", 20),
            IssuerCommonName = certificate.Text("issuer"),
            SerialNumber = certificate.Text("serial"),
            NotBefore = Time("notBefore"),
            NotAfter = Time("notAfter"),
            SubjectKeyAlgorithm = certificate.Text("keyAlgorithm"),
            SubjectKeyBits = (int?)certificate.Integer("keyBits", 1, 1_000_000, allowText: true),
            // A tool sends the certificate itself, so its curve is known. The diver sends the size of the key.
            SubjectKeyParameters = curve ? certificate.Text("keyParameters") : null,
            SignatureAlgorithm = certificate.Text("signatureAlgorithm"),
            Origin = "observed",
            EvidenceState = EvidenceState.Observed,
            Uncertainty = certificate.Uncertainty,
        };
        var digest = Canonical.Digest(("kind", RecordKinds.Certificate), ("sha256", record.Sha256), ("subject", record.SubjectCommonName), ("issuer", record.IssuerCommonName),
            ("serial", record.SerialNumber), ("notBefore", record.NotBefore), ("notAfter", record.NotAfter), ("keyAlgorithm", record.SubjectKeyAlgorithm),
            ("keyBits", record.SubjectKeyBits), ("signatureAlgorithm", record.SignatureAlgorithm), ("origin", record.Origin));
        return Stamp(record, record.SubjectKeyParameters is null ? digest : Canonical.Digest(("record", digest), ("keyParameters", record.SubjectKeyParameters)));
    }
}

/// <summary>What the line an SSH server sends before login says about the machine. Only what it states; nothing guessed.</summary>
public static class SshBanner
{
    /// <summary>
    /// Host key methods that are post-quantum, alone or in a hybrid. OpenSSH 10.4 (July 2026) added ssh-mldsa44-ed25519 as an experiment
    /// that is off by default, and 10.6 (October 2026) switched it on: https://www.openssh.org/releasenotes.html.
    /// </summary>
    public static bool PostQuantumHostKey(string method) => AlgorithmRegistry.ClassifySsh(CryptoFunction.HandshakeAuthentication, method) is { Weakness: null } key && AlgorithmRegistry.IsPqSelection(key.Classification);

    /// <summary>The OpenSSH version a banner states, as (major, minor); null for other software or an unreadable version.</summary>
    public static (int Major, int Minor)? OpenSshVersion(string? banner)
    {
        if (banner is null) return null;
        var at = banner.IndexOf("OpenSSH_", StringComparison.Ordinal);
        if (at < 0) return null;
        var digits = new string([.. banner[(at + 8)..].TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]).Split('.');
        return digits.Length >= 2 && int.TryParse(digits[0], out var major) && int.TryParse(digits[1], out var minor) ? (major, minor) : null;
    }

    /// <summary>
    /// What the owner of the machine can do, judged by the offer first and the version second, because distributions
    /// carry changes back into older version numbers. The versions are from the OpenSSH release notes: 8.5 brought
    /// sntrup761x25519-sha512, off by default, 8.9 put it on the default list, 9.9 added mlkem768x25519-sha256, and 10.0 made it the default.
    /// </summary>
    public static string? Advice(string? banner, IReadOnlyList<string> methods)
    {
        if (methods.Count == 0) return null;
        if (methods.Any(m => m.Contains("mlkem", StringComparison.OrdinalIgnoreCase)))
            return "nothing to do about key exchange on this server. It offers ML-KEM, the NIST standard. A login uses it only when the client offers it too, which OpenSSH clients do from version 9.9";
        if (methods.Any(m => m.Contains("sntrup", StringComparison.OrdinalIgnoreCase)))
            return "the server offers sntrup761, which protects recorded logins but is not a NIST standard. OpenSSH 9.9 and later add ML-KEM; plan that upgrade if you are held to NIST algorithms";
        return OpenSshVersion(banner) switch
        {
            null => "the server offers no quantum-safe key exchange. Check whether its SSH software has a version that does",
            { Major: >= 9 } or { Major: 8, Minor: >= 9 } => "this OpenSSH version supports quantum-safe key exchange, yet the server does not offer it, so it was probably switched off. Check KexAlgorithms in sshd_config and the system-wide crypto policy",
            { Major: 8, Minor: >= 5 } => "this OpenSSH version supports quantum-safe key exchange and leaves it off by default. Add sntrup761x25519-sha512@openssh.com to KexAlgorithms in sshd_config, then scan again. If the server refuses that name, upgrade the operating system instead",
            _ => "this OpenSSH is older than 8.5, the first version with sntrup761. Upgrade the operating system release, then scan again",
        };
    }

    /// <summary>The software part of "SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13": everything after the protocol version.</summary>
    public static string Software(string banner)
    {
        var parts = banner.Split('-', 3);
        return (parts.Length == 3 ? parts[2] : banner).Trim();
    }

    /// <summary>
    /// The operating system, when the banner names it. Distributions that add their name (Ubuntu, Debian, Raspberry
    /// Pi OS) are Linux. Plain OpenSSH runs on Linux, BSD and macOS alike, so it is called Unix-like and no more.
    /// </summary>
    public static string? OperatingSystem(string? banner)
    {
        if (string.IsNullOrWhiteSpace(banner)) return null;
        bool Has(string text) => banner.Contains(text, StringComparison.OrdinalIgnoreCase);
        return Has("Ubuntu") ? "Linux (Ubuntu)"
            : Has("Raspbian") ? "Linux (Raspberry Pi OS)"
            : Has("Debian") ? "Linux (Debian)"
            : Has("FreeBSD") ? "FreeBSD"
            : Has("NetBSD") ? "NetBSD"
            : Has("for_Windows") ? "Windows"
            : Has("dropbear") ? "Linux or another embedded system (Dropbear SSH)"
            : Has("OpenSSH") ? "Linux or another Unix-like system (OpenSSH)"
            : null;
    }
}

internal static class TlsScanFields
{
    /// <summary>The port, or 0 when it is missing or out of range, so one bad endpoint does not reject its host.</summary>
    public static long RequiredIntegerOr(this FieldReader endpoint, int _)
    {
        try { return endpoint.RequiredInteger("port", 1, 65535); }
        catch (RowRejectedException) { return 0; }
    }
}
