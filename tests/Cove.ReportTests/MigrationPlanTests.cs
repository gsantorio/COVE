using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Cove.Data.Planning;
using Cove.Data.Queries;
using Cove.Domain.Planning;
using Cove.Reporting;
using FactDto = Cove.Data.Planning.FactDto;

namespace Cove.ReportTests;

public sealed class MigrationPlanTests
{
    private static readonly DateOnly Today = new(2026, 12, 3);

    private static MilestoneDto Milestone(int n, string key, string track, DateOnly target, DateOnly earliest, params string[] prerequisites) =>
        new(TestData.Id(n), key, key + " title", track, TestData.Id(1), "Payroll", "Dana Whitfield", target, target, earliest, earliest.DayNumber - target.DayNumber, 10, "planned", null, prerequisites.FirstOrDefault(), prerequisites, "01");

    internal static MigrationPlanData Data()
    {
        var tls = Milestone(10, "tls-gateway", "tls", new(2027, 3, 1), new(2027, 8, 1));
        var kx = Milestone(11, "kx-clients", "keyEstablishment", new(2027, 4, 15), new(2027, 8, 31), "tls-gateway");
        var sig = Milestone(12, "sig-chain", "signature", new(2027, 9, 1), new(2027, 9, 30), "kx-clients");
        TrackDto Track(string t, params MilestoneDto[] m) => new(t, m.Length, m.Count(x => x.SlipDays > 0), m.Length == 0 ? null : m.Max(x => x.TargetDate), m.Length == 0 ? null : m.Max(x => x.EarliestDate));
        var window = TestData.From;
        // One upgrade, two consuming services, windows that do not meet.
        var upgrade = new UpgradeDto(TestData.Id(20), "gateway-9", "Gateway upgrade", "Example Gateway", "9.0", null, "planned",
            [new(TestData.Id(1), "Payroll", window, window.AddHours(4), null, null), new(TestData.Id(2), "HR Portal", window.AddDays(7), window.AddDays(7).AddHours(4), null, null)],
            null, null, [new("HR Portal", "Payroll", "The maintenance windows of these services do not overlap.")], []);
        BudgetLineDto Line(int n, string key, string period, string category, decimal? hours, decimal amount, string? up, Guid? service, bool withdrawn = false) =>
            new(TestData.Id(n), key, period, category, key, hours, hours is null ? null : 100m, amount, "USD", null, up, service, service is null ? null : "Payroll", null, withdrawn);
        var budget = new BudgetDto(
            [Line(30, "up-labour", "2027-02", "labour", 40m, 4000.00m, "gateway-9", null), Line(31, "up-license", "2027-02", "purchase", null, 5000.00m, "gateway-9", null), Line(32, "payroll-test", "2027-03", "labour", 10m, 1000.00m, null, TestData.Id(1)), Line(33, "gone", "2027-03", "purchase", null, 700.00m, null, null, withdrawn: true)],
            [new("2027-02", "USD", 4000m, 5000m, 9000m, 40m), new("2027-03", "USD", 1000m, 0m, 1000m, 10m)], [new("all", "USD", 5000m, 5000m, 10000m, 50m)],
            [new(TestData.Id(2), "HR Portal", "USD", 0m, 9000m), new(TestData.Id(1), "Payroll", "USD", 1000m, 9000m)]);
        FactDto Pilot(int n, string outcome) => new(TestData.Id(n), "pilotResult", "service", "Payroll", null, null, new Dictionary<string, string> { ["clientBuild"] = "Client 5.0", ["serverBuild"] = "Server 9." + n, ["outcome"] = outcome, ["testedAt"] = "2026-11-18" },
            null, null, null, "tested", null, null, TestData.Id(1), null, null, null);
        return new MigrationPlanData(
            new PlanDocument
            {
                Site = "west",
                GeneratedAt = TestData.Generated,
                AsOf = Today,
                Services = [new("west-cmdb:svc-1", "Payroll", null, "Dana Whitfield", "leads@example.test", [new("s:1", 1, "Clients to gateway", null, "gw:443/TCP", "HR", null)]), new("west-cmdb:svc-2", "HR Portal", null, null, null, [])],
                MissingInputs = ["Service HR Portal: no service owner."],
            },
            new ObligationsDto(
                [new(TestData.Id(40), "fictional-kx", 1, "Fictional directive", null, "approved", "Fictional Review Board", "FP-1", new(2027, 1, 1), null, true, "a", TestData.From, "b", TestData.From, "REF", "01"), new(TestData.Id(41), "fictional-sig", 1, "Fictional draft", null, "draft", null, null, null, null, true, "a", TestData.From, null, null, null, "01")],
                [new(TestData.Id(42), "fictional-kx", "service", TestData.Id(1), "Payroll", "confirmed", "a", TestData.From, "b", TestData.From, null, "01"), new(TestData.Id(43), "fictional-kx", "service", TestData.Id(2), "HR Portal", "pending", "a", TestData.From, null, null, null, "01")], 1, 1, 0),
            TestData.Executive().Coverage, [],
            [
                new(TestData.Id(50), "service", "Payroll", null, TestData.Id(1), "Salary history", new(2040, 1, 1), "internet", 200, new(2027, 6, 21), 4577, true, []),
                new(TestData.Id(51), "service", "HR Portal", null, TestData.Id(2), null, null, "internet", null, null, null, null, ["protectUntil or protectYears", "replacementLeadDays"]),
            ],
            [upgrade], [new("Example Gateway", "8.4", 2, ["installed"], null, null, null, null, null, null, false, false, true)],
            new ScheduleDto([tls, kx, sig], [Track("tls", tls), Track("keyEstablishment", kx), Track("signature", sig), Track("serviceClosure"), Track("other")]),
            budget, [Pilot(60, "passed"), Pilot(61, "failed")], new TrainingDto(2, 1, [new("p-1", ["Engineer"], ["PQC-101"], [], ["PQC-101"]), new("p-2", ["Engineer"], ["PQC-101"], ["PQC-101"], [])], ["Auditor"]), []);
    }

