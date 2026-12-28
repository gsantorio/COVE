using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// Certificate alerts: a rule names how many days before expiry it should speak up, and optionally which
/// certificates it is about. What is firing is computed on read from the certificates COVE holds.
/// </summary>
public static class CertificateAlertEndpoints
{
    public sealed record AlertCreate(string? Name, int? DaysBefore, string? SubjectContains);
    public sealed record FiringDto(Guid CertificateId, string? Subject, DateTimeOffset? NotAfter, int DaysToExpiry, IReadOnlyList<string> Addresses, DateOnly? StopsBeingTrustedOn, int? DaysToDistrust);
    public sealed record AlertDto(Guid Id, string Name, int DaysBefore, string? SubjectContains, string CreatedBy, DateTimeOffset CreatedAt, IReadOnlyList<FiringDto> Firing);

    private static AlertDto Dto(CertificateAlert alert, IReadOnlyList<CertificateDto> certificates) =>
        new(alert.Id, alert.Name, alert.DaysBefore, alert.SubjectContains, alert.CreatedBy, alert.CreatedAt,
            [.. certificates.Where(c => AlertQueries.Matches(alert, c)).OrderBy(c => AlertQueries.LosesTrust(alert, c) ? c.ChainDistrust!.Days : c.DaysToExpiry).Select(c => new FiringDto(c.Id, c.SubjectCommonName ?? c.SubjectAlternativeNames.FirstOrDefault(), c.NotAfter, c.DaysToExpiry ?? 0,
                AlertQueries.Addresses(c), AlertQueries.LosesTrust(alert, c) ? c.ChainDistrust!.Date : null, AlertQueries.LosesTrust(alert, c) ? c.ChainDistrust!.Days : null))]);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/certificate-alerts", async (AlertQueries q, Cove.Domain.Configuration.CoveOptions options, CancellationToken ct) =>
        {
            var (alerts, certificates) = await q.CertificateAlertsAsync(ct);
            // Whether what fires also leaves COVE. Only yes or no: the address itself is the operator's business.
            return Results.Ok(new { items = alerts.Select(a => Dto(a, certificates)), sentOut = !string.IsNullOrWhiteSpace(options.Notifications.WebhookUrl) });
        }).Require(Permissions.ReadCertificates);

        api.MapPost("/certificate-alerts", async (AlertCreate body, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var name = body.Name?.Trim() ?? "";
            var text = body.SubjectContains?.Trim();
            if (name.Length is 0 or > 200) return Problems.Invalid(http, "invalid_name", "Give the alert a name (200 characters at most).");
            if (body.DaysBefore is not (>= 0 and <= 3650)) return Problems.Invalid(http, "invalid_days", "Give the number of days before expiry, from 0 to 3650.");
            if (text is { Length: > 200 }) return Problems.Invalid(http, "invalid_subject", "The subject text is 200 characters at most.");
            var now = clock.GetUtcNow();
            var alert = new CertificateAlert { Name = name, DaysBefore = body.DaysBefore.Value, SubjectContains = text is { Length: > 0 } ? text : null, CreatedBy = http.Access().Subject, CreatedAt = now };
            db.CertificateAlerts.Add(alert);
            db.AuditEvents.Add(Audit.Event(site, now, "certificate_alert.created", "certificateAlert", alert.Id.ToString(), http.TraceIdentifier, new { alert.Name, alert.DaysBefore, alert.SubjectContains }));
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/certificate-alerts/{alert.Id}", Dto(alert, []));
        }).Require(Permissions.WritePolicy);

        api.MapDelete("/certificate-alerts/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var alert = await db.CertificateAlerts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (alert is null) return Problems.NotFound(http);
            db.CertificateAlerts.Remove(alert);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "certificate_alert.deleted", "certificateAlert", alert.Id.ToString(), http.TraceIdentifier, new { alert.Name }));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Require(Permissions.WritePolicy);
    }
}
