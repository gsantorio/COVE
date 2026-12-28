using System.Text.Json;
using Cove.Data;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Findings and changes as JSON lines: nothing twice, nothing missed, one site at a time, and who may read them.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class EventLineTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private Task AddAsync(Guid site, params object[] rows) => InAsync(site, async (_, db) => { db.AddRange(rows); return await db.SaveChangesAsync(); });

    private Task<EventPage> ReadAsync(Guid site, EventPosition at, int limit = EventQueries.Limit) => InAsync(site, (sp, _) => sp.GetRequiredService<EventQueries>().ReadAsync(EventPosition.Parse(at.ToString()), limit, "lab", default));

    [Fact]
    public async Task A_reader_who_comes_back_gets_every_line_once_and_a_server_that_got_worse()
    {
        var sites = await InAsync(Guid.Empty, async (_, db) =>
        {
            var made = Enumerable.Range(0, 2).Select(_ => new Site { Code = "ev-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) }).ToList();
            db.Sites.AddRange(made);
            await db.SaveChangesAsync();
            return made.Select(s => s.Id).ToList();
        });
        var (site, other) = (sites[0], sites[1]);
        var source = new SourceInstance { Code = "scan", Name = "Scan", AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "tested", CreatedAt = Now.AddDays(-50) };
        T Known<T>(T e, double daysAgo = 40) where T : NativeEntity { e.SourceInstanceId = source.Id; e.FirstKnownAt = e.UpdatedAt = Now.AddDays(-daysAgo); return e; }
        var system = Known(new SystemRecordEntity { NativeKey = "s", Name = "Orders" });
        var service = Known(new BusinessService { NativeKey = "v", Name = "Orders web", SystemId = system.Id });
        var asset = Known(new Asset { NativeKey = "web", Name = "web-01", SystemId = system.Id });
        var endpoint = new Endpoint { AssetId = asset.Id, Hostname = "web-01.example.test", Port = 443, Transport = "TCP", Protocol = "TLS", FirstKnownAt = Now.AddDays(-40) };
        var segment = Known(new ServiceSegment { NativeKey = "g", ServiceId = service.Id, ServiceNativeKey = "v", Name = "Web step", InitiatorClientGroup = "clients", TargetAssetNativeKey = "web", TargetAssetId = asset.Id, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = 443, TargetTransport = "TCP" });
        var profile = new PolicyProfile { Key = "kx", Name = "Key exchange", CreatedBy = "test", CreatedAt = Now.AddDays(-40) };
        var finding = new Finding { Key = "k", ProfileId = profile.Id, PolicyFamily = "kx", Title = "Key exchange is not quantum-safe", RuleKey = "kx", Purpose = CryptoFunction.KeyEstablishment, ServiceId = service.Id, SegmentId = segment.Id, Status = FindingStatus.Assigned, CurrentResult = AssessmentResult.Fail, FirstDetectedAt = Now.AddDays(-30), LastAssessedAt = Now };
        // Three at one moment: the order among them must be the same in the database and here, or a page boundary loses one.
        var same = Now.AddDays(-30);
        var events = Enumerable.Range(0, 3).Select(i => new FindingEvent { FindingId = finding.Id, At = same, Actor = "ana", Kind = i == 0 ? "detected" : "assessed", ToStatus = FindingStatus.Open, Note = "a note\nof two lines" }).ToList();
        ScanResult Scan(string kind, double daysAgo) => Known(new ScanResult { NativeKey = kind, RecordKind = RecordKinds.ScanResult, ScanId = kind, PluginId = "p", ResultKind = kind, EvidenceState = EvidenceState.Tested, EndpointId = endpoint.Id, AssetId = asset.Id, ObservedAt = Now.AddDays(-daysAgo), OfferedGroupsJson = kind == ScanResultKinds.PqcOffered ? "[\"X25519MLKEM768\"]" : "[\"X25519\"]" }, daysAgo);
        await AddAsync(site, source, system, service, asset, endpoint, segment, profile, finding, Scan(ScanResultKinds.PqcOffered, 3));
        await AddAsync(site, [.. events]);

        var seen = new List<EventLine>();
        var at = new EventPosition(null, null, null);
        for (var more = true; more;)
        {
            var page = await ReadAsync(site, at, 1);
            Assert.InRange(page.Lines.Count, 1, 1);
            (at, more) = (page.Next, page.More);
            seen.AddRange(page.Lines);
        }
        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Select(l => l.Id).Distinct().Count());
        Assert.Equal(["serverAddressFirstSeen", "systemFirstSeen"], seen.Take(2).Select(l => l.Event).Order());
        var detected = seen.Single(l => l.Event == "detected");
        Assert.Equal(("finding", finding.Id, "Web step", "Orders web", "kx", FindingStatus.Open, AssessmentResult.Fail, "ana"), (detected.Type, detected.RecordId, detected.PathStep, detected.Service, detected.Policy, detected.Status, detected.CurrentResult, detected.By));

        // Nothing new: no line, and the place is kept. An event of this minute waits, because an older one may still be on its way.
        await AddAsync(site, new FindingEvent { FindingId = finding.Id, At = DateTimeOffset.UtcNow, Actor = "ana", Kind = "statusChanged", FromStatus = FindingStatus.Open, ToStatus = FindingStatus.Assigned });
        var quiet = await ReadAsync(site, at);
        Assert.Equal((0, false), (quiet.Lines.Count, quiet.More));

        // A newer scan found the server worse than the reader last knew it.
        await AddAsync(site, Scan(ScanResultKinds.PqcNotOffered, 1));
        var next = await ReadAsync(site, new EventPosition(Now.AddDays(-2), null, null));
        var worse = Assert.Single(next.Lines);
        Assert.Equal(("change", "serverGotWorse", "web-01.example.test:443", endpoint.Id), (worse.Type, worse.Event, worse.Name, worse.RecordId));

        Assert.Empty((await ReadAsync(other, new EventPosition(null, null, null))).Lines);
    }

    [Fact]
    public async Task Only_a_reader_of_details_with_the_right_to_create_reports_reads_them_and_the_cursor_stays_in_its_site()
    {
        const string Path = "/api/v1/events";
        var all = await fx.SignInAsync("demo:all");
        // No right to export, no details, an administrator's work only.
        foreach (var user in new[] { "audit.west", "exec.west", "ops", "helpdesk.west" }) Assert.Equal(403, await (await fx.SignInAsync("demo:" + user)).StatusAsync("west", Path));
        Assert.Equal(401, (int)(await fx.Factory.CreateClient().GetAsync(Path)).StatusCode);

        var first = await all.SendAsync(HttpMethod.Get, "west", Path + "?limit=1");
        Assert.Equal((200, "application/x-ndjson"), ((int)first.StatusCode, first.Content.Headers.ContentType?.MediaType));
        var cursor = Uri.EscapeDataString(first.Headers.GetValues("X-Cove-Cursor").Single());
        // One object in each line, with every field, and nothing but lines.
        foreach (var line in (await first.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var row = JsonDocument.Parse(line).RootElement;
            Assert.Equal(("cove.event/1", "west"), (row.GetProperty("schema").GetString(), row.GetProperty("site").GetString()));
            Assert.Equal(["at", "by", "clientGroup", "currentResult", "detail", "event", "findingId", "id", "name", "pathStep", "policy", "previousStatus", "purpose", "recordId", "rule", "schema", "service", "site", "status", "type"], row.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        }
        Assert.Equal(200, await all.StatusAsync("west", $"{Path}?after={cursor}"));
        // The site comes from the session's own choice among its sites. A cursor of one site opens nothing in another, and a parameter names none.
        Assert.Equal(422, await all.StatusAsync("east", $"{Path}?after={cursor}"));
        Assert.Equal(403, await (await fx.SignInAsync("demo:ana.west")).StatusAsync("east", Path));
        Assert.DoesNotContain("\"site\":\"west\"", await (await all.SendAsync(HttpMethod.Get, "east", Path + "?site=west")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        foreach (var wrong in new[] { "?after=x", $"?after={cursor}&since=2026-12-01T00:00:00Z", "?since=yesterday", "?since=2999-01-01T00:00:00Z", "?limit=0", "?limit=1001" })
            Assert.Equal(422, await all.StatusAsync("west", Path + wrong));
    }
}
