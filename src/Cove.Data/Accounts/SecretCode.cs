using System.Security.Cryptography;
using System.Text;

namespace Cove.Data.Accounts;

/// <summary>
/// Codes that COVE makes and shows once: the setup code, recovery codes and temporary passwords. 16 characters of an alphabet without
/// look-alikes, 80 bits: too many to try even against the stored hash, so a plain SHA-256 is enough for those that are stored that way.
/// </summary>
public static class SecretCode
{
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz023456789"; // 32 characters

    public static string New()
    {
        var text = new string([.. RandomNumberGenerator.GetBytes(16).Select(b => Alphabet[b & 31])]);
        return $"{text[..4]}-{text[4..8]}-{text[8..12]}-{text[12..]}";
    }

    /// <summary>Letter case, spaces and hyphens do not matter, so a code can be typed from paper.</summary>
    public static string Hash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(new string([.. code.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]))));
}
