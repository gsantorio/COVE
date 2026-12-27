using System.Text.RegularExpressions;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>What one finding tells its reader. All three are null where nothing is wrong, and a problem never comes without advice.</summary>
/// <param name="Problem">What is wrong, for a reader without cryptography.</param>
/// <param name="Advice">What to do, without the number of a standard.</param>
/// <param name="Standard">The post-quantum standards the advice names, or null.</param>
public sealed record CodeDirection(string? Problem, string? Advice, string? Standard = null)
{
    public static readonly CodeDirection None = new(null, null);
}

/// <summary>What else is on the line of a classical group, among the things two sides agree on from a list. Beside others that are not known or not named in the sentence, it is not the only one.</summary>
public enum CodeLine { Alone, OthersToo, QuantumSafeToo }

/// <summary>
/// The problem and the direction of one finding, in words. The direction is that of NIST IR 8547. Both are worked out when a finding is
/// read and never stored, so better words also reach older reviews. The verdict is the stored one: the registry is asked only for short
/// names. The table in docs/operations/code-review.md lists every sentence.
/// </summary>
public static partial class CodeAdvice
{
    private const string Kem = "FIPS 203", Signing = "FIPS 204, FIPS 205";
    private const string Affected = "RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement.";
    private const string CannotTell = "The algorithm used here is not known";
    private const string CheckGroups = "Check which key exchange groups this server allows.";
    private const string ReplaceKey = "Make a new key, keep it outside the code, and stop using this one.";
    private const string EllipticCurve = "elliptic-curve";
    private const int MaxNames = 3, MaxWritten = 40;

    public static CodeDirection For(CodeFinding finding, CodeLine line = CodeLine.Alone) => finding switch
    {
        { RuleId: "key.private-block-encrypted" } => new("An encrypted private key is written in the code. It does not belong there: its passphrase is often nearby.", ReplaceKey),
        { Function: CodeFunction.HardCodedKey } => new($"A {(finding.RuleId == "key.private-block" ? "private" : "secret")} key is written in the code. Anyone who can read the code can use it.", ReplaceKey),
        { Classification: CryptoClass.Hybrid or CryptoClass.PostQuantum } => finding.Weakness is null ? Pending(finding) : Withdrawn(finding),
        { Classification: CryptoClass.HashFunction or CryptoClass.Symmetric } => finding.Weakness is null ? Ending(finding) : WeakToday(finding),
        { Classification: CryptoClass.Classical } => Classical(finding, line),
        _ => Unknown(finding),
    };

    // --- what a quantum computer breaks ---

