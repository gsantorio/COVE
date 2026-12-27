using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Reporting;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Cove.Worker;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// The migration plan report, report schedules and the reporting views, against real PostgreSQL, queue and worker.
/// Totals are compared with the API in the same test because other classes write to the same database.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G3ReportTests(CoveFixture fx)
{
    private static async Task<JsonElement> SendAsync(CoveClient c, HttpMethod method, string site, string path, object? body, HttpStatusCode expect)
    {
        var response = await c.SendAsync(method, site, path, body is null ? null : JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"{method} {path} -> {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static async Task<JsonElement> WaitAsync(CoveClient c, string site, string id)
    {
        for (var i = 0; i < 240; i++)
        {
            var job = await c.GetAsync(site, "/api/v1/reports/" + id);
            if (job.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                Assert.True(job.GetProperty("status").GetString() == "succeeded", job.GetRawText());
                return job;
            }
            await Task.Delay(250);
        }
        throw new TimeoutException("Report " + id + " did not finish.");
    }

    private static async Task<byte[]> DownloadAsync(CoveClient c, string site, string id)
    {
        var job = await WaitAsync(c, site, id);
        var r = await c.SendAsync(HttpMethod.Get, site, $"/api/v1/reports/{id}/download");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(job.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return bytes;
    }

    private async Task<Guid> SiteIdAsync(string code)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.Where(s => s.Code == code).Select(s => s.Id).FirstAsync();
    }

    private async Task<T> InSiteAsync<T>(string code, Func<IServiceProvider, CoveDbContext, Task<T>> action, string actor = "test")
    {
        var siteId = await SiteIdAsync(code);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, actor, "system");
        return await action(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private static async Task<string> PayrollAsync(CoveClient c) => (await c.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray()
        .First(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString()!;

    // ---------- Migration plan ----------

    [Fact]
    public async Task The_plan_report_reconciles_with_the_budget_and_milestone_routes()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var payroll = await PayrollAsync(ana);
        foreach (var (key, track, date) in new[] { ("rpt-tls", "tls", "2032-03-01"), ("rpt-kx", "keyEstablishment", "2032-04-01"), ("rpt-sig", "signature", "2032-09-01") })
            await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/milestones", new { key, title = key + " (test)", track, targetDate = date, durationDays = 0, ownerName = "Dana Whitfield", serviceId = payroll }, HttpStatusCode.Created);
        var upgrade = (await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/upgrades", new { key = "rpt-upgrade", title = "Shared upgrade (test)", product = "Example Gateway", targetRelease = "9.1" }, HttpStatusCode.Created)).GetProperty("id").GetString();
        foreach (var service in (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().Take(2).Select(s => s.GetProperty("id").GetString()))
            await SendAsync(ana, HttpMethod.Put, "west", $"/api/v1/upgrades/{upgrade}/consumers", new { serviceId = service }, HttpStatusCode.OK);
        await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/budget/lines", new { key = "rpt-shared", period = "2032-01", category = "purchase", description = "Shared license (test)", amount = 1234.56, currency = "USD", upgradeId = upgrade }, HttpStatusCode.Created);

        var accepted = await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/reports", new { kind = "migrationPlan", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, HttpStatusCode.Accepted);
        var root = JsonDocument.Parse(await DownloadAsync(ana, "west", accepted.GetProperty("id").GetString()!)).RootElement;
        Assert.Equal(("west", "synthetic demo data", "detail"), (root.GetProperty("metadata").GetProperty("site").GetProperty("code").GetString(), root.GetProperty("metadata").GetProperty("notice").GetString(), root.GetProperty("metadata").GetProperty("audience").GetString()));
        var sections = root.GetProperty("sections").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!);
        List<JsonElement> Rows(string section) => [.. sections[section].GetProperty("rows").EnumerateArray()];

        var budget = await ana.GetAsync("west", "/api/v1/budget");
        static (string?, decimal, decimal, decimal, decimal) Money(JsonElement e) => (e.GetProperty("currency").GetString(), e.GetProperty("hours").GetDecimal(), e.GetProperty("labour").GetDecimal(), e.GetProperty("purchases").GetDecimal(), e.GetProperty("total").GetDecimal());
        Assert.Equal(budget.GetProperty("totals").EnumerateArray().Select(Money), Rows("costTotals").Select(Money));
        Assert.Equal(budget.GetProperty("periods").EnumerateArray().Select(p => (p.GetProperty("period").GetString(), Money(p))), Rows("costPeriods").Select(p => (p.GetProperty("period").GetString(), Money(p))));
        // Two services use the upgrade; its cost is in the month once.
        Assert.Equal(1234.56m, Rows("costPeriods").Single(p => p.GetProperty("period").GetString() == "2032-01").GetProperty("total").GetDecimal());
        Assert.Equal(1234.56m, Rows("costLines").Single(l => l.GetProperty("key").GetString() == "rpt-shared").GetProperty("amount").GetDecimal());

        var schedule = await ana.GetAsync("west", "/api/v1/milestones");
        static (string?, string?, string?, int) Dates(JsonElement m) => (m.GetProperty("key").GetString(), m.GetProperty("targetDate").GetString(), m.GetProperty("earliestDate").GetString(), m.GetProperty("slipDays").GetInt32());
        foreach (var (track, section, key) in new[] { ("tls", "milestonesTls", "rpt-tls"), ("keyEstablishment", "milestonesKeyEstablishment", "rpt-kx"), ("signature", "milestonesSignature", "rpt-sig") })
        {
            var expected = schedule.GetProperty("milestones").EnumerateArray().Where(m => m.GetProperty("track").GetString() == track).Select(Dates).ToList();
            Assert.Contains(expected, m => m.Item1 == key);
            Assert.Equal(expected, Rows(section).Select(Dates));
        }
        Assert.Equal((await ana.GetAsync("west", "/api/v1/obligations")).GetProperty("pending").GetInt32(), sections["scopeCounts"].GetProperty("metrics").GetProperty("pending").GetInt32());
        Assert.Equal((await ana.GetAsync("west", "/api/v1/exposure")).GetProperty("total").GetInt32(), sections["exposure"].GetProperty("total").GetInt32());
        Assert.Equal((await ana.GetAsync("west", "/api/v1/training")).GetProperty("withMissingCourses").GetInt32(), sections["trainingGaps"].GetProperty("total").GetInt32());

        foreach (var (format, magic) in new[] { ("pdf", "%PDF-"), ("xlsx", "PK"), ("csv", "PK") })
        {
            var job = await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/reports", new { kind = "migrationPlan", format, from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, HttpStatusCode.Accepted);
            Assert.StartsWith(magic, Encoding.Latin1.GetString(await DownloadAsync(ana, "west", job.GetProperty("id").GetString()!)), StringComparison.Ordinal);
        }

        // East's plan holds nothing of West's.
        var eli = await fx.SignInAsync("demo:eli.east");
        var east = await SendAsync(eli, HttpMethod.Post, "east", "/api/v1/reports", new { kind = "migrationPlan", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }, HttpStatusCode.Accepted);
        var text = Encoding.UTF8.GetString(await DownloadAsync(eli, "east", east.GetProperty("id").GetString()!));
        Assert.DoesNotContain("rpt-shared", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Payroll", text, StringComparison.Ordinal);
    }

    // ---------- Schedules ----------

    private Task<int> MakeDueAsync(Guid id) => InSiteAsync("west", (_, db) => db.ReportDefinitions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.NextRunAt, DateTimeOffset.UtcNow.AddMinutes(-2))));
    private Task<List<ReportJob>> JobsAsync(Guid id) => InSiteAsync("west", (_, db) => db.ReportJobs.AsNoTracking().Where(j => j.DefinitionId == id).ToListAsync());
    private ReportScheduler Scheduler() => ActivatorUtilities.CreateInstance<ReportScheduler>(fx.Factory.Services);
    private Task<bool> ClaimAsync(Guid id) => InSiteAsync("west", async (sp, db) => await new ReportSchedules(db, sp.GetRequiredService<ISiteContext>(), TimeProvider.System).ClaimAndQueueDueAsync(id, CancellationToken.None) is not null, "scheduler");
    private static async Task<JsonElement> ScheduleAsync(CoveClient c, Guid id) => (await c.GetAsync("west", "/api/v1/report-schedules")).GetProperty("items").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id);

    [Fact]
    public async Task A_due_schedule_yields_exactly_one_job_when_workers_race()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        var created = await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/report-schedules", new { name = "Race (test)", kind = "ownerActions", format = "csv", dailyAt = "06:00", filters = new { status = "all" } }, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(("demo:ana.west", false, "06:00", 1440), (created.GetProperty("owner").GetString(), created.GetProperty("paused").GetBoolean(), created.GetProperty("dailyAt").GetString(), created.GetProperty("windowMinutes").GetInt32()));
        Assert.True(created.GetProperty("nextRunAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        // Not due yet.
        Assert.False(await ClaimAsync(id));
        Assert.Empty(await JobsAsync(id));

        await MakeDueAsync(id);
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ClaimAsync(id))));
        await Task.WhenAll(Scheduler().TickAsync(CancellationToken.None), Scheduler().TickAsync(CancellationToken.None));
        var job = Assert.Single(await JobsAsync(id));
        Assert.True(claims.Count(c => c) <= 1);
        Assert.Equal("demo:ana.west", job.RequestedBy);
        // An ordinary job in the owner's site: it generates, downloads and shows on the schedule.
        Assert.NotEmpty(await DownloadAsync(ana, "west", job.PublicId));
        var after = await ScheduleAsync(ana, id);
        Assert.Equal((job.PublicId, "succeeded"), (after.GetProperty("lastReport").GetProperty("id").GetString(), after.GetProperty("lastReport").GetProperty("status").GetString()));
        Assert.True(after.GetProperty("nextRunAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.Equal("all", after.GetProperty("filters").GetProperty("status").GetString());

        // Two whole scheduler passes at once, on the next due run.
        await MakeDueAsync(id);
        await Task.WhenAll(Scheduler().TickAsync(CancellationToken.None), Scheduler().TickAsync(CancellationToken.None));
        Assert.Equal(2, (await JobsAsync(id)).Count);

        // Paused: due but not run. Nobody else may resume it, and another site does not see it.
        await SendAsync(ana, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = true }, HttpStatusCode.OK);
        await MakeDueAsync(id);
        Assert.False(await ClaimAsync(id));
        Assert.Equal(JsonValueKind.Null, (await ScheduleAsync(ana, id)).GetProperty("nextRunAt").ValueKind);
        await SendAsync(await fx.SignInAsync("demo:audit.west"), HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = false }, HttpStatusCode.Forbidden);
        var eli = await fx.SignInAsync("demo:eli.east");
        await SendAsync(eli, HttpMethod.Delete, "east", $"/api/v1/report-schedules/{id}", null, HttpStatusCode.NotFound);
        Assert.DoesNotContain((await eli.GetAsync("east", "/api/v1/report-schedules")).GetProperty("items").EnumerateArray(), s => s.GetProperty("id").GetGuid() == id);
        await SendAsync(ana, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = false }, HttpStatusCode.OK);
        await SendAsync(ana, HttpMethod.Delete, "west", $"/api/v1/report-schedules/{id}", null, HttpStatusCode.NoContent);
        // Finished reports outlive their schedule.
        Assert.Equal(2, (await JobsAsync(id)).Count);
    }

    [Fact]
    public async Task An_executive_can_neither_create_nor_change_nor_resume_a_schedule()
    {
        var (ana, exec) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:exec.west"));
        var request = new { name = "Refused (test)", kind = "ownerActions", format = "csv", dailyAt = "06:00", filters = new { status = "all" } };
        await SendAsync(exec, HttpMethod.Post, "west", "/api/v1/report-schedules", request, HttpStatusCode.Forbidden);
        var id = (await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/report-schedules", request, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        try
        {
            await SendAsync(exec, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = true }, HttpStatusCode.Forbidden);
            Assert.False((await ScheduleAsync(ana, id)).GetProperty("paused").GetBoolean());
            await SendAsync(ana, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = true }, HttpStatusCode.OK);
            await SendAsync(exec, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = false }, HttpStatusCode.Forbidden);
            Assert.True((await ScheduleAsync(ana, id)).GetProperty("paused").GetBoolean());
        }
        finally
        {
            await SendAsync(ana, HttpMethod.Delete, "west", $"/api/v1/report-schedules/{id}", null, HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task A_schedule_request_is_checked_like_a_report_request()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<string> RefusedAsync(object body) => Code(await SendAsync(ana, HttpMethod.Post, "west", "/api/v1/report-schedules", body, HttpStatusCode.UnprocessableEntity));
        Assert.Equal("invalid_schedule", await RefusedAsync(new { name = "x", kind = "suppliers", format = "csv" }));
        Assert.Equal("not_schedulable", await RefusedAsync(new { name = "x", kind = "baselineComparison", format = "pdf", everyMinutes = 60 }));
        Assert.Equal("unsupported_format", await RefusedAsync(new { name = "x", kind = "suppliers", format = "pdf", everyMinutes = 60 }));
        Assert.Equal("invalid_filter", await RefusedAsync(new { name = "x", kind = "suppliers", format = "csv", everyMinutes = 60, filters = new { siteId = "x" } }));
        Assert.Equal("invalid_name", await RefusedAsync(new { name = " ", kind = "suppliers", format = "csv", everyMinutes = 60 }));
        // No export entitlement, no schedule.
        await SendAsync(await fx.SignInAsync("demo:owner.west"), HttpMethod.Post, "west", "/api/v1/report-schedules", new { name = "x", kind = "suppliers", format = "csv", everyMinutes = 60 }, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(false, "export_entitlement_lost")]
    [InlineData(true, "site_membership_lost")]
    public async Task An_owner_who_lost_access_gets_no_report_and_the_reason_is_recorded(bool leavesSite, string reason)
    {
        var subject = "demo:schedule-" + (leavesSite ? "leaver" : "export") + ".west";
        var siteId = await SiteIdAsync("west");
        Task<int> BindAsync() => InSiteAsync("west", (_, db) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = siteId, SubjectKind = "user", Subject = subject, DisplayName = "Synthetic schedule owner", Role = Roles.Analyst, ExportEntitlement = true, CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        await BindAsync();
        try
        {
            var owner = await fx.SignInAsync(subject);
            var id = (await SendAsync(owner, HttpMethod.Post, "west", "/api/v1/report-schedules", new { name = "Access (test)", kind = "suppliers", format = "csv", everyMinutes = 60 }, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            await InSiteAsync("west", (_, db) => leavesSite ? db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync() : db.RoleBindings.Where(b => b.Subject == subject).ExecuteUpdateAsync(s => s.SetProperty(b => b.ExportEntitlement, false)));
            await MakeDueAsync(id);
            await Scheduler().TickAsync(CancellationToken.None);

            Assert.Empty(await JobsAsync(id));
            var ana = await fx.SignInAsync("demo:ana.west");
            var stopped = await ScheduleAsync(ana, id);
            Assert.Equal((true, reason), (stopped.GetProperty("paused").GetBoolean(), stopped.GetProperty("stoppedReason").GetString()));
            var audit = await InSiteAsync("west", (_, db) => db.AuditEvents.AsNoTracking().Where(a => a.Action == "report.schedule_stopped" && a.ResourceId == id.ToString()).ToListAsync());
            Assert.Contains(reason, Assert.Single(audit).DetailsJson, StringComparison.Ordinal);

            // Without the entitlement the owner cannot start it again; with it restored, the owner can.
            await SendAsync(owner, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = false }, HttpStatusCode.Forbidden);
            await InSiteAsync("west", (_, db) => db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync());
            await BindAsync();
            Assert.Equal(JsonValueKind.Null, (await SendAsync(owner, HttpMethod.Patch, "west", $"/api/v1/report-schedules/{id}", new { paused = false }, HttpStatusCode.OK)).GetProperty("stoppedReason").ValueKind);
            // An administrator can remove a schedule without being able to read its reports.
            await SendAsync(await fx.SignInAsync("demo:admin"), HttpMethod.Delete, "west", $"/api/v1/report-schedules/{id}", null, HttpStatusCode.NoContent);
        }
        finally { await InSiteAsync("west", (_, db) => db.RoleBindings.Where(b => b.Subject == subject).ExecuteDeleteAsync()); }
    }

    // ---------- Reporting views ----------

    private async Task AdminAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(fx.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>A login that is a member of cove_reporting and of nothing else. The password exists for this test container only.</summary>
    private async Task<string> ReportingLoginAsync(string name)
    {
        var password = "T!a1" + Guid.NewGuid().ToString("N");
        await AdminAsync($"""
            DROP ROLE IF EXISTS {name};
            CREATE ROLE {name} LOGIN PASSWORD '{password}' IN ROLE {BiViewsSql.Role};
            """);
        // One pooled connection, so a site left behind by the previous use would show.
        return new NpgsqlConnectionStringBuilder(fx.AdminConnectionString) { Username = name, Password = password, MaxPoolSize = 1, ApplicationName = name }.ConnectionString;
    }

    private static async Task<List<object?[]>> QueryAsync(string connection, Guid? site, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        if (site is { } id)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('cove.site_id', @s, false)", conn);
            set.Parameters.AddWithValue("s", id.ToString());
            await set.ExecuteNonQueryAsync();
        }
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<object?[]>();
        while (await reader.ReadAsync())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add([.. row.Select(v => v switch { DBNull => null, DateTime { Kind: DateTimeKind.Utc } t => new DateTimeOffset(t), _ => v })]);
        }
        return rows;
    }

    [Fact]
    public async Task Reporting_views_show_one_site_agree_with_the_api_and_show_nothing_without_a_site()
    {
        // Safe to run again, and removable.
        await AdminAsync(BiViewsSql.Create);
        await AdminAsync(BiViewsSql.Create);
        await AdminAsync(BiViewsSql.Drop);
        await AdminAsync(BiViewsSql.Create);
        var (west, east) = (await ReportingLoginAsync("bi_test_west"), await ReportingLoginAsync("bi_test_east"));
        var sites = new[] { ("west", west, await fx.SignInAsync("demo:ana.west")), ("east", east, await fx.SignInAsync("demo:eli.east")) };
        // Same key in both sites, so a leak would show as a second row.
        foreach (var (site, _, user) in sites)
        {
            await SendAsync(user, HttpMethod.Post, site, "/api/v1/milestones", new { key = "rpt-bi", title = "Reporting view (test) " + site, track = "tls", targetDate = "2032-05-01", durationDays = 0 }, HttpStatusCode.Created);
            await SendAsync(user, HttpMethod.Post, site, "/api/v1/budget/lines", new { key = "rpt-bi-labour", period = "2032-05", category = "labour", description = "Reporting view (test)", hours = 3.33, rate = 33.35, currency = "USD" }, HttpStatusCode.Created);
        }
        // A finding in West when no other class has made one yet, removed again because other classes count findings.
        var added = !await InSiteAsync("west", (_, db) => db.Findings.AnyAsync());
        if (added)
            await InSiteAsync("west", async (_, db) =>
            {
                var profile = new PolicyProfile { Key = "rpt-bi-fictional", Name = "Fictional (test)", Fictional = true, CreatedBy = "test", CreatedAt = DateTimeOffset.UtcNow };
                db.AddRange(profile, new Finding { Key = "rpt-bi", ProfileId = profile.Id, RuleKey = "r", PolicyFamily = "f", Purpose = "keyEstablishment", Title = "Synthetic finding (test)", Status = "open", CurrentResult = "fail", FirstDetectedAt = DateTimeOffset.UtcNow, LastAssessedAt = DateTimeOffset.UtcNow });
                return await db.SaveChangesAsync();
            });
        try { foreach (var (site, connection, user) in sites) await CompareAsync(site, connection, user); }
        finally
        {
            if (added) await InSiteAsync("west", async (_, db) => await db.Findings.Where(f => f.Key == "rpt-bi").ExecuteDeleteAsync() + await db.PolicyProfiles.Where(p => p.Key == "rpt-bi-fictional").ExecuteDeleteAsync());
        }
    }

    /// <summary>Every view, read with this site's context, against what the API tells a user of the site.</summary>
    private async Task CompareAsync(string site, string connection, CoveClient user)
    {
        var id = await SiteIdAsync(site);
        Task<List<object?[]>> Q(string sql) => QueryAsync(connection, id, sql);
        foreach (var (view, _) in BiViewsSql.Views)
            Assert.All(await Q($"SELECT DISTINCT \"SiteId\", \"SiteCode\" FROM bi.\"{view}\""), r => Assert.Equal((id, site), ((Guid)r[0]!, (string)r[1]!)));

        var services = (await user.GetAsync(site, "/api/v1/services?limit=100&" + CoveFixture.Window)).GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(services);
        Assert.Equal(services.Select(s => (s.GetProperty("id").GetGuid(), s.GetProperty("name").GetString(), s.GetProperty("owner") is { ValueKind: JsonValueKind.Object } o ? o.GetProperty("name").GetString() : null)).Order(),
            (await Q("SELECT \"ServiceId\", \"ServiceName\", \"OwnerName\" FROM bi.\"Services\"")).Select(r => ((Guid)r[0]!, (string?)r[1], (string?)r[2])).Order());

        var findings = (await user.GetAsync(site, "/api/v1/findings")).GetProperty("items").EnumerateArray().Select(f => (f.GetProperty("publicId").GetString(), f.GetProperty("status").GetString(), f.GetProperty("currentResult").GetString())).ToList();
        if (site == "west") Assert.NotEmpty(findings);
        Assert.Equal(findings.Order(), (await Q("SELECT \"FindingId\", \"Status\", \"CurrentResult\" FROM bi.\"Findings\"")).Select(r => ((string?)r[0], (string?)r[1], (string?)r[2])).Order());

        var coverage = await user.GetAsync(site, "/api/v1/coverage");
        var inputs = (await Q("SELECT COUNT(DISTINCT \"SystemId\")::int, COUNT(DISTINCT CASE WHEN \"IsExcluded\" THEN \"SystemId\" END)::int FROM bi.\"CoverageInputs\"")).Single();
        Assert.Equal((coverage.GetProperty("population").GetInt32(), coverage.GetProperty("excluded").GetInt32()), ((int)inputs[0]!, (int)inputs[1]!));
        var areas = coverage.GetProperty("systems").EnumerateArray().SelectMany(s => s.GetProperty("areas").EnumerateArray().Select(a => (s.GetProperty("id").GetGuid(), a.GetProperty("area").GetString(), a.GetProperty("latestEvidenceAt") is { ValueKind: JsonValueKind.String } t ? t.GetDateTimeOffset() : (DateTimeOffset?)null)));
        Assert.Equal(areas.Order(), (await Q("SELECT \"SystemId\", \"Area\", \"LatestEvidenceAt\" FROM bi.\"CoverageInputs\" WHERE \"Area\" IS NOT NULL")).Select(r => ((Guid)r[0]!, (string?)r[1], (DateTimeOffset?)r[2])).Order());

        var milestones = (await user.GetAsync(site, "/api/v1/milestones")).GetProperty("milestones").EnumerateArray().Select(m => (m.GetProperty("key").GetString(), m.GetProperty("track").GetString(), m.GetProperty("targetDate").GetString()));
        Assert.Equal(milestones.Order(), (await Q("SELECT \"MilestoneKey\", \"Track\", to_char(\"TargetDate\", 'YYYY-MM-DD') FROM bi.\"Milestones\"")).Select(r => ((string?)r[0], (string?)r[1], (string?)r[2])).Order());

        var budget = (await user.GetAsync(site, "/api/v1/budget")).GetProperty("periods").EnumerateArray().Select(p => (p.GetProperty("period").GetString(), p.GetProperty("currency").GetString(), p.GetProperty("total").GetDecimal()));
        Assert.Equal(budget.Order(), (await Q("SELECT \"Period\", \"Currency\", SUM(\"Amount\") FROM bi.\"BudgetLines\" WHERE NOT \"IsWithdrawn\" GROUP BY \"Period\", \"Currency\"")).Select(r => ((string?)r[0], (string?)r[1], (decimal)r[2]!)).Order());

        var observed = (await user.GetAsync(site, "/api/v1/readiness?" + CoveFixture.Window)).GetProperty("observedPqKeySelection");
        var classes = (await Q("SELECT \"KeyClass\", SUM(\"FlowCount\")::bigint FROM bi.\"FlowSummary\" WHERE \"ServiceId\" IS NOT NULL AND \"ObservedOn\" = '2026-12-01' GROUP BY \"KeyClass\"")).ToDictionary(r => (string)r[0]!, r => (long)r[1]!);
        Assert.Equal((observed.GetProperty("total").GetInt64(), observed.GetProperty("hybrid").GetInt64(), observed.GetProperty("classical").GetInt64()), (classes.Values.Sum(), classes.GetValueOrDefault("hybrid"), classes.GetValueOrDefault("classical")));

        // The batch docs/powerbi.md tells report authors to use, with this site and with one that does not exist.
        string Batch(Guid value) => $"SET cove.site_id = '{value}'; SELECT \"ServiceId\", \"ServiceName\", \"OwnerName\" FROM bi.\"Services\";";
        Assert.Equal(services.Count, (await QueryAsync(connection, null, Batch(id))).Count);
        Assert.Empty(await QueryAsync(connection, null, Batch(Guid.NewGuid())));

        // The same login on the same pooled connection, with no site: nothing, not everything.
        foreach (var (view, _) in BiViewsSql.Views) Assert.Equal(0, (int)(await QueryAsync(connection, null, $"SELECT count(*)::int FROM bi.\"{view}\"")).Single()[0]!);
    }

    [Fact]
    public async Task The_reporting_role_reads_the_views_and_nothing_else()
    {
        await AdminAsync(BiViewsSql.Create);
        var connection = await ReportingLoginAsync("bi_test_limits");
        var west = await SiteIdAsync("west");
        Assert.NotEmpty(await QueryAsync(connection, west, "SELECT \"ServiceId\" FROM bi.\"Services\""));
        async Task DeniedAsync(string cs, string sql) => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => QueryAsync(cs, west, sql))).SqlState);
        var tables = await InSiteAsync("west", (_, db) => Task.FromResult(db.Model.GetEntityTypes().Select(t => (t.GetTableName() ?? t.GetViewName())!).Distinct().ToList()));
        Assert.Contains("SourceRecordRevisions", tables);
        Assert.Contains("AccountNames", tables);
        foreach (var table in tables) await DeniedAsync(connection, $"SELECT * FROM \"{table}\" LIMIT 1");
        foreach (var sql in new[]
        {
            "UPDATE \"Services\" SET \"Name\" = 'x'", "ALTER TABLE \"Services\" DISABLE ROW LEVEL SECURITY", "CREATE VIEW public.\"Mine\" AS SELECT 1 AS x", "CREATE VIEW bi.\"Mine\" AS SELECT 1 AS x",
            "CREATE OR REPLACE VIEW bi.\"Services\" AS SELECT 1 AS x", "GRANT cove_app TO bi_test_limits", "SELECT \"PurgeAuditEvents\"(400, 500, 'x')",
        }) await DeniedAsync(connection, sql);
        foreach (var (view, _) in BiViewsSql.Views)
            Assert.Equal([true, false, false, false], (await QueryAsync(connection, west, string.Join(", ", new[] { "SELECT", "INSERT", "UPDATE", "DELETE" }.Select(p => $"has_table_privilege('bi.\"{view}\"', '{p}')")).Insert(0, "SELECT "))).Single().Select(v => (bool)v!));
        // Nothing but the reporting role was granted the views.
        await DeniedAsync(fx.AppConnectionString, "SELECT \"ServiceId\" FROM bi.\"Services\" LIMIT 1");
        // A site stored on the account applies to each new session, so a query that names no site shows that site and no other.
        await AdminAsync($"ALTER ROLE bi_test_limits SET cove.site_id = '{west}'");
        NpgsqlConnection.ClearAllPools();
        Assert.Equal([west], (await QueryAsync(connection, null, "SELECT DISTINCT \"SiteId\" FROM bi.\"Services\"")).Select(r => (Guid)r[0]!));
        // It is a default and not a lock: PostgreSQL lets the session choose again, and a query still reads one site at a time. docs/powerbi.md says what follows from it.
        var east = await SiteIdAsync("east");
        Assert.Equal([east], (await QueryAsync(connection, east, "SELECT DISTINCT \"SiteId\" FROM bi.\"Services\"")).Select(r => (Guid)r[0]!));
    }
}
