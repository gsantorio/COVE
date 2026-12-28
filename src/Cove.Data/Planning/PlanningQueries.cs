using System.Globalization;
using System.Text.Json;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

public sealed record FactDto(Guid Id, string Kind, string SubjectType, string SubjectKey, string? Product, string? Release, IReadOnlyDictionary<string, string> Attributes,
    DateOnly? ValidFrom, DateOnly? ValidTo, string? Reference, string EvidenceState, DateTimeOffset? ObservedAt, Guid? SystemId, Guid? ServiceId, Guid? SegmentId, Guid? AssetId, string? UnresolvedReason);
public sealed record FactFilter(string? Kind, string? SubjectType, string? SubjectKey, string? Product, Guid? ServiceId, Guid? SystemId, Guid? AssetId, bool UnresolvedOnly = false)
{
    /// <summary>Only facts about these assets, applied before the list is cut.</summary>
    public IReadOnlyCollection<Guid>? AssetIds { get; init; }
}

/// <param name="Source">Where the value comes from: "designation" (an owner's statement), "inventory" (the CMDB record) or null when nobody stated it.</param>
public sealed record StatedValue(string? Value, string? Source);
public sealed record DesignationDto(string SubjectKind, Guid SubjectId, string Name, StatedValue HighValue, StatedValue Mission, StatedValue Environment, StatedValue Impact, StatedValue SensitivityEndDate, IReadOnlyList<string> Missing);
public sealed record DesignationFilter(string? HighValue, string? Mission, string? Environment, string? Impact, DateOnly? SensitivityEndsAfter, DateOnly? SensitivityEndsBefore);

public sealed record ObligationDto(Guid Id, string Key, int Version, string Title, string? Description, string Status, string? Authority, string? ContractBasis, DateOnly? EffectiveFrom, DateOnly? EffectiveTo,
    bool Fictional, string CreatedBy, DateTimeOffset CreatedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt, string? ApprovalReference, string RowVersion);
public sealed record ObligationScopeDto(Guid Id, string ObligationKey, string SubjectKind, Guid SubjectId, string SubjectName, string Status, string ProposedBy, DateTimeOffset ProposedAt, string? DecidedBy, DateTimeOffset? DecidedAt, string? Reason, string Version);
public sealed record ObligationsDto(IReadOnlyList<ObligationDto> Items, IReadOnlyList<ObligationScopeDto> Scope, int Pending, int Confirmed, int NotApplicable);

public sealed record AssignmentDto(Guid Id, string Responsibility, string? OwnerName, string? OwnerReference, string? SupportGroup, string? EscalationContact, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo, string? AssignedBy, string? Reason, bool FromSource);

public sealed record SegmentResponsibilityDto(Guid SegmentId, int Sequence, string Name, IReadOnlyList<FactDto> Customer, IReadOnlyList<FactDto> Provider, bool Complete);
public sealed record ServiceResponsibilitiesDto(Guid ServiceId, string ServiceName, bool Complete, IReadOnlyList<SegmentResponsibilityDto> Segments);

public sealed record TrainingPersonDto(string Person, IReadOnlyList<string> Roles, IReadOnlyList<string> Required, IReadOnlyList<string> Completed, IReadOnlyList<string> Missing);
public sealed record TrainingDto(int People, int WithMissingCourses, IReadOnlyList<TrainingPersonDto> Items, IReadOnlyList<string> RolesWithoutRequirements);

public sealed record LifecycleDto(string Product, string? Release, int Devices, IReadOnlyList<string> EvidenceStates, string? Edition, string? Maintainer, string? ReleaseDate, string? EndOfSupportDate, string? EndOfLifeDate,
    string? SupportCommitment, bool LifecycleKnown, bool SupportCommitmentKnown, bool Deployed);

/// <param name="MarginDays">Days the data must stay protected after the earliest date a replacement could be in place. Null when an input is missing.</param>
public sealed record ExposureDto(Guid FactId, string SubjectKind, string SubjectName, Guid? SystemId, Guid? ServiceId, string? DataSet, DateOnly? ProtectUntil, string? ExposedPath, int? ReplacementLeadDays,
    DateOnly? EarliestReplacement, int? MarginDays, bool? LongLivedExposure, IReadOnlyList<string> MissingInputs,
    string ThreatState = ThreatExposure.CannotSay, bool? SecretAfterThreat = null, int? ExposedMonths = null, int? ExposedDays = null, IReadOnlyList<string>? ThreatMissing = null);
/// <param name="Date">Null when the date was taken away.</param>
public sealed record ThreatDateDto(DateOnly? Date, bool YearOnly, string? Basis, string SetBy, DateTimeOffset SetAt);
/// <param name="Version">State it when changing the date. 0 when none was ever set.</param>
public sealed record ThreatDatesDto(ThreatDateDto? Current, int Version, IReadOnlyList<ThreatDateDto> History);
/// <summary>Systems, each counted once: exposed when any of its data is, otherwise "cannot say" when any of its data is.</summary>
/// <param name="NotStated">Systems in inventory for which nobody stated how long any data must stay secret. They are in no other count.</param>
public sealed record ExposureSummaryDto(int Systems, int Exposed, int Safe, int CannotSay, int NotStated, int? LongestMonths, int? LongestDays);
/// <param name="ThreatDate">The date in force at <paramref name="KnownAt"/>. Null when none was set then.</param>
/// <param name="DetailHidden">True for a reader of totals: no data set, no path, and no name that the inventory of systems and services would not show.</param>
public sealed record ExposuresDto(IReadOnlyList<ExposureDto> Items, int Total, ThreatDateDto? ThreatDate, DateTimeOffset KnownAt, ExposureSummaryDto Summary, bool DetailHidden = false);

/// <param name="Late">Still open, and expected after its target date or after the deadline of a policy rule it serves.</param>
/// <param name="LateBecause">What sets the date of a late milestone, in one sentence: another milestone, a supplier or notice, its own forecast, or the policy deadline. Null when it is not late.</param>
public sealed record MilestoneDto(Guid Id, string Key, string Title, string Track, Guid? ServiceId, string? ServiceName, string? OwnerName, DateOnly TargetDate, DateOnly ForecastDate, DateOnly EarliestDate, int SlipDays,
    int DurationDays, string Status, DateOnly? CompletedOn, string? DrivenBy, IReadOnlyList<string> Prerequisites, string Version,
    IReadOnlyList<string>? Warnings = null, MilestoneCompletionDto? Completion = null, bool Late = false,
    string? LateBecause = null);
/// <param name="Evidence">supported, partial, contradicted or none. A person marking the work done never counts as evidence.</param>
/// <param name="Gaps">What is not shown, segment by segment.</param>
public sealed record MilestoneCompletionDto(string? MarkedBy, DateTimeOffset? MarkedAt, string Evidence, string Statement, IReadOnlyList<string> Gaps);
public sealed record TrackDto(string Track, int Milestones, int Late, DateOnly? LastTargetDate, DateOnly? LastEarliestDate);
/// <param name="AsOf">The day "late" is counted from.</param>
public sealed record ScheduleDto(IReadOnlyList<MilestoneDto> Milestones, IReadOnlyList<TrackDto> Tracks, DateOnly? AsOf = null);
public sealed record SlipEffectDto(string Key, string Title, string? OwnerName, DateOnly TargetDate, DateOnly EarliestBefore, DateOnly EarliestAfter, int MovedDays, bool LateAfter);

