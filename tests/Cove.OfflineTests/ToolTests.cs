using Cove.Offline;
using Cove.OfflineTool;

namespace Cove.OfflineTests;

public sealed class ToolTests : IDisposable
{
    private readonly Lab _lab = new();
    public void Dispose() => _lab.Dispose();

    private string PathOf(string name) => Path.Combine(_lab.Root, name);

    private static async Task<(int Code, string Output)> Run(params string[] args)
    {
        using var output = new StringWriter();
        var code = await Cli.RunAsync(args, output, output);
        return (code, output.ToString());
    }

    private async Task<string> KeygenAsync()
    {
        var (code, output) = await Run("keygen", "--private-key", PathOf("west.key"), "--trust-entry", PathOf("trust.json"), "--site", "west", "--destination", "hq/west", "--key-id", "west-1");
        Assert.Equal(Cli.Ok, code);
        return output;
    }

    private async Task<string> BuildAsync()
    {
        File.WriteAllText(PathOf("snapshot.json"), "{}");
        var (code, output) = await Run("build", "--private-key", PathOf("west.key"), "--key-id", "west-1", "--site", "west", "--source", "cmdb-west", "--label", "West",
            "--destination", "hq/west", "--out", PathOf("p.zip"), "--file", PathOf("snapshot.json"), "--kind", "cmdb.snapshot", "--records", "3", "--as", "in/snapshot.json");
        Assert.True(code == Cli.Ok, output);
        return output;
    }

    private Task<(int Code, string Output)> VerifyAsync(string site = "west") => Run("verify", "--trust", PathOf("trust.json"), "--instance", "hq", "--site", site,
        "--replay", PathOf("replay"), "--staging", _lab.Staging, PathOf("p.zip"));

    [Fact]
    public async Task Keygen_build_inspect_verify_and_replay()
    {
        await KeygenAsync();
        await BuildAsync();

        var inspected = await Run("inspect", PathOf("p.zip"));
        Assert.Equal(Cli.Ok, inspected.Code);
        Assert.Contains("NOT VERIFIED", inspected.Output, StringComparison.Ordinal);

        var verified = await VerifyAsync();
        Assert.Equal(Cli.Ok, verified.Code);
        Assert.Single(Directory.GetFiles(_lab.Staging, "snapshot.json", SearchOption.AllDirectories));

        var again = await VerifyAsync();
        Assert.Equal(Cli.VerificationFailed, again.Code);
        Assert.Contains(FailureCodes.PackageReplayed, again.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Key_material_is_never_printed_and_is_private_on_disk()
    {
        var output = await KeygenAsync() + await BuildAsync() + (await VerifyAsync()).Output + (await Run("inspect", PathOf("p.zip"))).Output;
        var lines = File.ReadAllLines(PathOf("west.key"));
        Assert.All(lines, line => Assert.DoesNotContain(line, output, StringComparison.Ordinal));
        Assert.DoesNotContain(lines[1], File.ReadAllText(PathOf("trust.json")), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf("west.key")));
    }

    [Fact]
    public async Task Keygen_never_replaces_a_key()
    {
        await KeygenAsync();
        var before = File.ReadAllText(PathOf("west.key"));
        var (code, _) = await Run("keygen", "--private-key", PathOf("west.key"), "--trust-entry", PathOf("other.json"), "--site", "west", "--destination", "hq/west");
        Assert.Equal(Cli.OperationFailed, code);
        Assert.Equal(before, File.ReadAllText(PathOf("west.key")));
        Assert.False(File.Exists(PathOf("other.json")));
    }

    [Fact]
    public async Task Build_refuses_a_private_key_others_can_read()
    {
        if (OperatingSystem.IsWindows()) return;
        await KeygenAsync();
        File.SetUnixFileMode(PathOf("west.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        var (code, _) = await Run("build", "--private-key", PathOf("west.key"), "--key-id", "west-1", "--site", "west", "--source", "s", "--label", "l",
            "--destination", "hq/west", "--out", PathOf("p.zip"), "--file", PathOf("trust.json"), "--kind", "k", "--records", "1");
        Assert.Equal(Cli.OperationFailed, code);
        Assert.False(File.Exists(PathOf("p.zip")));
    }

    [Fact]
    public async Task A_refused_package_and_a_usage_error_have_different_exit_codes()
    {
        await KeygenAsync();
        await BuildAsync();
        Assert.Equal(Cli.VerificationFailed, (await VerifyAsync("east")).Code);
        _lab.AssertStagingEmpty();
        Assert.Equal(Cli.UsageError, (await Run()).Code);
        Assert.Equal(Cli.UsageError, (await Run("verify", PathOf("p.zip"))).Code);
        Assert.Equal(Cli.UsageError, (await Run("verify", "--bogus", "1")).Code);
        Assert.Equal(Cli.UsageError, (await Run("verify", "--trust", PathOf("trust.json"), "--instance", "hq", "--site", "west", "--staging", _lab.Staging, PathOf("p.zip"))).Code);
        Assert.Equal(Cli.OperationFailed, (await Run("verify", "--trust", PathOf("absent"), "--instance", "hq", "--site", "west", PathOf("p.zip"))).Code);
        Assert.Equal(Cli.OperationFailed, (await Run("inspect", PathOf("absent.zip"))).Code);
    }
}
