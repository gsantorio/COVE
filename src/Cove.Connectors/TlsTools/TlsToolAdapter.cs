using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CertificateFiles;
using Cove.Connectors.Parsing;
using Cove.Connectors.TlsScan;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.TlsTools;

/// <summary>What one tool found at one address and port.</summary>
/// <param name="Protocol">The newest version the server speaks, as a scan writes it. Null when the file does not settle it.</param>
/// <param name="Certificates">Each certificate the server has, followed by the authorities it sent with it. A server can have several and picks one for each client.</param>
/// <param name="Notes">What the file does not settle and what of it was not read.</param>
internal sealed record ToolServer(string Locator, string? Host, string? Address, int Port, string? Protocol, IReadOnlyList<string> Accepted, IReadOnlyList<string> Refused,
    IReadOnlyList<IReadOnlyList<byte[]>> Certificates, string? StartTls, string? Sni, IReadOnlyList<string> Notes)
{
    /// <summary>The answer that counts when one name was tested at several addresses: the least good one.</summary>
    public int Order => Accepted.Any(TlsScanAdapter.IsPostQuantum) ? 2 : Refused.Any(TlsScanAdapter.IsPostQuantum) || Protocol is not null and not "TLSv1.3" ? 0 : 1;
}

/// <param name="Refused">Servers the tool names without any result, each with the reason.</param>
internal sealed record ToolFile(string Tool, string Plugin, string? Version, DateTimeOffset TestedAt, string NotTested, IReadOnlyList<ToolServer> Servers, IReadOnlyList<(string Locator, string Reason)> Refused);

