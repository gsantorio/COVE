using System.Net;
using System.Text;
using System.Text.Json;

namespace Cove.IntegrationTests;

/// <summary>Owner templates, AD CS and Configuration Manager exports through the real pipeline, and what the planning views make of them.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G3EvidenceTests(CoveFixture fx)
{
    private async Task<JsonElement> IngestAsync(CoveClient c, string route, string source, string relative, string expect, object? options = null, byte[]? bytes = null, string? format = null)
    {
        var path = Path.Combine(fx.RepoRoot, "fixtures", relative);
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = source, format, options })), "manifest" },
            { new ByteArrayContent(bytes ?? File.ReadAllBytes(path)), "file", Path.GetFileName(path) },
        };
        var response = await c.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/" + route, form);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{route} -> {(int)response.StatusCode} {text}");
        var id = JsonDocument.Parse(text).RootElement.GetProperty("id").GetString()!;
        var status = await c.WaitAsync("west", id);
        var run = await c.GetAsync("west", "/api/v1/imports/" + id);
        Assert.True(status == expect, $"{route} {relative}: {status} {run}");
        return run;
    }

    private static int Count(JsonElement run, string name) => run.GetProperty("counts").GetProperty(name).GetInt32();

    [Fact]
    public async Task Owner_templates_are_imported_tied_to_inventory_and_their_gaps_are_reported_as_gaps()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "facts", "expected.json"))).RootElement;

        // A document that names another source is refused whole.
        var foreign = File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json")).Replace("\"west-facts\"", "\"east-facts\"", StringComparison.Ordinal);
        Assert.Equal(0, Count(await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "failed", bytes: Encoding.UTF8.GetBytes(foreign)), "accepted"));

        var first = await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded");
        var again = await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded");
        Assert.Equal((0, expected.GetProperty("total").GetInt32()), (Count(again, "accepted"), Count(first, "accepted") + Count(first, "duplicate")));
        // The CSV template carries the same rows: same keys, same digests, so nothing new is stored.
        var csv = await IngestAsync(ops, "facts", "west-facts", "facts/west/csv/designation.csv", "succeeded", new { generatedAt = "2026-12-01T18:00:00Z" }, format: "csv");
        Assert.Equal((0, 4), (Count(csv, "accepted"), Count(csv, "duplicate")));

        foreach (var kind in expected.GetProperty("byKind").EnumerateObject())
            Assert.True(kind.Value.GetInt32() == (await ana.GetAsync("west", "/api/v1/facts?kind=" + kind.Name)).GetProperty("items").EnumerateArray().Count(f => f.GetProperty("evidenceState").GetString() != "installed" && f.GetProperty("reference").GetString() != "it-closure"), kind.Name);
        Assert.Equal(422, await ana.StatusAsync("west", "/api/v1/facts?kind=secretKeys"));
        // Every subject that names inventory was tied to exactly one record of this site.
        var untied = await ana.GetAsync("west", "/api/v1/facts?unresolved=true");
        Assert.True(untied.GetProperty("total").GetInt32() == 0, untied.ToString());
        // An executive and another site see none of it.
        Assert.Equal(403, await (await fx.SignInAsync("demo:exec.west")).StatusAsync("west", "/api/v1/facts"));
        Assert.Equal(0, (await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/facts")).GetProperty("total").GetInt32());

        // FR-03: each attribute filters on its own; a subject nobody described matches no filter and lists what is missing.
        async Task<List<string>> DesignatedAsync(string query) => [.. (await ana.GetAsync("west", "/api/v1/designations?" + query)).GetProperty("items").EnumerateArray().Where(d => d.GetProperty("subjectKind").GetString() == "system").Select(d => d.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(["HR Portal", "Payroll"], (await DesignatedAsync("highValue=true")).Where(n => n is "HR Portal" or "Payroll" or "Timekeeping" or "Training Lab"));
        Assert.Equal(["Payroll", "Timekeeping"], await DesignatedAsync("mission=Pay%20staff%20on%20time"));
        Assert.Equal(["Payroll"], await DesignatedAsync("mission=Pay%20staff%20on%20time&highValue=true"));
        Assert.Equal(["Training Lab"], await DesignatedAsync("impact=low"));
        Assert.Equal(["Payroll"], await DesignatedAsync("sensitivityEndsAfter=2035-01-01&mission=Pay%20staff%20on%20time"));
        var hr = (await ana.GetAsync("west", "/api/v1/designations?mission=Staff%20records")).GetProperty("items")[0];
        Assert.Equal("designation", hr.GetProperty("mission").GetProperty("source").GetString());

        // FR-06: the one person missing a required course is named with the course.
        var training = await ana.GetAsync("west", "/api/v1/training");
        var gap = expected.GetProperty("gaps").GetProperty("missingCourses")[0];
        var behind = Assert.Single(training.GetProperty("items").EnumerateArray(), p => p.GetProperty("missing").GetArrayLength() > 0);
        Assert.Equal((gap.GetProperty("person").GetString(), gap.GetProperty("course").GetString()), (behind.GetProperty("person").GetString(), behind.GetProperty("missing")[0].GetString()));
        Assert.Equal(1, training.GetProperty("withMissingCourses").GetInt32());

        // FR-28: one Payroll segment has no customer or provider responsibility, so the service is not complete.
        var payroll = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
        var responsibilities = await ana.GetAsync("west", $"/api/v1/services/{payroll}/responsibilities");
        Assert.False(responsibilities.GetProperty("complete").GetBoolean());
        Assert.Equal([expected.GetProperty("gaps").GetProperty("unassignedSegments")[0].GetProperty("segment").GetString()], responsibilities.GetProperty("segments").EnumerateArray().Where(s => !s.GetProperty("complete").GetBoolean()).Select(s => s.GetProperty("name").GetString()));

        // FR-22: lifetime, exposed path and lead time are combined; a missing owner input is flagged, not guessed.
        var exposure = (await ana.GetAsync("west", "/api/v1/exposure?asOf=2026-12-01")).GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("subjectName").GetString()!);
        Assert.Equal(("2041-12-31", "2027-08-28", true), (exposure["Payroll"].GetProperty("protectUntil").GetString(), exposure["Payroll"].GetProperty("earliestReplacement").GetString(), exposure["Payroll"].GetProperty("longLivedExposure").GetBoolean()));
        Assert.Equal(new DateOnly(2041, 12, 31).DayNumber - new DateOnly(2027, 8, 28).DayNumber, exposure["Payroll"].GetProperty("marginDays").GetInt32());
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (exposure["HR Portal"].GetProperty("marginDays").ValueKind, exposure["HR Portal"].GetProperty("longLivedExposure").ValueKind));
        Assert.Equal("protectUntil or protectYears", exposure["HR Portal"].GetProperty("missingInputs")[0].GetString());

        // An executive viewer gets the same systems, dates and gaps, and neither the data set nor the path.
        var exec = await fx.SignInAsync("demo:exec.west");
        var forLeaders = (await exec.GetAsync("west", "/api/v1/exposure?asOf=2026-12-01")).GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("subjectName").GetString()!);
        Assert.Equal(exposure.Keys.Order(), forLeaders.Keys.Order());
        foreach (var (name, row) in forLeaders)
        {
            Assert.Equal(exposure[name].GetProperty("marginDays").ToString(), row.GetProperty("marginDays").ToString());
            Assert.Equal(exposure[name].GetProperty("missingInputs").ToString(), row.GetProperty("missingInputs").ToString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("dataSet").ValueKind);
            Assert.True(row.GetProperty("exposedPath").ValueKind == JsonValueKind.Null || row.GetProperty("exposedPath").GetString() == "none");
        }
        // The impact owners state stands beside each system, and nothing stands where nobody stated one.
        var impact = (await exec.GetAsync("west", "/api/v1/coverage?" + CoveFixture.Window)).GetProperty("systems").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("impact").GetString());
        Assert.Equal(("high", "moderate"), (impact["Payroll"], impact["HR Portal"]));

        // FR-25: an unstated support commitment is reported as unknown.
        var lifecycle = (await ana.GetAsync("west", "/api/v1/lifecycle")).GetProperty("items").EnumerateArray().ToList();
        var appliance = lifecycle.First(l => l.GetProperty("product").GetString() == "Example Gateway Appliance");
        Assert.Equal((true, false, JsonValueKind.Null), (appliance.GetProperty("lifecycleKnown").GetBoolean(), appliance.GetProperty("supportCommitmentKnown").GetBoolean(), appliance.GetProperty("supportCommitment").ValueKind));
        var client = lifecycle.First(l => l.GetProperty("product").GetString() == "Payroll Client" && l.GetProperty("release").GetString() == "4.2.0");
        Assert.Equal((true, "2027-06-30"), (client.GetProperty("deployed").GetBoolean(), client.GetProperty("endOfSupportDate").GetString()));
        // A deployed release nobody supplied lifecycle facts for is listed as not known.
        Assert.Contains(lifecycle, l => l.GetProperty("deployed").GetBoolean() && !l.GetProperty("lifecycleKnown").GetBoolean());

        // The plan export names the same gaps.
        var plan = Cove.Domain.Planning.PlanReader.Read(await (await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/plan/export")).Content.ReadAsByteArrayAsync());
        Assert.Contains(plan.MissingInputs, m => m.Contains("HR Portal", StringComparison.Ordinal) && m.Contains("protectUntil", StringComparison.Ordinal));
        Assert.Equal(["Gateway → backend"], Cove.Domain.Planning.PlanReader.ServiceView(plan, "Payroll")!.UnassignedSegments);
    }

    [Fact]
    public async Task Supplier_promises_and_notice_reach_the_service_that_runs_the_product()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded");
        var services = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("id").GetString()!);
        async Task<List<JsonElement>> LimitsAsync(string service) => [.. (await ana.GetAsync("west", $"/api/v1/services/{services[service]}/constraints")).GetProperty("items").EnumerateArray()];

        // ws-011 belongs to the client group of the path, and inventory lists Payroll Client 4.2.0 on it. Release 5.0.0 is not installed, so its own change path is left out.
        var client = (await LimitsAsync("Payroll")).Where(c => c.GetProperty("product").GetString() == "Payroll Client").ToList();
        Assert.All(client, c => Assert.Equal(("installed", "4.2.0", "ws-011"), (c.GetProperty("linkedBy").GetString(), c.GetProperty("release").GetString(), c.GetProperty("devices")[0].GetString())));
        Assert.Contains(client, c => c.GetProperty("committedDate").GetString() == "2027-03-31" && c.GetProperty("targetRelease").GetString() == "5.0.0");
        Assert.Contains(client, c => c.GetProperty("kind").GetString() == "changePath" && c.GetProperty("leadDays").GetInt32() == 120);
        Assert.DoesNotContain(await LimitsAsync("HR Portal"), c => c.GetProperty("product").GetString() == "Payroll Client");
        Assert.Contains((await ana.GetAsync("west", $"/api/v1/installed-software?serviceId={services["Payroll"]}")).GetProperty("items").EnumerateArray(), i => i.GetProperty("device").GetString() == "ws-011");
        Assert.Equal(403, await (await fx.SignInAsync("demo:exec.west")).StatusAsync("west", $"/api/v1/services/{services["Payroll"]}/constraints"));
        Assert.Equal(404, await (await fx.SignInAsync("demo:eli.east")).StatusAsync("east", $"/api/v1/services/{services["Payroll"]}/constraints"));

        // Inventory lists the gateway appliance on no device. Only a shared upgrade that names the service ties it, and the answer says so.
        var upgrade = JsonDocument.Parse(await (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/upgrades", System.Net.Http.Json.JsonContent.Create(new { key = "it-appliance", title = "Appliance upgrade (test)", product = "Example Gateway Appliance", targetRelease = "12.0" }))).Content.ReadAsStringAsync()).RootElement;
        var window = await ana.SendAsync(HttpMethod.Put, "west", $"/api/v1/upgrades/{upgrade.GetProperty("id").GetString()}/consumers", System.Net.Http.Json.JsonContent.Create(new { serviceId = services["Payroll"], windowStart = "2027-02-06T22:00:00Z", windowEnd = "2027-02-07T02:00:00Z" }));
        var warnings = JsonDocument.Parse(await window.Content.ReadAsStringAsync()).RootElement.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToList();
        Assert.Contains(warnings, w => w.StartsWith("Payroll: the window on Feb 6, 2027 is too early.", StringComparison.Ordinal) && w.Contains("270 days", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("has not answered", StringComparison.Ordinal));
        // Notice runs from the day it is asked for, so the date moves with the clock.
        var asked = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(270).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(asked, (await ana.GetAsync("west", "/api/v1/upgrades")).GetProperty("items").EnumerateArray().Single(u => u.GetProperty("key").GetString() == "it-appliance").GetProperty("earliestDate").GetString());
        // A late milestone names the notice that sets its date.
        var held270 = JsonDocument.Parse(await (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/milestones", System.Net.Http.Json.JsonContent.Create(new { key = "it-notice", title = "Gateway accepts hybrid groups (test)", track = "tls", targetDate = "2027-02-15", durationDays = 0, serviceId = services["Payroll"] }))).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((true, asked, "A change to Example Gateway Appliance 11.3 takes 270 days' notice."), (held270.GetProperty("late").GetBoolean(), held270.GetProperty("earliestDate").GetString(), held270.GetProperty("lateBecause").GetString()));
        await ana.SendAsync(HttpMethod.Patch, "west", $"/api/v1/milestones/{held270.GetProperty("id").GetString()}", System.Net.Http.Json.JsonContent.Create(new { status = "cancelled", version = held270.GetProperty("version").GetString() }));
        var gateway = (await LimitsAsync("Payroll")).Where(c => c.GetProperty("product").GetString() == "Example Gateway Appliance").ToList();
        Assert.Equal(2, gateway.Count);
        Assert.All(gateway, c => Assert.Equal(("sharedUpgrade", 0), (c.GetProperty("linkedBy").GetString(), c.GetProperty("devices").GetArrayLength())));

        // The same statements from the side of the supplier: the dated promise first, then the one without an answer, each with the service it holds up.
        await IngestAsync(ops, "cbom", "west-sbom", "cyclonedx/payroll-client-1.7.cdx.json", "succeeded");
        var waiting = await ana.GetAsync("west", "/api/v1/suppliers/waiting");
        var held = waiting.GetProperty("items").EnumerateArray().Where(w => w.GetProperty("supplier").GetString()!.StartsWith("Example ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Example Payroll Software", "Example Gateway Vendor"], held.Select(w => w.GetProperty("supplier").GetString()));
        var promised = held[0].GetProperty("products").EnumerateArray().First(p => p.GetProperty("response").GetString() == "plannedUpgrade");
        Assert.Equal(("2027-03-31", "5.0.0", "2027-01-15", 120), (held[0].GetProperty("latestDate").GetString(), promised.GetProperty("targetRelease").GetString(), promised.GetProperty("followUpDate").GetString(), promised.GetProperty("noticeDays").GetInt32()));
        Assert.Contains(services["Payroll"], promised.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        var silent = Assert.Single(held[1].GetProperty("products").EnumerateArray());
        // How each service is tied to the product: by what is installed, or only by the plan.
        Assert.All(promised.GetProperty("services").EnumerateArray(), s => Assert.Equal("installed", s.GetProperty("linkedBy").GetString()));
        Assert.All(silent.GetProperty("services").EnumerateArray(), s => Assert.Equal("sharedUpgrade", s.GetProperty("linkedBy").GetString()));
        Assert.Equal(("noResponse", "2026-12-01", JsonValueKind.Null), (silent.GetProperty("response").GetString(), silent.GetProperty("noAnswerSince").GetString(), silent.GetProperty("promisedDate").ValueKind));
        Assert.Equal(DateOnly.Parse(waiting.GetProperty("asOf").GetString()!, System.Globalization.CultureInfo.InvariantCulture).DayNumber - new DateOnly(2026, 12, 1).DayNumber, silent.GetProperty("noAnswerDays").GetInt32());

        // The request names what is in the bill of exactly this release, and says so where there is no bill.
        var weak = promised.GetProperty("notQuantumSafe").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.NotEmpty(weak);
        var bill = await ana.GetAsync("west", $"/api/v1/cboms/supplier/{promised.GetProperty("bomId").GetString()}?" + CoveFixture.Window);
        Assert.Equal(bill.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("classification").GetString() == "classical" && a.GetProperty("assetType").GetString() == "algorithm").Select(a => a.GetProperty("name").GetString()).Order(StringComparer.OrdinalIgnoreCase), weak);
        Assert.Contains($"Not quantum-safe, by your bill of materials: {string.Join(", ", weak)}.", held[0].GetProperty("request").GetString(), StringComparison.Ordinal);
        Assert.Contains("We have no list of the cryptography in it.", held[1].GetProperty("request").GetString(), StringComparison.Ordinal);

        // The day counts from the first record of no answer, however often the same file is delivered with a new date.
        var later = File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json")).Replace("\"generatedAt\": \"2026-12-01T18:00:00Z\"", "\"generatedAt\": \"2026-12-02T18:00:00Z\"", StringComparison.Ordinal);
        await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded", bytes: Encoding.UTF8.GetBytes(later));
        Assert.Equal("2026-12-01", (await ana.GetAsync("west", "/api/v1/suppliers/waiting")).GetProperty("items").EnumerateArray().First(w => w.GetProperty("supplier").GetString() == "Example Gateway Vendor").GetProperty("products")[0].GetProperty("noAnswerSince").GetString());

        // An answer from the owner template is a supplier statement like any other, and the list has each letter once.
        var statements = (await ana.GetAsync("west", "/api/v1/suppliers")).GetProperty("items").EnumerateArray().Select(s => (Reference: s.GetProperty("reference").GetString(), Kind: s.GetProperty("statementKind").GetString())).ToList();
        Assert.Single(statements, s => s == ("SUP-EX-0007", "noResponse"));
        Assert.Single(statements, s => s.Reference == "SUP-EX-0001");

        Assert.Equal(403, await (await fx.SignInAsync("demo:exec.west")).StatusAsync("west", "/api/v1/suppliers/waiting"));
        Assert.Equal(403, await ops.StatusAsync("west", "/api/v1/suppliers/waiting"));
        Assert.Equal(0, (await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/suppliers/waiting")).GetProperty("total").GetInt32());

        var plan = Cove.Domain.Planning.PlanReader.Read(await (await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/plan/export")).Content.ReadAsByteArrayAsync());
        Assert.Contains(plan.Constraints, c => c.Product == "Payroll Client" && c.CommittedDate == new DateOnly(2027, 3, 31));

        // Notice counts in the summary too: work planned for next week that needs 120 days' notice is late, and the track cannot be done before it.
        var soon = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        var created = await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/milestones", System.Net.Http.Json.JsonContent.Create(new { key = "it-notice-period", title = "Payroll clients upgraded (test)", track = "keyEstablishment", targetDate = soon, durationDays = 0, serviceId = services["Payroll"] }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var schedule = await ana.GetAsync("west", "/api/v1/milestones");
        var milestone = schedule.GetProperty("milestones").EnumerateArray().Single(m => m.GetProperty("key").GetString() == "it-notice-period");
        var earliest = DateOnly.Parse(milestone.GetProperty("earliestDate").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(earliest >= soon.AddDays(113) && milestone.GetProperty("late").GetBoolean() && milestone.GetProperty("slipDays").GetInt32() >= 113, milestone.ToString());
        var track = schedule.GetProperty("tracks").EnumerateArray().Single(t => t.GetProperty("track").GetString() == "keyEstablishment");
        Assert.True(track.GetProperty("late").GetInt32() >= 1 && DateOnly.Parse(track.GetProperty("lastEarliestDate").GetString()!, System.Globalization.CultureInfo.InvariantCulture) >= earliest, track.ToString());
    }

    [Fact]
    public async Task A_service_is_closed_once_every_segment_has_a_customer_and_a_provider_responsibility()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var hr = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "HR Portal").GetProperty("id").GetString();
        var segments = (await ana.GetAsync("west", $"/api/v1/services/{hr}/responsibilities")).GetProperty("segments").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToList();
        Assert.NotEmpty(segments);
        var created = await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/milestones", System.Net.Http.Json.JsonContent.Create(new { key = "it-close-hr", title = "Close HR Portal (test)", track = "serviceClosure", targetDate = "2027-11-01", durationDays = 0, serviceId = hr }));
        var milestone = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement;
        async Task<HttpResponseMessage> CloseAsync(string version) => await ana.SendAsync(HttpMethod.Patch, "west", $"/api/v1/milestones/{milestone.GetProperty("id").GetString()}", System.Net.Http.Json.JsonContent.Create(new { status = "done", version }));
        Assert.Equal(HttpStatusCode.Conflict, (await CloseAsync(milestone.GetProperty("version").GetString()!)).StatusCode);

        // Only the customer side is assigned: still refused.
        object Fact(string segment, string party, int n) => new { kind = "segmentResponsibility", id = $"it-closure-{party}-{n}", subjectType = "serviceSegment", subjectKey = "HR Portal / " + segment, reference = "it-closure", evidenceState = "declared", attributes = new Dictionary<string, string> { ["party"] = party, ["responsibility"] = "Operates this segment (synthetic)", ["organization"] = party == "customer" ? "West HR (synthetic)" : "Example Hosting (synthetic)" } };
        byte[] Document(params string[] parties) => JsonSerializer.SerializeToUtf8Bytes(new { schema = "cove.facts/1", sourceId = "west-facts", generatedAt = "2026-12-02T09:00:00Z", facts = parties.SelectMany(p => segments.Select((s, i) => Fact(s, p, i))).ToArray() });
        await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded", bytes: Document("customer"));
        var refused = await CloseAsync(milestone.GetProperty("version").GetString()!);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("responsibility_unassigned", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await IngestAsync(ops, "facts", "west-facts", "facts/west/facts.json", "succeeded", bytes: Document("customer", "provider"));
        Assert.True((await ana.GetAsync("west", $"/api/v1/services/{hr}/responsibilities")).GetProperty("complete").GetBoolean());
        var closed = await CloseAsync(milestone.GetProperty("version").GetString()!);
        var body = await closed.Content.ReadAsStringAsync();
        Assert.True(closed.StatusCode == HttpStatusCode.OK, body);
        Assert.Equal("done", JsonDocument.Parse(body).RootElement.GetProperty("milestone").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Issued_certificates_without_a_binding_are_kept_and_inventory_gaps_do_not_read_as_nothing_installed()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");

        var issued = await IngestAsync(ops, "adcs", "west-adcs", "adcs/west-issuing-ca.json", "succeeded");
        Assert.True(Count(issued, "accepted") >= 3, issued.ToString());
        var export = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "adcs", "west-issuing-ca.json"))).RootElement;
        var bound = export.GetProperty("bindings").EnumerateArray().Select(b => b.GetProperty("sha256").GetString()).ToHashSet();
        var listed = (await ana.GetAsync("west", "/api/v1/certificates")).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("sha256").GetString()!);
        foreach (var certificate in export.GetProperty("certificates").EnumerateArray())
            Assert.Contains(certificate.GetProperty("sha256").GetString()!, listed.Keys);
        // At least one issued certificate has no stated binding. It is still in the inventory.
        Assert.Contains(export.GetProperty("certificates").EnumerateArray(), c => !bound.Contains(c.GetProperty("sha256").GetString()));
        Assert.Equal(0, Count(await IngestAsync(ops, "adcs", "west-adcs", "adcs/west-issuing-ca.json", "succeeded"), "accepted"));

        // The crypto provider class was not collected and one device has no software inventory: the run is partial and says why.
        var inventory = await IngestAsync(ops, "sccm", "west-sccm", "sccm/west-inventory.json", "partial");
        Assert.True(Count(inventory, "accepted") > 0 && Count(inventory, "rejected") > 0, inventory.ToString());
        var payroll = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
        var installed = (await ana.GetAsync("west", "/api/v1/installed-software")).GetProperty("items").EnumerateArray().Where(i => i.GetProperty("evidenceState").GetString() == "installed").ToList();
        Assert.NotEmpty(installed);
        // Installed is all the inventory says. Nothing here claims use at run time, and every device was tied to this site's inventory.
        Assert.All(installed, i => Assert.Equal("notEstablished", i.GetProperty("runtimeUse").GetString()));
        Assert.All(installed, i => Assert.NotEqual(JsonValueKind.Null, i.GetProperty("assetId").ValueKind));
        // ws-020 reported its operating system but no software inventory: that is a gap in the run, not an empty machine.
        Assert.DoesNotContain(installed, i => i.GetProperty("device").GetString() == "ws-020" && i.GetProperty("category").GetString() == "product");
        Assert.Contains(installed, i => i.GetProperty("device").GetString() == "ws-020" && i.GetProperty("category").GetString() == "operatingSystem");
        Assert.Contains(installed, i => i.GetProperty("category").GetString() == "operatingSystem");
        Assert.True((await ana.GetAsync("west", $"/api/v1/installed-software?serviceId={payroll}")).GetProperty("total").GetInt32() <= installed.Count + 2);
        Assert.Contains((await ana.GetAsync("west", "/api/v1/lifecycle")).GetProperty("items").EnumerateArray(), l => l.GetProperty("evidenceStates").EnumerateArray().Any(s => s.GetString() == "installed") && l.GetProperty("devices").GetInt32() > 0);
    }
}
