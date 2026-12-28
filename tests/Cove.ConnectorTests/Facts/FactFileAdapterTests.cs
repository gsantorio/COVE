using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Facts;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.Facts;

public class FactFileAdapterTests
{
    public static TheoryData<string> Kinds() => new(FactKinds.Attributes.Keys);
    public static TheoryData<string> MalformedFiles() => new(FactFixtures.Malformed.EnumerateObject().Select(p => p.Name));

    [Fact]
    public async Task West_facts_match_the_expected_counts_for_every_kind()
    {
        var records = (await FactFixtures.Read("west/facts.json")).Records();
        var expected = FactFixtures.Expected.GetProperty("byKind").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
        Assert.Equal(FactKinds.Attributes.Keys.Order(), expected.Keys.Order());
        Assert.All(expected.Values, count => Assert.True(count >= 2));
        Assert.Equal(expected, records.GroupBy(r => r.FactKind).ToDictionary(g => g.Key, g => g.Count()));
        Assert.Equal(FactFixtures.Expected.GetProperty("total").GetInt32(), records.Count);
        Assert.Equal(records.Count, records.Select(r => r.NativeKey).Distinct().Count());
        Assert.All(records, r =>
        {
            Assert.StartsWith("west-facts/facts/" + r.FactKind + "/", r.NativeKey);
            Assert.Equal(new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.Zero), r.ObservedAt);
            Assert.Equal(("digest", r.ContentDigest), (r.RevisionMethod, r.SourceRevision));
        });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Json_and_csv_give_identical_records(string kind)
    {
        var json = (await FactFixtures.Read("west/facts.json")).Records().Where(r => r.FactKind == kind).Select(FactFixtures.Content);
        var csv = (await FactFixtures.Read($"west/csv/{kind}.csv")).Records().Select(FactFixtures.Content);
        Assert.Equal(json, csv);
    }

