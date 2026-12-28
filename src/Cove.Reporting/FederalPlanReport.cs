using System.Globalization;
using Cove.Connectors.Readiness;
using Cove.Data.Planning;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;
using FactDto = Cove.Data.Planning.FactDto;

namespace Cove.Reporting;

/// <summary>The data of the migration plan, and what the nine parts of the memo need beside it.</summary>
public sealed record FederalPlanData(MigrationPlanData Plan, IReadOnlyList<SystemProfile> Systems, ProtocolRegister Protocols, IReadOnlyList<ReportSource> Sources, IReadOnlyList<FactDto> ChangePaths, IReadOnlyList<FactDto> Roles, IReadOnlyList<ExceptionDto> Accepted, IReadOnlyList<ServiceAgilityDto> Agility);

/// <summary>
/// The migration plan in the order OMB M-26-15, Appendix B, asks for. The figures are those of <see cref="MigrationPlanReport"/>; only the
/// order, the first table and a few lists are new. A part nobody recorded says so, with the place to record it.
/// </summary>
public static class FederalPlanReport
{
    private static readonly DateOnly TlsDeadline = new(2030, 1, 2), KeyDeadline = new(2030, 12, 31), SignatureDeadline = new(2031, 12, 31), Sensitive = new(2030, 1, 1);

    private sealed record Item(int Part, string Name, int Stated, int Of, string Where)
    {
        public string Answer => Stated <= 0 ? "Not stated" : Stated >= Of ? "Stated" : string.Create(CultureInfo.InvariantCulture, $"Partly: {Stated} of {Of}");
    }

    private static readonly string[] Parts =
    [
        "System prioritization with risk-based reasons", "Timelines and milestones for the migration phases", "Timelines and milestones for TLS 1.3", "Methods and automated tools for the inventory", "Cryptographic agility",
        "Third-party coordination", "Funding and personnel", "Risk management during the migration", "Governance roles and responsibilities",
    ];

