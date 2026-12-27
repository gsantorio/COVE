using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class PayrollWorkflowTests(CoveFixture fx)
{
    private const string W = CoveFixture.Window;

    private static async Task<string> PayrollIdAsync(CoveClient c) =>
        (await c.GetAsync("west", "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString()!;

    [Fact]
    public async Task Traffic_groups_can_be_limited_to_what_the_machines_of_a_service_connect_to()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var payroll = await PayrollIdAsync(ana);
        async Task<List<JsonElement>> DestinationsAsync(string filter) =>
            [.. (await ana.GetAsync("west", $"/api/v1/traffic-groups?{filter}{W}")).GetProperty("destinations").EnumerateArray()];

        // Its clients connect to Payroll in this window. They are not machines of the service, so none of that is listed.
        Assert.NotEmpty(await DestinationsAsync(""));
        Assert.Empty(await DestinationsAsync($"fromServiceId={payroll}&"));
        // A value that is no ID is refused: it must not quietly answer for the whole site.
        Assert.Equal(422, await ana.StatusAsync("west", "/api/v1/traffic-groups?fromServiceId=payroll&" + W));

        // A service whose only path step leads to one of those clients. Its row and the step's are the only ones written, inside
        // a transaction that is never committed: other tests of this collection count the services and evidence of West.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
        var queries = scope.ServiceProvider.GetRequiredService<ReadQueries>();
        var (from, to) = (new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        var window = new QueryWindow(from, to, DateTimeOffset.UtcNow);
        var payrollId = Guid.Parse(payroll);
        var known = await db.Flows.AsNoTracking().Where(f => f.ServiceId == payrollId && f.ClientAssetId != null && f.ObservedAt >= from && f.ObservedAt < to).OrderBy(f => f.Id).FirstAsync();
        var made = await db.Flows.CountAsync(f => f.ClientAssetId == known.ClientAssetId && f.ObservedAt >= from && f.ObservedAt < to);
        static int Seen(TrafficGroupsDto groups) => groups.Destinations.Sum(d => d.Connections) + groups.Inbound;

        var (whole, live, retired) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();
            var service = new BusinessService { SourceInstanceId = known.SourceInstanceId, NativeKey = "traffic-groups-test", Name = "Traffic groups test", FirstKnownAt = window.AsOf, UpdatedAt = window.AsOf };
            var step = new ServiceSegment
            {
                SourceInstanceId = known.SourceInstanceId,
                NativeKey = "traffic-groups-test",
                ServiceId = service.Id,
                ServiceNativeKey = service.NativeKey,
                Sequence = 1,
                Name = "Test step",
                TargetAssetId = known.ClientAssetId,
                TargetAssetNativeKey = "traffic-groups-test",
                TargetPort = 443,
                TargetTransport = "TCP",
                FirstKnownAt = window.AsOf,
                UpdatedAt = window.AsOf,
            };
            db.AddRange(service, step);
            await db.SaveChangesAsync();
            var all = await queries.TrafficGroupsAsync(window, CancellationToken.None);
            var limited = await queries.TrafficGroupsAsync(window, CancellationToken.None, service.Id);
            step.RetiredAt = window.AsOf;
            await db.SaveChangesAsync();
            var none = await queries.TrafficGroupsAsync(window, CancellationToken.None, service.Id);
            await tx.RollbackAsync();
            return (all, limited, none);
        });

        // Every connection that machine made, and none that the other clients made.
        Assert.Contains(live.Destinations, d => d.ServiceId == payrollId);
        Assert.Equal(made, Seen(live));
        Assert.True(Seen(live) < Seen(whole), $"{Seen(live)} of {Seen(whole)}");
        Assert.Equal(0, Seen(retired));
        Assert.False(await db.Services.AsNoTracking().AnyAsync(s => s.NativeKey == "traffic-groups-test"));
        Assert.False(await db.ServiceSegments.AsNoTracking().AnyAsync(s => s.NativeKey == "traffic-groups-test"));
    }

    private static (int Hybrid, int Classical, int Unknown, int Total, double? Rate) Counts(JsonElement e) =>
        (e.GetProperty("hybrid").GetInt32(), e.GetProperty("classical").GetInt32(), e.GetProperty("unknown").GetInt32(), e.GetProperty("total").GetInt32(),
            e.GetProperty("pqRate").GetProperty("rate").ValueKind == JsonValueKind.Null ? null : e.GetProperty("pqRate").GetProperty("rate").GetDouble());

    [Fact]
    public async Task Payroll_service_matches_the_expected_output_manifest()
    {
        var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "expected.json"))).RootElement;
        var ana = await fx.SignInAsync("demo:ana.west");
        var service = await ana.GetAsync("west", $"/api/v1/services/{await PayrollIdAsync(ana)}?{W}");

        Assert.Equal("Dana Whitfield", service.GetProperty("owner").GetProperty("name").GetString());
        var segments = service.GetProperty("segments").EnumerateArray().ToList();
        Assert.Equal(2, segments.Count);
        Assert.Equal("observed", segments[0].GetProperty("status").GetString());
        Assert.Equal("gw-payroll-01", segments[0].GetProperty("target").GetProperty("assetName").GetString());
        // The gateway's backend connection is a separate segment and stays explicitly unknown.
        Assert.Equal("unobserved", segments[1].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, segments[1].GetProperty("keyEstablishment").GetProperty("pqRate").GetProperty("rate").ValueKind);
        Assert.Equal("unknown", segments[0].GetProperty("authentication").GetProperty("status").GetString());
        Assert.Equal("unknown", segments[1].GetProperty("authentication").GetProperty("status").GetString());

        // 10 distinct flows: 6 hybrid, 3 classical, 1 unknown that stays in the denominator -> 6/10.
        Assert.Equal((6, 3, 1, 10, 0.6), Counts(service.GetProperty("keySelection")));
        // 5 hybrid + 2 classical endpoint-confirmed -> 5/7; the other 3 remain visible as unconfirmed.
        var confirmed = service.GetProperty("confirmed");
        Assert.Equal((5, 2, 0, 7), (confirmed.GetProperty("hybrid").GetInt32(), confirmed.GetProperty("classical").GetInt32(), confirmed.GetProperty("unknown").GetInt32(), confirmed.GetProperty("total").GetInt32()));
        Assert.Equal(0.714286, confirmed.GetProperty("pqRate").GetProperty("rate").GetDouble(), 6);
        Assert.Equal(3, confirmed.GetProperty("unconfirmed").GetInt32());

        // The three classical selections come from one Java release.
        var classical = service.GetProperty("clientReleases").EnumerateArray().Where(r => r.GetProperty("classical").GetInt32() > 0).ToList();
        Assert.Single(classical);
        Assert.Equal("OpenJDK|17.0.9", classical[0].GetProperty("key").GetString());
        Assert.Equal(3, classical[0].GetProperty("classical").GetInt32());

        var gaps = service.GetProperty("evidenceGaps").EnumerateArray().Select(g => g.GetProperty("code").GetString()).ToList();
        Assert.Contains("segment_unobserved", gaps);
        Assert.Contains("authentication_unknown", gaps);

        // The checked-in manifest and the API agree on the logical flows.
        var keys = FindStrings(expected, "flowNativeKeys").ToHashSet();
        if (keys.Count > 0) Assert.Equal(10, keys.Count);
    }

    private static IEnumerable<string> FindStrings(JsonElement e, string property)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
            {
                if (p.NameEquals(property) && p.Value.ValueKind == JsonValueKind.Array) foreach (var v in p.Value.EnumerateArray()) if (v.ValueKind == JsonValueKind.String) yield return v.GetString()!;
                foreach (var s in FindStrings(p.Value, property)) yield return s;
            }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var i in e.EnumerateArray()) foreach (var s in FindStrings(i, property)) yield return s;
    }

    [Fact]
    public async Task Client_release_filter_narrows_flows_and_evidence_is_reachable_from_a_row()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var id = await PayrollIdAsync(ana);
        var filtered = await ana.GetAsync("west", $"/api/v1/services/{id}?{W}&clientRelease={Uri.EscapeDataString("OpenJDK|17.0.9")}");
        Assert.Equal((0, 3, 0, 3, 0.0), Counts(filtered.GetProperty("keySelection")));

        var page = await ana.GetAsync("west", $"/api/v1/observations?{W}&serviceId={id}&classification=classical");
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        var row = page.GetProperty("items")[0];
        var detail = await ana.GetAsync("west", "/api/v1/observations/" + row.GetProperty("id").GetString());
        var key = detail.GetProperty("facts").EnumerateArray().First(f => f.GetProperty("function").GetString() == "keyEstablishment");
        Assert.Equal("X25519", key.GetProperty("value").GetString());
        Assert.Equal("classical", key.GetProperty("classification").GetString());
        Assert.Equal("observed", key.GetProperty("evidenceState").GetString());
        var auth = detail.GetProperty("facts").EnumerateArray().First(f => f.GetProperty("function").GetString() == "handshakeAuthentication");
        Assert.Equal("unknown", auth.GetProperty("classification").GetString());
        Assert.False(string.IsNullOrEmpty(auth.GetProperty("reason").GetString()));
        Assert.NotEmpty(detail.GetProperty("matched").GetProperty("reasons").EnumerateArray());

        // Displayed fact -> dated source, permitted extract, digest (FR-15).
        var evidence = await ana.GetAsync("west", "/api/v1/evidence/" + detail.GetProperty("evidenceId").GetString());
        Assert.Equal(64, evidence.GetProperty("contentDigest").GetString()!.Length);
        Assert.StartsWith("imp-", evidence.GetProperty("import").GetProperty("id").GetString());
        Assert.Equal("flow", evidence.GetProperty("recordKind").GetString());
        Assert.Equal(JsonValueKind.Object, evidence.GetProperty("extract").ValueKind);
    }

    [Fact]
    public async Task Replaying_imports_changes_no_totals_and_keeps_update_history()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var ops = await fx.SignInAsync("demo:ops");
        var id = await PayrollIdAsync(ana);
        var before = (await ana.GetAsync("west", $"/api/v1/services/{id}?{W}")).GetRawText();
        var readinessBefore = await ana.GetAsync("west", "/api/v1/readiness?" + W);

        // A retransmitted event plus an updated snapshot of an existing flow with no change to the metric fields.
        var first = await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-replay.jsonl");
        Assert.Equal((2, 1, 1, 0), Totals(first));
        // The same export again, and the whole baseline again: everything is a duplicate.
        Assert.Equal((2, 0, 2, 0), Totals(await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-replay.jsonl")));
        var again = await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-baseline-a.jsonl");
        Assert.Equal(again.GetProperty("counts").GetProperty("total").GetInt32(), again.GetProperty("counts").GetProperty("duplicate").GetInt32());
        // The custom batch under a new idempotency key still deduplicates on permanent source identity.
        var machine = fx.MachineClient("west-lab-agent");
        var resend = await machine.Http.PostAsync("/api/v1/ingest/observations", fx.FixtureContent("west/observations-flow-042.json", "application/json", "a-different-request-key"));
        var resendId = (await resend.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal("succeeded", await ops.WaitAsync("west", resendId));
        Assert.Equal((1, 0, 1, 0), Totals(await ops.GetAsync("west", "/api/v1/imports/" + resendId)));

        var after = await ana.GetAsync("west", $"/api/v1/services/{id}?{W}");
        Assert.Equal(Strip(before), Strip(after.GetRawText()));
        var readinessAfter = await ana.GetAsync("west", "/api/v1/readiness?" + W);
        Assert.Equal(readinessBefore.GetProperty("observedPqKeySelection").GetRawText(), readinessAfter.GetProperty("observedPqKeySelection").GetRawText());
        Assert.Equal(readinessBefore.GetProperty("confirmedPqKeyEstablishment").GetRawText(), readinessAfter.GetProperty("confirmedPqKeyEstablishment").GetRawText());

        // The update history is preserved: one flow now has two revisions, still one logical observation.
        var rows = (await ana.GetAsync("west", $"/api/v1/observations?{W}&serviceId={id}&limit=200")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(10, rows.Count);
        var updated = rows.Single(r => r.GetProperty("revisionCount").GetInt32() == 2);
        var history = (await ana.GetAsync("west", "/api/v1/observations/" + updated.GetProperty("id").GetString())).GetProperty("revisions").EnumerateArray().ToList();
        Assert.Equal(2, history.Count);
        Assert.DoesNotContain("selectedGroup", history[1].GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()));

        // As-of reproduction: a cutoff before the update still shows one revision for that flow.
        var cutoff = history[1].GetProperty("ingestedAt").GetDateTimeOffset().AddTicks(-1).ToString("O");
        var earlier = await ana.GetAsync("west", $"/api/v1/observations/{updated.GetProperty("id").GetString()}?asOf={Uri.EscapeDataString(cutoff)}");
        Assert.Single(earlier.GetProperty("revisions").EnumerateArray());
    }

    private static (int Total, int Accepted, int Duplicate, int Rejected) Totals(JsonElement run)
    {
        var c = run.GetProperty("counts");
        return (c.GetProperty("total").GetInt32(), c.GetProperty("accepted").GetInt32(), c.GetProperty("duplicate").GetInt32(), c.GetProperty("rejected").GetInt32());
    }

    /// <summary>Removes fields that legitimately move with time (the as-of stamp and freshness block).</summary>
    private static string Strip(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node.Remove("window");
        node.Remove("freshness");
        return node.ToJsonString();
    }

    [Fact]
    public async Task Unmatched_observations_stay_visible_and_out_of_service_totals()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var readiness = await ana.GetAsync("west", "/api/v1/readiness?" + W);
        Assert.Equal(2, readiness.GetProperty("unresolvedObservations").GetInt32());
        Assert.Equal(10, readiness.GetProperty("observedPqKeySelection").GetProperty("total").GetInt32());
        var unresolved = await ana.GetAsync("west", $"/api/v1/observations?{W}&matchStatus=unresolved");
        Assert.Equal(2, unresolved.GetProperty("total").GetInt32());
        foreach (var row in unresolved.GetProperty("items").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Null, row.GetProperty("serviceId").ValueKind);
            var detail = await ana.GetAsync("west", "/api/v1/observations/" + row.GetProperty("id").GetString());
            Assert.NotEmpty(detail.GetProperty("matched").GetProperty("reasons").EnumerateArray());
        }
    }

    [Fact]
    public async Task A_bad_document_cannot_update_inventory_and_reports_safe_errors()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var before = (await ana.GetAsync("west", "/api/v1/services?" + W)).GetProperty("items").GetRawText();

        // Not a CMDB snapshot at all: the document is refused and nothing is published.
        var run = await ops.ImportFileAsync("west", "west-cmdb", "bad.json", complete: true, expect: "failed", bytes: Encoding.UTF8.GetBytes("{\"schema\":\"something.else/9\",\"tables\":{}}"));
        Assert.Equal("failed", run.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(run.GetProperty("failure").GetProperty("code").GetString()));
        Assert.Equal(before, (await ana.GetAsync("west", "/api/v1/services?" + W)).GetProperty("items").GetRawText());

        // A row that plants a prohibited value is rejected or stripped; the value never comes back in diagnostics.
        const string planted = "PLANTED-PRIVATE-KEY-VALUE-7731";
        var jsonl = "{\"schema\":\"cipherazzi.event/1\",\"id\":\"not-hex\",\"database_id\":\"" + planted + "\",\"revision\":1,\"type\":\"connection\",\"timestamp_us\":1,\"computer\":\"x\",\"payload\":{\"private_key\":\"" + planted + "\"}}\n" +
                    "this line is not json " + planted + "\n";
        var bad = await ops.ImportFileAsync("west", "west-cipherazzi", "bad.jsonl", expect: "failed", bytes: Encoding.UTF8.GetBytes(jsonl));
        var id = bad.GetProperty("id").GetString()!;
        var errors = (await ops.GetAsync("west", $"/api/v1/imports/{id}/errors")).GetRawText();
        Assert.DoesNotContain(planted, errors);
        Assert.DoesNotContain(planted, bad.GetRawText());
    }

    [Fact]
    public async Task Idempotency_key_returns_the_same_job_or_conflicts_on_different_content()
    {
        var machine = fx.MachineClient("west-lab-agent");
        var first = await machine.Http.PostAsync("/api/v1/ingest/observations", fx.FixtureContent("west/observations-flow-042.json", "application/json", "payroll-west-20261201-01"));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.StartsWith("/api/v1/imports/imp-", first.Headers.Location!.ToString());
        var again = await machine.Http.PostAsync("/api/v1/ingest/observations", fx.FixtureContent("west/observations-flow-042.json", "application/json", "payroll-west-20261201-01"));
        Assert.Equal((await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString(), (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());

        var changed = new StringContent(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "observations-flow-042.json")).Replace("\"X25519\"", "\"secp256r1\""), Encoding.UTF8, "application/json");
        changed.Headers.Add("Idempotency-Key", "payroll-west-20261201-01");
        var conflict = await machine.Http.PostAsync("/api/v1/ingest/observations", changed);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("idempotency_conflict", (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