public sealed record UpgradeConsumerDto(Guid ServiceId, string ServiceName, DateTimeOffset? WindowStart, DateTimeOffset? WindowEnd, string? OwnerName, string? Note);
public sealed record WindowConflictDto(string ServiceA, string ServiceB, string Detail);
/// <param name="EarliestDate">The first day that notice and promised releases allow. Null when nothing is stated, or the upgrade is over.</param>
public sealed record UpgradeDto(Guid Id, string Key, string Title, string? Product, string? TargetRelease, string? OwnerName, string Status, IReadOnlyList<UpgradeConsumerDto> Consumers,
    DateTimeOffset? CommonWindowStart, DateTimeOffset? CommonWindowEnd, IReadOnlyList<WindowConflictDto> Conflicts, IReadOnlyList<string> ConsumersWithoutWindow,
    IReadOnlyList<string>? Warnings = null, DateOnly? EarliestDate = null);

public sealed record BudgetLineDto(Guid Id, string Key, string Period, string Category, string Description, decimal? Hours, decimal? Rate, decimal Amount, string Currency, string? MilestoneKey, string? UpgradeKey,
    Guid? ServiceId, string? ServiceName, string? Basis, bool Withdrawn);
public sealed record BudgetPeriodDto(string Period, string Currency, decimal Labour, decimal Purchases, decimal Total, decimal Hours);
/// <param name="Shared">Cost of shared upgrades this service consumes. Shown for information; it is in the site total once and is not added to any service.</param>
public sealed record BudgetServiceDto(Guid ServiceId, string ServiceName, string Currency, decimal Direct, decimal Shared);
public sealed record BudgetDto(IReadOnlyList<BudgetLineDto> Lines, IReadOnlyList<BudgetPeriodDto> Periods, IReadOnlyList<BudgetPeriodDto> Totals, IReadOnlyList<BudgetServiceDto> Services);

public sealed record BuildDependencyDto(Guid FactId, string? Product, string? Release, string? ArtifactDigest, string? DependencyName, string? DependencyVersion, string? DependencyDigest, string? DependencyType,
    int DeployedOn, IReadOnlyList<string> Assets, string? UnmatchedReason);
public sealed record InstalledSoftwareDto(Guid FactId, Guid? AssetId, string Device, string? Category, string? Product, string? Release, string? Provider, string? LastInventoryAt, string EvidenceState, string RuntimeUse);

