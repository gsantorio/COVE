using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cove.Data.Accounts;

/// <summary>
/// Hashes passwords with PBKDF2-HMAC-SHA512 from .NET itself. The stored text names its method and its cost
/// (<c>v1.210000.salt.hash</c>), so the cost can rise later: an old hash still works and is replaced at the next sign-in.
/// </summary>
public static class Passwords
{
    public const int MinimumLength = 12, MaximumLength = 256;
    private const int Iterations = 210_000, SaltBytes = 16, HashBytes = 64;

    /// <summary>Checked when there is no account or no password to check against, so that the answer takes as long as for a wrong password.</summary>
    private static readonly string Nobody = Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return string.Create(CultureInfo.InvariantCulture, $"v1.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Derive(password, salt, Iterations, HashBytes))}");
    }

    /// <param name="stored">Null when there is nothing to check against: the work is done all the same, and the answer is no.</param>
    public static bool Verify(string? stored, string password)
    {
        var parts = (stored ?? Nobody).Split('.');
        if (parts is not ["v1", var cost, var salt, var hash]) return false;
        var expected = Convert.FromBase64String(hash);
        var given = Derive(password.Length > MaximumLength ? "" : password, Convert.FromBase64String(salt), int.Parse(cost, CultureInfo.InvariantCulture), expected.Length);
        return CryptographicOperations.FixedTimeEquals(given, expected) && stored is not null && password.Length <= MaximumLength;
    }

    /// <summary>True when the stored text was made at a lower cost than today's.</summary>
    public static bool IsOutdated(string stored) => !stored.StartsWith($"v1.{Iterations}.", StringComparison.Ordinal);

    // The same characters can be typed as different code points; NFKC makes them one (RFC 8265 asks for a fixed form).
    private static byte[] Derive(string password, byte[] salt, int iterations, int length) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Normal(password)), salt, iterations, HashAlgorithmName.SHA512, length);

    private static string Normal(string password)
    {
        try { return password.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return password; } // half of a character pair: taken as it is
    }

    /// <summary>Why a new password is refused, in words for the person. Null: it is fine.</summary>
    public static string? Problem(string? password, string? username)
    {
        if (password is null || password.Length < MinimumLength) return $"Use at least {MinimumLength} characters.";
        if (password.Length > MaximumLength) return $"Use at most {MaximumLength} characters.";
        if (username is { Length: > 0 } && password.Replace(username, "", StringComparison.OrdinalIgnoreCase).Length < 4) return "The password must not be the username.";
        var plain = password.ToLowerInvariant();
        if (plain.Distinct().Count() < 4 || Common.Contains(plain) || Common.Contains(plain.TrimEnd('!', '.', '?', '1'))) return "That password is one of the most common ones. Choose another.";
        return null;
    }

    /// <summary>The most common passwords that are long enough to pass the length rule.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "123456789012", "1234567890123", "12345678901234", "123456789012345", "1234567890123456", "0123456789012", "123456123456", "123123123123", "123412341234", "987654321098", "098765432109", "1234567891011", "12345678910", "123456789101112", "121212121212",
        "password1234", "password12345", "password123456", "passwordpassword", "password2024", "password2025", "password2026", "password1234!", "mypassword123", "mypassword1234", "newpassword123", "p@ssw0rd1234", "p@ssword1234", "passw0rd1234", "p@$$w0rd1234", "password@123", "password@1234", "thisismypassword", "changeme1234", "changemenow123",
        "qwertyuiop12", "qwertyuiop123", "qwertyuiop1234", "qwertyuiop[]", "qwertyuiopasdfghjkl", "qwertyuiopasdfghjklzxcvbnm", "qwerty123456", "qwerty1234567", "qwerty12345678", "qwerty123456789", "qwertyqwerty", "qwertyuiopas", "asdfghjkl123", "asdfghjkl1234", "asdfghjkl;'", "asdfasdfasdf", "asdfghjklzxcvbnm", "zxcvbnm123456", "1q2w3e4r5t6y", "1q2w3e4r5t6y7u", "1q2w3e4r5t6y7u8i", "1qaz2wsx3edc", "1qaz2wsx3edc4rfv", "qazwsxedcrfv", "q1w2e3r4t5y6", "zaq12wsxcde3", "1qazxsw23edc", "qwer1234qwer",
        "abcdefghijkl", "abcdefghijklm", "abcdefghijklmnop", "abcdefghijklmnopqrstuvwxyz", "abcd12345678", "abc123456789", "abcdef123456", "abcabcabcabc", "a1b2c3d4e5f6", "aaa111aaa111", "1234abcd1234", "123456abcdef",
        "administrator", "administrator1", "administrator123", "admin1234567", "admin12345678", "admin123456789", "adminadminadmin", "adminadmin123", "rootrootroot", "root12345678", "welcome12345", "welcome123456", "welcome1234!", "letmein12345", "letmein123456", "letmeinletmein", "letmeinplease", "iloveyou1234", "iloveyou12345", "iloveyouforever", "iloveyoubaby", "trustno1trustno1",
        "summer2025!!", "winter2025!!", "spring2026!!", "monkeymonkey", "dragondragon", "sunshine1234", "princess1234", "football1234", "baseball1234", "superman1234", "startrek1234", "starwars1234", "liverpool123", "chelsea12345", "michael12345", "jordan232323", "computer1234", "internet1234", "samsung12345", "whatever1234", "correcthorsebatterystaple", "correct horse battery staple", "covecovecove", "cove12345678", "quantumsafe1", "quantumsafe123",
    };
}
