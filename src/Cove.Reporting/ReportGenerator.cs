using System.Globalization;
using Cove.Data;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Reporting;

public sealed record GeneratedReport(byte[] Content, ReportMetadata Metadata, int? RowCount);

/// <summary>
/// Loads one report through the shared query layer, inside the site already bound to the unit of work, and renders it.
/// Direct table reads below fetch names and identity links only; every count and rate comes from the query layer.
/// </summary>
public sealed class ReportGenerator(CoveDbContext db, ISiteContext site, ReadQueries read, ScopeQueries scope, CapabilityHistory history, WorkQueries work, InventoryQueries inventory, LifetimeQueries lifetimes, PlanningQueries planning, GoalQueries goals, RegisterQueries registers, AgilityQueries agility, SnapshotService snapshots,
    WorkflowService workflow, CoveOptions options, TimeProvider clock)
{
    /// <summary>Row limits. A table that reaches one says so in the file and in the metadata.</summary>
    public const int MaxObservations = 50_000;
    public const int MaxRejectedRows = 10_000;
    private const int ObservationPage = 1000;
    // Limits inside the query layer: reaching one means rows may be missing.
    private const int WorkQueryLimit = 1000, InventoryQueryLimit = 2000, AssetLimit = 100_000, ServiceLimit = 100_000;

    public async Task<GeneratedReport> GenerateAsync(ReportJob job, ReportParameters p, CancellationToken ct)
    {
        var info = ReportCatalog.Find(job.Kind) ?? throw new ReportException("unsupported_kind", 422, "The report kind is not known.");
        var window = new QueryWindow(p.From, p.To, p.AsOf);
        // The API expires lapsed exceptions and exclusions before it lists them; a report must agree with it.
        await workflow.ExpireDueAsync(ct);
        var metadata = await MetadataAsync(job, info, p, window, ct);

        if (job.Kind == ReportKinds.Inventory)
        {
            var (data, cut) = await InventoryAsync(window, metadata, ct);
            metadata = metadata with { Truncated = cut };
            var (content, rows) = InventoryExport.Write(data with { Metadata = metadata });
            return new GeneratedReport(content, metadata, rows);
        }

        var (sections, limited) = await SectionsAsync(job, p, window, metadata.Sources, ct);
        metadata = metadata with { Truncated = [.. ReportBuilders.Truncations(sections), .. limited] };
        // The plan has no principal list, so like the summaries it states no row count.
        int? rowCount = info.Audience == ReportAudience.Detail && job.Kind is not (ReportKinds.MigrationPlan or ReportKinds.FederalPlan) ? sections.OfType<TableSection>().First().Rows.Count : null;
        return new GeneratedReport(ReportRenderer.Render(new ReportDocument(metadata, sections, rowCount)), metadata, rowCount);
    }

    private async Task<(IReadOnlyList<ReportSection> Sections, IReadOnlyList<string> Limited)> SectionsAsync(ReportJob job, ReportParameters p, QueryWindow w, IReadOnlyList<ReportSource> sources, CancellationToken ct)
    {
        string? F(string name) => p.Filters.GetValueOrDefault(name);
        Guid? Id(string name) => F(name) is { } v ? Guid.Parse(v) : null;
        switch (job.Kind)
        {
            case ReportKinds.ExecutiveReadiness:
                {
                    var readiness = await read.ReadinessAsync(w, ct);
                    var findings = await work.FindingsAsync(new FindingFilter(null, null, null, null, null), ct);
                    var exceptions = await work.ExceptionsAsync(null, null, ct);
                    var (policy, mostAssessments) = await PolicyResultsAsync(w, ct);
                    var certificates = await inventory.CertificatesAsync(null, null, null, ct);
                    var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                    var exposure = await planning.ExposureAsync(today, w.AsOf, ct);
                    var data = new ExecutiveData(readiness, await scope.CoverageAsync(w, ct), await scope.CapabilityAsync(w, ct), await AuthenticationAsync(w, readiness, ct), policy, findings, exceptions,
                        certificates, exposure.Items, await planning.BudgetAsync(null, null, false, ct), await planning.ScheduleAsync(ct), today, options.Demo.SampleDataEnabled, exposure.ThreatDate, exposure.Summary)
                    {
                        // How far a goal is, is known for now only. The day the report was asked for counts, so one that waits past midnight still says it.
                        Goals = w.AsOf.UtcDateTime.Date >= job.CreatedAt.UtcDateTime.Date ? await goals.ListAsync(null, names: false, ct) : await db.Goals.AnyAsync(ct) ? null : [],
                        ServerDays = w.From is null ? [] : (await history.ReadAsync(w, ct)).Days,
                    };
                    return (ReportBuilders.Executive(data), Limited(("Policy results", mostAssessments, InventoryQueryLimit), ("Certificates", certificates.Count, InventoryQueryLimit), ("Findings", findings.Count, WorkQueryLimit), ("Exceptions", exceptions.Count, WorkQueryLimit)));
                }
            case ReportKinds.OwnerActions:
                {
                    // "all" lists closed findings too; the query layer expresses that as no status filter.
                    var findings = await work.FindingsAsync(new FindingFilter(F("status") == "all" ? null : F("status"), Id("serviceId"), F("purpose"), F("result"), F("overdue") is { } o ? o == "true" : null), ct);
                    // No more of them than findings, which are held to the same limit.
                    var items = await work.WorkItemsAsync(null, null, null, ct, [.. findings.Select(f => f.WorkItem?.Id).OfType<Guid>().Distinct()]);
                    // Work started from a system has no service, purpose or result to compare, so a filter by one of these leaves it out, and the report says so.
                    var alone = F("serviceId") is null && F("purpose") is null && F("result") is null
                        ? await work.WorkWithoutFindingAsync(F("status") == "all" ? null : F("status"), F("overdue") is { } late ? late == "true" : null, ct) : null;
                    return (ReportBuilders.OwnerActions(findings, items, alone), Limited(("Findings", findings.Count, WorkQueryLimit), ("Work without a finding", alone?.Count ?? 0, WorkQueryLimit)));
                }
            case ReportKinds.EvidenceRegister:
                {
                    var filter = new ObservationFilter(Id("serviceId"), Id("segmentId"), F("classification"), F("completion"), F("clientRelease"), F("process")?.ToLowerInvariant(), F("selectedGroup"), F("matchStatus"));
                    var (rows, total) = await ObservationsAsync(w, filter, ct);
                    var (services, segments) = await NamesAsync(ct);
                    return (ReportBuilders.EvidenceRegister(new EvidenceRegisterData(rows, total, await scope.CapabilityAsync(w, ct), services, segments)), []);
                }
            case ReportKinds.Certificates:
                {
                    var rows = await inventory.CertificatesAsync(F("search"), F("expiringWithinDays") is { } days ? int.Parse(days, CultureInfo.InvariantCulture) : null, null, ct);
                    var whole = F("search") is null && F("expiringWithinDays") is null && rows.Count >= InventoryQueries.MaxRows;
                    return (ReportBuilders.Certificates(rows, await lifetimes.OfAsync(whole ? await inventory.RenewedAsync(ct) : rows, true, ct)), Limited(("Certificates", rows.Count, InventoryQueryLimit)));
                }
            case ReportKinds.Suppliers:
                {
                    var rows = await inventory.SuppliersAsync(F("search"), ct);
                    return (ReportBuilders.Suppliers(rows), Limited(("Supplier statements", rows.Count, InventoryQueryLimit)));
                }
            case ReportKinds.Exceptions:
                {
                    var rows = await work.ExceptionsAsync(null, F("status"), ct);
                    var exclusions = await work.ExclusionsAsync(null, ct);
                    return (ReportBuilders.Exceptions(rows, exclusions), Limited(("Risk exceptions", rows.Count, WorkQueryLimit), ("Scope exclusions", exclusions.Count, WorkQueryLimit)));
                }
            case ReportKinds.DataQuality:
                {
                    var matches = await work.MatchesAsync("open", null, ct);
                    var (rejected, total) = await RejectedAsync(w, ct);
                    return (ReportBuilders.DataQuality(new DataQualityData(await read.ReadinessAsync(w, ct), matches, rejected, total, await inventory.ConnectorHealthAsync(null, ct))), Limited(("Unresolved matches", matches.Count, WorkQueryLimit)));
                }
            case ReportKinds.ConnectorHealth:
                return (ReportBuilders.ConnectorHealth(await inventory.ConnectorHealthAsync(null, ct)), []);
            case ReportKinds.BaselineComparison:
                {
                    var baseline = await SnapshotAsync(p.BaselineSnapshotId, ct);
                    var current = await SnapshotAsync(job.SnapshotId, ct);
                    var (services, segments) = await NamesAsync(ct);
                    return (ReportBuilders.Baseline(new ComparisonData(baseline, current, await snapshots.CompareAsync(baseline.Id, current.Id, ct), services, segments)), []);
                }
            case ReportKinds.FederalInventory:
                return (AuditRegisters.FederalInventory(new(await registers.SystemsAsync(Day(w), ct), await registers.VulnerableAsync(w, ct), await agility.ModulesAsync(ct), await agility.ServicesAsync(null, w, code: true, ct))), []);
            case ReportKinds.ProtocolRegister:
                {
                    var register = await registers.ProtocolsAsync(w, ct);
                    return (AuditRegisters.Protocols(new(await registers.SystemsAsync(Day(w), ct), register)), Cut(register.Cut));
                }
            case ReportKinds.CertificateRegister:
                {
                    var register = await registers.CertificatesAsync(ct);
                    return (AuditRegisters.Certificates(new(await registers.SystemsAsync(Day(w), ct), register)), Cut(register.Cut));
                }
            case ReportKinds.MigrationPlan or ReportKinds.FederalPlan:
                {
                    // The site code and the synthetic mark are on the report itself; the plan's change log has its own export.
                    var plan = await planning.PlanAsync("", options.Demo.SampleDataEnabled, 0, ct);
                    var findings = await work.FindingsAsync(new FindingFilter("active", null, null, null, null), ct);
                    var exceptions = await work.ExceptionsAsync(null, "requested", ct);
                    var pilots = await planning.FactsAsync(new FactFilter(FactKinds.PilotResult, null, null, null, null, null, null), MigrationPlanReport.PilotLimit, ct);
                    var exposure = await planning.ExposureAsync(plan.AsOf, w.AsOf, ct);
                    var data = new MigrationPlanData(plan, await planning.ObligationsAsync(ct), await scope.CoverageAsync(w, ct), findings, exposure.Items, await planning.UpgradesAsync(ct),
                        await planning.LifecycleAsync(ct), await planning.ScheduleAsync(ct), await planning.BudgetAsync(null, null, false, ct), pilots, await planning.TrainingAsync(ct), exceptions, await planning.ConstraintsAsync(null, ct), exposure.ThreatDate);
                    var limited = Limited(("Open findings", findings.Count, WorkQueryLimit), ("Risk exceptions", exceptions.Count, WorkQueryLimit), ("Pilot results", pilots.Count, MigrationPlanReport.PilotLimit));
                    if (job.Kind == ReportKinds.MigrationPlan) return (MigrationPlanReport.Build(data), limited);
                    Task<List<Cove.Data.Planning.FactDto>> Facts(string kind) => planning.FactsAsync(new FactFilter(kind, null, null, null, null, null, null), RegisterQueries.MaxRows, ct);
                    var protocols = await registers.ProtocolsAsync(w, ct);
                    return (FederalPlanReport.Build(new(data, await registers.SystemsAsync(Day(w), ct), protocols, sources, await Facts(FactKinds.ChangePath), await Facts(FactKinds.RoleAssignment), await work.ExceptionsAsync(null, "approved", ct), await agility.ServicesAsync(null, w, code: true, ct))),
                        [.. limited, .. Cut(protocols.Cut)]);
                }
            default:
                throw new ReportException("unsupported_kind", 422, "The report kind is not known.");
        }
    }

    private static DateOnly Day(QueryWindow w) => DateOnly.FromDateTime(w.AsOf.UtcDateTime);

    private static List<string> Cut(bool cut) => cut ? [string.Create(CultureInfo.InvariantCulture, $"Register: the limit of {RegisterQueries.MaxRows} rows was reached; further rows may exist.")] : [];

    private static List<string> Limited(params (string Table, int Rows, int Limit)[] checks) =>
        [.. checks.Where(c => c.Rows >= c.Limit).Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Table}: the limit of {c.Limit} rows was reached; further rows may exist."))];

    private async Task<ReportMetadata> MetadataAsync(ReportJob job, ReportKindInfo info, ReportParameters p, QueryWindow w, CancellationToken ct)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        var place = await db.Sites.AsNoTracking().Where(s => s.Id == siteId).Select(s => new SiteRef(s.Code, s.Name)).FirstAsync(ct);
        var freshness = await read.FreshnessAsync(w, ct);
        var decisions = await work.ExclusionsAsync(null, ct);
        var excluded = (await scope.CoverageAsync(w, ct)).Systems.Where(s => s.Excluded).OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Id).Select(s =>
        {
            var decision = decisions.FirstOrDefault(e => e.SystemId == s.Id && e.ApprovalReference == s.ExclusionReference && e.DecidedAt <= w.AsOf);
            return new ReportExclusion(s.Name, s.ExclusionReference, decision?.EffectiveFrom, decision?.ExpiresAt);
        }).ToList();
        var policies = await work.PoliciesAsync(null, ct);
        return new ReportMetadata
        {
            ReportId = job.PublicId,
            Kind = job.Kind,
            Title = info.Title,
            Format = job.Format,
            Site = place,
            Window = new WindowDto(w.From, w.To, w.AsOf),
            DataCutoff = w.AsOf,
            LatestObservationAt = freshness.LatestObservationAt,
            LatestIngestAt = freshness.LatestIngestAt,
            SnapshotId = p.SnapshotPublicId,
            BaselineSnapshotId = p.BaselineSnapshotPublicId,
            Audience = info.Audience,
            Filters = p.Filters,
            Sources = [.. freshness.Sources.OrderBy(s => s.Code, StringComparer.Ordinal).Select(s => new ReportSource(s.Code, s.Name, s.AdapterKind, s.AdapterVersion, s.Status, s.Verification, s.LastSuccessfulRunAt))],
            Policies = [.. policies.OrderBy(x => x.Key, StringComparer.Ordinal).SelectMany(x => x.Versions.Where(v => v.Status == "active").Select(v => new ReportPolicy(x.Key, x.Name, v.Number, v.Id, x.Fictional)))],
            RegistryVersion = AlgorithmRegistry.Version,
            Exclusions = excluded,
            StateBasis = Basis(job.Kind),
            RequestedBy = job.RequestedBy,
            RequestedAt = job.CreatedAt,
            GeneratedAt = clock.GetUtcNow(),
            Notice = options.Demo.SampleDataEnabled ? "synthetic demo data" : null,
        };
    }

    /// <summary>Not every list in the query layer can be rebuilt for a past date. Each report says which kind of answer it gives.</summary>
    private static string Basis(string kind) => kind switch
    {
        ReportKinds.ExecutiveReadiness => "Figures about systems, servers, connections and policy results use what was known at the time given under Data known by, and the threat date is the one that applied then. Goals, certificates, risks, cost, finish dates, findings, exceptions and data sources are as they stood when the report was made.",
        ReportKinds.EvidenceRegister => "Connections and scan results use what was known at the cutoff, with identity matching as it stands now. The status of each data source is as of generation.",
        ReportKinds.BaselineComparison => "Both snapshots are frozen at their own time. Names, data sources and policies listed here are as they stood when the report was made.",
        ReportKinds.DataQuality => "Counts in the window and rejected rows use the cutoff. Open match cases and source lag are as of generation.",
        ReportKinds.MigrationPlan => "How much COVE can see uses the period and the time given under Data known by. The threat date is the one that applied at that time. Everything else is the plan as it stood when the report was made.",
        ReportKinds.FederalPlan => "How much is visible and the TLS versions use the period and the time given under Data known by. The threat date is the one that applied at that time. Everything else is the plan as it stood when the report was made.",
        ReportKinds.FederalInventory => "Algorithms use the period and the time given under Data known by. What owners state about a system is as it stood when the report was made.",
        ReportKinds.ProtocolRegister => "Connections and scans use the period and the time given under Data known by. Systems and their purpose are as they stood when the report was made.",
        ReportKinds.Inventory => "Service counts and observed cryptographic uses use the window and cutoff. All other records are the current inventory at generation.",
        _ => "This list shows the state when the report was generated; the window and cutoff describe only the scope header.",
    };

    private async Task<SnapshotDto> SnapshotAsync(Guid? id, CancellationToken ct) =>
        id is { } known && (await work.SnapshotsAsync(known, ct)).FirstOrDefault() is { } s ? s : throw new ReportException("snapshot_not_found", 404, "The snapshot no longer exists in this site.");

    private async Task<(Dictionary<Guid, string> Services, Dictionary<Guid, string> Segments)> NamesAsync(CancellationToken ct) =>
        (await db.Services.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct), await db.ServiceSegments.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct));

    private async Task<(List<ObservationSummaryDto> Rows, int Total)> ObservationsAsync(QueryWindow w, ObservationFilter filter, CancellationToken ct)
    {
        var rows = new List<ObservationSummaryDto>();
        Keyset? after = null;
        while (true)
        {
            Keyset? next = null;
            var page = await read.ObservationsAsync(w, filter, after, Math.Min(ObservationPage, MaxObservations - rows.Count), (at, id) => { next = new Keyset(at?.UtcTicks ?? 0, id); return ""; }, ct);
            rows.AddRange(page.Items);
            if (next is null || rows.Count >= MaxObservations) return (rows, page.Total);
            after = next;
        }
    }

    private async Task<(List<RejectedRow> Rows, int Total)> RejectedAsync(QueryWindow w, CancellationToken ct)
    {
        var rows = new List<RejectedRow>();
        var total = 0;
        long? before = null;
        while (true)
        {
            var page = await read.ImportsAsync(before, 200, ct);
            foreach (var run in page.Items.Where(r => r.Mode == "commit" && r.Counts.Rejected > 0 && r.CreatedAt <= w.AsOf))
            {
                total += run.Counts.Rejected;
                if (rows.Count >= MaxRejectedRows || await read.FindImportAsync(run.Id, ct) is not { } entity) continue;
                // Rejected rows only; the outcome list also holds accepted rows that need attention.
                var outcomes = await read.ImportErrorsAsync(entity.Id, null, MaxRejectedRows, ct);
                rows.AddRange(outcomes.Items.Where(o => o.Outcome == RowOutcomeKind.Rejected).Take(MaxRejectedRows - rows.Count).Select(o => new RejectedRow(run.Id, run.Source.Code, run.CreatedAt, o)));
            }
            if (page.NextCursor is null) return (rows, total);
            before = long.Parse(page.NextCursor, CultureInfo.InvariantCulture);
        }
    }

    private async Task<AuthenticationCounts> AuthenticationAsync(QueryWindow w, ReadinessDto readiness, CancellationToken ct)
    {
        // In-scope flows only: declared and scanner entries, and flows not matched to a service, are not samples of this metric.
        var uses = (await inventory.CryptoUsesAsync(w, CryptoFunction.HandshakeAuthentication, null, null, ct)).Where(u => u.ServiceId is not null && u.EvidenceState == EvidenceState.Observed).ToList();
        int Sum(Func<CryptoUseDto, bool> match) => uses.Where(match).Sum(u => u.Count);
        static string Verdict(CryptoUseDto u) => AlgorithmRegistry.Verdict(u.Classification, u.Weakness is not null);
        var pq = Sum(u => AlgorithmRegistry.IsPqSelection(Verdict(u)));
        var classical = Sum(u => Verdict(u) == CryptoClass.Classical);
        return new AuthenticationCounts(readiness.ObservedPqKeySelection.Total, pq, classical, Sum(_ => true) - pq - classical);
    }

    /// <summary>Also returns the largest number of assessments read for one version, so a reached query limit is reported.</summary>
    private async Task<(List<PolicyRuleResults> Results, int MostAssessments)> PolicyResultsAsync(QueryWindow w, CancellationToken ct)
    {
        var active = (await work.PoliciesAsync(null, ct)).OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => p.Versions.Where(v => v.Status == "active").Select(v => (Profile: p, Version: v))).ToList();
        var result = new List<PolicyRuleResults>();
        var most = 0;
        foreach (var (profile, version) in active)
        {
            var known = db.Assessments.AsNoTracking().Where(a => a.PolicyVersionId == version.Id && !a.Simulated && a.CreatedAt <= w.AsOf);
            // Only the newest assessment of each subject; the query layer turns it into the DTO the API returns.
            var newest = await work.AssessmentsAsync(known.Where(a => !known.Any(b => b.SubjectKey == a.SubjectKey && (b.CreatedAt > a.CreatedAt || (b.CreatedAt == a.CreatedAt && b.Id.CompareTo(a.Id) > 0)))), ct);
            most = Math.Max(most, newest.Count);
            foreach (var rule in PolicyRuleSet.Parse(version.Rules.GetRawText()).Rules)
            {
                var mine = newest.Where(a => a.RuleKey == rule.Key).ToList();
                int Count(string r) => mine.Count(a => a.Result == r);
                result.Add(new PolicyRuleResults(profile.Name, version.Number, profile.Fictional, rule.Key, rule.Title, rule.Purpose, Count(AssessmentResult.Pass), Count(AssessmentResult.Fail), Count(AssessmentResult.InsufficientEvidence),
                    Count(AssessmentResult.ConflictingEvidence), Count(AssessmentResult.NotApplicable), Count(AssessmentResult.ApplicabilityPending),
                    mine.Count == 0 ? null : mine.Min(a => a.WindowFrom), mine.Count == 0 ? null : mine.Max(a => a.WindowTo)));
            }
        }
        return (result, most);
    }

    private async Task<(InventoryData Data, List<string> Limited)> InventoryAsync(QueryWindow w, ReportMetadata metadata, CancellationToken ct)
    {
        var systems = await inventory.ApplicationsAsync(null, ct);
        var services = await read.ListServicesAsync(w, null, null, null, null, ServiceLimit, _ => "", ct);
        var assets = await inventory.AssetsAsync(null, null, includeRetired: false, AssetLimit, ct);
        var certificates = await inventory.CertificatesAsync(null, null, null, ct);
        var boms = await inventory.BomsAsync(null, ct);
        var suppliers = await inventory.SuppliersAsync(null, ct);
        var evidence = new Dictionary<Guid, Guid?>();
        foreach (var x in await db.Systems.AsNoTracking().Select(s => new { s.Id, s.CurrentRevisionId }).ToListAsync(ct)) evidence[x.Id] = x.CurrentRevisionId;
        var links = await db.Services.AsNoTracking().Select(s => new { s.Id, s.SystemId, s.CurrentRevisionId }).ToListAsync(ct);
        foreach (var x in links) evidence[x.Id] = x.CurrentRevisionId;
        foreach (var x in await db.Assets.AsNoTracking().Select(s => new { s.Id, s.CurrentRevisionId }).ToListAsync(ct)) evidence[x.Id] = x.CurrentRevisionId;
        var data = new InventoryData
        {
            Metadata = metadata,
            Systems = systems,
            Services = services.Items,
            ServiceSystems = links.ToDictionary(s => s.Id, s => s.SystemId),
            Segments = await db.ServiceSegments.AsNoTracking().Where(g => g.RetiredAt == null).ToListAsync(ct),
            Assets = assets,
            Endpoints = await db.Endpoints.AsNoTracking().Where(e => e.RetiredAt == null).ToListAsync(ct),
            Software = await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null).ToListAsync(ct),
            Certificates = certificates,
            CryptoUses = await inventory.CryptoUsesAsync(w, null, null, null, ct),
            Boms = boms,
            BomDeployments = await db.BomDocuments.AsNoTracking().Where(b => b.RetiredAt == null && b.DeploymentId != null).ToDictionaryAsync(b => b.Id, b => b.DeploymentId!.Value, ct),
            Suppliers = suppliers,
            SourceRelationships = await db.Relationships.AsNoTracking().Where(r => r.RetiredAt == null).ToListAsync(ct),
            Evidence = evidence,
        };
        return (data, Limited(("systems", systems.Count, InventoryQueryLimit), ("services", services.Items.Count, ServiceLimit), ("assets", assets.Count, AssetLimit), ("certificates", certificates.Count, InventoryQueryLimit),
            ("boms", boms.Count, WorkQueryLimit), ("supplierStatements", suppliers.Count, InventoryQueryLimit)));
    }
}
