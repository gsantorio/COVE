using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Data;
using Cove.Data.Accounts;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Cove.Api.Auth;

/// <param name="Theme">system, dark or light.</param>
/// <param name="Time">utc or local: what clock times are shown in.</param>
/// <param name="StartSite">Code of the site to open first. Null: the first one.</param>
/// <param name="StartPage">Path of the page to open first. Null: Home.</param>
public sealed record PreferencesDto(string Theme, bool SolidPanels, string Time, string? StartSite, string? StartPage, bool AiPill)
{
    public static readonly PreferencesDto Default = new("dark", false, "utc", null, null, true);
    public static PreferencesDto Of(Account account) => account.PreferencesJson is null ? Default : JsonSerializer.Deserialize<PreferencesDto>(account.PreferencesJson) ?? Default;
}

/// <summary>What may be written into an account, and how its two-step secret is kept.</summary>
public static partial class AccountRules
{
    public static readonly TimeSpan TemporaryPassword = TimeSpan.FromDays(7);
    public const string UsernameWords = "Use 2 to 64 letters, digits, dots, hyphens, underscores or @. Start with a letter or a digit.";
    public const string NameWords = "Give a name of 1 to 200 characters.";
    public const string EmailWords = "That does not look like an e-mail address.";

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._@-]{1,63}\z")]
    private static partial Regex Username();
    [GeneratedRegex(@"\A[^@\s\p{C}]+@[^@\s\p{C}]+\z")]
    private static partial Regex Email();
    [GeneratedRegex(@"\A/[a-z0-9/-]*\z")]
    private static partial Regex Page();
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,62}\z")]
    private static partial Regex Site();

    public static bool IsUsername(string? text) => text is not null && Username().IsMatch(text);
    public static bool IsSiteCode(string? text) => text is not null && Site().IsMatch(text);

    /// <summary>The name without spaces around it, or null when it cannot be one.</summary>
    public static string? Name(string? text, int most = 200) => text?.Trim() is { Length: > 0 } name && name.Length <= most && !name.Any(char.IsControl) ? name : null;

    /// <summary>True when the text is an address or empty; an empty one means none.</summary>
    public static bool TryEmail(string? text, out string? email)
    {
        email = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return email is null || (email.Length <= 254 && Email().IsMatch(email));
    }

    public static bool AreValid(PreferencesDto? p) => p is { Theme: "system" or "dark" or "light", Time: "utc" or "local" }
        && (p.StartSite is null || IsSiteCode(p.StartSite)) && (p.StartPage is null || (p.StartPage.Length <= 100 && Page().IsMatch(p.StartPage) && !p.StartPage.StartsWith("//", StringComparison.Ordinal)));

    /// <summary>For a change that touches the account's secret alone: saving it fails too when the account changed since it was read.</summary>
    public static void Guard(CoveDbContext db, Account account) => db.Entry(account).Property(a => a.SessionStamp).IsModified = true;

    /// <summary>For one account only: the encrypted secret of one is worth nothing in the row of another.</summary>
    private static IDataProtector Protector(IDataProtectionProvider protection, Guid account) => protection.CreateProtector("cove.account.twostep.v1", account.ToString());
    public static string Protect(IDataProtectionProvider protection, Guid account, byte[] secret) => Protector(protection, account).Protect(Convert.ToBase64String(secret));
    public static byte[] Unprotect(IDataProtectionProvider protection, Guid account, string stored) => Convert.FromBase64String(Protector(protection, account).Unprotect(stored));

    /// <summary>Ten new recovery codes to show once, and what is stored of them.</summary>
    public static (IReadOnlyList<string> Shown, string Stored) RecoveryCodes()
    {
        var codes = Enumerable.Range(0, 10).Select(_ => SecretCode.New()).ToList();
        return (codes, string.Join(' ', codes.Select(SecretCode.Hash)));
    }
    public static int CodesLeft(string stored) => stored.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}
