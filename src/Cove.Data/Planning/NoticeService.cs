using System.Collections.Concurrent;
using System.Globalization;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

public sealed record NoticeDelivery(string DedupeKey, string SiteId, string Recipient, string Kind, string Summary, DateOnly? DueDate);
public sealed record NoticeDto(Guid Id, string Kind, string Recipient, string SubjectKind, string SubjectKey, string Summary, DateOnly? DueDate, string Status, int Attempts, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? DeliveredAt);
public sealed record NoticeRunDto(int Raised, int AlreadyRaised, int Delivered, int Failed, int Undeliverable);

/// <summary>Where notices go. An implementation must treat a key it has already accepted as done: delivery may be retried.</summary>
public interface INoticeSink
{
    /// <summary>Returns false when this key was delivered before and nothing was sent again.</summary>
    Task<bool> SendAsync(NoticeDelivery delivery, CancellationToken ct);
}

/// <summary>
/// The only sink in this build: it records what would have been sent and sends nothing anywhere.
/// It exists to prove scoping and retry behavior end to end before a real channel is chosen.
/// </summary>
public sealed class MockNoticeSink : INoticeSink
{
    private readonly ConcurrentDictionary<string, NoticeDelivery> _delivered = new(StringComparer.Ordinal);
    private int _failNext;
    private int _calls;

    public IReadOnlyCollection<NoticeDelivery> Delivered => [.. _delivered.Values];
    public int Calls => _calls;
    /// <summary>Makes the next <paramref name="count"/> sends fail, as an unreachable channel would.</summary>
    public void FailNext(int count) => Interlocked.Exchange(ref _failNext, count);

    public Task<bool> SendAsync(NoticeDelivery delivery, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        if (Interlocked.Decrement(ref _failNext) >= 0) throw new IOException("The notice channel is not reachable.");
        Interlocked.Exchange(ref _failNext, 0);
        return Task.FromResult(_delivered.TryAdd(delivery.DedupeKey, delivery));
    }
}

/// <summary>
/// Raises notices about exposure, missing owner inputs and due dates, each addressed to the owner of the subject in this site,
/// and delivers them. Raising and delivering may both be repeated: a notice exists once per subject, recipient and period.
/// </summary>
public sealed class NoticeService(CoveDbContext db, ISiteContext site, TimeProvider clock, PlanningQueries queries, INoticeSink sink)
{
    public const string Unassigned = "unassigned";
    private const int MaxAttempts = 5;

    public async Task<List<NoticeDto>> ListAsync(string? recipient, CancellationToken ct)
    {
        var q = db.Notices.AsNoTracking().AsQueryable();
        if (recipient is not null) q = q.Where(n => n.Recipient == recipient);
        return [.. (await q.OrderByDescending(n => n.CreatedAt).ThenBy(n => n.DedupeKey).Take(2000).ToListAsync(ct))
            .Select(n => new NoticeDto(n.Id, n.Kind, n.Recipient, n.SubjectKind, n.SubjectKey, n.Summary, n.DueDate, n.Status, n.Attempts, n.LastError, n.CreatedAt, n.DeliveredAt))];
    }

