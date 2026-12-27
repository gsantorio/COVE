using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>A classified algorithm together with the cryptographic function it serves.</summary>
public sealed record FunctionClass(string Function, AlgorithmClass Algorithm);

// G2: symmetric ciphers, hashes and declared (BOM) algorithm names.
// Public-key operations, symmetric ciphers and hashes are separate functions and are never merged into one verdict.
public static partial class AlgorithmRegistry
{
    // Sources read on 2026-12-24. 3DES: SP 800-131A Rev. 2 (no new encryption after 2023), SP 800-67 withdrawn in 2024.
    // DES and IDEA: RFC 5469. RC4: RFC 7465. No encryption and export ciphers: RFC 9325. MD5: RFC 6151. MD4: RFC 6150. MD2: RFC 6149. SHA-1: SP 800-131A
    // and https://csrc.nist.gov/news/2022/nist-transitioning-away-from-sha-1-for-all-apps.
    private static readonly (Regex Name, string Family, string Standing, Weak? Weak)[] Ciphers =
    [
        (AesName(), "AES", AlgorithmStanding.NistStandard, null),
        (ChaChaName(), "ChaCha20", AlgorithmStanding.NotNist, null),
        (TripleDesName(), "3DES", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "NIST has not allowed 3DES for new encryption since the end of 2023 (SP 800-131A).")),
        (DesName(), "DES", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "DES has a 56-bit key or smaller. It can be broken by trying every key (RFC 5469).")),
        (Rc4Name(), "RC4", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "RC4 is broken and TLS forbids it (RFC 7465).")),
        (Rc2Name(), "RC2", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "TLS uses RC2 only with a 40-bit key, which TLS no longer allows (RFC 9325).")),
        (NullName(), "none", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Disallowed, "This suite does not encrypt at all (RFC 9325).")),
        (IdeaName(), "IDEA", AlgorithmStanding.NotNist, new(AlgorithmWeakness.Weak, "The IETF advises against IDEA in TLS (RFC 5469).")),
        (BlowfishName(), "Blowfish", AlgorithmStanding.NotNist, SmallBlock),
        (CastName(), "CAST5", AlgorithmStanding.NotNist, SmallBlock),
        (TwofishName(), "Twofish", AlgorithmStanding.NotNist, null),
        (SalsaName(), "Salsa20", AlgorithmStanding.NotNist, null),
        (AsconName(), "Ascon", AlgorithmStanding.NistStandard, null),
        (OtherName(), "", AlgorithmStanding.NotNist, null),
    ];

    [GeneratedRegex("^AES")] private static partial Regex AesName();
    [GeneratedRegex("^CHACHA20")] private static partial Regex ChaChaName();
    [GeneratedRegex("^(3-?DES|TDEA|TDES|TRIPLE-?DES|DES-?EDE|DES-?CBC3|DES3)")] private static partial Regex TripleDesName();
    [GeneratedRegex("^DES(40)?(?![A-Z])")] private static partial Regex DesName();
    [GeneratedRegex("^(RC4|ARC4|ARCFOUR)")] private static partial Regex Rc4Name();
    [GeneratedRegex("^RC2(?![A-Z])")] private static partial Regex Rc2Name();
    [GeneratedRegex("^NULL(?![A-Z])")] private static partial Regex NullName();
    [GeneratedRegex("^IDEA(?![A-Z])")] private static partial Regex IdeaName();
    [GeneratedRegex("^(BLOWFISH|BF-)")] private static partial Regex BlowfishName();
    [GeneratedRegex("^CAST(5|-?128)")] private static partial Regex CastName();
    [GeneratedRegex("^TWOFISH")] private static partial Regex TwofishName();
    [GeneratedRegex("^X?SALSA20")] private static partial Regex SalsaName();
    /// <summary>The cipher of NIST SP 800-232. Its hashes have names of their own.</summary>
    [GeneratedRegex("^ASCON(?!-?(?:HASH|XOF|CXOF))")] private static partial Regex AsconName();
    [GeneratedRegex("^(CAMELLIA|ARIA|SEED|SM4|KUZNYECHIK|MAGMA)")] private static partial Regex OtherName();
    [GeneratedRegex("^(AES|ARIA|CAMELLIA)-?(128|192|256)(?:-(.+))?$")] private static partial Regex SizedCipher();

    /// <summary>A symmetric cipher by its name inside a suite or on its own, or null when it is not one the registry knows.</summary>
    private static AlgorithmClass? Cipher(string rawName, string cipher)
    {
        var upper = cipher.ToUpperInvariant().Replace('_', '-');
        foreach (var (pattern, family, standing, weak) in Ciphers)
        {
            if (pattern.Match(upper) is not { Success: true } match) continue;
            var sized = SizedCipher().Match(upper);
            // OpenSSL leaves the mode out when it is CBC.
            var set = sized.Success ? $"{sized.Groups[1].Value}-{sized.Groups[2].Value}-{(sized.Groups[3].Success ? sized.Groups[3].Value : "CBC")}" : upper;
            return new AlgorithmClass(rawName, null, family.Length > 0 ? family : match.Value, set, CryptoClass.Symmetric, [set], weak is null ? "standard" : "deprecated",
                family switch { "AES" => "NIST FIPS 197 / SP 800-38D", "Ascon" => "NIST SP 800-232", "Blowfish" or "CAST5" or "Twofish" or "Salsa20" => "", _ => SuiteSource })
            { Standing = standing, Weakness = weak?.Level, WeaknessReason = weak?.Reason };
        }
        return null;
    }

    [GeneratedRegex("^(SHA-?3(?!\\d)|SHAKE|CSHAKE|KECCAK)")] private static partial Regex Sha3Name();
    [GeneratedRegex("^SHA(-?1(?!\\d)|-?160)?$|^SHA-?1(?!\\d)")] private static partial Regex Sha1Name();
    [GeneratedRegex("^SHA-?(2(?!\\d)|2-|224|256|384|512)")] private static partial Regex Sha2Name();
    [GeneratedRegex("^MD5(?!\\d)")] private static partial Regex Md5Name();
    [GeneratedRegex("^MD-?4(?!\\d)")] private static partial Regex Md4Name();
    [GeneratedRegex("^MD-?2(?!\\d)")] private static partial Regex Md2Name();

    /// <summary>Hashes that resist a collision with 112 bits. NIST IR 8547, section 4.1.3, ends that strength in 2030.</summary>
    [GeneratedRegex("^SHA-?224(?!\\d)|^SHA-?2-224|^SHA-?512[-/T]?224|^SHA-?3-?224")] private static partial Regex ShortHashName();

    /// <summary>A hash by its name. One that is not SHA or MD is its own family.</summary>
    private static AlgorithmClass HashOf(string rawName, string hash)
    {
        var upper = hash.ToUpperInvariant().Replace('_', '-');
        var (family, standing, weak) =
            // SHA-384 and SHA384 are SHA-2. Only SHA3-…, SHA-3-… and SHAKE are SHA-3.
            Sha3Name().IsMatch(upper) ? ("SHA-3", AlgorithmStanding.NistStandard, null) :
            Sha1Name().IsMatch(upper) ? ("SHA-1", AlgorithmStanding.NistStandard, new Weak(AlgorithmWeakness.Weak, "SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030.")) :
            Md5Name().IsMatch(upper) ? ("MD5", AlgorithmStanding.NotNist, new Weak(AlgorithmWeakness.Weak, "MD5 is broken: two files can be made with the same MD5 value (RFC 6151).")) :
            Md4Name().IsMatch(upper) ? ("MD4", AlgorithmStanding.NotNist, new Weak(AlgorithmWeakness.Weak, "MD4 is broken: two files can be made with the same MD4 value (RFC 6150).")) :
            Md2Name().IsMatch(upper) ? ("MD2", AlgorithmStanding.NotNist, new Weak(AlgorithmWeakness.Weak, "Attacks on MD2 are known, and the IETF retired it in 2011 (RFC 6149).")) :
            Sha2Name().IsMatch(upper) ? ("SHA-2", AlgorithmStanding.NistStandard, null) :
            (hash, AlgorithmStanding.NotNist, (Weak?)null);
        int? until = weak is null && ShortHashName().IsMatch(upper) ? 2030 : null;
        return new AlgorithmClass(rawName, null, family, hash, CryptoClass.HashFunction, [hash], weak is not null ? "deprecated" : until is { } year ? $"allowed until {year}" : "standard",
            standing == AlgorithmStanding.NistStandard ? "NIST FIPS 180-4 / FIPS 202" : "")
        { Standing = standing, Weakness = weak?.Level, WeaknessReason = weak?.Reason, AllowedUntil = until };
    }

    /// <summary>
    /// Classifies a declared algorithm name (for example from a CBOM) into its function and class.
    /// <paramref name="primitive"/> is the CycloneDX primitive when the document supplies one.
    /// </summary>
    public static FunctionClass ClassifyDeclared(string? rawName, string? primitive = null)
    {
        var name = rawName?.Trim() ?? "";
        if (name.Length == 0) return new(CryptoFunction.KeyEstablishment, Unknown("", "No algorithm name was declared."));
        var upper = name.ToUpperInvariant().Replace("_", "-");
        var p = primitive?.Trim().ToLowerInvariant();

        if (Cipher(name, name) is { } cipher)
            return new(CryptoFunction.DataProtection, cipher with { ParameterSet = name, Components = [name] });
        if (Keyed(name) is { } keyed) return new(CryptoFunction.Hash, keyed);
        if (p is "ae" or "block-cipher" or "stream-cipher")
            return new(CryptoFunction.DataProtection, new AlgorithmClass(name, null, "symmetric", name, CryptoClass.Symmetric, [name], "unknown", ""));
        // A protocol version (TLSv1.3) is not an algorithm. Saying it is "not in the registry" would send someone looking for a gap that is not there.
        if (upper.StartsWith("TLS", StringComparison.Ordinal) && !upper.StartsWith("TLS-", StringComparison.Ordinal) || upper.StartsWith("SSLV", StringComparison.Ordinal) || upper.StartsWith("DTLS", StringComparison.Ordinal) || ProtocolVersion(name) is not null)
            return new(CryptoFunction.KeyEstablishment, ClassifyProtocol(name));
        if (p is "hash" || upper.StartsWith("SHA", StringComparison.Ordinal) || Sha3Name().IsMatch(upper) || Md5Name().IsMatch(upper) || Md4Name().IsMatch(upper) || Md2Name().IsMatch(upper) || OtherHashName().IsMatch(upper))
            // sha256WithRSAEncryption and SHA256-RSA are signatures that use a hash, not hashes.
            return ClassifySignature(name) is { Classification: not CryptoClass.Unknown } signed ? new(CryptoFunction.HandshakeAuthentication, signed) : new(CryptoFunction.Hash, HashOf(name, name));

        var group = ClassifyGroup(name);
        if (group.Classification != CryptoClass.Unknown) return new(CryptoFunction.KeyEstablishment, group);
        var signature = ClassifySignature(name);
        if (signature.Classification != CryptoClass.Unknown)
        {
            // RSA and ECC names are ambiguous between signing and key transport; the declared primitive decides.
            var function = p is "kem" or "key-agree" or "pke" ? CryptoFunction.KeyEstablishment : CryptoFunction.HandshakeAuthentication;
            return new(function, signature);
        }
        if (upper.StartsWith("ECDH", StringComparison.Ordinal) || upper.StartsWith("DH", StringComparison.Ordinal) || upper.StartsWith("FFDH", StringComparison.Ordinal))
            return new(CryptoFunction.KeyEstablishment, new AlgorithmClass(name, null, upper.StartsWith("ECDH", StringComparison.Ordinal) ? "ECDH" : "DH", name, CryptoClass.Classical, [name], "standard", "NIST SP 800-56A") { Standing = AlgorithmStanding.NistStandard });
        var fn = p switch
        {
            "signature" => CryptoFunction.HandshakeAuthentication,
            _ => CryptoFunction.KeyEstablishment,
        };
        return new(fn, Unknown(name, "Algorithm identifier is not in registry version " + Version + "; queued for review."));
    }

    private static AlgorithmClass Unknown(string name, string reason) =>
        new(name, null, "unknown", null, CryptoClass.Unknown, [], "unknown", "", reason);
}
