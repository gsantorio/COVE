using Cove.Connectors.CodeScan;
using Cove.Domain.Vocabulary;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>Addresses of repositories, and the commit in an archive's folder.</summary>
public sealed class RepositoryAddressTests
{
    [Theory]
    [InlineData("https://github.com/example/payroll", "https://github.com/example/payroll")]
    [InlineData(" https://GitHub.com/Example/payroll.git/ ", "https://github.com/Example/payroll")]
    [InlineData("https://gitlab.com/example/hr/payroll", "https://gitlab.com/example/hr/payroll")]
    [InlineData("https://git.example.test:8443/x/payroll/", "https://git.example.test:8443/x/payroll")]
    [InlineData("https://github.com/example/payroll.git.git", null)]
    [InlineData("https://github.com", null)]
    [InlineData("https://github.com/example", null)]
    [InlineData("https://github.com/example/payroll/blob/main/a.java", null)]
    [InlineData("https://gitlab.com/example/payroll/-/tree/main", null)]
    [InlineData("https://@github.com/example/payroll", null)]
    [InlineData("https://name@github.com/example/payroll", null)]
    [InlineData("https://github.com/example/payroll#readme", null)]
    [InlineData("https://github.com/example/payroll?", null)]
    [InlineData("http://github.com/example/payroll", null)]
    [InlineData("git@github.com:example/payroll.git", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_address_is_kept_in_one_form_or_refused_with_a_reason(string? text, string? kept)
    {
        Assert.Equal(kept is not null, RepositoryAddress.TryParse(text, out var url, out var problem));
        Assert.Equal(kept, url);
        Assert.Equal(kept is null, problem is not null);
    }

    [Fact]
    public void An_address_has_a_limit() => Assert.False(RepositoryAddress.TryParse("https://git.example.test/" + new string('a', 400), out _, out _));

    [Theory]
    [InlineData("example-payroll-0123456789abcdef0123456789abcdef01234567", "0123456789abcdef0123456789abcdef01234567")]
    [InlineData("example-payroll-01234ab", "01234ab")]
    [InlineData("payroll-main", null)]
    [InlineData("payroll-2026122", null)]
    [InlineData("payroll-defaced", null)]
    [InlineData(null, null)]
    public void The_commit_is_read_from_the_folder_of_an_archive(string? folder, string? commit) => Assert.Equal(commit, RepositoryAddress.CommitIn(folder));

    [Fact]
    public void A_scan_names_the_folder_it_left_out()
    {
        Assert.Equal("payroll-main", Scan(Zip(("payroll-main/a.java", ""), ("payroll-main/b.java", ""))).Wrapper);
        Assert.Null(Scan(Zip(("a.java", ""), ("b/b.java", ""))).Wrapper);
    }
}
