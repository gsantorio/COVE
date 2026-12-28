using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <param name="Hostname">Null when the address has no name and the reader may not see machines.</param>
/// <param name="Now">notQuantumSafe, weaker (still quantum-safe, but no longer with ML-KEM) or notTested.</param>
/// <param name="Offered">The quantum-safe methods of its last test that was better than now.</param>
/// <param name="Since">The first test after that one. Null when none followed.</param>
/// <param name="Offers">Every method the newest test found on offer. Empty when it named none.</param>
public sealed record FellBackServerDto(Guid EndpointId, string? Hostname, int Port, string? SystemName, string Now, DateTimeOffset LastQuantumSafeAt, IReadOnlyList<string> Offered, DateTimeOffset? Since, DateTimeOffset LastTestedAt, IReadOnlyList<string> Offers);
/// <summary>One client and one server. "Before" is its last quantum-safe connection, "now" its newest one.</summary>
/// <param name="Client">The name of the machine. Null when only its address is known, and for a reader who may not see machines.</param>
public sealed record FellBackClientDto(Guid ServiceId, string? ServiceName, string? Hostname, int? Port, Guid? AssetId, string? Client, string? Address, string? Program,
    DateTimeOffset FirstQuantumSafeAt, DateTimeOffset LastQuantumSafeAt, int QuantumSafe, DateTimeOffset ClassicalSince, DateTimeOffset LastClassicalAt, int Classical,
    string? KeyExchangeBefore, string? KeyExchangeNow, string? ReleaseBefore, string? ReleaseNow);
/// <param name="Mixed">Pairs of client and server that used both kinds in the same period. They did not fall back, and are not in the list.</param>
/// <param name="NotTested">Addresses that were quantum-safe when last tested, and have no usable test since.</param>
public sealed record FellBackDto(WindowDto Window, DateTimeOffset TestsFrom, DateTimeOffset ConnectionsFrom, int Servers, IReadOnlyList<FellBackServerDto> ServerList, int Clients, IReadOnlyList<FellBackClientDto> ClientList,
    int Mixed, int NotTested, IReadOnlyList<FellBackServerDto> NotTestedList, bool DetailHidden);

/// <summary>What was quantum-safe and is not now: server addresses by their tests, and clients by their connections. It never says why.</summary>
public sealed class FellBackQueries(CoveDbContext db, ScopeQueries scope)
{
    /// <summary>How far back connections are read. A site has millions of them.</summary>
    public const int ConnectionDays = 90;
    /// <summary>How far back tests are read.</summary>
    public const int TestDays = 365;
    public const int Limit = 50;

    /// <param name="serviceId">Only what concerns this service. Null for the whole site.</param>
    /// <returns>Null when the site has no such service.</returns>
    public async Task<FellBackDto?> ReadAsync(Guid? serviceId, QueryWindow w, bool detail, CancellationToken ct)
    {
        if (serviceId is { } id && !await db.Services.AnyAsync(s => s.Id == id, ct)) return null;
        var end = w.To is { } to && to < w.AsOf ? to : w.AsOf;
        // The start of the page's window is left out on purpose: a day of connections cannot show what was there before it.
        var (tests, connections) = (Back(end, TestDays), Back(end, ConnectionDays));
        var (fell, untested) = await ServersAsync(serviceId, w, tests, end, detail, ct);
        var (clients, total, mixed) = await ClientsAsync(serviceId, connections, end, w.AsOf, detail, ct);
        return new(new WindowDto(w.From, w.To, w.AsOf), tests, connections, fell.Count, [.. fell.Take(Limit)], total, clients, mixed, untested.Count, [.. untested.Take(Limit)], !detail);
    }

    private static DateTimeOffset Back(DateTimeOffset end, int days) => end - DateTimeOffset.MinValue > TimeSpan.FromDays(days) ? end.AddDays(-days) : DateTimeOffset.MinValue;

    /// <summary>One result of a test. A long run of equal results of one scan is its first and its last.</summary>
    private sealed record TestRow(Guid Address, Guid Source, DateTimeOffset At, string Kind, string Groups)
    {
        public IReadOnlyList<string> Offers { get; } = JsonSerializer.Deserialize<List<string>>(Groups) ?? [];
        /// <summary>As the Systems page judges it: 2 for ML-KEM, 1 for another quantum-safe hybrid, 0 for neither, a withdrawn draft included.</summary>
        public int Level => Kind != Domain.Normalized.ScanResultKinds.PqcOffered ? 0 : ScopeQueries.StandardOf(Offers) switch { "nist" => 2, "obsolete" => 0, _ => 1 };
    }

