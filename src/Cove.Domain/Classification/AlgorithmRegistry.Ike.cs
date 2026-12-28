using System.Globalization;
using System.Text.RegularExpressions;
using Cove.Domain.Vocabulary;

namespace Cove.Domain.Classification;

/// <summary>Whether a tunnel's key exchange, or the way its ends prove who they are, stands up to a quantum computer.</summary>
/// <param name="State">One of the constants of <see cref="IkeState"/>.</param>
/// <param name="Reason">One sentence, where the state alone does not explain itself.</param>
/// <param name="Weak">What is a problem today, before any quantum computer.</param>
public sealed record IkeVerdict(string State, string? Reason, IReadOnlyList<string> Weak);

public static class IkeState
{
    public const string QuantumSafe = Protection.QuantumSafe;
    public const string NotQuantumSafe = Protection.NotQuantumSafe;
    /// <summary>Authentication only: a shared key. A quantum computer does not break one that is long and random, and nobody can see from outside whether it is.</summary>
    public const string SharedKey = "sharedKey";
    public const string Unknown = "unknown";
}

/// <summary>How the two ends of a tunnel prove who they are, in the words the template takes.</summary>
public static class IkeAuthentication
{
    public const string PresharedKey = "presharedKey";
    /// <summary>A certificate or a bare public key whose algorithm nobody stated.</summary>
    public const string PublicKey = "publicKey";
    public const string Eap = "eap";
    public const string Other = "other";
    public static readonly IReadOnlyList<string> All = [PresharedKey, "rsa", "ecdsa", "eddsa", "mlDsa", "slhDsa", PublicKey, Eap, Other];
}

// VPN tunnels (IKE). The key exchange, a post-quantum preshared key and authentication are three facts, and none stands in for another.
public static partial class AlgorithmRegistry
{
    // "19", "group 19", "DH19", "DH Group 14". ClassifyGroup leaves a bare number alone, because there it could be a TLS number.
    [GeneratedRegex(@"^(?:(?:ike|dh|diffie-?hellman)[ _-]?)?(?:group|grp)?[ _-]?(\d{1,2})$", RegexOptions.IgnoreCase)]
    private static partial Regex IkeNumber();

    /// <summary>Where a reason of the registry points at the group it is about.</summary>
    [GeneratedRegex("^This (?:Diffie-Hellman group|curve|key exchange)|this group")]
    private static partial Regex ThisGroup();

    private static string IkeName(string name) => IkeNumber().Match(name.Trim()) is { Success: true } match ? "group" + int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : name.Trim();

    /// <summary>
    /// The key exchange of a tunnel. <paramref name="groups"/> are the choices for the first exchange: any one of them may be used, so all of
    /// them have to be quantum-safe. <paramref name="additional"/> are the exchanges made on top (RFC 9370): all of them go into the key, so one
    /// is enough. A post-quantum preshared key has no place here: it protects in another way and is said on its own.
    /// </summary>
    public static IkeVerdict JudgeIkeKeyExchange(IReadOnlyCollection<string> groups, IReadOnlyCollection<string> additional)
    {
        var first = groups.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
        if (first.Count == 0) return new(IkeState.Unknown, "The key exchange is not stated.", []);
        var more = additional.Where(a => !string.IsNullOrWhiteSpace(a) && !a.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)).ToList();
        var read = first.Select(g => (Name: g.Trim(), Class: ClassifyGroup(IkeName(g) + string.Concat(more.Select((a, i) => $"-ke{i + 1}_{IkeName(a)}"))))).ToList();
        var verdicts = read.Select(r => Verdict(r.Class.Classification, r.Class.Weakness is not null)).ToList();
        // One of several choices can be the weak one, so each is said with its name.
        var alone = first.Concat(more).Select(n => (Name: n.Trim(), Reason: ClassifyGroup(IkeName(n)).WeaknessReason)).ToList();
        string[] weak = [.. read.Select(r => r.Class.WeaknessReason).OfType<string>().Distinct().SelectMany(reason =>
            alone.Where(a => a.Reason == reason).Select(a => ThisGroup().Replace(reason, a.Name, 1)).DefaultIfEmpty(reason)).Distinct()];
        if (verdicts.Contains(CryptoClass.Classical))
            return new(IkeState.NotQuantumSafe, verdicts.Exists(IsPqSelection) ? $"It can still use {read[verdicts.IndexOf(CryptoClass.Classical)].Name}, which is not quantum-safe." : null, weak);
        return verdicts.TrueForAll(IsPqSelection) ? new(IkeState.QuantumSafe, null, weak) : new(IkeState.Unknown, "The name of a key exchange is not known.", weak);
    }

    /// <summary>How the ends prove who they are. A live attack only, so it never changes what the key exchange comes to.</summary>
    public static IkeVerdict JudgeIkeAuthentication(string? method)
    {
        if (method is null) return new(IkeState.Unknown, "Not stated.", []);
        if (method == IkeAuthentication.PresharedKey) return new(IkeState.SharedKey, null, []);
        var signature = method is IkeAuthentication.PublicKey or IkeAuthentication.Eap or IkeAuthentication.Other || !IkeAuthentication.All.Contains(method) ? null
            : ClassifySignature(method switch { "mlDsa" => "ML-DSA", "slhDsa" => "SLH-DSA", "eddsa" => "Ed25519", _ => method.ToUpperInvariant() });
        return signature is null || signature.Classification == CryptoClass.Unknown ? new(IkeState.Unknown, "The signature algorithm is not stated.", [])
            : new(IsPqSelection(Verdict(signature.Classification, signature.Weakness is not null)) ? IkeState.QuantumSafe : IkeState.NotQuantumSafe, null, []);
    }

    /// <summary>What is out of date today in the version, the cipher and the integrity check of a tunnel.</summary>
    public static IReadOnlyList<string> WeakInIke(string? version, IEnumerable<string> ciphers) =>
    [
        // RFC 9395, read on 2026-12-27.
        .. version == "1" ? ["IKE version 1 is out of date (RFC 9395)."] : Array.Empty<string>(),
        .. ciphers.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => ClassifyDeclared(c).Algorithm.WeaknessReason).OfType<string>().Distinct(),
    ];
}
