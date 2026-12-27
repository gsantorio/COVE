using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>Error codes for remote failures. Requested as additions to the shared <see cref="ErrorCodes"/>.</summary>
public static class SecurityCenterErrors
{
    public const string InvalidConfig = "invalid_config";
    public const string CredentialUnavailable = "credential_unavailable";
    public const string Unauthorized = "source_unauthorized";
    public const string Unavailable = "source_unavailable";
    public const string UntrustedCertificate = "source_certificate_untrusted";
    public const string UnexpectedResponse = "source_unexpected_response";
}

/// <summary>Non-secret settings. Credentials appear only as reference names.</summary>
internal sealed partial record SecurityCenterConfig(Uri BaseUrl, IReadOnlyList<long> RepositoryIds, string AccessKeyRef, string SecretKeyRef, int OverlapHours)
{
    public const int DefaultOverlapHours = 48;
    private static readonly string[] Settings = ["baseUrl", "repositoryIds", "accessKeyRef", "secretKeyRef", "overlapHours"];

    /// <summary>Changes when the scope changes, so an old checkpoint is never applied to a different scope.</summary>
    public string Scope => Domain.Normalized.Canonical.Digest(("baseUrl", BaseUrl.AbsoluteUri),
        ("repositories", RepositoryIds.Select(id => id.ToString(CultureInfo.InvariantCulture))), ("plugins", TenablePlugins.AllowlistVersion));

    public static IReadOnlyList<ConfigIssue> Validate(JsonElement? config)
    {
        var issues = new List<ConfigIssue>(ConfigCheck.Object(config, Settings, (name, value) => name switch
        {
            "baseUrl" => ParseUrl(value) is null ? Issue(name, "must be an https URL without credentials, query or fragment") : null,
            "repositoryIds" => ParseIds(value) is null ? Issue(name, "must list 1 to 100 distinct positive repository IDs") : null,
            "overlapHours" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var hours) && hours is >= 1 and <= 8760 ? null
                : Issue(name, "must be from 1 to 8760"),
            _ => ParseReference(value) is null ? Issue(name, "must be the name of a stored credential, not the credential itself") : null,
        }));
        foreach (var name in Settings[..4])
            if (config is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty(name, out _))
                issues.Add(new ConfigIssue(name, ErrorCodes.MissingField, $"Setting '{name}' is required."));
        return issues;

        static ConfigIssue Issue(string name, string expectation) => new(name, ErrorCodes.InvalidValue, $"Setting '{name}' {expectation}.");
    }

    public static SecurityCenterConfig Parse(JsonElement config)
    {
        if (Validate(config) is [var issue, ..]) throw new AdapterDocumentException(SecurityCenterErrors.InvalidConfig, issue.SafeMessage);
        return new SecurityCenterConfig(ParseUrl(config.GetProperty("baseUrl"))!, ParseIds(config.GetProperty("repositoryIds"))!,
            ParseReference(config.GetProperty("accessKeyRef"))!, ParseReference(config.GetProperty("secretKeyRef"))!,
            config.TryGetProperty("overlapHours", out var hours) ? hours.GetInt32() : DefaultOverlapHours);
    }

    private static Uri? ParseUrl(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && Uri.TryCreate(value.GetString()!.TrimEnd('/') + "/", UriKind.Absolute, out var url) &&
        url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 ? url : null;

    private static List<long>? ParseIds(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > 100) return null;
        var ids = new SortedSet<long>();
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var id) || id < 1 || !ids.Add(id)) return null;
        return [.. ids];
    }

    private static string? ParseReference(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } text && ReferencePattern().IsMatch(text) && !KeyPattern().IsMatch(text) ? text : null;

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_./:-]{0,199}\z")]
    private static partial Regex ReferencePattern();

    /// <summary>Security Center keys are 32 hexadecimal characters. A value of that form was pasted into the wrong place.</summary>
    [GeneratedRegex(@"\A[0-9A-Fa-f]{32}\z")]
    private static partial Regex KeyPattern();
}

/// <summary>Read-only REST calls. Nothing here can launch, change or delete anything in Security Center.</summary>
internal sealed partial class SecurityCenterClient(HttpClient http, SecurityCenterConfig config, string apiKeyHeader)
{
    private const int MaxResponseBytes = 64 * 1024 * 1024;
    private const int MaxDepth = 32;
    public static readonly AdapterLimits AttachmentLimits = AdapterLimits.Default with { MaxBytes = 8L * 1024 * 1024 };

