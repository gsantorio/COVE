using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>A symmetric cipher and how hard it is to break. Zero bits means a known attack makes the key size meaningless.</summary>
public sealed record CipherStrength(string Name, int Bits);

// What a policy rule needs to compare: TLS versions in order, the strength of a cipher, and certificate algorithms by family,
// key size and hash. Every answer can be "not known" (null). A policy never turns that into a pass or a failure.
public static partial class AlgorithmRegistry
{
    /// <summary>Oldest first. DTLS uses the name of the TLS version it follows.</summary>
    public static readonly IReadOnlyList<string> TlsVersions = ["SSL 2.0", "SSL 3.0", "TLS 1.0", "TLS 1.1", "TLS 1.2", "TLS 1.3"];

    [GeneratedRegex(@"^(D?TLS|SSL)?[ _-]?V?(\d)(?:\.?(\d))?$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionText();

    /// <summary>True for TLS, SSL and DTLS, and when the source named no protocol. SSH and other protocols count their versions differently.</summary>
    public static bool IsTls(string? protocol) =>
        string.IsNullOrWhiteSpace(protocol) || protocol.StartsWith("TLS", StringComparison.OrdinalIgnoreCase) || protocol.StartsWith("SSL", StringComparison.OrdinalIgnoreCase) || protocol.StartsWith("DTLS", StringComparison.OrdinalIgnoreCase);

    /// <summary>The TLS version by one name, from "1.3", "TLSv13", "TLS 1.3" or "0x0304". Null when it is not stated or not TLS.</summary>
    public static string? TlsVersion(string? protocol, string? version)
    {
        if (!IsTls(protocol)) return null;
        // A bare number counts only when something says that this is TLS.
        return Read(version, bare: !string.IsNullOrWhiteSpace(protocol)) ?? Read(protocol, bare: false);

        static string? Read(string? text, bool bare)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (IsHex(text))
                return TryParseId(text, out var wire) ? wire switch { 0x0002 => "SSL 2.0", 0x0300 => "SSL 3.0", 0x0301 => "TLS 1.0", 0x0302 or 0xFEFF => "TLS 1.1", 0x0303 or 0xFEFD => "TLS 1.2", 0x0304 or 0xFEFC => "TLS 1.3", _ => null } : null;
            var match = VersionText().Match(text);
            if (!match.Success || (!match.Groups[1].Success && !bare)) return null;
            var ssl = match.Groups[1].Value.StartsWith("SSL", StringComparison.OrdinalIgnoreCase);
            var minor = match.Groups[3].Success ? match.Groups[3].Value : "0";
            // The number on the wire of SSL 3.0 is 3.0. A sensor may pass it on under the protocol name TLS.
            var name = (ssl || match.Groups[2].Value is "2" or "3" ? "SSL " : "TLS ") + match.Groups[2].Value + "." + minor;
            return TlsVersions.Contains(name) ? name : null;
        }
    }

    /// <summary>
    /// The cipher of a TLS suite, or a cipher named on its own as SSH does, with its strength. Null when it is not known.
    /// 3DES has 112 bits (NIST SP 800-57 Part 1). RC4 (RFC 7465) and "no encryption" protect nothing, whatever the key size.
    /// </summary>
    public static CipherStrength? StrengthOf(string? cipherOrSuite)
    {
        // SSH software puts its own name behind an @: aes256-gcm@openssh.com.
        var name = cipherOrSuite?.Trim().Split('@')[0];
        if (string.IsNullOrEmpty(name)) return null;
        var part = ClassifyCipherSuite(name)[0].Algorithm;
        if (part.Classification != CryptoClass.Symmetric) part = Cipher(name, name.StartsWith("AEAD_", StringComparison.OrdinalIgnoreCase) ? name[5..] : name);
        if (part?.ParameterSet is not { } set) return null;
        var sized = SizedCipher().Match(set);
        int? bits = sized.Success ? int.Parse(sized.Groups[2].Value, CultureInfo.InvariantCulture) : part.Family switch
        {
            "ChaCha20" or "KUZNYECHIK" or "MAGMA" => 256,
            "SEED" or "SM4" or "IDEA" => 128,
            "3DES" => 112,
            "DES" => set.Contains("40", StringComparison.Ordinal) || name.Contains("EXP", StringComparison.OrdinalIgnoreCase) ? 40 : 56,
            "RC2" => 40,
            "RC4" or "none" => 0,
            _ => null,
        };
        return bits is { } strength ? new CipherStrength(part.Family == "none" ? "no encryption" : set, strength) : null;
    }

    [GeneratedRegex("^(AES|ARIA|CAMELLIA)[-_]?(128|192|256)(?:[-_](.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex AcceptedCipher();

    /// <summary>Whether a rule may name this cipher: AES-256, AES-256-GCM, or a family with one key size, such as ChaCha20.</summary>
    public static bool IsCipherName(string name) => AcceptedCipher().IsMatch(name.Trim()) || StrengthOf(name) is not null;

    /// <summary>"AES-256" accepts every mode with that key size; "AES-256-GCM" only that mode.</summary>
    public static bool AcceptsCipher(string accepted, CipherStrength used)
    {
        if (AcceptedCipher().Match(accepted.Trim()) is not { Success: true } wanted) return StrengthOf(accepted) is { } other && other.Name.Split('-')[0] == used.Name.Split('-')[0];
        var actual = AcceptedCipher().Match(used.Name);
        return actual.Success && Same(1) && Same(2) && (!wanted.Groups[3].Success || Same(3));
        bool Same(int group) => string.Equals(wanted.Groups[group].Value.Replace('_', '-'), actual.Groups[group].Value.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"RSA[-_ ]?(\d{4,5})(?!\d)|(?:P-?|SECP|PRIME|BRAINPOOLP|ECC?[-_ ]?|ECDSA[-_ ]?)(\d{3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex KeySize();
    [GeneratedRegex(@"SHA[-_]?(?:2[-_])?(1|224|256|384|512)(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex SignedHash();

    /// <summary>
    /// Whether a certificate's key or signature is one a rule accepts. A rule may name an exact algorithm (ML-DSA-87), a family
    /// (RSA, ECDSA, ML-DSA), a smallest key size (RSA-3072, ECDSA-P384) or a signature with its hash (sha384WithRSAEncryption).
    /// Null when the certificate does not say enough to decide. A key or signature that is not allowed today for any new use is
    /// never accepted by a family name.
    /// </summary>
    public static bool? AcceptsCertificateAlgorithm(string accepted, string? actual, int? keyBits = null)
    {
        if (string.IsNullOrWhiteSpace(actual)) return null;
        var (want, have) = (ClassifySignature(accepted), ClassifySignature(actual, keyBits));
        var spelled = string.Equals(accepted.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);
        if (have.Classification == CryptoClass.Unknown) return spelled ? true : null;
        if (have.Weakness == AlgorithmWeakness.Disallowed && want.Weakness != AlgorithmWeakness.Disallowed) return false;
        if (spelled || (want.Identity is not null && want.Identity == have.Identity)) return true;
        if (Family(want) != Family(have)) return false;
        if (have.Classification != CryptoClass.Classical || Family(have) == "EdDSA")
            return want.Identity is null ? true : have.Identity is null ? null : false;
        if (Match(SignedHash(), accepted) is { } hash)
        {
            if (Match(SignedHash(), actual) is not { } signed) return null;
            if (signed != hash) return false;
        }
        if (Match(KeySize(), accepted) is not { } smallest) return true;
        return (keyBits ?? Match(KeySize(), actual)) is { } size ? size >= smallest : null;

        // A certificate names an elliptic-curve key "EC", "ecPublicKey" or by its curve, and the signature it makes "ECDSA".
        static string Family(AlgorithmClass c) => c.Family is "EC" or "ECDSA" or "ECDH" ? "EC" : c.Family;
        static int? Match(Regex pattern, string text) =>
            pattern.Match(text) is { Success: true } m ? int.Parse(m.Groups.Values.Skip(1).First(g => g.Success).Value, CultureInfo.InvariantCulture) : null;
    }
}
