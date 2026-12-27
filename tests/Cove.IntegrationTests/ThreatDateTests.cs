using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The threat date a site assumes: who may set it, what is kept of it, and the exposure sums that use it.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ThreatDateTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InSiteAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "ana", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private async Task<Guid> NewSiteAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    }

    [Fact]
    public async Task Authorities_that_outlive_the_threat_date_are_listed_with_the_last_to_end_first()
    {
        var site = await NewSiteAsync();
        Task<OutlivingAuthoritiesDto?> Read() => InSiteAsync(site, (services, _) => services.GetRequiredService<AuthorityQueries>().OutlivingAsync(CancellationToken.None));
        await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "ca", Name = "ca", AdapterKind = "adcs", PermittedEvidenceStates = "observed", CreatedAt = Now.AddDays(-50) };
            Certificate C(char id, string name, int year, string key, int? bits, char? issuer = null) => new()
            { Sha256 = new string(id, 64), Origin = "observed", EvidenceState = "observed", SubjectCommonName = name, SubjectKeyAlgorithm = key, SubjectKeyBits = bits, SignatureAlgorithm = "sha256WithRSAEncryption", NotBefore = Now.AddYears(-1), NotAfter = new(year, 6, 1, 0, 0, 0, TimeSpan.Zero), IssuerSha256 = issuer is { } above ? new string(above, 64) : null, SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
            db.AddRange(source,
                C('1', "Old root", 2046, "rsaEncryption", 4096), C('2', "Issuing CA", 2040, "id-ecPublicKey", 256, '1'), C('3', "Short CA", 2030, "rsaEncryption", 2048, '1'),
                C('4', "Quantum-safe root", 2050, "ML-DSA-87", null), C('5', "New CA", 2045, "ML-DSA-65", null, '4'),
                // A server's own certificate that lasts as long is no authority, and one that only shares a name proves nothing.
                C('6', "device.example.test", 2047, "rsaEncryption", 2048, '2'), C('7', "leaf.example.test", 2030, "rsaEncryption", 2048, '3'), C('8', "leaf2.example.test", 2030, "rsaEncryption", 2048, '5'));
            return await db.SaveChangesAsync();
        });
        // Without a threat date there is nothing to compare with, which is not the same as none.
        Assert.Null(await Read());
        await InSiteAsync(site, async (_, db) =>
        {
            db.Add(new ThreatDate { Number = 1, Date = new(2035, 1, 1), YearOnly = true, Basis = "Board decision", SetBy = "x", SetAt = Now.AddDays(-1) });
            return await db.SaveChangesAsync();
        });
        var found = Assert.IsType<OutlivingAuthoritiesDto>(await Read());
        Assert.Equal((new DateOnly(2035, 1, 1), true, 2), (found.ThreatDate, found.YearOnly, found.Total));
        Assert.Equal(["Old root", "Issuing CA"], found.Items.Select(c => c.SubjectCommonName));
    }

    [Fact]
    public async Task Past_exposure_and_past_snapshots_use_the_threat_date_that_applied_then()
    {
        var site = await NewSiteAsync();
        await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "facts", Name = "facts", AdapterKind = "facts", PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            SystemRecordEntity S(string name) => new() { NativeKey = name, Name = name, SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
            var (orders, archive, silent) = (S("Orders"), S("Archive"), S("Silent"));
            BusinessService V(string name) => new() { NativeKey = name, Name = name, SystemId = orders.Id, SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
            var (web, batch) = (V("Orders web"), V("Orders batch"));
            EvidenceFact F(string key, Guid? system, Guid? service, string attributes) => new()
            { NativeKey = key, SourceInstanceId = source.Id, FactKind = FactKinds.DataLifetime, SubjectType = service is null ? "system" : "service", SubjectKey = key, SystemId = system, ServiceId = service, AttributesJson = attributes, EvidenceState = "declared", FirstKnownAt = Now, UpdatedAt = Now };
            db.AddRange(source, orders, archive, silent, web, batch,
                // Two services of one system count as one exposed system.
                F("web", null, web.Id, """{"dataSet":"Orders","exposedPath":"internet","protectUntil":"2041-12-31","replacementLeadDays":"200"}"""),
                F("batch", null, batch.Id, """{"dataSet":"Exports","exposedPath":"internet","protectUntil":"2036-06-30","replacementLeadDays":"100"}"""),
                F("archive", archive.Id, null, """{"dataSet":"Files","exposedPath":"internet","protectUntil":"2041-12-31"}"""),
                new ThreatDate { Number = 1, Date = new(2045, 1, 1), YearOnly = true, Basis = "First guess", SetBy = "x", SetAt = Now.AddDays(-20) },
                new ThreatDate { Number = 2, Date = null, SetBy = "x", SetAt = Now.AddDays(-15) },
                new ThreatDate { Number = 3, Date = new(2035, 1, 1), YearOnly = true, Basis = "Board decision", SetBy = "x", SetAt = Now.AddDays(-10) });
            return await db.SaveChangesAsync();
        });
        Task<ExposuresDto> AtAsync(double? daysAgo) => InSiteAsync(site, (sp, _) => sp.GetRequiredService<PlanningQueries>().ExposureAsync(new(2027, 1, 1), daysAgo is { } d ? Now.AddDays(-d) : null, default));

        var today = await AtAsync(null);
        Assert.Equal(new DateOnly(2035, 1, 1), today.ThreatDate!.Date);
        Assert.Equal(new ExposureSummaryDto(Systems: 2, Exposed: 1, Safe: 0, CannotSay: 1, NotStated: 1, LongestMonths: 83, LongestDays: new DateOnly(2041, 12, 31).DayNumber - new DateOnly(2035, 1, 1).DayNumber), today.Summary);
        Assert.Equal([("Orders web", "exposed"), ("Orders batch", "exposed"), ("Archive", "cannotSay")], today.Items.Select(i => (i.SubjectName, i.ThreatState)));
        Assert.Equal((true, "fixDate"), (today.Items[2].SecretAfterThreat, Assert.Single(today.Items[2].ThreatMissing!)));

        Assert.Equal((new DateOnly(2045, 1, 1), 2), ((await AtAsync(17)).ThreatDate!.Date, (await AtAsync(17)).Summary.Safe));
        foreach (var unset in new[] { 30d, 12d }) // before it was first set, and while it was taken away
        {
            var then = await AtAsync(unset);
            Assert.Null(then.ThreatDate);
            Assert.All(then.Items, i => Assert.Contains("threatDate", i.ThreatMissing!));
            Assert.Equal((0, null), (then.Summary.Exposed, then.Summary.LongestDays));
        }

        Task<(Guid Id, JsonElement Threat)> SnapshotAsync(DateTimeOffset? asOf) => InSiteAsync(site, async (sp, _) =>
        {
            var s = await sp.GetRequiredService<SnapshotService>().CreateAsync("Then", Now.AddDays(-40), Now.AddDays(-39), asOf, default);
            return (s.Id, JsonDocument.Parse(s.MetadataJson!).RootElement.GetProperty("threatDate"));
        });
        var (first, current, none) = (await SnapshotAsync(Now.AddDays(-17)), await SnapshotAsync(null), await SnapshotAsync(Now.AddDays(-30)));
        Assert.Equal(("2045-01-01", "2035-01-01"), (first.Threat.GetProperty("date").GetString(), current.Threat.GetProperty("date").GetString()));
        Assert.False(none.Threat.GetProperty("stated").GetBoolean());
        Assert.False(none.Threat.TryGetProperty("date", out _));
        var compared = await InSiteAsync(site, (sp, _) => sp.GetRequiredService<SnapshotService>().CompareAsync(first.Id, current.Id, default));
        Assert.Contains(compared.Notes, n => n.Contains("2045 in the baseline, 2035 in the current", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Setting_the_date_needs_the_plan_right_and_records_the_old_and_the_new_value()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        async Task<(HttpStatusCode Status, JsonElement Body)> PutAsync(CoveClient who, string site, object body)
        {
            var response = await who.SendAsync(HttpMethod.Put, site, "/api/v1/threat-date", JsonContent.Create(body));
            return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
        }
        async Task<string?> RefusedAsync(object body) => (await PutAsync(ana, "west", body)).Body.GetProperty("code").GetString();

        var start = (await ana.GetAsync("west", "/api/v1/threat-date")).GetProperty("version").GetInt32();
        foreach (var bad in new[] { "soon", "2020", "2101", "2035-02-30" }) Assert.Equal("invalid_date", await RefusedAsync(new { date = bad, version = start }));
        Assert.Equal("version_required", await RefusedAsync(new { date = "2035" }));
        Assert.Equal("stale_version", await RefusedAsync(new { date = "2035", version = start + 5 }));

        var (status, set) = await PutAsync(ana, "west", new { date = "2035", basis = "Synthetic board decision", version = start });
        Assert.Equal((HttpStatusCode.OK, "2035-01-01", true, start + 1), (status, set.GetProperty("current").GetProperty("date").GetString(), set.GetProperty("current").GetProperty("yearOnly").GetBoolean(), set.GetProperty("version").GetInt32()));
        try
        {
            Assert.Equal("stale_version", await RefusedAsync(new { date = "2036", version = start }));
            // Nothing changed, so nothing is recorded.
            Assert.Equal(start + 1, (await PutAsync(ana, "west", new { date = "2035", basis = "Synthetic board decision", version = start + 1 })).Body.GetProperty("version").GetInt32());

            Assert.Equal("2035-01-01", (await ana.GetAsync("west", "/api/v1/exposure")).GetProperty("threatDate").GetProperty("date").GetString());
            Assert.Equal(JsonValueKind.Null, (await ana.GetAsync("west", "/api/v1/exposure?knownAt=2026-01-01T00:00:00Z")).GetProperty("threatDate").ValueKind);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ana.SendAsync(HttpMethod.Get, "west", "/api/v1/exposure?knownAt=yesterday")).StatusCode);

            // The other site has its own date, and a person without the right gets no further than reading.
            var eli = await fx.SignInAsync("demo:eli.east");
            Assert.Equal(JsonValueKind.Null, (await eli.GetAsync("east", "/api/v1/threat-date")).GetProperty("current").ValueKind);
            var ops = await fx.SignInAsync("demo:ops");
            Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(ops, "west", new { date = "2040", version = start + 1 })).Status);
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK, (await PutAsync(ana, "west", new { date = (string?)null, version = start + 1 })).Status);
        }

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var west = await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(west, "test", "system");
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.SiteId == west && e.ResourceKind == "threatDate").OrderByDescending(e => e.At).Take(2).ToListAsync();
        Assert.Equal([("threatDate.removed", "demo:ana.west"), ("threatDate.set", "demo:ana.west")], events.Select(e => (e.Action, e.Actor)));
        var details = JsonDocument.Parse(events[0].DetailsJson!).RootElement;
        Assert.Equal(("2035", "not set", "Synthetic board decision"), (details.GetProperty("previousThreatDate").GetString(), details.GetProperty("newThreatDate").GetString(), details.GetProperty("previousBasis").GetString()));
    }
}
