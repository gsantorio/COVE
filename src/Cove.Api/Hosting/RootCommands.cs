using Cove.Api.Auth;
using Cove.Api.Endpoints;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Hosting;

/// <summary>
/// <c>setup-code</c>, <c>reset-root</c> and <c>end-sessions</c>: the way in, and the way to shut everyone out, for whoever runs the server. Whoever may run commands there already holds the database password, so they
/// ask for no sign-in. What the first two print is secret and goes to standard output alone, once; their log goes to standard error.
/// </summary>
public static class RootCommands
{
    /// <summary>There is nothing to do in the state COVE is in. Scripts tell it apart from a mistake.</summary>
    public const int NotNow = 3;
    private const int TryAgain = 75; // EX_TEMPFAIL

    /// <summary>
    /// Makes a setup code and prints it. Only its hash is kept, so an earlier code cannot be shown again: a new one takes its place each time.
    /// </summary>
    public static async Task<int> SetupCodeAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        if (args.Length > 1) return Refuse("setup-code", "This command takes no options.");
        await using var scope = services.CreateAsyncScope();
        var (db, context, now) = Open(scope, "command:setup-code");
        if (scope.ServiceProvider.GetRequiredService<CoveOptions>().Demo.Accounts)
        {
            await Console.Error.WriteLineAsync("setup-code: this installation shows the sample data, which has accounts of its own and no root administrator.");
            return NotNow;
        }
        if (await db.Accounts.AnyAsync(a => a.IsRoot, ct))
        {
            await Console.Error.WriteLineAsync("setup-code: COVE is set up already. If nobody can sign in as root any more, use the command reset-root.");
            return NotNow;
        }
        var code = SecretCode.New();
        var state = await db.InstanceState.SingleAsync(ct);
        state.SetupCodeHash = SecretCode.Hash(code);
        db.AuditEvents.Add(Audit.Event(context, now, "setup.code_made", "setup", null, null));
        await db.SaveChangesAsync(ct);
        Console.Out.WriteLine(code);
        return 0;
    }

    /// <summary>For a lost password, a lost phone or a person who left: a temporary password, two-step off, every session of root ended. The account and what it did stay.</summary>
    public static async Task<int> ResetRootAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        string? username = null;
        if (args.Length > 1)
        {
            if (args is not [_, "--username", var given]) return Refuse("reset-root", "usage: reset-root [--username NEW]");
            username = given.Trim();
            if (!AccountRules.IsUsername(username)) return Refuse("reset-root", AccountRules.UsernameWords);
        }
        await using var scope = services.CreateAsyncScope();
        var (db, context, now) = Open(scope, "command:reset-root");
        if (await db.Accounts.FirstOrDefaultAsync(a => a.IsRoot, ct) is not { } root)
        {
            await Console.Error.WriteLineAsync("reset-root: there is no root administrator yet. Use the command setup-code, then open COVE in a browser.");
            return NotNow;
        }
        if (username is not null && await db.Accounts.AnyAsync(a => a.Username == username && a.Id != root.Id, ct)) return Refuse("reset-root", "Another account has this username.");
        var previous = root.Username;
        root.Username = username ?? root.Username;
        root.Disabled = false;
        var password = await InstanceEndpoints.SetTemporaryPasswordAsync(db, root, now, ct);
        ProfileEndpoints.SwitchTwoStepOff(await db.AccountSecrets.SingleAsync(s => s.AccountId == root.Id, ct));
        db.AuditEvents.Add(Audit.Event(context, now, "account.password_reset", "account", root.Id.ToString(), null, new { username = root.Username, previousName = previous == root.Username ? null : previous }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            await Console.Error.WriteLineAsync("reset-root: root's account changed at the same moment, so nothing was reset. Run the command again.");
            return TryAgain;
        }
        var waits = scope.ServiceProvider.GetRequiredService<SignInWaits>();
        await waits.ClearAsync(root.Id, ct);
        await waits.SucceededAsync(SignInWaits.ForUsername(root.Username!), ct);
        // The password alone on standard output, so that a script can read it.
        await Console.Error.WriteLineAsync($"reset-root: the username is \"{root.Username}\". The temporary password below works for {AccountRules.TemporaryPassword.Days} days; COVE asks for a new one at the first sign-in. Two-step sign-in is off, and root is signed out everywhere.");
        Console.Out.WriteLine(password);
        return 0;
    }

    /// <summary>
    /// For when a machine that ran COVE, or a copy of its database, is in the wrong hands: whoever holds the key ring and an account's session stamp can make
    /// a session of that account without the database. Every account gets a new stamp, so every session ends on every machine, real and made up alike,
    /// and everyone signs in again. Passwords, two-step sign-in and the key ring stay as they are.
    /// </summary>
    public static async Task<int> EndSessionsAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        if (args.Length > 1) return Refuse("end-sessions", "This command takes no options.");
        await using var scope = services.CreateAsyncScope();
        var (db, context, now) = Open(scope, "command:end-sessions");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // A stamp of its own for each account, made by the database.
        var ended = await db.Accounts.ExecuteUpdateAsync(s => s.SetProperty(a => a.SessionStamp, a => Guid.NewGuid()), ct);
        db.AuditEvents.Add(Audit.Event(context, now, "session.all_ended", "account", null, null, new { accounts = ended }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        Console.Out.WriteLine($"end-sessions: every session is ended ({ended} account(s)). Everyone signs in again.");
        return 0;
    }

    private static (CoveDbContext, SiteContext, DateTimeOffset) Open(AsyncServiceScope scope, string actor)
    {
        var context = scope.ServiceProvider.GetRequiredService<SiteContext>();
        context.Set(null, actor, "system");
        return (scope.ServiceProvider.GetRequiredService<CoveDbContext>(), context, scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow());
    }

    private static int Refuse(string command, string why)
    {
        Console.Error.WriteLine($"{command}: refused. {why}");
        return 64; // EX_USAGE
    }
}
