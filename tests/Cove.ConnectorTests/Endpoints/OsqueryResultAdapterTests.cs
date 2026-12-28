using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Osquery;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Endpoints;

public class OsqueryResultAdapterTests
{
    private static readonly OsqueryResultAdapter Adapter = new();
    private static readonly DateTimeOffset Run = new(2026, 12, 1, 4, 30, 0, TimeSpan.Zero);

    private static Task<List<AdapterRow>> Read(string path) => Adapter.ReadText(File.ReadAllText(Repo.Fixture("osquery/" + path)));
    internal static Dictionary<string, string?> Software(IEnumerable<AdapterRow> rows) => rows.Select(r => r.Record).OfType<DeploymentRecord>().ToDictionary(d => d.Product, d => d.Release);
    internal static List<EvidenceFactRecord> Certificates(IEnumerable<AdapterRow> rows) => [.. rows.Select(r => r.Record).OfType<EvidenceFactRecord>()];
    internal static void KeepsNothingPlanted(IEnumerable<AdapterRow> rows, params string[] also)
    {
        var all = JsonSerializer.Serialize(rows.Select(r => new { Record = (object?)r.Record, r.Rejection, r.RowLocator }));
        Assert.DoesNotContain("PLANTED", all, StringComparison.OrdinalIgnoreCase);
        Assert.All(also, text => Assert.DoesNotContain(text, all, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_machine_comes_with_its_system_its_software_and_its_certificates()
    {
        var rows = await Read("linux.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        Assert.Equal(Enumerable.Range(0, rows.Count).Select(i => (long)i), rows.Select(r => r.Offset));
        var machine = Assert.Single(rows.Select(r => r.Record).OfType<AssetRecord>());
        Assert.Equal(("app-041.example.test", Run.AddSeconds(1)), (machine.Name, machine.ObservedAt));
        Assert.Equal(["192.0.2.41", "2001:db8::41"], machine.Addresses);
        // Two Java versions: the one that needs more work is on record, and the other is named.
        Assert.Equal(new Dictionary<string, string?> { ["Red Hat Enterprise Linux"] = "9.4", ["OpenSSL"] = "3.0.7", ["OpenSSH"] = "8.7p1", ["OpenJDK"] = "17.0.12.0.7" }, Software(rows));
        var deployments = rows.Select(r => r.Record).OfType<DeploymentRecord>().ToList();
        Assert.Contains(deployments.Single(d => d.Product == "OpenJDK").Uncertainty, u => u.Contains("21.0.5.0.10", StringComparison.Ordinal));
        Assert.All(deployments, d => Assert.Equal((machine.NativeKey, EvidenceState.Installed), (d.AssetNativeKey, d.EvidenceState)));
        Assert.Contains(machine.Uncertainty, u => u.StartsWith("software: 1 other entries", StringComparison.Ordinal));

        var certificate = Assert.Single(Certificates(rows));
        Assert.Equal((FactKinds.InstalledCertificate, FactSubjects.Certificate, EvidenceState.Installed), (certificate.FactKind, certificate.SubjectType, certificate.EvidenceState));
        Assert.Equal(new SortedDictionary<string, string>
        {
            ["machine"] = "app-041.example.test",
            ["subjectCommonName"] = "app-041.example.test",
            ["issuerCommonName"] = "Example Issuing CA 2",
            ["serialNumber"] = "a41",
            ["notBefore"] = "2026-12-01T04:30:00Z",
            ["notAfter"] = "2027-12-01T04:30:00Z",
            ["keyAlgorithm"] = "rsaEncryption",
            ["keySize"] = "2048",
            ["signatureAlgorithm"] = "sha256WithRSAEncryption",
        }, certificate.Attributes);
        Assert.All(certificate.Attributes.Keys, k => Assert.Contains(k, FactKinds.Permitted(FactKinds.InstalledCertificate)!));
    }

    [Fact]
    public async Task Windows_programs_count_and_nothing_about_a_person_is_kept()
    {
        var rows = await Read("windows.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        // The assistant for Windows 11 is a program. It does not make the server a Windows 11.
        Assert.Equal(new Dictionary<string, string?> { ["Microsoft Windows Server 2019 Standard"] = "10.0.17763", ["OpenSSL 3.0.13 (64-bit)"] = "3.0.13" }, Software(rows));
        var certificates = Certificates(rows);
        // The authority and the certificate in a user's own store are left out. An e-mail address is no name to keep.
        Assert.Equal(["b42", "d"], certificates.Select(c => c.Attributes["serialNumber"]).Order());
        Assert.DoesNotContain("subjectCommonName", certificates.Single(c => c.Attributes["serialNumber"] == "d").Attributes.Keys);
        KeepsNothingPlanted(rows, "someone@");
    }

    [Fact]
    public async Task A_log_gives_what_is_installed_now()
    {
        var rows = await Read("results.jsonl");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        // The later list replaces the earlier one, the upgraded package keeps its new version, and what was taken off is not there.
        Assert.Equal(new Dictionary<string, string?> { ["Ubuntu"] = "24.04.2 LTS", ["OpenSSL"] = "3.0.13-0ubuntu3.5", ["nginx"] = "1.24.0-2ubuntu7", ["OpenSSH"] = "9.6p1-3ubuntu13.8" }, Software(rows));
        Assert.Equal(["192.0.2.43"], Assert.Single(rows.Select(r => r.Record).OfType<AssetRecord>()).Addresses);
        KeepsNothingPlanted(rows, "password", "shell_history");
    }

    [Fact]
    public async Task The_same_content_has_the_same_revision_later_and_a_new_version_the_same_key()
    {
        static string Row(string version, long at) => $$"""[{"hostname":"a.example.test","unix_time":"{{at}}","source_table":"programs","name":"OpenSSL {{version}} (64-bit)","version":"{{version}}"}]""";
        async Task<DeploymentRecord> One(string version, long at) => (await Adapter.ReadText(Row(version, at))).Select(r => r.Record).OfType<DeploymentRecord>().Single();
        var (first, again, upgraded) = (await One("3.0.13", 1796099400), await One("3.0.13", 1796185800), await One("3.5.1", 1796185800));
        Assert.Equal((first.NativeKey, first.ContentDigest), (again.NativeKey, again.ContentDigest));
        Assert.True(again.ObservedAt > first.ObservedAt);
        Assert.Equal(first.NativeKey, upgraded.NativeKey);
        Assert.NotEqual(first.ContentDigest, upgraded.ContentDigest);
    }

    [Fact]
    public async Task Files_of_several_machines_joined_into_one_are_read_in_any_chunks()
    {
        byte[] mark = [0xEF, 0xBB, 0xBF];
        byte[] joined = [.. mark, .. File.ReadAllBytes(Repo.Fixture("osquery/linux.json")), .. mark, .. File.ReadAllBytes(Repo.Fixture("osquery/windows.json"))];
        var whole = await Adapter.ReadAll(new MemoryStream(joined));
        Assert.Equal(["app-041.example.test", "win-042.example.test"], whole.Select(r => r.Record).OfType<AssetRecord>().Select(a => a.Name));
        var trickled = await Adapter.ReadAll(new TrickleStream(joined, 2));
        Assert.Equal(whole.Select(r => (r.Offset, r.Record?.ContentDigest)), trickled.Select(r => (r.Offset, r.Record?.ContentDigest)));
    }

    [Fact]
    public async Task A_row_without_its_machine_or_its_time_is_refused_and_the_others_stay()
    {
        var rows = await Read("malformed/bad-rows.json");
        Assert.Equal(["missing_field", "missing_field", "invalid_value", "invalid_value", "missing_field"], rows.Where(r => r.Rejection is not null).Select(r => r.Rejection!.Code));
        Assert.Equal("Debian GNU/Linux", Assert.Single(Software(rows)).Key);
        Assert.Equal(rows.Count, rows.Select(r => r.Offset).Distinct().Count());
    }

    [Theory]
    [InlineData("malformed/private-key.json", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/other-tables.json", ErrorCodes.MalformedDocument)]
    [InlineData("malformed/interrupted.json", ErrorCodes.InterruptedTransfer)]
    public async Task A_file_that_cannot_be_trusted_is_refused_whole(string path, string code) => Assert.Equal(code, await Adapters.DocumentError(() => Read(path)));

    [Theory]
    [InlineData("libssl3t64", "OpenSSL")]
    [InlineData("libssl1.1", "OpenSSL")]
    [InlineData("openssl-libs", "OpenSSL")]
    [InlineData("libssl-dev", null)]
    [InlineData("libssl3-dev", null)]
    [InlineData("openssh-client", null)]
    [InlineData("httpd", "Apache HTTP Server")]
    [InlineData("openjdk-21-jre-headless", "OpenJDK")]
    [InlineData("java-1.8.0-openjdk", "OpenJDK")]
    [InlineData("temurin-21-jdk", "Eclipse Temurin")]
    [InlineData("nodejs", "Node.js")]
    [InlineData("nginx-common", null)]
    public async Task A_package_goes_by_the_name_of_its_product(string package, string? product)
    {
        var rows = await Adapter.ReadText($$"""[{"hostname":"a.example.test","unix_time":"1796099400","source_table":"deb_packages","name":"{{package}}","version":"1:1.2"}]""");
        Assert.Equal(product is null ? [] : [(product, "1.2")], Software(rows).Select(s => (s.Key, s.Value!)));
    }

    [Fact]
    public async Task A_resumed_run_gives_the_rest_with_the_same_numbers()
    {
        var text = File.ReadAllText(Repo.Fixture("osquery/malformed/bad-rows.json"));
        var all = await Adapter.ReadText(text);
        var rest = await Adapter.ReadText(text, resumeAfter: 2);
        Assert.Equal(all.Skip(3).Select(r => (r.Offset, r.RowLocator)), rest.Select(r => (r.Offset, r.RowLocator)));
    }
}
