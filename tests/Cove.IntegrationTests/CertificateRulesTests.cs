using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Cove.Connectors.Adcs;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Data.Tls;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Public or the organization's own, and the renewals that shorter public certificates bring, from what is stored.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class CertificateRulesTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InSiteAsync<T>(Guid? site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        if (site is { } id) scope.ServiceProvider.GetRequiredService<SiteContext>().Set(id, "ana", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    [Fact]
    public async Task Each_certificate_says_who_issued_it_and_what_that_rests_on_and_owners_get_their_renewals()
    {
        var site = (await InSiteAsync(null, async (_, db) =>
        {
            var row = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
            db.Sites.Add(row);
            await db.SaveChangesAsync();
            return row;
        })).Id;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var marked = new CertificateRequest("CN=Marked Test Root", key, HashAlgorithmName.SHA256).CreateSelfSigned(Now.AddDays(-1), Now.AddYears(5));

        await InSiteAsync(site, async (_, db) =>
        {
            var scan = new SourceInstance { Code = "scan", Name = "scan", AdapterKind = "cove.tls-scan", PermittedEvidenceStates = "observed", CreatedAt = Now.AddDays(-50) };
            var service = new SourceInstance { Code = "adcs", Name = "adcs", AdapterKind = AdcsExportAdapter.Kind, PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            var system = new SystemRecordEntity { NativeKey = "s", Name = "Shop", SourceInstanceId = scan.Id, FirstKnownAt = Now.AddDays(-9), UpdatedAt = Now };
            var orders = new BusinessService { NativeKey = "v", Name = "Orders", SystemId = system.Id, SourceInstanceId = scan.Id, FirstKnownAt = Now.AddDays(-9), UpdatedAt = Now };
            var server = new Asset { NativeKey = "a", Name = "srv", SystemId = system.Id, SourceInstanceId = scan.Id, FirstKnownAt = Now.AddDays(-9), UpdatedAt = Now };
            var address = new Endpoint { AssetId = server.Id, Hostname = "owned.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Now.AddDays(-9) };
            var step = new ServiceSegment { NativeKey = "g", ServiceId = orders.Id, ServiceNativeKey = "v", Name = "Clients", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = "a", TargetEndpointId = address.Id, TargetTransport = "tcp", SourceInstanceId = scan.Id, FirstKnownAt = Now.AddDays(-9), UpdatedAt = Now };
            Certificate C(char id, string name, string issuer, SourceInstance? from = null, int days = 365) => new()
            { Sha256 = new string(id, 64), Origin = "observed", EvidenceState = "observed", SubjectCommonName = name, IssuerCommonName = issuer, SubjectKeyAlgorithm = "rsaEncryption", SubjectKeyBits = 2048, SignatureAlgorithm = "sha256WithRSAEncryption", NotBefore = Now.AddDays(-20), NotAfter = Now.AddDays(days - 20), SourceInstanceId = (from ?? scan).Id, FirstKnownAt = Now, UpdatedAt = Now };
            CertificateUse U(char id, string role, string host) => new() { Sha256 = new string(id, 64), Role = role, Hostname = host, Port = 443, EvidenceState = "observed", Method = "scanner", ObservedAt = Now, SourceInstanceId = scan.Id, SourceRevisionId = Guid.NewGuid() };
            db.AddRange(scan, service, system, orders, server, address, step,
                new OwnerAssignment { SubjectKind = "system", SubjectId = system.Id, Responsibility = "service", OwnerName = "Dana Whitfield", EffectiveFrom = Now.AddDays(-9), KnownAt = Now.AddDays(-9) },
                C('1', "owned.example.test", "Public Issuing CA"), C('2', "Public Issuing CA", "ISRG Root X1", days: 2000), C('3', "nobody.example.test", "Public Issuing CA", days: 90),
                C('4', "inside.example.test", "Corp Issuing CA"), C('5', "Corp Issuing CA", "Corp Root", days: 2000), C('6', "alone.example.test", "Unseen CA"),
                C('7', "listed.example.test", "Unseen CA 2", service), C('8', "marked.example.test", "Marked Test Root"),
                U('1', "serverLeaf", "owned.example.test"), U('2', "intermediate", "owned.example.test"), U('3', "serverLeaf", "nobody.example.test"));
            return await db.SaveChangesAsync();
        });
        async Task<(Dictionary<string, CertificateDto> Rows, PublicLifetimesDto Ahead)> ReadAsync() => await InSiteAsync(site, async (services, _) =>
        {
            var rows = await services.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, CancellationToken.None);
            return (rows.ToDictionary(c => c.SubjectCommonName!), await services.GetRequiredService<LifetimeQueries>().OfAsync(rows, true, CancellationToken.None));
        });
        var (rows, ahead) = await ReadAsync();
        (string, bool, bool) Told(string name) => rows[name].Issuer is { } i ? (i.Kind, i.Certain, i.IsAuthority) : default;
        Assert.Equal(("public", false, false), Told("owned.example.test"));
        Assert.Equal(("public", false, true), Told("Public Issuing CA"));
        Assert.Equal(("own", false, false), Told("inside.example.test"));
        Assert.Equal(("unknown", false, false), Told("alone.example.test"));
        Assert.Equal(("own", true, false), Told("listed.example.test"));
        Assert.Equal(("unknown", false, false), Told("marked.example.test"));
        // The authority and the private certificate last as long, and no limit on public certificates is theirs.
        Assert.Equal(["owned.example.test"], rows.Values.Where(c => c.RenewalLimitDays is not null).Select(c => c.SubjectCommonName));
        Assert.Equal((2, 1), (ahead.Certificates, ahead.Longer));
        Assert.Equal([("Dana Whitfield", "2 4 8"), (null, "5 5 8")], ahead.Owners!.Select(o => (o.Name, string.Join(' ', o.RenewalsPerYear))));

        // A person's mark: an authority added on the page Server certificate. Its table is closed to a site, so only the answer comes through.
        async Task MarkAsync(Action<CoveDbContext> change)
        {
            await InSiteAsync(null, async (_, db) => { change(db); (await db.InstanceState.SingleAsync()).CertificatesVersion = Guid.NewGuid(); return await db.SaveChangesAsync(); });
            fx.Factory.Services.GetRequiredService<OutgoingTrust>().Expire();
        }
        var mark = new TrustedAuthority { CertificatePem = marked.ExportCertificatePem(), Fingerprint = ServerCertificates.Fingerprint(marked), AddedAt = Now, AddedBy = "test" };
        await MarkAsync(db => db.Add(mark));
        try
        {
            (rows, _) = await ReadAsync();
            Assert.Equal(("own", false, false), Told("marked.example.test"));
            Assert.Contains("Marked Test Root", rows["marked.example.test"].Issuer!.Basis, StringComparison.Ordinal);
        }
        finally { await MarkAsync(db => db.Remove(mark)); }
    }

    [Fact]
    public async Task Owners_are_left_out_for_the_help_desk_and_the_report_holds_the_same_counts()
    {
        var (ana, desk) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:helpdesk.west"));
        var seen = await ana.GetAsync("west", "/api/v1/certificates");
        Assert.All(seen.GetProperty("items").EnumerateArray(), c => Assert.Contains(c.GetProperty("issuer").GetProperty("kind").GetString(), (string[])["public", "own", "unknown"]));
        Assert.Equal(JsonValueKind.Array, seen.GetProperty("publicLifetimes").GetProperty("owners").ValueKind);
        var limited = (await desk.GetAsync("west", "/api/v1/certificates")).GetProperty("publicLifetimes");
        Assert.Equal((JsonValueKind.Null, 3), (limited.GetProperty("owners").ValueKind, limited.GetProperty("renewalsPerYear").GetArrayLength()));
        Assert.Equal(JsonValueKind.Null, (await ana.GetAsync("west", "/api/v1/certificates?search=payroll")).GetProperty("publicLifetimes").ValueKind);

        var asked = await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/reports", JsonContent.Create(new { kind = "certificates", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" }));
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        var id = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var status = "";
        for (var i = 0; i < 240 && status is not ("succeeded" or "failed"); i++)
        {
            await Task.Delay(250);
            status = (await ana.GetAsync("west", "/api/v1/reports/" + id)).GetProperty("status").GetString();
        }
        Assert.Equal("succeeded", status);
        var report = await (await ana.SendAsync(HttpMethod.Get, "west", $"/api/v1/reports/{id}/download")).Content.ReadFromJsonAsync<JsonElement>();
        var renewals = report.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "renewals");
        Assert.Contains("cabforum.org", renewals.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal(seen.GetProperty("publicLifetimes").GetProperty("owners").GetArrayLength(), renewals.GetProperty("rows").GetArrayLength());
    }
}
