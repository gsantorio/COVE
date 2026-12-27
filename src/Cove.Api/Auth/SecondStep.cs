using Cove.Data;
using Cove.Data.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>
/// Checks what someone gives as the second step. Each code works once: using it is one conditional statement in the database, so two requests with the same
/// code at the same moment cannot both pass, on whichever replica they arrive.
/// </summary>
public sealed class SecondStep(CoveDbContext db, IDataProtectionProvider protection, TimeProvider clock, ILogger<SecondStep> log)
{
    public async Task<bool> UseCodeAsync(Guid account, string? code, CancellationToken ct)
    {
        var row = await db.AccountSecrets.AsNoTracking().Where(s => s.AccountId == account).Select(s => new { s.TwoStepSecret, s.TwoStepLastStep }).FirstOrDefaultAsync(ct);
        if (row?.TwoStepSecret is null || Matched(account, row.TwoStepSecret, code, row.TwoStepLastStep) is not { } step) return false;
        return await db.AccountSecrets.Where(s => s.AccountId == account && s.TwoStepSecret == row.TwoStepSecret && s.TwoStepLastStep < step).ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoStepLastStep, step), ct) == 1;
    }

    /// <summary>The step of a code made from this stored secret, or null when it is not one of now or is not after the last one used.</summary>
    public long? Matched(Guid account, string stored, string? code, long after)
    {
        var digits = new string([.. (code ?? "").Where(c => !char.IsWhiteSpace(c))]);
        if (digits.Length != 6 || !digits.All(char.IsAsciiDigit)) return null;
        try { return Totp.Match(AccountRules.Unprotect(protection, account, stored), digits, clock.GetUtcNow(), after); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // A database that was moved without its key ring. No code can be right any more; a recovery code can, because only its hash is stored.
            log.LogError("The two-step secret of the account {Account} cannot be decrypted with this server's key ring. A recovery code still works. Reset two-step for this account.", account);
            return null;
        }
    }

    public async Task<bool> UseRecoveryCodeAsync(Guid account, string code, CancellationToken ct)
    {
        var hash = SecretCode.Hash(code);
        var stored = await db.AccountSecrets.AsNoTracking().Where(s => s.AccountId == account && s.TwoStepSecret != null).Select(s => s.RecoveryCodes).FirstOrDefaultAsync(ct);
        var left = (stored ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!left.Remove(hash)) return false;
        var rest = string.Join(' ', left);
        return await db.AccountSecrets.Where(s => s.AccountId == account && s.RecoveryCodes == stored).ExecuteUpdateAsync(s => s.SetProperty(x => x.RecoveryCodes, rest), ct) == 1;
    }
}
