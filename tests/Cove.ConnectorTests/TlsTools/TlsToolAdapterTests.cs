using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.TlsScan;
using Cove.Connectors.TlsTools;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.TlsTools;

/// <summary>Results of testssl.sh and sslyze, which a person ran, against synthetic files.</summary>
public class TlsToolAdapterTests
{
    private const string Flat = "testssl-flat.json", Pretty = "testssl-pretty.json", Sslyze = "sslyze.json";
    private static readonly TlsToolAdapter Adapter = new();
    private static readonly FileManifest Saved = Adapters.Manifest("""{"testedAt":"2026-12-01T10:00:00Z"}""");

    private static string Text(string name) => File.ReadAllText(Repo.Fixture("tls-tools/" + name));
    private static string Changed(string name, Action<JsonNode> change)
    {
        var file = JsonNode.Parse(Text(name))!;
        change(file);
        return file.ToJsonString();
    }
    private static async Task<List<NormalizedRecord>> Records(string text) => [.. (await Adapter.ReadText(text, Saved)).Where(r => r.Record is not null).Select(r => r.Record!)];
    private static async Task<List<ScanResultRecord>> Results(string text) => [.. (await Records(text)).OfType<ScanResultRecord>()];
    private static void Set(JsonNode file, int server, string id, string? text)
    {
        foreach (var section in file["scanResult"]![server]!.AsObject().Select(p => p.Value).OfType<JsonArray>())
            foreach (var f in section.Where(f => (string?)f!["id"] == id).ToList())
                if (text is null) section.Remove(f);
                else f!["finding"] = text;
    }

