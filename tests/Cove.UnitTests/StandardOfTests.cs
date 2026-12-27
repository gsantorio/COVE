using Cove.Data.Queries;

namespace Cove.UnitTests;

public class StandardOfTests
{
    [Theory]
    [InlineData("nist", "X25519MLKEM768")]
    [InlineData("nist", "sntrup761x25519-sha512@openssh.com", "mlkem768x25519-sha256")]
    [InlineData("other", "sntrup761x25519-sha512@openssh.com")]
    [InlineData("other", "X25519Kyber768Draft00", "sntrup761x25519-sha512")]
    [InlineData("obsolete", "X25519Kyber768Draft00")]
    [InlineData(null, "X25519", "curve25519-sha256")]
    [InlineData(null)]
    public void The_best_offered_method_decides(string? expected, params string[] groups) => Assert.Equal(expected, ScopeQueries.StandardOf(groups));
}
