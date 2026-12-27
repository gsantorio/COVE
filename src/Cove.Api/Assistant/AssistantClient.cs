using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Cove.Api.Assistant;

/// <summary>
/// Keeps a key that an administrator typed into the console. It is encrypted with the server's key ring (the one that
/// protects sessions), under a purpose of its own that includes the site, so the stored text is useless in another
/// site's row, to another part of COVE, and to anyone who holds the database without the key ring.
/// </summary>
public static class AssistantKeys
{
    public const int MaxLength = 512;
    /// <summary>Shorter keys show nothing of themselves: four characters would be too much of them.</summary>
    public const int ShownFrom = 20;

    private static IDataProtector For(IDataProtectionProvider provider, Guid site) => provider.CreateProtector("cove.assistant.key.v1", site.ToString("N"));

    public static string Protect(IDataProtectionProvider provider, Guid site, string key) => For(provider, site).Protect(key);

    /// <exception cref="CryptographicException">The key ring that encrypted it is gone, or the text was moved or changed.</exception>
    public static string Open(IDataProtectionProvider provider, Guid site, string stored) => For(provider, site).Unprotect(stored);

    /// <summary>A key is one run of printable characters. Anything else is a paste gone wrong.</summary>
    public static bool LooksLikeKey(string key) => key.Length is > 0 and <= MaxLength && key.All(c => c is > ' ' and < (char)127);

    public static string? Ending(string key) => key.Length >= ShownFrom ? key[^4..] : null;
}

/// <summary>A provider an administrator can choose. All but Claude speak the OpenAI-compatible protocol.</summary>
public sealed record AssistantProvider(string Code, string Label)
{
    public const string Claude = "anthropic";
    public static readonly IReadOnlyList<AssistantProvider> All =
    [
        new("open-webui", "Open WebUI"),
        new("litellm", "LiteLLM"),
        new("ollama", "Ollama"),
        new("openai-compatible", "OpenAI-compatible server"),
        new(Claude, "Claude (Anthropic)"),
    ];

    public static AssistantProvider? Find(string? code) => All.FirstOrDefault(p => p.Code == code);

    /// <summary>
    /// The address in the form COVE keeps, or null when it is not acceptable: an absolute address without sign-in details,
    /// query or fragment, as for sources that COVE pulls from. Unlike those, plain http is allowed for a server the
    /// organization runs itself, because local model servers seldom offer https. Claude is always https.
    /// </summary>
    public static string? Address(string provider, string? text)
    {
        if (text is null || text.Length > 400 || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url)) return null;
        if (url.Scheme != Uri.UriSchemeHttps && (url.Scheme != Uri.UriSchemeHttp || provider == Claude)) return null;
        if (url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0) return null;
        var address = url.AbsoluteUri.TrimEnd('/');
        // Anthropic's library adds /v1 itself.
        return provider == Claude && address.EndsWith("/v1", StringComparison.Ordinal) ? address[..^3] : address;
    }
}

public sealed record AssistantTurn(string Role, string Text);

/// <summary>The provider gave no usable answer. The message is plain, and never repeats what the provider sent.</summary>
public sealed class AssistantException(string message) : Exception(message);

