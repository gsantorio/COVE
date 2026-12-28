using System.Globalization;
using Cove.Data.Planning;

namespace Cove.UnitTests;

public sealed class ObligationLibraryTests
{
    private static readonly string[] Pages = ["/systems", "/certificates", "/plan", "/reports", "/cboms", "/boms/suppliers"];

    [Fact]
    public void Every_entry_has_its_source_the_day_it_was_read_and_a_date_or_the_words_of_the_source()
    {
        var library = ObligationLibrary.Current;
        Assert.Equal(1, library.Version);
        Assert.Equal(library.Items.Count, library.Items.Select(i => i.Key).Distinct().Count());
        foreach (var i in library.Items)
        {
            Assert.True(i.Date is null != i.When is null, i.Key);
            Assert.Contains(i.Force, (string[])["requirement", "recommendation"]);
            Assert.NotEmpty(i.Sources);
            Assert.All(i.Sources, s => Assert.StartsWith("https://", s.Url, StringComparison.Ordinal));
            Assert.True(i.ReadOn <= library.PreparedOn && i.ReadOn > new DateOnly(2026, 1, 1), i.Key);
            Assert.NotEmpty(i.Proof);
            Assert.All(i.Proof, p => Assert.Contains(p.Path, Pages));
            Assert.False(string.IsNullOrWhiteSpace(i.Issuer) || string.IsNullOrWhiteSpace(i.AppliesTo) || string.IsNullOrWhiteSpace(i.Summary), i.Key);
        }
        Assert.Equal(library.Items.OrderBy(i => i.Date ?? DateOnly.MaxValue).Select(i => i.Date), library.Items.Select(i => i.Date));
    }

    [Fact]
    public void A_day_the_source_does_not_name_is_called_ours()
    {
        foreach (var (key, words) in new[] { ("us-m-26-15-plan", "is our count"), ("nist-ir-8547-2030", "is our reading"), ("nist-ir-8547-2035", "is our reading"), ("pci-dss-12-3-3", "not read at the source") })
            Assert.Contains(words, ObligationLibrary.DraftOf(ObligationLibrary.Current.Items.Single(i => i.Key == key)).Description, StringComparison.Ordinal);
    }

    [Fact]
    public void What_rests_on_a_timeline_that_will_change_says_so_and_guesses_no_new_date()
    {
        const string said = "NIST announced on December 3, 2026 that it will soon release a revised deprecation timeline; not yet published as of December 27, 2026.";
        foreach (var i in ObligationLibrary.Current.Items)
        {
            var rests = i.Sources.Any(s => s.Title == "NIST IR 8547");
            Assert.Equal(rests ? said : null, i.Notice);
            if (!rests) continue;
            // The day goes along with the draft, and the statement it comes from is among the sources.
            Assert.StartsWith(said, ObligationLibrary.DraftOf(i).Description, StringComparison.Ordinal);
            Assert.Contains(i.Sources, s => s.Url.StartsWith("https://www.nist.gov/pqc/", StringComparison.Ordinal));
        }
        Assert.Equal(2, ObligationLibrary.Current.Items.Count(i => i.Notice is not null));
        Assert.Equal(said, Cove.Data.Policy.PolicyTemplates.Find("nist-ir-8547")!.NotCovered[0]);
    }

    [Theory]
    [InlineData("in-rbi", 4, "not an RBI rule")]
    [InlineData("in-cert-in", 1, "calls it a recommendation")]
    [InlineData("jp-cryptrec", 1, "A list to refer to, not a date")]
    [InlineData("g7-ceg", 2, "no regulatory expectation")]
    [InlineData("au-asd", 3, "A recommendation")]
    public void A_book_that_is_no_rule_says_what_it_is(string prefix, int count, string words)
    {
        var entries = ObligationLibrary.Current.Items.Where(i => i.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        Assert.Equal(count, entries.Count);
        Assert.All(entries, i => Assert.Equal("recommendation", i.Force));
        Assert.All(entries, i => Assert.Contains(words, i.Summary, StringComparison.Ordinal));
    }

    [Fact]
    public void A_date_that_the_G7_group_only_reports_is_not_given_as_its_own()
    {
        var entry = ObligationLibrary.Current.Items.Single(i => i.Key == "g7-ceg-2035");
        Assert.Contains("other guidance", entry.Title, StringComparison.Ordinal);
        Assert.Contains("guidance in several jurisdictions often points to 2035", entry.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("By 2035", ObligationLibrary.DraftOf(entry).Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_draft_fits_the_limits_of_an_obligation_and_keeps_source_and_date()
    {
        foreach (var i in ObligationLibrary.Current.Items)
        {
            var draft = ObligationLibrary.DraftOf(i);
            Assert.Matches(@"^[\w.-]{1,64}$", draft.Key);
            Assert.True(draft.Title.Length <= 200 && draft.Description!.Length <= 2000 && draft.Authority!.Length <= 400 && draft.ContractBasis!.Length <= 400, i.Key);
            Assert.Equal((i.Date, false), (draft.EffectiveFrom, draft.Fictional));
            Assert.Contains(i.Sources[0].Url, draft.Description, StringComparison.Ordinal);
            Assert.Contains(i.ReadOn.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture), draft.Description, StringComparison.Ordinal);
        }
    }
}
