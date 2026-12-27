using Cove.Connectors.Readiness;
using Cove.Connectors.TlsScan;

namespace Cove.ConnectorTests.Readiness;

/// <summary>The catalog itself, how versions compare, and what each made-up inventory comes to.</summary>
public sealed class PqcCatalogTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static readonly PqcCatalog Catalog = PqcCatalog.Current;

    private static SoftwareOnRecord On(string name, string? release = null, string where = OnRecord.Installed) => new(name, release, where, "Inventory");
    private static WhatItTakes Tls(params SoftwareOnRecord[] software) => Catalog.Judge(false, software, software.Length > 0, false, Today);
    private static WhatItTakes Ssh(params SoftwareOnRecord[] software) => Catalog.Judge(true, software, software.Length > 0, false, Today);

    [Fact]
    public void Every_product_says_where_and_when_it_was_read()
    {
        Assert.InRange(Catalog.Products.Count, 25, 60);
        Assert.False(string.IsNullOrWhiteSpace(Catalog.Version));
        Assert.Equal(Catalog.Products.Count, Catalog.Products.Select(p => p.Id).Distinct().Count());
        Assert.All(Catalog.Products, p =>
        {
            Assert.True(Uri.TryCreate(p.Source, UriKind.Absolute, out var source) && source.Scheme == "https", p.Id);
            Assert.InRange(p.ReadOn, new DateOnly(2026, 1, 1), Catalog.ReadOn);
            Assert.Contains(p.Kind, ProductKind.All);
            Assert.All([.. p.First, .. p.ByDefault ?? [], .. p.Signatures ?? []], v => Assert.Equal(v, ProductVersion.Parse(v)?.ToString()));
            // Either some version can, or support has ended and there is somewhere to go.
            Assert.True(p.First.Count > 0 || (p.Ended is not null && p.MoveTo is not null), p.Id);
            // Compiles both patterns.
            p.Is("x", null, out _);
        });
    }

    [Theory]
    [InlineData("3.5.0", "3.5.0")]
    [InlineData("OpenSSH_9.6p1", "9.6")]
    [InlineData("10.0.26100", "10.0.26100")]
    [InlineData("1.1.1w", "1.1.1")]
    [InlineData("v24.5.0", "24.5.0")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("unknown", null)]
    [InlineData("99999999999999999999", null)]
    public void A_version_is_the_numbers_it_starts_with(string? text, string? read) => Assert.Equal(read, ProductVersion.Parse(text)?.ToString());

    [Theory]
    [InlineData("3.5.0", "3.5.0", true)]
    [InlineData("3.5", "3.5.0", true)]
    [InlineData("3.10.0", "3.5.0", true)]
    [InlineData("1.1.1w", "3.5.0", false)]
    [InlineData("10.0.22631", "10.0.26100", false)]
    [InlineData("9", "9.7", null)]
    [InlineData("10", "9.7", true)]
    public void Versions_compare_by_number_and_say_when_they_are_not_exact_enough(string version, string first, bool? atLeast) =>
        Assert.Equal(atLeast, ProductVersion.Parse(version)!.AtLeast(ProductVersion.Parse(first)!));

    [Theory]
    // A setting: the version can.
    [InlineData("OpenSSL", "3.5.4", Takes.SettingOnly)]
    [InlineData("Red Hat Enterprise Linux 9.7", null, Takes.SettingOnly)]
    [InlineData("Red Hat Enterprise Linux", "10.1", Takes.SettingOnly)]
    [InlineData("Microsoft Windows Server 2025 Standard", "10.0.26100", Takes.SettingOnly)]
    [InlineData("F5 BIG-IP", "17.5.1", Takes.SettingOnly)]
    [InlineData("OpenJDK", "25.0.5", Takes.SettingOnly)]
    [InlineData("Debian GNU/Linux 13 (trixie)", null, Takes.SettingOnly)]
    // An upgrade: a later version can.
    [InlineData("Red Hat Enterprise Linux", "9.4", Takes.Upgrade)]
    [InlineData("Red Hat Enterprise Linux", "8.10", Takes.Upgrade)]
    [InlineData("Ubuntu 24.04.2 LTS", null, Takes.Upgrade)]
    [InlineData("Windows Server 2019 Datacenter", "10.0.17763", Takes.Upgrade)]
    [InlineData("Windows 11 Enterprise", "10.0.22631", Takes.Upgrade)]
    [InlineData("OpenJDK", "21.0.5", Takes.Upgrade)]
    [InlineData("OpenJDK", "1.8.0_402", Takes.Upgrade)]
    [InlineData("Java 8 Update 401", "8.0.4010.10", Takes.Upgrade)]
    [InlineData("Node.js", "20.11.1", Takes.Upgrade)]
    [InlineData("Oracle Database 19c Enterprise Edition", "19.21.0", Takes.Upgrade)]
    // A replacement: support ended.
    [InlineData("Windows Server 2012 R2 Standard", "6.3.9600", Takes.Replace)]
    [InlineData("Windows 10 Enterprise", "10.0.19045", Takes.Replace)]
    [InlineData("CentOS Linux 7.9", null, Takes.Replace)]
    // Not known: no version, one not exact enough, one that says nothing on Linux, or a product nobody listed.
    [InlineData("Linux (Ubuntu)", null, Takes.NotKnown)]
    [InlineData("Red Hat Enterprise Linux 9", null, Takes.NotKnown)]
    [InlineData("Red Hat Enterprise Linux", "5.14.0-570.12.1.el9_6", Takes.NotKnown)]
    [InlineData("Windows 11 Enterprise", "22H2", Takes.NotKnown)]
    [InlineData("OpenSSL", "3.0.7", Takes.NotKnown)]
    [InlineData("OpenSSL", "", Takes.NotKnown)]
    [InlineData("Payroll Export", "4.2", Takes.NotKnown)]
    [InlineData("Windows 10 Enterprise LTSC 2021", "10.0.19044", Takes.NotKnown)]
    [InlineData("Linux", null, Takes.NotKnown)]
    public void Each_inventory_comes_to_its_verdict(string name, string? release, string verdict)
    {
        var takes = Tls(On(name, release));
        Assert.Equal(verdict, takes.Verdict);
        Assert.False(string.IsNullOrWhiteSpace(takes.Step));
        Assert.All(takes.Basis, b => Assert.StartsWith("https://", b.SourceUrl, StringComparison.Ordinal));
    }

    [Fact]
    public void A_server_with_no_software_on_record_is_not_known_and_never_nothing_to_do()
    {
        foreach (var takes in new[] { Tls(), Ssh() })
        {
            Assert.Equal(Takes.NotKnown, takes.Verdict);
            Assert.Contains("Import its installed software", takes.Step);
            Assert.Empty(takes.Basis);
        }
    }

    [Theory]
    [InlineData("Red Hat Enterprise Linux", "9.4", "Upgrade to Red Hat Enterprise Linux 9.7 or later. Then turn it on: run update-crypto-policies --set DEFAULT:PQ")]
    [InlineData("Red Hat Enterprise Linux", "10.0", "Upgrade to Red Hat Enterprise Linux 10.1 or later.")]
    [InlineData("Red Hat Enterprise Linux", "8.10", "Upgrade to Red Hat Enterprise Linux 9.7 or 10.1 or later.")]
    [InlineData("OpenJDK", "21.0.5", "Upgrade to Java (JDK or JRE) 25.0.5 or 27 or later.")]
    [InlineData("OpenJDK", "26.0.1", "Upgrade to Java (JDK or JRE) 27 or later.")]
    [InlineData("Ubuntu", "22.04", "Upgrade to Ubuntu 26.04 LTS or later.")]
    public void An_upgrade_names_the_version_of_its_own_line(string name, string release, string step) => Assert.StartsWith(step, Tls(On(name, release)).Step);

    [Fact]
    public void What_answers_TLS_decides_and_the_rest_stays_listed()
    {
        // A server that brings its own TLS stands above the system it runs on.
        var caddy = Tls(On("Caddy", "2.10.2"), On("Ubuntu 22.04", null, OnRecord.System), On("OpenJDK", "17.0.9"));
        Assert.Equal((Takes.SettingOnly, "Caddy"), (caddy.Verdict, caddy.Basis[0].Product));
        Assert.Equal(["Caddy", "Ubuntu", "Java (JDK or JRE)"], caddy.Basis.Select(b => b.Product));
        // Java on a Windows server may serve nothing, so it does not turn an upgrade into a setting.
        Assert.Equal(Takes.Upgrade, Tls(On("Windows Server 2022", null, OnRecord.System), On("OpenJDK", "27")).Verdict);
        // Of equals the most work counts.
        Assert.Equal(Takes.Upgrade, Tls(On("OpenSSL", "3.5.1"), On("Windows Server 2022", null, OnRecord.System)).Verdict);
    }

    [Fact]
    public void An_old_package_number_counts_on_Windows_and_not_on_Linux()
    {
        Assert.Equal(Takes.Upgrade, Tls(On("OpenSSL", "1.1.1w"), On("Windows Server 2025", null, OnRecord.System)).Verdict);
        // The distribution's own release answers for the packages it carries.
        var linux = Tls(On("OpenSSL", "3.0.7"), On("AlmaLinux 9.7", null, OnRecord.System));
        Assert.Equal(Takes.SettingOnly, linux.Verdict);
        Assert.Equal("AlmaLinux", Assert.Single(linux.Basis).Product);
    }

    [Fact]
    public void Support_that_ended_by_the_record_of_an_owner_means_a_replacement_only_for_a_system_or_a_device()
    {
        WhatItTakes With(SoftwareOnRecord on, DateOnly ended) => Catalog.Judge(false, [on], true, false, Today, _ => ended);
        Assert.Equal(Takes.Replace, With(On("Red Hat Enterprise Linux", "7.9"), new(2024, 6, 30)).Verdict);
        Assert.Equal(Takes.Upgrade, With(On("Red Hat Enterprise Linux", "7.9"), new(2028, 6, 30)).Verdict);
        Assert.Equal(Takes.Upgrade, With(On("OpenJDK", "17.0.1"), new(2024, 6, 30)).Verdict);
    }

    [Fact]
    public void A_server_held_to_TLS_1_2_is_told_to_turn_on_TLS_1_3()
    {
        Assert.Contains("Turn on TLS 1.3 first", Catalog.Judge(false, [On("OpenSSL", "3.5.1")], true, true, Today).Step);
        Assert.DoesNotContain("TLS 1.3", Tls(On("OpenSSL", "3.5.1")).Step);
    }

    [Theory]
    [InlineData("OpenSSH_9.6p1 Ubuntu-3ubuntu13", Takes.SettingOnly)]
    [InlineData("OpenSSH_10.0p2 Debian-7", Takes.SettingOnly)]
    [InlineData("OpenSSH_8.4p1", Takes.Upgrade)]
    [InlineData("OpenSSH_8.5", Takes.SettingOnly)]
    [InlineData("OpenSSH_for_Windows_9.5", Takes.Upgrade)]
    [InlineData("dropbear_2022.83", Takes.Upgrade)]
    [InlineData("dropbear", Takes.NotKnown)]
    [InlineData("Cisco-1.25", Takes.NotKnown)]
    public void An_SSH_server_is_judged_by_what_it_says_of_itself(string greeting, string verdict)
    {
        // Whatever is installed beside it, and whatever its TLS could do.
        var takes = Ssh(On(greeting, null, OnRecord.Greeting), On("OpenSSH", "9.9"), On("OpenSSL", "3.5.1"));
        Assert.Equal(verdict, takes.Verdict);
        Assert.All(takes.Basis, b => Assert.Equal(OnRecord.Greeting, b.Where));
    }

    [Theory]
    // Release notes: sntrup761 since 8.5, off by default; on the default list since 8.9.
    [InlineData("8.4", "Upgrade to an operating system release with OpenSSH 9.9 or later.")]
    [InlineData("8.7", "OpenSSH 8.7 supports quantum-safe key exchange. Add sntrup761x25519-sha512@openssh.com to KexAlgorithms in sshd_config. If the server refuses that name, upgrade the operating system instead.")]
    [InlineData("8.9", "OpenSSH 8.9 supports quantum-safe key exchange. It is on by default, so check KexAlgorithms in sshd_config and the system-wide crypto policy.")]
    public void OpenSSH_is_told_what_its_version_needs(string version, string step) => Assert.Equal(step, Ssh(On($"OpenSSH_{version}", null, OnRecord.Greeting)).Step);

    [Theory]
    [InlineData("19.21.0", "Upgrade to Oracle Database 23.26.1 or later.")]
    [InlineData("23.26.0", "Oracle Database 23.26.0 supports quantum-safe key exchange. Put ml-kem first in TLS_KEY_EXCHANGE_GROUPS in sqlnet.ora.")]
    [InlineData("23.26.1", "Oracle Database 23.26.1 supports quantum-safe key exchange. Hybrid comes first by default, so check whether TLS_KEY_EXCHANGE_GROUPS in sqlnet.ora was changed.")]
    public void Oracle_Database_is_told_what_its_version_needs(string version, string step) => Assert.Equal(step, Tls(On($"Oracle Database {version}")).Step);

    /// <summary>"26ai" is part of the name. Release 23.26.0 and release 23.26.1 are both sold under it, and need different advice.</summary>
    [Theory]
    [InlineData("Oracle AI Database 26ai", "23.26.0", "Oracle Database 23.26.0 supports quantum-safe key exchange. Put ml-kem first")]
    [InlineData("Oracle AI Database 26ai Enterprise Edition", "23.26.1", "Oracle Database 23.26.1 supports quantum-safe key exchange. Hybrid comes first")]
    [InlineData("Oracle AI Database 26ai Enterprise Edition Release 23.26.0.0.0", null, "Oracle Database 23.26.0.0.0 supports quantum-safe key exchange. Put ml-kem first")]
    [InlineData("Oracle Database 23ai", "23.5.0", "Upgrade to Oracle Database 23.26.1")]
    [InlineData("Oracle AI Database 26ai", null, "Oracle Database supports quantum-safe key exchange from version 23.26.0. The version here is not on record.")]
    [InlineData("Oracle AI Database 26ai", "26", "Oracle Database supports quantum-safe key exchange from version 23.26.0. The version here is not on record.")]
    public void The_number_in_the_name_of_an_Oracle_database_is_not_its_version(string name, string? release, string step) => Assert.StartsWith(step, Tls(On(name, release)).Step, StringComparison.Ordinal);

    /// <summary>The scan writes advice of its own into the result. Both read the same greeting, so they have to agree.</summary>
    [Theory]
    [InlineData("8.0p1")]
    [InlineData("8.4p1")]
    [InlineData("8.5p1")]
    [InlineData("8.9p1")]
    [InlineData("9.0")]
    [InlineData("9.6p1")]
    [InlineData("9.9p1")]
    [InlineData("10.2")]
    public void The_verdict_on_OpenSSH_agrees_with_the_advice_of_the_scan(string version)
    {
        var advice = SshBanner.Advice($"SSH-2.0-OpenSSH_{version}", ["curve25519-sha256"])!;
        var verdict = Ssh(On($"OpenSSH_{version}", null, OnRecord.Greeting)).Verdict;
        Assert.Equal(advice.Contains("Upgrade", StringComparison.Ordinal) ? Takes.Upgrade : Takes.SettingOnly, verdict);
    }

    [Theory]
    [InlineData("Read the greeting. The server said: SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13. Methods offered: curve25519-sha256", "OpenSSH_9.6p1 Ubuntu-3ubuntu13")]
    [InlineData("The server said: nothing readable. Methods offered: none", null)]
    [InlineData("A TLS 1.3 handshake", null)]
    [InlineData(null, null)]
    public void The_greeting_is_read_from_the_context_of_the_result(string? context, string? greeting) => Assert.Equal(greeting, PqcCatalog.Greeting(context));
}
