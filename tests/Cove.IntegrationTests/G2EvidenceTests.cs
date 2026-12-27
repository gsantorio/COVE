using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Declared and offered evidence through the real pipeline, snapshots, and scheduler claims. Synthetic fixtures only.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G2EvidenceTests(CoveFixture fx)
{
    private async Task<JsonElement> IngestAsync(CoveClient c, string route, string source, string relative, string expect, object? options = null, byte[]? bytes = null)
    {
        var path = Path.Combine(fx.RepoRoot, "fixtures", relative);
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = source, options })), "manifest" },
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

    [Fact]
    public async Task Bill_of_materials_round_trips_through_the_pipeline_and_repeats_are_duplicates()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var first = await IngestAsync(ops, "cbom", "west-sbom", "cyclonedx/payroll-client-1.6.cdx.json", "succeeded");
        Assert.True(first.GetProperty("counts").GetProperty("accepted").GetInt32() > 0);

        var source = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "cyclonedx", "payroll-client-1.6.cdx.json"))).RootElement;
        var boms = await ana.GetAsync("west", "/api/v1/boms");
        var bom = boms.GetProperty("items").EnumerateArray().Single(b => b.GetProperty("serialNumber").GetString() == source.GetProperty("serialNumber").GetString());
        Assert.Equal("Payroll Client", bom.GetProperty("rootName").GetString());
        Assert.Equal("1.6", bom.GetProperty("specVersion").GetString());
        var detail = await ana.GetAsync("west", "/api/v1/boms/" + bom.GetProperty("id").GetString());
        // Every component with a bom-ref is a row of its own: the described root, its nested parts and the listed components.
        static int Refs(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => (e.TryGetProperty("bom-ref", out _) && e.TryGetProperty("type", out _) ? 1 : 0) + e.EnumerateObject().Sum(p => Refs(p.Value)),
            JsonValueKind.Array => e.EnumerateArray().Sum(Refs),
            _ => 0,
        };
        Assert.Equal(Refs(source), detail.GetProperty("components").GetArrayLength());
        Assert.True(detail.GetProperty("dependencies").GetArrayLength() > 0);

        // The same document again adds nothing.
        var again = await IngestAsync(ops, "cbom", "west-sbom", "cyclonedx/payroll-client-1.6.cdx.json", "succeeded");
        Assert.Equal(0, again.GetProperty("counts").GetProperty("accepted").GetInt32());
        Assert.Equal(boms.GetProperty("total").GetInt32(), (await ana.GetAsync("west", "/api/v1/boms")).GetProperty("total").GetInt32());

        // A bill is declared evidence: it never shows up as an observation, and other sites cannot see it.
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(0, (await eli.GetAsync("east", "/api/v1/boms")).GetProperty("total").GetInt32());
        Assert.Equal(404, await eli.StatusAsync("east", "/api/v1/boms/" + bom.GetProperty("id").GetString()));
        Assert.Equal(403, await (await fx.SignInAsync("demo:exec.west")).StatusAsync("west", "/api/v1/boms"));

        // Export the stored bill as a derived document, then bring that document back in through the same pipeline.
        var exported = await ana.SendAsync(HttpMethod.Get, "west", $"/api/v1/boms/{bom.GetProperty("id").GetString()}/export?specVersion=1.7");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Contains("identityMinted", exported.Headers.GetValues("X-Cove-Export-Notes").Single(), StringComparison.Ordinal);
        var derivedBytes = await exported.Content.ReadAsByteArrayAsync();
        var derived = JsonDocument.Parse(derivedBytes).RootElement;
        Assert.Equal("1.7", derived.GetProperty("specVersion").GetString());
        // A derived bill has its own identity; it does not pose as the supplier's document.
        Assert.NotEqual(source.GetProperty("serialNumber").GetString(), derived.GetProperty("serialNumber").GetString());
        Assert.Equal(Refs(source), Refs(derived));
        Assert.Equal(source.GetProperty("dependencies").GetArrayLength(), derived.GetProperty("dependencies").GetArrayLength());
        await IngestAsync(ops, "cbom", "west-sbom", "cyclonedx/payroll-client-1.6.cdx.json", "succeeded", bytes: derivedBytes);
        var reimported = (await ana.GetAsync("west", "/api/v1/boms")).GetProperty("items").EnumerateArray().First(b => b.GetProperty("serialNumber").GetString() == derived.GetProperty("serialNumber").GetString());
        var round = await ana.GetAsync("west", "/api/v1/boms/" + reimported.GetProperty("id").GetString());
        Assert.Equal(detail.GetProperty("components").GetArrayLength(), round.GetProperty("components").GetArrayLength());
        Assert.Equal(detail.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Order(), round.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Order());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ana.SendAsync(HttpMethod.Get, "west", $"/api/v1/boms/{bom.GetProperty("id").GetString()}/export?specVersion=9.9")).StatusCode);
        // Export needs the entitlement: the service owner can read the bill but not take it out.
        Assert.Equal(403, await (await fx.SignInAsync("demo:owner.west")).StatusAsync("west", $"/api/v1/boms/{bom.GetProperty("id").GetString()}/export"));

        // A malformed bill is refused whole.
        await IngestAsync(ops, "cbom", "west-sbom", "cyclonedx/payroll-client-1.6.cdx.json", "failed", bytes: Encoding.UTF8.GetBytes("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"9.9\"}"));
    }

    [Fact]
    public async Task Context_files_supply_supplier_statements_and_certificates_for_their_own_source_only()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        await IngestAsync(ops, "context", "west-context", "context/payroll-context-west.json", "succeeded");

        var suppliers = await ana.GetAsync("west", "/api/v1/suppliers?search=Payroll");
        var statement = suppliers.GetProperty("items").EnumerateArray().First(s => s.GetProperty("supplier").GetString() == "Example Payroll Software");
        Assert.Equal("plannedUpgrade", statement.GetProperty("statementKind").GetString());
        // A supplier statement is a claim. It must not change what was observed.
        Assert.Equal("claimed", statement.GetProperty("evidenceState").GetString());

        var certificates = await ana.GetAsync("west", "/api/v1/certificates?search=payroll.example.test");
        Assert.True(certificates.GetProperty("total").GetInt32() >= 1);

        // A file that names another source is not accepted for this one.
        var text = File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "context", "payroll-context-west.json")).Replace("\"west-context\"", "\"east-context\"", StringComparison.Ordinal);
        var refused = await IngestAsync(ops, "context", "west-context", "context/payroll-context-west.json", "failed", bytes: Encoding.UTF8.GetBytes(text));
        Assert.Equal(0, refused.GetProperty("counts").GetProperty("accepted").GetInt32());

        // The route is bound to the adapter: a context file cannot be pushed into the BOM source through it.
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = "west-sbom" })), "manifest" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", "x.json" },
        };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/context", form)).StatusCode);
    }

    [Fact]
    public async Task Cipher_inventory_attachment_is_offered_evidence_in_the_crypto_inventory()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        var options = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "tenable", "expected.json"))).RootElement.GetProperty("attachmentOptions");
        await IngestAsync(ops, "tenable-attachments", "west-tenable-attachments", "tenable/payroll/payroll-443.cipher-inventory.json", "succeeded", options);

        var uses = await ana.GetAsync("west", "/api/v1/crypto-uses?" + CoveFixture.Window);
        var offered = uses.GetProperty("items").EnumerateArray().Where(u => u.GetProperty("evidenceState").GetString() == "offered").ToList();
        Assert.Contains(offered, u => u.GetProperty("function").GetString() == "keyEstablishment" && u.GetProperty("algorithm").GetString() == "X25519MLKEM768");
        // Offered capability does not change observed adoption: Payroll is still 6 of 10 for the day.
        var services = await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window);
        var payroll = services.GetProperty("items").EnumerateArray().First(s => s.GetProperty("name").GetString() == "Payroll");
        Assert.Contains("0.6", payroll.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Snapshots_freeze_a_window_and_compare()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<JsonElement> CreateAsync(string name, string from, string to)
        {
            var response = await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/snapshots", JsonContent.Create(new { name, from, to }));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var a = await CreateAsync("Baseline A (test)", "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        var b = await CreateAsync("Baseline A again (test)", "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Assert.NotEqual(a.GetProperty("publicId").GetString(), b.GetProperty("publicId").GetString());
        var compare = await ana.GetAsync("west", $"/api/v1/snapshots/compare?baseline={a.GetProperty("publicId").GetString()}&current={b.GetProperty("publicId").GetString()}");
        // Two snapshots of the same window hold the same flows: nothing gained, lost or changed.
        Assert.Equal((0, 0, 0), (compare.GetProperty("flowsOnlyInBaseline").GetInt32(), compare.GetProperty("flowsOnlyInCurrent").GetInt32(), compare.GetProperty("selectionChanged").GetInt32()));
        Assert.True(compare.GetProperty("flowsInBoth").GetInt32() >= 10);

        var exec = await fx.SignInAsync("demo:exec.west");
        Assert.Equal(403, await exec.StatusAsync("west", $"/api/v1/snapshots/compare?baseline={a.GetProperty("publicId").GetString()}&current={b.GetProperty("publicId").GetString()}"));
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(404, await eli.StatusAsync("east", "/api/v1/snapshots/" + a.GetProperty("publicId").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/snapshots", JsonContent.Create(new { name = "x", from = "2026-12-02T00:00:00Z", to = "2026-12-01T00:00:00Z" }))).StatusCode);
    }

    [Fact]
    public async Task A_repeated_complete_snapshot_retires_nothing_and_a_row_that_returns_is_active_again()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var eli = await fx.SignInAsync("demo:eli.east");
        async Task<List<string>> AssetsAsync() => [.. (await eli.GetAsync("east", "/api/v1/assets")).GetProperty("items").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).Order()];
        async Task<int> ServicesAsync() => (await eli.GetAsync("east", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").GetArrayLength();
        var assets = await AssetsAsync();
        var services = await ServicesAsync();
        Assert.Contains("ws-102", assets);

        // The same complete snapshot again: every row is an exact duplicate, and none of them is absent.
        var same = await ops.ImportFileAsync("east", "east-cmdb", "east/cmdb-snapshot.json", complete: true);
        Assert.Equal(0, same.GetProperty("counts").GetProperty("accepted").GetInt32());
        Assert.Equal(assets, await AssetsAsync());
        Assert.Equal(services, await ServicesAsync());

        // A complete snapshot without one workstation retires exactly that asset.
        var path = Path.Combine(fx.RepoRoot, "fixtures", "payroll", "east", "cmdb-snapshot.json");
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        var rows = doc["tables"]!["cmdb_ci"]!.AsArray();
        rows.Remove(rows.First(r => r!["name"]!.GetValue<string>() == "ws-102"));
        await ops.ImportFileAsync("east", "east-cmdb", "east/cmdb-snapshot.json", complete: true, bytes: Encoding.UTF8.GetBytes(doc.ToJsonString()));
        Assert.Equal(assets.Where(a => a != "ws-102"), await AssetsAsync());
        Assert.Equal(services, await ServicesAsync());

        // The same file sent as a partial batch would have retired nothing; and when the row returns, the asset is active again.
        await ops.ImportFileAsync("east", "east-cmdb", "east/cmdb-snapshot.json", complete: true);
        Assert.Equal(assets, await AssetsAsync());
        var east = await eli.GetAsync("east", "/api/v1/readiness?" + CoveFixture.Window);
        // Both East flows are still matched to their service after the workstation came back.
        Assert.Equal(2, east.GetProperty("observedPqKeySelection").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Two_workers_racing_for_a_due_source_start_one_run()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var code = "it-sched-" + Guid.NewGuid().ToString("N")[..6];
        var created = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new
        {
            code,
            name = "Scheduled relay (test)",
            adapterKind = "cipherazzi.relay-sqlserver",
            scheduleMinutes = 60,
            config = new { server = "relay.example.test", database = "relay", userName = "cove_reader", passwordSecret = "relay-reader" },
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = Guid.Parse((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!);

        Guid siteId;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            siteId = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();

        async Task<bool> ClaimAsync(string worker)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "scheduler", "system");
            return await scope.ServiceProvider.GetRequiredService<ConnectorService>().ClaimAndQueueDueAsync(id, worker, CancellationToken.None);
        }
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => ClaimAsync("worker-" + i))));
        Assert.Equal(1, claims.Count(c => c));

        await using var check = fx.Factory.Services.CreateAsyncScope();
        check.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "test", "system");
        var db = check.ServiceProvider.GetRequiredService<CoveDbContext>();
        var run = await db.ImportRuns.SingleAsync(r => r.SourceInstanceId == id);
        // The claimed occurrence is on record once, tied to the run it started, with a token from the database sequence.
        var occurrence = await db.ScheduleOccurrences.AsNoTracking().SingleAsync(o => o.SubjectId == id);
        Assert.Equal((run.Id, "connector"), (occurrence.StartedId, occurrence.SubjectKind));
        Assert.True(occurrence.Token > 0);
        // The database itself refuses a second claim of the same occurrence, whatever the scheduler code does.
        db.ScheduleOccurrences.Add(new Cove.Domain.Entities.ScheduleOccurrence { SiteId = siteId, SubjectKind = "connector", SubjectId = id, DueAt = occurrence.DueAt, ClaimedBy = "stale-worker", ClaimedAt = DateTimeOffset.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
