using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Cove.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// Reports through the real API, queue, worker and PostgreSQL. Totals are compared with the API in the same test, never with
/// fixed numbers, because other test classes import data into the same database.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ReportTests(CoveFixture fx)
{
    private static object Request(string kind, string format, object? filters = null) => new { kind, format, from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", filters };

    private static async Task<HttpResponseMessage> PostAsync(CoveClient c, string site, object body, string? key = null)
    {
        var content = JsonContent.Create(body);
        if (key is not null) content.Headers.Add("Idempotency-Key", key);
        return await c.SendAsync(HttpMethod.Post, site, "/api/v1/reports", content);
    }

    private static async Task<string> AcceptedAsync(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.Accepted, $"{(int)r.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(body.GetProperty("statusUrl").GetString(), r.Headers.Location!.OriginalString);
        return body.GetProperty("id").GetString()!;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage r, HttpStatusCode expect)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expect, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()!;
    }

    private static async Task<JsonElement> WaitAsync(CoveClient c, string site, string id, string expect = "succeeded")
    {
        for (var i = 0; i < 240; i++)
        {
            var job = await c.GetAsync(site, "/api/v1/reports/" + id);
            if (job.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                Assert.True(job.GetProperty("status").GetString() == expect, job.GetRawText());
                return job;
            }
            await Task.Delay(250);
        }
        throw new TimeoutException("Report " + id + " did not finish.");
    }

    private static Task<HttpResponseMessage> DownloadAsync(CoveClient c, string site, string id) => c.SendAsync(HttpMethod.Get, site, $"/api/v1/reports/{id}/download");

    /// <summary>Requests, waits and downloads; checks the headers and that the bytes are the recorded ones.</summary>
    private static async Task<(JsonElement Job, byte[] Content)> RunAsync(CoveClient c, string site, object body)
    {
        var job = await WaitAsync(c, site, await AcceptedAsync(await PostAsync(c, site, body)));
        var r = await DownloadAsync(c, site, job.GetProperty("id").GetString()!);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(job.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Equal(job.GetProperty("sizeBytes").GetInt64(), bytes.LongLength);
        Assert.Equal("attachment", r.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(job.GetProperty("fileName").GetString(), r.Content.Headers.ContentDisposition.FileName!.Trim('"'));
        Assert.True(r.Headers.CacheControl!.NoStore);
        Assert.Equal("nosniff", string.Join(',', r.Headers.GetValues("X-Content-Type-Options")));
        return (job, bytes);
    }

    private static Dictionary<string, JsonElement> Sections(byte[] json) =>
        JsonDocument.Parse(json).RootElement.GetProperty("sections").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!);

    private static string WindowOf(JsonElement job) => CoveFixture.Window + "&asOf=" + Uri.EscapeDataString(job.GetProperty("asOf").GetString()!);

    private static string ReadZip(byte[] bytes, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private async Task<T> InSiteAsync<T>(string code, Func<IServiceProvider, CoveDbContext, Guid, Task<T>> action)
    {
        Guid siteId;
        await using (var lookup = fx.Factory.Services.CreateAsyncScope()) siteId = await lookup.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.Where(s => s.Code == code).Select(s => s.Id).FirstAsync();
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "test", "system");
        return await action(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>(), siteId);
    }

    /// <summary>A job row with no message behind it, so it stays queued until a test delivers it.</summary>
    private Task<ReportJob> UndeliveredAsync(string kind, Func<CoveDbContext, Task<ReportGrant>> grant) => InSiteAsync("west", async (_, db, _) =>
    {
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var now = DateTimeOffset.UtcNow;
        var parameters = new ReportParameters(from, from.AddDays(1), now, null, null, null, ReportCatalog.NormalizeFilters(kind, null), await grant(db));
        var job = new ReportJob { Kind = kind, Format = "json", Status = "queued", RequestedBy = "demo:ana.west", CreatedAt = now, ParametersJson = JsonSerializer.Serialize(parameters, Canonical.Json) };
        db.ReportJobs.Add(job);
        await db.SaveChangesAsync();
        return await db.ReportJobs.AsNoTracking().FirstAsync(j => j.Id == job.Id);
    });

    private static async Task<ReportGrant> AnaAsync(CoveDbContext db)
    {
        var bindings = await db.RoleBindings.AsNoTracking().Where(b => b.Subject == "demo:ana.west").ToListAsync();
        return new ReportGrant([.. bindings.Select(b => b.Id)], [.. bindings.Select(b => b.Role).Distinct()]);
    }

    private string[] Files(Guid siteId)
    {
        var dir = Path.Combine(fx.Options.EvidenceStore.DirectoryPath!, "reports", siteId.ToString("N"));
        return Directory.Exists(dir) ? Directory.GetFiles(dir) : [];
    }

    [Fact]
    public async Task Executive_summary_reconciles_with_the_api_in_json_and_renders_as_pdf()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (job, content) = await RunAsync(ana, "west", Request("executiveReadiness", "json"));
        var sections = Sections(content);
        JsonElement Metric(string section, string key) => sections[section].GetProperty("metrics").GetProperty(key);
        var readiness = await ana.GetAsync("west", "/api/v1/readiness?" + WindowOf(job));
        var coverage = await ana.GetAsync("west", "/api/v1/coverage?" + WindowOf(job));
        var capability = await ana.GetAsync("west", "/api/v1/capability?" + WindowOf(job));
        var observed = readiness.GetProperty("observedPqKeySelection");
        var confirmed = readiness.GetProperty("confirmedPqKeyEstablishment");
        Assert.True(observed.GetProperty("total").GetInt32() > 0);
        foreach (var key in new[] { "hybrid", "postQuantum", "classical", "unknown", "total" })
        {
            Assert.Equal(observed.GetProperty(key).GetInt32(), Metric("observedAdoption", key).GetInt32());
            Assert.Equal(confirmed.GetProperty(key).GetInt32(), Metric("confirmedEstablishment", key).GetInt32());
        }
        Assert.Equal(observed.GetProperty("pqRate").GetRawText().Where(c => !char.IsWhiteSpace(c)), Metric("observedAdoption", "pqRate").GetRawText().Where(c => !char.IsWhiteSpace(c)));
        foreach (var key in new[] { "population", "excluded", "eligible", "full", "partial", "stale", "unseen" }) Assert.Equal(coverage.GetProperty(key).GetInt32(), Metric("discoveryCoverage", key).GetInt32());
        foreach (var key in new[] { "offered", "negative", "conflicting", "untested", "total" }) Assert.Equal(capability.GetProperty(key).GetInt32(), Metric("serviceCapability", key).GetInt32());
        var metadata = JsonDocument.Parse(content).RootElement.GetProperty("metadata");
        Assert.Equal(("west", "synthetic demo data", "aggregate"), (metadata.GetProperty("site").GetProperty("code").GetString(), metadata.GetProperty("notice").GetString(), metadata.GetProperty("audience").GetString()));
        Assert.Equal(readiness.GetProperty("freshness").GetProperty("sources").GetArrayLength(), metadata.GetProperty("sources").GetArrayLength());

        // The front page words the same numbers, and leaves the word "not known" where there are none.
        var front = sections["frontPage"];
        var (offered, addresses) = (capability.GetProperty("offered").GetInt32(), capability.GetProperty("total").GetInt32());
        // Without a single current test there is no count to state; the seed alone brings no scan.
        var tested = capability.GetProperty("untested").GetInt32() < addresses;
        Assert.StartsWith(tested ? $"{offered} of {addresses} server address" : "Not known: ", front.GetProperty("headline").GetString(), StringComparison.Ordinal);
        string Value(string key) => front.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("key").GetString() == key).GetProperty("value").GetString()!;
        Assert.EndsWith($"({observed.GetProperty("hybrid").GetInt32() + observed.GetProperty("postQuantum").GetInt32()} of {observed.GetProperty("total").GetInt32()})", Value("connections"), StringComparison.Ordinal);
        var certificates = (await ana.GetAsync("west", "/api/v1/certificates")).GetProperty("total").GetInt32();
        Assert.Contains($" of {certificates}", certificates == 0 ? " of 0" : Value("certificates"), StringComparison.Ordinal);
        if ((await ana.GetAsync("west", "/api/v1/budget")).GetProperty("totals").GetArrayLength() == 0) Assert.Equal("Not known", Value("cost"));
        if ((await ana.GetAsync("west", "/api/v1/exposure")).GetProperty("total").GetInt32() == 0) Assert.Equal("Not known", Value("risks"));

        var (_, pdf) = await RunAsync(ana, "west", Request("executiveReadiness", "pdf"));
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);

        var actions = await InSiteAsync("west", (_, db, _) => db.AuditEvents.Where(a => a.ResourceKind == "report").Select(a => a.Action).Distinct().ToListAsync());
        Assert.Superset(new HashSet<string> { "report.requested", "report.generated", "report.downloaded" }, actions.ToHashSet());
    }

    [Fact]
    public async Task Evidence_register_reconciles_with_the_api_and_keeps_its_filters()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (job, zip) = await RunAsync(ana, "west", Request("evidenceRegister", "csv", new { classification = "classical" }));
        var api = await ana.GetAsync("west", "/api/v1/observations?classification=classical&limit=100&" + WindowOf(job));
        var total = api.GetProperty("total").GetInt32();
        Assert.True(total > 0);
        Assert.Equal(total, job.GetProperty("rowCount").GetInt32());
        var lines = ReadZip(zip, "observations.csv").TrimEnd('\n').Split('\n');
        Assert.Equal(total, lines.Length - 1);
        foreach (var item in api.GetProperty("items").EnumerateArray()) Assert.Contains(lines, l => l.StartsWith(item.GetProperty("id").GetString()!, StringComparison.Ordinal));
        using var metadata = JsonDocument.Parse(ReadZip(zip, "metadata.json"));
        Assert.Equal("classical", metadata.RootElement.GetProperty("filters").GetProperty("classification").GetString());

        // The same request again, at the same cutoff, lists the same rows byte for byte.
        var again = await RunAsync(ana, "west", new { kind = "evidenceRegister", format = "csv", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z", asOf = job.GetProperty("asOf").GetString(), filters = new { classification = "classical" } });
        Assert.Equal(ReadZip(zip, "observations.csv"), ReadZip(again.Content, "observations.csv"));
    }

    [Fact]
    public async Task Every_kind_and_format_generates_and_detail_lists_match_the_api()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        // Connector health is for who may open Connections. An analyst is refused it; the full-access account makes it.
        var all = await fx.SignInAsync("demo:all");
        CoveClient By(string kind) => kind == "connectorHealth" ? all : ana;
        var kinds = await ana.GetAsync("west", "/api/v1/reports/kinds");
        Assert.Equal(15, kinds.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ana, "west", Request("connectorHealth", "csv"))).StatusCode);
        async Task<string> Snapshot(string name) => (await (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/snapshots", JsonContent.Create(new { name, from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" })))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var (baseline, current) = (await Snapshot("report baseline"), await Snapshot("report current"));
        var rows = new Dictionary<string, int>();
        foreach (var kind in kinds.GetProperty("items").EnumerateArray())
        {
            var name = kind.GetProperty("kind").GetString()!;
            foreach (var format in kind.GetProperty("formats").EnumerateArray().Select(f => f.GetString()!))
            {
                var (job, _) = await RunAsync(By(name), "west", name == "baselineComparison" ? new { kind = name, format, snapshotId = current, baselineSnapshotId = baseline } : Request(name, format));
                if (job.GetProperty("rowCount").ValueKind == JsonValueKind.Number) rows[name] = job.GetProperty("rowCount").GetInt32();
            }
        }
        foreach (var (kind, path) in new[] { ("certificates", "certificates"), ("suppliers", "suppliers"), ("exceptions", "exceptions"), ("dataQuality", "matches?status=open"), ("connectorHealth", "connectors") })
            Assert.Equal((await By(kind).GetAsync("west", "/api/v1/" + path)).GetProperty("total").GetInt32(), rows[kind]);

        Assert.Equal("snapshot_required", await CodeAsync(await PostAsync(ana, "west", Request("baselineComparison", "pdf")), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("unsupported_format", await CodeAsync(await PostAsync(ana, "west", Request("inventory", "pdf")), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("invalid_filter", await CodeAsync(await PostAsync(ana, "west", Request("certificates", "csv", new { siteId = Guid.NewGuid() })), HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Executive_viewer_gets_aggregates_only_and_export_needs_its_entitlement()
    {
        // The seeded executive viewer has no export entitlement.
        var plain = await fx.SignInAsync("demo:exec.west");
        Assert.Equal(403, (int)(await PostAsync(plain, "west", Request("executiveReadiness", "pdf"))).StatusCode);
        var owner = await fx.SignInAsync("demo:owner.west");
        Assert.Equal(403, (int)(await PostAsync(owner, "west", Request("ownerActions", "csv"))).StatusCode);

        // A second synthetic executive viewer with export, known to this test database only.
        const string subject = "demo:exec-export.west";
        await InSiteAsync("west", async (_, db, siteId) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = siteId, SubjectKind = "user", Subject = subject, DisplayName = "Synthetic executive with export", Role = Roles.ExecutiveViewer, ExportEntitlement = true, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        try
        {
            var exec = await fx.SignInAsync(subject);
            var (executive, _) = await RunAsync(exec, "west", Request("executiveReadiness", "pdf"));
            foreach (var kind in new[] { "evidenceRegister", "federalPlan", "federalInventory", "protocolRegister", "certificateRegister" })
                Assert.Equal(403, (int)(await PostAsync(exec, "west", Request(kind, "csv"))).StatusCode);

            var ana = await fx.SignInAsync("demo:ana.west");
            var (detail, _) = await RunAsync(ana, "west", Request("suppliers", "csv"));
            var id = detail.GetProperty("id").GetString()!;
            Assert.Equal(403, await exec.StatusAsync("west", "/api/v1/reports/" + id));
            Assert.Equal(403, (int)(await DownloadAsync(exec, "west", id)).StatusCode);
            var listed = (await exec.GetAsync("west", "/api/v1/reports")).GetProperty("items").EnumerateArray().Select(j => j.GetProperty("kind").GetString()).Distinct();
            Assert.Empty(listed.Except(["executiveReadiness", "baselineComparison"]));
            // An executive viewer fetches the finished report without the right to create one, and the audit log names them.
            var ready = executive.GetProperty("id").GetString()!;
            Assert.Equal(200, (int)(await DownloadAsync(plain, "west", ready)).StatusCode);
            Assert.True(await InSiteAsync("west", (_, db, _) => db.AuditEvents.AnyAsync(a => a.Action == "report.downloaded" && a.Actor == "demo:exec.west" && a.DetailsJson!.Contains(ready))));
            // A role that is neither an executive viewer nor holds the right stays refused, though it reads the plan.
            foreach (var account in new[] { "demo:owner.west", "demo:review.west", "demo:steward.west" })
                Assert.Equal(403, (int)(await DownloadAsync(await fx.SignInAsync(account), "west", ready)).StatusCode);
        }
        finally { await InSiteAsync("west", (_, db, _) => db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task An_executive_viewer_fetches_the_two_leadership_reports_and_no_other_kind()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var all = await fx.SignInAsync("demo:all");
        var exec = await fx.SignInAsync("demo:exec.west");
        async Task<string> Snapshot(string name) => (await (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/snapshots", JsonContent.Create(new { name, from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" })))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var (baseline, current) = (await Snapshot("leadership baseline"), await Snapshot("leadership current"));
        foreach (var kind in (await ana.GetAsync("west", "/api/v1/reports/kinds")).GetProperty("items").EnumerateArray())
        {
            var name = kind.GetProperty("kind").GetString()!;
            var format = kind.GetProperty("formats")[0].GetString()!;
            var body = name == "baselineComparison" ? new { kind = name, format, snapshotId = current, baselineSnapshotId = baseline } : Request(name, format);
            var (job, _) = await RunAsync(name == "connectorHealth" ? all : ana, "west", body);
            var fetched = (int)(await DownloadAsync(exec, "west", job.GetProperty("id").GetString()!)).StatusCode;
            Assert.True(fetched == (name is "executiveReadiness" or "baselineComparison" ? 200 : 403), $"{name} -> {fetched}");
            Assert.Equal(403, (int)(await PostAsync(exec, "west", body)).StatusCode);
        }

        // Another site's report stays out of reach.
        var (east, _) = await RunAsync(await fx.SignInAsync("demo:eli.east"), "east", Request("executiveReadiness", "pdf"));
        var id = east.GetProperty("id").GetString()!;
        Assert.Equal(404, (int)(await DownloadAsync(exec, "west", id)).StatusCode);
        Assert.Equal(403, (int)(await DownloadAsync(exec, "east", id)).StatusCode);

        // Who can make one is told as roles, never as people.
        var makers = (await exec.GetAsync("west", "/api/v1/reports")).GetProperty("makers").EnumerateArray().Select(m => m.GetString()!).ToList();
        Assert.Contains(Roles.Analyst, makers);
        Assert.Empty(makers.Except(Roles.All));
    }

    [Fact]
    public async Task A_role_that_may_not_read_the_plan_gets_no_executive_report()
    {
        // The front page holds the plan's cost and dates, which an integration operator cannot read in the console either.
        const string subject = "demo:ops-export.west";
        await InSiteAsync("west", async (_, db, siteId) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = siteId, SubjectKind = "user", Subject = subject, DisplayName = "Synthetic operator with export", Role = Roles.IntegrationOperator, ExportEntitlement = true, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        try
        {
            var operatorClient = await fx.SignInAsync(subject);
            Assert.Equal(403, await operatorClient.StatusAsync("west", "/api/v1/budget"));
            Assert.Equal(403, (int)(await PostAsync(operatorClient, "west", Request("executiveReadiness", "pdf"))).StatusCode);
        }
        finally { await InSiteAsync("west", (_, db, _) => db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task Another_site_cannot_see_or_download_a_report()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var (job, _) = await RunAsync(ana, "west", Request("inventory", "json"));
        var id = job.GetProperty("id").GetString()!;
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(404, await eli.StatusAsync("east", "/api/v1/reports/" + id));
        Assert.Equal(404, (int)(await DownloadAsync(eli, "east", id)).StatusCode);
        Assert.Equal(403, (int)(await DownloadAsync(eli, "west", id)).StatusCode);
        Assert.DoesNotContain((await eli.GetAsync("east", "/api/v1/reports")).GetProperty("items").EnumerateArray(), j => j.GetProperty("id").GetString() == id);

        // An east report holds nothing from west.
        var (_, east) = await RunAsync(eli, "east", Request("inventory", "json"));
        var west = (await ana.GetAsync("west", "/api/v1/services?limit=100&" + CoveFixture.Window)).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("id").GetString()!).ToList();
        Assert.NotEmpty(west);
        var text = Encoding.UTF8.GetString(east);
        Assert.All(west, s => Assert.DoesNotContain(s, text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_report_cannot_be_downloaded_early_and_redelivery_changes_nothing()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var job = await UndeliveredAsync("suppliers", AnaAsync);
        Assert.Equal("report_not_ready", await CodeAsync(await DownloadAsync(ana, "west", job.PublicId), HttpStatusCode.Conflict));

        // Two replicas receive the work at the same time, then the queue hands it out again, with the old and a new message ID.
        var consumer = fx.Factory.Services.GetRequiredService<ReportConsumer>();
        var before = Files(job.SiteId);
        var message = Guid.NewGuid();
        await Task.WhenAll(consumer.ProcessAsync(message, job.SiteId, job.Id, CancellationToken.None), consumer.ProcessAsync(Guid.NewGuid(), job.SiteId, job.Id, CancellationToken.None));
        var done = await WaitAsync(ana, "west", job.PublicId);
        await consumer.ProcessAsync(message, job.SiteId, job.Id, CancellationToken.None);
        await consumer.ProcessAsync(Guid.NewGuid(), job.SiteId, job.Id, CancellationToken.None);
        Assert.Equal(done.GetRawText(), (await ana.GetAsync("west", "/api/v1/reports/" + job.PublicId)).GetRawText());
        Assert.Single(Files(job.SiteId).Except(before));
        Assert.Equal(1, await InSiteAsync("west", (_, db, _) => db.AuditEvents.CountAsync(a => a.Action == "report.generated" && a.ResourceId == job.Id.ToString())));
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(ana, "west", job.PublicId)).StatusCode);
    }

    [Fact]
    public async Task A_revoked_grant_stops_generation()
    {
        var job = await UndeliveredAsync("suppliers", _ => Task.FromResult(new ReportGrant([Guid.NewGuid()], [Roles.Analyst])));
        await fx.Factory.Services.GetRequiredService<ReportConsumer>().ProcessAsync(Guid.NewGuid(), job.SiteId, job.Id, CancellationToken.None);
        var ana = await fx.SignInAsync("demo:ana.west");
        var failed = await WaitAsync(ana, "west", job.PublicId, "failed");
        Assert.Equal("authorization_changed", failed.GetProperty("failureCode").GetString());
        Assert.Equal("report_not_ready", await CodeAsync(await DownloadAsync(ana, "west", job.PublicId), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task An_idempotency_key_returns_the_first_job_and_refuses_other_content()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var key = Guid.NewGuid().ToString();
        var first = await AcceptedAsync(await PostAsync(ana, "west", Request("suppliers", "csv"), key));
        Assert.Equal(first, await AcceptedAsync(await PostAsync(ana, "west", Request("suppliers", "csv"), key)));
        Assert.Equal("idempotency_conflict", await CodeAsync(await PostAsync(ana, "west", Request("suppliers", "xlsx"), key), HttpStatusCode.Conflict));
        await WaitAsync(ana, "west", first);
    }
}
