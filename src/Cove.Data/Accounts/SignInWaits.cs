using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Accounts;

/// <summary>
/// Makes guessing slow. Every attempt is counted before it is checked, in one statement, so that many at the same moment cannot slip through.
/// After five failures the next attempt has to wait 30 seconds, and the wait doubles up to 15 minutes. It never becomes longer, so
/// nobody is locked out for good. A username that does not exist waits in the same way, so the wait gives nothing away.
/// </summary>
public sealed class SignInWaits(CoveDbContext db, TimeProvider clock)
{
    public const int FreeFailures = 5, FirstWaitSeconds = 30, LongestWaitSeconds = 15 * 60;

    public static string ForUsername(string username) => "u:" + Hashed(username.Trim().ToLowerInvariant());
    /// <param name="neighborhood">One address, or one network where a single machine has many.</param>
    public static string ForAddress(string neighborhood) => "a:" + Hashed(neighborhood);
    /// <summary>
    /// A key of one length that is not the name or address in the clear. It is no secret: there is no key to it, so whoever can read the table can find an
    /// address or a likely username by trying them all.
    /// </summary>
    private static string Hashed(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    /// <summary>A browser that signed in to this account before has a count of its own, so a stranger's guesses do not keep the person out.</summary>
    public static string ForBrowser(Guid browser) => "d:" + browser.ToString("N");
    /// <param name="browser">One that this account signed in from before has a count of its own here too: someone who found out the password does not keep the person out.</param>
    public static string ForSecondStep(Guid account, Guid? browser) => browser is { } known ? "3:" + known.ToString("N") : "2:" + account.ToString("N");
    /// <summary>A first code while two-step is being set up inside a session.</summary>
    public static string ForTwoStepSetup(Guid account) => "t:" + account.ToString("N");
    /// <summary>The present password, asked again inside a session.</summary>
    public static string ForPresentPassword(Guid account) => "p:" + account.ToString("N");

    /// <summary>Removes what has not been touched for a day. The worker calls it every hour, so rows go also when nobody signs in any more.</summary>
    public Task<int> ForgetOldAsync(CancellationToken ct)
    {
        var dayAgo = clock.GetUtcNow().AddDays(-1);
        return db.SignInWaits.Where(w => w.LastAt < dayAgo).ExecuteDeleteAsync(ct);
    }

    /// <summary>Counts an attempt. Null: go on and check it. Otherwise how long to wait; nothing may be checked then.</summary>
    public async Task<TimeSpan?> BeginAsync(string key, Guid? account, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await ForgetOldAsync(ct);
        var counted = await db.Database.SqlQuery<int>($"""
            INSERT INTO "SignInWaits" AS w ("Key", "AccountId", "Failures", "LastAt") VALUES ({key}, {account}, 1, {now})
            ON CONFLICT ("Key") DO UPDATE SET "Failures" = w."Failures" + 1, "AccountId" = excluded."AccountId", "LastAt" = excluded."LastAt",
                "WaitUntil" = CASE WHEN w."Failures" + 1 >= {FreeFailures}
                    THEN excluded."LastAt" + make_interval(secs => least({FirstWaitSeconds} * power(2, least(w."Failures" + 1 - {FreeFailures}, 10)), {LongestWaitSeconds})::double precision) END
            WHERE w."WaitUntil" IS NULL OR w."WaitUntil" <= excluded."LastAt"
            RETURNING w."Failures" AS "Value"
            """).ToListAsync(ct);
        if (counted.Count > 0) return null;
        var until = await db.SignInWaits.AsNoTracking().Where(w => w.Key == key).Select(w => w.WaitUntil).FirstOrDefaultAsync(ct);
        return until is { } time && time > now ? time - now : TimeSpan.FromSeconds(1);
    }

    /// <summary>
    /// Counts an attempt from one network address and says whether it is still within the limit for a minute. Counted here because a limit in the memory of each
    /// machine would give someone who guesses that many tries at every machine.
    /// </summary>
    public async Task<bool> WithinMinuteAsync(string neighborhood, int most, CancellationToken ct)
    {
        var (key, now) = (ForAddress(neighborhood), clock.GetUtcNow());
        var count = await db.Database.SqlQuery<int>($"""
            INSERT INTO "SignInWaits" AS w ("Key", "Failures", "LastAt", "WaitUntil") VALUES ({key}, 1, {now}, {now.AddMinutes(1)})
            ON CONFLICT ("Key") DO UPDATE SET "LastAt" = excluded."LastAt",
                "Failures" = CASE WHEN w."WaitUntil" > excluded."LastAt" THEN least(w."Failures", 1000000) + 1 ELSE 1 END,
                "WaitUntil" = CASE WHEN w."WaitUntil" > excluded."LastAt" THEN w."WaitUntil" ELSE excluded."WaitUntil" END
            RETURNING w."Failures" AS "Value"
            """).ToListAsync(ct);
        return count.Single() <= most;
    }

    /// <summary>The attempt was right: the count starts again.</summary>
    public Task SucceededAsync(string key, CancellationToken ct) => db.SignInWaits.Where(w => w.Key == key).ExecuteDeleteAsync(ct);

    public Task<int> ClearAsync(Guid account, CancellationToken ct) => db.SignInWaits.Where(w => w.AccountId == account).ExecuteDeleteAsync(ct);
}