/// <summary>
/// Sends one conversation to the chosen provider and returns the text of the answer. No tools, no streaming, no
/// retries, no redirects (they could carry the key elsewhere).
/// </summary>
public sealed class AssistantClient : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const string CutShort = "\n\n(The answer was cut short because it reached the length limit.)";
    private const string TimedOut = "The provider did not answer in time.";
    private const string Unreadable = "The provider answered in a form COVE cannot read. Check the address and the provider chosen.";
    internal const string NoText = "The provider answered without any text. Try again, or ask in another way.";
    internal const string Refused = "The model declined to answer this question. Try asking in another way.";
    internal const string NotAccepted = "The provider did not accept the request. The model may not suit this use, or the conversation may be too long for it.";

    private readonly ISecretResolver _secrets;
    private readonly IDataProtectionProvider _protection;
    private readonly HttpClient _http;

    // shortcut: 10 questions a minute per person, counted in this process only. With several API replicas the limit is per replica.
    private readonly PartitionedRateLimiter<string> _limit = PartitionedRateLimiter.Create<string, string>(subject =>
        RateLimitPartition.GetFixedWindowLimiter(subject, _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    /// <summary>Follows no redirect, which could carry the key elsewhere, and keeps no cookies.</summary>
    public static void Shape(SocketsHttpHandler handler) => (handler.AllowAutoRedirect, handler.UseCookies, handler.PooledConnectionLifetime) = (false, false, TimeSpan.FromMinutes(5));

    /// <param name="handler">See <see cref="Shape"/>.</param>
    public AssistantClient(ISecretResolver secrets, IDataProtectionProvider protection, HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        _secrets = secrets;
        _protection = protection;
        _http = new HttpClient(new BoundedResponse(handler)) { Timeout = timeout ?? TimeSpan.FromSeconds(120) };
    }

    /// <summary>False when this person has asked too often. Counts as one question when it is true.</summary>
    public bool MayAsk(string subject)
    {
        using var lease = _limit.AttemptAcquire(subject);
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        _http.Dispose();
        _limit.Dispose();
    }

    /// <exception cref="AssistantException">With a message that can be shown as it is.</exception>
    public async Task<string> AskAsync(AssistantConnection connection, string instructions, IReadOnlyList<AssistantTurn> turns, CancellationToken ct)
    {
        string? key = null;
        if (connection.KeyProtected is { } stored)
        {
            // The clear key lives in this call only: it is not kept, logged or put in a message.
            try { key = AssistantKeys.Open(_protection, connection.SiteId, stored); }
            catch (CryptographicException) { throw new AssistantException("COVE can no longer read the saved key. A platform administrator has to enter it again under Connections."); }
        }
        else if (connection.KeyReference is { } reference && string.IsNullOrEmpty(key = await _secrets.ResolveAsync(reference, ct)))
            throw new AssistantException("The key for COVE AI is no longer stored on the server. Ask a platform administrator to put it back.");
        try
        {
            var text = connection.Provider == AssistantProvider.Claude
                ? await ClaudeAsync(connection, key, instructions, turns, ct)
                : await CompatibleAsync(connection, key, instructions, turns, ct);
            return string.IsNullOrWhiteSpace(text) ? throw new AssistantException(NoText) : text.Trim();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AssistantException(TimedOut); }
    }

    /// <summary>
    /// The models that let Anthropic try a declined question on another model (the list in Anthropic's documentation of
    /// server-side fallback, 2026-12). Every other model answers 400 to the setting itself, Claude Haiku 5.5 among them,
    /// so it is sent only to these. A model that is not listed still works: a declined question is then reported as declined.
    /// </summary>
    public static bool TakesFallbacks(string model) =>
        new[] { "claude-fable-5", "claude-mythos-5", "claude-opus-5", "claude-sonnet-5-5", "claude-sonnet-5-6" }.Any(family => model.StartsWith(family, StringComparison.Ordinal));

    private async Task<string?> ClaudeAsync(AssistantConnection connection, string? key, string instructions, IReadOnlyList<AssistantTurn> turns, CancellationToken ct)
    {
        var fallbacks = TakesFallbacks(connection.Model);
        // Every credential is set here, so nothing is picked up from the server's environment. The shared HttpClient stays open.
        var client = new AnthropicClient { HttpClient = _http, BaseUrl = connection.BaseUrl, ApiKey = key, AuthToken = null, MaxRetries = 0, Timeout = _http.Timeout };
        try
        {
            var request = new MessageCreateParams
            {
                Model = connection.Model,
                MaxTokens = 16000,
                System = instructions,
                Thinking = new BetaThinkingConfigAdaptive(),
                OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                Messages = [.. turns.Select(t => t.Role == "assistant" ? new BetaMessageParam(new BetaAssistantMessageParam { Content = t.Text }) : new BetaMessageParam(new BetaUserMessageParam { Content = t.Text }))],
            };
            // A declined question is tried once more on the model Anthropic recommends for it. Questions about breaking
            // cryptography are one of the kinds that get declined, so this matters here. Left out, not set to nothing,
            // for a model that would refuse the setting.
            if (fallbacks) request = request with { Fallbacks = new Default(), Betas = ["server-side-fallback-2026-07-01"] };
            var message = await client.Beta.Messages.Create(request, ct);
            if (message.StopReason == "refusal") throw new AssistantException(Refused);
            var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text));
            return message.StopReason == "max_tokens" && text.Length > 0 ? text + CutShort : text;
        }
        catch (AnthropicUnauthorizedException) { throw Failure(HttpStatusCode.Unauthorized, connection, null); }
        catch (AnthropicForbiddenException) { throw Failure(HttpStatusCode.Forbidden, connection, null); }
        catch (AnthropicNotFoundException) { throw UnknownModel(connection); }
        catch (AnthropicRateLimitException) { throw Failure(HttpStatusCode.TooManyRequests, connection, null); }
        catch (AnthropicApiException ex) { throw Failure(ex.StatusCode, connection, null); }
        catch (AnthropicIOException ex) { throw Unreachable(ex); }
        catch (AnthropicInvalidDataException) { throw new AssistantException(Unreadable); }
        catch (JsonException) { throw new AssistantException(Unreadable); }
    }

    private async Task<string?> CompatibleAsync(AssistantConnection connection, string? key, string instructions, IReadOnlyList<AssistantTurn> turns, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, connection.BaseUrl + "/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = connection.Model,
                messages = turns.Select(t => new { role = t.Role, content = t.Text }).Prepend(new { role = "system", content = instructions }),
                max_tokens = 4096,
            }),
        };
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, connection, body);
            using var document = JsonDocument.Parse(body);
            var choice = document.RootElement.GetProperty("choices")[0];
            var text = choice.GetProperty("message").GetProperty("content").GetString();
            var finish = choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
            if (finish == "content_filter") throw new AssistantException(Refused);
            return finish == "length" && !string.IsNullOrWhiteSpace(text) ? text + CutShort : text;
        }
        catch (HttpRequestException ex) { throw Unreachable(ex); }
        // Not JSON, or JSON of another shape.
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { throw new AssistantException(Unreadable); }
    }

    private static AssistantException UnknownModel(AssistantConnection connection) => new($"The provider does not know the model {connection.Model}.");

    private static AssistantException Unreachable(Exception ex)
    {
        for (var inner = ex; inner is not null; inner = inner.InnerException)
            if (inner is AuthenticationException) return new("The provider's certificate is not trusted by the COVE server.");
        return new("The provider could not be reached at its address.");
    }

    /// <param name="body">Read only to tell an unknown model from a wrong address. It is never shown or logged.</param>
    private static AssistantException Failure(HttpStatusCode status, AssistantConnection connection, string? body) => (int)status switch
    {
        401 or 403 => new(connection.KeyReference is null && connection.KeyProtected is null ? "The provider asks for a key, and none is set." : "The provider refused the key."),
        400 or 404 when body is not null && body.Contains("model", StringComparison.OrdinalIgnoreCase) &&
            new[] { "not found", "does not exist", "invalid model" }.Any(t => body.Contains(t, StringComparison.OrdinalIgnoreCase)) => UnknownModel(connection),
        404 => new($"The provider has no chat service at this address, or does not know the model {connection.Model}."),
        >= 300 and < 400 => new("The provider sent COVE on to another address, which COVE does not follow. Set the final address."),
        408 or 504 => new(TimedOut),
        429 => new("The provider is busy, or a usage limit was reached. Try again later."),
        >= 500 => new("The provider had a problem of its own. Try again later."),
        _ => new(NotAccepted),
    };

    /// <summary>Reads the whole answer inside the time limit and stops at the size limit, whichever protocol asked.</summary>
    private sealed class BoundedResponse(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            var content = response.Content;
            await using var stream = await content.ReadAsStreamAsync(ct);
            using var copy = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (copy.Length + read > MaxResponseBytes)
                {
                    response.Dispose();
                    throw new AssistantException("The provider's answer was too long for COVE to accept.");
                }
                copy.Write(buffer, 0, read);
            }
            response.Content = new ByteArrayContent(copy.ToArray());
            foreach (var header in content.Headers) response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            content.Dispose();
            return response;
        }
    }
}
