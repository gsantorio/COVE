using System.Globalization;
using Cove.Data.Planning;

namespace Cove.UnitTests;

public sealed class ObligationLibraryTests
{
    private static readonly string[] Pages = ["/systems", "/certificates", "/plan", "/reports"];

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
    public void A_draft_fits_the_limits_of_an_obligation_and_keeps_source_and_date()
    {
        foreach (var i in ObligationLibrary.Current.Items)
        {
            var draft = ObligationLibrary.DraftOf(i);
            Assert.Matches(@"^[\w.-]{1,64}$", draft.Key);
            Assert.True(draft.Title.Length <= 200 && draft.Description!.Length <= 2000 && draft.Authority!.Length <= 400 && draft.ContractBasis!.Length <= 400, i.Key);
            Assert.Equal((i.Date, false), (draft.EffectiveFrom, draft.Fictional));
            Assert.Contains(i.Sources[0].Url, draft.Description, StringComparison.Ordinal);
            Assert.Contains(i.ReadOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), draft.Description, StringComparison.Ordinal);
        }
    }
}