    private static CodeDirection Classical(CodeFinding finding, CodeLine line)
    {
        var (written, more) = Written(finding);
        var known = written.Select(w => Known(finding.Function, w)).Distinct().ToList();
        var names = List([.. known.Select(k => k.Name).Distinct()], more);
        var several = known.Count > 1 || more;
        // Two names of one kind, such as two Diffie-Hellman groups, are one short name and still a list.
        var listed = written.Count > 1 || more;
        var part = listed ? "part of this list" : "it";
        if (OldVersion(written) is { } old) return old;
        if (line == CodeLine.QuantumSafeToo)
            return new(AlsoWeak(finding, listed, $"{Start(names)} {(several ? "are" : "is")} still allowed next to a quantum-safe {(finding.Function switch { CodeFunction.TlsSetting => "group", CodeFunction.Signature => "key type", _ => "key exchange" })}."),
                RemoveNow(finding) switch
                {
                    { All: true } => $"Remove {names} now.",
                    { } now => $"Remove {now.Names} now, and the rest once every client supports the quantum-safe {Safe()}.",
                    null => $"Remove {names} once every client supports the quantum-safe {Safe()}.",
                });
        string Safe() => finding.Function == CodeFunction.TlsSetting ? "group" : "one";
        switch (finding.Function)
        {
            case CodeFunction.KeyExchange:
                return new(AndWeak(finding, listed ? part : "this exchange", $"This uses {(several ? $"key exchange with {names}" : $"{names} key exchange")}. A quantum computer can later read traffic recorded today."),
                    // SSH has its own name for the same hybrid.
                    finding.RuleId.StartsWith("ssh.", StringComparison.Ordinal) ? "Add the hybrid method mlkem768x25519-sha256. It needs OpenSSH 9.9 or later." : "Replace it with ML-KEM, or with the hybrid group X25519MLKEM768.", Kem);
            // https://www.openssh.org/releasenotes.html, read on 2026-12-26: 10.4 (2026-07-06) has ssh-mldsa44-ed25519 as an experiment, and only
            // 10.6 (2026-10-06) has it on by default. Too new to say "switch now".
            case CodeFunction.Signature when finding.RuleId.StartsWith("ssh.", StringComparison.Ordinal):
                return new(Forged(), "Plan to move to the hybrid key type ssh-mldsa44-ed25519. It needs OpenSSH 10.6 or later and is still new.");
            case CodeFunction.Signature:
                return new(Forged(), "Sign with ML-DSA. SLH-DSA also works.", Signing);
            case CodeFunction.Encryption:
                return new(AndWeak(finding, part, $"This uses {(several ? $"encryption with {names}" : $"{names} encryption")}. A quantum computer can break it."), "Agree on a key with ML-KEM, then encrypt with AES-256.", Kem);
            // Node takes "RSA-SHA256" where it only hashes.
            case CodeFunction.Hash:
                return new(AndWeak(finding, part, $"This name stands for {An(names)} signature. A quantum computer can forge it."), "Sign with ML-DSA. SLH-DSA also works.", Signing);
            // A cipher suite names the kind of key exchange and not the group, so "only" would say too much.
            case CodeFunction.TlsSetting when known.Exists(k => k.Suite):
                return new(AlsoWeak(finding, listed, $"This TLS setting allows {names} key exchange, which is not quantum-safe."), "Use TLS 1.3 with the hybrid group X25519MLKEM768.", Kem);
            case CodeFunction.TlsSetting:
                return new(AlsoWeak(finding, listed, $"This TLS setting allows {(line == CodeLine.OthersToo ? "" : "only ")}{names}, which {(several ? "are" : "is")} not quantum-safe."), "Add the hybrid group X25519MLKEM768. It needs TLS 1.3.", Kem);
            default:
                var problem = AndWeak(finding, "this one", $"This makes {An(names)} key. A quantum computer can break keys of this kind.");
                // Some keys are for one use only. RSA and elliptic-curve keys serve both.
                bool Has(params string[] parts) => parts.Any(p => names.Contains(p, StringComparison.Ordinal));
                return Has("DSA", "Ed25519", "Ed448", "SM2", "GOST R") ? new(problem, "Make an ML-DSA key instead. SLH-DSA also works.", Signing)
                    : Has("X25519", "X448", "ECDH", "Diffie-Hellman") ? new(problem, "Make an ML-KEM key instead, or use the hybrid group X25519MLKEM768.", Kem)
                    : new(problem, "Make an ML-KEM key for key exchange or an ML-DSA key for signatures instead.", "FIPS 203, FIPS 204");
        }
        string Forged() => AndWeak(finding, listed ? part : "the algorithm", $"This uses {(several ? $"signatures with {names}" : $"{names} signatures")}. A quantum computer can forge them.");
    }

    /// <summary>What of a weak finding has to go now, by its names in the code. Null: nothing. <c>All</c>: there is no more in it.</summary>
    private static (string Names, bool All)? RemoveNow(CodeFinding finding)
    {
        if (finding.Weakness is null) return null;
        var (written, more) = Written(finding);
        var weak = written.Where(w => Judged(finding, w).Weakness is not null).Select(Shown).ToList();
        return weak.Count == 0 && (written.Count > 1 || more) ? ("the weak ones", false) : (List(weak.Count == 0 ? [.. written.Select(Shown)] : weak, false), !more && (weak.Count == 0 || weak.Count == written.Count));
    }

    /// <summary>For a problem in two sentences: a third would be too many.</summary>
    private static string AndWeak(CodeFinding finding, string what, string problem) => finding.Weakness is null ? problem : $"{problem.TrimEnd('.')}, and {what} is weak today{Because(finding)}.";
    private static string AlsoWeak(CodeFinding finding, bool listed, string problem) => finding.Weakness is null ? problem : $"{problem} {(listed ? "Part of this list" : "It")} is also weak today{Because(finding)}.";

    private static string Because(CodeFinding finding) => Reason(finding) is { } reason ? ": " + reason : "";

