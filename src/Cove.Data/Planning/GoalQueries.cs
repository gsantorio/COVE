using System.Text.Json;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

/// <param name="ProfileId">With <paramref name="Key"/> null for a role that may not see findings: it reads the title only.</param>
/// <param name="Active">False when no active policy holds the rule any more. Then nothing checks it, and nothing is known.</param>
public sealed record GoalRuleDto(Guid? ProfileId, string? Key, string Title, bool Active);
/// <param name="State">counted, excluded (by an approved exclusion) or removed (no longer in the inventory).</param>
public sealed record GoalSystemDto(Guid Id, string Name, string State);
/// <summary>What of the scope is not in the count, and why.</summary>
/// <param name="Silent">Chosen systems without a server address, or without a certificate, that COVE knows. Each counts as one thing that is not known.</param>
public sealed record GoalLeftOutDto(int Removed, int Excluded, int OutsideRule, int Silent);
/// <param name="Systems">The chosen systems by name. Null for the whole site, and for a role that may not see single systems.</param>
/// <param name="DaysLeft">Whole days to the target date in UTC. Negative once it has passed.</param>
/// <param name="MetOn">The day it was met, where COVE's own daily record shows it. A goal can be met without it.</param>
public sealed record GoalDto(Guid Id, string Name, string Measure, GoalRuleDto? Rule, bool WholeSite, int SystemCount, IReadOnlyList<GoalSystemDto>? Systems, string? OwnerName, DateOnly TargetDate, int DaysLeft,
    GoalCountDto Progress, bool Met, DateOnly? MetOn, GoalLeftOutDto LeftOut, string CreatedBy, DateTimeOffset CreatedAt, string Version);
/// <summary>What still counts against a goal: the server addresses, findings or certificates, by the IDs their own lists use.</summary>
/// <param name="NotChecked">Systems that are left and have nothing to open: the rule was not checked there, or COVE knows no address or certificate of them.</param>
/// <param name="Systems">Server addresses of chosen systems: which of the items count for which system. Empty otherwise.</param>
public sealed record GoalLeftDto(Guid Id, string Name, string Measure, IReadOnlyList<Guid> Items, IReadOnlyList<string> NotChecked, IReadOnlyList<GoalLeftSystemDto> Systems);
public sealed record GoalLeftSystemDto(string Name, IReadOnlyList<Guid> Items);
/// <param name="Goal">Not met, and past its date or due within 30 days; the most pressing one. Null when there is none.</param>
/// <param name="Total">Every goal of the site.</param>
public sealed record PressingGoalDto(GoalDto? Goal, int Total);

/// <summary>Goals with their progress, worked out from the figures of this moment each time they are read.</summary>
public sealed class GoalQueries(CoveDbContext db, ISiteContext site, TimeProvider clock, ScopeQueries scope, InventoryQueries inventory)
{
    /// <summary>From this many days before its date a goal is worth a line on Home.</summary>
    public const int PressingDays = 30;

    private sealed record Counted(IReadOnlyList<GoalItem> Items, bool Cut, int OutsideRule, int Silent, GoalRuleDto? Rule, IReadOnlyList<Guid> Findings);
    private sealed record Subject(Guid Id, string Name, IReadOnlyList<BusinessService> Services);
    private sealed record OpenFinding(Guid Id, Guid ServiceId);
    /// <param name="Rule">Null when no active policy holds it.</param>
    private sealed record RuleFacts(GoalRuleDto Shown, PolicyRule? Rule, IReadOnlyList<OpenFinding> Open, IReadOnlyDictionary<Guid, (bool Closed, string? Result)> Steps);

    /// <summary>What several goals share is read once for all of them.</summary>
    private sealed class Facts
    {
        public required DateTimeOffset Now { get; init; }
        public required IReadOnlyList<Goal> Goals { get; init; }
        public required ILookup<Guid, Guid> Chosen { get; init; }
        public required Dictionary<Guid, SystemRecordEntity> Systems { get; init; }
        public required HashSet<Guid> Excluded { get; init; }
        public IReadOnlyList<EndpointCapabilityDto>? Addresses { get; set; }
        public (List<GoalItem> Items, bool Cut)? Certificates { get; set; }
        public ILookup<Guid, GoalItem>? Presented { get; set; }
        public (List<BusinessService> Services, List<ServiceSegment> Steps)? Paths { get; set; }
        public Dictionary<(Guid, string), RuleFacts>? Rules { get; set; }
        public List<(DateOnly Day, bool Met)>? Days { get; set; }

