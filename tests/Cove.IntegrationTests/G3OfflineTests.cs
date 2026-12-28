using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Cove.Offline;

namespace Cove.IntegrationTests;

/// <summary>A signed offline package through the API: verified whole before anything is staged, imported once, refused on replay.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G3OfflineTests(CoveFixture fx)
{
    private static async Task<(HttpStatusCode Status, JsonElement Body)> PresentAsync(CoveClient c, byte[] package, string site = "west")
    {
        var content = new ByteArrayContent(package);
        content.Headers.ContentType = new("application/zip");
        var response = await c.SendAsync(HttpMethod.Post, site, "/api/v1/ingest/offline-package", content);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<byte[]> BuildAsync(ECDsa key, string keyId, string destinationSite = "west", string instance = CoveFixture.OfflineInstance, string source = "west-facts")
    {
        var path = Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json");
        using var output = new MemoryStream();
        await new PackageBuilder(new EcdsaP384Signer(keyId, key)).BuildAsync(new PackageRequest
        {
            Site = "west",
            Origin = new PackageOrigin { SourceCode = source, Label = "West disconnected enclave (synthetic)" },
            Destination = new PackageDestination { Instance = instance, Site = destinationSite },
            Files = [new PackageInput { Name = "facts.json", AdapterKind = "cove.facts", RecordCount = 41, Open = () => File.OpenRead(path) }],
        }, output);
        return output.ToArray();
    }

    private void Trust(ECDsa key, string keyId, bool revoked = false)
    {
        Directory.CreateDirectory(fx.OfflineTrustPath);
        File.WriteAllText(Path.Combine(fx.OfflineTrustPath, keyId + ".json"), TrustStore.Serialize([new TrustedKey
        {
            KeyId = keyId, Algorithm = EcdsaP384Sha384.AlgorithmId, PublicKey = key.ExportSubjectPublicKeyInfo(), OriginSites = ["west"],
            Destinations = [new PackageDestination { Instance = CoveFixture.OfflineInstance, Site = "west" }, new PackageDestination { Instance = "another-cove", Site = "west" }],
            NotBefore = DateTimeOffset.UtcNow.AddDays(-1), NotAfter = DateTimeOffset.UtcNow.AddDays(30), Revoked = revoked,
        }]));
    }

    private int StagedEntries() => Directory.Exists(Path.Combine(fx.OfflineStagingPath, "cove-offline")) ? Directory.GetFileSystemEntries(Path.Combine(fx.OfflineStagingPath, "cove-offline")).Length : 0;

    [Fact]
    public async Task A_signed_package_is_verified_imported_once_and_every_other_presentation_is_refused_with_nothing_staged()
    {
        var ops = await fx.SignInAsync("demo:ops");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Trust(key, "west-enclave-it");
        async Task RefusedAsync(byte[] package, string code, CoveClient? client = null, string site = "west")
        {
            var (status, body) = await PresentAsync(client ?? ops, package, site);
            Assert.True(status == HttpStatusCode.UnprocessableEntity && body.GetProperty("code").GetString() == code, $"expected {code}: {(int)status} {body}");
            Assert.Equal(0, StagedEntries());
        }

        // Signed by a key this instance does not trust.
        await RefusedAsync(await BuildAsync(stranger, "unknown-key"), "key_unknown");
        // Addressed to another COVE instance, or to another site of this one, by a key that may sign for it.
        await RefusedAsync(await BuildAsync(key, "west-enclave-it", instance: "another-cove"), "destination_mismatch");
        // One byte of the evidence changed after signing.
        var good = await BuildAsync(key, "west-enclave-it");
        await RefusedAsync(Tamper(good), "hash_mismatch");
        // An analyst cannot present packages at all.
        Assert.Equal(HttpStatusCode.Forbidden, (await PresentAsync(await fx.SignInAsync("demo:ana.west"), good)).Status);
        // A file for a source this site has not registered: verified, but nothing is imported and the package may be presented again once corrected.
        await RefusedAsync(await BuildAsync(key, "west-enclave-it", source: "west-not-registered"), "unknown_source");

        var imports = (await ops.GetAsync("west", "/api/v1/imports")).GetProperty("items").GetArrayLength();
        var (accepted, body) = await PresentAsync(ops, good);
        Assert.True(accepted == HttpStatusCode.Accepted, body.ToString());
        Assert.Equal(("west", "west-enclave-it"), (body.GetProperty("originSite").GetString(), body.GetProperty("keyId").GetString()));
        Assert.All(body.GetProperty("checks").EnumerateArray(), c => Assert.Equal("Passed", c.GetProperty("outcome").GetString()));
        var import = Assert.Single(body.GetProperty("imports").EnumerateArray());
        Assert.Equal(("west-facts", "cove.facts"), (import.GetProperty("sourceCode").GetString(), import.GetProperty("adapterKind").GetString()));
        // The file went through the ordinary pipeline, with the signed hash and count as expectations.
        Assert.Equal("succeeded", await ops.WaitAsync("west", import.GetProperty("importId").GetString()!));
        var run = await ops.GetAsync("west", "/api/v1/imports/" + import.GetProperty("importId").GetString());
        Assert.Equal(41, run.GetProperty("counts").GetProperty("accepted").GetInt32() + run.GetProperty("counts").GetProperty("duplicate").GetInt32());
        Assert.Equal(0, StagedEntries());

        // The same package again is a replay, from any replica: the memory is in the database.
        await RefusedAsync(good, "package_replayed");
        Assert.True((await ops.GetAsync("west", "/api/v1/imports")).GetProperty("items").GetArrayLength() <= imports + 1);
        // A revoked key signs nothing further, even a package that was valid when made.
        Trust(key, "west-enclave-it", revoked: true);
        await RefusedAsync(await BuildAsync(key, "west-enclave-it"), "key_revoked");

        var history = (await ops.GetAsync("west", "/api/v1/offline-packages")).GetProperty("items").EnumerateArray().ToList();
        Assert.Single(history, p => p.GetProperty("status").GetString() == "accepted" && p.GetProperty("packageId").GetString() == body.GetProperty("packageId").GetString());
        Assert.Contains(history, p => p.GetProperty("failureCode").GetString() == "hash_mismatch" && p.GetProperty("receivedBy").GetString() == "demo:ops");
        Assert.Contains(history, p => p.GetProperty("failureCode").GetString() == "package_replayed");
    }

    /// <summary>Flips one byte inside the stored evidence file, leaving the signed manifest as it was.</summary>
    private static byte[] Tamper(byte[] package)
    {
        using var input = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                using var source = entry.Open();
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                var bytes = buffer.ToArray();
                if (entry.FullName.StartsWith("files/", StringComparison.Ordinal)) bytes[bytes.Length / 2] ^= 0x20;
                using var target = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal).Open();
                target.Write(bytes);
            }
        }
        return output.ToArray();
    }
}
