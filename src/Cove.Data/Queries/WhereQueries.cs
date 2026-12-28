using System.Text.Json;
using Cove.Connectors.Adcs;
using Cove.Connectors.CodeScan;
using Cove.Connectors.TlsScan;
using Cove.Data.Certificates;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record WhereSystemDto(string Name, string? Owner);
/// <summary>One place, for one evidence state. The same place known in two ways is two rows.</summary>
/// <param name="Id">The code review, the bill or the certificate, for a link. Null where the place has no page of its own.</param>
/// <param name="Uses">How it is used, by the names the source gave. At most <see cref="WhereQueries.MaxUses"/>.</param>
/// <param name="Stated">False: of the same kind, and the source does not say which one.</param>
/// <param name="Count">How many of the group's unit this row stands for.</param>
public sealed record WhereItemDto(Guid? Id, string Name, string? Detail, IReadOnlyList<string> Uses, bool Stated, int Count, string EvidenceState, DateTimeOffset? LastSeen, IReadOnlyList<WhereSystemDto> Systems);
public sealed record WhereStateDto(string EvidenceState, int Count, int NotStated);
/// <param name="Status">One of <see cref="WhereStatus"/>.</param>
/// <param name="Reason">Why nothing was looked at. When something was: which records could not have shown the subject, or null.</param>
/// <param name="Count">What names the subject. What only may be it is in <paramref name="NotStated"/>.</param>
/// <param name="Places">All rows. The items can be fewer.</param>
/// <param name="Owners">The owners of the systems behind all rows, each once.</param>
/// <param name="NotPlaced">Rows that no system of the inventory is known for.</param>
/// <param name="Cut">More is on record than was read, so the numbers are too low.</param>
/// <param name="NamesHidden">The reader's role sees the numbers and no single record.</param>
public sealed record WhereGroupDto(string Key, string Status, string? Reason, int Count, int NotStated, IReadOnlyList<WhereStateDto> States, int Places, int Systems, IReadOnlyList<string> Owners, int NotPlaced,
    IReadOnlyList<WhereItemDto> Items, bool Cut, bool NamesHidden);
public sealed record WhereSubjectDto(string Kind, string Name, IReadOnlyList<string> Aliases);
public sealed record WhereDto(string Asked, WhereSubjectDto Subject, WindowDto Window, IReadOnlyList<WhereGroupDto> Groups);

public static class WhereStatus
{
    public const string Looked = "looked";
    /// <summary>The reader's role may not see this kind of record.</summary>
    public const string NoPermission = "noPermission";
    /// <summary>Nothing of this kind was ever brought into the site.</summary>
    public const string NoSource = "noSource";
    /// <summary>Records of this kind do not say it, or none was found and some of those on record could not have shown it.</summary>
    public const string CannotTell = "cannotTell";
}

public static class WhereGroup
{
    public const string Servers = "servers";
    public const string Traffic = "traffic";
    public const string Certificates = "certificates";
    public const string Code = "code";
    public const string Products = "products";
    public const string Keys = "keys";
    public const string Tunnels = "tunnels";
    public const string Identity = "identity";
    public const string Software = "software";
    public static readonly IReadOnlyList<string> All = [Servers, Traffic, Certificates, Code, Products, Keys, Tunnels, Identity, Software];
}

/// <summary>What the caller may read. The API works it out from the roles, by the permission the page of each group needs.</summary>
/// <param name="Plan">Numbers about stored data and keys. Their names need <paramref name="Detail"/> too, as on the page.</param>
public sealed record WhereRights(bool Detail, bool Certificates, bool Code, bool Plan);

/// <summary>
/// "Where do we use X?" One question over everything the site holds. Nothing is stored and nothing is promoted: each row keeps the state of its
/// evidence, and a group that was not looked at says so instead of counting zero. Rows are counted in the database by the few names they hold,
/// and the names are judged here.
/// </summary>
public sealed class WhereQueries(CoveDbContext db, InventoryQueries inventory, CbomQueries cboms, TunnelQueries tunnels, TimeProvider clock)
{
    public const int MaxUses = 5;
    /// <summary>The most records of one kind that are read by themselves and not counted in the database.</summary>
    private const int MaxRead = 5000;

    private sealed record Row(string Name, string? Detail, IEnumerable<string> Uses, bool Stated, int Count, string State, DateTimeOffset? Last, IEnumerable<Guid> Systems, Guid? Id = null);
    /// <param name="Gap">Which records could not have shown the subject. With no row at all it is the answer: nothing found there is no zero.</param>
    private sealed record Found(List<Row> Rows, bool Any, bool Cut = false, string? Gap = null);

    /// <summary>What the systems of the site are called and who owns them, and what leads to a system.</summary>
    private sealed record Places(Dictionary<Guid, WhereSystemDto> Systems, Dictionary<Guid, Guid> OfService, Dictionary<Guid, Guid> OfAsset)
    {
        public IEnumerable<Guid> Service(Guid? id) => id is { } s && OfService.TryGetValue(s, out var system) ? [system] : [];
        public IEnumerable<Guid> Asset(Guid? id) => id is { } a && OfAsset.TryGetValue(a, out var system) ? [system] : [];
    }

    /// <param name="most">The most items of each group. The numbers always count all.</param>
    /// <param name="group">With one, only this group is worked out.</param>
    public async Task<WhereDto> ReadAsync(string asked, WhereRights rights, QueryWindow w, int most, string? group, CancellationToken ct)
    {
        var subject = CryptoSubject.Read(asked);
        var places = await PlacesAsync(ct);
        var addresses = rights.Detail && subject.Kind != CryptoSubject.Text || rights is { Detail: true, Certificates: true } ? await cboms.AddressesAsync(ct) : default;
        var groups = new List<WhereGroupDto>();
        foreach (var key in WhereGroup.All.Where(k => group is null || k == group))
        {
            var allowed = key switch { WhereGroup.Certificates => rights.Certificates, WhereGroup.Code => rights.Code, WhereGroup.Keys => rights.Plan, _ => rights.Detail };
            // Said before the permission, because it holds for everybody.
            if (CannotTell(key, subject.Kind) is { } why) groups.Add(Empty(key, WhereStatus.CannotTell, why));
            else if (!allowed) groups.Add(Empty(key, WhereStatus.NoPermission, "Your role does not show " + What(key) + "."));
            else
            {
                var found = key switch
                {
                    WhereGroup.Servers => await ServersAsync(subject, w, places, addresses.ByEndpoint!, ct),
                    WhereGroup.Traffic => await TrafficAsync(subject, w, places, ct),
                    WhereGroup.Certificates => await CertificatesAsync(subject, w, places, addresses.ByAddress, rights.Detail, ct),
                    WhereGroup.Code => await CodeAsync(subject, ct),
                    WhereGroup.Products => await ProductsAsync(subject, places, ct),
                    WhereGroup.Keys => await KeysAsync(subject, places, ct),
                    WhereGroup.Tunnels => await TunnelsAsync(subject, ct),
                    WhereGroup.Identity => await IdentityAsync(subject, w, places, ct),
                    _ => await SoftwareAsync(subject, places, ct),
                };
                groups.Add(!found.Any ? Empty(key, WhereStatus.NoSource, NoSource(key))
                    : found is { Rows.Count: 0, Gap: { } gap } ? Empty(key, WhereStatus.CannotTell, gap)
                    : Group(key, found, places, most, key == WhereGroup.Keys && !rights.Detail));
            }
        }
        return new(asked, new(subject.Kind, subject.Name, subject.Aliases), new WindowDto(w.From, w.To, w.AsOf), groups);
    }

