using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>One thing worth telling someone outside COVE about. <see cref="Key"/> is what makes it sent once.</summary>
public sealed record Notice(string Key, string Kind, string Title, string Text);

/// <summary>
/// What is firing for the bound site: certificate alerts, sources that stopped working and divers that went silent.
/// The console reads it to show alerts; the worker reads it to send each one out once.
/// </summary>
public sealed class AlertQueries(CoveDbContext db, InventoryQueries inventory, ISiteContext site, TimeProvider clock)
{
    public const string Sent = "notification.sent";

    public static bool Matches(CertificateAlert alert, CertificateDto c) => Expires(alert, c) || LosesTrust(alert, c);

    /// <summary>Its own end is near enough.</summary>
    private static bool Expires(CertificateAlert alert, CertificateDto c) => c.DaysToExpiry is { } days && days <= alert.DaysBefore && IsAbout(alert, c);

    /// <summary>The day is near enough on which programs stop trusting an authority above it, and it would live longer than that.</summary>
    public static bool LosesTrust(CertificateAlert alert, CertificateDto c) => c.ChainDistrust is { StopsEarly: true, Days: { } days } && days <= alert.DaysBefore && IsAbout(alert, c);

    private static bool IsAbout(CertificateAlert alert, CertificateDto c) =>
        (alert.SubjectContains is not { Length: > 0 } text ||
         (c.SubjectCommonName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false) ||
         c.SubjectAlternativeNames.Any(n => n.Contains(text, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<(string Hostname, int Port)> Places(IEnumerable<CertificateUseDto> uses) =>
        uses.Where(u => u.Hostname is not null && u.Port is not null).Select(u => (u.Hostname!, u.Port!.Value)).Distinct();

    public static IReadOnlyList<string> Addresses(CertificateDto c) => Addresses(c.Uses);
    private static IReadOnlyList<string> Addresses(IEnumerable<CertificateUseDto> uses) => [.. Places(uses).Select(p => $"{p.Hostname}:{p.Port}").Order()];

    /// <summary>
    /// Every alert of the site, and the certificates any of them could be about. A replaced certificate is left out:
    /// a renewed certificate's predecessor would otherwise fire for ever.
    /// </summary>
    public async Task<(List<CertificateAlert> Alerts, IReadOnlyList<CertificateDto> Certificates)> CertificateAlertsAsync(CancellationToken ct)
    {
        var alerts = await db.CertificateAlerts.AsNoTracking().OrderBy(a => a.DaysBefore).ThenBy(a => a.Name).ToListAsync(ct);
        IReadOnlyList<CertificateDto> certificates = alerts.Count == 0 ? [] : await inventory.ExpiringAsync(alerts.Max(a => a.DaysBefore), ct);
        return (alerts, certificates);
    }

    /// <summary>What is firing now and has not been sent out yet.</summary>
    public async Task<List<Notice>> PendingAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var day = now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var notices = new List<Notice>();

        var (alerts, certificates) = await CertificateAlertsAsync(ct);
        foreach (var alert in alerts)
            foreach (var c in certificates.Where(c => Matches(alert, c)))
            {
                var name = c.SubjectCommonName ?? c.SubjectAlternativeNames.FirstOrDefault() ?? "an unnamed subject";
                var days = c.DaysToExpiry ?? 0;
                var when = days < 0 ? $"expired {-days} days ago" : days == 0 ? "expires today" : $"expires in {days} days";
                var seen = Addresses(c.Uses.Where(u => CertificateSightings.IsSeen(u.EvidenceState)));
                // An authority's export can state a binding that nothing has seen.
                var (word, at) = seen.Count > 0 ? ("Seen", seen) : ("Declared", Addresses(c));
                // Nobody may have looked since, and then nothing says that it was replaced.
                var last = c.Uses.Where(u => CertificateSightings.IsSeen(u.EvidenceState) && u is { Hostname: not null, Port: not null }).Max(u => u.ObservedAt);
                var where = at.Count == 0 ? "" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $" {word} at {string.Join(", ", at.Take(5))}{(last is { } seenOn ? $", last on {seenOn.UtcDateTime:MMMM d, yyyy}" : "")}.");
                if (Expires(alert, c)) notices.Add(new($"certificate/{alert.Id:N}/{c.Sha256}", "certificate", $"The certificate for {name} {when}", $"Alert \"{alert.Name}\" ({alert.DaysBefore} days before expiry).{where}"));
                // A key of its own: having said this must not silence the word that it expires, nor the other way round.
                if (LosesTrust(alert, c))
                    notices.Add(new($"certificate/{alert.Id:N}/{c.Sha256}/chain", "certificate",
                        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The certificate for {name} {(c.ChainDistrust!.Days < 0 ? "stopped being trusted on" : "stops being trusted on")} {c.ChainDistrust.Date:MMMM d, yyyy}, before it expires"),
                        $"Alert \"{alert.Name}\". {c.ChainDistrust.Basis} Get a new certificate from a chain without a P-256 authority; renewing from the same authority does not help.{where}"));
            }

        // A source or diver that stays broken is said again once a day, not once for ever and not every few minutes.
        foreach (var s in await inventory.ConnectorHealthAsync(null, ct))
        {
            var what = s.Status switch
            {
                "failing" => "its last run failed",
                "rejecting" => "every record of its last delivery was rejected",
                "stopped" => "it was stopped",
                "stale" => "it has delivered nothing within its freshness limit",
                _ => null,
            };
            if (what is not null) notices.Add(new($"source/{s.Code}/{s.Status}/{day}", "source", $"Connection {s.Name}: {what}", "The information from this connection is getting older."));
        }
        foreach (var d in await db.Divers.AsNoTracking().Where(d => d.Status == DiverStatus.Connected).ToListAsync(ct))
            if (DiverSchedule.Overdue(d.Kind, d.LastSeenAt ?? d.EnrolledAt, now))
                notices.Add(new($"diver/{d.Code}/silent/{day}", "diver", $"Diver {d.Name} has gone silent", $"No word since {d.LastSeenAt ?? d.EnrolledAt:yyyy-MM-dd HH:mm} UTC. Check that its host is on and can reach COVE."));

        if (notices.Count == 0) return notices;
        var keys = notices.Select(n => n.Key).ToList();
        // shortcut: the audit trail is the record of what was sent. A table of its own is due if a site holds many thousands of these.
        var sent = (await db.AuditEvents.AsNoTracking().Where(e => e.SiteId == site.SiteId && e.Action == Sent && e.ResourceId != null && keys.Contains(e.ResourceId)).Select(e => e.ResourceId!).ToListAsync(ct)).ToHashSet();
        return [.. notices.Where(n => !sent.Contains(n.Key))];
    }

    /// <summary>Records that these went out, so they are not sent again and an auditor can see that they were.</summary>
    public async Task MarkSentAsync(IReadOnlyList<Notice> notices, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var n in notices) db.AuditEvents.Add(Audit.Event(site, now, Sent, "notification", n.Key, null, new { kind = n.Kind, name = n.Title }));
        await db.SaveChangesAsync(ct);
    }
}
