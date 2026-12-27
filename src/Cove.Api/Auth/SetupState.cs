using Cove.Data;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// Whether COVE has its root administrator. Until then the console is the setup page and nothing else answers. One exception: an installation that
/// signs in through the provider in its settings file and has a site (it was updated from 0.2.0, or <c>grant</c> prepared it) goes on working, and
/// can make its root administrator when it likes.
/// </summary>
public sealed class SetupState(CoveOptions options)
{
    public const string Required = "required", Offered = "offered", Done = "done";

    /// <summary>Root cannot be deleted, so once there is one, there always is.</summary>
    private volatile bool _done;

    /// <summary>Call it with no site in scope.</summary>
    public async Task<string> ReadAsync(CoveDbContext db, CancellationToken ct)
    {
        if (_done || options.Demo.Accounts) return Done;
        if (await db.Accounts.AnyAsync(a => a.IsRoot, ct)) { _done = true; return Done; }
        return !string.IsNullOrWhiteSpace(options.Identity.Authority) && await db.Sites.AnyAsync(ct) ? Offered : Required;
    }
}