    private async Task<(List<FellBackServerDto> Fell, List<FellBackServerDto> Untested)> ServersAsync(Guid? serviceId, QueryWindow w, DateTimeOffset from, DateTimeOffset end, bool detail, CancellationToken ct)
    {
        HashSet<Guid>? own = serviceId is { } id ? [.. await db.ServiceSegments.AsNoTracking().Where(g => g.ServiceId == id && g.RetiredAt == null && g.TargetEndpointId != null).Select(g => g.TargetEndpointId!.Value).ToListAsync(ct)] : null;
        if (own is { Count: 0 }) return ([], []);
        // What is at its best now did not fall back, so its history is not read.
        var candidates = (await scope.CapabilityAsync(w, ct, own is null ? null : place => place.EndpointIds.Overlaps(own))).Endpoints.Where(e => e is not { Status: "offered", Standard: "nist" }).ToList();
        if (candidates.Count == 0) return ([], []);
        var tests = (await TestsAsync(candidates, from, end, w.AsOf, ct)).ToLookup(t => t.Address);

        var (fell, untested) = (new List<FellBackServerDto>(), new List<FellBackServerDto>());
        foreach (var e in candidates)
        {
            // Results of one moment that contradict each other say nothing about the server.
            var usable = tests[e.EndpointId].GroupBy(t => t.At).Where(g => g.Select(t => t.Level).Distinct().Count() == 1).OrderBy(g => g.Key).SelectMany(g => g).ToList();
            if (usable.Count == 0) continue;
            var newest = usable[^1];
            FellBackServerDto Row(string now, TestRow best, DateTimeOffset? since) => new(e.EndpointId, e.Hostname ?? (detail ? e.AssetName : null), e.Port, e.SystemName, now, best.At,
                [.. best.Offers.Where(g => AlgorithmRegistry.IsPqSelection(AlgorithmRegistry.ClassifyGroup(g).Classification)).Distinct(StringComparer.OrdinalIgnoreCase)], since, newest.At, [.. newest.Offers.Distinct(StringComparer.OrdinalIgnoreCase)]);
            if (usable.LastOrDefault(t => t.Level > newest.Level) is { } before)
            {
                // A scan that never found it, before and after another one did, disagrees with that one. The server need not have changed.
                var same = usable.Where(t => t.Source == newest.Source).ToList();
                if (same.Exists(t => t.At < before.At) && !same.Exists(t => t.Level > newest.Level)) continue;
                fell.Add(Row(newest.Level == 0 ? "notQuantumSafe" : "weaker", before, usable.First(t => t.At > before.At).At));
            }
            else if (newest.Level > 0 && e.Status is "untested" or "conflicting") untested.Add(Row("notTested", newest, null));
        }
        return ([.. fell.OrderByDescending(s => s.Since).ThenBy(s => s.Hostname, StringComparer.Ordinal).ThenBy(s => s.Port)], [.. untested.OrderByDescending(s => s.LastQuantumSafeAt).ThenBy(s => s.Hostname, StringComparer.Ordinal).ThenBy(s => s.Port)]);
    }

