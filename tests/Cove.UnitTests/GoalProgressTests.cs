using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;

namespace Cove.UnitTests;

/// <summary>How a goal is counted: each measure, what is not known, an empty scope, and the days to its date.</summary>
public sealed class GoalProgressTests
{
    private static readonly Guid Payroll = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Hr = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private static EndpointCapabilityDto Address(string status, bool tested = true, params Guid[] systems) =>
        new(Guid.NewGuid(), "srv.example.test", 443, "srv", "Payroll", "Payroll", status, [], [], "", tested ? DateTimeOffset.UnixEpoch : null) { SystemIds = systems };

    private static GoalCountDto Of(params GoalState[] states) => GoalProgress.Count([.. states.Select(s => new GoalItem(Guid.NewGuid(), "x", s))]);

    [Fact]
    public void Server_addresses_count_like_Home_and_what_is_untested_or_stale_is_not_done()
    {
        var items = GoalProgress.Servers([Address("offered"), Address("offered"), Address("offered"), Address("negative"), Address("conflicting"), Address("untested"), Address("untested", tested: false)], null);
        var count = GoalProgress.Count(items);
        Assert.Equal((3, 2, 2, 7), (count.Done, count.NotDone, count.NotKnown, count.Total));
        Assert.True(count.Known);
        Assert.False(count.Met);
        Assert.Single(items, i => i.Stale);
    }

    [Theory]
    [InlineData(2, 2, 0, false)] // Half of the tests are out of date: the count would read as a result.
    [InlineData(3, 2, 0, true)]
    [InlineData(1, 0, 3, true)] // Never tested is not the same as out of date.
    [InlineData(0, 0, 3, false)]
    public void A_count_that_rests_on_too_few_current_tests_is_not_known(int current, int stale, int never, bool known)
    {
        var rows = Enumerable.Repeat("offered", current).Select(s => Address(s)).Concat(Enumerable.Range(0, stale).Select(_ => Address("untested"))).Concat(Enumerable.Range(0, never).Select(_ => Address("untested", tested: false)));
        Assert.Equal(known, GoalProgress.Count(GoalProgress.Servers(rows, null)).Known);
    }

    [Fact]
    public void Chosen_systems_count_their_own_addresses_and_a_shared_one_for_each()
    {
        EndpointCapabilityDto[] rows = [Address("offered", true, Payroll), Address("negative", true, Payroll, Hr), Address("offered", true, Hr), Address("offered")];
        Assert.Equal(2, GoalProgress.Servers(rows, new HashSet<Guid> { Payroll }).Count);
        Assert.Equal(2, GoalProgress.Servers(rows, new HashSet<Guid> { Hr }).Count);
        Assert.Equal(3, GoalProgress.Servers(rows, new HashSet<Guid> { Hr, Payroll }).Count);
        Assert.Equal(4, GoalProgress.Servers(rows, null).Count);
    }

    [Fact]
    public void Nothing_to_count_is_never_met()
    {
        // Every chosen system left the inventory: none is counted any more.
        var count = GoalProgress.Count(GoalProgress.Servers([Address("offered", true, Payroll)], new HashSet<Guid>()));
        Assert.Equal((0, false, false), (count.Total, count.Known, count.Met));
    }

    [Fact]
    public void A_chosen_system_that_gave_nothing_to_count_keeps_the_goal_from_being_met()
    {
        GoalSystemDto[] chosen = [new(Payroll, "Payroll", "counted"), new(Hr, "Hr", "counted"), new(Guid.NewGuid(), "Old", "removed"), new(Guid.NewGuid(), "Lab", "excluded")];
        var silent = GoalProgress.Silent(chosen, [Payroll]);
        Assert.Equal((Hr, GoalState.NotKnown), (Assert.Single(silent).Id, silent[0].State));
        Assert.False(GoalProgress.Count([new GoalItem(Guid.NewGuid(), "a certificate", GoalState.Done), .. silent]).Met);
    }

    [Fact]
    public void An_open_finding_of_something_that_is_gone_counts_unless_it_was_excluded()
    {
        var (gone, excluded) = (Guid.NewGuid(), Guid.NewGuid());
        var item = Assert.Single(GoalProgress.Elsewhere([(Payroll, "Payroll"), (gone, "Old"), (excluded, "Lab")], new HashSet<Guid> { Payroll }, new HashSet<Guid> { excluded }));
        Assert.Equal((gone, "Old", GoalState.NotDone), (item.Id, item.Name, item.State));
    }

    [Fact]
    public void One_missing_of_many_or_a_list_that_was_cut_is_not_met()
    {
        var all = Enumerable.Repeat(GoalState.Done, 1000).ToArray();
        Assert.True(Of(all).Met);
        Assert.False(Of([.. all, GoalState.NotDone]).Met);
        Assert.False(Of([.. all, GoalState.NotKnown]).Met);
        Assert.False((Of(all) with { Cut = true }).Met);
    }

