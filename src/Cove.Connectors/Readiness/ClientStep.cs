namespace Cove.Connectors.Readiness;

/// <summary>What to do about a client that did not use the quantum-safe key exchange its server accepts, in one or two sentences.</summary>
public static class ClientStep
{
    // Release notes of OpenSSH 9.0, "New features": https://www.openssh.com/releasenotes.html, read 2026-12-27.
    private const string Ssh = "Update the SSH client. OpenSSH uses quantum-safe key exchange by default from version 9.0.";

    /// <param name="program">The program as it was seen. Null when nobody knows it, or when the reader may not.</param>
    /// <param name="product">The product the release belongs to, when one is on record.</param>
    /// <param name="othersDo">Another machine used quantum-safe key exchange with the same server from the same release.</param>
    public static string For(bool ssh, string? program, string? product, string? release, bool othersDo, DateOnly today)
    {
        if (othersDo && product is not null) return "Other machines with this version did use quantum-safe key exchange here. Compare their settings with these.";
        if (product is not null)
        {
            var takes = PqcCatalog.Current.Judge(ssh, [new SoftwareOnRecord(product, release, OnRecord.Installed, null)], true, false, today);
            if (takes is { Basis.Count: > 0, Step: { } step }) return step;
        }
        if (ssh) return Ssh;
        var name = product is not null ? $"{product} {release}".TrimEnd() : program;
        return name is null ? "Find out which program connects, then update it or the TLS library it uses."
            : $"Update {name}, or the TLS library it uses, to a version that offers quantum-safe key exchange.";
    }
}
