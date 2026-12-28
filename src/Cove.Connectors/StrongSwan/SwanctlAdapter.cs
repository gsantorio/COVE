using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.StrongSwan;

/// <summary>
/// Reads what strongSwan prints about its tunnels: <c>swanctl --list-sas</c>, what each tunnel negotiated, and <c>swanctl --list-conns</c>,
/// how each is configured. One heading line that COVE's command writes says which gateway and when. See docs/connectors/vpn.md.
/// </summary>
/// <remarks>
/// A line of --list-sas is "observed": the program at one end of the tunnel reports the negotiation it completed, as a sensor's log does. It is
/// not a plan and not a setting. --list-conns is "configured". Neither is ever turned into the other.
/// </remarks>
public sealed partial class SwanctlAdapter : IFileAdapter
{
    public const string Kind = "strongswan.swanctl";
    public const string Schema = "cove.swanctl/1";
    private const int MaxLineBytes = 16 * 1024;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = [Schema],
        AcceptedContentTypes = ["text/plain", "application/octet-stream"],
        RecordKinds = [RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Configured, EvidenceState.Observed],
        IdStrategy = "Source code, gateway, list and a digest of the connection name; for a tunnel in use also its remote gateway and its algorithms. Revision is a digest of the mapped fields and the time of the list.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to the exported text file only. swanctl prints no keys, and the file is refused if it holds one.",
        HealthCheck = "Heading and layout validation of every file. Freshness follows from the time in the heading.",
        FieldAllowlist =
        [
            "gateway", "taken", "name", "state", "version", "local-host", "remote-host", "encr-alg", "encr-keysize", "integ-alg", "integ-keysize", "prf-alg", "dh-group",
            "ake1", "ake2", "ake3", "ake4", "ake5", "ake6", "ake7", "ppk", "local_addrs", "remote_addrs", "local.class", "remote.class", "ppk_required", "reauth_time", "rekey_time",
        ],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    // Layouts read on 2026-12-27 in strongSwan's source: src/swanctl/commands/list_sas.c and list_conns.c, master and 5.7.2, 5.9.14, 6.0.0, 6.0.4.
    private const RegexOptions Plain = RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^# cove\.swanctl/1 gateway=(\S+) taken=(\S+)\s*$", Plain)] private static partial Regex Heading();
    [GeneratedRegex(@"^(\S.*): #\d+, ([A-Z]+), IKEv([12]), ", Plain)] private static partial Regex Sa();
    [GeneratedRegex(@"^(\S.*): (IKEv1|IKEv2|IKEv1/2), (?:no reauthentication|reauthentication every (\d+)s)(?:, (?:no rekeying|rekeying every (\d+)s))?(?:, dpd delay \d+s)?$", Plain)] private static partial Regex Conn();
    [GeneratedRegex(@"^  (local|remote) +'.*' @ ([0-9A-Fa-f:.]+(?:%\w+)?|%any6?)\[\d+\](.*)$", Plain)] private static partial Regex SaEnd();
    [GeneratedRegex(@"^  ([A-Z0-9_]+(?:-\d+)?(?:/\S+)+)$", Plain)] private static partial Regex Proposal();
    [GeneratedRegex(@"^KE([1-7])_(\S+)$", Plain)] private static partial Regex AdditionalExchange();
    [GeneratedRegex(@"^  (local|remote): +([^\s,\[]+)(?:\[\d+\])?$", Plain)] private static partial Regex ConnEnd();
    [GeneratedRegex(@"^  (?:local|remote) (.+) authentication:$", Plain)] private static partial Regex Authentication();
    [GeneratedRegex(@"^  ppk: (?:.*, )?(not )?required$", Plain)] private static partial Regex Ppk();
    /// <summary>Session keys as other VPN commands print them, a shared key in strongSwan's or a kernel's form, and swanctl.conf itself.</summary>
    [GeneratedRegex(@"\bSK_[a-z]{1,2}\b|\b0[xs][0-9A-Za-z+/]{16,}|^\s*(?:secret\S*|psk|pre-?shared-?key)\s*[={]|: +PSK\b", Plain | RegexOptions.IgnoreCase)] private static partial Regex KeyText();

    /// <summary>The lines about one tunnel, from the line that names it up to the next.</summary>
    private sealed record Block(int Line, List<string> Lines);

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var lines = new BoundedLineReader(source, Math.Min(limits.MaxLineBytes, MaxLineBytes));
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        (string Gateway, DateTimeOffset Taken)? heading = null;
        Block? block = null;