    [Theory]
    [InlineData(Flat, null)]
    [InlineData(Pretty, "3.2.5")]
    [InlineData(Sslyze, "7.0.0")]
    public async Task A_server_gets_the_answer_the_diver_would_give(string name, string? version)
    {
        var results = (await Results(Text(name))).ToDictionary(r => r.NativeKey);
        // Accepts a hybrid group: an offer, and no more than an offer.
        var shop = results["tls/shop.example.test/443"];
        Assert.Equal((ScanResultKinds.PqcOffered, EvidenceState.Offered, ObservationMethod.Scanner, "TLSv1.3"), (shop.ResultKind, shop.EvidenceState, shop.Method, shop.Service));
        Assert.Contains("X25519MLKEM768", shop.OfferedGroups);
        // The tool and its version are the method, and a missing version is said.
        Assert.Equal((name == Sslyze ? "sslyze/json" : "testssl.sh/json", version), (shop.PluginId, shop.PluginVersion));
        Assert.EndsWith(version ?? "(version not stated)", shop.Scanner, StringComparison.Ordinal);
        Assert.StartsWith($"A person ran {shop.Scanner} against shop.example.test port 443", shop.TestContext, StringComparison.Ordinal);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), shop.ObservedAt);
        // Speaks at most TLS 1.2, which the pages turn into "needs an upgrade".
        var old = results["tls/10.20.0.32/8443"];
        Assert.Equal((ScanResultKinds.PqcNotOffered, EvidenceState.Tested, "TLSv1.2"), (old.ResultKind, old.EvidenceState, old.Service));
        Assert.Contains(old.Uncertainty, u => u.StartsWith("result: ", StringComparison.Ordinal) && u.Contains("at most", StringComparison.Ordinal));
        Assert.Contains(old.Uncertainty, u => u.StartsWith("weak: the server also accepts TLSv1.1", StringComparison.Ordinal));
        // Refused every quantum-safe group with TLS 1.3. The flat file of testssl.sh does not settle that: see the test for --ssl-native.
        var refused = results[name == Sslyze ? "tls/10.20.0.40/25" : "tls/10.20.0.31/443"];
        Assert.Equal((name == Flat ? ScanResultKinds.Other : ScanResultKinds.PqcNotOffered, "TLSv1.3"), (refused.ResultKind, refused.Service));
        Assert.DoesNotContain(refused.Uncertainty, u => u.Contains("at most", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_diver_and_the_tool_agree_on_the_same_server()
    {
        const string Diver = """
            {"schema":"cove.tls-scan/1","scanId":"a","scanner":"cove-tls-scan 5","tls":"OpenSSL 3.5.0","range":"10.20.0.0/24","startedAt":"2026-12-01T10:00:00Z","finishedAt":"2026-12-01T10:01:00Z","probesPostQuantum":true,
             "hosts":[{"address":"10.20.0.31","hostname":"intranet.example.test","hostnameSource":"dns","endpoints":[{"port":443,"observedAt":"2026-12-01T10:00:00Z","protocol":"TLSv1.3","groupsAccepted":["x25519"],"groupsRefused":["X25519MLKEM768"]}]}]}
            """;
        var rows = await new TlsScanAdapter().ReadText(Diver);
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var diver = rows.Select(r => r.Record!).ToList();
        var tool = (await Records(Text(Pretty))).Where(r => r.NativeKey.Contains("10.20.0.31", StringComparison.Ordinal)).ToList();
        Assert.Equal(diver.Select(r => (r.GetType(), r.NativeKey)), tool.Select(r => (r.GetType(), r.NativeKey)));
        var (a, b) = (diver.OfType<ScanResultRecord>().Single(), tool.OfType<ScanResultRecord>().Single());
        Assert.Equal((a.ResultKind, a.EvidenceState, a.Service, a.TargetAddress, a.Port), (b.ResultKind, b.EvidenceState, b.Service, b.TargetAddress, b.Port));
        // Nothing says that this product tested it.
        Assert.All(tool.SelectMany(r => r.Uncertainty).Append(b.TestContext!).Append(b.ScanName!), t => Assert.DoesNotContain("diver", t, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(Flat)]
    [InlineData(Pretty)]
    [InlineData(Sslyze)]
    public async Task Certificates_are_read_from_the_file_itself(string name)
    {
        var records = await Records(Text(name));
        // The second one in the fixture signed itself.
        var uses = records.OfType<CertificateUseRecord>().Where(u => u.NativeKey.StartsWith("use/shop.example.test/443/", StringComparison.Ordinal)).ToList();
        Assert.Equal(["serverLeaf", "root"], uses.Select(u => u.Role));
        using var expected = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(File.ReadAllText(Repo.Fixture("certificates/bundle.crt")));
        var own = records.OfType<CertificateRecord>().First(c => c.Sha256 == uses[0].Sha256);
        Assert.Equal(Convert.ToHexStringLower(expected.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256)), own.Sha256);
        Assert.Equal(EvidenceState.Observed, own.EvidenceState);
        Assert.NotNull(own.SubjectKeyAlgorithm);
        Assert.NotNull(own.NotAfter);
    }

    [Theory]
    [InlineData(Flat)]
    [InlineData(Pretty)]
    public async Task What_is_not_read_is_counted(string name)
    {
        var shop = (await Results(Text(name))).Single(r => r.TargetHostname == "shop.example.test");
        // service, FS, cert_numbers, cert_keySize and heartbleed.
        Assert.Contains("file: 5 of 16 lines about this server were not read. They are other checks of the tool, or not known here", shop.Uncertainty);
    }

    [Fact]
    public async Task A_text_that_is_not_known_settles_nothing_and_is_named()
    {
        foreach (var word in new[] { "maybe", "X25519MLKEM768 and others", "X25519", "" })
        {
            var result = (await Results(Changed(Pretty, f => Set(f, 0, "FS_KEMs", word))))[0];
            Assert.Equal(ScanResultKinds.Other, result.ResultKind);
            Assert.DoesNotContain("X25519MLKEM768", result.OfferedGroups);
            Assert.Contains(result.Uncertainty, u => u.StartsWith("not understood: FS_KEMs", StringComparison.Ordinal));
        }
    }

    [Theory]
    // The line is missing: a filter on severity, or a run without that check.
    [InlineData(null, "TLSv1.3", ScanResultKinds.Other)]
    [InlineData("No KEMs offered", "TLSv1.3", ScanResultKinds.PqcNotOffered)]
    [InlineData("No KEMs offered, no PQ safe key exchange", "TLSv1.3", ScanResultKinds.PqcNotOffered)]
    public async Task Without_the_line_about_groups_the_server_counts_as_not_tested(string? kems, string protocol, string kind)
    {
        var result = (await Results(Changed(Pretty, f => Set(f, 1, "FS_KEMs", kems))))[1];
        Assert.Equal((kind, protocol), (result.ResultKind, result.Service));
        if (kems is null) Assert.Contains(result.Uncertainty, u => u.Contains("counts as not tested", StringComparison.Ordinal) && u.Contains("since version 3.2.3", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("3.2.0")]
    [InlineData("3.2.1")]
    [InlineData("3.2.2")]
    public async Task A_release_that_does_not_write_that_it_found_none_refuses_nothing(string version)
    {
        var results = await Results(Changed(Pretty, f => { f["version"] = version; Set(f, 1, "FS_KEMs", null); }));
        Assert.Equal((ScanResultKinds.PqcOffered, version), (results[0].ResultKind, results[0].PluginVersion));
        Assert.Equal(ScanResultKinds.Other, results[1].ResultKind);
        Assert.DoesNotContain("MLKEM", results[1].TestContext, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("offered with final", "TLSv1.3")]
    [InlineData("offered with draft 28, draft 27, final", "TLSv1.3")]
    [InlineData("offered with draft 28", null)]
    [InlineData("not tested due to lack of local support", null)]
    [InlineData(null, null)]
    [InlineData("not offered", "TLSv1.2")]
    [InlineData("not offered + downgraded to weaker protocol", "TLSv1.2")]
    public async Task At_most_TLS_1_2_takes_a_refusal_of_1_3_and_never_a_missing_line(string? text, string? newest)
    {
        // Without an answer about groups, only the version can decide.
        var result = (await Results(Changed(Pretty, f => { Set(f, 1, "TLS1_3", text); Set(f, 1, "FS_KEMs", null); })))[1];
        Assert.Equal(newest, result.Service);
        Assert.Equal(newest == "TLSv1.2" ? ScanResultKinds.PqcNotOffered : ScanResultKinds.Other, result.ResultKind);
    }

    [Fact]
    public async Task No_group_found_with_ssl_native_or_where_the_file_does_not_say_is_no_test()
    {
        // The tool takes both spellings. The flat file has no command line, so it cannot tell.
        foreach (var text in new[] { "--ssl-native", "--ssl_native" }.Select(o => Changed(Pretty, f => f["Invocation"] = $"testssl.sh {o} --jsonfile-pretty r.json shop.example.test")).Append(Text(Flat)))
        {
            var results = await Results(text);
            Assert.Equal(ScanResultKinds.PqcOffered, results[0].ResultKind);
            Assert.Equal(ScanResultKinds.Other, results[1].ResultKind);
            Assert.Contains(results[1].Uncertainty, u => u.Contains("--ssl-native", StringComparison.Ordinal));
            // Those it did not find beside the one it did are not refused either.
            Assert.DoesNotContain("MLKEM1024", results[0].TestContext, StringComparison.Ordinal);
            // At most TLS 1.2 settles it without such a test.
            Assert.Equal(ScanResultKinds.PqcNotOffered, results[2].ResultKind);
        }
    }

    private static readonly string[] Pair = [Pem("rsa.example.test"), Pem("ecdsa.example.test"), Pem("Shared CA")];
    private static string Pem(string name)
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var made = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, System.Security.Cryptography.HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
        return made.ExportCertificatePem();
    }
    private static string Print(string pem)
    {
        using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem);
        return Convert.ToHexStringLower(certificate.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256));
    }

    [Theory]
    [InlineData(Flat)]
    [InlineData(Pretty)]
    [InlineData(Sslyze)]
    public async Task Each_certificate_of_a_server_is_kept_with_its_authorities(string name)
    {
        var records = await Records(Changed(name, f =>
        {
            if (name == Sslyze)
            {
                f["server_scan_results"]![0]!["scan_result"]!["certificate_info"]!["result"]!["certificate_deployments"] =
                    new JsonArray([.. Pair.Take(2).Select(own => (JsonNode)new JsonObject { ["received_certificate_chain"] = new JsonArray(new JsonObject { ["as_pem"] = own }, new JsonObject { ["as_pem"] = Pair[2] }) })]);
                return;
            }
            var lines = name == Flat ? f.AsArray() : f["scanResult"]![0]!["serverDefaults"]!.AsArray();
            var old = lines.Where(l => (string?)l!["ip"] is null or "shop.example.test/192.0.2.30" && ((string)l!["id"]!).StartsWith("cert", StringComparison.Ordinal) | ((string)l["id"]!).StartsWith("intermediate_cert", StringComparison.Ordinal)).ToList();
            var like = old[0]!.DeepClone();
            foreach (var line in old) lines.Remove(line);
            foreach (var (id, pem) in new[] { ("cert <hostCert#1>", Pair[0]), ("intermediate_cert <#1> <hostCert#1>", Pair[2]), ("cert <hostCert#2>", Pair[1]), ("intermediate_cert <#1> <hostCert#2>", Pair[2]) })
            {
                var line = like.DeepClone();
                (line["id"], line["finding"]) = (id, pem);
                lines.Add(line);
            }
        }));
        var uses = records.OfType<CertificateUseRecord>().Where(u => u.Hostname == "shop.example.test").ToList();
        // Both are the server's own, seen at the same time, so neither replaces the other. The authority they share is there once.
        Assert.Equal([("serverLeaf", Print(Pair[0])), ("root", Print(Pair[2])), ("serverLeaf", Print(Pair[1]))], uses.Select(u => (u.Role, u.Sha256)));
        Assert.Single(uses.Select(u => u.ObservedAt).Distinct());
        Assert.Equal(records.Count, records.Select(r => (r.GetType(), r.NativeKey)).Distinct().Count());
        Assert.Contains(records.OfType<ScanResultRecord>().Single(r => r.TargetHostname == "shop.example.test").Uncertainty, u => u.StartsWith("certificate: the server has 2 certificates", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_name_at_two_addresses_keeps_the_certificates_of_both()
    {
        var records = await Records(Changed(Pretty, f =>
        {
            var servers = f["scanResult"]!.AsArray();
            var other = servers[0]!.DeepClone();
            other["ip"] = "192.0.2.31";
            servers.Insert(1, other);
            Set(f, 1, "cert", Pair[0]);
        }));
        Assert.Equal(2, records.OfType<CertificateUseRecord>().Count(u => u.Hostname == "shop.example.test" && u.Role == "serverLeaf"));
    }

    [Fact]
    public async Task The_document_of_a_diver_gives_one_certificate_for_each_server()
    {
        var rows = await new TlsScanAdapter().ReadText($$$"""
            {"schema":"cove.tls-scan/1","scanId":"a","scanner":"cove-tls-scan 5","tls":"OpenSSL 3.5.0","range":"10.20.0.0/24","startedAt":"2026-12-01T10:00:00Z","finishedAt":"2026-12-01T10:01:00Z","probesPostQuantum":true,
             "hosts":[{"address":"10.20.0.31","endpoints":[{"port":443,"observedAt":"2026-12-01T10:00:00Z","protocol":"TLSv1.3","groupsAccepted":["x25519"],"groupsRefused":[],
               "certificate":{"sha256":"{{{new string('a', 64)}}}"},"certificates":[{"certificate":{"sha256":"{{{new string('b', 64)}}}"}}]}]}]}
            """);
        Assert.Equal(new string('a', 64), Assert.Single(rows.Select(r => r.Record).OfType<CertificateUseRecord>()).Sha256);
    }

    [Fact]
    public async Task Sslyze_6_does_not_test_quantum_safe_groups()
    {
        var results = await Results(Changed(Sslyze, f =>
        {
            f["sslyze_version"] = "6.3.1";
            foreach (var server in f["server_scan_results"]!.AsArray())
                if (server!["scan_result"] is JsonObject checks)
                {
                    checks.Remove("supported_groups");
                    checks["elliptic_curves"] = JsonNode.Parse("""{"status":"COMPLETED","result":{"supports_ecdh_key_exchange":true,"supported_curves":[{"name":"X25519","openssl_nid":1034}],"rejected_curves":[{"name":"secp521r1","openssl_nid":716}]}}""");
                }
        }));
        var shop = results.Single(r => r.TargetHostname == "shop.example.test");
        Assert.Equal((ScanResultKinds.Other, "6.3.1"), (shop.ResultKind, shop.PluginVersion));
        Assert.Equal(["X25519"], shop.OfferedGroups);
        Assert.Contains(shop.Uncertainty, u => u.Contains("since version 7.0.0", StringComparison.Ordinal));
        // At most TLS 1.2 settles it without such a test.
        Assert.Equal(ScanResultKinds.PqcNotOffered, results.Single(r => r.Port == 8443).ResultKind);
    }

    [Fact]
    public async Task A_check_that_failed_has_no_result()
    {
        var shop = (await Results(Changed(Sslyze, f => f["server_scan_results"]![0]!["scan_result"]!["supported_groups"] = JsonNode.Parse("""{"status":"ERROR","error_reason":"CONNECTIVITY_ISSUE","result":null}"""))))[0];
        Assert.Equal(ScanResultKinds.Other, shop.ResultKind);
        Assert.Contains(shop.Uncertainty, u => u.StartsWith("incomplete: the tool reports an error in supported_groups", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_server_the_tool_could_not_reach_is_said_and_gets_no_record()
    {
        var rows = await Adapter.ReadText(Text(Sslyze));
        Assert.Equal(["$.server_scan_results[3]", "$.invalid_server_strings[0]"], rows.Where(r => r.Rejection is not null).Select(r => r.RowLocator));
        Assert.DoesNotContain(rows, r => r.Record?.NativeKey.Contains("10.20.0.41", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task One_name_at_two_addresses_keeps_the_least_good_answer(int good)
    {
        var results = await Results(Changed(Pretty, f =>
        {
            var servers = f["scanResult"]!.AsArray();
            var other = servers[0]!.DeepClone();
            other["ip"] = "192.0.2.31";
            servers.Insert(1, other);
            Set(f, 1 - good, "FS_KEMs", "No KEMs offered");
        }));
        var shop = Assert.Single(results, r => r.TargetHostname == "shop.example.test");
        Assert.Equal(ScanResultKinds.PqcNotOffered, shop.ResultKind);
        Assert.Contains(shop.Uncertainty, u => u.Contains("tested at 2 addresses", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_later_of_two_runs_in_one_file_counts()
    {
        var results = await Results(Changed(Flat, f =>
        {
            var line = f.AsArray().First(l => (string?)l!["id"] == "FS_KEMs")!.DeepClone();
            line["finding"] = "No KEMs offered";
            f.AsArray().Add(line);
        }));
        Assert.Equal(ScanResultKinds.Other, results[0].ResultKind);
    }

    [Fact]
    public async Task An_address_in_brackets_is_read()
    {
        var results = await Results(Changed(Flat, f => { foreach (var l in f.AsArray()) if ((string?)l!["ip"] is { } ip && ip.EndsWith("10.20.0.31", StringComparison.Ordinal)) l["ip"] = "intranet.example.test/[fd00::31]"; }));
        Assert.Contains(results, r => r.NativeKey == "tls/fd00::31/443" && r.TargetAddress == "fd00::31");
    }

    [Theory]
    [InlineData(ErrorCodes.ProhibitedContent, Pretty, "testssl.sh --basicauth planted:secret --jsonfile-pretty r.json")]
    [InlineData(ErrorCodes.ProhibitedContent, Pretty, "testssl.sh --basicauth=planted:secret")]
    public async Task A_password_on_the_command_line_refuses_the_file(string code, string name, string command)
    {
        var text = Changed(name, f => f["Invocation"] = command);
        var error = await Assert.ThrowsAsync<AdapterDocumentException>(() => Adapter.ReadText(text, Saved));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_password_refuses_the_file()
    {
        // Also on a server that was never reached.
        foreach (var server in new[] { 0, 3 })
        {
            var text = Changed(Sslyze, f => f["server_scan_results"]![server]!["server_location"]!["http_proxy_settings"] = JsonNode.Parse("""{"hostname":"proxy.example.test","port":3128,"basic_auth_user":"planted","basic_auth_password":"secret"}"""));
            Assert.Equal(ErrorCodes.ProhibitedContent, await Adapters.DocumentError(() => Adapter.ReadText(text)));
        }
    }

    [Theory]
    [InlineData(Flat)]
    [InlineData(Pretty)]
    [InlineData(Sslyze)]
    public async Task A_private_key_refuses_the_file(string name)
    {
        var text = Changed(name, f => { if (f is JsonArray lines) lines[1]!["finding"] = Key; else f["added"] = Key; });
        Assert.Equal(ErrorCodes.ProhibitedContent, await Adapters.DocumentError(() => Adapter.ReadText(text, Saved)));
    }
    private const string Key = "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----";

    [Fact]
    public async Task Nothing_of_the_person_who_ran_it_is_kept()
    {
        foreach (var name in new[] { Pretty, Sslyze })
        {
            var all = string.Join("\n", (await Records(Text(name))).Select(r => System.Text.Json.JsonSerializer.Serialize(r, r.GetType())));
            foreach (var word in new[] { "tester.example.test", "targets.txt", "ehlo.example.test", "Invocation" }) Assert.DoesNotContain(word, all, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""[]""", ErrorCodes.MalformedDocument)]
    [InlineData("""[{"id":"TLS1_3"}]""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"hosts":[]}""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"version":"3.0.9","startTime":"1796119200","scanResult":[]}""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"version":"3.20","startTime":"1796119200","scanResult":[]}""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"server_scan_results":[],"sslyze_version":"5.2.0","date_scans_completed":"2026-12-01T10:00:00Z"}""", ErrorCodes.UnsupportedSchema)]
    [InlineData("""{"server_scan_results":[],"sslyze_version":"7.0.0"}""", ErrorCodes.MissingField)]
    [InlineData("""[{"id":"TLS1_3","ip":"a/10.0.0.1","port":"443","finding":"offer""", ErrorCodes.MalformedDocument)]
    public async Task Another_file_is_refused(string text, string code) => Assert.Equal(code, await Adapters.DocumentError(() => Adapter.ReadText(text, Saved)));

    [Fact]
    public async Task A_flat_file_needs_the_day_it_was_saved_and_says_where_the_day_is_from()
    {
        Assert.Equal(ErrorCodes.MissingField, await Adapters.DocumentError(() => Adapter.ReadText(Text(Flat))));
        Assert.All(await Results(Text(Flat)), r => Assert.Contains(r.Uncertainty, u => u.StartsWith("time: ", StringComparison.Ordinal)));
        Assert.All(await Results(Text(Pretty)), r => Assert.DoesNotContain(r.Uncertainty, u => u.StartsWith("time: ", StringComparison.Ordinal)));
    }
}