public sealed class PlanningQueries(CoveDbContext db, TimeProvider clock, WorkQueries work)
{
    private static string Hex(uint v) => Policy.WorkflowService.Version(v);
    private static IReadOnlyDictionary<string, string> Attributes(string json) => JsonSerializer.Deserialize<SortedDictionary<string, string>>(json, Canonical.Json) ?? [];
    private static FactDto Dto(EvidenceFact f) => new(f.Id, f.FactKind, f.SubjectType, f.SubjectKey, f.Product, f.Release, Attributes(f.AttributesJson), f.ValidFrom, f.ValidTo, f.Reference, f.EvidenceState, f.ObservedAt,
        f.SystemId, f.ServiceId, f.ServiceSegmentId, f.AssetId, f.UnresolvedReason);
    private static DateOnly? Date(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    /// <summary>The day data stops being secret: the date an owner stated, or so many years from the day the statement starts.</summary>
    internal static DateOnly? SecretUntil(string? until, string? years, DateOnly? from, DateOnly asOf) => Date(until) ?? (Int(years) is { } n ? (from ?? asOf).AddYears(n) : null);
    private static int? Int(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;

    // ---------- Facts ----------

    public async Task<List<FactDto>> FactsAsync(FactFilter filter, int limit, CancellationToken ct)
    {
        // What a sign-in file states has a list of its own (IdentityQueries). What tools found in certificate stores belongs to the certificates page.
        var q = db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind != FactKinds.IdentitySignatures && f.FactKind != FactKinds.InstalledCertificate);
        if (filter.Kind is { } kind) q = q.Where(f => f.FactKind == kind);
        if (filter.SubjectType is { } type) q = q.Where(f => f.SubjectType == type);
        if (filter.SubjectKey is { } key) q = q.Where(f => f.SubjectKey == key);
        if (filter.Product is { } product) q = q.Where(f => f.Product == product);
        if (filter.ServiceId is { } service) q = q.Where(f => f.ServiceId == service);
        if (filter.SystemId is { } system) q = q.Where(f => f.SystemId == system);
        if (filter.AssetId is { } asset) q = q.Where(f => f.AssetId == asset);
        if (filter.AssetIds is { } assets) q = q.Where(f => f.AssetId != null && assets.Contains(f.AssetId.Value));
        if (filter.UnresolvedOnly) q = q.Where(f => f.UnresolvedReason != null);
        return [.. (await q.OrderBy(f => f.FactKind).ThenBy(f => f.SubjectKey).ThenBy(f => f.Product).ThenBy(f => f.Release).ThenBy(f => f.NativeKey).Take(limit).ToListAsync(ct)).Select(Dto)];
    }

    /// <summary>The most facts of one kind a page or a report reads. A list this long may have been cut.</summary>
    public const int MaxFacts = 20_000;

    private async Task<List<FactDto>> KindAsync(string kind, CancellationToken ct) => await FactsAsync(new FactFilter(kind, null, null, null, null, null, null), MaxFacts, ct);

    // ---------- Designation (FR-03) ----------

    /// <summary>
    /// Each attribute is filtered on its own. A subject whose value nobody stated never matches a filter on that value;
    /// it is listed with the attribute named as missing when no filter is applied to it.
    /// </summary>
    public async Task<List<DesignationDto>> DesignationsAsync(DesignationFilter filter, CancellationToken ct)
    {
        var facts = (await KindAsync(FactKinds.Designation, ct)).Where(f => f.SystemId != null || f.ServiceId != null).ToList();
        var bySystem = facts.Where(f => f.SystemId != null).GroupBy(f => f.SystemId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).First());
        var byService = facts.Where(f => f.ServiceId != null && f.SystemId == null).GroupBy(f => f.ServiceId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).First());
        var rows = new List<DesignationDto>();
        static StatedValue Pick(FactDto? fact, string attribute, string? inventory) =>
            fact is not null && fact.Attributes.TryGetValue(attribute, out var stated) ? new(stated, "designation") : inventory is not null ? new(inventory, "inventory") : new(null, null);
        static DesignationDto Row(string kind, Guid id, string name, FactDto? fact, bool? highValue, string? environment, string? impact, DateOnly? end)
        {
            var values = new[]
            {
                Pick(fact, "highValue", highValue is null ? null : highValue.Value ? "true" : "false"), Pick(fact, "mission", null), Pick(fact, "environment", environment), Pick(fact, "impact", impact),
                Pick(fact, "sensitivityEndDate", end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            };
            string[] names = ["highValue", "mission", "environment", "impact", "sensitivityEndDate"];
            return new(kind, id, name, values[0], values[1], values[2], values[3], values[4], [.. names.Where((_, i) => values[i].Value is null)]);
        }
        foreach (var s in await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).ToListAsync(ct))
            rows.Add(Row("system", s.Id, s.Name, bySystem.GetValueOrDefault(s.Id), s.HighValue, s.Environment, null, s.DataSensitivityEndDate));
        foreach (var s in await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).ToListAsync(ct))
            rows.Add(Row("service", s.Id, s.Name, byService.GetValueOrDefault(s.Id), null, s.Environment, s.BusinessImpact, null));
        static bool Is(StatedValue v, string? wanted) => wanted is null || string.Equals(v.Value, wanted, StringComparison.OrdinalIgnoreCase);
        return [.. rows.Where(r => Is(r.HighValue, filter.HighValue) && Is(r.Mission, filter.Mission) && Is(r.Environment, filter.Environment) && Is(r.Impact, filter.Impact)
            && (filter.SensitivityEndsAfter is not { } after || Date(r.SensitivityEndDate.Value) is { } a && a > after)
            && (filter.SensitivityEndsBefore is not { } before || Date(r.SensitivityEndDate.Value) is { } b && b < before))];
    }

    // ---------- Obligations (FR-02) ----------

    public async Task<ObligationsDto> ObligationsAsync(CancellationToken ct)
    {
        var items = await db.Obligations.AsNoTracking().OrderBy(o => o.Key).ThenByDescending(o => o.Version).ToListAsync(ct);
        var scopes = await db.ObligationScopes.AsNoTracking().OrderBy(s => s.ObligationKey).ThenBy(s => s.ProposedAt).ToListAsync(ct);
        var systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var scope = scopes.Select(s => new ObligationScopeDto(s.Id, s.ObligationKey, s.SubjectKind, s.SubjectId, (s.SubjectKind == "system" ? systems : services).GetValueOrDefault(s.SubjectId, "(no longer in inventory)"),
            s.Status, s.ProposedBy, s.ProposedAt, s.DecidedBy, s.DecidedAt, s.Reason, Hex(s.RowVersion))).ToList();
        return new([.. items.Select(o => new ObligationDto(o.Id, o.Key, o.Version, o.Title, o.Description, o.Status, o.Authority, o.ContractBasis, o.EffectiveFrom, o.EffectiveTo, o.Fictional, o.CreatedBy, o.CreatedAt,
            o.ApprovedBy, o.ApprovedAt, o.ApprovalReference, Hex(o.RowVersion)))], scope, scope.Count(s => s.Status == "pending"), scope.Count(s => s.Status == "confirmed"), scope.Count(s => s.Status == "notApplicable"));
    }

    // ---------- Responsibility (FR-05, FR-28) ----------

    public async Task<List<AssignmentDto>> AssignmentsAsync(string subjectKind, Guid subjectId, CancellationToken ct) =>
        [.. (await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == subjectKind && o.SubjectId == subjectId).OrderBy(o => o.Responsibility).ThenByDescending(o => o.EffectiveFrom).ToListAsync(ct))
            .Select(o => new AssignmentDto(o.Id, o.Responsibility, o.OwnerName, o.OwnerReference, o.SupportGroup, o.EscalationContact, o.EffectiveFrom, o.EffectiveTo, o.AssignedBy, o.Reason, o.AssignedBy is null))];

    public async Task<ServiceResponsibilitiesDto> SegmentResponsibilitiesAsync(Guid serviceId, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId, ct) ?? throw Policy.WorkflowException.NotFound("Service");
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.ServiceId == serviceId && s.RetiredAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        var facts = (await KindAsync(FactKinds.SegmentResponsibility, ct)).Where(f => f.ServiceId == serviceId && f.SegmentId != null).ToLookup(f => f.SegmentId!.Value);
        var rows = segments.Select(s =>
        {
            List<FactDto> Party(string party) => [.. facts[s.Id].Where(f => f.Attributes.TryGetValue("party", out var p) && p == party)];
            var (customer, provider) = (Party("customer"), Party("provider"));
            return new SegmentResponsibilityDto(s.Id, s.Sequence, s.Name, customer, provider, customer.Count > 0 && provider.Count > 0);
        }).ToList();
        return new(service.Id, service.Name, rows.Count > 0 && rows.All(r => r.Complete), rows);
    }

    // ---------- Training (FR-06) ----------

    public async Task<TrainingDto> TrainingAsync(CancellationToken ct)
    {
        var roles = (await KindAsync(FactKinds.RoleAssignment, ct)).Where(f => f.Attributes.ContainsKey("role")).ToLookup(f => f.SubjectKey, f => f.Attributes["role"], StringComparer.OrdinalIgnoreCase);
        var required = (await KindAsync(FactKinds.TrainingRequirement, ct)).Where(f => f.Attributes.ContainsKey("course")).ToLookup(f => f.SubjectKey, f => f.Attributes["course"], StringComparer.OrdinalIgnoreCase);
        var attended = (await KindAsync(FactKinds.TrainingAttendance, ct)).Where(f => f.Attributes.ContainsKey("course") && f.Attributes.ContainsKey("completedOn"))
            .ToLookup(f => f.SubjectKey, f => f.Attributes["course"], StringComparer.OrdinalIgnoreCase);
        var people = roles.Select(g => g.Key).Concat(attended.Select(g => g.Key)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var items = people.Select(person =>
        {
            var held = roles[person].Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            var need = held.SelectMany(r => required[r]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            var have = attended[person].Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            return new TrainingPersonDto(person, held, need, have, [.. need.Where(c => !have.Contains(c, StringComparer.OrdinalIgnoreCase))]);
        }).ToList();
        var noRequirement = roles.SelectMany(g => g).Distinct(StringComparer.OrdinalIgnoreCase).Where(r => !required[r].Any()).Order(StringComparer.Ordinal).ToList();
        return new(items.Count, items.Count(i => i.Missing.Count > 0), items, noRequirement);
    }

    // ---------- Lifecycle (FR-25) ----------

    /// <summary>Editions in use and what is known about their support. A commitment nobody stated is reported as unknown, never as none.</summary>
    public async Task<List<LifecycleDto>> LifecycleAsync(CancellationToken ct)
    {
        // Counted in the database: software inventory is one row for each product on each device. Its text columns compare whatever the letter case.
        var installs = db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null).Select(d => new { d.Product, d.Release, Device = d.AssetNativeKey, d.EvidenceState })
            .Concat(db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall && f.Product != null).Select(f => new { Product = f.Product!, f.Release, Device = f.SubjectKey, f.EvidenceState }));
        static (string, string?) Edition(string product, string? release) => (product.ToLowerInvariant(), release?.ToLowerInvariant());
        var deployed = await installs.GroupBy(d => new { d.Product, d.Release }).Select(g => new { g.Key.Product, g.Key.Release, Devices = g.Select(d => d.Device).Distinct().Count() }).ToListAsync(ct);
        var states = (await installs.Select(d => new { d.Product, d.Release, d.EvidenceState }).Distinct().ToListAsync(ct)).ToLookup(d => Edition(d.Product, d.Release), d => d.EvidenceState);
        var lifecycle = (await KindAsync(FactKinds.ProductLifecycle, ct)).Where(f => f.Product != null).GroupBy(f => Edition(f.Product!, f.Release))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).First());
        var rows = deployed.Select(d =>
        {
            lifecycle.Remove(Edition(d.Product, d.Release), out var l);
            return Row(d.Product, d.Release, d.Devices, [.. states[Edition(d.Product, d.Release)].Distinct().Order(StringComparer.Ordinal)], l, true);
        }).ToList();
        rows.AddRange(lifecycle.Values.Select(l => Row(l.Product!, l.Release, 0, [], l, false)));
        return [.. rows.OrderBy(r => r.Product, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Release, StringComparer.OrdinalIgnoreCase)];

        static LifecycleDto Row(string product, string? release, int devices, IReadOnlyList<string> states, FactDto? l, bool isDeployed)
        {
            string? A(string name) => l is not null && l.Attributes.TryGetValue(name, out var v) ? v : null;
            return new(product, release, devices, states, A("edition"), A("maintainer"), A("releaseDate"), A("endOfSupportDate"), A("endOfLifeDate"), A("supportCommitment"), l is not null, A("supportCommitment") is not null, isDeployed);
        }
    }

    // ---------- Exposure (FR-22) ----------

    /// <summary>
    /// Sets how long data must stay protected against how soon a replacement could be in place, for data on an exposed path, and
    /// against the site's threat date when somebody set one. COVE never assumes a date of its own: a missing input is named.
    /// </summary>
    /// <param name="knownAt">Picks the threat date in force then; null means now. Statements and lead times keep no past values, so they are today's.</param>
    /// <param name="detail">False for a reader who may see systems and dates, and no single record. See <see cref="ExposuresDto"/>.</param>
    public async Task<ExposuresDto> ExposureAsync(DateOnly asOf, DateTimeOffset? knownAt, CancellationToken ct, bool detail = true)
    {
        var at = knownAt ?? clock.GetUtcNow();
        var threat = await ThreatDateAsync(db, at, ct);
        var systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => new { s.Name, s.RetiredAt, s.SystemClass }, ct);
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => new { s.Name, s.SystemId, s.RetiredAt }, ct);
        var rows = (await KindAsync(FactKinds.DataLifetime, ct)).Select(f =>
        {
            string? A(string name) => f.Attributes.TryGetValue(name, out var v) ? v : null;
            var until = SecretUntil(A("protectUntil"), A("protectYears"), f.ValidFrom, asOf);
            var lead = Int(A("replacementLeadDays"));
            var path = A("exposedPath");
            var missing = new List<string>();
            if (until is null) missing.Add("protectUntil or protectYears");
            if (path is null) missing.Add("exposedPath");
            if (lead is null) missing.Add("replacementLeadDays");
            if (f.UnresolvedReason is not null) missing.Add("subject: " + f.UnresolvedReason);
            DateOnly? earliest = lead is { } l ? asOf.AddDays(l) : null;
            int? margin = until is { } u && earliest is { } e ? u.DayNumber - e.DayNumber : null;
            bool? longLived = margin is null || path is null ? null : path != "none" && margin > 0;
            var (service, system) = (f.ServiceId is { } sv ? services.GetValueOrDefault(sv) : null, f.SystemId is { } sy ? systems.GetValueOrDefault(sy) : null);
            var name = service?.Name ?? system?.Name ?? f.SubjectKey;
            var verdict = ThreatExposure.Judge(threat?.Date, until, earliest, path);
            // Two services of one system are one system.
            var counted = (service?.SystemId ?? f.SystemId ?? f.ServiceId)?.ToString() ?? "name:" + f.SubjectKey.ToUpperInvariant();
            if (!detail)
            {
                var listed = service is not null ? service.RetiredAt is null : system is { RetiredAt: null } && system.SystemClass != Pipeline.TrafficDiscovery.OutsideClass;
                if (!listed) name = NotNamed;
                if (f.UnresolvedReason is not null) missing[^1] = "subject";
            }
            return (System: counted, Row: new ExposureDto(f.Id, f.SubjectType, name, f.SystemId, f.ServiceId, detail ? A("dataSet") : null, until, detail || path == "none" ? path : null, lead, earliest, margin, longLived, missing,
                verdict.State, verdict.SecretAfterThreat, verdict.Months, verdict.Days, verdict.Missing));
        }).ToList();
        var states = rows.GroupBy(r => r.System, r => r.Row.ThreatState).ToDictionary(g => g.Key,
            g => g.Contains(ThreatExposure.Exposed) ? ThreatExposure.Exposed : g.Contains(ThreatExposure.CannotSay) ? ThreatExposure.CannotSay : ThreatExposure.Safe);
        int Count(string state) => states.Values.Count(s => s == state);
        // One threat date applies to every row, so the most days is also the most months.
        var longest = rows.Select(r => r.Row).Where(r => r.ThreatState == ThreatExposure.Exposed).MaxBy(r => r.ExposedDays);
        var summary = new ExposureSummaryDto(states.Count, Count(ThreatExposure.Exposed), Count(ThreatExposure.Safe), Count(ThreatExposure.CannotSay),
            systems.Count(s => s.Value.RetiredAt is null && !states.ContainsKey(s.Key.ToString())), longest?.ExposedMonths, longest?.ExposedDays);
        List<ExposureDto> items = [.. rows.Select(r => r.Row)
            .OrderBy(e => threat is null ? 0 : e.ThreatState switch { ThreatExposure.Exposed => 0, ThreatExposure.CannotSay => 1, _ => 2 }).ThenByDescending(e => e.ExposedDays ?? 0)
            .ThenBy(e => e.LongLivedExposure switch { true => 0, null => 1, false => 2 }).ThenByDescending(e => e.MarginDays ?? int.MinValue).ThenBy(e => e.SubjectName, StringComparer.OrdinalIgnoreCase)];
        return new(items, items.Count, threat, at, summary, !detail);
    }

    /// <summary>In place of a name the reader's role does not show anywhere else: a machine, a retired system, or text that matched nothing.</summary>
    public const string NotNamed = "Not named for your role";

    private static ThreatDateDto Dto(ThreatDate t) => new(t.Date, t.YearOnly, t.Basis, t.SetBy, t.SetAt);

    /// <summary>The threat date in force at a moment, or null when none was. Rows are only ever added, so the past can be read.</summary>
    public static async Task<ThreatDateDto?> ThreatDateAsync(CoveDbContext db, DateTimeOffset at, CancellationToken ct) =>
        await db.ThreatDates.AsNoTracking().Where(t => t.SetAt <= at).OrderByDescending(t => t.Number).FirstOrDefaultAsync(ct) is { Date: not null } t ? Dto(t) : null;

    public async Task<ThreatDatesDto> ThreatDatesAsync(CancellationToken ct)
    {
        var rows = await db.ThreatDates.AsNoTracking().OrderByDescending(t => t.Number).Take(100).ToListAsync(ct);
        return new(rows is [{ Date: not null } current, ..] ? Dto(current) : null, rows.FirstOrDefault()?.Number ?? 0, [.. rows.Select(Dto)]);
    }

    // ---------- Installed software and build dependencies (FR-09, FR-10) ----------

    /// <summary>Software inventory says for the devices that carry a service's segments. Installed is all it says: use at run time is established only by observation.</summary>
    public async Task<List<InstalledSoftwareDto>> InstalledSoftwareAsync(Guid? serviceId, CancellationToken ct)
    {
        // The service is chosen before the list is cut.
        var assets = serviceId is { } id ? await ServiceConstraints.AssetsOnPathAsync(db, id, ct) : null;
        var facts = await FactsAsync(new FactFilter(FactKinds.SoftwareInstall, null, null, null, null, null, null) { AssetIds = assets }, MaxFacts, ct);
        return [.. facts.Select(f => new InstalledSoftwareDto(f.Id, f.AssetId, f.SubjectKey, f.Attributes.GetValueOrDefault("category"), f.Product, f.Release, f.Attributes.GetValueOrDefault("provider"),
            f.Attributes.GetValueOrDefault("lastInventoryAt"), f.EvidenceState, "notEstablished"))];
    }

    public async Task<List<BuildDependencyDto>> BuildDependenciesAsync(CancellationToken ct)
    {
        var deployments = (await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && d.ArtifactDigest != null).Select(d => new { d.ArtifactDigest, d.AssetNativeKey, d.AssetId }).ToListAsync(ct)).ToLookup(d => d.ArtifactDigest!, StringComparer.OrdinalIgnoreCase);
        var names = await db.Assets.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        return [.. (await KindAsync(FactKinds.BuildDependency, ct)).Select(f =>
        {
            var digest = f.Attributes.GetValueOrDefault("artifactDigest");
            var on = digest is null ? [] : deployments[digest].Select(d => d.AssetId is { } a ? names.GetValueOrDefault(a, d.AssetNativeKey) : d.AssetNativeKey).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
            return new BuildDependencyDto(f.Id, f.Product, f.Release, digest, f.Attributes.GetValueOrDefault("dependencyName"), f.Attributes.GetValueOrDefault("dependencyVersion"), f.Attributes.GetValueOrDefault("dependencyDigest"),
                f.Attributes.GetValueOrDefault("dependencyType"), on.Count, on, digest is null ? "The fact states no artifact digest." : on.Count == 0 ? "No deployed release in this site has this digest." : null);
        })];
    }

    // ---------- Schedule (FR-27, FR-32) ----------

    private static List<MilestoneDto> Compute(List<Milestone> milestones, List<MilestoneLink> links, Dictionary<Guid, string> services, ILookup<Guid, ServiceConstraintDto> constraints)
    {
        var keys = milestones.ToDictionary(m => m.Id, m => m.Key);
        var edges = links.Where(l => keys.ContainsKey(l.PrerequisiteId) && keys.ContainsKey(l.DependentId)).Select(l => new PlanSchedule.Edge(keys[l.PrerequisiteId], keys[l.DependentId], l.LagDays)).ToList();
        var computed = PlanSchedule.Compute(milestones.Select(m => new PlanSchedule.Item(m.Key, m.ForecastDate, m.DurationDays, m.Status, m.CompletedOn,
            ServiceConstraints.NotBefore(Limits(constraints, m.ServiceId, m.Track), DateChecks.Purpose(m.Track)))), edges);
        var prerequisites = edges.ToLookup(e => e.Dependent, e => e.Prerequisite);
        return [.. milestones.Select(m => new MilestoneDto(m.Id, m.Key, m.Title, m.Track, m.ServiceId, m.ServiceId is { } s ? services.GetValueOrDefault(s) : null, m.OwnerName, m.TargetDate, m.ForecastDate,
            computed[m.Key].EarliestDate, computed[m.Key].EarliestDate.DayNumber - m.TargetDate.DayNumber, m.DurationDays, m.Status, m.CompletedOn, computed[m.Key].DrivenBy,
            [.. prerequisites[m.Key].Order(StringComparer.Ordinal)], Hex(m.RowVersion))).OrderBy(m => m.EarliestDate).ThenBy(m => m.Key, StringComparer.Ordinal)];
    }

    /// <summary>What suppliers and owners say about the products of a milestone's service. Work on the "other" track is not about one product.</summary>
    private static IEnumerable<ServiceConstraintDto> Limits(ILookup<Guid, ServiceConstraintDto> constraints, Guid? serviceId, string track) => serviceId is { } s && track != "other" ? constraints[s] : [];

    private async Task<ILookup<Guid, ServiceConstraintDto>> ConstraintsForAsync(List<Milestone> milestones, DateOnly today, CancellationToken ct) =>
        (milestones.Any(m => m.Status is "planned" or "inProgress" && m.ServiceId != null) ? await ServiceConstraints.LoadAsync(db, today, ct) : []).ToLookup(c => c.ServiceId);

    public async Task<ScheduleDto> ScheduleAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var milestones = await db.Milestones.AsNoTracking().ToListAsync(ct);
        var constraints = await ConstraintsForAsync(milestones, today, ct);
        var computed = Compute(milestones, await db.MilestoneLinks.AsNoTracking().ToListAsync(ct), await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct), constraints);
        var rules = (await db.PolicyVersions.AsNoTracking().Where(v => v.Status == "active").Select(v => v.RulesJson).ToListAsync(ct)).SelectMany(r => PolicyRuleSet.Parse(r).Rules).Where(r => r.Deadline != null).ToList();
        var completions = await CompletionsAsync([.. computed.Where(m => m.Status == "done")], ct);
        var byKey = computed.ToDictionary(m => m.Key, StringComparer.Ordinal);
        var rows = computed.Select(m =>
        {
            if (!Open(m)) return m with { Warnings = [], Completion = completions.GetValueOrDefault(m.Id) };
            var purpose = DateChecks.Purpose(m.Track);
            // A milestone serves a rule only when it names the service and the purpose the rule is about.
            var deadline = purpose is null || m.ServiceName is null ? null : rules.Where(r => r.Purpose == purpose && (r.Scope.Services is null || r.Scope.Services.Contains(m.ServiceName, StringComparer.OrdinalIgnoreCase))).Min(r => r.Deadline);
            var late = m.EarliestDate > m.TargetDate || m.EarliestDate > deadline || m.TargetDate > deadline;
            return m with
            {
                Late = late,
                LateBecause = !late ? null : m.TargetDate > deadline && m.EarliestDate <= m.TargetDate ? $"The policy deadline is {DateChecks.D(deadline.Value)}, before the due date."
                    : m.DrivenBy is { } first ? $"Waits for {byKey[first].Title}, {DateChecks.D(byKey[first].EarliestDate)} at the earliest."
                    : (m.EarliestDate > m.ForecastDate ? ServiceConstraints.Sets(Limits(constraints, m.ServiceId, m.Track), purpose, m.EarliestDate) : null) ?? $"The forecast is {DateChecks.D(m.ForecastDate)}.",
                Warnings = [.. DateChecks.Milestone(today, m.TargetDate, m.EarliestDate, m.DurationDays, m.Status == "inProgress", deadline), .. ServiceConstraints.TooLateFor(Limits(constraints, m.ServiceId, m.Track), purpose, m.TargetDate)],
            };
        }).ToList();
        // Each track has its own schedule; they are reported side by side and never folded into one date.
        return new(rows, [.. PlanningService.Tracks.Select(t =>
        {
            var live = rows.Where(r => r.Track == t && r.Status != "cancelled").ToList();
            return new TrackDto(t, live.Count, live.Count(r => r.Late), live.Count == 0 ? null : live.Max(r => r.TargetDate), live.Count == 0 ? null : live.Max(r => r.EarliestDate));
        })], today);
    }

    private static bool Open(MilestoneDto m) => m.Status is "planned" or "inProgress";

    /// <summary>
    /// Who marked each milestone done, and whether the evidence shows it. The evidence is the current policy result of every segment
    /// of the milestone's service for the purpose of its track. Work that COVE has no check for is said to have no evidence.
    /// </summary>
    private async Task<Dictionary<Guid, MilestoneCompletionDto>> CompletionsAsync(List<MilestoneDto> done, CancellationToken ct)
    {
        if (done.Count == 0) return [];
        var keys = done.Select(m => m.Key).ToList();
        var marks = (await db.PlanChanges.AsNoTracking().Where(c => c.SubjectKind == "milestone" && c.Field == "status" && c.NewValue == "done" && keys.Contains(c.SubjectKey)).ToListAsync(ct))
            .GroupBy(c => c.SubjectKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.MaxBy(c => c.ChangedAt)!, StringComparer.Ordinal);
        var serviceIds = done.Where(m => m.ServiceId != null).Select(m => m.ServiceId!.Value).Distinct().ToList();
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null && serviceIds.Contains(s.ServiceId.Value)).OrderBy(s => s.Sequence).ToListAsync(ct);
        var ids = segments.Select(s => s.Id).ToList();
        var seen = (await db.Flows.AsNoTracking().Where(f => f.SegmentId != null && ids.Contains(f.SegmentId.Value)).Select(f => f.SegmentId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var findings = (await db.Findings.AsNoTracking().Where(f => f.SegmentId != null && ids.Contains(f.SegmentId.Value)).ToListAsync(ct)).ToLookup(f => f.SegmentId!.Value);
        var active = await db.PolicyVersions.AsNoTracking().Where(v => v.Status == "active").Select(v => v.Id).ToListAsync(ct);
        var checks = (await db.Assessments.AsNoTracking().Where(a => !a.Simulated && a.SegmentId != null && ids.Contains(a.SegmentId.Value) && active.Contains(a.PolicyVersionId))
            .GroupBy(a => new { a.SegmentId, a.Purpose, a.RuleKey, a.PolicyVersionId })
            .Select(g => g.OrderByDescending(a => a.CreatedAt).Select(a => new { SegmentId = a.SegmentId!.Value, a.Purpose, a.SubjectKey, a.Result }).First()).ToListAsync(ct)).ToLookup(a => a.SegmentId);
        var parties = (await KindAsync(FactKinds.SegmentResponsibility, ct)).Where(f => f.SegmentId != null).ToLookup(f => f.SegmentId!.Value, f => f.Attributes.GetValueOrDefault("party"));

        return done.ToDictionary(m => m.Id, m =>
        {
            var mark = marks.GetValueOrDefault(m.Key);
            string[] purposes = m.Track == "serviceClosure" ? [CryptoFunction.KeyEstablishment, CryptoFunction.HandshakeAuthentication] : DateChecks.Purpose(m.Track) is { } p ? [p] : [];
            var path = segments.Where(s => s.ServiceId == m.ServiceId).ToList();
            var (gaps, shown, contradicted) = (new List<string>(), new List<string>(), false);
            if (m.ServiceId is null) gaps.Add("It is not tied to a service, so there is nothing to check it against.");
            else if (purposes.Length == 0) gaps.Add("No check covers this kind of work.");
            else if (path.Count == 0) gaps.Add("No segment is declared for this service.");
            else foreach (var s in path)
            {
                var missing = new List<string>();
                foreach (var purpose in purposes)
                {
                    var open = findings[s.Id].FirstOrDefault(f => f.Purpose == purpose && f.Status != FindingStatus.VerifiedClosed);
                    var results = checks[s.Id].Where(c => c.Purpose == purpose).ToList();
                    // A verified closure stands until a regression reopens it, whatever window was checked last.
                    bool Closed(string key) => findings[s.Id].Any(f => f.Key == key && f.Status == FindingStatus.VerifiedClosed);
                    if (open is not null)
                    {
                        contradicted |= open.CurrentResult == AssessmentResult.Fail;
                        missing.Add(open.CurrentResult == AssessmentResult.Fail ? $"the latest check fails ({open.PublicId})" : $"{open.PublicId} is not closed");
                    }
                    else if (!seen.Contains(s.Id)) missing.Add("no traffic has been observed");
                    else if (results.Count == 0) missing.Add("no policy check covers it");
                    else if (results.Any(c => c.Result != AssessmentResult.Pass && !Closed(c.SubjectKey))) missing.Add("the latest check did not have enough evidence");
                }
                if (missing.Count == 0) shown.Add(s.Name);
                if (!parties[s.Id].Contains("customer") || !parties[s.Id].Contains("provider")) missing.Add("nobody is assigned on one or both sides");
                if (missing.Count > 0) gaps.Add($"{s.Name}: {string.Join("; ", missing.Distinct())}.");
            }
            var evidence = contradicted ? "contradicted" : shown.Count == 0 ? "none" : shown.Count == path.Count ? "supported" : "partial";
            var who = mark is null ? "Marked done. Who did it is not recorded." : $"Marked done by {mark.ChangedBy} on {DateChecks.D(DateOnly.FromDateTime(mark.ChangedAt.UtcDateTime))}.";
            return new MilestoneCompletionDto(mark?.ChangedBy, mark?.ChangedAt, evidence, who + evidence switch
            {
                "supported" => " Evidence supports it: every path step passes its check.",
                "partial" => $" Evidence covers only part of it: {string.Join(", ", shown)}.",
                "contradicted" => " The evidence says otherwise.",
                _ => " No evidence supports it.",
            }, gaps);
        });
    }

    /// <summary>What suppliers and owners say about the products one service uses, or every service when none is named.</summary>
    public async Task<List<ServiceConstraintDto>> ConstraintsAsync(Guid? serviceId, CancellationToken ct)
    {
        if (serviceId is { } id && !await db.Services.AnyAsync(s => s.Id == id && s.RetiredAt == null, ct)) throw WorkflowException.NotFound("Service");
        return [.. (await ServiceConstraints.LoadAsync(db, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct)).Where(c => serviceId is null || c.ServiceId == serviceId)];
    }

    /// <summary>What a new forecast for one milestone does to everything that waits for it. Nothing is saved.</summary>
    public async Task<List<SlipEffectDto>> SlipAsync(Guid milestoneId, DateOnly forecast, CancellationToken ct)
    {
        var milestones = await db.Milestones.AsNoTracking().ToListAsync(ct);
        var links = await db.MilestoneLinks.AsNoTracking().ToListAsync(ct);
        var target = milestones.FirstOrDefault(m => m.Id == milestoneId) ?? throw Policy.WorkflowException.NotFound("Milestone");
        var constraints = await ConstraintsForAsync(milestones, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct);
        var before = Compute(milestones, links, [], constraints).ToDictionary(m => m.Key);
        target.ForecastDate = forecast;
        return [.. Compute(milestones, links, [], constraints).Where(m => m.EarliestDate != before[m.Key].EarliestDate)
            .Select(m => new SlipEffectDto(m.Key, m.Title, m.OwnerName, m.TargetDate, before[m.Key].EarliestDate, m.EarliestDate, m.EarliestDate.DayNumber - before[m.Key].EarliestDate.DayNumber, m.EarliestDate > m.TargetDate))];
    }

    // ---------- Shared upgrades (FR-30) ----------

    public async Task<List<UpgradeDto>> UpgradesAsync(CancellationToken ct)
    {
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var consumers = (await db.UpgradeConsumers.AsNoTracking().ToListAsync(ct)).ToLookup(c => c.UpgradeId);
        var statements = await ServiceConstraints.StatementsAsync(db, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct);
        return [.. (await db.SharedUpgrades.AsNoTracking().OrderBy(u => u.Key).ToListAsync(ct)).Select(u =>
        {
            var list = consumers[u.Id].Select(c => new UpgradeConsumerDto(c.ServiceId, services.GetValueOrDefault(c.ServiceId, "(no longer in inventory)"), c.WindowStart, c.WindowEnd, c.OwnerName, c.Note))
                .OrderBy(c => c.ServiceName, StringComparer.OrdinalIgnoreCase).ToList();
            var windowed = list.Where(c => c.WindowStart != null).ToList();
            var conflicts = new List<WindowConflictDto>();
            for (var i = 0; i < windowed.Count; i++)
                for (var j = i + 1; j < windowed.Count; j++)
                    if (windowed[i].WindowEnd <= windowed[j].WindowStart || windowed[j].WindowEnd <= windowed[i].WindowStart)
                        conflicts.Add(new(windowed[i].ServiceName, windowed[j].ServiceName, "The maintenance windows of these services do not overlap."));
            DateTimeOffset? start = windowed.Count > 0 && conflicts.Count == 0 ? windowed.Max(c => c.WindowStart) : null;
            DateTimeOffset? end = windowed.Count > 0 && conflicts.Count == 0 ? windowed.Min(c => c.WindowEnd) : null;
            return new UpgradeDto(u.Id, u.Key, u.Title, u.Product, u.TargetRelease, u.OwnerName, u.Status, list, start, end, conflicts, [.. list.Where(c => c.WindowStart == null).Select(c => c.ServiceName)],
                u.Status is "done" or "cancelled" ? [] : [.. Warnings(u, windowed)], u.Status is "done" or "cancelled" ? null : About(u).Max(s => s.EarliestDate));
        })];

        // A statement about the target release describes life after the upgrade, not the way there.
        IEnumerable<ProductStatement> About(SharedUpgrade u) => statements.Where(s => string.Equals(s.Product, u.Product, StringComparison.OrdinalIgnoreCase) && (s.Release is null || s.Release != u.TargetRelease));

        IEnumerable<string> Warnings(SharedUpgrade u, List<UpgradeConsumerDto> windowed)
        {
            foreach (var s in About(u))
            {
                if (s.Response == "noResponse") yield return s.Summary;
                foreach (var c in windowed.Where(c => s.EarliestDate > DateOnly.FromDateTime(c.WindowStart!.Value.UtcDateTime)))
                    yield return $"{c.ServiceName}: the window on {DateChecks.D(DateOnly.FromDateTime(c.WindowStart!.Value.UtcDateTime))} is too early. " + (s.LeadDays is { } lead
                        ? $"A change to {s.Name} takes {DateChecks.Days(lead)}' notice, so {DateChecks.D(s.EarliestDate!.Value)} at the earliest if asked for today."
                        : $"{s.Supplier ?? "The supplier"} promises {(s.TargetRelease is null ? "the newer release" : "release " + s.TargetRelease)} for {DateChecks.D(s.EarliestDate!.Value)}.");
            }
        }
    }

    // ---------- Budget (FR-33) ----------

    /// <summary>Totals by period. A line attached to a shared upgrade is in the totals once, whatever the number of consuming services.</summary>
    public async Task<BudgetDto> BudgetAsync(string? fromPeriod, string? toPeriod, bool includeWithdrawn, CancellationToken ct)
    {
        var q = db.BudgetLines.AsNoTracking().AsQueryable();
        if (fromPeriod is not null) q = q.Where(l => string.Compare(l.Period, fromPeriod) >= 0);
        if (toPeriod is not null) q = q.Where(l => string.Compare(l.Period, toPeriod) <= 0);
        var lines = await q.OrderBy(l => l.Period).ThenBy(l => l.Key).ToListAsync(ct);
        var services = await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var milestones = await db.Milestones.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Key, ct);
        var upgrades = await db.SharedUpgrades.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Key, ct);
        static decimal Amount(BudgetLine l) => l.Category == "labour" ? Math.Round(l.Hours!.Value * l.Rate!.Value, 2, MidpointRounding.AwayFromZero) : l.Amount!.Value;
        var dtos = lines.Where(l => includeWithdrawn || l.WithdrawnAt == null).Select(l => new BudgetLineDto(l.Id, l.Key, l.Period, l.Category, l.Description, l.Hours, l.Rate, Amount(l), l.Currency,
            l.MilestoneId is { } m ? milestones.GetValueOrDefault(m) : null, l.UpgradeId is { } u ? upgrades.GetValueOrDefault(u) : null, l.ServiceId, l.ServiceId is { } s ? services.GetValueOrDefault(s) : null, l.Basis, l.WithdrawnAt != null)).ToList();
        var counted = dtos.Where(l => !l.Withdrawn).ToList();
        static BudgetPeriodDto Sum(string period, string currency, IEnumerable<BudgetLineDto> g)
        {
            var list = g.ToList();
            var (labour, purchases) = (list.Where(l => l.Category == "labour").Sum(l => l.Amount), list.Where(l => l.Category == "purchase").Sum(l => l.Amount));
            return new(period, currency, labour, purchases, labour + purchases, list.Sum(l => l.Hours ?? 0));
        }
        var periods = counted.GroupBy(l => (l.Period, l.Currency)).OrderBy(g => g.Key.Period, StringComparer.Ordinal).ThenBy(g => g.Key.Currency, StringComparer.Ordinal).Select(g => Sum(g.Key.Period, g.Key.Currency, g)).ToList();
        // Amounts in different currencies are never added together.
        var totals = counted.GroupBy(l => l.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => Sum("all", g.Key, g)).ToList();
        var consumers = (await db.UpgradeConsumers.AsNoTracking().ToListAsync(ct)).ToLookup(c => c.ServiceId, c => c.UpgradeId);
        var upgradeIds = lines.Where(l => l.UpgradeId != null && l.WithdrawnAt == null).ToLookup(l => (l.UpgradeId!.Value, l.Currency), Amount);
        var perService = counted.Where(l => l.ServiceId != null).Select(l => (Service: l.ServiceId!.Value, l.Currency)).Concat(consumers.SelectMany(g => g.SelectMany(u => upgradeIds.Where(x => x.Key.Item1 == u).Select(x => (Service: g.Key, x.Key.Currency)))))
            .Distinct().Select(k => new BudgetServiceDto(k.Service, services.GetValueOrDefault(k.Service, "(no longer in inventory)"), k.Currency,
                counted.Where(l => l.ServiceId == k.Service && l.Currency == k.Currency).Sum(l => l.Amount), consumers[k.Service].Distinct().Sum(u => upgradeIds[(u, k.Currency)].Sum())))
            .OrderBy(s => s.ServiceName, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Currency, StringComparer.Ordinal).ToList();
        return new(dtos, periods, totals, perService);
    }

    // ---------- Plan export (FR-42) ----------

    public async Task<PlanDocument> PlanAsync(string siteCode, bool synthetic, int changeLogLimit, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        string Ref(NativeEntity e) => sources.GetValueOrDefault(e.SourceInstanceId, "unknown") + ":" + e.NativeKey;
        var systems = await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).ToListAsync(ct);
        var services = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).ToListAsync(ct);
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).ToListAsync(ct);
        var assets = await db.Assets.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var owners = (await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == "service" && o.Responsibility == "service" && o.EffectiveTo == null).ToListAsync(ct))
            .GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).First());
        var responsibilities = (await KindAsync(FactKinds.SegmentResponsibility, ct)).Where(f => f.SegmentId != null).ToLookup(f => f.SegmentId!.Value);
        var serviceRef = services.ToDictionary(s => s.Id, Ref);
        var systemRef = systems.ToDictionary(s => s.Id, Ref);
        var segmentRef = segments.ToDictionary(s => s.Id, Ref);
        var missing = new List<string>();

        var planServices = services.Select(s =>
        {
            var owner = owners.GetValueOrDefault(s.Id);
            if (owner is null) missing.Add($"Service {s.Name}: no service owner.");
            return new PlanService(serviceRef[s.Id], s.Name, s.SystemId is { } sys && systemRef.TryGetValue(sys, out var r) ? r : null, owner?.OwnerName ?? owner?.OwnerReference, owner?.EscalationContact,
                [.. segments.Where(g => g.ServiceId == s.Id).OrderBy(g => g.Sequence).Select(g =>
                {
                    string? Party(string party) => responsibilities[g.Id].Where(f => f.Attributes.GetValueOrDefault("party") == party).Select(f => f.Attributes.GetValueOrDefault("organization") ?? f.Attributes.GetValueOrDefault("responsibility") ?? "stated").FirstOrDefault();
                    var (customer, provider) = (Party("customer"), Party("provider"));
                    if (customer is null || provider is null) missing.Add($"Service {s.Name}, path step {g.Name}: {(customer is null ? "customer" : "provider")} responsibility not assigned.");
                    var initiator = g.InitiatorAssetId is { } ia ? assets.GetValueOrDefault(ia) : g.InitiatorClientGroup;
                    return new PlanSegment(segmentRef[g.Id], g.Sequence, g.Name, initiator, $"{g.TargetHostname ?? (g.TargetAssetId is { } ta ? assets.GetValueOrDefault(ta) : null) ?? g.TargetAssetNativeKey}:{g.TargetPort}/{g.TargetTransport}", customer, provider);
                })]);
        }).ToList();

        var obligations = await ObligationsAsync(ct);
        string SubjectRef(ObligationScopeDto s) => (s.SubjectKind == "system" ? systemRef : serviceRef).GetValueOrDefault(s.SubjectId, "retired:" + s.SubjectName);
        var planObligations = obligations.Items.Where(o => o.Status != "draft").Select(o => new PlanObligation(o.Key, o.Version, o.Title, o.Status, o.Authority, o.ContractBasis, o.EffectiveFrom, o.EffectiveTo,
            o.Status == "approved" ? [.. obligations.Scope.Where(s => s.ObligationKey == o.Key).Select(s => new PlanScope(s.SubjectKind, SubjectRef(s), s.Status))] : [])).ToList();
        if (obligations.Pending > 0) missing.Add($"{obligations.Pending} obligation scope entries are pending confirmation.");

        var schedule = await ScheduleAsync(ct);
        var links = await db.MilestoneLinks.AsNoTracking().ToListAsync(ct);
        var keyOf = schedule.Milestones.ToDictionary(m => m.Id, m => m.Key);
        var upgrades = await UpgradesAsync(ct);
        foreach (var u in upgrades) foreach (var c in u.ConsumersWithoutWindow) missing.Add($"Upgrade {u.Key}: no maintenance window for {c}.");
        var budget = await BudgetAsync(null, null, false, ct);
        var findings = await work.FindingsAsync(new FindingFilter(null, null, null, null, null), ct);
        foreach (var e in (await ExposureAsync(today, null, ct)).Items.Where(e => e.MissingInputs.Count > 0)) missing.Add($"Data lifetime for {e.SubjectName}: missing {string.Join(", ", e.MissingInputs)}.");
        var changes = await db.PlanChanges.AsNoTracking().OrderByDescending(c => c.ChangedAt).Take(changeLogLimit).ToListAsync(ct);
        var goalNames = changes.Any(c => c.SubjectKind == "goal") ? await db.Goals.AsNoTracking().ToDictionaryAsync(g => g.Id.ToString(), g => g.Name, StringComparer.OrdinalIgnoreCase, ct) : [];

        return new PlanDocument
        {
            Site = siteCode,
            GeneratedAt = now,
            AsOf = today,
            Synthetic = synthetic,
            Services = planServices,
            Obligations = planObligations,
            Constraints = [.. (await ConstraintsAsync(null, ct)).Where(c => serviceRef.ContainsKey(c.ServiceId)).Select(c => new PlanConstraint(serviceRef[c.ServiceId], c.Kind, c.Product, c.Release, c.Summary, c.CommittedDate, c.LeadDays, c.Reference))],
            Milestones = [.. schedule.Milestones.Select(m => new PlanMilestone(m.Key, m.Title, m.Track, m.ServiceId is { } s ? serviceRef.GetValueOrDefault(s) : null, m.OwnerName, m.TargetDate, m.ForecastDate, m.EarliestDate, m.DurationDays, m.Status, m.DrivenBy,
                m.Completion is null ? null : string.Join(" ", [m.Completion.Statement, .. m.Completion.Gaps]), m.Warnings is { Count: > 0 } ? m.Warnings : null))],
            Links = [.. links.Where(l => keyOf.ContainsKey(l.PrerequisiteId) && keyOf.ContainsKey(l.DependentId)).Select(l => new PlanLink(keyOf[l.PrerequisiteId], keyOf[l.DependentId], l.LagDays)).OrderBy(l => l.Dependent, StringComparer.Ordinal).ThenBy(l => l.Prerequisite, StringComparer.Ordinal)],
            Upgrades = [.. upgrades.Select(u => new PlanUpgrade(u.Key, u.Title, u.Product, u.TargetRelease, u.Status, [.. u.Consumers.Where(c => serviceRef.ContainsKey(c.ServiceId)).Select(c => new PlanConsumer(serviceRef[c.ServiceId], c.WindowStart, c.WindowEnd))]))],
            Budget = [.. budget.Lines.Select(l => new PlanBudgetLine(l.Key, l.Period, l.Category, l.Description, l.Hours, l.Rate, l.Amount, l.Currency, l.MilestoneKey, l.UpgradeKey, l.ServiceId is { } s ? serviceRef.GetValueOrDefault(s) : null, l.Basis))],
            Findings = [.. findings.Where(f => f.Status != Policy.FindingStatus.VerifiedClosed).Select(f => new PlanFinding(f.PublicId, f.Title, f.Status, f.Purpose, f.ServiceId is { } s ? serviceRef.GetValueOrDefault(s) : null,
                f.SegmentId is { } g ? segmentRef.GetValueOrDefault(g) : null, f.Deadline))],
            ChangeLog = [.. changes.Select(c => new PlanChangeEntry(c.ChangedAt, c.ChangedBy, c.SubjectKind, c.SubjectKind == "goal" ? GoalWords.LogKey(c.SubjectKey, goalNames) : c.SubjectKey, c.Field, c.OldValue, c.NewValue, c.Reason))],
            MissingInputs = [.. missing.Distinct().Order(StringComparer.Ordinal)],
        };
    }
}
