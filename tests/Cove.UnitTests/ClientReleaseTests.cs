using Cove.Data.Queries;

namespace Cove.UnitTests;

public class ClientReleaseTests
{
    [Theory]
    [InlineData("payroll-sync|1.2", "payroll-sync/1.2", null)]
    [InlineData("Payroll-Sync|1.2", @"c:\apps\payroll-sync.exe", null)]
    [InlineData("payroll-sync|unknown", "/opt/bin/payroll-sync", null)]
    [InlineData("OpenJDK|17.0.9", "java.exe", "OpenJDK|17.0.9")]
    [InlineData("OpenJDK|17.0.9", null, "OpenJDK|17.0.9")]
    [InlineData(null, "java.exe", null)]
    public void Only_a_release_that_names_the_program_is_hidden_with_it(string? release, string? program, string? shown) =>
        Assert.Equal(shown, ClientRelease.For(release, program));
}
