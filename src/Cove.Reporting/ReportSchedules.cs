using System.Globalization;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Reporting;

/// <summary>When a schedule runs: every so many minutes, or at one UTC time each day, or at one UTC time on one weekday.</summary>
public sealed record ReportCadence(int? EveryMinutes, string? DailyAt, DayOfWeek? OnDay)
{
    public const int MinMinutes = 15, MaxMinutes = 44640;
    private const int Day = 24 * 60;

    /// <summary>The fixed interval between runs. UTC has no daylight saving, so a day is always 1440 minutes.</summary>
    public int IntervalMinutes => EveryMinutes ?? (OnDay is null ? Day : 7 * Day);

    public static ReportCadence Create(int? everyMinutes, string? dailyAt, string? weekday)
    {
        static ReportException Invalid(string message) => ReportException.Invalid("invalid_schedule", message);
        if (everyMinutes is null == dailyAt is null) throw Invalid("State either everyMinutes or dailyAt.");
        if (everyMinutes is { } minutes)
        {
            if (weekday is not null) throw Invalid("weekday goes with dailyAt.");
            return minutes is < MinMinutes or > MaxMinutes ? throw Invalid("The interval is between 15 minutes and 31 days.") : new ReportCadence(minutes, null, null);
        }
        if (!TimeOnly.TryParseExact(dailyAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw Invalid("dailyAt is a UTC time written HH:mm.");
        if (weekday is null) return new ReportCadence(null, dailyAt, null);
        // By name only: Enum.TryParse would also take a number.
        var day = Enum.GetValues<DayOfWeek>().Where(d => string.Equals(d.ToString(), weekday, StringComparison.OrdinalIgnoreCase)).Select(d => (DayOfWeek?)d).FirstOrDefault();
        return new ReportCadence(null, dailyAt, day ?? throw Invalid("weekday is the English name of a day."));
    }

    /// <summary>The first run after <paramref name="now"/>.</summary>
    public DateTimeOffset First(DateTimeOffset now)
    {
        if (EveryMinutes is { } minutes) return now.AddMinutes(minutes);
        var utc = now.ToUniversalTime();
        var next = new DateTimeOffset(DateOnly.FromDateTime(utc.DateTime).ToDateTime(TimeOnly.ParseExact(DailyAt!, "HH:mm", CultureInfo.InvariantCulture)), TimeSpan.Zero);
        while (next <= utc || (OnDay is { } day && next.DayOfWeek != day)) next = next.AddDays(1);
        return next;
    }

    /// <summary>The next run after a due one, on the same grid. Runs missed while no worker was up are made up for once, not one by one.</summary>
    public static DateTimeOffset Next(DateTimeOffset due, int intervalMinutes, DateTimeOffset now)
    {
        var interval = TimeSpan.FromMinutes(intervalMinutes);
        return now < due ? due : due + (interval * (((now - due).Ticks / interval.Ticks) + 1));
    }
}

/// <summary>
/// What a schedule needs beyond the columns of <see cref="ReportDefinition"/>. SEAM: stored as JSON in
/// <see cref="ReportDefinition.FiltersJson"/>, which only this class reads and writes. If columns are added for these
/// values, <see cref="Read"/> and <see cref="Write"/> are the only places to change.
/// </summary>
/// <param name="WindowMinutes">Length of the observation window, which ends when the run starts.</param>
/// <param name="OwnerKind">user or machine.</param>
/// <param name="StoppedReason">Why COVE stopped the schedule itself. Null while it runs and after an ordinary pause.</param>
public sealed record ReportScheduleSettings(SortedDictionary<string, string> Filters, int WindowMinutes, ReportCadence Cadence, string OwnerKind, ReportGrant Grant, string? StoppedReason)
{
    public static ReportScheduleSettings Read(ReportDefinition d) => JsonSerializer.Deserialize<ReportScheduleSettings>(d.FiltersJson ?? throw new InvalidOperationException("The schedule has no settings."), Canonical.Json)!;
    public string Write() => JsonSerializer.Serialize(this, Canonical.Json);
}

public sealed record ReportScheduleRequest(string Name, string Kind, string Format, IReadOnlyDictionary<string, string?>? Filters, int? WindowMinutes, ReportCadence Cadence);

/// <param name="NextRunAt">Null while the schedule is paused.</param>
public sealed record ReportScheduleDto(Guid Id, string Name, string Kind, string Format, IReadOnlyDictionary<string, string> Filters, int WindowMinutes, int? EveryMinutes, string? DailyAt, string? Weekday,
    string Owner, bool Paused, string? StoppedReason, DateTimeOffset? NextRunAt, DateTimeOffset CreatedAt, ReportScheduleRunDto? LastReport);
public sealed record ReportScheduleRunDto(string Id, string Status, string? FailureCode, DateTimeOffset RequestedAt);

/// <summary>Whether the role bindings behind a grant still allow a report. Used before a schedule queues work and again before generation.</summary>
public static class ReportAuthorization
{
    public const string SiteMembershipLost = "site_membership_lost";
    public const string ExportEntitlementLost = "export_entitlement_lost";
    public const string RoleLost = "role_lost";

    /// <summary>Null when the grant holds, otherwise what was lost.</summary>
    public static string? Problem(IReadOnlyCollection<RoleBinding> bindings, IReadOnlyList<string> roles) =>
        bindings.Count == 0 ? SiteMembershipLost
        : !bindings.Any(b => b.ExportEntitlement) ? ExportEntitlementLost
        : roles.Except(bindings.Select(b => b.Role), StringComparer.Ordinal).Any() ? RoleLost : null;

    /// <summary>Of these bindings, the ones that this person still has: none when the account is disabled, and no role of a group that they were not in at their last sign-in.</summary>
    public static async Task<List<RoleBinding>> StillHeldAsync(CoveDbContext db, string subject, List<RoleBinding> bindings, CancellationToken ct)
    {
        if (await db.AccountNames.AnyAsync(a => a.Disabled && a.Subject == subject, ct)) return [];
        var groups = bindings.Where(b => b.SubjectKind == "group").Select(b => b.Id).ToList();
        if (groups.Count == 0) return bindings;
        var lost = await db.GroupRolesLostAsync(subject, groups, ct);
        return [.. bindings.Where(b => !lost.Contains(b.Id))];
    }
}

/// <summary>Stores report schedules and turns due ones into ordinary report jobs that belong to the schedule's owner.</summary>
public sealed class ReportSchedules(CoveDbContext db, ISiteContext site, TimeProvider clock)
{
    private const int MaxWindowMinutes = 366 * 24 * 60;
    private Guid SiteId => site.SiteId ?? throw new InvalidOperationException("No site in scope.");

    // ---------- API ----------

    public async Task<ReportDefinition> CreateAsync(ReportScheduleRequest request, ReportGrant grant, string? correlationId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200) throw ReportException.Invalid("invalid_name", "Give the schedule a name (200 characters at most).");
        var info = ReportCatalog.Find(request.Kind) ?? throw ReportException.Invalid("unsupported_kind", "The report kind is not known.");
        if (info.Kind == ReportKinds.BaselineComparison) throw ReportException.Invalid("not_schedulable", "A baseline comparison is about two fixed snapshots, so repeating it gives the same report.");
        if (!info.Formats.Contains(request.Format, StringComparer.Ordinal)) throw ReportException.Invalid("unsupported_format", "This kind is available as: " + string.Join(", ", info.Formats) + ".");
        var window = request.WindowMinutes ?? Math.Max(24 * 60, request.Cadence.IntervalMinutes);
        if (window is < 1 or > MaxWindowMinutes) throw ReportException.Invalid("invalid_window", "windowMinutes is between 1 and 527040 (366 days).");
        var now = clock.GetUtcNow();
        var schedule = new ReportDefinition
        {
            SiteId = SiteId,
            Name = request.Name.Trim(),
            Kind = info.Kind,
            Format = request.Format,
            Audience = info.Audience,
            FiltersJson = new ReportScheduleSettings(ReportCatalog.NormalizeFilters(info.Kind, request.Filters), window, request.Cadence, site.ActorKind, grant, null).Write(),
            ScheduleMinutes = request.Cadence.IntervalMinutes,
            NextRunAt = request.Cadence.First(now),
            Enabled = true,
            CreatedBy = site.Actor,
            CreatedAt = now,
        };
        db.ReportDefinitions.Add(schedule);
        AuditChange("report.schedule_created", schedule, correlationId, new { schedule.Kind, schedule.Format, schedule.ScheduleMinutes });
        await db.SaveChangesAsync(ct);
        return schedule;
    }

    public Task<ReportDefinition?> FindAsync(Guid id, CancellationToken ct) => Scheduled.FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<IReadOnlyList<ReportScheduleDto>> ListAsync(IReadOnlyCollection<string> kinds, CancellationToken ct) =>
        await DescribeAsync(await Scheduled.AsNoTracking().Where(d => kinds.Contains(d.Kind)).OrderBy(d => d.Name).ThenBy(d => d.Id).Take(500).ToListAsync(ct), ct);

    public async Task<IReadOnlyList<ReportScheduleDto>> DescribeAsync(IReadOnlyList<ReportDefinition> schedules, CancellationToken ct)
    {
        var ids = schedules.Select(d => (Guid?)d.Id).ToList();
        var latest = await db.ReportJobs.AsNoTracking().Where(j => ids.Contains(j.DefinitionId) && !db.ReportJobs.Any(k => k.DefinitionId == j.DefinitionId && k.Number > j.Number)).ToDictionaryAsync(j => j.DefinitionId!.Value, ct);
        return [.. schedules.Select(d =>
        {
            var s = ReportScheduleSettings.Read(d);
            return new ReportScheduleDto(d.Id, d.Name, d.Kind, d.Format, s.Filters, s.WindowMinutes, s.Cadence.EveryMinutes, s.Cadence.DailyAt, s.Cadence.OnDay?.ToString(), d.CreatedBy, !d.Enabled, s.StoppedReason,
                d.Enabled ? d.NextRunAt : null, d.CreatedAt, latest.TryGetValue(d.Id, out var j) ? new ReportScheduleRunDto(j.PublicId, j.Status, j.FailureCode, j.CreatedAt) : null);
        })];
    }

    public async Task PauseAsync(ReportDefinition schedule, string? correlationId, CancellationToken ct)
    {
        if (!schedule.Enabled) return;
        schedule.Enabled = false;
        AuditChange("report.schedule_paused", schedule, correlationId, null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Starts a paused schedule again under what its owner may do now. Only the owner can: the reports carry the owner's authority.</summary>
    public async Task ResumeAsync(ReportDefinition schedule, ReportGrant grant, string? correlationId, CancellationToken ct)
    {
        if (schedule.CreatedBy != site.Actor) throw new InvalidOperationException("Only the owner resumes a schedule.");
        if (schedule.Enabled) return;
        var settings = ReportScheduleSettings.Read(schedule);
        schedule.FiltersJson = (settings with { Grant = grant, StoppedReason = null }).Write();
        schedule.NextRunAt = settings.Cadence.First(clock.GetUtcNow());
        schedule.Enabled = true;
        AuditChange("report.schedule_resumed", schedule, correlationId, null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Removes the schedule. Reports it already produced stay.</summary>
    public async Task DeleteAsync(ReportDefinition schedule, string? correlationId, CancellationToken ct)
    {
        db.ReportDefinitions.Remove(schedule);
        AuditChange("report.schedule_deleted", schedule, correlationId, new { schedule.Name, schedule.Kind });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); /* already deleted by someone else */ }
    }

    /// <summary>
    /// For someone whose account is being deleted: their schedules stop, and what they asked for and is not made yet is not made. Afterwards nothing
    /// in the database would say that they are gone. The caller saves.
    /// </summary>
    public async Task StopAllOfAsync(string owner, CancellationToken ct)
    {
        foreach (var schedule in await Scheduled.AsNoTracking().Where(d => d.Enabled && EF.Functions.Collate(d.CreatedBy, "C") == owner).ToListAsync(ct))
            await StopAsync(schedule, ReportScheduleSettings.Read(schedule), ReportAuthorization.SiteMembershipLost, ct);
        var now = clock.GetUtcNow();
        var open = db.ReportJobs.Where(j => EF.Functions.Collate(j.RequestedBy, "C") == owner && (j.Status == ReportStatus.Queued || j.Status == ReportStatus.Running));
        foreach (var job in await open.Select(j => j.Id).ToListAsync(ct))
            if (await open.Where(j => j.Id == job).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ReportStatus.Failed).SetProperty(j => j.FailureCode, "authorization_changed").SetProperty(j => j.FinishedAt, now), ct) > 0)
                db.AuditEvents.Add(Audit.Event(site, now, "report.failed", "report", job.ToString(), null, new { code = "authorization_changed" }));
    }

    // ---------- Worker ----------

    public Task<List<Guid>> DueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return Scheduled.AsNoTracking().Where(d => d.Enabled && d.NextRunAt <= now).OrderBy(d => d.NextRunAt).Select(d => d.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Claims one due run and queues its report. The claim is an update that only succeeds while the run time is still the one
    /// this worker read, so when workers race exactly one wins. Claim, job and outbox message commit together: a crash loses
    /// neither the run nor the claim. Returns the job, or null when there was nothing to do or the schedule was stopped.
    /// </summary>
    public async Task<ReportJob?> ClaimAndQueueDueAsync(Guid id, CancellationToken ct)
    {
        var schedule = await Scheduled.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        var now = clock.GetUtcNow();
        if (schedule is not { Enabled: true, NextRunAt: { } due, ScheduleMinutes: { } minutes } || due > now) return null;
        var settings = ReportScheduleSettings.Read(schedule);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var next = ReportCadence.Next(due, minutes, now);
            if (await db.ReportDefinitions.Where(d => d.Id == id && d.Enabled && d.NextRunAt == due).ExecuteUpdateAsync(s => s.SetProperty(d => d.NextRunAt, next), ct) == 0) return null;
            var occurrence = new ScheduleOccurrence { SiteId = schedule.SiteId, SubjectKind = "report", SubjectId = id, DueAt = due, ClaimedBy = Environment.MachineName, ClaimedAt = now };
            db.ScheduleOccurrences.Add(occurrence);
            await db.SaveChangesAsync(ct);
            var job = await QueueAsync(schedule, settings, now, ct);
            occurrence.StartedId = job?.Id;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return job;
        });
    }