    /// <summary>Covers the attributes that the fixtures leave out: each one is stored as supplied, from both forms.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Every_allowlisted_attribute_round_trips(string kind)
    {
        var fact = FactFixtures.Fact(kind);
        fact["id"] = "all";
        fact["validFrom"] = "2026-01-01";
        fact["validTo"] = "2026-12-31";
        fact["reference"] = "REF-EX, \"quoted\"";
        var values = FactKinds.Attributes[kind].ToDictionary(name => name, name =>
            FactTemplates.Vocabularies.TryGetValue(name, out var words) ? words[^1]
            : FactTemplates.Dates.Contains(name) ? "2026-06-30"
            : FactTemplates.Booleans.Contains(name) ? "false"
            : FactTemplates.WholeNumbers.Contains(name) ? "0"
            : FactTemplates.Digests.Contains(name) ? "sha256:" + new string('0', 64) : "Example " + name);
        fact["attributes"] = new JsonObject(values.Select(v => KeyValuePair.Create(v.Key, (JsonNode?)v.Value)));

        var fromJson = Assert.Single((await FactFixtures.ReadFacts(fact.DeepClone())).Records());
        var cells = FactTemplates.Columns(kind).Select(c => values.GetValueOrDefault(c) ?? (string?)fact[c] ?? "");
        var fromCsv = Assert.Single((await FactFixtures.ReadCsv(FactFixtures.CsvLine(FactTemplates.Columns(kind)) + FactFixtures.CsvLine(cells))).Records());
        Assert.Equal(values.OrderBy(v => v.Key, StringComparer.Ordinal), fromJson.Attributes);
        Assert.Equal(FactFixtures.Content(fromJson), FactFixtures.Content(fromCsv));
        Assert.Equal($"west-facts/facts/{kind}/id/all", fromJson.NativeKey);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "REF-EX, \"quoted\""), (fromJson.ValidFrom, fromJson.ValidTo, fromJson.Reference));
    }

    [Fact]
    public async Task A_second_import_is_identical_and_a_later_file_changes_only_the_time()
    {
        var first = (await FactFixtures.Read("west/facts.json")).Records();
        var again = (await FactFixtures.Read("west/facts.json")).Records();
        Assert.Equal(first.Select(Canonical.Serialize), again.Select(Canonical.Serialize));

        var text = System.Text.Encoding.UTF8.GetString(FactFixtures.Bytes("west/facts.json")).Replace("2026-12-01T18:00:00Z", "2026-12-08T18:00:00Z");
        var later = (await new FactFileAdapter().ReadText(text)).Records();
        Assert.Equal(first.Select(r => (r.NativeKey, r.ContentDigest)), later.Select(r => (r.NativeKey, r.ContentDigest)));
        Assert.All(later, r => Assert.True(r.ObservedAt > first[0].ObservedAt));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task An_edited_row_keeps_its_key_and_gets_a_new_digest(string kind)
    {
        var fact = FactFixtures.Fact(kind);
        var before = Assert.Single((await FactFixtures.ReadFacts(fact.DeepClone())).Records());
        fact["reference"] = "REF-EX-CORRECTED";
        var after = Assert.Single((await FactFixtures.ReadFacts(fact)).Records());
        Assert.Equal(before.NativeKey, after.NativeKey);
        Assert.NotEqual(before.ContentDigest, after.ContentDigest);
    }

    [Fact]
    public async Task Every_mapped_field_and_attribute_is_part_of_the_digest()
    {
        var fact = FactFixtures.Fact(FactKinds.StorageProtection);
        fact["id"] = "one";
        var digest = Assert.Single((await FactFixtures.ReadFacts(fact.DeepClone())).Records()).ContentDigest;
        foreach (var (field, value) in new[] { ("subjectKey", "Other"), ("product", "Other"), ("release", "2"), ("validFrom", "2026-01-01"), ("validTo", "2026-01-01"), ("reference", "Other"), ("evidenceState", "claimed") })
        {
            var edited = fact.DeepClone();
            edited[field] = value;
            Assert.NotEqual(digest, Assert.Single((await FactFixtures.ReadFacts(edited)).Records()).ContentDigest);
        }
        foreach (var name in FactKinds.Attributes[FactKinds.StorageProtection])
        {
            var edited = fact.DeepClone();
            edited["attributes"]![name] = null;
            Assert.NotEqual(digest, Assert.Single((await FactFixtures.ReadFacts(edited)).Records()).ContentDigest);
        }
    }

    [Theory]
    [MemberData(nameof(MalformedFiles))]
    public async Task Malformed_input_has_its_documented_outcome(string path)
    {
        var expected = FactFixtures.Malformed.GetProperty(path);
        if (expected.TryGetProperty("documentError", out var error))
        {
            var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => FactFixtures.Read("malformed/" + path));
            Assert.Equal(error.GetString(), refused.Code);
            AssertSafe(refused.Message);
            return;
        }
        var rows = await FactFixtures.Read("malformed/" + path);
        Assert.Equal(expected.GetProperty("accepted").GetInt32(), rows.Count(r => r.Record is not null));
        Assert.Equal(expected.GetProperty("rejected").EnumerateArray().Select(r => (r.GetProperty("code").GetString(), r.GetProperty("field").GetString())),
            rows.Where(r => r.Rejection is not null).Select(r => ((string?)r.Rejection!.Code, r.Rejection.Field)));
        AssertSafe(JsonSerializer.Serialize(rows, Canonical.Json));
    }

    private static void AssertSafe(string text)
    {
        foreach (var value in new[] { "PLANTED", "BEGIN", "hsmPassword", "privateKey", "accessToken", "unlockPassword", "comment", "0000000000000000" }) Assert.DoesNotContain(value, text);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("pin")]
    [InlineData("PIN")]
    [InlineData("api_key")]
    [InlineData("keyMaterial")]
    [InlineData("clientSecret")]
    public async Task A_secret_named_attribute_refuses_json_and_csv_whole(string name)
    {
        var fact = FactFixtures.Fact(FactKinds.StorageProtection);
        fact["attributes"]![name] = "planted";
        Assert.Equal(ErrorCodes.ProhibitedContent, await Adapters.DocumentError(() => FactFixtures.ReadFacts(FactFixtures.Fact(FactKinds.Designation), fact)));
        var header = FactFixtures.CsvLine([.. FactTemplates.Columns(FactKinds.StorageProtection), name]);
        Assert.Equal(ErrorCodes.ProhibitedContent, await Adapters.DocumentError(() => FactFixtures.ReadCsv(header)));
    }

    /// <summary>Key-like values are made here, so that no such value is stored in the repository.</summary>
    [Fact]
    public async Task Key_references_accept_labels_and_refuse_keys()
    {
        var bytes = Enumerable.Range(0, 32).Select(i => (byte)(i * 73 + 41)).ToArray();
        var hex = Convert.ToHexString(bytes);
        var base64 = Convert.ToBase64String(bytes);
        string[] keys =
        [
            hex, hex.ToLowerInvariant(), hex[..32], "key " + hex, string.Join(':', hex.Chunk(2).Select(p => new string(p))), base64, base64.TrimEnd('='),
            base64.Replace('+', '-').Replace('/', '_'), Convert.ToBase64String(bytes[..16]), "-----BEGIN EXAMPLE KEY-----\nabc",
        ];
        string[] references =
        [
            "slot 3", "label payroll-ledger-kek, version 7", "0b6f1c9e-7d52-4c0a-9c1e-52f0a1b2c3d4", "hsm-west-01/partition/payroll/ledger/master-key-2026",
            "Payroll-West-Ledger-Master-Key-2026-Primary-Slot-01", "CKA_ID 0x2a07", "key id 5e0a02",
        ];
        foreach (var name in FactTemplates.KeyReferences)
        {
            var fact = FactFixtures.Fact(FactKinds.Attributes[FactKinds.VpnTunnel].Contains(name) ? FactKinds.VpnTunnel : FactKinds.StorageProtection);
            foreach (var key in keys)
            {
                fact["attributes"]![name] = key;
                var rejection = (await FactFixtures.ReadFacts(fact.DeepClone())).Rejected();
                Assert.Equal((ErrorCodes.ProhibitedContent, "attributes." + name), (rejection.Code, rejection.Field));
                Assert.DoesNotContain(key, rejection.SafeMessage);
            }
            foreach (var reference in references)
            {
                fact["attributes"]![name] = reference;
                Assert.Equal(reference, Assert.Single((await FactFixtures.ReadFacts(fact.DeepClone())).Records()).Attributes[name]);
            }
        }
    }

    [Fact]
    public async Task Missing_owner_input_stays_missing_and_is_named()
    {
        var records = (await FactFixtures.Read("west/facts.json")).Records();
        var lifetime = records.Single(r => r is { FactKind: FactKinds.DataLifetime, SubjectKey: "HR Portal" });
        Assert.False(lifetime.Attributes.ContainsKey("protectUntil"));
        Assert.Contains("protectUntil: not stated", lifetime.Uncertainty);
        var lifecycle = records.Single(r => r is { FactKind: FactKinds.ProductLifecycle, Product: "Example Gateway Appliance" });
        Assert.False(lifecycle.Attributes.ContainsKey("supportCommitment"));
        Assert.Contains("supportCommitment: not stated", lifecycle.Uncertainty);

        var fact = FactFixtures.Fact(FactKinds.DataLifetime);
        fact["attributes"]!["protectUntil"] = "";
        fact["attributes"]!["protectYears"] = "  ";
        fact["attributes"]!["replacementLeadDays"] = null;
        Assert.Equal(["dataSet", "exposedPath"], Assert.Single((await FactFixtures.ReadFacts(fact)).Records()).Attributes.Keys);
    }

    [Fact]
    public async Task An_evidence_state_is_never_promoted()
    {
        async Task<EvidenceFactRecord> Defaulted(string kind)
        {
            var fact = FactFixtures.Fact(kind);
            fact["evidenceState"] = null;
            return Assert.Single((await FactFixtures.ReadFacts(fact)).Records());
        }
        foreach (var kind in FactKinds.Attributes.Keys)
        {
            var record = await Defaulted(kind);
            Assert.Equal(kind == FactKinds.SupplierResponse ? "claimed" : "declared", record.EvidenceState);
            Assert.Contains(record.Uncertainty, u => u.StartsWith("evidenceState: not stated", StringComparison.Ordinal));
            foreach (var state in EvidenceState.All.Except(FactTemplates.PermittedStates(kind)))
            {
                var fact = FactFixtures.Fact(kind);
                fact["evidenceState"] = state;
                Assert.Equal(ErrorCodes.EvidenceStateNotPermitted, (await FactFixtures.ReadFacts(fact)).Rejected().Code);
            }
        }
        foreach (var name in new[] { "outcome", "testedAt" })
        {
            var pilot = FactFixtures.Fact(FactKinds.PilotResult);
            pilot["attributes"]![name] = "";
            Assert.Equal(ErrorCodes.EvidenceStateNotPermitted, (await FactFixtures.ReadFacts(pilot)).Rejected().Code);
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Only_the_subject_types_of_the_contract_are_accepted(string kind)
    {
        foreach (var subject in FactSubjects.All)
        {
            var fact = FactFixtures.Fact(kind);
            fact["subjectType"] = subject;
            if (subject == FactSubjects.Product) fact["product"] = (string)fact["subjectKey"]!;
            var row = Assert.Single(await FactFixtures.ReadFacts(fact));
            if (FactTemplates.Rules[kind].Subjects.Contains(subject)) Assert.NotNull(row.Record);
            else Assert.Equal((ErrorCodes.InvalidValue, "subjectType"), (row.Rejection!.Code, row.Rejection.Field));
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Values_are_checked_by_format_and_required_fields_are_required(string kind)
    {
        async Task<RowRejection> With(string name, string? value)
        {
            var fact = FactFixtures.Fact(kind);
            if (name is "product" or "release") fact[name] = value;
            else fact["attributes"]![name] = value;
            return (await FactFixtures.ReadFacts(fact)).Rejected();
        }
        foreach (var name in FactTemplates.Rules[kind].Required) Assert.Equal(ErrorCodes.MissingField, (await With(name, null)).Code);
        foreach (var name in FactKinds.Attributes[kind])
        {
            string[] bad = FactTemplates.Vocabularies.ContainsKey(name) ? ["sometimes"]
                : FactTemplates.Dates.Contains(name) ? ["2026-02-30", "01/02/2026", "2026-1-2", "2026-01-02T00:00:00Z"]
                : FactTemplates.Booleans.Contains(name) ? ["True", "yes", "1"]
                : FactTemplates.WholeNumbers.Contains(name) ? ["-1", "1.5", "007", "1e3", "12 days", "1000000000"]
                : FactTemplates.Digests.Contains(name) ? ["sha256:abc", new string('0', 64), "sha256:" + new string('A', 64)] : [];
            foreach (var value in bad)
            {
                var rejection = await With(name, value);
                Assert.Equal((ErrorCodes.InvalidValue, "attributes." + name), (rejection.Code, rejection.Field));
                Assert.DoesNotContain($"'{value}'", rejection.SafeMessage);
            }
        }
    }

    [Fact]
    public async Task Secret_values_and_contradictory_periods_are_rejected()
    {
        var fact = FactFixtures.Fact(FactKinds.ChangePath);
        fact["reference"] = "https://user:planted@tickets.example.test/1";
        Assert.Equal(ErrorCodes.ProhibitedContent, (await FactFixtures.ReadFacts(fact.DeepClone())).Rejected().Code);
        fact["reference"] = null;
        fact["attributes"]!["notes"] = "password: planted";
        Assert.Equal(ErrorCodes.ProhibitedContent, (await FactFixtures.ReadFacts(fact.DeepClone())).Rejected().Code);
        fact["attributes"]!["notes"] = null;
        fact["validFrom"] = "2026-02-01";
        fact["validTo"] = "2026-01-31";
        Assert.Equal("validTo", (await FactFixtures.ReadFacts(fact.DeepClone())).Rejected().Field);
        fact["validTo"] = null;
        fact["product"] = "Another product";
        Assert.Equal("product", (await FactFixtures.ReadFacts(fact)).Rejected().Field);
    }

    [Fact]
    public async Task Successive_periods_need_their_own_id()
    {
        var first = FactFixtures.Fact(FactKinds.SegmentResponsibility);
        var second = first.DeepClone();
        second["validFrom"] = "2027-01-01";
        var rows = await FactFixtures.ReadFacts(first.DeepClone(), second.DeepClone());
        Assert.NotNull(rows[0].Record);
        Assert.Equal(ErrorCodes.AmbiguousRevision, rows[1].Rejection!.Code);
        second["id"] = "responsibility-2027";
        Assert.Equal(2, (await FactFixtures.ReadFacts(first, second)).Records().Select(r => r.NativeKey).Distinct().Count());
    }

    [Fact]
    public async Task Csv_needs_its_preparation_time_and_an_unchanged_header()
    {
        var adapter = new FactFileAdapter();
        var good = System.Text.Encoding.UTF8.GetString(FactFixtures.Bytes("west/csv/roleAssignment.csv"));
        Assert.Equal(ErrorCodes.MissingField, await Adapters.DocumentError(() => adapter.ReadText(good, FactFixtures.Csv with { Options = null })));
        Assert.Equal(ErrorCodes.InvalidValue, await Adapters.DocumentError(() =>
            adapter.ReadText(good, FactFixtures.Csv with { Options = JsonDocument.Parse("""{"generatedAt":"yesterday"}""").RootElement })));
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => FactFixtures.ReadCsv(good.Replace("kind,id", "id,kind"))));
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => FactFixtures.ReadCsv("")));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => FactFixtures.ReadCsv(good + "roleAssignment,x")));
        // A byte order mark and the empty rows that a spreadsheet leaves behind change nothing.
        var columns = FactTemplates.Columns(FactKinds.RoleAssignment).Count;
        var saved = await FactFixtures.ReadCsv("\uFEFF" + good + new string(',', columns - 1) + "\r\n\r\n");
        Assert.Equal((await FactFixtures.ReadCsv(good)).Records().Select(Canonical.Serialize), saved.Records().Select(Canonical.Serialize));
        Assert.Equal(2, (await adapter.ReadText(good, FactFixtures.Csv with { Format = null, ContentType = "text/csv; charset=utf-8" })).Count);
    }

    [Fact]
    public async Task A_designation_file_from_before_the_new_columns_is_still_read()
    {
        const string former = "kind,id,subjectType,subjectKey,product,release,validFrom,validTo,reference,evidenceState,highValue,mission,environment,impact,sensitivityEndDate,approvedBy";
        const string row = "designation,des-9,system,Payroll,,,,,GOV-EX-9,declared,true,Pay staff on time,,,,";
        var now = string.Join(',', FactTemplates.Columns(FactKinds.Designation));
        Assert.StartsWith(former + ",", now, StringComparison.Ordinal);
        var added = now.Count(c => c == ',') - former.Count(c => c == ',');
        Assert.Equal((await FactFixtures.ReadCsv(former + "\r\n" + row + "\r\n")).Records().Select(FactFixtures.Content), (await FactFixtures.ReadCsv(now + "\r\n" + row + new string(',', added) + "\r\n")).Records().Select(FactFixtures.Content));
        // Any other shortened header is refused, as before.
        Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => FactFixtures.ReadCsv(former + ",criticalFunction\r\n" + row + ",\r\n")));
    }

    [Fact]
    public async Task A_module_validation_file_from_before_the_new_columns_is_still_read()
    {
        const string former = "kind,id,subjectType,subjectKey,product,release,validFrom,validTo,reference,evidenceState,validationReference,standard,moduleName,moduleVersion,operatingEnvironment,mode,status,assuranceReviewDate,assuranceReviewer";
        const string row = "moduleValidation,mod-9,product,Example Module,Example Module,1.0,,,,declared,9999,FIPS 140-3,,,,,active,,";
        var now = string.Join(',', FactTemplates.Columns(FactKinds.ModuleValidation));
        Assert.Equal(former + ",sunsetDate,approvedAlgorithms", now);
        Assert.Equal((await FactFixtures.ReadCsv(former + "\r\n" + row + "\r\n")).Records().Select(FactFixtures.Content), (await FactFixtures.ReadCsv(now + "\r\n" + row + ",,\r\n")).Records().Select(FactFixtures.Content));
    }

    [Fact]
    public async Task Limits_resume_and_manifest_checks()
    {
        var adapter = new FactFileAdapter();
        var bytes = FactFixtures.Bytes("west/facts.json");
        Task<List<AdapterRow>> With(FileManifest manifest, AdapterLimits? limits = null) => adapter.ReadAll(new MemoryStream(bytes), manifest, limits);
        var all = await FactFixtures.Read("west/facts.json");
        Assert.Equal(all.Skip(30).Select(r => (r.Offset, r.Record!.NativeKey)),
            (await FactFixtures.Read("west/facts.json", resumeAfter: 29)).Select(r => (r.Offset, r.Record!.NativeKey)));
        Assert.Equal(all.Count, (await adapter.ReadAll(new TrickleStream(bytes, 7))).Count);
        Assert.Equal(all.Count, (await With(Adapters.Manifest() with { ExpectedSha256 = Canonical.Sha256Hex(bytes), ExpectedRecords = all.Count })).Count);
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => With(Adapters.Manifest(), AdapterLimits.Default with { MaxBytes = 500 })));
        Assert.Equal(ErrorCodes.LimitExceeded, await Adapters.DocumentError(() => With(Adapters.Manifest(), AdapterLimits.Default with { MaxRecords = 1 })));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => With(Adapters.Manifest() with { ExpectedSha256 = new string('0', 64) })));
        Assert.Equal(ErrorCodes.InterruptedTransfer, await Adapters.DocumentError(() => With(Adapters.Manifest() with { ExpectedRecords = all.Count + 1 })));
        var fact = FactFixtures.Fact(FactKinds.ChangePath);
        fact["subjectKey"] = string.Join(' ', Enumerable.Repeat("name", 41));
        fact["product"] = string.Join(' ', Enumerable.Repeat("name", 41));
        Assert.Equal(ErrorCodes.LimitExceeded, (await FactFixtures.ReadFacts(fact)).Rejected().Code);
    }
}