    private static WhereGroupDto Empty(string key, string status, string reason) => new(key, status, reason, 0, 0, [], 0, 0, [], 0, [], false, false);

    /// <summary>What records of this kind cannot answer, however many there are.</summary>
    private static string? CannotTell(string group, string kind) => (group, kind) switch
    {
        (WhereGroup.Software, not CryptoSubject.Text) => "A list of installed software does not say which algorithms or protocols a program uses.",
        (WhereGroup.Servers or WhereGroup.Traffic or WhereGroup.Tunnels, CryptoSubject.Text) => "What " + What(group) + " shows does not name the library or the authority behind it.",
        (WhereGroup.Keys or WhereGroup.Identity, CryptoSubject.Text) => "Records of " + What(group) + " do not name a library or an authority.",
        (WhereGroup.Certificates or WhereGroup.Keys or WhereGroup.Identity, CryptoSubject.Protocol) => "Records of " + What(group) + " do not name a protocol version.",
        _ => null,
    };

    private static string What(string group) => group switch
    {
        WhereGroup.Servers => "a server test",
        WhereGroup.Traffic => "a connection",
        WhereGroup.Certificates => "certificates",
        WhereGroup.Code => "code reviews",
        WhereGroup.Products => "bills of materials and suppliers",
        WhereGroup.Keys => "stored data, signing and keys",
        WhereGroup.Tunnels => "a VPN tunnel",
        WhereGroup.Identity => "sign-in and domain signatures",
        _ => "installed software",
    };

    private static string NoSource(string group) => group switch
    {
        WhereGroup.Servers => "No server was tested in this site.",
        WhereGroup.Traffic => "No connection was seen in this time window.",
        WhereGroup.Certificates => "No certificate is on record in this site.",
        WhereGroup.Code => "No source code was reviewed in this site.",
        WhereGroup.Products => "No bill of materials with cryptography and no supplier statement is on record in this site.",
        WhereGroup.Keys => "Nobody stated how stored data is protected, and no key list was uploaded.",
        WhereGroup.Tunnels => "No VPN tunnel was brought in.",
        WhereGroup.Identity => "No sign-in or domain file was uploaded.",
        _ => "No list of installed software is on record in this site.",
    };

