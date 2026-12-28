using Cove.Connectors.Readiness;
using Cove.Data.Queries;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

/// <summary>What stands between a system and quantum-safe key exchange.</summary>
public static class BlockerKind
{
    public const string Supplier = "supplier", Hardware = "hardware", Library = "library", Product = "product";
    public static string Of(string? catalogKind) => catalogKind switch { ProductKind.Appliance => Hardware, ProductKind.Library => Library, _ => Product };
}

/// <param name="Addresses">How many server addresses need this step.</param>
public sealed record BlockerStep(string Verdict, string Step, int Addresses);

/// <param name="By">What else holds it up, in words.</param>
public sealed record AlsoHeldDto(Guid Id, string Name, IReadOnlyList<string> By);

/// <param name="Name">The product as the catalog calls it, or the supplier as its statement does.</param>
/// <param name="Addresses">The server addresses that a test found not quantum-safe and that this one thing decides.</param>
/// <param name="Frees">The systems that nothing else on record holds up.</param>
/// <param name="AlsoHeld">The systems that wait for this and for something else.</param>
public sealed record BlockerDto(string Kind, string Name, int Addresses, IReadOnlyList<BlockerStep> Steps, IReadOnlyList<WaitingServiceDto> Frees, IReadOnlyList<AlsoHeldDto> AlsoHeld);

/// <summary>Server addresses that are not quantum-safe, where nothing on record says what they need. A count, not a rank.</summary>
public sealed record NotKnownDto(int Addresses, IReadOnlyList<WaitingServiceDto> Services);

/// <param name="Id">The server address.</param>
/// <param name="By">Null when nothing on record says what it needs.</param>
/// <param name="Services">The systems that use it.</param>
public sealed record BlockedAddress(Guid Id, (string Kind, string Name)? By, string? Verdict, string? Step, IReadOnlyList<Guid> Services);

/// <summary>
/// What holds systems up, ranked by how many each one frees: the "What it takes" of every address, joined with what suppliers said. A system
/// counts as freed only when nothing else on record is in its way, and an address nobody can judge, or nobody has tested, is in its way.
/// </summary>
public static class Blockers
{
    private const string NoAnswer = "a server address, and nothing on record says what it needs", NoTest = "a server address without a current test";

