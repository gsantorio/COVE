using System.Xml.Linq;
using Cove.Data;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// Keeps the browser session key ring in the database so every replica signs and reads the same cookies without a
/// shared volume. The keys are stored as the framework writes them: anyone who can read this table can forge a session,
/// so it is protected like the database credentials themselves.
/// </summary>
public sealed class DatabaseKeyRing(IServiceScopeFactory scopes) : IXmlRepository
{
    /// <summary>
    /// Makes the first key, or the next one, before this process answers anyone, one process at a time. Replicas that start together on an empty ring would
    /// otherwise each make a key. The framework looks for a key it does not know only in the first two minutes, and then once a day, so for up to a day
    /// one replica could refuse the sessions of another.
    /// </summary>
    public static async Task PrepareAsync(IServiceProvider services, ILogger log, CancellationToken ct)
    {
        // A database that does not answer holds the start up no longer than this.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        ct = limit.Token;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.LockAsync("cove-key-ring", TimeSpan.FromSeconds(15), "Another process is still making the key ring.", ct);
                services.GetRequiredService<IDataProtectionProvider>().CreateProtector("cove.key-ring").Protect([0]);
                await tx.CommitAsync(ct);
            });
        }
        // The database may not answer yet, or not be prepared. The ring is then made at the first use, as it always was.
        catch (Exception e) when (e is not OutOfMemoryException) { log.LogWarning("The key ring could not be prepared: {Error}", e.GetType().Name); }
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        return [.. db.ProtectionKeys.AsNoTracking().OrderBy(k => k.CreatedAt).Select(k => k.Xml).ToList().Select(XElement.Parse)];
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        db.ProtectionKeys.Add(new ProtectionKey { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting), CreatedAt = DateTimeOffset.UtcNow });
        db.SaveChanges();
    }
}
