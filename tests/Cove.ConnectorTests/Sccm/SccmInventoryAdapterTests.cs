using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Sccm;
using Cove.ConnectorTests.Adcs;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Sccm;

public class SccmInventoryAdapterTests
{
    private static readonly SccmInventoryAdapter Adapter = new();
    private const string Item = """{"inventoryClass":"v_GS_OPERATING_SYSTEM","resourceId":7,"deviceName":"ws-011","groupId":1,"productName":"Windows 11"}""";

    private static string Document(string items) =>
        $$"""{"schema":"cove.sccm-inventory/1","exportedAt":"2026-12-01T04:30:00Z","collectedClasses":["v_GS_OPERATING_SYSTEM"],"unavailableClasses":["v_GS_INSTALLED_SOFTWARE","v_GS_COVE_CRYPTO_PROVIDER"],"items":[{{items}}]}""";

    private static string With(string fields) => Item[..^1] + "," + fields + "}";

    private static string Fixture(string path) => File.ReadAllText(Repo.Fixture("sccm/" + path));

    private static Task<List<AdapterRow>> Read(string path) => Adapter.ReadText(Fixture(path),
        path.EndsWith(".csv", StringComparison.Ordinal) ? Adapters.Manifest(Fixture("west-inventory.options.json")) with { Format = "csv" } : null);

    private static List<EvidenceFactRecord> Facts(IEnumerable<AdapterRow> rows) => [.. rows.Select(r => r.Record).OfType<EvidenceFactRecord>()];

    private static List<AdapterRow> Gaps(IEnumerable<AdapterRow> rows) => [.. rows.Where(r => r.Rejection?.Code == SccmInventoryAdapter.ClassUnavailable)];