    /// <param name="held">The systems that a supplier's statement holds up, whether or not an address of theirs was tested.</param>
    /// <param name="untested">The systems with an address that has no current test.</param>
    public static (List<BlockerDto> Ranked, NotKnownDto NotKnown) Rank(IReadOnlyCollection<BlockedAddress> open, IReadOnlyCollection<(string Supplier, Guid Service)> held, IReadOnlySet<Guid> untested, IReadOnlyDictionary<Guid, string> names)
    {
        var reasons = new Dictionary<Guid, HashSet<string>>();
        void Holds(Guid service, string why) { if (names.ContainsKey(service)) (reasons.TryGetValue(service, out var all) ? all : reasons[service] = []).Add(why); }
        foreach (var a in open) foreach (var s in a.Services) Holds(s, a.By?.Name ?? NoAnswer);
        foreach (var (supplier, service) in held) Holds(service, supplier);
        foreach (var service in untested) Holds(service, NoTest);

        IReadOnlyList<WaitingServiceDto> Named(IEnumerable<Guid> ids) => [.. ids.Distinct().Where(names.ContainsKey).Select(id => new WaitingServiceDto(id, names[id])).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id)];
        var keys = open.Where(a => a.By is not null).Select(a => a.By!.Value).Concat(held.Select(h => (Kind: BlockerKind.Supplier, Name: h.Supplier))).Distinct();
        var ranked = keys.Select(key =>
        {
            var mine = open.Where(a => a.By == key).ToList();
            var services = Named(mine.SelectMany(a => a.Services).Concat(held.Where(h => key == (BlockerKind.Supplier, h.Supplier)).Select(h => h.Service)));
            var others = services.ToDictionary(s => s.Id, s => reasons[s.Id].Where(r => r != key.Name).Order(StringComparer.OrdinalIgnoreCase).ToList());
            return new BlockerDto(key.Kind, key.Name, mine.Count,
                [.. mine.Where(a => a.Step is not null).GroupBy(a => (a.Verdict!, a.Step!)).Select(g => new BlockerStep(g.Key.Item1, g.Key.Item2, g.Count())).OrderByDescending(s => s.Addresses).ThenBy(s => s.Step, StringComparer.Ordinal)],
                [.. services.Where(s => others[s.Id].Count == 0)], [.. services.Where(s => others[s.Id].Count > 0).Select(s => new AlsoHeldDto(s.Id, s.Name, others[s.Id]))]);
        }).OrderByDescending(b => b.Frees.Count).ThenByDescending(b => b.Addresses).ThenByDescending(b => b.AlsoHeld.Count).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var unknown = open.Where(a => a.By is null).ToList();
        return (ranked, new(unknown.Count, Named(unknown.SelectMany(a => a.Services))));
    }

    /// <param name="holding">The suppliers' statements that hold work up.</param>
    internal static async Task<(List<BlockerDto> Ranked, NotKnownDto NotKnown)> LoadAsync(CoveDbContext db, ScopeQueries scope, WhatItTakesQueries takes, IReadOnlyList<ProductStatement> holding, IReadOnlyList<ServiceConstraintDto> constraints, DateTimeOffset now, CancellationToken ct)
    {
        var endpoints = (await takes.AddAsync(await scope.CapabilityAsync(new QueryWindow(null, null, now), ct), ct)).Endpoints;
        var ids = endpoints.SelectMany(e => e.EndpointIds).Distinct().ToList();
        // The same path steps that make an address count at all, with every system that has one.
        var uses = (await (from g in db.ServiceSegments.AsNoTracking()
                           where g.RetiredAt == null && g.InitiatorClientGroup != null && g.TargetEndpointId != null && ids.Contains(g.TargetEndpointId.Value)
                           join s in db.Services.AsNoTracking() on g.ServiceId equals s.Id
                           where s.RetiredAt == null
                           select new { Endpoint = g.TargetEndpointId!.Value, s.Id, s.SystemId }).ToListAsync(ct)).ToLookup(x => x.Endpoint);
        IReadOnlyList<Guid> ServicesOf(EndpointCapabilityDto e) => [.. e.EndpointIds.SelectMany(id => uses[id]).Where(s => s.SystemId is not { } system || e.SystemIds.Contains(system)).Select(s => s.Id).Distinct()];

        // Which machines carry a product that a supplier's statement about key exchange holds up.
        var about = holding.Where(s => DateChecks.Concerns(s.Function, CryptoFunction.KeyEstablishment)).ToList();
        var machines = (await ServiceConstraints.InstalledAsync(db, about.Select(s => s.Product), ct)).SelectMany(g => g).Distinct()
            .SelectMany(i => about.Where(s => ServiceConstraints.IsAbout(s.Product, s.Release, i)).Select(s => (i.AssetId, Statement: s))).ToLookup(x => x.AssetId, x => x.Statement);
        var catalog = PqcCatalog.Current;

        BlockedAddress Judge(EndpointCapabilityDto e)
        {
            var product = e.Takes is { Verdict: not Takes.NotKnown, Basis: [var decided, ..] } ? decided.Product : null;
            // A supplier's answer counts where nothing else says what the machine needs, or where it is about the very product that decides. A setting needs no supplier.
            var statement = e.Takes?.Verdict == Takes.SettingOnly ? null : machines[e.AssetId].FirstOrDefault(s => product is null || catalog.Products.Any(p => p.Name == product && p.Is(s.Product, s.Release, out _)));
            return statement is not null ? new(e.EndpointId, (BlockerKind.Supplier, SupplierWaits.NameOf(statement)), product is null ? null : e.Takes!.Verdict, product is null ? null : e.Takes!.Step, ServicesOf(e))
                : product is null ? new(e.EndpointId, null, null, null, ServicesOf(e))
                : new(e.EndpointId, (BlockerKind.Of(catalog.Products.FirstOrDefault(p => p.Name == product)?.Kind), product), e.Takes!.Verdict, e.Takes.Step, ServicesOf(e));
        }

        var open = endpoints.Where(e => e.Status is "negative" or "conflicting").Select(Judge).ToList();
        var untested = endpoints.Where(e => e.Status == "untested").SelectMany(ServicesOf).ToHashSet();
        var said = holding.ToDictionary(s => s.Id, SupplierWaits.NameOf);
        var held = constraints.Where(c => said.ContainsKey(c.Id)).Select(c => (said[c.Id], c.ServiceId)).Distinct().ToList();
        var names = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return Rank(open, held, untested, names);
    }
}
