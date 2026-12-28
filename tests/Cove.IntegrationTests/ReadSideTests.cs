using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>What the lists and figures say when a site is large, has been scanned more than once, or lost a connection.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class ReadSideTests(CoveFixture fx)
{
    /// <summary>To the microsecond, which is what the database keeps.</summary>
    private static readonly DateTimeOffset Now = new(DateTimeOffset.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
    private static DateTimeOffset Ago(double days) => Now.AddDays(-days);
    private static string Sha(int n) => n.ToString("x64", CultureInfo.InvariantCulture);

    private sealed class Lab(CoveFixture fx, Guid site)
    {
        public Guid Site => site;
        public SourceInstance Source { get; } = NewSource("feed");
        public SystemRecordEntity System { get; private set; } = null!;
        public BusinessService Service { get; private set; } = null!;

        public static SourceInstance NewSource(string code) => new() { Code = code, Name = code, AdapterKind = "cmdb.snapshot", PermittedEvidenceStates = "observed", CreatedAt = Ago(50) };
        public T Known<T>(T e) where T : NativeEntity { e.SourceInstanceId = Source.Id; e.FirstKnownAt = e.UpdatedAt = Ago(50); return e; }

        public static async Task<Lab> CreateAsync(CoveFixture fx)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var site = new Site { Code = "it-" + Guid.NewGuid().ToString("N")[..8], Name = "Test site", CreatedAt = Ago(60) };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            var lab = new Lab(fx, site.Id);
            lab.System = lab.Known(new SystemRecordEntity { NativeKey = "s1", Name = "Orders" });
            lab.Service = lab.Known(new BusinessService { NativeKey = "v1", Name = "Orders web", SystemId = lab.System.Id });
            await lab.AddAsync(lab.Source, lab.System, lab.Service);
            return lab;
        }

        public async Task<T> RunAsync<T>(Func<IServiceProvider, CoveDbContext, Task<T>> work)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "user");
            return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveDbContext>());
        }

        public Task AddAsync(params object[] rows) => RunAsync(async (_, db) => { db.AddRange(rows); return await db.SaveChangesAsync(); });

        public Certificate Certificate(string sha, string name, DateTimeOffset end) => new() { Sha256 = sha, SubjectCommonName = name, Origin = "test", EvidenceState = "declared", SourceInstanceId = Source.Id, FirstKnownAt = Ago(40), UpdatedAt = Ago(40), NotAfter = end };

        /// <summary>One look at a place that presented this certificate.</summary>
        public object[] Seen(string sha, string host, DateTimeOffset at)
        {
            var raw = Raw(at);
            return [raw, new CertificateUse { Sha256 = sha, Role = "serverLeaf", ChainPosition = 0, Hostname = host, Port = 443, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Scanner, ObservedAt = at, SourceInstanceId = Source.Id, SourceRevisionId = raw.Id }];
        }

        public object[] Flow(DateTimeOffset at, string classification, Guid? service = null, string? certificate = null, string process = "shop.exe", DateTimeOffset? retired = null)
        {
            var raw = Raw(at);
            var flow = new Flow { SourceInstanceId = Source.Id, Lineage = "test", RunId = "run", FlowKey = raw.NativeKey, NativeKey = raw.NativeKey, Computer = "pc-01", MatchStatus = MatchStatus.Matched, ServiceId = service ?? Service.Id, FirstIngestedAt = at, MatchedAt = at, ObservedAt = at, RetiredAt = retired };
            return
            [
                raw, flow, new FlowRevision
                {
                    FlowId = flow.Id, SourceRevisionId = raw.Id, IngestedAt = at, ObservedAt = at, Classification = classification, SelectedGroup = classification == CryptoClass.Classical ? "X25519" : "X25519MLKEM768", Protocol = "TLS", Sni = "orders.example.test", DestinationPort = 443,
                    ProcessName = process, CertificateSha256 = certificate, HandshakeCompletion = HandshakeCompletion.EndpointConfirmed, PeerVerification = "unknown", ObservedRole = ObservedRole.Client, EvidenceState = EvidenceState.Observed, Method = ObservationMethod.Packet,
                },
            ];
        }

        private SourceRecordRevision Raw(DateTimeOffset at)
        {
            var key = Guid.NewGuid().ToString("N");
            return new() { SourceInstanceId = Source.Id, RecordKind = "test", NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", Retained = "extract", ExtractJson = "{}", IngestedAt = at };
        }
    }

    /// <summary>The commands the database was sent meanwhile that name this table.</summary>
    private static async Task<List<string>> CommandsAsync(string table, Func<Task> work)
    {
        var texts = new ConcurrentQueue<string>();
        using var all = DiagnosticListener.AllListeners.Subscribe(new Watch<DiagnosticListener>(source =>
        {
            if (source.Name == DbLoggerCategory.Name)
                source.Subscribe(new Watch<KeyValuePair<string, object?>>(e => { if (e.Value is CommandEventData c && e.Key == RelationalEventId.CommandExecuting.Name) texts.Enqueue(c.Command.CommandText); }));
        }));
        await work();
        return [.. texts.Where(t => t.Contains($"\"{table}\"", StringComparison.Ordinal))];
    }

    private sealed class Watch<T>(Action<T> on) : IObserver<T>
    {
        public void OnNext(T value) => on(value);
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    [Fact]
    public async Task A_certificate_that_ends_this_week_raises_its_alert_behind_thousands_that_expired()
    {
        var lab = await Lab.CreateAsync(fx);
        var (soon, forgotten, replaced, next) = (Sha(900_001), Sha(900_002), Sha(900_003), Sha(900_004));
        await lab.AddAsync(
        [
            .. Enumerable.Range(0, 2500).Select(i => lab.Certificate(Sha(i), $"old-{i}", Ago(400 + i))),
            lab.Certificate(soon, "soon.example.test", Now.AddDays(5.5)),
            // Expired long ago and still on a server.
            lab.Certificate(forgotten, "forgotten.example.test", Ago(300)), .. lab.Seen(forgotten, "forgotten.example.test", Ago(1)),
            lab.Certificate(replaced, "renewed.example.test", Now.AddDays(2)), .. lab.Seen(replaced, "renewed.example.test", Ago(12)), .. lab.Seen(next, "renewed.example.test", Ago(1)),
            new CertificateAlert { Name = "Month", DaysBefore = 30, CreatedBy = "test", CreatedAt = Ago(1) },
        ]);
        var (firing, notices, listed) = await lab.RunAsync(async (sp, _) => (
            (await sp.GetRequiredService<AlertQueries>().CertificateAlertsAsync(default)).Certificates,
            await sp.GetRequiredService<AlertQueries>().PendingAsync(default),
            await sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default)));
        Assert.Equal(["forgotten.example.test", "soon.example.test"], firing.Select(c => c.SubjectCommonName));
        Assert.Contains(notices, n => n.Title == "The certificate for soon.example.test expires in 5 days");
        // The list is cut, and what it keeps is what is closest to its end.
        Assert.Equal(InventoryQueries.MaxRows, listed.Count);
        Assert.Superset(new HashSet<string?> { "soon.example.test", "forgotten.example.test", "renewed.example.test" }, listed.Select(c => c.SubjectCommonName).ToHashSet());
        Assert.Equal(listed.Select(c => c.NotAfter).Order(), listed.Select(c => c.NotAfter));
    }

    [Fact]
    public async Task A_certificate_is_listed_once_for_each_place_however_often_it_was_scanned()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.AddAsync([lab.Certificate(Sha(1), "orders.example.test", Now.AddDays(50)), .. Enumerable.Range(1, 40).SelectMany(day => lab.Seen(Sha(1), "a.example.test", Ago(day))), .. lab.Seen(Sha(1), "b.example.test", Ago(3))]);
        var certificate = Assert.Single(await lab.RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default)));
        Assert.Equal([("b.example.test", Ago(3)), ("a.example.test", Ago(1))], certificate.Uses.Select(u => (u.Hostname!, u.ObservedAt!.Value)));
        Assert.All(certificate.Uses, u => Assert.Equal(("serverLeaf", 0, EvidenceState.Observed, ObservationMethod.Scanner, 443), (u.Role, u.ChainPosition, u.EvidenceState, u.Method, u.Port)));
        Assert.Equal((2, "Seen in use at 2 places.", false), (certificate.ObservedUses, certificate.Binding, certificate.Replaced));
    }

    [Fact]
    public async Task A_certificate_seen_only_in_traffic_is_known_wherever_a_page_names_the_certificate_of_an_address()
    {
        var lab = await Lab.CreateAsync(fx);
        var (sha, gone) = (Sha(700_001), Sha(700_002));
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        var address = new Endpoint { AssetId = server.Id, Hostname = "orders.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) };
        var certificate = lab.Certificate(sha, "orders.example.test", Now.AddDays(50));
        (certificate.SubjectKeyAlgorithm, certificate.SubjectKeyBits) = ("rsaEncryption", 2048);
        await lab.AddAsync(
        [
            server, address, certificate, lab.Certificate(gone, "gone.example.test", Now.AddDays(50)),
            lab.Known(new ServiceSegment { NativeKey = "g", ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = "Step", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetTransport = "tcp" }),
            .. lab.Flow(Ago(3), CryptoClass.Classical, certificate: sha), .. lab.Flow(Ago(1), CryptoClass.Classical, certificate: gone, retired: Ago(0.5)),
        ]);
        await lab.RunAsync(async (sp, _) =>
        {
            async Task<int?> KeyAsync(double daysAgo) => Assert.Single((await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, Ago(daysAgo), Now), default)).Endpoints).Authentication?.KeyBits;
            Assert.Equal((null, 2048), (await KeyAsync(4), await KeyAsync(0)));
            var shown = Assert.Single((await sp.GetRequiredService<ReadQueries>().SystemEvidenceAsync(new QueryWindow(null, null, Now), default)).Single(y => y.Id == lab.System.Id).Certificates);
            Assert.Equal((certificate.Id, Ago(3)), (shown.CertificateId, shown.SeenAt));

            var register = await sp.GetRequiredService<RegisterQueries>().CertificatesAsync(default);
            var held = register.Holders.Single(h => h.Sha256 == sha);
            Assert.Equal((lab.Service.Id, "srv-01", "orders.example.test:443", Ago(3), false), (held.ServiceId, held.Device, held.Address, held.LastSeen, held.Declared));
            // The connection that showed the other one was withdrawn.
            Assert.Null(register.Holders.Single(h => h.Sha256 == gone).Address);
            Assert.Empty(register.Addresses);
            return 0;
        });
    }

    [Fact]
    public async Task A_place_that_only_an_authority_declares_is_never_called_seen()
    {
        var lab = await Lab.CreateAsync(fx);
        var (declared, both) = (Sha(710_001), Sha(710_002));
        object[] Stated(string sha, string host)
        {
            var rows = lab.Seen(sha, host, Ago(2));
            var use = (CertificateUse)rows[1];
            (use.EvidenceState, use.Method) = (EvidenceState.Declared, ObservationMethod.Statement);
            return rows;
        }
        await lab.AddAsync(
        [
            lab.Certificate(declared, "declared.example.test", Now.AddDays(5.5)), .. Stated(declared, "declared.example.test"),
            lab.Certificate(both, "both.example.test", Now.AddDays(5.5)), .. Stated(both, "stated.example.test"), .. lab.Seen(both, "both.example.test", Ago(1)),
            new CertificateAlert { Name = "Month", DaysBefore = 30, CreatedBy = "test", CreatedAt = Ago(1) },
        ]);
        await lab.RunAsync(async (sp, _) =>
        {
            var binding = (await sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default)).ToDictionary(c => c.Sha256, c => c.Binding);
            Assert.Equal(("Declared at 1 place, not seen in use.", "Seen in use at 1 place."), (binding[declared], binding[both]));
            var notices = (await sp.GetRequiredService<AlertQueries>().PendingAsync(default)).ToDictionary(n => n.Title, n => n.Text);
            Assert.EndsWith(" Declared at declared.example.test:443.", notices["The certificate for declared.example.test expires in 5 days"], StringComparison.Ordinal);
            Assert.EndsWith(string.Create(CultureInfo.InvariantCulture, $" Seen at both.example.test:443, last on {Ago(1).UtcDateTime:MMMM d, yyyy}."), notices["The certificate for both.example.test expires in 5 days"], StringComparison.Ordinal);
            var held = (await sp.GetRequiredService<RegisterQueries>().CertificatesAsync(default)).Holders;
            Assert.Equal([(false, "both.example.test:443"), (true, "declared.example.test:443"), (true, "stated.example.test:443")], held.Select(h => (h.Declared!.Value, h.Address!)).OrderBy(h => h.Item2, StringComparer.Ordinal));
            return 0;
        });
    }

    /// <summary>
    /// The one rule of what is in use at a place, with a scan, traffic and an export mixed. Each case is a server of its own:
    /// who says it (scan, traffic, export), which certificate, and how many days ago. Then what is replaced and what is presented.
    /// </summary>
    private static readonly (string Case, string Says, string Replaced, string? Presented)[] InUse =
    [
        ("one-scan-after-another", "scan A 12, scan B 1", "A", "B"),
        ("only-exported-since", "scan A 12, export B 1", "", "A"),
        ("only-exported", "export A 12, export B 1", "", null),
        ("exported-then-scanned", "export A 12, scan B 1", "", "B"),
        ("exported-after-it-left", "scan A 12, scan B 3, export A 1", "A", "B"),
        ("only-traffic", "traffic A 12, traffic B 1", "A", "B"),
        ("traffic-after-scan", "scan A 12, traffic B 1", "A", "B"),
        ("scan-after-traffic", "traffic A 12, scan B 1", "A", "B"),
        ("back-by-scan", "scan A 19, scan B 12, scan A 1", "B", "A"),
        ("back-by-traffic", "scan A 19, scan B 12, traffic A 1", "B", "A"),
        ("exported-and-in-traffic", "export A 1, traffic A 2, scan B 12", "B", "A"),
        ("one-look", "scan A 1.001, scan B 1", "", "B"), // a scan that returns both in one run
        ("two-in-turn-in-traffic", "traffic A 4, traffic B 3, traffic A 2, traffic B 1", "", "B"),
        ("two-in-turn-by-scan", "scan A 1.5, scan B 1.25, scan A 1.125, scan B 1", "", "B"),
        ("two-in-turn-by-weekly-upload", "scan A 15, scan B 8, scan A 1", "", "A"),
        ("renewed-this-week", "scan A 8.9, scan B 1", "", "B"), // within the margin of eight days
        ("renewed-before", "scan A 9.1, scan B 1", "A", "B"),
        ("nobody-looked-since", "scan A 40, scan B 39", "", "B"),
    ];

    [Fact]
    public async Task What_is_in_use_at_an_address_is_what_a_source_saw_there_last_and_never_what_an_export_states()
    {
        var lab = await Lab.CreateAsync(fx);
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        string Print(string test, string name) => Sha(720_000 + (100 * Array.FindIndex(InUse, c => c.Case == test)) + name[0]);
        List<object> rows = [server, new CertificateAlert { Name = "Month", DaysBefore = 30, CreatedBy = "test", CreatedAt = Ago(1) }];
        foreach (var (test, says, _, _) in InUse)
        {
            var host = test + ".example.test";
            rows.Add(new Endpoint { AssetId = server.Id, Hostname = host, Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) });
            var said = says.Split(", ").Select(s => s.Split(' ')).ToList();
            rows.AddRange(said.Select(s => s[1]).Distinct().Select(name => lab.Certificate(Print(test, name), $"{test} {name}", Now.AddDays(5.5))));
            foreach (var s in said) rows.AddRange(Said(lab, s[0], Print(test, s[1]), host, Ago(double.Parse(s[2], CultureInfo.InvariantCulture))));
        }
        await lab.AddAsync([.. rows]);
        await lab.RunAsync(async (sp, _) =>
        {
            var held = await sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default);
            var presented = (await sp.GetRequiredService<ReadQueries>().SystemEvidenceAsync(new QueryWindow(null, null, Now), default)).Single(y => y.Id == lab.System.Id).Certificates.ToDictionary(c => c.Hostname, c => c.SubjectCommonName);
            var firing = (await sp.GetRequiredService<AlertQueries>().CertificateAlertsAsync(default)).Certificates.Select(c => c.SubjectCommonName).ToHashSet();
            Assert.Equal(InUse.Select(c => (c.Case, c.Replaced, c.Presented)), InUse.Select(c => (c.Case,
                string.Join(' ', held.Where(h => h.Replaced && h.SubjectCommonName!.StartsWith(c.Case + " ", StringComparison.Ordinal)).Select(h => h.SubjectCommonName![^1..]).Order()),
                presented.GetValueOrDefault(c.Case + ".example.test")?[^1..])));
            // An alert is silent for what was replaced, and for nothing else.
            Assert.Equal(held.Where(h => !h.Replaced).Select(h => h.SubjectCommonName).Order(), firing.Order());
            // The place where an export and traffic name the same certificate is one where it was seen.
            Assert.Equal("Seen in use at 1 place.", held.Single(h => h.SubjectCommonName == "exported-and-in-traffic A").Binding);
            return 0;
        });
    }

    [Fact]
    public async Task A_certificate_stays_in_use_while_one_of_its_places_was_not_seen_without_it()
    {
        var lab = await Lab.CreateAsync(fx);
        string[] names = ["next", "still scanned elsewhere", "only exported elsewhere", "gone everywhere", "authority", "leaf"];
        var sha = names.Select((name, i) => (name, Print: Sha(730_000 + i))).ToDictionary(x => x.name, x => x.Print);
        var chain = lab.Seen(sha["authority"], "chain.example.test", Ago(12));
        ((CertificateUse)chain[1]).Role = "intermediate";
        await lab.AddAsync(
        [
            .. names.Select(name => lab.Certificate(sha[name], name, Now.AddDays(60))),
            .. lab.Seen(sha["still scanned elsewhere"], "a.example.test", Ago(12)), .. lab.Seen(sha["still scanned elsewhere"], "b.example.test", Ago(12)), .. lab.Seen(sha["next"], "a.example.test", Ago(1)),
            // Nobody looked at the second place, so nobody knows that it left.
            .. lab.Seen(sha["only exported elsewhere"], "a.example.test", Ago(12)), .. Said(lab, "export", sha["only exported elsewhere"], "never-scanned.example.test", Ago(8)),
            .. lab.Seen(sha["gone everywhere"], "a.example.test", Ago(12)), .. Said(lab, "traffic", sha["gone everywhere"], "c.example.test", Ago(12)), .. Said(lab, "traffic", sha["next"], "c.example.test", Ago(1)),
            // Traffic names the server's own certificate alone. It does not say that the authority above it is gone.
            .. chain, .. lab.Seen(sha["leaf"], "chain.example.test", Ago(12)), .. Said(lab, "traffic", sha["leaf"], "chain.example.test", Ago(1)),
        ]);
        var held = await lab.RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default));
        Assert.Equal(["gone everywhere"], held.Where(c => c.Replaced).Select(c => c.SubjectCommonName));
    }

    [Fact]
    public async Task Only_a_look_that_could_have_shown_a_certificate_replaces_it()
    {
        var lab = await Lab.CreateAsync(fx);
        // A server for each case: where in the chain a scan saw the certificate twelve days ago, and where a scan saw another one yesterday.
        (string Case, int Was, int Since, bool Replaced)[] cases =
        [
            ("authority, then a source without the chain", 1, 0, false),
            ("authority, then another one in its position", 1, 1, true),
            ("root, then a source that names only the first authority", 2, 1, false),
            ("server's own, then a source that names only an authority", 0, 1, false),
            ("server's own, then a source without the chain", 0, 0, true),
        ];
        object[] At(string sha, string host, int position, double daysAgo)
        {
            var rows = lab.Seen(sha, host, Ago(daysAgo));
            (((CertificateUse)rows[1]).Role, ((CertificateUse)rows[1]).ChainPosition) = (position == 0 ? "serverLeaf" : "intermediate", position);
            return rows;
        }
        await lab.AddAsync(
        [
            new CertificateAlert { Name = "Month", DaysBefore = 30, CreatedBy = "test", CreatedAt = Ago(1) },
            .. cases.SelectMany((c, i) => (object[])[lab.Certificate(Sha(735_000 + i), c.Case, Now.AddDays(5.5)), .. At(Sha(735_000 + i), $"case-{i}.example.test", c.Was, 12), .. At(Sha(735_100 + i), $"case-{i}.example.test", c.Since, 1)]),
        ]);
        await lab.RunAsync(async (sp, _) =>
        {
            var held = await sp.GetRequiredService<InventoryQueries>().CertificatesAsync(null, null, null, default);
            Assert.Equal(cases.Select(c => (c.Case, c.Replaced)), cases.Select(c => (c.Case, held.Single(h => h.SubjectCommonName == c.Case).Replaced)));
            var firing = (await sp.GetRequiredService<AlertQueries>().CertificateAlertsAsync(default)).Certificates.Select(c => c.SubjectCommonName);
            Assert.Equal(cases.Where(c => !c.Replaced).Select(c => c.Case).Order(), firing.Order());
            return 0;
        });
    }

    [Fact]
    public async Task An_expired_certificate_that_only_exports_named_stops_its_alert_once_a_newer_export_names_another_there()
    {
        var lab = await Lab.CreateAsync(fx);
        var (old, recent, next) = (Sha(740_001), Sha(740_002), Sha(740_003));
        await lab.AddAsync(
        [
            lab.Certificate(old, "old", Ago(200)), .. Said(lab, "export", old, "old.example.test", Ago(210)), .. Said(lab, "export", next, "old.example.test", Ago(1)),
            lab.Certificate(recent, "recent", Ago(3)), .. Said(lab, "export", recent, "recent.example.test", Ago(20)), .. Said(lab, "export", next, "recent.example.test", Ago(1)),
        ]);
        var firing = await lab.RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().ExpiringAsync(30, default));
        Assert.Equal(["recent"], firing.Select(c => c.SubjectCommonName));
    }

    /// <summary>One statement about a place: a scan saw the certificate, traffic showed it, or an authority's export names it there.</summary>
    private static object[] Said(Lab lab, string by, string sha, string host, DateTimeOffset at)
    {
        if (by == "traffic")
        {
            var flow = lab.Flow(at, CryptoClass.Classical, certificate: sha);
            ((FlowRevision)flow[2]).Sni = host;
            return flow;
        }
        var rows = lab.Seen(sha, host, at);
        if (by == "export") (((CertificateUse)rows[1]).EvidenceState, ((CertificateUse)rows[1]).Method) = (EvidenceState.Declared, ObservationMethod.Statement);
        return rows;
    }

    private static object Answer(Lab lab, string key, string product, string? release, string response, DateTimeOffset at, string? reference, string? function = null) => lab.Known(new EvidenceFact
    {
        NativeKey = key,
        FactKind = FactKinds.SupplierResponse,
        SubjectType = FactSubjects.Product,
        SubjectKey = product,
        Product = product,
        Release = release,
        Reference = reference,
        EvidenceState = EvidenceState.Declared,
        ObservedAt = at,
        AttributesJson = JsonSerializer.Serialize(new Dictionary<string, string?> { ["supplier"] = "Example Vendor", ["response"] = response, ["function"] = function }.Where(a => a.Value is not null).ToDictionary()),
    });

    private static object Letter(Lab lab, string key, string product, string? release, string kind, DateTimeOffset at, string? reference, DateOnly? promised = null) =>
        lab.Known(new SupplierStatement { NativeKey = key, Supplier = "Example Vendor", Product = product, Release = release, StatementKind = kind, CommittedDate = promised, Reference = reference, EvidenceState = EvidenceState.Claimed, ObservedAt = at });

    /// <summary>One delivery of the file that holds this record, as the source records keep it.</summary>
    private static object Delivered(Lab lab, string key, string response, DateTimeOffset at) => new SourceRecordRevision
    {
        SourceInstanceId = lab.Source.Id,
        RecordKind = RecordKinds.EvidenceFact,
        NativeKey = key,
        SourceRevision = at.ToString("O"),
        RevisionMethod = "test",
        ContentDigest = key + at.ToString("O"),
        RowLocator = "row",
        Retained = "extract",
        IngestedAt = at,
        ObservedAt = at,
        ExtractJson = Canonical.Serialize(new EvidenceFactRecord { NativeKey = key, SourceRevision = "1", RevisionMethod = "test", ContentDigest = key, RowLocator = "row", ObservedAt = at, FactKind = FactKinds.SupplierResponse, SubjectType = FactSubjects.Product, SubjectKey = "x", EvidenceState = EvidenceState.Declared, Attributes = new Dictionary<string, string> { ["response"] = response } }),
    };

    /// <summary>A computer on the path of the service, with this software on it.</summary>
    private static IEnumerable<object> Running(Lab lab, string name, params (string Product, string Release)[] software)
    {
        var asset = lab.Known(new Asset { NativeKey = name, Name = name, SystemId = lab.System.Id });
        return [asset, lab.Known(new ServiceSegment { NativeKey = name, ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = name, TargetAssetId = asset.Id, TargetAssetNativeKey = name, TargetTransport = "tcp" }),
            .. software.Select(s => lab.Known(new Deployment { NativeKey = name + s, AssetId = asset.Id, AssetNativeKey = name, Product = s.Product, Release = s.Release, EvidenceState = EvidenceState.Installed }))];
    }

    [Fact]
    public async Task A_supplier_that_has_answered_since_is_not_asked_again()
    {
        var lab = await Lab.CreateAsync(fx);
        string[] products = ["Answered", "Answered then silent", "Answered for another release", "Answered about another function", "Answered between two deliveries", "Silent"];
        await lab.AddAsync(
        [
            .. Running(lab, "gw-1", [.. products.Select(p => (p, "9"))]),
            Answer(lab, "a", "Answered", "9", "noResponse", Ago(20), "OWN-1"), Letter(lab, "a", "Answered", "9", "supported", Ago(5), "SUP-1"),
            Answer(lab, "b", "Answered then silent", "9", "noResponse", Ago(5), "OWN-2"), Letter(lab, "b", "Answered then silent", "9", "supported", Ago(20), "SUP-2"),
            Answer(lab, "c", "Answered for another release", "9", "noResponse", Ago(20), "OWN-3"), Letter(lab, "c", "Answered for another release", "10", "supported", Ago(5), "SUP-3"),
            Answer(lab, "d", "Answered about another function", "9", "noResponse", Ago(20), "OWN-4", "signature"), Answer(lab, "d2", "Answered about another function", "9", "supported", Ago(5), "OWN-5", "keyEstablishment"),
            // The owner's file came again after the answer, with a new date and nothing new in it.
            Answer(lab, "e", "Answered between two deliveries", "9", "noResponse", Ago(1), "OWN-6"), Delivered(lab, "e", "noResponse", Ago(20)), Delivered(lab, "e", "noResponse", Ago(1)), Letter(lab, "e-letter", "Answered between two deliveries", "9", "supported", Ago(5), "SUP-6"),
            Answer(lab, "f", "Silent", "9", "noResponse", Ago(20), "OWN-7"),
        ]);
        var (waiting, limits) = await lab.RunAsync(async (sp, db) => (await sp.GetRequiredService<SupplierWaits>().LoadAsync(default), await ServiceConstraints.LoadAsync(db, DateOnly.FromDateTime(Now.UtcDateTime), default)));
        string[] silent = ["Answered about another function", "Answered for another release", "Answered then silent", "Silent"];
        Assert.Equal(silent, waiting.Items.SelectMany(w => w.Products).Select(p => p.Product).Order(StringComparer.Ordinal));
        Assert.Equal(silent, limits.Where(l => l.Response == "noResponse").Select(l => l.Product).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task One_letter_about_two_releases_is_two_statements_and_one_letter_from_two_sources_is_one()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.AddAsync(
        [
            .. Running(lab, "gw-1", ("Gateway", "10"), ("Client", "3")),
            Answer(lab, "a", "Gateway", "9", "noResponse", Ago(20), "SUP-7"), Letter(lab, "a", "Gateway", "10", "plannedUpgrade", Ago(5), "SUP-7", new(2099, 6, 1)),
            Answer(lab, "b", "Client", null, "plannedUpgrade", Ago(20), "SUP-8"), Letter(lab, "b", "Client", "3", "plannedUpgrade", Ago(5), "SUP-8"),
        ]);
        await lab.RunAsync(async (sp, db) =>
        {
            var today = DateOnly.FromDateTime(Now.UtcDateTime);
            Assert.Equal([("Client", null), ("Gateway", "10"), ("Gateway", "9")], (await ServiceConstraints.StatementsAsync(db, today, default)).Select(s => (s.Product, s.Release)).Order());
            Assert.Equal([("Client", null), ("Gateway", "10"), ("Gateway", "9")], (await sp.GetRequiredService<InventoryQueries>().SuppliersAsync(null, default)).Select(s => (s.Product, s.Release)).Order());
            var gateway = (await ServiceConstraints.LoadAsync(db, today, default)).Single(l => l.Product == "Gateway");
            Assert.Equal((new DateOnly(2099, 6, 1), "gw-1"), (gateway.CommittedDate!.Value, Assert.Single(gateway.Devices)));
            return 0;
        });
    }

    [Fact]
    public async Task A_service_has_the_limits_of_what_runs_on_its_own_machines_and_client_groups()
    {
        var lab = await Lab.CreateAsync(fx);
        var other = lab.Known(new BusinessService { NativeKey = "v2", Name = "Payroll", SystemId = lab.System.Id });
        Asset Machine(string name, string? group = null, DateTimeOffset? retired = null) => lab.Known(new Asset { NativeKey = name, Name = name, ClientGroup = group, RetiredAt = retired });
        object On(Asset at, string product, string? release) => lab.Known(new Deployment { NativeKey = at.Name + product + release, AssetId = at.Id, AssetNativeKey = at.NativeKey, Product = product, Release = release, EvidenceState = EvidenceState.Installed });
        object Step(BusinessService of, string key, Asset? target, Asset? from = null, string? group = null) => lab.Known(new ServiceSegment { NativeKey = key, ServiceId = of.Id, ServiceNativeKey = of.NativeKey, Name = key, TargetAssetId = target?.Id, TargetAssetNativeKey = target?.NativeKey ?? "none", InitiatorAssetId = from?.Id, InitiatorClientGroup = group, TargetTransport = "tcp" });
        var (web, app, far, gone) = (Machine("web"), Machine("app"), Machine("far"), Machine("gone", "Staff", Ago(1)));
        var (one, two) = (Machine("pc-1", "staff"), Machine("pc-2", "Staff"));
        await lab.AddAsync(
        [
            other, web, app, far, gone, one, two,
            Step(lab.Service, "s1", web, group: "STAFF"), Step(lab.Service, "s2", app, from: web), Step(other, "s3", far, from: app),
            On(web, "Gateway", "9"), On(app, "gateway", null), On(far, "Gateway", "10"), On(gone, "Gateway", "9"), On(one, "Client", "3"), On(two, "Client", "4"), On(far, "Unstated", "1"),
            Letter(lab, "a", "Gateway", "9", "notSupported", Ago(5), "A"), Letter(lab, "b", "Gateway", null, "notSupported", Ago(5), "B"), Letter(lab, "c", "Client", "3", "noResponse", Ago(5), "C"), Letter(lab, "d", "client", null, "notSupported", Ago(5), "D"),
        ]);
        var limits = await lab.RunAsync((_, db) => ServiceConstraints.LoadAsync(db, DateOnly.FromDateTime(Now.UtcDateTime), default));
        Assert.Equal(
        [
            "Orders web: A installed app,web", "Orders web: B installed app,web", "Orders web: C installed pc-1", "Orders web: D installed pc-1,pc-2",
            "Payroll: A installed app", "Payroll: B installed app,far",
        ], limits.Select(l => $"{l.ServiceName}: {l.Reference} {l.LinkedBy} {string.Join(',', l.Devices)}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_certificate_register_never_says_that_an_address_has_none_because_the_register_is_cut()
    {
        var lab = await Lab.CreateAsync(fx);
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        Endpoint At(string host) => new() { AssetId = server.Id, Hostname = host, Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) };
        object Step(Endpoint to) => lab.Known(new ServiceSegment { NativeKey = to.Hostname!, ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = to.Hostname!, TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = to.Id, TargetTransport = "tcp" });
        var (pay, shop, bare, print) = (At("pay.example.test"), At("shop.example.test"), At("bare.example.test"), At("print.example.test"));
        // The last of all in the order of their fingerprints.
        var (scanned, inTraffic) = (new string('f', 64), new string('f', 63) + "e");
        await lab.AddAsync(
        [
            server, pay, shop, bare, print, Step(pay), Step(shop), Step(bare), Step(print),
            .. Enumerable.Range(0, RegisterQueries.MaxRows).Select(i => lab.Certificate(Sha(i), "issued", Now.AddDays(90))),
            lab.Certificate(scanned, "pay", Now.AddDays(90)), .. lab.Seen(scanned, "PAY.example.test", Ago(1)),
            lab.Certificate(inTraffic, "shop", Now.AddDays(90)), .. Said(lab, "traffic", inTraffic, "shop.example.test", Ago(1)),
            // Only the fingerprint is known, so there is no certificate to put in the register.
            .. lab.Seen(new string('e', 64), "print.example.test", Ago(1)),
        ]);
        var register = await lab.RunAsync((sp, _) => sp.GetRequiredService<RegisterQueries>().CertificatesAsync(default));
        Assert.Equal(["bare.example.test:443", "print.example.test:443"], register.Addresses.Select(a => a.Address));
        // It is cut, and says so. What is cut are certificates that nobody saw anywhere.
        Assert.True(register.Cut);
        Assert.Equal(["pay", "shop"], register.Holders.Where(h => h.Address is not null).Select(h => h.Subject).Order());
    }

    [Fact]
    public async Task The_renewals_a_year_count_every_public_certificate_also_when_the_list_is_cut()
    {
        var lab = await Lab.CreateAsync(fx);
        Certificate Issued(int n, string issuer, int left, int days)
        {
            var c = lab.Certificate(Sha(n), $"host-{n}.example.test", Now.AddDays(left));
            (c.IssuerCommonName, c.NotBefore) = (issuer, c.NotAfter!.Value.AddDays(-days));
            return c;
        }
        await lab.AddAsync(
        [
            .. Enumerable.Range(0, InventoryQueries.MaxRows + 1).Select(i => Issued(i, "Corp Issuing CA", 30, 90)), Issued(800_000, "Corp Issuing CA", 900, 2000), lab.Certificate(Sha(800_001), "Corp Issuing CA", Now.AddDays(1000)),
            .. Enumerable.Range(900_000, 3).SelectMany(i => (object[])[Issued(i, "ISRG Root X1", 200, 365), .. lab.Seen(Sha(i), $"host-{i}.example.test", Ago(1))]),
            // Replaced, so its successor is what renews.
            Issued(900_010, "ISRG Root X1", 200, 365), .. lab.Seen(Sha(900_010), "host-900000.example.test", Ago(12)),
        ]);
        await SignedInAsync(lab, async (analyst, code) =>
        {
            var all = await analyst.GetAsync(code, "/api/v1/certificates");
            Assert.True(all.GetProperty("cut").GetBoolean());
            var ahead = all.GetProperty("publicLifetimes");
            // Let's Encrypt goes to 45 days before the last step for all, so nine renewals a year each and not eight.
            Assert.Equal((3, 3, 27), (ahead.GetProperty("certificates").GetInt32(), ahead.GetProperty("longer").GetInt32(), ahead.GetProperty("renewalsPerYear")[2].GetInt32()));
            Assert.Equal(3, Assert.Single(ahead.GetProperty("owners").EnumerateArray()).GetProperty("certificates").GetInt32());
        });
    }

    /// <summary>Asks as an analyst of this site, whose role goes again afterwards.</summary>
    private async Task SignedInAsync(Lab lab, Func<CoveClient, string, Task> ask)
    {
        var code = await lab.RunAsync(async (_, db) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = lab.Site, SubjectKind = "user", Subject = "demo:ana.west", DisplayName = "Synthetic analyst", Role = Roles.Analyst, CreatedAt = Now });
            await db.SaveChangesAsync();
            return (await db.Sites.FirstAsync(s => s.Id == lab.Site)).Code;
        });
        try { await ask(await fx.SignInAsync("demo:ana.west"), code); }
        finally { await lab.RunAsync((_, db) => db.RoleBindings.Where(r => r.SiteId == lab.Site).ExecuteDeleteAsync()); }
    }

    private sealed record Ending(string Name, double? DaysLeft, double? IssuedForDays, string Seen, string? Step);

    /// <summary>The console's own test reads the same list, so the page and COVE AI cannot drift apart: src/Cove.Web/src/lib/certificates.test.ts.</summary>
    [Fact]
    public async Task The_assistant_counts_certificates_in_the_steps_of_the_certificates_page()
    {
        var lab = await Lab.CreateAsync(fx);
        var cases = JsonSerializer.Deserialize<List<Ending>>(File.ReadAllText(Path.Combine(fx.RepoRoot, "fixtures", "certificates", "time-left.json")), JsonSerializerOptions.Web)!;
        List<object> rows = [];
        foreach (var (c, i) in cases.Select((c, i) => (c, i)))
        {
            var certificate = lab.Certificate(Sha(750_000 + i), c.Name, default);
            // Half a day keeps the count of whole days the same while the test runs.
            certificate.NotAfter = c.DaysLeft is { } left ? Now.AddDays(left + 0.5) : null;
            certificate.NotBefore = c.IssuedForDays is { } days ? certificate.NotAfter!.Value.AddDays(-days) : null;
            rows.Add(certificate);
            if (c.Seen != "no") rows.AddRange(Said(lab, c.Seen == "exportedAfterItsEnd" ? "export" : "scan", certificate.Sha256, c.Name + ".example.test", c.Seen == "before" ? certificate.NotAfter!.Value.AddDays(-4) : Ago(0.1)));
        }
        await lab.AddAsync([.. rows]);
        var facts = await lab.RunAsync(async (sp, db) => await sp.GetRequiredService<AssistantContext>().BuildAsync(new Access
        {
            Subject = "test",
            DisplayName = "Test",
            Kind = "user",
            Provider = "cove",
            Groups = [],
            Sites = [],
            ActiveSite = await db.Sites.FirstAsync(s => s.Id == lab.Site),
            Roles = [Roles.Analyst],
        }, true, new QueryWindow(null, null, Now), default));
        using var json = JsonDocument.Parse(facts.Json);
        var counts = json.RootElement.GetProperty("counts").GetProperty("certificates");
        int Expected(string? step) => cases.Count(c => c.Step == step);
        Assert.Equal((cases.Count, Expected("expired"), Expected("month"), Expected("quarter"), Expected("year"), Expected("later"), Expected("renews"), Expected(null)),
            (N("total"), N("expired"), N("expireWithin30Days"), N("expireIn31To90Days"), N("expireIn91DaysToAYear"), N("expireLater"), N("renewThemselves"), N("noEndDate")));
        // Nobody has to renew those, so they do not stand among the ones that end soonest.
        var soonest = json.RootElement.GetProperty("lists").GetProperty("certificatesBySoonestEnd").GetRawText();
        Assert.All(cases, c => Assert.Equal(c.Step is "expired" or "month" or "quarter" or "year", soonest.Contains($"\"{c.Name}\"", StringComparison.Ordinal)));
        int N(string name) => counts.TryGetProperty(name, out var n) ? n.GetInt32() : -1;
    }

    [Fact]
    public async Task A_past_period_leaves_out_a_scan_that_was_set_aside_and_takes_its_advice_from_the_scan_of_then()
    {
        var lab = await Lab.CreateAsync(fx);
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        var address = new Endpoint { AssetId = server.Id, Hostname = "srv.example.test", Port = 22, Transport = "tcp", Protocol = "SSH", FirstKnownAt = Ago(50) };
        SourceRecordRevision Kept(NormalizedRecord r, string kind, double ingested, bool ambiguous = false) => new() { SourceInstanceId = lab.Source.Id, RecordKind = kind, NativeKey = r.NativeKey, SourceRevision = r.SourceRevision, RevisionMethod = "test", ContentDigest = Guid.NewGuid().ToString("N"), RowLocator = "row", Retained = "extract", ExtractJson = Canonical.Serialize(r), ObservedAt = r.ObservedAt, IngestedAt = Ago(ingested), AmbiguousContent = ambiguous };
        CipherInventoryRecord Listed(string revision, double at, string group) => new() { NativeKey = "ssh/srv/22", SourceRevision = revision, RevisionMethod = "test", ContentDigest = group, RowLocator = "1", ObservedAt = Ago(at), ScanId = revision, PluginId = "p", ParserVersion = "1", FormatStatus = "synthetic", TargetHostname = "srv.example.test", Port = 22, Items = [new InventoryItem(CryptoFunction.KeyEstablishment, group, null, null)], EvidenceState = EvidenceState.Offered, Method = ObservationMethod.Scanner };
        ScanResultRecord Tested(string revision, double at, string version) => new() { NativeKey = "ssh/srv/22", SourceRevision = revision, RevisionMethod = "test", ContentDigest = version, RowLocator = "1", ObservedAt = Ago(at), ScanId = revision, PluginId = "p", ResultKind = ScanResultKinds.PqcNotOffered, Port = 22, EvidenceState = EvidenceState.Tested, Method = ObservationMethod.Scanner, TestContext = $"Read the greeting. The server said: SSH-2.0-OpenSSH_{version}. Methods offered: curve25519-sha256." };
        var (listedNow, testedNow) = (Kept(Listed("2", 0.5, "ffdhe3072"), RecordKinds.CipherInventory, 0.5), Kept(Tested("2", 0.5, "10.0"), RecordKinds.ScanResult, 0.5));
        ScanResult Row(SourceRecordRevision newest, string key) => lab.Known(new ScanResult { NativeKey = key, RecordKind = newest.RecordKind, ScanId = "2", PluginId = "p", ResultKind = newest.RecordKind == RecordKinds.ScanResult ? ScanResultKinds.PqcNotOffered : "inventory", EvidenceState = EvidenceState.Tested, EndpointId = address.Id, AssetId = server.Id, TargetHostname = "srv.example.test", Port = 22, ObservedAt = newest.ObservedAt, CurrentRevisionId = newest.Id });
        var tests = Row(testedNow, "ssh/srv/22");
        tests.TestContext = "Read the greeting. The server said: SSH-2.0-OpenSSH_10.0. Methods offered: curve25519-sha256.";
        var lists = Row(listedNow, "inventory:ssh/srv/22");
        lists.ItemsJson = JsonSerializer.Serialize(new[] { new InventoryItem(CryptoFunction.KeyEstablishment, "ffdhe3072", null, null) }, Canonical.Json);
        await lab.AddAsync(server, address, listedNow, testedNow, tests, lists,
            lab.Known(new ServiceSegment { NativeKey = "g", ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = "Step", InitiatorClientGroup = "clients", TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetHostname = "srv.example.test", TargetPort = 22, TargetTransport = "tcp" }),
            Kept(Tested("1", 5, "8.9"), RecordKinds.ScanResult, 5), Kept(Listed("1", 5, "secp521r1"), RecordKinds.CipherInventory, 5), Kept(Listed("1", 5, "secp384r1"), RecordKinds.CipherInventory, 4.9, ambiguous: true));

        async Task<(string, string)> AtAsync(QueryWindow w) => await lab.RunAsync(async (sp, _) =>
        {
            var list = await sp.GetRequiredService<CbomQueries>().DetailAsync(new CbomRights(true, true, false), "system", lab.Service.Id, w, default);
            var takes = Assert.Single((await sp.GetRequiredService<WhatItTakesQueries>().AddAsync(await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(w, default), default)).Endpoints).Takes!;
            return (string.Join(' ', list!.Assets.Select(a => a.Name).Order(StringComparer.Ordinal)), string.Join(' ', takes.Basis.Select(b => b.Found)));
        });
        Assert.Equal(("ffdhe3072", "OpenSSH_10.0"), await AtAsync(new(null, null, Now)));
        Assert.Equal(("secp521r1", "OpenSSH_8.9"), await AtAsync(new(Ago(6), Ago(4), Now)));
    }

    [Fact]
    public async Task Asking_about_some_server_addresses_gives_the_same_rows_and_reads_no_test_of_the_others()
    {
        var lab = await Lab.CreateAsync(fx);
        var payroll = lab.Known(new SystemRecordEntity { NativeKey = "s2", Name = "Payroll" });
        var pay = lab.Known(new BusinessService { NativeKey = "v2", Name = "Payroll web", SystemId = payroll.Id });
        List<object> rows = [payroll, pay];
        Endpoint Server(BusinessService of, string name, string host, params (string Scan, string Kind)[] tests)
        {
            var asset = lab.Known(new Asset { NativeKey = name, Name = name, SystemId = of.SystemId });
            var address = new Endpoint { AssetId = asset.Id, Hostname = host, Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) };
            rows.AddRange([asset, address, lab.Known(new ServiceSegment { NativeKey = name, ServiceId = of.Id, ServiceNativeKey = of.NativeKey, Name = name, InitiatorClientGroup = "clients", TargetAssetId = asset.Id, TargetAssetNativeKey = name, TargetEndpointId = address.Id, TargetHostname = host, TargetPort = 443, TargetTransport = "tcp" })]);
            rows.AddRange(tests.Select(t => lab.Known(new ScanResult { NativeKey = name + t.Scan, RecordKind = RecordKinds.ScanResult, ScanId = t.Scan, PluginId = "p", ResultKind = t.Kind, EvidenceState = EvidenceState.Tested, EndpointId = address.Id, AssetId = asset.Id, ObservedAt = Ago(1), OfferedGroupsJson = t.Kind == ScanResultKinds.PqcOffered ? "[\"X25519MLKEM768\"]" : null })));
            return address;
        }
        const string yes = ScanResultKinds.PqcOffered, no = ScanResultKinds.PqcNotOffered;
        var (good, bad) = (Server(lab.Service, "web-1", "web.example.test", ("1", yes)), Server(pay, "pay-1", "pay.example.test", ("1", no)));
        // One name in front of two machines of two systems is one row, and its tests disagree.
        var (front, behind) = (Server(lab.Service, "lb-1", "shared.example.test", ("1", yes)), Server(pay, "lb-2", "shared.example.test", ("2", no)));
        Server(lab.Service, "new-1", "new.example.test");
        await lab.AddAsync([.. rows, lab.Certificate(Sha(760_001), "web", Now.AddDays(90)), .. lab.Seen(Sha(760_001), "web.example.test", Ago(1))]);

        Task<List<string>> ReadAsync(Func<CapabilityPlace, bool>? only) => lab.RunAsync(async (sp, _) => (await sp.GetRequiredService<ScopeQueries>().CapabilityAsync(new QueryWindow(null, null, Now), default, only)).Endpoints.Select(e => $"{e.SystemId} {string.Join(' ', e.SystemIds)} {JsonSerializer.Serialize(e)}").ToList());
        var all = await ReadAsync(null);
        Assert.Equal(4, all.Count);
        string Row(string host) => all.Single(r => r.Contains($"\"{host}\"", StringComparison.Ordinal));
        Assert.Equal([Row("web.example.test")], await ReadAsync(p => p.EndpointIds.Contains(good.Id)));
        Assert.Contains("\"conflicting\"", Row("shared.example.test"), StringComparison.Ordinal);
        foreach (var either in new[] { front, behind }) Assert.Equal([Row("shared.example.test")], await ReadAsync(p => p.EndpointIds.Contains(either.Id)));
        // A name that two systems share counts for the system that its row names.
        foreach (var system in new[] { lab.System.Id, payroll.Id })
            Assert.Equal(all.Where(r => r.StartsWith(system.ToString(), StringComparison.Ordinal)), await ReadAsync(p => p.SystemId == system));
        Assert.Empty(await ReadAsync(_ => false));

        // No list at all, so reading the tests of this address would fail.
        await lab.RunAsync((_, db) => db.ScanResults.Where(s => s.EndpointId == bad.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.OfferedGroupsJson, "not read")));
        await Assert.ThrowsAnyAsync<JsonException>(() => ReadAsync(null));
        Assert.Equal([Row("web.example.test")], await ReadAsync(p => p.EndpointIds.Contains(good.Id)));

        // The page of one finding asks about its own server only.
        var step = await lab.RunAsync((_, db) => db.ServiceSegments.Where(g => g.TargetEndpointId == front.Id).Select(g => g.Id).SingleAsync());
        var profile = new PolicyProfile { Key = "p", Name = "Policy", CreatedBy = "test", CreatedAt = Ago(20) };
        var version = new PolicyVersion { ProfileId = profile.Id, Number = 1, Status = "retired", RulesJson = """{"schema":"cove.policy-rules/1","rules":[]}""", RegistryVersion = "1", CreatedBy = "test", CreatedAt = Ago(20) };
        var finding = new Finding { Key = "f", ProfileId = profile.Id, RuleKey = "kx", PolicyFamily = "f", Purpose = CryptoFunction.KeyEstablishment, ServiceId = lab.Service.Id, SegmentId = step, Title = "f", Status = FindingStatus.Open, CurrentResult = AssessmentResult.Fail, FirstDetectedAt = Ago(9), LastAssessedAt = Ago(1) };
        await lab.AddAsync(profile, version, finding, new Assessment { PolicyVersionId = version.Id, RuleKey = "kx", Purpose = finding.Purpose, SubjectKey = "f", FindingId = finding.Id, Result = AssessmentResult.Fail, Reason = "test", SupportingJson = "[]", FailingCount = 1, SampleCount = 1, Trigger = "import", CreatedBy = "test", CreatedAt = Ago(1), WindowFrom = Ago(2), WindowTo = Ago(1), DataCutoff = Ago(1) });
        // Its scans disagree, so nobody knows that the server is one to change.
        Assert.Empty((await lab.RunAsync((sp, _) => sp.GetRequiredService<WorkQueries>().FindingAsync(finding.Id.ToString(), default)))!.Machines!);
    }

    [Fact]
    public async Task The_list_of_build_dependencies_says_when_it_is_cut()
    {
        var lab = await Lab.CreateAsync(fx);
        object Built(int i) => lab.Known(new EvidenceFact { NativeKey = "b" + i, FactKind = FactKinds.BuildDependency, SubjectType = FactSubjects.Product, SubjectKey = "app", Product = "App", Release = "1.0", AttributesJson = "{}", EvidenceState = EvidenceState.Declared });
        await lab.AddAsync(Built(0));
        var code = await lab.RunAsync(async (_, db) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = lab.Site, SubjectKind = "user", Subject = "demo:ana.west", DisplayName = "Synthetic analyst", Role = Roles.Analyst, CreatedAt = Now });
            await db.SaveChangesAsync();
            return (await db.Sites.FirstAsync(s => s.Id == lab.Site)).Code;
        });
        try
        {
            var analyst = await fx.SignInAsync("demo:ana.west");
            Assert.False((await analyst.GetAsync(code, "/api/v1/build-dependencies")).GetProperty("cut").GetBoolean());
            await lab.AddAsync([.. Enumerable.Range(1, PlanningQueries.MaxFacts).Select(Built)]);
            var all = await analyst.GetAsync(code, "/api/v1/build-dependencies");
            Assert.Equal((PlanningQueries.MaxFacts, true), (all.GetProperty("items").GetArrayLength(), all.GetProperty("cut").GetBoolean()));
        }
        finally
        {
            await lab.RunAsync((_, db) => db.RoleBindings.Where(r => r.SiteId == lab.Site).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task Findings_count_the_last_failure_without_reading_the_connections_behind_it_and_the_report_reads_work_items_once()
    {
        var lab = await Lab.CreateAsync(fx);
        var profile = new PolicyProfile { Key = "p", Name = "Policy", CreatedBy = "test", CreatedAt = Ago(20) };
        var version = new PolicyVersion { ProfileId = profile.Id, Number = 1, Status = "retired", RulesJson = """{"schema":"cove.policy-rules/1","rules":[]}""", RegistryVersion = "1", CreatedBy = "test", CreatedAt = Ago(20) };
        var rows = new List<object> { profile, version };
        Finding Finding(string key, DateTimeOffset? floor)
        {
            var finding = new Finding { Key = key, ProfileId = profile.Id, RuleKey = "kx", PolicyFamily = "f", Purpose = CryptoFunction.KeyEstablishment, Title = key, Status = FindingStatus.Assigned, CurrentResult = AssessmentResult.Fail, FirstDetectedAt = Ago(9), LastAssessedAt = Ago(1), EvidenceFloor = floor };
            var item = new WorkItem { Type = "upgrade", Title = key, Status = FindingStatus.Assigned, CreatedBy = "test", CreatedAt = Ago(5), UpdatedAt = Ago(5) };
            rows.AddRange([finding, item, new WorkItemFinding { WorkItemId = item.Id, FindingId = finding.Id, LinkedAt = Ago(5) }]);
            return finding;
        }
        // The list of connections is no list, so reading it at all would fail.
        void Assessed(Finding f, string result, int failing, double made, double windowEnd) => rows.Add(new Assessment { PolicyVersionId = version.Id, RuleKey = "kx", Purpose = f.Purpose, SubjectKey = f.Key, FindingId = f.Id, Result = result, Reason = "test", SupportingJson = "not read here", FailingCount = failing, SampleCount = 9, Trigger = "import", CreatedBy = "test", CreatedAt = Ago(made), WindowFrom = Ago(windowEnd + 1), WindowTo = Ago(windowEnd), DataCutoff = Ago(made) });
        var (plain, changed) = (Finding("plain", null), Finding("changed", Ago(4)));
        Assessed(plain, AssessmentResult.Fail, 3, made: 6, windowEnd: 6);
        Assessed(plain, AssessmentResult.Fail, 5, made: 3, windowEnd: 3);
        Assessed(plain, AssessmentResult.InsufficientEvidence, 0, made: 1, windowEnd: 1);
        // The newest check of the second one is about a window before the recorded change; the one after the change counts.
        Assessed(changed, AssessmentResult.Fail, 7, made: 2, windowEnd: 2);
        Assessed(changed, AssessmentResult.Fail, 9, made: 1, windowEnd: 6);
        Finding("never failed", null);
        await lab.AddAsync([.. rows]);

        var findings = await lab.RunAsync((sp, _) => sp.GetRequiredService<WorkQueries>().FindingsAsync(new FindingFilter(null, null, null, null, null), default));
        Assert.Equal([("changed", 7), ("never failed", 0), ("plain", 5)], findings.Select(f => (f.Title, f.SupportingCount)).Order());

        var report = "";
        var commands = await CommandsAsync("WorkItemEvents", async () => report = await lab.RunAsync(async (sp, _) =>
        {
            var parameters = new ReportParameters(Ago(2), Now, Now, null, null, null, new SortedDictionary<string, string>(StringComparer.Ordinal), new ReportGrant([], []));
            var job = new ReportJob { SiteId = lab.Site, Kind = ReportKinds.OwnerActions, Format = "json", Status = ReportStatus.Running, RequestedBy = "test", CreatedAt = Now };
            return Encoding.UTF8.GetString((await sp.GetRequiredService<ReportGenerator>().GenerateAsync(job, parameters, default)).Content);
        }));
        Assert.Single(commands);
        Assert.Equal(3, JsonDocument.Parse(report).RootElement.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "workItems").GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task A_server_that_a_second_scan_finds_worse_is_listed_and_the_time_before_keeps_its_result()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var all = await fx.SignInAsync("demo:all");
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/connectors", JsonContent.Create(new { code = "worse-scan", name = "Worse scan", adapterKind = "cove.tls-scan", authoritative = false }));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var connector = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        try
        {
            static string Text(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            async Task ScanAsync(string id, bool offered, double daysAgo)
            {
                var at = Text(Ago(daysAgo));
                var file = $$"""{"schema":"cove.tls-scan/1","scanId":"{{id}}","scanner":"COVE TLS scan diver 1","tls":"OpenSSL 3.5.0","range":"10.79.0.0/24","startedAt":"{{at}}","hosts":[{"address":"10.79.0.9","hostname":"worse.example.test","endpoints":[{"port":443,"observedAt":"{{at}}","protocol":"TLSv1.3","groupsAccepted":[{{(offered ? "\"X25519MLKEM768\"," : "")}}"X25519"],"groupsRefused":[{{(offered ? "" : "\"X25519MLKEM768\"")}}]}]}]}""";
                await all.ImportFileAsync("east", "worse-scan", "/upload/scan.json", bytes: Encoding.UTF8.GetBytes(file));
            }
            await ScanAsync("w-1", offered: true, daysAgo: 2);
            await ScanAsync("w-2", offered: false, daysAgo: 0.1);

            var (since, until) = (Text(Ago(1)), Text(DateTimeOffset.UtcNow));
            async Task<JsonElement> ServerAsync(string query) => (await all.GetAsync("east", "/api/v1/capability" + query)).GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("hostname").GetString() == "worse.example.test");
            var before = await ServerAsync($"?from={Text(Ago(5))}&to={since}");
            Assert.Equal(("offered", "nist", Text(Ago(2))), (before.GetProperty("status").GetString(), before.GetProperty("standard").GetString(), Text(before.GetProperty("lastTestedAt").GetDateTimeOffset())));
            var shown = Assert.Single(before.GetProperty("evidence").EnumerateArray());
            Assert.Equal("w-1", shown.GetProperty("scanId").GetString());
            Assert.Contains("w-1", (await all.GetAsync("east", $"/api/v1/evidence/{shown.GetProperty("evidenceId").GetString()}")).GetRawText(), StringComparison.Ordinal);
            Assert.Equal("negative", (await ServerAsync("")).GetProperty("status").GetString());

            var worse = (await all.GetAsync("east", $"/api/v1/changes?since={since}&to={until}")).GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("kind").GetString() == "worseServers");
            Assert.Contains(worse.GetProperty("items").EnumerateArray(), i => i.GetProperty("name").GetString() == "worse.example.test:443");
        }
        finally
        {
            var preview = await admin.GetAsync("east", $"/api/v1/connectors/{connector}/removal");
            await admin.SendAsync(HttpMethod.Post, "east", $"/api/v1/connectors/{connector}/removal", JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
        }
    }

    [Fact]
    public async Task Coverage_and_cryptographic_uses_of_a_past_period_use_the_scan_of_that_period()
    {
        var lab = await Lab.CreateAsync(fx);
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        var run = new ImportRun { SourceInstanceId = lab.Source.Id, Mode = "commit", Status = ImportStatus.Succeeded, AdapterKind = "test", AdapterVersion = "1", RequestedBy = "test", CreatedAt = Ago(9) };
        var address = new Endpoint { AssetId = server.Id, Hostname = "srv", Port = 443, Transport = "tcp", FirstKnownAt = Ago(50) };
        var step = lab.Known(new ServiceSegment { NativeKey = "g", ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = "Step", TargetAssetId = server.Id, TargetAssetNativeKey = "srv", TargetEndpointId = address.Id, TargetTransport = "tcp" });
        await lab.AddAsync(server, address, step, run, new CoverageRequirement { Area = "scanner", FreshnessHours = 72 });
        // The publisher as an import calls it: the second result of the same place overwrites the row of the first.
        async Task PublishAsync(string id, string group, double daysAgo)
        {
            NormalizedRecord[] records =
            [
                new ScanResultRecord { NativeKey = "tls/srv/443", SourceRevision = id, RevisionMethod = "digest", ContentDigest = id, RowLocator = "1", ObservedAt = Ago(daysAgo), ScanId = id, PluginId = "p", ResultKind = ScanResultKinds.PqcOffered, OfferedGroups = ["X25519MLKEM768"], Port = 443, EvidenceState = EvidenceState.Offered, Method = ObservationMethod.Scanner },
                new CipherInventoryRecord { NativeKey = "tls/srv/443", SourceRevision = id, RevisionMethod = "digest", ContentDigest = id, RowLocator = "2", ObservedAt = Ago(daysAgo), ScanId = id, PluginId = "p", ParserVersion = "1", FormatStatus = "synthetic", TargetHostname = "srv", Port = 443, Items = [new InventoryItem(CryptoFunction.KeyEstablishment, group, null, null)], EvidenceState = EvidenceState.Offered, Method = ObservationMethod.Scanner },
            ];
            await lab.RunAsync(async (sp, db) =>
            {
                await sp.GetRequiredService<RecordPublisher>().ApplyChunkAsync(run, lab.Source, [.. records.Select((r, i) => ((long)i, r))], Ago(daysAgo), new RecordPublisher.Result(), default);
                await db.SaveChangesAsync();
                return await db.ScanResults.ExecuteUpdateAsync(u => u.SetProperty(s => s.AssetId, server.Id).SetProperty(s => s.EndpointId, address.Id));
            });
        }
        await PublishAsync("first", "secp521r1", 5);
        await PublishAsync("second", "X448", 0.5);

        var (then, thenKnown, now) = (new QueryWindow(Ago(6), Ago(4), Now), new QueryWindow(null, null, Ago(4)), new QueryWindow(null, null, Now));
        async Task<(string, DateTimeOffset?, string, string)> AtAsync(QueryWindow w) => await lab.RunAsync(async (sp, _) =>
        {
            var system = Assert.Single((await sp.GetRequiredService<ScopeQueries>().CoverageAsync(w, default)).Systems);
            var list = await sp.GetRequiredService<CbomQueries>().DetailAsync(new CbomRights(true, true, false), "system", lab.Service.Id, w, default);
            // The register for auditors reads the same scan as the page.
            Assert.Equal(list!.Assets.Select(a => a.Name).Order(StringComparer.Ordinal), (await sp.GetRequiredService<RegisterQueries>().ProtocolsAsync(w, default)).Offered.Select(o => o.Name).Distinct().Order(StringComparer.Ordinal));
            return (system.Status, Assert.Single(system.Areas).LatestEvidenceAt, string.Join(' ', list!.Assets.Select(a => a.Name).Order(StringComparer.Ordinal)), Assert.Single(await sp.GetRequiredService<InventoryQueries>().CryptoUsesAsync(w, null, null, null, default)).Algorithm);
        });
        Assert.Equal(("full", Ago(5), "X25519MLKEM768 secp521r1", "secp521r1"), await AtAsync(then));
        Assert.Equal(("full", Ago(5), "X25519MLKEM768 secp521r1", "secp521r1"), await AtAsync(thenKnown));
        Assert.Equal(("full", Ago(0.5), "X25519MLKEM768 X448", "X448"), await AtAsync(now));
    }

    [Fact]
    public async Task Software_is_counted_and_filtered_before_any_limit()
    {
        var lab = await Lab.CreateAsync(fx);
        var web = lab.Known(new Asset { NativeKey = "web", Name = "web-01", SystemId = lab.System.Id });
        EvidenceFact Installed(string device, string product, Guid? asset = null) => lab.Known(new EvidenceFact { NativeKey = device + "/" + product, FactKind = FactKinds.SoftwareInstall, SubjectType = FactSubjects.Asset, SubjectKey = device, Product = product, Release = "1.0", AssetId = asset, AttributesJson = "{}", EvidenceState = EvidenceState.Installed });
        await lab.AddAsync(
        [
            web, lab.Known(new ServiceSegment { NativeKey = "g", ServiceId = lab.Service.Id, ServiceNativeKey = "v1", Name = "Clients", TargetAssetId = web.Id, TargetAssetNativeKey = "web", TargetTransport = "tcp" }),
            .. Enumerable.Range(0, 2010).SelectMany(d => Enumerable.Range(0, 10).Select(p => Installed($"app-{d:D5}", $"Product {p}"))),
            Installed("web-01", "Web server", web.Id), Installed("web-01", "product 3", web.Id),
            // The same product on the same device from the inventory of deployments counts the device once.
            lab.Known(new Deployment { NativeKey = "d", AssetNativeKey = "WEB-01", Product = "Web Server", Release = "1.0", EvidenceState = EvidenceState.Declared }),
        ]);
        var (lifecycle, onPath) = await lab.RunAsync(async (sp, _) => (await sp.GetRequiredService<PlanningQueries>().LifecycleAsync(default), await sp.GetRequiredService<PlanningQueries>().InstalledSoftwareAsync(lab.Service.Id, default)));
        Assert.Equal(11, lifecycle.Count);
        var server = lifecycle.Single(l => l.Product.Equals("web server", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((1, true), (server.Devices, server.Deployed));
        Assert.Equal([EvidenceState.Declared, EvidenceState.Installed], server.EvidenceStates);
        Assert.Equal(2011, lifecycle.Single(l => l.Product.Equals("product 3", StringComparison.OrdinalIgnoreCase)).Devices);
        Assert.Equal(["product 3", "Web server"], onPath.Select(i => i.Product));

        // The list of all of it is cut, and says so. The list of one service is not.
        var code = await lab.RunAsync(async (_, db) =>
        {
            db.RoleBindings.Add(new RoleBinding { SiteId = lab.Site, SubjectKind = "user", Subject = "demo:ana.west", DisplayName = "Synthetic analyst", Role = Roles.Analyst, CreatedAt = Now });
            await db.SaveChangesAsync();
            return (await db.Sites.FirstAsync(s => s.Id == lab.Site)).Code;
        });
        var analyst = await fx.SignInAsync("demo:ana.west");
        var all = await analyst.GetAsync(code, "/api/v1/installed-software");
        Assert.Equal((PlanningQueries.MaxFacts, true), (all.GetProperty("items").GetArrayLength(), all.GetProperty("cut").GetBoolean()));
        Assert.False((await analyst.GetAsync(code, $"/api/v1/installed-software?serviceId={lab.Service.Id}")).GetProperty("cut").GetBoolean());
        await lab.RunAsync((_, db) => db.RoleBindings.Where(r => r.SiteId == lab.Site).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task COVE_AI_is_told_when_its_certificate_counts_come_from_a_list_that_was_cut()
    {
        var lab = await Lab.CreateAsync(fx);
        async Task<(int Total, bool Cut)> CountedAsync()
        {
            var facts = await lab.RunAsync(async (sp, db) => await sp.GetRequiredService<AssistantContext>().BuildAsync(
                new Access { Subject = "test", DisplayName = "Test", Kind = "user", Provider = "test", Groups = [], Sites = [], ActiveSite = await db.Sites.FirstAsync(s => s.Id == lab.Site), Roles = [Roles.Analyst] }, false, new QueryWindow(Ago(30), Now, Now), default));
            var certificates = JsonDocument.Parse(facts.Json).RootElement.GetProperty("counts").GetProperty("certificates");
            return (certificates.GetProperty("total").GetInt32(), certificates.GetProperty("onlyThoseClosestToTheirEndDateAreCounted").GetBoolean());
        }
        await lab.AddAsync([.. Enumerable.Range(0, InventoryQueries.MaxRows - 1).Select(i => lab.Certificate(Sha(i), $"c-{i}", Now.AddDays(i)))]);
        Assert.Equal((InventoryQueries.MaxRows - 1, false), await CountedAsync());
        await lab.AddAsync(lab.Certificate(Sha(900_001), "a", Now.AddDays(9000)), lab.Certificate(Sha(900_002), "b", Now.AddDays(9001)));
        Assert.Equal((InventoryQueries.MaxRows, true), await CountedAsync());
    }

    [Fact]
    public async Task Equal_connections_are_counted_in_the_database()
    {
        var lab = await Lab.CreateAsync(fx);
        await lab.AddAsync([.. Enumerable.Range(1, 30).SelectMany(i => lab.Flow(Ago(i / 100.0), CryptoClass.Classical)), .. lab.Flow(Ago(0.5), CryptoClass.Hybrid)]);
        List<CryptoUseDto> uses = [];
        var commands = await CommandsAsync("FlowRevisions", async () => uses = await lab.RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().CryptoUsesAsync(new QueryWindow(Ago(2), Now, Now), null, null, null, default)));
        var classical = uses.Single(u => u.Algorithm == "X25519");
        Assert.Equal((30, Ago(0.3), Ago(0.01), "orders.example.test:443"), (classical.Count, classical.FirstSeen, classical.LastSeen, classical.Peer));
        Assert.Equal(1, uses.Single(u => u.Algorithm == "X25519MLKEM768").Count);
        Assert.Contains(commands, c => c.Contains("GROUP BY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_only_a_removed_connection_saw_decides_nothing()
    {
        var lab = await Lab.CreateAsync(fx);
        var server = lab.Known(new Asset { NativeKey = "srv", Name = "srv-01", SystemId = lab.System.Id });
        var gone = lab.Certificate(Sha(2), "gone", Now.AddDays(9));
        gone.RetiredAt = Now;
        await lab.AddAsync(
        [
            server, new Endpoint { AssetId = server.Id, Hostname = "orders.example.test", Port = 443, Transport = "tcp", FirstKnownAt = Ago(40) }, lab.Certificate(Sha(1), "kept", Now.AddDays(9)), gone,
            .. lab.Flow(Ago(1), CryptoClass.Classical, certificate: Sha(1)), .. lab.Flow(Ago(0.5), CryptoClass.Classical, certificate: Sha(2), process: "gone.exe", retired: Now),
        ]);
        var (evidence, freshness, changes) = await lab.RunAsync(async (sp, _) => (
            await sp.GetRequiredService<ReadQueries>().SystemEvidenceAsync(new QueryWindow(Ago(2), Now, Now), default),
            await sp.GetRequiredService<ReadQueries>().FreshnessAsync(new QueryWindow(Ago(2), Now, Now), default),
            await sp.GetRequiredService<ChangeQueries>().ChangesAsync(Ago(2), Now, Now, true, false, default)));
        Assert.Equal("kept", Assert.Single(Assert.Single(evidence).Certificates).SubjectCommonName);
        Assert.Equal(Ago(1), freshness.LatestObservationAt);
        Assert.Equal("shop.exe", Assert.Single(changes.Groups.Single(g => g.Kind == "programs").Items).Name);
    }

    [Fact]
    public async Task The_service_with_the_most_to_do_is_first_whatever_its_name()
    {
        var lab = await Lab.CreateAsync(fx);
        var zeta = lab.Known(new BusinessService { NativeKey = "zeta", Name = "zeta-payments" });
        await lab.AddAsync([.. Enumerable.Range(0, 800).Select(i => lab.Known(new BusinessService { NativeKey = "n" + i, Name = $"alpha-{i:D4}" })), zeta]);
        await lab.AddAsync(lab.Flow(Ago(1), CryptoClass.Classical, zeta.Id));
        var readiness = await lab.RunAsync((sp, _) => sp.GetRequiredService<ReadQueries>().ReadinessAsync(new QueryWindow(Ago(2), Now, Now), default));
        Assert.Equal(("zeta-payments", 802), (readiness.ServicesNeedingAction[0].Name, readiness.ServicesNeedingAction.Count));
    }
}