        while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.IsBlank) continue;
            if (line.Oversized) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, $"Line {line.Number} exceeds the maximum length.");
            var text = Encoding.UTF8.GetString(line.Bytes.Span).TrimEnd();
            // Looked for in every line, also in those nothing is read from: the file is stored for a while as it came.
            if (KeyText().IsMatch(text) || SensitiveText.IsSensitive(text))
                throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, $"Line {line.Number} looks like a key or a secret. The whole file is refused. Send only what the two list commands print.");
            if (Heading().Match(text) is { Success: true } stated)
            {
                if (block is not null) { if (Row(block) is { } done) yield return done; block = null; }
                heading = stated.Groups[1].Length <= 200 && stated.Groups[2].Value.EndsWith('Z') && SourceTime.TryParseIso(stated.Groups[2].Value, out var taken, out _) ? (stated.Groups[1].Value, taken)
                    : throw new AdapterDocumentException(ErrorCodes.InvalidValue, "The heading line does not give a gateway name and a UTC time ending in Z.");
                continue;
            }
            if (heading is null)
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The file does not start with the heading line that names the gateway and the time. Use the command on the Connections page.");
            if (text[0] is ' ' or '\t')
            {
                if (block is null) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The first tunnel in the file has no name. The start of the list is missing.");
                // The parts of one tunnel are few; a longer block is something else.
                if (block.Lines.Count < 2000) block.Lines.Add(text);
                if (!line.Terminated && Proposal().IsMatch(text)) throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final line is incomplete. The transfer was interrupted.");
                continue;
            }
            if (text.StartsWith("list-sa", StringComparison.Ordinal) || text.StartsWith("list-conn", StringComparison.Ordinal))
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "This is the raw form of the list. Run the command without --raw and --pretty.");
            if (block is not null && Row(block) is { } row) yield return row;
            block = new Block(line.Number, [text]);
        }
        if (heading is null) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The file has no heading line that names the gateway and the time.");
        if (block is not null && Row(block) is { } last) yield return last;
        run.Complete(source);

        AdapterRow? Row(Block of)
        {
            if (!run.Begin(out var offset)) return null;
            var locator = $"line:{of.Line}";
            var (gateway, at) = heading!.Value;
            return DocumentRun.Map(offset, locator, () => Sa().Match(of.Lines[0]) is { Success: true } sa ? InUse(sa, of, gateway, at, manifest.SourceCode, locator)
                : Conn().Match(of.Lines[0]) is { Success: true } conn ? Configured(conn, of, gateway, at, manifest.SourceCode, locator)
                : throw new RowRejectedException(ErrorCodes.MalformedRow, "The line is not the first line of a tunnel in either list."));
        }
    }

    private static EvidenceFactRecord InUse(Match sa, Block block, string gateway, DateTimeOffset at, string source, string locator)
    {
        // REKEYING still carries the traffic. Every other state is a tunnel that is coming up, going down or replaced.
        if (sa.Groups[2].Value is not ("ESTABLISHED" or "REKEYING"))
            throw new RowRejectedException(ErrorCodes.InvalidValue, "The tunnel is not established, so nothing was negotiated yet or it is ending.", "state");
        // What follows the first CHILD SA is about that one: its own cipher and addresses.
        var own = block.Lines.Skip(1).TakeWhile(l => !l.Contains(": #", StringComparison.Ordinal) || SaEnd().IsMatch(l)).ToList();
        var parts = own.Select(l => Proposal().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value.Split('/')
            ?? throw new RowRejectedException(ErrorCodes.MissingField, "The tunnel has no line with its algorithms.", "encr-alg");
        var ends = own.Select(l => SaEnd().Match(l)).Where(m => m.Success).ToLookup(m => m.Groups[1].Value);
        var (local, remote) = (ends["local"].FirstOrDefault(), ends["remote"].FirstOrDefault());
        var notes = new List<string> { "authentication: swanctl --list-sas does not print it" };

        var prf = Array.FindIndex(parts, p => p.StartsWith("PRF_", StringComparison.Ordinal));
        var ppk = parts[^1] == "PPK";
        var after = prf < 0 ? [] : parts[(prf + 1)..(ppk ? ^1 : ^0)];
        var additional = after.Skip(1).Select(p => AdditionalExchange().Match(p)).ToList();
        if (after.Length == 0 || additional.Exists(m => !m.Success)) throw new RowRejectedException(ErrorCodes.MalformedRow, "The line with the algorithms has another layout than swanctl prints.", "encr-alg");

        // A person's device: its address changes and its sign-in name is personal, so neither is kept. The connection stands for all of them.
        var client = remote is not null && remote.Groups[3].Value.Trim().Length > 0;
        if (client) notes.Add("remoteGateway: a client device, so its address and sign-in name are left out");
        var attributes = Attributes(
            ("tunnelName", sa.Groups[1].Value), ("localGateway", Address(local?.Groups[2].Value)), ("remoteGateway", client ? null : Address(remote?.Groups[2].Value)), ("ikeVersion", sa.Groups[3].Value),
            ("keyExchange", after[0] == "(null)" ? null : after[0]), ("additionalKeyExchanges", additional.Count == 0 ? null : string.Join("; ", additional.Select(m => m.Groups[2].Value))),
            ("encryption", parts[0]), ("integrity", prf > 1 ? parts[1] : null), ("postQuantumPresharedKey", ppk ? "yes" : "no"));
        return Record(gateway, at, EvidenceState.Observed, attributes, notes, locator,
            $"{source}/swanctl/{Canonical.Digest([("gateway", gateway), ("list", "sas"), ("client", client), .. attributes.Select(a => (a.Key, (object?)a.Value))])}");
    }

    private static EvidenceFactRecord Configured(Match conn, Block block, string gateway, DateTimeOffset at, string source, string locator)
    {
        // Children follow the authentication rounds. Their "local:" and "remote:" are deeper and name networks.
        var ends = block.Lines.Select(l => ConnEnd().Match(l)).Where(m => m.Success).ToLookup(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var methods = block.Lines.Select(l => Authentication().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value switch
        {
            "pre-shared key" => IkeAuthentication.PresharedKey,
            "public key" => IkeAuthentication.PublicKey,
            var eap when eap.StartsWith("EAP", StringComparison.OrdinalIgnoreCase) => IkeAuthentication.Eap,
            _ => IkeAuthentication.Other,
        }).Distinct().ToList();
        var ppk = block.Lines.Select(l => Ppk().Match(l)).FirstOrDefault(m => m.Success);
        var life = conn.Groups[4].Success ? conn.Groups[4].Value : conn.Groups[3].Success ? conn.Groups[3].Value : null;
        var attributes = Attributes(
            ("tunnelName", conn.Groups[1].Value), ("localGateway", Joined("local")), ("remoteGateway", Joined("remote")),
            ("ikeVersion", conn.Groups[2].Value switch { "IKEv1" => "1", "IKEv2" => "2", _ => null }),
            ("authentication", methods.Count switch { 0 => null, 1 => methods[0], _ => IkeAuthentication.Other }),
            ("usesPresharedKey", methods.Count == 0 ? null : methods.Contains(IkeAuthentication.PresharedKey) ? "yes" : "no"),
            ("postQuantumPresharedKey", ppk is null ? "no" : ppk.Groups[1].Success ? "optional" : "yes"), ("lifetimeSeconds", life is { Length: <= 9 } ? life : null));
        return Record(gateway, at, EvidenceState.Configured, attributes, ["keyExchange: swanctl --list-conns does not print it", "encryption: swanctl --list-conns does not print it"], locator,
            $"{source}/swanctl/{Canonical.Digest(("gateway", gateway), ("list", "conns"), ("tunnelName", conn.Groups[1].Value))}");

        string? Joined(string end) => ends[end].Select(Address).OfType<string>().Distinct().ToList() is { Count: > 0 } all ? string.Join(", ", all) : null;
    }

    /// <summary>"%any" says that the address is open, so it names no gateway.</summary>
    private static string? Address(string? text) => text is null || text.StartsWith("%any", StringComparison.Ordinal) ? null : text;

    private static SortedDictionary<string, string> Attributes(params (string Name, string? Value)[] values)
    {
        var kept = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
            if (value is not null) kept[name] = value.Length <= 300 && !value.Any(char.IsControl) ? value : throw RowRejectedException.Invalid(name, "is too long or holds control characters");
        return kept;
    }

    private static EvidenceFactRecord Record(string gateway, DateTimeOffset at, string state, SortedDictionary<string, string> attributes, List<string> notes, string locator, string key)
    {
        // The time is part of the revision: a tunnel that is still up in a later list was seen again, and a stale date would hide that.
        var digest = Canonical.Digest([("kind", RecordKinds.EvidenceFact), ("nativeKey", key), ("factKind", FactKinds.VpnTunnel), ("subjectType", FactSubjects.Asset), ("subjectKey", gateway),
            ("evidenceState", state), ("observedAt", at.ToString("O", CultureInfo.InvariantCulture)), .. attributes.Select(a => ("attributes." + a.Key, (object?)a.Value))]);
        return new EvidenceFactRecord
        {
            NativeKey = key,
            SourceRevision = digest,
            RevisionMethod = "digest",
            ObservedAt = at,
            ContentDigest = digest,
            RowLocator = locator,
            Uncertainty = notes,
            FactKind = FactKinds.VpnTunnel,
            SubjectType = FactSubjects.Asset,
            SubjectKey = gateway,
            Attributes = attributes,
            EvidenceState = state,
        };
    }
}
