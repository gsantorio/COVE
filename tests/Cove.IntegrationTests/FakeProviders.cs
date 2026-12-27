using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Cove.IntegrationTests;

/// <summary>
/// Any number of OpenID Connect providers in memory: https://NAME.idp.example.test. They check what a strict provider checks (client, secret, redirect address, PKCE,
/// single use of a code) and sign with keys of their own. tests/install/idp runs the same against a real one.
/// </summary>
public sealed class FakeProviders : HttpMessageHandler
{
    public const string ClientId = "cove", Secret = "a made-up client secret";
    private readonly Dictionary<string, RsaSecurityKey> _keys = [];
    private readonly Dictionary<string, (string Host, string Nonce, string Challenge, string Redirect, string Sub, string[] Groups)> _codes = [];
    public static string Issuer(string name) => $"https://{name}.idp.example.test";
    /// <summary>Names that do not answer.</summary>
    public HashSet<string> Down { get; } = [];
    /// <summary>Names that ask for the secret.</summary>
    public HashSet<string> Confidential { get; } = [];
    /// <summary>Lets a test spoil the token before it is signed.</summary>
    public Action<Dictionary<string, object>>? Spoil { get; set; }
    /// <summary>Signs with a key that this provider never published.</summary>
    public bool Forge { get; set; }
    /// <summary>Lets a test change the settings a provider publishes: its name, and what it says.</summary>
    public Action<string, Dictionary<string, object>>? Publish { get; set; }
    /// <summary>Names whose settings are a web page.</summary>
    public HashSet<string> Html { get; } = [];
    /// <summary>Every address that was asked.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<Uri> Asked { get; } = new();
    /// <summary>While set, the token address tells that it was asked and waits before it answers.</summary>
    public (TaskCompletionSource Reached, TaskCompletionSource Release)? Hold { get; set; }

    private RsaSecurityKey Key(string host)
    {
        lock (_keys) return _keys.TryGetValue(host, out var key) ? key : _keys[host] = new RsaSecurityKey(RSA.Create(2048)) { KeyId = host };
    }

    private static Dictionary<string, string> Parse(string query) => query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    /// <summary>The person signs in on the provider's page.</summary>
    public (Uri Callback, Dictionary<string, string> Form) Authorize(Uri address, string sub, string[] groups)
    {
        var q = Parse(address.Query);
        Assert.Equal((ClientId, "code", "S256"), (q["client_id"], q["response_type"], q["code_challenge_method"]));
        var code = Guid.NewGuid().ToString("N");
        _codes[code] = (address.Host, q["nonce"], q["code_challenge"], q["redirect_uri"], sub, groups);
        return (new Uri(q["redirect_uri"]), new() { ["code"] = code, ["state"] = q["state"] });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!;
        var name = address.Host.Split('.')[0];
        Asked.Enqueue(address);
        if (Down.Contains(name) || !address.Host.EndsWith(".idp.example.test", StringComparison.Ordinal)) throw new HttpRequestException("refused", new System.Net.Sockets.SocketException(111));
        var root = $"https://{address.Host}";
        HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(body), RequestMessage = request };
        switch (address.AbsolutePath)
        {
            case "/.well-known/openid-configuration":
                if (Html.Contains(name)) return new(HttpStatusCode.OK) { Content = new StringContent("<!DOCTYPE html><title>Welcome</title>", Encoding.UTF8, "text/html"), RequestMessage = request };
                var published = new Dictionary<string, object> { ["issuer"] = root, ["authorization_endpoint"] = root + "/authorize", ["token_endpoint"] = root + "/token", ["userinfo_endpoint"] = root + "/userinfo", ["jwks_uri"] = root + "/keys", ["code_challenge_methods_supported"] = new[] { "S256" }, ["scopes_supported"] = new[] { "openid", "profile", "email" } };
                Publish?.Invoke(name, published);
                return Json(published);
            case "/keys":
                var p = Key(address.Host).Rsa.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", use = "sig", kid = address.Host, n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } });
            case "/userinfo":
                return Json(new { sub = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(request.Headers.Authorization!.Parameter!)), email = "person@example.test" });
            case "/token":
                var form = Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (form["client_id"] != ClientId || (Confidential.Contains(name) && form.GetValueOrDefault("client_secret") != Secret)) return Json(new { error = "invalid_client" }, HttpStatusCode.Unauthorized);
                if (!_codes.Remove(form["code"], out var known) || known.Host != address.Host || known.Redirect != form["redirect_uri"]
                    || known.Challenge != Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"])))) return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
                var claims = new Dictionary<string, object> { ["iss"] = root, ["aud"] = ClientId, ["sub"] = known.Sub, ["nonce"] = known.Nonce, ["name"] = "Person " + known.Sub, ["groups"] = known.Groups, ["exp"] = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["nbf"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                Spoil?.Invoke(claims);
                if (Hold is var (reached, release)) { reached.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken); }
                var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor { Claims = claims, SigningCredentials = new(Forge ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = address.Host } : Key(address.Host), SecurityAlgorithms.RsaSha256) });
                return Json(new { id_token = token, access_token = Base64UrlEncoder.Encode(known.Sub), token_type = "Bearer", expires_in = 300 });
            default:
                return new(HttpStatusCode.NotFound) { RequestMessage = request };
        }
    }

    /// <summary>A bearer token for the API, as a script gets it from the provider in the settings file.</summary>
    public string BearerFor(string name, Dictionary<string, object> claims) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer(name),
        Audience = "cove-api",
        Claims = claims,
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new(Key(new Uri(Issuer(name)).Host), SecurityAlgorithms.RsaSha256),
    });
}
