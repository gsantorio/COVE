using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Telemetry;

/// <summary>Site codes for log lines and metric labels, read once per site. A site's code does not change.</summary>
public sealed class SiteCodes
{
    public const string Unknown = "unknown";
    private readonly ConcurrentDictionary<Guid, string> _codes = new();

    /// <summary>The code when it was read before, without a query. For log lines written while the database may be down.</summary>
    public string? Known(Guid siteId) => _codes.GetValueOrDefault(siteId);

    public async Task<string> GetAsync(CoveDbContext db, Guid siteId, CancellationToken ct)
    {
        if (_codes.TryGetValue(siteId, out var code)) return code;
        code = await db.Sites.AsNoTracking().Where(s => s.Id == siteId).Select(s => s.Code).FirstOrDefaultAsync(ct);
        return code is null ? Unknown : _codes.GetOrAdd(siteId, code);
    }
}
