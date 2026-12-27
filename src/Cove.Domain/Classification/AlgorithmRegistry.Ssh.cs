using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

// What an SSH server offers besides its key exchange methods: how it proves who it is, its ciphers and its MACs.
// Read on 2026-12-27:
//   Names      https://www.iana.org/assignments/ssh-parameters/ssh-parameters-17.csv (ciphers), -18.csv (MACs), -19.csv (host keys)
//   Weak today https://www.openssh.org/releasenotes.html: 6.7 switched CBC and arcfour off in the server as unsafe, 7.2 switched
//              MD5 and truncated MACs off, 7.6 removed arcfour, blowfish, CAST and hmac-ripemd160, 8.8 switched ssh-rsa (SHA-1) off,
//              10.0 removed DSA. hmac-sha1 and umac-64 are still in the default list (https://man.openbsd.org/sshd_config.5), so they are not marked.
public static partial class AlgorithmRegistry
{
    /// <summary>Marks an <see cref="Normalized.InventoryItem"/> as a name from an SSH list, where some names mean something else than in TLS.</summary>
    public const string Ssh = "SSH";
    private const string IanaSshAlgorithms = "IANA SSH Protocol Parameters";

    private static readonly Weak SshRsaSha1 = new(AlgorithmWeakness.Weak, "As a host key method, ssh-rsa signs with SHA-1. OpenSSH switched it off by default in version 8.8. Use rsa-sha2-256 or rsa-sha2-512, which work with the same key.");
    private static readonly Weak SshRc4 = new(AlgorithmWeakness.Disallowed, "RC4 (arcfour) is broken, and SSH no longer allows it (RFC 8758).");
    private static readonly Weak SshCbc = new(AlgorithmWeakness.Weak, "CBC mode is unsafe in SSH. OpenSSH servers switched it off by default in version 6.7.");
    private static readonly Weak SshRemoved = new(AlgorithmWeakness.Weak, "OpenSSH removed it in version 7.6.");
    private static readonly Weak SshNone = new(AlgorithmWeakness.Disallowed, "It gives no protection at all.");
    private static readonly Weak SshOldMac = new(AlgorithmWeakness.Weak, "MACs that use MD5 or are cut to 96 bits are off by default since OpenSSH 7.2.");

    [GeneratedRegex("^(aead_|aes(128|192|256)-|chacha20|3des-|des-|arcfour|blowfish-|cast128-|idea-|twofish(128|192|256)?-|serpent(128|192|256)-|camellia(128|192|256)-|seed-|rijndael-)", RegexOptions.IgnoreCase)]
    private static partial Regex SshCipherName();
    [GeneratedRegex("^(hmac-(md5|sha1|sha2-256|sha2-512|ripemd160)(-96)?|umac-(64|128))(-etm)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SshMacName();

    /// <summary>
    /// Classifies a name from one of the lists an SSH server offers. <paramref name="function"/> says which list it is from. In the
    /// host key list <c>ssh-rsa</c> is a signature method with SHA-1; as the name of a stored key it says nothing about SHA-1, so
    /// <see cref="ClassifySignature"/> does not mark it.
    /// </summary>
    public static AlgorithmClass ClassifySsh(string function, string rawName)
    {
        // SSH software puts its own name behind an @ while a method is not registered.
        var name = rawName.Trim().Split('@')[0];
        return function switch
        {
            CryptoFunction.HandshakeAuthentication => Marked(ClassifySignature(name), name.ToLowerInvariant() is "ssh-rsa" or "ssh-rsa-cert-v01" or "x509v3-ssh-rsa" ? SshRsaSha1 : null) with { RawName = rawName },
            CryptoFunction.DataProtection => SshCipher(rawName, name),
            CryptoFunction.Hash => SshMac(rawName, name),
            _ => ClassifyGroup(rawName),
        };
    }

    private static AlgorithmClass Marked(AlgorithmClass algorithm, Weak? weak) =>
        weak is null || algorithm.Weakness is not null ? algorithm : algorithm with { Weakness = weak.Level, WeaknessReason = weak.Reason, Standardization = "deprecated" };

    private static AlgorithmClass SshCipher(string rawName, string name)
    {
        if (name.Equals("none", StringComparison.OrdinalIgnoreCase)) return Symmetric("none", "none", SshNone);
        if (!SshCipherName().IsMatch(name)) return Unknown(rawName, "Cipher is not in registry version " + Version + "; queued for review.");
        if (name.StartsWith("arcfour", StringComparison.OrdinalIgnoreCase)) return Symmetric("RC4", "RC4", SshRc4);
        var plain = name.StartsWith("AEAD_", StringComparison.OrdinalIgnoreCase) ? name[5..] : name.StartsWith("rijndael-", StringComparison.OrdinalIgnoreCase) ? "aes256-cbc" : name;
        var set = plain.ToUpperInvariant();
        var known = Cipher(rawName, plain) is { } cipher ? cipher with { SourceReference = IanaSshAlgorithms }
            : Symmetric(set.Split('-')[0], set, set.StartsWith("BLOWFISH", StringComparison.Ordinal) || set.StartsWith("CAST128", StringComparison.Ordinal) ? SshRemoved : null);
        return set.EndsWith("-CBC", StringComparison.Ordinal) ? Marked(known, SshCbc) : known;

        AlgorithmClass Symmetric(string family, string parameters, Weak? weak) => Marked(new AlgorithmClass(rawName, null, family, parameters, CryptoClass.Symmetric, [parameters], "registered", IanaSshAlgorithms) { Standing = AlgorithmStanding.NotNist }, weak);
    }

    private static AlgorithmClass SshMac(string rawName, string name)
    {
        if (name.StartsWith("AEAD_", StringComparison.OrdinalIgnoreCase)) return SshCipher(rawName, name);
        var none = name.Equals("none", StringComparison.OrdinalIgnoreCase);
        if (!none && !SshMacName().IsMatch(name)) return Unknown(rawName, "MAC is not in registry version " + Version + "; queued for review.");
        var bare = name.ToLowerInvariant();
        var weak = none ? SshNone
            : bare.StartsWith("hmac-md5", StringComparison.Ordinal) || bare.StartsWith("hmac-sha1-96", StringComparison.Ordinal) ? SshOldMac
            : bare.StartsWith("hmac-ripemd160", StringComparison.Ordinal) ? SshRemoved : null;
        var nist = bare.StartsWith("hmac-sha", StringComparison.Ordinal);
        return Marked(new AlgorithmClass(rawName, null, none ? "none" : nist || bare.StartsWith("hmac", StringComparison.Ordinal) ? "HMAC" : "UMAC", bare, CryptoClass.HashFunction, [bare], "registered", IanaSshAlgorithms)
        { Standing = nist ? AlgorithmStanding.NistStandard : AlgorithmStanding.NotNist }, weak);
    }
}
