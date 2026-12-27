using System.Text.RegularExpressions;
using Cove.Data;
using Cove.Data.Reporting;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Cove.ReportTests;

public sealed class ScheduleTests
{
    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(null, "06:00", null, "2026-12-22T05:59:00Z", "2026-12-22T06:00:00Z", 1440)]
    [InlineData(null, "06:00", null, "2026-12-22T06:00:00Z", "2026-12-23T06:00:00Z", 1440)]
    [InlineData(null, "06:00", "monday", "2026-12-22T05:00:00Z", "2026-12-28T06:00:00Z", 10080)] // 22 December 2026 is a Tuesday
    [InlineData(null, "06:00", "Tuesday", "2026-12-22T05:00:00Z", "2026-12-22T06:00:00Z", 10080)]
    [InlineData(null, "23:30", null, "2026-12-22T01:00:00+02:00", "2026-12-21T23:30:00Z", 1440)]
    [InlineData(90, null, null, "2026-12-22T05:59:00Z", "2026-12-22T07:29:00Z", 90)]
    public void The_first_run_follows_the_rule_in_utc(int? minutes, string? daily, string? weekday, string now, string expected, int interval)
    {
        var cadence = ReportCadence.Create(minutes, daily, weekday);
        Assert.Equal(At(expected), cadence.First(At(now)));
        Assert.Equal(interval, cadence.IntervalMinutes);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(60, "06:00", null)]
    [InlineData(14, null, null)]
    [InlineData(44641, null, null)]
    [InlineData(60, null, "monday")]
    [InlineData(null, "6:00", null)]
    [InlineData(null, "24:00", null)]
    [InlineData(null, "06:00", "1")]
    [InlineData(null, "06:00", "someday")]
    public void A_rule_that_is_not_one_of_the_three_forms_is_refused(int? minutes, string? daily, string? weekday) =>
        Assert.Equal("invalid_schedule", Assert.Throws<ReportException>(() => ReportCadence.Create(minutes, daily, weekday)).Code);

    [Fact]
    public void Missed_runs_are_made_up_for_once_and_the_time_of_day_is_kept()
    {
        var due = At("2026-12-01T06:00:00Z");
        Assert.Equal(At("2026-12-02T06:00:00Z"), ReportCadence.Next(due, 1440, due));
        Assert.Equal(At("2026-12-02T06:00:00Z"), ReportCadence.Next(due, 1440, due.AddSeconds(30)));
        Assert.Equal(At("2026-12-05T06:00:00Z"), ReportCadence.Next(due, 1440, At("2026-12-04T09:00:00Z")));
        Assert.Equal(At("2026-12-05T06:00:00Z"), ReportCadence.Next(due, 1440, At("2026-12-04T06:00:00Z")));
    }

    [Fact]
    public void The_grant_names_what_was_lost()
    {
        RoleBinding Binding(string role, bool export) => new() { SiteId = TestData.Id(1), SubjectKind = "user", Subject = "demo:x", Role = role, ExportEntitlement = export };
        Assert.Null(ReportAuthorization.Problem([Binding(Roles.Analyst, true)], [Roles.Analyst]));
        Assert.Equal("site_membership_lost", ReportAuthorization.Problem([], [Roles.Analyst]));
        Assert.Equal("export_entitlement_lost", ReportAuthorization.Problem([Binding(Roles.Analyst, false)], [Roles.Analyst]));
        Assert.Equal("role_lost", ReportAuthorization.Problem([Binding(Roles.ExecutiveViewer, true)], [Roles.Analyst]));
    }

    [Fact]
    public void Settings_survive_storage()
    {
        var settings = new ReportScheduleSettings(ReportCatalog.NormalizeFilters(ReportKinds.OwnerActions, null), 1440, ReportCadence.Create(null, "06:00", "friday"), "user", new ReportGrant([TestData.Id(3)], [Roles.Analyst]), "role_lost");
        var read = ReportScheduleSettings.Read(new ReportDefinition { Name = "x", Kind = ReportKinds.OwnerActions, Format = "csv", CreatedBy = "demo:x", FiltersJson = settings.Write() });
        Assert.Equal(("active", 1440, "06:00", DayOfWeek.Friday, "role_lost"), (read.Filters["status"], read.WindowMinutes, read.Cadence.DailyAt, read.Cadence.OnDay, read.StoppedReason));
        Assert.Equal(settings.Grant.BindingIds, read.Grant.BindingIds);
    }

    private static DbContextOptions<CoveDbContext> Options()
    {
        var options = new DbContextOptionsBuilder<CoveDbContext>();
        options.UseCovePostgres("Host=unused");
        return options.Options;
    }

    /// <summary>A view over a table outside the site policy would return every site. Only the site list itself is allowed, joined by the row's own site.</summary>
    [Fact]
    public void Reporting_views_read_only_tables_under_the_site_policy()
    {
        using var db = new CoveDbContext(Options(), new SiteContext());
        var scoped = CoveDbContext.SiteScopedTables(db.Model);
        foreach (var (name, sql) in BiViewsSql.Views)
        {
            var tables = Regex.Matches(sql, @"public\.""(\w+)""").Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.NotEmpty(tables);
            Assert.Empty(tables.Except([.. scoped, "Sites"]));
            Assert.StartsWith("CREATE OR REPLACE VIEW bi.\"" + name + "\" WITH (security_barrier) AS", sql, StringComparison.Ordinal);
            // The owner of the views can be a superuser, so each names the site itself.
            Assert.Matches(@"WHERE \w\.""SiteId"" = " + Regex.Escape(Cove.Data.Security.RowLevelSecuritySql.CurrentSite), sql);
            foreach (var hidden in new[] { "ExtractJson", "ConfigJson", "CredentialReference", "Justification", "Basis", "Note", "Reason", "DetailsJson", "SourceAddress", "Computer" })
                Assert.DoesNotContain(hidden, sql, StringComparison.Ordinal);
        }
    }
}
