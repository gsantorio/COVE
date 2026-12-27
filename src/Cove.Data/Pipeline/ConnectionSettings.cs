using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cove.Data.Pipeline;

/// <summary>
/// Keeps credentials out of a connection's settings. The check looks at the values, not only at the names of the settings,
/// and no message repeats a value or a setting name that COVE does not know: either could be the credential itself.
/// </summary>
public static partial class ConnectionSettings
{
    /// <summary>Where the person who runs COVE puts a credential, for every message that asks for one. See docs/operations/assistant.md.</summary>
    public const string WhereToStore =
        "Ask the person who runs the COVE server to store it: one file that holds only the password or key, in the server's folder for credentials " +
        "(.local/connection-keys with Docker Compose; an entry in the Secret named by connectors.existingSecret with Helm). The name of that file is the name to write here.";

    /// <summary>Shown instead of a value that an earlier release stored and this one would refuse.</summary>
    public const string Hidden = "(hidden: this looks like a credential. Enter this setting again, and change the credential at its source.)";

    private static readonly string[] SecretLike = ["password", "secret", "token", "apikey", "api_key", "accesskey", "privatekey", "credential"];
    private static readonly string[] Known = ["passwordSecret", "accessKeyRef", "secretKeyRef", "server", "baseUrl", "hostNameInCertificate", "database", "userName"];
    private static readonly string[] Addresses = ["server", "baseurl", "hostnameincertificate"];

    /// <summary>The first problem with the settings, or null. Nothing here looks a credential up; see <see cref="References"/>.</summary>
    public static (string Code, string Message)? Problem(JsonElement config)
    {
        foreach (var p in config.EnumerateObject())
        {
            if (IsReference(p.Name))
            {
                if (!IsReferenceName(p.Value))
                    return ("secret_in_configuration", $"{Shown(p.Name)} takes the name of a stored credential, never the credential itself. A name has letters, digits, '-', '_' and '.' only.");
            }
            else if (LooksSecret(p.Name))
                return ("secret_in_configuration", "One of the settings looks like a credential. Store the credential on the server and put only its name in the settings.");
            else if (Addresses.Contains(p.Name.ToLowerInvariant()) && Texts(p.Value).Any(t => t.IndexOfAny([';', '=']) >= 0 || PasswordWord().IsMatch(t) || UserInfo().IsMatch(t)))
                return ("secret_in_configuration", $"{Shown(p.Name)} takes the address only. Leave out any connection string, user name or password.");
            else if (Texts(p.Value).Any(HoldsSecret))
                return ("secret_in_configuration", $"{Shown(p.Name)} holds text that looks like a credential. Store the credential on the server and put only its name in the settings.");
        }
        return null;
    }

    /// <summary>The names of stored credentials these settings use.</summary>
    public static IEnumerable<string> References(JsonElement config) =>
        config.EnumerateObject().Where(p => IsReference(p.Name) && IsReferenceName(p.Value)).Select(p => p.Value.GetString()!);

    /// <summary>Settings as they may be shown. A value this release would refuse is replaced, so one stored earlier is not handed out.</summary>
    public static JsonElement ForReading(string json)
    {
        using var stored = JsonDocument.Parse(json);
        if (stored.RootElement.ValueKind != JsonValueKind.Object || Problem(stored.RootElement) is null) return stored.RootElement.Clone();
        var shown = new JsonObject();
        foreach (var p in stored.RootElement.EnumerateObject())
        {
            var alone = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [p.Name] = p.Value });
            shown[p.Name] = Problem(alone) is null ? JsonNode.Parse(p.Value.GetRawText()) : Hidden;
        }
        return JsonSerializer.SerializeToElement(shown);
    }

    /// <summary>
    /// Whether something listens at the address in the settings: a plain TCP connection, opened and closed, with nothing sent.
    /// Null when the settings name no address with a port that can be tried.
    /// </summary>
    public static async Task<bool?> AnswersAsync(JsonElement config, CancellationToken ct)
    {
        if (Endpoint(config) is not var (host, port)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, limit.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { return false; }
    }

    public static string Answer(bool? answers) => answers switch
    {
        true => " The address itself answers.",
        false => " The address does not answer either: check the name, the port and the firewall between this server and it.",
        null => "",
    };

    private static (string Host, int Port)? Endpoint(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object) return null;
        if (config.TryGetProperty("baseUrl", out var url) && url.ValueKind == JsonValueKind.String)
            return Uri.TryCreate(url.GetString(), UriKind.Absolute, out var parsed) && parsed.Host.Length > 0 ? (parsed.Host, parsed.Port) : null;
        if (!config.TryGetProperty("server", out var server) || server.ValueKind != JsonValueKind.String) return null;
        var text = server.GetString()!.Trim();
        if (text.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) text = text[4..];
        var comma = text.LastIndexOf(',');
        var host = comma < 0 ? text : text[..comma];
        // A named instance without a port is looked up through another service, so there is no one port to try.
        if (comma < 0 && host.Contains('\\')) return null;
        host = host.Split('\\')[0].Trim();
        var port = 1433;
        if (comma >= 0 && !int.TryParse(text[(comma + 1)..], out port)) return null;
        return host.Length == 0 || port is < 1 or > 65535 ? null : (host, port);
    }

    private static bool LooksSecret(string name) => SecretLike.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static bool IsReference(string name) => LooksSecret(name) &&
        (name.EndsWith("ref", StringComparison.OrdinalIgnoreCase) || name.EndsWith("secret", StringComparison.OrdinalIgnoreCase) || name.EndsWith("reference", StringComparison.OrdinalIgnoreCase));

    private static bool IsReferenceName(JsonElement value) => value.ValueKind == JsonValueKind.String && ReferenceName().IsMatch(value.GetString()!);

    private static string Shown(string name) => Known.Contains(name, StringComparer.Ordinal) ? $"'{name}'" : "A setting";

    private static IEnumerable<string> Texts(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => value.EnumerateArray().SelectMany(Texts),
        JsonValueKind.Object => value.EnumerateObject().SelectMany(p => Texts(p.Value).Append(p.Name)),
        _ => [],
    };

    private static bool HoldsSecret(string text) => Assignment().IsMatch(text) || UserInfo().IsMatch(text) || text.Contains("-----BEGIN", StringComparison.Ordinal);

    /// <summary>What <see cref="FileSecretResolver"/> accepts.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z")]
    private static partial Regex ReferenceName();

    [GeneratedRegex(@"password|passwd|pwd", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordWord();

    /// <summary>"Password=…", "pwd: …" and the like, as in a pasted connection string.</summary>
    [GeneratedRegex(@"(password|passwd|pwd|secret|token|api[ _-]?key|access[ _-]?key)\s*[=:]\s*\S", RegexOptions.IgnoreCase)]
    private static partial Regex Assignment();

    /// <summary>A user name, with or without a password, in front of a host: "https://user:word@host".</summary>
    [GeneratedRegex(@"://[^/?#]*@|\A[^/@\s]+:[^/@]+@")]
    private static partial Regex UserInfo();
}
