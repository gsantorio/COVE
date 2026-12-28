using System.Net;
using System.Text.Json;
using Cove.Connectors.TlsScan;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>"Where do we use X?": one answer for every spelling, each kind of record by itself, and never "not used" for what was not looked at.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class WhereTests(CoveFixture fx)
{
    private const string Url = "/api/v1/where?algorithm=";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InSiteAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "ana", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private async Task<Guid> NewSiteAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    }

    /// <summary>One system with an owner, one machine and one server address, and in each kind of record something with P-256 or OpenSSL and something without.</summary>
    private async Task<Guid> FilledSiteAsync()
    {
        var site = await NewSiteAsync();
        return await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "s", Name = "s", AdapterKind = "cove.facts", PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            T Known<T>(T row) where T : NativeEntity { row.SourceInstanceId = source.Id; row.FirstKnownAt = Now.AddDays(-10); row.UpdatedAt = Now; return row; }
            var ledger = Known(new SystemRecordEntity { NativeKey = "ledger", Name = "Ledger" });
            var machine = Known(new Asset { NativeKey = "srv", Name = "srv", SystemId = ledger.Id });
            var endpoint = new Endpoint { AssetId = machine.Id, Hostname = "ledger.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Now.AddDays(-10) };
            db.AddRange(source, ledger, machine, endpoint, new OwnerAssignment { SubjectKind = "system", SubjectId = ledger.Id, Responsibility = "service", OwnerName = "Ledger team", EffectiveFrom = Now.AddDays(-10), KnownAt = Now.AddDays(-10) });

            ScanResult Scan(string key, string host, Guid? at, string[] groups, InventoryItem[] items, string tried) => Known(new ScanResult
            {
                NativeKey = key,
                RecordKind = RecordKinds.ScanResult,
                ScanId = "1",
                PluginId = "cove.tls-scan",
                ResultKind = "pqcOffered",
                TargetHostname = host,
                Port = 443,
                EvidenceState = EvidenceState.Tested,
                ObservedAt = Now.AddHours(-1),
                EndpointId = at,
                AssetId = at is null ? null : machine.Id,
                OfferedGroupsJson = JsonSerializer.Serialize(groups),
                ItemsJson = JsonSerializer.Serialize(items, Canonical.Json),
                TestContext = "A scan." + TlsScanAdapter.ScanTried.Before + tried + TlsScanAdapter.ScanTried.After + " No name was sent.",
            });
            db.AddRange(Scan("a", "ledger.example.test", endpoint.Id, ["X25519", "secp256r1"], [new(CryptoFunction.HandshakeAuthentication, "ecdsa_secp256r1_sha256", null, null)], "X25519, secp256r1, secp384r1"), Scan("b", "other.example.test", null, ["X25519MLKEM768"], [], "X25519MLKEM768, secp384r1"));

            Certificate Leaf(string name, string sha, string key, int bits, string signature, string issuer) => new()
            {
                Sha256 = string.Concat(Enumerable.Repeat(sha, 64)),
                SubjectCommonName = name,
                IssuerCommonName = issuer,
                SubjectKeyAlgorithm = key,
                SubjectKeyBits = bits,
                SignatureAlgorithm = signature,
                NotAfter = Now.AddDays(90),
                Origin = "scan",
                EvidenceState = EvidenceState.Observed,
                SourceInstanceId = source.Id,
                FirstKnownAt = Now.AddDays(-10),
                UpdatedAt = Now,
            };
            db.AddRange(Leaf("rsa.example.test", "a", "RSA", 2048, "sha256WithRSAEncryption", "Example Trust CA 1"), Leaf("ec.example.test", "b", "id-ecPublicKey", 256, "sha256WithRSAEncryption", "Example Trust CA 1"),
                Leaf("big.example.test", "c", "id-ecPublicKey", 384, "sha256WithRSAEncryption", "Another CA"));

            CodeScan Review(string name, Guid? system) => new() { Name = name, FileName = "c.zip", SystemId = system, UploadedBy = "x", UploadedByName = "X", UploadedAt = Now.AddDays(-1), LanguagesJson = "[]", SkippedJson = "[]", RuleSetVersion = "1", RegistryVersion = "1" };
            var review = Review("Ledger code", ledger.Id);
            review.LibrariesJson = JsonSerializer.Serialize(new[] { new Cove.Connectors.CodeScan.CodeLibrary("npm", "openssl-wrapper", "1.0", "web/package.json", "general", "General") }, Canonical.Json);
            CodeScanFinding Finding(int number, string? algorithm, int? bits = null) => new() { CodeScanId = review.Id, Number = number, Path = $"src/f{number}.py", Line = 1, RuleId = "r", Function = "signature", Algorithm = algorithm, KeyBits = bits };
            db.AddRange(review, Finding(1, "prime256v1"), Finding(2, "secp256r1"), Finding(3, "ECDSA"), Finding(4, "RSA", 2048), Finding(5, "MD5"));

            var bill = Known(new BomDocument { NativeKey = "bill", SpecVersion = "1.6", RootName = "Ledger Server", RootVersion = "2.0", SupplierName = "Example Vendor" });
            BomComponent Part(string name, string? asset, string? primitive = null) => Known(new BomComponent { NativeKey = name, DocumentId = bill.Id, BomRef = name, ComponentType = asset is null ? "library" : "cryptographic-asset", Name = name, Version = asset is null ? "3.0.2" : null, CryptoAssetType = asset, Primitive = primitive, DetailJson = "{}" });
            db.AddRange(bill, Part("ECDSA-P256", "algorithm", "signature"), Part("AES-256-GCM", "algorithm", "ae"), Part("OpenSSL", null),
                Known(new SupplierStatement { NativeKey = "st", Supplier = "Example Vendor", Product = "Ledger Client", StatementKind = "plannedUpgrade", Capability = "Moves from P-256 to ML-KEM-768", EvidenceState = EvidenceState.Claimed }),
                Known(new Deployment { NativeKey = "d", AssetId = machine.Id, AssetNativeKey = "srv", Product = "OpenSSL", Release = "3.0.2", EvidenceState = EvidenceState.Installed }));

            EvidenceFact Fact(string kind, object attributes) => Known(new EvidenceFact { NativeKey = Guid.NewGuid().ToString("N"), FactKind = kind, SubjectType = FactSubjects.System, SubjectKey = "Ledger", SystemId = ledger.Id, AttributesJson = JsonSerializer.Serialize(attributes), EvidenceState = EvidenceState.Declared });
            db.AddRange(Fact(FactKinds.SigningTrust, new { signer = "Release", signatureAlgorithm = "ECDSA-P256-SHA256" }), Fact(FactKinds.StorageProtection, new { dataSet = "Books", encryptionAlgorithm = "AES-256-XTS", wrappingMethod = "RSA-3072" }),
                Fact(FactKinds.VpnTunnel, new { tunnelName = "Branch", ikeVersion = "2", keyExchange = "ecp256", authentication = "rsa", encryption = "aes256gcm16" }));
            await db.SaveChangesAsync();
            return site;
        });
    }

    private static readonly WhereRights Everything = new(true, true, true, true);
    private Task<WhereDto> AskAsync(Guid site, string asked, WhereRights? rights = null) =>
        InSiteAsync(site, (services, _) => services.GetRequiredService<WhereQueries>().ReadAsync(asked, rights ?? Everything, new QueryWindow(Now.AddDays(-7), Now, Now), 50, null, CancellationToken.None));
    private static WhereGroupDto Of(WhereDto answer, string key) => answer.Groups.Single(g => g.Key == key);

    [Fact]
    public async Task Each_kind_of_record_says_where_a_curve_is_used_with_its_owner_and_the_state_of_its_evidence()
    {
        var site = await FilledSiteAsync();
        var answer = await AskAsync(site, "P-256");
        Assert.Equal(WhereGroup.All, answer.Groups.Select(g => g.Key));

        var server = Assert.Single(Of(answer, WhereGroup.Servers).Items);
        Assert.Equal(("ledger.example.test:443", true, EvidenceState.Tested), (server.Name, server.Stated, server.EvidenceState));
        Assert.Equal(["Key exchange secp256r1", "Signature ecdsa_secp256r1_sha256"], server.Uses);
        Assert.Equal(new WhereSystemDto("Ledger", "Ledger team"), Assert.Single(server.Systems));
        Assert.Equal(["Ledger team"], Of(answer, WhereGroup.Servers).Owners);

        // The certificate has a key of 256 bits on a curve that nobody recorded: it may be P-256, and is not counted as one.
        var certificates = Of(answer, WhereGroup.Certificates);
        Assert.Equal((0, 1), (certificates.Count, certificates.NotStated));
        Assert.Equal(("ec.example.test", false), (Assert.Single(certificates.Items).Name, certificates.Items[0].Stated));

        var code = Of(answer, WhereGroup.Code);
        Assert.Equal((2, 1), (code.Count, code.NotStated));
        Assert.Equal("Ledger code", code.Items[0].Name);

        // What a bill declares and what a supplier says are never one row.
        var products = Of(answer, WhereGroup.Products);
        Assert.Equal([(EvidenceState.Claimed, 1), (EvidenceState.Declared, 1)], products.States.Select(s => (s.EvidenceState, s.Count)));
        Assert.Equal("Release", Assert.Single(Of(answer, WhereGroup.Keys).Items).Name);
        Assert.Equal("Branch", Assert.Single(Of(answer, WhereGroup.Tunnels).Items).Name);

        foreach (var spelling in new[] { "secp256r1", "prime256v1", "NIST P-256" })
        {
            var same = await AskAsync(site, spelling);
            Assert.Equal("P-256", same.Subject.Name);
            Assert.Equal(answer.Groups.Select(g => (g.Key, g.Count, g.NotStated)), same.Groups.Select(g => (g.Key, g.Count, g.NotStated)));
        }
        Assert.Equal(1, Of(await AskAsync(site, "RSA-2048"), WhereGroup.Certificates).Count);
    }

    [Fact]
    public async Task What_was_not_looked_at_is_said_and_is_not_a_zero()
    {
        var site = await FilledSiteAsync();
        var answer = await AskAsync(site, "P-256");
        // This site has no traffic and no sign-in files. A list of software cannot answer for a curve.
        Assert.Equal((WhereStatus.NoSource, WhereStatus.NoSource, WhereStatus.CannotTell), (Of(answer, WhereGroup.Traffic).Status, Of(answer, WhereGroup.Identity).Status, Of(answer, WhereGroup.Software).Status));
        Assert.All(answer.Groups.Where(g => g.Status != WhereStatus.Looked), g => Assert.False(string.IsNullOrEmpty(g.Reason)));
        // Looked at, and nothing there.
        var none = Of(await AskAsync(site, "P-384"), WhereGroup.Servers);
        Assert.Equal((WhereStatus.Looked, 0), (none.Status, none.Count));
        Assert.All((await AskAsync(await NewSiteAsync(), "RSA")).Groups, g => Assert.NotEqual(WhereStatus.Looked, g.Status));
    }

    /// <summary>A site with nothing but these tests of servers, each as a scan leaves it: the row, and its record in the history.</summary>
    private async Task<Guid> TestedSiteAsync(params ScanResultRecord[] tests)
    {
        var site = await NewSiteAsync();
        return await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "s", Name = "s", AdapterKind = "cove.tls-scan", PermittedEvidenceStates = "tested", CreatedAt = Now.AddDays(-50) };
            db.Add(source);
            foreach (var history in tests.GroupBy(t => t.NativeKey))
            {
                SourceRecordRevision? last = null;
                foreach (var t in history.OrderBy(t => t.ObservedAt))
                    db.Add(last = new() { SourceInstanceId = source.Id, RecordKind = RecordKinds.ScanResult, NativeKey = t.NativeKey, SourceRevision = t.SourceRevision, RevisionMethod = "digest", ContentDigest = t.ContentDigest, RowLocator = "row", Retained = "extract", ExtractJson = Canonical.Serialize(t), ObservedAt = t.ObservedAt, IngestedAt = t.ObservedAt!.Value });
                var newest = history.MaxBy(t => t.ObservedAt)!;
                db.Add(new ScanResult { NativeKey = newest.NativeKey, RecordKind = RecordKinds.ScanResult, ScanId = "1", PluginId = newest.PluginId, ResultKind = newest.ResultKind, TargetHostname = newest.TargetHostname, Port = newest.Port, EvidenceState = newest.EvidenceState, ObservedAt = newest.ObservedAt, OfferedGroupsJson = JsonSerializer.Serialize(newest.OfferedGroups), ItemsJson = JsonSerializer.Serialize(newest.Items, Canonical.Json), TestContext = newest.TestContext, CurrentRevisionId = last!.Id, SourceInstanceId = source.Id, FirstKnownAt = history.Min(t => t.ObservedAt)!.Value, UpdatedAt = Now });
            }
            await db.SaveChangesAsync();
            return site;
        });
    }

    private static ScanResultRecord Tested(string host, double daysAgo, string? service, string plugin, string[] offered, string? tried = null, params InventoryItem[] items)
    {
        var digest = Guid.NewGuid().ToString("N");
        return new()
        {
            NativeKey = plugin + "/" + host,
            SourceRevision = digest,
            RevisionMethod = "digest",
            ObservedAt = Now.AddDays(-daysAgo),
            ContentDigest = digest,
            RowLocator = "row",
            ScanId = "1",
            PluginId = plugin,
            ResultKind = ScanResultKinds.Other,
            TargetHostname = host,
            Port = 443,
            Service = service,
            OfferedGroups = offered,
            Items = items,
            EvidenceState = EvidenceState.Tested,
            Method = ObservationMethod.Scanner,
            TestContext = tried is null ? null : "A test of COVE." + TlsScanAdapter.ToolTried.Before + tried + TlsScanAdapter.ToolTried.After
        };
    }

    [Fact]
    public async Task A_group_a_version_or_a_function_that_no_test_tried_is_not_looked_at()
    {
        // Two TLS servers: one tried for three curves, one for a quantum-safe group only.
        var site = await TestedSiteAsync(Tested("a.example.test", 1, "TLSv1.3", TlsScanAdapter.GroupsPlugin, ["X25519"], "X25519, secp256r1, secp384r1", new InventoryItem(CryptoFunction.HandshakeAuthentication, "rsa_pss_rsae_sha256", null, null)),
            Tested("b.example.test", 1, "TLSv1.2", TlsScanAdapter.GroupsPlugin, [], "X25519MLKEM768"), Tested("b.example.test", 1, null, "10863", []));
        async Task<WhereGroupDto> ServersAsync(string asked, Guid? of = null) => Of(await AskAsync(of ?? site, asked), WhereGroup.Servers);
        void NotLooked(WhereGroupDto servers, string reason) => Assert.Equal((WhereStatus.CannotTell, reason, 0, 0), (servers.Status, servers.Reason, servers.Count, servers.Places));

        NotLooked(await ServersAsync("P-521"), "No server test tried P-521.");
        NotLooked(await ServersAsync("P-256"), "1 of 2 server addresses with a test were not tested for P-256.");
        // Nothing here lists the ciphers of a server.
        NotLooked(await ServersAsync("AES-256"), "No server test tried AES-256.");
        // A handshake ends on the newest version, so it says nothing about the older ones.
        NotLooked(await ServersAsync("TLS 1.0"), "No server test tried TLS 1.0.");
        var version = await ServersAsync("TLS 1.3");
        Assert.Equal((WhereStatus.Looked, 1, null), (version.Status, version.Count, version.Reason));
        // Found on one server, and the test of the other could not have shown it.
        var found = await ServersAsync("RSA");
        Assert.Equal((WhereStatus.Looked, 1, "1 of 2 server addresses with a test were not tested for RSA."), (found.Status, found.Count, found.Reason));

        // An SSH server sends its whole list, so what is not on it was looked for.
        var ssh = await TestedSiteAsync(Tested("s.example.test", 1, "SSH", TlsScanAdapter.SshPlugin, ["curve25519-sha256"], null, new InventoryItem(CryptoFunction.DataProtection, "aes128-ctr", null, AlgorithmRegistry.Ssh)));
        foreach (var asked in new[] { "P-521", "AES-256" })
            Assert.Equal((WhereStatus.Looked, 0, null), ((await ServersAsync(asked, ssh)).Status, (await ServersAsync(asked, ssh)).Count, (await ServersAsync(asked, ssh)).Reason));
    }

    [Fact]
    public async Task A_question_about_the_past_is_answered_by_the_test_of_then()
    {
        var site = await TestedSiteAsync(Tested("a.example.test", 20, "TLSv1.2", TlsScanAdapter.GroupsPlugin, ["secp521r1"], "secp521r1"), Tested("a.example.test", 1, "TLSv1.3", TlsScanAdapter.GroupsPlugin, ["X25519"], "X25519"),
            Tested("b.example.test", 30, "TLSv1.3", TlsScanAdapter.GroupsPlugin, ["X25519"], "X25519"));
        async Task<WhereGroupDto> ThenAsync(string asked, double daysAgo) => Of(await InSiteAsync(site, (services, _) => services.GetRequiredService<WhereQueries>().ReadAsync(asked, Everything, new QueryWindow(null, Now.AddDays(-daysAgo), Now), 50, null, CancellationToken.None)), WhereGroup.Servers);
        Assert.Equal(["a.example.test:443"], (await ThenAsync("P-521", 10)).Items.Select(i => i.Name));
        Assert.Equal("1 of 2 server addresses with a test were not tested for P-521.", (await ThenAsync("P-521", 10)).Reason);
        Assert.Equal("a.example.test:443", Assert.Single((await ThenAsync("TLS 1.2", 10)).Items).Name);
        Assert.Equal("No server test tried P-521.", (await ThenAsync("P-521", 0)).Reason);
        // Before the first test of the other server.
        Assert.Equal("No server test tried P-521.", (await ThenAsync("P-521", 25)).Reason);
    }

    [Fact]
    public async Task Connections_and_bills_that_do_not_report_it_are_no_zero_either()
    {
        var site = await NewSiteAsync();
        await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "s", Name = "s", AdapterKind = "cove.facts", PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            db.Add(source);
            AddFlow(db, source.Id, Now.AddDays(-1), "TLS");
            AddFlow(db, source.Id, Now.AddDays(-1), "DNS", suite: null);
            db.Add(new SupplierStatement { NativeKey = "st", Supplier = "Example Vendor", Product = "Ledger Client", StatementKind = "plannedUpgrade", Capability = "Faster start", EvidenceState = EvidenceState.Claimed, SourceInstanceId = source.Id, FirstKnownAt = Now.AddDays(-10), UpdatedAt = Now });
            return await db.SaveChangesAsync();
        });
        var signature = await AskAsync(site, "Ed25519");
        Assert.Equal((WhereStatus.CannotTell, "1 of 2 connections do not report their signature."), (Of(signature, WhereGroup.Traffic).Status, Of(signature, WhereGroup.Traffic).Reason));
        Assert.Equal((WhereStatus.CannotTell, "No bill of materials here lists algorithms."), (Of(signature, WhereGroup.Products).Status, Of(signature, WhereGroup.Products).Reason));
        // The cipher suite is on record, so another cipher was looked for.
        Assert.Equal((WhereStatus.Looked, 0), (Of(await AskAsync(site, "3DES"), WhereGroup.Traffic).Status, Of(await AskAsync(site, "3DES"), WhereGroup.Traffic).Count));
    }

    private static void AddFlow(CoveDbContext db, Guid source, DateTimeOffset at, string protocol, string? suite = "TLS_AES_128_GCM_SHA256", string? certificate = null, string? version = null)
    {
        var key = Guid.NewGuid().ToString("N");
        var raw = new SourceRecordRevision { SourceInstanceId = source, RecordKind = "flow", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = at };
        var flow = new Flow { SourceInstanceId = source, Lineage = "test", RunId = "run", FlowKey = key, NativeKey = key, Computer = "pc", MatchStatus = MatchStatus.Unresolved, Classification = CryptoClass.Classical, RevisionCount = 1, FirstIngestedAt = at, MatchedAt = at, ObservedAt = at };
        db.AddRange(raw, flow, new FlowRevision { FlowId = flow.Id, SourceRevisionId = raw.Id, IngestedAt = at, ObservedAt = at, Classification = CryptoClass.Classical, Protocol = protocol, ProtocolVersion = version, SelectedGroup = suite is null ? null : "x25519", CipherSuiteName = suite, CertificateSha256 = certificate, HandshakeCompletion = HandshakeCompletion.EndpointConfirmed, PeerVerification = "unknown", ObservedRole = ObservedRole.Client, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Packet });
    }

    [Fact]
    public async Task The_answer_reads_the_window_and_a_few_texts_however_much_there_is()
    {
        const int Servers = 400, Old = 600;
        var site = await TestedSiteAsync([.. Enumerable.Range(0, Servers).Select(i => Tested($"s{i:000}.example.test", 1, "TLSv1.3", TlsScanAdapter.GroupsPlugin, i == 0 ? ["secp521r1"] : ["X25519"], i == 0 ? "secp521r1" : "X25519, secp256r1"))]);
        var certificate = new string('d', 64);
        async Task FlowsAsync(int count, double daysAgo) => await InSiteAsync(site, async (_, db) =>
        {
            var source = await db.SourceInstances.Select(s => s.Id).SingleAsync();
            for (var i = 0; i < count; i++) AddFlow(db, source, Now.AddDays(-daysAgo), "TLS", certificate: certificate);
            return await db.SaveChangesAsync();
        });
        await InSiteAsync(site, async (_, db) =>
        {
            db.Add(new Certificate { Sha256 = certificate, SubjectCommonName = "ec.example.test", SubjectKeyAlgorithm = "id-ecPublicKey", SubjectKeyBits = 521, SignatureAlgorithm = "sha256WithRSAEncryption", NotAfter = Now.AddDays(90), Origin = "scan", EvidenceState = EvidenceState.Observed, SourceInstanceId = await db.SourceInstances.Select(s => s.Id).SingleAsync(), FirstKnownAt = Now.AddDays(-10), UpdatedAt = Now });
            return await db.SaveChangesAsync();
        });
        await FlowsAsync(3, 1);
        Task<(int Commands, List<(double Returned, Dictionary<string, double> Read)> Plans, WhereDto Answer)> ReadAsync(int most) => InSiteAsync(site, async (services, db) =>
        {
            using var log = new CommandLog(db);
            var answer = await services.GetRequiredService<WhereQueries>().ReadAsync("P-521", Everything, new QueryWindow(Now.AddDays(-7), Now, Now), most, null, default);
            var count = log.Count;
            return (count, await log.PlansAsync(), answer);
        });
        await ReadAsync(5);
        await FlowsAsync(Old, 100);
        await using (var admin = new Npgsql.NpgsqlConnection(fx.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var analyze = new Npgsql.NpgsqlCommand("ANALYZE \"Flows\", \"FlowRevisions\", \"ScanResults\", \"SourceRecordRevisions\"", admin);
            await analyze.ExecuteNonQueryAsync();
        }
        var (commands, plans, answer) = await ReadAsync(5);
        Assert.Equal(1, Of(answer, WhereGroup.Servers).Count);
        Assert.Equal("399 of 400 server addresses with a test were not tested for P-521.", Of(answer, WhereGroup.Servers).Reason);
        // The certificate was seen in the window, whose connections are the only ones that count for it.
        Assert.Equal(Now.AddDays(-1).UtcTicks / 10, Assert.Single(Of(answer, WhereGroup.Certificates).Items).LastSeen!.Value.UtcTicks / 10);
        // Two texts and one server leave the database, not 400 records. Connections before the window are not opened for the traffic group.
        Assert.All(plans, p => Assert.InRange(p.Returned, 0, 20));
        // In a database that other tests have filled, the planner can answer the traffic group with more than one such statement.
        var traffic = plans.Where(p => p.Read.ContainsKey("Flows") && p.Read.ContainsKey("FlowRevisions") && !p.Read.ContainsKey("Certificates") && p.Read["Flows"] > 0 && p.Read["Flows"] <= 3).ToList();
        Assert.NotEmpty(traffic);
        Assert.All(traffic, t => Assert.InRange(t.Read["FlowRevisions"], 1, 3));
        // The file is one pass over the same questions, with more items.
        Assert.Equal(commands, (await ReadAsync(10_000)).Commands);
    }

    [Fact]
    public async Task What_only_a_chain_a_tunnel_a_connection_or_a_list_of_software_shows_is_found()
    {
        var site = await NewSiteAsync();
        await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "s", Name = "s", AdapterKind = "cove.facts", PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            db.Add(source);
            // Two authorities that servers sent above their own certificate. A test tool sends the curve too, a scan only the size.
            void Authority(string name, char sha, string? curve)
            {
                var print = new string(sha, 64);
                db.AddRange(new Certificate { Sha256 = print, SubjectCommonName = name, IssuerCommonName = "Example Root", SubjectKeyAlgorithm = "id-ecPublicKey", SubjectKeyBits = 256, SignatureAlgorithm = "sha384WithRSAEncryption", NotAfter = Now.AddYears(5), Origin = "observed", EvidenceState = EvidenceState.Observed, SourceInstanceId = source.Id, FirstKnownAt = Now.AddDays(-1), UpdatedAt = Now },
                    new CertificateUse { Sha256 = print, Role = "intermediate", ChainPosition = 1, Hostname = "www.example.test", Port = 443, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Scanner, ObservedAt = Now.AddDays(-1), SourceInstanceId = source.Id, SourceRevisionId = Guid.NewGuid() });
                if (curve is null) return;
                var record = new CertificateRecord { NativeKey = "certificate/" + print, SourceRevision = "1", RevisionMethod = "digest", ContentDigest = print, RowLocator = "row", Sha256 = print, SubjectKeyAlgorithm = "id-ecPublicKey", SubjectKeyBits = 256, SubjectKeyParameters = curve, Origin = "observed", EvidenceState = EvidenceState.Observed };
                db.Add(new SourceRecordRevision { SourceInstanceId = source.Id, RecordKind = RecordKinds.Certificate, NativeKey = record.NativeKey, SourceRevision = "1", RevisionMethod = "digest", ContentDigest = print, RowLocator = "row", Retained = "extract", ExtractJson = Canonical.Serialize(record), IngestedAt = Now });
            }
            Authority("Example CA with its curve", 'a', "secp256r1");
            Authority("Example CA with its size", 'b', null);
            EvidenceFact Fact(string kind, object attributes, string? product = null, string? release = null) => new() { NativeKey = Guid.NewGuid().ToString("N"), FactKind = kind, SubjectType = FactSubjects.System, SubjectKey = "Ledger", Product = product, Release = release, AttributesJson = JsonSerializer.Serialize(attributes), EvidenceState = EvidenceState.Declared, SourceInstanceId = source.Id, FirstKnownAt = Now.AddDays(-1), UpdatedAt = Now };
            db.AddRange(Fact(FactKinds.VpnTunnel, new { tunnelName = "By number", keyExchange = "group19" }), Fact(FactKinds.VpnTunnel, new { tunnelName = "By name", keyExchange = "ecp256" }), Fact(FactKinds.VpnTunnel, new { tunnelName = "Another curve", keyExchange = "group20" }),
                Fact(FactKinds.SoftwareInstall, new { }, "OpenSSL", "3.5.4"));
            AddFlow(db, source.Id, Now.AddDays(-1), "TLS", version: "1.2");
            AddFlow(db, source.Id, Now.AddDays(-1), "TLS", version: "1.3");
            return await db.SaveChangesAsync();
        });
        var curve = await AskAsync(site, "P-256");
        Assert.Equal([("Example CA with its curve", true), ("Example CA with its size", false)], Of(curve, WhereGroup.Certificates).Items.Select(i => (i.Name, i.Stated)));
        Assert.Equal(["By name", "By number"], Of(curve, WhereGroup.Tunnels).Items.Where(i => i.Stated).Select(i => i.Name));
        Assert.Equal((1, 0), (Of(await AskAsync(site, "TLS 1.2"), WhereGroup.Traffic).Count, Of(await AskAsync(site, "TLS 1.2"), WhereGroup.Traffic).NotStated));
        Assert.Equal(["OpenSSL 3.5.4"], Of(await AskAsync(site, "OpenSSL"), WhereGroup.Software).Items.Select(i => i.Name));
    }

    [Fact]
    public async Task A_version_is_found_in_a_setting_that_names_two()
    {
        var site = await NewSiteAsync();
        await InSiteAsync(site, async (_, db) =>
        {
            var review = new CodeScan { Name = "Portal", FileName = "c.zip", UploadedBy = "x", UploadedByName = "X", UploadedAt = Now.AddDays(-1), LanguagesJson = "[]", SkippedJson = "[]", RuleSetVersion = "1", RegistryVersion = "1" };
            // As the scanner writes "ssl_protocols TLSv1.2 TLSv1.3;".
            db.AddRange(review, new CodeScanFinding { CodeScanId = review.Id, Number = 1, Path = "nginx.conf", Line = 1, RuleId = "r", Function = "tlsSetting", Algorithm = "TLSv1.2, TLSv1.3" });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(1, Of(await AskAsync(site, "TLS 1.2"), WhereGroup.Code).Count);
        Assert.Equal(1, Of(await AskAsync(site, "TLS 1.3"), WhereGroup.Code).Count);
    }

    [Fact]
    public async Task A_library_and_an_authority_are_found_by_name()
    {
        var site = await FilledSiteAsync();
        var library = await AskAsync(site, "openssl");
        Assert.Equal("OpenSSL 3.0.2", Assert.Single(Of(library, WhereGroup.Software).Items).Name);
        Assert.Equal(["OpenSSL 3.0.2"], Assert.Single(Of(library, WhereGroup.Products).Items).Uses);
        Assert.Equal(["openssl-wrapper 1.0"], Assert.Single(Of(library, WhereGroup.Code).Items).Uses);
        Assert.Equal(WhereStatus.CannotTell, Of(library, WhereGroup.Servers).Status);
        Assert.Equal(2, Of(await AskAsync(site, "Example Trust"), WhereGroup.Certificates).Count);
    }

    [Fact]
    public async Task Each_group_needs_the_permission_of_its_own_page()
    {
        var site = await FilledSiteAsync();
        string[] Seen(WhereDto answer) => [.. answer.Groups.Where(g => g.Status == WhereStatus.Looked).Select(g => g.Key)];
        var none = new WhereRights(false, false, false, false);
        Assert.Empty(Seen(await AskAsync(site, "P-256", none)));
        Assert.Equal([WhereGroup.Certificates], Seen(await AskAsync(site, "P-256", none with { Certificates = true })));
        Assert.Equal([WhereGroup.Code], Seen(await AskAsync(site, "P-256", none with { Code = true })));
        Assert.Equal([WhereGroup.Servers, WhereGroup.Products, WhereGroup.Tunnels], Seen(await AskAsync(site, "P-256", none with { Detail = true })));
        var keys = Of(await AskAsync(site, "P-256", none with { Plan = true }), WhereGroup.Keys);
        Assert.Equal((1, true), (keys.Count, keys.NamesHidden));
        Assert.Empty(keys.Items);
        Assert.Empty(keys.Owners);
    }

    [Fact]
    public async Task Another_site_changes_nothing_in_this_one()
    {
        var site = await NewSiteAsync();
        await FilledSiteAsync();
        Assert.All((await AskAsync(site, "P-256")).Groups, g => Assert.Equal((0, 0, 0), (g.Count, g.NotStated, g.Items.Count)));
    }

    [Fact]
    public async Task The_numbers_are_those_of_the_lists_behind_the_links()
    {
        var site = await FilledSiteAsync();
        foreach (var name in new[] { "RSA", "P-256", "X25519", "AES-256", "MD5" })
        {
            var answer = await AskAsync(site, name);
            int Sum(string key) => Of(answer, key).Count + Of(answer, key).NotStated;
            await InSiteAsync(site, async (services, _) =>
            {
                var (subject, inventory) = (CryptoSubject.Read(name), services.GetRequiredService<InventoryQueries>());
                Assert.Equal(Sum(WhereGroup.Certificates), (await services.GetRequiredService<WhereQueries>().CertificatesOfAsync(subject, default)).Matches.Count);
                var uses = await inventory.CryptoUsesAsync(new QueryWindow(Now.AddDays(-7), Now, Now), null, null, null, default, subject);
                Assert.Equal(Of(answer, WhereGroup.Servers).Items.Select(i => i.Name).Order(), uses.Where(u => u.SubjectKind == "endpoint").Select(u => u.Subject).Distinct().Order());
                Assert.Equal(Of(answer, WhereGroup.Products).States.Where(s => s.EvidenceState == EvidenceState.Declared).Sum(s => s.Count + s.NotStated), uses.Where(u => u.SubjectKind == "bom").Sum(u => u.Count));
                if (Of(answer, WhereGroup.Code).Items is [{ Id: { } review }, ..])
                    Assert.Equal(Sum(WhereGroup.Code), (await services.GetRequiredService<CodeScanQueries>().FindingsAsync(review, null, [], null, null, 0, 50, default, subject))!.Total);
                return true;
            });
        }
    }

    [Fact]
    public async Task What_a_scan_found_on_offer_is_added_to_the_uses_only_when_somebody_asks_for_an_algorithm()
    {
        var site = await FilledSiteAsync();
        var uses = await InSiteAsync(site, (services, _) => services.GetRequiredService<InventoryQueries>().CryptoUsesAsync(new QueryWindow(Now.AddDays(-7), Now, Now), null, null, null, default));
        Assert.DoesNotContain(uses, u => u.SubjectKind == "endpoint");
    }

    [Fact]
    public async Task The_address_and_its_file_follow_the_role_and_the_question()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        Assert.Equal((int)HttpStatusCode.UnprocessableEntity, await ana.StatusAsync("west", Url));
        Assert.Equal((int)HttpStatusCode.UnprocessableEntity, await ana.StatusAsync("west", Url + "RSA&group=nothing"));
        Assert.Equal((int)HttpStatusCode.UnprocessableEntity, await ana.StatusAsync("west", "/api/v1/crypto-uses?seenIn=nothing"));
        Assert.Equal((int)HttpStatusCode.Forbidden, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", Url + "RSA"));
        Assert.Equal((int)HttpStatusCode.Forbidden, await (await fx.SignInAsync("demo:eli.east")).StatusAsync("west", Url + "RSA"));

        // The executive viewer has no single records, and is told so for each kind.
        var executive = (await (await fx.SignInAsync("demo:exec.west")).GetAsync("west", Url + "RSA")).GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal("noPermission", executive.Single(g => g.GetProperty("key").GetString() == "servers").GetProperty("status").GetString());

        var traffic = (await ana.GetAsync("west", Url + "X25519&group=traffic&from=2026-11-01T00:00:00Z&to=2027-01-01T00:00:00Z")).GetProperty("groups").EnumerateArray().Single();
        Assert.Equal(("traffic", "looked"), (traffic.GetProperty("key").GetString(), traffic.GetProperty("status").GetString()));
        Assert.True(traffic.GetProperty("count").GetInt32() > 0);
        Assert.Equal(traffic.GetProperty("count").GetInt32(), traffic.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("stated").GetBoolean()).Sum(i => i.GetProperty("count").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, (await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/certificates?uses=RSA")).StatusCode);

        var file = await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/where/export?algorithm=X25519&from=2026-11-01T00:00:00Z&to=2027-01-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        var lines = await file.Content.ReadAsStringAsync();
        Assert.Contains("owners", lines.Split('\n').First(l => l.Contains("subject", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("X25519,traffic,used,observed", lines, StringComparison.Ordinal);
        Assert.Contains("X25519,software,notLookedAt", lines, StringComparison.Ordinal);
        Assert.Equal((int)HttpStatusCode.Forbidden, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", "/api/v1/where/export?algorithm=RSA"));
    }

    [Fact]
    public async Task A_list_chosen_from_a_part_of_the_certificates_says_that_it_is_cut()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var west = await InSiteAsync(Guid.Empty, (_, db) => db.Sites.Where(s => s.Code == "west").Select(s => s.Id).SingleAsync());
        var name = "cut-" + Guid.NewGuid().ToString("N")[..8];
        await InSiteAsync(west, async (_, db) =>
        {
            var source = await db.SourceInstances.Select(s => s.Id).FirstAsync();
            db.AddRange(Enumerable.Range(0, 5001).Select(i => new Certificate { Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), SubjectCommonName = $"{name}-{i:0000}", SubjectKeyAlgorithm = "RSA", SubjectKeyBits = 2048, NotAfter = Now.AddYears(50).AddHours(i), Origin = "observed", EvidenceState = "observed", SourceInstanceId = source, FirstKnownAt = Now, UpdatedAt = Now }));
            return await db.SaveChangesAsync();
        });
        try
        {
            var list = await ana.GetAsync("west", $"/api/v1/certificates?uses=RSA&search={name}-5000");
            Assert.Equal((1, true), (list.GetProperty("items").GetArrayLength(), list.GetProperty("cut").GetBoolean()));
            Assert.False((await ana.GetAsync("west", $"/api/v1/certificates?search={name}-5000")).GetProperty("cut").GetBoolean());
        }
        finally { await InSiteAsync(west, (_, db) => db.Certificates.Where(c => c.SubjectCommonName!.StartsWith(name)).ExecuteDeleteAsync()); }
    }
}
