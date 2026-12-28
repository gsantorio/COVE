using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>The day to ask a supplier again: who sets it, what a new delivery does to it, and one site at a time.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class SupplierFollowUpTests(CoveFixture fx)
{
    private static string Day(int days) => DateTimeOffset.UtcNow.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task UploadAsync(CoveClient ops, int hour, string response, string note, string review)
    {
        var csv = $"""
            kind,id,subjectType,subjectKey,product,release,validFrom,validTo,reference,evidenceState,supplier,function,response,explanation,contact,nextReviewDate,targetRelease,committedDate
            supplierResponse,it-follow-up,product,Follow Appliance,Follow Appliance,1.0,,,it-closure,claimed,Example Follow Ltd,keyEstablishment,{response},{note},,{review},,

            """;
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { sourceCode = "west-facts", format = "csv", options = new { generatedAt = $"2026-12-20T{hour:00}:00:00Z" } })), "manifest" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "supplierResponse.csv" },
        };
        var sent = await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/ingest/facts", form);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        Assert.Equal("succeeded", await ops.WaitAsync("west", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!));
    }

    [Fact]
    public async Task A_date_set_in_the_console_stands_until_the_file_says_something_new()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var ana = await fx.SignInAsync("demo:ana.west");
        await UploadAsync(ops, 1, "noResponse", "Asked", "");
        async Task<JsonElement> RowAsync() => (await ana.GetAsync("west", "/api/v1/suppliers?search=Follow%20Appliance")).GetProperty("items").EnumerateArray().Single();
        var id = (await RowAsync()).GetProperty("id").GetString();
        var path = $"/api/v1/suppliers/{id}/follow-up";
        async Task<HttpStatusCode> PutAsync(CoveClient who, string site, string? date, string? was) => (await who.SendAsync(HttpMethod.Put, site, path, JsonContent.Create(new { followUpDate = date, was }))).StatusCode;

        // Only who may change the plan, and only in the statement's own site.
        foreach (var user in new[] { "exec.west", "review.west", "ops" }) Assert.Equal(HttpStatusCode.Forbidden, await PutAsync(await fx.SignInAsync("demo:" + user), "west", Day(20), null));
        Assert.Equal(HttpStatusCode.NotFound, await PutAsync(await fx.SignInAsync("demo:eli.east"), "east", Day(20), null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await PutAsync(ana, "west", Day(-2), null));
        Assert.Equal(HttpStatusCode.OK, await PutAsync(ana, "west", Day(20), null));
        Assert.Equal(HttpStatusCode.Conflict, await PutAsync(ana, "west", Day(30), null));
        Assert.Equal(Day(20), (await RowAsync()).GetProperty("followUpDate").GetString());

        // The same answer again, with another note: the date is the site's own and stays.
        await UploadAsync(ops, 2, "noResponse", "Asked again", "");
        Assert.Equal(Day(20), (await RowAsync()).GetProperty("followUpDate").GetString());
        // The file states a date of its own: the newest word counts. Then somebody moves it, and the file repeats itself.
        await UploadAsync(ops, 3, "noResponse", "Asked again", "2027-03-01");
        Assert.Equal("2027-03-01", (await RowAsync()).GetProperty("followUpDate").GetString());
        Assert.Equal(HttpStatusCode.OK, await PutAsync(ana, "west", null, "2027-03-01"));
        await UploadAsync(ops, 4, "noResponse", "Third letter", "2027-03-01");
        Assert.Equal(JsonValueKind.Null, (await RowAsync()).GetProperty("followUpDate").ValueKind);
        Assert.Equal(HttpStatusCode.OK, await PutAsync(ana, "west", Day(40), null));
        // An answer ends the wait for it.
        await UploadAsync(ops, 5, "plannedUpgrade", "Next year", "");
        Assert.Equal(JsonValueKind.Null, (await RowAsync()).GetProperty("followUpDate").ValueKind);

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var west = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.Where(s => s.Code == "west").Select(s => s.Id).SingleAsync();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(west, "test", "system");
        Assert.Equal(3, await scope.ServiceProvider.GetRequiredService<CoveDbContext>().AuditEvents.CountAsync(e => e.Action == "supplier.followUpSet" && e.ResourceId == id));
    }

    [Fact]
    public async Task A_letter_that_came_both_ways_has_one_date()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var (sp, db) = (scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
        var site = new Site { Code = "fu-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = DateTimeOffset.UtcNow };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        sp.GetRequiredService<SiteContext>().Set(site.Id, "ana", "user");
        var now = DateTimeOffset.UtcNow;
        var source = new SourceInstance { Code = "f", Name = "f", AdapterKind = "cove.facts", PermittedEvidenceStates = "claimed", CreatedAt = now };
        var fact = new EvidenceFact { NativeKey = "a", FactKind = FactKinds.SupplierResponse, SubjectType = "product", SubjectKey = "Box", Product = "Box", Release = "1", Reference = "L-1", AttributesJson = """{"supplier":"Example Ltd","response":"noResponse"}""", EvidenceState = "claimed", SourceInstanceId = source.Id, FirstKnownAt = now, UpdatedAt = now };
        SupplierStatement Statement(string key, string product, DateOnly? day) => new() { NativeKey = key, Supplier = "Example Ltd", Product = product, Release = "1", StatementKind = "noResponse", Reference = "L-1", FollowUpDate = day, EvidenceState = "claimed", SourceInstanceId = source.Id, FirstKnownAt = now, UpdatedAt = now };
        db.AddRange(source, fact, Statement("b", "box", new(2027, 1, 5)), Statement("c", "Other", new(2027, 1, 6)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var plan = sp.GetRequiredService<PlanningService>();
        async Task<DateOnly?> ShownAsync() => (await ServiceConstraints.StatementsAsync(db, DateOnly.FromDateTime(now.UtcDateTime), default)).Single(s => s.Id == fact.Id).FollowUpDate;
        Assert.Equal(new DateOnly(2027, 1, 5), await ShownAsync());
        await plan.SetFollowUpAsync(fact.Id, new(null, new(2027, 1, 5)), default);
        db.ChangeTracker.Clear();
        // Taken away in both, or the other letter would bring it back. Another product under the same reference keeps its own.
        Assert.Null(await ShownAsync());
        Assert.Equal(new DateOnly(2027, 1, 6), await db.SupplierStatements.Where(s => s.NativeKey == "c").Select(s => s.FollowUpDate).SingleAsync());
        Assert.Equal("not_found", (await Assert.ThrowsAsync<WorkflowException>(() => plan.SetFollowUpAsync(Guid.NewGuid(), new(null, null), default))).Code);
    }

    [Fact]
    public async Task A_letter_about_two_releases_keeps_a_date_for_each()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var (sp, db) = (scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
        var site = new Site { Code = "fu-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = DateTimeOffset.UtcNow };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        sp.GetRequiredService<SiteContext>().Set(site.Id, "ana", "user");
        var now = DateTimeOffset.UtcNow;
        var source = new SourceInstance { Code = "f", Name = "f", AdapterKind = "cove.facts", PermittedEvidenceStates = "claimed", CreatedAt = now };
        EvidenceFact Fact(string key, string release) => new() { NativeKey = key, FactKind = FactKinds.SupplierResponse, SubjectType = "product", SubjectKey = "Box", Product = "Box", Release = release, Reference = "L-1", AttributesJson = """{"supplier":"Example Ltd","response":"noResponse"}""", EvidenceState = "claimed", SourceInstanceId = source.Id, FirstKnownAt = now, UpdatedAt = now };
        SupplierStatement Statement(string key, string? release, DateOnly? again = null) => new() { NativeKey = key, Supplier = "Example Ltd", Product = "Box", Release = release, StatementKind = "noResponse", Reference = "L-1", FollowUpDate = again, EvidenceState = "claimed", SourceInstanceId = source.Id, FirstKnownAt = now, UpdatedAt = now };
        var (one, two) = (Fact("a1", "1"), Fact("a2", "2"));
        var day = DateOnly.FromDateTime(now.UtcDateTime).AddDays(20);
        // The third row names no release, so its date shows on the first statement of the letter.
        db.AddRange(source, one, two, Statement("b1", "1"), Statement("b2", "2"), Statement("b3", null, day.AddDays(-5)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await sp.GetRequiredService<PlanningService>().SetFollowUpAsync(one.Id, new(day, day.AddDays(-5)), default);
        db.ChangeTracker.Clear();
        var shown = await ServiceConstraints.StatementsAsync(db, DateOnly.FromDateTime(now.UtcDateTime), default);
        Assert.Equal([("1", day), ("2", (DateOnly?)null)], shown.Select(s => (s.Release!, s.FollowUpDate)));
        Assert.Equal([("b1", day), ("b2", null), ("b3", (DateOnly?)null)], (await db.SupplierStatements.OrderBy(s => s.NativeKey).ToListAsync()).Select(s => (s.NativeKey, s.FollowUpDate)));
    }
}
