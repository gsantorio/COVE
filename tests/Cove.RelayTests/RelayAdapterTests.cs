using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Relay;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.RelayTests;

[Collection(RelayCollection.Name)]
[Trait("Category", "Integration")]
public sealed class RelayAdapterTests(RelayDatabaseFixture fixture)
{
    private const string Lineage = "5b0c7e52-1f0e-4d1c-9a57-c0fe00000001";
    private const string Baseline = "seed-01-payroll-baseline.sql";
    private const string Later = "seed-02-later-changes.sql";
    private const string Malformed = "seed-03-malformed.sql";

    [Fact]
    public async Task First_window_carries_the_payroll_baseline()
    {
        var db = await fixture.CreateAsync();
        var window = await db.WindowAsync(null);

        Assert.All(window.Rows, row => Assert.Null(row.Rejection));
        Assert.Equal(10, window.Committed);
        Assert.Equal(10, window.Records<CaptureHealthRecord>().Count());
        Assert.Equal(7, window.Records<EndpointReportRecord>().Count());
        Assert.Single(window.Records<CertificateRecord>());
        Assert.Equal(7, window.Records<CertificateUseRecord>().Count());

        var flows = window.Records<FlowRecord>().ToDictionary(f => f.Computer);
        Assert.Equal(Enumerable.Range(11, 10).Select(n => $"ws-0{n}"), flows.Keys.Order());
        Assert.All(flows.Values, flow =>
        {
            Assert.Equal(Lineage, flow.Lineage);
            Assert.Equal($"{Lineage}/{flow.RunId}/1", flow.NativeKey);
            Assert.Equal("payroll.example.test", flow.Sni);
            Assert.Equal("198.51.100.20", flow.DestinationAddress);
            Assert.Equal(443, flow.DestinationPort);
            Assert.Equal((EvidenceState.Observed, ObservationMethod.Packet), (flow.EvidenceState, flow.Method));
            Assert.Equal(("source", flow.SourceRevision), (flow.RevisionMethod, flow.RevisionOrder.ToString()));
        });
        Assert.Equal(6, flows.Values.Count(f => f.SelectedGroup == "X25519MLKEM768"));
        Assert.Equal(3, flows.Values.Count(f => f.SelectedGroup == "X25519"));
        Assert.Equal(["X25519MLKEM768", "X25519", "secp256r1"], flows["ws-011"].OfferedGroups);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 5, 12, TimeSpan.Zero).AddTicks(1042110), flows["ws-011"].FirstSeen);
        Assert.Equal(7, flows.Values.Count(f => f.HandshakeCompletion == HandshakeCompletion.EndpointConfirmed));
        Assert.Equal(HandshakeCompletion.Unconfirmed, flows["ws-016"].HandshakeCompletion);
        Assert.Contains(CaptureQualityFlag.PartialNegotiation, flows["ws-020"].CaptureQuality);

        var report = window.Records<EndpointReportRecord>().Single(r => r.Computer == "ws-011");
        Assert.Equal((flows["ws-011"].RunId, "1"), (report.RunId, report.CorrelatedFlowId));
        Assert.Equal(3, window.Records<CaptureHealthRecord>().Single(h => h.Computer == "ws-020").Counters["capture_lost"]);
    }

    [Fact]
    public async Task Later_windows_carry_only_new_and_updated_rows_and_their_parents()
    {
        var db = await fixture.CreateAsync();
        var first = await db.WindowAsync(null);

        // Nothing changed: an empty, complete window that does not move.
        var idle = await db.WindowAsync(first.Next);
        Assert.Empty(idle.Rows);
        Assert.Equal((10L, 1), (idle.Committed, idle.Pages));

        await db.RunFileAsync(Later);
        var second = await db.WindowAsync(first.Next);
        Assert.Equal(11, second.Committed);
        Assert.All(second.Rows, row => Assert.Null(row.Rejection));
        Assert.Equal(["ws-011", "ws-012", "ws-016"], second.Records<CaptureHealthRecord>().Select(h => h.Computer).Order());
        // ws-011's session is unchanged. It is present because new flows refer to it, at its own revision.
        Assert.Equal("1", second.Records<CaptureHealthRecord>().Single(h => h.Computer == "ws-011").SourceRevision);

        var flows = second.Records<FlowRecord>().ToList();
        Assert.Equal(["TLS 1.2", "SSH 2.0", "TLS 1.3"], flows.OrderBy(f => f.Computer).ThenBy(f => f.FlowId).Select(f => f.Protocol));

        // A late change to an existing flow keeps its key and has a higher revision and new content.
        var before = first.Records<FlowRecord>().Single(f => f.Computer == "ws-016");
        var after = flows.Single(f => f.Computer == "ws-016");
        Assert.Equal(before.NativeKey, after.NativeKey);
        Assert.True(after.RevisionOrder > before.RevisionOrder);
        Assert.NotEqual(before.ContentDigest, after.ContentDigest);
        Assert.Equal((HandshakeCompletion.Unconfirmed, HandshakeCompletion.EndpointConfirmed), (before.HandshakeCompletion, after.HandshakeCompletion));

        var unmatched = second.Records<EndpointReportRecord>().Single(r => r.Computer == "ws-011");
        Assert.Null(unmatched.CorrelatedFlowId);
        Assert.False(unmatched.Success);

        var uses = second.Records<CertificateUseRecord>().Where(u => u.FlowId == "2").ToList();
        Assert.Equal([("clientLeaf", 0), ("intermediate", 1), ("root", 2), ("serverLeaf", 0)], uses.Select(u => (u.Role, u.ChainPosition!.Value)).Order());
        Assert.All(uses, u => Assert.Contains(second.Records<CertificateRecord>(), c => c.Sha256 == u.Sha256));
        Assert.Equal("reports.example.test", uses.Single(u => u.Role == "serverLeaf").Hostname);
        Assert.Null(uses.Single(u => u.Role == "clientLeaf").Hostname);
    }

    [Fact]
    public async Task A_changed_flow_brings_its_unchanged_session_links_and_certificates()
    {
        var db = await fixture.CreateAsync([Baseline, Later]);
        var first = await db.WindowAsync(null);
        await db.ExecuteAsync("""
            UPDATE cipherazzi.metadata SET revision=12;
            UPDATE cipherazzi.connections SET last_us+=1, change_revision=12 WHERE flow_id=2;
            """);
        var window = await db.WindowAsync(first.Next);
        Assert.Single(window.Records<FlowRecord>());
        Assert.Equal("1", Assert.Single(window.Records<CaptureHealthRecord>()).SourceRevision);
        Assert.Equal(4, window.Records<CertificateRecord>().Count());
        Assert.All(window.Records<CertificateRecord>(), c => Assert.Equal("11", c.SourceRevision));
        // A use also states the flow's server name and port, so it takes the later revision.
        Assert.Equal(["12", "12", "12", "12"], window.Records<CertificateUseRecord>().Select(u => u.SourceRevision));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task Tiny_pages_split_ties_without_losing_or_repeating_rows(int pageSize)
    {
        var db = await fixture.CreateAsync([Baseline, Later]);
        // Every row shares one revision, so only the table key separates them.
        await db.ExecuteAsync(string.Join(';', RelayTable.All.Where(t => t.Name != "endpoint_certificates")
            .Select(t => $"UPDATE cipherazzi.{t.Name} SET change_revision=11")));
        var whole = await db.WindowAsync(null);
        var paged = await db.WindowAsync(null, pageSize);
        Assert.Equal(whole.Rows.Select(r => r.Dump()), paged.Rows.Select(r => r.Dump()));
        Assert.Equal(paged.Rows.Count, paged.Rows.Select(r => r.Identity()).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, paged.Rows.Count).Select(i => (long)i), paged.Rows.Select(r => r.Offset));

        var stored = await db.ScalarAsync<int>("SELECT " + string.Join('+', RelayTable.All.Select(t => $"(SELECT COUNT(*) FROM cipherazzi.{t.Name})")));
        // Every stored row is accounted for exactly once.
        Assert.Equal(stored, paged.Rows.Count);
    }

    [Fact]
    public async Task Replaying_a_checkpoint_returns_the_same_rows_and_digests()
    {
        var db = await fixture.CreateAsync([Baseline, Later]);
        Checkpoint? checkpoint = null;
        SourcePage page;
        do
        {
            page = await db.PageAsync(checkpoint, 5);
            var replay = await db.PageAsync(checkpoint, 5);
            Assert.Equal(page.Rows.Select(r => r.Dump()), replay.Rows.Select(r => r.Dump()));
            Assert.Equal((page.Next, page.More, page.WindowComplete), (replay.Next, replay.More, replay.WindowComplete));
            checkpoint = page.Next;
        }
        while (page.More);
    }

    [Fact]
    public async Task Interrupted_window_resumes_without_loss_and_commits_only_when_complete()
    {
        var db = await fixture.CreateAsync();
        var whole = await db.WindowAsync(null);
        var durable = new List<AdapterRow>();
        Checkpoint? checkpoint = null;
        for (var i = 0; i < 3; i++)
        {
            var page = await db.PageAsync(checkpoint, 4);
            Assert.False(page.WindowComplete);
            using var json = JsonDocument.Parse(page.Next.Json);
            Assert.Equal(0, json.RootElement.GetProperty("committed").GetInt64());
            Assert.Equal(10, json.RootElement.GetProperty("window").GetProperty("to").GetInt64());
            durable.AddRange(page.Rows);
            checkpoint = page.Next;
        }

        // The process stops after reading a page but before storing it. Meanwhile the Relay moves on.
        _ = await db.PageAsync(checkpoint, 4);
        await db.RunFileAsync(Later);

        // Two restarts from the same stored checkpoint give the same rest of the window.
        var once = await db.WindowAsync(checkpoint, 4);
        var twice = await db.WindowAsync(checkpoint, 4);
        Assert.Equal(once.Rows.Select(r => r.Dump()), twice.Rows.Select(r => r.Dump()));
        // The end of the window was fixed when it opened, so newer revisions wait for the next one.
        Assert.Equal(10, once.Committed);
        durable.AddRange(once.Rows);
        Assert.Equal(durable.Count, durable.Select(r => r.Identity()).Distinct().Count());

        // Rows that were updated in between left this window for the next. Together nothing is lost.
        var rest = await db.WindowAsync(once.Next, 4);
        Assert.Equal(11, rest.Committed);
        var keys = durable.Concat(rest.Rows).Select(r => r.Record!.NativeKey).ToHashSet();
        Assert.All(whole.Rows, r => Assert.Contains(r.Record!.NativeKey, keys));
        var changed = Assert.Single(rest.Records<FlowRecord>(), f => f.Computer == "ws-016");
        Assert.Equal(11, changed.RevisionOrder);
        var fresh = await db.WindowAsync(null);
        var delivered = durable.Concat(rest.Rows).Select(r => r.Identity()).ToHashSet();
        Assert.All(fresh.Rows, r => Assert.Contains(r.Identity(), delivered));
    }

    [Fact]
    public async Task Full_reconciliation_rereads_from_zero_and_keeps_the_watermark_until_done()
    {
        var db = await fixture.CreateAsync();
        var first = await db.WindowAsync(null);
        var page = await db.PageAsync(first.Next, 4, full: true);
        Assert.False(page.WindowComplete);
        Assert.Equal(10, JsonDocument.Parse(page.Next.Json).RootElement.GetProperty("committed").GetInt64());
        var rest = await db.WindowAsync(page.Next, 4, full: true);
        Assert.Equal(first.Rows.Select(r => r.Dump()), page.Rows.Concat(rest.Rows).Select(r => r.Dump()));
        Assert.Empty((await db.WindowAsync(rest.Next)).Rows);
    }

    [Fact]
    public async Task Without_snapshot_isolation_windows_overlap_and_replay()
    {
        var db = await fixture.CreateAsync();
        await db.ExecuteAsync("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF");
        var test = await db.Adapter.TestConnectionAsync(db.Source());
        Assert.True(test.Ok, test.SafeMessage);
        Assert.Equal("overlap", test.Facts!["consistency"]);

        var first = await db.WindowAsync(null, 4);
        Assert.Equal("overlap", JsonDocument.Parse(first.Next.Json).RootElement.GetProperty("consistency").GetString());
        await db.RunFileAsync(Later);
        var second = await db.WindowAsync(first.Next, 4, extra: new { overlapRevisions = 2 });
        // Revisions 9 and 10 are read again and are exact repeats. Revision 11 is new.
        var known = first.Rows.Select(r => r.Identity()).ToHashSet();
        var repeats = second.Records<FlowRecord>().Where(f => f.RevisionOrder <= 10).ToList();
        Assert.Equal(["ws-019", "ws-020"], repeats.Select(f => f.Computer).Order());
        Assert.All(repeats, f => Assert.Contains((f.NativeKey, f.SourceRevision, f.ContentDigest), known));
        Assert.Equal(3, second.Records<FlowRecord>().Count(f => f.RevisionOrder == 11));
    }

    [Theory]
    [InlineData("ON", "snapshot")]
    [InlineData("OFF", "overlap")]
    public async Task Transfers_during_reading_lose_no_final_state(string snapshots, string consistency)
    {
        const int transfers = 150;
        var db = await fixture.CreateAsync();
        await db.ExecuteAsync($"ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION {snapshots}");
        // Like the Relay: one transaction takes the next revision under the metadata row lock and stamps its rows.
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < transfers; i++)
                await db.ExecuteAsync($"""
                    SET XACT_ABORT ON; BEGIN TRANSACTION;
                    UPDATE cipherazzi.metadata SET revision+=1 WHERE id=1;
                    DECLARE @r bigint=(SELECT revision FROM cipherazzi.metadata WHERE id=1);
                    UPDATE cipherazzi.capture_sessions SET packets+=1, change_revision=@r WHERE computer_name=N'ws-0{11 + i % 10}';
                    UPDATE cipherazzi.connections SET last_us+=1, change_revision=@r WHERE id%7={i % 7};
                    COMMIT;
                    """);
        });
        var newest = new Dictionary<string, AdapterRow>();
        Checkpoint? checkpoint = null;
        var windows = 0;
        for (var writing = true; writing; windows++)
        {
            writing = !writer.IsCompleted;
            var window = await db.WindowAsync(checkpoint, 3);
            foreach (var row in window.Rows)
                if (!newest.TryGetValue(row.Record!.NativeKey, out var known) || known.Record!.RevisionOrder <= row.Record.RevisionOrder)
                    newest[row.Record.NativeKey] = row;
            checkpoint = window.Next;
        }
        await writer;
        Assert.True(windows > 2, "The reads did not overlap the transfers.");
        Assert.Equal(consistency, JsonDocument.Parse(checkpoint!.Json).RootElement.GetProperty("consistency").GetString());
        var final = await db.WindowAsync(null);
        Assert.Equal(10 + transfers, final.Committed);
        Assert.Equal(final.Rows.Select(r => r.Identity()).Order(), newest.Values.Select(r => r.Identity()).Order());
    }

    [Theory]
    [InlineData("UPDATE cipherazzi.metadata SET database_id='5b0c7e52-1f0e-4d1c-9a57-c0fe00000002'", ErrorCodes.SourceIdentityChanged)]
    [InlineData("UPDATE cipherazzi.metadata SET revision=9", ErrorCodes.SourceIdentityChanged)]
    [InlineData("UPDATE cipherazzi.metadata SET schema_version=7", ErrorCodes.UnsupportedSchema)]
    [InlineData("DELETE cipherazzi.metadata", ErrorCodes.UnsupportedSchema)]
    public async Task Identity_change_rollback_and_unknown_schema_stop_reading(string change, string code)
    {
        var db = await fixture.CreateAsync();
        var open = await db.PageAsync(null, 4);
        var done = await db.WindowAsync(null);
        await db.ExecuteAsync(change);
        // Between windows, inside an open window whose watermark is still zero, and during reconciliation alike.
        foreach (var (checkpoint, full) in new[] { (done.Next, false), (open.Next, false), (done.Next, true) })
        {
            var stopped = await Assert.ThrowsAsync<AdapterDocumentException>(() => db.PageAsync(checkpoint, 4, full));
            Assert.Equal(code, stopped.Code);
            Assert.DoesNotContain("5b0c7e52", stopped.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Registered_database_id_is_enforced_from_the_first_read()
    {
        var db = await fixture.CreateAsync();
        Assert.NotEmpty((await db.PageAsync(null, extra: new { databaseId = Lineage })).Rows);
        var stopped = await Assert.ThrowsAsync<AdapterDocumentException>(() => db.PageAsync(null, extra: new { databaseId = Guid.NewGuid().ToString() }));
        Assert.Equal(ErrorCodes.SourceIdentityChanged, stopped.Code);
    }

    [Fact]
    public async Task Select_only_login_can_read_everything_and_changes_nothing()
    {
        var db = await fixture.CreateAsync([Baseline, Later]);
        const string checksum = "SELECT CONCAT((SELECT COUNT(*) FROM sys.objects),'|',(SELECT COUNT(*) FROM sys.indexes),'|',(SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM cipherazzi.metadata),'|',(SELECT CHECKSUM_AGG(CHECKSUM(change_revision,id)) FROM cipherazzi.connections),'|',(SELECT COUNT(*) FROM cipherazzi.replication_sources))";
        var before = await db.ScalarAsync<string>(checksum);
        var test = await db.Adapter.TestConnectionAsync(db.Source());
        Assert.True(test.Ok, test.SafeMessage);
        Assert.Equal((Lineage, "6", "11"), (test.Facts!["databaseId"], test.Facts["schemaVersion"], test.Facts["revision"]));
        Assert.Equal(("snapshot", "false"), (test.Facts["consistency"], test.Facts["accountCanWrite"]));
        Assert.DoesNotContain(test.Facts.Values, v => v.Contains(fixture.ReaderPassword, StringComparison.Ordinal));
        Assert.NotEmpty((await db.WindowAsync(null, 5)).Rows);
        Assert.Equal(before, await db.ScalarAsync<string>(checksum));
    }

    [Fact]
    public async Task Documented_column_grants_are_sufficient_and_exclude_certificate_bytes()
    {
        var db = await fixture.CreateAsync([Baseline, Later], grant: DocumentedGrants());
        var test = await db.Adapter.TestConnectionAsync(db.Source());
        Assert.True(test.Ok, test.SafeMessage);
        Assert.NotEmpty((await db.WindowAsync(null)).Rows);
        Assert.Equal(0, await db.ScalarAsync<int>($"""
            EXECUTE AS USER='{RelayDatabaseFixture.ReaderLogin}';
            SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID('cipherazzi.certificates') AND name='der'
                AND HAS_PERMS_BY_NAME('cipherazzi.certificates','OBJECT','SELECT',name,'COLUMN')=1
            """));
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("capture_sessions")]
    [InlineData("connections")]
    [InlineData("endpoint_events")]
    [InlineData("certificates")]
    [InlineData("connection_certificates")]
    [InlineData("endpoint_certificates")]
    public async Task An_unreadable_table_fails_with_a_clear_code(string table)
    {
        var db = await fixture.CreateAsync();
        await db.ExecuteAsync($"DENY SELECT ON cipherazzi.{table} TO {RelayDatabaseFixture.ReaderLogin}");
        var test = await db.Adapter.TestConnectionAsync(db.Source());
        Assert.Equal((false, RelayErrorCodes.PermissionDenied), (test.Ok, test.Code));
        var stopped = await Assert.ThrowsAsync<AdapterDocumentException>(() => db.WindowAsync(null));
        Assert.Equal(RelayErrorCodes.PermissionDenied, stopped.Code);
        Assert.DoesNotContain(RelayDatabaseFixture.ReaderLogin, stopped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_objects_bad_login_and_missing_credential_have_their_own_codes()
    {
        var db = await fixture.CreateAsync();
        var wrong = await db.Adapter.TestConnectionAsync(db.Source(password: "not-the-password"));
        Assert.Equal((false, RelayErrorCodes.LoginFailed), (wrong.Ok, wrong.Code));
        Assert.DoesNotContain("not-the-password", wrong.SafeMessage, StringComparison.Ordinal);
        var none = await db.Adapter.TestConnectionAsync(db.Source(new { passwordSecret = "unknown" }));
        Assert.Equal((false, RelayErrorCodes.CredentialUnavailable), (none.Ok, none.Code));
        await db.ExecuteAsync("DROP TABLE cipherazzi.endpoint_certificates");
        var missing = await db.Adapter.TestConnectionAsync(db.Source());
        Assert.Equal((false, ErrorCodes.UnsupportedSchema), (missing.Ok, missing.Code));
    }

    [Fact]
    public async Task Malformed_rows_are_refused_one_by_one_and_planted_values_never_leave()
    {
        var db = await fixture.CreateAsync([Baseline, Malformed]);
        var first = await db.WindowAsync(null, 6);
        Assert.Equal(12, first.Committed);
        var rejected = first.Rows.Where(r => r.Rejection is not null).ToList();
        (string, string?)[] expected =
        [
            (ErrorCodes.MissingField, "computer"), (ErrorCodes.InvalidValue, "packets"),
            (ErrorCodes.InvalidValue, "sha256"),
            (ErrorCodes.InvalidValue, "source_port"), (ErrorCodes.InvalidValue, "certificate_sha256"),
            (ErrorCodes.MalformedRow, "crypto_json"), (ErrorCodes.InvalidValue, "transport"), (ErrorCodes.MissingField, "computer"),
            (ErrorCodes.InvalidValue, "success"), (ErrorCodes.InvalidValue, "role"), (ErrorCodes.MissingField, "role"),
        ];
        Assert.Equal(expected.Order(), rejected.Select(r => (r.Rejection!.Code, r.Rejection.Field?.Split('.')[^1])).Order());

        var everything = string.Join('\n', first.Rows.Select(r => r.Dump())) + first.Next.Json;
        Assert.DoesNotContain("PLANTED", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BAD-VALUE", everything, StringComparison.OrdinalIgnoreCase);

        var flows = first.Records<FlowRecord>().Where(f => f.Computer == "ws-090").ToDictionary(f => f.FlowId);
        Assert.Equal(["1", "6"], flows.Keys.Order());
        Assert.Equal(["X25519"], flows["1"].OfferedGroups);
        Assert.Contains(CaptureQualityFlag.MetadataUnavailable, flows["6"].CaptureQuality);
        Assert.Equal("TCP", flows["6"].Transport);

        // The planted values are really there. Without this the test could pass on an empty table.
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT COUNT(*) FROM cipherazzi.connections WHERE detail LIKE N'PLANTED%' AND crypto_json LIKE '%PLANTED%'"));
    }

    [Fact]
    public async Task Unicode_metadata_survives_the_utf8_column()
    {
        var db = await fixture.CreateAsync();
        await db.ExecuteAsync("""
            UPDATE cipherazzi.connections SET source_process=N'пример.exe', crypto_json=N'{"offered_groups":"группа-Ω, X25519"}'
            WHERE run_id=(SELECT id FROM cipherazzi.capture_sessions WHERE computer_name=N'ws-011')
            """);
        var flow = (await db.WindowAsync(null)).Records<FlowRecord>().Single(f => f.Computer == "ws-011");
        Assert.Equal("пример.exe", flow.SourceProcess!.Name);
        Assert.Equal(["группа-Ω", "X25519"], flow.OfferedGroups);
    }

    /// <summary>The statements an administrator would copy from the connector documentation.</summary>
    private static string DocumentedGrants()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "Cove.sln"))) directory = directory.Parent;
        var text = File.ReadAllText(Path.Combine(directory.FullName, "docs", "connectors", "cipherazzi-relay.md"));
        var grants = text.Split("```sql").Skip(1).Select(b => b.Split("```")[0]).Single(b => b.Contains("certificates (", StringComparison.Ordinal));
        return string.Join('\n', grants.Split('\n').Where(l => !l.StartsWith("CREATE", StringComparison.Ordinal)));
    }
}
