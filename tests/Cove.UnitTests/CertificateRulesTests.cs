using System.Globalization;
using Cove.Data.Certificates;
using Cove.Data.Queries;
using Cove.Data.Tls;

namespace Cove.UnitTests;

/// <summary>The falling limit on public certificates, and how a public authority is told from the organization's own.</summary>
public sealed class CertificateRulesTests
{
    private static DateTimeOffset On(string day) => DateTimeOffset.Parse(day, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static readonly PublicRoot Root = PublicRoots.All.Single(r => r.Name == "ISRG Root X1");
    private static string Print(char c) => new(c, 64);

    [Theory]
    [InlineData("2026-03-14T23:59:59", 398)]
    [InlineData("2026-03-15", 200)]
    [InlineData("2027-03-14", 200)]
    [InlineData("2027-03-15", 100)]
    [InlineData("2029-03-14", 100)]
    [InlineData("2029-03-15", 47)]
    public void The_limit_follows_the_day_of_issue(string day, int days) => Assert.Equal(days, CertificateLifetimes.LongestOn(On(day)));

    [Fact]
    public void Only_the_next_certificate_meets_the_limit_and_one_that_fits_it_is_left_alone()
    {
        var now = On("2026-12-01");
        // Issued before the first step for a year: valid until its end, and the next one is issued then.
        Assert.Equal(200, CertificateLifetimes.ShorterNext(On("2026-01-01"), On("2027-01-01"), now));
        // Exactly at the limit of today, and renewed after the next step.
        Assert.Equal(100, CertificateLifetimes.ShorterNext(On("2026-11-01"), On("2026-11-01").AddDays(200), now));
        Assert.Null(CertificateLifetimes.ShorterNext(On("2026-08-01"), On("2026-08-01").AddDays(200), now));
        Assert.Null(CertificateLifetimes.ShorterNext(On("2026-11-01"), On("2026-11-01").AddDays(90), now));
        // Already over: it is renewed now, not on the day it ended.
        Assert.Equal(200, CertificateLifetimes.ShorterNext(On("2025-02-01"), On("2026-02-01"), now));
    }

    [Theory]
    [InlineData(365, 200, 2)]
    [InlineData(365, 100, 4)]
    [InlineData(365, 47, 8)]
    [InlineData(90, 200, 5)]
    [InlineData(90, 47, 8)]
    [InlineData(6, 47, 61)]
    [InlineData(null, 100, 4)]
    public void A_shorter_life_means_more_renewals(int? own, int limit, int renewals) => Assert.Equal(renewals, CertificateLifetimes.RenewalsPerYear(own, limit));

    private static CertificateDto Public(int n, int days, int? next = null) => new(new Guid(n, 0, 0, new byte[8]), Print('a'), "x.example.test", [], null, null, On("2026-01-01"), On("2026-01-01").AddDays(days), 1, null, null, "classical", null, "classical", "observed", "observed", 1, "", [], null, "scan")
    { Issuer = new(CertificateIssuerDto.Public, false, "", false) { Renewed = true }, RenewalLimitDays = next };

    [Fact]
    public void Renewals_are_counted_for_each_owner_with_no_owner_as_a_group_of_its_own_at_the_end()
    {
        CertificateDto[] some = [Public(1, 365, 200), Public(2, 365, 200), Public(3, 90), Public(4, 365, 100)];
        var owners = new Dictionary<Guid, string> { [some[0].Id] = "Ana", [some[1].Id] = "Ben", [some[2].Id] = "Ben" };
        var counted = LifetimeQueries.Count(some, owners);
        Assert.Equal((4, 3), (counted.Certificates, counted.Longer));
        Assert.Equal([200, 100, 47], counted.Steps.Select(s => s.Days));
        Assert.Equal([11, 17, 32], counted.RenewalsPerYear);
        Assert.Equal(["Ben 2: 7 9 16", "Ana 1: 2 4 8", " 1: 2 4 8"], counted.Owners!.Select(o => $"{o.Name} {o.Certificates}: {string.Join(' ', o.RenewalsPerYear)}"));
        Assert.Null(LifetimeQueries.Count(some, null).Owners);
    }

    [Fact]
    public void The_shipped_list_names_its_source_and_every_root_by_fingerprint()
    {
        Assert.StartsWith("https://", PublicRoots.SourceUrl, StringComparison.Ordinal);
        Assert.Equal(new DateOnly(2026, 12, 27), PublicRoots.ReadOn);
        Assert.True(PublicRoots.All.Count > 100);
        Assert.All(PublicRoots.All, r => Assert.Matches("^[0-9a-f]{64}$", r.Sha256));
        Assert.All(PublicRoots.All, r => Assert.False(string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Organization)));
        // As browsers show it: https://letsencrypt.org/certificates/
        Assert.Equal("96bcec06264976f37460779acf28c5a7cfe8a3c0aae11a8ffcee05c0bddf08c6", Root.Sha256);
    }

    private static (string Kind, bool Certain) Told(ChainLink certificate, ChainLink[]? above = null, AddedAuthority[]? added = null, bool ownService = false)
    {
        var issuer = new CertificateIssuers(above ?? [], added ?? []).Of(certificate, ownService).Issuer;
        Assert.NotEmpty(issuer.Basis);
        return (issuer.Kind, issuer.Certain);
    }

    [Fact]
    public void Without_a_chain_it_is_not_known()
    {
        Assert.Equal(("unknown", false), Told(new(Print('1'), "a.example.test", "R11", null)));
        Assert.Equal(("unknown", false), Told(new(Print('1'), "a.example.test", null, null)));
        // Its own name is not evidence of who issued it.
        Assert.Equal(("unknown", false), Told(new(Print('1'), Root.Name, "Some CA", null)));
    }

    [Fact]
    public void A_name_on_the_list_only_appears_to_be_public_and_a_fingerprint_proves_it()
    {
        ChainLink leaf = new(Print('1'), "a.example.test", "R11", null), middle = new(Print('2'), "R11", Root.Name, null);
        Assert.Equal(("public", false), Told(leaf, [middle]));
        // The root itself is on record, yet the way to it went by names.
        ChainLink root = new(Root.Sha256, Root.Name, Root.Name, null);
        Assert.Equal(("public", false), Told(leaf, [middle, root]));
        Assert.Equal(("public", true), Told(leaf with { IssuerSha256 = Print('2') }, [middle with { IssuerSha256 = Root.Sha256 }, root]));
        // Another certificate that took the name of a public root.
        Assert.Equal(("unknown", false), Told(leaf, [middle, root with { Sha256 = Print('3') }]));
    }

    [Fact]
    public void A_chain_to_another_root_appears_not_to_be_public_and_a_mark_or_the_own_service_says_so_for_sure()
    {
        ChainLink leaf = new(Print('1'), "a.example.test", "Issuing CA", null), middle = new(Print('2'), "Issuing CA", "Corp Root", null);
        Assert.Equal(("own", false), Told(leaf, [middle]));
        Assert.Equal(("own", false), Told(new(Print('1'), "device", "device", null)));
        Assert.Equal(("own", true), Told(leaf, ownService: true));
        Assert.Equal(("own", true), Told(leaf with { IssuerSha256 = Print('2') }, [middle], [new(Print('2'), "Issuing CA")]));
        // A person's mark counts before a name on the list.
        Assert.Equal(("own", false), Told(leaf, [middle with { Issuer = Root.Name }], [new(Print('9'), Root.Name)]));
        // Names that point at each other end the search.
        Assert.Equal(("own", false), Told(leaf, [middle with { Issuer = "Other CA" }, new(Print('4'), "Other CA", "Issuing CA", null)]));
    }
}
