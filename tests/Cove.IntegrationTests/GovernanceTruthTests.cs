using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>What governance records, checked in a site of its own so that every date and count is known.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class GovernanceTruthTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    /// <summary>To the microsecond, which is what the database keeps.</summary>
    private static DateTimeOffset Ago(double days) => new(Now.AddDays(-days).Ticks / 10 * 10, TimeSpan.Zero);

    private sealed class Lab(CoveFixture fx)
    {
        public Guid Site { get; init; }
        public Guid Source { get; init; }
        public Guid Service { get; init; }
        public Guid System { get; init; }

        public static async Task<Lab> CreateAsync(CoveFixture fx)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Ago(60) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            var ids = await new Lab(fx) { Site = site.Id }.RunAsync("setup", async (_, d) =>
            {
                var source = NewSource("feed", Ago(50));
                var system = new SystemRecordEntity { NativeKey = "s1", Name = "Orders", SourceInstanceId = source.Id, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
                var service = new BusinessService { NativeKey = "v1", Name = "Orders web", SystemId = system.Id, SourceInstanceId = source.Id, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
                d.AddRange(source, system, service);
                await d.SaveChangesAsync();
                return (source.Id, service.Id, system.Id);
            });
            return new Lab(fx) { Site = site.Id, Source = ids.Item1, Service = ids.Item2, System = ids.Item3 };
        }

        public static SourceInstance NewSource(string code, DateTimeOffset at) => new() { Code = code, Name = code, AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = at };

        public async Task<T> RunAsync<T>(string actor, Func<IServiceProvider, CoveDbContext, Task<T>> work)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(Site, actor, "user");
            return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
        }

        public Task RunAsync(string actor, Func<IServiceProvider, CoveDbContext, Task> work) => RunAsync(actor, async (sp, db) => { await work(sp, db); return 0; });

        /// <summary>One connection as a sensor reported it at <paramref name="at"/>, known and matched a minute later.</summary>
        public Flow Flow(CoveDbContext db, DateTimeOffset at, string classification, string? sni = "orders.example.test", bool matched = true, string? protocol = "TLS", string role = ObservedRole.Client, string? process = "shop.exe", string? certificate = null)
        {
            var known = at.AddMinutes(1);
            var key = Guid.NewGuid().ToString("N");
            var raw = new SourceRecordRevision { SourceInstanceId = Source, RecordKind = "flow", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = known };
            var flow = new Flow { SourceInstanceId = Source, Lineage = "test", RunId = "run", FlowKey = key, NativeKey = key, Computer = "pc-01", MatchStatus = matched ? MatchStatus.Matched : MatchStatus.Unresolved, ServiceId = matched ? Service : null, FirstIngestedAt = known, MatchedAt = known, ObservedAt = at };
            var revision = new FlowRevision
            {
                FlowId = flow.Id,
                SourceRevisionId = raw.Id,
                IngestedAt = known,
                ObservedAt = at,
                Classification = classification,
                Protocol = protocol,
                Sni = sni,
                DestinationPort = 443,
                DestinationAddress = "203.0.113.10",
                ProcessName = process,
                CertificateSha256 = certificate,
                HandshakeCompletion = HandshakeCompletion.EndpointConfirmed,
                PeerVerification = "unknown",
                ObservedRole = role,
                EvidenceState = EvidenceState.Observed,
                Method = ObservationMethod.Packet
            };
            db.AddRange(raw, flow, revision);
            return flow;
        }
    }

    private const string Rules = """{"schema":"cove.policy-rules/1","rules":[{"key":"kx","title":"Key exchange","purpose":"keyEstablishment","acceptedAlgorithms":["X25519MLKEM768"],"deadline":"2026-01-31"}]}""";

    [Fact]
    public async Task A_snapshot_of_the_past_records_that_moment_or_is_refused()
    {
        var lab = await Lab.CreateAsync(fx);
        var (flowId, first, second, kept, lapsed, later) = await lab.RunAsync("setup", async (_, db) =>
        {
            var flow = lab.Flow(db, Ago(20), CryptoClass.Hybrid);
            db.Add(Lab.NewSource("added-later", Ago(5)));
            var profile = new PolicyProfile { Key = "p", Name = "Policy", CreatedBy = "x", CreatedAt = Ago(40) };
            PolicyVersion V(int n, string status, DateTimeOffset? active, DateTimeOffset? retired) => new() { ProfileId = profile.Id, Number = n, Status = status, RulesJson = Rules, RegistryVersion = "1", CreatedBy = "x", CreatedAt = Ago(40), ActivatedAt = active, RetiredAt = retired };
            var (v1, v2, never) = (V(1, "retired", Ago(30), Ago(8)), V(2, "active", Ago(8), null), V(3, "retired", null, Ago(35)));
            ScopeExclusion E(string status, DateTimeOffset decided, DateTimeOffset ends) => new() { SystemId = lab.System, Reason = "r", Status = status, RequestedBy = "x", RequestedAt = Ago(40), DecidedBy = "y", DecidedAt = decided, ApprovalReference = status, ExpiresAt = ends };
            var (a, b, c) = (E("expired", Ago(30), Ago(6)), E("revoked", Ago(30), Ago(7)), E("approved", Ago(3), Now.AddDays(30)));
            db.AddRange(profile, v1, v2, never, a, b, c);
            await db.SaveChangesAsync();
            return (flow.Id, v1.Id, v2.Id, a.ExpiresAt, "revoked", "approved");
        });

        Task<JsonElement> MetadataAsync(DateTimeOffset? asOf) => lab.RunAsync("ana", async (sp, _) =>
            JsonDocument.Parse((await sp.GetRequiredService<SnapshotService>().CreateAsync("Then", Ago(21), Ago(19), asOf, default)).MetadataJson!).RootElement);
        string[] Refs(JsonElement m) => [.. m.GetProperty("exclusions").EnumerateArray().Select(e => e.GetProperty("approvalReference").GetString()!).Order(StringComparer.Ordinal)];

        var then = await MetadataAsync(Ago(10));
        Assert.Equal(first, Assert.Single(then.GetProperty("activePolicies").EnumerateArray()).GetProperty("versionId").GetGuid());
        var source = Assert.Single(then.GetProperty("sources").EnumerateArray());
        Assert.Equal("feed", source.GetProperty("code").GetString());
        Assert.False(source.TryGetProperty("verification", out _)); // it has no date, so it is not stated for a past moment
        Assert.Equal(["expired", lapsed], Refs(then));
        var excluded = then.GetProperty("exclusions").EnumerateArray().ToDictionary(e => e.GetProperty("approvalReference").GetString()!);
        Assert.Equal(kept, excluded["expired"].GetProperty("expiresAt").GetDateTimeOffset());
        Assert.False(excluded[lapsed].TryGetProperty("expiresAt", out _)); // revoking it later overwrote the end that was planned then

        var today = await MetadataAsync(null);
        Assert.Equal(second, Assert.Single(today.GetProperty("activePolicies").EnumerateArray()).GetProperty("versionId").GetGuid());
        Assert.Equal(2, today.GetProperty("sources").GetArrayLength());
        Assert.Equal([later], Refs(today));

        // The match changed since: what it was then is not kept, so the earlier moment is refused and never filled with today's match.
        await lab.RunAsync("setup", (_, db) => db.Flows.Where(f => f.Id == flowId).ExecuteUpdateAsync(u => u.SetProperty(f => f.MatchedAt, Ago(2))));
        var refused = await Assert.ThrowsAsync<WorkflowException>(() => MetadataAsync(Ago(10)));
        Assert.Equal(("cutoff_not_reproducible", 409), (refused.Code, refused.Status));
        await MetadataAsync(Ago(1));

        // So did the computer's group: its newest record came in after the cutoff.
        await lab.RunAsync("setup", async (_, db) =>
        {
            var record = new SourceRecordRevision { SourceInstanceId = lab.Source, RecordKind = "asset", NativeKey = "pc", SourceRevision = "2", RevisionMethod = "test", ContentDigest = "x", RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = Ago(0.5) };
            var pc = new Asset { NativeKey = "pc", Name = "pc-01", ClientGroup = "new-group", SourceInstanceId = lab.Source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40), CurrentRevisionId = record.Id };
            db.AddRange(record, pc);
            (await db.Flows.SingleAsync(f => f.Id == flowId)).ClientAssetId = pc.Id;
            await db.SaveChangesAsync();
        });
        Assert.Equal("cutoff_not_reproducible", (await Assert.ThrowsAsync<WorkflowException>(() => MetadataAsync(Ago(1)))).Code);
    }

    [Fact]
    public async Task A_snapshot_waits_for_an_import_that_is_being_published_and_holds_its_rows()
    {
        var lab = await Lab.CreateAsync(fx);
        Task<Snapshot> creating = null!;
        await lab.RunAsync("import", async (_, db) => await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.LockInventoryAsync(lab.Site, TimeSpan.FromSeconds(5), "busy", default);
            db.Add(lab.Flow(db, Ago(20), CryptoClass.Hybrid));
            await db.SaveChangesAsync();
            creating = lab.RunAsync("ana", (sp, _) => sp.GetRequiredService<SnapshotService>().CreateAsync("Now", Ago(21), Ago(19), null, default));
            await Task.Delay(700);
            Assert.False(creating.IsCompleted);
            await tx.CommitAsync();
        }));
        var snapshot = await creating;
        Assert.Equal(1, await lab.RunAsync("ana", (_, db) => db.SnapshotFlows.CountAsync(f => f.SnapshotId == snapshot.Id)));
    }

    [Fact]
    public async Task The_application_can_add_to_the_audit_trail_and_can_neither_change_nor_remove_an_entry()
    {
        var lab = await Lab.CreateAsync(fx);
        await using var sql = new NpgsqlConnection(fx.AppConnectionString);
        await sql.OpenAsync();
        async Task<int> ExecAsync(string text)
        {
            await using var cmd = new NpgsqlCommand(text, sql);
            cmd.Parameters.AddWithValue("site", lab.Site);
            return await cmd.ExecuteNonQueryAsync();
        }
        const string Add = """INSERT INTO "AuditEvents" ("Id", "SiteId", "Actor", "ActorKind", "Action", "ResourceKind", "At") VALUES (gen_random_uuid(), @site, 'x', 'user', 'test.kept', 'test', '2020-01-01T00:00:00Z')""";
        // Not even an entry for a site that is not in scope.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(Add))).SqlState);
        await ExecAsync("SELECT set_config('cove.site_id', @site::text, false)");
        Assert.Equal(1, await ExecAsync(Add));
        foreach (var attempt in new[] { "UPDATE \"AuditEvents\" SET \"Actor\" = 'nobody' WHERE \"SiteId\" = @site", "DELETE FROM \"AuditEvents\" WHERE \"SiteId\" = @site", "TRUNCATE TABLE \"AuditEvents\"" })
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(attempt))).SqlState);

        // The retention function is the one way out: not for recent entries, only in the site in scope, and never without a record.
        const string Purge = "SELECT \"PurgeAuditEvents\"({0}, 500, 'retention')";
        foreach (var tooShort in new object[] { 364, 30, 0, -400, "NULL" })
            Assert.Contains("at least 365 days", (await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Purge, tooShort)))).Message, StringComparison.Ordinal);
        Task<List<string>> ActionsAsync() => lab.RunAsync("ana", (_, db) => db.AuditEvents.AsNoTracking().Where(e => e.SiteId == lab.Site).Select(e => e.Action).ToListAsync());
        await ExecAsync("SELECT set_config('cove.site_id', '', false)");
        await ExecAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Purge, 400)); // no site bound: nothing is due
        Assert.Equal(["test.kept"], await ActionsAsync());
        await ExecAsync("SELECT set_config('cove.site_id', @site::text, false); " + string.Format(System.Globalization.CultureInfo.InvariantCulture, Purge, 400));
        Assert.Equal(["retention.purged"], await ActionsAsync());
        // The record of a deletion is never deleted, however old it is.
        await using (var admin = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var age = new NpgsqlCommand("UPDATE \"AuditEvents\" SET \"At\" = '2020-01-01T00:00:00Z' WHERE \"SiteId\" = @site", admin) { Parameters = { new("site", lab.Site) } };
            Assert.Equal(1, await age.ExecuteNonQueryAsync());
        }
        await ExecAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Purge, 400));
        Assert.Equal(["retention.purged"], await ActionsAsync());
    }

    [Fact]
    public async Task Retiring_the_active_policy_takes_a_reason_and_a_second_person()
    {
        var lab = await Lab.CreateAsync(fx);
        var (draft, other) = await lab.RunAsync("author", async (sp, _) =>
        {
            var work = sp.GetRequiredService<WorkflowService>();
            var one = (await work.SaveDraftAsync("p", "Policy", null, null, null, true, Rules, null, default)).Version.Id;
            return (one, (await work.SaveDraftAsync("q", "Unused", null, null, null, true, Rules, null, default)).Version.Id);
        });
        Task<PolicyVersion> DoAsync(string actor, Guid id, string action, string? reason = null, bool mayApprove = true) =>
            lab.RunAsync(actor, async (sp, db) => await sp.GetRequiredService<WorkflowService>().DecidePolicyAsync(id, action,
                WorkflowService.Version((await db.PolicyVersions.AsNoTracking().SingleAsync(v => v.Id == id)).RowVersion), null, reason, mayApprove, default));
        async Task<string> RefusedAsync(string actor, string action, string? reason = null, bool mayApprove = true) => (await Assert.ThrowsAsync<WorkflowException>(() => DoAsync(actor, draft, action, reason, mayApprove))).Code;

        await DoAsync("riley", draft, "approve");
        await DoAsync("riley", draft, "activate");
        Assert.Equal("reason_required", await RefusedAsync("author", "retire", " ", false));
        var asked = await DoAsync("author", draft, "retire", "Replaced by the group standard.", false);
        Assert.Equal(("active", "author", "Replaced by the group standard."), (asked.Status, asked.RetireRequestedBy, asked.RetireReason));
        Assert.Equal("approval_required", await RefusedAsync("someone", "retire", "me too", false));
        Assert.Equal("self_approval", await RefusedAsync("AUTHOR", "retire"));
        // Turning the request down leaves the policy in force and clears the request, so confirming needs a new one.
        Assert.Equal(("active", null), ((await DoAsync("riley", draft, "keep")).Status, (await lab.RunAsync("x", (_, db) => db.PolicyVersions.AsNoTracking().SingleAsync(v => v.Id == draft))).RetireRequestedBy));
        await DoAsync("riley", draft, "retire", "Replaced by the group standard.");
        Assert.Equal("self_approval", await RefusedAsync("riley", "retire"));
        Assert.Equal(("retired", "riley"), ((await DoAsync("kim", draft, "retire")).Status, (await lab.RunAsync("x", (_, db) => db.PolicyVersions.AsNoTracking().SingleAsync(v => v.Id == draft))).RetireRequestedBy));
        // A draft never decided anything, so one person may put it aside.
        Assert.Equal("retired", (await DoAsync("riley", other, "retire")).Status);

        var trail = await lab.RunAsync("ana", async (sp, _) => (await sp.GetRequiredService<GovernanceQueries>().AuditAsync(null, null, null, "decisions", null, 50, (_, _) => "", default)).Items);
        Assert.Equal(["policy.retire", "policy.retireRequested", "policy.kept", "policy.retireRequested", "policy.activate", "policy.approve", "policy.drafted"], trail.Where(e => e.ResourceId == draft.ToString()).Select(e => e.Action));
        Assert.All(trail.Where(e => e.ResourceId == draft.ToString()), e => Assert.Equal("Policy, version 1", e.ResourceName));
    }

    [Fact]
    public async Task An_evaluation_says_when_a_deadline_passed_with_nothing_proven()
    {
        var lab = await Lab.CreateAsync(fx);
        var (id, assessment) = await lab.RunAsync("author", async (sp, db) =>
        {
            db.Add(new ServiceSegment { NativeKey = "g", ServiceId = lab.Service, ServiceNativeKey = "v1", Name = "Clients", InitiatorClientGroup = "clients", TargetAssetNativeKey = "srv", TargetHostname = "orders.example.test", TargetPort = 443, TargetTransport = "tcp", SourceInstanceId = lab.Source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) });
            await db.SaveChangesAsync();
            var version = (await sp.GetRequiredService<WorkflowService>().SaveDraftAsync("p", "Policy", null, null, null, true, Rules, null, default)).Version;
            await db.PolicyVersions.Where(v => v.Id == version.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, "active"));
            db.ChangeTracker.Clear();
            return (version.Id, Assert.Single(await sp.GetRequiredService<PolicyEvaluator>().EvaluateAsync(new EvaluationRequest(version.Id, Ago(2), Now), default)));
        });
        Assert.Equal(AssessmentResult.InsufficientEvidence, assessment.Result);
        var shown = await lab.RunAsync("ana", (sp, db) => sp.GetRequiredService<WorkQueries>().AssessmentsAsync(db.Assessments.AsNoTracking().Where(a => a.PolicyVersionId == id), default));
        Assert.True(Assert.Single(shown).DeadlineNotProven);
        Assert.StartsWith("Deadline passed, not proven", shown[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Snapshots_and_exclusions_are_named_in_the_audit_trail()
    {
        var lab = await Lab.CreateAsync(fx);
        var number = await lab.RunAsync("ana", async (sp, _) =>
        {
            var snapshot = await sp.GetRequiredService<SnapshotService>().CreateAsync("Before the change", Ago(2), Now, null, default);
            await sp.GetRequiredService<WorkflowService>().RequestExclusionAsync(new ExclusionRequest(lab.System, "Test", null, Now.AddDays(30)), default);
            return snapshot.PublicId;
        });
        var trail = await lab.RunAsync("ana", async (sp, _) => (await sp.GetRequiredService<GovernanceQueries>().AuditAsync(null, null, null, null, null, 50, (_, _) => "", default)).Items.ToDictionary(e => e.Action, e => e.ResourceName));
        Assert.Equal((number + " Before the change", "Orders"), (trail["snapshot.created"], trail["scopeExclusion.requested"]));
    }

    [Fact]
    public async Task One_share_of_quantum_safe_connections_wherever_it_is_shown()
    {
        var lab = await Lab.CreateAsync(fx);
        var window = new QueryWindow(Ago(2), Now, Now);
        var (readiness, traffic, evidence) = await lab.RunAsync("ana", async (sp, db) =>
        {
            for (var i = 0; i < 8; i++) lab.Flow(db, Ago(1), CryptoClass.Hybrid);
            for (var i = 0; i < 3; i++) lab.Flow(db, Ago(1), CryptoClass.Classical);
            lab.Flow(db, Ago(1), CryptoClass.Unknown); // encrypted, key exchange not read
            lab.Flow(db, Ago(1), CryptoClass.Classical, role: ObservedRole.Server); // came in: the other end of somebody else's connection
            lab.Flow(db, Ago(1), CryptoClass.Unknown, protocol: "HTTP");
            lab.Flow(db, Ago(1), CryptoClass.Classical, sni: "elsewhere.example.test", matched: false);
            await db.SaveChangesAsync();
            var read = sp.GetRequiredService<ReadQueries>();
            return (await read.ReadinessAsync(window, default), await read.TrafficGroupsAsync(window, default), await read.SystemEvidenceAsync(window, default));
        });
        var own = traffic.Own;
        Assert.Equal((8, 12), (own.QuantumSafe, own.QuantumSafe + own.NotQuantumSafe + own.Unreadable));
        Assert.Equal((8, 12), (readiness.ObservedPqKeySelection.PqRate.Numerator, readiness.ObservedPqKeySelection.PqRate.Denominator));
        Assert.Equal(own, Assert.Single(evidence).Traffic);
        Assert.Equal(1, own.NotEncrypted);
        // The list of destinations counts the unread connection as the headline does.
        Assert.Equal(1, traffic.Destinations.Sum(d => d.Unreadable));
    }

    [Fact]
    public async Task Every_system_has_its_own_traffic_and_certificates_however_many_there_are()
    {
        var lab = await Lab.CreateAsync(fx);
        var items = await lab.RunAsync("ana", async (sp, db) =>
        {
            // Sixty busier destinations: the folded list of Traffic stops at fifty, so Orders is not in it.
            for (var i = 0; i < 60; i++) for (var n = 0; n < 3; n++) lab.Flow(db, Ago(1), CryptoClass.Classical, sni: $"busy-{i}.example.test", matched: false);
            var (old, current) = (new string('a', 64), new string('b', 64));
            Certificate C(string sha, string name) => new() { Sha256 = sha, SubjectCommonName = name, Origin = "test", EvidenceState = "observed", SourceInstanceId = lab.Source, FirstKnownAt = Ago(9), UpdatedAt = Ago(9), NotAfter = Now.AddDays(10.5) };
            lab.Flow(db, Ago(1.5), CryptoClass.Unknown, protocol: "HTTP", certificate: old);
            lab.Flow(db, Ago(1), CryptoClass.Unknown, protocol: "HTTP", certificate: current);
            var server = new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System, SourceInstanceId = lab.Source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            db.AddRange(C(old, "old"), C(current, "current"), server, new Endpoint { AssetId = server.Id, Hostname = "Orders.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Ago(40) });
            await db.SaveChangesAsync();
            var window = new QueryWindow(Ago(2), Now, Now);
            Assert.DoesNotContain((await sp.GetRequiredService<ReadQueries>().TrafficGroupsAsync(window, default)).Destinations, d => d.SystemName == "Orders");
            return await sp.GetRequiredService<ReadQueries>().SystemEvidenceAsync(window, default);
        });
        var orders = Assert.Single(items);
        Assert.Equal(("Orders", 2), (orders.Name, orders.Traffic.NotEncrypted));
        var certificate = Assert.Single(orders.Certificates);
        Assert.Equal(("current", 443, 10), (certificate.SubjectCommonName, certificate.Port, certificate.DaysToExpiry));
    }

    [Fact]
    public async Task Changes_lists_what_is_new_worse_or_quiet_between_two_times()
    {
        var lab = await Lab.CreateAsync(fx);
        var (since, until) = (Ago(1), Now);
        Task<ChangesDto> ChangesAsync(DateTimeOffset from, bool detail = true) => lab.RunAsync("ana", (sp, _) => sp.GetRequiredService<ChangeQueries>().ChangesAsync(from, until, until, detail, true, default));
        Dictionary<string, ChangeGroupDto> By(ChangesDto c) => c.Groups.ToDictionary(g => g.Kind);

        await lab.RunAsync("setup", async (_, db) =>
        {
            var server = new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System, SourceInstanceId = lab.Source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            var address = new Endpoint { AssetId = server.Id, Hostname = "orders.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Ago(40) };
            var segment = new ServiceSegment { NativeKey = "g", ServiceId = lab.Service, ServiceNativeKey = "v1", Name = "Clients", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetHostname = "orders.example.test", TargetPort = 443, TargetTransport = "tcp", SourceInstanceId = lab.Source, FirstKnownAt = Ago(40), UpdatedAt = Ago(40) };
            db.AddRange(server, address, segment, Scan(address, Ago(3), ScanResultKinds.PqcOffered));
            lab.Flow(db, Ago(3), CryptoClass.Hybrid);
            lab.Flow(db, Ago(3), CryptoClass.Classical, sni: "known.example.test", matched: false);
            lab.Flow(db, Ago(0.5), CryptoClass.Classical, sni: "known.example.test", matched: false);
            await db.SaveChangesAsync();
        });
        ScanResult Scan(Endpoint e, DateTimeOffset at, string kind) => new() { NativeKey = Guid.NewGuid().ToString("N"), RecordKind = RecordKinds.ScanResult, ScanId = at.ToString("O"), PluginId = "1", ResultKind = kind, EvidenceState = "offered", EndpointId = e.Id, AssetId = e.AssetId, ObservedAt = at, SourceInstanceId = lab.Source, FirstKnownAt = at, UpdatedAt = at };
        Assert.All((await ChangesAsync(since)).Groups, g => Assert.Equal(0, g.Total));

        await lab.RunAsync("setup", async (_, db) =>
        {
            var address = await db.Endpoints.SingleAsync();
            db.Add(Scan(address, Ago(0.5), ScanResultKinds.PqcNotOffered));
            for (var i = 0; i < 25; i++) db.Add(new SystemRecordEntity { NativeKey = "new" + i, Name = "New system " + i, SourceInstanceId = lab.Source, FirstKnownAt = Ago(0.4), UpdatedAt = Ago(0.4) });
            db.Add(new Endpoint { AssetId = address.AssetId, Hostname = "orders.example.test", Port = 8443, Transport = "tcp", FirstKnownAt = Ago(0.4) });
            db.Add(new Certificate { Sha256 = new string('c', 64), SubjectCommonName = "orders.example.test", Origin = "test", EvidenceState = "observed", SourceInstanceId = lab.Source, FirstKnownAt = Ago(0.4), UpdatedAt = Ago(0.4) });
            lab.Flow(db, Ago(0.3), CryptoClass.Classical, sni: "new-place.example.test", matched: false, process: "unknown-tool.exe");
            var feed = await db.SourceInstances.SingleAsync();
            feed.FreshnessLimitMinutes = 60;
            db.Add(new ImportRun { SourceInstanceId = feed.Id, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = feed.AdapterKind, AdapterVersion = "1.0.0", RequestedBy = "test", CreatedAt = Ago(0.6), FinishedAt = Ago(0.6) });
            db.Add(new Diver { Code = "d", Name = "Front desk", Kind = "cipherazzi-windows", Target = "pc-01", Status = DiverStatus.Connected, SourceInstanceId = feed.Id, RequestedBy = "x", RequestedAt = Ago(5), EnrolledAt = Ago(5), LastSeenAt = Ago(0.6) });
            await db.SaveChangesAsync();
        });
        var changes = By(await ChangesAsync(since));
        Assert.Equal((25, 20), (changes["systems"].Total, changes["systems"].Items.Count));
        Assert.Equal("orders.example.test:8443", Assert.Single(changes["serverAddresses"].Items).Name);
        Assert.Equal("orders.example.test:443", Assert.Single(changes["worseServers"].Items).Name);
        Assert.Equal("new-place.example.test", Assert.Single(changes["outsideDestinations"].Items).Name);
        Assert.Equal("unknown-tool.exe", Assert.Single(changes["programs"].Items).Name);
        Assert.Equal("orders.example.test", Assert.Single(changes["certificates"].Items).Name);
        Assert.Equal("feed", Assert.Single(changes["quietConnections"].Items).Name);
        Assert.Equal("Front desk", Assert.Single(changes["quietDivers"].Items).Name);
        // All of it had happened by then, so a later start has nothing to say; a feed that has been quiet since before is not news.
        Assert.All((await ChangesAsync(Ago(0.1))).Groups, g => Assert.Equal(0, g.Total));
        // What a role may not see is named as not shown and is not looked up.
        var summary = await ChangesAsync(since, detail: false);
        Assert.Equal(["outsideDestinations", "programs", "certificates"], summary.NotShown);
        Assert.DoesNotContain(summary.Groups, g => g.Kind == "certificates");
    }

    [Fact]
    public async Task The_routes_keep_to_the_readers_rights_and_say_when_they_stop_short()
    {
        const string W = CoveFixture.Window;
        var (ana, exec, audit) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:exec.west"), await fx.SignInAsync("demo:audit.west"));
        Assert.Equal(200, await ana.StatusAsync("west", "/api/v1/changes?" + W));
        Assert.Contains("programs", (await exec.GetAsync("west", "/api/v1/changes?" + W)).GetProperty("notShown").EnumerateArray().Select(k => k.GetString()));
        var changes = await ana.GetAsync("west", "/api/v1/changes?" + W);
        // An analyst does not read connections, so the two groups about them are named as not shown.
        Assert.Equal(("2026-12-01T00:00:00+00:00", 6), (changes.GetProperty("since").GetString(), changes.GetProperty("groups").GetArrayLength()));
        Assert.Equal(["quietConnections", "quietDivers"], changes.GetProperty("notShown").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal(8, (await (await fx.SignInAsync("demo:all")).GetAsync("west", "/api/v1/changes?" + W)).GetProperty("groups").GetArrayLength());
        Assert.Equal(422, await ana.StatusAsync("west", "/api/v1/changes?since=2026-12-03T00:00:00Z&" + W));
        Assert.Equal(403, await exec.StatusAsync("west", "/api/v1/systems/evidence?" + W));
        Assert.Contains((await ana.GetAsync("west", "/api/v1/systems/evidence?" + W)).GetProperty("items").EnumerateArray(), s => s.GetProperty("name").GetString() == "Payroll");
        Assert.False((await ana.GetAsync("west", "/api/v1/certificates")).GetProperty("cut").GetBoolean());

        // The auditor takes the plan away to check it, and still cannot take reports or the traffic list.
        Assert.Equal(200, await audit.StatusAsync("west", "/api/v1/plan/export"));
        Assert.Equal(403, await exec.StatusAsync("west", "/api/v1/plan/export"));
        Assert.Equal(403, await audit.StatusAsync("west", "/api/v1/observations/export?" + W));

        // A steward may ask for a retirement and may not confirm or approve anything.
        var steward = await fx.SignInAsync("demo:steward.west");
        var absent = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await steward.SendAsync(HttpMethod.Post, "west", $"/api/v1/policies/{absent}/retire", JsonContent.Create(new { reason = "x" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await steward.SendAsync(HttpMethod.Post, "west", $"/api/v1/policies/{absent}/approve", JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", $"/api/v1/policies/{absent}/retire", JsonContent.Create(new { reason = "x" }))).StatusCode);
    }

    [Fact]
    public async Task One_box_searches_traffic_and_the_download_holds_the_same_rows()
    {
        const string W = CoveFixture.Window;
        var ana = await fx.SignInAsync("demo:ana.west");
        var all = (await ana.GetAsync("west", "/api/v1/observations?limit=200&" + W));
        var rows = all.GetProperty("items").EnumerateArray().ToList();
        string?[] Texts(JsonElement o) => [o.GetProperty("client").GetProperty("name").GetString(), o.GetProperty("client").GetProperty("computer").GetString(), o.GetProperty("client").GetProperty("process").GetString(), o.GetProperty("client").GetProperty("address").GetString(), o.GetProperty("server").GetProperty("name").GetString(), o.GetProperty("server").GetProperty("address").GetString()];
        foreach (var text in new[] { "JAVA", "ws-01", "10.", "payroll", "%", "nothing-has-this" })
        {
            var expected = rows.Where(o => Texts(o).Any(t => t?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)).Select(o => o.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToList();
            var query = $"contains={Uri.EscapeDataString(text)}&{W}";
            var found = await ana.GetAsync("west", "/api/v1/observations?limit=200&" + query);
            Assert.Equal(expected, found.GetProperty("items").EnumerateArray().Select(o => o.GetProperty("id").GetString()!).Order(StringComparer.Ordinal));
            var file = await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/observations/export?" + query);
            Assert.Equal("text/csv", file.Content.Headers.ContentType!.MediaType);
            var lines = (await file.Content.ReadAsStringAsync()).TrimEnd('\n').Split('\n');
            Assert.StartsWith("observedAtUtc,direction,client,", lines[0], StringComparison.Ordinal);
            Assert.Equal(expected, lines.Skip(1).Select(l => l[(l.LastIndexOf(',') + 1)..]).Order(StringComparer.Ordinal));
            Assert.All(lines.Skip(1), l => Assert.Matches("^2026-12-01T[0-9:.]+Z,", l));
        }
        Assert.Contains(rows, o => Texts(o).Any(t => t?.Contains("java", StringComparison.OrdinalIgnoreCase) == true));
        var trail = await (await fx.SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?kind=exports&limit=200");
        Assert.Contains(trail.GetProperty("items").EnumerateArray(), e => e.GetProperty("action").GetString() == "traffic.exported");
    }
}
