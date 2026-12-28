using System.Globalization;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.Data.Policy;

/// <summary>A certificate or scan result that a policy result rests on. <paramref name="Reference"/> is the certificate's SHA-256 fingerprint.</summary>
public sealed record EvidenceItem(string Kind, Guid Id, string Name, string? Reference = null)
{
    public const string Certificate = "certificate";
    public const string ScanResult = "scanResult";
}

/// <summary>What a policy rule can be about, and the fields each purpose uses.</summary>
public static class PolicyPurposes
{
    public static readonly IReadOnlyList<string> All =
        [CryptoFunction.KeyEstablishment, CryptoFunction.HandshakeAuthentication, CryptoFunction.CertificateSubjectKey, CryptoFunction.IssuerSignature, CryptoFunction.ProtocolVersion, CryptoFunction.DataProtection,
            CryptoFunction.SshHostKeys, CryptoFunction.SshCiphers, CryptoFunction.SshMacs];

    public static bool IsCertificate(string purpose) => purpose is CryptoFunction.CertificateSubjectKey or CryptoFunction.IssuerSignature;
    /// <summary>Judged by the lists an SSH server sends, so a rule names what may be on them.</summary>
    public static bool IsSsh(string purpose) => purpose is CryptoFunction.SshHostKeys or CryptoFunction.SshCiphers or CryptoFunction.SshMacs;
    /// <summary>Judged by <see cref="PolicyChecks"/>. Key exchange and handshake signature are judged by <see cref="PolicyEvaluator.Judge"/>.</summary>
    public static bool IsBeyondHandshake(string purpose) => IsCertificate(purpose) || IsSsh(purpose) || purpose is CryptoFunction.ProtocolVersion or CryptoFunction.DataProtection;
    /// <summary>A scan says something about it. For key exchange it does not: what a server accepts is not what a client used.</summary>
    public static bool UsesScans(string purpose) => IsBeyondHandshake(purpose) || purpose == CryptoFunction.HandshakeAuthentication;

    /// <summary>The function under which a scan result keeps this SSH list.</summary>
    internal static string ListOf(string purpose) => purpose switch { CryptoFunction.SshHostKeys => CryptoFunction.HandshakeAuthentication, CryptoFunction.SshCiphers => CryptoFunction.DataProtection, _ => CryptoFunction.Hash };

    /// <summary>What a rule of this purpose is missing, or states without any effect. A field that does nothing would mislead its reader.</summary>
    public static IEnumerable<string> Validate(PolicyRule r)
    {
        var certificate = IsCertificate(r.Purpose);
        if (r.AcceptedAlgorithms.Count > 100 || (r.AcceptedAlgorithms.Count == 0 && (IsSsh(r.Purpose) || !IsBeyondHandshake(r.Purpose)))) yield return "acceptedAlgorithms must list between 1 and 100 algorithm names.";
        if (r.NoClassicalAfter is not null && !certificate) yield return "noClassicalAfter is only for certificateSubjectKey and issuerSignature.";
        if (r.MinimumVersion is not null && r.Purpose != CryptoFunction.ProtocolVersion) yield return "minimumVersion is only for protocolVersion.";
        if (r.MinimumStrengthBits is not null && r.Purpose != CryptoFunction.DataProtection) yield return "minimumStrengthBits is only for dataProtection.";
        if (certificate)
        {
            if (r.AcceptedAlgorithms.Count == 0 && r.NoClassicalAfter is null) yield return "list acceptedAlgorithms, or set noClassicalAfter.";
            foreach (var name in r.AcceptedAlgorithms.Where(a => AlgorithmRegistry.ClassifySignature(a).Classification == CryptoClass.Unknown)) yield return Unknown(name);
        }
        else if (r.Purpose == CryptoFunction.ProtocolVersion)
        {
            if (r.MinimumVersion is null || !Versions.Contains(r.MinimumVersion)) yield return "minimumVersion must be TLS 1.0, TLS 1.1, TLS 1.2 or TLS 1.3.";
            if (r.AcceptedAlgorithms.Count > 0) yield return "acceptedAlgorithms must be empty: this purpose is judged by minimumVersion.";
        }
        else if (r.Purpose == CryptoFunction.DataProtection)
        {
            if (r.MinimumStrengthBits is not (null or 128 or 192 or 256)) yield return "minimumStrengthBits must be 128, 192 or 256.";
            if (r.AcceptedAlgorithms.Count == 0 && r.MinimumStrengthBits is null) yield return "set minimumStrengthBits, or list acceptedAlgorithms.";
            foreach (var name in r.AcceptedAlgorithms.Where(a => a is null || !AlgorithmRegistry.IsCipherName(a))) yield return Unknown(name);
        }
        else if (IsSsh(r.Purpose))
        {
            // One list says it all, so a number of connections would do nothing.
            if (r.MinimumSamples != 1) yield return "minimumSamples has no use here: one scan reads the whole list of the server.";
            foreach (var name in r.AcceptedAlgorithms.Where(a => a is null || AlgorithmRegistry.ClassifySsh(ListOf(r.Purpose), a).Classification == CryptoClass.Unknown)) yield return Unknown(name);
        }
    }

