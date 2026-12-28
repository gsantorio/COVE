using Cove.Domain.Planning;

namespace Cove.UnitTests;

public sealed class PlanScheduleTests
{
    private static readonly DateOnly Jan1 = new(2027, 1, 1);
    private static PlanSchedule.Item Item(string key, int forecastDay, int duration = 0, string status = "planned", int? completedDay = null) =>
        new(key, Jan1.AddDays(forecastDay), duration, status, completedDay is { } d ? Jan1.AddDays(d) : null);

    [Fact]
    public void Dates_that_contradict_each_other_are_said_in_plain_words()
    {
        var today = new DateOnly(2026, 12, 23);
        // Due 15 days after the rule's deadline, whatever the forecast says.
        Assert.Equal(["The target date is 15 days after the policy deadline of Mar 31, 2027."], DateChecks.Milestone(today, new(2027, 4, 15), new(2027, 4, 15), 20, false, new(2027, 3, 31)));
        // On time by target, late by forecast.
        Assert.Equal(["Expected on Apr 1, 2027, 1 day after the policy deadline of Mar 31, 2027."], DateChecks.Milestone(today, new(2027, 3, 1), new(2027, 4, 1), 0, false, new(2027, 3, 31)));
        // 120 days of work in 39 days. Once started, how much is left is not known, so nothing is claimed.
        Assert.Equal(["Needs 120 days of work, but only 39 days are left."], DateChecks.Milestone(today, today.AddDays(39), today.AddDays(39), 120, false, null));
        Assert.Empty(DateChecks.Milestone(today, today.AddDays(39), today.AddDays(39), 120, true, null));
        Assert.Empty(DateChecks.Milestone(today, today.AddDays(39), today.AddDays(39), 39, false, today.AddDays(39)));
        Assert.Equal(["The target date passed 1 day ago."], DateChecks.Milestone(today, today.AddDays(-1), today, 5, false, null));

        Assert.Equal(["Only 23 days are left, but this kind of change needs 30 days."], DateChecks.Finding(today, new(2027, 1, 15), new(2027, 3, 31), 30, false));
        Assert.Empty(DateChecks.Finding(today, new(2027, 1, 15), new(2027, 3, 31), 30, true));
        Assert.Equal(["The work is due 1 day after the policy deadline of Mar 31, 2027."], DateChecks.Finding(today, new(2027, 4, 1), new(2027, 3, 31), 30, false));
        Assert.Equal(DateOnly.MaxValue, DateChecks.Add(today, int.MaxValue));
        Assert.True(DateChecks.Concerns("firmwareVerification", null) && !DateChecks.Concerns("firmwareVerification", "keyEstablishment") && DateChecks.Concerns("keyEstablishment", "keyEstablishment"));
    }

    [Fact]
    public void A_milestone_without_prerequisites_is_reached_at_its_forecast()
    {
        var result = PlanSchedule.Compute([Item("a", 10)], []);
        Assert.Equal((Jan1.AddDays(10), null), (result["a"].EarliestDate, result["a"].DrivenBy));
    }

    [Fact]
    public void The_latest_prerequisite_plus_lag_and_duration_decides_and_is_named()
    {
        var result = PlanSchedule.Compute([Item("a", 10), Item("b", 40), Item("c", 20, duration: 5)], [new("a", "c", 0), new("b", "c", 3)]);
        Assert.Equal((Jan1.AddDays(48), "b"), (result["c"].EarliestDate, result["c"].DrivenBy));
    }

    [Fact]
    public void Notice_and_supplier_dates_hold_a_milestone_and_what_waits_for_it()
    {
        var result = PlanSchedule.Compute([Item("a", 10) with { NotBefore = Jan1.AddDays(120) }, Item("b", 20, duration: 5), Item("c", 200) with { NotBefore = Jan1.AddDays(120) }], [new("a", "b", 0)]);
        Assert.Equal((Jan1.AddDays(120), Jan1.AddDays(125), Jan1.AddDays(200)), (result["a"].EarliestDate, result["b"].EarliestDate, result["c"].EarliestDate));
    }

    [Fact]
    public void A_forecast_later_than_every_prerequisite_stands()
    {
        var result = PlanSchedule.Compute([Item("a", 10), Item("c", 90, duration: 5)], [new("a", "c", 0)]);
        Assert.Equal((Jan1.AddDays(90), null), (result["c"].EarliestDate, result["c"].DrivenBy));
    }

