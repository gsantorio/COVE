using System.Globalization;
using System.IO.Compression;
using System.Text;
using Cove.Connectors.Readiness;
using Cove.Data.Planning;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using FactDto = Cove.Data.Planning.FactDto;

namespace Cove.ReportTests;

/// <summary>The registers auditors ask for: they fill what is stated, leave the rest empty and count it at the top.</summary>
public sealed class AuditRegisterTests
{
    private static readonly Guid Payroll = TestData.Id(1), Portal = TestData.Id(2), Outside = TestData.Id(3);

    private static SystemProfile System(Guid? id, string name, Dictionary<string, string>? stated = null, string? highValue = null, bool outside = false, DateOnly? until = null, params string[] os) =>
        new(id ?? TestData.Id(4), id, name, outside, stated ?? [], highValue, os, until);

    private static readonly SystemProfile[] Systems =
    [
        System(Portal, "HR Portal"),
        System(Outside, "Mail provider", outside: true),
        System(Payroll, "Payroll", new() { ["fismaId"] = "=EX-0001", ["fips199"] = "high", ["hosting"] = "hybrid", ["criticalFunction"] = "true", ["mission"] = "Pay staff on time" }, "true", false, new(2041, 12, 31), "Example OS 9.4"),
        System(null, "Records archive"),
    ];

    private static FederalInventoryData Inventory() => new(Systems, new(
        [
            new(Payroll, "x25519", CryptoFunction.KeyEstablishment, 256, [EvidenceState.Observed], TestData.From, TestData.To),
            new(Payroll, "rsa_pss_rsae_sha256", CryptoFunction.HandshakeAuthentication, null, [EvidenceState.Observed, EvidenceState.Offered], TestData.From, TestData.To),
            new(Outside, "x25519", CryptoFunction.KeyEstablishment, 256, [EvidenceState.Observed], TestData.From, TestData.To),
        ],
        [new(Portal, "0x9999", CryptoFunction.KeyEstablishment, "The registry does not know this number.", "portal.example.test:443")], new HashSet<Guid> { Payroll, Portal, Outside }),
        [
            Module(11, "Module A", ModuleVerdict.Active, ["ML-KEM", "ML-DSA"]), Module(12, "Module B", ModuleVerdict.Active, []), Module(13, "Module C", ModuleVerdict.Historical, null),
            Module(14, "Module D", ModuleVerdict.Revoked, null), Module(15, "Module E", ModuleVerdict.NotKnown, null),
        ],
        // Payroll runs the exact release of A. The portal runs another release of B.
        [new(Payroll, "release", [], [Module(11, "Module A", ModuleVerdict.Active, ["ML-KEM", "ML-DSA"], "1.0")]), new(Portal, "notKnown", [], [Module(12, "Module B", ModuleVerdict.NotKnown, [], "2.0")])]);

    private static ModuleValidationDto Module(int id, string product, string verdict, IReadOnlyList<string>? postQuantum, params string[] installed) =>
        new(TestData.Id(id), product, "1.0", "9999", null, "FIPS 140-3", null, null, null, null, "active", verdict, "Because.", postQuantum, null, null, EvidenceState.Declared, installed);

    private static readonly ServiceAgilityDto[] Agile =
    [
        new(Payroll, AgilityVerdict.Release, [new(AgilityVerdict.Release, AgilityFactKind.ChangePath, "Client needs a release."), new(AgilityVerdict.Configuration, AgilityFactKind.Server, "Server needs a setting.")], []),
        new(Portal, AgilityVerdict.NotKnown, [], []),
    ];

    private static ProtocolRegisterData Protocols() => new(Systems, new(
        [
            new(null, null, "TLS", null, null, null, "198.51.100.7:443", null, null, 1, TestData.From, TestData.From),
            new(Payroll, "Clients to gateway", "TLS", "TLS 1.3", "TLS_AES_128_GCM_SHA256", "X25519MLKEM768", "payroll.example.test:443", true, null, 12, TestData.From, TestData.To),
        ],
        [new(Payroll, CryptoFunction.ProtocolVersion, "TLS 1.2", "payroll.example.test:443", null, null, TestData.To), new(Portal, CryptoFunction.ProtocolVersion, "TLS 1.2", "portal.example.test:443", null, null, TestData.To)], false));