        /// <summary>Where a record went when two connections described one system. Null when it is no longer in this site's inventory.</summary>
        public SystemRecordEntity? Live(Guid id)
        {
            for (var steps = 0; steps < 10 && Systems.TryGetValue(id, out var system); steps++)
            {
                if (system.SupersededById is not { } next) return Counts(system) ? system : null;
                id = next;
            }
            return null;
        }

        public static bool Counts(SystemRecordEntity system) => system is { RetiredAt: null, SupersededById: null } && system.SystemClass != Pipeline.TrafficDiscovery.OutsideClass;
    }

    /// <param name="names">Whether the caller may see single systems.</param>
    public async Task<List<GoalDto>> ListAsync(Guid? only, bool names, CancellationToken ct)
    {
        var goals = await db.Goals.AsNoTracking().Where(g => only == null || g.Id == only).OrderBy(g => g.TargetDate).ThenBy(g => g.Name).ThenBy(g => g.Id).ToListAsync(ct);
        if (goals.Count == 0) return [];
        var facts = await FactsAsync(goals, ct);
        var result = new List<GoalDto>();
        foreach (var goal in goals) result.Add(await ViewAsync(goal, facts, names, ct));
        return result;
    }

    /// <summary>For the one line on Home. Goals are worked out one after the other, the earliest date first, and only until one is not met; without a date that is near nothing is.</summary>
    public async Task<PressingGoalDto> PressingAsync(bool names, CancellationToken ct)
    {
        var total = await db.Goals.CountAsync(ct);
        var until = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(PressingDays);
        var near = total == 0 ? [] : await db.Goals.AsNoTracking().Where(g => g.TargetDate <= until).OrderBy(g => g.TargetDate).ThenBy(g => g.Name).ThenBy(g => g.Id).ToListAsync(ct);
        if (near.Count == 0) return new(null, total);
        var facts = await FactsAsync(near, ct);
        foreach (var goal in near)
            if (await ViewAsync(goal, facts, names, ct) is { Met: false } open) return new(open, total);
        return new(null, total);
    }

