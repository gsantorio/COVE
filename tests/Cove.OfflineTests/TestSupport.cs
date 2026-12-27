using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Cove.Offline;

namespace Cove.OfflineTests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Cove.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>One ZIP entry, so that tests can write containers the builder would refuse to write.</summary>
internal sealed record RawEntry(string Name, byte[] Content, int Attributes = 0);

/// <summary>A sending and a receiving site with a key made for this test, and a private directory removed afterwards.</summary>
internal sealed class Lab : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly PackageDestination Hq = new() { Instance = "hq", Site = "west" };
    public const string KeyId = "west-test";

    public Lab()
    {
        Directory.CreateDirectory(Root);
        Key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Trusted = new TrustedKey
        {
            KeyId = KeyId,
            Algorithm = EcdsaP384Sha384.AlgorithmId,
            PublicKey = Key.ExportSubjectPublicKeyInfo(),
            OriginSites = ["west"],
            Destinations = [Hq],
            NotBefore = Now.AddDays(-100),
            NotAfter = Now.AddDays(100),
            Revoked = false,
        };
    }

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "cove-offline-tests-" + Guid.NewGuid().ToString("N"));
    public string Staging => Path.Combine(Root, "staging");
    public ECDsa Key { get; }
    public TrustedKey Trusted { get; set; }
    public FixedClock Clock { get; } = new(Now);
    public IReplayStore Replay { get; set; } = new InMemoryReplayStore();
    public PackageLimits Limits { get; set; } = PackageLimits.Default;
    public PackageDestination Identity { get; set; } = Hq;

    public static PackageInput Input(string name, byte[] content, string kind = "cmdb.snapshot", int records = 1) =>
        new() { Name = name, AdapterKind = kind, RecordCount = records, Open = () => new MemoryStream(content) };

    public static PackageRequest Request(params PackageInput[] files) => new()
    {
        Site = "west",
        Origin = new PackageOrigin { SourceCode = "cmdb-west", Label = "Isolated west plant" },
        Destination = Hq,
        Files = files.Length > 0 ? files : [Input("a.json", Text("{\"a\":1}")), Input("sub/b.jsonl", Text("one\ntwo\n"), "cipherazzi.publisher-jsonl", 2)],
    };

    public static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    public async Task<byte[]> BuildAsync(PackageRequest? request = null, PackageLimits? limits = null)
    {
        using var output = new MemoryStream();
        await new PackageBuilder(new EcdsaP384Signer(KeyId, Key), limits, Clock).BuildAsync(request ?? Request(), output);
        return output.ToArray();
    }

    /// <summary>A manifest that matches <paramref name="files"/>, open to any change before it is signed.</summary>
    public static JsonObject Manifest(params RawEntry[] files) => new()
    {
        ["schema"] = "cove.offline-package/1",
        ["packageId"] = Guid.NewGuid().ToString(),
        ["site"] = "west",
        ["origin"] = new JsonObject { ["sourceCode"] = "cmdb-west", ["label"] = "Isolated west plant" },
        ["destination"] = new JsonObject { ["instance"] = "hq", ["site"] = "west" },
        ["createdAt"] = "2026-12-01T11:00:00Z",
        ["signing"] = new JsonObject { ["keyId"] = KeyId, ["algorithm"] = "ecdsa-p384-sha384" },
        ["files"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject
        {
            ["path"] = f.Name,
            ["adapterKind"] = "cmdb.snapshot",
            ["recordCount"] = 1,
            ["length"] = f.Content.Length,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(f.Content)),
        })]),
    };

    /// <summary>Signs any manifest with the trusted key and packs it with any entries.</summary>
    public byte[] Pack(JsonObject manifest, params RawEntry[] entries)
    {
        var bytes = Text(manifest.ToJsonString());
        var signature = Key.SignData(bytes, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);
        return Zip([new RawEntry("manifest.json", bytes), new RawEntry("manifest.sig", signature), .. entries]);
    }

    public byte[] Pack(params RawEntry[] files) => Pack(Manifest(files), files);

    public static byte[] Zip(IEnumerable<RawEntry> entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var e in entries)
            {
                var entry = zip.CreateEntry(e.Name);
                if (e.Attributes != 0) entry.ExternalAttributes = e.Attributes;
                using var stream = entry.Open();
                stream.Write(e.Content);
            }
        return output.ToArray();
    }

    public static List<RawEntry> Unzip(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        return [.. zip.Entries.Select(e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return new RawEntry(e.FullName, copy.ToArray());
        })];
    }

    /// <summary>Repacks a package after changing its entries, keeping the original signature.</summary>
    public static byte[] Tamper(byte[] package, Func<RawEntry, RawEntry?> change, params RawEntry[] added) =>
        Zip([.. Unzip(package).Select(change).OfType<RawEntry>(), .. added]);

    public PackageVerifier Verifier() => new(new TrustStore([Trusted]), Replay, clock: Clock);

    public VerifyOptions Options => new() { Identity = Identity, StagingDirectory = Staging, Limits = Limits };

    public Task<PackageVerification> VerifyAsync(byte[] package) => Verifier().VerifyAndStageAsync(new MemoryStream(package), Options);

    /// <summary>Asserts the refusal, its place in the order of checks, and that staging holds nothing at all.</summary>
    public async Task<PackageVerification> RefusesAsync(byte[] package, string check, string code)
    {
        var result = await VerifyAsync(package);
        Assert.False(result.Accepted);
        Assert.Null(result.Staged);
        Assert.Equal((check, code), (result.Failure?.Check, result.Failure?.Code));
        var failedAt = result.Checks.ToList().FindIndex(c => c.Outcome == CheckOutcome.Failed);
        Assert.All(result.Checks.Take(failedAt), c => Assert.Equal(CheckOutcome.Passed, c.Outcome));
        Assert.All(result.Checks.Skip(failedAt + 1), c => Assert.Equal(CheckOutcome.NotRun, c.Outcome));
        AssertStagingEmpty();
        return result;
    }

    public void AssertStagingEmpty() => Assert.Empty(Directory.Exists(Staging) ? Directory.GetFileSystemEntries(Staging, "*", SearchOption.AllDirectories) : []);

    public void Dispose()
    {
        Key.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}
