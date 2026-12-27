using System.Security.Cryptography;
using System.Text;
using Cove.Data;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// The keys of divers and pipelines: <c>site.id.random</c>. COVE keeps only their digest. The site is part of the key, and a row only
/// matches inside that site, so a forged site finds nothing.
/// </summary>
internal static class MachineKeys
{
    public static string Random() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string Digest(string secret) => Canonical.Sha256Hex(Encoding.UTF8.GetBytes(secret));
    public static bool Same(string? storedDigest, string secret) =>
        storedDigest is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedDigest), Encoding.ASCII.GetBytes(Digest(secret)));

    public static string Make(string siteCode, Guid id) => $"{siteCode}.{id:N}.{Random()}";

    /// <summary>The key in the Authorization header and the ID of its row, or null when it does not have the form of one.</summary>
    public static (string Key, Guid Id)? Presented(HttpContext http, string scheme)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(scheme + " ", StringComparison.Ordinal)) return null;
        var key = header[(scheme.Length + 1)..].Trim();
        return key.Split('.') is [_, var row, _] && Guid.TryParseExact(row, "N", out var id) ? (key, id) : null;
    }

    /// <summary>Puts the site named by a secret in scope. The caller still has to match a row inside it.</summary>
    public static async Task<Site?> ScopeAsync(string secret, string actor, CoveDbContext db, SiteContext site, CancellationToken ct)
    {
        var dot = secret.IndexOf('.');
        if (dot is < 1 or > 64 || secret.Length > 300) return null;
        var code = secret[..dot];
        var found = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Code == code, ct);
        if (found is null) return null;
        site.Set(found.Id, actor, "machine");
        return found;
    }
}
