using Cove.Data.Policy;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>The starting points shipped with COVE: they are valid rules, they say where they come from, and they judge as that source reads.</summary>
public sealed class PolicyTemplateTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    private static string Result(string template, string rule, Sample[] flows, params Sample[] standing)
    {
        var r = PolicyTemplates.Find(template)!.Rules.Rules.Single(x => x.Key == rule);
        return PolicyPurposes.IsBeyondHandshake(r.Purpose) ? PolicyChecks.Judge(r, flows, standing, End).Result : PolicyEvaluator.Judge(r, flows, End).Result;
    }

    private static Sample Flow(string group, string? signature, string version, string cipher) =>
        new(Guid.NewGuid(), Guid.Empty, null, null, End.AddHours(-1), group, AlgorithmRegistry.ClassifyGroup(group).Classification, HandshakeCompletion.EndpointConfirmed, signature, false, null, cipher, "TLS", version);

    private static Sample Cert(string key, int? bits, string signature, int until)
    {
        var c = new Certificate { Sha256 = Guid.NewGuid().ToString("N"), Origin = "observed", EvidenceState = "observed", SubjectKeyAlgorithm = key, SubjectKeyBits = bits, SignatureAlgorithm = signature, NotAfter = new(until, 6, 1, 0, 0, 0, TimeSpan.Zero) };
        return new(Guid.Empty, Guid.Empty, null, null, End.AddHours(-1), null, CryptoClass.Unknown, HandshakeCompletion.EndpointConfirmed, null) { Certificate = c, Other = new(EvidenceItem.Certificate, c.Id, "c", c.Sha256) };
    }

    [Fact]
    public void Every_template_is_valid_dated_and_sourced()
    {
        Assert.Equal(["cnsa-2.0", "nist-ir-8547"], PolicyTemplates.All.Select(t => t.Key));
        Assert.All(PolicyTemplates.All, t =>
        {
            Assert.Empty(t.Rules.Validate());
            Assert.Contains(t.Sources, s => s is { Read: true, ReadOn: not null, Published: not null });
            Assert.All(t.Sources, s => Assert.Equal(s.Read, s.ReadOn is not null));
            // The console says it once above the list. A draft leaves that page, so it carries the sentence itself.
            Assert.DoesNotContain("not advice", t.Notice, StringComparison.Ordinal);
            Assert.Contains("It is not advice, and meeting it is not a statement of compliance.", PolicyTemplates.Reasoning(t), StringComparison.Ordinal);
            Assert.Contains("2026-12-24", t.Notice, StringComparison.Ordinal);
            // These end up in the columns of the draft, which cut a longer text off.
            Assert.InRange((t.Notice + " " + t.Summary).Length, 1, 2000);
            Assert.InRange(PolicyTemplates.Reasoning(t).Length, 1, 4000);
            Assert.All(t.Rules.Rules, r => Assert.All(r.AcceptedAlgorithms, a => Assert.True(
                r.Purpose == CryptoFunction.DataProtection ? AlgorithmRegistry.IsCipherName(a)
                : AlgorithmRegistry.IsPqSelection((r.Purpose == CryptoFunction.KeyEstablishment ? AlgorithmRegistry.ClassifyGroup(a) : AlgorithmRegistry.ClassifySignature(a)).Classification), $"{t.Key}/{r.Key}: {a}")));
        });
    }

    [Fact]
    public void A_date_that_was_not_verified_decides_nothing()
    {
        var cnsa = PolicyTemplates.Find("cnsa-2.0")!;
        Assert.Contains(cnsa.Statements, s => !s.Verified);
        Assert.All(cnsa.Rules.Rules, r => Assert.True(r.Deadline is null && r.NoClassicalAfter is null));
        foreach (var open in cnsa.Statements.Where(s => !s.Verified)) Assert.Contains(open.Text, PolicyTemplates.Reasoning(cnsa), StringComparison.Ordinal);
        Assert.DoesNotContain(PolicyTemplates.Find("nist-ir-8547")!.Statements, s => !s.Verified);
    }

    [Theory]
    // A connection of today: hybrid key exchange, RSA identity, AES-128.
    [InlineData("nist-ir-8547", "key-exchange", "X25519MLKEM768", AssessmentResult.Pass)]
    [InlineData("nist-ir-8547", "key-exchange", "x25519", AssessmentResult.Fail)]
    [InlineData("nist-ir-8547", "key-exchange", "sntrup761x25519-sha512", AssessmentResult.Fail)]
    [InlineData("nist-ir-8547", "handshake-signature", "X25519MLKEM768", AssessmentResult.Fail)]
    [InlineData("nist-ir-8547", "cipher-strength", "X25519MLKEM768", AssessmentResult.Pass)]
    [InlineData("cnsa-2.0", "key-exchange", "X25519MLKEM768", AssessmentResult.Fail)]
    [InlineData("cnsa-2.0", "key-exchange", "SecP384r1MLKEM1024", AssessmentResult.Fail)]
    [InlineData("cnsa-2.0", "key-exchange", "MLKEM1024", AssessmentResult.Pass)]
    [InlineData("cnsa-2.0", "tls-version", "MLKEM1024", AssessmentResult.Pass)]
    [InlineData("cnsa-2.0", "cipher-strength", "MLKEM1024", AssessmentResult.Fail)]
    public void A_connection_of_today_is_judged_as_the_source_reads(string template, string rule, string group, string expected) =>
        Assert.Equal(expected, Result(template, rule, [Flow(group, "rsa_pss_rsae_sha256", "1.3", "TLS_AES_128_GCM_SHA256")]));

    [Fact]
    public void A_connection_that_follows_cnsa_passes_every_rule_of_it()
    {
        var flow = Flow("MLKEM1024", "0x0906", "1.3", "TLS_AES_256_GCM_SHA384");
        var certificate = Cert("ML-DSA-87", null, "2.16.840.1.101.3.4.3.19", 2045);
        Assert.All(PolicyTemplates.Find("cnsa-2.0")!.Rules.Rules, r => Assert.Equal(AssessmentResult.Pass, Result("cnsa-2.0", r.Key, [flow], certificate)));
        Assert.All(PolicyTemplates.Find("nist-ir-8547")!.Rules.Rules, r => Assert.Equal(AssessmentResult.Pass, Result("nist-ir-8547", r.Key, [flow], certificate)));
    }

    [Theory]
    [InlineData(2027, AssessmentResult.Pass)]
    [InlineData(2045, AssessmentResult.Fail)]
    public void Nist_lets_a_classical_certificate_end_in_time_and_cnsa_does_not_wait(int until, string expected)
    {
        var certificate = Cert("RSA", 2048, "sha256WithRSAEncryption", until);
        foreach (var rule in new[] { "certificate-key", "certificate-signature" })
        {
            Assert.Equal(expected, Result("nist-ir-8547", rule, [], certificate));
            Assert.Equal(AssessmentResult.Fail, Result("cnsa-2.0", rule, [], certificate));
        }
        Assert.Equal(AssessmentResult.Fail, Result("cnsa-2.0", "tls-version", [Flow("x25519", null, "1.2", "ECDHE-RSA-AES256-GCM-SHA384")]));
        Assert.Equal(AssessmentResult.Fail, Result("nist-ir-8547", "cipher-strength", [Flow("x25519", null, "1.2", "ECDHE-RSA-DES-CBC3-SHA")]));
        Assert.Equal(AssessmentResult.InsufficientEvidence, Result("nist-ir-8547", "certificate-key", []));
    }
}
