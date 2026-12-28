using System.Text.Json;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record AuditDetailDto(string Name, string Value);
public sealed record AuditEventDto(Guid Id, DateTimeOffset At, string Actor, string ActorName, string ActorKind, string Action, string ResourceKind, string? ResourceId, string? ResourceName,
    IReadOnlyList<AuditDetailDto> Details);
public sealed record AccountEntitlementsDto(bool Evidence, bool Export, bool Approval);
public sealed record AccountDto(string Subject, string Kind, string? DisplayName, IReadOnlyList<string> Roles, AccountEntitlementsDto Entitlements, string? Source, string? Provider, DateTimeOffset? LastSignInAt, DateTimeOffset? LastActivityAt);
public sealed record UnlistedAccountDto(string Subject, string? DisplayName, DateTimeOffset LastActivityAt);
public sealed record PeopleDto(IReadOnlyList<AccountDto> Items, IReadOnlyList<UnlistedAccountDto> Unlisted, bool SignInsRecorded);

/// <summary>
/// Reads the audit trail and the role assignments. The audit trail also holds rows that belong to no site, which row-level security shows to
/// every site, so every query here names the site itself.
/// </summary>
public sealed class GovernanceQueries(CoveDbContext db, ISiteContext site)
{
    /// <summary>What the filter offers, and the start of the action codes behind each choice.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Kinds = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["evidence"] = ["evidence."],
        ["exports"] = ["report.", "bom.", "cbom.", "plan.", "traffic.", "events.", "where.", "codeScan.exported"],
        ["sources"] = ["connector.", "diver.", "import.", "offline.", "assistant.", "codeScan.", "codeHost.", "codeUploadKey."],
        ["decisions"] = ["workItem.", "exception.", "scopeExclusion.", "policy.", "match.", "asset.", "snapshot."],
        ["planning"] = ["obligation.", "responsibility.", "priority.", "milestone.", "goal.", "upgrade.", "budget.", "notices.", "threatDate.", "supplier."],
        ["alerts"] = ["certificate_alert."],
        ["retention"] = ["retention."],
    };

    /// <summary>
    /// The only recorded values that leave the server. Anything else in the stored summary (addresses, host names,
    /// certificate names, reasons, digests) stays there: add a name here only after checking what its writers put in it.
    /// </summary>
    private static readonly HashSet<string> Shown = new(StringComparer.Ordinal)
    {
        "accepted", "activeHolds", "assets", "authoritative", "disabled", "group", "instanceAdministrator", "passwordSignIn", "requireTwoStep", "role", "username", "way", "adapter", "adapterKind", "aspect", "bytes", "certificates", "check", "code", "codeHost", "configChanged", "count", "dataClass", "daysBefore", "decision", "deleted", "duplicate", "enabled", "facts",
        "effectiveFrom", "files", "filesRead", "filesSkipped", "findings", "flows", "format", "from", "full", "kind", "mode", "model", "name", "namesShared", "newThreatDate", "number", "ok", "olderThan", "paused", "placement", "prerequisite", "preview", "previousName", "previousThreatDate", "problem", "profile", "provider", "recordKind", "rejected", "repository",
        "report", "reportedVersion", "resetCheckpoint", "responsibility", "retentionDays", "scanResults", "scheduleMinutes", "services", "shared", "source", "spec", "standIn", "status", "systems", "to", "total", "trigger", "turns", "unresolved",
    };

    private Guid SiteId => site.SiteId ?? throw new InvalidOperationException("No site is bound.");

    public async Task<Page<AuditEventDto>> AuditAsync(DateTimeOffset? from, DateTimeOffset? to, string? who, string? kind, Keyset? after, int limit, Func<DateTimeOffset, Guid, string> cursorOf, CancellationToken ct)
    {
        var siteId = SiteId;
        var q = db.AuditEvents.AsNoTracking().Where(e => e.SiteId == siteId);
        if (from is { } f) q = q.Where(e => e.At >= f);
        if (to is { } t) q = q.Where(e => e.At < t);
        if (who is not null)
        {
            var cove = "cove".Contains(who, StringComparison.OrdinalIgnoreCase);
            q = q.Where(e => Search.Has(e.Actor, who) || (cove && e.ActorKind == "system")
                || db.AccountNames.Any(a => a.Subject == EF.Functions.Collate(e.Actor, "C") && e.ActorKind == "user" && (Search.Has(a.DisplayName, who) || Search.Has(a.Username, who)))
                || db.RoleBindings.Any(b => b.SiteId == siteId && b.Subject == e.Actor && b.SubjectKind == e.ActorKind && Search.Has(b.DisplayName, who)));
        }
        if (kind is not null)
        {
            var prefixes = Kinds[kind];
            q = q.Where(e => prefixes.Any(p => e.Action.StartsWith(p)));
        }
        return await PageAsync(q, after, limit, cursorOf, async actors => (await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == siteId && b.SubjectKind != "group" && b.DisplayName != null && actors.Contains(b.Subject))
            .Select(b => new { b.SubjectKind, b.Subject, b.DisplayName }).ToListAsync(ct)).GroupBy(b => (b.SubjectKind, b.Subject)).ToDictionary(g => g.Key, g => g.First().DisplayName!), ct);
    }

    /// <summary>What belongs to no site: sign-ins, accounts, providers, the sign-in policy and sites. For instance administrators, with no site in scope.</summary>
    public Task<Page<AuditEventDto>> InstanceAuditAsync(Keyset? after, int limit, Func<DateTimeOffset, Guid, string> cursorOf, CancellationToken ct) =>
        PageAsync(db.AuditEvents.AsNoTracking().Where(e => e.SiteId == null), after, limit, cursorOf, _ => Task.FromResult(new Dictionary<(string, string), string>()), ct);

    private async Task<Page<AuditEventDto>> PageAsync(IQueryable<AuditEvent> q, Keyset? after, int limit, Func<DateTimeOffset, Guid, string> cursorOf, Func<List<string>, Task<Dictionary<(string Kind, string Subject), string>>> namesOf, CancellationToken ct)
    {
        if (after is not null)
        {
            var at = new DateTimeOffset(after.Ticks, TimeSpan.Zero);
            q = q.Where(e => e.At < at || (e.At == at && e.Id.CompareTo(after.Id) < 0));
        }
        var rows = await q.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var actors = page.Select(e => e.Actor).Distinct().ToList();
        var names = await namesOf(actors);
        // An account's own name is the newest one; a role binding keeps the name from the day it was made.
        foreach (var a in await db.AccountNames.AsNoTracking().Where(a => actors.Contains(a.Subject)).Select(a => new { a.Subject, a.DisplayName }).ToListAsync(ct)) names[("user", a.Subject)] = a.DisplayName;
        // "codekey:" and the ID of the upload key, as the pipeline route sets it.
        var keys = actors.Where(a => a.StartsWith("codekey:", StringComparison.Ordinal)).Select(a => Guid.TryParseExact(a["codekey:".Length..], "N", out var id) ? id : Guid.Empty).ToList();
        if (keys.Count > 0)
            foreach (var k in await db.CodeUploadKeys.AsNoTracking().Where(k => keys.Contains(k.Id)).Select(k => new { k.Id, k.Name }).ToListAsync(ct)) names[("machine", $"codekey:{k.Id:N}")] = "Pipeline key " + k.Name;
        var resources = await ResourceNamesAsync(page, ct);
        return new Page<AuditEventDto>([.. page.Select(e => new AuditEventDto(e.Id, e.At, e.Actor,
                e.ActorKind == "system" ? "COVE" : names.GetValueOrDefault((e.ActorKind, e.Actor), e.Actor), e.ActorKind, e.Action, e.ResourceKind, e.ResourceId,
                Guid.TryParse(e.ResourceId, out var id) ? resources.GetValueOrDefault(id) : null, Details(e.DetailsJson)))],
            rows.Count > limit ? cursorOf(page[^1].At, page[^1].Id) : null);
    }

    /// <summary>The names people know records by. These tables are under row-level security; a purged record has none.</summary>
    private async Task<Dictionary<Guid, string>> ResourceNamesAsync(IReadOnlyList<AuditEvent> page, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        List<Guid> Ids(string kind) => [.. page.Where(e => e.ResourceKind == kind).Select(e => Guid.TryParse(e.ResourceId, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()];

        if (Ids("account") is { Count: > 0 } accounts)
            foreach (var a in await db.AccountNames.AsNoTracking().Where(a => accounts.Contains(a.Id)).Select(a => new { a.Id, a.DisplayName }).ToListAsync(ct)) names[a.Id] = a.DisplayName;
        if (Ids("import") is { Count: > 0 } imports)
            foreach (var r in await db.ImportRuns.AsNoTracking().Where(r => imports.Contains(r.Id)).Join(db.SourceInstances.AsNoTracking(), r => r.SourceInstanceId, s => s.Id, (r, s) => new { Run = r, s.Name }).ToListAsync(ct))
                names[r.Run.Id] = $"{r.Run.PublicId} from {r.Name}";
        if (Ids("connector") is { Count: > 0 } sources)
            foreach (var s in await db.SourceInstances.AsNoTracking().Where(s => sources.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToListAsync(ct)) names[s.Id] = s.Name;
        if (Ids("workItem") is { Count: > 0 } work)
            foreach (var w in await db.WorkItems.AsNoTracking().Where(w => work.Contains(w.Id)).ToListAsync(ct)) names[w.Id] = w.PublicId;
        if (Ids("finding") is { Count: > 0 } findings)
            foreach (var f in await db.Findings.AsNoTracking().Where(f => findings.Contains(f.Id)).ToListAsync(ct)) names[f.Id] = f.PublicId;
        if (Ids("report") is { Count: > 0 } reports)
            foreach (var r in await db.ReportJobs.AsNoTracking().Where(r => reports.Contains(r.Id)).ToListAsync(ct)) names[r.Id] = r.PublicId;
        if (Ids("policyVersion") is { Count: > 0 } policies)
            foreach (var v in await db.PolicyVersions.AsNoTracking().Where(v => policies.Contains(v.Id)).Join(db.PolicyProfiles.AsNoTracking(), v => v.ProfileId, p => p.Id, (v, p) => new { v.Id, v.Number, p.Name }).ToListAsync(ct))
                names[v.Id] = $"{v.Name}, version {v.Number}";
        if (Ids("snapshot") is { Count: > 0 } snapshots)
            foreach (var s in await db.Snapshots.AsNoTracking().Where(s => snapshots.Contains(s.Id)).ToListAsync(ct)) names[s.Id] = $"{s.PublicId} {s.Name}";
        if (Ids("exception") is { Count: > 0 } exceptions)
            foreach (var x in await db.Exceptions.AsNoTracking().Where(x => exceptions.Contains(x.Id)).Join(db.Findings.AsNoTracking(), x => x.FindingId, f => f.Id, (x, f) => new { Exception = x, Finding = f }).ToListAsync(ct))
                names[x.Exception.Id] = $"{x.Exception.PublicId} for {x.Finding.PublicId}";
        if (Ids("scopeExclusion") is { Count: > 0 } exclusions)
            foreach (var x in await db.ScopeExclusions.AsNoTracking().Where(x => exclusions.Contains(x.Id)).Join(db.Systems.AsNoTracking(), x => x.SystemId, s => s.Id, (x, s) => new { x.Id, x.ApprovalReference, s.Name }).ToListAsync(ct))
                names[x.Id] = x.ApprovalReference is null ? x.Name : $"{x.Name} ({x.ApprovalReference})";
        return names;
    }

    internal static IReadOnlyList<AuditDetailDto> Details(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            var shown = new List<AuditDetailDto>();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!Shown.Contains(p.Name)) continue;
                var value = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                    _ => null,
                };
                if (!string.IsNullOrEmpty(value)) shown.Add(new AuditDetailDto(p.Name, value.Length > 200 ? value[..200] : value));
            }
            return shown;
        }
        catch (JsonException) { return []; }
    }

    /// <summary>Role assignments held for the site, and accounts that acted here without one of their own.</summary>
    /// <param name="providers">Name by code. Read beforehand, because the table of providers does not answer in a site.</param>
    public async Task<PeopleDto> PeopleAsync(IReadOnlyDictionary<string, string> providers, CancellationToken ct)
    {
        var siteId = SiteId;
        var bindings = await db.RoleBindings.AsNoTracking().Where(b => b.SiteId == siteId).ToListAsync(ct);
        var activity = (await db.AuditEvents.AsNoTracking().Where(e => e.SiteId == siteId && e.ActorKind != "system").GroupBy(e => new { e.ActorKind, e.Actor })
            .Select(g => new { g.Key.ActorKind, g.Key.Actor, At = g.Max(e => e.At) }).ToListAsync(ct)).ToDictionary(a => (a.ActorKind, a.Actor), a => a.At);
        // A sign-in belongs to the person, not to a site. Only accounts listed for this site are looked up.
        var users = bindings.Where(b => b.SubjectKind == "user").Select(b => b.Subject).Distinct().ToList();
        var signIns = await db.AuditEvents.AsNoTracking().Where(e => e.SiteId == null && e.Action == "session.demo_login" && users.Contains(e.Actor)).GroupBy(e => e.Actor)
            .Select(g => new { g.Key, At = g.Max(e => e.At) }).ToDictionaryAsync(g => g.Key, g => (DateTimeOffset?)g.At, ct);
        var actors = users.Concat(activity.Keys.Where(k => k.ActorKind == "user").Select(k => k.Actor)).Distinct().ToList();
        var known = await db.AccountNames.AsNoTracking().Where(a => actors.Contains(a.Subject)).ToDictionaryAsync(a => a.Subject, StringComparer.Ordinal, ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var accounts = bindings.GroupBy(b => (b.SubjectKind, b.Subject, b.Provider)).Select(g => new AccountDto(g.Key.Subject, g.Key.SubjectKind, (g.Key.SubjectKind == "user" ? known.GetValueOrDefault(g.Key.Subject)?.DisplayName : null) ?? g.Select(b => b.DisplayName).FirstOrDefault(n => n != null),
            [.. g.Select(b => b.Role).Distinct().Order(StringComparer.Ordinal)],
            new AccountEntitlementsDto(g.Any(b => b.EvidenceEntitlement), g.Any(b => b.ExportEntitlement), g.Any(b => b.ApprovalEntitlement)),
            g.Select(b => b.SourceInstanceId).FirstOrDefault(s => s != null) is { } source ? sources.GetValueOrDefault(source) : null,
            g.Key.SubjectKind == "machine" ? null : providers.GetValueOrDefault(g.Key.Provider),
            g.Key.SubjectKind == "user" ? known.GetValueOrDefault(g.Key.Subject)?.LastSignInAt ?? signIns.GetValueOrDefault(g.Key.Subject) : null,
            activity.TryGetValue((g.Key.SubjectKind, g.Key.Subject), out var at) ? at : null))
            .OrderBy(a => a.Kind == "user" ? 0 : a.Kind == "group" ? 1 : 2).ThenBy(a => a.DisplayName ?? a.Subject, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Subject, StringComparer.Ordinal).ToList();
        var listed = accounts.Select(a => (a.Kind, a.Subject)).ToHashSet();
        var unlisted = activity.Where(a => !listed.Contains(a.Key)).OrderByDescending(a => a.Value).Take(200).Select(a => new UnlistedAccountDto(a.Key.Actor, known.GetValueOrDefault(a.Key.Actor)?.DisplayName, a.Value)).ToList();
        return new PeopleDto(accounts, unlisted, true);
    }
}
