using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Readiness;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Data.Storage;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>What osquery and Defender list about a machine, from the file to the answer on the page.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class EndpointToolTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private Task<Guid> SiteAsync() => InAsync(Guid.Empty, async (_, db) =>
    {
        var site = new Site { Code = "ep-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Now.AddDays(-60) };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    });

    /// <summary>One connection and one import of a file, from the file to the end, without a job.</summary>
    private Task ImportAsync(Guid site, string kind, string states, string file, string format = "json", object? options = null) => InAsync(site, async (sp, db) =>
    {
        var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.AdapterKind == kind);
        if (source is null) db.Add(source = new SourceInstance { Code = kind.Replace('.', '-'), Name = kind, AdapterKind = kind, PermittedEvidenceStates = states, CreatedAt = Now });
        var staged = await sp.GetRequiredService<IEvidenceStore>().StageAsync(site, new MemoryStream(Encoding.UTF8.GetBytes(file)), 64_000_000, default);
        var manifest = new FileManifest { SourceCode = source.Code, Format = format, Options = options is null ? null : JsonSerializer.SerializeToElement(options) };
        var run = new ImportRun { SourceInstanceId = source.Id, Mode = "commit", Status = ImportStatus.Queued, AdapterKind = kind, AdapterVersion = sp.GetRequiredService<IAdapterRegistry>().Find(kind)!.Describe().AdapterVersion, RequestedBy = "test", ManifestJson = JsonSerializer.Serialize(manifest, Canonical.Json), ContentDigest = staged.Sha256, ContentLength = staged.Length, StagedObjectRef = staged.Reference, CreatedAt = Now };
        db.Add(run);
        await db.SaveChangesAsync();
        await sp.GetRequiredService<ImportProcessor>().ProcessAsync(run.Id, default);
        var done = await db.ImportRuns.AsNoTracking().FirstAsync(r => r.Id == run.Id);
        Assert.True(done.Status == ImportStatus.Succeeded, $"{done.Status} {done.FailureCode} {done.FailureMessage}");
        return done;
    });

    private Task ScanAsync(Guid site, string host, string address, string serial)
    {
        var t = Now.AddHours(-2).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        return ImportAsync(site, "cove.tls-scan", "observed,tested", $$"""{"schema":"cove.tls-scan/1","scanId":"{{t}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"192.0.2.0/24","startedAt":"{{t}}","hosts":[{"address":"{{address}}","hostname":"{{host}}","endpoints":[{"port":443,"observedAt":"{{t}}","protocol":"TLSv1.3","groupsAccepted":["X25519"],"groupsRefused":["X25519MLKEM768"],"certificate":{"sha256":"{{new string('c', 64)}}","subject":"{{host}}","issuer":"Example Issuing CA 2","notBefore":"2026-12-01T04:30:00Z","notAfter":"2027-12-01T04:30:00Z","serial":"{{serial}}","keyAlgorithm":"rsaEncryption","keyBits":2048,"signatureAlgorithm":"sha256WithRSAEncryption","names":[]} }]}]}""");
    }

    private Task<WhatItTakes?> TakesAsync(Guid site) => InAsync(site, async (sp, _) =>
        (await sp.GetRequiredService<WhatItTakesQueries>().AddAsync(await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, DateTimeOffset.UtcNow), default), default)).Endpoints.Single().Takes);

    private Task<InstalledCertificatesDto> InstalledAsync(Guid site) => InAsync(site, (sp, _) => sp.GetRequiredService<InventoryQueries>().InstalledAsync(default));

    private string Fixture(string path) => File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", path));

    [Fact]
    public async Task A_server_nobody_could_judge_gets_a_verdict_from_what_osquery_lists()
    {
        var (site, other) = (await SiteAsync(), await SiteAsync());
        foreach (var one in new[] { site, other }) await ScanAsync(one, "app-041.example.test", "192.0.2.41", "0a41");
        Assert.Equal(Takes.NotKnown, (await TakesAsync(site))!.Verdict);

        await ImportAsync(site, "osquery.results", "installed", Fixture("osquery/linux.json"));
        var takes = (await TakesAsync(site))!;
        Assert.Equal(Takes.Upgrade, takes.Verdict);
        Assert.Contains(takes.Basis, b => b.Found.StartsWith("Red Hat Enterprise Linux 9.4", StringComparison.Ordinal));
        // The same machine, not a second one beside it.
        Assert.Equal(1, await InAsync(site, (_, db) => db.Assets.CountAsync(a => a.RetiredAt == null)));
        // The certificate of the list is recognized, and stays what it was: installed is not one more use.
        var certificate = await InAsync(site, (_, db) => db.Certificates.AsNoTracking().SingleAsync());
        var installed = Assert.Single((await InstalledAsync(site)).Items);
        Assert.Equal((certificate.Id, EvidenceState.Installed, "classical"), (installed.CertificateId!.Value, installed.EvidenceState, installed.KeyClassification));
        Assert.Equal(["app-041.example.test"], installed.On);
        Assert.Equal(1, await InAsync(site, (_, db) => db.CertificateUses.CountAsync()));

        // What one site's machines say never answers for another site.
        Assert.Equal(Takes.NotKnown, (await TakesAsync(other))!.Verdict);
        Assert.Equal(0, (await InstalledAsync(other)).Total);
    }

    [Fact]
    public async Task A_server_nobody_could_judge_gets_a_verdict_from_what_Defender_lists()
    {
        var site = await SiteAsync();
        await ScanAsync(site, "srv-051.example.test", "192.0.2.51", "0b");
        Assert.Equal(Takes.NotKnown, (await TakesAsync(site))!.Verdict);
        var options = new { exportedAt = "2026-12-01T04:30:00Z" };
        await ImportAsync(site, "defender.vulnerability-export", "installed", Fixture("defender/software.csv"), "csv", options);
        Assert.NotEqual(Takes.NotKnown, (await TakesAsync(site))!.Verdict);

        // Another serial number is another certificate, also with the same end date: it is listed by itself.
        await ImportAsync(site, "defender.vulnerability-export", "installed", Fixture("defender/certificates.csv"), "csv", options);
        var installed = Assert.Single((await InstalledAsync(site)).Items);
        Assert.Null(installed.CertificateId);
        Assert.Equal("unknown", installed.KeyClassification);
        Assert.Equal(1, await InAsync(site, (_, db) => db.Certificates.CountAsync()));
    }

    [Fact]
    public async Task Names_of_machines_go_to_readers_of_details_in_the_same_site_and_nothing_personal_is_stored()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var code = "it-osquery-" + Guid.NewGuid().ToString("N")[..6];
        var made = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code, name = code, adapterKind = "osquery.results" }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        await ops.ImportFileAsync("west", code, Path.Combine(fx.RepoRoot, "fixtures/osquery/windows.json"));

        var read = await (await fx.SignInAsync("demo:ana.west")).GetAsync("west", "/api/v1/certificates");
        Assert.Contains(read.GetProperty("onMachines").GetProperty("items").EnumerateArray(), c => c.GetProperty("on").EnumerateArray().Any(m => m.GetString() == "win-042.example.test"));
        // The help desk sees certificates and not the details, and no filtered list carries them.
        Assert.Equal(JsonValueKind.Null, (await (await fx.SignInAsync("demo:helpdesk.west")).GetAsync("west", "/api/v1/certificates")).GetProperty("onMachines").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await (await fx.SignInAsync("demo:ana.west")).GetAsync("west", "/api/v1/certificates?search=payroll")).GetProperty("onMachines").ValueKind);
        var east = await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/certificates");
        Assert.DoesNotContain("win-042", east.GetRawText(), StringComparison.Ordinal);

        await using var db = new NpgsqlConnection(fx.AdminConnectionString);
        await db.OpenAsync();
        await using var ask = new NpgsqlCommand("""SELECT (SELECT count(*) FROM "EvidenceFacts" t WHERE t::text ILIKE '%PLANTED%' OR t::text ILIKE '%someone@%') + (SELECT count(*) FROM "SourceRecordRevisions" t WHERE t::text ILIKE '%PLANTED%' OR t::text ILIKE '%someone@%') + (SELECT count(*) FROM "Assets" t WHERE t::text ILIKE '%PLANTED%') + (SELECT count(*) FROM "Deployments" t WHERE t::text ILIKE '%PLANTED%')""", db);
        Assert.Equal(0L, await ask.ExecuteScalarAsync());
    }
}
