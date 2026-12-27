using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Cove.Api.Auth;

/// <summary>
/// Opaque, tamper-proof pagination cursors bound to the caller's site and the exact query.
/// A cursor from another site, another user's scope or a different filter is rejected.
/// </summary>
public sealed class Cursors(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("cove.cursor.v1");

    private sealed record Envelope(Guid Site, string Query, string Value);

    public string Protect(Access access, string query, string value) => Protect(access.ActiveSite.Id, query, value);
    public bool TryUnprotect(Access access, string query, string? cursor, out string? value) => TryUnprotect(access.ActiveSite.Id, query, cursor, out value);

    /// <param name="site">Guid.Empty for the lists that belong to no site.</param>
    public string Protect(Guid site, string query, string value) =>
        _protector.Protect(JsonSerializer.Serialize(new Envelope(site, query, value)));

    public bool TryUnprotect(Guid site, string query, string? cursor, out string? value)
    {
        value = null;
        if (string.IsNullOrEmpty(cursor)) return true;
        try
        {
            var env = JsonSerializer.Deserialize<Envelope>(_protector.Unprotect(cursor));
            if (env is null || env.Site != site || env.Query != query) return false;
            value = env.Value;
            return true;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        {
            return false;
        }
    }
}