    /// <summary>
    /// The results on record of the addresses that any of them ever called quantum-safe, without the equal ones in the middle of a run.
    /// The history is found by the key of each scan, and the database reads the results out of it, so no whole record travels.
    /// </summary>
    private Task<List<TestRow>> TestsAsync(IReadOnlyList<EndpointCapabilityDto> of, DateTimeOffset from, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        var pairs = of.SelectMany(e => e.EndpointIds.Select(id => (id, e.EndpointId))).ToList();
        var (ids, addresses) = (pairs.Select(p => p.id).ToArray(), pairs.Select(p => p.EndpointId).ToArray());
        return db.Database.SqlQuery<TestRow>($"""
            WITH "Scans" AS MATERIALIZED (
                SELECT w."Address", s."Id", s."SourceInstanceId", s."NativeKey"
                FROM unnest({ids}, {addresses}) AS w("Endpoint", "Address")
                JOIN "ScanResults" AS s ON s."SiteId" = {db.CurrentSiteId} AND s."EndpointId" = w."Endpoint" AND s."RecordKind" = 'scanResult' AND s."RetiredAt" IS NULL AND s."FirstKnownAt" <= {asOf}),
            "Once" AS MATERIALIZED (
                SELECT DISTINCT s."Address" FROM "Scans" AS s WHERE EXISTS (
                    SELECT 1 FROM "SourceRecordRevisions" AS r
                    WHERE r."SiteId" = {db.CurrentSiteId} AND r."SourceInstanceId" = s."SourceInstanceId" AND r."RecordKind" = 'scanResult' AND r."NativeKey" = s."NativeKey"
                        AND r."ObservedAt" >= {from} AND r."ObservedAt" < {end} AND r."IngestedAt" <= {asOf} AND r."ExtractJson" COLLATE "C" LIKE '%"pqcOffered"%')),
            "Read" AS (
                SELECT s."Address", s."Id", s."SourceInstanceId" AS "Source", r."ObservedAt" AS "At", x."j" ->> 'resultKind' AS "Kind", COALESCE(x."j" ->> 'offeredGroups', '[]') AS "Groups"
                FROM "Scans" AS s JOIN "Once" AS o ON o."Address" = s."Address"
                JOIN "SourceRecordRevisions" AS r ON r."SiteId" = {db.CurrentSiteId} AND r."SourceInstanceId" = s."SourceInstanceId" AND r."RecordKind" = 'scanResult' AND r."NativeKey" = s."NativeKey"
                    AND r."ObservedAt" >= {from} AND r."ObservedAt" < {end} AND r."IngestedAt" <= {asOf} AND NOT r."AmbiguousContent"
                CROSS JOIN LATERAL (SELECT r."ExtractJson"::jsonb AS "j") AS x
                WHERE x."j" ->> 'resultKind' IN ('pqcOffered', 'pqcNotOffered') AND COALESCE(x."j" ->> 'state', '') <> 'mitigated'),
            "Runs" AS (
                SELECT t.*, lag(t."Kind" || t."Groups") OVER k AS "Before", lead(t."Kind" || t."Groups") OVER k AS "After" FROM "Read" AS t WINDOW k AS (PARTITION BY t."Id" ORDER BY t."At"))
            SELECT "Address", "Source", "At", "Kind", "Groups" FROM "Runs"
            WHERE "Before" IS DISTINCT FROM "Kind" || "Groups" OR "After" IS DISTINCT FROM "Kind" || "Groups"
            """).ToListAsync(ct);
    }

    /// <summary>A pair of client and server with both kinds of connection. <paramref name="Fell"/> and <paramref name="Mixed"/> count all such pairs, and are the same in every row.</summary>
    public sealed record PairRow(Guid ServiceId, Guid? EndpointId, string? Host, int? Port, string Client, string Program, bool FellBack, DateTimeOffset FirstSafe, DateTimeOffset LastSafe, int Safe,
        DateTimeOffset? Since, DateTimeOffset? LastClassical, int Classical, string? GroupBefore, string? GroupNow, string? ReleaseBefore, string? ReleaseNow, int Fell, int Mixed);