    [Fact]
    public void A_slip_carries_through_a_chain()
    {
        PlanSchedule.Item[] items = [Item("a", 100), Item("b", 0, duration: 10), Item("c", 0, duration: 10)];
        var result = PlanSchedule.Compute(items, [new("a", "b", 0), new("b", "c", 5)]);
        Assert.Equal((Jan1.AddDays(110), Jan1.AddDays(125)), (result["b"].EarliestDate, result["c"].EarliestDate));
    }

    [Fact]
    public void A_cancelled_prerequisite_holds_nothing_up_and_a_finished_one_counts_at_its_completion()
    {
        var result = PlanSchedule.Compute([Item("x", 300, status: "cancelled"), Item("d", 200, status: "done", completedDay: 30), Item("c", 0, duration: 2)], [new("x", "c", 0), new("d", "c", 0)]);
        Assert.Equal((Jan1.AddDays(32), "d"), (result["c"].EarliestDate, result["c"].DrivenBy));
    }

    [Fact]
    public void Milestones_that_wait_for_each_other_are_refused() =>
        Assert.Throws<InvalidOperationException>(() => PlanSchedule.Compute([Item("a", 1), Item("b", 1)], [new("a", "b", 0), new("b", "a", 0)]));

    [Fact]
    public void A_plan_document_survives_a_round_trip_and_rebuilds_the_ordered_path()
    {
        var plan = new PlanDocument
        {
            Site = "west",
            GeneratedAt = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero),
            AsOf = new DateOnly(2026, 12, 22),
            Synthetic = true,
            Services = [new("cmdb:svc1", "Payroll", "cmdb:sys1", "Dana", null, [new("cmdb:seg2", 2, "Gateway to backend", "gw", "db:1433/tcp", null, "Provider Co"), new("cmdb:seg1", 1, "Client to gateway", "clients", "gw:443/tcp", "Payroll Dept", "Provider Co")])],
            Obligations = [new("ob", 1, "Directive", "approved", "Board", "FP-1", new DateOnly(2027, 1, 1), null, [new("service", "cmdb:svc1", "pending"), new("service", "cmdb:other", "confirmed")])],
            Milestones = [new("m2", "Later", "tls", "cmdb:svc1", null, Jan1.AddDays(50), Jan1.AddDays(50), Jan1.AddDays(60), 0, "planned", "m1"), new("m1", "Sooner", "tls", "cmdb:svc1", null, Jan1, Jan1, Jan1, 0, "planned", null), new("mx", "Other", "tls", "cmdb:other", null, Jan1, Jan1, Jan1, 0, "planned", null)],
            Budget = [new("b1", "2027-01", "labour", "Work", 10, 50, 500, "USD", null, null, "cmdb:svc1", null), new("b2", "2027-01", "purchase", "Shared", null, null, 900, "USD", null, "up", null, null)],
            Findings = [new("fnd-000002", "B", "open", "keyEstablishment", "cmdb:svc1", "cmdb:seg1", null), new("fnd-000001", "A", "open", "keyEstablishment", "cmdb:svc1", null, null)],
        };
        var read = PlanReader.Read(PlanReader.Write(plan));
        var view = PlanReader.ServiceView(read, "payroll");
        Assert.NotNull(view);
        Assert.Equal(["Client to gateway", "Gateway to backend"], view.Path.Select(s => s.Name));
        Assert.Equal(["Gateway to backend"], view.UnassignedSegments);
        Assert.Equal(["m1", "m2"], view.Milestones.Select(m => m.Key));
        Assert.Equal("pending", Assert.Single(Assert.Single(view.Obligations).Scope).Status);
        Assert.Equal(["fnd-000001", "fnd-000002"], view.Findings.Select(f => f.Id));
        Assert.Equal(500m, view.DirectBudget);
        Assert.Null(PlanReader.ServiceView(read, "Timekeeping"));
        Assert.Throws<FormatException>(() => PlanReader.Read("""{"schema":"cove.plan/2","site":"x","generatedAt":"2026-01-01T00:00:00Z","asOf":"2026-01-01"}"""u8));
    }
}