    [Theory]
    [InlineData(CryptoClass.PostQuantum, CryptoClass.Hybrid, GoalState.Done)]
    [InlineData(CryptoClass.PostQuantum, CryptoClass.Classical, GoalState.NotDone)]
    [InlineData(CryptoClass.Classical, CryptoClass.Unknown, GoalState.NotDone)]
    [InlineData(CryptoClass.PostQuantum, CryptoClass.Unknown, GoalState.NotKnown)]
    public void A_certificate_needs_both_its_key_and_its_signature(string key, string signature, GoalState expected) => Assert.Equal(expected, GoalProgress.Certificate(key, signature));

    [Fact]
    public void A_rule_is_done_for_a_system_only_where_it_was_checked()
    {
        (bool, string?) Step(string? result, bool closed = false) => (closed, result);
        Assert.Equal(GoalState.Done, GoalProgress.Rule(false, [Step(AssessmentResult.Pass)]));
        Assert.Equal(GoalState.Done, GoalProgress.Rule(false, [Step(AssessmentResult.Pass), Step(AssessmentResult.InsufficientEvidence, closed: true)]));
        // A closed finding does not stand in for a check that this version of the policy never made.
        Assert.Equal(GoalState.NotKnown, GoalProgress.Rule(false, [Step(AssessmentResult.Pass), Step(null, closed: true)]));
        Assert.Equal(GoalState.NotDone, GoalProgress.Rule(true, [Step(AssessmentResult.Pass)]));
        // No finding is not a pass: nobody looked, or the evidence was missing.
        Assert.Equal(GoalState.NotKnown, GoalProgress.Rule(false, []));
        Assert.Equal(GoalState.NotKnown, GoalProgress.Rule(false, [Step(null)]));
        Assert.Equal(GoalState.NotKnown, GoalProgress.Rule(false, [Step(AssessmentResult.Pass), Step(AssessmentResult.InsufficientEvidence)]));
        Assert.Equal(GoalState.NotKnown, GoalProgress.Rule(false, [Step(AssessmentResult.ConflictingEvidence)]));
    }

    [Fact]
    public void A_system_outside_the_scope_of_the_rule_is_not_counted()
    {
        PolicyRule Rule(string[]? services, string[]? groups) => new() { Key = "k", Title = "K", Purpose = "keyEstablishment", AcceptedAlgorithms = ["X25519MLKEM768"], Scope = new() { Services = services, ClientGroups = groups } };
        Assert.True(GoalProgress.Covers(Rule(["payroll"], null), "Payroll", null));
        Assert.False(GoalProgress.Covers(Rule(["payroll"], null), "HR", null));
        Assert.False(GoalProgress.Covers(Rule(null, ["finance"]), "Payroll", null));
        // Without a scope of its own the rule is for every system, also for one with no path step to check.
        Assert.True(GoalProgress.Applies(Rule(null, null), [], 0));
        Assert.True(GoalProgress.Applies(Rule(["payroll"], ["finance"]), ["Payroll"], 0));
        Assert.False(GoalProgress.Applies(Rule(["payroll"], null), ["HR"], 0));
        Assert.False(GoalProgress.Applies(Rule(null, ["finance"]), ["Payroll"], 0));
    }

    [Fact]
    public void Days_are_counted_across_the_end_of_the_year()
    {
        Assert.Equal(12, GoalProgress.DaysLeft(new(2027, 1, 12), Dec31));
        Assert.Equal(0, GoalProgress.DaysLeft(Dec31, Dec31));
        Assert.Equal(-3, GoalProgress.DaysLeft(Dec31, new(2027, 1, 3)));
    }

    [Fact]
    public void The_day_it_was_met_is_said_only_where_the_daily_record_shows_it()
    {
        static (DateOnly, bool)[] Record(params (int DaysAgo, bool Met)[] days) => [.. days.Select(d => (Dec31.AddDays(-d.DaysAgo), d.Met))];
        Assert.Equal(Dec31.AddDays(-2), GoalProgress.MetOn(Record((3, false), (2, true), (1, true)), Dec31));
        Assert.Equal(Dec31, GoalProgress.MetOn(Record((0, false), (1, false)), Dec31));
        // It was met and lost before: only the last run counts.
        Assert.Equal(Dec31.AddDays(-1), GoalProgress.MetOn(Record((4, true), (2, false), (1, true)), Dec31));
        // A day without a record between the two, or no earlier day at all.
        Assert.Null(GoalProgress.MetOn(Record((5, false), (2, true), (1, true)), Dec31));
        Assert.Null(GoalProgress.MetOn(Record((2, true), (1, true)), Dec31));
        Assert.Null(GoalProgress.MetOn([], Dec31));
    }
}