    /// <summary>
    /// Reads the connections of the window by the index on their time and groups them by client, server and program; the pairs are told
    /// apart in the groups. What each connection says today is enough to leave out, first, every machine and server that only ever had
    /// one kind; one with a later revision may have said something else at the cutoff, so it stays in. A classical connection between two quantum-safe ones makes a pair mixed, and so does a client that was
    /// classical, tried the other for less than a day and is classical again. OpenSSH's log is left out: it names only the clients that are
    /// not quantum-safe, so it cannot show that one stopped.
    /// </summary>
    public IQueryable<PairRow> Pairs(Guid? serviceId, DateTimeOffset from, DateTimeOffset end, DateTimeOffset asOf) => db.Database.SqlQuery<PairRow>($"""
        WITH "Maybe" AS MATERIALIZED (
            SELECT f."ServiceId", COALESCE(f."EndpointId", f."ServiceId") AS "At", COALESCE(f."ClientAssetId"::text, f."Computer") AS "By"
            FROM "Flows" AS f
            WHERE f."SiteId" = {db.CurrentSiteId} AND f."RetiredAt" IS NULL AND f."ObservedAt" >= {from} AND f."ServiceId" IS NOT NULL AND ({serviceId}::uuid IS NULL OR f."ServiceId" = {serviceId}::uuid)
            GROUP BY 1, 2, 3
            HAVING bool_or(f."RevisionCount" > 1 OR f."Classification" IS NULL OR f."Classification" IN ({CryptoClass.Hybrid}, {CryptoClass.PostQuantum}))
                AND bool_or(f."RevisionCount" > 1 OR f."Classification" IS NULL OR f."Classification" = {CryptoClass.Classical})),
        "Seen" AS MATERIALIZED (
            SELECT f."ServiceId", f."EndpointId",
                CASE WHEN f."EndpointId" IS NULL THEN lower(COALESCE(r."Sni", r."DestinationAddress", '')) || '|' || COALESCE(r."DestinationPort", 0) ELSE f."EndpointId"::text END AS "Server",
                CASE WHEN f."ClientAssetId" IS NOT NULL THEN 'asset:' || f."ClientAssetId"
                    WHEN r."ObservedRole" <> {ObservedRole.Server} AND NOT starts_with(f."Computer" COLLATE "C", {LoggedBy.Zeek}) AND NOT starts_with(f."Computer" COLLATE "C", {LoggedBy.CloudTrail}) THEN 'computer:' || lower(f."Computer")
                    ELSE 'address:' || lower(r."SourceAddress") END AS "Client",
                CASE WHEN r."ObservedRole" = {ObservedRole.Server} THEN '' ELSE COALESCE(r."ProcessName", '') END AS "Program",
                COALESCE(r."Sni", r."DestinationAddress") AS "Host", r."DestinationPort" AS "Port", r."ObservedAt" AS "At", r."Classification" <> {CryptoClass.Classical} AS "Safe",
                COALESCE(r."SelectedGroup", r."SelectedGroupId") AS "Group", f."ClientRelease" AS "Release"
            FROM "Maybe" AS m
            JOIN "Flows" AS f ON f."ServiceId" = m."ServiceId" AND COALESCE(f."EndpointId", f."ServiceId") = m."At" AND COALESCE(f."ClientAssetId"::text, f."Computer") = m."By"
            CROSS JOIN LATERAL (
                SELECT x.* FROM "FlowRevisions" AS x WHERE x."SiteId" = f."SiteId" AND x."FlowId" = f."Id" AND x."IngestedAt" <= {asOf}
                ORDER BY x."RevisionOrder" DESC, x."IngestedAt" DESC LIMIT 1) AS r
            WHERE f."SiteId" = {db.CurrentSiteId} AND f."RetiredAt" IS NULL AND f."ObservedAt" >= {from} AND f."FirstIngestedAt" <= {asOf} AND f."ServiceId" IS NOT NULL
                AND ({serviceId}::uuid IS NULL OR f."ServiceId" = {serviceId}::uuid)
                AND r."ObservedAt" >= {from} AND r."ObservedAt" < {end} AND r."HandshakeCompletion" <> {HandshakeCompletion.Failed}
                AND r."Classification" IN ({CryptoClass.Hybrid}, {CryptoClass.PostQuantum}, {CryptoClass.Classical})
                AND NOT starts_with(f."Computer" COLLATE "C", {LoggedBy.Sshd})),
        "Both" AS (
            SELECT "ServiceId", "Server", "Client", "Program", min("At") FILTER (WHERE "Safe") AS "FirstSafe", max("At") FILTER (WHERE "Safe") AS "LastSafe"
            FROM "Seen" WHERE "Client" IS NOT NULL GROUP BY "ServiceId", "Server", "Client", "Program" HAVING bool_or("Safe") AND NOT bool_and("Safe")),
        "Pairs" AS (
            SELECT s."ServiceId", s."EndpointId", s."Server", max(s."Host") AS "Host", max(s."Port") AS "Port", s."Client", s."Program", b."FirstSafe", b."LastSafe", (count(*) FILTER (WHERE s."Safe"))::int AS "Safe",
                min(s."At") FILTER (WHERE NOT s."Safe" AND s."At" > b."LastSafe") AS "Since", max(s."At") FILTER (WHERE NOT s."Safe") AS "LastClassical",
                (count(*) FILTER (WHERE NOT s."Safe" AND s."At" > b."LastSafe"))::int AS "Classical",
                bool_or(NOT s."Safe" AND s."At" BETWEEN b."FirstSafe" AND b."LastSafe") OR (bool_or(NOT s."Safe" AND s."At" < b."FirstSafe") AND max(s."At") > b."LastSafe" AND b."LastSafe" - b."FirstSafe" < interval '1 day') AS "IsMixed",
                (array_agg(s."Group" ORDER BY s."At" DESC) FILTER (WHERE s."Safe"))[1] AS "GroupBefore", (array_agg(s."Group" ORDER BY s."At" DESC) FILTER (WHERE NOT s."Safe"))[1] AS "GroupNow",
                (array_agg(s."Release" ORDER BY s."At" DESC) FILTER (WHERE s."Safe"))[1] AS "ReleaseBefore", (array_agg(s."Release" ORDER BY s."At" DESC) FILTER (WHERE NOT s."Safe"))[1] AS "ReleaseNow"
            FROM "Seen" AS s JOIN "Both" AS b ON b."ServiceId" = s."ServiceId" AND b."Server" = s."Server" AND b."Client" = s."Client" AND b."Program" = s."Program"
            GROUP BY s."ServiceId", s."EndpointId", s."Server", s."Client", s."Program", b."FirstSafe", b."LastSafe")
        SELECT p."ServiceId", p."EndpointId", p."Host", p."Port", p."Client", p."Program", NOT p."IsMixed" AS "FellBack", p."FirstSafe", p."LastSafe", p."Safe", p."Since", p."LastClassical", p."Classical",
            p."GroupBefore", p."GroupNow", p."ReleaseBefore", p."ReleaseNow", (count(*) FILTER (WHERE NOT p."IsMixed") OVER ())::int AS "Fell", (count(*) FILTER (WHERE p."IsMixed") OVER ())::int AS "Mixed"
        FROM "Pairs" AS p WHERE p."IsMixed" OR p."Since" IS NOT NULL
        ORDER BY p."IsMixed", p."Since" DESC NULLS LAST, p."Server", p."Client", p."Program" LIMIT {Limit}
        """);

