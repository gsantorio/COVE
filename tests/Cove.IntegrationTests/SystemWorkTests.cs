using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Work that starts from a system a scan found not quantum-safe, where no rule has opened a finding.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class SystemWorkTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private Guid _site;
    private SourceInstance _source = null!;
    private SystemRecordEntity _system = null!;
    private BusinessService _service = null!, _loose = null!;

    private async Task<T> AsAsync<T>(string actor, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(_site, actor, "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private T Known<T>(T e) where T : NativeEntity { e.SourceInstanceId = _source.Id; e.FirstKnownAt = e.UpdatedAt = Now.AddDays(-50); return e; }

    private async Task SiteAsync()
    {
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = "sw-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            _site = site.Id;
        }
        _source = new SourceInstance { Code = "scan", Name = "Scan", AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "tested", CreatedAt = Now.AddDays(-50) };
        _system = Known(new SystemRecordEntity { NativeKey = "s", Name = "Orders" });
        _service = Known(new BusinessService { NativeKey = "v", Name = "Orders web", SystemId = _system.Id });
        _loose = Known(new BusinessService { NativeKey = "l", Name = "Shared" });
        await AddAsync(_source, _system, _service, _loose);
    }

    private Task AddAsync(params object[] rows) => AsAsync("setup", async (_, db) => { db.AddRange(rows); return await db.SaveChangesAsync(); });

    private async Task<Endpoint> ServerAsync(string name, bool ofSystem, string? kind)
    {
        var asset = Known(new Asset { NativeKey = name, Name = name, SystemId = ofSystem ? _system.Id : null });
        var endpoint = new Endpoint { AssetId = asset.Id, Hostname = name + ".example.test", Port = 443, Transport = "TCP", Protocol = "TLS", FirstKnownAt = Now.AddDays(-50) };
        await AddAsync(asset, endpoint, Known(new ServiceSegment { NativeKey = name, ServiceId = (ofSystem ? _service : _loose).Id, ServiceNativeKey = ofSystem ? "v" : "l", Name = name, InitiatorClientGroup = "clients", TargetAssetNativeKey = name, TargetAssetId = asset.Id, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = 443, TargetTransport = "TCP" }));
        if (kind is not null) await ScanAsync(endpoint, kind, Now.AddHours(-5));
        return endpoint;
    }

    private Task ScanAsync(Endpoint at, string kind, DateTimeOffset when) => AddAsync(Known(new ScanResult
    {
        NativeKey = Guid.NewGuid().ToString("N"),
        RecordKind = RecordKinds.ScanResult,
        ScanId = "scan-" + when.ToUnixTimeSeconds(),
        PluginId = "p",
        ResultKind = kind,
        EvidenceState = EvidenceState.Tested,
        EndpointId = at.Id,
        AssetId = at.AssetId,
        ObservedAt = when,
        OfferedGroupsJson = kind == ScanResultKinds.PqcOffered ? "[\"X25519MLKEM768\"]" : "[\"X25519\"]",
    }));

    private Task<(WorkItem Item, bool Created)> StartAsync(Endpoint at, string? type = null, string? assignee = null, DateOnly? due = null) =>
        AsAsync("ana", (sp, _) => sp.GetRequiredService<WorkflowService>().StartSystemWorkAsync(new SystemWorkRequest(at.Id, type, null, assignee, null, due), default));

    private Task<WorkItem> MoveAsync(Guid id, string actor, string to, DateTimeOffset? changedAt = null, bool mayVerify = false) => AsAsync(actor, async (sp, db) =>
    {
        var version = WorkflowService.Version((await db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == id)).RowVersion);
        return await sp.GetRequiredService<WorkflowService>().TransitionAsync(id, new TransitionRequest(to, version, null, null, null, null, null, changedAt is null ? null : "CHG-1", changedAt), mayVerify, default);
    });

    private async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<WorkflowException>(act)).Code;

    [Fact]
    public async Task A_system_has_one_item_at_a_time_named_after_it_and_recorded()
    {
        await SiteAsync();
        var web = await ServerAsync("web-01", true, ScanResultKinds.PqcNotOffered);
        var api = await ServerAsync("api-01", true, ScanResultKinds.PqcOffered);
        var lone = await ServerAsync("lone-01", false, ScanResultKinds.PqcNotOffered);

        var (first, created) = await StartAsync(web, "upgrade");
        Assert.Equal((true, "upgrade", "Make Orders quantum-safe", FindingStatus.Open), (created, first.Type, first.Title, first.Status));
        // Another address of the same system is the same work.
        var (again, second) = await StartAsync(api);
        Assert.Equal((first.Id, false), (again.Id, second));
        // A machine of no system stands for itself.
        var (other, _) = await StartAsync(lone, assignee: "sam", due: new DateOnly(2027, 3, 1));
        Assert.Equal(("Make lone-01 quantum-safe", FindingStatus.Assigned), (other.Title, other.Status));

        await AsAsync("ana", async (sp, db) =>
        {
            var shown = await sp.GetRequiredService<WorkQueries>().WorkItemsAsync(null, null, null, default);
            Assert.Equal([("Make Orders quantum-safe", "Orders", 0), ("Make lone-01 quantum-safe", "lone-01", 0)], shown.OrderBy(w => w.PublicId).Select(w => (w.Title, w.SystemName!, w.Findings.Count)));
            var audited = await db.AuditEvents.AsNoTracking().Where(e => e.Action == "workItem.created" && e.ResourceId == first.Id.ToString()).SingleAsync();
            Assert.Contains(_system.Id.ToString(), audited.DetailsJson);
            Assert.False(await db.Findings.AnyAsync());
            return 0;
        });
    }

    [Fact]
    public async Task The_owner_action_report_lists_work_without_a_finding_and_says_when_filters_leave_it_out()
    {
        await SiteAsync();
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        await StartAsync(await ServerAsync("web-01", true, ScanResultKinds.PqcNotOffered), assignee: "sam", due: today.AddDays(30));
        await StartAsync(await ServerAsync("lone-01", false, ScanResultKinds.PqcNotOffered));
        // Work of a finding stays in the table beside its finding, and is not in this one.
        var tied = new WorkItem { Type = "upgrade", Title = "Tied", Status = FindingStatus.Open, CreatedBy = "ana", CreatedAt = Now, UpdatedAt = Now, RequestKey = "tied" };
        var profile = new PolicyProfile { Key = "kx", Name = "Key exchange", CreatedBy = "test", CreatedAt = Now };
        var finding = new Finding { Key = "k", ProfileId = profile.Id, PolicyFamily = "kx", Title = "Finding", RuleKey = "kx", Purpose = CryptoFunction.KeyEstablishment, Status = FindingStatus.Open, CurrentResult = AssessmentResult.Fail, FirstDetectedAt = Now, LastAssessedAt = Now };
        await AddAsync(tied, profile, finding);
        await AddAsync(new WorkItemFinding { WorkItemId = tied.Id, FindingId = finding.Id, Active = true, LinkedAt = Now });

        Task<(string Note, string[] Systems)> ReportAsync(params (string Name, string Value)[] filters) => AsAsync("ana", async (sp, _) =>
        {
            var set = new SortedDictionary<string, string>(filters.ToDictionary(f => f.Name, f => f.Value), StringComparer.Ordinal);
            var job = new ReportJob { SiteId = _site, Kind = ReportKinds.OwnerActions, Format = "json", Status = ReportStatus.Running, RequestedBy = "test", CreatedAt = Now };
            var content = (await sp.GetRequiredService<ReportGenerator>().GenerateAsync(job, new ReportParameters(Now.AddDays(-1), Now, Now, null, null, null, set, new ReportGrant([], [])), default)).Content;
            using var report = JsonDocument.Parse(content);
            var section = report.RootElement.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "workWithoutFinding");
            return (section.GetRawText(), section.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("system").GetString()!).ToArray());
        });

        Assert.Equal(["Orders", "lone-01"], (await ReportAsync(("status", "active"))).Systems);
        Assert.Equal(["lone-01"], (await ReportAsync(("status", "open"))).Systems);
        Assert.Equal(["Orders", "lone-01"], (await ReportAsync(("status", "all"), ("overdue", "false"))).Systems);
        Assert.Empty((await ReportAsync(("status", "all"), ("overdue", "true"))).Systems);
        var filtered = await ReportAsync(("status", "active"), ("purpose", CryptoFunction.KeyEstablishment));
        Assert.Empty(filtered.Systems);
        Assert.Contains("Not listed: the filters by service, purpose and result", filtered.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_on_a_system_with_a_very_long_name_starts_with_a_title_that_fits()
    {
        await SiteAsync();
        var web = await ServerAsync("web-01", true, ScanResultKinds.PqcNotOffered);
        var name = new string('n', 390);
        await AsAsync("setup", (_, db) => db.Systems.Where(s => s.Id == _system.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.Name, name)));
        var (item, created) = await StartAsync(web);
        Assert.Equal((true, $"Make {name} quantum-safe"[..400]), (created, item.Title));
    }

    [Fact]
    public async Task Work_starts_only_where_a_test_shows_a_problem()
    {
        await SiteAsync();
        var untested = await ServerAsync("web-01", false, null);
        var safe = await ServerAsync("web-02", false, ScanResultKinds.PqcOffered);
        var bad = await ServerAsync("web-03", false, ScanResultKinds.PqcNotOffered);
        Assert.Equal("nothing_to_fix", await RefusedAsync(() => StartAsync(untested)));
        Assert.Equal("nothing_to_fix", await RefusedAsync(() => StartAsync(safe)));
        Assert.Equal("invalid_type", await RefusedAsync(() => StartAsync(bad, "prayer")));
        Assert.Equal("due_date_required", await RefusedAsync(() => StartAsync(bad, assignee: "sam")));
        Assert.Equal(0, await AsAsync("ana", (_, db) => db.WorkItems.CountAsync()));
    }

    [Fact]
    public async Task It_closes_only_when_a_scan_after_the_change_finds_every_address_quantum_safe()
    {
        await SiteAsync();
        var web = await ServerAsync("web-01", true, ScanResultKinds.PqcNotOffered);
        var api = await ServerAsync("api-01", true, ScanResultKinds.PqcOffered);
        var (item, _) = await StartAsync(web, assignee: "sam", due: new DateOnly(2027, 3, 1));
        await MoveAsync(item.Id, "sam", FindingStatus.InProgress);
        await MoveAsync(item.Id, "sam", FindingStatus.AwaitingVerification, Now.AddHours(-3));
        Task CloseAsync() => MoveAsync(item.Id, "rita", FindingStatus.VerifiedClosed, mayVerify: true);

        // No scan since the change, then one that still fails, then one address left without a new scan.
        Assert.Equal("stale_evidence", await RefusedAsync(CloseAsync));
        await ScanAsync(web, ScanResultKinds.PqcNotOffered, Now.AddHours(-2));
        Assert.Equal("verification_failed", await RefusedAsync(CloseAsync));
        await ScanAsync(web, ScanResultKinds.PqcOffered, Now.AddHours(-1));
        Assert.Equal("stale_evidence", await RefusedAsync(CloseAsync));
        await ScanAsync(api, ScanResultKinds.PqcOffered, Now.AddHours(-1));
        await CloseAsync();
        Assert.Equal("nothing_to_fix", await RefusedAsync(() => StartAsync(web)));

        // Worse again later: a new round of work, not the closed one.
        await ScanAsync(web, ScanResultKinds.PqcNotOffered, Now.AddMinutes(-5));
        var (next, created) = await StartAsync(web);
        Assert.True(created);
        Assert.NotEqual(item.Id, next.Id);
    }

    [Fact]
    public async Task Only_roles_that_may_do_work_and_read_details_can_start_it()
    {
        var body = new { endpointId = Guid.NewGuid() };
        foreach (var user in new[] { "demo:audit.west", "demo:exec.west" })
            Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync(user)).SendAsync(HttpMethod.Post, "west", "/api/v1/work-items", JsonContent.Create(body))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await fx.SignInAsync("demo:ana.west")).SendAsync(HttpMethod.Post, "west", "/api/v1/work-items", JsonContent.Create(body))).StatusCode);
    }

    [Fact]
    public async Task The_work_item_carries_its_ticket_until_nothing_is_left_and_only_for_who_may_see_machines()
    {
        await SiteAsync();
        var web = await ServerAsync("web-01", true, ScanResultKinds.PqcNotOffered);
        await ServerAsync("lone-01", false, ScanResultKinds.PqcNotOffered);
        var (item, _) = await StartAsync(web, assignee: "sam", due: new DateOnly(2027, 3, 1));

        Task<string?> BodyAsync(string role) => AsAsync("ana", async (sp, db) =>
        {
            var site = await db.Sites.AsNoTracking().SingleAsync(x => x.Id == _site);
            var access = new Access { Subject = "ana", DisplayName = "Ana", Kind = "user", Provider = "test", Groups = [], Sites = [site], ActiveSite = site, Roles = [role] };
            var tickets = sp.GetRequiredService<TicketDrafts>();
            var row = await db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == item.Id);
            var shown = (await sp.GetRequiredService<WorkQueries>().WorkItemsAsync(null, null, item.Id, default))[0];
            Assert.Null(shown.Ticket);
            var ticket = (await tickets.WithTicketAsync(access, row, shown, default)).Ticket;
            Assert.Equal(ticket is null, await tickets.BuildAsync(access, row, false, default) is null);
            return ticket?.Body;
        });

        var body = await BodyAsync(Roles.Analyst);
        Assert.All(["System: Orders", "Server address: web-01.example.test:443", "Machine: web-01", "Finish by Mar 1, 2027.", item.PublicId, "What it takes: not known. No software on record says what this server runs."], part => Assert.Contains(part, body));
        Assert.DoesNotContain("lone-01", body);
        Assert.Null(await BodyAsync(Roles.ExecutiveViewer));

        await ScanAsync(web, ScanResultKinds.PqcOffered, Now.AddMinutes(-5));
        Assert.Null(await BodyAsync(Roles.Analyst));
    }
}
