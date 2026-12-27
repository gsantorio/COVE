using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.TlsScan;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests;

public class TlsScanAdapterTests
{
    private static readonly TlsScanAdapter Adapter = new();
    private static readonly string Example = File.ReadAllText(Repo.Fixture("tls-scan/example.json"));

    private static string Changed(Action<JsonNode> change)
    {
        var scan = JsonNode.Parse(Example)!;
        change(scan);
        return scan.ToJsonString();
    }

    [Fact]
    public async Task A_host_becomes_a_system_a_service_an_asset_and_one_path_step_per_endpoint()
    {
        var rows = await Adapter.ReadText(Example);
        Assert.All(rows, row => Assert.Null(row.Rejection));
        var records = rows.Select(r => r.Record!).ToList();
        Assert.Equal(["gateway.example.test", "files.example.test"], records.OfType<SystemRecord>().Select(r => r.Name));
        // A name taken from the host's own certificate is said to be that, and a DNS name is not.
        Assert.Contains("read from the certificate", records.OfType<SystemRecord>().Last().Uncertainty.Single(), StringComparison.Ordinal);
        Assert.DoesNotContain("read from the certificate", records.OfType<SystemRecord>().First().Uncertainty.Single(), StringComparison.Ordinal);
        var asset = records.OfType<AssetRecord>().First();
        Assert.Equal(("asset/192.0.2.10", "system/192.0.2.10"), (asset.NativeKey, asset.SystemNativeKey));
        Assert.Equal(["192.0.2.10"], asset.Addresses);
        Assert.Equal([443, 8443], asset.Endpoints.Select(e => e.Port));
        var segments = records.OfType<ServiceSegmentRecord>().ToList();
        Assert.Equal(3, segments.Count);
        Assert.All(segments, s => Assert.Equal(TlsScanAdapter.NetworkClients, s.InitiatorClientGroup));
        // What exists comes before what refers to it.
        Assert.True(records.FindIndex(r => r is AssetRecord) < records.FindIndex(r => r is ServiceSegmentRecord));
        Assert.Equal(rows.Count, rows.Select(r => r.Offset).Distinct().Count());
    }

