using Cove.Data;
using Cove.Data.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Hosting;

/// <summary>
/// <c>tls-reset</c>: the way back when a certificate assigned in the console keeps people out. COVE answers with the certificate from the installer's file again,
/// on every replica within seconds. Nothing is removed: the console can go back to the assigned one.
/// </summary>
public static class TlsResetCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        if (args.Length > 1)
        {
            await Console.Error.WriteLineAsync("tls-reset: refused. This command takes no options.");
            return 64; // EX_USAGE
        }
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SiteContext>();
        context.Set(null, "command:tls-reset", "system");
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var state = await db.InstanceState.SingleAsync(ct);
        if (state.ServerCertificateId is not { } assigned)
        {
            await Console.Error.WriteLineAsync("tls-reset: no certificate is assigned in the console, so COVE answers with the one from the installer's file already.");
            return RootCommands.NotNow;
        }
        var fingerprint = await db.ServerCertificates.Where(c => c.Id == assigned).Select(c => c.Fingerprint).SingleAsync(ct);
        (state.ServerCertificateId, state.PreviousServerCertificateId, state.CertificatesVersion) = (null, assigned, Guid.NewGuid());
        db.AuditEvents.Add(Audit.Event(context, scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow(), "serverCertificate.reset", "serverCertificate", assigned.ToString(), null, new { source = "installer", fingerprint }));
        await db.SaveChangesAsync(ct);
        Console.WriteLine("tls-reset: COVE answers with the certificate from the installer's file again, within a few seconds. The other one is still stored in the console.");
        return 0;
    }
}