    public static IReadOnlyList<ReportSection> Build(FederalPlanData d)
    {
        var p = d.Plan;
        var own = d.Systems.Where(s => !s.Outside).ToList();
        var (tls, unplaced) = Tls(d);
        var unplacedNote = unplaced == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{unplaced} {(unplaced == 1 ? "address matches no system and is" : "addresses match no system and are")} not counted.");
        var agility = own.Select(s => (System: s.Name, Found: s.ServiceId is { } id ? d.Agility.FirstOrDefault(a => a.ServiceId == id) : null)).ToList();
        var milestones = p.Schedule.Milestones.Where(m => m.Status != "cancelled").ToList();
        int Any(int count) => count > 0 ? 1 : 0;
        int On(string track) => Any(milestones.Count(m => m.Track == track));
        Item Words(int part, string what) => new(part, what, 0, 1, "The agency adds this text. No page holds it.");
        List<Item> items =
        [
            new(1, "FIPS 199 category of each system", own.Count(s => s.Said("fips199") is not null), own.Count, "Owner template designation, column fips199"),
            new(1, "High value asset or not, for each system", own.Count(s => s.HighValue is not null), own.Count, "Owner template designation, column highValue"),
            new(1, "How long the data of each system needs protection", own.Count(s => s.ProtectUntil is not null), own.Count, "Owner template dataLifetime"),
            new(1, "Assumed threat date", p.ThreatDate?.Date is null ? 0 : 1, 1, "Plan, threat date"),
            new(2, "Milestones for key exchange", On("keyEstablishment"), 1, "Plan, milestones"),
            new(2, "Milestones for signatures", On("signature"), 1, "Plan, milestones"),
            new(3, "Milestones for TLS", On("tls"), 1, "Plan, milestones"),
            new(3, "TLS versions seen at each server address", tls.Count(t => t.State != Unread), tls.Count, "A traffic or scan connection"),
            new(4, "Automated data sources", Any(d.Sources.Count(s => s.LastGoodRunAt is not null)), 1, "Connections"),
            new(5, "How products can be changed", Any(d.ChangePaths.Count), 1, "Owner template changePath"),
            new(5, "What each system needs to change its cryptography", agility.Count(a => a.Found is not null and not { Verdict: AgilityVerdict.NotKnown }), agility.Count, "Owner templates changePath, productLifecycle and signingTrust, and a scan of its servers"),
            Words(5, "Architecture plan in the agency's own words"),
            new(6, "Supplier answers", Any((p.Constraints ?? []).Count(c => c.Response is not null)), 1, "Owner template supplierResponse"),
            new(6, "Who is responsible for each path step", p.Plan.Services.Sum(s => s.Segments.Count(g => g.Customer is not null && g.Provider is not null)), p.Plan.Services.Sum(s => s.Segments.Count), "Owner template segmentResponsibility"),
            new(7, "Funding", Any(p.Budget.Totals.Count(t => t.Total > 0)), 1, "Plan, Budget"),
            new(7, "Personnel hours", Any(p.Budget.Totals.Count(t => t.Hours > 0)), 1, "Plan, Budget"),
            new(8, "Pilot results", Any(p.Pilots.Count), 1, "Owner template pilotResult"),
            Words(8, "Risk strategy in the agency's own words"),
            new(9, "Owner of each system", p.Plan.Services.Count(s => s.Owner is not null), p.Plan.Services.Count, "The system's page"),
            new(9, "People and their roles", Any(d.Roles.Count), 1, "Owner template roleAssignment"),
        ];
        // Numbered titles keep the order of the memo visible in every format. A table that is empty because nobody recorded anything says so;
        // an empty list of findings or conflicts is an answer, not a gap.
        IEnumerable<ReportSection> Part(int number, IEnumerable<ReportSection> sections) => sections.Select(s =>
        {
            var title = string.Create(CultureInfo.InvariantCulture, $"{number}. {s.Title}");
            return s is TableSection { Rows.Count: 0 } t && Recorded.Contains(t.Key) ? t with { Title = title, Note = "Not stated. " + (t.Note ?? "") } : s with { Title = title };
        });
        // Without a milestone there is nothing that could be late. That is a gap, not a zero.
        ReportMetric Late(string key, string label, string track, DateOnly deadline) =>
            On(track) == 0 ? new(key, label, null, "Not stated: no such milestone is recorded") : new(key, label, milestones.Count(m => m.Track == track && m.EarliestDate > deadline));

        return
        [
            AuditRegisters.Table("contents", "Required parts and what is missing", $"The nine parts of OMB M-26-15, Appendix B, in their order ({AuditRegisters.PlanMemo}, read {AuditRegisters.ReadOn}). Every figure below comes from the plan and the evidence. Read and complete it before you submit it.",
                [new("part", "Part", 0.5), new("title", "Required part", 2.4), new("item", "Item", 2.4), new("answer", "Answer", 1.1), new("record", "Where to record it", 2)],
                items.Select(i => new object?[] { i.Part, Parts[i.Part - 1], i.Name, i.Of == 0 ? "Not stated" : i.Answer, i.Of > 0 && i.Stated >= i.Of ? null : i.Where })),
            .. Part(1, [Priorities(own), .. MigrationPlanReport.Risk(p)]),
            .. Part(2,
            [
                new MetricSection("deadlines", "Milestones against the federal dates", "The memo has high value assets, high impact systems and other sensitive systems use PQC for key establishment by the end of 2030 and for signatures in 2031, and all others by 2035. Counted by earliest date.",
                    [Late("keyLate", "Key exchange milestones later than December 31, 2030", "keyEstablishment", KeyDeadline), Late("signatureLate", "Signature milestones later than December 31, 2031", "signature", SignatureDeadline)]),
                .. MigrationPlanReport.Milestones(p.Schedule).Where(s => s.Key != TlsSection),
            ]),
            .. Part(3,
            [
                new MetricSection("tlsDeadline", "TLS 1.3 by January 2, 2030", unplacedNote,
                [
                    new("tls13", "Server addresses where TLS 1.3 was seen", ReportBuilders.Reported(Rate.Of(tls.Count(t => t.State == Seen), tls.Count), tls.Count(t => t.State != Unread))),
                    Late("tlsLate", "TLS milestones later than January 2, 2030", "tls", TlsDeadline),
                ]),
                .. MigrationPlanReport.Milestones(p.Schedule).Where(s => s.Key == TlsSection),
                AuditRegisters.Table("tlsVersions", "TLS versions by server address", "What connections used or scans found on offer in the period." + (unplacedNote is null ? "" : " " + unplacedNote),
                    [new("system", "System", 1.6), new("address", "Address", 2), new("versions", "Versions seen", 1.6), new("tls13", "TLS 1.3", 1.4)], tls.Select(t => new object?[] { t.System, t.Address, t.Versions, t.State })),
            ]),
            .. Part(4,
            [
                AuditRegisters.Table("inventoryTools", "Automated sources of the inventory", "Each data source and the reader that feeds the inventory.",
                    [new("name", "Data source", 2.4), new("mapping", "Read as", 2), new("status", "Status", 1), new("lastGoodRunAt", "Last good run", 1.4)], d.Sources.Select(s => new object?[] { s.Name, $"{s.AdapterKind} {s.AdapterVersion}", s.Status, s.LastGoodRunAt })),
                .. ReportBuilders.Coverage(p.Coverage),
            ]),
            .. Part(5,
            [
                AuditRegisters.Table("agility", "What each system needs to change its cryptography", "From what is on record, with the facts that decide it. The hardest one counts: a part that needs equipment or a release is not made up for by one that needs a setting. This is not a score.",
                    [new("system", "System", 1.6), new("needs", "Answer", 1.4), new("because", "Because", 5)],
                    agility.Select(a => new object?[] { a.System, Needs(a.Found?.Verdict), Because(a.Found) })),
                AuditRegisters.Table("changePaths", "How each product can be changed", "Stated by the owners. A change by configuration is the most agile, new equipment the least.",
                    [new("product", "Product", 1.8), new("release", "Release", 1), new("pathKind", "Changed by", 1.2), new("leadDays", "Notice (days)", 0.8), new("needsOutage", "Needs an outage", 0.9), new("notes", "Notes", 2.4)],
                    d.ChangePaths.Select(f => new object?[] { f.Product, f.Release, AuditRegisters.Category(f.Attributes.GetValueOrDefault("pathKind")), f.Attributes.GetValueOrDefault("leadDays"), AuditRegisters.YesNo(f.Attributes.GetValueOrDefault("needsOutage")), f.Attributes.GetValueOrDefault("notes") })),
                .. MigrationPlanReport.Dependencies(p).Where(s => s.Key != SupplierSection),
            ]),
            .. Part(6, MigrationPlanReport.Dependencies(p).Where(s => s.Key == SupplierSection)),
            .. Part(7, MigrationPlanReport.Costs(p.Budget)),
            .. Part(8,
            [
                AuditRegisters.Table("acceptedRisks", "Accepted risks", "Exceptions in force. Each has an end date, and none changes a failed result.",
                    [new("exception", "Exception", 1), new("finding", "Finding", 1), new("justification", "Reason", 2.6), new("measures", "Measures in the meantime", 2.4), new("decidedBy", "Decided by", 1.3), new("expiresAt", "Ends", 1.3)],
                    d.Accepted.OrderBy(e => e.PublicId, StringComparer.Ordinal).Select(e => new object?[] { e.PublicId, e.FindingPublicId, e.Justification, e.CompensatingMeasures, e.DecisionMaker, e.ExpiresAt })),
                .. MigrationPlanReport.Pilots(p.Pilots),
            ]),
            .. Part(9,
            [
                .. MigrationPlanReport.Governance(p.Plan),
                AuditRegisters.Table("roles", "People and roles", "Stated by the owners. The memo gives examples of roles, such as a migration lead, a technical lead, a security architect and system owners.",
                    [new("person", "Person", 2), new("role", "Role", 2), new("team", "Team", 2)],
                    d.Roles.Select(f => new object?[] { f.SubjectKey, f.Attributes.GetValueOrDefault("role"), f.Attributes.GetValueOrDefault("team") })),
            ]),
        ];
    }

