using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Cove.Data.Accounts;

/// <summary>The codes of an authenticator app: RFC 6238 with SHA-1, 6 digits and steps of 30 seconds, which is what every such app can do.</summary>
public static class Totp
{
    private const int Seconds = 30;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>160 bits, as RFC 4226 recommends.</summary>
    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static long Step(DateTimeOffset at) => at.ToUnixTimeSeconds() / Seconds;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8], mac = stackalloc byte[20];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
#pragma warning disable CA5350 // SHA-1 is what the apps use. HMAC does not rest on the property of SHA-1 that is broken.
        HMACSHA1.HashData(secret, counter, mac);
#pragma warning restore CA5350
        var offset = mac[^1] & 0xf;
        return ((BinaryPrimitives.ReadInt32BigEndian(mac[offset..]) & 0x7fffffff) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>The step whose code this is: the present one, or one before or after it for a clock that is a little off. Null: not a code of now.</summary>
    /// <param name="after">The step of the last code that was used. It and everything before it are refused.</param>
    public static long? Match(byte[] secret, string code, DateTimeOffset now, long after)
    {
        var given = System.Text.Encoding.UTF8.GetBytes(code);
        long? match = null;
        for (var step = Step(now) - 1; step <= Step(now) + 1; step++)
            if (CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(Code(secret, step)), given) && step > after) match ??= step;
        return match;
    }

    public static string Base32(ReadOnlySpan<byte> bytes)
    {
        var text = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            for (bits += 8; bits >= 5; bits -= 5) text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    /// <summary>What an authenticator app reads from the QR code.</summary>
    public static string Uri(byte[] secret, string account) =>
        $"otpauth://totp/COVE:{System.Uri.EscapeDataString(account)}?secret={Base32(secret)}&issuer=COVE&algorithm=SHA1&digits=6&period={Seconds}";
}
