using System.Security.Cryptography;
using Cove.Offline;

namespace Cove.OfflineTests;

public sealed class StoreTests : IDisposable
{
    private readonly Lab _lab = new();
    public void Dispose() => _lab.Dispose();

    // Replay

    [Fact]
    public async Task The_directory_store_remembers_across_instances()
    {
        var path = Path.Combine(_lab.Root, "replay");
        var package = await _lab.BuildAsync();
        _lab.Replay = new DirectoryReplayStore(path);
        Directory.Delete((await _lab.VerifyAsync(package)).Staged!.Directory, recursive: true);
        _lab.Replay = new DirectoryReplayStore(path);
        await _lab.RefusesAsync(package, CheckNames.Replay, FailureCodes.PackageReplayed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_one_of_many_concurrent_deliveries_is_staged(bool onDisk)
    {
        if (onDisk) _lab.Replay = new DirectoryReplayStore(Path.Combine(_lab.Root, "replay"));
        var package = await _lab.BuildAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => _lab.VerifyAsync(package))));
        Assert.Single(results, r => r.Accepted);
        Assert.All(results.Where(r => !r.Accepted), r => Assert.Contains(r.Failure!.Code, new[] { FailureCodes.PackageReplayed, FailureCodes.StagingConflict }));
        Assert.Single(Directory.GetFileSystemEntries(_lab.Staging));
    }

    [Fact]
    public async Task Losing_the_race_for_an_id_is_reported_as_a_replay()
    {
        _lab.Replay = new LateReplay();
        var result = await _lab.VerifyAsync(await _lab.BuildAsync());
        Assert.False(result.Accepted);
        Assert.Equal((CheckNames.Replay, FailureCodes.PackageReplayed), (result.Failure!.Check, result.Failure.Code));
        Assert.Equal(CheckOutcome.NotRun, result.Checks[^1].Outcome);
        _lab.AssertStagingEmpty();
    }

    [Fact]
    public async Task A_failing_replay_store_leaves_staging_empty()
    {
        _lab.Replay = new BrokenReplay();
        var package = await _lab.BuildAsync();
        await Assert.ThrowsAsync<IOException>(() => _lab.VerifyAsync(package));
        _lab.AssertStagingEmpty();
    }

    [Fact]
    public async Task A_package_already_in_staging_is_not_replaced()
    {
        var package = await _lab.BuildAsync();
        var staged = (await _lab.VerifyAsync(package)).Staged!;
        _lab.Replay = new InMemoryReplayStore(); // the record was lost
        var second = await _lab.VerifyAsync(package);
        Assert.Equal(FailureCodes.StagingConflict, second.Failure?.Code);
        Assert.True(File.Exists(staged.Files[0].FullPath));
    }

    // Trust store

    [Fact]
    public void A_store_round_trips_through_a_directory_of_entries()
    {
        var path = Directory.CreateDirectory(Path.Combine(_lab.Root, "trust")).FullName;
        File.WriteAllText(Path.Combine(path, "1.json"), TrustStore.Serialize([_lab.Trusted]));
        File.WriteAllText(Path.Combine(path, "2.json"), TrustStore.Serialize([_lab.Trusted with { KeyId = "second" }]));
        var store = TrustStore.Load(path);
        Assert.Equal(["second", Lab.KeyId], store.Keys.Select(k => k.KeyId).Order());
        Assert.Equal(_lab.Trusted.PublicKey, store.Find(Lab.KeyId)!.PublicKey);
        Assert.Equal(_lab.Trusted.NotAfter, store.Find(Lab.KeyId)!.NotAfter);

        File.WriteAllText(Path.Combine(path, "3.json"), TrustStore.Serialize([_lab.Trusted]));
        Assert.Throws<TrustStoreException>(() => TrustStore.Load(path));
    }

    [Fact]
    public void The_published_example_loads() =>
        Assert.Single(TrustStore.Load(Path.Combine(Repo.Root, "fixtures/offline/trust-store.example.json")).Keys);

    [Fact]
    public void Private_keys_are_refused()
    {
        var path = Directory.CreateDirectory(Path.Combine(_lab.Root, "trust")).FullName;
        Assert.Throws<TrustStoreException>(() => new TrustStore([_lab.Trusted with { PublicKey = _lab.Key.ExportPkcs8PrivateKey() }]));
        Assert.Throws<TrustStoreException>(() => new TrustStore([_lab.Trusted with { PublicKey = _lab.Key.ExportECPrivateKey() }]));

        var file = Path.Combine(path, "1.json");
        File.WriteAllText(file, TrustStore.Serialize([_lab.Trusted with { Comment = _lab.Key.ExportPkcs8PrivateKeyPem() }]));
        var error = Assert.Throws<TrustStoreException>(() => TrustStore.Load(file));
        Assert.Contains("private key", error.Message, StringComparison.Ordinal);

        File.WriteAllText(file, TrustStore.Serialize([_lab.Trusted]));
        File.WriteAllText(Path.Combine(path, "west.pem"), "");
        Assert.Throws<TrustStoreException>(() => TrustStore.Load(path));
    }

    [Fact]
    public void Entries_that_could_mislead_are_refused()
    {
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TrustedKey[] bad =
        [
            _lab.Trusted with { PublicKey = p256.ExportSubjectPublicKeyInfo() },
            _lab.Trusted with { PublicKey = [.. _lab.Trusted.PublicKey, 0] },
            _lab.Trusted with { Algorithm = "none" },
            _lab.Trusted with { OriginSites = [] },
            _lab.Trusted with { OriginSites = ["*"] },
            _lab.Trusted with { Destinations = [] },
            _lab.Trusted with { NotAfter = _lab.Trusted.NotBefore },
        ];
        Assert.All(bad, key => Assert.Throws<TrustStoreException>(() => new TrustStore([key])));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"schema\":\"cove.offline-trust-store/2\",\"keys\":[]}")]
    public void Unreadable_stores_are_refused(string content)
    {
        var file = Path.Combine(_lab.Root, "trust.json");
        File.WriteAllText(file, content);
        Assert.Throws<TrustStoreException>(() => TrustStore.Load(file));
        Assert.Throws<TrustStoreException>(() => TrustStore.Load(Path.Combine(_lab.Root, "absent")));
    }

    // Replaceable algorithm

    [Fact]
    public async Task Another_algorithm_needs_no_format_change()
    {
        var algorithms = new SignatureAlgorithms(new EcdsaP384Sha384(), new ToyAlgorithm());
        var key = _lab.Trusted with { KeyId = "toy", Algorithm = ToyAlgorithm.AlgorithmId, PublicKey = [7] };
        using var output = new MemoryStream();
        await new PackageBuilder(new ToySigner(), clock: _lab.Clock).BuildAsync(Lab.Request(), output);

        var verifier = new PackageVerifier(new TrustStore([key], algorithms), _lab.Replay, algorithms, _lab.Clock);
        Assert.True((await verifier.VerifyAndStageAsync(new MemoryStream(output.ToArray()), _lab.Options)).Accepted);

        // A key is bound to its algorithm: the same ID registered for ECDSA does not accept a signature of another kind.
        var mixed = new PackageVerifier(new TrustStore([_lab.Trusted with { KeyId = "toy" }]), new InMemoryReplayStore(), algorithms, _lab.Clock);
        var refused = await mixed.VerifyAsync(new MemoryStream(output.ToArray()), _lab.Options);
        Assert.Equal(FailureCodes.AlgorithmMismatch, refused.Failure?.Code);
    }

    /// <summary>Stands in for a future algorithm with large signatures. It has no security.</summary>
    private sealed class ToyAlgorithm : ISignatureAlgorithm
    {
        public const string AlgorithmId = "toy-for-tests";
        public string Id => AlgorithmId;
        public bool IsValidPublicKey(ReadOnlySpan<byte> subjectPublicKeyInfo) => subjectPublicKeyInfo is [7];
        public bool Verify(ReadOnlySpan<byte> subjectPublicKeyInfo, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) => signature.SequenceEqual(Sign(data));
        public static byte[] Sign(ReadOnlySpan<byte> data) => [.. SHA512.HashData(data), .. new byte[4563]]; // as long as an ML-DSA-87 signature
    }

    private sealed class ToySigner : IPackageSigner
    {
        public string KeyId => "toy";
        public string Algorithm => ToyAlgorithm.AlgorithmId;
        public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.FromResult(ToyAlgorithm.Sign(data.Span));
    }

    private sealed class LateReplay : IReplayStore
    {
        public Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct) => Task.FromResult(false);
        public Task ReleaseAsync(Guid packageId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class BrokenReplay : IReplayStore
    {
        public Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct) => throw new IOException("disk full");
        public Task ReleaseAsync(Guid packageId, CancellationToken ct) => Task.CompletedTask;
    }
}
