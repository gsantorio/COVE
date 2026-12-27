using Cove.Api.Auth;
using Cove.Api.CodeReviews;
using Cove.Connectors.CodeScan;

namespace Cove.IntegrationTests;

/// <summary>What the cryptography lists rest on and needs no database.</summary>
public sealed class CbomRulesTests
{
    /// <summary>The list of a system shows its certificates, and asks for detail.read only. docs/threat-model.md says that this opens nothing new.</summary>
    [Fact]
    public void Whoever_reads_single_records_may_read_certificates()
    {
        IReadOnlyList<string> Holding(string permission) => Permissions.All.Single(p => p.Code == permission).Roles;
        Assert.NotEmpty(Holding(Permissions.ReadDetail));
        Assert.Empty(Holding(Permissions.ReadDetail).Except(Holding(Permissions.ReadCertificates)));
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+1+1")]
    [InlineData("-1+1")]
    [InlineData("@SUM(1)")]
    public void A_name_from_the_code_never_starts_a_formula_in_the_table(string name)
    {
        var csv = CodeReviewCsv.Write(new(Guid.NewGuid(), "Example", DateTimeOffset.UnixEpoch, null, null, "r", "g", "l", null, [new("a.java", 1, "java.digest", CodeFunction.Hash, name, null, "hash", "weak", null, null, null)], []), null);
        var cells = csv.Split('\n').Single(l => l.Contains("a.java", StringComparison.Ordinal)).Split(',').Select(c => c.Trim('"')).ToList();
        Assert.Contains("'" + name, cells); // algorithm
        Assert.Contains($"'{name} is weak today.", cells); // problem
        Assert.DoesNotContain(cells, c => c.StartsWith(name, StringComparison.Ordinal));
    }
}
