using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.TlsScan;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.TlsTools;

/// <summary>
/// The JSON of testssl.sh, flat (<c>--jsonfile</c>) and structured (<c>--jsonfile-pretty</c>). A result is free text there, so every id read here
/// has the texts it can hold, taken from the script of 3.2.5 and 3.3dev. A text that is none of them settles nothing.
/// </summary>
internal static partial class TestSslFile
{
    public const string Tool = "testssl.sh";
    private const string Groups = "FS_KEMs", Curves = "FS_ECDHE_curves", FiniteFields = "DH_groups";
    /// <summary>Id in the file and version as a scan writes it, newest first.</summary>
    private static readonly (string Id, string Version)[] Versions = [("TLS1_3", "TLSv1.3"), ("TLS1_2", "TLSv1.2"), ("TLS1_1", "TLSv1.1"), ("TLS1", "TLSv1"), ("SSLv3", "SSLv3"), ("SSLv2", "SSLv2")];
    /// <summary>The findings that are read. "cert" and "intermediate_cert" hold the certificates themselves.</summary>
    public static readonly IReadOnlyList<string> Ids = [.. Versions.Select(v => v.Id), Groups, Curves, FiniteFields, "cert", "intermediate_cert"];

    /// <summary>What FS_KEMs tries in every release from 3.2.0 on. 3.3 tries five more, which only count when the server took one.</summary>
    private static readonly string[] Tried = ["MLKEM512", "MLKEM768", "MLKEM1024", "SecP256r1MLKEM768", "X25519MLKEM768", "SecP384r1MLKEM1024"];

    private sealed record Finding(string Id, string Text);
    private sealed record Place(string Locator, string? Host, string? Address, int Port, List<Finding> Findings);

