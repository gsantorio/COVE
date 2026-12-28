using Cove.Connectors.Readiness;

namespace Cove.ConnectorTests.Readiness;

public class ClientStepTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    [Theory]
    [InlineData(false, "java.exe", "OpenJDK", "17.0.9", false, "Upgrade to Java (JDK or JRE) 25.0.5 or 27 or later.")]
    [InlineData(false, "java.exe", "OpenJDK", "17.0.9", true, "Other machines with this version did use quantum-safe key exchange here. Compare their settings with these.")]
    [InlineData(false, "aws-cli/2.40.1", "aws-cli", "2.40.1", false, "Update aws-cli 2.40.1, or the TLS library it uses, to a version that offers quantum-safe key exchange.")]
    [InlineData(false, "labtool.exe", null, null, false, "Update labtool.exe, or the TLS library it uses, to a version that offers quantum-safe key exchange.")]
    [InlineData(false, "labtool.exe", null, null, true, "Update labtool.exe, or the TLS library it uses, to a version that offers quantum-safe key exchange.")]
    [InlineData(false, null, null, null, false, "Find out which program connects, then update it or the TLS library it uses.")]
    [InlineData(true, null, null, null, false, "Update the SSH client. OpenSSH uses quantum-safe key exchange by default from version 9.0.")]
    public void The_step_fits_what_is_known(bool ssh, string? program, string? product, string? release, bool others, string step) =>
        Assert.Equal(step, ClientStep.For(ssh, program, product, release, others, Today));
}
