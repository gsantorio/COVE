using System.Text.Json;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>What was quantum-safe and is not now: what counts as a fall back, what only looks like one, and who may read it. Each test has a site of its own.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class FellBackTests(CoveFixture fx)
{
    private const string Hybrid = "X25519MLKEM768";
    private static readonly DateTimeOffset Now = new(DateTimeOffset.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
    private static DateTimeOffset Ago(double days) => new(Now.AddDays(-days).Ticks / 10 * 10, TimeSpan.Zero);

    private sealed class Lab(CoveFixture fx)
    {
        public string Code { get; } = "fb-" + Guid.NewGuid().ToString("N")[..8];
        public Guid Site { get; private set; }
        public Guid Source { get; private set; }
        public Guid Other { get; private set; }
        public Guid Service { get; private set; }
        private Guid _system, _asset;

        public static async Task<Lab> CreateAsync(CoveFixture fx)
        {
            var lab = new Lab(fx);
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = lab.Code, Name = "Test site", CreatedAt = Ago(500) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            lab.Site = site.Id;
            await lab.RunAsync(async d =>
            {
                SourceInstance Feed(string code) => new() { Code = code, Name = code, AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = Ago(450) };
                var (source, other) = (Feed("feed"), Feed("other"));
                var system = new SystemRecordEntity { NativeKey = "s1", Name = "Orders", SourceInstanceId = source.Id, FirstKnownAt = Ago(450), UpdatedAt = Ago(450) };
                var service = lab.NewService("Orders web", source.Id, system.Id);
                var asset = new Asset { NativeKey = "srv", Name = "srv-secret-01", SystemId = system.Id, SourceInstanceId = source.Id, FirstKnownAt = Ago(450), UpdatedAt = Ago(450) };
                d.AddRange(source, other, system, service, asset);
                await d.SaveChangesAsync();
                (lab.Source, lab.Other, lab.Service, lab._system, lab._asset) = (source.Id, other.Id, service.Id, system.Id, asset.Id);
            });
            return lab;
        }

        public BusinessService NewService(string name, Guid? source = null, Guid? system = null) => new() { NativeKey = name, Name = name, SystemId = system ?? _system, SourceInstanceId = source ?? Source, FirstKnownAt = Ago(450), UpdatedAt = Ago(450) };

        public async Task<T> AskAsync<T>(Func<IServiceProvider, Task<T>> work)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(Site, "ana", "user");
            return await work(scope.ServiceProvider);
        }

        public Task RunAsync(Func<CoveDbContext, Task> work) => AskAsync(async sp => { await work(sp.GetRequiredService<CoveDbContext>()); return 0; });

        public async Task<FellBackDto> ReadAsync(bool detail = true, Guid? service = null, DateTimeOffset? asOf = null) =>
            (await AskAsync(sp => sp.GetRequiredService<FellBackQueries>().ReadAsync(service, new QueryWindow(null, null, asOf ?? Now.AddMinutes(5)), detail, default)))!;

        /// <summary>An address that clients connect to.</summary>
        public Endpoint Address(CoveDbContext db, string host, Guid? service = null, bool facing = true)
        {
            var address = new Endpoint { AssetId = _asset, Hostname = host, Port = 443, Transport = "tcp", FirstKnownAt = Ago(450) };
            var segment = new ServiceSegment { NativeKey = host, ServiceId = service ?? Service, ServiceNativeKey = "v", Name = host, InitiatorClientGroup = facing ? "clients" : null, TargetAssetId = _asset, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetHostname = host, TargetPort = 443, TargetTransport = "tcp", SourceInstanceId = Source, FirstKnownAt = Ago(450), UpdatedAt = Ago(450) };
            db.AddRange(address, segment);
            return address;
        }

        /// <summary>The tests of one address by one scan, oldest first: its row holds the newest, the history all, as the importer leaves them. No groups: the test failed.</summary>
        public void Tests(CoveDbContext db, Endpoint address, Guid source, params (double Ago, string[]? Offers)[] tests)
        {
            var key = $"tls/{address.Hostname}/443";
            SourceRecordRevision? last = null;
            foreach (var (days, offers) in tests)
            {
                var digest = Guid.NewGuid().ToString("N");
                var record = new ScanResultRecord { NativeKey = key, SourceRevision = digest, RevisionMethod = "digest", ObservedAt = Ago(days), ContentDigest = digest, RowLocator = "row", ScanId = "scan", PluginId = "tls", ResultKind = Kind(offers), OfferedGroups = offers ?? [], EvidenceState = "tested", Method = "scanner" };
                db.Add(last = new SourceRecordRevision { SourceInstanceId = source, RecordKind = RecordKinds.ScanResult, NativeKey = key, SourceRevision = digest, RevisionMethod = "digest", ContentDigest = digest, RowLocator = "row", Retained = "extract", ExtractJson = Canonical.Serialize(record), ObservedAt = Ago(days), IngestedAt = Ago(days).AddMinutes(1) });
            }
            var (newest, found) = tests[^1];
            db.Add(new ScanResult { NativeKey = key, RecordKind = RecordKinds.ScanResult, ScanId = "scan", PluginId = "tls", ResultKind = Kind(found), OfferedGroupsJson = JsonSerializer.Serialize(found ?? []), EvidenceState = "tested", EndpointId = address.Id, AssetId = _asset, ObservedAt = Ago(newest), CurrentRevisionId = last!.Id, SourceInstanceId = source, FirstKnownAt = Ago(tests[0].Ago), UpdatedAt = Ago(newest) });
        }

        private static string Kind(string[]? offers) => offers is null ? ScanResultKinds.Other : offers.Any(o => o.Contains("MLKEM", StringComparison.Ordinal) || o.Contains("sntrup", StringComparison.Ordinal)) ? ScanResultKinds.PqcOffered : ScanResultKinds.PqcNotOffered;

        public Flow Connect(CoveDbContext db, string computer, double ago, bool safe, string? program = "shop.exe", Guid? endpoint = null, Guid? service = null, string? release = null, string completion = HandshakeCompletion.EndpointConfirmed, DateTimeOffset? known = null, bool matched = true, string? address = null)
        {
            var at = Ago(ago);
            var ingested = known ?? at.AddMinutes(1);
            var key = Guid.NewGuid().ToString("N");
            var raw = new SourceRecordRevision { SourceInstanceId = Source, RecordKind = "flow", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = ingested };
            var flow = new Flow { SourceInstanceId = Source, Lineage = "test", RunId = "run", FlowKey = key, NativeKey = key, Computer = computer, MatchStatus = matched ? MatchStatus.Matched : MatchStatus.Unresolved, ServiceId = matched ? service ?? Service : null, EndpointId = endpoint, ClientRelease = release, Classification = safe ? CryptoClass.Hybrid : CryptoClass.Classical, RevisionCount = 1, FirstIngestedAt = ingested, MatchedAt = ingested, ObservedAt = at };
            db.AddRange(raw, flow, new FlowRevision
            {
                FlowId = flow.Id,
                SourceRevisionId = raw.Id,
                IngestedAt = ingested,
                ObservedAt = at,
                Classification = safe ? CryptoClass.Hybrid : CryptoClass.Classical,
                SelectedGroup = safe ? Hybrid : "x25519",
                Protocol = "TLS",
                Sni = "orders.example.test",
                DestinationPort = 443,
                SourceAddress = address,
                ProcessName = program,
                HandshakeCompletion = completion,
                PeerVerification = "unknown",
                ObservedRole = ObservedRole.Client,
                EvidenceState = EvidenceState.Observed,
                Method = ObservationMethod.Packet,
            });
            return flow;
        }

        /// <summary>A second revision of the same connection, and the row of the connection that copies it, as the importer leaves them.</summary>
        public void Correct(CoveDbContext db, Flow flow, DateTimeOffset known, bool safe)
        {
            var raw = new SourceRecordRevision { SourceInstanceId = Source, RecordKind = "flow", NativeKey = flow.NativeKey, SourceRevision = "2", RevisionMethod = "test", ContentDigest = flow.NativeKey + "2", RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = known };
            db.AddRange(raw, new FlowRevision { FlowId = flow.Id, SourceRevisionId = raw.Id, RevisionOrder = 1, IngestedAt = known, ObservedAt = flow.ObservedAt, Classification = safe ? CryptoClass.Hybrid : CryptoClass.Classical, Protocol = "TLS", Sni = "orders.example.test", DestinationPort = 443, ProcessName = "shop.exe", HandshakeCompletion = HandshakeCompletion.EndpointConfirmed, PeerVerification = "unknown", ObservedRole = ObservedRole.Client, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Packet });
            (flow.Classification, flow.RevisionCount) = (safe ? CryptoClass.Hybrid : CryptoClass.Classical, 2);
        }
    }

    [Fact]
    public async Task A_server_fell_back_when_an_earlier_test_was_better_than_the_newest_usable_one()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.RunAsync(async db =>
        {
            void Server(string host, params (double, string[]?)[] tests) => lab.Tests(db, lab.Address(db, host + ".example.test"), lab.Source, tests);
            Server("lost", (30, [Hybrid, "x25519"]), (20, [Hybrid, "x25519"]), (12, ["x25519"]), (5, ["x25519"]), (1, ["x25519"]));
            Server("weaker", (20, [Hybrid]), (2, ["sntrup761x25519-sha512@openssh.com"]));
            Server("never", (20, ["x25519"]), (2, ["x25519"]));
            Server("upgraded", (20, ["x25519"]), (2, [Hybrid]));
            Server("still", (20, [Hybrid]), (2, [Hybrid]));
            Server("draft", (20, ["X25519Kyber768Draft00"]), (2, ["x25519"]));
            // The scan ran and read nothing: that is no answer, so it is neither safe nor fallen back.
            Server("failed", (20, [Hybrid]), (2, null));
            Server("old", (60, [Hybrid]));
            Server("lost-then-failed", (30, [Hybrid]), (20, ["x25519"]), (2, null));
            // Before the year that is read.
            Server("long-ago", (400, [Hybrid]), (2, ["x25519"]));
            // Two scans of one moment that contradict each other say nothing.
            var torn = lab.Address(db, "torn.example.test");
            lab.Tests(db, torn, lab.Source, (20, [Hybrid]), (2, ["x25519"]));
            lab.Tests(db, torn, lab.Other, (2, [Hybrid]));
            // One scan finds it each time and the other never does: they disagree, and nothing shows a change.
            var disputed = lab.Address(db, "disputed.example.test");
            lab.Tests(db, disputed, lab.Source, (20, ["x25519"]), (2, ["x25519"]));
            lab.Tests(db, disputed, lab.Other, (10, [Hybrid]));
            await db.SaveChangesAsync();
        });

        var found = await lab.ReadAsync();
        Assert.Equal(["lost", "lost-then-failed", "weaker"], found.ServerList.Select(s => s.Hostname!.Split('.')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(3, found.Servers);
        var lost = found.ServerList.Single(s => s.Hostname == "lost.example.test");
        Assert.Equal(("notQuantumSafe", Ago(20), Ago(12), Ago(1)), (lost.Now, lost.LastQuantumSafeAt, lost.Since!.Value, lost.LastTestedAt));
        Assert.Equal([Hybrid], lost.Offered);
        Assert.Equal(["x25519"], lost.Offers);
        Assert.Equal("weaker", found.ServerList.Single(s => s.Hostname == "weaker.example.test").Now);
        // The failed scan does not move the day of the last test.
        Assert.Equal(Ago(20), found.ServerList.Single(s => s.Hostname == "lost-then-failed.example.test").LastTestedAt);

        Assert.Equal(["failed", "old", "torn"], found.NotTestedList.Select(s => s.Hostname!.Split('.')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(3, found.NotTested);
        Assert.All(found.NotTestedList, s => Assert.Equal(("notTested", null), (s.Now, s.Since)));

        // As of the day before the setting was lost, nothing had happened. What arrived later was not known then.
        var before = await lab.ReadAsync(asOf: Ago(13));
        Assert.DoesNotContain(before.ServerList, s => s.Hostname == "lost.example.test");
        var then = (await lab.ReadAsync(asOf: Ago(11))).ServerList.Single(s => s.Hostname == "lost.example.test");
        Assert.Equal((Ago(12), Ago(12)), (then.Since!.Value, then.LastTestedAt));
    }

    [Fact]
    public async Task A_client_fell_back_when_only_classical_connections_follow_its_last_quantum_safe_one()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.RunAsync(async db =>
        {
            var server = lab.Address(db, "orders.example.test").Id;
            void Client(string name, params (double Ago, bool Safe)[] seen) { foreach (var (ago, safe) in seen) lab.Connect(db, name, ago, safe, endpoint: server, release: safe ? "OpenJDK|27" : "OpenJDK|17.0.9"); }
            Client("pc-fell", (40, true), (25, true), (17, false), (3, false));
            // Classical before its upgrade is history, and does not make it mixed.
            Client("pc-again", (60, false), (40, true), (30, true), (10, false));
            Client("pc-mixed", (40, true), (30, false), (20, true), (10, false));
            Client("pc-tried", (40, false), (20, true), (19.9, true), (10, false));
            Client("pc-both", (40, true), (30, false), (20, true));
            Client("pc-upgraded", (40, false), (20, true));
            Client("pc-never", (40, false), (20, false));
            Client("pc-always", (40, true), (20, true));
            Client("pc-long-ago", (100, true), (10, false));
            // Two programs of one machine are two clients: neither changed.
            lab.Connect(db, "pc-two", 20, true, "new.exe", server);
            lab.Connect(db, "pc-two", 10, false, "old.exe", server);
            // A handshake that failed is no connection, and what belongs to no service is not placed yet.
            lab.Connect(db, "pc-failed", 20, true, endpoint: server);
            lab.Connect(db, "pc-failed", 10, false, endpoint: server, completion: HandshakeCompletion.Failed);
            lab.Connect(db, "pc-loose", 20, true, matched: false);
            lab.Connect(db, "pc-loose", 10, false, matched: false);
            // This log names one kind only.
            lab.Connect(db, "zeek:s1", 20, true, null, server, address: "198.51.100.9");
            lab.Connect(db, "sshd:srv", 10, false, null, server, address: "198.51.100.9");
            // A sensor knows its clients by address.
            lab.Connect(db, "zeek:s1", 20, true, null, server, address: "198.51.100.10");
            lab.Connect(db, "zeek:s1", 10, false, null, server, address: "198.51.100.10");
            await db.SaveChangesAsync();
        });

        var found = await lab.ReadAsync();
        Assert.Equal(["198.51.100.10", "pc-again", "pc-fell"], found.ClientList.Select(c => c.Client ?? c.Address).Order(StringComparer.Ordinal));
        Assert.Equal((3, 3), (found.Clients, found.Mixed));
        var fell = found.ClientList.Single(c => c.Client == "pc-fell");
        Assert.Equal(("Orders web", "orders.example.test", 443, "shop.exe"), (fell.ServiceName, fell.Hostname, fell.Port, fell.Program));
        Assert.Equal((Ago(40), Ago(25), 2, Ago(17), Ago(3), 2), (fell.FirstQuantumSafeAt, fell.LastQuantumSafeAt, fell.QuantumSafe, fell.ClassicalSince, fell.LastClassicalAt, fell.Classical));
        Assert.Equal((Hybrid, "x25519", "OpenJDK|27", "OpenJDK|17.0.9"), (fell.KeyExchangeBefore, fell.KeyExchangeNow, fell.ReleaseBefore, fell.ReleaseNow));
        Assert.Equal(1, found.ClientList.Single(c => c.Client == "pc-again").Classical);

        // "Before you make it a requirement" never says that a client on this list would keep the connection, also when an update changed its release.
        var required = Assert.Single((await lab.AskAsync(sp => sp.GetRequiredService<ReadQueries>().ClientsAsync(lab.Service, new QueryWindow(Ago(90), null, Now.AddMinutes(5)), true, default)))!.IfRequired, s => s.Port == 443).QuantumSafe;
        string Said(string name) => Assert.Single(required.Groups, g => g.Seen.Any(m => m.Name == name)).Verdict;
        Assert.All((string[])["pc-fell", "pc-again", "pc-mixed", "pc-tried", "pc-never"], name => Assert.Equal("notKnown", Said(name)));
        Assert.All((string[])["pc-both", "pc-upgraded", "pc-always"], name => Assert.Equal("keep", Said(name)));
        Assert.Contains(required.Groups, g => g.Reason.StartsWith("Used quantum-safe key exchange between ", StringComparison.Ordinal) && g.Reason.EndsWith(", not since.", StringComparison.Ordinal));

        // As of a day before, the client was fine; so was one whose old connections arrived later.
        Assert.DoesNotContain((await lab.ReadAsync(asOf: Ago(18))).ClientList, c => c.Client == "pc-fell");
        await lab.RunAsync(async db =>
        {
            lab.Connect(db, "pc-late", 20, true);
            lab.Connect(db, "pc-late", 10, false, known: Ago(1));
            await db.SaveChangesAsync();
        });
        Assert.DoesNotContain((await lab.ReadAsync(asOf: Ago(2))).ClientList, c => c.Client == "pc-late");

        // A connection corrected since then is judged by what it said at the cutoff.
        await lab.RunAsync(async db =>
        {
            lab.Connect(db, "pc-corrected", 20, true);
            var flow = lab.Connect(db, "pc-corrected", 10, false);
            lab.Correct(db, flow, Ago(1), safe: true);
            await db.SaveChangesAsync();
        });
        Assert.Contains((await lab.ReadAsync(asOf: Ago(2))).ClientList, c => c.Client == "pc-corrected");
        Assert.DoesNotContain((await lab.ReadAsync()).ClientList, c => c.Client == "pc-corrected");
        Assert.Contains((await lab.ReadAsync()).ClientList, c => c.Client == "pc-late");
    }

    [Fact]
    public async Task Names_need_the_right_to_details_and_a_service_sees_only_its_own()
    {
        var lab = await Lab.CreateAsync(fx);
        var second = Guid.Empty;
        await lab.RunAsync(async db =>
        {
            var other = lab.NewService("Billing web");
            db.Add(other);
            second = other.Id;
            var (front, back) = (lab.Address(db, "front.example.test"), lab.Address(db, "srv-secret-01.example.test", facing: false));
            var billing = lab.Address(db, "billing.example.test", second);
            lab.Tests(db, front, lab.Source, (20, [Hybrid]), (2, ["x25519"]));
            lab.Tests(db, billing, lab.Source, (20, [Hybrid]), (2, ["x25519"]));
            foreach (var (address, service) in new[] { (front, lab.Service), (back, lab.Service), (billing, second) })
            {
                lab.Connect(db, "pc-secret", 20, true, "secret.exe", address.Id, service);
                lab.Connect(db, "pc-secret", 10, false, "secret.exe", address.Id, service);
            }
            await db.SaveChangesAsync();
        });
        var all = await lab.ReadAsync();
        Assert.Equal((2, 3, false), (all.Servers, all.Clients, all.DetailHidden));
        Assert.Contains("srv-secret-01.example.test", all.ClientList.Select(c => c.Hostname));

        var hidden = await lab.ReadAsync(detail: false);
        Assert.Equal((2, 3, true), (hidden.Servers, hidden.Clients, hidden.DetailHidden));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(hidden), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("front.example.test", hidden.ClientList.Select(c => c.Hostname));

        var one = await lab.ReadAsync(service: second);
        Assert.Equal(("billing.example.test", "billing.example.test"), (Assert.Single(one.ServerList).Hostname, Assert.Single(one.ClientList).Hostname));
    }

    [Fact]
    public async Task The_route_keeps_to_rights_and_sites()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.RunAsync(async db =>
        {
            lab.Tests(db, lab.Address(db, "elsewhere-fell.example.test"), lab.Source, (20, [Hybrid]), (2, ["x25519"]));
            lab.Connect(db, "elsewhere-pc", 20, true);
            lab.Connect(db, "elsewhere-pc", 10, false);
            await db.SaveChangesAsync();
        });
        Assert.Equal((1, 1), ((await lab.ReadAsync()).Servers, (await lab.ReadAsync()).Clients));

        const string Path = "/api/v1/fell-back";
        var ana = await fx.SignInAsync("demo:ana.west");
        var raw = await (await ana.SendAsync(HttpMethod.Get, "west", Path)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("elsewhere", raw, StringComparison.Ordinal);
        Assert.False(JsonDocument.Parse(raw).RootElement.GetProperty("detailHidden").GetBoolean());
        Assert.True((await (await fx.SignInAsync("demo:exec.west")).GetAsync("west", Path)).GetProperty("detailHidden").GetBoolean());
        Assert.Equal(403, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", Path));
        Assert.Equal(403, await ana.StatusAsync("east", Path));
        // A service of another site is not there.
        Assert.Equal(404, await ana.StatusAsync("west", $"{Path}?serviceId={lab.Service}"));
        Assert.Equal(422, await ana.StatusAsync("west", $"{Path}?serviceId=none"));
    }

    [Fact]
    public async Task Thousands_of_clients_are_judged_up_to_a_limit_that_the_answer_names()
    {
        const int Clients = ReadQueries.MaxClients + 400, Old = 4_000;
        var lab = await Lab.CreateAsync(fx);
        // Seen on a wire, so an address is all that tells one client from another. The older half of them is quantum-safe.
        await lab.RunAsync(async db =>
        {
            for (var i = 0; i < Clients; i++) lab.Connect(db, "zeek:wire", 1 + (i * 0.0001), i >= Clients / 2, address: $"10.{10 + (i / 250)}.0.{i % 250}");
            await db.SaveChangesAsync();
        });
        await lab.RunAsync(async db =>
        {
            for (var i = 0; i < Old; i++) lab.Connect(db, "zeek:wire", 200, true, address: $"10.99.{i / 250}.{i % 250}");
            await db.SaveChangesAsync();
        });
        await using (var admin = new Npgsql.NpgsqlConnection(fx.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var analyze = new Npgsql.NpgsqlCommand("ANALYZE \"Flows\", \"FlowRevisions\"", admin);
            await analyze.ExecuteNonQueryAsync();
        }
        var (answer, plans) = await lab.AskAsync(async sp =>
        {
            using var log = new CommandLog(sp.GetRequiredService<CoveDbContext>());
            var clients = (await sp.GetRequiredService<ReadQueries>().ClientsAsync(lab.Service, new QueryWindow(Ago(30), null, Now), true, default))!;
            return (clients, await log.PlansAsync());
        });
        // The connections of all are counted. The clients seen last are judged, and the answer says how many are not.
        var server = Assert.Single(answer.Servers);
        Assert.Equal((Clients, Clients / 2, Clients / 2, 400), (server.Connections, server.NotQuantumSafe, server.Machines, answer.ClientsNotJudged));
        var required = Assert.Single(answer.IfRequired).QuantumSafe;
        Assert.Equal((ReadQueries.MaxClients - (Clients / 2), 0, Clients / 2, 0), (required.Keep, required.Lose, required.NotKnown, required.Unnamed));
        // No command opens a connection from before the window.
        Assert.All(plans, p => Assert.InRange(p.Read.GetValueOrDefault("FlowRevisions"), 0, Clients));
        Assert.All(plans, p => Assert.InRange(p.Returned, 0, ReadQueries.MaxClients + 1));
    }

    [Fact]
    public async Task The_connections_are_read_once_however_many_pairs_there_are()
    {
        const int Pairs = 60, Old = 3000, Steady = 500;
        var lab = await Lab.CreateAsync(fx);
        await lab.RunAsync(async db =>
        {
            for (var i = 0; i < Pairs; i++)
            {
                lab.Connect(db, $"pc-{i:00}", 20, true);
                lab.Connect(db, $"pc-{i:00}", 10, false);
            }
            for (var i = 0; i < Steady; i++) lab.Connect(db, $"steady-{i % 20:00}", 15, true);
            for (var i = 0; i < Old; i++) lab.Connect(db, $"pc-{i % Pairs:00}", 120 + (i * 0.01), true);
            await db.SaveChangesAsync();
        });
        await using (var admin = new Npgsql.NpgsqlConnection(fx.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var analyze = new Npgsql.NpgsqlCommand("ANALYZE \"Flows\", \"FlowRevisions\"", admin);
            await analyze.ExecuteNonQueryAsync();
        }
        var found = await lab.ReadAsync();
        Assert.Equal((Pairs, FellBackQueries.Limit), (found.Clients, found.ClientList.Count));

        var read = await lab.AskAsync(async sp =>
        {
            var db = sp.GetRequiredService<CoveDbContext>();
            await using var command = sp.GetRequiredService<FellBackQueries>().Pairs(null, Ago(90), Now, Now).CreateDbCommand();
            command.CommandText = "EXPLAIN (ANALYZE, FORMAT JSON) " + command.CommandText;
            await db.Database.OpenConnectionAsync();
            using var plan = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
            var rows = new Dictionary<string, double>();
            void Walk(JsonElement node)
            {
                if (node.TryGetProperty("Relation Name", out var table))
                {
                    double Of(string name) => node.TryGetProperty(name, out var n) ? n.GetDouble() : 0;
                    rows[table.GetString()!] = rows.GetValueOrDefault(table.GetString()!) + ((Of("Actual Rows") + Of("Rows Removed by Filter") + Of("Rows Removed by Index Recheck")) * Of("Actual Loops"));
                }
                if (node.TryGetProperty("Plans", out var plans)) foreach (var child in plans.EnumerateArray()) Walk(child);
            }
            Walk(plan.RootElement[0].GetProperty("Plan"));
            return rows;
        });
        // Two connections of each pair are in the window. The window is gone through twice, once to find the pairs and once to read them,
        // whatever their number. What is older is not touched, and what a machine with one kind only said is not opened.
        Assert.InRange(read["FlowRevisions"], 2 * Pairs, 3 * Pairs);
        Assert.InRange(read["Flows"], 2 * Pairs, (2 * ((2 * Pairs) + Steady)) + Pairs);
    }
}
