using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CertificateFiles;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.CertificateFiles;

/// <summary>Certificates and keys here are made in memory for the test. No key is written to the repository.</summary>
public class CertificateBundleAdapterTests
{
    private static readonly CertificateBundleAdapter Adapter = new();
    private static readonly string Bundle = File.ReadAllText(Repo.Fixture("certificates/bundle.crt"));
    private static readonly DateTimeOffset From = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static X509Certificate2 Make(string subject, AsymmetricAlgorithm key, Action<CertificateRequest>? change = null)
    {
        var request = key is RSA rsa ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA384);
        change?.Invoke(request);
        return request.CreateSelfSigned(From, From.AddYears(1));
    }

    /// <summary>A certificate whose key and signature algorithm are only an identifier here, with made-up bytes behind it.</summary>
    private sealed class MadeUpSignature(string oid) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence()) writer.WriteObjectIdentifier(oid);
            return writer.Encode();
        }
        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => new byte[64];
        protected override PublicKey BuildPublicKey() => new(new Oid(oid), null, new AsnEncodedData(new byte[1952]));
    }

    private static byte[] WithAlgorithm(string oid)
    {
        var generator = new MadeUpSignature(oid);
        var name = new X500DistinguishedName("CN=pq.example.test");
        using var certificate = new CertificateRequest(name, generator.PublicKey, HashAlgorithmName.SHA256).Create(name, generator, From, From.AddYears(1), [1, 2, 3]);
        return certificate.RawData;
    }

    private static string Pem(byte[] der) => PemEncoding.WriteString("CERTIFICATE", der);
    private static Task<List<AdapterRow>> Read(byte[] file) => Adapter.ReadAll(new MemoryStream(file));

    private static async Task AssertPrivateKeyRefused(byte[] file)
    {
        var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(file));
        Assert.Equal((ErrorCodes.ProhibitedContent, "This file contains a private key. Private keys are never accepted. Export certificates only."), (refused.Code, refused.Message));
    }

    [Fact]
    public async Task Every_certificate_of_a_bundle_becomes_public_metadata()
    {
        var rows = await Adapter.ReadText(Bundle);
        var records = rows.Select(r => Assert.IsType<CertificateRecord>(r.Record)).ToList();
        Assert.Equal(2, records.Count);
        var leaf = records[0];
        Assert.Equal(("bundle.example.test", "Synthetic Bundle CA", "1001"), (leaf.SubjectCommonName, leaf.IssuerCommonName, leaf.SerialNumber));
        Assert.Equal(["bundle.example.test", "www.bundle.example.test", "192.0.2.44"], leaf.SubjectAlternativeNames);
        Assert.Equal(("ECDSA", 256, "P-256", "sha256WithRSAEncryption"), (leaf.SubjectKeyAlgorithm, leaf.SubjectKeyBits, leaf.SubjectKeyParameters, leaf.SignatureAlgorithm));
        Assert.Equal(("rsaEncryption", 3072, "sha256WithRSAEncryption"), (records[1].SubjectKeyAlgorithm, records[1].SubjectKeyBits, records[1].SignatureAlgorithm));
        using var direct = X509Certificate2.CreateFromPem(Bundle);
        Assert.Equal(direct.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), leaf.Sha256);
        Assert.Equal((direct.NotBefore.ToUniversalTime(), direct.NotAfter.ToUniversalTime()), (leaf.NotBefore!.Value.UtcDateTime, leaf.NotAfter!.Value.UtcDateTime));
        Assert.All(records, r =>
        {
            Assert.Equal(("declared", EvidenceState.Declared), (r.Origin, r.EvidenceState));
            // The file has no export time, and COVE does not make one up.
            Assert.Null(r.ObservedAt);
            Assert.Contains(r.Uncertainty, u => u.StartsWith("observedAt:", StringComparison.Ordinal));
            Assert.Contains(r.Uncertainty, u => u.StartsWith("binding:", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task One_der_certificate_and_a_windows_unicode_export_are_read_the_same_way()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var certificate = Make("CN=der.example.test", key);
        var der = (await Read(certificate.RawData)).Single<CertificateRecord>();
        Assert.Equal(("der.example.test", 384, "ecdsa-with-SHA384"), (der.SubjectCommonName, der.SubjectKeyBits, der.SignatureAlgorithm));
        var unicode = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Pem(certificate.RawData))).ToArray();
        Assert.Equal(der.ContentDigest, (await Read(unicode)).Single<CertificateRecord>().ContentDigest);
    }

    [Theory]
    [InlineData("2.16.840.1.101.3.4.3.18", "ML-DSA-65")]
    [InlineData("2.16.840.1.101.3.4.3.20", "SLH-DSA-SHA2-128s")]
    [InlineData("2.16.840.1.101.3.4.3.31", "SLH-DSA-SHAKE-256f")]
    [InlineData("1.3.6.1.5.5.7.6.45", "MLDSA65-ECDSA-P256-SHA512")]
    [InlineData("1.3.9999.1.2", "1.3.9999.1.2")]
    public async Task An_algorithm_the_platform_cannot_use_is_still_recorded(string oid, string name)
    {
        var record = (await Read(WithAlgorithm(oid))).Single<CertificateRecord>();
        Assert.Equal((name, name, null), (record.SubjectKeyAlgorithm, record.SignatureAlgorithm, record.SubjectKeyBits));
        Assert.Contains(record.Uncertainty, u => u.StartsWith("subjectKeyBits:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Any_private_key_refuses_the_whole_file()
    {
        using var rsa = RSA.Create(2048);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Make("CN=key.example.test", rsa);
        var good = Pem(certificate.RawData) + "\n";
        var protection = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1);
        foreach (var pem in new[] { rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportRSAPrivateKeyPem(), ec.ExportECPrivateKeyPem(), rsa.ExportEncryptedPkcs8PrivateKeyPem("test", protection) })
        {
            await AssertPrivateKeyRefused(Encoding.ASCII.GetBytes(good + pem));
            await AssertPrivateKeyRefused(Encoding.ASCII.GetBytes(pem + "\n" + good));
            // Cut off, so that only the end line of the key is left.
            await AssertPrivateKeyRefused(Encoding.ASCII.GetBytes(pem[40..] + "\n" + good));
            await AssertPrivateKeyRefused([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(good + pem)]);
        }
        foreach (var der in new[] { rsa.ExportPkcs8PrivateKey(), rsa.ExportRSAPrivateKey(), ec.ExportECPrivateKey(), rsa.ExportEncryptedPkcs8PrivateKey("test", protection), certificate.Export(X509ContentType.Pkcs12, "test") })
        {
            await AssertPrivateKeyRefused(der);
            await AssertPrivateKeyRefused([.. certificate.RawData, .. der]);
            // Under a label that claims it is a certificate.
            await AssertPrivateKeyRefused(Encoding.ASCII.GetBytes(good + Pem(der)));
        }
        // No row is given out before the key is found, even when the certificates come first.
        var rows = 0;
        await Assert.ThrowsAsync<AdapterDocumentException>(async () =>
        {
            await foreach (var _ in Adapter.ReadAsync(new MemoryStream(Encoding.ASCII.GetBytes(good + ec.ExportPkcs8PrivateKeyPem())), Adapters.Manifest(), AdapterLimits.Default)) rows++;
        });
        Assert.Equal(0, rows);
    }

    [Fact]
    public async Task A_public_key_is_not_taken_for_a_private_one()
    {
        using var rsa = RSA.Create(2048);
        foreach (var pem in new[] { rsa.ExportRSAPublicKeyPem(), rsa.ExportSubjectPublicKeyInfoPem() })
        {
            var rows = await Adapter.ReadText(Bundle + pem);
            Assert.Equal((2, ErrorCodes.InvalidValue), (rows.Count(r => r.Record is not null), rows[2].Rejection!.Code));
        }
    }

    [Fact]
    public async Task A_damaged_certificate_is_one_rejected_row_and_the_others_load()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Make("CN=one.example.test", key);
        using var crowded = Make("CN=two.example.test", key, r =>
        {
            var names = new SubjectAlternativeNameBuilder();
            for (var i = 0; i < 201; i++) names.AddDnsName($"n{i}.example.test");
            r.CertificateExtensions.Add(names.Build());
        });
        using var longName = Make("CN=" + new string('a', 500), key);
        var good = Pem(certificate.RawData);
        string[] blocks =
        [
            good,
            "-----BEGIN CERTIFICATE-----\nnot base64!\n-----END CERTIFICATE-----",
            Pem([0x30, 0x03, 0x02, 0x02, 0x01]),
            Pem(certificate.RawData[..^20]),
            Pem([.. certificate.RawData, 0]),
            Pem(crowded.RawData),
            Pem(longName.RawData),
            PemEncoding.WriteString("CERTIFICATE", new byte[600_000]),
            good[..^30],
            good,
        ];
        var rows = await Adapter.ReadText(string.Join('\n', blocks));
        Assert.Equal([null, ErrorCodes.MalformedRow, ErrorCodes.MalformedRow, ErrorCodes.MalformedRow, ErrorCodes.MalformedRow, ErrorCodes.LimitExceeded, ErrorCodes.LimitExceeded, ErrorCodes.LimitExceeded, ErrorCodes.MalformedRow, null],
            rows.Select(r => r.Rejection?.Code));
        Assert.Equal("certificate:2", rows[1].RowLocator);
    }

    [Fact]
    public async Task Other_content_and_the_document_limits_are_refused()
    {
        var junk = new byte[4096];
        new Random(5).NextBytes(junk);
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Read(junk)));
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadText("hello")));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(Bundle, limits: AdapterLimits.Default with { MaxBytes = 100 })));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => Adapter.ReadText(Bundle, limits: AdapterLimits.Default with { MaxRecords = 1 })));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(Bundle, Adapters.Manifest() with { ExpectedRecords = 3 })));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(Bundle, Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) })));
    }

    [Fact]
    public async Task Damaged_certificates_never_fail_in_an_unplanned_way()
    {
        using var source = X509Certificate2.CreateFromPem(Bundle);
        var random = new Random(3);
        for (var i = 0; i < 3000; i++)
        {
            var der = (byte[])source.RawData.Clone();
            for (var n = 0; n < 1 + i % 3; n++) der[random.Next(der.Length)] = (byte)random.Next(256);
            try { await Read(Encoding.ASCII.GetBytes(Pem(der))); }
            catch (AdapterDocumentException) { }
        }
    }

    [Fact]
    public async Task Reading_again_gives_the_same_revisions_and_a_resumed_read_skips_what_was_read()
    {
        var all = await Adapter.ReadText(Bundle);
        Assert.Equal(all.Select(r => (r.Record!.NativeKey, r.Record.SourceRevision, r.Record.ContentDigest)), (await Adapter.ReadText(Bundle)).Select(r => (r.Record!.NativeKey, r.Record.SourceRevision, r.Record.ContentDigest)));
        Assert.Equal(1, Assert.Single(await Adapter.ReadText(Bundle, resumeAfter: 0)).Offset);
    }

    [Fact]
    public void Descriptor_says_what_the_adapter_does()
    {
        var descriptor = Adapter.Describe();
        Assert.Equal(("x509.certificate-bundle", "1.0.0", "none"), (descriptor.Kind, descriptor.AdapterVersion, descriptor.DeletionSemantics));
        Assert.Equal([RecordKinds.Certificate], descriptor.RecordKinds);
        Assert.Equal([EvidenceState.Declared], descriptor.EvidenceStates);
    }
}
