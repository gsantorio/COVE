using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Api.Offline;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Data.Storage;
using Cove.Data.Telemetry;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Cove.Offline;
using Cove.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.IntegrationTests;

/// <summary>What imports, workers and decisions write when things go wrong or go on for long. Each test that can has a site of its own.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class WriteSideTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private Guid _site;

    private async Task<T> InAsync<T>(Guid site, Func<IServiceProvider, CoveDbContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "user");
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
    }

    private Task<T> InAsync<T>(Func<IServiceProvider, CoveDbContext, Task<T>> work) => InAsync(_site, work);

    private async Task<Guid> SiteAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = new Site { Code = "ws-" + Guid.NewGuid().ToString("N")[..8], Name = "Write side test site", CreatedAt = Now };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return _site = site.Id;
    }

    private static SourceInstance Source(string kind, string states, bool authoritative = false) =>
        new() { Code = "feed", Name = "feed", AdapterKind = kind, Authoritative = authoritative, PermittedEvidenceStates = states, CreatedAt = Now };

    /// <summary>One import from the file to the end, without a job.</summary>
    private Task<ImportRun> ImportAsync(Guid source, string kind, string file, bool complete = false, string format = "json", object? options = null) => InAsync(async (sp, db) =>
    {
        var staged = await sp.GetRequiredService<IEvidenceStore>().StageAsync(_site, new MemoryStream(Encoding.UTF8.GetBytes(file)), 64_000_000, default);
        var adapter = sp.GetRequiredService<IAdapterRegistry>().Find(kind)!.Describe();
        var manifest = new FileManifest { SourceCode = "feed", Format = format, CompleteSnapshot = complete, Options = options is null ? null : JsonSerializer.SerializeToElement(options) };
        var run = new ImportRun { SourceInstanceId = source, Mode = "commit", Status = ImportStatus.Queued, AdapterKind = kind, AdapterVersion = adapter.AdapterVersion, CompleteSnapshot = complete, RequestedBy = "test", ManifestJson = JsonSerializer.Serialize(manifest, Canonical.Json), ContentDigest = staged.Sha256, ContentLength = staged.Length, StagedObjectRef = staged.Reference, CreatedAt = Now };
        db.Add(run);
        await db.SaveChangesAsync();
        await sp.GetRequiredService<ImportProcessor>().ProcessAsync(run.Id, default);
        var done = await db.ImportRuns.AsNoTracking().FirstAsync(r => r.Id == run.Id);
        Assert.True(done.Status == ImportStatus.Succeeded, $"{done.Status} {done.FailureCode} {done.FailureMessage}");
        return done;
    });

    // ---------- 2: certificate sightings ----------

    /// <summary>A scan that found this certificate on keeps.example.test:443.</summary>
    private Task ScanCertificateAsync(Guid source, DateTimeOffset at, string certificate)
    {
        var t = at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        return ImportAsync(source, "cove.tls-scan", $$"""{"schema":"cove.tls-scan/1","scanId":"{{t}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.79.0.0/24","startedAt":"{{t}}","hosts":[{"address":"10.79.0.9","hostname":"keeps.example.test","endpoints":[{"port":443,"observedAt":"{{t}}","protocol":"TLSv1.3","groupsAccepted":["X25519"],"groupsRefused":[],"certificate":{"sha256":"{{certificate}}","subject":"keeps.example.test","issuer":"Example Test CA","notBefore":"2026-01-01T00:00:00Z","notAfter":"2027-06-01T00:00:00Z","serial":"0a","keyAlgorithm":"rsaEncryption","keyBits":2048,"signatureAlgorithm":"sha256WithRSAEncryption","names":[]} }]}]}""");
    }

    [Fact]
    public async Task A_server_that_keeps_its_certificate_has_one_row_for_the_first_and_one_for_the_latest_sighting()
    {
        await SiteAsync();
        var source = Source("cove.tls-scan", "observed,tested");
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        var (sha, other) = (new string('a', 64), new string('b', 64));
        Task ScanAsync(DateTimeOffset at, string certificate) => ScanCertificateAsync(source.Id, at, certificate);
        Task<List<DateTimeOffset?>> RowsAsync(string certificate) => InAsync((_, db) => db.CertificateUses.AsNoTracking().Where(u => u.Sha256 == certificate).OrderBy(u => u.ObservedAt).Select(u => u.ObservedAt).ToListAsync());

        for (var day = 0; day < 4; day++) await ScanAsync(Day.AddDays(day), sha);
        Assert.Equal([Day, Day.AddDays(3)], await RowsAsync(sha));
        // What an earlier version left behind goes with the next scan, and a scan that arrives late changes neither end.
        await InAsync(async (_, db) =>
        {
            foreach (var r in await db.SourceRecordRevisions.AsNoTracking().Where(r => r.RecordKind == RecordKinds.CertificateUse && !db.CertificateUses.Any(u => u.SourceRevisionId == r.Id)).ToListAsync())
                db.Add(new CertificateUse { Sha256 = sha, Role = "serverLeaf", ChainPosition = 0, Hostname = "keeps.example.test", Port = 443, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Scanner, ObservedAt = r.ObservedAt, SourceRevisionId = r.Id, SourceInstanceId = source.Id });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(4, (await RowsAsync(sha)).Count);
        await ScanAsync(Day.AddDays(1.5), sha);
        await ScanAsync(Day.AddDays(4), sha);
        Assert.Equal([Day, Day.AddDays(4)], await RowsAsync(sha));
        // Another certificate at the same place is a sighting of its own.
        await ScanAsync(Day.AddDays(5), other);
        Assert.Equal([Day, Day.AddDays(4)], await RowsAsync(sha));
        Assert.Equal([Day.AddDays(5)], await RowsAsync(other));

        // A policy check of a day in between still finds the certificate: the source records hold every sighting.
        var seen = await InAsync((_, db) => PolicyEvidence.LoadAsync(db, [], [], Day.AddDays(2), Day.AddDays(2), Day.AddDays(3), DateTimeOffset.UtcNow, scans: true, everywhere: true, default));
        Assert.Equal((sha, Day.AddDays(2)), (Assert.Single(seen.Unlinked).Certificate!.Sha256, seen.Unlinked[0].ObservedAt));
    }

    [Fact]
    public async Task A_past_window_shows_the_certificate_that_was_in_place_between_its_first_and_its_latest_sighting()
    {
        await SiteAsync();
        var source = Source("cove.tls-scan", "observed,tested");
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        var before = DateTimeOffset.UtcNow;
        // One certificate, another for a day, and the first one back again.
        var (kept, between) = (new string('a', 64), new string('b', 64));
        foreach (var (day, sha) in new[] { (0, kept), (1, between), (2, kept), (3, kept), (5, kept) }) await ScanCertificateAsync(source.Id, Day.AddDays(day), sha);
        Assert.Equal([(kept, Day), (between, Day.AddDays(1)), (kept, Day.AddDays(5))], await InAsync(async (_, db) => (await db.CertificateUses.AsNoTracking().OrderBy(u => u.ObservedAt).ToListAsync()).Select(u => (u.Sha256, u.ObservedAt!.Value)).ToList()));

        // The scan itself names the server, and a system with one service for it.
        var service = await InAsync((_, db) => db.Services.AsNoTracking().SingleAsync());
        async Task<List<(string, DateTimeOffset?, DateTimeOffset?)>> InCbomAsync(QueryWindow w) => [.. (await InAsync((_, db) => new CbomQueries(db).FindAsync(new CbomRights(true, false, false), CbomKind.System, service.Id, w, default)))!
            .Assets.Where(a => a.Certificate is not null).Select(a => (a.Certificate!.Sha256, a.FirstSeen, a.LastSeen)).OrderBy(a => a.Item2)];
        Assert.Equal([(kept, Day.AddDays(2), Day.AddDays(3))], await InCbomAsync(new(Day.AddDays(1.5), Day.AddDays(4), DateTimeOffset.UtcNow)));
        Assert.Equal([(kept, Day, Day.AddDays(5)), (between, Day.AddDays(1), Day.AddDays(1))], await InCbomAsync(new(Day, Day.AddDays(6), DateTimeOffset.UtcNow)));
        // Nothing is shown that was not known yet.
        Assert.Empty(await InCbomAsync(new(Day.AddDays(1.5), Day.AddDays(4), before)));

        async Task<(Guid, DateTimeOffset?)> PresentedAsync(DateTimeOffset to)
        {
            var shown = Assert.Single((await InAsync((sp, _) => sp.GetRequiredService<ReadQueries>().SystemEvidenceAsync(new QueryWindow(null, to, DateTimeOffset.UtcNow), default))).Single(y => y.Id == service.SystemId).Certificates);
            return (shown.CertificateId, shown.SeenAt);
        }
        var ids = await InAsync((_, db) => db.Certificates.ToDictionaryAsync(c => c.Sha256, c => c.Id));
        Assert.Equal((ids[between], Day.AddDays(1)), await PresentedAsync(Day.AddDays(1.5)));
        Assert.Equal((ids[kept], Day.AddDays(3)), await PresentedAsync(Day.AddDays(4)));
        Assert.Equal((ids[kept], Day.AddDays(5)), await PresentedAsync(Day.AddDays(6)));

        // The Servers page names the certificate that the System page names.
        await InAsync(async (_, db) =>
        {
            var endpoint = await db.Endpoints.SingleAsync(e => e.Hostname == "keeps.example.test");
            db.Add(new ServiceSegment { NativeKey = "clients", ServiceId = service.Id, ServiceNativeKey = service.NativeKey, Name = "Clients", InitiatorClientGroup = "clients", TargetAssetNativeKey = "keeps", TargetAssetId = endpoint.AssetId, TargetEndpointId = endpoint.Id, TargetHostname = endpoint.Hostname, TargetPort = 443, TargetTransport = "TCP", SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now });
            return await db.SaveChangesAsync() + await db.Certificates.Where(c => c.Sha256 == between).ExecuteUpdateAsync(u => u.SetProperty(c => c.SubjectKeyBits, 3072));
        });
        async Task<int?> KeyAsync(DateTimeOffset to) => Assert.Single((await InAsync((sp, _) => sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, to, DateTimeOffset.UtcNow), default))).Endpoints).Authentication?.KeyBits;
        Assert.Equal((3072, 2048, 2048), (await KeyAsync(Day.AddDays(1.5)), await KeyAsync(Day.AddDays(4)), await KeyAsync(Day.AddDays(6))));

        // Two rows stand for all sightings, so the list counts places and not rows.
        var listed = (await InAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, ids[kept], default))).Single();
        Assert.Equal((1, "Seen in use at 1 place.", Day.AddDays(5)), (listed.ObservedUses, listed.Binding, Assert.Single(listed.Uses).ObservedAt));
    }

    [Fact]
    public async Task A_policy_check_of_a_past_window_uses_the_test_from_then_and_not_the_one_that_replaced_it()
    {
        await SiteAsync();
        var source = Source("cove.tls-scan", "observed,tested");
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        async Task ScanAsync(DateTimeOffset at, string protocol)
        {
            var t = at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            await ImportAsync(source.Id, "cove.tls-scan", $$"""{"schema":"cove.tls-scan/1","scanId":"{{t}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.79.1.0/24","startedAt":"{{t}}","hosts":[{"address":"10.79.1.9","hostname":"tested.example.test","endpoints":[{"port":443,"observedAt":"{{t}}","protocol":"{{protocol}}","groupsAccepted":["X25519"],"groupsRefused":[]}]}]}""");
        }
        var asset = new Asset { NativeKey = "a", Name = "tested", SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
        var endpoint = new Cove.Domain.Entities.Endpoint { AssetId = asset.Id, Hostname = "tested.example.test", Port = 443, Transport = "TCP", FirstKnownAt = Now };
        await InAsync(async (_, db) => { db.AddRange(asset, endpoint); return await db.SaveChangesAsync(); });
        await ScanAsync(Day, "TLSv1.2");
        await ScanAsync(Day.AddDays(3), "TLSv1.3");
        await InAsync((_, db) => db.ScanResults.ExecuteUpdateAsync(u => u.SetProperty(s => s.EndpointId, endpoint.Id)));

        var step = new ServiceSegment { NativeKey = "s", ServiceId = Guid.NewGuid(), ServiceNativeKey = "v", Name = "Step", TargetAssetNativeKey = "a", TargetEndpointId = endpoint.Id, TargetPort = 443, TargetTransport = "TCP", SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
        async Task<List<(string, DateTimeOffset?)>> OfferedAsync(DateTimeOffset to) => [.. (await InAsync((_, db) => PolicyEvidence.LoadAsync(db, [step], [], Day, Day, to, DateTimeOffset.UtcNow, scans: true, everywhere: false, default)))
            .BySegment[step.Id].Where(s => s.Offered is not null).SelectMany(s => s.Offered!.Select(o => (o, s.ObservedAt))).Distinct()];
        Assert.Equal([("TLS 1.2", Day)], await OfferedAsync(Day.AddDays(1)));
        Assert.Equal([("TLS 1.3", Day.AddDays(3))], await OfferedAsync(Day.AddDays(4)));
    }

    // ---------- 6: an older complete export ----------

    private static string Cmdb(string exportedAt, params string[] servers) => JsonSerializer.Serialize(new
    {
        schema = "cove.cmdb-snapshot/1",
        instance = "cmdb.example.test",
        exportedAt,
        complete = true,
        tables = new { cmdb_ci = servers.Select((name, i) => new { sys_id = name.PadLeft(32, '0'), name, sys_class_name = "cmdb_ci_server", fqdn = name + ".example.test", sys_updated_on = "2026-11-21 09:00:00", sys_mod_count = "1" }) },
    });

    [Fact]
    public async Task An_older_complete_export_retires_nothing_and_the_import_says_so()
    {
        await SiteAsync();
        var source = Source("cmdb.snapshot", "installed", authoritative: true);
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        Task<List<string>> ServersAsync() => InAsync((_, db) => db.Assets.Where(a => a.RetiredAt == null).OrderBy(a => a.Name).Select(a => a.Name).ToListAsync());
        async Task<List<RowDiagnosticDto>> LinesAsync(ImportRun run) => [.. (await InAsync((sp, _) => sp.GetRequiredService<ReadQueries>().ImportErrorsAsync(run.Id, null, 50, default))).Items.Where(i => i.Code == "older_snapshot")];

        Assert.Empty(await LinesAsync(await ImportAsync(source.Id, "cmdb.snapshot", Cmdb("2026-12-08T05:30:00.1234567Z", "srv-a", "srv-b", "srv-new"), complete: true)));
        var old = await ImportAsync(source.Id, "cmdb.snapshot", Cmdb("2026-12-01T05:30:00Z", "srv-a", "srv-b"), complete: true);
        Assert.Equal(["srv-a", "srv-b", "srv-new"], await ServersAsync());
        var line = Assert.Single(await LinesAsync(old));
        Assert.Equal("Nothing was retired, because this file is older than the last complete one. It was exported on 2026-12-01 05:30:00 UTC, the last complete one on 2026-12-08 05:30:00 UTC. To retire what is gone, send a newer export.", line.Message);
        Assert.Contains("older_snapshot", await InAsync((_, db) => db.AuditEvents.Where(e => e.Action == "import.published" && e.ResourceId == old.Id.ToString()).Select(e => e.DetailsJson!).SingleAsync()), StringComparison.Ordinal);

        // The same file again is not older than itself, and a newer one retires what it leaves out.
        Assert.Empty(await LinesAsync(await ImportAsync(source.Id, "cmdb.snapshot", Cmdb("2026-12-08T05:30:00.1234567Z", "srv-a", "srv-b", "srv-new"), complete: true)));
        Assert.Empty(await LinesAsync(await ImportAsync(source.Id, "cmdb.snapshot", Cmdb("2026-12-09T05:30:00Z", "srv-a", "srv-new"), complete: true)));
        Assert.Equal(["srv-a", "srv-new"], await ServersAsync());
    }

    [Fact]
    public async Task A_complete_file_without_a_time_is_older_when_it_holds_earlier_versions_of_records()
    {
        await SiteAsync();
        var source = Source("cmdb.snapshot", "installed", authoritative: true);
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        Task<int> ServersAsync() => InAsync((_, db) => db.Assets.CountAsync(a => a.RetiredAt == null));
        Task<ImportRun> CsvAsync(params (string Name, int Version)[] rows) => ImportAsync(source.Id, "cmdb.snapshot", "sys_id,name,sys_class_name,sys_updated_on,sys_mod_count\n"
            + string.Concat(rows.Select(r => $"{r.Name.PadLeft(32, '0')},{r.Name},cmdb_ci_server,2026-11-{20 + r.Version} 09:00:00,{r.Version}\n")), complete: true, format: "csv", options: new { table = "cmdb_ci" });

        await CsvAsync(("srv-a", 1), ("srv-b", 1));
        await CsvAsync(("srv-a", 2), ("srv-b", 1), ("srv-new", 1));
        var old = await CsvAsync(("srv-a", 1), ("srv-b", 1));
        Assert.Equal(3, await ServersAsync());
        Assert.Contains("holds earlier versions", Assert.Single(await InAsync((_, db) => db.ImportRowOutcomes.Where(o => o.ImportRunId == old.Id && o.Code == "older_snapshot").Select(o => o.Message!).ToListAsync())), StringComparison.Ordinal);
        await CsvAsync(("srv-a", 2), ("srv-b", 1));
        Assert.Equal(2, await ServersAsync());
    }

    [Fact]
    public async Task A_time_in_the_far_future_that_was_put_right_does_not_make_every_later_file_older()
    {
        await SiteAsync();
        var source = Source("cmdb.snapshot", "installed", authoritative: true);
        await InAsync(async (_, db) => { db.Add(source); return await db.SaveChangesAsync(); });
        Task<ImportRun> CsvAsync(params (string Name, string Updated, int Version)[] rows) => ImportAsync(source.Id, "cmdb.snapshot", "sys_id,name,sys_class_name,sys_updated_on,sys_mod_count\n"
            + string.Concat(rows.Select(r => $"{r.Name.PadLeft(32, '0')},{r.Name},cmdb_ci_server,{r.Updated} 09:00:00,{r.Version}\n")), complete: true, format: "csv", options: new { table = "cmdb_ci" });

        await CsvAsync(("srv-a", "2062-11-21", 1), ("srv-b", "2026-11-21", 1), ("srv-c", "2026-11-21", 1));
        await CsvAsync(("srv-a", "2026-11-22", 2), ("srv-b", "2026-11-21", 1), ("srv-c", "2026-11-21", 1));
        var last = await CsvAsync(("srv-a", "2026-11-23", 3), ("srv-b", "2026-11-21", 1));
        Assert.False(await InAsync((_, db) => db.ImportRowOutcomes.AnyAsync(o => o.ImportRunId == last.Id && o.Code == "older_snapshot")));
        Assert.Equal(["srv-a", "srv-b"], await InAsync((_, db) => db.Assets.Where(a => a.RetiredAt == null).OrderBy(a => a.Name).Select(a => a.Name).ToListAsync()));
    }

    // ---------- 4: policy checks after an import ----------

    private const string Hybrid = """{"schema":"cove.policy-rules/1","rules":[{"key":"kx","title":"Hybrid","purpose":"keyEstablishment","acceptedAlgorithms":["X25519MLKEM768"],"requiredCompletion":"any"}]}""";

    /// <summary>Path steps with connections, and an active policy. Returns the connections per step.</summary>
    private Task<List<List<Guid>>> PathsAsync(params int[] connections) => InAsync(async (sp, db) =>
    {
        var source = Source("cmdb.snapshot", "observed");
        var run = new ImportRun { SourceInstanceId = source.Id, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = "test", AdapterVersion = "1", RequestedBy = "test", CreatedAt = Now };
        var service = new BusinessService { NativeKey = "v", Name = "Orders", SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
        db.AddRange(source, run, service);
        var made = new List<List<Guid>>();
        foreach (var count in connections)
        {
            var key = Guid.NewGuid().ToString("N");
            var segment = new ServiceSegment { NativeKey = key, ServiceId = service.Id, ServiceNativeKey = "v", Name = "Step " + made.Count, TargetAssetNativeKey = "x", TargetPort = 443, TargetTransport = "TCP", SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
            db.Add(segment);
            made.Add([.. Enumerable.Range(0, count).Select(i => Connection(db, source.Id, run.Id, $"{key}-{i}", "pc-01", segment).Id)]);
        }
        await db.SaveChangesAsync();
        var version = (await sp.GetRequiredService<WorkflowService>().SaveDraftAsync("p", "Policy", null, null, null, true, Hybrid, null, default)).Version;
        await db.PolicyVersions.Where(v => v.Id == version.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, "active"));
        return made;
    });

    private static Flow Connection(CoveDbContext db, Guid source, Guid run, string key, string computer, ServiceSegment? segment = null)
    {
        var raw = new SourceRecordRevision { SourceInstanceId = source, ImportRunId = run, RecordKind = "flow", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = Now, ObservedAt = Day.AddHours(9) };
        var flow = new Flow { SourceInstanceId = source, Lineage = "test", RunId = "run", FlowKey = key, NativeKey = key, Computer = computer, MatchStatus = segment is null ? MatchStatus.Unresolved : MatchStatus.Matched, ServiceId = segment?.ServiceId, SegmentId = segment?.Id, FirstIngestedAt = Now, MatchedAt = Now, ObservedAt = Day.AddHours(9) };
        var revision = new FlowRevision { FlowId = flow.Id, SourceRevisionId = raw.Id, IngestedAt = Now, ObservedAt = Day.AddHours(9), Classification = CryptoClass.Classical, SelectedGroup = "X25519", Protocol = "TLS", Sni = "orders.example.test", DestinationPort = 443, HandshakeCompletion = HandshakeCompletion.EndpointConfirmed, PeerVerification = "unknown", ObservedRole = ObservedRole.Client, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Packet };
        flow.CurrentRevisionId = revision.Id;
        db.AddRange(raw, flow, revision);
        return flow;
    }

    /// <summary>Counts what one context reads for policy samples.</summary>
    private sealed class SampleReads(DbContextId context) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        public List<int> Rows { get; } = [];
        public void OnNext(DiagnosticListener listener) { if (listener.Name == DbLoggerCategory.Name) listener.Subscribe(this); }
        public void OnNext(KeyValuePair<string, object?> e)
        {
            if (e.Value is DataReaderClosingEventData d && d.Context?.ContextId.Equals(context) == true && d.Command.CommandText.Contains("\"AmbiguousContent\"", StringComparison.Ordinal) && d.Command.CommandText.Contains("\"FlowRevisions\"", StringComparison.Ordinal)) Rows.Add(d.ReadCount);
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    [Fact]
    public async Task An_import_reads_the_connections_of_the_path_steps_it_touched_once_and_no_others()
    {
        await SiteAsync();
        var paths = await PathsAsync(2, 3, 40);
        await InAsync(async (sp, db) =>
        {
            var reads = new SampleReads(db.ContextId);
            using (DiagnosticListener.AllListeners.Subscribe(reads))
                await sp.GetRequiredService<PolicyEvaluator>().OnFlowsChangedAsync([paths[0][0], paths[1][0]], default);
            // The reader counts the read that finds the end as well.
            Assert.InRange(Assert.Single(reads.Rows), 5, 6);
            return true;
        });
        // Each touched step has its own answer over all its connections, and a finding; the other has neither.
        var assessed = await InAsync((_, db) => db.Assessments.AsNoTracking().OrderBy(a => a.SampleCount).Select(a => new { a.Result, a.SampleCount, a.FailingCount }).ToListAsync());
        Assert.Equal([("fail", 2, 2), ("fail", 3, 3)], assessed.Select(a => (a.Result, a.SampleCount, a.FailingCount)));
        Assert.Equal(2, await InAsync((_, db) => db.Findings.CountAsync()));
    }

    // ---------- 7: offline package ----------

    /// <summary>The real store, which fails at the second file while <see cref="Fails"/> is set.</summary>
    private sealed class FailingStore(IEvidenceStore inner) : IEvidenceStore
    {
        private int _staged;
        public bool Fails { get; set; } = true;
        public Task<StagedObject> StageAsync(Guid siteId, Stream content, long maxBytes, CancellationToken ct) => Fails && ++_staged == 2 ? throw new IOException("The store is unavailable.") : inner.StageAsync(siteId, content, maxBytes, ct);
        public Task<Stream> OpenStagedAsync(Guid siteId, string reference, CancellationToken ct) => inner.OpenStagedAsync(siteId, reference, ct);
        public Task PurgeStagedAsync(Guid siteId, string reference, CancellationToken ct) => inner.PurgeStagedAsync(siteId, reference, ct);
        public Task<bool> IsAvailableAsync(CancellationToken ct) => inner.IsAvailableAsync(ct);
    }

    [Fact]
    public async Task An_offline_package_that_fails_partway_can_be_sent_again_and_adds_nothing_twice()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Directory.CreateDirectory(fx.OfflineTrustPath);
        File.WriteAllText(Path.Combine(fx.OfflineTrustPath, "ws-partway.json"), TrustStore.Serialize([new TrustedKey
        {
            KeyId = "ws-partway", Algorithm = EcdsaP384Sha384.AlgorithmId, PublicKey = key.ExportSubjectPublicKeyInfo(), OriginSites = ["west"],
            Destinations = [new PackageDestination { Instance = CoveFixture.OfflineInstance, Site = "west" }], NotBefore = Now.AddDays(-1), NotAfter = Now.AddDays(30), Revoked = false,
        }]));
        var text = File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "facts", "west", "facts.json"));
        PackageInput Input(string name, string content) => new() { Name = name, AdapterKind = "cove.facts", RecordCount = 38, Open = () => new MemoryStream(Encoding.UTF8.GetBytes(content)) };
        using var package = new MemoryStream();
        await new PackageBuilder(new EcdsaP384Signer("ws-partway", key)).BuildAsync(new PackageRequest
        {
            Site = "west",
            Origin = new PackageOrigin { SourceCode = "west-facts", Label = "Enclave (synthetic)" },
            Destination = new PackageDestination { Instance = CoveFixture.OfflineInstance, Site = "west" },
            Files = [Input("a.json", text), Input("b.json", text + "\n"), Input("c.json", text + "\n\n")],
        }, package);

        var west = await WestAsync();
        FailingStore? store = null;
        Task<(OfflineAcceptedDto? Accepted, string? Code, string? Message, IReadOnlyList<OfflineCheckDto> Checks)> SendAsync() => InAsync(west.Id, async (sp, _) =>
        {
            store ??= new FailingStore(sp.GetRequiredService<IEvidenceStore>());
            var intake = ActivatorUtilities.CreateInstance<OfflineIntake>(sp, ActivatorUtilities.CreateInstance<ImportIntake>(sp, store));
            var access = new Access { Subject = "test", DisplayName = "Test", Kind = "user", Provider = "test", Groups = [], Sites = [west], ActiveSite = west, Roles = [] };
            return await intake.AcceptAsync(new MemoryStream(package.ToArray()), access, "ws-partway", default);
        });
        await Assert.ThrowsAsync<IOException>(SendAsync);
        store!.Fails = false;
        var again = await SendAsync();
        Assert.True(again.Accepted is not null, again.Code);
        Assert.Equal(3, again.Accepted!.Imports.Count);
        // The file that had arrived the first time is the same import now, and the package counts as received from here on.
        Assert.Equal(3, await InAsync(west.Id, (_, db) => db.ImportRuns.CountAsync(r => r.CorrelationId == "ws-partway")));
        Assert.Equal("package_replayed", (await SendAsync()).Code);
    }

    private async Task<Site> WestAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().FirstAsync(s => s.Code == "west");
    }

    // ---------- 13: one site's error ----------

    [Fact]
    public async Task A_site_that_fails_does_not_keep_the_next_one_from_its_scheduled_pull()
    {
        var bad = await SiteAsync();
        // An interval no date can hold: the claim of this source fails on every pass.
        var broken = Source("cipherazzi.relay-sqlserver", "observed");
        (broken.ScheduleMinutes, broken.NextRunAt) = (int.MinValue, Now.AddMinutes(-1));
        await InAsync(async (_, db) => { db.Add(broken); return await db.SaveChangesAsync(); });
        var good = await SiteAsync();
        var due = Source("cipherazzi.relay-sqlserver", "observed");
        (due.ScheduleMinutes, due.NextRunAt) = (60, Now.AddMinutes(-1));
        due.ConfigJson = """{"server":"relay.example.test","database":"relay","userName":"cove_reader","passwordSecret":"relay-reader"}""";
        await InAsync(async (_, db) => { db.Add(due); return await db.SaveChangesAsync(); });
        try
        {
            var sp = fx.Factory.Services;
            using var scheduler = new Scheduler(sp.GetRequiredService<IServiceScopeFactory>(), fx.Options, TimeProvider.System, sp.GetRequiredService<CoveMetrics>(), sp.GetRequiredService<SiteCodes>(), NullLogger<Scheduler>.Instance);
            // The pass still counts as failed, so that monitoring shows it.
            await Assert.ThrowsAnyAsync<Exception>(() => scheduler.TickAsync(default));
            Assert.Equal(1, await InAsync(good, (_, db) => db.ImportRuns.CountAsync(r => r.SourceInstanceId == due.Id && r.Trigger == "scheduled")));
        }
        finally
        {
            await InAsync(bad, (_, db) => db.SourceInstances.Where(s => s.Id == broken.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAt, (DateTimeOffset?)null)));
            await InAsync(good, (_, db) => db.SourceInstances.Where(s => s.Id == due.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAt, (DateTimeOffset?)null)));
        }
    }

    // ---------- 14: machine merges ----------

    [Fact]
    public async Task A_merge_matches_only_its_two_machines_again_and_a_request_that_is_given_up_leaves_nothing()
    {
        await SiteAsync();
        var (keep, copy, mine, theirs) = await InAsync(async (_, db) =>
        {
            var source = Source("cmdb.snapshot", "observed");
            var run = new ImportRun { SourceInstanceId = source.Id, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = "test", AdapterVersion = "1", RequestedBy = "test", CreatedAt = Now };
            Asset Machine(string name) => new() { NativeKey = name, Name = name, SourceInstanceId = source.Id, FirstKnownAt = Now, UpdatedAt = Now };
            var (a, b, c) = (Machine("pc-a"), Machine("pc-b"), Machine("pc-c"));
            AssetAlias Named(Asset of) => new() { AssetId = of.Id, AliasKind = "computer", Value = of.Name, Status = "approved", Origin = "authoritative", ValidFrom = DateTimeOffset.MinValue };
            db.AddRange(source, run, a, b, c, Named(a), Named(b), Named(c));
            // One connection of the machine that is merged away, written in capitals as Windows does, and one of a third machine.
            var (moved, other) = (Connection(db, source.Id, run.Id, "f-1", "PC-B"), Connection(db, source.Id, run.Id, "f-2", "pc-c"));
            await db.SaveChangesAsync();
            return (a.Id, b.Id, moved.Id, other.Id);
        });
        Task<AssetMerge> MergeAsync(CancellationToken ct) => InAsync((sp, _) => sp.GetRequiredService<WorkflowService>().MergeAssetsAsync(keep, copy, "The same machine.", sp.GetRequiredService<Correlator>(), ct));
        Task<Guid?> ClientAsync(Guid flow) => InAsync((_, db) => db.Flows.Where(f => f.Id == flow).Select(f => f.ClientAssetId).SingleAsync());

        // The connection is held by someone else, and the browser gives up.
        await InAsync(async (_, db) =>
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Flows" WHERE "Id" = {mine} FOR UPDATE""");
                using var given = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await Assert.ThrowsAnyAsync<Exception>(() => MergeAsync(given.Token));
                return true;
            });
        });
        Assert.Equal((0, 0), await InAsync(async (_, db) => (await db.AssetMerges.CountAsync(), await db.AuditEvents.CountAsync(e => e.Action == "asset.merged"))));

        var before = await InAsync((_, db) => db.Flows.Where(f => f.Id == theirs).Select(f => f.MatchedAt).SingleAsync());
        var merge = await MergeAsync(default);
        Assert.Equal(keep, await ClientAsync(mine));
        Assert.Equal(before, await InAsync((_, db) => db.Flows.Where(f => f.Id == theirs).Select(f => f.MatchedAt).SingleAsync()));

        // While an import is being published, the decision waits and then says so. Nothing is written in between.
        await InAsync(async (_, db) => await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.LockInventoryAsync(_site, TimeSpan.FromSeconds(5), "busy", default);
            var refused = await Assert.ThrowsAsync<WorkflowException>(() => InAsync((sp, _) => sp.GetRequiredService<WorkflowService>().ReverseMergeAsync(merge.Id, "Two machines.", sp.GetRequiredService<Correlator>(), default)));
            Assert.Equal("import_running", refused.Code);
            return true;
        }));
        Assert.Equal(keep, await ClientAsync(mine));
        await InAsync((sp, _) => sp.GetRequiredService<WorkflowService>().ReverseMergeAsync(merge.Id, "Two machines.", sp.GetRequiredService<Correlator>(), default));
        Assert.Equal(copy, await ClientAsync(mine));
    }

    // ---------- 15: a machine's list of imports ----------

    [Fact]
    public async Task A_machine_lists_the_imports_of_its_own_source_only()
    {
        var machine = fx.MachineClient("west-lab-agent");
        var own = Assert.Single((await machine.GetAsync("west", "/api/v1/imports?limit=200")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("source").GetProperty("code").GetString()).Distinct());
        var everyone = (await (await fx.SignInAsync("demo:ops")).GetAsync("west", "/api/v1/imports?limit=200")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("source").GetProperty("code").GetString()).ToHashSet();
        Assert.Contains(own, everyone);
        Assert.True(everyone.Count > 1);
    }

    // ---------- 16: request keys ----------

    [Fact]
    public async Task Request_keys_go_after_their_end_and_not_before()
    {
        await SiteAsync();
        IdempotencyRecord Key(string key, DateTimeOffset until) => new() { SiteId = _site, Caller = "test", Operation = "test", Key = key, RequestDigest = "x", ResourceId = "x", CreatedAt = Now, ExpiresAt = until };
        await InAsync(async (_, db) => { db.AddRange(Key("over", Now.AddMinutes(-1)), Key("good", Now.AddDays(1))); return await db.SaveChangesAsync(); });
        // No retention is configured and no register of holds exists: nothing else may go.
        await fx.Factory.Services.GetRequiredService<RetentionWorker>().TickAsync(default);
        Assert.Equal(["good"], await InAsync((_, db) => db.IdempotencyRecords.Where(i => i.SiteId == _site).Select(i => i.Key).ToListAsync()));
    }

    // ---------- 18 to 23 ----------

    [Fact]
    public async Task A_wrong_id_missing_rules_and_an_impossible_time_are_refused_and_not_answered_with_everything()
    {
        var ana = await fx.SignInAsync("demo:ana.west");
        foreach (var path in new[] { "findings?serviceId=bad", "assessments?serviceId=bad", "assessments?policyVersionId=bad", "assets?systemId=bad", "scan-results/not-in-inventory?connectorId=bad", "crypto-uses?serviceId=bad", "changes?asOf=0001-01-01T00:00:00Z" })
            Assert.True(await ana.StatusAsync("west", "/api/v1/" + path) == 422, path);
        Assert.Equal(200, await ana.StatusAsync("west", "/api/v1/findings?serviceId="));
        var steward = await fx.SignInAsync("demo:steward.west");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await steward.SendAsync(HttpMethod.Post, "west", "/api/v1/policies", JsonContent.Create(new { profileKey = "ws-none", name = "No rules" }))).StatusCode);
    }

    [Fact]
    public async Task A_lapsed_exclusion_is_not_approved_and_a_key_of_closed_work_is_not_used_again()
    {
        await SiteAsync();
        await PathsAsync(1);
        await InAsync(async (sp, db) =>
        {
            var work = sp.GetRequiredService<WorkflowService>();
            var system = new SystemRecordEntity { NativeKey = "s", Name = "Orders", SourceInstanceId = await db.SourceInstances.Select(s => s.Id).SingleAsync(), FirstKnownAt = Now, UpdatedAt = Now };
            db.Add(system);
            var lapsed = new ScopeExclusion { SystemId = system.Id, Reason = "test", Status = "requested", RequestedBy = "someone", RequestedAt = Now.AddDays(-9), ExpiresAt = Now.AddDays(-1) };
            db.Add(lapsed);
            db.Add(new WorkItem { Type = "investigation", Title = "Done", Status = FindingStatus.VerifiedClosed, RequestKey = "k-1", VerifiedBy = "someone", VerifiedAt = Now, ChangeRecordedAt = Now, CreatedBy = "test", CreatedAt = Now, UpdatedAt = Now });
            await db.SaveChangesAsync();
            var version = WorkflowService.Version(lapsed.RowVersion);
            Assert.Equal("expiry_in_past", (await Assert.ThrowsAsync<WorkflowException>(() => work.DecideExclusionAsync(lapsed.Id, new DecisionRequest("approve", "ref-1", null, version), default))).Code);
            Assert.Equal("rejected", (await work.DecideExclusionAsync(lapsed.Id, new DecisionRequest("reject", null, null, version), default)).Status);

            var flow = await db.Flows.Select(f => f.Id).SingleAsync();
            await sp.GetRequiredService<PolicyEvaluator>().OnFlowsChangedAsync([flow], default);
            var finding = await db.Findings.AsNoTracking().SingleAsync();
            Assert.Equal("work_item_closed", (await Assert.ThrowsAsync<WorkflowException>(() => work.RequestWorkItemAsync(finding.Id, new WorkItemRequest(null, null, null, null, null, "k-1"), default))).Code);
            Assert.False(await db.WorkItemFindings.AnyAsync());
            return true;
        });
    }

    [Fact]
    public async Task An_owner_written_with_other_capitals_does_not_stop_the_notices()
    {
        await SiteAsync();
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        await InAsync(async (sp, db) =>
        {
            Milestone Step(string key, string owner) => new() { Key = key, Title = key, Track = "tls", OwnerName = owner, TargetDate = today, ForecastDate = today, DurationDays = 1, Status = "planned", CreatedBy = "test", CreatedAt = Now };
            var one = Step("m-1", "Team A");
            db.Add(one);
            await db.SaveChangesAsync();
            Assert.Equal((1, 0), await sp.GetRequiredService<NoticeService>().RaiseAsync(today, 30, default));
            one.OwnerName = "team a";
            db.Add(Step("m-2", "Team B"));
            await db.SaveChangesAsync();
            Assert.Equal((1, 1), await sp.GetRequiredService<NoticeService>().RaiseAsync(today, 30, default));
            return true;
        });
    }
}
