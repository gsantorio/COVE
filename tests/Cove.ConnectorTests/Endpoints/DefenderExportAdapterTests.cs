using Cove.Connectors.Abstractions;
using Cove.Connectors.Defender;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Endpoints;

public class DefenderExportAdapterTests
{
    private static readonly DefenderExportAdapter Adapter = new();
    private const string Options = """{"exportedAt":"2026-12-01T04:30:00Z"}""";

    private static Task<List<AdapterRow>> Read(string path, string? options = Options) => Adapter.ReadText(File.ReadAllText(Repo.Fixture("defender/" + path)),
        Adapters.Manifest(options) with { Format = path.EndsWith(".csv", StringComparison.Ordinal) ? "csv" : null });

    private static Dictionary<string, string?> On(IEnumerable<AdapterRow> rows, string machine) =>
        rows.Select(r => r.Record).OfType<DeploymentRecord>().Where(d => d.AssetNativeKey == machine).ToDictionary(d => d.Product, d => d.Release);

    [Fact]
    public async Task A_hunting_result_gives_the_system_and_the_software_of_each_device()
    {
        var rows = await Read("software.csv");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        Assert.Equal(["srv-051.example.test", "srv-052.example.test", "ws-053.example.test"], rows.Select(r => r.Record).OfType<AssetRecord>().Select(a => a.Name));
        // Two OpenSSL versions on one device: the older one decides.
        Assert.Equal(new Dictionary<string, string?> { ["Windows Server 2019"] = "10.0", ["openssl"] = "1.1.1.23", ["Apache HTTP Server"] = "2.4.62.0" }, On(rows, "srv-051.example.test"));
        Assert.Equal(new Dictionary<string, string?> { ["Ubuntu"] = "22.4", ["openssl"] = "3.0.2-0ubuntu1.18" }, On(rows, "srv-052.example.test"));
        // The inventory's own row for Windows has the build, which "10.0" does not say. The assistant is no system.
        Assert.Equal(new Dictionary<string, string?> { ["windows 11"] = "10.0.26100.2454" }, On(rows, "ws-053.example.test"));
        Assert.All(rows, r => Assert.Equal(new DateTimeOffset(2026, 12, 1, 4, 30, 0, TimeSpan.Zero), r.Record!.ObservedAt));
    }

    [Fact]
    public async Task The_answer_of_the_api_reads_the_same_and_leaves_paths_and_groups_out()
    {
        var software = await Read("software.json");
        Assert.Equal(new Dictionary<string, string?> { ["windows server 2022"] = "10.0.20348.2849", ["openssl"] = "3.5.4.0" }, On(software, "srv-054.example.test"));
        OsqueryResultAdapterTests.KeepsNothingPlanted(software, "skiptoken", "rbac", "Users");

        var certificates = await Read("certificates.json");
        // The one in a user's own store is not kept. A length of 0 and the year 1 stand for "not stated".
        var one = Assert.Single(OsqueryResultAdapterTests.Certificates(certificates));
        Assert.Equal(new SortedDictionary<string, string> { ["machine"] = "srv-054.example.test", ["serialNumber"] = "a54", ["notAfter"] = "2027-12-01T04:30:00Z", ["signatureAlgorithm"] = "sha384ECDSA" }, one.Attributes);
        Assert.Contains("keyAlgorithm: not stated", one.Uncertainty);
        OsqueryResultAdapterTests.KeepsNothingPlanted(certificates, "LocalMachine", "CurrentUser");
    }

    [Fact]
    public async Task Certificates_of_devices_come_without_authorities()
    {
        var one = Assert.Single(OsqueryResultAdapterTests.Certificates(await Read("certificates.csv")));
        Assert.Equal(("a51", "2048", "2027-12-01T04:30:00Z", EvidenceState.Installed), (one.Attributes["serialNumber"], one.Attributes["keySize"], one.Attributes["notAfter"], one.EvidenceState));
        Assert.Equal(40, one.SubjectKey.Length);
    }

    [Fact]
    public async Task A_bad_row_is_refused_and_a_date_without_a_zone_is_not_guessed()
    {
        var rows = await Read("malformed/bad-rows.csv");
        Assert.Equal(["missing_field", "invalid_value"], rows.Where(r => r.Rejection is not null).Select(r => r.Rejection!.Code));
        Assert.DoesNotContain("notAfter", Assert.Single(OsqueryResultAdapterTests.Certificates(rows)).Attributes.Keys);
    }

    [Theory]
    [InlineData("malformed/private-key.csv", Options, ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/other-columns.csv", Options, ErrorCodes.MalformedDocument)]
    [InlineData("software.csv", null, ErrorCodes.MissingField)]
    [InlineData("software.csv", """{"exportedAt":"2026-12-01 04:30"}""", ErrorCodes.MissingField)]
    public async Task A_file_that_cannot_be_trusted_is_refused_whole(string path, string? options, string code) => Assert.Equal(code, await Adapters.DocumentError(() => Read(path, options)));

    [Fact]
    public void Only_the_time_of_the_export_can_be_set()
    {
        Assert.Empty(Adapter.ValidateConfig(Adapters.Manifest(Options).Options));
        Assert.Single(Adapter.ValidateConfig(Adapters.Manifest("""{"exportedAt":"yesterday"}""").Options));
        Assert.Single(Adapter.ValidateConfig(Adapters.Manifest("""{"clientSecret":"x"}""").Options));
    }
}
