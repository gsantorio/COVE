using Cove.Domain.Planning;

namespace Cove.UnitTests;

public sealed class ThreatExposureTests
{
    private static DateOnly? D(string? text) => text is null ? null : DateOnly.ParseExact(text, "yyyy-MM-dd");

    [Theory]
    [InlineData("2035-01-01", "2041-12-31", "2027-09-20", "internet", "exposed", 83, "")]
    [InlineData("2035-01-01", "2035-01-02", "2027-09-20", "internet", "exposed", 0, "")] // one day is still exposed
    [InlineData("2035-01-01", "2041-12-31", "2050-01-01", "internet", "exposed", 83, "")] // a fix after the threat date does not make it shorter
    [InlineData("2035-01-01", "2035-01-01", "2027-09-20", "internet", "safe", null, "")]
    [InlineData("2035-01-01", "2030-01-01", null, null, "safe", null, "")] // no longer secret by then: nothing else is needed to say so
    [InlineData("2035-01-01", "2041-12-31", "2027-09-20", "none", "safe", null, "")]
    [InlineData(null, "2041-12-31", "2027-09-20", "none", "cannotSay", null, "threatDate")]
    [InlineData("2035-01-01", null, "2027-09-20", "internet", "cannotSay", null, "secrecyDate")]
    [InlineData("2035-01-01", "2041-12-31", null, "internet", "cannotSay", null, "fixDate")]
    [InlineData("2035-01-01", null, null, null, "cannotSay", null, "secrecyDate,fixDate,exposedPath")]
    public void Data_is_exposed_safe_or_not_judged_and_a_missing_input_is_named(string? threat, string? until, string? fix, string? path, string state, int? months, string missing)
    {
        var v = ThreatExposure.Judge(D(threat), D(until), D(fix), path);
        Assert.Equal((state, months, missing), (v.State, v.Months, string.Join(',', v.Missing)));
    }

    [Theory]
    [InlineData("2035-01-31", "2035-02-28", 1)] // the last day of a shorter month completes the month
    [InlineData("2035-01-15", "2035-02-14", 0)]
    [InlineData("2035-06-30", "2036-06-30", 12)]
    public void Only_whole_months_count(string threat, string until, int months) =>
        Assert.Equal(months, ThreatExposure.Judge(D(threat), D(until), D("2027-01-01"), "internet").Months);

    [Theory]
    [InlineData(83, 2555, "6 years and 11 months")]
    [InlineData(12, 365, "1 year")]
    [InlineData(1, 31, "1 month")]
    [InlineData(0, 1, "1 day")]
    public void A_span_reads_as_people_say_it(int months, int days, string text) => Assert.Equal(text, ThreatExposure.Span(months, days));

    [Fact]
    public void A_year_counts_from_its_first_day()
    {
        Assert.True(ThreatExposure.TryParse(" 2035 ", out var date, out var yearOnly));
        Assert.Equal((new DateOnly(2035, 1, 1), true), (date, yearOnly));
        Assert.True(ThreatExposure.TryParse("2035-06-30", out date, out yearOnly));
        Assert.Equal((new DateOnly(2035, 6, 30), false), (date, yearOnly));
        foreach (var bad in new[] { null, "", "35", "20x5", "2035-13-01", "30.06.2035" }) Assert.False(ThreatExposure.TryParse(bad, out _, out _));
    }
}