    private static MigrationPlanData Empty() => new(new PlanDocument { Site = "east", GeneratedAt = TestData.Generated, AsOf = Today }, new ObligationsDto([], [], 0, 0, 0), TestData.Executive(flows: 0).Coverage, [], [], [], [], new ScheduleDto([], []),
        new BudgetDto([], [], [], []), [], new TrainingDto(0, 0, [], []), []);

    private static TableSection Table(IReadOnlyList<ReportSection> s, string key) => (TableSection)s.Single(x => x.Key == key);
    private static object? Metric(IReadOnlyList<ReportSection> s, string section, string key) => ((MetricSection)s.Single(x => x.Key == section)).Metrics.Single(m => m.Key == key).Value;
    private static object? Cell(TableSection t, int row, string column) => t.Rows[row][t.Columns.Select((c, i) => (c.Key, i)).Single(c => c.Key == column).i];
    private static byte[] Render(string format, MigrationPlanData data) => ReportRenderer.Render(new ReportDocument(TestData.Metadata(ReportKinds.MigrationPlan, format), MigrationPlanReport.Build(data), null));

    [Fact]
    public void Each_track_has_its_own_table_and_no_section_merges_their_dates()
    {
        var data = Data();
        var sections = MigrationPlanReport.Build(data);
        foreach (var (track, key) in new[] { ("tls", "milestonesTls"), ("keyEstablishment", "milestonesKeyEstablishment"), ("signature", "milestonesSignature") })
        {
            var table = Table(sections, key);
            var expected = Assert.Single(data.Schedule.Milestones, m => m.Track == track);
            Assert.Single(table.Rows);
            Assert.Equal((expected.Key, expected.TargetDate, expected.EarliestDate, expected.SlipDays), (Cell(table, 0, "key"), Cell(table, 0, "targetDate"), Cell(table, 0, "earliestDate"), Cell(table, 0, "slipDays")));
        }
        // An empty track is still shown, and the plan-wide numbers carry counts and the plan date only.
        Assert.Contains("No milestone", Table(sections, "milestonesServiceClosure").Note, StringComparison.Ordinal);
        Assert.Equal(["planAsOf", "services", "milestones", "missingInputs"], ((MetricSection)sections.Single(s => s.Key == "planDate")).Metrics.Select(m => m.Key));
    }

