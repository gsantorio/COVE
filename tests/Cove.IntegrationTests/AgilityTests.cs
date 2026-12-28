using System.Text.Json;
using Cove.Connectors.Readiness;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>How each system can change and what its module validations are worth, from records in the database: one site at a time, and who reads what.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class AgilityTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private Task<Guid> SiteAsync() => InAsync(Guid.Empty, async (_, db) =>
    {
        var site = new Site { Code = "ag-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    });

    private Task<List<ServiceAgilityDto>> ReadAsync(Guid site, Guid? service = null, bool code = true) =>
        InAsync(site, (sp, _) => sp.GetRequiredService<AgilityQueries>().ServicesAsync(service, new QueryWindow(null, null, DateTimeOffset.UtcNow), code, default));

    /// <summary>One service for each case, each with one server of its own. Returns their IDs by name.</summary>
    private Task<Dictionary<string, Guid>> SeedAsync(Guid site) => InAsync(site, async (_, db) =>
    {
        var known = Now.AddDays(-50);
        var source = new SourceInstance { Code = "cmdb", Name = "CMDB", AdapterKind = "cove.cmdb-snapshot", PermittedEvidenceStates = "tested", CreatedAt = known };
        db.Add(source);
        T Known<T>(T e) where T : NativeEntity { e.SourceInstanceId = source.Id; e.FirstKnownAt = e.UpdatedAt = known; db.Add(e); return e; }
        var ids = new Dictionary<string, Guid>();

        (BusinessService Service, SystemRecordEntity System) Serve(string name, string? scan = null, params (string Product, string? Release)[] software)
        {
            var system = Known(new SystemRecordEntity { NativeKey = "y-" + name, Name = name });
            var service = Known(new BusinessService { NativeKey = name, Name = name, SystemId = system.Id });
            var asset = Known(new Asset { NativeKey = name, Name = name });
            var endpoint = new Endpoint { AssetId = asset.Id, Hostname = name + ".example.test", Port = 443, Transport = "TCP", Protocol = "TLS", FirstKnownAt = known };
            db.Add(endpoint);
            Known(new ServiceSegment { NativeKey = name, ServiceId = service.Id, ServiceNativeKey = name, Name = name, InitiatorClientGroup = "clients", TargetAssetNativeKey = name, TargetAssetId = asset.Id, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = 443, TargetTransport = "TCP", TargetProtocol = "TLS" });
            if (scan is not null)
                Known(new ScanResult { NativeKey = name, RecordKind = RecordKinds.ScanResult, ScanId = "scan-1", PluginId = "p", ResultKind = scan, EvidenceState = EvidenceState.Tested, EndpointId = endpoint.Id, AssetId = asset.Id, ObservedAt = Now.AddHours(-3), OfferedGroupsJson = "[]" });
            foreach (var (product, release) in software)
                Known(new Deployment { NativeKey = name + product, AssetId = asset.Id, AssetNativeKey = name, Product = product, Release = release, EvidenceState = EvidenceState.Installed });
            ids[name] = service.Id;
            return (service, system);
        }
        void Fact(string kind, string product, string? release, string attributes, Guid? system = null, DateOnly? until = null) => Known(new EvidenceFact
        {
            NativeKey = Guid.NewGuid().ToString(),
            FactKind = kind,
            SubjectType = system is null ? "product" : "system",
            SubjectKey = product,
            Product = system is null ? product : null,
            Release = release,
            SystemId = system,
            AttributesJson = attributes,
            ValidTo = until,
            EvidenceState = EvidenceState.Declared,
            ObservedAt = Now,
        });
        void Review(string name, Guid system, int daysAgo, string path)
        {
            var scan = new CodeScan { Name = name, FileName = "a.zip", SystemId = system, UploadedBy = "test", UploadedByName = "test", UploadedAt = Now.AddDays(-daysAgo), LanguagesJson = "[]", SkippedJson = "[]", RuleSetVersion = "r", RegistryVersion = "g" };
            db.Add(scan);
            db.Add(new CodeScanFinding { CodeScanId = scan.Id, Number = 1, Path = path, Line = 3, RuleId = "java.signature", Function = "signature", Algorithm = "RSA", Classification = CryptoClass.Classical });
        }

        const string no = ScanResultKinds.PqcNotOffered, active = """{"validationReference":"5586","standard":"FIPS 140-3","status":"active","approvedAlgorithms":"AES-GCM, ML-KEM KeyGen"}""";
        Serve("bare", ScanResultKinds.PqcOffered);
        Serve("untested");
        Serve("setting", no, ("OpenSSL", "3.5.1"));
        // The owner's word about its software answers where the catalog cannot.
        Serve("stated", no, ("Agile App", "1.0"));
        Serve("upgrade", no, ("Slow App", "2.0"));
        Serve("ended", ScanResultKinds.PqcOffered, ("Old App", "3.0"));
        Serve("other-release", ScanResultKinds.PqcOffered, ("Slow App", "9.9"));
        Fact(FactKinds.ChangePath, "Agile App", "1.0", """{"pathKind":"configuration"}""");
        Fact(FactKinds.ChangePath, "Slow App", "2.0", """{"pathKind":"supplier","leadDays":"90"}""");
        Fact(FactKinds.ChangePath, "Old App", "3.0", """{"pathKind":"equipment"}""", until: DateOnly.FromDateTime(Now.UtcDateTime).AddDays(-2));
        Fact(FactKinds.ProductLifecycle, "Old App", "3.0", """{"endOfSupportDate":"2024-06-30"}""");
        var (_, fused) = Serve("fused", ScanResultKinds.PqcOffered);
        Fact(FactKinds.SigningTrust, "fused", null, """{"purpose":"firmware","anchorUpdatable":"false"}""", fused.Id);
        var (_, coded) = Serve("coded", ScanResultKinds.PqcOffered);
        Review("app", coded.Id, 1, "src/Sign.java");
        // Fixed since: only the newest review of a project counts. The other names its algorithm in a settings file.
        var (_, mended) = Serve("mended", ScanResultKinds.PqcOffered);
        Review("lib", mended.Id, 9, "src/Sign.java");
        Review("lib", mended.Id, 1, "deploy/nginx.conf");

        Serve("validated", ScanResultKinds.PqcOffered, ("Crypto Module", "3.1"));
        Serve("another", ScanResultKinds.PqcOffered, ("Crypto Module", "3.2"));
        Serve("no-release", ScanResultKinds.PqcOffered, ("Crypto Module", null));
        Fact(FactKinds.ModuleValidation, "Crypto Module", "3.1", active);
        Fact(FactKinds.ModuleValidation, "Loose Module", null, """{"validationReference":"2","standard":"FIPS 140-2","status":"active"}""");
        await db.SaveChangesAsync();
        return ids;
    });

    [Fact]
    public async Task Each_service_gets_the_answer_of_its_own_records_and_none_stays_not_known()
    {
        var site = await SiteAsync();
        var ids = await SeedAsync(site);
        var read = await ReadAsync(site);
        string Of(string name) => read.Single(r => r.ServiceId == ids[name]).Verdict;
        AgilityFact First(string name) => read.Single(r => r.ServiceId == ids[name]).Facts[0];
        Assert.Equal(ids.Count, read.Count);
        Assert.All(["bare", "untested", "other-release", "mended", "validated"], name => Assert.Equal((name, AgilityVerdict.NotKnown), (name, Of(name))));
        Assert.All(["setting", "stated"], name => Assert.Equal((name, AgilityVerdict.Configuration), (name, Of(name))));
        Assert.All(["upgrade", "ended", "coded"], name => Assert.Equal((name, AgilityVerdict.Release), (name, Of(name))));
        Assert.Equal(AgilityVerdict.Equipment, Of("fused"));
        Assert.Contains("untested.example.test:443: No current test", First("untested").Text, StringComparison.Ordinal);
        Assert.Equal((AgilityFactKind.ChangePath, "Slow App 2.0 changes by a release of its supplier, with 90 days' notice."), (First("upgrade").Kind, First("upgrade").Text));
        Assert.Equal(AgilityFactKind.ProductLifecycle, First("ended").Kind);
        Assert.Equal(AgilityFactKind.CodeReview, First("coded").Kind);
        // Without the right to code reviews, none counts and none is named.
        Assert.Equal((AgilityVerdict.NotKnown, 0), (Assert.Single(await ReadAsync(site, ids["coded"], code: false)) is var hidden ? hidden.Verdict : "", hidden.Facts.Count));
    }

    [Fact]
    public async Task A_validation_counts_only_for_the_exact_release_that_is_installed()
    {
        var site = await SiteAsync();
        var ids = await SeedAsync(site);
        var read = (await ReadAsync(site)).ToDictionary(r => r.ServiceId, r => r.Modules);
        var valid = Assert.Single(read[ids["validated"]]);
        Assert.Equal((ModuleVerdict.Active, "ML-KEM", "https://csrc.nist.gov/projects/cryptographic-module-validation-program/certificate/5586"), (valid.Verdict, string.Join(",", valid.PostQuantum!), valid.CertificateUrl));
        Assert.Equal((ModuleVerdict.NotKnown, "The record is about release 3.1. Installed: 3.2."), (Assert.Single(read[ids["another"]]).Verdict, read[ids["another"]][0].Reason));
        Assert.Equal((ModuleVerdict.NotKnown, "The record is about release 3.1. The installed release is not on record."), (Assert.Single(read[ids["no-release"]]).Verdict, read[ids["no-release"]][0].Reason));
        Assert.Empty(read[ids["bare"]]);
        // The list for the whole site holds each record once, installed or not.
        var all = await InAsync(site, (sp, _) => sp.GetRequiredService<AgilityQueries>().ModulesAsync(default));
        Assert.Equal([("Crypto Module", ModuleVerdict.Active), ("Loose Module", ModuleVerdict.Historical)], all.Select(m => (m.Product, m.Verdict)));
    }

    [Fact]
    public async Task A_site_reads_only_its_own_records()
    {
        var (mine, other) = (await SiteAsync(), await SiteAsync());
        var ids = await SeedAsync(mine);
        Assert.Empty(await ReadAsync(other));
        Assert.Empty(await ReadAsync(other, ids["fused"]));
        Assert.Empty(await InAsync(other, (sp, _) => sp.GetRequiredService<AgilityQueries>().ModulesAsync(default)));
        // The same product in the other site takes nothing from here.
        var theirs = await SeedAsync(other);
        Assert.All(await ReadAsync(other), r => Assert.Contains(r.ServiceId, theirs.Values));
    }

    [Fact]
    public async Task Only_a_role_with_details_opens_it_and_only_in_its_site()
    {
        var (ana, exec, eli) = (await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:exec.west"), await fx.SignInAsync("demo:eli.east"));
        var payroll = (await ana.GetAsync("west", "/api/v1/services?" + CoveFixture.Window)).GetProperty("items").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
        var path = $"/api/v1/services/{payroll}/agility";
        var read = await ana.GetAsync("west", path);
        Assert.Equal(payroll, read.GetProperty("serviceId").GetString());
        Assert.Contains(read.GetProperty("verdict").GetString(), (string[])[AgilityVerdict.Configuration, AgilityVerdict.Release, AgilityVerdict.Equipment, AgilityVerdict.NotKnown]);
        Assert.Equal((JsonValueKind.Array, JsonValueKind.Array), (read.GetProperty("facts").ValueKind, read.GetProperty("modules").ValueKind));
        Assert.Equal(403, await exec.StatusAsync("west", path));
        Assert.Equal(403, await eli.StatusAsync("west", path));
        Assert.Equal(404, await eli.StatusAsync("east", path));
        Assert.Equal(422, await ana.StatusAsync("west", path + "?asOf=yesterday"));
    }
}
