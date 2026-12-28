using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.KeyLists;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.KeyLists;

/// <summary>Synthetic lists in the shapes of the three vendors' own pages. No key here belongs to anything.</summary>
public class KeyListAdapterTests
{
    private static readonly KeyListAdapter Adapter = new();
    private static string Text(string file) => File.ReadAllText(Repo.Fixture("key-lists/" + file));

    private static async Task<List<EvidenceFactRecord>> Read(string text) => [.. (await Adapter.ReadText(text)).Select(r => Assert.IsType<EvidenceFactRecord>(r.Record))];
    private static EvidenceFactRecord Named(List<EvidenceFactRecord> records, string name) => Assert.Single(records, r => r.Attributes.GetValueOrDefault("keyName") == name);
    private static string? A(EvidenceFactRecord record, string name) => record.Attributes.GetValueOrDefault(name);

    [Fact]
    public async Task Every_command_about_an_aws_key_ends_in_one_row()
    {
        var records = await Read(Text("aws.json"));
        Assert.Equal(7, records.Count);
        var ledger = Named(records, "alias/payroll-ledger");
        Assert.Equal(("aws", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", "Enabled", "2025-03-04T10:15:30Z"), (A(ledger, "provider"), A(ledger, "keySpec"), A(ledger, "usage"), A(ledger, "state"), A(ledger, "createdAt")));
        Assert.Equal(("365", "2027-03-04T10:15:30Z", "AWS_KMS", null), (A(ledger, "rotation"), A(ledger, "nextRotationAt"), A(ledger, "protection"), A(ledger, "inHsm")));
        // Nothing ties an AWS key to a system: the list-keys and describe-key output holds no tag.
        Assert.All(records, r => Assert.Equal((FactKinds.CryptographicKey, FactSubjects.Key, r.Attributes["keyId"], EvidenceState.Configured), (r.FactKind, r.SubjectType, r.SubjectKey, r.EvidenceState)));
        var hsm = Assert.Single(records, r => A(r, "inHsm") == "true");
        Assert.Equal(("AWS_CLOUDHSM", "off"), (A(hsm, "protection"), A(hsm, "rotation")));
        // Rotation is a command of its own. What it did not say is not known, and not "off".
        Assert.Equal(5, records.Count(r => A(r, "rotation") is null));
    }

    [Fact]
    public async Task Tens_of_thousands_of_aliases_find_their_keys_at_once()
    {
        const int Count = 20_000;
        static string Id(int n) => $"00000000-0000-4000-8000-{n:000000000000}";
        var keys = string.Join(',', Enumerable.Range(0, Count).Select(n => $$"""{"KeyId":"{{Id(n)}}","KeyArn":"arn:aws:kms:us-east-1:111122223333:key/{{Id(n)}}"}"""));
        var aliases = string.Join(',', Enumerable.Range(0, Count).Select(n => $$"""{"AliasName":"alias/a{{n}}","AliasArn":"arn:aws:kms:us-east-1:111122223333:alias/a{{n}}","TargetKeyId":"{{Id(n)}}"}"""));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var records = await Read($$"""{"Keys":[{{keys}}]}{"Aliases":[{{aliases}}]}""");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        Assert.Equal(Count, records.Count);
        Assert.EndsWith(Id(7), A(Named(records, "alias/a7"), "keyId"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_azure_key_gets_its_size_from_the_length_of_the_modulus_and_its_system_from_the_tag()
    {
        var records = await Read(Text("azure-list.json") + Text("azure-show.json"));
        Assert.Equal(3, records.Count);
        var backup = Named(records, "payroll-backup");
        Assert.Equal(("RSA-HSM 3072", "wrapKey, unwrapKey", "Enabled", "true", "2024-06-01T08:00:00Z"), (A(backup, "keySpec"), A(backup, "usage"), A(backup, "state"), A(backup, "inHsm"), A(backup, "createdAt")));
        Assert.Equal((FactSubjects.System, "Payroll", "https://example-west.vault.example.test/keys/payroll-backup"), (backup.SubjectType, backup.SubjectKey, A(backup, "keyId")));
        var signing = Named(records, "code-signing");
        Assert.Equal(("EC P-256", "false", FactSubjects.Key), (A(signing, "keySpec"), A(signing, "inHsm"), signing.SubjectType));
        // The list alone does not say what type a key is, and nobody guesses.
        var listed = Named(records, "only-listed");
        Assert.Null(A(listed, "keySpec"));
        Assert.Contains("keySpec: not stated", listed.Uncertainty);
    }

    [Fact]
    public async Task A_google_key_keeps_its_algorithm_rotation_and_protection_level()
    {
        var records = await Read(Text("google.json"));
        Assert.Equal(5, records.Count);
        var ledger = Named(records, "ledger");
        Assert.Equal(("GOOGLE_SYMMETRIC_ENCRYPTION", "90", "2026-12-30T00:00:00Z", "HSM", "true", "ENABLED"), (A(ledger, "keySpec"), A(ledger, "rotation"), A(ledger, "nextRotationAt"), A(ledger, "protection"), A(ledger, "inHsm"), A(ledger, "state")));
        Assert.Equal((FactSubjects.System, "payroll"), (ledger.SubjectType, ledger.SubjectKey));
        Assert.Equal("off", A(Named(records, "release"), "rotation"));
        Assert.Null(A(Named(records, "outside"), "inHsm"));
    }

    [Fact]
    public async Task Only_what_the_contract_names_is_kept_and_no_public_key_value_account_note_or_other_tag()
    {
        var kept = JsonSerializer.Serialize((await Read(Text("aws.json"))).Concat(await Read(Text("azure-show.json"))).Concat(await Read(Text("google.json"))).Select(r => r.Attributes));
        foreach (var record in await Read(Text("azure-show.json"))) Assert.All(record.Attributes.Keys, k => Assert.Contains(k, FactKinds.All[FactKinds.CryptographicKey]));
        using var show = JsonDocument.Parse("[" + Text("azure-show.json").Replace("}\n{", "},{", StringComparison.Ordinal) + "]");
        var modulus = show.RootElement[0].GetProperty("key").GetProperty("n").GetString()!;
        Assert.All([modulus, modulus[..24], "Made up", "made up", "contact", "AQAB", "CurrentKeyMaterialId"], dropped => Assert.DoesNotContain(dropped, kept, StringComparison.Ordinal));
    }

    public static TheoryData<string> WithAKey
    {
        get
        {
            const string Value = "\"bWFkZSB1cCwgbm90IGEga2V5\"";
            var data = new TheoryData<string>();
            foreach (var member in new[] { "d", "dp", "dq", "p", "q", "qi", "k", "t", "key_hsm" }) data.Add("{\"key\":{\"kid\":\"https://v.example.test/keys/a/1\",\"kty\":\"RSA\",\"" + member + "\":" + Value + "}}");
            data.Add("{\"key\":{\"kid\":\"https://v.example.test/keys/a/1\",\"kty\":\"RSA\",\"oth\":[{\"r\":" + Value + "}]}}");
            // What other commands of AWS print: generate-data-key, generate-data-key-pair, get-parameters-for-import, derive-shared-secret.
            foreach (var member in new[] { "Plaintext", "CiphertextBlob", "PrivateKeyPlaintext", "PrivateKeyCiphertextBlob", "ImportToken", "SharedSecret", "EncryptedKeyMaterial", "KeyMaterial" })
                data.Add("{\"Keys\":[{\"KeyId\":\"a\"}]} {\"KeyId\":\"a\",\"" + member + "\":" + Value + "}");
            data.Add("[{\"name\":\"projects/p/locations/l/keyRings/r/cryptoKeys/k\",\"purpose\":\"MAC\",\"primary\":{\"wrappedKey\":" + Value + "}}]");
            data.Add("{\"Keys\":[{\"KeyId\":\"a\",\"note\":\"-----BEGIN " + "EC PRIVATE KEY-----\"}]}");
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(WithAKey))]
    public async Task A_file_with_a_private_or_secret_key_is_refused_whole(string text)
    {
        // Good rows in front do not get through either, and nor does UTF-16, as PowerShell writes it.
        foreach (var bytes in new[] { Encoding.UTF8.GetBytes(Text("google.json") + text), [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)] })
        {
            var refused = await Assert.ThrowsAsync<AdapterDocumentException>(() => Adapter.ReadAll(new MemoryStream(bytes)));
            Assert.Equal((ErrorCodes.ProhibitedContent, KeyListAdapter.KeyMaterialMessage), (refused.Code, refused.Message));
        }
    }

    [Fact]
    public async Task An_empty_private_member_and_a_tag_named_like_one_are_no_key()
    {
        // az keyvault key show prints every member, and those of the private key as null.
        Assert.Single(await Read("""{"key":{"kid":"https://v.example.test/keys/a/1","kty":"EC","crv":"P-384","d":null},"tags":{"d":"department","password":"none here"}}"""));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("""{"Keys":[""")]
    [InlineData("""{"value":[{"name":"something else"}]}""")]
    [InlineData("""{"key":{"kid":"not an address","kty":"RSA"}}""")]
    public async Task A_file_that_is_no_key_list_is_refused(string text) => Assert.Equal(ErrorCodes.MalformedDocument, await Adapters.DocumentError(() => Adapter.ReadText(text)));

    [Fact]
    public async Task A_wrong_time_and_a_rotation_of_an_unlisted_key_stop_only_their_own_row()
    {
        var rows = await Adapter.ReadText("""{"Keys":[{"KeyId":"a"},{"KeyId":"b"}]} {"KeyMetadata":{"KeyId":"a","CreationDate":"yesterday"}} {"KeyId":"c","KeyRotationEnabled":true}""");
        Assert.Equal(1, rows.Count(r => r.Record is not null));
        Assert.Equal(2, rows.Count(r => r.Record is null));
    }

    [Theory]
    [InlineData("1741083330.123")]
    [InlineData("1.741083330123E9")]
    [InlineData("\"2025-03-04T10:15:30.123000+00:00\"")]
    public async Task Each_way_the_aws_command_line_writes_a_time_is_read(string time) =>
        Assert.Equal("2025-03-04T10:15:30Z", A(Assert.Single(await Read("{\"KeyMetadata\":{\"KeyId\":\"a\",\"CreationDate\":" + time + "}}")), "createdAt"));

    [Fact]
    public async Task A_later_list_is_newer_and_the_same_list_is_the_same()
    {
        var first = Named(await Read(Text("google.json")), "release");
        var again = Named(await Read(Text("google.json")), "release");
        var changed = Named(await Read(Text("google.json").Replace("RSA_SIGN_PSS_4096_SHA512", "PQ_SIGN_ML_DSA_65", StringComparison.Ordinal)), "release");
        Assert.Equal((first.NativeKey, first.ContentDigest), (again.NativeKey, again.ContentDigest));
        Assert.Equal(first.NativeKey, changed.NativeKey);
        Assert.NotEqual(first.ContentDigest, changed.ContentDigest);
        Assert.True(changed.RevisionOrder > first.RevisionOrder);
    }
}
