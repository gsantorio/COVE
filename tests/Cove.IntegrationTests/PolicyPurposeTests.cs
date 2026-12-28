using System.Net;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Policy checks on certificates, TLS versions and ciphers, from stored evidence to the finding, and the shipped templates.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class PolicyPurposeTests(CoveFixture fx)
{
    private const string Rules = """
        {"schema":"cove.policy-rules/1","rules":[
        {"key":"key","title":"No classical key after 2035","purpose":"certificateSubjectKey","acceptedAlgorithms":[],"noClassicalAfter":"2035-12-31"},
        {"key":"tls","title":"TLS 1.3","purpose":"protocolVersion","acceptedAlgorithms":[],"minimumVersion":"TLS 1.3"},
        {"key":"cipher","title":"256 bits","purpose":"dataProtection","acceptedAlgorithms":[],"minimumStrengthBits":256}]}
        """;
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static DateTimeOffset Ago(double days) => Now.AddDays(-days);

    private Guid _site, _source, _run, _segment, _endpoint, _version;

    private async Task<T> RunAsync<T>(Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(_site, "ana", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    /// <summary>A site with one declared path to orders.example.test:443 and an active policy with the rules above.</summary>
    private async Task SetUpAsync()
    {
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Ago(60) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            _site = site.Id;
        }
        await RunAsync(async (sp, db) =>
        {
            var source = new SourceInstance { Code = "feed", Name = "feed", AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = Ago(50) };
            var system = new SystemRecordEntity { NativeKey = "s1", Name = "Orders", SourceInstanceId = source.Id, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
            var service = new BusinessService { NativeKey = "v1", Name = "Orders web", SystemId = system.Id, SourceInstanceId = source.Id, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
            var first = Import(source.Id);
            var server = new Asset { NativeKey = "srv", Name = "srv-01", SystemId = system.Id, SourceInstanceId = source.Id, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            var address = new Endpoint { AssetId = server.Id, Hostname = "orders.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Ago(40) };
            var segment = new ServiceSegment { NativeKey = "g", ServiceId = service.Id, ServiceNativeKey = "v1", Name = "Clients", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetHostname = "orders.example.test", TargetPort = 443, TargetTransport = "tcp", TargetProtocol = "TLS", SourceInstanceId = source.Id, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            db.AddRange(source, first, system, service, server, address, segment);
            await db.SaveChangesAsync();
            (_source, _run, _segment, _endpoint) = (source.Id, first.Id, segment.Id, address.Id);
            var version = (await sp.GetRequiredService<WorkflowService>().SaveDraftAsync("p", "Policy", null, null, null, true, Rules, null, default)).Version;
            _version = version.Id;
            return await db.PolicyVersions.Where(v => v.Id == _version).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, "active"));
        });
    }

    private static ImportRun Import(Guid source) => new() { SourceInstanceId = source, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = "test", AdapterVersion = "1", RequestedBy = "test", CreatedAt = Ago(1) };

    private SourceRecordRevision Raw(CoveDbContext db, DateTimeOffset at, Guid? run = null)
    {
        var key = Guid.NewGuid().ToString("N");
        var raw = new SourceRecordRevision { SourceInstanceId = _source, ImportRunId = run ?? _run, RecordKind = "test", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = at };
        db.Add(raw);
        return raw;
    }

    private void Connection(CoveDbContext db, DateTimeOffset at, string version, string cipher, string? sha)
    {
        var raw = Raw(db, at);
        var service = db.ServiceSegments.Single(s => s.Id == _segment).ServiceId;
        var flow = new Flow { SourceInstanceId = _source, Lineage = "test", RunId = "run", FlowKey = raw.NativeKey, NativeKey = raw.NativeKey, Computer = "pc-01", MatchStatus = MatchStatus.Matched, ServiceId = service, SegmentId = _segment, FirstIngestedAt = at, MatchedAt = at, ObservedAt = at };
        db.AddRange(flow, new FlowRevision
        {
            FlowId = flow.Id,
            SourceRevisionId = raw.Id,
            IngestedAt = at,
            ObservedAt = at,
            Classification = CryptoClass.Hybrid,
            Protocol = "TLS",
            ProtocolVersion = version,
            CipherSuiteName = cipher,
            CertificateSha256 = sha,
            Sni = "orders.example.test",
            DestinationPort = 443,
            HandshakeCompletion = HandshakeCompletion.EndpointConfirmed,
            PeerVerification = "unknown",
            ObservedRole = ObservedRole.Client,
            EvidenceState = EvidenceState.Observed,
            Method = ObservationMethod.Packet
        });
    }

    private string Certificate(CoveDbContext db, string name, string key, int years, DateTimeOffset seen, string? host = null, Guid? run = null)
    {
        var sha = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var c = new Certificate { Sha256 = sha, SubjectCommonName = name, SubjectKeyAlgorithm = key, SubjectKeyBits = key == "RSA" ? 2048 : null, SignatureAlgorithm = "sha256WithRSAEncryption", NotAfter = Now.AddYears(years), Origin = "observed", EvidenceState = EvidenceState.Observed, SourceInstanceId = _source, FirstKnownAt = seen, UpdatedAt = seen };
        db.Add(c);
        if (host is not null)
            db.Add(new CertificateUse { CertificateId = c.Id, Sha256 = sha, Role = "serverLeaf", Hostname = host, Port = 443, EvidenceState = EvidenceState.Observed, Method = "scan", ObservedAt = seen, SourceRevisionId = Raw(db, seen, run).Id, SourceInstanceId = _source });
        return sha;
    }

    private Task<List<AssessmentDto>> EvaluateAsync(double from = 2, Guid? snapshot = null, bool simulate = false) => RunAsync(async (sp, db) =>
    {
        var made = await sp.GetRequiredService<PolicyEvaluator>().EvaluateAsync(new EvaluationRequest(_version, Ago(from), Now, SnapshotId: snapshot, Simulate: simulate), default);
        var ids = made.Select(a => a.Id).ToList();
        return await sp.GetRequiredService<WorkQueries>().AssessmentsAsync(db.Assessments.AsNoTracking().Where(a => ids.Contains(a.Id)), default);
    });

    /// <summary>Says this time the first time it is asked, and the true time from then on.</summary>
    private sealed class SlowStart(DateTimeOffset first) : TimeProvider
    {
        private int _asked;
        public override DateTimeOffset GetUtcNow() => Interlocked.Increment(ref _asked) == 1 ? first : System.GetUtcNow();
    }

    [Fact]
    public async Task A_reader_of_events_gets_the_lines_of_a_policy_run_that_ended_after_the_reader_had_passed_its_start()
    {
        await SetUpAsync();
        await RunAsync(async (_, db) => { Connection(db, Ago(1), "1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", null); return await db.SaveChangesAsync(); });
        var place = (await RunAsync((sp, _) => sp.GetRequiredService<EventQueries>().ReadAsync(new(null, null, null), EventQueries.Limit, "lab", default))).Next;

        // The run began five minutes ago, and ends now.
        await RunAsync((sp, db) => new PolicyEvaluator(db, sp.GetRequiredService<ISiteContext>(), new SlowStart(DateTimeOffset.UtcNow.AddMinutes(-5))).EvaluateAsync(new EvaluationRequest(_version, Ago(2), Now), default));

        // Three minutes later the same reader comes back.
        Task<EventPage> LaterAsync() => RunAsync((sp, db) => new EventQueries(db, sp.GetRequiredService<ISiteContext>(), sp.GetRequiredService<ChangeQueries>(), new Installation.Clock { Ahead = TimeSpan.FromMinutes(3) }).ReadAsync(place, EventQueries.Limit, "lab", default));
        Assert.Equal(["cipher", "tls"], (await LaterAsync()).Lines.Where(l => l.Event == "detected").Select(l => l.Rule!).Order());

        // While a run writes its lines, a reader waits for them: their time is set and nobody can see them yet.
        await RunAsync(async (_, db) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.LockFindingsAsync(_site, TimeSpan.FromSeconds(5), "busy", default);
            var reading = LaterAsync();
            Assert.NotSame(reading, await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(1))));
            await tx.CommitAsync();
            Assert.Equal(2, (await reading).Lines.Count(l => l.Event == "detected"));
            return 0;
        });
    }

    [Fact]
    public async Task Certificates_versions_and_ciphers_go_from_stored_evidence_to_findings()
    {
        await SetUpAsync();
        var silent = await EvaluateAsync();
        Assert.Equal(3, silent.Count);
        Assert.All(silent, a => Assert.Equal(AssessmentResult.InsufficientEvidence, a.Result));

        var sha = await RunAsync(async (_, db) =>
        {
            var old = Certificate(db, "orders.example.test", "RSA", 19, Ago(1));
            Connection(db, Ago(1), "1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", old);
            Connection(db, Ago(1), "1.3", "TLS_AES_256_GCM_SHA384", old);
            await db.SaveChangesAsync();
            return old;
        });
        var results = (await EvaluateAsync()).ToDictionary(a => a.RuleKey);
        Assert.All(results.Values, a => Assert.Equal((AssessmentResult.Fail, _segment), (a.Result, a.SegmentId)));
        Assert.Equal((1, 1), (results["key"].SampleCount, results["key"].FailingCount)); // one certificate, on two connections
        Assert.Equal(2, results["key"].SupportingFlowIds.Count);
        Assert.Equal(sha, Assert.Single(results["key"].OtherEvidence).Reference);
        Assert.Equal((2, 1), (results["tls"].SampleCount, results["tls"].FailingCount));
        Assert.Contains("TLS 1.2", results["tls"].Reason, StringComparison.Ordinal);
        Assert.Contains("AES-128-GCM", results["cipher"].Reason, StringComparison.Ordinal);

        var findings = await RunAsync((_, db) => db.Findings.AsNoTracking().OrderBy(f => f.Purpose).Select(f => f.Purpose).ToListAsync());
        Assert.Equal([CryptoFunction.CertificateSubjectKey, CryptoFunction.DataProtection, CryptoFunction.ProtocolVersion], findings);

        // Frozen connections keep their version, cipher and certificate, so a snapshot gives the same answers.
        var snapshot = await RunAsync(async (sp, _) => (await sp.GetRequiredService<SnapshotService>().CreateAsync("Then", Ago(2), Now, null, default)).Id);
        Assert.All(await EvaluateAsync(snapshot: snapshot, simulate: true), a => Assert.Equal(AssessmentResult.Fail, a.Result));
    }

    [Fact]
    public async Task A_scan_speaks_for_the_server_and_a_replaced_certificate_no_longer_counts()
    {
        await SetUpAsync();
        var run = await RunAsync(async (_, db) =>
        {
            var import = Import(_source);
            db.Add(import);
            await db.SaveChangesAsync();
            Certificate(db, "orders.example.test", "RSA", 19, Ago(1.5), "orders.example.test");
            Certificate(db, "orders.example.test", "ML-DSA-65", 19, Ago(1), "orders.example.test", import.Id);
            Certificate(db, "printer.example.test", "RSA", 19, Ago(1), "printer.example.test");
            var raw = Raw(db, Ago(1), import.Id);
            db.Add(new ScanResult
            {
                NativeKey = raw.NativeKey,
                RecordKind = RecordKinds.CipherInventory,
                ScanId = "1",
                PluginId = "1",
                ResultKind = "inventory",
                EvidenceState = EvidenceState.Offered,
                EndpointId = _endpoint,
                TargetHostname = "orders.example.test",
                Port = 443,
                ObservedAt = Ago(1),
                CurrentRevisionId = raw.Id,
                SourceInstanceId = _source,
                FirstKnownAt = Ago(1),
                UpdatedAt = Ago(1),
                ItemsJson = """[{"function":"protocolVersion","name":"TLSv1.0"},{"function":"protocolVersion","name":"TLSv1.3"},{"function":"dataProtection","name":"TLS_AES_256_GCM_SHA384"}]""",
            });
            await db.SaveChangesAsync();
            return import.Id;
        });

        // The import itself starts the check, for the path it described and the rules it can speak for.
        await RunAsync(async (sp, _) => { await sp.GetRequiredService<PolicyEvaluator>().OnScansChangedAsync(run, default); return 0; });
        var stored = await RunAsync((_, db) => db.Assessments.AsNoTracking().Where(a => a.SegmentId == _segment).ToDictionaryAsync(a => a.RuleKey, a => a.Result));
        Assert.Equal((AssessmentResult.Pass, AssessmentResult.Fail), (stored["key"], stored["tls"]));

        var results = await EvaluateAsync();
        var here = results.Where(a => a.SegmentId == _segment).ToDictionary(a => a.RuleKey);
        Assert.Equal(AssessmentResult.Pass, here["key"].Result); // the RSA certificate was replaced
        Assert.Equal(AssessmentResult.Fail, here["tls"].Result);
        Assert.Equal("scanResult", Assert.Single(here["tls"].OtherEvidence).Kind);
        Assert.Equal(AssessmentResult.InsufficientEvidence, here["cipher"].Result); // accepting a strong cipher is not using it
        // The printer is on no declared path: said once, named, and never a finding.
        var pending = Assert.Single(results, a => a.SegmentId is null);
        Assert.Equal(("key", AssessmentResult.ApplicabilityPending), (pending.RuleKey, pending.Result));
        Assert.Equal("printer.example.test", Assert.Single(pending.OtherEvidence).Name);
        Assert.Equal([CryptoFunction.ProtocolVersion], await RunAsync((_, db) => db.Findings.AsNoTracking().Select(f => f.Purpose).ToListAsync()));
    }

    /// <summary>One result of a scan, as an import stores it: the row, and the record it came from.</summary>
    private void Scan(CoveDbContext db, DateTimeOffset at, Guid run, Guid endpoint, params InventoryItem[] items)
    {
        var record = new ScanResultRecord { NativeKey = "scan/" + endpoint, SourceRevision = "1", RevisionMethod = "digest", ObservedAt = at, ContentDigest = "d", RowLocator = "r", ScanId = "1", PluginId = "1", ResultKind = ScanResultKinds.PqcOffered, Items = items, EvidenceState = EvidenceState.Tested, Method = ObservationMethod.Scanner };
        var raw = Raw(db, at, run);
        (raw.RecordKind, raw.ObservedAt, raw.ExtractJson) = (RecordKinds.ScanResult, at, Canonical.Serialize(record));
        db.Add(new ScanResult { NativeKey = raw.NativeKey, RecordKind = RecordKinds.ScanResult, ScanId = "1", PluginId = "1", ResultKind = ScanResultKinds.PqcOffered, EvidenceState = EvidenceState.Tested, EndpointId = endpoint, TargetHostname = "orders.example.test", Port = 443, ObservedAt = at, CurrentRevisionId = raw.Id, SourceInstanceId = _source, FirstKnownAt = at, UpdatedAt = at, ItemsJson = JsonSerializer.Serialize(items, Canonical.Json) });
    }

    [Fact]
    public async Task A_scan_of_ssh_lists_and_signatures_is_judged_when_it_arrives()
    {
        await SetUpAsync();
        const string Own = """
            {"schema":"cove.policy-rules/1","rules":[
            {"key":"sig","title":"Signature","purpose":"handshakeAuthentication","acceptedAlgorithms":["ML-DSA-65"],"deadline":"2031-12-31"},
            {"key":"ssh","title":"SSH ciphers","purpose":"sshCiphers","acceptedAlgorithms":["aes256-gcm@openssh.com"]},
            {"key":"mac","title":"SSH MACs","purpose":"sshMacs","acceptedAlgorithms":["hmac-sha2-256"]}]}
            """;
        var (run, login) = await RunAsync(async (_, db) =>
        {
            await db.PolicyVersions.Where(v => v.Id == _version).ExecuteUpdateAsync(u => u.SetProperty(v => v.RulesJson, Own));
            var web = await db.ServiceSegments.AsNoTracking().SingleAsync(s => s.Id == _segment);
            var address = new Endpoint { AssetId = web.TargetAssetId!.Value, Hostname = "orders.example.test", Port = 22, Transport = "tcp", Protocol = "SSH", FirstKnownAt = Ago(40) };
            var step = new ServiceSegment { NativeKey = "g22", ServiceId = web.ServiceId, ServiceNativeKey = "v1", Name = "Logins", InitiatorClientGroup = "clients", TargetAssetId = web.TargetAssetId, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetHostname = "orders.example.test", TargetPort = 22, TargetTransport = "tcp", TargetProtocol = "SSH", SourceInstanceId = _source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            var import = Import(_source);
            db.AddRange(address, step, import);
            await db.SaveChangesAsync();
            Scan(db, Ago(1), import.Id, _endpoint, new InventoryItem(CryptoFunction.HandshakeAuthentication, "rsa_pss_rsae_sha256", null, null));
            Scan(db, Ago(1), import.Id, address.Id, new InventoryItem(CryptoFunction.DataProtection, "aes256-gcm@openssh.com", null, "SSH"), new InventoryItem(CryptoFunction.DataProtection, "aes128-cbc", null, "SSH"), new InventoryItem(CryptoFunction.Hash, "hmac-sha2-256", null, "SSH"));
            await db.SaveChangesAsync();
            return (import.Id, step.Id);
        });

        await RunAsync(async (sp, _) => { await sp.GetRequiredService<PolicyEvaluator>().OnScansChangedAsync(run, default); return 0; });
        var stored = await RunAsync((_, db) => db.Assessments.AsNoTracking().ToListAsync());
        string? Of(string rule, Guid step) => stored.SingleOrDefault(a => a.RuleKey == rule && a.SegmentId == step)?.Result;
        Assert.Equal((AssessmentResult.Fail, AssessmentResult.Fail, AssessmentResult.Pass), (Of("sig", _segment), Of("ssh", login), Of("mac", login)));
        // The import said nothing about SSH on the web address, nor about a TLS signature on the SSH one.
        Assert.Equal((null, null), (Of("ssh", _segment), Of("sig", login)));
        var findings = await RunAsync((sp, _) => sp.GetRequiredService<WorkQueries>().FindingsAsync(new FindingFilter(null, null, null, null, null), default));
        Assert.Equal([CryptoFunction.HandshakeAuthentication, CryptoFunction.SshCiphers], findings.Select(f => f.Purpose).Order(StringComparer.Ordinal));
        var ssh = await RunAsync((sp, _) => sp.GetRequiredService<WorkQueries>().FindingAsync(findings.Single(f => f.Purpose == CryptoFunction.SshCiphers).PublicId, default));
        Assert.Equal("srv-01", Assert.Single(ssh!.Machines!).Name);
        Assert.Contains("aes128-cbc", Assert.Single(ssh.Assessments).Reason, StringComparison.Ordinal);
        Assert.Contains("SSH server's settings", ssh.NextAction!.Value.GetProperty("action").GetString(), StringComparison.Ordinal);

        // A later scan is the newest look: the repaired list passes, and the web address is outside the SSH rules.
        await RunAsync(async (_, db) =>
        {
            Scan(db, Ago(0.5), _run, _endpoint, new InventoryItem(CryptoFunction.HandshakeAuthentication, "ML-DSA-65", null, null));
            return await db.SaveChangesAsync();
        });
        var again = await EvaluateAsync();
        Assert.Equal(AssessmentResult.Pass, again.Single(a => a.RuleKey == "sig" && a.SegmentId == _segment).Result);
        Assert.Equal(AssessmentResult.NotApplicable, again.Single(a => a.RuleKey == "ssh" && a.SegmentId == _segment).Result);
        // A snapshot froze connections and no scan: it says so and passes nothing.
        var snapshot = await RunAsync(async (sp, _) => (await sp.GetRequiredService<SnapshotService>().CreateAsync("Then", Ago(2), Now, null, default)).Id);
        Assert.DoesNotContain(await EvaluateAsync(snapshot: snapshot, simulate: true), a => a.Result is AssessmentResult.Pass or AssessmentResult.Fail);
    }

    [Theory]
    [InlineData("traffic", AssessmentResult.Pass)]
    [InlineData("export", AssessmentResult.Fail)]
    public async Task A_scanned_certificate_stops_counting_once_traffic_shows_another_there_and_not_when_an_export_names_one(string by, string expected)
    {
        await SetUpAsync();
        await RunAsync(async (_, db) =>
        {
            Certificate(db, "orders.example.test", "RSA", 19, Ago(1.5), "orders.example.test");
            var next = Certificate(db, "orders.example.test", "ML-DSA-65", 19, Ago(1), by == "export" ? "orders.example.test" : null);
            if (by == "traffic") Connection(db, Ago(1), "1.3", "TLS_AES_256_GCM_SHA384", next);
            else db.ChangeTracker.Entries<CertificateUse>().Single(u => u.Entity.Sha256 == next).Entity.EvidenceState = EvidenceState.Declared;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(expected, (await EvaluateAsync()).Single(a => a.RuleKey == "key" && a.SegmentId == _segment).Result);
    }

    [Fact]
    public async Task A_template_becomes_a_draft_once_and_is_never_active_by_itself()
    {
        var steward = await fx.SignInAsync("demo:steward.west");
        var ana = await fx.SignInAsync("demo:ana.west");
        var templates = (await ana.GetAsync("west", "/api/v1/policy-templates")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["cnsa-2.0", "nist-ir-8547", "uk-ncsc-pqc", "us-federal-m-26-15"], templates.Select(t => t.GetProperty("key").GetString()));

        const string Path = "/api/v1/policy-templates/nist-ir-8547/draft";
        await PostAsync(ana, Path, HttpStatusCode.Forbidden);
        await PostAsync(steward, "/api/v1/policy-templates/other/draft", HttpStatusCode.NotFound);
        var profile = await PostAsync(steward, Path, HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("activeVersion").ValueKind);
        var version = Assert.Single(profile.GetProperty("versions").EnumerateArray());
        Assert.Equal("draft", version.GetProperty("status").GetString());
        Assert.Contains("not advice", version.GetProperty("reasoning").GetString(), StringComparison.Ordinal);
        Assert.Contains("https://csrc.nist.gov/pubs/ir/8547/final", profile.GetProperty("reference").GetString(), StringComparison.Ordinal);
        Assert.Equal(templates[1].GetProperty("rules").GetRawText(), version.GetProperty("rules").GetRawText());
        Assert.Equal("draft_exists", (await PostAsync(steward, Path, HttpStatusCode.Conflict)).GetProperty("code").GetString());
    }

    private static async Task<JsonElement> PostAsync(CoveClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.SendAsync(HttpMethod.Post, "west", path, null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
}
