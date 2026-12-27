using System.Text.Json;
using Cove.Data.Accounts;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Cove.Api.Auth;

/// <summary>
/// Tries a provider without signing anyone in: reads its published settings, and asks its token address with a code that does not exist. A provider that
/// knows the client refuses the code; one that does not, or that got a wrong secret, refuses the client. Nothing the provider wrote is repeated but plain error codes.
/// </summary>
public sealed class ProviderTest(ProviderCache cache)
{
    public sealed record CheckDto(string Result, string Message);
    public sealed record ResultDto(bool Ok, IReadOnlyList<CheckDto> Checks);

    public async Task<ResultDto> RunAsync(ProviderSettings provider, string redirectAddress, CancellationToken ct)
    {
        var checks = new List<CheckDto>();
        void Add(bool ok, string good, string bad) => checks.Add(ok ? new("ok", good) : new("failed", bad));
        ResultDto Done() => new(checks.TrueForAll(c => c.Result != "failed"), checks);

        if (!provider.Enabled) checks.Add(new("note", "This provider is switched off, so nobody sees its button."));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var http = new HttpClient(cache.Backchannel.Open()) { MaxResponseContentBufferSize = 1 << 20 };
        OpenIdConnectConfiguration published;
        try
        {
            published = await OpenIdConnectConfigurationRetriever.GetAsync(provider.Issuer.TrimEnd('/') + "/.well-known/openid-configuration", new HttpDocumentRetriever(http) { RequireHttps = true }, limit.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            checks.Add(new("failed", Sentence(SignInFailure.From(e, "the address field")?.Reason ?? "there are no sign-in settings at the address in the address field. Check the whole address, path included.")));
            return Done();
        }
        checks.Add(new("ok", "The provider answers, and its certificate is trusted."));
        Add(string.Equals(published.Issuer?.TrimEnd('/'), provider.Issuer.TrimEnd('/'), StringComparison.Ordinal), "The provider names the same address.",
            "The provider names a different address than the one entered here. Enter it exactly as the provider writes it.");
        var secure = IsHttps(published.AuthorizationEndpoint) && IsHttps(published.TokenEndpoint);
        Add(secure, "The provider has a sign-in address and a token address.", "The provider's settings lack an https sign-in address or token address.");
        Add(published.SigningKeys.Count > 0, "The provider publishes the keys that sign its answers.", "The provider publishes no keys, so its answers cannot be checked.");
        if (!published.CodeChallengeMethodsSupported.Contains("S256")) checks.Add(new("note", "The provider does not say that it supports PKCE (S256). Sign-in uses it anyway, and most providers accept that."));
        if (published.ScopesSupported.Count > 0 && provider.Scopes.Except(published.ScopesSupported, StringComparer.Ordinal).ToList() is { Count: > 0 } unknown)
            checks.Add(new("note", $"The provider does not list these scopes: {string.Join(", ", unknown)}. It may refuse the sign-in or ignore them."));
        if (secure) checks.Add(await ClientAsync(http, provider, published.TokenEndpoint, redirectAddress, limit.Token, ct));
        if (provider is { Preset: "google", HostedDomain: null })
            checks.Add(new("note", "This test cannot show whether the consent screen at Google is set to Internal. If it is not, anyone with a Google account gets an account here, without a role. Enter your organization's domain as the allowed domain to refuse everyone else."));
        if (provider.HostedDomain is { } domain) checks.Add(new("note", $"Only people whose provider says they belong to {domain} get in. Providers other than Google may not say so."));
        checks.Add(new("note", provider.GroupsClaim is null
            ? "No groups claim is set, so give each person their roles here."
            : $"Whether the provider sends the claim \"{provider.GroupsClaim}\", and accepts the redirect address, shows only when someone signs in."));
        return Done();
    }

    private static async Task<CheckDto> ClientAsync(HttpClient http, ProviderSettings provider, string address, string redirectAddress, CancellationToken limit, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = SecretCode.New(),
            ["redirect_uri"] = redirectAddress,
            ["client_id"] = provider.ClientId,
            ["code_verifier"] = SecretCode.New() + SecretCode.New() + SecretCode.New(),
        };
        if (!string.IsNullOrEmpty(provider.ClientSecret)) form["client_secret"] = provider.ClientSecret;
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync(new Uri(address), content, limit);
            string? error = null;
            try
            {
                using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit));
                if (answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) error = e.GetString();
            }
            catch (JsonException) { }
            return error switch
            {
                "invalid_grant" => new("ok", "The provider accepts the client ID and the client secret."),
                "invalid_client" or "unauthorized_client" => new("failed", "The provider does not accept the client ID or the client secret."),
                _ when response.StatusCode == System.Net.HttpStatusCode.Unauthorized => new("failed", "The provider does not accept the client ID or the client secret."),
                _ => new("note", "This test could not show whether the provider accepts the client ID and the client secret. Try a sign-in."),
            };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            return new("failed", "The provider's token address does not answer. Check the network between this server and the provider.");
        }
    }

    private static bool IsHttps(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
