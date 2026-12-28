using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>Stored data, signers and listed keys: the verdicts a reader gets, what a key is tied to, who sees what, and that nothing crosses a site.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class StoredProtectionTests(CoveFixture fx)
{
    private const string Route = "/api/v1/stored-protection";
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

    /// <summary>One system with one service, one that nobody speaks about, and the statements and keys of <paramref name="facts"/>.</summary>
    private async Task<(Guid Site, Guid System, Guid Service)> SiteWithAsync(Func<Guid, EvidenceFact[]> facts, bool threat = true)
    {
        var site = await NewSiteAsync();
        return await InSiteAsync(site, async (_, db) =>
        {
            var source = new SourceInstance { Code = "facts", Name = "facts", AdapterKind = "cove.facts", PermittedEvidenceStates = "declared", CreatedAt = Now.AddDays(-50) };
            SystemRecordEntity System(string name) => new() { NativeKey = name, Name = name, SourceInstanceId = source.Id, FirstKnownAt = Now.AddDays(-40), UpdatedAt = Now };
            var (ledger, quiet) = (System("Ledger"), System("Quiet"));
            var service = new BusinessService { NativeKey = "svc", Name = "Ledger service", SystemId = ledger.Id, SourceInstanceId = source.Id, FirstKnownAt = Now.AddDays(-40), UpdatedAt = Now };
            db.AddRange(source, ledger, quiet, service);
            if (threat) db.Add(new ThreatDate { Number = 1, Date = new(2035, 1, 1), YearOnly = true, SetBy = "x", SetAt = Now.AddDays(-1) });
            foreach (var fact in facts(ledger.Id))
            {
                fact.SourceInstanceId = source.Id; fact.FirstKnownAt = Now.AddDays(-10); fact.UpdatedAt = Now;
                db.Add(fact);
            }
            await db.SaveChangesAsync();
            return (site, ledger.Id, service.Id);
        });
    }

    private static EvidenceFact Fact(string kind, Guid? system, object attributes, string? subjectType = null, string subject = "Ledger") => new()
    {
        NativeKey = Guid.NewGuid().ToString("N"),
        FactKind = kind,
        SubjectType = subjectType ?? FactSubjects.System,
        SubjectKey = subject,
        SystemId = system,
        AttributesJson = JsonSerializer.Serialize(attributes),
        EvidenceState = kind == FactKinds.CryptographicKey ? EvidenceState.Configured : EvidenceState.Declared,
    };

    private Task<StoredProtectionDto?> ReadAsync(Guid site, Guid? service = null, bool detail = true) =>
        InSiteAsync(site, (services, _) => services.GetRequiredService<StoredProtectionQueries>().ReadAsync(service, detail, CancellationToken.None));

    [Fact]
    public async Task Data_with_a_safe_cipher_and_a_classical_key_counts_as_not_quantum_safe_and_past_the_threat_date()
    {
        var (site, _, service) = await SiteWithAsync(system =>
        [
            Fact(FactKinds.StorageProtection, system, new { dataSet = "Books", encryptionAlgorithm = "AES-256-XTS", wrappingMethod = "RSA-OAEP-3072" }),
            Fact(FactKinds.StorageProtection, system, new { dataSet = "Cache", encryptionAlgorithm = "AES-256-GCM", wrappingMethod = "ECDH P-384" }),
            Fact(FactKinds.StorageProtection, system, new { dataSet = "Archive", encryptionAlgorithm = "AES-256-GCM", wrappingMethod = "AES-KW-256" }),
            Fact(FactKinds.StorageProtection, system, new { dataSet = "Notes", encryptionAlgorithm = "AES-256-GCM" }),
            Fact(FactKinds.DataLifetime, system, new { dataSet = "books", protectUntil = "2041-12-31" }),
            Fact(FactKinds.DataLifetime, system, new { dataSet = "Cache", protectUntil = "2030-01-01" }),
            Fact(FactKinds.DataLifetime, system, new { dataSet = "Archive", protectUntil = "2041-12-31" }),
            Fact(FactKinds.SigningTrust, system, new { signer = "Boot", signatureAlgorithm = "RSA-2048-SHA256", trustAnchorAlgorithm = "RSA-2048", anchorUpdatable = "false" }),
            Fact(FactKinds.SigningTrust, system, new { signer = "Release", signatureAlgorithm = "ECDSA-P256-SHA256", anchorUpdatable = "true" }),
            Fact(FactKinds.SigningTrust, system, new { signer = "New", signatureAlgorithm = "ML-DSA-65", trustAnchorAlgorithm = "ML-DSA-87", anchorUpdatable = "false" }),
        ]);
        var all = (await ReadAsync(site))!;
        Assert.Equal(new StoredCountDto(4, 2, 0, 1, 0, 1), all.Summary.Storage);
        Assert.Equal(new StoredCountDto(3, 2, 0, 0, 1, 0), all.Summary.Signing);
        // Only the books are both open to a quantum computer and still secret by then; only the boot signer cannot get a new anchor.
        Assert.Equal((1, 1, 1), (all.Summary.SecretAfterThreat, all.Summary.AnchorsFixed, all.Summary.SystemsNotStated));
        var books = all.Items.Single(i => i.Name == "Books");
        Assert.Equal((new DateOnly(2041, 12, 31), true), (books.ProtectUntil, books.SecretAfterThreat));
        Assert.Equal([StoredResult.NotAtRisk, StoredResult.NotQuantumSafe], books.Parts.Select(p => p.Result));
        Assert.Null(all.Items.Single(i => i.Name == "Notes").SecretAfterThreat);
        Assert.Equal("Books", all.Items[0].Name);
        Assert.Equal(7, (await ReadAsync(site, service))!.Total);
    }

    [Fact]
    public async Task Without_a_threat_date_no_data_is_said_to_outlast_it()
    {
        var (site, _, _) = await SiteWithAsync(system =>
        [
            Fact(FactKinds.StorageProtection, system, new { dataSet = "Books", encryptionAlgorithm = "AES-256-XTS", wrappingMethod = "RSA-3072" }),
            Fact(FactKinds.DataLifetime, system, new { dataSet = "Books", protectUntil = "2041-12-31" }),
        ], threat: false);
        var all = (await ReadAsync(site))!;
        Assert.Null(Assert.Single(all.Items).SecretAfterThreat);
        Assert.Equal(0, all.Summary.SecretAfterThreat);
    }

    [Fact]
    public async Task A_key_belongs_to_a_system_only_where_the_list_or_a_person_says_so()
    {
        const string Arn = "arn:aws:kms:us-west-2:111122223333:key/1111";
        EvidenceFact Key(string id, string name, string provider, string? spec, string usage, string type = FactSubjects.Key, string? subject = null, Guid? system = null) =>
            Fact(FactKinds.CryptographicKey, system, spec is null ? new { provider, keyId = id, keyName = name, usage } : (object)new { provider, keyId = id, keyName = name, keySpec = spec, usage }, type, subject ?? id);
        var (site, system, service) = await SiteWithAsync(ledger =>
        [
            Key(Arn, "alias/books", "aws", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT"),
            Key("https://v.example.test/keys/tagged", "tagged", "azure", "RSA 3072", "wrapKey", FactSubjects.System, "Ledger", ledger),
            Key("https://v.example.test/keys/twin", "twin", "azure", "EC P-256", "sign"),
            Key("https://w.example.test/keys/twin", "twin", "azure", null, "sign"),
            // The file names a system that the inventory does not have.
            Key("https://v.example.test/keys/lost", "lost", "azure", "RSA 2048", "wrapKey", FactSubjects.System, "Nowhere"),
            Fact(FactKinds.StorageProtection, ledger, new { dataSet = "Books", encryptionAlgorithm = "AES-256-XTS", keyReference = Arn }),
            // Two keys have this name, so it says nothing about either.
            Fact(FactKinds.StorageProtection, ledger, new { dataSet = "Notes", encryptionAlgorithm = "AES-256-XTS", keyReference = "twin" }),
        ]);
        var all = (await ReadAsync(site))!;
        StoredItemDto Named(string name) => all.Items.Single(i => i.Name == name);
        Assert.Equal(system, Assert.Single(Named("alias/books").Places).SystemId);
        Assert.Equal(system, Assert.Single(Named("tagged").Places).SystemId);
        Assert.All(all.Items.Where(i => i.Name == "twin"), i => Assert.Empty(i.Places));
        Assert.Equal(("Nowhere", null), (Named("lost").Places[0].Name, Named("lost").Places[0].SystemId));
        Assert.Equal(3, all.Summary.KeysNotPlaced);
        Assert.Equal(new StoredCountDto(5, 3, 0, 1, 0, 1), all.Summary.Keys);
        // The list names the very key an owner wrote down, so its type says how the data's key is protected.
        Assert.Equal([StoredResult.NotAtRisk, StoredResult.NotAtRisk], Named("Books").Parts.Select(p => p.Result));
        Assert.Equal(StoredResult.NotKnown, Named("Notes").Result);
        Assert.Equal(["Books", "Notes", "alias/books", "tagged"], (await ReadAsync(site, service))!.Items.Select(i => i.Name).Order(StringComparer.Ordinal));

        // The cryptography list of the system has the same algorithms, under an origin of their own.
        var list = (await InSiteAsync(site, (services, _) => services.GetRequiredService<CbomQueries>().FindAsync(new(true, true, true), CbomKind.System, service, new QueryWindow(null, null, Now), CancellationToken.None)))!;
        Assert.Equal([CbomOrigin.Stated], list.Summary.Origins);
        Assert.All(list.Assets, a => Assert.True(a.Origin == CbomOrigin.Stated && a.EvidenceState is EvidenceState.Declared or EvidenceState.Configured));
        Assert.Contains(list.Assets, a => a.Classification == CryptoClass.Classical && a.Where == "tagged");
        Assert.DoesNotContain(list.Assets, a => a.Where is "twin" or "lost");
        // Nobody saw it in use, so no figure about use has it, and it was not known before it was stated.
        Assert.Empty(await InSiteAsync(site, async (services, _) => (await services.GetRequiredService<CbomQueries>().InUseAsync(new QueryWindow(null, null, Now), CancellationToken.None))[service].ToList()));
        Assert.Empty((await InSiteAsync(site, (services, _) => services.GetRequiredService<CbomQueries>().FindAsync(new(true, true, true), CbomKind.System, service, new QueryWindow(null, null, Now.AddDays(-20)), CancellationToken.None)))!.Assets);
    }

    [Fact]
    public async Task A_key_list_is_uploaded_read_back_and_kept_in_its_site_and_a_file_with_a_key_leaves_nothing()
    {
        var (admin, ops, ana, eli) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"), await fx.SignInAsync("demo:eli.east"));
        var code = "it-keys-" + Guid.NewGuid().ToString("N")[..6];
        Assert.Equal(HttpStatusCode.Created, (await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code, name = code, adapterKind = "cloud.key-list" }))).StatusCode);
        string Fixture(string name) => Path.Combine(fx.RepoRoot, "fixtures", "key-lists", name);
        static int Count(JsonElement run, string name) => run.GetProperty("counts").GetProperty(name).GetInt32();
        try
        {
            Assert.Equal(7, Count(await ops.ImportFileAsync("west", code, Fixture("aws.json")), "accepted"));
            Assert.Equal(5, Count(await ops.ImportFileAsync("west", code, Fixture("google.json")), "accepted"));
            Assert.Equal(5, Count(await ops.ImportFileAsync("west", code, Fixture("google.json")), "duplicate"));

            var stored = await ana.GetAsync("west", Route);
            var keys = stored.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("kind").GetString() == "key").ToDictionary(i => i.GetProperty("name").GetString()!);
            Assert.Equal("notAtRisk", keys["alias/payroll-ledger"].GetProperty("result").GetString());
            Assert.Equal("notQuantumSafe", keys["release"].GetProperty("result").GetString());
            Assert.Equal("notKnown", keys["outside"].GetProperty("result").GetString());
            Assert.Equal("Payroll", keys["ledger"].GetProperty("places")[0].GetProperty("name").GetString());
            Assert.Equal(0, keys["release"].GetProperty("places").GetArrayLength());

            // The site next door has none of it, and this site's service is no service there.
            var service = (await ana.GetAsync("west", "/api/v1/services?limit=100")).GetProperty("items").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Payroll").GetProperty("id").GetString();
            Assert.Contains("\"ledger\"", (await ana.GetAsync("west", $"{Route}?serviceId={service}")).GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("payroll-ledger", (await eli.GetAsync("east", Route)).GetRawText(), StringComparison.Ordinal);
            Assert.Equal(404, await eli.StatusAsync("east", $"{Route}?serviceId={service}"));
            Assert.Equal(403, await eli.StatusAsync("west", Route));
            Assert.Equal(422, await ana.StatusAsync("west", $"{Route}?serviceId=no-id"));

            // The value of a private key next to good rows: nothing of the file stays.
            var bad = Encoding.UTF8.GetBytes("{\"Keys\":[{\"KeyId\":\"it-never-kept\"}]} {\"KeyId\":\"it-never-kept\",\"PrivateKeyPlaintext\":\"bWFkZSB1cA==\"}");
            var refused = await ops.ImportFileAsync("west", code, "bad.json", expect: "failed", bytes: bad);
            Assert.Contains("prohibited_content", refused.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("it-never-kept", (await ana.GetAsync("west", Route)).GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            // Other tests count what the sample data holds.
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).SingleAsync(), "test", "user");
            await db.EvidenceFacts.Where(f => f.FactKind == FactKinds.CryptographicKey).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task A_role_without_single_records_gets_the_numbers_and_no_name()
    {
        var ops = await fx.SignInAsync("demo:ops");
        await ops.ImportFileAsync("west", "west-facts", Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json"));
        var (full, shown) = (await (await fx.SignInAsync("demo:ana.west")).GetAsync("west", Route), await (await fx.SignInAsync("demo:exec.west")).GetAsync("west", Route));
        Assert.True(shown.GetProperty("detailHidden").GetBoolean());
        Assert.False(full.GetProperty("detailHidden").GetBoolean());
        Assert.Equal(0, shown.GetProperty("items").GetArrayLength());
        Assert.True(full.GetProperty("items").GetArrayLength() > 0);
        Assert.Equal(full.GetProperty("summary").GetRawText(), shown.GetProperty("summary").GetRawText());
        Assert.DoesNotContain("Payroll", shown.GetRawText(), StringComparison.Ordinal);
        foreach (var account in new[] { "demo:ops", "demo:helpdesk.west" })
            Assert.Equal(403, await (await fx.SignInAsync(account)).StatusAsync("west", Route));
    }
}
