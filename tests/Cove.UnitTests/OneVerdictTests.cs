using System.IO.Compression;
using System.Text;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>One algorithm has one verdict: for a server, a certificate, a goal, a rule, a code review and a list of cryptography.</summary>
public sealed class OneVerdictTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ML-DSA-65", true)]
    [InlineData("SLH-DSA-SHA2-128s", true)]
    [InlineData("MLDSA65-ECDSA-P256-SHA512", true)]
    [InlineData("ssh-mldsa44-ed25519", true)]
    [InlineData("LMS", true)]
    [InlineData("dilithium3", false)]
    [InlineData("Dilithium2", false)]
    [InlineData("p256_dilithium2", false)]
    [InlineData("SPHINCS+-SHA2-128f-simple", false)]
    [InlineData("Rainbow-I-Classic", false)]
    [InlineData("RSA", false)]
    [InlineData("Ed25519", false)]
    [InlineData("example-signature", null)]
    [InlineData("1.3.6.1.5.5.7.6.36", null)]
    public void A_signature_has_one_verdict_on_every_page(string name, bool? safe)
    {
        var read = AlgorithmRegistry.ClassifySignature(name);
        Assert.Equal(safe, Is(AlgorithmRegistry.Verdict(read.Classification, read.Weakness is not null)));
        // A certificate, on Certificates and Home, in a goal and in a list of cryptography.
        Assert.Equal(safe switch { true => GoalState.Done, false => GoalState.NotDone, null => GoalState.NotKnown }, GoalProgress.Certificate(read, read));
        Assert.Equal(safe, Is(Cbom.OfCertificate(read, read)));
        // A rule that lets no classical certificate live past a date.
        var certificate = new Certificate { Sha256 = "a", Origin = "observed", EvidenceState = "observed", SubjectKeyAlgorithm = name, SignatureAlgorithm = name, NotAfter = End.AddYears(30) };
        Sample sample = new(Guid.Empty, Guid.Empty, null, null, End, null, CryptoClass.Unknown, HandshakeCompletion.EndpointConfirmed, null) { Certificate = certificate, Other = new(EvidenceItem.Certificate, Guid.NewGuid(), "c", "a") };
        var rule = PolicyTemplates.Find("nist-ir-8547")!.Rules.Rules.Single(r => r.Key == "certificate-signature");
        Assert.Equal(safe switch { true => AssessmentResult.Pass, false => AssessmentResult.Fail, null => AssessmentResult.InsufficientEvidence }, PolicyChecks.Judge(rule, [], [sample], End).Result);
        // The code that calls for it.
        var found = Assert.Single(Scan("a.java", $"Signature.getInstance(\"{name}\");"));
        InCode(found, safe);
    }

    [Theory]
    [InlineData("ML-KEM-768", true)]
    [InlineData("X25519MLKEM768", true)]
    [InlineData("sntrup761x25519-sha512", true)]
    [InlineData("Classic-McEliece-348864", true)]
    [InlineData("Kyber768", false)]
    [InlineData("X25519Kyber768Draft00", false)]
    [InlineData("SIKE-p434", false)]
    [InlineData("X25519", false)]
    [InlineData("ECIES", false)]
    [InlineData("example-exchange", null)]
    public void A_key_exchange_has_one_verdict_on_every_page(string name, bool? safe)
    {
        var read = AlgorithmRegistry.ClassifyKeyExchange(name);
        var verdict = AlgorithmRegistry.Verdict(read.Classification, read.Weakness is not null);
        Assert.Equal(safe, Is(verdict));
        Assert.Equal(safe switch { true => Protection.QuantumSafe, false => Protection.NotQuantumSafe, null => Protection.Unreadable }, Protection.Of(verdict, "TLS"));
        Assert.Equal(safe == true, ScopeQueries.StandardOf([name]) is "nist" or "other");
        InCode(Assert.Single(Scan("a.java", $"KeyAgreement.getInstance(\"{name}\");")), safe);
    }

    private static bool? Is(string verdict) => verdict switch { CryptoClass.Hybrid or CryptoClass.PostQuantum => true, CryptoClass.Classical => false, _ => null };

    /// <summary>A review and a list have two words for what is not safe: "Not quantum-safe" and "Weak today". Neither is ever quantum-safe, and both come with advice.</summary>
    private static void InCode(CodeFinding found, bool? safe)
    {
        var rank = Cbom.Rank(found.Classification, found.Weakness is not null);
        Assert.Equal(safe, rank switch { 3 => true, 0 or 1 => false, _ => null });
        Assert.Equal(safe == true, CodeAdvice.For(found) == CodeDirection.None);
        var asset = Assert.Single(CodeBom.AssetsOf([found], f => f));
        Assert.Equal(rank, Cbom.Rank(asset.Classification, asset.Weak));
    }

    private static IReadOnlyList<CodeFinding> Scan(string name, string text)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry(name).Open())
            entry.Write(Encoding.UTF8.GetBytes(text));
        stream.Position = 0;
        return CodeScanner.Scan(stream, new CodeScanOptions(), CodeScanSource.Upload, null).Findings;
    }
}
