using Cove.Data.Policy;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>The decision table for one rule on one segment, without a database.</summary>
public sealed class PolicyJudgeTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private const string Hybrid = "X25519MLKEM768";

    private static PolicyRule Rule(int minimum = 3, string completion = "endpointConfirmed", int? freshness = null, string purpose = CryptoFunction.KeyEstablishment, params string[] accepted) => new()
    {
        Key = "r",
        Title = "t",
        Purpose = purpose,
        AcceptedAlgorithms = accepted.Length == 0 ? [Hybrid] : accepted,
        MinimumSamples = minimum,
        RequiredCompletion = completion,
        FreshnessHours = freshness,
    };

    private static Sample Flow(string? group, string completion = HandshakeCompletion.EndpointConfirmed, int hoursBeforeEnd = 2, string? signature = null, bool conflicted = false) =>
        new(Guid.NewGuid(), Guid.Empty, "clients", "release", End.AddHours(-hoursBeforeEnd), group,
            group is null ? CryptoClass.Unknown : group == Hybrid ? CryptoClass.Hybrid : CryptoClass.Classical, completion, signature, conflicted);

    [Fact]
    public void Enough_confirmed_accepted_samples_pass()
    {
        var (result, _, supporting, _, failing) = PolicyEvaluator.Judge(Rule(), [Flow(Hybrid), Flow(Hybrid), Flow(Hybrid)], End);
        Assert.Equal(AssessmentResult.Pass, result);
        Assert.Equal(3, supporting.Count);
        Assert.Empty(failing);
    }

    [Fact]
    public void A_deadline_that_passed_without_evidence_either_way_is_said_and_is_no_failure()
    {
        var rule = Rule() with { Deadline = new DateOnly(2026, 11, 30) };
        var (result, reason, _, _, _) = PolicyEvaluator.Judge(rule, [], End);
        Assert.Equal(AssessmentResult.InsufficientEvidence, result);
        Assert.StartsWith("Deadline passed, not proven. The rule had to be met by 2026-11-30.", PolicyEvaluator.WithDeadline(rule, result, reason, End), StringComparison.Ordinal);
        // Not on the last day, not without a deadline, and not where the evidence does decide.
        Assert.Equal(reason, PolicyEvaluator.WithDeadline(rule with { Deadline = new DateOnly(2026, 12, 2) }, result, reason, End));
        Assert.Equal(reason, PolicyEvaluator.WithDeadline(Rule(), result, reason, End));
        Assert.Equal("x", PolicyEvaluator.WithDeadline(rule, AssessmentResult.Fail, "x", End));
        Assert.Equal("x", PolicyEvaluator.WithDeadline(rule, AssessmentResult.Pass, "x", End));
    }

    [Fact]
    public void One_contradicting_selection_fails_however_many_accepted_samples_exist()
    {
        var (result, reason, _, _, failing) = PolicyEvaluator.Judge(Rule(), [Flow(Hybrid), Flow(Hybrid), Flow(Hybrid), Flow("X25519")], End);
        Assert.Equal(AssessmentResult.Fail, result);
        Assert.Single(failing);
        Assert.Contains("X25519", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void One_and_many_are_written_as_people_say_them()
    {
        var one = PolicyEvaluator.Judge(Rule(), [Flow("X25519"), Flow(null), Flow(Hybrid)], End);
        Assert.Equal("3 connections were seen on this path step in the window; 1 of them uses a key exchange method the rule does not accept (X25519).", one.Reason);
        Assert.Equal(["1 connection shows no known key exchange method."], one.Gaps);
        var two = PolicyEvaluator.Judge(Rule(), [Flow("X25519"), Flow("X25519"), Flow(null), Flow(null)], End);
        Assert.Equal("4 connections were seen on this path step in the window; 2 of them use a key exchange method the rule does not accept (X25519).", two.Reason);
        Assert.Equal(["2 connections show no known key exchange method."], two.Gaps);
        Assert.StartsWith("The only connection seen on this path step in the window uses a ", PolicyEvaluator.Judge(Rule(), [Flow("X25519")], End).Reason, StringComparison.Ordinal);
        Assert.StartsWith("All 2 connections seen on this path step in the window use a ", PolicyEvaluator.Judge(Rule(), [Flow("X25519"), Flow("X25519")], End).Reason, StringComparison.Ordinal);
        // The whole counts a connection whose handshake failed, the part does not, and the gaps say so.
        var failed = PolicyEvaluator.Judge(Rule(), [Flow("X25519"), Flow("X25519", HandshakeCompletion.Failed)], End);
        Assert.StartsWith("2 connections were seen on this path step in the window; 1 of them uses a ", failed.Reason, StringComparison.Ordinal);
        Assert.Equal(["1 connection is among those seen but not held against the rule, because its handshake failed."], failed.Gaps);
        Assert.Equal("The rule needs 3 connections that meet it, and there is 1. Missing evidence is not a pass.", PolicyEvaluator.Judge(Rule(), [Flow(Hybrid)], End).Reason);
        Assert.Equal("1 accepted connection meets the rule (at least 1 required) and no connection contradicts it.", PolicyEvaluator.Judge(Rule(1), [Flow(Hybrid)], End).Reason);
        // No sentence leaves the choice to the reader, whatever the evidence is.
        Sample[] mixed = [Flow(Hybrid), Flow(Hybrid, HandshakeCompletion.Unconfirmed), Flow(Hybrid, hoursBeforeEnd: 50), Flow(null), Flow(Hybrid, conflicted: true)];
        var (_, reason, _, gaps, _) = PolicyEvaluator.Judge(Rule(freshness: 24), mixed, End);
        Assert.Equal(4, gaps.Count);
        Assert.All([reason, .. gaps], text => Assert.DoesNotContain("(s)", text, StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_or_unknown_evidence_is_never_a_pass()
    {
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(Rule(), [], End).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(Rule(), [Flow(null), Flow(null), Flow(null)], End).Result);
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(Rule(), [Flow(Hybrid), Flow(Hybrid)], End).Result);
    }

    [Fact]
    public void Unconfirmed_accepted_selections_do_not_count_when_confirmation_is_required()
    {
        Sample[] rows = [Flow(Hybrid, HandshakeCompletion.Unconfirmed), Flow(Hybrid, HandshakeCompletion.Unconfirmed), Flow(Hybrid, HandshakeCompletion.Unconfirmed)];
        var strict = PolicyEvaluator.Judge(Rule(), rows, End);
        Assert.Equal(AssessmentResult.InsufficientEvidence, strict.Result);
        Assert.Contains(strict.Gaps, g => g.Contains("not confirmed as completed", StringComparison.Ordinal));
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(Rule(completion: "any"), rows, End).Result);
    }

    [Fact]
    public void Stale_samples_do_not_satisfy_a_freshness_limit()
    {
        Sample[] rows = [Flow(Hybrid, hoursBeforeEnd: 100), Flow(Hybrid, hoursBeforeEnd: 100), Flow(Hybrid, hoursBeforeEnd: 1)];
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(Rule(freshness: 72), rows, End).Result);
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(Rule(), rows, End).Result);
    }

    [Fact]
    public void Classification_alone_does_not_make_an_algorithm_acceptable()
    {
        // Another hybrid group is still hybrid, but the rule names the accepted algorithm.
        var other = new Sample(Guid.NewGuid(), Guid.Empty, "clients", "release", End.AddHours(-1), "SecP256r1MLKEM768", CryptoClass.Hybrid, HandshakeCompletion.EndpointConfirmed, null);
        Assert.Equal(AssessmentResult.Fail, PolicyEvaluator.Judge(Rule(minimum: 1), [other], End).Result);
    }

    [Fact]
    public void Authentication_is_judged_on_its_own_evidence()
    {
        var rule = Rule(minimum: 1, purpose: CryptoFunction.HandshakeAuthentication, accepted: "ML-DSA-65");
        // A hybrid key exchange says nothing about the signature.
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(rule, [Flow(Hybrid)], End).Result);
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(rule, [Flow(Hybrid, signature: "ML-DSA-65")], End).Result);
        Assert.Equal(AssessmentResult.Fail, PolicyEvaluator.Judge(rule, [Flow(Hybrid, signature: "rsa_pss_rsae_sha256")], End).Result);
    }

    [Theory]
    [InlineData("mldsa65", AssessmentResult.Pass)]
    [InlineData("0x0905", AssessmentResult.Pass)]
    [InlineData("2.16.840.1.101.3.4.3.18", AssessmentResult.Pass)]
    [InlineData("0x0904", AssessmentResult.Fail)]
    [InlineData("0x0804", AssessmentResult.Fail)]
    public void A_signature_is_compared_by_what_it_is_and_not_by_its_spelling(string reported, string expected)
    {
        var rule = Rule(minimum: 1, purpose: CryptoFunction.HandshakeAuthentication, accepted: "ML-DSA-65");
        Assert.Equal(expected, PolicyEvaluator.Judge(rule, [Flow(Hybrid, signature: reported)], End).Result);
    }

    [Fact]
    public void A_code_point_the_registry_knows_is_named_before_it_is_judged()
    {
        var signed = Rule(minimum: 1, purpose: CryptoFunction.HandshakeAuthentication, accepted: "ML-DSA-65");
        Assert.Contains("(rsa_pss_rsae_sha256)", PolicyEvaluator.Judge(signed, [Flow(Hybrid, signature: "0x0804")], End).Reason, StringComparison.Ordinal);
        Assert.Contains("(0xFE00)", PolicyEvaluator.Judge(signed, [Flow(Hybrid, signature: "0xFE00")], End).Reason, StringComparison.Ordinal);
        // The same for a group that a source reports only by number, as an ID or in place of the name.
        var byId = Flow(null) with { KeyClass = CryptoClass.Hybrid, SelectedGroupId = "0x11EC" };
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(Rule(minimum: 1), [byId], End).Result);
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(Rule(minimum: 1), [Flow("0x11EC")], End).Result);
        Assert.Contains("(x25519)", PolicyEvaluator.Judge(Rule(minimum: 1), [Flow("0x001D")], End).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cipher_suite_that_proves_a_classical_key_exchange_fails_a_quantum_safe_rule()
    {
        static Sample Suite(string name) => Flow(null) with { KeyClass = CryptoClass.Classical, CipherSuite = name };
        var (result, reason, _, _, _) = PolicyEvaluator.Judge(Rule(minimum: 1), [Suite("TLS_RSA_WITH_AES_128_CBC_SHA")], End);
        Assert.Equal(AssessmentResult.Fail, result);
        Assert.Contains("RSA key transport", reason, StringComparison.Ordinal);
        Assert.Equal(AssessmentResult.Fail, PolicyEvaluator.Judge(Rule(minimum: 1), [Suite("ECDHE-RSA-AES128-SHA")], End).Result);
        // A rule that also accepts a curve cannot be failed by "ECDHE" alone: the curve may be that one. RSA is never it.
        var curve = Rule(minimum: 1, accepted: [Hybrid, "secp256r1"]);
        Assert.Equal(AssessmentResult.InsufficientEvidence, PolicyEvaluator.Judge(curve, [Suite("ECDHE-RSA-AES128-SHA")], End).Result);
        Assert.Equal(AssessmentResult.Fail, PolicyEvaluator.Judge(curve, [Suite("AES128-SHA")], End).Result);
    }

    [Fact]
    public void Conflicting_content_blocks_a_pass_but_clean_contradicting_evidence_still_fails()
    {
        var conflict = PolicyEvaluator.Judge(Rule(), [Flow(Hybrid), Flow(Hybrid), Flow(Hybrid), Flow("X25519", conflicted: true)], End);
        Assert.Equal(AssessmentResult.ConflictingEvidence, conflict.Result);
        Assert.Empty(conflict.Failing);
        Assert.Equal(AssessmentResult.Fail, PolicyEvaluator.Judge(Rule(), [Flow(Hybrid, conflicted: true), Flow("X25519")], End).Result);
    }

    [Fact]
    public void A_failed_handshake_is_not_counted_as_a_contradiction()
    {
        Assert.Equal(AssessmentResult.Pass, PolicyEvaluator.Judge(Rule(minimum: 1), [Flow(Hybrid), Flow("X25519", HandshakeCompletion.Failed)], End).Result);
    }

    [Fact]
    public void Rule_documents_are_validated_as_data()
    {
        var ok = PolicyRuleSet.Parse("""{"schema":"cove.policy-rules/1","rules":[{"key":"a","title":"A","purpose":"keyEstablishment","acceptedAlgorithms":["X25519MLKEM768"]}]}""");
        Assert.Single(ok.Rules);
        Assert.Throws<WorkflowException>(() => PolicyRuleSet.Parse("""{"schema":"cove.policy-rules/1","rules":[{"key":"a","title":"A","purpose":"keyEstablishment","acceptedAlgorithms":["x"],"script":"1+1"}]}"""));
        Assert.Throws<WorkflowException>(() => PolicyRuleSet.Parse("""{"schema":"cove.policy-rules/1","rules":[]}"""));
        Assert.Throws<WorkflowException>(() => PolicyRuleSet.Parse("""{"schema":"cove.policy-rules/1","rules":[{"key":"a","title":"A","purpose":"dataProtection","acceptedAlgorithms":["x"]}]}"""));
    }
}