    private static string Needs(string? verdict) => verdict switch
    {
        AgilityVerdict.Configuration => "Can change by configuration",
        AgilityVerdict.Release => "Needs a release",
        AgilityVerdict.Equipment => "Needs new equipment",
        _ => "Not known",
    };

    private static List<string> Because(ServiceAgilityDto? found) => found is null ? ["The inventory lists no service for it, so no evidence can be tied to it."]
        : found.Facts.Count == 0 ? ["Nothing on record says how it changes."] : [.. found.Facts.Where(f => f.Verdict == found.Verdict).Select(f => f.Text)];

    /// <summary>The tables people fill, so that no row means nobody stated it.</summary>
    private static readonly HashSet<string> Recorded = new(StringComparer.Ordinal)
    {
        "milestonesTls", "milestonesKeyEstablishment", "milestonesSignature", "exposure", "changePaths", "supplierCommitments", "costTotals", "costLines", "pilotResults", "governance", "roles",
    };

    private const string TlsSection = "milestonesTls", SupplierSection = "supplierCommitments";
    private const string Seen = "Seen", Older = "Only older versions seen", Unread = "Not known";

    /// <summary>The groups the memo puts first, from what the owners stated.</summary>
    private static TableSection Priorities(IReadOnlyList<SystemProfile> own)
    {
        (int Order, string Group, string Reason) Of(SystemProfile s)
        {
            List<string> reasons = [];
            if (AuditRegisters.IsHighValue(s)) reasons.Add("High value asset");
            if (AuditRegisters.IsHighImpact(s)) reasons.Add("High impact (FIPS 199)");
            if (s.ProtectUntil >= Sensitive) reasons.Add(string.Create(CultureInfo.InvariantCulture, $"Data needs protection until {s.ProtectUntil:yyyy-MM-dd}"));
            return reasons.Count > 0 ? (0, "First", string.Join("; ", reasons))
                : s.HighValue is null || s.Said("fips199") is null || s.ProtectUntil is null ? (1, "Not known", "An input is missing.") : (2, "Later", "None of the grounds applies.");
        }
        return AuditRegisters.Table("priorities", "Systems in order of priority", "The memo puts high value assets, high impact systems and data that is still sensitive in 2030 first. An agency can add other systems, such as access control based on public-key certificates.",
            [new("system", "System", 2), new("priority", "Priority", 1), new("reason", "Reason", 3), new("fips199", "FIPS 199 category", 1), new("highValue", "High value asset", 0.9), new("protectUntil", "Protect the data until", 1.1)],
            own.Select(s => (System: s, Priority: Of(s))).OrderBy(x => x.Priority.Order).ThenBy(x => x.System.Name, StringComparer.Ordinal)
                .Select(x => new object?[] { x.System.Name, x.Priority.Group, x.Priority.Reason, AuditRegisters.Category(x.System.Said("fips199")), AuditRegisters.YesNo(x.System.HighValue), x.System.ProtectUntil }));
    }

