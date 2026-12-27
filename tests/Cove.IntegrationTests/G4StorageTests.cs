using System.Security.Cryptography;
using System.Text;
using Cove.Data.Storage;
using Cove.Reporting;
using DotNet.Testcontainers.Builders;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>State that must not live in one pod: the browser key ring and evidence and report files.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class G4StorageTests(CoveFixture fx)
{
    /// <summary>An S3-compatible server (SeaweedFS) that checks request signatures. Pinned by digest; a test service only.</summary>
    private const string Image = "chrislusf/seaweedfs@sha256:99e4fa17c0e5e449e75faa67957a6216b4c342f9c5ab868474c25d5f028c3aef";

    [Fact]
    public async Task The_session_key_ring_is_kept_in_the_database_and_not_in_the_pod()
    {
        await fx.SignInAsync("demo:ana.west");
        await using var sql = new NpgsqlConnection(fx.AdminConnectionString);
        await sql.OpenAsync();
        await using var cmd = sql.CreateCommand();
        cmd.CommandText = "SELECT count(*)::int FROM \"ProtectionKeys\"";
        Assert.True((int)(await cmd.ExecuteScalarAsync())! >= 1);
    }

    [Fact]
    public async Task Evidence_and_reports_round_trip_through_a_signed_s3_store_and_a_wrong_key_is_refused()
    {
        var access = "cove" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var config = $$"""{"identities":[{"name":"cove","credentials":[{"accessKey":"{{access}}","secretKey":"{{secret}}"}],"actions":["Admin","Read","Write","List"]}]}""";
        await using var container = new ContainerBuilder(Image)
            .WithResourceMapping(Encoding.UTF8.GetBytes(config), FilePath.Of("/etc/seaweedfs/s3.json"), 0, 0, DotNet.Testcontainers.Configurations.UnixFileModes.OtherRead | DotNet.Testcontainers.Configurations.UnixFileModes.GroupRead | DotNet.Testcontainers.Configurations.UnixFileModes.UserRead)
            .WithCommand("server", "-dir=/data", "-s3", "-s3.port=8333", "-s3.config=/etc/seaweedfs/s3.json", "-volume.max=5", "-master.volumeSizeLimitMB=64")
            .WithPortBinding(8333, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(8333)).Build();
        await container.StartAsync();
        var endpoint = $"http://{container.Hostname}:{container.GetMappedPublicPort(8333)}";
        using var client = new S3Client(endpoint, "cove-it", access, secret);
        // The bucket is created by the operator, never by COVE. Retry while the server finishes starting.
        for (var i = 0; i < 60 && !await client.BucketExistsAsync(default); i++)
        {
            await container.ExecAsync(["sh", "-c", "echo 's3.bucket.create -name cove-it' | weed shell"]);
            await Task.Delay(1000);
        }
        Assert.True(await client.BucketExistsAsync(default));

        var site = Guid.NewGuid();
        var store = new S3EvidenceStore(client);
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        var staged = await store.StageAsync(site, new MemoryStream(bytes), 1_000_000, default);
        Assert.Equal((Convert.ToHexStringLower(SHA256.HashData(bytes)), 300_000L), (staged.Sha256, staged.Length));
        await using (var read = await store.OpenStagedAsync(site, staged.Reference, default))
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        // Another site's prefix does not resolve the same reference.
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.OpenStagedAsync(Guid.NewGuid(), staged.Reference, default));
        await Assert.ThrowsAsync<UploadTooLargeException>(() => store.StageAsync(site, new MemoryStream(bytes), 1000, default));
        await store.PurgeStagedAsync(site, staged.Reference, default);
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.OpenStagedAsync(site, staged.Reference, default));
        await store.PurgeStagedAsync(site, staged.Reference, default);

        var reports = new S3ReportStore(client);
        var saved = await reports.SaveAsync(site, bytes, default);
        Assert.Equal(bytes, await reports.ReadAsync(site, saved.Reference, default));
        await reports.DeleteAsync(site, saved.Reference, default);
        Assert.Null(await reports.ReadAsync(site, saved.Reference, default));

        // The server checks signatures: the same request with another secret is refused, and the store reports unavailable.
        using var wrong = new S3Client(endpoint, "cove-it", access, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)));
        Assert.False(await wrong.BucketExistsAsync(default));
        var refused = await Assert.ThrowsAsync<IOException>(() => new S3ReportStore(wrong).SaveAsync(site, bytes, default));
        Assert.DoesNotContain(secret, refused.Message, StringComparison.Ordinal);
        Assert.Contains("403", refused.Message, StringComparison.Ordinal);
    }
}