    private async Task<(IReadOnlyList<FellBackClientDto> List, int Total, int Mixed)> ClientsAsync(Guid? serviceId, DateTimeOffset from, DateTimeOffset end, DateTimeOffset asOf, bool detail, CancellationToken ct)
    {
        var rows = await Pairs(serviceId, from, end, asOf).ToListAsync(ct);
        if (rows.Count == 0) return ([], 0, 0);
        var (total, mixed) = (rows[0].Fell, rows[0].Mixed);
        rows.RemoveAll(r => !r.FellBack);

        var services = rows.Select(r => r.ServiceId).Distinct().ToList();
        var named = await (from s in db.Services.AsNoTracking()
                           where services.Contains(s.Id)
                           join y in db.Systems.AsNoTracking() on s.SystemId equals y.Id into jy
                           from y in jy.DefaultIfEmpty()
                           select new { s.Id, s.Name, Outside = y != null && y.SystemClass == Pipeline.TrafficDiscovery.OutsideClass }).ToDictionaryAsync(s => s.Id, ct);
        var endpointIds = rows.Where(r => r.EndpointId != null).Select(r => r.EndpointId!.Value).Distinct().ToList();
        // The address that clients connect to is on the Systems page of every role. Any other is mostly the name of a machine.
        var endpoints = await db.Endpoints.AsNoTracking().Where(e => endpointIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Hostname, e.Port, Facing = db.ServiceSegments.Any(g => g.TargetEndpointId == e.Id && g.RetiredAt == null && g.InitiatorClientGroup != null) }).ToDictionaryAsync(e => e.Id, ct);
        static string? After(string client, string kind) => client.StartsWith(kind, StringComparison.Ordinal) ? client[kind.Length..] : null;
        var owners = await ReadQueries.OwnersOfAsync(db, [.. rows.Select(r => After(r.Client, "address:")).OfType<string>().Distinct()], ct);
        Guid? Asset(PairRow r) => After(r.Client, "asset:") is { } id ? Guid.Parse(id) : After(r.Client, "address:") is { } address && owners[address].Take(2).ToList() is [var one] ? one : null;
        var assetIds = rows.Select(Asset).OfType<Guid>().Distinct().ToList();
        var machines = !detail ? [] : await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Name }).ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        return ([.. rows.Select(r =>
        {
            var service = named.GetValueOrDefault(r.ServiceId);
            var at = r.EndpointId is { } id ? endpoints.GetValueOrDefault(id) : null;
            var asset = Asset(r);
            var shown = detail || (at is { Facing: true, Hostname: not null } && service is not { Outside: true });
            return new FellBackClientDto(r.ServiceId, detail || service is not { Outside: true } ? service?.Name : null, shown ? at?.Hostname ?? r.Host : null, at?.Port ?? r.Port, detail ? asset : null,
                detail ? (asset is { } a ? machines.GetValueOrDefault(a) : After(r.Client, "computer:")) : null, detail ? After(r.Client, "address:") : null, detail && r.Program.Length > 0 ? r.Program : null,
                r.FirstSafe, r.LastSafe, r.Safe, r.Since!.Value, r.LastClassical!.Value, r.Classical, r.GroupBefore, r.GroupNow, detail ? r.ReleaseBefore : ClientRelease.For(r.ReleaseBefore, r.Program), detail ? r.ReleaseNow : ClientRelease.For(r.ReleaseNow, r.Program));
        })], total, mixed);
    }
}