    /// <summary>The agency's own server addresses. One that matches no system can be a website that people visited, so those are only counted.</summary>
    private static (List<(string? System, string Address, IReadOnlyList<string> Versions, string State)> Own, int Unplaced) Tls(FederalPlanData d)
    {
        var systems = d.Systems.Where(s => s.ServiceId is not null).ToDictionary(s => s.ServiceId!.Value);
        SystemProfile? Of(Guid? id) => id is null ? null : systems.GetValueOrDefault(id.Value);
        // A connection that names no TLS version still shows an address; it does not show that TLS 1.3 is missing there.
        var seen = d.Protocols.Used.Where(u => Cove.Domain.Classification.AlgorithmRegistry.IsTls(u.Protocol)).Select(u => (u.ServiceId, u.Where, u.Version))
            .Concat(d.Protocols.Offered.Where(o => o.Kind == CryptoFunction.ProtocolVersion).Select(o => (o.ServiceId, o.Where, Version: Cove.Domain.Classification.AlgorithmRegistry.TlsVersion(o.Name, o.Name))).Where(o => o.Version is not null)).ToList();
        return ([.. seen.Where(x => Of(x.ServiceId) is { Outside: false })
            .GroupBy(x => (x.ServiceId, x.Where)).Select(g =>
            {
                IReadOnlyList<string> versions = [.. g.Select(x => x.Version).OfType<string>().Distinct().Order(StringComparer.Ordinal)];
                return (Of(g.Key.ServiceId)?.Name, g.Key.Where, versions, versions.Contains("TLS 1.3") ? Seen : versions.Count > 0 ? Older : Unread);
            }).OrderBy(t => t.Item1 is null).ThenBy(t => t.Item1, StringComparer.Ordinal).ThenBy(t => t.Where, StringComparer.Ordinal)], seen.Where(x => Of(x.ServiceId) is null).Select(x => x.Where).Distinct().Count());
    }
}