    [Fact]
    public async Task Inventory_rows_become_software_install_facts()
    {
        var facts = Facts(await Read("west-inventory.json"));
        Assert.Equal(19, facts.Count);
        var java = facts.Single(f => f is { SubjectKey: "ws-017", Product: "OpenJDK" });
        Assert.Equal((FactKinds.SoftwareInstall, FactSubjects.Asset, "17.0.9", EvidenceState.Installed), (java.FactKind, java.SubjectType, java.Release, java.EvidenceState));
        Assert.Equal("16777217/v_GS_INSTALLED_SOFTWARE/1", java.NativeKey);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 21, 17, 7, 120, TimeSpan.Zero), java.ObservedAt);
        Assert.Equal(new SortedDictionary<string, string>
        {
            ["architecture"] = "x64",
            ["category"] = "product",
            ["deviceId"] = "16777217",
            ["installDate"] = "2026-11-02",
            ["inventoryClass"] = "v_GS_INSTALLED_SOFTWARE",
            ["lastInventoryAt"] = "2026-11-30T21:17:07.120Z",
            ["publisher"] = "Example OpenJDK Build",
            ["siteCode"] = "WL1",
        }, java.Attributes);
        var system = facts.Single(f => f is { SubjectKey: "ws-020" });
        Assert.Equal(("Windows 11", "10.0.26100", "operatingSystem", "Enterprise"), (system.Product, system.Release, system.Attributes["category"], system.Attributes["edition"]));
    }

    [Fact]
    public async Task Crypto_provider_rows_name_the_provider_and_a_complete_export_has_no_gap()
    {
        var rows = await Read("west-crypto-provider.json");
        Assert.All(rows, r => Assert.Null(r.Rejection));
        var provider = Facts(rows).Single(f => f.Attributes["category"] == "cryptographicProvider");
        Assert.Equal(("Example Primitive Provider", "3.2.1"), (provider.Attributes["provider"], provider.Release));
    }

    [Fact]
    public async Task Installed_software_is_never_presented_as_runtime_use()
    {
        List<AdapterRow> rows = [.. await Read("west-inventory.json"), .. await Read("west-crypto-provider.json"), .. await Read("west-upgraded-later.json")];
        Assert.Equal([EvidenceState.Installed], Adapter.Describe().EvidenceStates);
        Assert.Equal([RecordKinds.EvidenceFact], Adapter.Describe().RecordKinds);
        Assert.All(Facts(rows), f =>
        {
            Assert.Equal(EvidenceState.Installed, f.EvidenceState);
            Assert.Contains(f.Uncertainty, u => u.StartsWith("runtime: inventory shows an installation only", StringComparison.Ordinal));
            Assert.All(f.Attributes.Keys, k => Assert.Contains(k, FactKinds.Attributes[FactKinds.SoftwareInstall]));
        });
    }

    [Fact]
    public async Task Csv_and_json_give_the_same_rows()
    {
        var (json, csv) = (await Read("west-inventory.json"), await Read("west-inventory.csv"));
        Assert.Equal(json.Select(r => (r.Offset, r.Record?.NativeKey, r.Record?.ContentDigest, r.Rejection?.SafeMessage)), csv.Select(r => (r.Offset, r.Record?.NativeKey, r.Record?.ContentDigest, r.Rejection?.SafeMessage)));
    }

    [Fact]
    public async Task Reimport_repeats_keys_and_digests_and_an_upgrade_is_a_new_revision()
    {
        var first = Facts(await Read("west-inventory.json"));
        Assert.Equal(first.Select(Canonical.Serialize), Facts(await Read("west-inventory.json")).Select(Canonical.Serialize));

        var before = first.Single(f => f is { SubjectKey: "ws-017", Product: "OpenJDK" });
        var after = Facts(await Read("west-upgraded-later.json")).Single(f => f.Product == "OpenJDK");
        Assert.Equal(before.NativeKey, after.NativeKey);
        Assert.NotEqual(before.SourceRevision, after.SourceRevision);
        Assert.Equal(("17.0.9", "21.0.5"), (before.Release, after.Release));
        Assert.True(after.ObservedAt > before.ObservedAt);
    }

    [Fact]
    public async Task A_class_that_was_not_collected_and_a_device_without_data_are_reported_as_gaps()
    {
        var rows = await Read("west-inventory.json");
        var gaps = Gaps(rows);
        Assert.Equal(["$.items[19]", "inventoryClass:v_GS_COVE_CRYPTO_PROVIDER"], gaps.Select(r => r.RowLocator));
        Assert.All(gaps, g => Assert.Contains("does not mean that nothing is installed", g.Rejection!.SafeMessage));
        Assert.Equal(Enumerable.Range(0, 21).Select(i => (long)i), rows.Select(r => r.Offset));
    }

    [Fact]
    public async Task Silent_gaps_are_found_as_well()
    {
        var unlisted = Gaps(await Read("unavailable/class-without-rows.json"));
        Assert.Equal(["inventoryClass:v_GS_INSTALLED_SOFTWARE", "inventoryClass:v_GS_COVE_CRYPTO_PROVIDER"], unlisted.Select(r => r.RowLocator));
        Assert.Contains("listed as collected, but the export has no row", unlisted[0].Rejection!.SafeMessage);
        Assert.Contains("does not state whether", unlisted[1].Rejection!.SafeMessage);

        var device = Gaps(await Read("unavailable/device-without-software.json"));
        Assert.Equal(["inventoryClass:v_GS_INSTALLED_SOFTWARE/resourceId:16777212", "inventoryClass:v_GS_COVE_CRYPTO_PROVIDER"], device.Select(r => r.RowLocator));
    }

    [Fact]
    public async Task A_resumed_run_still_finds_the_same_gaps()
    {
        var text = Fixture("unavailable/device-without-software.json");
        var full = await Adapter.ReadText(text);
        var resumed = await Adapter.ReadText(text, resumeAfter: 1);
        Assert.Equal(full.Skip(2).Select(r => (r.Offset, r.RowLocator)), resumed.Select(r => (r.Offset, r.RowLocator)));
        // Gaps are not rows of the file, so they cannot hide a shortfall.
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => Adapter.ReadText(text, Adapters.Manifest() with { ExpectedRecords = 4 })));
    }

    [Theory]
    [InlineData("malformed/secret-field.json", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/secret-column.csv", ErrorCodes.ProhibitedContent)]
    [InlineData("malformed/incompatible-version.json", ErrorCodes.UnsupportedSchema)]
    [InlineData("malformed/interrupted-truncated.json", ErrorCodes.InterruptedTransfer)]
    public async Task Files_are_refused_as_a_whole(string path, string code)
    {
        var error = await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(path));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("PLANTED", error.Message);
    }

    [Fact]
    public async Task Bad_rows_are_rejected_without_echoing_values_and_good_rows_survive()
    {
        var bad = await Read("malformed/bad-rows.json");
        Assert.Equal([null, "missing_field:productName", "missing_field:groupId", "invalid_value:release", "invalid_value:lastInventoryAt", "invalid_value:inventoryClass", "invalid_value:",
            "invalid_value:inventoryClass", null, "inventory_class_unavailable:inventoryClass"], bad.Select(r => r.Rejection is null ? null : $"{r.Rejection.Code}:{r.Rejection.Field}"));
        var secret = await Read("malformed/secret-value.json");
        Assert.Equal("prohibited_content:publisher", $"{secret[1].Rejection!.Code}:{secret[1].Rejection!.Field}");
        Assert.DoesNotContain("PLANTED", JsonSerializer.Serialize(bad.Concat(secret).Select(r => r.Rejection)));
    }

    [Fact]
    public async Task Missing_release_and_inventory_time_and_a_free_text_install_date_stay_unknown_with_a_reason()
    {
        var fact = Facts(await Adapter.ReadText(Document(With("\"installDate\":\"last spring\"")))).Single();
        Assert.Equal((null, null, false), (fact.Release, fact.ObservedAt, fact.Attributes.ContainsKey("installDate")));
        foreach (var name in new[] { "release:", "observedAt:", "installDate:" }) Assert.Contains(fact.Uncertainty, u => u.StartsWith(name, StringComparison.Ordinal));
        Assert.DoesNotContain("spring", Canonical.Serialize(fact));
    }

    [Theory]
    [InlineData("2026-11-30T21:17:07Z", "2026-11-30T21:17:07Z", null)]
    [InlineData("2026-11-30T16:17:07.500-05:00", "2026-11-30T21:17:07.500Z", "-05:00")]
    public async Task Inventory_times_are_utc_with_source_precision(string stated, string expected, string? offset)
    {
        var fact = Facts(await Adapter.ReadText(Document(With($"\"lastInventoryAt\":\"{stated}\"")))).Single();
        Assert.Equal((expected, offset), (fact.Attributes["lastInventoryAt"], fact.OriginalOffset));
        Assert.Equal(DateTimeOffset.Parse(stated, System.Globalization.CultureInfo.InvariantCulture), fact.ObservedAt);
    }

    [Fact]
    public async Task Limits_and_envelope_checks_apply()
    {
        Task<string> Error(string text, AdapterLimits? limits = null) => Adapters.DocumentError(() => Adapter.ReadText(text, limits: limits));
        var good = Document(Item);
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(good, AdapterLimits.Default with { MaxBytes = 100 }));
        Assert.Equal(ErrorCodes.LimitExceeded, await Error(Document(Item + "," + Item), AdapterLimits.Default with { MaxRecords = 1 }));
        Assert.Equal(ErrorCodes.LimitExceeded, Assert.Single(await Adapter.ReadText(Document(With($"\"release\":\"{new string('1', 101)}\""))), r => r.Rejection?.Field == "release").Rejection!.Code);
        Assert.Equal(ErrorCodes.InvalidValue, await Error(good.Replace("[\"v_GS_OPERATING_SYSTEM\"]", "[\"v_GS_OTHER\"]")));
        Assert.Equal(ErrorCodes.InvalidValue, await Error(good.Replace("[\"v_GS_OPERATING_SYSTEM\"]", "[\"v_GS_INSTALLED_SOFTWARE\"]")));
        Assert.Equal(ErrorCodes.MalformedDocument, await Error(good.Replace("\"exportedAt\"", "\"other\"")));
    }

    [Fact]
    public void Descriptor_configuration_and_schema_agree()
    {
        var descriptor = Adapter.Describe();
        Assert.Equal("sccm.inventory-export", descriptor.Kind);
        Assert.Empty(Adapter.ValidateConfig(JsonDocument.Parse(Fixture("west-inventory.options.json")).RootElement));
        Assert.Single(Adapter.ValidateConfig(JsonDocument.Parse("""{"collectedClasses":["v_GS_OTHER"]}""").RootElement));
        ExportSchemas.AssertMatches("cove.sccm-inventory-1.schema.json", descriptor.FieldAllowlist, new() { ["items"] = "item" });
    }
}