public class TunnelTemplateTests
{
    private static Task<List<AdapterRow>> With(string attribute, string value)
    {
        var fact = FactFixtures.Fact(FactKinds.VpnTunnel);
        fact["attributes"]![attribute] = value;
        return FactFixtures.ReadFacts(fact);
    }

    [Theory]
    [InlineData("psk")]
    [InlineData("ppk")]
    [InlineData("PSK value")]
    [InlineData("presharedKey")]
    [InlineData("pre-shared key")]
    [InlineData("preshared_key")]
    [InlineData("sharedKey")]
    [InlineData("ike key")]
    [InlineData("postQuantumPresharedKeyValue")]
    [InlineData("secret")]
    public async Task A_column_for_a_key_refuses_the_whole_file(string column)
    {
        var header = string.Join(',', FactTemplates.Columns(FactKinds.VpnTunnel)) + "," + column + "\r\n";
        var error = await Assert.ThrowsAsync<AdapterDocumentException>(() => FactFixtures.ReadCsv(header + "vpnTunnel,,asset,gw,,,,,,,T1,,,,,,,,,,,,PLANTED\r\n"));
        Assert.Equal(ErrorCodes.ProhibitedContent, error.Code);
        Assert.DoesNotContain("PLANTED", error.Message, StringComparison.Ordinal);
        error = await Assert.ThrowsAsync<AdapterDocumentException>(() => With(column, "PLANTED"));
        Assert.Equal(ErrorCodes.ProhibitedContent, error.Code);
    }

