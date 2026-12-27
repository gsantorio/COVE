using System.Net.Http.Json;
using Cove.Data;
using Cove.Data.Queries;
using Cove.Domain.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// Sends what is firing to one address the operator set for the whole deployment: certificate alerts, sources that
/// stopped working and divers that went silent. Off until that address is set. The address comes from the
/// deployment's own settings and never from a browser or an import, so nobody using COVE can point it elsewhere.
/// The handler must not follow redirects. Each thing is sent once (a broken source once a day) and every send is written to the audit trail.
/// </summary>
public sealed class Notifier(IServiceScopeFactory scopes, CoveOptions options, TimeProvider clock, ILogger<Notifier> log, HttpMessageHandler handler) : BackgroundService
{
    private readonly HttpClient _http = new(handler) { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>The address to send to, or null with the reason nothing is sent.</summary>
    public static Uri? Target(CoveOptions options, out string? refusal)
    {
        refusal = null;
        var text = options.Notifications.WebhookUrl;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            refusal = "The notification address is not an http or https address. Nothing is sent.";
            return null;
        }
        // Names of servers and certificates go out in these messages, so outside a demo or development they go encrypted.
        if (uri.Scheme == Uri.UriSchemeHttp && options.Environment is not ("Demo" or "Development"))
        {
            refusal = "The notification address must use https in this environment. Nothing is sent.";
            return null;
        }
        return uri;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var target = Target(options, out var refusal);
        if (refusal is not null) log.LogWarning("{Refusal}", refusal);
        if (target is null) return;
        var wait = TimeSpan.FromMinutes(Math.Clamp(options.Notifications.PollMinutes, 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await TickAsync(target, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Notification pass failed: {Error}", ex.GetType().Name); }
            try { await Task.Delay(wait, clock, stoppingToken); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>One pass over every site. Returns how many things were sent.</summary>
    public async Task<int> TickAsync(Uri target, CancellationToken ct)
    {
        List<(Guid Id, string Code, string Name)> sites;
        await using (var scope = scopes.CreateAsyncScope())
            sites = [.. (await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().Select(s => new { s.Id, s.Code, s.Name }).ToListAsync(ct)).Select(s => (s.Id, s.Code, s.Name))];
        var token = options.Notifications.WebhookTokenFile is { Length: > 0 } file && File.Exists(file) ? (await File.ReadAllTextAsync(file, ct)).Trim() : null;
        var sent = 0;
        await SitePass.RunAsync(sites.Select(s => s.Id), log, ct, async id =>
        {
            var s = sites.Find(s => s.Id == id);
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(s.Id, "worker:notifier", "system");
            var alerts = scope.ServiceProvider.GetRequiredService<AlertQueries>();
            var pending = await alerts.PendingAsync(ct);
            if (pending.Count == 0) return;
            // At most 50 in one message; the rest follow on the next pass.
            var batch = pending.Take(50).ToList();
            using var request = new HttpRequestMessage(HttpMethod.Post, target)
            {
                Content = JsonContent.Create(new
                {
                    source = "COVE",
                    site = s.Code,
                    siteName = s.Name,
                    sentAt = clock.GetUtcNow(),
                    // "text" is the field chat tools read from a plain incoming webhook.
                    text = $"COVE, {s.Name}: {batch.Count} {(batch.Count == 1 ? "thing needs" : "things need")} attention\n" + string.Join("\n", batch.Select(n => $"- {n.Title}. {n.Text}")),
                    items = batch.Select(n => new { kind = n.Kind, title = n.Title, text = n.Text }),
                }),
            };
            if (token is { Length: > 0 }) request.Headers.Authorization = new("Bearer", token);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                // Not marked as sent, so the next pass tries again.
                log.LogWarning("The notification address answered {Status} for site {Site}.", (int)response.StatusCode, s.Code);
                return;
            }
            await alerts.MarkSentAsync(batch, ct);
            sent += batch.Count;
        });
        return sent;
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }
}