    private async Task<ReportJob?> QueueAsync(ReportDefinition schedule, ReportScheduleSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        // The owner's own bindings are read afresh; group bindings are the ones that applied when the schedule was made, as far as the owner's last sign-in still
        // confirmed the group. A worker cannot ask the identity provider.
        var siteId = SiteId;
        var bindings = await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == siteId && ((b.SubjectKind == settings.OwnerKind && b.Subject == schedule.CreatedBy) || (b.SubjectKind == "group" && settings.Grant.BindingIds.Contains(b.Id)))).ToListAsync(ct);
        bindings = await ReportAuthorization.StillHeldAsync(db, schedule.CreatedBy, bindings, ct);
        if (ReportAuthorization.Problem(bindings, settings.Grant.Roles) is { } lost) { await StopAsync(schedule, settings, lost, ct); return null; }
        // A run that has not finished is not joined by another one: a stopped worker must not build up a queue of old reports.
        var recent = now.AddDays(-1);
        if (await db.ReportJobs.AnyAsync(j => j.DefinitionId == schedule.Id && j.CreatedAt > recent && (j.Status == ReportStatus.Queued || j.Status == ReportStatus.Running), ct)) return null;
        try
        {
            var request = new ReportRequest(schedule.Kind, schedule.Format, now.AddMinutes(-settings.WindowMinutes), now, now, null, null, settings.Filters.ToDictionary(f => f.Key, f => (string?)f.Value));
            return await new ReportRequests(db, site, clock).AcceptAsync(request, new ReportGrant([.. bindings.Select(b => b.Id).Order()], settings.Grant.Roles), null, null, ct, new ReportOrigin(schedule.Id, schedule.CreatedBy));
        }
        catch (ReportException ex) { await StopAsync(schedule, settings, ex.Code, ct); return null; }
    }

    /// <summary>Stops a schedule that can no longer run and records why, on the schedule and in the audit log. Its owner can resume it.</summary>
    private async Task StopAsync(ReportDefinition schedule, ReportScheduleSettings settings, string reason, CancellationToken ct)
    {
        var stopped = (settings with { StoppedReason = reason }).Write();
        await db.ReportDefinitions.Where(d => d.Id == schedule.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Enabled, false).SetProperty(d => d.FiltersJson, stopped), ct);
        AuditChange("report.schedule_stopped", schedule, null, new { reason, owner = schedule.CreatedBy });
    }

    private IQueryable<ReportDefinition> Scheduled => db.ReportDefinitions.Where(d => d.ScheduleMinutes != null);

    private void AuditChange(string action, ReportDefinition schedule, string? correlationId, object? details) =>
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), action, "reportSchedule", schedule.Id.ToString(), correlationId, details));
}