    [Theory]
    [InlineData("usesPresharedKey", "correct horse")]
    [InlineData("postQuantumPresharedKey", "correct horse")]
    [InlineData("tunnelName", "0123456789abcdef0123456789abcdef")]
    [InlineData("keyExchange", "UExBTlRFRFBMQU5URURQTEFOVEVE==")]
    [InlineData("integrity", "0123456789abcdef0123456789abcdef")]
    public async Task A_key_typed_into_another_column_refuses_the_row_and_is_not_repeated(string attribute, string value)
    {
        var refused = (await With(attribute, value)).Rejected();
        Assert.DoesNotContain(value, JsonSerializer.Serialize(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preshared_key_that_authenticates_cannot_be_stated_as_not_used()
    {
        var fact = FactFixtures.Fact(FactKinds.VpnTunnel);
        fact["attributes"]!["authentication"] = "presharedKey";
        fact["attributes"]!["usesPresharedKey"] = "no";
        Assert.Equal("attributes.usesPresharedKey", (await FactFixtures.ReadFacts(fact)).Rejected().Field);
    }

    [Theory]
    [InlineData("observed")]
    [InlineData("configured")]
    [InlineData("tested")]
    public async Task What_a_person_fills_in_is_a_statement(string state)
    {
        var fact = FactFixtures.Fact(FactKinds.VpnTunnel);
        fact["evidenceState"] = state;
        Assert.NotNull((await FactFixtures.ReadFacts(fact)).Rejected());
    }
}