    private static readonly string[] Versions = ["TLS 1.0", "TLS 1.1", "TLS 1.2", "TLS 1.3"];
    private static string Unknown(string? name) => $"The algorithm '{(name is { Length: > 40 } ? name[..40] : name)}' is not known.";
}

/// <summary>
/// Judges certificates, protocol versions and ciphers. Three rules hold throughout: a value COVE does not hold is "not known",
/// never a pass or a failure; what a scan shows a server still accepts can break a rule but never prove one, because an offer is
/// not use; and a certificate is judged once, however many connections showed it. Pure, so it can be tested without a database.
/// </summary>
/// <summary>Counts in running sentences: "1 connection shows", "2 connections show".</summary>
public static class Said
{
    public static string Of(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");
    public static string Verb(int count, string one, string many) => count == 1 ? one : many;

    /// <summary>A failed handshake is in the whole and never in the part, so a reader who adds up is told.</summary>
    public static string LeftOut(int count) => $"{Of(count, "connection")} {Verb(count, "is", "are")} among those seen but not held against the rule, because {Verb(count, "its", "their")} handshake failed.";

    /// <summary>
    /// "7 connections were seen on this path step in the window; 2 of them use": both numbers say what they count. The whole is every
    /// connection on record there, also those that show nothing or were never confirmed.
    /// </summary>
    public static string Seen(int part, int whole, string noun, string one, string many) =>
        whole == 1 ? $"The only {noun} seen on this path step in the window {one}"
        : part == whole ? string.Create(CultureInfo.InvariantCulture, $"All {whole} {noun}s seen on this path step in the window {many}")
        : string.Create(CultureInfo.InvariantCulture, $"{whole} {noun}s were seen on this path step in the window; {part} of them {Verb(part, one, many)}");
}

public static class PolicyChecks
{
    public sealed record Verdict(string Result, string Reason, List<Guid> Supporting, List<string> Gaps, List<Sample> Failing, List<EvidenceItem> Evidence, int Count);

    /// <param name="Shown">What the evidence shows, for the reader. Null when it shows nothing.</param>
    /// <param name="Meets">Null: not known.</param>
    public sealed record Check(string? Shown, bool? Meets);

    public static Check Of(PolicyRule rule, Sample s)
    {
        if (PolicyPurposes.IsCertificate(rule.Purpose)) return OfCertificate(rule, s.Certificate);
        if (PolicyPurposes.IsSsh(rule.Purpose)) return OfSsh(rule, s);
        if (rule.Purpose == CryptoFunction.HandshakeAuthentication) return s.Used(rule) is { } signature ? new(signature, rule.Accepts(signature)) : new(null, null);
        if (s.Offered is { } offered)
        {
            var below = offered.Where(o => Value(rule, "TLS", o, o).Meets == false).Select(o => Value(rule, "TLS", o, o).Shown!).Distinct(StringComparer.Ordinal).ToList();
            return below.Count > 0 ? new(string.Join(", ", below), false) : new(null, null);
        }
        return Value(rule, s.Protocol, s.ProtocolVersion, s.CipherSuite);
    }

    private static Check Value(PolicyRule rule, string? protocol, string? version, string? cipher)
    {
        if (rule.Purpose == CryptoFunction.ProtocolVersion)
            return AlgorithmRegistry.TlsVersion(protocol, version) is { } tls ? new(tls, Rank(tls) >= Rank(rule.MinimumVersion!)) : new(null, null);
        return AlgorithmRegistry.StrengthOf(cipher) is { } used
            ? new(used.Name, used.Bits >= (rule.MinimumStrengthBits ?? 0) && (rule.AcceptedAlgorithms.Count == 0 || rule.AcceptedAlgorithms.Any(a => AlgorithmRegistry.AcceptsCipher(a, used))))
            : new(null, null);
        static int Rank(string name) => AlgorithmRegistry.TlsVersions.ToList().IndexOf(name);
    }

