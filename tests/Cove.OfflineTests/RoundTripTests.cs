using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Offline;
using Json.Schema;

namespace Cove.OfflineTests;

public sealed class RoundTripTests : IDisposable
{
    private static readonly JsonSchema Schema = JsonSchema.FromFile(Path.Combine(Repo.Root, "contracts/schemas/cove.offline-package-1.schema.json"));
    private readonly Lab _lab = new();
    public void Dispose() => _lab.Dispose();

    [Fact]
    public async Task A_signed_package_is_staged_with_its_routing_details()
    {
        var result = await _lab.VerifyAsync(await _lab.BuildAsync());

        Assert.True(result.Accepted);
        Assert.Null(result.Failure);
        Assert.Equal(CheckNames.InOrder, result.Checks.Select(c => c.Check));
        Assert.All(result.Checks, c => Assert.Equal((CheckOutcome.Passed, "ok"), (c.Outcome, c.Code)));
        Assert.Equal([("files/a.json", "cmdb.snapshot", "cmdb-west", 1), ("files/sub/b.jsonl", "cipherazzi.publisher-jsonl", "cmdb-west", 2)],
            result.Staged!.Files.Select(f => (f.Path, f.AdapterKind, f.SourceCode, f.RecordCount)));
        Assert.Equal("{\"a\":1}", File.ReadAllText(result.Staged.Files[0].FullPath));
        Assert.Equal("one\ntwo\n", File.ReadAllText(result.Staged.Files[1].FullPath));
        // Only the package itself is there: the working folder is gone, the signed manifest is kept as evidence.
        Assert.Equal([result.Staged.Directory], Directory.GetFileSystemEntries(_lab.Staging));
        Assert.Equal(["files", "manifest.json", "manifest.sig"], Directory.GetFileSystemEntries(result.Staged.Directory).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_file_can_name_its_own_source()
    {
        var input = Lab.Input("a.json", Lab.Text("x")) with { SourceCode = "other-source", SchemaVersion = "cove.cmdb-snapshot/1" };
        var file = Assert.Single((await _lab.VerifyAsync(await _lab.BuildAsync(Lab.Request(input)))).Staged!.Files);
        Assert.Equal(("other-source", "cove.cmdb-snapshot/1"), (file.SourceCode, file.SchemaVersion));
    }

    [Fact]
    public async Task Staged_files_are_readable_by_the_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        var staged = (await _lab.VerifyAsync(await _lab.BuildAsync(Lab.Request(Lab.Input("x/y/z.json", Lab.Text("1")))))).Staged!;
        const UnixFileMode others = ~(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var path in Directory.GetFileSystemEntries(_lab.Staging, "*", SearchOption.AllDirectories)) Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(path) & others);
        Assert.True(File.Exists(staged.Files[0].FullPath));
    }

    [Fact]
    public async Task A_stream_that_cannot_seek_is_accepted()
    {
        await using var stream = new ForwardOnly(await _lab.BuildAsync());
        Assert.True((await _lab.Verifier().VerifyAndStageAsync(stream, _lab.Options)).Accepted);
    }

    [Fact]
    public async Task Verify_only_stages_and_records_nothing()
    {
        var package = await _lab.BuildAsync();
        var result = await _lab.Verifier().VerifyAsync(new MemoryStream(package), _lab.Options);
        Assert.True(result.Accepted);
        Assert.Null(result.Staged);
        Assert.Equal("not_run", result.Checks[^1].Code);
        _lab.AssertStagingEmpty();
        Assert.True((await _lab.VerifyAsync(package)).Accepted);
    }

    [Fact]
    public async Task Verify_only_without_a_replay_store_does_not_claim_the_check()
    {
        var verifier = new PackageVerifier(new TrustStore([_lab.Trusted]), replay: null, clock: _lab.Clock);
        var result = await verifier.VerifyAsync(new MemoryStream(await _lab.BuildAsync()), _lab.Options);
        Assert.True(result.Accepted);
        Assert.Equal(CheckOutcome.NotRun, result.Checks.Single(c => c.Check == CheckNames.Replay).Outcome);
        await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.VerifyAndStageAsync(Stream.Null, _lab.Options));
    }

    [Fact]
    public async Task Very_compressible_input_is_stored_so_that_the_receiver_accepts_it()
    {
        var result = await _lab.VerifyAsync(await _lab.BuildAsync(Lab.Request(Lab.Input("zeros.bin", new byte[5 << 20]))));
        Assert.True(result.Accepted, result.Failure?.Code);
    }

    [Theory]
    [InlineData("../a.json")]
    [InlineData("/a.json")]
    [InlineData("a\\b.json")]
    [InlineData("")]
    public async Task The_builder_refuses_unsafe_names(string name) =>
        await Assert.ThrowsAsync<PackageBuildException>(() => _lab.BuildAsync(Lab.Request(Lab.Input(name, [1]))));

    [Fact]
    public async Task The_builder_refuses_input_that_changes_while_it_is_read()
    {
        var calls = 0;
        var input = Lab.Input("a.json", []) with { Open = () => new MemoryStream([(byte)calls++]) };
        await Assert.ThrowsAsync<PackageBuildException>(() => _lab.BuildAsync(Lab.Request(input)));
    }

    [Fact]
    public async Task Manifests_match_the_published_schema()
    {
        var built = JsonNode.Parse(Lab.Unzip(await _lab.BuildAsync())[0].Content);
        var sample = JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, "fixtures/offline/manifest.sample.json")));
        Assert.True(MatchesSchema(built));
        Assert.True(MatchesSchema(sample));

        sample!["unexpected"] = 1;
        Assert.False(MatchesSchema(sample));
    }

    [Theory]
    [InlineData("files/a.json", true)]
    [InlineData("files/a b/c-1_2.json", true)]
    [InlineData("a.json", false)]
    [InlineData("files/../a", false)]
    [InlineData("files//a", false)]
    [InlineData("files/a.", false)]
    [InlineData("files/.a", false)]
    [InlineData("files/a\\b", false)]
    [InlineData("files/c:a", false)]
    [InlineData("/files/a", false)]
    public async Task Schema_and_verifier_agree_on_names(string path, bool valid)
    {
        var entry = new RawEntry(path, [1]);
        Assert.Equal(valid, MatchesSchema(Lab.Manifest(entry)));
        Assert.Equal(valid, (await _lab.VerifyAsync(_lab.Pack(entry))).Accepted);
    }

    private static bool MatchesSchema(JsonNode? manifest) => Schema.Evaluate(JsonSerializer.SerializeToElement(manifest)).IsValid;

    private sealed class ForwardOnly(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    }
}