    [Fact]
    public void A_supplier_promise_a_date_conflict_and_an_unproven_completion_are_in_the_report()
    {
        var data = Data();
        var kx = data.Schedule.Milestones.Single(m => m.Track == "keyEstablishment") with
        {
            Status = "done",
            Completion = new("demo:ana.west", TestData.From, "none", "Marked done by demo:ana.west on 2026-12-01. No evidence supports it.", ["Gateway: no traffic has been observed."]),
        };
        var tls = data.Schedule.Milestones.Single(m => m.Track == "tls") with { Warnings = ["Needs 120 days of work, but only 39 days are left."] };
        var promise = new ServiceConstraintDto(TestData.Id(70), TestData.Id(1), "Payroll", "supplierResponse", "Payroll Client", "4.2.0", "installed", ["ws-011"], "Payroll Client 4.2.0 needs release 5.0.0.", "keyEstablishment",
            "Example Payroll Software", "plannedUpgrade", "5.0.0", new(2027, 3, 31), null, new(2027, 3, 31), "SUP-EX-0001", "claimed", true);
        var sections = MigrationPlanReport.Build(data with { Schedule = data.Schedule with { Milestones = [tls, kx] }, Constraints = [promise] });
        Assert.Equal((new DateOnly(2027, 3, 31), "5.0.0", "inventory"), (Cell(Table(sections, "supplierCommitments"), 0, "committedDate"), Cell(Table(sections, "supplierCommitments"), 0, "targetRelease"), Cell(Table(sections, "supplierCommitments"), 0, "linkedBy")));
        Assert.Equal("marked done, no evidence", Cell(Table(sections, "milestonesKeyEstablishment"), 0, "status"));
        Assert.Contains("no traffic has been observed", (string)Cell(Table(sections, "milestonesKeyEstablishment"), 0, "completion")!, StringComparison.Ordinal);
        Assert.Equal(tls.Warnings, (IEnumerable<string>)Cell(Table(sections, "milestonesTls"), 0, "dateConflicts")!);
        // No statement is a gap, not an all-clear.
        Assert.Contains("gap in the record", Table(MigrationPlanReport.Build(data), "supplierCommitments").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Money_equals_the_budget_query_and_a_shared_upgrade_counts_once()
    {
        var data = Data();
        var sections = MigrationPlanReport.Build(data);
        var totals = Table(sections, "costTotals");
        Assert.Single(totals.Rows);
        Assert.Equal((10000m, 5000m, 5000m, 50m), (Cell(totals, 0, "total"), Cell(totals, 0, "labour"), Cell(totals, 0, "purchases"), Cell(totals, 0, "hours")));
        Assert.Equal(data.Budget.Periods.Select(p => (object?)p.Total), Table(sections, "costPeriods").Rows.Select(r => r[^1]));
        var lines = Table(sections, "costLines");
        Assert.Equal(["up-labour", "up-license", "payroll-test"], lines.Rows.Select(r => r[0]));
        // Two services use the upgrade; the lines still add up to the total, and the repeated amount is only in the information column.
        Assert.Equal(10000m, lines.Rows.Sum(r => (decimal)r[lines.Columns.Select(c => c.Key).ToList().IndexOf("amount")]!));
        var services = Table(sections, "costServices");
        Assert.Equal([9000m, 9000m], services.Rows.Select(r => (decimal)r[3]!));
        Assert.Equal(1000m, services.Rows.Sum(r => (decimal)r[2]!));
        Assert.Contains("repeats", services.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Pending_scope_missing_inputs_and_conflicts_are_shown_as_open()
    {
        var sections = MigrationPlanReport.Build(Data());
        Assert.Equal((1, 1, 0), (Metric(sections, "scopeCounts", "pending"), Metric(sections, "scopeCounts", "confirmed"), Metric(sections, "scopeCounts", "notApplicable")));
        var scope = Table(sections, "obligationScope");
        Assert.Equal(("HR Portal", "pending"), (Cell(scope, 0, "subject"), Cell(scope, 0, "status")));
        var exposure = Table(sections, "exposure");
        Assert.Equal(("yes", "not determined"), (Cell(exposure, 0, "longLivedExposure"), Cell(exposure, 1, "longLivedExposure")));
        Assert.Equal(["protectUntil or protectYears", "replacementLeadDays"], (IEnumerable<string>)Cell(exposure, 1, "missingInputs")!);
        Assert.Null(Cell(exposure, 1, "marginDays"));
        Assert.Contains("No threat date is set", exposure.Note, StringComparison.Ordinal);
        Assert.Equal("cannot say", Cell(exposure, 0, "afterThreat"));
        var data = Data();
        var dated = Table(MigrationPlanReport.Build(data with
        {
            ThreatDate = new(new(2035, 1, 1), true, "Board decision.", "x", TestData.From),
            Exposure = [data.Exposure[0] with { ThreatState = "exposed", ExposedMonths = 83, ExposedDays = 2555 }, data.Exposure[1] with { ThreatState = "safe" }],
        }), "exposure");
        Assert.Contains("can read recorded traffic from 2035 (Board decision). Data that must still be secret then is exposed.", dated.Note, StringComparison.Ordinal);
        Assert.Equal(("exposed for 6 years and 11 months", "safe before the threat date"), (Cell(dated, 0, "afterThreat"), Cell(dated, 1, "afterThreat")));
        Assert.Equal(["Approve obligation", "Confirm scope", "Agree a maintenance window"], Table(sections, "unresolvedDecisions").Rows.Select(r => r[0]));
        Assert.Equal("Service HR Portal: no service owner.", Table(sections, "missingInputs").Rows.Single()[0]);
        var governance = Table(sections, "governance");
        Assert.Null(Cell(governance, 0, "owner"));
        Assert.Equal(["Clients to gateway"], (IEnumerable<string>)Cell(governance, 1, "unassignedSegments")!);
        Assert.Equal("unknown", Cell(Table(sections, "lifecycle"), 0, "supportCommitment"));
    }

    [Fact]
    public void A_rate_without_a_denominator_is_not_applicable_in_every_format()
    {
        Assert.Equal(new Rate(1, 2, 0.5), Metric(MigrationPlanReport.Build(Data()), "pilotCounts", "passedRate"));
        foreach (var (section, metric) in new[] { ("discoveryCoverage", "fullCoverage"), ("pilotCounts", "passedRate"), ("trainingCounts", "gapRate") })
            Assert.Null(((Rate)Metric(MigrationPlanReport.Build(Empty()), section, metric)!).Value);
        using var zip = new ZipArchive(new MemoryStream(Render("csv", Empty())), ZipArchiveMode.Read);
        foreach (var name in new[] { "discoveryCoverage", "pilotCounts", "trainingCounts" })
        {
            using var reader = new StreamReader(zip.GetEntry(name + ".csv")!.Open());
            Assert.Contains(",0,0,N/A", reader.ReadToEnd(), StringComparison.Ordinal);
        }
        var json = JsonDocument.Parse(Render("json", Empty())).RootElement.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "pilotCounts");
        Assert.Equal(JsonValueKind.Null, json.GetProperty("metrics").GetProperty("passedRate").GetProperty("rate").ValueKind);
    }

    [Fact]
    public void A_rate_nobody_reported_on_is_not_known_in_the_plan()
    {
        var data = Data();
        var silent = data with
        {
            Pilots = [.. data.Pilots.Select(p => p with { Attributes = new Dictionary<string, string>() })],
            Training = new TrainingDto(2, 0, [new("p-1", ["Engineer"], [], [], []), new("p-2", ["Engineer"], [], [], [])], ["Engineer"]),
        };
        foreach (var (section, metric) in new[] { ("pilotCounts", "passedRate"), ("trainingCounts", "gapRate") })
            Assert.Equal(new Rate(0, 2, null), Metric(MigrationPlanReport.Build(silent), section, metric));
        using var zip = new ZipArchive(new MemoryStream(Render("csv", silent)), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("pilotCounts.csv")!.Open());
        Assert.Contains("Not known (0 of 2 reported),0,2,Not known", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_plan_is_offered_in_every_format_with_its_metadata()
    {
        var kind = ReportCatalog.Find(ReportKinds.MigrationPlan)!;
        Assert.Equal(["pdf", "xlsx", "csv", "json"], kind.Formats);
        Assert.Equal(ReportAudience.Detail, kind.Audience);
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(Render("pdf", Data())), StringComparison.Ordinal);
        using var workbook = new ZipArchive(new MemoryStream(Render("xlsx", Data())), ZipArchiveMode.Read);
        Assert.NotNull(workbook.GetEntry("xl/workbook.xml"));
        var metadata = JsonDocument.Parse(Render("json", Data())).RootElement.GetProperty("metadata");
        Assert.Equal(("synthetic demo data", "detail"), (metadata.GetProperty("notice").GetString(), metadata.GetProperty("audience").GetString()));
        Assert.Equal("cove-migration-plan-rpt-000007.pdf", ReportCatalog.FileName(ReportKinds.MigrationPlan, "pdf", 7));
    }
}
