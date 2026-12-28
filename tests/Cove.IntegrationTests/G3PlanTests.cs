using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Domain.Planning;

namespace Cove.IntegrationTests;

/// <summary>The migration plan: obligations, responsibility, schedule, shared upgrades, budget and the portable export.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G3PlanTests(CoveFixture fx)
{
    private const string W = CoveFixture.Window;

    private static async Task<JsonElement> SendAsync(CoveClient c, HttpMethod method, string path, object body, HttpStatusCode expect, string site = "west")
    {
        var response = await c.SendAsync(method, site, path, JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"{method} {path} -> {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static Task<JsonElement> PostAsync(CoveClient c, string path, object body, HttpStatusCode expect = HttpStatusCode.OK) => SendAsync(c, HttpMethod.Post, path, body, expect);
    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static async Task<Dictionary<string, string>> ServicesAsync(CoveClient c, string site = "west") =>
        (await c.GetAsync(site, "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("id").GetString()!);

    [Fact]
    public async Task An_obligation_is_versioned_approved_by_someone_else_and_its_scope_stays_pending_until_confirmed()
    {
        var jordan = await fx.SignInAsync("demo:steward.west");
        var riley = await fx.SignInAsync("demo:review.west");
        var ana = await fx.SignInAsync("demo:ana.west");
        var payroll = (await ServicesAsync(ana))["Payroll"];

        var draft = await PostAsync(jordan, "/api/v1/obligations", new { key = "it-fictional-kx", title = "Fictional key establishment directive (test)", fictional = true }, HttpStatusCode.Created);
        Assert.Equal((1, "draft"), (draft.GetProperty("version").GetInt32(), draft.GetProperty("status").GetString()));
        var id = draft.GetProperty("id").GetString();
        // An analyst cannot write obligations; scope can be proposed but is pending and cannot be confirmed against an unapproved obligation.
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/obligations", JsonContent.Create(new { key = "x", title = "x" }))).StatusCode);
        var scope = await PostAsync(ana, "/api/v1/obligations/scope", new { obligationKey = "it-fictional-kx", subjectKind = "service", subjectId = payroll }, HttpStatusCode.Created);
        Assert.Equal("pending", scope.GetProperty("status").GetString());
        var scopeId = scope.GetProperty("id").GetString();
        Assert.Equal("obligation_not_approved", Code(await PostAsync(riley, $"/api/v1/obligations/scope/{scopeId}/decisions", new { decision = "confirmed", reason = "In scope.", version = scope.GetProperty("version").GetString() }, HttpStatusCode.Conflict)));

        // Approval needs the entitlement, a complete record and a reference.
        Assert.Equal(HttpStatusCode.Forbidden, (await jordan.SendAsync(HttpMethod.Post, "west", $"/api/v1/obligations/{id}/decisions", JsonContent.Create(new { action = "approve", approvalReference = "x", version = draft.GetProperty("rowVersion").GetString() }))).StatusCode);
        Assert.Equal("incomplete_obligation", Code(await PostAsync(riley, $"/api/v1/obligations/{id}/decisions", new { action = "approve", approvalReference = "FICTIONAL-APP-1", version = draft.GetProperty("rowVersion").GetString() }, HttpStatusCode.UnprocessableEntity)));
        draft = await PostAsync(jordan, "/api/v1/obligations", new { key = "it-fictional-kx", title = "Fictional key establishment directive (test)", authority = "Fictional Review Board", contractBasis = "Fictional policy FP-1", effectiveFrom = "2027-01-01", fictional = true }, HttpStatusCode.Created);
        Assert.Equal((1, id), (draft.GetProperty("version").GetInt32(), draft.GetProperty("id").GetString()));
        Assert.Equal("approval_reference_required", Code(await PostAsync(riley, $"/api/v1/obligations/{id}/decisions", new { action = "approve", version = draft.GetProperty("rowVersion").GetString() }, HttpStatusCode.UnprocessableEntity)));
        var approved = await PostAsync(riley, $"/api/v1/obligations/{id}/decisions", new { action = "approve", approvalReference = "FICTIONAL-APP-1", version = draft.GetProperty("rowVersion").GetString() });
        Assert.Equal(("approved", "demo:review.west", "Fictional Review Board", "Fictional policy FP-1"), (approved.GetProperty("status").GetString(), approved.GetProperty("approvedBy").GetString(), approved.GetProperty("authority").GetString(), approved.GetProperty("contractBasis").GetString()));

        // Approval of the obligation does not confirm scope: the entry is still pending until someone decides it.
        var all = await ana.GetAsync("west", "/api/v1/obligations");
        Assert.Equal("pending", all.GetProperty("scope").EnumerateArray().First(s => s.GetProperty("id").GetString() == scopeId).GetProperty("status").GetString());
        Assert.Equal("reason_required", Code(await PostAsync(riley, $"/api/v1/obligations/scope/{scopeId}/decisions", new { decision = "confirmed", version = scope.GetProperty("version").GetString() }, HttpStatusCode.UnprocessableEntity)));
        var confirmed = await PostAsync(riley, $"/api/v1/obligations/scope/{scopeId}/decisions", new { decision = "confirmed", reason = "Payroll handles the covered data (synthetic).", version = scope.GetProperty("version").GetString() });
        Assert.Equal(("confirmed", "demo:review.west", "Payroll"), (confirmed.GetProperty("status").GetString(), confirmed.GetProperty("decidedBy").GetString(), confirmed.GetProperty("subjectName").GetString()));
        // A stale version is refused.
        Assert.Equal("stale_version", Code(await PostAsync(riley, $"/api/v1/obligations/scope/{scopeId}/decisions", new { decision = "notApplicable", reason = "x", version = scope.GetProperty("version").GetString() }, HttpStatusCode.Conflict)));

        // A change is a new version; approving it retires the one before. Version 1 is still on record, unedited.
        var v2 = await PostAsync(jordan, "/api/v1/obligations", new { key = "it-fictional-kx", title = "Fictional key establishment directive, revised (test)", authority = "Fictional Review Board", contractBasis = "Fictional policy FP-2", effectiveFrom = "2027-07-01", fictional = true }, HttpStatusCode.Created);
        Assert.Equal(2, v2.GetProperty("version").GetInt32());
        await PostAsync(riley, $"/api/v1/obligations/{v2.GetProperty("id").GetString()}/decisions", new { action = "approve", approvalReference = "FICTIONAL-APP-2", version = v2.GetProperty("rowVersion").GetString() });
        var versions = (await ana.GetAsync("west", "/api/v1/obligations")).GetProperty("items").EnumerateArray().Where(o => o.GetProperty("key").GetString() == "it-fictional-kx").ToDictionary(o => o.GetProperty("version").GetInt32());
        Assert.Equal(("retired", "Fictional policy FP-1", "2027-07-01"), (versions[1].GetProperty("status").GetString(), versions[1].GetProperty("contractBasis").GetString(), versions[1].GetProperty("effectiveTo").GetString()));
        Assert.Equal("approved", versions[2].GetProperty("status").GetString());
        // Another site has no view of it.
        Assert.Equal(0, (await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/obligations")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Responsibility_is_reassigned_from_a_date_and_the_earlier_owner_stays_on_record()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var hr = (await ServicesAsync(ana))["HR Portal"];
        var body = new { subjectKind = "service", subjectId = hr, responsibility = "technical", ownerName = "Sam Ortiz (synthetic)", escalationContact = "west-platform-leads@example.test", effectiveFrom = "2026-11-01T00:00:00Z", reason = "Technical lead named (synthetic)." };
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:audit.west")).SendAsync(HttpMethod.Post, "west", "/api/v1/responsibilities", JsonContent.Create(body))).StatusCode);
        Assert.Equal("reason_required", Code(await PostAsync(ana, "/api/v1/responsibilities", body with { reason = " " }, HttpStatusCode.UnprocessableEntity)));
        var first = await PostAsync(ana, "/api/v1/responsibilities", body, HttpStatusCode.Created);
        Assert.Equal(("technical", "demo:ana.west", "west-platform-leads@example.test"), (first.GetProperty("responsibility").GetString(), first.GetProperty("assignedBy").GetString(), first.GetProperty("escalationContact").GetString()));
        // A new owner cannot start before the current one did.
        Assert.Equal("invalid_effective_date", Code(await PostAsync(ana, "/api/v1/responsibilities", body with { ownerName = "Kim Lee (synthetic)", effectiveFrom = "2026-10-01T00:00:00Z" }, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("future_effective_date", Code(await PostAsync(ana, "/api/v1/responsibilities", body with { ownerName = "Kim Lee (synthetic)", effectiveFrom = "2099-01-01T00:00:00Z" }, HttpStatusCode.UnprocessableEntity)));
        await PostAsync(ana, "/api/v1/responsibilities", body with { ownerName = "Kim Lee (synthetic)", effectiveFrom = "2026-12-15T00:00:00Z", reason = "Handover (synthetic)." }, HttpStatusCode.Created);

        var history = (await ana.GetAsync("west", $"/api/v1/responsibilities?subjectKind=service&subjectId={hr}")).GetProperty("items").EnumerateArray().Where(a => a.GetProperty("responsibility").GetString() == "technical").ToList();
        Assert.Equal(2, history.Count);
        Assert.Equal(("Kim Lee (synthetic)", JsonValueKind.Null), (history[0].GetProperty("ownerName").GetString(), history[0].GetProperty("effectiveTo").ValueKind));
        Assert.Equal("Sam Ortiz (synthetic)", history[1].GetProperty("ownerName").GetString());
        Assert.Equal(DateTimeOffset.Parse("2026-12-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), history[1].GetProperty("effectiveTo").GetDateTimeOffset());
        // The service owner imported from the CMDB is a separate kind of responsibility and is untouched.
        Assert.Contains((await ana.GetAsync("west", $"/api/v1/responsibilities?subjectKind=service&subjectId={hr}")).GetProperty("items").EnumerateArray(), a => a.GetProperty("responsibility").GetString() == "service" && a.GetProperty("fromSource").GetBoolean());
    }

    [Fact]
    public async Task Slipping_a_prerequisite_moves_what_waits_for_it_and_never_the_target_dates()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        // HR Portal runs no product a supplier or owner made a statement about, so only forecasts and links decide its dates.
        var (payroll, hr) = ((await ServicesAsync(ana))["Payroll"], (await ServicesAsync(ana))["HR Portal"]);
        async Task<JsonElement> MilestoneAsync(string key, string track, string target, int days, string owner, string? service = null) =>
            await PostAsync(ana, "/api/v1/milestones", new { key, title = key + " (test)", track, targetDate = target, durationDays = days, ownerName = owner, serviceId = service }, HttpStatusCode.Created);
        var tls = await MilestoneAsync("it-tls-gateway", "tls", "2027-03-01", 0, "Dana Whitfield");
        var kx = await MilestoneAsync("it-kx-clients", "keyEstablishment", "2027-04-15", 20, "Sam Ortiz", hr);
        var sig = await MilestoneAsync("it-sig-chain", "signature", "2027-09-01", 30, "Kim Lee");
        var close = await MilestoneAsync("it-close-payroll", "serviceClosure", "2027-10-01", 0, "Dana Whitfield", payroll);
        string Id(JsonElement m) => m.GetProperty("id").GetString()!;
        await PostAsync(ana, $"/api/v1/milestones/{Id(kx)}/prerequisites", new { prerequisiteId = Id(tls), lagDays = 10 }, HttpStatusCode.Created);
        await PostAsync(ana, $"/api/v1/milestones/{Id(sig)}/prerequisites", new { prerequisiteId = Id(kx), lagDays = 0 }, HttpStatusCode.Created);
        Assert.Equal("dependency_cycle", Code(await PostAsync(ana, $"/api/v1/milestones/{Id(tls)}/prerequisites", new { prerequisiteId = Id(sig), lagDays = 0 }, HttpStatusCode.Conflict)));
        Assert.Equal("self_link", Code(await PostAsync(ana, $"/api/v1/milestones/{Id(tls)}/prerequisites", new { prerequisiteId = Id(tls), lagDays = 0 }, HttpStatusCode.UnprocessableEntity)));

        async Task<Dictionary<string, JsonElement>> ScheduleAsync() => (await ana.GetAsync("west", "/api/v1/milestones")).GetProperty("milestones").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!);
        var before = await ScheduleAsync();
        // 1 Mar + 10 days lag + 20 days work = 31 Mar, ahead of the 15 Apr forecast, so the forecast stands.
        Assert.Equal(("2027-04-15", 0), (before["it-kx-clients"].GetProperty("earliestDate").GetString(), before["it-kx-clients"].GetProperty("slipDays").GetInt32()));

        // Preview: the gateway work slips to 1 May. Nothing is saved.
        var preview = (await PostAsync(ana, $"/api/v1/milestones/{Id(tls)}/slip-preview", new { forecastDate = "2027-05-01" })).GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!);
        Assert.Equal(["it-kx-clients", "it-tls-gateway"], preview.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("2027-04-15", "2027-05-31", "Sam Ortiz", true), (preview["it-kx-clients"].GetProperty("earliestBefore").GetString(), preview["it-kx-clients"].GetProperty("earliestAfter").GetString(), preview["it-kx-clients"].GetProperty("ownerName").GetString(), preview["it-kx-clients"].GetProperty("lateAfter").GetBoolean()));
        Assert.Equal("2027-03-01", (await ScheduleAsync())["it-tls-gateway"].GetProperty("forecastDate").GetString());

        Assert.Equal("reason_required", Code(await SendAsync(ana, HttpMethod.Patch, $"/api/v1/milestones/{Id(tls)}", new { forecastDate = "2027-08-01", version = tls.GetProperty("version").GetString() }, HttpStatusCode.UnprocessableEntity)));
        var changed = await SendAsync(ana, HttpMethod.Patch, $"/api/v1/milestones/{Id(tls)}", new { forecastDate = "2027-08-01", reason = "Supplier release delayed (synthetic).", version = tls.GetProperty("version").GetString() }, HttpStatusCode.OK);
        Assert.Equal(3, changed.GetProperty("affected").GetArrayLength());
        var after = await ScheduleAsync();
        // Forecasts and earliest dates move; every target date is exactly where it was committed.
        Assert.Equal(("2027-03-01", "2027-08-01", 153), (after["it-tls-gateway"].GetProperty("targetDate").GetString(), after["it-tls-gateway"].GetProperty("earliestDate").GetString(), after["it-tls-gateway"].GetProperty("slipDays").GetInt32()));
        Assert.Equal(("2027-04-15", "2027-08-31", "it-tls-gateway"), (after["it-kx-clients"].GetProperty("targetDate").GetString(), after["it-kx-clients"].GetProperty("earliestDate").GetString(), after["it-kx-clients"].GetProperty("drivenBy").GetString()));
        Assert.Equal(("2027-09-01", "2027-09-30", "it-kx-clients"), (after["it-sig-chain"].GetProperty("targetDate").GetString(), after["it-sig-chain"].GetProperty("earliestDate").GetString(), after["it-sig-chain"].GetProperty("drivenBy").GetString()));
        // What sets each date is said in words: its own forecast, or the milestone it waits for. One on time gives no reason.
        Assert.Equal(("The forecast is Aug 1, 2027.", "Waits for it-tls-gateway (test), Aug 1, 2027 at the earliest.", JsonValueKind.Null),
            (after["it-tls-gateway"].GetProperty("lateBecause").GetString(), after["it-kx-clients"].GetProperty("lateBecause").GetString(), before["it-kx-clients"].GetProperty("lateBecause").ValueKind));
        Assert.Equal("stale_version", Code(await SendAsync(ana, HttpMethod.Patch, $"/api/v1/milestones/{Id(tls)}", new { forecastDate = "2027-08-02", reason = "x", version = tls.GetProperty("version").GetString() }, HttpStatusCode.Conflict)));

        // A dependency can be taken back, once, by someone who may write the plan. The change log keeps the removal.
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:exec.west")).SendAsync(HttpMethod.Delete, "west", $"/api/v1/milestones/{Id(sig)}/prerequisites/{Id(kx)}")).StatusCode);
        var freed = await ana.SendAsync(HttpMethod.Delete, "west", $"/api/v1/milestones/{Id(sig)}/prerequisites/{Id(kx)}");
        Assert.Equal(HttpStatusCode.OK, freed.StatusCode);
        Assert.Equal((0, "2027-09-01"), ((await ScheduleAsync())["it-sig-chain"].GetProperty("prerequisites").GetArrayLength(), (await ScheduleAsync())["it-sig-chain"].GetProperty("earliestDate").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await ana.SendAsync(HttpMethod.Delete, "west", $"/api/v1/milestones/{Id(sig)}/prerequisites/{Id(kx)}")).StatusCode);

        // TLS, key establishment and signature each keep their own schedule.
        var tracks = (await ana.GetAsync("west", "/api/v1/milestones")).GetProperty("tracks").EnumerateArray().ToDictionary(t => t.GetProperty("track").GetString()!);
        Assert.True(tracks["tls"].GetProperty("late").GetInt32() >= 1 && tracks["keyEstablishment"].GetProperty("late").GetInt32() >= 1);
        Assert.NotEqual(tracks["tls"].GetProperty("lastEarliestDate").GetString(), tracks["signature"].GetProperty("lastEarliestDate").GetString());

        // Work that waits for something unfinished cannot be marked done; a service cannot be closed while a segment has no customer or provider responsibility.
        Assert.Equal("prerequisite_open", Code(await SendAsync(ana, HttpMethod.Patch, $"/api/v1/milestones/{Id(kx)}", new { status = "done", version = after["it-kx-clients"].GetProperty("version").GetString() }, HttpStatusCode.Conflict)));
        var refusal = await SendAsync(ana, HttpMethod.Patch, $"/api/v1/milestones/{Id(close)}", new { status = "done", version = close.GetProperty("version").GetString() }, HttpStatusCode.Conflict);
        Assert.Equal("responsibility_unassigned", Code(refusal));
        Assert.False((await ana.GetAsync("west", $"/api/v1/services/{payroll}/responsibilities")).GetProperty("complete").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:exec.west")).SendAsync(HttpMethod.Post, "west", "/api/v1/milestones", JsonContent.Create(new { key = "x", title = "x", track = "tls", targetDate = "2027-01-01", durationDays = 0 }))).StatusCode);
    }

    [Fact]
    public async Task Marking_a_milestone_done_records_who_did_it_and_never_counts_as_evidence()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var hr = (await ServicesAsync(ana))["HR Portal"];
        async Task<JsonElement> DoneAsync(object create)
        {
            var m = await PostAsync(ana, "/api/v1/milestones", create, HttpStatusCode.Created);
            Assert.Equal(JsonValueKind.Null, m.GetProperty("completion").ValueKind);
            return (await SendAsync(ana, HttpMethod.Patch, "/api/v1/milestones/" + m.GetProperty("id").GetString(), new { status = "done", version = m.GetProperty("version").GetString() }, HttpStatusCode.OK)).GetProperty("milestone");
        }
        // No policy covers HR Portal, so nothing COVE holds can show that its clients moved.
        var done = await DoneAsync(new { key = "it-done-hr", title = "HR clients on a hybrid group (test)", track = "keyEstablishment", targetDate = "2027-06-30", durationDays = 0, ownerName = "nobody@nowhere", serviceId = hr });
        var completion = done.GetProperty("completion");
        Assert.Equal(("done", "none", "demo:ana.west"), (done.GetProperty("status").GetString(), completion.GetProperty("evidence").GetString(), completion.GetProperty("markedBy").GetString()));
        Assert.Contains("No evidence supports it", completion.GetProperty("statement").GetString(), StringComparison.Ordinal);
        Assert.NotEqual(0, completion.GetProperty("gaps").GetArrayLength());
        // Work that belongs to no service can still be finished; it is labeled the same way.
        Assert.Equal("none", (await DoneAsync(new { key = "it-done-other", title = "Board informed (test)", track = "other", targetDate = "2027-06-30", durationDays = 0 })).GetProperty("completion").GetProperty("evidence").GetString());
        var plan = PlanReader.Read(await (await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/plan/export")).Content.ReadAsByteArrayAsync());
        Assert.Contains("No evidence supports it", plan.Milestones.Single(m => m.Key == "it-done-hr").Completion, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_upgrade_shows_conflicting_windows_and_its_cost_is_counted_once()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var services = await ServicesAsync(ana);
        var (payroll, hr) = (services["Payroll"], services["HR Portal"]);
        var upgrade = await PostAsync(ana, "/api/v1/upgrades", new { key = "it-gateway-upgrade", title = "Gateway TLS library upgrade (test)", product = "Example Gateway", targetRelease = "9.0" }, HttpStatusCode.Created);
        var id = upgrade.GetProperty("id").GetString();
        await SendAsync(ana, HttpMethod.Put, $"/api/v1/upgrades/{id}/consumers", new { serviceId = payroll, windowStart = "2027-02-06T22:00:00Z", windowEnd = "2027-02-07T02:00:00Z" }, HttpStatusCode.OK);
        var conflicted = await SendAsync(ana, HttpMethod.Put, $"/api/v1/upgrades/{id}/consumers", new { serviceId = hr, windowStart = "2027-02-13T22:00:00Z", windowEnd = "2027-02-14T02:00:00Z" }, HttpStatusCode.OK);
        var conflict = Assert.Single(conflicted.GetProperty("conflicts").EnumerateArray());
        Assert.Equal(["HR Portal", "Payroll"], new[] { conflict.GetProperty("serviceA").GetString()!, conflict.GetProperty("serviceB").GetString()! }.Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, conflicted.GetProperty("commonWindowStart").ValueKind);
        Assert.Equal("invalid_window", Code(await SendAsync(ana, HttpMethod.Put, $"/api/v1/upgrades/{id}/consumers", new { serviceId = hr, windowStart = "2027-02-07T02:00:00Z", windowEnd = "2027-02-07T01:00:00Z" }, HttpStatusCode.UnprocessableEntity)));
        var aligned = await SendAsync(ana, HttpMethod.Put, $"/api/v1/upgrades/{id}/consumers", new { serviceId = hr, windowStart = "2027-02-06T23:00:00Z", windowEnd = "2027-02-07T03:00:00Z" }, HttpStatusCode.OK);
        Assert.Equal(0, aligned.GetProperty("conflicts").GetArrayLength());
        Assert.Equal((DateTimeOffset.Parse("2027-02-06T23:00:00Z", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse("2027-02-07T02:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            (aligned.GetProperty("commonWindowStart").GetDateTimeOffset(), aligned.GetProperty("commonWindowEnd").GetDateTimeOffset()));

        var totalsBefore = (await ana.GetAsync("west", "/api/v1/budget?from=2031-01&to=2031-12")).GetProperty("totals").GetArrayLength();
        Assert.Equal(0, totalsBefore);
        async Task<JsonElement> LineAsync(object body, HttpStatusCode expect = HttpStatusCode.Created) => await PostAsync(ana, "/api/v1/budget/lines", body, expect);
        await LineAsync(new { key = "it-up-labour", period = "2031-02", category = "labour", description = "Upgrade labour (test)", hours = 40, rate = 100, currency = "USD", upgradeId = id, basis = "Two engineers, one weekend (synthetic)." });
        await LineAsync(new { key = "it-up-license", period = "2031-02", category = "purchase", description = "Library license (test)", amount = 5000, currency = "USD", upgradeId = id });
        await LineAsync(new { key = "it-payroll-test", period = "2031-03", category = "labour", description = "Payroll client testing (test)", hours = 12.5, rate = 80, currency = "USD", serviceId = payroll });
        var extra = await LineAsync(new { key = "it-hr-misc", period = "2031-03", category = "purchase", description = "Withdrawn later (test)", amount = 700, currency = "USD", serviceId = hr });
        Assert.Equal("invalid_amount", Code(await LineAsync(new { key = "it-bad-1", period = "2031-02", category = "labour", description = "x", hours = 1, rate = 1, amount = 1, currency = "USD" }, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("shared_or_service", Code(await LineAsync(new { key = "it-bad-2", period = "2031-02", category = "purchase", description = "x", amount = 1, currency = "USD", upgradeId = id, serviceId = hr }, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("invalid_period", Code(await LineAsync(new { key = "it-bad-3", period = "2031-13", category = "purchase", description = "x", amount = 1, currency = "USD" }, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("already_exists", Code(await LineAsync(new { key = "it-up-license", period = "2031-02", category = "purchase", description = "again", amount = 1, currency = "USD" }, HttpStatusCode.Conflict)));
        await PostAsync(ana, $"/api/v1/budget/lines/{extra.GetProperty("id").GetString()}/withdraw", new { reason = "Not needed (synthetic)." });

        var budget = await ana.GetAsync("west", "/api/v1/budget?from=2031-01&to=2031-12");
        var total = Assert.Single(budget.GetProperty("totals").EnumerateArray());
        // 40 h × 100 + 5000 for the upgrade, once; 12.5 h × 80 for Payroll. The withdrawn line is out.
        Assert.Equal((10000m, 5000m, 5000m, 52.5m), (total.GetProperty("total").GetDecimal(), total.GetProperty("labour").GetDecimal(), total.GetProperty("purchases").GetDecimal(), total.GetProperty("hours").GetDecimal()));
        var periods = budget.GetProperty("periods").EnumerateArray().ToDictionary(p => p.GetProperty("period").GetString()!, p => p.GetProperty("total").GetDecimal());
        Assert.Equal((9000m, 1000m), (periods["2031-02"], periods["2031-03"]));
        var perService = budget.GetProperty("services").EnumerateArray().ToDictionary(s => s.GetProperty("serviceName").GetString()!);
        // Both consumers see the shared cost, but it is not added to either: the per-service direct figures sum to less than the total.
        Assert.Equal((1000m, 9000m), (perService["Payroll"].GetProperty("direct").GetDecimal(), perService["Payroll"].GetProperty("shared").GetDecimal()));
        Assert.Equal((0m, 9000m), (perService["HR Portal"].GetProperty("direct").GetDecimal(), perService["HR Portal"].GetProperty("shared").GetDecimal()));
        Assert.Equal(1000m, perService.Values.Sum(s => s.GetProperty("direct").GetDecimal()));
        Assert.Equal(3, budget.GetProperty("lines").GetArrayLength());
        Assert.Equal(4, (await ana.GetAsync("west", "/api/v1/budget?from=2031-01&to=2031-12&includeWithdrawn=true")).GetProperty("lines").GetArrayLength());
    }

    [Fact]
    public async Task Notices_reach_only_their_recipient_and_a_retry_sends_nothing_twice()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var sink = fx.Factory.Services.GetRequiredService<Cove.Data.Planning.MockNoticeSink>();
        await PostAsync(ana, "/api/v1/milestones", new { key = "it-notice-due", title = "Due soon (test)", track = "other", targetDate = "2026-12-10", durationDays = 0, ownerName = "demo:owner.west" }, HttpStatusCode.Created);
        await PostAsync(ana, "/api/v1/milestones", new { key = "it-notice-nobody", title = "Nobody owns this (test)", track = "other", targetDate = "2026-12-05", durationDays = 0 }, HttpStatusCode.Created);
        var before = sink.Delivered.Count(d => d.DedupeKey.Contains("it-notice-", StringComparison.Ordinal));

        // The channel is down: the notice is recorded as failed and nothing was sent.
        sink.FailNext(1000);
        var down = await PostAsync(ana, "/api/v1/notices/run?asOf=2026-12-01&dueWithinDays=14", new { });
        Assert.True(down.GetProperty("raised").GetInt32() >= 2 && down.GetProperty("failed").GetInt32() >= 1 && down.GetProperty("delivered").GetInt32() == 0, down.ToString());
        Assert.Equal(before, sink.Delivered.Count(d => d.DedupeKey.Contains("it-notice-", StringComparison.Ordinal)));
        async Task<JsonElement> NoticeAsync(string key) => (await ana.GetAsync("west", "/api/v1/notices")).GetProperty("items").EnumerateArray().First(n => n.GetProperty("subjectKey").GetString() == key);
        Assert.Equal(("failed", 1, "demo:owner.west"), ((await NoticeAsync("it-notice-due")).GetProperty("status").GetString(), (await NoticeAsync("it-notice-due")).GetProperty("attempts").GetInt32(), (await NoticeAsync("it-notice-due")).GetProperty("recipient").GetString()));
        // A subject with no owner is reported as such; it is not retried as if the channel were at fault.
        Assert.Equal("undeliverable", (await NoticeAsync("it-notice-nobody")).GetProperty("status").GetString());

        // The channel is back: the same run raises nothing new and delivers once.
        sink.FailNext(0);
        var up = await PostAsync(ana, "/api/v1/notices/run?asOf=2026-12-01&dueWithinDays=14", new { });
        Assert.Equal(0, up.GetProperty("raised").GetInt32());
        Assert.True(up.GetProperty("delivered").GetInt32() >= 1);
        Assert.Equal(("delivered", 2), ((await NoticeAsync("it-notice-due")).GetProperty("status").GetString(), (await NoticeAsync("it-notice-due")).GetProperty("attempts").GetInt32()));
        var sent = Assert.Single(sink.Delivered, d => d.DedupeKey.Contains("it-notice-due", StringComparison.Ordinal));
        Assert.Equal(("demo:owner.west", new DateOnly(2026, 12, 10)), (sent.Recipient, sent.DueDate));

        // Running again, and again on a later day of the same period, has no further effect.
        var calls = sink.Calls;
        var again = await PostAsync(ana, "/api/v1/notices/run?asOf=2026-12-02&dueWithinDays=14", new { });
        Assert.Equal((0, 0, 0), (again.GetProperty("raised").GetInt32(), again.GetProperty("delivered").GetInt32(), again.GetProperty("failed").GetInt32()));
        Assert.Equal(calls, sink.Calls);
        Assert.Single(sink.Delivered, d => d.DedupeKey.Contains("it-notice-due", StringComparison.Ordinal));
        // Even a send the sink has already taken (as after a crash before it was recorded) is not delivered a second time.
        Assert.False(await sink.SendAsync(sent, CancellationToken.None));

        // Scope: the owner sees only what is addressed to them; an executive sees nothing addressed to others; East sees none of it.
        var dana = (await (await fx.SignInAsync("demo:owner.west")).GetAsync("west", "/api/v1/notices?mine=true")).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(dana, n => n.GetProperty("subjectKey").GetString() == "it-notice-due");
        Assert.All(dana, n => Assert.Equal("demo:owner.west", n.GetProperty("recipient").GetString()));
        Assert.Equal(0, (await (await fx.SignInAsync("demo:exec.west")).GetAsync("west", "/api/v1/notices")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/notices")).GetProperty("total").GetInt32());
        Assert.DoesNotContain(sink.Delivered, d => d.Recipient != "demo:owner.west" && d.DedupeKey.Contains("it-notice-due", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_exported_plan_rebuilds_a_service_view_without_the_database()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var payroll = (await ServicesAsync(ana))["Payroll"];
        await PostAsync(ana, "/api/v1/milestones", new { key = "it-export-kx", title = "Payroll clients on hybrid key establishment (test)", track = "keyEstablishment", targetDate = "2027-06-30", durationDays = 0, ownerName = "Dana Whitfield", serviceId = payroll }, HttpStatusCode.Created);

        Assert.Equal(403, await (await fx.SignInAsync("demo:exec.west")).StatusAsync("west", "/api/v1/plan/export"));
        var response = await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/plan/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var text = System.Text.Encoding.UTF8.GetString(bytes);

        // Read with the standalone reader only: no API call, no database identifier.
        var plan = PlanReader.Read(bytes);
        Assert.Equal("west", plan.Site);
        Assert.True(plan.Synthetic, "The demo's plan must say its data is synthetic.");
        Assert.Contains(plan.ChangeLog, c => c.SubjectKind == "milestone" && c.Field == "created");
        var view = PlanReader.ServiceView(plan, "Payroll");
        Assert.NotNull(view);
        Assert.StartsWith("west-cmdb:", view.Ref, StringComparison.Ordinal);
        Assert.DoesNotContain(payroll, text, StringComparison.OrdinalIgnoreCase);

        // The rebuilt path is the path the service page shows, segment for segment.
        var api = await ana.GetAsync("west", $"/api/v1/services/{payroll}?{W}");
        var segments = api.GetProperty("segments").EnumerateArray().OrderBy(s => s.GetProperty("sequence").GetInt32()).ToList();
        Assert.Equal(segments.Select(s => s.GetProperty("name").GetString()), view.Path.Select(s => s.Name));
        Assert.Equal(segments.Select(s => s.GetProperty("sequence").GetInt32()), view.Path.Select(s => s.Sequence));
        Assert.All(view.Path, s => Assert.Contains("/", s.Target, StringComparison.Ordinal));
        Assert.Equal(api.GetProperty("owner").GetProperty("name").GetString(), view.Owner);
        Assert.Contains(view.Milestones, m => m.Key == "it-export-kx" && m.TargetDate == new DateOnly(2027, 6, 30));
        // Gaps are stated in the document, and the change log travels with it.
        Assert.Equal(view.Path.Where(s => s.Customer is null || s.Provider is null).Select(s => s.Name), view.UnassignedSegments);
        Assert.Contains(plan.ChangeLog, c => c.SubjectKind == "milestone" && c.SubjectKey == "it-export-kx" && c.By == "demo:ana.west");
        Assert.Equal(plan.Links.Count, plan.Links.Select(l => (l.Prerequisite, l.Dependent)).Distinct().Count());
        Assert.All(plan.Links, l => Assert.Contains(plan.Milestones, m => m.Key == l.Prerequisite));

        // East's plan carries nothing from West.
        var east = await fx.SignInAsync("demo:eli.east");
        var eastPlan = PlanReader.Read(await (await east.SendAsync(HttpMethod.Get, "east", "/api/v1/plan/export")).Content.ReadAsByteArrayAsync());
        Assert.Equal("east", eastPlan.Site);
        Assert.DoesNotContain(eastPlan.Services, s => s.Name == "Payroll");
        Assert.DoesNotContain(eastPlan.Milestones, m => m.Key.StartsWith("it-", StringComparison.Ordinal));
    }
}