    private static CertificateRegisterData Certificates()
    {
        CertificateHolder Held(Guid? system, char sha, string? device, string? address) => new(system, new string(sha, 64), "cn-" + sha, "Example CA", "01", TestData.From, TestData.To, "RSA", 2048, "sha256WithRSAEncryption", device is null ? null : "serverLeaf", device, address, TestData.To);
        return new(Systems, new([Held(null, 'a', null, null), Held(Portal, 'b', "web-1", "portal.example.test:443"), Held(Payroll, 'c', "gw-1", "payroll.example.test:443"), Held(Outside, 'd', null, "mail.example.test:443")],
            [new(Portal, "portal.example.test:8443", "web-1"), new(Payroll, "payroll.example.test:8443", "gw-1"), new(Outside, "mail.example.test:25", "mail")], false));
    }

    private static FederalPlanData Plan() => new(MigrationPlanTests.Data(), Systems, Protocols().Register, TestData.Metadata(ReportKinds.FederalPlan, "json").Sources, [], [], [], Agile);

    private static TableSection Table(IReadOnlyList<ReportSection> s, string key) => (TableSection)s.Single(x => x.Key == key);
    private static ReportMetric Metric(IReadOnlyList<ReportSection> s, string section, string key) => ((MetricSection)s.Single(x => x.Key == section)).Metrics.Single(m => m.Key == key);
    private static object? Cell(TableSection t, int row, string column) => t.Rows[row][t.Columns.Select((c, i) => (c.Key, i)).Single(c => c.Key == column).i];

    [Fact]
    public void The_federal_inventory_has_one_row_per_system_and_algorithm_and_counts_what_is_missing()
    {
        var sections = AuditRegisters.FederalInventory(Inventory());
        Assert.Equal("missing", sections[0].Key);
        // Three systems of its own: the outside service is not in the inventory at all.
        Assert.Equal((Rate.Of(2, 3), "Missing for 2 of 3 systems. Record it in: owner template designation, column fismaId"), (Metric(sections, "missing", "fismaId").Value, Metric(sections, "missing", "fismaId").Text));
        Assert.Equal("Missing for 1 of 1 high value assets. Record it in: owner template designation, column hvaId", Metric(sections, "missing", "hvaId").Text);
        Assert.Equal("Missing for 1 of 1 systems hosted in a cloud. Record it in: owner template designation, column cloudProvider", Metric(sections, "missing", "cloudProvider").Text);
        Assert.Equal("Missing for 1 of 2 rows", Metric(sections, "missing", "keyBits").Text);
        Assert.Equal("Missing for 1 of 3 systems. Record it in: a traffic or scan connection", Metric(sections, "missing", "evidence").Text);
        var rows = Table(sections, "inventory");
        var payroll = (string)Table(sections, "systems").Rows.Single(r => (string?)r[1] == "Payroll")[0]!;
        Assert.Matches("^S-[0-9A-F]{10}$", payroll);
        Assert.Equal([(payroll, "x25519", 256), (payroll, "rsa_pss_rsae_sha256", null)], rows.Rows.Select((_, i) => ((string?)Cell(rows, i, "systemRef"), (string?)Cell(rows, i, "algorithm"), (int?)Cell(rows, i, "keyBits"))));
        Assert.Equal(("High", "Yes", null, "High impact; High value asset; Data still sensitive in 2035", "Hybrid"), (Cell(rows, 0, "fips199"), Cell(rows, 0, "highValue"), Cell(rows, 0, "hvaId"), Cell(rows, 0, "memoScope"), Cell(rows, 0, "hosting")));
    }

