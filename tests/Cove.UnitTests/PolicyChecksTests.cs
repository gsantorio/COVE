using Cove.Data.Policy;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>Certificates, TLS versions and ciphers: what a rule may say, and what the evidence then comes to.</summary>
public sealed class PolicyChecksTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    private static PolicyRule Rule(string purpose, params string[] accepted) => new() { Key = "r", Title = "t", Purpose = purpose, AcceptedAlgorithms = accepted };
    private static readonly PolicyRule Tls13 = Rule(CryptoFunction.ProtocolVersion) with { MinimumVersion = "TLS 1.3" };
    private static readonly PolicyRule Bits256 = Rule(CryptoFunction.DataProtection) with { MinimumStrengthBits = 256 };
    private static readonly PolicyRule Until2035 = Rule(CryptoFunction.CertificateSubjectKey) with { NoClassicalAfter = new DateOnly(2035, 12, 31) };

    private static Sample Flow(string? version = null, string? cipher = null, string completion = HandshakeCompletion.EndpointConfirmed, string? protocol = "TLS", bool conflicted = false) =>
        new(Guid.NewGuid(), Guid.Empty, "clients", "1.0", End.AddHours(-2), null, CryptoClass.Unknown, completion, null, conflicted, null, cipher, protocol, version);

    private static Sample Cert(string? key = "RSA", int? bits = 2048, string? signature = "sha256WithRSAEncryption", string? until = "2045-01-01", params Guid[] shownBy)
    {
        var c = new Certificate { Sha256 = Guid.NewGuid().ToString("N"), Origin = "observed", EvidenceState = "observed", SubjectCommonName = "orders.example.test", SubjectKeyAlgorithm = key, SubjectKeyBits = bits, SignatureAlgorithm = signature, NotAfter = until is null ? null : DateTimeOffset.Parse(until + "T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture) };
        return new(Guid.Empty, Guid.Empty, null, null, End.AddHours(-1), null, CryptoClass.Unknown, HandshakeCompletion.EndpointConfirmed, null) { Certificate = c, Other = new(EvidenceItem.Certificate, c.Id, "orders.example.test", c.Sha256), ShownBy = shownBy };
    }

    private static Sample Scan(params string[] offered) =>
        new(Guid.Empty, Guid.Empty, null, null, End.AddHours(-1), null, CryptoClass.Unknown, HandshakeCompletion.Unconfirmed, null) { Offered = offered, Other = new(EvidenceItem.ScanResult, Guid.NewGuid(), "Scan") };

    private static PolicyChecks.Verdict Judge(PolicyRule rule, Sample[] flows, params Sample[] standing) => PolicyChecks.Judge(rule, flows, standing, End);

    [Theory]
    [InlineData("TLS", "1.3", "TLS 1.3")]
    [InlineData("TLS 1.3", null, "TLS 1.3")]
    [InlineData("TLSv1.2", "TLSv12", "TLS 1.2")]
    [InlineData(null, "TLSv13", "TLS 1.3")]
    [InlineData("TLSv1", null, "TLS 1.0")]
    [InlineData("SSLv3", null, "SSL 3.0")]
    [InlineData("TLS", "3.0", "SSL 3.0")]
    [InlineData("TLS", "0x0302", "TLS 1.1")]
    [InlineData("DTLS", "DTLSv12", "TLS 1.2")]
    [InlineData("SSH", "2.0", null)] // SSH counts its versions differently
    [InlineData(null, "1.3", null)] // of what?
    [InlineData("TLS", "9.9", null)]
    [InlineData("TLS", null, null)]
    public void A_tls_version_has_one_name(string? protocol, string? version, string? expected) => Assert.Equal(expected, AlgorithmRegistry.TlsVersion(protocol, version));

    [Theory]
    [InlineData("TLS_AES_256_GCM_SHA384", "AES-256-GCM", 256)]
    [InlineData("TLS_AES_128_GCM_SHA256", "AES-128-GCM", 128)]
    [InlineData("ECDHE-RSA-AES256-GCM-SHA384", "AES-256-GCM", 256)]
    [InlineData("TLS_CHACHA20_POLY1305_SHA256", "ChaCha20-Poly1305", 256)]
    [InlineData("TLS_RSA_WITH_3DES_EDE_CBC_SHA", "3DES-EDE-CBC", 112)]
    [InlineData("TLS_RSA_WITH_RC4_128_SHA", "RC4-128", 0)]
    [InlineData("TLS_RSA_WITH_NULL_SHA", "no encryption", 0)]
    [InlineData("aes256-gcm@openssh.com", "AES-256-GCM", 256)]
    [InlineData("AES-192", "AES-192-CBC", 192)]
    public void A_cipher_has_a_strength(string suite, string name, int bits) => Assert.Equal((name, bits), AlgorithmRegistry.StrengthOf(suite) is { } s ? (s.Name, s.Bits) : ("", -1));

    [Theory]
    [InlineData(null)]
    [InlineData("0x1302")]
    [InlineData("NEW_CIPHER")]
    public void A_cipher_that_is_not_known_has_none(string? suite) => Assert.Null(AlgorithmRegistry.StrengthOf(suite));

    [Theory]
    [InlineData("RSA", "rsaEncryption", 2048, true)]
    [InlineData("RSA", "RSA", 1024, false)] // too small for any new use
    [InlineData("RSA-3072", "RSA", 4096, true)]
    [InlineData("RSA-3072", "RSA", 2048, false)]
    [InlineData("RSA-3072", "RSA", null, null)]
    [InlineData("ECDSA-P384", "id-ecPublicKey", 384, true)]
    [InlineData("ECDSA-P384", "id-ecPublicKey", 256, false)]
    [InlineData("ECDSA", "ecdsa-with-SHA384", null, true)]
    [InlineData("RSA", "sha1WithRSAEncryption", null, false)]
    [InlineData("sha384WithRSAEncryption", "SHA384-RSA", null, true)]
    [InlineData("sha384WithRSAEncryption", "SHA256-RSA", null, false)]
    [InlineData("ML-DSA-87", "2.16.840.1.101.3.4.3.19", null, true)]
    [InlineData("ML-DSA-87", "mldsa65", null, false)]
    [InlineData("ML-DSA-87", "ML-DSA", null, null)]
    [InlineData("ML-DSA-87", "hash-ml-dsa-87-with-sha512", null, false)]
    [InlineData("ML-DSA", "ML-DSA-44", null, true)]
    [InlineData("ML-KEM-1024", "MLKEM1024", null, true)]
    [InlineData("Ed25519", "Ed448", null, false)]
    [InlineData("RSA", "ML-DSA-87", null, false)]
    [InlineData("RSA", "something-new", null, null)]
    [InlineData("RSA", null, null, null)]
    public void A_certificate_algorithm_is_accepted_refused_or_not_known(string accepted, string? actual, int? bits, bool? expected) =>
        Assert.Equal(expected, AlgorithmRegistry.AcceptsCertificateAlgorithm(accepted, actual, bits));

    [Fact]
    public void An_older_tls_version_fails_and_a_missing_one_is_not_known()
    {
        Assert.Equal(AssessmentResult.Pass, Judge(Tls13, [Flow("1.3"), Flow()]).Result);
        var failed = Judge(Tls13, [Flow("1.3"), Flow("1.2")]);
        Assert.Equal((AssessmentResult.Fail, 1), (failed.Result, failed.Failing.Count));
        Assert.Contains("TLS 1.2", failed.Reason, StringComparison.Ordinal);
        Assert.Equal([failed.Failing[0].FlowId], failed.Supporting);
        var silent = Judge(Tls13, [Flow(), Flow()]);
        Assert.Equal(AssessmentResult.InsufficientEvidence, silent.Result);
        Assert.Contains("2 connections do not show the TLS version.", silent.Gaps);
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Tls13, []).Result);
        // SSH has no TLS version to judge, and a handshake that failed used none.
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Tls13, [Flow("2.0", protocol: "SSH")]).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Tls13, [Flow("1.0", completion: HandshakeCompletion.Failed)]).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Tls13, [Flow("1.3", completion: HandshakeCompletion.Unconfirmed)]).Result);
        Assert.Equal(AssessmentResult.ConflictingEvidence, Judge(Tls13, [Flow("1.3"), Flow("1.3", conflicted: true)]).Result);
    }

    [Fact]
    public void A_scan_can_break_a_rule_and_never_prove_one()
    {
        var broken = Judge(Tls13, [Flow("1.3")], Scan("TLSv1.3", "TLSv1.0"));
        Assert.Equal(AssessmentResult.Fail, broken.Result);
        Assert.Contains("still accepts a TLS version the rule does not allow (TLS 1.0)", broken.Reason, StringComparison.Ordinal);
        Assert.Empty(broken.Supporting);
        Assert.Equal(EvidenceItem.ScanResult, Assert.Single(broken.Evidence).Kind);
        var offered = Judge(Tls13, [], Scan("TLSv1.3"));
        Assert.Equal(AssessmentResult.InsufficientEvidence, offered.Result);
        Assert.Contains(offered.Gaps, g => g.Contains("does not count toward a pass", StringComparison.Ordinal));
        // The lines of one inventory hold versions and ciphers. Each rule reads its own.
        Assert.Equal(AssessmentResult.Fail, Judge(Bits256, [Flow(cipher: "TLS_AES_256_GCM_SHA384")], Scan("TLSv1.3", "TLS_RSA_WITH_3DES_EDE_CBC_SHA")).Result);
    }

    [Fact]
    public void A_cipher_has_to_be_strong_enough_and_named_when_the_rule_names_one()
    {
        Assert.Equal(AssessmentResult.Pass, Judge(Bits256, [Flow(cipher: "TLS_CHACHA20_POLY1305_SHA256")]).Result);
        Assert.Equal(AssessmentResult.Fail, Judge(Bits256, [Flow(cipher: "TLS_AES_128_GCM_SHA256")]).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Bits256, [Flow(cipher: "0x1302")]).Result);
        var gcm = Bits256 with { AcceptedAlgorithms = ["AES-256-GCM"] };
        Assert.Equal(AssessmentResult.Pass, Judge(gcm, [Flow(cipher: "TLS_AES_256_GCM_SHA384")]).Result);
        Assert.Equal(AssessmentResult.Fail, Judge(gcm, [Flow(cipher: "TLS_CHACHA20_POLY1305_SHA256")]).Result);
        Assert.Equal(AssessmentResult.Fail, Judge(gcm, [Flow(cipher: "ECDHE-RSA-AES256-SHA384")]).Result);
        Assert.Equal(AssessmentResult.Pass, Judge(Rule(CryptoFunction.DataProtection, "AES-256"), [Flow(cipher: "ECDHE-RSA-AES256-SHA384")]).Result);
    }

    [Theory]
    [InlineData("RSA", "2045-01-01", AssessmentResult.Fail)] // the lab certificates that outlive their key
    [InlineData("RSA", "2035-12-31", AssessmentResult.Pass)]
    [InlineData("RSA", "2036-01-01", AssessmentResult.Fail)]
    [InlineData("ML-DSA-65", "2045-01-01", AssessmentResult.Pass)]
    [InlineData(null, "2030-01-01", AssessmentResult.Pass)] // gone in time, whatever its key
    [InlineData(null, "2045-01-01", AssessmentResult.InsufficientEvidence)]
    [InlineData("RSA", null, AssessmentResult.InsufficientEvidence)]
    public void A_classical_key_may_not_outlive_the_date(string? key, string? until, string expected) => Assert.Equal(expected, Judge(Until2035, [], Cert(key, null, until: until)).Result);

    [Fact]
    public void A_certificate_is_judged_once_and_names_the_connections_that_showed_it()
    {
        Guid[] shown = [Guid.NewGuid(), Guid.NewGuid()];
        var verdict = Judge(Until2035, [Flow("1.2"), Flow("1.3")], Cert(shownBy: shown), Cert(until: "2027-01-01"));
        Assert.Equal((AssessmentResult.Fail, 2, 1), (verdict.Result, verdict.Count, verdict.Failing.Count));
        Assert.Equal(shown, verdict.Supporting);
        Assert.Contains("orders.example.test (key RSA, 2048 bits, valid until 2045-01-01)", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(verdict.Gaps, g => g.StartsWith("2 connections show no certificate", StringComparison.Ordinal));
        Assert.Equal(EvidenceItem.Certificate, Assert.Single(verdict.Evidence).Kind);
        // One certificate that cannot be read could be the one that breaks the rule.
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Until2035, [], Cert(until: "2027-01-01"), Cert(until: null)).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, Judge(Until2035, [Flow("1.3")]).Result);
        Assert.Contains(PolicyChecks.Judge(Until2035, [], [], End, frozen: true).Gaps, g => g.Contains("snapshot", StringComparison.Ordinal));
    }

    [Fact]
    public void The_key_and_the_signature_of_a_certificate_are_separate_facts()
    {
        var mixed = Cert("ML-DSA-87", null, "sha256WithRSAEncryption");
        Assert.Equal(AssessmentResult.Pass, Judge(Rule(CryptoFunction.CertificateSubjectKey, "ML-DSA-87"), [], mixed).Result);
        Assert.Equal(AssessmentResult.Fail, Judge(Rule(CryptoFunction.IssuerSignature, "ML-DSA-87"), [], mixed).Result);
    }

    [Theory]
    [InlineData("""{"key":"a","title":"A","purpose":"protocolVersion","acceptedAlgorithms":[],"minimumVersion":"TLS 1.3"}""", null)]
    [InlineData("""{"key":"a","title":"A","purpose":"protocolVersion","acceptedAlgorithms":[]}""", "minimumVersion must be")]
    [InlineData("""{"key":"a","title":"A","purpose":"protocolVersion","acceptedAlgorithms":["TLS 1.3"],"minimumVersion":"TLS 1.3"}""", "must be empty")]
    [InlineData("""{"key":"a","title":"A","purpose":"dataProtection","acceptedAlgorithms":[],"minimumStrengthBits":256}""", null)]
    [InlineData("""{"key":"a","title":"A","purpose":"dataProtection","acceptedAlgorithms":[],"minimumStrengthBits":100}""", "128, 192 or 256")]
    [InlineData("""{"key":"a","title":"A","purpose":"dataProtection","acceptedAlgorithms":["AES-512"]}""", "The algorithm 'AES-512' is not known")]
    [InlineData("""{"key":"a","title":"A","purpose":"certificateSubjectKey","acceptedAlgorithms":[],"noClassicalAfter":"2035-12-31"}""", null)]
    [InlineData("""{"key":"a","title":"A","purpose":"issuerSignature","acceptedAlgorithms":[]}""", "or set noClassicalAfter")]
    [InlineData("""{"key":"a","title":"A","purpose":"certificateSubjectKey","acceptedAlgorithms":["ML-DAS-87"]}""", "The algorithm 'ML-DAS-87' is not known")]
    [InlineData("""{"key":"a","title":"A","purpose":"keyEstablishment","acceptedAlgorithms":[]}""", "between 1 and 100")]
    [InlineData("""{"key":"a","title":"A","purpose":"keyEstablishment","acceptedAlgorithms":["x25519"],"minimumVersion":"TLS 1.3"}""", "only for protocolVersion")]
    [InlineData("""{"key":"a","title":"A","purpose":"hash","acceptedAlgorithms":["SHA-384"]}""", "purpose must be")]
    public void A_rule_states_what_its_purpose_needs_and_nothing_without_effect(string rule, string? problem)
    {
        var json = $$"""{"schema":"cove.policy-rules/1","rules":[{{rule}}]}""";
        if (problem is null) Assert.Single(PolicyRuleSet.Parse(json).Rules);
        else Assert.Contains(problem, Assert.Throws<WorkflowException>(() => PolicyRuleSet.Parse(json)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_older_policy_is_stored_word_for_word_as_before()
    {
        const string Old = """{"schema":"cove.policy-rules/1","rules":[{"key":"kx","title":"Key exchange","family":"default","purpose":"keyEstablishment","scope":{},"acceptedAlgorithms":["X25519MLKEM768"],"requiredCompletion":"endpointConfirmed","minimumSamples":1,"deadline":"2026-01-31"}],"priorityOrder":["highValue"]}""";
        Assert.Equal(Old, System.Text.Json.JsonSerializer.Serialize(PolicyRuleSet.Parse(Old), PolicyRuleSet.Json));
    }
}
