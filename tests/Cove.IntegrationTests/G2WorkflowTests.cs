using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>Gate G2 acceptance against the real API, worker and PostgreSQL, using only synthetic fixtures.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G2WorkflowTests(CoveFixture fx)
{
    private const string W = CoveFixture.Window;
    private const string ChangeAt = "2026-12-02T08:00:00Z";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expect, $"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri?.PathAndQuery} -> {(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage r, HttpStatusCode expect)
    {
        var body = await JsonAsync(r, expect);
        return body.GetProperty("code").GetString()!;
    }

    private static Task<HttpResponseMessage> PostAsync(CoveClient c, string path, object body) => c.SendAsync(HttpMethod.Post, "west", path, JsonContent.Create(body));

    private async Task IngestFactsAsync(CoveClient c)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = "west-facts" })), "manifest" },
            { new ByteArrayContent(File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json"))), "file", "facts.json" },
        };
        var run = await JsonAsync(await c.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/facts", form), HttpStatusCode.Accepted);
        Assert.Equal("succeeded", await c.WaitAsync("west", run.GetProperty("id").GetString()!));
    }

    private JsonElement Expected() => JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "expected.json"))).RootElement.GetProperty("g2");

    private static async Task<JsonElement> TransitionAsync(CoveClient c, string workItem, object body, HttpStatusCode expect = HttpStatusCode.OK) =>
        await JsonAsync(await PostAsync(c, $"/api/v1/work-items/{workItem}/transitions", body), expect);

    private static async Task<string> VersionAsync(CoveClient c, string workItem) => (await c.GetAsync("west", "/api/v1/work-items/" + workItem)).GetProperty("version").GetString()!;

    [Fact]
    public async Task Coverage_and_capability_match_the_expected_manifest()
    {
        var expected = Expected();
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var riley = await fx.SignInAsync("demo:review.west");

        await ops.ImportFileAsync("west", "west-nessus", "west/west-weekly-tls.nessus");
        // The dedicated route takes the same multipart upload and refuses a source of another kind.
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = "west-nessus" })), "manifest" },
            { new ByteArrayContent(File.ReadAllBytes(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "west-legacy-tls.nessus"))), "file", "west-legacy-tls.nessus" },
        };
        var accepted = await JsonAsync(await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/nessus", form), HttpStatusCode.Accepted);
        Assert.Equal("succeeded", await ops.WaitAsync("west", accepted.GetProperty("id").GetString()!));
        var wrong = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = "west-cmdb" })), "manifest" },
            { new ByteArrayContent([1]), "file", "x.nessus" },
        };
        Assert.Equal("unknown_source", await CodeAsync(await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/nessus", wrong), HttpStatusCode.UnprocessableEntity));

        // Before the exclusion is approved, all ten systems are eligible.
        var before = await ana.GetAsync("west", "/api/v1/coverage?" + W);
        Assert.Equal(10, before.GetProperty("population").GetInt32());
        var lab = before.GetProperty("systems").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Training Lab");
        if (!lab.GetProperty("excluded").GetBoolean())
        {
            Assert.Equal(10, before.GetProperty("eligible").GetInt32());
            object Ask(int days) => new { systemId = lab.GetProperty("id").GetString(), reason = "Isolated training environment (synthetic).", expiresAt = DateTimeOffset.UtcNow.AddDays(days).ToString("O") };
            Assert.Equal("expiry_too_far", await CodeAsync(await PostAsync(ana, "/api/v1/scope/exclusions", Ask(400)), HttpStatusCode.UnprocessableEntity));
            var request = await JsonAsync(await PostAsync(ana, "/api/v1/scope/exclusions", Ask(300)), HttpStatusCode.Created);
            var id = request.GetProperty("id").GetString();
            // The requester cannot approve their own exclusion, and approval needs the entitlement.
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ana, $"/api/v1/scope/exclusions/{id}/decisions", new { decision = "approve", approvalReference = "X", version = request.GetProperty("version").GetString() })).StatusCode);
            Assert.Equal("approval_reference_required", await CodeAsync(await PostAsync(riley, $"/api/v1/scope/exclusions/{id}/decisions", new { decision = "approve", version = request.GetProperty("version").GetString() }), HttpStatusCode.UnprocessableEntity));
            await JsonAsync(await PostAsync(riley, $"/api/v1/scope/exclusions/{id}/decisions", new { decision = "approve", approvalReference = expected.GetProperty("exclusion").GetProperty("approvalReference").GetString(), version = request.GetProperty("version").GetString() }));
        }

        var coverage = await ana.GetAsync("west", "/api/v1/coverage?" + W);
        var c = expected.GetProperty("coverage");
        foreach (var name in new[] { "population", "excluded", "eligible", "full", "partial", "stale", "unseen" })
            Assert.True(c.GetProperty(name).GetInt32() == coverage.GetProperty(name).GetInt32(), $"coverage.{name}: expected {c.GetProperty(name)} got {coverage.GetProperty(name)}; {coverage}");
        // 5 of 9 eligible systems are fully covered -> 55.6%.
        Assert.Equal(5.0 / 9, coverage.GetProperty("fullCoverage").GetProperty("rate").GetDouble(), 3);
        foreach (var s in c.GetProperty("bySystem").EnumerateObject())
            Assert.Equal(s.Value.GetString(), coverage.GetProperty("systems").EnumerateArray().First(x => x.GetProperty("name").GetString() == s.Name).GetProperty("status").GetString());
        var payroll = coverage.GetProperty("systems").EnumerateArray().First(x => x.GetProperty("name").GetString() == "Payroll");
        Assert.Contains(payroll.GetProperty("gaps").EnumerateArray(), g => g.GetString()!.Contains("Gateway", StringComparison.Ordinal));

        var capability = await ana.GetAsync("west", "/api/v1/capability?" + W);
        var k = expected.GetProperty("capability");
        Assert.Equal((k.GetProperty("offered").GetInt32(), k.GetProperty("negative").GetInt32(), k.GetProperty("untested").GetInt32(), k.GetProperty("eligible").GetInt32()),
            (capability.GetProperty("offered").GetInt32(), capability.GetProperty("negative").GetInt32(), capability.GetProperty("untested").GetInt32(), capability.GetProperty("total").GetInt32()));
        Assert.Equal(0.5, capability.GetProperty("offeredRate").GetProperty("rate").GetDouble(), 3);
        foreach (var e in k.GetProperty("byEndpoint").EnumerateObject())
            Assert.Equal(e.Value.GetString(), capability.GetProperty("endpoints").EnumerateArray().First(x => x.GetProperty("hostname").GetString() == e.Name).GetProperty("status").GetString());

        // The best method an endpoint offers is named by its standing; nothing offered, nothing named.
        foreach (var e in capability.GetProperty("endpoints").EnumerateArray())
            Assert.Equal(e.GetProperty("status").GetString() == "offered" ? "nist" : null, e.GetProperty("standard").GetString());

        // When the approved exclusion lapses it stops applying by itself and the system is back in the eligible population.
        await using (var sql = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await sql.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE \"ScopeExclusions\" SET \"ExpiresAt\" = now() - interval '1 minute' WHERE \"Status\" = 'approved' AND \"SiteId\" = (SELECT \"Id\" FROM \"Sites\" WHERE \"Code\" = 'west')", sql);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        await ana.GetAsync("west", "/api/v1/findings"); // any read of findings or exceptions runs the expiry sweep; the worker runs it on a timer
        Assert.Contains((await ana.GetAsync("west", "/api/v1/scope/exclusions")).GetProperty("items").EnumerateArray(), e => e.GetProperty("status").GetString() == "expired");
        // Dated scope: it was in force on the day the window ends, so that day's figures keep it; as of now it no longer applies.
        var thatDay = await ana.GetAsync("west", "/api/v1/coverage?" + W);
        Assert.Equal((1, 9), (thatDay.GetProperty("excluded").GetInt32(), thatDay.GetProperty("eligible").GetInt32()));
        var today = await ana.GetAsync("west", "/api/v1/coverage");
        Assert.Equal((10, 0, 10), (today.GetProperty("population").GetInt32(), today.GetProperty("excluded").GetInt32(), today.GetProperty("eligible").GetInt32()));

        // An executive sees the numbers without per-endpoint evidence; East sees none of West's systems.
        var exec = await fx.SignInAsync("demo:exec.west");
        var summary = await exec.GetAsync("west", "/api/v1/capability?" + W);
        Assert.All(summary.GetProperty("endpoints").EnumerateArray(), e => Assert.Equal(0, e.GetProperty("evidence").GetArrayLength()));
        var eli = await fx.SignInAsync("demo:eli.east");
        var east = await eli.GetAsync("east", "/api/v1/coverage?" + W);
        Assert.DoesNotContain(east.GetProperty("systems").EnumerateArray(), s => s.GetProperty("name").GetString() == "Payroll");
    }

    [Fact]
    public async Task Payroll_baseline_change_and_regression()
    {
        var expected = Expected();
        var policy = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "policy-fictional.json"))).RootElement;
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var dana = await fx.SignInAsync("demo:owner.west");
        var riley = await fx.SignInAsync("demo:review.west");
        var jordan = await fx.SignInAsync("demo:steward.west");
        var exec = await fx.SignInAsync("demo:exec.west");

        // ---- Policy: drafted by the steward, approved and activated by a reviewer ----
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ana, "/api/v1/policies", policy)).StatusCode);
        var profile = await JsonAsync(await PostAsync(jordan, "/api/v1/policies", policy), HttpStatusCode.Created);
        Assert.True(profile.GetProperty("fictional").GetBoolean());
        var draft = profile.GetProperty("versions").EnumerateArray().First(v => v.GetProperty("status").GetString() == "draft");
        var versionId = draft.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(jordan, $"/api/v1/policies/{versionId}/approve", new { version = draft.GetProperty("version").GetString() })).StatusCode);
        // A draft cannot be evaluated for real.
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(ana, $"/api/v1/policies/{versionId}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" })).StatusCode);
        var approved = await JsonAsync(await PostAsync(riley, $"/api/v1/policies/{versionId}/approve", new { version = draft.GetProperty("version").GetString() }));
        Assert.Equal("stale_version", await CodeAsync(await PostAsync(riley, $"/api/v1/policies/{versionId}/activate", new { version = draft.GetProperty("version").GetString() }), HttpStatusCode.Conflict));
        await JsonAsync(await PostAsync(riley, $"/api/v1/policies/{versionId}/activate", new { version = approved.GetProperty("version").GetString(), effectiveFrom = "2026-11-01T00:00:00Z" }));

        // ---- Baseline A ----
        var evaluation = await JsonAsync(await PostAsync(ana, $"/api/v1/policies/{versionId}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }));
        var results = evaluation.GetProperty("assessments").EnumerateArray().ToLookup(a => a.GetProperty("ruleKey").GetString()!, a => a.GetProperty("result").GetString());
        Assert.Equal(["fail"], results["kx-clients"]);
        // No authentication evidence exists on either segment: that is insufficient evidence, never a pass, and raises no finding.
        Assert.Equal(["insufficientEvidence", "insufficientEvidence"], results["auth-server"]);

        Assert.Equal(403, await exec.StatusAsync("west", "/api/v1/findings"));
        var findings = await ana.GetAsync("west", "/api/v1/findings");
        Assert.Equal(1, findings.GetProperty("total").GetInt32());
        var finding = findings.GetProperty("items")[0];
        var fid = finding.GetProperty("publicId").GetString()!;
        Assert.Equal(("open", "fail", "keyEstablishment", "Payroll"), (finding.GetProperty("status").GetString(), finding.GetProperty("currentResult").GetString(), finding.GetProperty("purpose").GetString(), finding.GetProperty("serviceName").GetString()));
        Assert.Equal("Dana Whitfield", finding.GetProperty("owner").GetProperty("name").GetString());
        var detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Contains("OpenJDK|17.0.9", detail.GetProperty("nextAction").GetProperty("impactedVersions").EnumerateArray().Select(v => v.GetString()));
        // The machines whose software chose the method the rule does not accept, so that nobody has to open the connections one by one.
        var machines = detail.GetProperty("machines").EnumerateArray().Select(m => (m.GetProperty("name").GetString(), m.GetProperty("role").GetString(), m.GetProperty("release").GetString())).ToList();
        Assert.Contains(machines, m => m.Item2 == "client" && m.Item3 == "OpenJDK|17.0.9");
        Assert.Equal(machines.Count, detail.GetProperty("machineCount").GetInt32());
        Assert.Contains(machines[0].Item1!, detail.GetProperty("ticket").GetProperty("body").GetString());
        // Evaluating the same window again does not raise a second finding.
        await JsonAsync(await PostAsync(ana, $"/api/v1/policies/{versionId}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }));
        Assert.Equal(1, (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("total").GetInt32());
        // Findings stay inside their site.
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(0, (await eli.GetAsync("east", "/api/v1/findings")).GetProperty("total").GetInt32());
        Assert.Equal(404, await eli.StatusAsync("east", "/api/v1/findings/" + fid));

        // ---- Ordering: an override is attributed, dated and reversible, and the published factors stay visible ----
        Assert.Equal(JsonValueKind.Null, finding.GetProperty("priority").GetProperty("override").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(await fx.SignInAsync("demo:audit.west"), $"/api/v1/findings/{fid}/priority-override", new { placement = "last", reason = "x" })).StatusCode);
        await JsonAsync(await PostAsync(ana, $"/api/v1/findings/{fid}/priority-override", new { placement = "last" }), HttpStatusCode.UnprocessableEntity);
        await JsonAsync(await PostAsync(ana, $"/api/v1/findings/{fid}/priority-override", new { placement = "middle", reason = "x" }), HttpStatusCode.UnprocessableEntity);
        await JsonAsync(await PostAsync(ana, $"/api/v1/findings/{fid}/priority-override", new { placement = "last", reason = "Waiting for the supplier release (synthetic).", reviewDate = "2027-01-15" }), HttpStatusCode.Created);
        var replaced = await JsonAsync(await PostAsync(ana, $"/api/v1/findings/{fid}/priority-override", new { placement = "first", reason = "Audit request (synthetic)." }), HttpStatusCode.Created);
        var overridden = (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("items")[0].GetProperty("priority");
        Assert.Equal(("first", "Audit request (synthetic).", "demo:ana.west"), (overridden.GetProperty("override").GetProperty("placement").GetString(), overridden.GetProperty("override").GetProperty("reason").GetString(), overridden.GetProperty("override").GetProperty("decidedBy").GetString()));
        Assert.Equal(6, overridden.GetProperty("factors").GetArrayLength());
        await JsonAsync(await PostAsync(ana, $"/api/v1/priority-overrides/{replaced.GetProperty("id").GetString()}/end", new { reason = "Request withdrawn (synthetic)." }), HttpStatusCode.OK);
        await JsonAsync(await PostAsync(ana, $"/api/v1/priority-overrides/{replaced.GetProperty("id").GetString()}/end", new { reason = "again" }), HttpStatusCode.Conflict);
        Assert.Equal(JsonValueKind.Null, (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("items")[0].GetProperty("priority").GetProperty("override").ValueKind);

        // ---- Work: one item per finding, however often it is requested ----
        var first = await PostAsync(dana, $"/api/v1/findings/{fid}/work-items", new { type = "configurationChange", title = "Enable the hybrid group on Java 17 payroll clients", requestKey = "it-payroll-1" });
        var second = await PostAsync(ana, $"/api/v1/findings/{fid}/work-items", new { type = "investigation", requestKey = "it-payroll-2" });
        var item = await JsonAsync(first, HttpStatusCode.Created);
        var again = await JsonAsync(second);
        var wid = item.GetProperty("publicId").GetString()!;
        Assert.Equal(wid, again.GetProperty("publicId").GetString());
        Assert.Equal(1, (await ana.GetAsync("west", "/api/v1/work-items")).GetProperty("total").GetInt32());

        Assert.Equal("version_required", await CodeAsync(await PostAsync(dana, $"/api/v1/work-items/{wid}/transitions", new { to = "assigned", assignee = "demo:owner.west", dueDate = "2027-01-15" }), HttpStatusCode.UnprocessableEntity));
        var stale = await VersionAsync(dana, wid);
        await TransitionAsync(dana, wid, new { to = "assigned", assignee = "demo:owner.west", assigneeName = "Dana Whitfield", dueDate = "2027-01-15", version = stale });
        // Two people acting on the same version: the second is told to re-read.
        Assert.Equal("stale_version", (await TransitionAsync(ana, wid, new { to = "inProgress", version = stale }, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        await TransitionAsync(dana, wid, new { to = "inProgress", version = await VersionAsync(dana, wid) });
        Assert.Equal("invalid_transition", (await TransitionAsync(dana, wid, new { to = "verifiedClosed", version = await VersionAsync(dana, wid) }, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.Equal("change_reference_required", (await TransitionAsync(dana, wid, new { to = "awaitingVerification", version = await VersionAsync(dana, wid) }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        await TransitionAsync(dana, wid, new { to = "awaitingVerification", changeReference = "CHG-FICTIONAL-0042", changeRecordedAt = ChangeAt, version = await VersionAsync(dana, wid) });

        // ---- Verification needs a different, authorized person and evidence collected after the change ----
        Assert.Equal("not_authorized_to_verify", (await TransitionAsync(dana, wid, new { to = "verifiedClosed", version = await VersionAsync(dana, wid) }, HttpStatusCode.Forbidden)).GetProperty("code").GetString());
        Assert.Equal("stale_evidence", (await TransitionAsync(riley, wid, new { to = "verifiedClosed", version = await VersionAsync(riley, wid) }, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.Equal("awaitingVerification", (await ana.GetAsync("west", "/api/v1/findings/" + fid)).GetProperty("summary").GetProperty("status").GetString());

        // ---- Change B: three fresh endpoint-confirmed hybrid flows after the recorded change ----
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-change-b.jsonl");
        var closed = await TransitionAsync(riley, wid, new { to = "verifiedClosed", note = "Three confirmed hybrid selections after CHG-FICTIONAL-0042.", version = await VersionAsync(riley, wid) });
        Assert.Equal(("verifiedClosed", "demo:review.west", "demo:owner.west"), (closed.GetProperty("status").GetString(), closed.GetProperty("verifiedBy").GetString(), closed.GetProperty("implementer").GetString()));
        // A milestone marked done is backed by evidence only for the segment that was verified.
        var services = (await ana.GetAsync("west", "/api/v1/services?" + W)).GetProperty("items").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("id").GetString()!);
        async Task<JsonElement> MilestoneAsync(string key) => (await ana.GetAsync("west", "/api/v1/milestones")).GetProperty("milestones").EnumerateArray().First(m => m.GetProperty("key").GetString() == key);
        async Task<JsonElement> PlanAsync(string key) => await JsonAsync(await PostAsync(ana, "/api/v1/milestones", new { key, title = key + " (test)", track = "keyEstablishment", targetDate = "2027-04-15", durationDays = 0, serviceId = services["Payroll"] }), HttpStatusCode.Created);
        var marked = await PlanAsync("it-g2-done");
        await JsonAsync(await ana.SendAsync(HttpMethod.Patch, "west", "/api/v1/milestones/" + marked.GetProperty("id").GetString(), JsonContent.Create(new { status = "done", version = marked.GetProperty("version").GetString() })));
        var completion = (await MilestoneAsync("it-g2-done")).GetProperty("completion");
        Assert.Equal("partial", completion.GetProperty("evidence").GetString());
        Assert.Contains("Clients → gateway", completion.GetProperty("statement").GetString(), StringComparison.Ordinal);
        Assert.Contains(completion.GetProperty("gaps").EnumerateArray(), g => g.GetString()!.StartsWith("Gateway → backend: no traffic has been observed", StringComparison.Ordinal));
        // A target after the deadline of the rule the milestone serves is said to be late for it.
        Assert.Contains((await PlanAsync("it-g2-late")).GetProperty("warnings").EnumerateArray(), w => w.GetString() == "The target date is 15 days after the policy deadline of Mar 31, 2027.");

        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal(("verifiedClosed", "pass"), (detail.GetProperty("summary").GetProperty("status").GetString(), detail.GetProperty("summary").GetProperty("currentResult").GetString()));
        // The database itself refuses a closure verified by the implementer.
        await using (var sql = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await sql.OpenAsync();
            // An administrator is outside row-level security, so the statement names the site.
            await using var cmd = new NpgsqlCommand("UPDATE \"WorkItems\" SET \"VerifiedBy\" = \"Implementer\" WHERE \"Status\" = 'verifiedClosed' AND \"SiteId\" = (SELECT \"Id\" FROM \"Sites\" WHERE \"Code\" = 'west')", sql);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("CK_WorkItems_VerifierIsNotImplementer", ex.Message, StringComparison.Ordinal);
        }

        // ---- Late evidence from before the change is history, not a regression ----
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-late-before-change.jsonl");
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal("verifiedClosed", detail.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal(0, detail.GetProperty("summary").GetProperty("reopenCount").GetInt32());
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("kind").GetString() == "lateEvidence");

        // ---- Regression C: a confirmed classical selection after closure reopens the same finding and work item ----
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-regression-c.jsonl");
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal(("open", "fail", 1), (detail.GetProperty("summary").GetProperty("status").GetString(), detail.GetProperty("summary").GetProperty("currentResult").GetString(), detail.GetProperty("summary").GetProperty("reopenCount").GetInt32()));
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("kind").GetString() == "reopened");
        Assert.Equal(wid, detail.GetProperty("summary").GetProperty("workItem").GetProperty("publicId").GetString());
        Assert.Equal("open", (await ana.GetAsync("west", "/api/v1/work-items/" + wid)).GetProperty("status").GetString());

        Assert.Equal("contradicted", (await MilestoneAsync("it-g2-done")).GetProperty("completion").GetProperty("evidence").GetString());

        // The window of the regression holds no good client; the releases that work are known from the whole segment.
        Assert.Equal(["OpenJDK|21.0.5"], detail.GetProperty("nextAction").GetProperty("knownGoodVersions").EnumerateArray().Select(v => v.GetString()));
        // Checking a day before the recorded change again is history: the finding keeps citing the regression.
        var current = detail.GetProperty("summary");
        await JsonAsync(await PostAsync(ana, $"/api/v1/policies/{versionId}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }));
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal((current.GetProperty("supportingCount").GetInt32(), current.GetProperty("lastAssessedAt").GetString()), (detail.GetProperty("summary").GetProperty("supportingCount").GetInt32(), detail.GetProperty("summary").GetProperty("lastAssessedAt").GetString()));

        // Owner statements reach the finding and its work item: the designated end date, the supplier's promise and the dates that do not fit.
        await IngestFactsAsync(ops);
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal("2041-12-31", detail.GetProperty("summary").GetProperty("priority").GetProperty("factors").EnumerateArray().First(f => f.GetProperty("factor").GetString() == "longLivedSensitivity").GetProperty("value").GetString());
        Assert.Equal(("2027-01-15", "2027-03-31"), (detail.GetProperty("summary").GetProperty("deadline").GetString(), detail.GetProperty("summary").GetProperty("policyDeadline").GetString()));
        var held = await ana.GetAsync("west", "/api/v1/work-items/" + wid);
        Assert.Equal(JsonValueKind.Null, held.GetProperty("blockers").ValueKind);
        Assert.Contains(held.GetProperty("constraints").EnumerateArray(), c => c.GetProperty("targetRelease").GetString() == "5.0.0" && c.GetProperty("committedDate").GetString() == "2027-03-31" && c.GetProperty("devices")[0].GetString() == "ws-011");
        Assert.Contains(held.GetProperty("dateWarnings").EnumerateArray(), w => w.GetString()!.Contains("promises release 5.0.0 of Payroll Client for Mar 31, 2027, after the due date of Jan 15, 2027", StringComparison.Ordinal));
        Assert.Contains(held.GetProperty("dateWarnings").EnumerateArray(), w => w.GetString()!.Contains("it-g2-late", StringComparison.Ordinal));

        // Importing the same file again changes nothing: no second finding, no second reopening, no second work item.
        var repeat = await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-regression-c.jsonl");
        Assert.Equal(0, repeat.GetProperty("counts").GetProperty("accepted").GetInt32());
        Assert.Equal(1, (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await ana.GetAsync("west", "/api/v1/findings/" + fid)).GetProperty("summary").GetProperty("reopenCount").GetInt32());
        Assert.Equal(1, (await ana.GetAsync("west", "/api/v1/work-items")).GetProperty("total").GetInt32());
        Assert.True(expected.GetProperty("regressionC").GetProperty("reopens").GetBoolean());

        // ---- Exception: requested with an expiry, decided by someone else with the entitlement; the finding stays visible ----
        var findingId = detail.GetProperty("summary").GetProperty("id").GetString();
        var expires = DateTimeOffset.UtcNow.AddDays(30).ToString("O");
        const string compensatingMeasures = "Network path restricted.", residualExposure = "Recorded traffic on this path could be read later.";
        Assert.Equal("compensating_measures_required", await CodeAsync(await PostAsync(dana, "/api/v1/exceptions", new { findingId, justification = "Vendor fix pending (synthetic).", residualExposure, expiresAt = expires }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("residual_exposure_required", await CodeAsync(await PostAsync(dana, "/api/v1/exceptions", new { findingId, justification = "Vendor fix pending (synthetic).", compensatingMeasures, expiresAt = expires }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("expiry_too_far", await CodeAsync(await PostAsync(dana, "/api/v1/exceptions", new { findingId, justification = "Vendor fix pending (synthetic).", compensatingMeasures, residualExposure, expiresAt = DateTimeOffset.UtcNow.AddDays(800).ToString("O") }), HttpStatusCode.UnprocessableEntity));
        var requested = await JsonAsync(await PostAsync(dana, "/api/v1/exceptions", new { findingId, justification = "Vendor fix pending (synthetic).", compensatingMeasures, residualExposure, expiresAt = expires }), HttpStatusCode.Created);
        var eid = requested.GetProperty("id").GetString();
        Assert.Equal("exception_exists", await CodeAsync(await PostAsync(ana, "/api/v1/exceptions", new { findingId, justification = "Again.", compensatingMeasures, residualExposure, expiresAt = expires }), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(dana, $"/api/v1/exceptions/{eid}/decisions", new { decision = "approve", approvalReference = "X", version = requested.GetProperty("version").GetString() })).StatusCode);
        Assert.Equal("approval_reference_required", await CodeAsync(await PostAsync(riley, $"/api/v1/exceptions/{eid}/decisions", new { decision = "approve", version = requested.GetProperty("version").GetString() }), HttpStatusCode.UnprocessableEntity));
        var decided = await JsonAsync(await PostAsync(riley, $"/api/v1/exceptions/{eid}/decisions", new { decision = "approve", approvalReference = "FICTIONAL-RISK-007", version = requested.GetProperty("version").GetString() }));
        Assert.Equal("approved", decided.GetProperty("status").GetString());
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        // An accepted risk is recorded next to the finding. It does not turn a failing result into a pass or hide it.
        Assert.Equal(("open", "fail", "approved"), (detail.GetProperty("summary").GetProperty("status").GetString(), detail.GetProperty("summary").GetProperty("currentResult").GetString(), detail.GetProperty("summary").GetProperty("exceptionStatus").GetString()));

        // When the acceptance lapses it stops applying by itself and the finding is flagged for reassessment.
        await using (var sql = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await sql.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE \"Exceptions\" SET \"ExpiresAt\" = now() - interval '1 minute' WHERE \"Status\" = 'approved' AND \"SiteId\" = (SELECT \"Id\" FROM \"Sites\" WHERE \"Code\" = 'west')", sql);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        detail = await ana.GetAsync("west", "/api/v1/findings/" + fid);
        Assert.Equal(("open", "expired"), (detail.GetProperty("summary").GetProperty("status").GetString(), detail.GetProperty("summary").GetProperty("exceptionStatus").GetString()));
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("kind").GetString() == "exceptionExpired");

        // The audit trail holds the lapse as COVE's own entry, and names each record the way people refer to it.
        var trail = (await (await fx.SignInAsync("demo:audit.west")).GetAsync("west", "/api/v1/audit-events?kind=decisions&limit=200")).GetProperty("items").EnumerateArray().ToLookup(e => e.GetProperty("action").GetString()!);
        var lapse = Assert.Single(trail["exception.expired"], e => e.GetProperty("resourceId").GetString() == eid);
        Assert.Equal(("COVE", $"{requested.GetProperty("publicId").GetString()} for {fid}"), (lapse.GetProperty("actorName").GetString(), lapse.GetProperty("resourceName").GetString()));
        Assert.Contains(trail["policy.activate"], e => e.GetProperty("resourceName").GetString() == $"{profile.GetProperty("name").GetString()}, version {draft.GetProperty("number").GetInt32()}");

        // The Dec 1 baseline is unchanged by everything imported since: still 6 of 10.
        var readiness = await ana.GetAsync("west", "/api/v1/readiness?" + W);
        Assert.Contains("0.6", readiness.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connectors_are_site_bound_and_refuse_secrets_in_configuration()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ops, "/api/v1/connectors", new { code = "x", name = "x", adapterKind = "cmdb.snapshot" })).StatusCode);

        var code = "it-relay-" + Guid.NewGuid().ToString("N")[..6];
        Assert.Equal("secret_in_configuration", await CodeAsync(await PostAsync(admin, "/api/v1/connectors", new
        {
            code,
            name = "Relay (test)",
            adapterKind = "cipherazzi.relay-sqlserver",
            config = new { server = "relay.example.test", database = "relay", userName = "cove_reader", password = "not-a-real-value" },
        }), HttpStatusCode.UnprocessableEntity));
        var created = await JsonAsync(await PostAsync(admin, "/api/v1/connectors", new
        {
            code,
            name = "Relay (test)",
            adapterKind = "cipherazzi.relay-sqlserver",
            scheduleMinutes = 60,
            config = new { server = "relay.example.test", database = "relay", userName = "cove_reader", passwordSecret = "relay-reader" },
        }), HttpStatusCode.Created);
        Assert.Equal("unverified", created.GetProperty("verification").GetString());
        Assert.True(created.GetProperty("pull").GetBoolean());
        var id = created.GetProperty("id").GetString();

        // Nothing answers at the reserved name, so the test fails closed with a safe code and the source stays unverified.
        var test = await JsonAsync(await PostAsync(ops, $"/api/v1/connectors/{id}/test", new { }));
        Assert.False(test.GetProperty("ok").GetBoolean());
        var listed = (await ops.GetAsync("west", "/api/v1/connectors")).GetProperty("items").EnumerateArray().First(c => c.GetProperty("code").GetString() == code);
        Assert.Equal("unverified", listed.GetProperty("verification").GetString());
        Assert.DoesNotContain(code, (await ops.GetAsync("east", "/api/v1/connectors")).GetRawText(), StringComparison.Ordinal);
        // Connections are an administrator's matter: another role neither reads them nor runs them.
        Assert.Equal(403, await ana.StatusAsync("west", "/api/v1/connectors"));
        Assert.Equal("relay.example.test", listed.GetProperty("config").GetProperty("server").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ana, $"/api/v1/connectors/{id}/runs", new { full = false })).StatusCode);

        // A run that cannot reach its source fails visibly; it is never reported as an empty success.
        var run = await JsonAsync(await PostAsync(ops, $"/api/v1/connectors/{id}/runs", new { full = false }), HttpStatusCode.Accepted);
        // The waits between the attempts last minutes, so they are cut short here.
        await using (var admins = new Npgsql.NpgsqlConnection(fx.AdminConnectionString))
        {
            await admins.OpenAsync();
            await using var now = new Npgsql.NpgsqlCommand("UPDATE \"Outbox\" SET \"NextAttemptAt\" = NULL WHERE \"NextAttemptAt\" IS NOT NULL AND \"LeasedBy\" IS NULL AND \"DeadAt\" IS NULL AND \"Topic\" = 'import.run'", admins);
            var waiting = ops.WaitAsync("west", run.GetProperty("id").GetString()!);
            while (!waiting.IsCompleted) { await now.ExecuteNonQueryAsync(); await Task.Delay(200); }
            Assert.Equal("failed", await waiting);
        }
        // An edit based on a read that has since been overtaken is refused until the source is read again.
        var read = (await ops.GetAsync("west", "/api/v1/connectors")).GetProperty("items").EnumerateArray().First(c => c.GetProperty("code").GetString() == code);
        var current = await JsonAsync(await ops.SendAsync(HttpMethod.Patch, "west", $"/api/v1/connectors/{id}", JsonContent.Create(new { freshnessLimitMinutes = 120, version = read.GetProperty("version").GetString() })));
        Assert.Equal("stale_version", await CodeAsync(await ops.SendAsync(HttpMethod.Patch, "west", $"/api/v1/connectors/{id}", JsonContent.Create(new { paused = true, version = read.GetProperty("version").GetString() })), HttpStatusCode.Conflict));
        var paused = await JsonAsync(await ops.SendAsync(HttpMethod.Patch, "west", $"/api/v1/connectors/{id}", JsonContent.Create(new { paused = true, clearSchedule = true, version = current.GetProperty("version").GetString() })));
        Assert.True(paused.GetProperty("paused").GetBoolean());
        Assert.Equal("source_paused", await CodeAsync(await PostAsync(ops, $"/api/v1/connectors/{id}/runs", new { full = false }), HttpStatusCode.Conflict));
    }
}
