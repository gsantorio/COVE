using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.TlsTools;

/// <summary>The JSON of sslyze (<c>--json_out</c>), by its own models in 6.3.1 and 7.0.0. Groups are tested by "supported_groups" since 7.0.0, and by "elliptic_curves" before, which knows no quantum-safe one.</summary>
internal static partial class SslyzeFile
{
    public const string Tool = "sslyze";
    private static readonly (string Check, string Enum, string Version)[] Versions =
        [("tls_1_3_cipher_suites", "TLS_1_3", "TLSv1.3"), ("tls_1_2_cipher_suites", "TLS_1_2", "TLSv1.2"), ("tls_1_1_cipher_suites", "TLS_1_1", "TLSv1.1"), ("tls_1_0_cipher_suites", "TLS_1_0", "TLSv1"), ("ssl_3_0_cipher_suites", "SSL_3_0", "SSLv3"), ("ssl_2_0_cipher_suites", "SSL_2_0", "SSLv2")];
    private static readonly HashSet<string> Known = [.. Versions.Select(v => v.Check), "supported_groups", "elliptic_curves", "certificate_info"];

    public static ToolFile Read(JsonElement root)
    {
        var results = root.GetProperty("server_scan_results");
        if (results.ValueKind != JsonValueKind.Array || Text(root, "sslyze_version") is not { } version || !VersionWord().IsMatch(version))
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The JSON file is not a result of sslyze (--json_out).");
        if (version.Split('.')[0] is not ("6" or "7")) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "This file is from another version of sslyze. Versions 6 and 7 are read.");
        if (!SourceTime.TryParseIso(Text(root, "date_scans_completed") ?? "", out var at, out _)) throw new AdapterDocumentException(ErrorCodes.MissingField, "The file does not say when the test ran (date_scans_completed).");

        var servers = new List<ToolServer>();
        var refused = new List<(string, string)>();
        var index = 0;
        foreach (var item in results.EnumerateArray())
        {
            var locator = $"$.server_scan_results[{index++}]";
            if (Object(item, "server_location") is not { } location) throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "A result does not say which server it is about.");
            if (Object(location, "http_proxy_settings") is { } proxy && Text(proxy, "basic_auth_password") is not null) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, TlsToolAdapter.PasswordMessage);
            var (host, address) = (TlsToolAdapter.HostName(Text(location, "hostname")), TlsToolAdapter.Address(Text(location, "ip_address")) ?? TlsToolAdapter.Address(Text(location, "hostname")));
            var port = location.TryGetProperty("port", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var p) && p is > 0 and < 65536 ? p : 0;
            if (port == 0 || host is null && address is null) refused.Add((locator, "The result does not say which address and port were tested."));
            else if (Object(item, "scan_result") is not { } checks) refused.Add((locator, "The tool could not connect to this server, so there is no result."));
            else servers.Add(Server(locator, item, checks, host, address, port));
        }
        // The tool names these before it connects: a name that does not resolve, or an address it could not read.
        if (root.TryGetProperty("invalid_server_strings", out var invalid) && invalid.ValueKind == JsonValueKind.Array)
            for (var i = 0; i < invalid.GetArrayLength(); i++) refused.Add(($"$.invalid_server_strings[{i}]", "The tool could not find this server, so there is no result."));
        return new(Tool, "sslyze/json", version, at, "the file has no answer about quantum-safe groups, so this server was not tested for one. sslyze gives it since version 7.0.0, in a run with all checks or with --supported_groups", servers, refused);
    }

    private static ToolServer Server(string locator, JsonElement item, JsonElement checks, string? host, string? address, int port)
    {
        var notes = new List<string>();
        var newest = Object(item, "connectivity_result") is { } connection && Text(connection, "highest_tls_version_supported") is { } name ? Versions.FirstOrDefault(v => v.Enum == name).Version : null;
        var spoken = Versions.Where(v => Result(checks, v.Check) is { } r && r.TryGetProperty("is_tls_version_supported", out var yes) && yes.ValueKind == JsonValueKind.True).Select(v => v.Version);
        if (TlsToolAdapter.OldVersions(spoken, newest) is { } old) notes.Add(old);

        List<string> accepted = [], refused = [];
        var unknown = 0;
        void Take(JsonElement from, string field, List<string> to)
        {
            if (!from.TryGetProperty(field, out var list) || list.ValueKind != JsonValueKind.Array) return;
            foreach (var entry in list.EnumerateArray())
                if ((entry.ValueKind == JsonValueKind.String ? entry.GetString() : entry.ValueKind == JsonValueKind.Object ? Text(entry, "name") : null) is { } group && TlsToolAdapter.IsGroup(group)) to.Add(group);
                else unknown++;
        }
        if (Result(checks, "supported_groups") is { } groups)
            foreach (var kind in new[] { "post_quantum_groups", "elliptic_curve_groups", "finite_field_dh_groups" })
            {
                Take(groups, "supported_" + kind, accepted);
                Take(groups, "rejected_" + kind, refused);
            }
        else if (Result(checks, "elliptic_curves") is { } curves)
        {
            Take(curves, "supported_curves", accepted);
            Take(curves, "rejected_curves", refused);
        }
        if (unknown > 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"not understood: {unknown} {(unknown == 1 ? "name" : "names")} of a group that is not known here"));

        // One for each certificate the server has, such as RSA beside ECDSA.
        List<IReadOnlyList<byte[]>> certificates = [];
        if (Result(checks, "certificate_info") is { } info && info.TryGetProperty("certificate_deployments", out var deployments) && deployments.ValueKind == JsonValueKind.Array)
            foreach (var deployment in deployments.EnumerateArray())
                if (deployment.ValueKind == JsonValueKind.Object && deployment.TryGetProperty("received_certificate_chain", out var received) && received.ValueKind == JsonValueKind.Array)
                {
                    List<byte[]> chain = [];
                    foreach (var link in received.EnumerateArray())
                        if (Text(link, "as_pem") is { } pem && TlsToolAdapter.Pem(pem) is [var der, ..]) chain.Add(der);
                        else break;
                    if (chain.Count > 0) certificates.Add(chain);
                }

        var failed = checks.EnumerateObject().Where(c => Known.Contains(c.Name) && c.Value.ValueKind == JsonValueKind.Object && Text(c.Value, "status") == "ERROR").Select(c => c.Name).ToList();
        if (failed.Count > 0) notes.Add($"incomplete: the tool reports an error in {string.Join(", ", failed)}, so these have no result");
        var all = checks.EnumerateObject().Count();
        if (all - checks.EnumerateObject().Count(c => Known.Contains(c.Name)) is > 0 and var rest) notes.Add(string.Create(CultureInfo.InvariantCulture, $"file: {rest} of {all} checks in the file were not read. They are about something else, or not known here"));
        var settings = Object(item, "network_configuration");
        return new(locator, host, address, port, newest, accepted, refused, certificates, settings is { } s ? Word(Text(s, "tls_opportunistic_encryption")) : null, settings is { } n ? TlsToolAdapter.HostName(Text(n, "tls_server_name_indication")) : null, notes);
    }

    /// <summary>The result of a check that ran to its end.</summary>
    private static JsonElement? Result(JsonElement checks, string check) => Object(checks, check) is { } attempt && Text(attempt, "status") == "COMPLETED" ? Object(attempt, "result") : null;

    private static JsonElement? Object(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;
    private static string? Text(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string? Word(string? text) => text is { Length: > 0 and <= 20 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? text : null;

    [GeneratedRegex(@"^\d+\.\d+[0-9A-Za-z.]{0,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionWord();
}