    private static Check OfCertificate(PolicyRule rule, Certificate? c)
    {
        if (c is null) return new(null, null);
        var key = rule.Purpose == CryptoFunction.CertificateSubjectKey;
        var (algorithm, bits) = key ? (c.SubjectKeyAlgorithm, c.SubjectKeyBits) : (c.SignatureAlgorithm, null);
        var until = c.NotAfter is { } end ? $"valid until {end.UtcDateTime:yyyy-MM-dd}" : "end date not known";
        var shown = $"{Name(c)} ({(key ? "key" : "signed with")} {algorithm ?? "not known"}{(bits is { } b ? $", {b} bits" : "")}, {until})";
        var parts = new List<bool?>();
        if (rule.AcceptedAlgorithms.Count > 0)
        {
            var answers = rule.AcceptedAlgorithms.Select(a => AlgorithmRegistry.AcceptsCertificateAlgorithm(a, algorithm, bits)).ToList();
            parts.Add(answers.Contains(true) ? true : answers.Contains(null) ? null : false);
        }
        if (rule.NoClassicalAfter is { } last)
        {
            bool? outlives = c.NotAfter is { } stop ? DateOnly.FromDateTime(stop.UtcDateTime) > last : null;
            var read = AlgorithmRegistry.ClassifySignature(algorithm, bits);
            var kind = AlgorithmRegistry.Verdict(read.Classification, read.Weakness is not null);
            // A certificate that ends in time meets the rule whatever its key is, and a quantum-safe one whenever it ends.
            parts.Add(outlives == false ? true : kind == CryptoClass.Unknown ? null : kind != CryptoClass.Classical ? true : outlives is null ? null : false);
        }
        return new(shown, parts.Contains(false) ? false : parts.Contains(null) ? null : true);
    }

    /// <summary>
    /// A list meets the rule when everything on it is accepted. A connection used one method of it: that can break the rule, and
    /// says nothing about the rest of the list.
    /// </summary>
    private static Check OfSsh(PolicyRule rule, Sample s)
    {
        if (s.SshLists is { } lists)
        {
            var names = lists.Where(i => i.Function == PolicyPurposes.ListOf(rule.Purpose)).Select(i => i.Name).Distinct(StringComparer.Ordinal).ToList();
            var refused = names.Where(n => !AcceptsSsh(rule, n)).ToList();
            return names.Count == 0 ? new(null, null) : new(string.Join(", ", refused.Count > 0 ? refused : names), refused.Count == 0);
        }
        var used = !IsSshFlow(s) ? null : rule.Purpose switch { CryptoFunction.SshHostKeys => s.HandshakeSignature, CryptoFunction.SshCiphers => s.CipherSuite, _ => null };
        return used is null or "" || AcceptsSsh(rule, used) ? new(null, null) : new(used, false);
    }