    /// <summary>
    /// The first sentence of the registry's reason, without its source and in everyday words, to stand after a colon. What follows
    /// "forward secrecy" says what it means.
    /// </summary>
    private static string? Reason(CodeFinding finding)
    {
        if (string.IsNullOrWhiteSpace(finding.WeaknessReason)) return null;
        var text = Source().Replace(finding.WeaknessReason, "").Split(". ")[0].TrimEnd('.')
            .Replace("It has no forward secrecy: ", "", StringComparison.Ordinal).Replace("This key exchange uses", "It uses", StringComparison.Ordinal).Replace("It signs over", "It uses", StringComparison.Ordinal);
        return text.Length > 1 && char.IsLower(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
    }

    [GeneratedRegex(@"\s*\([^)]*\)", RegexOptions.NonBacktracking)]
    private static partial Regex Source();

    // --- post-quantum, and still not something to rely on ---

    /// <summary>A draft that a standard has replaced, or a scheme that was broken. The verdict of an older review is not changed here.</summary>
    private static CodeDirection Withdrawn(CodeFinding finding)
    {
        var (written, more) = Written(finding);
        var weak = written.Select(w => (Name: Shown(w), Class: Judged(finding, w))).Where(w => w.Class.Weakness is not null).ToList();
        var names = List(weak.Count == 0 ? [.. written.Select(Shown)] : [.. weak.Select(w => w.Name)], weak.Count == 0 && more);
        var several = weak.Count > 1 || weak.Count == 0 && (written.Count > 1 || more);
        var problem = weak.Count > 0 && weak.TrueForAll(w => w.Class.Standing == AlgorithmStanding.ObsoleteDraft)
            ? $"{names} {(several ? "are withdrawn drafts and do" : "is a withdrawn draft and does")} not work with the final standard."
            : weak.Count > 0 && weak.TrueForAll(w => w.Class.Weakness == AlgorithmWeakness.Disallowed) ? $"{names} {(several ? "are" : "is")} broken today. The attack needs no quantum computer."
            : $"{names} {(several ? "are" : "is")} weak today and should no longer be used.";
        if (weak.Count > 0 && (weak.Count < written.Count || more)) return new(problem, $"Remove {names} from this list.");
        var it = several ? "them" : "it";
        if (finding.Function is CodeFunction.TlsSetting) return new(problem, $"Replace {it} with the hybrid group X25519MLKEM768.", Kem);
        if (finding.Function is CodeFunction.KeyExchange && finding.RuleId.StartsWith("ssh.", StringComparison.Ordinal)) return new(problem, $"Replace {it} with the hybrid method mlkem768x25519-sha256.", Kem);
        // SPHINCS+ became SLH-DSA. Dilithium became ML-DSA, which is also the general choice for signatures.
        List<(string Name, string Standard)> next = [.. weak.Select(w => w.Class.Family).Select(f => f.Contains("SPHINCS", StringComparison.Ordinal) ? ("SLH-DSA", "FIPS 205")
            : f.Contains("Dilithium", StringComparison.Ordinal) || f.Contains("Rainbow", StringComparison.Ordinal) ? ("ML-DSA", "FIPS 204") : ("ML-KEM", Kem)).Distinct()];
        if (next.Count == 0) next = finding.Function == CodeFunction.Signature ? [("ML-DSA", "FIPS 204")] : [("ML-KEM", Kem)];
        return new(problem, $"Replace {it} with {string.Join(" and ", next.Select(n => n.Name))}.", string.Join(", ", next.Select(n => n.Standard).Order(StringComparer.Ordinal)));
    }

    /// <summary>Chosen by NIST, and the standard is not out yet: FN-DSA (Falcon) and HQC.</summary>
    private static CodeDirection Pending(CodeFinding finding)
    {
        var pending = Written(finding).Names.Where(w => Judged(finding, w).Standing == AlgorithmStanding.NistPending).Select(Shown).ToList();
        return pending.Count == 0 ? CodeDirection.None : new($"NIST has not finished the standard for {List(pending, false)}.", $"Do not rely on {(pending.Count == 1 ? "it" : "them")} in production yet.");
    }

    // --- what is allowed today and has an end ---

    /// <summary>SHA-224 and its like are not weak today, so the verdict stays. NIST IR 8547, section 4.1.3, ends their strength in 2030.</summary>
    private static CodeDirection Ending(CodeFinding finding)
    {
        // An HMAC does not rest on what is short here.
        var ending = Written(finding).Names.Where(w => !IsHmac(finding.RuleId, w)).Select(w => (Name: Shown(w), Judged(finding, w).AllowedUntil)).Where(w => w.AllowedUntil is not null).ToList();
        return ending.Count == 0 ? CodeDirection.None
            : new($"{List([.. ending.Select(e => e.Name)], false)} {(ending.Count == 1 ? "is" : "are")} allowed until {ending[0].AllowedUntil}. After that, NIST no longer accepts this strength.", "Plan to move to SHA-256 or SHA-3.");
    }

    // --- old versions of TLS ---

    /// <summary>When every name is a TLS version that is no longer allowed. The hybrid groups exist only in TLS 1.3.</summary>
    private static CodeDirection? OldVersion(IReadOnlyList<string> written)
    {
        var old = written.Select(w => AlgorithmRegistry.ClassifyProtocol(CodeRules.Current.Names.GetValueOrDefault(w, w))).Where(a => a.Weakness is not null).Select(a => a.ParameterSet!).Distinct().ToList();
        return old.Count == 0 || old.Count < written.Distinct().Count() ? null
            : new($"This setting allows {List(old, false)}, which {(old.Count == 1 ? "is" : "are")} out of date and weak today. Quantum-safe key exchange needs TLS 1.3.", "Use TLS 1.3 with the hybrid group X25519MLKEM768.", Kem);
    }

    // --- what is weak today and no matter for a quantum computer ---

    private static CodeDirection WeakToday(CodeFinding finding)
    {
        var (written, more) = Written(finding);
        var hash = finding.Classification == CryptoClass.HashFunction;
        // In a list with good ones, only the weak ones are the problem.
        var weak = written.Select(w => Judged(finding, w)).Where(a => a.Weakness is not null).Select(a => a.Family == "none" ? "NULL" : a.Family).ToList();
        var names = weak.Distinct().ToList();
        // What makes a hash weak, two inputs with one value, does not break an HMAC. It is out of date all the same.
        if (hash && names.Count > 0 && (written.All(w => IsHmac(finding.RuleId, w))))
            return new($"This HMAC uses {List(names, false)}, which is out of date.", "Use HMAC-SHA-256.");
        var problem = names switch
        {
            [] => $"{Start(List([.. written.Select(Shown)], more))} {(written.Count > 1 ? "are" : "is")} weak today{Because(finding)}.",
            ["MD5"] => "MD5 is broken today: two different files can get the same MD5 value.",
            ["MD4"] => "MD4 is broken today: two different files can get the same MD4 value.",
            ["SHA-1"] => "SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030.",
            ["3DES"] => "3DES is out of date. NIST has not allowed it for new encryption since the end of 2023.",
            ["DES"] => "DES is broken today. Its key is so short that every possible key can be tried.",
            ["RC4"] => "RC4 is broken today, and TLS forbids it.",
            ["RC2"] => "RC2 is weak today. TLS used it only with a 40-bit key, which is no longer allowed.",
            ["IDEA"] => "IDEA is weak today. The internet standards body (IETF) advises against it in TLS.",
            ["NULL"] => "NULL means no encryption. Anyone who sees the data can read it.",
            [var one] => $"{one} is weak today{Because(finding)}.",
            _ => $"{List(names, false)} are weak today and should no longer be used.",
        };
        return new(problem, names.Count > 0 && (weak.Count < written.Count || more) ? $"Remove {List(names, false)} from this list." : hash ? "Use SHA-256 or SHA-3." : "Use AES-256-GCM.");
    }

    // --- what COVE cannot tell ---

    private static CodeDirection Unknown(CodeFinding finding)
    {
        var tls = finding.Function == CodeFunction.TlsSetting;
        switch (finding.UnknownReason)
        {
            case CodeUnknown.InVariable or CodeUnknown.InVariableBefore: return new(CannotTell + ": it is set in a variable.", tls ? "Look up the value, then check which key exchange groups it allows." : "Look up the value. " + Affected);
            case CodeUnknown.NoName: return new(CannotTell + ": the line does not name it.", tls ? CheckGroups : "Find out which algorithm this is. " + Affected);
            case CodeUnknown.HashOnly: return new("This signature names only its hash. The kind of key decides whether it is quantum-safe.", "Find out which kind of key signs here. RSA, DSA and elliptic-curve keys need a quantum-safe replacement.");
            case { } reason when reason == CodeUnknown.Version || reason.Contains("protocol version", StringComparison.Ordinal):
                // A review from before old versions had a verdict keeps its verdict, and still says what is wrong.
                var versions = Written(finding).Names;
                return OldVersion(versions) ?? new("This sets the TLS version. It does not show whether the key exchange is quantum-safe.",
                    versions.Select(AlgorithmRegistry.ProtocolVersion).ToHashSet() is var named && named.Contains("TLS 1.2") && !named.Contains("TLS 1.3") ? CheckGroups + " The quantum-safe ones need TLS 1.3." : CheckGroups);
            case { } reason when reason.StartsWith("Both sides used a key they already shared", StringComparison.Ordinal):
                return new("This TLS setting uses a key that both sides already share. The code does not show how that key was made.", "Find out how both sides got the shared key.");
        }
        // In a list, a name that looks like a key is left out without a reason of its own.
        if (finding.UnknownReason is not null && finding.Algorithm is null)
            return new(CannotTell + ": the name looks like a key, so it was not kept.", "Check this line. If it holds a key, make a new one, keep it outside the code, and stop using this one.");
        if (finding.Algorithm is null) return new(CannotTell + ".", tls ? CheckGroups : "Find out which algorithm this is. " + Affected);
        var (written, more) = Written(finding);
        var several = written.Count > 1 || more;
        return new($"The name{(several ? "s" : "")} {List([.. written.Select(Shown)], more)} {(several ? "are" : "is")} not known, so it is unclear whether this is quantum-safe.",
            tls ? CheckGroups : $"Find out what {(several ? "these names stand" : "this name stands")} for. {Affected}");
    }

    // --- names ---

    /// <summary>The names of a finding as the code has them. <c>More</c>: the list was too long, and what is left of its last name is dropped.</summary>
    private static (IReadOnlyList<string> Names, bool More) Written(CodeFinding finding)
    {
        var names = (finding.Algorithm ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries);
        return names.Length > 1 && names[^1].EndsWith('…') ? (names[..^1], true) : (names, false);
    }

    /// <summary>What the registry says about one name of a finding, asked as the scanner asks: in a TLS setting it can be a cipher suite.</summary>
    internal static AlgorithmClass Judged(CodeFinding finding, string written)
    {
        var name = Spelled(finding.Function, written);
        return finding.Function == CodeFunction.TlsSetting && Exchange(name) is { } exchange ? exchange
            : AlgorithmRegistry.ClassifyDeclared(name, finding.Classification == CryptoClass.HashFunction ? "hash" : null).Algorithm;
    }

    /// <summary>The key exchange of a cipher suite. Null for the name of a group, and for a suite that names none.</summary>
    private static AlgorithmClass? Exchange(string name) => AlgorithmRegistry.ClassifyGroup(name).Classification != CryptoClass.Unknown ? null
        : AlgorithmRegistry.ClassifyCipherSuite(name).FirstOrDefault(p => p.Function == CryptoFunction.KeyEstablishment)?.Algorithm;

    /// <summary>By its name, or by a rule for calls that make an HMAC and name only its hash.</summary>
    internal static bool IsHmac(string ruleId, string written) => NamesHmac(written) || CodeRules.Current.FindsHmac(ruleId);
    /// <summary>Whether the name itself says so: HmacSHA1, PBKDF2WithHmacSHA1, and HS256 of a token.</summary>
    internal static bool NamesHmac(string written) => HmacName().IsMatch(written);
    /// <summary>The hash of an HMAC: HmacSHA1 is SHA1. HMAC256 and HS256 of a token have it in the list of names.</summary>
    internal static string WithoutHmac(string written) => !NamesHmac(written) ? written : CodeRules.Current.Names.GetValueOrDefault(written) ?? HmacName().Replace(written, "");

    [GeneratedRegex(@"\A(?i:(?:(?:PBKDF2|PBE)With)?HMAC[-_]?|HS(?=(?:256|384|512)\z))")]
    private static partial Regex HmacName();

    /// <summary>As the scanner reads a name before it asks the registry: RSA/ECB/PKCS1Padding is RSA, HmacMD5 is MD5.</summary>
    private static string Spelled(string function, string written)
    {
        if (function == CodeFunction.Encryption) written = written.Split('/')[0].Trim();
        written = WithoutHmac(written);
        return CodeRules.Current.Names.GetValueOrDefault(written, written);
    }

    /// <summary>The short name of a public-key algorithm. <c>Suite</c>: read from a TLS cipher suite.</summary>
    private static (string Name, bool Suite) Known(string function, string written)
    {
        var name = Spelled(function, written);
        if (function == CodeFunction.TlsSetting && Exchange(name) is { } exchange) return (Family(exchange, written), true);
        return (Family(AlgorithmRegistry.ClassifyDeclared(name).Algorithm, written), false);
    }

    private static string Family(AlgorithmClass algorithm, string written) => algorithm switch
    {
        { Classification: not CryptoClass.Classical } => Shown(written),
        { Family: "ECDH" } => algorithm.ParameterSet ?? "ECDH",
        { Family: "DH" or "DHE" or "DH with a fixed key" } => "Diffie-Hellman",
        { Family: "ECDH with a fixed key" } => "ECDH",
        { Family: AlgorithmRegistry.RsaTransport } => "RSA",
        { Family: "EdDSA" } => written.Contains("25519", StringComparison.Ordinal) ? "Ed25519" : written.Contains("448", StringComparison.Ordinal) ? "Ed448" : "EdDSA",
        { Family: "EC" } => EllipticCurve,
        _ => algorithm.Family,
    };

    private static string Shown(string written) => written.Length <= MaxWritten ? written : written[..(MaxWritten - 1)] + "…";

    private static string List(IReadOnlyList<string> names, bool more)
    {
        // One name is as short as "1 more".
        List<string> all = [.. names.Take(names.Count == MaxNames + 1 && !more ? names.Count : MaxNames)];
        if (more) all.Add("more");
        else if (names.Count > all.Count) all.Add($"{names.Count - all.Count} more");
        return all.Count > 1 ? $"{string.Join(", ", all[..^1])} and {all[^1]}" : all.FirstOrDefault() ?? "Public-key";
    }

    /// <summary>"an RSA", "a DSA": the letters of a short name are read one by one.</summary>
    private static string An(string name) => (char.IsUpper(name[0]) && name.Length > 1 && !char.IsLower(name[1]) ? "AEFHILMNORSX" : "AEIOaeiou").Contains(name[0], StringComparison.Ordinal) ? "an " + name : "a " + name;

    /// <summary>Only our own words get a capital. The name of a curve keeps its spelling.</summary>
    private static string Start(string text) => text.StartsWith(EllipticCurve, StringComparison.Ordinal) || text.StartsWith("a ", StringComparison.Ordinal) || text.StartsWith("an ", StringComparison.Ordinal) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
}

/// <summary>
/// The direction beside one finding, where another finding on the same line matters. A setting such as
/// <c>ssl_ecdh_curve X25519MLKEM768:X25519</c> is two findings, and the second must not be told to add what the first offers.
/// </summary>
/// <param name="findings">
/// Findings of one review, and whether each is weak today. The classical ones do not count, so they may be left out. A withdrawn draft on the
/// line is another offer, and no quantum-safe one.
/// </param>
public sealed class CodeLineAdvice(IEnumerable<(string Path, int Line, string RuleId, string Function, string? Classification, bool Weak)> findings)
{
    private readonly ILookup<(string, int, string?), bool> _others = findings.Where(f => Offer(f.RuleId, f.Function) is not null && f.Classification is CryptoClass.Hybrid or CryptoClass.PostQuantum or CryptoClass.Unknown)
        .ToLookup(f => (f.Path, f.Line, Offer(f.RuleId, f.Function)), f => f.Classification != CryptoClass.Unknown && !f.Weak);

    /// <param name="oneOfSeveral">The finding named more algorithms than this one.</param>
    public CodeDirection For(CodeFinding finding, bool oneOfSeveral = false)
    {
        if (finding.Classification != CryptoClass.Classical || Offer(finding.RuleId, finding.Function) is not { } offer) return CodeAdvice.For(finding);
        var others = _others[(finding.Path, finding.Line, offer)];
        return CodeAdvice.For(finding, others.Contains(true) ? CodeLine.QuantumSafeToo : oneOfSeveral || others.Any() ? CodeLine.OthersToo : CodeLine.Alone);
    }

    /// <summary>
    /// What two sides agree on from a list: how they exchange keys, or in SSH the type of the key that signs. Null for all else. A signature
    /// in a program is no offer, and one kind on a line says nothing about the other.
    /// </summary>
    private static string? Offer(string ruleId, string function) => function is CodeFunction.TlsSetting or CodeFunction.KeyExchange ? CodeFunction.KeyExchange
        : function == CodeFunction.Signature && ruleId.StartsWith("ssh.", StringComparison.Ordinal) ? CodeFunction.Signature : null;
}