    public static async Task<SecurityCenterClient> CreateAsync(HttpClient http, SecurityCenterConfig config, SourceConnection connection,
        CancellationToken cancellationToken)
    {
        var access = await ResolveAsync(config.AccessKeyRef).ConfigureAwait(false);
        var secret = await ResolveAsync(config.SecretKeyRef).ConfigureAwait(false);
        return new SecurityCenterClient(http, config, $"accesskey={access}; secretkey={secret};");

        async Task<string> ResolveAsync(string reference)
        {
            var value = (await connection.ResolveSecret(reference, cancellationToken).ConfigureAwait(false))?.Trim();
            // Anything else could alter the header.
            return value is not null && KeyPattern().IsMatch(value) ? value
                : throw new AdapterDocumentException(SecurityCenterErrors.CredentialUnavailable,
                    "A Security Center API key reference could not be resolved to a usable key.");
        }
    }

    /// <summary>One page of vulnerability details for one repository. <paramref name="days"/> null means all history.</summary>
    public async Task<JsonDocument> AnalysisAsync(string sourceType, long repositoryId, string pluginIds, int? days, long startOffset, long endOffset,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            type = "vuln",
            sourceType,
            sortField = "lastSeen",
            sortDir = "ASC",
            query = new
            {
                type = "vuln",
                tool = "vulndetails",
                sourceType,
                startOffset,
                endOffset,
                filters = new object[]
                {
                    new { filterName = "repository", @operator = "=", value = new { id = repositoryId } },
                    new { filterName = "pluginID", @operator = "=", value = pluginIds },
                    // Accepted risks are hidden by default. They are still scan results.
                    new { filterName = "acceptRiskStatus", @operator = "=", value = "all" },
                    new
                    {
                        filterName = sourceType == "patched" ? "lastMitigated" : "lastSeen",
                        @operator = "=",
                        value = days is null ? "0:all" : string.Create(CultureInfo.InvariantCulture, $"0:{days}"),
                    },
                },
            },
        });
        return await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Post, Url("rest/analysis"))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Scan results created in a time range. The filter works on creation time, so callers widen the range.</summary>
    public Task<JsonDocument> ScanResultsAsync(long createdFrom, long createdTo, CancellationToken cancellationToken) =>
        SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, Url(string.Create(CultureInfo.InvariantCulture,
            $"rest/scanResult?fields=id,name,status,repository,startTime,finishTime&startTime={createdFrom}&endTime={createdTo}"))), cancellationToken);

    /// <summary>
    /// Downloads and reads one attachment. Returns the HTTP status when it was not delivered. The bytes are parsed as
    /// they arrive and are not kept.
    /// </summary>
    public async Task<(HttpStatusCode Status, T? Content)> AttachmentAsync<T>(string path, Func<Stream, Task<T>> read, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(path));
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return (response.StatusCode, default);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return (HttpStatusCode.OK, await read(stream).ConfigureAwait(false));
    }

    private Uri Url(string relative) => new(config.BaseUrl, relative);

    private async Task<JsonDocument> SendJsonAsync(Func<HttpRequestMessage> build, CancellationToken cancellationToken)
    {
        using var request = build();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new AdapterDocumentException(SecurityCenterErrors.Unauthorized, "Security Center refused the request. Check the API key and the account's permissions.");
        if (response.StatusCode != HttpStatusCode.OK)
            throw new AdapterDocumentException(SecurityCenterErrors.Unavailable,
                string.Create(CultureInfo.InvariantCulture, $"Security Center answered with HTTP status {(int)response.StatusCode}."));
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false), SafeJson.Options(MaxDepth));
        }
        catch (JsonException)
        {
            throw Unexpected();
        }
        if (document.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("error_code", out var error) &&
            error.ValueKind == JsonValueKind.Number && error.TryGetInt64(out var code) && code == 0 &&
            root.TryGetProperty("response", out var body) && body.ValueKind == JsonValueKind.Object) return document;
        document.Dispose();
        throw Unexpected();
    }

    /// <summary>The server's own error text is never repeated.</summary>
    public static AdapterDocumentException Unexpected() =>
        new(SecurityCenterErrors.UnexpectedResponse, "Security Center reported an error, or its answer does not have the documented structure.");

    private static async Task<ReadOnlyMemory<byte>> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var copy = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (copy.Length + read > MaxResponseBytes)
                    throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The Security Center answer exceeds the maximum permitted size. Use a smaller page.");
                copy.Write(buffer, 0, read);
            }
            return copy.GetBuffer().AsMemory(0, (int)copy.Length);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The Security Center answer ended before it was complete.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation("x-apikey", apiKeyHeader);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (error.InnerException is AuthenticationException)
        {
            throw new AdapterDocumentException(SecurityCenterErrors.UntrustedCertificate,
                "The Security Center certificate is not trusted by this host. Install the issuing CA; validation cannot be switched off.");
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AdapterDocumentException(SecurityCenterErrors.Unavailable, "Security Center could not be reached in time.");
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9]{16,128}\z")]
    private static partial Regex KeyPattern();
}
