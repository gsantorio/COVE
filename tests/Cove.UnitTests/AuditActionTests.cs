using System.Text.RegularExpressions;

namespace Cove.UnitTests;

public sealed partial class AuditActionTests
{
    [GeneratedRegex(@"""((?:setup|session|account|twoStep|role|signInPolicy|provider|site|serverCertificate|trustedAuthority)\.[a-z_]+)""")]
    private static partial Regex Written();
    [GeneratedRegex(@"AccountAuditAction:.*?enum: \[([^\]]+)\]", RegexOptions.Singleline)]
    private static partial Regex Listed();

    [Fact]
    public void The_contract_lists_exactly_the_actions_about_accounts_that_the_code_writes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Cove.sln"))) root = root.Parent;
        var code = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "obj" or "bin" or "node_modules"));
        var written = code.SelectMany(f => Written().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).Distinct().Order(StringComparer.Ordinal);
        var listed = Listed().Match(File.ReadAllText(Path.Combine(root.FullName, "contracts", "openapi", "cove-v1.yaml"))).Groups[1].Value.Split(',', StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal);
        Assert.Equal(listed, written);
    }
}
