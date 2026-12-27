using System.Diagnostics;
using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>Whether tools/sample-data.sh takes a COVE to have the newest sample review already.</summary>
public sealed class SampleDataTests
{
    private const string Zip = "fixtures/code/example-payroll.zip";
    private static readonly string Commit = RepositoryAddress.CommitIn(Scan(File.ReadAllBytes(Path.Combine(Repo.Root, Zip))).Wrapper)!;

    public static TheoryData<string, bool> Lists => new()
    {
        { """{"items":[]}""", false },
        // From before the sample had a repository, and after a second upload that failed.
        { """{"items":[{"name":"Example payroll (synthetic)","repository":null}]}""", false },
        { """{"items":[{"name":"Example payroll (synthetic)","repository":{"ref":"01d001d001d0"}}]}""", false },
        { """{"items":[{"name":"Another","repository":{"ref":"COMMIT"}}]}""", false },
        { """{"items":[{"name":"Another","repository":null},{"name":"Example payroll (synthetic)","repository":{"ref":"COMMIT"}}]}""", true },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task The_sample_is_there_only_when_the_newest_review_holds_its_commit(string list, bool there)
    {
        // The condition as the script has it, with the list COVE would answer.
        var script = await File.ReadAllLinesAsync(Path.Combine(Repo.Root, "tools/sample-data.sh"));
        var line = Assert.Single(script, l => l.StartsWith("if ", StringComparison.Ordinal) && l.Contains("/api/v1/code-scans", StringComparison.Ordinal));
        var start = new ProcessStartInfo("bash") { WorkingDirectory = Repo.Root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-c", $"set -euo pipefail\nsource tools/lib/api.sh\npayroll_system=example\ncove_get() {{ printf '%s' \"$LIST\"; }}\n{line}\necho upload; else echo skip; fi" }) start.ArgumentList.Add(argument);
        start.Environment["LIST"] = list.Replace("COMMIT", Commit, StringComparison.Ordinal);
        using var run = Process.Start(start)!;
        var (output, errors) = (run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
        await run.WaitForExitAsync();
        Assert.Equal((0, there ? "skip\n" : "upload\n", ""), (run.ExitCode, await output, await errors));
    }
}