    /// <summary>Null when the site has no such goal.</summary>
    public async Task<GoalLeftDto?> LeftAsync(Guid id, CancellationToken ct)
    {
        if (await db.Goals.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct) is not { } goal) return null;
        var facts = await FactsAsync([goal], ct);
        var chosen = Chosen(goal, facts);
        var counted = await CountAsync(goal, chosen, facts, ct);
        var left = counted.Items.Where(i => i.State != GoalState.Done).ToList();
        // A system without anything to open is said by its name. Every other item is one that the list of its page holds.
        var systems = goal.Measure == GoalMeasure.Rule ? left.Where(i => i.State == GoalState.NotKnown).ToList() : left.Where(i => chosen?.Any(s => s.Id == i.Id) == true).ToList();
        var items = goal.Measure == GoalMeasure.Rule ? counted.Findings : [.. left.Except(systems).Select(i => i.Id)];
        var held = items.ToHashSet();
        return new(goal.Id, goal.Name, goal.Measure, items, [.. systems.Select(i => i.Name).Order(StringComparer.OrdinalIgnoreCase)],
            goal.Measure != GoalMeasure.Servers || chosen is null ? [] : [.. chosen.Where(s => s.State == "counted")
                .Select(s => new GoalLeftSystemDto(s.Name, [.. facts.Addresses!.Where(a => held.Contains(a.EndpointId) && a.SystemIds.Contains(s.Id)).Select(a => a.EndpointId)])).Where(s => s.Items.Count > 0)]);
    }

    private async Task<GoalDto> ViewAsync(Goal goal, Facts facts, bool names, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(facts.Now.UtcDateTime);
        var chosen = Chosen(goal, facts);
        var counted = await CountAsync(goal, chosen, facts, ct);
        var progress = GoalProgress.Count(counted.Items, counted.Cut);
        var metOn = progress.Met && goal is { WholeSite: true, Measure: GoalMeasure.Servers } ? GoalProgress.MetOn(facts.Days ??= await DaysAsync(ct), today) : null;
        // Home counts the certificates of an excluded system as well, so a goal for the whole site does not say that any was left out.
        var excluded = chosen is not null ? chosen.Count(s => s.State == "excluded") : goal.Measure == GoalMeasure.Certificates ? 0 : facts.Systems.Values.Count(s => Facts.Counts(s) && facts.Excluded.Contains(s.Id));
        var removed = chosen?.Count(s => s.State == "removed" && !counted.Items.Any(i => i.Id == s.Id)) ?? 0;
        return new(goal.Id, goal.Name, goal.Measure, names || counted.Rule is null ? counted.Rule : counted.Rule with { ProfileId = null, Key = null }, goal.WholeSite, chosen?.Count ?? 0, names ? chosen : null, goal.OwnerName, goal.TargetDate,
            GoalProgress.DaysLeft(goal.TargetDate, today), progress, progress.Met, metOn, new(removed, excluded, counted.OutsideRule, counted.Silent), goal.CreatedByName, goal.CreatedAt, WorkflowService.Version(goal.RowVersion));
    }

    private async Task<Facts> FactsAsync(List<Goal> goals, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = goals.Select(g => g.Id).ToList();
        return new Facts
        {
            Now = now,
            Goals = goals,
            Chosen = (await db.GoalSystems.AsNoTracking().Where(s => ids.Contains(s.GoalId)).ToListAsync(ct)).ToLookup(s => s.GoalId, s => s.SystemId),
            Systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, ct),
            Excluded = [.. (await scope.ExclusionsAsync(new QueryWindow(null, null, now), ct)).Keys],
        };
    }

    /// <summary>The chosen systems with what became of them. Null for the whole site: there everything counts.</summary>
    private static List<GoalSystemDto>? Chosen(Goal goal, Facts facts) => goal.WholeSite ? null :
        // Two chosen records that turned out to be one system are one system here.
        [.. facts.Chosen[goal.Id].Select(id => (Id: id, Live: facts.Live(id))).GroupBy(s => s.Live?.Id ?? s.Id).Select(g => g.First())
            .Select(s => s.Live is { } live ? new GoalSystemDto(live.Id, live.Name, facts.Excluded.Contains(live.Id) ? "excluded" : "counted")
                : new GoalSystemDto(s.Id, facts.Systems.GetValueOrDefault(s.Id)?.Name ?? "A system no longer in the inventory", "removed"))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];

    private async Task<Counted> CountAsync(Goal goal, List<GoalSystemDto>? chosen, Facts facts, CancellationToken ct)
    {
        if (goal.Measure == GoalMeasure.Rule) return await RuleAsync(goal, chosen, facts, ct);
        var systems = chosen?.Where(s => s.State == "counted").Select(s => s.Id).ToHashSet();
        if (goal.Measure == GoalMeasure.Certificates)
        {
            if (systems is null)
            {
                var (items, cut) = facts.Certificates ??= await SiteCertificatesAsync(ct);
                return new(items, cut, 0, 0, null, []);
            }
            var presented = facts.Presented ??= await PresentedAsync(facts, ct);
            var none = GoalProgress.Silent(chosen!, systems.Where(presented.Contains));
            return new([.. systems.SelectMany(id => presented[id]).DistinctBy(c => c.Id), .. none], false, 0, none.Count, null, []);
        }
        facts.Addresses ??= (await scope.CapabilityAsync(new QueryWindow(null, null, facts.Now), ct)).Endpoints;
        var silent = chosen is null ? [] : GoalProgress.Silent(chosen, facts.Addresses.SelectMany(a => a.SystemIds));
        return new([.. GoalProgress.Servers(facts.Addresses, systems), .. silent], false, 0, silent.Count, null, []);
    }

    // ---------- Certificates ----------

    /// <summary>The certificates Home counts: every one that no newer certificate has replaced.</summary>
    private async Task<(List<GoalItem> Items, bool Cut)> SiteCertificatesAsync(CancellationToken ct)
    {
        var held = await inventory.CertificatesAsync(null, null, null, ct);
        return ([.. held.Where(c => !c.Replaced).Select(c => new GoalItem(c.Id, c.SubjectCommonName ?? "", GoalProgress.Certificate(c.SubjectKeyClassification, c.SignatureClassification)))],
            held.Count >= InventoryQueries.MaxRows);
    }

    private sealed record Seen(Guid? EndpointId, string? Hostname, int? Port, string Sha256, DateTimeOffset? At);

    /// <summary>
    /// The certificate that each address presented last, for every chosen system of these goals. An address that several systems
    /// share counts for each of them, as its test does.
    /// </summary>
    private async Task<ILookup<Guid, GoalItem>> PresentedAsync(Facts facts, CancellationToken ct)
    {
        var wanted = facts.Goals.Where(g => g is { WholeSite: false, Measure: GoalMeasure.Certificates }).SelectMany(g => facts.Chosen[g.Id]).Select(id => facts.Live(id)?.Id).OfType<Guid>().ToHashSet();
        var users = (await (from g in db.ServiceSegments.AsNoTracking()
                            where g.RetiredAt == null && g.TargetEndpointId != null
                            join s in db.Services.AsNoTracking() on g.ServiceId equals s.Id
                            where s.SystemId != null
                            select new { Id = g.TargetEndpointId!.Value, SystemId = s.SystemId!.Value }).Distinct().ToListAsync(ct)).ToLookup(x => x.Id, x => x.SystemId);
        var addresses = (await (from e in db.Endpoints.AsNoTracking()
                                where e.RetiredAt == null
                                join a in db.Assets.AsNoTracking() on e.AssetId equals a.Id
                                select new { e.Id, e.Hostname, e.Port, a.SystemId }).ToListAsync(ct))
            // An address belongs to the systems of the services that use it, or else to the system of its computer.
            .Select(e => (e.Id, e.Hostname, e.Port, Systems: (users.Contains(e.Id) ? users[e.Id].Distinct() : e.SystemId is { } own ? [own] : []).Where(wanted.Contains).ToList())).Where(e => e.Systems.Count > 0).ToList();
        if (addresses.Count == 0) return Array.Empty<(Guid, GoalItem)>().ToLookup(x => x.Item1, x => x.Item2);
        var ids = addresses.Select(a => a.Id).ToList();
        var hosts = addresses.Where(a => a.Hostname != null).Select(a => a.Hostname!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var uses = await db.CertificateUses.AsNoTracking().Where(u => u.Role == "serverLeaf" && u.Port != null && (u.EndpointId == null ? hosts.Contains(u.Hostname!) : ids.Contains(u.EndpointId.Value) || hosts.Contains(u.Hostname!)))
            .GroupBy(u => new { u.EndpointId, u.Hostname, u.Port, u.Sha256 }).Select(g => new Seen(g.Key.EndpointId, g.Key.Hostname, g.Key.Port, g.Key.Sha256, g.Max(u => u.ObservedAt))).ToListAsync(ct);
        // One look into the index per address, however many connections it had.
        var places = JsonSerializer.Serialize(addresses.Where(a => a.Hostname != null).Select(a => new { h = a.Hostname!.ToLowerInvariant(), p = a.Port }).Distinct());
        uses.AddRange(await db.Database.SqlQuery<Seen>($"""
            SELECT NULL::uuid AS "EndpointId", w."h" AS "Hostname", w."p" AS "Port", r."CertificateSha256" AS "Sha256", r."ObservedAt" AS "At"
            FROM json_to_recordset({places}::json) AS w("h" text, "p" int)
            CROSS JOIN LATERAL (
                SELECT f."CertificateSha256", f."ObservedAt" FROM "FlowRevisions" AS f
                WHERE f."SiteId" = {site.SiteId} AND f."Sni" = w."h" AND f."DestinationPort" = w."p" AND f."CertificateSha256" IS NOT NULL
                    AND EXISTS (SELECT 1 FROM "Flows" AS l WHERE l."Id" = f."FlowId" AND l."RetiredAt" IS NULL)
                ORDER BY f."ObservedAt" DESC NULLS LAST LIMIT 1) AS r
            """).ToListAsync(ct));
        static string Address(string host, int port) => host.ToLowerInvariant() + ":" + port;
        var byEndpoint = uses.Where(u => u.EndpointId != null).ToLookup(u => u.EndpointId!.Value);
        var byAddress = uses.Where(u => u.Hostname != null).ToLookup(u => Address(u.Hostname!, u.Port!.Value));
        var last = addresses.Select(a => (a.Systems, Use: byEndpoint[a.Id].Concat(a.Hostname is null ? [] : byAddress[Address(a.Hostname, a.Port)]).MaxBy(u => u.At))).Where(x => x.Use is not null).ToList();
        var shas = last.Select(x => x.Use!.Sha256).Distinct().ToList();
        var certificates = (await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256)).ToListAsync(ct)).ToDictionary(c => c.Sha256, c => new GoalItem(c.Id, c.SubjectCommonName ?? "",
            GoalProgress.Certificate(AlgorithmRegistry.ClassifySignature(c.SubjectKeyAlgorithm, c.SubjectKeyBits).Classification, AlgorithmRegistry.ClassifySignature(c.SignatureAlgorithm).Classification)), StringComparer.OrdinalIgnoreCase);
        return last.Where(x => certificates.ContainsKey(x.Use!.Sha256)).SelectMany(x => x.Systems.Select(s => (System: s, Item: certificates[x.Use!.Sha256]))).ToLookup(x => x.System, x => x.Item);
    }

    // ---------- One rule ----------

    private async Task<Counted> RuleAsync(Goal goal, List<GoalSystemDto>? chosen, Facts facts, CancellationToken ct)
    {
        facts.Rules ??= await RulesAsync(facts, ct);
        var known = facts.Rules[(goal.ProfileId!.Value, goal.RuleKey!)];
        var (services, steps) = facts.Paths!.Value;
        // A service that belongs to no system stands for itself, as on Systems.
        Guid SubjectOf(BusinessService s) => s.SystemId is { } id ? facts.Live(id)?.Id ?? id : s.Id;
        var own = services.Where(s => s.RetiredAt == null).ToLookup(SubjectOf);
        var subjects = facts.Systems.Values.Where(s => Facts.Counts(s) && !facts.Excluded.Contains(s.Id) && (chosen is null || chosen.Any(c => c.Id == s.Id))).Select(s => new Subject(s.Id, s.Name, [.. own[s.Id]])).ToList();
        if (chosen is null) subjects.AddRange(services.Where(s => s is { RetiredAt: null, SystemId: null }).Select(s => new Subject(s.Id, s.Name, [s])));
        if (known.Rule is not { } rule) return new([.. subjects.Select(s => new GoalItem(s.Id, s.Name, GoalState.NotKnown))], false, 0, 0, known.Shown, []);

        var byId = services.ToDictionary(s => s.Id);
        var open = known.Open.Where(f => byId.ContainsKey(f.ServiceId)).ToLookup(f => SubjectOf(byId[f.ServiceId]));
        var ofService = steps.ToLookup(s => s.ServiceId!.Value);
        var items = new List<GoalItem>();
        var outside = 0;
        foreach (var subject in subjects)
        {
            var covered = subject.Services.SelectMany(s => ofService[s.Id]).Where(s => known.Steps.ContainsKey(s.Id)).ToList();
            var isOpen = open[subject.Id].Any();
            if (!isOpen && !GoalProgress.Applies(rule, subject.Services.Select(s => s.Name), covered.Count)) { outside++; continue; }
            items.Add(new(subject.Id, subject.Name, GoalProgress.Rule(isOpen, [.. covered.Select(s => known.Steps[s.Id])])));
        }
        items.AddRange(GoalProgress.Elsewhere(open.Where(o => chosen is null || chosen.Any(c => c.Id == o.Key))
            .Select(o => (o.Key, facts.Systems.GetValueOrDefault(o.Key)?.Name ?? byId.GetValueOrDefault(o.Key)?.Name ?? "")), subjects.Select(s => s.Id).ToHashSet(), facts.Excluded));
        return new(items, false, outside, 0, known.Shown, [.. items.SelectMany(i => open[i.Id]).Select(f => f.Id)]);
    }

    private sealed record NewestCheck(string Key, string Result);

    /// <summary>What Findings and the newest checks say about every rule these goals name, read together.</summary>
    private async Task<Dictionary<(Guid, string), RuleFacts>> RulesAsync(Facts facts, CancellationToken ct)
    {
        var wanted = facts.Goals.Where(g => g.Measure == GoalMeasure.Rule).Select(g => (Profile: g.ProfileId!.Value, Key: g.RuleKey!)).Distinct().ToList();
        var (ids, names) = (wanted.Select(w => w.Profile).Distinct().ToList(), wanted.Select(w => w.Key).Distinct().ToList());
        var profiles = await db.PolicyProfiles.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var versions = (await db.PolicyVersions.AsNoTracking().Where(v => ids.Contains(v.ProfileId)).OrderByDescending(v => v.Number).ToListAsync(ct)).ToLookup(v => v.ProfileId);
        facts.Paths ??= (await db.Services.AsNoTracking().ToListAsync(ct), await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct));
        var (services, steps) = facts.Paths.Value;
        var live = services.Where(s => s.RetiredAt == null).ToDictionary(s => s.Id);
        var findings = (await WorkQueries.Listed(db).Where(f => ids.Contains(f.ProfileId) && names.Contains(f.RuleKey) && f.ServiceId != null)
            .Select(f => new { f.Id, f.ProfileId, f.RuleKey, f.Key, f.Status, ServiceId = f.ServiceId!.Value }).ToListAsync(ct)).ToLookup(f => (f.ProfileId, f.RuleKey));

        var held = wanted.ToDictionary(w => w, w =>
        {
            var active = versions[w.Profile].FirstOrDefault(v => v.Status == "active");
            var rule = active is null ? null : PolicyRuleSet.Parse(active.RulesJson).Rules.FirstOrDefault(r => r.Key == w.Key);
            var covered = rule is null ? [] : steps.Where(s => live.TryGetValue(s.ServiceId!.Value, out var service) && GoalProgress.Covers(rule, service.Name, s.InitiatorClientGroup))
                .Select(s => (Step: s.Id, Key: PolicyEvaluator.FindingKey(profiles[w.Profile], rule, s))).ToList();
            return (Active: active, Rule: rule, Covered: covered);
        });
        // Only what the active version found counts: an answer to an earlier wording of the rule is not an answer to this one. One look
        // into the index per path step, so the cost follows the size of the site and not how often it was checked.
        var asked = JsonSerializer.Serialize(held.Values.SelectMany(h => h.Covered.Select(c => new { v = h.Active!.Id, k = c.Key })));
        var newest = (await db.Database.SqlQuery<NewestCheck>($"""
            SELECT w."k" AS "Key", a."Result" AS "Result"
            FROM json_to_recordset({asked}::json) AS w("v" uuid, "k" text)
            CROSS JOIN LATERAL (
                SELECT x."Result" FROM "Assessments" AS x
                WHERE x."SiteId" = {site.SiteId} AND x."PolicyVersionId" = w."v" AND x."SubjectKey" = w."k" AND NOT x."Simulated"
                ORDER BY x."CreatedAt" DESC, x."Id" DESC LIMIT 1) AS a
            """).ToListAsync(ct)).ToDictionary(c => c.Key, c => c.Result, StringComparer.OrdinalIgnoreCase);

        return wanted.ToDictionary(w => w, w =>
        {
            var (active, rule, covered) = held[w];
            var mine = findings[w].ToList();
            var closed = mine.Where(f => f.Status == FindingStatus.VerifiedClosed).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
            var title = rule?.Title ?? versions[w.Profile].Select(v => TitleIn(v, w.Key)).FirstOrDefault(t => t is not null) ?? w.Key;
            return new RuleFacts(new(w.Profile, w.Key, title, rule is not null), rule, [.. mine.Where(f => f.Status != FindingStatus.VerifiedClosed).Select(f => new OpenFinding(f.Id, f.ServiceId))],
                covered.ToDictionary(c => c.Step, c => (closed.Contains(c.Key), newest.GetValueOrDefault(c.Key))));
        });
    }

    /// <summary>What a version called the rule. Read without the checks of today, which a version from before them may not pass.</summary>
    private static string? TitleIn(PolicyVersion version, string key)
    {
        try { return JsonSerializer.Deserialize<PolicyRuleSet>(version.RulesJson, PolicyRuleSet.Json)?.Rules.FirstOrDefault(r => r.Key == key)?.Title; }
        catch (JsonException) { return null; }
    }

    /// <summary>COVE's record of each day, newest first, and whether every server address was quantum-safe that day.</summary>
    private async Task<List<(DateOnly Day, bool Met)>> DaysAsync(CancellationToken ct) =>
        [.. (await db.CapabilityDays.AsNoTracking().OrderByDescending(d => d.Day).Take(3660).ToListAsync(ct)).Select(d =>
            (d.Day, d.TlsOffered + d.SshOffered > 0 && d.TlsNegative + d.TlsConflicting + d.TlsUntested + d.SshNegative + d.SshConflicting + d.SshUntested == 0))];
}
