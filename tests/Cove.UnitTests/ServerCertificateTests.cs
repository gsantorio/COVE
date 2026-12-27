using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Cove.Data.Tls;
using Cove.Testing;

namespace Cove.UnitTests;

public sealed partial class ServerCertificateTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly string[] Names = ["cove.example.test", "10.20.0.8"];
    private readonly ThrowawayAuthority _authority = new();
    private readonly string _request;
    public ServerCertificateTests()
    {
        var (key, pem) = ServerCertificates.MakeRequest(Names, new("Example Ltd", null, null, null, "US"), "ecdsa-p256");
        key.Dispose();
        _request = pem;
    }

    public void Dispose() => _authority.Dispose();

    private static ServerCertificates.Chain Check(string pem, params string[] wanted)
    {
        var given = ServerCertificates.Read(pem, ServerCertificates.MostText, ServerCertificates.MostInChain);
        return ServerCertificates.Check(given[0], given, wanted, Now);
    }

    private static string Refused(Action act) => Assert.Throws<CertificateRefusedException>(act).Code;

    [Theory]
    [InlineData("ecdsa-p256", "ECDSA_P256", false)]
    [InlineData("ecdsa-p384", "ECDSA_P384", false)]
    [InlineData("rsa-3072", "RSA", true)]
    public void A_request_asks_for_what_the_guide_says(string type, string oid, bool encipherment)
    {
        var (key, pem) = ServerCertificates.MakeRequest(Names, new("Example Ltd", "IT", "Springfield", "Ohio", "US"), type);
        using (key)
        {
            // Loading checks the signature that proves the key.
            var request = CertificateRequest.LoadSigningRequestPem(pem, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
            Assert.Equal("CN=cove.example.test, OU=IT, O=Example Ltd, L=Springfield, S=Ohio, C=US", request.SubjectName.Name);
            var names = new X509SubjectAlternativeNameExtension(request.CertificateExtensions.Single(e => e.Oid!.Value == "2.5.29.17").RawData);
            Assert.Equal(["cove.example.test"], names.EnumerateDnsNames());
            Assert.Equal(["10.20.0.8"], names.EnumerateIPAddresses().Select(a => a.ToString()));
            Assert.Equal(encipherment ? X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment : X509KeyUsageFlags.DigitalSignature, request.CertificateExtensions.OfType<X509KeyUsageExtension>().Single().KeyUsages);
            Assert.Equal([ServerCertificates.ServerAuthentication], request.CertificateExtensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value));
            Assert.DoesNotContain("PRIVATE", pem, StringComparison.Ordinal);
            Assert.Equal(oid switch { "RSA" => 3072, "ECDSA_P384" => 384, _ => 256 }, key.KeySize);
        }
    }

    [Theory]
    [InlineData("Cove.Example.TEST.", "cove.example.test")]
    [InlineData("cove", "cove")]
    [InlineData("*.example.test", "*.example.test")]
    [InlineData("münchen.example.test", "xn--mnchen-3ya.example.test")]
    [InlineData("10.20.0.8", "10.20.0.8")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("https://cove.example.test", null)]
    [InlineData("cove.example.test:443", null)]
    [InlineData("cove example", null)]
    [InlineData("10.20.0", null)]
    [InlineData("10.20.0.300", null)]
    [InlineData("*.*.example.test", null)]
    [InlineData("*.test", null)]
    [InlineData("-a.example.test", null)]
    [InlineData("a..b", null)]
    [InlineData("fe80::1%eth0", null)]
    [InlineData("a_b.example.test", null)]
    [InlineData("", null)]
    public void Names_are_host_names_or_addresses(string given, string? expected) => Assert.Equal(expected, ServerCertificates.HostName(given));

    [Fact]
    public void A_good_certificate_is_taken_and_its_chain_put_in_order()
    {
        var signed = _authority.Sign(_request);
        var inOrder = Check(signed + _authority.ChainPem, Names);
        Assert.Empty(inOrder.Notes);
        Assert.Equal(["Example Issuing", "Example Root"], inOrder.Others.Select(c => ServerCertificates.Name(c.SubjectName)));
        Assert.Equal(inOrder.ToPem(), Check(signed + _authority.Root.ExportCertificatePem() + "\n" + _authority.Issuing.ExportCertificatePem(), Names).ToPem());
        // Without the root, and without any chain: taken, and said.
        Assert.Contains("\"Example Root\"", Assert.Single(Check(signed + _authority.Issuing.ExportCertificatePem(), Names).Notes), StringComparison.Ordinal);
        Assert.StartsWith("No chain came", Assert.Single(Check(signed, Names).Notes), StringComparison.Ordinal);
        // The authority left one name out: taken, and said.
        Assert.Contains("10.20.0.8", Check(_authority.Sign(_request, ["cove.example.test"]) + _authority.ChainPem, Names).Notes[0], StringComparison.Ordinal);
        Assert.Empty(Check(_authority.Sign(_request, ["*.example.test", "10.20.0.8"]) + _authority.ChainPem, Names).Notes);
    }

    [Fact]
    public void Each_fault_has_its_own_reason()
    {
        using var other = new ThrowawayAuthority("Other");
        using var twin = new ThrowawayAuthority(); // the same names, other keys
        using var old = new ThrowawayAuthority("Old", Now.AddDays(-1));
        Assert.Equal("other_names", Refused(() => Check(_authority.Sign(_request, ["else.example.test"]), Names)));
        Assert.Equal("no_names", Refused(() => Check(_authority.Sign(_request, []), Names)));
        Assert.Equal("expired", Refused(() => Check(_authority.Sign(_request, from: Now.AddDays(-20), to: Now.AddDays(-1)), Names)));
        Assert.Equal("not_yet_valid", Refused(() => Check(_authority.Sign(_request, from: Now.AddDays(2)), Names)));
        Assert.Equal("not_for_servers", Refused(() => Check(_authority.Sign(_request, use: ThrowawayAuthority.ClientUse), Names)));
        Assert.Equal("not_for_servers", Refused(() => Check(_authority.Sign(_request, use: null), Names)));
        Assert.Equal("wrong_key_usage", Refused(() => Check(_authority.Sign(_request, usage: X509KeyUsageFlags.KeyEncipherment), Names)));
        Assert.Equal("is_authority", Refused(() => Check(_authority.ChainPem, Names)));
        Assert.Equal("broken_chain", Refused(() => Check(_authority.Sign(_request) + other.ChainPem, Names)));
        Assert.Equal("broken_chain", Refused(() => Check(_authority.Sign(_request) + _authority.Root.ExportCertificatePem(), Names))); // one is missing between
        Assert.Equal("broken_chain", Refused(() => Check(_authority.Sign(_request) + twin.ChainPem, Names))); // the right name, but another key signed
        Assert.Equal("expired", Refused(() => Check(old.Sign(_request) + old.ChainPem, Names)));
        using var weak = RSA.Create(1024);
        Assert.Equal("weak_key", Refused(() => Check(_authority.Issue(weak, Names).CertificatePem)));
        using var odd = ECDsa.Create(ECCurve.NamedCurves.brainpoolP256r1);
        Assert.Equal("weak_key", Refused(() => Check(_authority.Issue(odd, Names).CertificatePem)));
    }

    [Fact]
    public void Hostile_text_gets_a_plain_refusal_and_quickly()
    {
        static string Read(string? pem) => Refused(() => ServerCertificates.Read(pem, ServerCertificates.MostAuthorityText, ServerCertificates.MostInChain));
        static string Block(byte[] der) => PemEncoding.WriteString("CERTIFICATE", der);
        var good = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(Regex.Replace(_authority.Sign(_request), "-----.*?-----|\\s", ""))).RawData;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("no_certificate", Read(null));
        Assert.Equal("no_certificate", Read("  "));
        Assert.Equal("no_certificate", Read("hello"));
        Assert.Equal("no_certificate", Read(string.Concat(Enumerable.Repeat("-----BEGIN CERTIFICATE-----\n", 8000))));
        Assert.Equal("no_certificate", Read(string.Concat(Enumerable.Range(0, 6000).Select(i => $"-----BEGIN A{i}-----\n"))));
        Assert.Equal("too_large", Read(new string('A', ServerCertificates.MostAuthorityText + 1)));
        Assert.Equal("too_large", Read(Block(new byte[20_000])));
        Assert.Equal("unreadable", Read(Block([])));
        Assert.Equal("unreadable", Read(Block([0x30, 0x84, 0xff, 0xff, 0xff, 0xff])));
        Assert.Equal("unreadable", Read(Block([.. Enumerable.Repeat((byte)0x30, 9000)])));
        Assert.Equal("unreadable", Read(Block(good[..^20])));
        Assert.Equal("private_key_here", Read(ThrowawayAuthority.SelfSigned("a.example.test").KeyPem));
        Assert.Equal("request_here", Read(_request));
        Assert.Equal("too_many", Read(string.Concat(Enumerable.Range(0, 12).Select(i => ThrowawayAuthority.SelfSigned($"n{i}.example.test").CertificatePem))));
        // Every byte of a good certificate turned over once: read or refused, never anything else.
        for (var i = 0; i < good.Length; i++)
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 0xff;
            try { Check(Block(bad), Names); }
            catch (CertificateRefusedException) { }
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
    }

    [Fact]
    public void Only_an_authority_is_trusted_as_one()
    {
        ServerCertificates.CheckAuthority(_authority.Root, Now);
        ServerCertificates.CheckAuthority(_authority.Issuing, Now);
        using var server = X509Certificate2.CreateFromPem(_authority.Sign(_request));
        Assert.Equal("not_an_authority", Refused(() => ServerCertificates.CheckAuthority(server, Now)));
        using var old = new ThrowawayAuthority("Old", Now.AddDays(-1));
        Assert.Equal("expired", Refused(() => ServerCertificates.CheckAuthority(old.Issuing, Now)));
    }

    /// <summary>.NET 10 makes no signature with SHA-1 any more. Here only the method that the certificate names is looked at, so that is all that is old about it.</summary>
    private sealed class SaysSha1(RSA key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm) => Convert.FromHexString("300D06092A864886F70D0101050500");
        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        protected override PublicKey BuildPublicKey() => new(key);
    }

    /// <summary>.NET itself accepts such a root, so whoever breaks such a key could answer as any system COVE calls.</summary>
    [Fact]
    public void A_weak_authority_is_not_trusted()
    {
        using var small = RSA.Create(1024);
        using var weak = ThrowawayAuthority.Alone("Weak Root", small);
        using (var chain = new X509Chain())
        {
            (chain.ChainPolicy.TrustMode, chain.ChainPolicy.RevocationMode, chain.ChainPolicy.DisableCertificateDownloads) = (X509ChainTrustMode.CustomRootTrust, X509RevocationMode.NoCheck, true);
            chain.ChainPolicy.CustomTrustStore.Add(weak);
            Assert.True(chain.Build(weak));
        }
        Assert.Equal("weak_key", Refused(() => ServerCertificates.CheckAuthority(weak, Now)));

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Old Issuing", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = RSA.Create(2048);
        using var old = request.Create(new X500DistinguishedName("CN=Old Root"), new SaysSha1(root), Now.AddDays(-1), Now.AddDays(300), [1]);
        Assert.Equal("weak_signature", Refused(() => ServerCertificates.CheckAuthority(old, Now)));
        // A root's signature over itself proves nothing, so its method does not matter.
        using var oldRoot = request.Create(request.SubjectName, new SaysSha1(key), Now.AddDays(-1), Now.AddDays(300), [2]);
        ServerCertificates.CheckAuthority(oldRoot, Now);
    }

    /// <summary>Keys of 67,706 and 14,112 bits, each made of two known primes, fit into what the routes take. OpenSSL refuses the first by itself; COVE refuses the second.</summary>
    [Theory]
    [InlineData(44497, 23209, "unreadable_key")]
    [InlineData(9689, 4423, "weak_key")]
    public void A_giant_key_costs_no_time(int first, int second, string code)
    {
        var (p, q, e) = ((System.Numerics.BigInteger.One << first) - 1, (System.Numerics.BigInteger.One << second) - 1, new System.Numerics.BigInteger(65537));
        static System.Numerics.BigInteger Inverse(System.Numerics.BigInteger a, System.Numerics.BigInteger m)
        {
            var (r0, r1, s0, s1) = (m, a % m, System.Numerics.BigInteger.Zero, System.Numerics.BigInteger.One);
            while (r1 != 0) { var k = r0 / r1; (r0, r1, s0, s1) = (r1, r0 - k * r1, s1, s0 - k * s1); }
            return s0 < 0 ? s0 + m : s0;
        }
        var d = Inverse(e, (p - 1) * (q - 1));
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence()) foreach (var part in new[] { System.Numerics.BigInteger.Zero, p * q, e, d, p, q, d % (p - 1), d % (q - 1), Inverse(q, p) }) writer.WriteInteger(part);
        var pem = PemEncoding.WriteString("RSA PRIVATE KEY", writer.Encode());
        Assert.True(pem.Length < ServerCertificates.MostText);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(code, Refused(() => ServerCertificates.ReadKey(pem).Dispose()));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }

    [Fact]
    public void A_key_from_elsewhere_is_read_and_has_to_fit()
    {
        using var rsa = RSA.Create(2048);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (var made in new AsymmetricAlgorithm[] { rsa, ec })
        {
            var (certificate, key) = _authority.Issue(made, Names);
            using var c = X509Certificate2.CreateFromPem(certificate);
            using var read = ServerCertificates.ReadKey(key);
            Assert.True(ServerCertificates.Fits(c, read));
            using var stranger = ServerCertificates.ReadKey(ThrowawayAuthority.SelfSigned("x.example.test").KeyPem);
            Assert.False(ServerCertificates.Fits(c, stranger));

            using var together = X509Certificate2.CreateFromPem(certificate, key);
            var file = new X509Certificate2Collection { together, X509CertificateLoader.LoadCertificate(_authority.Issuing.RawData) }.Export(X509ContentType.Pkcs12, "a passphrase")!;
            var (leaf, fromFile, all) = ServerCertificates.ReadPkcs12(file, "a passphrase");
            Assert.True(ServerCertificates.Fits(leaf, fromFile));
            Assert.Equal(2, all.Count);
            fromFile.ExportPkcs8PrivateKey();
            Assert.Equal("unreadable", Refused(() => ServerCertificates.ReadPkcs12(file, "another")));
        }
        Assert.Equal("unreadable", Refused(() => ServerCertificates.ReadPkcs12([1, 2, 3], null)));
        Assert.Equal("too_large", Refused(() => ServerCertificates.ReadPkcs12(new byte[ServerCertificates.MostPkcs12 + 1], null)));
        Assert.Equal("key_has_passphrase", Refused(() => ServerCertificates.ReadKey(ec.ExportEncryptedPkcs8PrivateKeyPem("x", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)))));
        Assert.Equal("no_key", Refused(() => ServerCertificates.ReadKey(_request)));
        Assert.Equal("unreadable_key", Refused(() => ServerCertificates.ReadKey("-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----")));
    }

    [GeneratedRegex(@"new (SocketsHttpHandler|HttpClientHandler|WinHttpHandler|SslStream|X509ChainPolicy)\b")]
    private static partial Regex Direct();
    [GeneratedRegex("DangerousAcceptAny|ServerCertificateCustomValidationCallback|RemoteCertificateValidationCallback|ServicePointManager")]
    private static partial Regex Checking();

    /// <summary>Every way out goes through OutgoingTrust, and the certificate check is touched nowhere else.</summary>
    [Fact]
    public void Nothing_in_the_server_goes_out_another_way_or_touches_the_check()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Cove.sln"))) root = root.Parent;
        var files = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "obj" or "bin" or "node_modules")).Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        Assert.Equal(["OutgoingTrust.cs"], files.Where(f => Checking().IsMatch(f.Text)).Select(f => f.Name));
        // The other two are for tests without a host: COVE itself hands them a handler (CoveDataExtensions, ConnectorRegistration).
        Assert.Equal(["OutgoingTrust.cs", "S3Client.cs", "SecurityCenterAdapter.cs"], files.Where(f => Direct().IsMatch(f.Text)).Select(f => f.Name).Order(StringComparer.Ordinal));
    }
}