    public static ToolFile Read(JsonElement root, DateTimeOffset? stated)
    {
        string? version = null;
        bool native = false, saved = false;
        List<Place> places;
        DateTimeOffset at;
        if (root.ValueKind == JsonValueKind.Array)
        {
            places = Flat(root);
            saved = true;
            at = stated ?? throw new AdapterDocumentException(ErrorCodes.MissingField, "This form of the file does not say when the test ran. State it (testedAt), or use --jsonfile-pretty.");
        }
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scanResult", out var results) && results.ValueKind == JsonValueKind.Array && Text(root, "version") is { } word && VersionWord().Match(word) is { Success: true } match)
        {
            version = match.Value;
            if (version is not ['3', '.', '2' or '3', ..] || version.Length > 3 && char.IsAsciiDigit(version[3])) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "This file is from another version of testssl.sh. Versions 3.2 and 3.3 are read.");
            var command = Text(root, "Invocation") ?? "";
            if (command.Contains("--basicauth", StringComparison.OrdinalIgnoreCase)) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, TlsToolAdapter.PasswordMessage);
            native = command.Contains("--ssl-native", StringComparison.Ordinal) || command.Contains("--ssl_native", StringComparison.Ordinal);
            at = Text(root, "startTime") is { } start && long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : stated ?? throw new AdapterDocumentException(ErrorCodes.MissingField, "The file does not say when the test ran (startTime).");
            places = Structured(results);
        }
        else throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The JSON file is neither a result of testssl.sh (--jsonfile, --jsonfile-pretty) nor one of sslyze (--json_out).");

        var servers = new List<ToolServer>();
        var refused = new List<(string, string)>();
        foreach (var place in places)
        {
            if (place.Port == 0 || place.Host is null && place.Address is null) refused.Add((place.Locator, "The result does not say which address and port were tested."));
            else if (Server(place, native, saved) is { } server) servers.Add(server);
            else refused.Add((place.Locator, "The result says nothing about the versions, the key exchange or the certificate of this server."));
        }
        return new(Tool, "testssl.sh/json", version, at, "the file has no answer about quantum-safe groups, so this server counts as not tested. testssl.sh writes the groups it found since version 3.2.0, and that it found none since version 3.2.3, in a run with all checks or with --fs", servers, refused);
    }

    /// <summary>One list of findings for all servers. Each names the server as "name/address".</summary>
    private static List<Place> Flat(JsonElement root)
    {
        var places = new Dictionary<(string, string), Place>();
        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            var locator = $"$[{index++}]";
            if (item.ValueKind != JsonValueKind.Object || Text(item, "id") is not { } id || Text(item, "ip") is not { } ip || Text(item, "port") is not { } port || Text(item, "finding") is not { } finding)
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The list holds something that is not a finding of testssl.sh.");
            // The tool writes its own problems, and how long it took, without a server.
            if (id is "scanTime" || ip is "/") continue;
            var cut = ip.LastIndexOf('/');
            if (!places.TryGetValue((ip, port), out var place))
                places.Add((ip, port), place = new(locator, TlsToolAdapter.HostName(cut < 0 ? ip : ip[..cut]), TlsToolAdapter.Address(ip[(cut + 1)..]), Port(port), []));
            place.Findings.Add(new(id, finding));
        }
        return [.. places.Values];
    }

    private static List<Place> Structured(JsonElement results)
    {
        var places = new List<Place>();
        foreach (var item in results.EnumerateArray())
        {
            var locator = $"$.scanResult[{places.Count}]";
            if (item.ValueKind != JsonValueKind.Object) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "\"scanResult\" holds something that is not a server.");
            var place = new Place(locator, TlsToolAdapter.HostName(Text(item, "targetHost")) ?? (Text(item, "rDNS") is { } name && name.Contains('.') ? TlsToolAdapter.HostName(name) : null), TlsToolAdapter.Address(Text(item, "ip")), Port(Text(item, "port")), []);
            // The findings stand in sections, such as "protocols" and "fs".
            foreach (var section in item.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array))
                foreach (var finding in section.Value.EnumerateArray())
                    if (finding.ValueKind == JsonValueKind.Object && Text(finding, "id") is { } id && Text(finding, "finding") is { } text) place.Findings.Add(new(id, text));
            places.Add(place);
        }
        return places;
    }

    private static ToolServer? Server(Place place, bool native, bool saved)
    {
        // With --append the same check stands there again. The later one counts.
        var by = place.Findings.GroupBy(f => f.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Text, StringComparer.Ordinal);
        var notUnderstood = new List<string>();
        var notes = new List<string>();
        if (saved) notes.Add("time: this form of the file does not say when the test ran, so the day the file was last saved counts");

        var spoken = Versions.Select(v => (v.Id, v.Version, Says: by.TryGetValue(v.Id, out var text) ? Speaks(v.Id, text) : null)).ToList();
        notUnderstood.AddRange(spoken.Where(v => v.Says is null && by.ContainsKey(v.Id)).Select(v => v.Id));
        // The newest version is settled only when every newer one was refused. A filter on severity leaves such lines out.
        var newest = spoken.TakeWhile(v => v.Says == false).Count() is var skipped && skipped < spoken.Count && spoken[skipped].Says == true ? spoken[skipped].Version : null;

        List<string> accepted = [], refused = [];
        var word = by.GetValueOrDefault(Groups);
        if (word is not null && word.StartsWith("No KEMs offered", StringComparison.Ordinal))
        {
            if (native) notes.Add("groups: the tool ran with --ssl-native, which tries only what the OpenSSL on that computer knows. That it found no quantum-safe group settles nothing");
            // The flat file has no command line. Newer releases add a warning about --ssl-native to it, but not with --file, so a missing one proves nothing.
            else if (saved) notes.Add("groups: this form of the file does not say whether the tool ran with --ssl-native, which tries only what the OpenSSL on that computer knows. That it found no quantum-safe group settles nothing. A file of --jsonfile-pretty does");
            else refused.AddRange(Tried);
        }
        else if (word is not null && Names(word) is { Count: > 0 } kems && kems.TrueForAll(TlsScanAdapter.IsPostQuantum))
        {
            accepted.AddRange(kems);
            if (!native && !saved) refused.AddRange(Tried.Except(kems, StringComparer.OrdinalIgnoreCase));
            // Only TLS 1.3 has these groups, so a server that took one speaks it.
            newest ??= "TLSv1.3";
        }
        else if (word is not null) notUnderstood.Add(Groups);
        foreach (var id in new[] { Curves, FiniteFields })
            if (by.TryGetValue(id, out var list))
                if (Names(list) is { Count: > 0 } names) accepted.AddRange(names);
                else if (list.Trim().Length > 0) notUnderstood.Add(id);

        // One certificate is "cert". Of several, such as RSA beside ECDSA, each has its number, and its authorities have it too.
        List<IReadOnlyList<byte[]>> certificates = [];
        foreach (var id in by.Keys.Where(k => k == "cert" || k.StartsWith("cert <hostCert#", StringComparison.Ordinal)))
        {
            var chain = TlsToolAdapter.Pem(by[id]);
            if (chain.Count == 0) { notUnderstood.Add(id); continue; }
            for (var i = 1; by.TryGetValue(string.Create(CultureInfo.InvariantCulture, $"intermediate_cert <#{i}>{id[4..]}"), out var above) && TlsToolAdapter.Pem(above) is [var link, ..]; i++) chain.Add(link);
            certificates.Add(chain);
        }

        if (newest is null && accepted.Count + refused.Count + certificates.Count == 0 && spoken.TrueForAll(v => v.Says is null)) return null;
        if (TlsToolAdapter.OldVersions(spoken.Where(v => v.Says == true).Select(v => v.Version), newest) is { } old) notes.Add(old);
        if (notUnderstood.Count > 0) notes.Add($"not understood: {string.Join(", ", notUnderstood)}. The text of the finding is not one that is known here");
        var read = place.Findings.Count(f => Ids.Contains(f.Id.Split(' ')[0], StringComparer.Ordinal) && !notUnderstood.Contains(f.Id));
        if (place.Findings.Count - read is > 0 and var rest) notes.Add(string.Create(CultureInfo.InvariantCulture, $"file: {rest} of {place.Findings.Count} lines about this server were not read. They are other checks of the tool, or not known here"));
        return new(place.Locator, place.Host, place.Address, place.Port, newest, accepted, refused, certificates, null, null, notes);
    }

    /// <summary>True for a version the server speaks, false for one it does not, null for a text that settles neither.</summary>
    private static bool? Speaks(string id, string text)
    {
        text = text.Trim();
        // A draft of TLS 1.3 is not TLS 1.3. The released version is called "final".
        if (id == "TLS1_3" && text.StartsWith("offered with ", StringComparison.Ordinal)) return text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Contains("final") ? true : null;
        return text is "offered" or "offered (deprecated)" ? true
            : text is "not offered" or "likely not offered" || text.StartsWith("not offered and downgraded", StringComparison.Ordinal) || text.StartsWith("not offered, and downgraded", StringComparison.Ordinal)
                || text.StartsWith("not offered + downgraded", StringComparison.Ordinal) ? false : null;
    }

    /// <summary>The groups of a list with a space between them. Empty when one word of it is no group.</summary>
    private static List<string> Names(string text)
    {
        var names = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.TrueForAll(TlsToolAdapter.IsGroup) ? names : [];
    }

    private static int Port(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536 ? port : 0;
    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"^\d+\.\d+[0-9A-Za-z.]{0,16}", RegexOptions.CultureInvariant)]
    private static partial Regex VersionWord();
}