/// <summary>
/// Reads the JSON results of testssl.sh and of sslyze, which a person ran. Each server gets the records a scan of COVE's own diver gives, by
/// the same code, so the same rules judge it. Only the findings named here are read; the others are counted. Nothing is started and nothing is
/// connected to. See docs/connectors/tls-test-tools.md.
/// </summary>
public sealed partial class TlsToolAdapter : IFileAdapter
{
    public const string Kind = "tls.test-tools";
    public const string PasswordMessage = "This file contains a password that was given to the test tool. Run the tool without it, or remove it from the file, and change a password that was sent by mistake.";
    private const int MaxChain = 4, MaxCertificates = 8;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["testssl.sh 3.2 and 3.3 (--jsonfile, --jsonfile-pretty)", "sslyze 6 and 7 (--json_out)"],
        AcceptedContentTypes = ["application/json"],
        RecordKinds = [RecordKinds.System, RecordKinds.Service, RecordKinds.Asset, RecordKinds.ServiceSegment, RecordKinds.ScanResult, RecordKinds.Certificate, RecordKinds.CertificateUse],
        EvidenceStates = [EvidenceState.Offered, EvidenceState.Tested, EvidenceState.Observed],
        IdStrategy = "Native key from the tested address, or from the name when the address is public, and the port. A later file revises the same record; revision is a digest.",
        DeletionSemantics = "none",
        MinimumPrivileges = "None. A person runs the tool and sends its result file.",
        HealthCheck = "The file is parsed whole before anything is stored. Freshness follows from the time of the test.",
        FieldAllowlist =
        [
            "version", "startTime", "Invocation", "scanResult[].targetHost", "scanResult[].ip", "scanResult[].port", "scanResult[].rDNS",
            "id", "ip", "port", "finding", .. TestSslFile.Ids.Select(i => "finding:" + i),
            "sslyze_version", "date_scans_completed", "server_scan_results[].server_location.hostname", "server_scan_results[].server_location.ip_address", "server_scan_results[].server_location.port",
            "server_scan_results[].network_configuration.tls_server_name_indication", "server_scan_results[].network_configuration.tls_opportunistic_encryption",
            "server_scan_results[].connectivity_result.highest_tls_version_supported", "server_scan_results[].scan_result.supported_groups", "server_scan_results[].scan_result.elliptic_curves",
            "server_scan_results[].scan_result.*_cipher_suites.is_tls_version_supported", "server_scan_results[].scan_result.certificate_info.certificate_deployments[].received_certificate_chain[].as_pem",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, ["testedAt"], (name, value) =>
        value.ValueKind == JsonValueKind.String && SourceTime.TryParseIso(value.GetString()!, out _, out _) ? null
            : new ConfigIssue(name, ErrorCodes.InvalidValue, "'testedAt' must be a time with a zone, such as 2026-12-01T18:00:00Z."));

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (ValidateConfig(manifest.Options) is [var issue, ..]) throw new AdapterDocumentException(ErrorCodes.InvalidValue, issue.SafeMessage);
        DateTimeOffset? stated = manifest.Options is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("testedAt", out var t) && SourceTime.TryParseIso(t.GetString()!, out var at, out _) ? at : null;
        // One server fills half a megabyte in a file of sslyze, so the limit for certificate files would be too small.
        var bytes = await CertificateBundleAdapter.LoadAsync(content, manifest, limits, cancellationToken, limits.MaxBytes).ConfigureAwait(false);
        if (bytes.AsSpan().IndexOf("PRIVATE KEY-----"u8) >= 0 || bytes.AsSpan().IndexOf("BEGIN PKCS"u8) >= 0) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, CertificateBundleAdapter.PrivateKeyMessage);
        if (!SafeJson.TryParse(bytes, limits.MaxJsonDepth, out var parsed, out var tooDeep))
            throw tooDeep ? new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file is nested too deeply.")
                : new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not valid JSON, or it names a field twice. testssl.sh leaves it unfinished when it is stopped early.");
        using (parsed)
        {
            var root = parsed!.RootElement;
            var file = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("server_scan_results", out _) ? SslyzeFile.Read(root) : TestSslFile.Read(root, stated);
            if (file.TestedAt > DateTimeOffset.UtcNow.AddDays(1)) throw new AdapterDocumentException(ErrorCodes.InvalidValue, "The time of the test lies in the future.");
            if (file.Servers.Count + file.Refused.Count == 0) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file holds the result of no server.");

            var scan = new TlsScanAdapter.Scan(file.Plugin + "/" + Canonical.Sha256Hex(bytes)[..16], file.Version is null ? file.Tool + " (version not stated)" : $"{file.Tool} {file.Version}", "", "",
                new(file.Plugin, file.Version, file.NotTested));
            var run = new DocumentRun(manifest, limits, resumeAfterOffset);
            foreach (var host in Hosts(file.Servers))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var document = JsonSerializer.SerializeToDocument(Host(host, file.TestedAt));
                foreach (var (_, map) in TlsScanAdapter.Records(new FieldReader(document.RootElement, limits), scan, host[0].Locator))
                    if (run.Begin(out var offset)) yield return DocumentRun.Map(offset, host[0].Locator, map);
            }
            foreach (var (locator, reason) in file.Refused)
                if (run.Begin(out var offset)) yield return AdapterRow.Reject(offset, locator, ErrorCodes.MissingField, reason);
            if (manifest.ExpectedRecords is { } expected && run.Count < expected) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file gives fewer rows than its manifest states. The transfer was interrupted.");
        }
    }

    /// <summary>One group for each machine. A name on public addresses is one, whatever address answered; a private address is one, whatever it is called.</summary>
    private static List<List<ToolServer>> Hosts(IReadOnlyList<ToolServer> servers) =>
        [.. servers.GroupBy(s => ByName(s) ? s.Host! : s.Address ?? "", StringComparer.Ordinal).Select(machine => machine.GroupBy(s => s.Port).Select(Least).ToList())];

    /// <summary>The least good answer of the addresses one name was tested at, so a good one does not cover for another.</summary>
    private static ToolServer Least(IGrouping<int, ToolServer> tested)
    {
        var least = tested.MinBy(s => s.Order)!;
        var addresses = tested.Select(s => s.Address).Distinct().Count();
        // The certificates of all of them are in use at this name. One that is left out would count as replaced.
        return addresses < 2 ? least : least with { Certificates = [.. least.Certificates, .. tested.Where(s => s != least).SelectMany(s => s.Certificates)], Notes = [string.Create(CultureInfo.InvariantCulture, $"addresses: this name was tested at {addresses} addresses. This is the least good of the results"), .. least.Notes] };
    }

    private static bool ByName(ToolServer s) => s.Host is not null && (s.Address is null || !Private(IPAddress.Parse(s.Address)));

    private static bool Private(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal || ip.IsIPv6LinkLocal || IPAddress.IsLoopback(ip);
        var b = ip.GetAddressBytes();
        return b[0] is 10 or 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>The machine as the diver's own document describes one.</summary>
    private static JsonObject Host(List<ToolServer> ports, DateTimeOffset testedAt)
    {
        var first = ports[0];
        return new()
        {
            ["address"] = first.Address,
            ["hostname"] = first.Host,
            ["public"] = ByName(first),
            ["endpoints"] = new JsonArray([.. ports.Select(s =>
            {
                var notes = new List<string>(s.Notes);
                var held = new JsonArray();
                foreach (var ders in s.Certificates.DistinctBy(c => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(c[0]))).Take(MaxCertificates))
                {
                    var chain = new JsonArray();
                    foreach (var der in ders.Take(MaxChain + 1))
                    {
                        try { chain.Add(Certificate(CertificateBundleAdapter.Certificate(der, ""))); }
                        // A chain with a gap would name the wrong authority, so it ends here.
                        catch (RowRejectedException) { notes.Add("certificate: a certificate in the file could not be read. What follows it was left out"); break; }
                    }
                    if (chain.Count == 0) continue;
                    var own = chain[0];
                    chain.RemoveAt(0);
                    held.Add(new JsonObject { ["certificate"] = own, ["chain"] = chain });
                }
                if (held.Count > 1) notes.Add(string.Create(CultureInfo.InvariantCulture, $"certificate: the server has {held.Count} certificates and picks one for each client"));
                return (JsonNode)new JsonObject
                {
                    ["port"] = s.Port, ["observedAt"] = testedAt.ToString("O", CultureInfo.InvariantCulture), ["protocol"] = s.Protocol, ["starttls"] = s.StartTls, ["sni"] = s.Sni,
                    ["groupsAccepted"] = Texts(s.Accepted), ["groupsRefused"] = Texts(s.Refused), ["notes"] = Texts(notes), ["certificates"] = held,
                };
            })]),
        };
    }

    private static JsonArray Texts(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static JsonObject Certificate(CertificateRecord c) => new()
    {
        ["sha256"] = c.Sha256,
        ["subject"] = c.SubjectCommonName,
        ["issuer"] = c.IssuerCommonName,
        ["serial"] = c.SerialNumber,
        ["notBefore"] = c.NotBefore?.ToString("O", CultureInfo.InvariantCulture),
        ["notAfter"] = c.NotAfter?.ToString("O", CultureInfo.InvariantCulture),
        ["keyAlgorithm"] = c.SubjectKeyAlgorithm,
        ["keyBits"] = c.SubjectKeyBits,
        ["keyParameters"] = c.SubjectKeyParameters,
        ["signatureAlgorithm"] = c.SignatureAlgorithm,
        ["names"] = Texts(c.SubjectAlternativeNames.Take(20)),
    };

    /// <summary>A host name as an inventory writes it, or null for an address, a placeholder and anything else.</summary>
    internal static string? HostName(string? text) =>
        text?.Trim().TrimEnd('.').ToLowerInvariant() is { Length: > 0 and <= 253 } name && !IPAddress.TryParse(name, out _) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') && char.IsAsciiLetterOrDigit(name[0]) ? name : null;

    internal static string? Address(string? text) => IPAddress.TryParse(text?.Trim().Trim('[', ']'), out var ip) ? ip.ToString() : null;

    /// <summary>A group the registry knows, or one of the old curves these tools try. Any other word is not taken for a group.</summary>
    internal static bool IsGroup(string name) => name.Length <= 64 && (AlgorithmRegistry.ClassifyGroup(name).Classification != CryptoClass.Unknown || OldCurve().IsMatch(name));

    // SEC 2 names, which both tools use for the curves nobody should offer any more.
    [GeneratedRegex(@"^(?:sec[pt]\d{3}[kr]\d|prime\d{3}v\d|brainpoolP\d{3}[rt]1(?:tls13)?|curveSM2)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OldCurve();

    /// <summary>The PEM certificates of a text, in its order. testssl.sh writes a line break in some versions as the two characters \n.</summary>
    internal static List<byte[]> Pem(string text)
    {
        var found = new List<byte[]>();
        foreach (Match match in PemBlock().Matches(text.Replace("\\n", "\n", StringComparison.Ordinal)))
        {
            var body = match.Groups[1].Value;
            var der = new byte[body.Length];
            if (body.Length <= CertificateBundleAdapter.MaxCertificateBytes * 2 && Convert.TryFromBase64Chars(body, der, out var length) && length > 0) found.Add(der[..length]);
        }
        return found;
    }

    [GeneratedRegex("-----BEGIN CERTIFICATE-----([A-Za-z0-9+/=\\s]+)-----END CERTIFICATE-----", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PemBlock();

    /// <summary>The versions before TLS 1.2 a server speaks beside its newest one.</summary>
    internal static string? OldVersions(IEnumerable<string> spoken, string? newest) =>
        spoken.Where(v => v is "SSLv2" or "SSLv3" or "TLSv1" or "TLSv1.1").Except([newest ?? ""]).ToList() is { Count: > 0 } old
            ? $"weak: the server also accepts {string.Join(", ", old)}, no longer considered safe, quantum computers aside" : null;
}
