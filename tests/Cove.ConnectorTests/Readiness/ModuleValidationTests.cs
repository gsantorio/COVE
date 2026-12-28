using Cove.Connectors.Readiness;

namespace Cove.ConnectorTests.Readiness;

/// <summary>What a recorded validation is worth, by NIST's rules read on 2026-12-27.</summary>
public sealed class ModuleValidationTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    [Theory]
    [InlineData("5586", "FIPS 140-3", "active", ModuleVerdict.Active)]
    [InlineData("5586", "FIPS 140-3", " Active ", ModuleVerdict.Active)]
    [InlineData("4282", "FIPS 140-2", "active", ModuleVerdict.Historical)]
    [InlineData("4282", "FIPS 140-2", "historical", ModuleVerdict.Historical)]
    [InlineData("4282", "FIPS 140-3", "historical", ModuleVerdict.Historical)]
    // Revoked stands whatever else is missing.
    [InlineData(null, null, "revoked", ModuleVerdict.Revoked)]
    [InlineData("2", "FIPS 140-2", "Revoked", ModuleVerdict.Revoked)]
    // Everything the record does not settle.
    [InlineData(null, "FIPS 140-3", "active", ModuleVerdict.NotKnown)]
    [InlineData(" ", "FIPS 140-3", "active", ModuleVerdict.NotKnown)]
    [InlineData("5586", null, "active", ModuleVerdict.NotKnown)]
    [InlineData("5586", "FIPS 140-2 and FIPS 140-3", "active", ModuleVerdict.NotKnown)]
    [InlineData("2", "FIPS 140-1", "active", ModuleVerdict.NotKnown)]
    [InlineData("5586", "FIPS 140-3", null, ModuleVerdict.NotKnown)]
    [InlineData("5586", "FIPS 140-3", "in process", ModuleVerdict.NotKnown)]
    [InlineData("5586", "FIPS 140-3", "not active", ModuleVerdict.NotKnown)]
    public void Only_a_numbered_active_140_3_certificate_is_active(string? certificate, string? standard, string? status, string verdict)
    {
        var judged = ModuleValidation.Judge(certificate, standard, status, null, null, Today);
        Assert.Equal(verdict, judged.Verdict);
        Assert.EndsWith(".", judged.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_140_2_certificate_was_active_through_September_21_2026_and_not_a_day_longer()
    {
        string On(int day) => ModuleValidation.Judge("4282", "FIPS 140-2", "active", null, null, new(2026, 9, day)).Verdict;
        Assert.Equal((ModuleVerdict.Active, ModuleVerdict.Historical), (On(21), On(22)));
        Assert.Contains("September 21, 2026", ModuleValidation.Judge("4282", "FIPS 140-2", "active", null, null, Today).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sunset_date_that_has_passed_asks_for_another_look()
    {
        string Until(DateOnly day) => ModuleValidation.Judge("5586", "FIPS 140-3", "active", day, null, Today).Verdict;
        Assert.Equal((ModuleVerdict.Active, ModuleVerdict.NotKnown), (Until(Today), Until(Today.AddDays(-1))));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("AES-GCM, SHA2-256", "")]
    // As NIST lists them on certificates 5586 and 5588.
    [InlineData("AES-GCM; ML-DSA SigGen\nML-KEM KeyGen, SLH-DSA SigVer", "ML-KEM ML-DSA SLH-DSA")]
    [InlineData("ml-kem-768", "ML-KEM")]
    [InlineData("No ML-KEM, ML-KEMX, HashML-DSA", "")]
    public void The_post_quantum_algorithms_are_entries_of_the_list_and_an_empty_cell_is_not_none(string? listed, string? names) =>
        Assert.Equal(names, ModuleValidation.Judge("5586", "FIPS 140-3", "active", null, listed, Today).PostQuantum is { } found ? string.Join(' ', found) : null);
}

/// <summary>Which recorded fact says what a change needs, and which of several counts.</summary>
public sealed class AgilityTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static AgilityFact Path(string? kind, bool equipment = false) => Agility.FromChangePath(kind, equipment, "Payroll Client 4.2.0", 14, "declared", null);
    private static AgilityFact? Server(string? verdict, bool appliance = false) => Agility.FromServer(verdict is null ? null : new(verdict, "Step.", []), appliance, "a.example.test:443");

    [Fact]
    public void Nothing_on_record_is_not_known()
    {
        var none = Agility.Of([]);
        Assert.Equal((AgilityVerdict.NotKnown, 0), (none.Verdict, none.Facts.Count));
    }

    [Fact]
    public void The_hardest_fact_counts_and_an_unknown_part_is_never_covered_by_an_easy_one()
    {
        AgilityFact[] all = [Path("configuration"), Server(Takes.NotKnown)!, Path("code"), Path("equipment")];
        Assert.Equal([AgilityVerdict.Configuration, AgilityVerdict.NotKnown, AgilityVerdict.Release, AgilityVerdict.Equipment], Enumerable.Range(1, 4).Select(n => Agility.Of(all.Take(n)).Verdict));
        Assert.Equal(AgilityVerdict.Equipment, Agility.Of(all).Facts[0].Verdict);
    }

    [Theory]
    [InlineData("configuration", false, AgilityVerdict.Configuration)]
    [InlineData("configuration", true, AgilityVerdict.Equipment)]
    [InlineData("code", false, AgilityVerdict.Release)]
    [InlineData("supplier", false, AgilityVerdict.Release)]
    [InlineData("equipment", false, AgilityVerdict.Equipment)]
    [InlineData(null, false, AgilityVerdict.NotKnown)]
    public void A_change_path_says_what_it_says(string? kind, bool equipment, string verdict)
    {
        Assert.Equal(verdict, Path(kind, equipment).Verdict);
        Assert.Contains("14 days' notice", Path(kind, equipment).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Support_counts_only_once_it_has_ended_and_an_anchor_only_when_it_is_fixed()
    {
        AgilityFact? Ends(DateOnly? day) => Agility.FromLifecycle(day, "P 1", Today, "declared", null);
        Assert.Equal((null, null, AgilityVerdict.Release), (Ends(null), Ends(Today.AddDays(1)), Ends(Today)!.Verdict));
        string? Trust(string purpose, string? updatable) => Agility.FromTrust(purpose, updatable, "P 1", "declared", null)?.Verdict;
        Assert.Equal((null, null, AgilityVerdict.Equipment, AgilityVerdict.Release), (Trust("firmware", null), Trust("firmware", "true"), Trust("firmware", "false"), Trust("update", "false")));
        Assert.Equal(["P 1 trusts an identity signing key that cannot be updated in place.", "P 1 trusts a document signing key that cannot be updated in place."],
            new[] { "identity", "document" }.Select(purpose => Agility.FromTrust(purpose, "false", "P 1", "declared", null)!.Text));
        // The review's own page counts more than the program: a second number here would read as a mistake.
        Assert.Equal("Code review Payroll: the code itself names public-key algorithms that are not quantum-safe.", Agility.FromCode("Payroll", 5)!.Text);
    }

    [Fact]
    public void A_server_gives_its_verdict_and_an_untested_one_is_not_known()
    {
        Assert.Null(Server(Takes.QuantumSafeNow));
        Assert.Equal([AgilityVerdict.Configuration, AgilityVerdict.Release, AgilityVerdict.NotKnown, AgilityVerdict.NotKnown], new[] { Takes.SettingOnly, Takes.Upgrade, Takes.NotKnown, null }.Select(t => Server(t)!.Verdict));
        // Only a device is new equipment. Windows Server 2012 is replaced by another release.
        Assert.Equal((AgilityVerdict.Equipment, AgilityVerdict.Release), (Server(Takes.Replace, true)!.Verdict, Server(Takes.Replace)!.Verdict));
    }

    [Theory]
    [InlineData("api/src/Sign.java", "java.signature", true)]
    [InlineData("deploy/nginx/payroll.conf", "nginx.groups", false)]
    [InlineData("deploy/ssh/sshd_config", "ssh.key-exchange", false)]
    [InlineData("api/src/Tls.java", "java.tls-versions", false)]
    [InlineData("notes.txt", "java.signature", false)]
    public void Only_a_program_fixes_an_algorithm_in_code(string path, string rule, bool isFixed) => Assert.Equal(isFixed, Cove.Connectors.CodeScan.CodeRules.Current.IsFixedInCode(path, rule));
}