    public async Task<(int Raised, int Existing)> RaiseAsync(DateOnly asOf, int dueWithinDays, CancellationToken ct)
    {
        var owners = (await db.OwnerAssignments.AsNoTracking().Where(o => o.Responsibility == "service" && o.EffectiveTo == null).ToListAsync(ct))
            .GroupBy(o => (o.SubjectKind, o.SubjectId)).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).Select(o => o.OwnerReference ?? o.OwnerName).First());
        string Owner(string kind, Guid? id) => id is { } i && owners.TryGetValue((kind, i), out var o) && !string.IsNullOrWhiteSpace(o) ? o : Unassigned;
        var month = asOf.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var wanted = new List<Notice>();
        void Want(string kind, string recipient, string subjectKind, string subjectKey, string bucket, string summary, DateOnly? due) => wanted.Add(new Notice
        {
            Kind = kind,
            Recipient = recipient,
            SubjectKind = subjectKind,
            SubjectKey = subjectKey,
            Summary = summary.Length > 1000 ? summary[..1000] : summary,
            DueDate = due,
            Status = "pending",
            DedupeKey = Clip($"{kind}|{subjectKind}:{subjectKey}|{recipient}|{bucket}"),
            CreatedAt = clock.GetUtcNow(),
        });

        foreach (var e in (await queries.ExposureAsync(asOf, null, ct)).Items)
        {
            var recipient = e.ServiceId is not null ? Owner("service", e.ServiceId) : Owner("system", e.SystemId);
            var subject = $"{e.SubjectName}/{e.DataSet ?? "data"}";
            if (e.MissingInputs.Count > 0) Want("missingData", recipient, e.SubjectKind, subject, month, $"{e.SubjectName}: the exposure of {e.DataSet ?? "this data"} cannot be assessed. Missing: {string.Join(", ", e.MissingInputs)}.", null);
            else if (e.LongLivedExposure == true) Want("exposure", recipient, e.SubjectKind, subject, month, $"{e.SubjectName}: {e.DataSet ?? "data"} must stay protected until {e.ProtectUntil:yyyy-MM-dd}, {e.MarginDays} days after the earliest replacement date ({e.EarliestReplacement:yyyy-MM-dd}).", null);
        }
        foreach (var m in (await queries.ScheduleAsync(ct)).Milestones.Where(m => m.Status is "planned" or "inProgress" && m.TargetDate <= asOf.AddDays(dueWithinDays)))
            Want("dueDate", string.IsNullOrWhiteSpace(m.OwnerName) ? Unassigned : m.OwnerName, "milestone", m.Key, m.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                m.TargetDate < asOf ? $"Milestone {m.Key} was due on {m.TargetDate:yyyy-MM-dd}; earliest date now {m.EarliestDate:yyyy-MM-dd}." : $"Milestone {m.Key} is due on {m.TargetDate:yyyy-MM-dd}; earliest date now {m.EarliestDate:yyyy-MM-dd}.", m.TargetDate);

        // The database takes two keys for one when only their letter case differs, and so does this.
        var keys = wanted.Select(n => n.DedupeKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var existing = (await db.Notices.AsNoTracking().Where(n => keys.Contains(n.DedupeKey)).Select(n => n.DedupeKey).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = wanted.Where(n => !existing.Contains(n.DedupeKey)).DistinctBy(n => n.DedupeKey, StringComparer.OrdinalIgnoreCase).ToList();
        db.Notices.AddRange(fresh);
        if (fresh.Count > 0) db.AuditEvents.Add(Pipeline.Audit.Event(site, clock.GetUtcNow(), "notices.raised", "notice", month, null, new { count = fresh.Count }));
        await db.SaveChangesAsync(ct);
        return (fresh.Count, keys.Count - fresh.Count);

        static string Clip(string key) => key.Length <= 200 ? key : key[..167] + "#" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..32];
    }

    /// <summary>
    /// Sends what is pending and retries what failed. The sink is given the dedupe key, so a send that succeeded but was not
    /// recorded here (a crash in between) is not sent twice on the retry.
    /// </summary>
    public async Task<(int Delivered, int Failed, int Undeliverable)> DeliverAsync(CancellationToken ct)
    {
        int delivered = 0, failed = 0, undeliverable = 0;
        var siteId = site.SiteId?.ToString("N") ?? "";
        foreach (var n in await db.Notices.Where(n => (n.Status == "pending" || n.Status == "failed") && n.Attempts < MaxAttempts).OrderBy(n => n.CreatedAt).ThenBy(n => n.DedupeKey).Take(500).ToListAsync(ct))
        {
            if (n.Recipient == Unassigned)
            {
                // Nobody to tell is itself a finding for the plan; it is not retried as if a channel were down.
                n.Status = "undeliverable"; n.LastError = "No owner is recorded for this subject."; undeliverable++;
                continue;
            }
            n.Attempts++;
            try
            {
                await sink.SendAsync(new NoticeDelivery(n.DedupeKey, siteId, n.Recipient, n.Kind, n.Summary, n.DueDate), ct);
                n.Status = "delivered"; n.DeliveredAt = clock.GetUtcNow(); n.LastError = null; delivered++;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or HttpRequestException)
            {
                n.Status = "failed"; n.LastError = ex.GetType().Name; failed++;
            }
        }
        await db.SaveChangesAsync(ct);
        return (delivered, failed, undeliverable);
    }
}