    private static WhereGroupDto Group(string key, Found found, Places places, int most, bool numbersOnly)
    {
        var rows = found.Rows;
        WhereSystemDto? System(Guid id) => places.Systems.GetValueOrDefault(id);
        var systems = rows.SelectMany(r => r.Systems).Distinct().Select(System).OfType<WhereSystemDto>().ToList();
        var ordered = rows.OrderByDescending(r => r.Stated).ThenByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.State, StringComparer.Ordinal).ThenBy(r => r.Id);
        return new(key, WhereStatus.Looked, found.Gap, rows.Where(r => r.Stated).Sum(r => r.Count), rows.Where(r => !r.Stated).Sum(r => r.Count),
            [.. rows.GroupBy(r => r.State).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new WhereStateDto(g.Key, g.Where(r => r.Stated).Sum(r => r.Count), g.Where(r => !r.Stated).Sum(r => r.Count)))],
            rows.Count, systems.Count, numbersOnly ? [] : [.. systems.Select(s => s.Owner).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
            rows.Count(r => !r.Systems.Any(s => places.Systems.ContainsKey(s))),
            numbersOnly ? [] : [.. ordered.Take(most).Select(r => new WhereItemDto(r.Id, r.Name, r.Detail, [.. r.Uses.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(MaxUses)], r.Stated, r.Count, r.State, r.Last,
                [.. r.Systems.Distinct().Select(System).OfType<WhereSystemDto>().OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)]))],
            found.Cut, numbersOnly);
    }

    private async Task<Places> PlacesAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var systems = await db.Systems.AsNoTracking().Where(s => s.RetiredAt == null).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var owners = (await db.OwnerAssignments.AsNoTracking().Where(o => o.SubjectKind == "system" && o.Responsibility == "service" && (o.EffectiveTo == null || o.EffectiveTo > now))
            .Select(o => new { o.SubjectId, Name = o.OwnerName ?? o.OwnerReference, o.EffectiveFrom }).ToListAsync(ct)).GroupBy(o => o.SubjectId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.EffectiveFrom).First().Name);
        var services = await db.Services.AsNoTracking().Where(s => s.SystemId != null).Select(s => new { s.Id, System = s.SystemId!.Value }).ToDictionaryAsync(s => s.Id, s => s.System, ct);
        var assets = await db.Assets.AsNoTracking().Where(a => a.SystemId != null).Select(a => new { a.Id, System = a.SystemId!.Value }).ToDictionaryAsync(a => a.Id, a => a.System, ct);
        return new(systems.ToDictionary(s => s.Id, s => new WhereSystemDto(s.Name, owners.GetValueOrDefault(s.Id))), services, assets);
    }

    private static string At(string? host, int? port) => (host ?? "Address not reported") + (port is null ? "" : ":" + port.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static List<T> Listed<T>(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, Canonical.Json) ?? [];

    /// <summary>A place that names the subject once is not also listed as one that may use it.</summary>
    private static IEnumerable<T> NamedFirst<T, TKey>(IEnumerable<T> all, Func<T, TKey> key, Func<T, UseMatch> match) =>
        all.GroupBy(key).SelectMany(g => g.GroupBy(match).OrderByDescending(m => m.Key).First());

    // ---------- Servers ----------

    /// <summary>One result of a test, with the texts it is stored as. The database reads them out of the record, so no whole record travels.</summary>
    private sealed class Scan
    {
        public Guid? Endpoint { get; init; }
        public Guid? Asset { get; init; }
        public string? Host { get; init; }
        public int? Port { get; init; }
        /// <summary>The address in one spelling: one server can have the results of several checks.</summary>
        public required string Address { get; init; }
        public required string State { get; init; }
        public DateTimeOffset? At { get; init; }
        public string? Groups { get; init; }
        public string? Items { get; init; }
        /// <summary>The start of the version a test handshake ended on.</summary>
        public string? Service { get; init; }
        /// <summary>The groups the test has a result for, accepted or refused.</summary>
        public string? Tried { get; init; }
        /// <summary>An SSH server sends its whole list, so what is not on it is not accepted.</summary>
        public bool Ssh { get; init; }
    }

    private const string ServiceMark = "\"service\":\"";
    private static string? Service(string? json) => json?.IndexOf(ServiceMark, StringComparison.Ordinal) is >= 0 and var at ? json.Substring(at + ServiceMark.Length, Math.Min(12, json.Length - at - ServiceMark.Length)) : null;
    private static string? Between(string? text, (string Before, string After) words) => text?.IndexOf(words.Before, StringComparison.Ordinal) is >= 0 and var at && text.IndexOf(words.After, StringComparison.Ordinal) is var end && end > at + words.Before.Length
        ? text[(at + words.Before.Length)..end] : null;

    private async Task<Found> ServersAsync(CryptoSubject subject, QueryWindow w, Places places, ILookup<Guid, Guid> servicesOf, CancellationToken ct)
    {
        var protocol = subject.Kind == CryptoSubject.Protocol;
        // The latest test of each address, whatever the start of the window: a server does not stop offering a curve because nobody tested it this week.
        var (fits, earlier) = ScopeQueries.ScansAt(db, db.ScanResults.AsNoTracking().Where(s => s.RetiredAt == null && s.FirstKnownAt <= w.AsOf), w.To ?? w.AsOf, w.AsOf);
        var (own, ownEnd) = TlsScanAdapter.ScanTried;
        var (tool, toolEnd) = TlsScanAdapter.ToolTried;
        // Byte by byte: the columns' own collation takes a hundred times as long to find a text.
        var scans = from s in fits
                    where s.State == null || s.State != "mitigated"
                    // Only a record of its own holds the version a test handshake ended on.
                    from r in db.SourceRecordRevisions.Where(r => protocol && s.RecordKind == RecordKinds.ScanResult && r.Id == s.CurrentRevisionId).DefaultIfEmpty()
                    let context = EF.Functions.Collate(s.TestContext!, "C")
                    let json = EF.Functions.Collate(r!.ExtractJson, "C")
                    select new Scan
                    {
                        Endpoint = s.EndpointId,
                        Asset = s.AssetId,
                        Host = s.TargetHostname ?? s.TargetAddress,
                        Port = s.Port,
                        Address = EF.Functions.Collate((s.TargetHostname ?? s.TargetAddress ?? "").ToLower() + ":" + s.Port, "C"),
                        State = s.EvidenceState,
                        At = s.ObservedAt,
                        Groups = protocol ? null : EF.Functions.Collate(s.OfferedGroupsJson!, "C"),
                        Items = EF.Functions.Collate(s.ItemsJson!, "C"),
                        Service = json.IndexOf(ServiceMark) >= 0 ? json.Substring(json.IndexOf(ServiceMark) + ServiceMark.Length, 12) : null,
                        Ssh = s.PluginId == TlsScanAdapter.SshPlugin,
                        Tried = protocol || s.PluginId == TlsScanAdapter.SshPlugin ? null
                            : context.IndexOf(own) >= 0 && context.IndexOf(ownEnd) > context.IndexOf(own) + own.Length ? context.Substring(context.IndexOf(own) + own.Length, context.IndexOf(ownEnd) - context.IndexOf(own) - own.Length)
                            : context.IndexOf(tool) >= 0 && context.IndexOf(toolEnd) > context.IndexOf(tool) + tool.Length ? context.Substring(context.IndexOf(tool) + tool.Length, context.IndexOf(toolEnd) - context.IndexOf(tool) - tool.Length) : null,
                    };

        // Thousands of servers hold a few different texts, so the texts are judged and then the servers behind them are read.
        var texts = await scans.GroupBy(s => new { s.Groups, s.Items, s.Service, s.Tried, s.Ssh }).Select(g => g.Key).Take(MaxRead + 1).ToListAsync(ct);
        var cut = texts.Count > MaxRead;
        var read = new ScanReading(subject);
        List<string> Which(IEnumerable<string?> all, Func<string, bool> test) => [.. all.OfType<string>().Distinct(StringComparer.Ordinal).Where(test)];
        var (groups, items, services) = (Which(texts.Select(t => t.Groups), t => read.Groups(t).Count > 0), Which(texts.Select(t => t.Items), t => read.Items(t).Uses.Count > 0), Which(texts.Select(t => t.Service), t => read.Version(t).Uses.Count > 0));
        var (lists, versions, tried) = (Which(texts.Select(t => t.Items), t => read.Items(t).Asked), Which(texts.Select(t => t.Service), t => read.Version(t).Asked), Which(texts.Select(t => t.Tried), read.Tried));
        var whole = subject.CouldBeKeyExchange;

        var tests = new List<Test>();
        if (groups.Count + items.Count + services.Count > 0)
        {
            var hit = await scans.Where(s => groups.Contains(s.Groups!) || items.Contains(s.Items!) || services.Contains(s.Service!)).OrderByDescending(s => s.At).ThenBy(s => s.Address).Take(MaxRead + 1)
                .Select(s => new { s.Endpoint, s.Asset, s.Host, s.Port, s.State, s.At, s.Groups, s.Items, s.Service }).ToListAsync(ct);
            cut |= hit.Count > MaxRead;
            tests.AddRange(hit.Take(MaxRead).Select(s => new Test(s.Endpoint, s.Asset, At(s.Host, s.Port), s.State, s.At, read.Uses(s.Groups, s.Items, s.Service))));
        }

        // Only a question about the past has such rows. They are gone through one by one, and what does not name the subject is not kept.
        var before = new Dictionary<string, bool>(StringComparer.Ordinal);
        var n = 0;
        await foreach (var e in earlier.OrderBy(e => e.Scan.Id).Take(MaxRead + 1).Select(e => new { e.Scan.EndpointId, e.Scan.AssetId, e.Revision.ExtractJson }).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (++n > MaxRead) { cut = true; break; }
            var (host, port, state, at, offered, listed, context, ssh) = Canonical.Deserialize(e.ExtractJson) switch
            {
                ScanResultRecord { State: not "mitigated" } r => (r.TargetHostname ?? r.TargetAddress, r.Port, r.EvidenceState, r.ObservedAt, r.OfferedGroups, r.Items, r.TestContext, r.PluginId == TlsScanAdapter.SshPlugin),
                CipherInventoryRecord i => (i.TargetHostname ?? i.TargetAddress, i.Port, i.EvidenceState, i.ObservedAt, [], i.Items, null, false),
                _ => default,
            };
            if (state is null) continue;
            var (g, i2, v) = (protocol ? null : JsonSerializer.Serialize(offered), JsonSerializer.Serialize(listed, Canonical.Json), protocol ? Service(e.ExtractJson) : null);
            var uses = read.Uses(g, i2, v);
            var asked = uses.Count > 0 || (whole && ssh && offered.Count > 0) || read.Items(i2).Asked || (v is not null && read.Version(v).Asked) || (!ssh && (Between(context, TlsScanAdapter.ScanTried) ?? Between(context, TlsScanAdapter.ToolTried)) is { } names && read.Tried(names));
            var address = (host ?? "").ToLowerInvariant() + ":" + port?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            before[address] = asked || before.GetValueOrDefault(address);
            if (uses.Count > 0) tests.Add(new(e.EndpointId, e.AssetId, At(host, port), state, at, uses));
        }

        var hits = tests.SelectMany(t => t.Uses.Select(u => (Test: t, u.Match, u.Name)));
        var rows = NamedFirst(hits, h => (h.Test.Where.ToLowerInvariant(), h.Test.State), h => h.Match).GroupBy(h => (h.Test.Where.ToLowerInvariant(), h.Test.State)).Select(g => new Row(g.First().Test.Where, null, g.Select(h => h.Name),
            g.First().Match == UseMatch.Named, 1, g.Key.State, g.Max(h => h.Test.At),
            // The services that use the address, or else the system of its machine.
            [.. g.Select(h => h.Test).Distinct().SelectMany(t => t.Endpoint is { } e && servicesOf.Contains(e) ? servicesOf[e].SelectMany(s => places.Service(s)) : places.Asset(t.Asset)).Distinct()])).ToList();
        if (texts.Count + before.Count == 0) return new(rows, false);

        // Every address, and those with a test that would have shown it. An address that only has other tests says nothing about the subject.
        var past = before.Keys.ToList();
        var could = scans.Where(s => groups.Contains(s.Groups!) || items.Contains(s.Items!) || services.Contains(s.Service!) || lists.Contains(s.Items!) || versions.Contains(s.Service!) || tried.Contains(s.Tried!)
            || (whole && s.Ssh && s.Groups != null && s.Groups != "[]")).Select(s => s.Address);
        var of = past.Count + await scans.Select(s => s.Address).Where(a => !past.Contains(a)).Distinct().CountAsync(ct);
        var told = await could.Where(a => !past.Contains(a)).Distinct().CountAsync(ct)
            + (past.Count == 0 ? 0 : (await could.Where(a => past.Contains(a)).Distinct().ToListAsync(ct)).Union(past.Where(a => before[a])).Count());
        return new(rows, true, cut, Gap(told, of, $"No server test tried {subject.Name}.", $"server addresses with a test were not tested for {subject.Name}."));
    }

    private sealed record Test(Guid? Endpoint, Guid? Asset, string Where, string State, DateTimeOffset? At, IReadOnlyList<(UseMatch Match, string Name)> Uses);

    /// <summary>What the texts of test results say about one subject. Each different text is read once.</summary>
    private sealed class ScanReading(CryptoSubject subject)
    {
        private readonly Dictionary<string, List<(UseMatch, string)>> _groups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (List<(UseMatch, string)>, bool)> _items = new(StringComparer.Ordinal);
        private readonly bool _protocol = subject.Kind == CryptoSubject.Protocol;

        public List<(UseMatch Match, string Name)> Uses(string? groups, string? items, string? service) =>
            [.. groups is null ? [] : Groups(groups), .. items is null ? [] : Items(items).Uses, .. service is null ? [] : Version(service).Uses];

        public List<(UseMatch Match, string Name)> Groups(string json)
        {
            if (_groups.TryGetValue(json, out var known)) return known;
            return _groups[json] = [.. from g in Listed<string>(json) let match = subject.Judge(AlgorithmRegistry.ClassifyGroup(g)) where match != UseMatch.No select (match, "Key exchange " + g)];
        }

        /// <summary>Asked: a list of this kind of use was read, so the subject would be on it. The key exchange of a list of suites names no curve, so such a list answers only by naming one.</summary>
        public (List<(UseMatch Match, string Name)> Uses, bool Asked) Items(string json)
        {
            if (_items.TryGetValue(json, out var known)) return known;
            var items = Listed<InventoryItem>(json);
            return _items[json] = _protocol
                ? ([.. from i in items where i.Function == CryptoFunction.ProtocolVersion && subject.IsVersion(i.Name) select (UseMatch.Named, i.Name)], items.Exists(i => i.Function == CryptoFunction.ProtocolVersion))
                : ([.. from i in items where i.Function != CryptoFunction.ProtocolVersion let match = subject.Judge(InventoryQueries.Listed(i)) where match != UseMatch.No select (match, FunctionName(i.Function) + " " + i.Name)],
                    !subject.CouldBeKeyExchange && items.Exists(i => i.Function == FunctionOf(subject)));
        }

        /// <summary>A handshake ends on the newest version both sides speak, so it shows nothing about an older one.</summary>
        public (List<(UseMatch Match, string Name)> Uses, bool Asked) Version(string text)
        {
            var name = text.Split('"')[0];
            var versions = AlgorithmRegistry.TlsVersions.ToList();
            return subject.IsVersion(name) ? ([(UseMatch.Named, name)], true)
                : ([], AlgorithmRegistry.TlsVersion(name, null) is { } spoken && versions.IndexOf(subject.Name) > versions.IndexOf(spoken));
        }

        public bool Tried(string groups) => groups.Split(", ").Any(g => subject.Judge(AlgorithmRegistry.ClassifyGroup(g)) != UseMatch.No);
    }

    /// <summary>What an algorithm is used for, which is what a record has to report before its silence means anything.</summary>
    private static string FunctionOf(CryptoSubject subject) => subject.CouldBeKeyExchange ? CryptoFunction.KeyEstablishment : AlgorithmRegistry.ClassifyDeclared(subject.Name).Algorithm.Classification switch
    {
        CryptoClass.Symmetric => CryptoFunction.DataProtection,
        CryptoClass.HashFunction => CryptoFunction.Hash,
        _ => CryptoFunction.HandshakeAuthentication,
    };

    /// <summary>Why the records of a group do not settle the question, when some of them could not have shown the subject. Null when all could.</summary>
    /// <param name="told">How many could have shown it.</param>
    private static string? Gap(int told, int of, string none, string others) =>
        told >= of ? null : told == 0 ? none : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{of - told:N0} of {of:N0} {others}");

    private static string FunctionName(string function) => function switch
    {
        CryptoFunction.KeyEstablishment => "Key exchange",
        CryptoFunction.HandshakeAuthentication or CryptoFunction.IdentitySignature => "Signature",
        CryptoFunction.Hash => "Hash",
        _ => "Encryption",
    };

    // ---------- Traffic ----------

    private async Task<Found> TrafficAsync(CryptoSubject subject, QueryWindow w, Places places, CancellationToken ct)
    {
        // As in the list of uses: each connection by its newest revision, and equal ones as one row with a count.
        // The time of a connection stands beside it and has an index, so only those of the window are opened.
        // The second mention of the first import keeps this a look-up for each of them. Without it EF numbers the revisions of the whole site first.
        var inTime = db.Flows.AsNoTracking().Where(f => f.FirstIngestedAt <= w.AsOf);
        if (w.From is { } start) inTime = inTime.Where(f => f.ObservedAt >= start);
        var q = from f in inTime
                from r in db.FlowRevisions.Where(r => r.FlowId == f.Id && r.IngestedAt <= w.AsOf && f.FirstIngestedAt <= w.AsOf).OrderByDescending(r => r.RevisionOrder).ThenByDescending(r => r.IngestedAt).Take(1)
                where (w.From == null || r.ObservedAt >= w.From) && (w.To == null || r.ObservedAt < w.To)
                select new { f.ServiceId, r.ObservedAt, r.Protocol, r.ProtocolVersion, r.SelectedGroup, r.SelectedGroupId, r.CipherSuiteName, r.HandshakeSignature, r.EvidenceState };
        var flows = await q.GroupBy(x => new { x.ServiceId, x.Protocol, x.ProtocolVersion, x.SelectedGroup, x.SelectedGroupId, x.CipherSuiteName, x.HandshakeSignature, x.EvidenceState })
            .Select(g => new { g.Key, N = g.Count(), Last = g.Max(x => x.ObservedAt) }).ToListAsync(ct);
        var function = subject.Kind == CryptoSubject.Protocol ? null : FunctionOf(subject);
        var judgedFlows = flows.Select(f =>
        {
            var x = f.Key;
            if (function is null)
                return (Flow: f, Match: subject.IsVersion(x.Protocol, x.ProtocolVersion) ? UseMatch.Named : UseMatch.No, Names: (List<string>)[subject.Name], Told: x.Protocol is not null && (!AlgorithmRegistry.IsTls(x.Protocol) || AlgorithmRegistry.TlsVersion(x.Protocol, x.ProtocolVersion) is not null));
            var uses = InventoryQueries.UsesOf(x.SelectedGroup, x.SelectedGroupId, x.CipherSuiteName, x.HandshakeSignature).ToList();
            var judged = uses.Select(u => (Match: subject.Judge(u.Algorithm), Name: FunctionName(u.Function) + " " + (u.Algorithm.RawName == x.CipherSuiteName ? u.Algorithm.ParameterSet ?? u.Algorithm.Family : u.Algorithm.Identity ?? u.Algorithm.RawName))).ToList();
            // An encrypted connection agreed on a key. Where nobody reported how, it may have been this way.
            if (subject.CouldBeKeyExchange && (x.CipherSuiteName ?? x.HandshakeSignature) is not null && !uses.Exists(u => u.Function == CryptoFunction.KeyEstablishment)) judged.Add((UseMatch.NotStated, "Key exchange not reported"));
            var best = judged.Count == 0 ? UseMatch.No : judged.Max(j => j.Match);
            return (Flow: f, Match: best, Names: judged.Where(j => j.Match == best).Select(j => j.Name).ToList(),
                // A name lookup or plain HTTP uses no cryptography, so there is nothing it leaves open.
                Told: best != UseMatch.No || uses.Exists(u => u.Function == function) || uses.Count == 0 && x.Protocol is not null && Protection.Plain.Contains(x.Protocol));
        }).ToList();
        var hits = judgedFlows.Where(h => h.Match != UseMatch.No);
        // One row for each system: two of its services are one row.
        var rows = hits.Select(h => (h.Flow, h.Match, h.Names, System: places.Service(h.Flow.Key.ServiceId).Cast<Guid?>().FirstOrDefault())).GroupBy(h => (h.System, h.Match, h.Flow.Key.EvidenceState))
            .Select(g => new Row(g.Key.System is { } s && places.Systems.TryGetValue(s, out var system) ? system.Name : "Not linked to a system", null, g.SelectMany(h => h.Names), g.Key.Match == UseMatch.Named, g.Sum(h => h.Flow.N),
                g.Key.EvidenceState, g.Max(h => h.Flow.Last), g.Key.System is { } id ? [id] : [])).ToList();
        var reports = function switch { null => "protocol version", CryptoFunction.KeyEstablishment => "key exchange", CryptoFunction.DataProtection => "encryption", CryptoFunction.Hash => "hash", _ => "signature" };
        return new(rows, flows.Count > 0, Gap: Gap(judgedFlows.Where(f => f.Told).Sum(f => f.Flow.N), flows.Sum(f => f.N), $"No connection in this time window reports its {reports}.", $"connections do not report their {reports}."));
    }

    // ---------- Certificates ----------

    /// <summary>The certificates that use the subject or that this authority issued. The page Certificates chooses its rows here too.</summary>
    public async Task<(Dictionary<Guid, UseMatch> Matches, bool Any, bool Cut)> CertificatesOfAsync(CryptoSubject subject, CancellationToken ct)
    {
        if (subject.Kind == CryptoSubject.Protocol) return ([], true, false);
        if (subject.Kind == CryptoSubject.Text)
        {
            var issued = await inventory.IssuedByAsync(subject.Name, ct);
            return (issued.ToDictionary(id => id, _ => UseMatch.Named), issued.Count > 0 || await db.Certificates.AnyAsync(ct), false);
        }
        // A site has thousands of certificates and a few kinds of keys and signatures, so the kinds are judged and then their certificates are read.
        var kinds = await db.Certificates.AsNoTracking().GroupBy(c => new { c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm }).Select(g => g.Key).ToListAsync(ct);
        var matches = kinds.ToDictionary(k => (k.SubjectKeyAlgorithm, k.SubjectKeyBits, k.SignatureAlgorithm), k => OfCertificate(subject, k.SubjectKeyAlgorithm, k.SubjectKeyBits, k.SignatureAlgorithm, null));
        var wanted = matches.Where(m => m.Value != UseMatch.No).Select(m => Kind(m.Key.SubjectKeyAlgorithm, m.Key.SubjectKeyBits, m.Key.SignatureAlgorithm)).ToList();
        if (wanted.Count == 0) return ([], kinds.Count > 0, false);
        var rows = await db.Certificates.AsNoTracking().Where(c => wanted.Contains((c.SubjectKeyAlgorithm ?? "") + "\n" + (c.SubjectKeyBits == null ? "" : c.SubjectKeyBits.ToString()) + "\n" + (c.SignatureAlgorithm ?? "")))
            .OrderByDescending(c => c.NotAfter).ThenBy(c => c.Id).Select(c => new { c.Id, c.Sha256, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm }).Take(MaxRead + 1).ToListAsync(ct);
        var cut = rows.Count > MaxRead;
        // Only a certificate file names the curve, and only its record keeps it.
        var open = rows.Take(MaxRead).Where(r => matches[(r.SubjectKeyAlgorithm, r.SubjectKeyBits, r.SignatureAlgorithm)] == UseMatch.NotStated).Select(r => "certificate/" + r.Sha256).ToList();
        var curves = (open.Count == 0 ? [] : await db.SourceRecordRevisions.AsNoTracking().Where(r => r.RecordKind == RecordKinds.Certificate && open.Contains(r.NativeKey) && r.ExtractJson.Contains("subjectKeyParameters")).Select(r => new { r.NativeKey, r.ExtractJson }).ToListAsync(ct))
            .Select(r => (r.NativeKey, Curve: (Canonical.Deserialize(r.ExtractJson) as CertificateRecord)?.SubjectKeyParameters)).Where(r => r.Curve is { Length: > 0 }).ToLookup(r => r.NativeKey, r => r.Curve, StringComparer.OrdinalIgnoreCase);
        return (rows.Take(MaxRead).Select(r => (r.Id, Match: OfCertificate(subject, r.SubjectKeyAlgorithm, r.SubjectKeyBits, r.SignatureAlgorithm, curves["certificate/" + r.Sha256].FirstOrDefault())))
            .Where(r => r.Match != UseMatch.No).ToDictionary(r => r.Id, r => r.Match), true, cut);
    }

    private static string Kind(string? key, int? bits, string? signature) => $"{key}\n{bits?.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n{signature}";

    /// <summary>The key decides what is not known. The signature is the issuer's, and says nothing about the size or curve of the issuer's key.</summary>
    private static UseMatch OfCertificate(CryptoSubject subject, string? key, int? bits, string? signature, string? curve)
    {
        if (subject.Judge(AlgorithmRegistry.ClassifySignature(signature)) == UseMatch.Named) return UseMatch.Named;
        if (key is null) return UseMatch.No;
        if (curve is not null && subject.Judge(AlgorithmRegistry.ClassifyGroup(AlgorithmRegistry.CurveName(curve))) is var named && AlgorithmRegistry.ClassifyGroup(AlgorithmRegistry.CurveName(curve)).Classification != CryptoClass.Unknown) return named;
        var use = AlgorithmRegistry.ClassifySignature(key, bits);
        // An elliptic-curve key in a certificate signs with ECDSA.
        return use.Family == "EC" && subject.Name == "ECDSA" ? UseMatch.Named : subject.Judge(use, bits);
    }

    private async Task<Found> CertificatesAsync(CryptoSubject subject, QueryWindow w, Places places, ILookup<(string Host, int Port), Guid>? servicesAt, bool detail, CancellationToken ct)
    {
        var (matches, any, cut) = await CertificatesOfAsync(subject, ct);
        if (matches.Count == 0 && subject.Kind == CryptoSubject.Algorithm)
            return new([], any, cut, Gap(await db.Certificates.CountAsync(c => c.SubjectKeyAlgorithm != null, ct), await db.Certificates.CountAsync(ct), "No certificate on record says what key it has.", "certificates on record do not say what key they have."));
        var ids = matches.Keys.ToList();
        var certificates = ids.Count == 0 ? [] : await db.Certificates.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Sha256, c.SubjectCommonName, c.IssuerCommonName, c.SubjectKeyAlgorithm, c.SubjectKeyBits, c.SignatureAlgorithm, c.EvidenceState, c.NotAfter }).ToListAsync(ct);
        var shas = certificates.Select(c => c.Sha256).ToList();
        var uses = shas.Count == 0 ? [] : await db.CertificateUses.AsNoTracking().Where(u => shas.Contains(u.Sha256) && u.Hostname != null && u.Port != null)
            .GroupBy(u => new { u.Sha256, u.Hostname, u.Port }).Select(g => new { g.Key.Sha256, Host = g.Key.Hostname!, Port = g.Key.Port!.Value, Last = g.Max(u => u.ObservedAt) }).ToListAsync(ct);
        var inTraffic = shas.Count == 0 ? [] : await (from r in db.FlowRevisions.AsNoTracking()
                                                      where r.CertificateSha256 != null && shas.Contains(r.CertificateSha256) && r.IngestedAt <= w.AsOf
                                                          && (w.From == null || r.ObservedAt >= w.From) && (w.To == null || r.ObservedAt < w.To)
                                                      join f in db.Flows.AsNoTracking() on r.FlowId equals f.Id
                                                      group r by new { Sha256 = r.CertificateSha256!, f.ServiceId } into g
                                                      select new { g.Key, Last = g.Max(r => r.ObservedAt) }).ToListAsync(ct);
        var (placesOf, trafficOf) = (uses.ToLookup(u => u.Sha256, StringComparer.OrdinalIgnoreCase), inTraffic.ToLookup(u => u.Key.Sha256, StringComparer.OrdinalIgnoreCase));
        return new([.. certificates.Select(c =>
        {
            var at = placesOf[c.Sha256].ToList();
            var where = !detail || at.Count == 0 ? "" : $", at {At(at[0].Host, at[0].Port)}{(at.Count > 1 ? $" and {at.Count - 1} more" : "")}";
            return new Row(c.SubjectCommonName ?? "Certificate " + c.Sha256[..Math.Min(12, c.Sha256.Length)], $"Issued by {c.IssuerCommonName ?? "an authority that is not recorded"}{where}",
                [.. c.SubjectKeyAlgorithm is null ? Array.Empty<string>() : [$"Key {c.SubjectKeyAlgorithm}{(c.SubjectKeyBits is { } bits ? $", {bits} bits" : "")}"], .. c.SignatureAlgorithm is null ? Array.Empty<string>() : ["Signed with " + c.SignatureAlgorithm]],
                matches[c.Id] == UseMatch.Named, 1, c.EvidenceState, at.Select(u => u.Last).Concat(trafficOf[c.Sha256].Select(t => t.Last)).Max(),
                [.. at.SelectMany(u => servicesAt?[CertificateSightings.Place(u.Host, u.Port)] ?? []).Concat(trafficOf[c.Sha256].Select(t => t.Key.ServiceId).OfType<Guid>()).SelectMany(s => places.Service(s)).Distinct()], c.Id);
        })], any, cut);
    }

    // ---------- Code ----------

    private async Task<Found> CodeAsync(CryptoSubject subject, CancellationToken ct)
    {
        // The newest review of each project, as the page Code lists them.
        var all = db.CodeScans.AsNoTracking();
        var reviews = await all.Where(s => !all.Any(o => o.NameKey == s.NameKey && (o.UploadedAt > s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) > 0))))
            .OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(CodeScanQueries.MaxRows + 1).Select(s => new { s.Id, s.Name, s.UploadedAt, s.SystemId, Libraries = subject.Kind == CryptoSubject.Text ? s.LibrariesJson : null }).ToListAsync(ct);
        var cut = reviews.Count > CodeScanQueries.MaxRows;
        IEnumerable<Guid> Tied(Guid? id) => id is { } s ? [s] : [];
        if (subject.Kind == CryptoSubject.Text)
            return new([.. reviews.Take(CodeScanQueries.MaxRows).Select(r => (Review: r, Libraries: Listed<CodeLibrary>(r.Libraries).Where(l => subject.IsIn(l.Name)).ToList())).Where(x => x.Libraries.Count > 0)
                .Select(x => new Row(x.Review.Name, Files([.. x.Libraries.Select(l => l.DeclaredIn).Distinct(StringComparer.Ordinal)]), x.Libraries.Select(l => l.Version is null ? l.Name : $"{l.Name} {l.Version}"), true, x.Libraries.Count,
                    EvidenceState.Declared, x.Review.UploadedAt, Tied(x.Review.SystemId), x.Review.Id))], reviews.Count > 0, cut);

        var ids = reviews.Take(CodeScanQueries.MaxRows).Select(r => r.Id).ToList();
        // Many findings and few names.
        var names = ids.Count == 0 ? [] : await db.CodeScanFindings.AsNoTracking().Where(f => ids.Contains(f.CodeScanId) && f.Algorithm != null)
            .GroupBy(f => new { f.CodeScanId, Algorithm = f.Algorithm!, f.KeyBits }).Select(g => new { g.Key.CodeScanId, g.Key.Algorithm, g.Key.KeyBits, N = g.Count(), Files = g.Select(f => f.Path).Distinct().Count(), First = g.Min(f => f.Path)! }).ToListAsync(ct);
        var hits = names.Select(n => (n.CodeScanId, n.Algorithm, n.KeyBits, n.N, n.Files, n.First, Match: OfCode(subject, n.Algorithm, n.KeyBits))).Where(n => n.Match != UseMatch.No).ToLookup(n => (n.CodeScanId, n.Match));
        return new([.. from r in reviews.Take(CodeScanQueries.MaxRows)
                       from match in new[] { UseMatch.Named, UseMatch.NotStated }
                       let mine = hits[(r.Id, match)].ToList()
                       where mine.Count > 0
                       // Two names can be in one file, so more than the most files of one name is all that is certain.
                       select new Row(r.Name, mine.Count == 1 ? mine[0].First + (mine[0].Files > 1 ? $" and {mine[0].Files - 1} more" : "") : mine.OrderBy(m => m.First, StringComparer.Ordinal).First().First + " and others",
                           mine.Select(m => m.KeyBits is { } bits ? $"{m.Algorithm}, {bits} bits" : m.Algorithm), match == UseMatch.Named, mine.Sum(m => m.N), EvidenceState.Declared, r.UploadedAt, Tied(r.SystemId), r.Id)], reviews.Count > 0, cut);

        static string Files(List<string> files) => files[0] + (files.Count > 1 ? $" and {files.Count - 1} more" : "");
    }

    /// <summary>
    /// One finding of a code review, by the name the code gives. <see cref="CodeScanQueries.FindingsAsync"/> filters by it too.
    /// A setting that allows several protocol versions is one finding that names them all, as in "TLSv1.2, TLSv1.3".
    /// </summary>
    internal static UseMatch OfCode(CryptoSubject subject, string algorithm, int? bits) =>
        subject.Kind == CryptoSubject.Protocol ? algorithm.Split(", ").Any(v => subject.IsVersion(v)) ? UseMatch.Named : UseMatch.No : subject.Judge(AlgorithmRegistry.ClassifyDeclared(algorithm).Algorithm, bits);

    // ---------- Products ----------

    private async Task<Found> ProductsAsync(CryptoSubject subject, Places places, CancellationToken ct)
    {
        var parts = db.BomComponents.AsNoTracking().Where(c => c.RetiredAt == null && db.BomDocuments.Any(d => d.Id == c.DocumentId && d.RetiredAt == null));
        // A library is a component by name. An algorithm or a protocol is one that the bill calls so.
        var name = subject.Name;
        var chosen = subject.Kind == CryptoSubject.Text ? parts.Where(c => c.CryptoAssetType == null && Search.Has(c.Name, name))
            : subject.Kind == CryptoSubject.Protocol ? parts.Where(c => c.CryptoAssetType == "protocol") : parts.Where(c => c.CryptoAssetType == "algorithm");
        var counted = await chosen.Select(c => new { c.DocumentId, c.Name, c.Version, c.Primitive, Set = c.ParameterSetIdentifier, Detail = c.CryptoAssetType == "protocol" ? c.DetailJson : null }).GroupBy(c => c).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var hits = counted.Select(c =>
        {
            var x = c.Key;
            if (subject.Kind == CryptoSubject.Text) return (Row: c, Match: UseMatch.Named, Name: x.Version is null ? x.Name : $"{x.Name} {x.Version}");
            if (subject.Kind == CryptoSubject.Protocol)
            {
                var version = x.Detail is null ? null : (Canonical.Deserialize(x.Detail) as BomComponentRecord)?.ProtocolVersion;
                return (Row: c, Match: subject.IsVersion(x.Name) || subject.IsVersion(x.Name, version) ? UseMatch.Named : UseMatch.No, Name: version is null || x.Name.Contains(version, StringComparison.Ordinal) ? x.Name : $"{x.Name} {version}");
            }
            return (Row: c, Match: subject.Judge(InventoryQueries.Declared(x.Name, x.Primitive, x.Set).Algorithm), Name: InventoryQueries.DeclaredName(x.Name, x.Set));
        }).Where(h => h.Match != UseMatch.No).ToList();
        var bills = hits.Select(h => h.Row.Key.DocumentId).Distinct().ToList();
        var documents = bills.Count == 0 ? [] : await db.BomDocuments.AsNoTracking().Where(d => bills.Contains(d.Id)).Select(d => new { d.Id, d.RootName, d.RootVersion, d.SupplierName, d.SerialNumber, d.FirstKnownAt }).ToDictionaryAsync(d => d.Id, ct);
        // Where the product is installed: the release the bill was matched to, and the same file elsewhere.
        var installed = (bills.Count == 0 ? [] : await (from d in db.BomDocuments.AsNoTracking()
                                                        where bills.Contains(d.Id) && (d.DeploymentId != null || d.ArtifactDigest != null)
                                                        from p in db.Deployments.Where(p => p.RetiredAt == null && p.AssetId != null && (p.Id == d.DeploymentId || (d.ArtifactDigest != null && p.ArtifactDigest == d.ArtifactDigest)))
                                                        select new { d.Id, Asset = p.AssetId!.Value }).ToListAsync(ct)).ToLookup(p => p.Id, p => p.Asset);
        var rows = hits.GroupBy(h => (h.Row.Key.DocumentId, h.Match)).Where(g => documents.ContainsKey(g.Key.DocumentId)).Select(g =>
        {
            var d = documents[g.Key.DocumentId];
            return new Row($"{d.RootName ?? d.SerialNumber ?? "Product without a name"}{(d.RootVersion is null ? "" : " " + d.RootVersion)}", d.SupplierName is null ? "Bill of materials" : "Bill of materials from " + d.SupplierName, g.Select(h => h.Name),
                g.Key.Match == UseMatch.Named, g.Sum(h => h.Row.N), EvidenceState.Declared, d.FirstKnownAt, [.. installed[d.Id].SelectMany(a => places.Asset(a)).Distinct()], d.Id);
        }).ToList();

        var statements = await inventory.SuppliersAsync(null, ct);
        var said = statements.Where(s => subject.IsIn(s.Capability) || subject.Kind == CryptoSubject.Text && (subject.IsIn(s.Product) || subject.IsIn(s.Supplier))).ToList();
        if (said.Count > 0)
        {
            var products = said.Select(s => s.Product).Distinct().ToList();
            var on = (await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && d.AssetId != null && products.Contains(d.Product)).Select(d => new { d.Product, d.Release, Asset = d.AssetId!.Value }).Distinct().ToListAsync(ct)).ToLookup(d => d.Product);
            rows.AddRange(said.Select(s => new Row(s.Release is null ? s.Product : $"{s.Product} {s.Release}", $"Statement of {s.Supplier}", s.Capability is { Length: > 0 } text ? [text] : [], true, 1, s.EvidenceState, s.StatedAt,
                [.. on[s.Product].Where(d => s.Release is null || d.Release == s.Release).SelectMany(d => places.Asset(d.Asset)).Distinct()])));
        }
        var any = counted.Count > 0 || statements.Count > 0 || await parts.AnyAsync(c => subject.Kind == CryptoSubject.Text || c.CryptoAssetType != null, ct);
        // A supplier's sentence that does not name it says nothing about it, and neither does a bill without such a list.
        var gap = subject.Kind == CryptoSubject.Text || counted.Count > 0 ? null : $"No bill of materials here lists {(subject.Kind == CryptoSubject.Protocol ? "protocols" : "algorithms")}.";
        return new(rows, any, statements.Count >= InventoryQueries.MaxRows, gap);
    }

    // ---------- Stored data, signing and keys ----------

    private async Task<Found> KeysAsync(CryptoSubject subject, Places places, CancellationToken ct)
    {
        var items = await StoredProtectionQueries.ItemsAsync(db, clock.GetUtcNow(), null, ct);
        var rows = items.Select(i =>
        {
            // A key's type is written in the way of its service, which only that reading knows.
            var judged = i.Key is { } key ? [(Match: subject.Judge(KeySpecs.Read(key.Provider, key.KeySpec, key.KeyId)), Name: key.KeySpec ?? "Type not stated")]
                : i.Parts.Where(p => p.Stated is not null).Select(p => (Match: subject.Judge(AlgorithmRegistry.ReadStated(p.Stated, p.Part == StoredProtection.Cipher)), Name: p.Stated!)).ToList();
            var best = judged.Count == 0 ? UseMatch.No : judged.Max(j => j.Match);
            return (Item: i, Match: best, Names: judged.Where(j => j.Match == best).Select(j => j.Name));
        }).Where(x => x.Match != UseMatch.No).Select(x => new Row(x.Item.Name ?? x.Item.Key?.KeyId ?? x.Item.Places.Select(p => p.Name).FirstOrDefault() ?? "Not named",
            x.Item.Kind switch { StoredProtectionQueries.Storage => "Stored data", StoredProtectionQueries.Signing => "Signing", _ => "Key" }, x.Names, x.Match == UseMatch.Named, 1, x.Item.EvidenceState, null,
            [.. x.Item.Places.SelectMany(p => p.SystemId is { } s ? [s] : p.ServiceId is not null ? places.Service(p.ServiceId) : places.Asset(p.AssetId)).Distinct()])).ToList();
        var told = items.Count(i => i.Key is { } key ? key.KeySpec is not null : i.Parts.Any(p => p.Stated is not null));
        return new(rows, items.Count > 0, Gap: Gap(told, items.Count, "None of these records states an algorithm.", "records do not state an algorithm."));
    }

    // ---------- Tunnels ----------

    private async Task<Found> TunnelsAsync(CryptoSubject subject, CancellationToken ct)
    {
        var list = await tunnels.ListAsync(ct);
        var rows = list.Items.Select(t =>
        {
            List<(UseMatch Match, string Name)> judged = subject.Kind == CryptoSubject.Protocol
                ? [(t.IkeVersion is { } v && (subject.IsVersion(v) || subject.IsVersion("IKE", v)) ? UseMatch.Named : UseMatch.No, subject.Name)]
                : [.. t.KeyExchange.Concat(t.AdditionalKeyExchanges).Select(g => (subject.Judge(AlgorithmRegistry.ClassifyGroup(g)), "Key exchange " + g)),
                    .. Named(t.Authentication, "Signature", a => AlgorithmRegistry.ClassifySignature(a)), .. Named(t.Encryption, "Encryption", a => AlgorithmRegistry.ClassifyDeclared(a).Algorithm), .. Named(t.Integrity, "Hash", a => AlgorithmRegistry.ClassifyDeclared(a).Algorithm)];
            if (judged.Count == 0 || t.KeyExchange.Count == 0 && subject.CouldBeKeyExchange) judged.Add((subject.CouldBeKeyExchange ? UseMatch.NotStated : UseMatch.No, "Key exchange not reported"));
            var best = judged.Max(j => j.Match);
            return (Tunnel: t, Match: best, Names: judged.Where(j => j.Match == best).Select(j => j.Name));

            IEnumerable<(UseMatch, string)> Named(string? stated, string function, Func<string, AlgorithmClass> read) =>
                (stated?.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []).Select(a => (subject.Judge(read(a)), $"{function} {a}"));
        }).Where(x => x.Match != UseMatch.No).Select(x => new Row(x.Tunnel.Name, x.Tunnel.Subject, x.Names, x.Match == UseMatch.Named, 1, x.Tunnel.EvidenceState, x.Tunnel.ObservedAt, x.Tunnel.SystemId is { } s ? [s] : [])).ToList();
        // A combined cipher needs no hash of its own, so a missing one says nothing is missing.
        var told = list.Items.Count(t => subject.Kind == CryptoSubject.Protocol ? t.IkeVersion is not null
            : FunctionOf(subject) switch { CryptoFunction.HandshakeAuthentication => t.Authentication is not null, CryptoFunction.DataProtection => t.Encryption is not null, _ => true });
        return new(rows, list.Items.Count > 0, list.Cut, Gap(told, list.Items.Count, "No tunnel list here reports it.", "tunnels do not report it."));
    }

    // ---------- Sign-in and domain signatures ----------

    private async Task<Found> IdentityAsync(CryptoSubject subject, QueryWindow w, Places places, CancellationToken ct)
    {
        var sources = await IdentityQueries.ReadAsync(db, w.AsOf, null, ct, IdentityQueries.MaxRows + 1);
        var rows = sources.Take(IdentityQueries.MaxRows).SelectMany(s => s.Judged.Select(j => (Match: OfIdentity(j), j.Class.Name)).Where(j => j.Match != UseMatch.No).GroupBy(j => j.Match)
            .Select(g => new Row(s.Name, null, g.Select(j => j.Name), g.Key == UseMatch.Named, g.Count(), s.Row.EvidenceState, s.Row.ObservedAt, places.Service(s.Row.ServiceId)))).ToList();
        return new(rows, sources.Count > 0, sources.Count > IdentityQueries.MaxRows);

        UseMatch OfIdentity(IdentityQueries.Judgment j)
        {
            var match = subject.Judge(j.Class.Algorithm, j.Item.KeyBits);
            // The curve stands beside the key, and the algorithm beside both.
            foreach (var more in new[] { j.Item.KeyParameters, j.Item.Algorithm, j.Item.SignatureAlgorithm }.OfType<string>())
                if (subject.Judge(AlgorithmRegistry.ClassifyDeclared(AlgorithmRegistry.CurveName(more)).Algorithm) == UseMatch.Named) match = UseMatch.Named;
            // A curve that is named, and is another one, settles it.
            return match == UseMatch.NotStated && j.Item.KeyParameters is { } curve && AlgorithmRegistry.ClassifyGroup(AlgorithmRegistry.CurveName(curve)).Classification != CryptoClass.Unknown ? UseMatch.No : match;
        }
    }

    // ---------- Installed software ----------

    private async Task<Found> SoftwareAsync(CryptoSubject subject, Places places, CancellationToken ct)
    {
        var name = subject.Name;
        var facts = db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall && f.Product != null && Search.Has(f.Product, name)).Select(f => new { Product = f.Product!, f.Release, f.AssetId, State = f.EvidenceState, At = f.ObservedAt });
        var installed = await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && Search.Has(d.Product, name)).Select(d => new { d.Product, d.Release, d.AssetId, State = d.EvidenceState, At = d.ObservedAt })
            .Concat(facts).GroupBy(x => new { x.Product, x.Release, x.AssetId, x.State }).Select(g => new { g.Key, Last = g.Max(x => x.At) }).OrderBy(g => g.Key.Product).ThenBy(g => g.Key.Release).ThenBy(g => g.Key.AssetId).Take(MaxRead + 1).ToListAsync(ct);
        var rows = installed.Take(MaxRead).GroupBy(i => (i.Key.Product, i.Key.Release, i.Key.State)).Select(g =>
        {
            var systems = g.SelectMany(i => places.Asset(i.Key.AssetId)).Distinct().ToList();
            return new Row(g.Key.Release is null ? g.Key.Product + ", release not stated" : $"{g.Key.Product} {g.Key.Release}", null, [], true, g.Count(), g.Key.State, g.Max(i => i.Last), systems);
        }).ToList();
        var any = rows.Count > 0 || await db.Deployments.AnyAsync(d => d.RetiredAt == null, ct) || await db.EvidenceFacts.AnyAsync(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall, ct);
        return new(rows, any, installed.Count > MaxRead);
    }
}
