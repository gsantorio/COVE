using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Cove.IntegrationTests;

/// <summary>Reviewer decisions that must be attributable and reversible, and policy simulation on a saved snapshot.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G2ReviewTests(CoveFixture fx)
{
    private const string W = CoveFixture.Window;

    private static async Task<JsonElement> PostAsync(CoveClient c, string path, object body, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var response = await c.SendAsync(HttpMethod.Post, "west", path, JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"POST {path} -> {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<int> PayrollFlowsAsync(CoveClient c)
    {
        var services = await c.GetAsync("west", "/api/v1/services?" + W);
        var id = services.GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
        return (await c.GetAsync("west", $"/api/v1/services/{id}?{W}")).GetProperty("keySelection").GetProperty("total").GetInt32();
    }

    [Fact]
    public async Task An_ambiguous_observation_is_resolved_in_the_site_queue_and_the_decision_survives_reimport_and_can_be_reversed()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var jordan = await fx.SignInAsync("demo:steward.west");
        var open = await jordan.GetAsync("west", "/api/v1/matches");
        Assert.Equal(2, open.GetProperty("total").GetInt32());
        var candidate = open.GetProperty("items").EnumerateArray().First(m => m.GetProperty("aspect").GetString() == "endpoint");
        var id = candidate.GetProperty("id").GetString();
        var before = await PayrollFlowsAsync(ana);

        // An analyst may look but not decide; a decision needs a reason and a real endpoint of this site.
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", $"/api/v1/matches/{id}/decisions", JsonContent.Create(new { decision = "reject", reason = "x" }))).StatusCode);
        Assert.Equal("reason_required", (await PostAsync(jordan, $"/api/v1/matches/{id}/decisions", new { decision = "reject", reason = " " }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        Assert.Equal("endpoint_required", (await PostAsync(jordan, $"/api/v1/matches/{id}/decisions", new { decision = "confirm", reason = "Legacy name of the payroll gateway.", endpointId = Guid.NewGuid() }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        var endpoint = (await ana.GetAsync("west", "/api/v1/capability?" + W)).GetProperty("endpoints").EnumerateArray().First(e => e.GetProperty("hostname").GetString() == "payroll.example.test").GetProperty("endpointId").GetString();
        await PostAsync(jordan, $"/api/v1/matches/{id}/decisions", new { decision = "confirm", reason = "Legacy name of the payroll gateway (synthetic).", endpointId = endpoint });
        Assert.Equal(1, (await jordan.GetAsync("west", "/api/v1/matches")).GetProperty("total").GetInt32());
        // The observation now counts for the service the steward tied it to.
        Assert.Equal(before + 1, await PayrollFlowsAsync(ana));

        // The same source file again: the record is a duplicate and the reviewer's decision and reason are still there.
        await ops.ImportFileAsync("west", "west-cipherazzi", "west/cipherazzi-ambiguous.jsonl");
        var decided = (await jordan.GetAsync("west", "/api/v1/matches?status=confirmed")).GetProperty("items").EnumerateArray().First(m => m.GetProperty("id").GetString() == id);
        Assert.Equal(("demo:steward.west", "Legacy name of the payroll gateway (synthetic)."), (decided.GetProperty("decidedBy").GetString(), decided.GetProperty("decisionReason").GetString()));
        Assert.Equal(before + 1, await PayrollFlowsAsync(ana));

        // Reversal puts the observation back in the queue and out of the service totals. Nothing was deleted.
        await PostAsync(jordan, $"/api/v1/matches/{id}/decisions", new { decision = "reverse", reason = "Confirmed in error." });
        Assert.Equal(2, (await jordan.GetAsync("west", "/api/v1/matches")).GetProperty("total").GetInt32());
        Assert.Equal(before, await PayrollFlowsAsync(ana));
        // Other sites never see this queue.
        Assert.Equal(0, (await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/matches")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_duplicate_asset_merge_keeps_both_records_and_can_be_reversed()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var jordan = await fx.SignInAsync("demo:steward.west");
        var assets = (await ana.GetAsync("west", "/api/v1/assets?search=ws-01")).GetProperty("items").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a.GetProperty("id").GetString()!);
        var (keep, dup) = (assets["ws-013"], assets["ws-014"]);
        var before = await PayrollFlowsAsync(ana);

        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", $"/api/v1/assets/{keep}/merge", JsonContent.Create(new { mergedAssetId = dup, reason = "x" }))).StatusCode);
        Assert.Equal("same_asset", (await PostAsync(jordan, $"/api/v1/assets/{keep}/merge", new { mergedAssetId = keep, reason = "x" }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        var merge = await PostAsync(jordan, $"/api/v1/assets/{keep}/merge", new { mergedAssetId = dup, reason = "Same workstation recorded twice (synthetic)." }, HttpStatusCode.Created);
        Assert.Equal("merge_exists", (await PostAsync(jordan, $"/api/v1/assets/{keep}/merge", new { mergedAssetId = dup, reason = "again" }, HttpStatusCode.Conflict)).GetProperty("code").GetString());

        // Both source records are still in inventory, and no observation was lost or double counted.
        var during = (await ana.GetAsync("west", "/api/v1/assets?search=ws-01")).GetProperty("items").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToList();
        Assert.Contains("ws-013", during);
        Assert.Contains("ws-014", during);
        Assert.Equal(before, await PayrollFlowsAsync(ana));

        var reversed = await PostAsync(jordan, $"/api/v1/asset-merges/{merge.GetProperty("id").GetString()}/reverse", new { reason = "Two separate machines after all." });
        Assert.Equal("reversed", reversed.GetProperty("status").GetString());
        Assert.Equal(before, await PayrollFlowsAsync(ana));
        var history = (await ana.GetAsync("west", "/api/v1/asset-merges")).GetProperty("items").EnumerateArray().First(m => m.GetProperty("id").GetString() == merge.GetProperty("id").GetString());
        Assert.Equal("Same workstation recorded twice (synthetic).", history.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_draft_policy_is_simulated_on_a_saved_snapshot_without_touching_findings_or_earlier_assessments()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var jordan = await fx.SignInAsync("demo:steward.west");
        var snapshot = await PostAsync(ana, "/api/v1/snapshots", new { name = "Simulation baseline (test)", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, HttpStatusCode.Created);
        var sid = snapshot.GetProperty("publicId").GetString();
        var rules = new
        {
            schema = "cove.policy-rules/1",
            rules = new[] { new { key = "kx-any", title = "Any payroll client selection is hybrid", purpose = "keyEstablishment", scope = new { services = new[] { "Payroll" }, clientGroups = new[] { "payroll-clients" } }, acceptedAlgorithms = new[] { "X25519MLKEM768" }, requiredCompletion = "any", minimumSamples = 1 } },
        };
        var profile = await PostAsync(jordan, "/api/v1/policies", new { profileKey = "it-simulation", name = "Simulation profile (test)", fictional = true, rules, reasoning = "Test draft." }, HttpStatusCode.Created);
        var draft = profile.GetProperty("versions").EnumerateArray().First(v => v.GetProperty("status").GetString() == "draft").GetProperty("id").GetString();
        var findings = (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("total").GetInt32();

        // A draft cannot be simulated against live data: the population must be a saved snapshot.
        Assert.Equal("snapshot_required", (await PostAsync(ana, $"/api/v1/policies/{draft}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", simulate = true }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        var first = await PostAsync(ana, $"/api/v1/policies/{draft}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", simulate = true, snapshotId = sid });
        var result = Assert.Single(first.GetProperty("assessments").EnumerateArray());
        // The frozen day holds three classical selections, so this draft would fail it.
        Assert.Equal("fail", result.GetProperty("result").GetString());
        Assert.Equal(0, first.GetProperty("priorAssessments").GetArrayLength());
        Assert.Equal(findings, (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("total").GetInt32());

        var second = await PostAsync(ana, $"/api/v1/policies/{draft}/evaluate", new { from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", simulate = true, snapshotId = sid });
        // The earlier assessment of this snapshot is still there, unchanged, next to the new one.
        var prior = Assert.Single(second.GetProperty("priorAssessments").EnumerateArray());
        Assert.Equal(result.GetProperty("id").GetString(), prior.GetProperty("id").GetString());
        Assert.NotEqual(result.GetProperty("id").GetString(), second.GetProperty("assessments")[0].GetProperty("id").GetString());
        Assert.Equal(findings, (await ana.GetAsync("west", "/api/v1/findings")).GetProperty("total").GetInt32());
    }
}