    private static bool IsSshFlow(Sample s) => s.Protocol?.StartsWith(AlgorithmRegistry.Ssh, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>By name alone. SSH software puts its own name behind an @ while a method is not registered: that part does not count.</summary>
    private static bool AcceptsSsh(PolicyRule rule, string name) => rule.AcceptedAlgorithms.Any(a => string.Equals(Bare(a), Bare(name), StringComparison.OrdinalIgnoreCase));
    private static string Bare(string name) => name.Trim().Split('@')[0];

    public static string Name(Certificate c) => c.SubjectCommonName ?? "certificate " + c.Sha256[..Math.Min(12, c.Sha256.Length)];

    /// <summary>Whether a sample may count toward a pass. A certificate was presented, whatever became of the connection.</summary>
    public static bool Counts(PolicyRule rule, Sample s) => s.Other is not null || rule.RequiredCompletion == "any" || s.Completion == HandshakeCompletion.EndpointConfirmed;

    /// <param name="flows">The connections on the segment.</param>
    /// <param name="standing">Certificates presented on the segment, and what scans say its server accepts.</param>
    /// <param name="frozen">True for a snapshot, which holds connections and no scan results.</param>
    /// <param name="speaks">What the inventory says this path step speaks. Only the SSH rules ask.</param>
    public static Verdict Judge(PolicyRule rule, IReadOnlyList<Sample> flows, IReadOnlyList<Sample> standing, DateTimeOffset windowEnd, bool frozen = false, string? speaks = null)
    {
        if (rule.Purpose == CryptoFunction.HandshakeAuthentication) return JudgeSignature(rule, flows, standing, windowEnd, frozen);
        if (PolicyPurposes.IsSsh(rule.Purpose)) return JudgeSsh(rule, flows, standing, windowEnd, speaks, frozen);
        var gaps = new List<string>();
        var certificates = PolicyPurposes.IsCertificate(rule.Purpose);
        var protocol = rule.Purpose == CryptoFunction.ProtocolVersion;
        var rows = certificates ? standing.Where(s => s.Certificate is not null).ToList() : protocol ? [.. flows.Where(s => AlgorithmRegistry.IsTls(s.Protocol))] : flows.ToList();
        var offers = certificates ? [] : standing.Where(s => s.Offered is not null).ToList();
        string Seen(int part, string one, string many) => Said.Seen(part, rows.Count, certificates ? "certificate" : "connection", one, many);
        string Accepted(int count) => Said.Of(count, certificates ? "accepted certificate" : "accepted connection");
        var freshFrom = rule.FreshnessHours is { } hours ? windowEnd.AddHours(-hours) : DateTimeOffset.MinValue;

        var conflicted = rows.Where(s => s.Conflicted).ToList();
        var known = rows.Where(s => !s.Conflicted).Select(s => (Sample: s, Check: Of(rule, s))).ToList();
        var failing = known.Where(k => k.Check.Meets == false && k.Sample.Completion != HandshakeCompletion.Failed).ToList();
        var accepted = known.Where(k => k.Check.Meets == true).Select(k => k.Sample).ToList();
        var counted = accepted.Where(s => Counts(rule, s)).ToList();
        var fresh = counted.Where(s => s.ObservedAt >= freshFrom).ToList();
        var unknown = known.Where(k => k.Check.Meets is null).ToList();
        var stillAccepts = offers.Select(s => (Sample: s, Check: Of(rule, s))).Where(o => o.Check.Meets == false).ToList();

        if (conflicted.Count > 0) gaps.Add($"{Said.Of(conflicted.Count, "connection")} arrived twice with different content and {Said.Verb(conflicted.Count, "waits", "wait")} for review.");
        if (!certificates && known.Count(k => k.Check.Meets == false) - failing.Count is > 0 and var broken) gaps.Add(Said.LeftOut(broken));
        if (unknown.Count > 0)
            gaps.Add(certificates ? $"{Said.Of(unknown.Count, "certificate")} {Said.Verb(unknown.Count, "does", "do")} not show enough to judge: {Listed(unknown.Select(k => k.Check.Shown ?? "no details"))}."
                : protocol ? $"{Said.Of(unknown.Count, "connection")} {Said.Verb(unknown.Count, "does", "do")} not show the TLS version."
                : $"{Said.Of(unknown.Count, "connection")} {Said.Verb(unknown.Count, "shows", "show")} no known cipher.");
        if (accepted.Count - counted.Count is > 0 and var open)
            gaps.Add($"{Said.Of(open, "connection")} {Said.Verb(open, "meets the rule but is not confirmed as completed, so it does", "meet the rule but are not confirmed as completed, so they do")} not count toward a pass.");
        if (counted.Count - fresh.Count is > 0 and var old) gaps.Add($"{Accepted(old)} {Said.Verb(old, "is", "are")} older than the rule's freshness limit.");
        if (certificates && flows.Count(s => s.CertificateSha256 is null) is > 0 and var hidden)
            gaps.Add($"{Said.Of(hidden, "connection")} {Said.Verb(hidden, "shows", "show")} no certificate. TLS 1.3 encrypts it, so a sensor on the network cannot read it; a network scan can.");
        if (offers.Count - stillAccepts.Count is > 0 and var fine)
            gaps.Add($"{Said.Of(fine, "scan result")} {Said.Verb(fine, "shows", "show")} nothing below the rule. What a server accepts does not show what was used, so {Said.Verb(fine, "it does", "they do")} not count toward a pass.");
        if (frozen) gaps.Add("A snapshot holds connections only, so scan results were not used.");

        if (failing.Count + stillAccepts.Count > 0)
        {
            var parts = new List<string>();
            if (failing.Count > 0)
                parts.Add(certificates ? $"{Seen(failing.Count, "does", "do")} not meet the rule: {Listed(failing.Select(f => f.Check.Shown!))}."
                    : $"{Seen(failing.Count, "uses", "use")} {(protocol ? "a TLS version" : "a cipher")} the rule does not accept ({Listed(failing.Select(f => f.Check.Shown!))}).");
            if (stillAccepts.Count > 0)
                parts.Add($"A scan found that the server still accepts {(protocol ? "a TLS version" : "a cipher")} the rule does not allow ({Listed(stillAccepts.Select(o => o.Check.Shown!))}).");
            return Give(AssessmentResult.Fail, string.Join(" ", parts), [.. failing.Concat(stillAccepts).Select(f => f.Sample)], failed: true);
        }
        if (rows.Count == 0)
            return Give(AssessmentResult.InsufficientEvidence, certificates ? "No certificate was seen on this path in the window." : "No connection was seen on this path step in the window.", []);
        if (conflicted.Count > 0)
            return Give(AssessmentResult.ConflictingEvidence, $"{Seen(conflicted.Count, "arrived", "arrived")} twice with different content. Neither version is used until the conflict is reviewed, so the rule can be neither passed nor failed.", conflicted);
        // One unreadable certificate could be the one that breaks the rule, and there are few of them. Connections are many samples of one setting.
        if (certificates && unknown.Count > 0)
            return Give(AssessmentResult.InsufficientEvidence, $"{Seen(unknown.Count, "does", "do")} not show what the rule asks about. Missing evidence is not a pass.", fresh);
        if (fresh.Count >= rule.MinimumSamples)
            return Give(AssessmentResult.Pass, $"{Accepted(fresh.Count)} {Said.Verb(fresh.Count, "meets", "meet")} the rule (at least {rule.MinimumSamples} required) and no evidence contradicts it.", fresh);
        return Give(AssessmentResult.InsufficientEvidence, accepted.Count == 0
            ? (protocol ? "No connection shows which TLS version was used." : "No connection shows a known cipher.")
            : PolicyEvaluator.TooFew(rule, fresh.Count, certificates ? "certificate" : "connection"), fresh);

        Verdict Give(string result, string reason, List<Sample> support, bool failed = false) =>
            new(result, reason, FlowsOf(support), gaps, failed ? support : [], EvidenceOf(support), rows.Count + offers.Count);
    }

    /// <summary>
    /// The lists an SSH server sends before any login. They are complete, so one scan can prove the rule as well as break it.
    /// </summary>
    private static Verdict JudgeSsh(PolicyRule rule, IReadOnlyList<Sample> flows, IReadOnlyList<Sample> standing, DateTimeOffset windowEnd, string? protocol, bool frozen)
    {
        var what = rule.Purpose switch { CryptoFunction.SshHostKeys => "host key method", CryptoFunction.SshCiphers => "cipher", _ => "MAC" };
        var gaps = new List<string>();
        var ssh = flows.Where(IsSshFlow).ToList();
        var lists = standing.Where(s => s.SshLists is not null).Select(s => (Sample: s, Check: Of(rule, s))).ToList();
        if (frozen) gaps.Add("A snapshot holds connections only, so scan results were not used.");
        if (lists.Count + ssh.Count == 0 && !string.Equals(protocol, AlgorithmRegistry.Ssh, StringComparison.OrdinalIgnoreCase))
            return protocol is not null || flows.Any(f => f.Protocol is not null) ? Give(AssessmentResult.NotApplicable, "This path step does not use SSH.", [])
                : Give(AssessmentResult.InsufficientEvidence, "It is not known whether this path step uses SSH.", []);

        var used = ssh.Where(s => !s.Conflicted && s.Completion != HandshakeCompletion.Failed && Of(rule, s).Meets == false).ToList();
        var refused = lists.Where(l => l.Check.Meets == false).ToList();
        if (refused.Count + used.Count > 0)
        {
            var parts = new List<string>();
            if (refused.Count > 0)
            {
                var names = refused.SelectMany(l => l.Check.Shown!.Split(", ")).Distinct(StringComparer.Ordinal).ToList();
                parts.Add($"The SSH server offers {Said.Of(names.Count, what)} the rule does not accept ({Listed(names)}).");
            }
            if (used.Count > 0)
                parts.Add($"{Said.Seen(used.Count, ssh.Count, "SSH connection", "uses", "use")} a {what} the rule does not accept ({Listed(used.Select(u => Of(rule, u).Shown!))}).");
            return Give(AssessmentResult.Fail, string.Join(" ", parts), [.. refused.Select(r => r.Sample), .. used], failed: true);
        }
        var read = lists.Where(l => l.Check.Meets == true).ToList();
        if (read.Count == 0) return Give(AssessmentResult.InsufficientEvidence, $"No scan has read the {what}s this SSH server offers.", []);
        if (rule.FreshnessHours is { } hours && read.TrueForAll(l => !(l.Sample.ObservedAt >= windowEnd.AddHours(-hours))))
            return Give(AssessmentResult.InsufficientEvidence, $"The newest scan of the {what}s this SSH server offers is older than the rule's freshness limit.", [.. read.Select(r => r.Sample)]);
        return Give(AssessmentResult.Pass, $"The rule accepts every {what} the SSH server offers ({Listed(read.SelectMany(l => l.Check.Shown!.Split(", ")))}).", [.. read.Select(r => r.Sample)]);

        Verdict Give(string result, string reason, List<Sample> support, bool failed = false) => new(result, reason, FlowsOf(support), gaps, failed ? support : [], EvidenceOf(support), ssh.Count + lists.Count);
    }

    /// <summary>
    /// Adds to what connections show the signature a scan got from the server in a test connection of its own. TLS 1.3 hides the
    /// signature of other connections, so this is often the only place it can be read. It is one completed connection: it can meet
    /// the rule and break it, as a certificate a scan saw can.
    /// </summary>
    private static Verdict JudgeSignature(PolicyRule rule, IReadOnlyList<Sample> flows, IReadOnlyList<Sample> standing, DateTimeOffset windowEnd, bool frozen)
    {
        var seen = PolicyEvaluator.Judge(rule, flows, windowEnd);
        if (frozen) seen.Gaps.Add("A snapshot holds connections only, so scan results were not used.");
        var tests = standing.Where(s => s.Tested).ToList();
        var refused = tests.Where(s => !rule.Accepts(s.Used(rule))).ToList();
        var accepted = tests.Except(refused).ToList();
        var fresh = accepted.Where(s => rule.FreshnessHours is not { } hours || s.ObservedAt >= windowEnd.AddHours(-hours)).ToList();
        if (accepted.Count - fresh.Count is > 0 and var old) seen.Gaps.Add($"{Said.Of(old, "scan result")} {Said.Verb(old, "is", "are")} older than the rule's freshness limit.");

        var (result, reason, support) = (seen.Result, seen.Reason, new List<Sample>());
        if (refused.Count > 0)
        {
            support = refused;
            reason = (result == AssessmentResult.Fail ? reason + " " : "") + $"A scan found that the server signs with a method the rule does not accept ({Listed(refused.Select(s => s.Used(rule)!))}).";
            result = AssessmentResult.Fail;
        }
        else if (fresh.Count > 0 && result is AssessmentResult.Pass or AssessmentResult.InsufficientEvidence)
        {
            support = fresh;
            var enough = result == AssessmentResult.Pass || seen.Supporting.Count + fresh.Count >= rule.MinimumSamples;
            reason = result == AssessmentResult.Pass ? reason
                : enough ? $"A scan found that the server signs with {Listed(fresh.Select(s => s.Used(rule)!))}, which the rule accepts, and no connection contradicts it."
                : PolicyEvaluator.TooFew(rule, seen.Supporting.Count + fresh.Count, "connection");
            result = enough ? AssessmentResult.Pass : AssessmentResult.InsufficientEvidence;
        }
        return new(result, reason, seen.Supporting, seen.Gaps, [.. seen.Failing, .. refused], EvidenceOf(support), flows.Count + tests.Count);
    }

    private static List<EvidenceItem> EvidenceOf(IEnumerable<Sample> samples) => [.. samples.Select(s => s.Other).OfType<EvidenceItem>().DistinctBy(e => (e.Id, e.Reference))];

    /// <summary>The connections behind samples. A certificate sample stands for every connection that showed it.</summary>
    public static List<Guid> FlowsOf(IEnumerable<Sample> samples) => [.. samples.SelectMany(s => s.Other is null ? [s.FlowId] : s.ShownBy).Distinct()];

    /// <summary>The first few, so that a reason stays readable on a path with many certificates.</summary>
    public static string Listed(IEnumerable<string> names)
    {
        var all = names.Select(n => n.Length > 160 ? n[..160] : n).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        return string.Join("; ", all.Take(5)) + (all.Count > 5 ? string.Create(CultureInfo.InvariantCulture, $"; and {all.Count - 5} more") : "");
    }
}
