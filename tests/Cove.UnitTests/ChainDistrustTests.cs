using System.Globalization;
using Cove.Data.Certificates;
using Cove.Data.Queries;
using Cove.Data.Tls;
using Cove.Domain.Entities;

namespace Cove.UnitTests;

/// <summary>Which certificates root programs stop trusting for an authority above them, and where that cannot be said.</summary>
public sealed class ChainDistrustTests
{
    private static readonly DateTimeOffset Now = On("2026-12-27");
    private static readonly PublicRoot Curve384 = PublicRoots.All.Single(r => r.Name == "GTS Root R4"), Curve256 = PublicRoots.All.Single(r => r.Name == "Amazon Root CA 3");
    private static DateTimeOffset On(string day) => DateTimeOffset.Parse(day, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static string Print(char c) => new(c, 64);
    private static ChainLink Leaf(string issuer, string signed = "ecdsa-with-SHA256") => new(Print('1'), "a.example.test", issuer, null) { SignatureAlgorithm = signed };
    private static ChainLink Authority(char id, string name, string issuer, int bits, string? curve = null, string signed = "ecdsa-with-SHA384") =>
        new(Print(id), name, issuer, null) { Key = new("id-ecPublicKey", bits, curve), SignatureAlgorithm = signed };

    private static ChainDistrustDto? Judge(ChainLink certificate, ChainLink[]? above = null, AddedAuthority[]? added = null, string? end = "2027-06-01", bool tls = true, bool ownService = false)
    {
        var issuers = new CertificateIssuers(above ?? [], added ?? []);
        return issuers.Distrust(certificate, issuers.Of(certificate, ownService).Issuer, tls, end is null ? null : On(end), Now);
    }

    [Fact]
    public void An_authority_with_a_256_bit_curve_in_a_public_chain_makes_it_affected()
    {
        var said = Judge(Leaf("WE1"), [Authority('2', "WE1", Curve384.Name, 256)])!;
        Assert.Equal(("affected", new DateOnly(2027, 3, 15), 78, true), (said.Answer, said.Date!.Value, said.Days!.Value, said.BeforeEnd));
        // The root is on P-384, so the date for roots alone is not its date.
        Assert.Equal(["chrome", "edge", "firefox", "apple"], said.Programs);
        // The scan gave the size only, and the curve is not claimed.
        Assert.Contains("WE1", said.Basis, StringComparison.Ordinal);
        Assert.DoesNotContain("P-256", said.Basis, StringComparison.Ordinal);
        Assert.Contains("(P-256)", Judge(Leaf("WE1"), [Authority('2', "WE1", Curve384.Name, 256, "P-256")])!.Basis, StringComparison.Ordinal);
        // Another curve of the same size is not what the programs named.
        Assert.Equal("notAffected", Judge(Leaf("WE1"), [Authority('2', "WE1", Curve384.Name, 256, "brainpoolP256r1")])!.Answer);
    }

    [Fact]
    public void A_public_chain_without_such_an_authority_is_not_affected()
    {
        var clear = Judge(Leaf("E9"), [Authority('2', "E9", "ISRG Root X2", 384)])!;
        Assert.Equal(("notAffected", true), (clear.Answer, clear.ChainRead));
        Assert.Equal("notAffected", Judge(Leaf("R11", "sha256WithRSAEncryption"), [new(Print('2'), "R11", "ISRG Root X1", null) { Key = new("rsaEncryption", 2048), SignatureAlgorithm = "sha256WithRSAEncryption" }])!.Answer);
        // Its own key does not count.
        Assert.Equal("notAffected", Judge(Leaf("E9") with { Key = new("id-ecPublicKey", 256) }, [Authority('2', "E9", "ISRG Root X2", 384)])!.Answer);
    }

    [Fact]
    public void A_root_that_was_not_sent_is_judged_from_the_shipped_list()
    {
        var root = Judge(Leaf("Middle"), [Authority('2', "Middle", Curve256.Name, 384)])!;
        Assert.Equal(("affected", new DateOnly(2027, 2, 23)), (root.Answer, root.Date!.Value));
        Assert.Contains("windows", root.Programs);
        Assert.Contains("(P-256)", root.Basis, StringComparison.Ordinal);
        Assert.Equal(3, PublicRoots.All.Count(r => r.PublicKey.P256 is true));
        Assert.DoesNotContain(PublicRoots.All, r => r.PublicKey.P256 is null);
        // Four roots are called GlobalSign, on RSA, P-384 and P-256. An RSA signature cannot come from a curve; an ECDSA one can come from two.
        Assert.Equal("notAffected", Judge(Leaf("Middle"), [Authority('2', "Middle", "GlobalSign", 384, signed: "sha384WithRSAEncryption")])!.Answer);
        Assert.Equal("unknown", Judge(Leaf("Middle"), [Authority('2', "Middle", "GlobalSign", 384)])!.Answer);
    }

    [Fact]
    public void Without_the_chain_or_a_key_in_it_the_answer_is_not_known()
    {
        var alone = Judge(Leaf("WE1"))!;
        Assert.Equal(("unknown", null, true), (alone.Answer, alone.Date, alone.BeforeEnd));
        // The chain stops at a name that nothing on record and no list explains.
        Assert.Equal("unknown", Judge(Leaf("Issuing CA"), [Authority('2', "Issuing CA", "Unseen Root", 384)])!.Answer);
        Assert.Equal("unknown", Judge(Leaf("Issuing CA"), [Authority('2', "Issuing CA", "Unseen Root", 256)])!.Answer);
        Assert.Equal("unknown", Judge(Leaf("E9"), [Authority('2', "E9", "ISRG Root X2", 384) with { Key = new("id-ecPublicKey", null) }])!.Answer);
        Assert.Equal("unknown", Judge(Leaf("E9"), [Authority('2', "E9", "ISRG Root X2", 384) with { Key = null }])!.Answer);
        // It names a public root on a curve, and an RSA key signed it: that root did not, and who did is not known.
        Assert.Equal("unknown", Judge(Leaf("Middle"), [Authority('2', "Middle", Curve384.Name, 384, signed: "sha256WithRSAEncryption")])!.Answer);
        // Two authorities have the name, with different keys.
        Assert.Equal("unknown", Judge(Leaf("WE1"), [Authority('2', "WE1", Curve384.Name, 256), Authority('3', "WE1", Curve384.Name, 384)])!.Answer);
        // Over before the first date: nothing to look up.
        Assert.False(Judge(Leaf("WE1"), end: "2027-02-01")!.BeforeEnd);
    }

    [Fact]
    public void An_authority_marked_as_the_organizations_own_raises_no_alarm_and_nothing_is_said_of_its_keys()
    {
        ChainLink issuing = Authority('2', "Issuing CA", "Corp Root", 256), root = Authority('3', "Corp Root", "Corp Root", 256);
        ChainDistrustDto[] all = [Judge(Leaf("Issuing CA"), [issuing, root], [new(root.Sha256, "Corp Root")])!, Judge(Leaf("Issuing CA"), [issuing], [new(Print('9'), "Corp Root")])!, Judge(Leaf("Issuing CA"), [issuing], ownService: true)!];
        Assert.All(all, said =>
        {
            Assert.Equal(("notAffected", false, false), (said.Answer, said.BeforeEnd, said.ChainRead));
            Assert.EndsWith("Chrome, Firefox, Apple and Windows named public authorities only. Edge did not say whether private ones are included.", said.Basis, StringComparison.Ordinal);
        });
        Assert.Null(Judge(issuing, [issuing, root]));
    }

    [Fact]
    public void A_root_that_is_only_missing_from_the_shipped_list_is_judged_by_the_keys_and_never_cleared_with_a_P256_key()
    {
        ChainLink Issuing(int bits) => Authority('2', "Issuing CA", "Other Root", bits);
        ChainLink Root(int bits) => Authority('3', "Other Root", "Other Root", bits);
        // The key of the root counts, and that of an authority below it.
        foreach (var above in new[] { new[] { Issuing(384), Root(256) }, [Issuing(256), Root(384)] })
        {
            var said = Judge(Leaf("Issuing CA"), above)!;
            Assert.Equal(("unknown", true, true, null), (said.Answer, said.BeforeEnd, said.ChainRead, said.Date));
            Assert.EndsWith("is not on Mozilla’s list. Microsoft or Apple may still trust it, and then their dates apply.", said.Basis, StringComparison.Ordinal);
            // Nobody knows that a date applies, so no alert counts to one.
            Assert.False(said.StopsEarly);
        }
        var clear = Judge(Leaf("Issuing CA"), [Issuing(384), Root(384)])!;
        Assert.Equal(("notAffected", true), (clear.Answer, clear.ChainRead));
        // A key that is not on record clears nobody either.
        var unread = Judge(Leaf("Issuing CA"), [Issuing(384), Root(384) with { Key = null }])!;
        Assert.Equal(("unknown", false), (unread.Answer, unread.ChainRead));
        // A certificate that signed itself has no authority above it, whatever its own key.
        Assert.Equal("notAffected", Judge(Leaf("a.example.test") with { Key = new("id-ecPublicKey", 256) })!.Answer);
        // The chain on record stops short of the root.
        Assert.Contains("Edge did not say.", Judge(Leaf("Issuing CA"), [Issuing(256)])!.Basis, StringComparison.Ordinal);
    }

    [Fact]
    public void It_matters_only_when_the_date_comes_before_its_own_end_and_a_certificate_for_no_server_meets_fewer_programs()
    {
        ChainLink[] chain = [Authority('2', "WE1", Curve384.Name, 256)];
        Assert.False(Judge(Leaf("WE1"), chain, end: "2027-03-14")!.StopsEarly);
        Assert.False(Judge(Leaf("WE1"), chain, end: "2027-03-15")!.StopsEarly);
        Assert.True(Judge(Leaf("WE1"), chain, end: "2027-03-16")!.StopsEarly);
        Assert.True(Judge(Leaf("WE1"), chain, end: null)!.StopsEarly);
        Assert.Equal(["apple"], Judge(Leaf("WE1"), chain, tls: false)!.Programs);
    }

    [Fact]
    public void A_public_root_signed_by_an_older_one_ends_the_search_and_a_P256_root_with_another_way_up_is_not_the_root()
    {
        // The older root is on no list. The browser stops at the one it knows.
        Assert.Equal("notAffected", Judge(Leaf("WR1"), [Authority('2', "WR1", Curve384.Name, 384), Authority('3', Curve384.Name, "Older Root", 384)])!.Answer);
        var cross = Judge(Leaf("Middle"), [Authority('2', "Middle", Curve256.Name, 384), Authority('3', Curve256.Name, "Starfield Services Root Certificate Authority - G2", 256, signed: "sha256WithRSAEncryption")])!;
        Assert.Equal(("affected", new DateOnly(2027, 3, 15)), (cross.Answer, cross.Date!.Value));
    }

    [Fact]
    public void Each_program_has_its_own_date_and_source()
    {
        Assert.Equal(["windows 2027-02-23", "chrome 2027-03-15", "edge 2027-03-15", "firefox 2027-03-15", "apple 2027-03-15"], RootPrograms.All.Select(p => $"{p.Id} {p.Date:yyyy-MM-dd}"));
        Assert.All(RootPrograms.All, p => Assert.StartsWith("https://", p.Url, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("id-ecPublicKey", 256, null, true)]
    [InlineData("1.2.840.10045.2.1", 256, "1.2.840.10045.3.1.7", true)]
    [InlineData("ECDSA_P256", null, null, true)]
    [InlineData("prime256v1", null, null, true)]
    [InlineData("ecdsa", 384, null, false)]
    [InlineData("ecdsa", 256, "secp256k1", false)]
    [InlineData("Ed25519", 256, null, false)]
    [InlineData("rsaEncryption", 2048, null, false)]
    [InlineData("rsaEncryption", null, null, false)]
    [InlineData("id-ecPublicKey", null, null, null)]
    [InlineData(null, 256, null, null)]
    public void A_key_is_read_as_the_sources_write_it(string? name, int? bits, string? curve, bool? p256) => Assert.Equal(p256, new AuthorityKey(name, bits, curve).P256);

    [Fact]
    public void An_alert_counts_to_the_day_trust_ends_when_that_comes_first()
    {
        CertificateDto With(int days, ChainDistrustDto? chain) => new(Guid.NewGuid(), Print('a'), "x.example.test", [], null, null, null, null, days, null, null, "classical", null, "classical", "observed", "observed", 1, "", [], null, "scan") { ChainDistrust = chain };
        var alert = new CertificateAlert { Name = "Soon", DaysBefore = 30, CreatedBy = "t" };
        Assert.True(AlertQueries.Matches(alert, With(200, new("affected", new(2027, 3, 15), 30, true, [], ""))));
        Assert.False(AlertQueries.Matches(alert, With(200, new("affected", new(2027, 3, 15), 31, true, [], ""))));
        Assert.False(AlertQueries.Matches(alert, With(200, new("unknown", null, null, true, [], ""))));
        Assert.False(AlertQueries.Matches(new() { Name = "Soon", DaysBefore = 30, CreatedBy = "t", SubjectContains = "other" }, With(200, new("affected", new(2027, 3, 15), 10, true, [], ""))));
        Assert.True(AlertQueries.Matches(alert, With(30, null)));
    }

    [Fact]
    public void Lets_Encrypt_shortens_its_own_certificates_before_the_rules_do()
    {
        var own = CertificateLifetimes.OwnOf(PublicRoots.All.Single(r => r.Name == "ISRG Root X1").Organization)!;
        Assert.Null(CertificateLifetimes.OwnOf(Curve256.Organization));
        int? Next(string end) => CertificateLifetimes.ShorterNext(On(end).AddDays(-90), On(end), Now, own);
        Assert.Null(Next("2027-02-09"));
        Assert.Equal(64, Next("2027-02-10"));
        Assert.Equal(45, Next("2028-02-16"));
        // The renewals a year count it: 64 days where the rules allow 100, and 45 where they allow 47.
        var held = new CertificateDto(Guid.NewGuid(), Print('a'), "x.example.test", [], null, null, On("2026-12-01"), On("2027-03-01"), 1, null, null, "classical", null, "classical", "observed", "observed", 1, "", [], null, "scan")
        { Issuer = new(CertificateIssuerDto.Public, true, "", false) { Organization = "Internet Security Research Group" } };
        var counted = LifetimeQueries.Count([held], null);
        Assert.Equal([5, 6, 9], counted.RenewalsPerYear);
        Assert.Equal("Let’s Encrypt", Assert.Single(counted.IssuerLimits).Issuer);
        // The rules stay the limit where they ask for less.
        Assert.Equal(200, CertificateLifetimes.LongestOn(On("2027-02-09"), own));
        Assert.Equal(200, CertificateLifetimes.LongestOn(On("2027-02-10"), null));
    }
}