    [Fact]
    public void A_system_keeps_its_reference_when_another_one_is_added()
    {
        static Dictionary<string, string> References(FederalInventoryData data) => Table(AuditRegisters.FederalInventory(data), "systems").Rows.ToDictionary(r => (string)r[1]!, r => (string)r[0]!);
        var before = References(Inventory());
        var after = References(Inventory() with { Systems = [System(TestData.Id(9), "Archive"), .. Systems] });
        Assert.Equal(before, after.Where(r => r.Key != "Archive").ToDictionary());
        Assert.Equal(after.Count, after.Values.Distinct().Count());
        // Two systems of one import have IDs that start alike.
        var (one, other) = (Guid.Parse("019b0000-0000-7000-8000-000000000001"), Guid.Parse("019b0000-0000-7000-8000-000000000002"));
        Assert.Equal(2, References(Inventory() with { Systems = [System(one, "One"), System(other, "Other")] }).Values.Distinct().Count());
        Assert.Contains("the same in every report", Table(AuditRegisters.FederalInventory(Inventory()), "inventory").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_part_to_submit_names_no_system_and_a_system_without_a_row_says_why()
    {
        var sections = AuditRegisters.FederalInventory(Inventory());
        Assert.DoesNotContain(Table(sections, "inventory").Rows.SelectMany(r => r), v => v is string s && Systems.Any(x => s.Contains(x.Name, StringComparison.Ordinal)));
        var key = Table(sections, "systems");
        Assert.Contains("Do not submit", key.Note, StringComparison.Ordinal);
        Assert.Equal(["HR Portal", "Payroll", "Records archive"], key.Rows.Select(r => r[1]));
        Assert.Contains("could not be judged", (string)Cell(key, 0, "why")!, StringComparison.Ordinal);
        Assert.Null(Cell(key, 1, "why"));
        Assert.Contains("lists no service", (string)Cell(key, 2, "why")!, StringComparison.Ordinal);
        Assert.Equal("0x9999", Cell(Table(sections, "notJudged"), 0, "name"));
        // Every table that names a system says that it stays here.
        Assert.All(sections.OfType<TableSection>().Where(t => t.Rows.SelectMany(r => r).Any(v => v is string s && Systems.Any(x => s.Contains(x.Name, StringComparison.Ordinal)))),
            t => Assert.Contains("Do not submit", t.Note, StringComparison.Ordinal));
        Assert.Contains("Do not submit", Table(sections, "notJudged").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_federal_inventory_counts_modules_by_what_their_validation_is_worth()
    {
        var sections = AuditRegisters.FederalInventory(Inventory());
        object? Count(string key) => Metric(sections, "moduleCounts", key).Value;
        Assert.Equal((5, 2, 1, 1, 1, 1), (Count("modules"), Count("modulesActive"), Count("modulesPostQuantum"), Count("modulesHistorical"), Count("modulesRevoked"), Count("modulesNotKnown")));
        // Of three systems of its own, only the archive has nothing on record.
        Assert.Equal(1, Count("systemsWithoutModule"));
        var modules = Table(sections, "modules");
        var payroll = Cell(Table(sections, "systems"), 1, "systemRef");
        // Another release of module B is no proof that the portal runs the validated one.
        Assert.Equal([1, 0, 0, 0, 0], modules.Rows.Select((_, i) => ((IReadOnlyList<string>)Cell(modules, i, "systems")!).Count));
        Assert.Equal("Payroll", Cell(Table(sections, "systems"), 1, "system"));
        Assert.Equal(payroll, ((IReadOnlyList<string>)Cell(modules, 0, "systems")!)[0]);
        Assert.Equal(["ML-KEM, ML-DSA", "None", "Not on record"], modules.Rows.Take(3).Select((_, i) => Cell(modules, i, "postQuantum")));
        Assert.Contains("Do not submit", modules.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_federal_plan_says_what_each_system_needs_and_which_fact_says_so()
    {
        var sections = FederalPlanReport.Build(Plan());
        var agility = Table(sections, "agility");
        Assert.Equal([("HR Portal", "Not known"), ("Payroll", "Needs a release"), ("Records archive", "Not known")], agility.Rows.Select((_, i) => ((string?)Cell(agility, i, "system"), (string?)Cell(agility, i, "needs"))));
        Assert.Equal(["Client needs a release."], (IReadOnlyList<string>)Cell(agility, 1, "because")!);
        Assert.Contains("Partly: 1 of 3", Table(sections, "contents").Rows.Single(r => (string?)r[2] == "What each system needs to change its cryptography"));
    }

    [Fact]
    public void The_protocol_register_says_purpose_and_place_and_counts_the_gaps()
    {
        var sections = AuditRegisters.Protocols(Protocols());
        // Its figure can differ from the one on Home for older connections, so the table says why.
        Assert.EndsWith("Home and Systems keep the verdict of the day a connection arrived, so for older connections the two can differ.", sections.Single(s => s.Key == "inUse").Note, StringComparison.Ordinal);
        var used = Table(sections, "inUse");
        Assert.Equal(("Payroll", "Pay staff on time (Clients to gateway)", "TLS_AES_128_GCM_SHA256", "payroll.example.test:443", "Yes"), (Cell(used, 0, "system"), Cell(used, 0, "purpose"), Cell(used, 0, "cipherSuite"), Cell(used, 0, "where"), Cell(used, 0, "quantumSafe")));
        // Nothing reported is not "no".
        Assert.Equal((null, null, "Could not judge"), (Cell(used, 1, "system"), Cell(used, 1, "purpose"), Cell(used, 1, "quantumSafe")));
        Assert.Equal("Missing for 1 of 2 rows. Record it in: owner template designation, column mission", Metric(sections, "missing", "purpose").Text);
        Assert.Contains("The standard itself was not read.", used.Note, StringComparison.Ordinal);
        Assert.Contains("no connection here shows that it was", Table(sections, "offered").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_certificate_register_puts_critical_functions_first_and_leaves_outside_services_out()
    {
        var sections = AuditRegisters.Certificates(Certificates());
        var held = Table(sections, "certificates");
        Assert.Equal([("Yes", "Payroll", "gw-1"), ("Not stated", "HR Portal", "web-1"), ("Not stated", null, null)], held.Rows.Select((_, i) => ((string?)Cell(held, i, "criticalFunction"), (string?)Cell(held, i, "system"), (string?)Cell(held, i, "device"))));
        Assert.Equal(1, Metric(sections, "missing", "outside").Value);
        Assert.Equal("Missing for 1 of 3 rows. Record it in: the inventory connection", Metric(sections, "missing", "device").Text);
        Assert.Equal(["payroll.example.test:8443", "portal.example.test:8443"], Table(sections, "addressesWithoutCertificate").Rows.Select(r => r[2]));
    }

    [Fact]
    public void The_certificate_register_never_calls_a_declared_place_seen()
    {
        var data = Certificates();
        var held = Table(AuditRegisters.Certificates(data with { Register = data.Register with { Holders = [.. data.Register.Holders.Select(h => h with { Declared = h.Address is null ? null : h.Device == "gw-1" })] } }), "certificates");
        Assert.Equal([("gw-1", "Declared, not seen in use", null), ("web-1", "Seen in use", TestData.To), (null, null, TestData.To)],
            held.Rows.Select((_, i) => ((string?)Cell(held, i, "device"), (string?)Cell(held, i, "evidence"), (DateTimeOffset?)Cell(held, i, "lastSeen"))));
    }

    [Fact]
    public void The_federal_plan_keeps_the_nine_parts_in_order_and_names_each_missing_item()
    {
        var sections = FederalPlanReport.Build(Plan());
        var contents = Table(sections, "contents");
        Assert.Same(contents, sections[0]);
        Assert.Equal(Enumerable.Range(1, 9).Cast<object?>(), contents.Rows.Select(r => r[0]).Distinct());
        var numbers = sections.Skip(1).Select(s => int.Parse(s.Title[..s.Title.IndexOf('.', StringComparison.Ordinal)], CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(numbers.Order(), numbers);
        Assert.Equal(9, numbers.Distinct().Count());
        Assert.Equal(sections.Count, sections.Select(s => s.Key).Distinct().Count());
        object?[] Item(string item) => contents.Rows.Single(r => (string?)r[2] == item);
        Assert.Equal(["Partly: 1 of 3", "Owner template designation, column fips199"], Item("FIPS 199 category of each system")[3..]);
        Assert.Equal(["Not stated", "Owner template roleAssignment"], Item("People and their roles")[3..]);
        Assert.Equal(["Not stated", "The agency adds this text. No page holds it."], Item("Risk strategy in the agency's own words")[3..]);
        Assert.Equal(["Stated", null], Item("Funding")[3..]);
        Assert.StartsWith("Not stated. ", Table(sections, "roles").Note, StringComparison.Ordinal);
        // No finding is an answer, not a gap. A date without a milestone is a gap, not a zero.
        Assert.DoesNotContain("Not stated", Table(sections, "findingOrder").Note ?? "", StringComparison.Ordinal);
        Assert.Equal(0, Metric(sections, "tlsDeadline", "tlsLate").Value);
        var none = FederalPlanReport.Build(Plan() with { Plan = MigrationPlanTests.Data() with { Schedule = new([], []) } });
        Assert.Equal((null, "Not stated: no such milestone is recorded"), (Metric(none, "tlsDeadline", "tlsLate").Value, Metric(none, "tlsDeadline", "tlsLate").Text));
        Assert.Equal(["First", "Not known", "Not known"], Table(sections, "priorities").Rows.Select(r => r[1]));
        // Every section of the plan report that is reused holds the same rows.
        var plan = MigrationPlanReport.Build(MigrationPlanTests.Data());
        foreach (var key in new[] { "costTotals", "costLines", "milestonesTls", "milestonesSignature", "governance", "exposure" })
            Assert.Equal(Table(plan, key).Rows.SelectMany(r => r.Select(v => v?.ToString())), Table(sections, key).Rows.SelectMany(r => r.Select(v => v?.ToString())));
        // One address was seen with TLS 1.3 and also offers 1.2, one only offers 1.2.
        Assert.Equal(["Only older versions seen", "Seen"], Table(sections, "tlsVersions").Rows.Select(r => r[3]));
        Assert.Equal(Rate.Of(1, 2), Metric(sections, "tlsDeadline", "tls13").Value);
    }

    [Fact]
    public void The_federal_plan_counts_only_the_agencys_own_servers_for_tls_and_says_how_many_addresses_match_no_system()
    {
        var plan = Plan();
        var visited = Enumerable.Range(0, 30).Select(i => new ProtocolUse(null, null, "TLS", "TLS 1.3", null, null, $"site-{i}.example.test:443", true, null, 5, TestData.From, TestData.To));
        var mail = new ProtocolUse(Outside, null, "TLS", "TLS 1.3", null, null, "mail.example.test:443", true, null, 5, TestData.From, TestData.To);
        var sections = FederalPlanReport.Build(plan with { Protocols = plan.Protocols with { Used = [.. plan.Protocols.Used, .. visited, mail] } });
        Assert.Equal(Rate.Of(1, 2), Metric(sections, "tlsDeadline", "tls13").Value);
        Assert.Equal(["HR Portal", "Payroll"], Table(sections, "tlsVersions").Rows.Select(r => r[0]));
        // The addresses people visit, and the one of the sample that reported no version. The mail provider is known to be outside.
        Assert.Contains("31 addresses match no system and are not counted.", sections.Single(s => s.Key == "tlsDeadline").Note, StringComparison.Ordinal);
        Assert.Contains("31 addresses match no system and are not counted.", Table(sections, "tlsVersions").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_registers_are_byte_identical_for_the_same_data_and_a_cell_never_starts_a_formula()
    {
        (string Kind, Func<IReadOnlyList<ReportSection>> Build)[] all =
        [
            (ReportKinds.FederalInventory, () => AuditRegisters.FederalInventory(Inventory())), (ReportKinds.ProtocolRegister, () => AuditRegisters.Protocols(Protocols())),
            (ReportKinds.CertificateRegister, () => AuditRegisters.Certificates(Certificates())), (ReportKinds.FederalPlan, () => FederalPlanReport.Build(Plan())),
        ];
        foreach (var (kind, build) in all)
        {
            var info = ReportCatalog.Find(kind)!;
            Assert.Equal(ReportAudience.Detail, info.Audience);
            foreach (var format in info.Formats)
            {
                byte[] Render() => ReportRenderer.Render(new ReportDocument(TestData.Metadata(kind, format), build(), null));
                var bytes = Render();
                if (format is "csv" or "json") Assert.Equal(bytes, Render());
                Assert.NotEmpty(bytes);
            }
        }
        using var zip = new ZipArchive(new MemoryStream(ReportRenderer.Render(new ReportDocument(TestData.Metadata(ReportKinds.FederalInventory, "csv"), AuditRegisters.FederalInventory(Inventory()), null))));
        using var reader = new StreamReader(zip.Entries.Single(e => e.FullName.Contains("inventory", StringComparison.Ordinal)).Open(), Encoding.UTF8);
        var text = reader.ReadToEnd();
        Assert.Contains("'=EX-0001", text, StringComparison.Ordinal);
        Assert.DoesNotContain(",=EX-0001", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_federal_plan_reads_well_in_print()
    {
        foreach (var table in FederalPlanReport.Build(Plan()).OfType<TableSection>().Where(t => t.Rows.Count > 0))
        {
            var columns = table.Columns.Where(c => !c.Below).ToList();
            var headers = columns.Select(c => c.Header).ToArray();
            var (size, widths) = Reporting.Writers.PdfReportWriter.Columns([.. columns.Select(c => c.Weight)], [[.. headers.Select(_ => new string('W', 60))]], headers, 3);
            Assert.InRange(size, 6.5, 8.5);
            Assert.True(widths.Sum() <= 499.01, table.Key);
        }
    }

    [Theory]
    [InlineData("x25519", 256)]
    [InlineData("secp384r1", 384)]
    [InlineData("P-256", 256)]
    [InlineData("ffdhe3072", 3072)]
    [InlineData("RSA-2048", 2048)]
    [InlineData("diffie-hellman-group14-sha256", 2048)]
    [InlineData("ecdsa_secp256r1_sha256", 256)]
    [InlineData("ecdsa-with-SHA384", null)]
    [InlineData("rsa_pss_rsae_sha256", null)]
    [InlineData("sha256WithRSAEncryption", null)]
    public void A_key_length_comes_from_the_key_and_never_from_a_hash(string name, int? bits) => Assert.Equal(bits, RegisterQueries.KeyBits(name));
}
