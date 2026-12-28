using System.Text.Json;
using Cove.Connectors.Readiness;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>What each server takes, from inventory in the database: every source of a version, one site at a time, and who reads what.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class WhatItTakesTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "system");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private Task<CapabilityDto> ReadAsync(Guid site) => InAsync(site, async (sp, _) =>
        await sp.GetRequiredService<WhatItTakesQueries>().AddAsync(await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, DateTimeOffset.UtcNow), default), default));

    private async Task<Guid> SiteAsync() => await InAsync(Guid.Empty, async (_, db) =>
    {
        var site = new Site { Code = "wt-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    });

    private Task<int> SeedAsync(Guid site) => InAsync(site, async (_, db) =>
    {
        var known = Now.AddDays(-50);
        var source = new SourceInstance { Code = "cmdb", Name = "West CMDB", AdapterKind = "cove.cmdb-snapshot", PermittedEvidenceStates = "tested", CreatedAt = known };
        T Known<T>(T e) where T : NativeEntity { e.SourceInstanceId = source.Id; e.FirstKnownAt = e.UpdatedAt = known; return e; }
        var service = Known(new BusinessService { NativeKey = "v", Name = "Orders" });
        db.AddRange(source, service);

        Asset Server(string name, string? kind, string protocol = "TLS", string? os = null, string? context = null)
        {
            var asset = Known(new Asset { NativeKey = name, Name = name, OperatingSystem = os });
            var endpoint = new Endpoint { AssetId = asset.Id, Hostname = name + ".example.test", Port = protocol == "SSH" ? 22 : 443, Transport = "TCP", Protocol = protocol, FirstKnownAt = known };
            db.AddRange(asset, endpoint, Known(new ServiceSegment { NativeKey = name, ServiceId = service.Id, ServiceNativeKey = "v", Name = name, InitiatorClientGroup = "clients", TargetAssetNativeKey = name, TargetAssetId = asset.Id, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = endpoint.Port, TargetTransport = "TCP" }));
            if (kind is not null)
                db.Add(Known(new ScanResult { NativeKey = name, RecordKind = RecordKinds.ScanResult, ScanId = "scan-1", PluginId = "p", ResultKind = kind, EvidenceState = EvidenceState.Tested, EndpointId = endpoint.Id, AssetId = asset.Id, ObservedAt = Now.AddHours(-3), TestContext = context, OfferedGroupsJson = kind == ScanResultKinds.PqcOffered ? "[\"X25519MLKEM768\"]" : null }));
            return asset;
        }
        void Install(Asset asset, string product, string? release) =>
            db.Add(Known(new Deployment { NativeKey = asset.Name + product, AssetId = asset.Id, AssetNativeKey = asset.NativeKey, Product = product, Release = release, EvidenceState = EvidenceState.Installed }));
        void Fact(string kind, Asset? asset, string product, string? release, string attributes) =>
            db.Add(Known(new EvidenceFact { NativeKey = kind + asset?.Name + product, FactKind = kind, SubjectType = asset is null ? "product" : "asset", SubjectKey = asset?.Name ?? product, AssetId = asset?.Id, Product = product, Release = release, AttributesJson = attributes, EvidenceState = EvidenceState.Installed, ObservedAt = known }));

        const string no = ScanResultKinds.PqcNotOffered;
        Server("safe", ScanResultKinds.PqcOffered);
        Server("untested", null, os: "Windows Server 2019");
        Install(Server("setting", no), "OpenSSL", "3.5.1");
        Fact(FactKinds.SoftwareInstall, Server("upgrade", no), "Red Hat Enterprise Linux", "9.4", """{"category":"operatingSystem"}""");
        Server("replace", no, os: "Windows Server 2012 R2 Standard");
        Fact(FactKinds.SoftwareInstall, Server("ended", no), "Red Hat Enterprise Linux", "7.9", """{"category":"operatingSystem"}""");
        Fact(FactKinds.ProductLifecycle, null, "Red Hat Enterprise Linux", "7.9", """{"endOfSupportDate":"2024-06-30"}""");
        Server("bare", no);
        Install(Server("other", no), "Payroll Export", "4.2");
        Server("login", no, "SSH", context: "Read the greeting. The server said: SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13. Methods offered: curve25519-sha256.");
        // Another connection's row for the same machine: replaced, and what it knows still counts.
        var merged = Server("merged", no);
        var twin = Known(new Asset { NativeKey = "twin", Name = "twin", OperatingSystem = "Ubuntu 24.04.2 LTS", RetiredAt = known, SupersededById = merged.Id });
        db.Add(twin);
        return await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Every_source_of_a_version_leads_to_a_verdict_and_an_unknown_stays_one()
    {
        var site = await SiteAsync();
        await SeedAsync(site);
        var read = await ReadAsync(site);
        Assert.Equal(PqcCatalog.Current.ReadOn, read.CatalogReadOn);
        var by = read.Endpoints.ToDictionary(e => e.AssetName, e => e.Takes);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["safe"] = Takes.QuantumSafeNow,
            ["untested"] = null,
            ["setting"] = Takes.SettingOnly,
            ["upgrade"] = Takes.Upgrade,
            ["replace"] = Takes.Replace,
            ["ended"] = Takes.Replace,
            ["bare"] = Takes.NotKnown,
            ["other"] = Takes.NotKnown,
            ["login"] = Takes.SettingOnly,
            ["merged"] = Takes.Upgrade,
        }.OrderBy(p => p.Key), by.ToDictionary(p => p.Key, p => p.Value?.Verdict).OrderBy(p => p.Key));
        Assert.Equal("No software on record says what this server runs. Import its installed software.", by["bare"]!.Step);
        Assert.Contains("not in the catalog", by["other"]!.Step);
        Assert.Equal(("OpenSSL 3.5.1", OnRecord.Installed, "West CMDB"), by["setting"]!.Basis.Select(b => (b.Found, b.Where, b.Source!)).Single());
        Assert.Equal(OnRecord.System, by["upgrade"]!.Basis.Single().Where);
        Assert.Equal(OnRecord.Greeting, by["login"]!.Basis.Single().Where);
        // The four answers are the servers that are not quantum-safe, no more and no fewer.
        Assert.Equal(read.Negative + read.Conflicting, by.Values.Count(t => t is not null && t.Verdict != Takes.QuantumSafeNow));
    }

    [Fact]
    public async Task A_site_reads_only_its_own_inventory()
    {
        var (mine, other) = (await SiteAsync(), await SiteAsync());
        await SeedAsync(mine);
        Assert.Empty((await ReadAsync(other)).Endpoints);
        // The other site's inventory row cannot answer for this site's addresses, also when it is asked about them.
        var capability = await InAsync(mine, (sp, _) => sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, DateTimeOffset.UtcNow), default));
        var asked = await InAsync(other, (sp, _) => sp.GetRequiredService<WhatItTakesQueries>().AddAsync(capability, default));
        Assert.All(asked.Endpoints.Where(e => e.Status == "negative"), e => Assert.Equal((Takes.NotKnown, 0), (e.Takes!.Verdict, e.Takes.Basis.Count)));
    }

    [Fact]
    public async Task A_role_without_details_reads_the_verdict_alone()
    {
        static List<JsonElement> Of(JsonElement capability) => [.. capability.GetProperty("endpoints").EnumerateArray().Select(e => e.GetProperty("takes")).Where(t => t.ValueKind == JsonValueKind.Object)];
        var path = "/api/v1/capability?" + CoveFixture.Window;
        var all = Of(await (await fx.SignInAsync("demo:ana.west")).GetAsync("west", path));
        var few = Of(await (await fx.SignInAsync("demo:exec.west")).GetAsync("west", path));
        Assert.Equal(all.Select(t => t.GetProperty("verdict").GetString()), few.Select(t => t.GetProperty("verdict").GetString()));
        Assert.All(few, t => Assert.True(t.GetProperty("step").ValueKind == JsonValueKind.Null && t.GetProperty("basis").GetArrayLength() == 0));
    }

    [Fact]
    public async Task What_holds_work_up_ranks_the_same_answers_and_a_supplier_takes_the_place_of_not_known()
    {
        var (site, other) = (await SiteAsync(), await SiteAsync());
        await SeedAsync(site);
        Task<Cove.Data.Planning.SupplierWaitsDto> WaitingAsync(Guid of) => InAsync(of, (sp, _) => sp.GetRequiredService<Cove.Data.Planning.SupplierWaits>().LoadAsync(default));
        var read = await ReadAsync(site);
        var before = await WaitingAsync(site);
        Assert.Empty(before.Items);
        // Every address that a test settled is in one row and in one only.
        Assert.Equal(read.Negative + read.Conflicting, before.Blockers.Sum(b => b.Addresses) + before.NotKnown.Addresses);
        Assert.Equal(read.Endpoints.Where(e => e.Takes is { Basis.Count: > 0, Verdict: not Takes.NotKnown and not Takes.QuantumSafeNow }).Select(e => e.Takes!.Basis[0].Product).Distinct().Order(), before.Blockers.Select(b => b.Name).Order());
        Assert.Equal(("library", 1), before.Blockers.Where(b => b.Name == "OpenSSL").Select(b => (b.Kind, b.Addresses)).Single());
        // Orders waits for all of them, so none frees it.
        Assert.All(before.Blockers, b => Assert.True(b.Frees.Count == 0 && b.AlsoHeld.Single().Name == "Orders"));
        Assert.Contains(before.Blockers[0].AlsoHeld[0].By, w => w.Contains("without a current test", StringComparison.Ordinal));
        Assert.Equal(2, before.NotKnown.Addresses);

        // The supplier of the one product that the catalog does not have speaks: its server is no longer an unknown.
        await InAsync(site, async (_, db) =>
        {
            db.Add(new EvidenceFact
            {
                NativeKey = "said",
                SourceInstanceId = db.SourceInstances.Single(s => s.Code == "cmdb").Id,
                FirstKnownAt = Now.AddDays(-2),
                UpdatedAt = Now.AddDays(-2),
                FactKind = FactKinds.SupplierResponse,
                SubjectType = FactSubjects.Product,
                SubjectKey = "Payroll Export",
                Product = "Payroll Export",
                Release = "4.2",
                AttributesJson = """{"supplier":"Example Exports","response":"noResponse"}""",
                EvidenceState = EvidenceState.Claimed
            });
            return await db.SaveChangesAsync();
        });
        var after = await WaitingAsync(site);
        var row = after.Blockers.Single(b => b.Kind == "supplier");
        Assert.Equal(("Example Exports", 1, 1), (row.Name, row.Addresses, after.NotKnown.Addresses));
        Assert.Equal("Example Exports", Assert.Single(after.Items).Supplier);

        var elsewhere = await WaitingAsync(other);
        Assert.Equal((0, 0), (elsewhere.Blockers.Count, elsewhere.NotKnown.Addresses));
    }
}
