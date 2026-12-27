using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Goals over HTTP: who may set and read them, what another site sees, the audit trail and concurrent changes. And their three measures against stored rows.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class GoalTests(CoveFixture fx) : IAsyncLifetime
{
    private const string Route = "/api/v1/goals";
    private readonly HashSet<Guid> _before = [];

    private async Task<T> InWestAsync<T>(Func<CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        return await work(db);
    }

    public async Task InitializeAsync() => _before.UnionWith(await InWestAsync(db => db.Goals.Select(g => g.Id).ToListAsync()));

    /// <summary>Other tests of this collection read West as well, so it keeps no goal of these tests, also when one fails.</summary>
    public Task DisposeAsync() => InWestAsync(db => db.Goals.Where(g => !_before.Contains(g.Id)).ExecuteDeleteAsync());

    private static string Day(int ahead) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(ahead).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<JsonElement> SendAsync(CoveClient c, HttpMethod method, string path, object? body, HttpStatusCode expect, string site = "west")
    {
        var response = await c.SendAsync(method, site, path, body is null ? null : JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"{method} {path} -> {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static object Draft(string name, bool wholeSite = true, string[]? systemIds = null, int ahead = 90, string measure = "servers", string? version = null, string? reason = null) =>
        new { name, measure, wholeSite, systemIds, targetDate = Day(ahead), ownerName = "Dana Whitfield", version, reason };

    private static string Text(JsonElement goal, string name) => goal.GetProperty(name).GetString()!;
    private static string Code(JsonElement problem) => Text(problem, "code");
    private static async Task<JsonElement?> FindAsync(CoveClient c, string id, string site = "west") =>
        (await c.GetAsync(site, Route)).GetProperty("items").EnumerateArray().Where(g => Text(g, "id") == id).Select(g => (JsonElement?)g).FirstOrDefault();

    private static async Task<(string Id, string Name)> SystemAsync(CoveClient c)
    {
        var system = (await c.GetAsync("west", "/api/v1/coverage")).GetProperty("systems").EnumerateArray().First(s => !s.GetProperty("excluded").GetBoolean());
        return (Text(system, "id"), Text(system, "name"));
    }

    [Theory]
    [InlineData("demo:ana.west", 201, 200)]
    [InlineData("demo:owner.west", 201, 200)]
    [InlineData("demo:steward.west", 201, 200)]
    [InlineData("demo:review.west", 403, 200)]
    [InlineData("demo:exec.west", 403, 200)]
    [InlineData("demo:audit.west", 403, 200)]
    [InlineData("demo:helpdesk.west", 403, 403)]
    [InlineData("demo:ops", 403, 403)]
    [InlineData("demo:admin", 403, 403)]
    public async Task Who_writes_the_plan_sets_goals_and_who_reads_it_reads_them(string user, int create, int read)
    {
        var client = await fx.SignInAsync(user);
        Assert.Equal(create, (int)(await client.SendAsync(HttpMethod.Post, "west", Route, JsonContent.Create(Draft("Who may " + user)))).StatusCode);
        Assert.Equal(read, await client.StatusAsync("west", Route));
    }

    [Fact]
    public async Task A_goal_counts_like_Home_and_another_site_does_not_see_it()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var goal = await SendAsync(ana, HttpMethod.Post, Route, Draft("Whole site"), HttpStatusCode.Created);
        var capability = await ana.GetAsync("west", "/api/v1/capability");
        var progress = goal.GetProperty("progress");
        Assert.Equal((capability.GetProperty("offered").GetInt32(), capability.GetProperty("untested").GetInt32(), capability.GetProperty("total").GetInt32()),
            (progress.GetProperty("done").GetInt32(), progress.GetProperty("notKnown").GetInt32(), progress.GetProperty("total").GetInt32()));
        Assert.Equal((90, "Ana Reyes"), (goal.GetProperty("daysLeft").GetInt32(), Text(goal, "createdBy")));

        // What is left is the rest of the same list.
        var left = await ana.GetAsync("west", $"{Route}/{Text(goal, "id")}/left");
        Assert.Equal(progress.GetProperty("total").GetInt32() - progress.GetProperty("done").GetInt32(), left.GetProperty("items").GetArrayLength());

        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Null(await FindAsync(eli, Text(goal, "id"), "east"));
        Assert.Equal(404, await eli.StatusAsync("east", $"{Route}/{Text(goal, "id")}/left"));
        await SendAsync(eli, HttpMethod.Put, $"{Route}/{Text(goal, "id")}", Draft("Mine now", version: Text(goal, "version")), HttpStatusCode.NotFound, "east");
        await SendAsync(eli, HttpMethod.Delete, $"{Route}/{Text(goal, "id")}?version={Text(goal, "version")}", null, HttpStatusCode.NotFound, "east");
        // A system of another site cannot be chosen, whatever its ID.
        await SendAsync(eli, HttpMethod.Post, Route, Draft("Foreign system", false, [(await SystemAsync(ana)).Id]), HttpStatusCode.NotFound, "east");
    }

    [Fact]
    public async Task An_executive_viewer_reads_the_progress_without_the_names_of_systems()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (systemId, systemName) = await SystemAsync(ana);
        var id = Text(await SendAsync(ana, HttpMethod.Post, Route, Draft("Chosen", false, [systemId]), HttpStatusCode.Created), "id");
        Assert.Equal(systemName, Text((await FindAsync(ana, id))!.Value.GetProperty("systems")[0], "name"));

        var morgan = await fx.SignInAsync("demo:exec.west");
        var seen = (await FindAsync(morgan, id))!.Value;
        Assert.Equal((JsonValueKind.Null, 1), (seen.GetProperty("systems").ValueKind, seen.GetProperty("systemCount").GetInt32()));
        Assert.True(seen.GetProperty("progress").TryGetProperty("total", out _));
        Assert.DoesNotContain(systemId, seen.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(systemName, seen.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(403, await morgan.StatusAsync("west", $"{Route}/{id}/left"));
    }

    [Fact]
    public async Task A_change_needs_the_current_version_and_a_reason_to_move_the_date_and_is_audited()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var dana = await fx.SignInAsync("demo:owner.west");
        var (systemId, _) = await SystemAsync(ana);
        var first = await SendAsync(ana, HttpMethod.Post, Route, Draft("Audited goal"), HttpStatusCode.Created);
        var path = $"{Route}/{Text(first, "id")}";

        Assert.Equal("version_required", Code(await SendAsync(ana, HttpMethod.Put, path, Draft("Audited goal"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("reason_required", Code(await SendAsync(ana, HttpMethod.Put, path, Draft("Audited goal", ahead: 120, version: Text(first, "version")), HttpStatusCode.UnprocessableEntity)));
        // Only the chosen systems change, and even that is a new version.
        var second = await SendAsync(ana, HttpMethod.Put, path, Draft("Audited goal", false, [systemId], version: Text(first, "version")), HttpStatusCode.OK);
        Assert.NotEqual(Text(first, "version"), Text(second, "version"));
        Assert.Equal("stale_version", Code(await SendAsync(dana, HttpMethod.Put, path, Draft("Audited goal", version: Text(first, "version")), HttpStatusCode.Conflict)));
        Assert.Equal("stale_version", Code(await SendAsync(dana, HttpMethod.Delete, $"{path}?version={Text(first, "version")}", null, HttpStatusCode.Conflict)));
        var third = await SendAsync(dana, HttpMethod.Put, path, Draft("Audited goal", ahead: 120, version: Text(second, "version"), reason: "The supplier is late."), HttpStatusCode.OK);
        Assert.Equal((120, true, "Ana Reyes"), (third.GetProperty("daysLeft").GetInt32(), third.GetProperty("wholeSite").GetBoolean(), Text(third, "createdBy")));
        // Two people save what they opened at the same time: one of them wins, and the other is told.
        var both = await Task.WhenAll(new[] { ana, dana }.Select(async (c, i) => (int)(await c.SendAsync(HttpMethod.Put, "west", path, JsonContent.Create(Draft($"Audited goal {i}", ahead: 120, version: Text(third, "version"))))).StatusCode));
        Assert.Equal([200, 409], both.Order());
        third = (await FindAsync(ana, Text(first, "id")))!.Value;
        await SendAsync(ana, HttpMethod.Delete, $"{path}?version={Text(third, "version")}", null, HttpStatusCode.NoContent);
        Assert.Null(await FindAsync(ana, Text(first, "id")));

        var trail = (await (await fx.SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?kind=planning&limit=200")).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("resourceId").GetString() == Text(first, "id")).ToList();
        Assert.Equal(["goal.deleted", "goal.updated", "goal.updated", "goal.updated", "goal.created"], trail.Select(e => Text(e, "action")));
        Assert.All(trail, e => Assert.Contains("Audited goal", e.GetProperty("details").GetRawText(), StringComparison.Ordinal));
        // The change log tells its goals apart by ID, whatever they were called.
        var log = await InWestAsync(db => db.PlanChanges.AsNoTracking().Where(c => c.SubjectKind == "goal" && c.SubjectKey == Text(first, "id")).ToListAsync());
        Assert.Contains(log, c => c.Field == "created" && c.NewValue!.StartsWith("Audited goal", StringComparison.Ordinal));
        Assert.Contains(log, c => c.Field == "name");
        Assert.Contains(log, c => c.Field == "deleted");
    }

    [Fact]
    public async Task A_list_is_limited_to_what_is_left_of_a_goal_by_the_server()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = Text(await SendAsync(ana, HttpMethod.Post, Route, Draft("Certificates", measure: "certificates"), HttpStatusCode.Created), "id");
        var left = (await ana.GetAsync("west", $"{Route}/{id}/left")).GetProperty("items").EnumerateArray().Select(i => i.GetString()).Order();
        var listed = (await ana.GetAsync("west", $"/api/v1/certificates?goal={id}")).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetString()).Order();
        Assert.Equal(left, listed);
        // The goal counts no findings, and there is no such goal.
        Assert.Equal(404, await ana.StatusAsync("west", $"/api/v1/findings?goal={id}"));
        Assert.Equal(404, await ana.StatusAsync("west", $"/api/v1/certificates?goal={Guid.NewGuid()}"));
        // The help desk reads certificates and no single systems.
        Assert.Equal(403, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", $"/api/v1/certificates?goal={id}"));
    }

    [Fact]
    public async Task Home_reads_the_most_pressing_goal_and_how_many_there_are()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<JsonElement> PressingAsync(CoveClient c) => await c.GetAsync("west", Route + "/pressing");
        var before = (await PressingAsync(ana)).GetProperty("total").GetInt32();
        await SendAsync(ana, HttpMethod.Post, Route, Draft("Far away", ahead: 31), HttpStatusCode.Created);
        var far = await PressingAsync(ana);
        Assert.Equal((JsonValueKind.Null, before + 1), (far.GetProperty("goal").ValueKind, far.GetProperty("total").GetInt32()));
        // West has a classical certificate, so neither of these is met.
        await SendAsync(ana, HttpMethod.Post, Route, Draft("Later", ahead: 20, measure: "certificates"), HttpStatusCode.Created);
        await SendAsync(ana, HttpMethod.Post, Route, Draft("Sooner", ahead: 10, measure: "certificates"), HttpStatusCode.Created);
        Assert.Equal("Sooner", Text((await PressingAsync(await fx.SignInAsync("demo:exec.west"))).GetProperty("goal"), "name"));
        Assert.Equal(403, await (await fx.SignInAsync("demo:helpdesk.west")).StatusAsync("west", Route + "/pressing"));
    }

    private static async Task<(PlanDocument Plan, string Text)> DownloadAsync(CoveClient c)
    {
        var response = await c.SendAsync(HttpMethod.Get, "west", "/api/v1/plan/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return (PlanReader.Read(bytes), System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task The_plan_download_holds_the_goals_and_names_systems_only_for_who_may_see_them()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (systemId, systemName) = await SystemAsync(ana);
        var name = "Download " + Guid.NewGuid().ToString("N")[..8];
        var goal = await SendAsync(ana, HttpMethod.Post, Route, Draft(name, false, [systemId]), HttpStatusCode.Created);
        // An executive viewer who may download, known to this test only.
        const string subject = "demo:exec-goals.west";
        await InWestAsync(async db =>
        {
            var site = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
            db.RoleBindings.Add(new RoleBinding { SiteId = site, SubjectKind = "user", Subject = subject, DisplayName = "Synthetic executive with export", Role = Roles.ExecutiveViewer, ExportEntitlement = true, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        try
        {
            var (plan, text) = await DownloadAsync(ana);
            var mine = plan.Goals.Single(g => g.Name == name);
            Assert.Equal((systemName, "90 days left", "Dana Whitfield"), (mine.Scope, mine.Due, mine.Owner));
            var progress = goal.GetProperty("progress");
            Assert.Equal((progress.GetProperty("done").GetInt32(), progress.GetProperty("notKnown").GetInt32(), progress.GetProperty("total").GetInt32()), (mine.Done, mine.NotKnown, mine.Total));
            // The change log says the name too: the file holds no database ID.
            Assert.DoesNotContain(Text(goal, "id"), text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(plan.ChangeLog, c => c.SubjectKind == "goal" && c.SubjectKey == name && c.Field == "created");
            Assert.Equal("1 chosen system", (await DownloadAsync(await fx.SignInAsync(subject))).Plan.Goals.Single(g => g.Name == name).Scope);
        }
        finally { await InWestAsync(db => db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task The_executive_report_lists_goals_for_today_and_not_for_an_earlier_day()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (systemId, _) = await SystemAsync(ana);
        var name = "Report " + Guid.NewGuid().ToString("N")[..8];
        await SendAsync(ana, HttpMethod.Post, Route, Draft(name, false, [systemId], ahead: 0), HttpStatusCode.Created);
        async Task<JsonElement> SectionAsync(string? asOf, string key)
        {
            var body = new { kind = "executiveReadiness", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", asOf };
            var id = Text(await SendAsync(ana, HttpMethod.Post, "/api/v1/reports", body, HttpStatusCode.Accepted), "id");
            for (var i = 0; i < 240 && Text(await ana.GetAsync("west", "/api/v1/reports/" + id), "status") != "succeeded"; i++) await Task.Delay(250);
            var sections = (await ana.GetAsync("west", $"/api/v1/reports/{id}/download")).GetProperty("sections").EnumerateArray().ToList();
            Assert.DoesNotContain(sections, s => Text(s, "key") != key && Text(s, "title") == "Goals");
            return sections.Single(s => Text(s, "key") == key);
        }
        var row = (await SectionAsync(null, "goals")).GetRawText();
        Assert.Contains(name, row, StringComparison.Ordinal);
        Assert.Contains("1 chosen system", row, StringComparison.Ordinal);
        var past = (await SectionAsync(DateTimeOffset.UtcNow.AddDays(-2).ToString("O"), "goalsNotShown")).GetRawText();
        Assert.DoesNotContain(name, past, StringComparison.Ordinal);
        Assert.Contains("earlier day", past, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_cannot_be_a_goal_is_refused_with_its_reason()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<string> RefusedAsync(object draft) => Code(await SendAsync(ana, HttpMethod.Post, Route, draft, HttpStatusCode.UnprocessableEntity));
        Assert.Equal("name_required", await RefusedAsync(Draft(" ")));
        Assert.Equal("name_too_long", await RefusedAsync(Draft(new string('x', 201))));
        Assert.Equal("invalid_measure", await RefusedAsync(Draft("x", measure: "traffic")));
        Assert.Equal("systems_required", await RefusedAsync(Draft("x", false, [])));
        Assert.Equal("invalid_target_date", await RefusedAsync(Draft("x", ahead: -2)));
        Assert.Equal("target_date_required", await RefusedAsync(new { name = "x", measure = "servers", wholeSite = true }));
        Assert.Equal("rule_required", await RefusedAsync(Draft("x", measure: "rule")));
        Assert.Equal("rule_not_active", await RefusedAsync(new { name = "x", measure = "rule", wholeSite = true, targetDate = Day(5), profileId = Guid.NewGuid(), ruleKey = "none" }));
        await SendAsync(ana, HttpMethod.Post, Route, Draft("x", false, [Guid.NewGuid().ToString()]), HttpStatusCode.NotFound);
    }

    // ---------- The measures, on a site of their own ----------

    private const string Rules = """
        {"schema":"cove.policy-rules/1","rules":[
        {"key":"kex","title":"Quantum-safe key exchange","purpose":"keyEstablishment","acceptedAlgorithms":["X25519MLKEM768"]},
        {"key":"only-pay","title":"Only for Pay web","purpose":"keyEstablishment","acceptedAlgorithms":["X25519MLKEM768"],"scope":{"services":["Pay web"]}}]}
        """;
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static DateTimeOffset Ago(double days) => Now.AddDays(-days);
    private Guid _site, _source, _run, _profile, _version;

    private async Task<T> RunAsync<T>(Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(_site, "ana", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private sealed record Made(Guid System, Guid Service, Guid Step, Guid Address);

    /// <summary>One system with one address. <paramref name="scan"/> is the result of its test and how many days ago it was.</summary>
    private Made Estate(CoveDbContext db, string name, (string Kind, double DaysAgo)? scan)
    {
        var system = new SystemRecordEntity { NativeKey = name, Name = name, SourceInstanceId = _source, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
        var service = new BusinessService { NativeKey = name, Name = name + " web", SystemId = system.Id, SourceInstanceId = _source, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
        var server = new Asset { NativeKey = name, Name = name, SystemId = system.Id, SourceInstanceId = _source, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
        var host = name.ToLowerInvariant() + ".example.test";
        var address = new Endpoint { AssetId = server.Id, Hostname = host, Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) };
        var step = new ServiceSegment { NativeKey = name, ServiceId = service.Id, ServiceNativeKey = name, Name = "Clients", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = name, TargetEndpointId = address.Id, TargetHostname = host, TargetPort = 443, TargetTransport = "tcp", SourceInstanceId = _source, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) };
        db.AddRange(system, service, server, address, step);
        if (scan is { } s)
            db.Add(new ScanResult { SourceInstanceId = _source, NativeKey = name, RecordKind = RecordKinds.ScanResult, ScanId = "scan-" + name, EvidenceState = EvidenceState.Observed, PluginId = "tls-groups", ResultKind = s.Kind, AssetId = server.Id, EndpointId = address.Id, OfferedGroupsJson = s.Kind == ScanResultKinds.PqcOffered ? "[\"X25519MLKEM768\"]" : "[\"X25519\"]", ObservedAt = Ago(s.DaysAgo), FirstKnownAt = Ago(s.DaysAgo), UpdatedAt = Ago(s.DaysAgo) });
        return new(system.Id, service.Id, step.Id, address.Id);
    }

    /// <summary>A certificate that a scan saw at one host. Every use has a source record of its own.</summary>
    private Guid Certificate(CoveDbContext db, string host, string key, string signature, DateTimeOffset seen)
    {
        var sha = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var raw = new SourceRecordRevision { SourceInstanceId = _source, ImportRunId = _run, RecordKind = "test", NativeKey = sha, SourceRevision = "1", RevisionMethod = "test", ContentDigest = sha, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = seen };
        var c = new Certificate { Sha256 = sha, SubjectCommonName = host, SubjectKeyAlgorithm = key, SignatureAlgorithm = signature, NotAfter = Now.AddYears(1), Origin = "observed", EvidenceState = EvidenceState.Observed, SourceInstanceId = _source, FirstKnownAt = seen, UpdatedAt = seen };
        db.AddRange(raw, c, new CertificateUse { CertificateId = c.Id, Sha256 = sha, Role = "serverLeaf", Hostname = host.ToLowerInvariant() + ".example.test", Port = 443, EvidenceState = EvidenceState.Observed, Method = "scan", ObservedAt = seen, SourceRevisionId = raw.Id, SourceInstanceId = _source });
        return c.Id;
    }

    private static string KeyOf(string rule, Made on) => $"p/default/{rule}/{CryptoFunction.KeyEstablishment}/segment:{on.Step:N}";

    /// <param name="created">How many days ago it was checked.</param>
    /// <param name="until">How many days ago the evidence it read ended.</param>
    private Assessment Check(string rule, Made on, string result, double created = 0, double until = 0) => new() { PolicyVersionId = _version, RuleKey = rule, Purpose = CryptoFunction.KeyEstablishment, ServiceId = on.Service, SegmentId = on.Step, SubjectKey = KeyOf(rule, on), Result = result, Reason = "test", SupportingJson = "[]", WindowFrom = Ago(until + 1), WindowTo = Ago(until), DataCutoff = Now, Trigger = "manual", CreatedBy = "test", CreatedAt = Ago(created) };

    private Finding Found(string rule, Made on, string status = FindingStatus.Open) => new() { Key = KeyOf(rule, on), ProfileId = _profile, RuleKey = rule, PolicyFamily = "default", Purpose = CryptoFunction.KeyEstablishment, ServiceId = on.Service, SegmentId = on.Step, Title = rule, Status = status, CurrentResult = AssessmentResult.Fail, FirstDetectedAt = Ago(1), LastAssessedAt = Ago(1) };

    private async Task SetUpAsync()
    {
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Goal site", CreatedAt = Ago(60) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            _site = site.Id;
        }
        await RunAsync(async (sp, db) =>
        {
            var source = new SourceInstance { Code = "feed", Name = "feed", AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = Ago(50) };
            var run = new ImportRun { SourceInstanceId = source.Id, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = "test", AdapterVersion = "1", RequestedBy = "test", CreatedAt = Ago(1) };
            db.AddRange(source, run);
            await db.SaveChangesAsync();
            (_source, _run) = (source.Id, run.Id);
            var version = (await sp.GetRequiredService<WorkflowService>().SaveDraftAsync("p", "Policy", null, null, null, true, Rules, null, default)).Version;
            (_profile, _version) = (version.ProfileId, version.Id);
            return await db.PolicyVersions.Where(v => v.Id == _version).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, "active"));
        });
    }

    private Task<GoalDto> GoalAsync(string measure, string? rule = null, params Guid[] systems) => RunAsync(async (sp, _) =>
    {
        var draft = new GoalDraft("Goal", measure, rule is null ? null : _profile, rule, systems.Length == 0, systems, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), null, null, null);
        var goal = await sp.GetRequiredService<PlanningService>().CreateGoalAsync(draft, "Ana Reyes", default);
        return (await sp.GetRequiredService<GoalQueries>().ListAsync(goal.Id, true, default)).Single();
    });

    private Task<GoalDto> ReadAsync(Guid id) => RunAsync(async (sp, _) => (await sp.GetRequiredService<GoalQueries>().ListAsync(id, true, default)).Single());
    private Task<GoalLeftDto?> LeftAsync(Guid id) => RunAsync((sp, _) => sp.GetRequiredService<GoalQueries>().LeftAsync(id, default));
    private Task<int> SaveAsync(Action<CoveDbContext> change) => RunAsync((_, db) => { change(db); return db.SaveChangesAsync(); });
    private Task<int> RetireAsync(Guid system) => RunAsync((_, db) => db.Systems.Where(s => s.Id == system).ExecuteUpdateAsync(u => u.SetProperty(s => s.RetiredAt, Now).SetProperty(s => s.SupersededById, (Guid?)null)));
    private static (int, int, int) Counts(GoalDto goal) => (goal.Progress.Done, goal.Progress.NotDone, goal.Progress.NotKnown);

    [Fact]
    public async Task Each_measure_counts_what_is_stored_and_says_what_it_left_out()
    {
        await SetUpAsync();
        var (pay, hr, old, idle) = await RunAsync(async (_, db) =>
        {
            var made = (Estate(db, "Pay", (ScanResultKinds.PqcOffered, 1)), Estate(db, "Hr", (ScanResultKinds.PqcNotOffered, 1)), Estate(db, "Old", (ScanResultKinds.PqcOffered, 400)), Estate(db, "Idle", null));
            // Pay presented a classical certificate first, and a quantum-safe one since.
            Certificate(db, "Pay", "RSA", "sha256WithRSAEncryption", Ago(20));
            Certificate(db, "Pay", "ML-DSA-65", "ML-DSA-65", Ago(1));
            Certificate(db, "Hr", "RSA", "sha256WithRSAEncryption", Ago(1));
            db.AddRange(Check("kex", made.Item1, AssessmentResult.Pass), Check("kex", made.Item3, AssessmentResult.InsufficientEvidence));
            db.Add(Found("kex", made.Item2));
            await db.SaveChangesAsync();
            return made;
        });

        var servers = await GoalAsync(GoalMeasure.Servers);
        Assert.Equal((1, 1, 2), Counts(servers));
        Assert.Equal((1, 0, 0), Counts(await GoalAsync(GoalMeasure.Servers, null, pay.System)));
        Assert.Equal((1, 1, 0), Counts(await GoalAsync(GoalMeasure.Certificates)));
        // Nobody ever saw a certificate of Idle, so a goal that chose it is not met.
        var certificates = await GoalAsync(GoalMeasure.Certificates, null, pay.System, idle.System);
        Assert.Equal((1, 0, 1), Counts(certificates));
        Assert.Equal((1, false), (certificates.LeftOut.Silent, certificates.Met));
        Assert.Equal(["Idle"], (await LeftAsync(certificates.Id))!.NotChecked);

        // Passed, one open finding, too little evidence, never checked.
        var rule = await GoalAsync(GoalMeasure.Rule, "kex");
        Assert.Equal((1, 1, 2), Counts(rule));
        var left = await LeftAsync(rule.Id);
        Assert.Single(left!.Items);
        Assert.Equal(["Idle", "Old"], left.NotChecked);
        // The rule names one service, so the other systems are not in its count.
        var narrow = await GoalAsync(GoalMeasure.Rule, "only-pay");
        Assert.Equal((0, 0, 1), Counts(narrow));
        Assert.Equal(3, narrow.LeftOut.OutsideRule);

        // The finding is closed, and a chosen system leaves the inventory.
        var chosen = await GoalAsync(GoalMeasure.Rule, "kex", pay.System, hr.System, old.System);
        await RunAsync(async (_, db) =>
        {
            await db.Findings.ExecuteUpdateAsync(u => u.SetProperty(f => f.Status, FindingStatus.VerifiedClosed));
            db.Add(Check("kex", hr, AssessmentResult.InsufficientEvidence));
            await db.SaveChangesAsync();
            return await db.Systems.Where(s => s.Id == old.System).ExecuteUpdateAsync(u => u.SetProperty(s => s.RetiredAt, Now));
        });
        chosen = await ReadAsync(chosen.Id);
        Assert.Equal((2, 0, 0), Counts(chosen));
        Assert.True(chosen.Met);
        Assert.Equal((1, "removed"), (chosen.LeftOut.Removed, chosen.Systems!.Single(s => s.Id == old.System).State));

        // Without the active policy nothing checks the rule any more: nothing is known, and the goal keeps the name of the rule.
        await RunAsync((_, db) => db.PolicyVersions.Where(v => v.Id == _version).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, "retired")));
        chosen = await ReadAsync(chosen.Id);
        Assert.Equal((0, 0, 2), Counts(chosen));
        Assert.Equal((false, "Quantum-safe key exchange", false), (chosen.Rule!.Active, chosen.Rule.Title, chosen.Met));
    }

    [Fact]
    public async Task A_goal_follows_a_system_to_the_record_of_another_connection()
    {
        await SetUpAsync();
        var (first, second) = await RunAsync(async (_, db) =>
        {
            var other = new SourceInstance { Code = "second", Name = "second", AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = Ago(50) };
            SystemRecordEntity Payroll(Guid source, double days) => new() { NativeKey = "payroll", Name = "Payroll", SourceInstanceId = source, FirstKnownAt = Ago(days), UpdatedAt = Ago(days) };
            var made = (Payroll(_source, 50), Payroll(other.Id, 40));
            db.AddRange(other, made.Item1, made.Item2);
            await db.SaveChangesAsync();
            return (made.Item1.Id, made.Item2.Id);
        });
        Task ReconcileAsync() => RunAsync((sp, _) => sp.GetRequiredService<Cove.Data.Pipeline.IdentityReconciler>().ReconcileAsync(Now, default));
        await ReconcileAsync();
        // The other record steps aside, and a goal that names it means the one that stands for both.
        var goal = await GoalAsync(GoalMeasure.Servers, null, first);
        await SaveAsync(db => db.Add(new GoalSystem { GoalId = goal.Id, SystemId = second }));
        var one = Assert.Single((await ReadAsync(goal.Id)).Systems!);
        Assert.Equal((first, "counted"), (one.Id, one.State));
        var alone = await GoalAsync(GoalMeasure.Servers, null, first);

        // The first connection no longer has it. Payroll is still in the inventory, through the second one.
        await RetireAsync(first);
        await ReconcileAsync();
        foreach (var id in new[] { goal.Id, alone.Id })
        {
            var after = await ReadAsync(id);
            var now = Assert.Single(after.Systems!);
            Assert.Equal((second, "counted"), (now.Id, now.State));
            Assert.Equal((0, 1, false), (after.LeftOut.Removed, after.LeftOut.Silent, after.Met));
        }
        Assert.Equal([second, second], await RunAsync((_, db) => db.GoalSystems.Select(s => s.SystemId).ToListAsync()));
        // A form opened before that has to be read again.
        Assert.NotEqual(alone.Version, (await ReadAsync(alone.Id)).Version);
    }

    [Fact]
    public async Task A_rule_goal_is_not_met_while_Findings_shows_one_of_a_system_that_is_gone()
    {
        await SetUpAsync();
        var (pay, hr) = await RunAsync(async (_, db) =>
        {
            var made = (Estate(db, "Pay", null), Estate(db, "Hr", null));
            db.AddRange(Check("kex", made.Item1, AssessmentResult.Pass), Check("kex", made.Item2, AssessmentResult.Fail), Found("kex", made.Item2));
            await db.SaveChangesAsync();
            return made;
        });
        var (whole, chosen) = (await GoalAsync(GoalMeasure.Rule, "kex"), await GoalAsync(GoalMeasure.Rule, "kex", pay.System, hr.System));
        // A snapshot no longer carries Hr: its system, service and step are retired, and nothing checks or closes the finding any more.
        await RetireAsync(hr.System);
        await RunAsync(async (_, db) => await db.Services.Where(s => s.Id == hr.Service).ExecuteUpdateAsync(u => u.SetProperty(s => s.RetiredAt, Now))
            + await db.ServiceSegments.Where(s => s.Id == hr.Step).ExecuteUpdateAsync(u => u.SetProperty(s => s.RetiredAt, Now)));
        var open = await RunAsync(async (sp, _) => (await sp.GetRequiredService<WorkQueries>().FindingsAsync(new FindingFilter("active", null, null, null, null), default)).Select(f => f.Id).ToList());
        Assert.Single(open);
        foreach (var id in new[] { whole.Id, chosen.Id })
        {
            var after = await ReadAsync(id);
            Assert.Equal((1, 1, 0), Counts(after));
            Assert.Equal((false, 0), (after.Met, after.LeftOut.Removed));
            Assert.Equal(open, (await LeftAsync(id))!.Items);
        }
    }

    [Fact]
    public async Task A_rule_counts_only_what_its_newest_check_found()
    {
        await SetUpAsync();
        await SaveAsync(db =>
        {
            // Checked again later over an earlier stretch of time: the later check is the newest.
            var twice = Estate(db, "Twice", null);
            db.AddRange(Check("kex", twice, AssessmentResult.Pass, created: 2, until: 0), Check("kex", twice, AssessmentResult.InsufficientEvidence, created: 1, until: 5));
            // Closed once and never checked by this version. Closed for another rule. Closed for this rule and checked since.
            db.Add(Found("kex", Estate(db, "Unchecked", null), FindingStatus.VerifiedClosed));
            var other = Estate(db, "Other", null);
            db.AddRange(Found("only-pay", other, FindingStatus.VerifiedClosed), Check("kex", other, AssessmentResult.InsufficientEvidence));
            var closed = Estate(db, "Closed", null);
            db.AddRange(Found("kex", closed, FindingStatus.VerifiedClosed), Check("kex", closed, AssessmentResult.InsufficientEvidence));
        });
        var goal = await GoalAsync(GoalMeasure.Rule, "kex");
        Assert.Equal((1, 0, 3), Counts(goal));
        Assert.Equal(["Other", "Twice", "Unchecked"], (await LeftAsync(goal.Id))!.NotChecked);
        // Two goals of two rules are read together and do not mix: the second rule is about another service, so it counts nothing here.
        await GoalAsync(GoalMeasure.Rule, "only-pay");
        var both = await RunAsync((sp, _) => sp.GetRequiredService<GoalQueries>().ListAsync(null, true, default));
        Assert.Equal([("kex", 4), ("only-pay", 0)], both.Select(g => (g.Rule!.Key!, g.Progress.Total)).Order());
    }

    [Fact]
    public async Task An_address_that_two_systems_share_counts_for_both()
    {
        await SetUpAsync();
        var (hr, address) = await RunAsync(async (_, db) =>
        {
            var made = (Pay: Estate(db, "Pay", (ScanResultKinds.PqcNotOffered, 1)), Hr: Estate(db, "Hr", (ScanResultKinds.PqcOffered, 1)));
            db.Add(new ServiceSegment { NativeKey = "shared", ServiceId = made.Hr.Service, ServiceNativeKey = "Hr", Name = "Shared", InitiatorClientGroup = "clients", TargetAssetNativeKey = "Pay", TargetEndpointId = made.Pay.Address, TargetHostname = "pay.example.test", TargetPort = 443, TargetTransport = "tcp", SourceInstanceId = _source, FirstKnownAt = Ago(50), UpdatedAt = Ago(50) });
            Certificate(db, "Pay", "RSA", "sha256WithRSAEncryption", Ago(1));
            Certificate(db, "Hr", "ML-DSA-65", "ML-DSA-65", Ago(1));
            await db.SaveChangesAsync();
            return (made.Hr.System, made.Pay.Address);
        });
        Assert.Equal((1, 1, 0), Counts(await GoalAsync(GoalMeasure.Certificates, null, hr)));
        var servers = await GoalAsync(GoalMeasure.Servers, null, hr);
        Assert.Equal((1, 1, 0), Counts(servers));
        // What is left stands under the system the goal chose, not under the first one that uses the address.
        var left = Assert.Single((await LeftAsync(servers.Id))!.Systems);
        Assert.Equal("Hr", left.Name);
        Assert.Equal([address], left.Items);
    }

    [Fact]
    public async Task An_excluded_system_is_left_out_and_a_met_goal_names_its_day()
    {
        await SetUpAsync();
        var (pay, hr) = await RunAsync(async (_, db) =>
        {
            var made = (Estate(db, "Pay", (ScanResultKinds.PqcOffered, 1)), Estate(db, "Hr", (ScanResultKinds.PqcNotOffered, 1)));
            db.Add(new ScopeExclusion { SystemId = made.Item2.System, Reason = "Test", Status = "approved", RequestedBy = "ana", RequestedAt = Ago(5), DecidedBy = "riley", DecidedAt = Ago(4), EffectiveFrom = Ago(4), ExpiresAt = Now.AddDays(30) });
            CapabilityDay Stored(int ago, int offered, int negative) => new() { Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-ago), RecordedAt = Ago(ago), TlsOffered = offered, TlsNegative = negative };
            db.AddRange(Stored(3, 1, 1), Stored(2, 1, 0), Stored(1, 1, 0));
            await db.SaveChangesAsync();
            return made;
        });
        var whole = await GoalAsync(GoalMeasure.Servers);
        Assert.Equal((true, (DateOnly?)DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2), 1), (whole.Met, whole.MetOn, whole.LeftOut.Excluded));
        // The record is of the whole site, so a goal of chosen systems says that it is met and no day.
        var chosen = await GoalAsync(GoalMeasure.Servers, null, pay.System, hr.System);
        Assert.Equal((true, (DateOnly?)null, 1), (chosen.Met, chosen.MetOn, chosen.LeftOut.Excluded));
        Assert.Equal("excluded", chosen.Systems!.Single(s => s.Id == hr.System).State);
    }

    [Fact]
    public async Task A_site_has_at_most_fifty_goals()
    {
        await SetUpAsync();
        var kept = await GoalAsync(GoalMeasure.Servers);
        await SaveAsync(db => db.AddRange(Enumerable.Range(0, 49).Select(i => new Goal { Name = "g" + i, Measure = GoalMeasure.Servers, WholeSite = true, TargetDate = kept.TargetDate, CreatedBy = "ana", CreatedByName = "Ana", CreatedAt = Now })));
        var refused = await Assert.ThrowsAsync<WorkflowException>(() => GoalAsync(GoalMeasure.Servers));
        Assert.Equal(("too_many_goals", "This site has 50 goals. Delete one before adding another."), (refused.Code, refused.Message));
    }
}
