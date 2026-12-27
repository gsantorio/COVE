using Cove.Data.Planning;
using Cove.Domain.Entities;
using Cove.Domain.Planning;

namespace Cove.UnitTests;

public sealed class GoalWordsTests
{
    private static readonly DateOnly Target = new(2027, 3, 1);

    private static GoalDto Goal(string measure = GoalMeasure.Servers, int done = 9, int notDone = 3, int notKnown = 2, bool known = true, int days = 12) => new(Guid.NewGuid(), "Payments", measure, null, false, 2,
        [new(Guid.NewGuid(), "Payroll", "counted"), new(Guid.NewGuid(), "HR Portal", "counted")], "Dana Whitfield", Target, days, new(done, notDone, notKnown, known, false), done > 0 && notDone + notKnown == 0, null, new(0, 0, 0, 0), "Ana Reyes",
        DateTimeOffset.UnixEpoch, "01");

    [Fact]
    public void The_plan_file_names_the_chosen_systems_only_for_a_reader_who_may_see_them()
    {
        var goal = Goal();
        var seen = GoalWords.ForPlan(goal);
        Assert.Equal(("Payroll, HR Portal", "9 of 14 server addresses quantum-safe", 2, "12 days left", false), (seen.Scope, seen.Progress, seen.NotKnown, seen.Due, seen.Met));
        // Without detail access GoalQueries gives the number and no systems.
        var hidden = System.Text.Encoding.UTF8.GetString(PlanReader.Write(Plan(GoalWords.ForPlan(goal with { Systems = null }))));
        Assert.Contains("2 chosen systems", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("Payroll", hidden, StringComparison.Ordinal);
        Assert.Equal("Whole site", GoalWords.ForPlan(goal with { WholeSite = true, Systems = null }).Scope);
        Assert.Equal("TLS 1.3 only", GoalWords.ForPlan(goal with { Measure = GoalMeasure.Rule, Rule = new(null, null, "TLS 1.3 only", true) }).Rule);
    }

    [Fact]
    public void The_plan_file_starts_with_its_goals_and_holds_no_database_ID()
    {
        var goal = Goal();
        var bytes = PlanReader.Write(Plan(GoalWords.ForPlan(goal)) with { ChangeLog = [new(DateTimeOffset.UnixEpoch, "ana", "goal", GoalWords.LogKey(goal.Id.ToString(), new Dictionary<string, string> { [goal.Id.ToString()] = goal.Name }), "created", null, "x", null)] });
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.True(text.IndexOf("\"goals\"", StringComparison.Ordinal) < text.IndexOf("\"services\"", StringComparison.Ordinal));
        Assert.DoesNotContain(goal.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        var read = PlanReader.Read(bytes);
        Assert.Equal(("Payments", Target), (Assert.Single(read.Goals).Name, read.Goals[0].TargetDate));
        Assert.Equal("Payments", Assert.Single(read.ChangeLog).SubjectKey);
        Assert.Equal("deleted goal", GoalWords.LogKey(Guid.NewGuid().ToString(), new Dictionary<string, string>()));
        Assert.Equal("Old goal", GoalWords.LogKey("Old goal", new Dictionary<string, string>()));
        // A plan from before goals still reads.
        Assert.Empty(PlanReader.Read("""{"schema":"cove.plan/1","site":"x","generatedAt":"2026-01-01T00:00:00Z","asOf":"2026-01-01"}"""u8).Goals);
    }

    [Theory]
    [InlineData(GoalMeasure.Servers, 0, 0, 0, false, "No server address to count yet.")]
    [InlineData(GoalMeasure.Certificates, 0, 0, 3, false, "Not known: no certificate can be judged yet.")]
    [InlineData(GoalMeasure.Rule, 1, 1, 0, true, "1 of 2 systems without an open finding")]
    [InlineData(GoalMeasure.Certificates, 1200, 800, 0, true, "1,200 of 2,000 certificates quantum-safe")]
    public void A_goal_without_a_figure_says_why(string measure, int done, int notDone, int notKnown, bool known, string expected) => Assert.Equal(expected, GoalWords.Progress(Goal(measure, done, notDone, notKnown, known)));

    [Fact]
    public void The_most_pressing_goal_comes_first()
    {
        GoalDto G(string name, int days, bool met = false) => Goal(days: days) with { Name = name, Met = met, TargetDate = Target.AddDays(days) };
        Assert.Equal(["over", "soon", "far", "met"], GoalWords.ByUrgency([G("far", 90), G("met", -5, met: true), G("soon", 3), G("over", -1)]).Select(g => g.Name));
        Assert.Equal(["1 day over", "Due today", "1 day left", "Met"], new[] { G("a", -1), G("b", 0), G("c", 1), G("d", 9, met: true) }.Select(GoalWords.Due));
    }

    private static PlanDocument Plan(PlanGoal goal) => new() { Site = "west", GeneratedAt = DateTimeOffset.UnixEpoch, AsOf = Target, Goals = [goal] };
}