    [Fact]
    public async Task A_listed_public_name_is_known_by_its_name_and_may_hold_port_443_only()
    {
        var rows = await Adapter.ReadText(Changed(scan =>
        {
            var host = scan["hosts"]![0]!;
            host["public"] = true;
            host["hostnameSource"] = "listed";
            host["endpoints"]!.AsArray().RemoveAt(1);
        }));
        Assert.All(rows, row => Assert.Null(row.Rejection));
        var records = rows.Select(r => r.Record!).ToList();
        // The address it answered from can change and can be shared, so it is stated and never used as the identity.
        var asset = records.OfType<AssetRecord>().First();
        Assert.Equal(("asset/gateway.example.test", "system/gateway.example.test", "gateway.example.test"), (asset.NativeKey, asset.SystemNativeKey, asset.Name));
        Assert.Empty(asset.Addresses);
        Assert.Equal(["gateway.example.test"], asset.Hostnames);
        Assert.Contains(asset.Uncertainty, u => u.Contains("a person listed for this scan", StringComparison.Ordinal) && u.Contains("answered from 192.0.2.10", StringComparison.Ordinal));
        var result = records.OfType<ScanResultRecord>().First();
        Assert.Equal(("tls/gateway.example.test/443", "gateway.example.test", null, 443), (result.NativeKey, result.TargetHostname, result.TargetAddress, result.Port));
        Assert.Equal(ScanResultKinds.PqcOffered, result.ResultKind);
        Assert.Contains("the public name gateway.example.test on port 443, which answered from 192.0.2.10", result.TestContext, StringComparison.Ordinal);
        Assert.StartsWith("use/gateway.example.test/443/", records.OfType<CertificateUseRecord>().First().NativeKey, StringComparison.Ordinal);
        // The host inside the range is read as before.
        Assert.Equal("asset/192.0.2.20", records.OfType<AssetRecord>().Last().NativeKey);

        // More than a person approved for a name is one rejected host: another port, an SSH server, no real name.
        foreach (var change in new Action<System.Text.Json.Nodes.JsonNode>[]
        {
            host => { },
            host => { host["endpoints"]!.AsArray().RemoveAt(1); host["ssh"] = JsonNode.Parse("[{\"port\":22,\"observedAt\":\"2026-12-01T03:00:05Z\",\"banner\":\"SSH-2.0-OpenSSH_9.6\",\"kex\":[\"curve25519-sha256\"],\"hostKeys\":[]}]"); },
            host => { host["endpoints"]!.AsArray().RemoveAt(1); host["hostname"] = "gateway"; },
            host => { host["endpoints"]!.AsArray().RemoveAt(1); host["hostname"] = null; },
            host => { host["endpoints"]!.AsArray().RemoveAt(1); host["openUnread"] = JsonNode.Parse("[\"8443\"]"); },
        })
        {
            var refused = await Adapter.ReadText(Changed(scan => { scan["hosts"]![0]!["public"] = true; change(scan["hosts"]![0]!); }));
            Assert.NotNull(refused[0].Rejection);
            Assert.DoesNotContain(refused.Where(r => r.Record is not null), r => r.Record!.NativeKey.Contains("gateway", StringComparison.Ordinal) || r.Record!.NativeKey.Contains("192.0.2.10", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("www.example.com", true)]
    [InlineData("a.b-c.example.co.uk", true)]
    [InlineData("xn--bcher-kva.example", true)]
    [InlineData("example", false)]
    [InlineData("localhost", false)]
    [InlineData("app.localhost", false)]
    [InlineData("203.0.113.7", false)]
    [InlineData("www.example.123", false)]
    [InlineData("*.example.com", false)]
    [InlineData("WWW.example.com", false)]
    [InlineData("www.example.com.", false)]
    [InlineData("-www.example.com", false)]
    [InlineData("www_1.example.com", false)]
    [InlineData("www.example.com/path", false)]
    [InlineData("www.example.com;id", false)]
    [InlineData("", false)]
    public void A_public_name_is_a_plain_full_host_name_and_nothing_else(string name, bool valid) =>
        Assert.Equal(valid, Cove.Domain.Classification.PublicName.IsValid(name));

    [Fact]
    public async Task A_result_is_an_offer_a_tested_negative_or_not_tested_and_never_a_guess()
    {
        var results = (await Adapter.ReadText(Example)).Select(r => r.Record).OfType<ScanResultRecord>().ToList();
        var offered = results[0];
        Assert.Equal((ScanResultKinds.PqcOffered, EvidenceState.Offered, ObservationMethod.Scanner), (offered.ResultKind, offered.EvidenceState, offered.Method));
        Assert.Equal(["X25519MLKEM768", "X25519"], offered.OfferedGroups);
        Assert.Equal(("tls/192.0.2.10/443", "gateway.example.test", "192.0.2.10", 443), (offered.NativeKey, offered.TargetHostname, offered.TargetAddress, offered.Port));
        Assert.Contains(offered.Uncertainty, u => u.Contains("not evidence that any client negotiated it", StringComparison.Ordinal));
        Assert.Equal((ScanResultKinds.PqcNotOffered, EvidenceState.Tested), (results[1].ResultKind, results[1].EvidenceState));
        // The third endpoint was scanned by a library that could not offer a post-quantum group: nothing is known.
        Assert.Equal(ScanResultKinds.Other, results[2].ResultKind);
        Assert.Contains(results[2].Uncertainty, u => u.Contains("was not tested", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_server_that_speaks_only_an_older_tls_version_never_counts_as_accepting_a_quantum_safe_group()
    {
        // What an earlier diver could report: a TLS 1.2 server with RSA key transport completes a handshake whatever
        // group is offered, because it uses none. The claim is dropped; the server is a negative, with the reason.
        var results = (await Adapter.ReadText(Changed(scan =>
        {
            var endpoint = scan["hosts"]![0]!["endpoints"]![0]!;
            endpoint["protocol"] = "TLSv1.2";
            endpoint["cipher"] = "AES256-GCM-SHA384";
        }))).Select(r => r.Record).OfType<ScanResultRecord>().ToList();
        var old = results[0];
        Assert.Equal((ScanResultKinds.PqcNotOffered, EvidenceState.Tested), (old.ResultKind, old.EvidenceState));
        Assert.Equal(["X25519"], old.OfferedGroups);
        Assert.Contains(old.Uncertainty, u => u.Contains("speaks TLSv1.2 at most", StringComparison.Ordinal) && u.Contains("needs TLS 1.3", StringComparison.Ordinal));
        Assert.Contains(old.Uncertainty, u => u.Contains("RSA key transport", StringComparison.Ordinal) && u.Contains("no forward secrecy", StringComparison.Ordinal));
        // Each negative says what its owner can do: TLS 1.3 first here, the TLS software for a TLS 1.3 server that refuses.
        Assert.Contains(old.Uncertainty, u => u.StartsWith("advice: turn on TLS 1.3", StringComparison.Ordinal));
        Assert.Contains(results[1].Uncertainty, u => u.StartsWith("advice: turn on TLS 1.3", StringComparison.Ordinal));
        var refusing = (await Adapter.ReadText(Changed(scan => scan["hosts"]![0]!["endpoints"]![1]!["protocol"] = "TLSv1.3"))).Select(r => r.Record).OfType<ScanResultRecord>().ElementAt(1);
        Assert.Equal(ScanResultKinds.PqcNotOffered, refusing.ResultKind);
        Assert.Contains(refusing.Uncertainty, u => u.StartsWith("advice: the server speaks TLS 1.3 and refused", StringComparison.Ordinal) && u.Contains("certificate does not have to change", StringComparison.Ordinal));

        // An older server is a negative even when the scanner could not offer a quantum-safe group at all.
        var untested = (await Adapter.ReadText(Changed(scan =>
        {
            var endpoint = scan["hosts"]![1]!["endpoints"]![0]!;
            endpoint["protocol"] = "TLSv1.1";
            endpoint["cipher"] = "ECDHE-RSA-AES256-SHA";
        }))).Select(r => r.Record).OfType<ScanResultRecord>().Last();
        Assert.Equal(ScanResultKinds.PqcNotOffered, untested.ResultKind);
        Assert.Contains(untested.Uncertainty, u => u.StartsWith("weak: TLSv1.1", StringComparison.Ordinal));
        Assert.DoesNotContain(untested.Uncertainty, u => u.Contains("RSA key transport", StringComparison.Ordinal));
        Assert.True(TlsScanAdapter.KeyTransport("TLS_RSA_WITH_AES_128_CBC_SHA"));
        Assert.False(TlsScanAdapter.KeyTransport("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"));
        Assert.False(TlsScanAdapter.KeyTransport("DHE-RSA-AES256-GCM-SHA384"));
    }

    [Fact]
    public async Task What_the_server_prefers_how_it_was_asked_and_what_stayed_unread_are_all_said()
    {
        var rows = await Adapter.ReadText(Changed(scan =>
        {
            var host = scan["hosts"]![0]!;
            host["openUnread"] = new JsonArray("8080", "25", "not a port");
            var endpoint = host["endpoints"]![0]!;
            endpoint["group"] = "X25519";
            endpoint["sni"] = "gateway.example.test";
            endpoint["starttls"] = "smtp";
            endpoint["chain"] = new JsonArray(
                new JsonObject { ["sha256"] = new string('a', 64), ["subject"] = "Example Issuing CA", ["issuer"] = "Example Root CA", ["notAfter"] = "2031-01-01T00:00:00Z", ["keyAlgorithm"] = "rsaEncryption", ["keyBits"] = 4096, ["signatureAlgorithm"] = "sha384WithRSAEncryption" },
                new JsonObject { ["sha256"] = new string('b', 64), ["subject"] = "Example Root CA", ["issuer"] = "Example Root CA", ["notAfter"] = "2046-01-01T00:00:00Z", ["keyAlgorithm"] = "rsaEncryption", ["keyBits"] = 4096, ["signatureAlgorithm"] = "sha384WithRSAEncryption" });
        }));
        Assert.All(rows, row => Assert.Null(row.Rejection));
        var records = rows.Select(r => r.Record!).ToList();
        // An open port that completed no handshake is named on the machine, and is not listed as a TLS address.
        var asset = records.OfType<AssetRecord>().First();
        Assert.Contains(asset.Uncertainty, u => u.StartsWith("ports: 8080, 25 answered the scan but completed no TLS handshake", StringComparison.Ordinal));
        Assert.Equal([443, 8443], asset.Endpoints.Select(e => e.Port));
        var result = records.OfType<ScanResultRecord>().First();
        Assert.Equal(ScanResultKinds.PqcOffered, result.ResultKind);
        Assert.Contains(result.Uncertainty, u => u.StartsWith("preference:", StringComparison.Ordinal) && u.Contains("chose X25519, a classical one", StringComparison.Ordinal));
        Assert.Contains(result.Uncertainty, u => u.StartsWith("classical: the server also still accepts classical groups", StringComparison.Ordinal));
        Assert.Contains(result.Uncertainty, u => u.StartsWith("advice: put a quantum-safe group such as X25519MLKEM768 first", StringComparison.Ordinal));
        Assert.Contains("The name gateway.example.test was sent", result.TestContext, StringComparison.Ordinal);
        Assert.Contains("the way a smtp client does (STARTTLS)", result.TestContext, StringComparison.Ordinal);
        // The authorities above the server's own certificate are recorded with their place in the chain.
        var uses = records.OfType<CertificateUseRecord>().Where(u => u.Port == 443).ToList();
        Assert.Equal([("serverLeaf", 0), ("intermediate", 1), ("root", 2)], uses.Select(u => (u.Role, u.ChainPosition ?? -1)));
        Assert.Contains(records.OfType<CertificateRecord>(), c => c.SubjectCommonName == "Example Root CA" && c.NotAfter == DateTimeOffset.Parse("2046-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_presented_certificate_is_public_metadata_and_an_observed_use()
    {
        var records = (await Adapter.ReadText(Example)).Select(r => r.Record).ToList();
        var certificate = Assert.Single(records.OfType<CertificateRecord>());
        Assert.Equal(("gateway.example.test", "Example Test CA", "rsaEncryption", 2048, "observed"),
            (certificate.SubjectCommonName, certificate.IssuerCommonName, certificate.SubjectKeyAlgorithm, certificate.SubjectKeyBits, certificate.Origin));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), certificate.NotAfter);
        Assert.Equal(["gateway.example.test", "gw.example.test"], certificate.SubjectAlternativeNames);
        var use = Assert.Single(records.OfType<CertificateUseRecord>());
        Assert.Equal((certificate.Sha256, "serverLeaf", "gateway.example.test", 443), (use.Sha256, use.Role, use.Hostname, use.Port));
    }

    [Fact]
    public async Task The_same_scan_read_twice_gives_the_same_revisions_and_a_later_scan_a_new_one()
    {
        var first = (await Adapter.ReadText(Example)).Select(r => (r.Record!.NativeKey, r.Record.ContentDigest)).ToList();
        Assert.Equal(first, (await Adapter.ReadText(Example)).Select(r => (r.Record!.NativeKey, r.Record.ContentDigest)).ToList());
        var later = await Adapter.ReadText(Changed(s => s["hosts"]![0]!["endpoints"]![0]!["observedAt"] = "2026-12-02T03:00:05Z"));
        var result = later.Select(r => r.Record).OfType<ScanResultRecord>().First();
        Assert.Equal("tls/192.0.2.10/443", result.NativeKey);
        Assert.DoesNotContain(result.ContentDigest, first.Select(f => f.ContentDigest));
        // Inventory that did not change keeps its revision, so a repeat scan does not churn it.
        Assert.Equal(first[0], (later[0].Record!.NativeKey, later[0].Record!.ContentDigest));
    }

    [Fact]
    public async Task One_unusable_endpoint_or_host_is_rejected_without_losing_the_rest()
    {
        var rows = await Adapter.ReadText(Changed(s =>
        {
            s["hosts"]![0]!["endpoints"]![1]!["port"] = 70000;
            s["hosts"]![1]!["address"] = "not-an-address";
        }));
        Assert.Equal(2, rows.Count(r => r.Rejection is not null));
        Assert.Single(rows.Select(r => r.Record).OfType<ScanResultRecord>());
        Assert.Single(rows.Select(r => r.Record).OfType<SystemRecord>());
    }

    [Fact]
    public async Task A_group_name_that_is_not_a_name_and_a_wrong_schema_are_refused()
    {
        var rows = await Adapter.ReadText(Changed(s => s["hosts"]![1]!["endpoints"]![0]!["groupsAccepted"] = new JsonArray("X25519; rm -rf /")));
        Assert.Contains(rows, r => r.Rejection is not null);
        Assert.Equal(ErrorCodes.UnsupportedSchema, await Adapters.DocumentError(() => Adapter.ReadText(Changed(s => s["schema"] = "cove.tls-scan/2"))));
    }

    [Fact]
    public async Task A_resumed_read_skips_exactly_what_was_already_read()
    {
        var all = await Adapter.ReadText(Example);
        var resumed = await Adapter.ReadText(Example, resumeAfter: all[4].Offset);
        Assert.Equal(all.Skip(5).Select(r => r.Offset), resumed.Select(r => r.Offset));
    }

    private static string WithSsh(string banner, string kex) => Changed(scan =>
    {
        scan["hosts"]!.AsArray().Add(JsonNode.Parse(
            "{\"address\":\"192.0.2.30\",\"hostname\":null,\"hostnameSource\":null,\"endpoints\":[],\"ssh\":[{\"port\":22,\"observedAt\":\"2026-12-01T03:00:09Z\",\"banner\":\"" + banner + "\",\"kex\":[" + kex + "],\"hostKeys\":[\"ssh-ed25519\",\"rsa-sha2-512\"]}]}"));
    });

    [Fact]
    public async Task A_host_that_only_answers_ssh_is_recorded_with_what_its_greeting_says()
    {
        var rows = await Adapter.ReadText(WithSsh("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.5", "\"mlkem768x25519-sha256\",\"sntrup761x25519-sha512@openssh.com\",\"curve25519-sha256\",\"kex-strict-s-v00@openssh.com\""));
        Assert.All(rows, row => Assert.Null(row.Rejection));
        var records = rows.Select(r => r.Record!).ToList();
        var asset = records.OfType<AssetRecord>().Single(a => a.NativeKey == "asset/192.0.2.30");
        Assert.Equal("Linux (Ubuntu)", asset.OperatingSystem);
        Assert.Equal(("192.0.2.30", 22, "TCP", "SSH"), (asset.Endpoints.Single().Hostname, asset.Endpoints.Single().Port, asset.Endpoints.Single().Transport, asset.Endpoints.Single().Protocol));
        Assert.Contains(asset.Uncertainty, u => u.Contains("A server can be set to say something else", StringComparison.Ordinal));
        var result = records.OfType<ScanResultRecord>().Single(r => r.NativeKey == "ssh/192.0.2.30/22");
        Assert.Equal((ScanResultKinds.PqcOffered, EvidenceState.Offered, "SSH"), (result.ResultKind, result.EvidenceState, result.Service));
        // The marker that is not a method is left out; the methods keep the server's order.
        Assert.Equal(["mlkem768x25519-sha256", "sntrup761x25519-sha512@openssh.com", "curve25519-sha256"], result.OfferedGroups);
        Assert.Contains("did not start a key exchange or a login", result.TestContext, StringComparison.Ordinal);
        Assert.Contains(result.Uncertainty, u => u.Contains("ssh-ed25519", StringComparison.Ordinal));
        Assert.Contains(records.OfType<ServiceSegmentRecord>(), g => g.NativeKey == "segment/192.0.2.30/22");
        // The TLS hosts of the same scan are unchanged, and say nothing about an operating system.
        Assert.Null(records.OfType<AssetRecord>().First().OperatingSystem);
    }

    [Fact]
    public async Task The_signature_of_the_handshake_is_its_own_fact_beside_the_key_exchange()
    {
        ScanResultRecord First(IReadOnlyList<AdapterRow> rows) => rows.Select(r => r.Record).OfType<ScanResultRecord>().First();
        async Task<ScanResultRecord> Signed(string name) => First(await Adapter.ReadText(Changed(scan => scan["hosts"]![0]!["endpoints"]![0]!["signature"] = name)));
        var classical = await Signed("rsa_pss_rsae_sha256");
        Assert.Equal(ScanResultKinds.PqcOffered, classical.ResultKind);
        Assert.Equal((CryptoFunction.HandshakeAuthentication, "rsa_pss_rsae_sha256"), (classical.Items.Single().Function, classical.Items.Single().Name));
        Assert.Contains(classical.Uncertainty, u => u.StartsWith("authentication:", StringComparison.Ordinal));
        Assert.DoesNotContain(classical.Uncertainty, u => u.StartsWith("weak:", StringComparison.Ordinal));
        // What an older TLS library prints, joined by the script, and a hash that is weak today.
        Assert.Contains((await Signed("RSA+SHA1")).Uncertainty, u => u.StartsWith("weak:", StringComparison.Ordinal) && u.Contains("SHA-1", StringComparison.Ordinal));
        // A document of an older script has no such field. It is read as before, and nothing is claimed.
        var before = First(await Adapter.ReadText(Example));
        Assert.Empty(before.Items);
        Assert.DoesNotContain(before.Uncertainty, u => u.StartsWith("authentication:", StringComparison.Ordinal));
        Assert.Contains(await Adapter.ReadText(Changed(scan => scan["hosts"]![0]!["endpoints"]![0]!["signature"] = "a b<script>")), r => r.Rejection is not null);
    }

    [Theory]
    [InlineData("ffdhe1024", "TLSv1.2", "DH-1024", true)]
    [InlineData("DH-1024", "TLSv1.2", "DH-1024", true)]
    [InlineData("ffdhe2048", "TLSv1.2", "DH-2048", false)]
    [InlineData("ffdhe2048", "TLSv1.3", "ffdhe2048", false)]
    public async Task A_group_known_only_by_its_size_is_not_given_the_name_of_an_exact_group(string sent, string protocol, string said, bool weak)
    {
        var rows = await Adapter.ReadText(Changed(scan =>
        {
            var endpoint = scan["hosts"]![0]!["endpoints"]![1]!;
            (endpoint["group"], endpoint["protocol"], endpoint["cipher"]) = (sent, protocol, "DHE-RSA-AES128-SHA");
        }));
        var result = rows.Select(r => r.Record).OfType<ScanResultRecord>().Single(r => r.Port == 8443);
        Assert.Equal(said, result.Items.Single(i => i.Function == CryptoFunction.KeyEstablishment).Name);
        Assert.Equal(weak, result.Uncertainty.Any(u => u.StartsWith("weak:", StringComparison.Ordinal) && u.Contains("DH-1024", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("SSLv2")]
    [InlineData("SSLv3")]
    [InlineData("TLSv1.1")]
    [InlineData("DTLSv1")]
    public async Task An_old_protocol_version_is_weak_today(string protocol)
    {
        var rows = await Adapter.ReadText(Changed(scan => scan["hosts"]![0]!["endpoints"]![1]!["protocol"] = protocol));
        Assert.Contains(rows.Select(r => r.Record).OfType<ScanResultRecord>().Single(r => r.Port == 8443).Uncertainty, u => u.StartsWith("weak: " + protocol, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_host_keys_ciphers_and_macs_of_a_greeting_are_kept_and_the_weak_ones_are_named()
    {
        async Task<ScanResultRecord> Ssh(string extra, string hostKeys = "\"ssh-ed25519\",\"rsa-sha2-512\"") => (await Adapter.ReadText(WithSsh("SSH-2.0-OpenSSH_10.0", "\"mlkem768x25519-sha256\"")
            .Replace("\"hostKeys\":[\"ssh-ed25519\",\"rsa-sha2-512\"]", "\"hostKeys\":[" + hostKeys + "]" + extra, StringComparison.Ordinal))).Select(r => r.Record).OfType<ScanResultRecord>().Single(r => r.Service == "SSH");
        var full = await Ssh(",\"ciphers\":[\"aes256-ctr\",\"aes128-cbc\"],\"macs\":[\"hmac-sha2-256\",\"hmac-md5\"]", "\"ssh-ed25519\",\"ssh-rsa\"");
        Assert.Equal(["ssh-ed25519", "ssh-rsa", "aes256-ctr", "aes128-cbc", "hmac-sha2-256", "hmac-md5"], full.Items.Select(i => i.Name));
        var weak = full.Uncertainty.Where(u => u.StartsWith("weak:", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, weak.Count);
        Assert.All(new[] { "ssh-rsa", "aes128-cbc", "hmac-md5" }, name => Assert.Contains(weak, u => u.Contains(name, StringComparison.Ordinal)));
        // OpenSSH 10.6 has a post-quantum host key method on by default, so the text no longer says that none exists.
        Assert.Contains(full.Uncertainty, u => u.StartsWith("authentication:", StringComparison.Ordinal) && u.Contains("OpenSSH 10.6", StringComparison.Ordinal) && u.Contains("ssh-mldsa44-ed25519", StringComparison.Ordinal));
        Assert.Contains((await Ssh("", "\"ssh-mldsa44-ed25519\",\"ssh-ed25519\"")).Uncertainty, u => u.StartsWith("authentication:", StringComparison.Ordinal) && u.Contains("Of these, ssh-mldsa44-ed25519 is post-quantum", StringComparison.Ordinal));
        // An older script sent no ciphers and no MACs: nothing is claimed about them.
        var before = await Ssh("");
        Assert.Equal(["ssh-ed25519", "rsa-sha2-512"], before.Items.Select(i => i.Name));
        Assert.DoesNotContain(before.Uncertainty, u => u.StartsWith("weak:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_8.4p1 Debian-5+deb11u3", "Linux (Debian)")]
    [InlineData("SSH-2.0-OpenSSH_9.2p1 Raspbian-2+deb12u3", "Linux (Raspberry Pi OS)")]
    [InlineData("SSH-2.0-OpenSSH_for_Windows_9.5", "Windows")]
    [InlineData("SSH-2.0-OpenSSH_9.9", "Linux or another Unix-like system (OpenSSH)")]
    [InlineData("SSH-2.0-dropbear_2022.83", "Linux or another embedded system (Dropbear SSH)")]
    [InlineData("SSH-2.0-Cisco-1.25", null)]
    public void An_operating_system_is_only_what_the_greeting_states(string banner, string? expected) =>
        Assert.Equal(expected, SshBanner.OperatingSystem(banner));

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_10.0p2 Debian-7", "mlkem768x25519-sha256,curve25519-sha256", "nothing to do about key exchange on this server")]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13", "sntrup761x25519-sha512@openssh.com,curve25519-sha256", "not a NIST standard")]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13", "curve25519-sha256", "probably switched off")]
    [InlineData("SSH-2.0-OpenSSH_8.4p1 Debian-5", "curve25519-sha256", "older than 8.5")]
    [InlineData("SSH-2.0-OpenSSH_8.7", "curve25519-sha256", "off by default")]
    [InlineData("SSH-2.0-OpenSSH_8.9p1", "curve25519-sha256", "probably switched off")]
    [InlineData("SSH-2.0-dropbear_2022.83", "curve25519-sha256", "Check whether its SSH software has a version that does")]
    public void Each_ssh_server_gets_advice_from_its_offer_first_and_its_version_second(string banner, string kex, string expected)
    {
        Assert.Contains(expected, SshBanner.Advice(banner, kex.Split(',')), StringComparison.Ordinal);
        Assert.Null(SshBanner.Advice(banner, []));
    }

    [Fact]
    public void The_openssh_version_is_read_from_the_greeting_and_nothing_is_guessed_for_other_software()
    {
        Assert.Equal((9, 6), SshBanner.OpenSshVersion("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13"));
        Assert.Equal((10, 0), SshBanner.OpenSshVersion("SSH-2.0-OpenSSH_10.0"));
        Assert.Null(SshBanner.OpenSshVersion("SSH-2.0-dropbear_2022.83"));
        Assert.Null(SshBanner.OpenSshVersion(null));
        Assert.True(SshBanner.PostQuantumHostKey("ssh-mldsa-65"));
        Assert.False(SshBanner.PostQuantumHostKey("ssh-ed25519"));
    }

    [Fact]
    public async Task An_ssh_server_with_no_post_quantum_method_is_a_negative_and_one_whose_list_was_not_read_is_not_tested()
    {
        ScanResultRecord Ssh(IEnumerable<AdapterRow> rows) => rows.Select(r => r.Record).OfType<ScanResultRecord>().Single(r => r.NativeKey.StartsWith("ssh/", StringComparison.Ordinal));
        var classical = Ssh(await Adapter.ReadText(WithSsh("SSH-2.0-OpenSSH_7.4", "\"curve25519-sha256\",\"diffie-hellman-group14-sha256\"")));
        Assert.Equal((ScanResultKinds.PqcNotOffered, EvidenceState.Tested), (classical.ResultKind, classical.EvidenceState));
        Assert.Equal(ScanResultKinds.Other, Ssh(await Adapter.ReadText(WithSsh("SSH-2.0-OpenSSH_7.4", ""))).ResultKind);
        // Something that is not a method name rejects that row only.
        var hostile = await Adapter.ReadText(WithSsh("SSH-2.0-x", "\"a b<script>\""));
        Assert.Single(hostile, r => r.Rejection is not null);
    }
}
