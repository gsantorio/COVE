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
        [CryptoFunction.KeyEstablishment, CryptoFunction.HandshakeAuthentication, CryptoFunction.CertificateSubjectKey, CryptoFunction.IssuerSignature, CryptoFunction.ProtocolVersion, CryptoFunction.DataProtection];

    public static bool IsCertificate(string purpose) => purpose is CryptoFunction.CertificateSubjectKey or CryptoFunction.IssuerSignature;
    /// <summary>Judged by <see cref="PolicyChecks"/>. Key exchange and handshake signature are judged by <see cref="PolicyEvaluator.Judge"/>.</summary>
    public static bool IsBeyondHandshake(string purpose) => IsCertificate(purpose) || purpose is CryptoFunction.ProtocolVersion or CryptoFunction.DataProtection;

    /// <summary>What a rule of this purpose is missing, or states without any effect. A field that does nothing would mislead its reader.</summary>
    public static IEnumerable<string> Validate(PolicyRule r)
    {
        var certificate = IsCertificate(r.Purpose);
        if (r.AcceptedAlgorithms.Count > 100 || (r.AcceptedAlgorithms.Count == 0 && !IsBeyondHandshake(r.Purpose))) yield return "acceptedAlgorithms must list between 1 and 100 algorithm names.";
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

    public static string Name(Certificate c) => c.SubjectCommonName ?? "certificate " + c.Sha256[..Math.Min(12, c.Sha256.Length)];

    /// <summary>Whether a sample may count toward a pass. A certificate was presented, whatever became of the connection.</summary>
    public static bool Counts(PolicyRule rule, Sample s) => s.Other is not null || rule.RequiredCompletion == "any" || s.Completion == HandshakeCompletion.EndpointConfirmed;

    /// <param name="flows">The connections on the segment.</param>
    /// <param name="standing">Certificates presented on the segment, and what scans say its server accepts.</param>
    /// <param name="frozen">True for a snapshot, which holds connections and no scan results.</param>
    public static Verdict Judge(PolicyRule rule, IReadOnlyList<Sample> flows, IReadOnlyList<Sample> standing, DateTimeOffset windowEnd, bool frozen = false)
    {
        var gaps = new List<string>();
        var certificates = PolicyPurposes.IsCertificate(rule.Purpose);
        var protocol = rule.Purpose == CryptoFunction.ProtocolVersion;
        var rows = certificates ? standing.Where(s => s.Certificate is not null).ToList() : protocol ? [.. flows.Where(s => AlgorithmRegistry.IsTls(s.Protocol))] : flows.ToList();
        var offers = certificates ? [] : standing.Where(s => s.Offered is not null).ToList();
        // "1 of 7 connections uses": the noun goes with the whole, the verb with the part.
        var all = Said.Of(rows.Count, certificates ? "certificate" : "connection") + " on this path";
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
                parts.Add(certificates ? $"{failing.Count} of {all} {Said.Verb(failing.Count, "does", "do")} not meet the rule: {Listed(failing.Select(f => f.Check.Shown!))}."
                    : $"{failing.Count} of {all} {Said.Verb(failing.Count, "uses", "use")} {(protocol ? "a TLS version" : "a cipher")} the rule does not accept ({Listed(failing.Select(f => f.Check.Shown!))}).");
            if (stillAccepts.Count > 0)
                parts.Add($"A scan found that the server still accepts {(protocol ? "a TLS version" : "a cipher")} the rule does not allow ({Listed(stillAccepts.Select(o => o.Check.Shown!))}).");
            return Give(AssessmentResult.Fail, string.Join(" ", parts), [.. failing.Concat(stillAccepts).Select(f => f.Sample)], failed: true);
        }
        if (rows.Count == 0)
            return Give(AssessmentResult.InsufficientEvidence, certificates ? "No certificate was seen on this path in the window." : "No connection was seen on this path step in the window.", []);
        if (conflicted.Count > 0)
            return Give(AssessmentResult.ConflictingEvidence, $"{conflicted.Count} of {all} arrived twice with different content. Neither version is used until the conflict is reviewed, so the rule can be neither passed nor failed.", conflicted);
        // One unreadable certificate could be the one that breaks the rule, and there are few of them. Connections are many samples of one setting.
        if (certificates && unknown.Count > 0)
            return Give(AssessmentResult.InsufficientEvidence, $"{unknown.Count} of {all} {Said.Verb(unknown.Count, "does", "do")} not show what the rule asks about. Missing evidence is not a pass.", fresh);
        if (fresh.Count >= rule.MinimumSamples)
            return Give(AssessmentResult.Pass, $"{Accepted(fresh.Count)} {Said.Verb(fresh.Count, "meets", "meet")} the rule (at least {rule.MinimumSamples} required) and no evidence contradicts it.", fresh);
        return Give(AssessmentResult.InsufficientEvidence, accepted.Count == 0
            ? (protocol ? "No connection shows which TLS version was used." : "No connection shows a known cipher.")
            : PolicyEvaluator.TooFew(rule, fresh.Count, certificates ? "certificate" : "connection"), fresh);

        Verdict Give(string result, string reason, List<Sample> support, bool failed = false) =>
            new(result, reason, FlowsOf(support), gaps, failed ? support : [], [.. support.Select(s => s.Other).OfType<EvidenceItem>().DistinctBy(e => (e.Id, e.Reference))], rows.Count + offers.Count);
    }

    /// <summary>The connections behind samples. A certificate sample stands for every connection that showed it.</summary>
    public static List<Guid> FlowsOf(IEnumerable<Sample> samples) => [.. samples.SelectMany(s => s.Other is null ? [s.FlowId] : s.ShownBy).Distinct()];

    /// <summary>The first few, so that a reason stays readable on a path with many certificates.</summary>
    public static string Listed(IEnumerable<string> names)
    {
        var all = names.Select(n => n.Length > 160 ? n[..160] : n).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        return string.Join("; ", all.Take(5)) + (all.Count > 5 ? string.Create(CultureInfo.InvariantCulture, $"; and {all.Count - 5} more") : "");
    }
}
