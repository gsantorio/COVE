using System.Text.Json;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Reporting;

namespace Cove.ReportTests;

internal static class TestData
{
    internal static readonly DateTimeOffset From = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset To = From.AddDays(1);
    internal static readonly DateTimeOffset Generated = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);
    internal static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    internal static ReportMetadata Metadata(string kind, string format, string? notice = "synthetic demo data", IReadOnlyDictionary<string, string>? filters = null) => new()
    {
        ReportId = "rpt-000007",
        Kind = kind,
        Title = ReportCatalog.Find(kind)!.Title,
        Format = format,
        Site = new SiteRef("west", "West Region (synthetic)"),
        Window = new WindowDto(From, To, To.AddHours(1)),
        DataCutoff = To.AddHours(1),
        LatestObservationAt = From.AddHours(15),
        LatestIngestAt = From.AddHours(16),
        Audience = ReportCatalog.Find(kind)!.Audience,
        Filters = filters ?? new Dictionary<string, string>(),
        Sources = [new("west-cmdb", "West CMDB", "cmdb.snapshot", "1.2.3", "fresh", "fixture", From.AddHours(16)), new("west-scan", "West scans", "tenable.nessus-xml", "1.0.0", "neverRun", "unverified", null)],
        Policies = [new("fictional-pq", "Fictional PQ profile", 3, Id(900), true)],
        RegistryVersion = "2026.12-test",
        Exclusions = [new("Training Lab", "FICTIONAL-EXC-014", null, To.AddYears(1))],
        StateBasis = "Test basis.",
        RequestedBy = "demo:ana.west",
        RequestedAt = Generated.AddMinutes(-1),
        GeneratedAt = Generated,
        Notice = notice,
    };

    internal static ReportDocument Document(string format, params object?[][] rows) => new(
        Metadata(ReportKinds.Suppliers, format),
        [
            new TableSection("items", "Items", "A note.", [new("name", "Name"), new("count", "Count"), new("when", "When")], rows, rows.Length),
            new MetricSection("numbers", "Numbers", null, [new("some", "Some rate", Rate.Of(6, 10)), new("none", "Empty rate", Rate.Of(0, 0)), new("left", "Left", 4)]),
        ], rows.Length);

    internal static ExecutiveData Executive(int flows = 10)
    {
        var window = new WindowDto(From, To, To);
        var key = flows == 0 ? new KeySelectionCounts(0, 0, 0, 0, 0, Rate.Of(0, 0)) : new KeySelectionCounts(6, 0, 3, 1, 10, Rate.Of(6, 10));
        var confirmed = flows == 0 ? new ConfirmedCounts(0, 0, 0, 0, 0, Rate.Of(0, 0), 0, 0) : new ConfirmedCounts(5, 0, 2, 0, 7, Rate.Of(5, 7), 3, 0);
        var service = new ServiceSummaryDto(Id(1), "Payroll", new OwnerDto("Dana Whitfield", null, null, null), "high", "production", 2, 1, key, From.AddHours(15), []);
        var systems = flows == 0 ? new List<SystemCoverageDto>() :
        [
            new(Id(10), "Payroll", null, null, null, "partial", false, null, [], ["No current traffic seen on path step 'Gateway to backend'."]),
            new(Id(11), "Training Lab", null, null, null, "unseen", true, "FICTIONAL-EXC-014", [], []),
            new(Id(12), "Intranet", null, null, null, "full", false, null, [], []),
        ];
        return new ExecutiveData(
            new ReadinessDto(window, new FreshnessDto(From, From, flows == 0 ? [] : [Source("west-cmdb", "fresh", "fixture", From), Source("west-scan", "neverRun", "unverified", null)]), key, confirmed, flows == 0 ? [] : [service], 2),
            flows == 0 ? new CoverageDto(window, 0, 0, 0, 0, 0, 0, 0, Rate.Of(0, 0), systems, "Coverage definition.") : new CoverageDto(window, 3, 1, 2, 1, 1, 0, 0, Rate.Of(1, 2), systems, "Coverage definition."),
            flows == 0 ? new CapabilityDto(window, 0, 0, 0, 0, 0, Rate.Of(0, 0), [], "Capability definition.") : new CapabilityDto(window, 2, 1, 0, 1, 4, Rate.Of(2, 4), [], "Capability definition."),
            new AuthenticationCounts(flows, 0, 0, 0),
            [new PolicyRuleResults("Fictional PQ profile", 3, true, "kx-clients", "Clients use an accepted group", "keyEstablishment", 0, 1, 0, 0, 0, 0, From, To), new PolicyRuleResults("Fictional PQ profile", 3, true, "auth", "Payroll server signs with an accepted method", "handshakeAuthentication", 0, 0, 2, 0, 0, 0, From, To)],
            [], [], flows == 0 ? [] : [Certificate(1, "classical", "classical"), Certificate(2, "postQuantum", "postQuantum"), Certificate(3, "postQuantum", "classical"), Certificate(4, "unknown", "unknown")],
            flows == 0 ? [] :
            [
                Exposure(1, "Payroll", new(2041, 12, 31), new(2027, 9, 20)), Exposure(2, "Payroll", new(2030, 1, 1), new(2027, 9, 20)), Exposure(3, "Staff records", new(2036, 6, 30), new(2027, 4, 23)),
                Exposure(4, "Benefits West", new(2029, 1, 1), new(2027, 4, 23)), Exposure(5, "Timekeeping", new(2028, 1, 1), new(2027, 4, 23)),
                new(Id(206), "service", "HR Portal", null, null, null, null, null, null, null, null, null, ["protectUntil or protectYears"]),
            ],
            flows == 0 ? new BudgetDto([], [], [], []) : new BudgetDto([], [new("2026-11", "USD", 0m, 2500m, 2500m, 0m), new("2027-02", "USD", 4000m, 5000m, 9000m, 40m), new("2027-03", "USD", 1000m, 0m, 1000m, 10m)], [new("all", "USD", 5000m, 7500m, 12500m, 50m)], []),
            flows == 0 ? new ScheduleDto([], []) : new ScheduleDto(
            [
                Step(1, "Gateway on TLS 1.3 only", "tls", new(2027, 3, 1)), Step(3, "Issuing CA chain on an approved signature", "signature", new(2027, 9, 1)),
                Step(2, "Payroll clients select a hybrid group", "keyEstablishment", new(2027, 4, 15)) with { Warnings = ["The target date is 15 days after the policy deadline of 2027-03-31.", "A change to Example Gateway Appliance 11.3 takes 270 days' notice. Asked for today, that is 2027-09-20."] },
                Step(4, "Backend hop", "keyEstablishment", new(2029, 1, 1)) with { Status = "done", Completion = new("demo:ana.west", From, "none", "Marked done.", []) },
            ], []),
            new(2026, 12, 3), Synthetic: true, flows == 0 ? null : new(new(2035, 1, 1), true, "Board decision", "demo:ana.west", From), flows == 0 ? null : new(5, 2, 2, 1, 3, 83, 2555));
    }

    /// <summary>A server goal that is not met, due in <paramref name="days"/> days.</summary>
    internal static GoalDto Goal(int n, string name, int days, int done = 9, int notDone = 3, int notKnown = 2) => new(Id(700 + n), name, "servers", null, true, 0, null, "Dana Whitfield", new DateOnly(2026, 12, 3).AddDays(days), days,
        new(done, notDone, notKnown, true, false), notDone + notKnown == 0, null, new(0, 0, 0, 0), "Ana Reyes", From, "01");

    private static SourceStatusDto Source(string code, string status, string verification, DateTimeOffset? last) => new(code, code, "cmdb.snapshot", "1.0.0", status, verification, last, last, null, null, null);
    private static ExposureDto Exposure(int n, string name, DateOnly until, DateOnly earliest) => new(Id(200 + n), "service", name, null, null, "Data", until, "internet", 200, earliest, until.DayNumber - earliest.DayNumber, true, []);
    private static MilestoneDto Step(int n, string title, string track, DateOnly date) => new(Id(400 + n), "step-" + n, title, track, null, null, null, date, date, date, 0, 10, "planned", null, null, [], "01", []);
    internal static CertificateDto Certificate(int n, string key, string signature) => new(Id(300 + n), new string('a', 63) + n, "payroll.example.test", [], null, null, null, To, 0, null, null, key, null, signature, "issued", "declared", 0, "", [], null, "West context");

    internal static ComparisonData Comparison()
    {
        SnapshotDto Snapshot(int n, int policy, int flows) => new(Id(n), "snp-00000" + n, "Snapshot " + n, From, To, To, "ready", "demo:ana.west", To,
            JsonDocument.Parse($$"""{"registryVersion":"2026.12-test","activePolicies":[{"profile":"fictional-pq","version":{{policy}},"versionId":"x"}],"exclusions":[]}""").RootElement,
            JsonDocument.Parse($$"""{"flows":{{flows}}}""").RootElement, "digest" + n);
        var counts = new SnapshotSegmentCounts(Id(1), Id(2), 6, 0, 3, 1, 10, 7, 5);
        return new ComparisonData(Snapshot(1, 1, 10), Snapshot(2, 2, 12),
            new SnapshotComparison("snp-000001", "snp-000002", 1, 3, 9, 2, 1, [Id(501), Id(502)],
            [
                new(Id(1), Id(2), counts, counts with { Hybrid = 8, Classical = 1 }, "both"),
                new(Id(1), Id(3), null, new(Id(1), Id(3), 2, 0, 0, 0, 2, 0, 0), "gained"),
                new(null, null, new(null, null, 0, 0, 1, 0, 1, 0, 0), null, "lost"),
            ], ["changed"], []),
            new Dictionary<Guid, string> { [Id(1)] = "Payroll" }, new Dictionary<Guid, string> { [Id(2)] = "Clients to gateway", [Id(3)] = "Gateway to backend" });
    }

    internal static InventoryData Inventory()
    {
        var system = new ApplicationDto(Id(10), "Payroll", "business", "production", null, "1 - most critical", true, null, null, 1, 1, false, null);
        var service = new ServiceSummaryDto(Id(1), "Payroll", null, null, null, 1, 0, new KeySelectionCounts(0, 0, 0, 0, 0, Rate.Of(0, 0)), null, []);
        var asset = new AssetDto(Id(20), "ws-017", "workstation", null, "payroll-clients", Id(10), "Payroll", ["ws-017.example.test"], [], [], [], "West CMDB", From, null, null);
        return new InventoryData
        {
            Metadata = Metadata(ReportKinds.Inventory, ReportFormats.Json),
            Systems = [system],
            Services = [service],
            ServiceSystems = new Dictionary<Guid, Guid?> { [Id(1)] = Id(10) },
            Segments = [new ServiceSegment { Id = Id(2), NativeKey = "seg-1", ServiceId = Id(1), ServiceNativeKey = "svc-1", Sequence = 1, Name = "Clients to gateway", TargetAssetId = Id(20), TargetAssetNativeKey = "a-1", TargetHostname = "payroll.example.test", TargetPort = 443, TargetTransport = "TCP", CurrentRevisionId = Id(300) }],
            Assets = [asset, asset with { Id = Id(21), Name = "ws-016" }],
            Endpoints = [new Endpoint { Id = Id(30), AssetId = Id(20), Hostname = "payroll.example.test", Port = 443, Transport = "TCP" }],
            Software = [new Deployment { Id = Id(40), NativeKey = "d-1", AssetId = Id(20), AssetNativeKey = "a-1", Product = "OpenJDK", Release = "17.0.9", EvidenceState = "installed", CurrentRevisionId = Id(301) }],
            Certificates = [new CertificateDto(Id(50), new string('a', 64), "payroll.example.test", [], null, null, null, To, 0, null, null, "unknown", null, "unknown", "declared", "declared", 1, "Seen in use once.", [new("serverLeaf", null, Id(60), "payroll.example.test", 443, "observed", "packet", From)], Id(302), "West context")],
            CryptoUses = [new CryptoUseDto("keyEstablishment", "X25519", "0x001D", "classical", "ECDH", ["X25519"], "observed", "packet", "segment", "Payroll / Clients to gateway", Id(1), Id(2), "java.exe", "X25519", null, 3, From, From, null, "2026.12-test")],
            Boms = [new BomSummaryDto(Id(70), null, 1, "1.6", "payroll-app", "1.0", null, null, 2, 1, 0, [], false, "digest", "OpenJDK 17.0.9 on ws-017", "declared", null, From, "West BOMs", Id(303))],
            BomDeployments = new Dictionary<Guid, Guid> { [Id(70)] = Id(40) },
            Suppliers = [new SupplierStatementDto(Id(80), "Example Supplier", "Gateway", "4.2", "roadmap", null, null, null, null, null, "claimed", null, 0, "West context", Id(304), "A claim.")],
            SourceRelationships = [new Relationship { Id = Id(90), NativeKey = "rel-1", ParentNativeKey = "app-1", ChildNativeKey = "a-1", RelationType = "runsOn", CurrentRevisionId = Id(305) }],
            Evidence = new Dictionary<Guid, Guid?> { [Id(10)] = Id(310), [Id(1)] = Id(311), [Id(20)] = Id(312) },
        };
    }
}
