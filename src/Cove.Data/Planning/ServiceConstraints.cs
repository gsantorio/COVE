using System.Globalization;
using System.Text.Json;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

/// <param name="Kind">supplierResponse or changePath.</param>
/// <param name="LinkedBy">installed: inventory lists the product on a device of the service. sharedUpgrade: only the plan says the service uses it.</param>
/// <param name="EarliestDate">The date the supplier promised, or today plus the stated notice.</param>
public sealed record ServiceConstraintDto(Guid Id, Guid ServiceId, string ServiceName, string Kind, string Product, string? Release, string LinkedBy, IReadOnlyList<string> Devices, string Summary,
    string? Function, string? Supplier, string? Response, string? TargetRelease, DateOnly? CommittedDate, int? LeadDays, DateOnly? EarliestDate, string? Reference, string EvidenceState, bool HoldsUp);

/// <summary>A product that inventory lists on a device of a service.</summary>
public sealed record InstalledProduct(Guid AssetId, string Device, string Product, string? Release);

/// <summary>What is stated about one release of a product, before it is tied to a service.</summary>
public sealed record ProductStatement(Guid Id, string Kind, string Product, string? Release, string Summary, string? Function, string? Supplier, string? Response, string? TargetRelease,
    DateOnly? CommittedDate, int? LeadDays, DateOnly? EarliestDate, string? Reference, string EvidenceState, bool HoldsUp)
{
    public string Name => Release is null ? Product : Product + " " + Release;
    /// <summary>When somebody means to ask the supplier again.</summary>
    public DateOnly? FollowUpDate { get; init; }
}

/// <summary>When to ask a supplier again, in each form a statement comes in.</summary>
public static class SupplierFollowUp
{
    public const string Attribute = "nextReviewDate";
    public static DateOnly? Of(IReadOnlyDictionary<string, string> attributes) => ServiceConstraints.Date(attributes.GetValueOrDefault(Attribute));
    public static DateOnly? Of(NormalizedRecord record) => record switch { SupplierStatementRecord s => s.FollowUpDate, EvidenceFactRecord f => Of(f.Attributes), _ => null };
}

/// <summary>
/// Ties what suppliers and owners say about a product to the services that run it. The tie is the exact product and release that
/// inventory lists on a device of the service's path (client groups included), or a shared upgrade that names the service.
/// </summary>
public static class ServiceConstraints
{
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>"keyEstablishment" as a reader writes it.</summary>
    private static string Words(string code) => string.Concat(code.Select(c => char.IsAsciiLetterUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString())).Trim();

    public static async Task<List<ProductStatement>> StatementsAsync(CoveDbContext db, DateOnly today, CancellationToken ct)
    {
        var facts = await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.Product != null && (f.ValidTo == null || f.ValidTo >= today)
            && (f.FactKind == FactKinds.SupplierResponse || f.FactKind == FactKinds.ChangePath)).OrderBy(f => f.Product).ThenBy(f => f.Release).ThenBy(f => f.NativeKey).ToListAsync(ct);
        var result = facts.Select(f => Fact(f, today)).ToList();
        // The same letter can arrive in the supplier context and in an owner template; its reference shows it is one statement.
        var known = result.Where(r => r.Reference is not null).ToLookup(r => SameLetter(r.Product, r.Reference), r => r.Release);
        foreach (var s in await db.SupplierStatements.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Product).ThenBy(s => s.Release).ThenBy(s => s.NativeKey).ToListAsync(ct))
            if (s.Reference is not null && known[SameLetter(s.Product, s.Reference)].Any(release => SameRelease(release, s.Release)))
            {
                // One of the two may be the only one that says when to ask again.
                if (s.FollowUpDate is { } again && result.FindIndex(r => r.FollowUpDate is null && r.Kind == FactKinds.SupplierResponse && SameLetter(r.Product, r.Reference) == SameLetter(s.Product, s.Reference) && SameRelease(r.Release, s.Release)) is >= 0 and var at)
                    result[at] = result[at] with { FollowUpDate = again };
            }
            else
                result.Add(Supplier(s.Id, s.Product, s.Release, null, s.Supplier, s.StatementKind, s.TargetRelease, s.CommittedDate, s.Reference, s.EvidenceState) with { FollowUpDate = s.FollowUpDate });
        return await WithoutAnsweredAsync(db, result, ct);
    }

    /// <summary>Leaves out "no answer" where the supplier has answered since about the same release, in general or about the same function.</summary>
    private static async Task<List<ProductStatement>> WithoutAnsweredAsync(CoveDbContext db, List<ProductStatement> statements, CancellationToken ct)
    {
        var answers = statements.Where(s => s.Kind == FactKinds.SupplierResponse && s.Response != "noResponse").ToLookup(s => s.Product, StringComparer.OrdinalIgnoreCase);
        var silent = statements.Where(s => s.Response == "noResponse").Select(s => (s.Id, Answers: answers[s.Product].Where(a => (a.Release is null || Same(a.Release, s.Release)) && (a.Function is null || a.Function == s.Function)).Select(a => a.Id).ToList())).Where(s => s.Answers.Count > 0).ToList();
        var since = await SupplierWaits.SaidSinceAsync(db, [.. silent.SelectMany(s => s.Answers.Prepend(s.Id)).Distinct()], ct);
        var answered = silent.Where(s => s.Answers.Exists(a => since[a] > since[s.Id])).Select(s => s.Id).ToHashSet();
        return [.. statements.Where(s => !answered.Contains(s.Id))];
    }

    internal static (string, string?) SameLetter(string product, string? reference) => (product.ToLowerInvariant(), reference);
    /// <summary>One letter can speak of several releases, each with an answer of its own. A side that names no release does not tell them apart.</summary>
    internal static bool SameRelease(string? a, string? b) => a is null || b is null || Same(a, b);

    private static ProductStatement Fact(EvidenceFact f, DateOnly today)
    {
        var a = JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json) ?? [];
        string? A(string name) => a.GetValueOrDefault(name);
        if (f.FactKind == FactKinds.SupplierResponse)
            return Supplier(f.Id, f.Product!, f.Release, A("function"), A("supplier"), A("response") ?? "other", A("targetRelease"),
                Date(A("committedDate")), f.Reference, f.EvidenceState) with
            { FollowUpDate = SupplierFollowUp.Of(a) };
        int? lead = int.TryParse(A("leadDays"), NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;
        var name = f.Release is null ? f.Product! : f.Product + " " + f.Release;
        var needs = new[] { ("needsSupplier", "the supplier"), ("needsEquipment", "new equipment"), ("needsOutage", "an outage") }.Where(n => A(n.Item1) == "true").Select(n => n.Item2).ToList();
        var summary = (lead is { } l ? $"Changing {name} takes {DateChecks.Days(l)}' notice" : $"How much notice a change to {name} takes is not stated")
            + (needs.Count == 0 ? "." : ". It needs " + string.Join(" and ", needs) + ".") + (A("notes") is { } notes ? " " + notes.TrimEnd('.') + "." : "");
        return new(f.Id, f.FactKind, f.Product!, f.Release, summary, null, null, null, null, null, lead, lead is { } days ? DateChecks.Add(today, days) : null, f.Reference, f.EvidenceState, lead > 0 || needs.Count > 0);
    }

    internal static DateOnly? Date(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static ProductStatement Supplier(Guid id, string product, string? release, string? function, string? supplier, string response, string? target, DateOnly? committed, string? reference, string state)
    {
        var name = release is null ? product : product + " " + release;
        var who = supplier ?? "The supplier";
        var about = function is null ? "" : $" ({Words(function)})";
        var summary = response switch
        {
            "plannedUpgrade" => $"{name} needs {(target is null ? "a newer release" : "release " + target)}{about}. {who} {(committed is { } d ? "promises it for " + DateChecks.D(d) : "has given no date")}.",
            "noResponse" => $"{who} has not answered about {name}{about}.",
            "notSupported" => $"{who} says {name} will not support this{about}.",
            "supported" => $"{who} says {name} supports this{about}.",
            _ => $"{who} made a statement about {name}{about}: {Words(response)}.",
        };
        return new(id, FactKinds.SupplierResponse, product, release, summary, function, supplier, response, target, committed, null, committed, reference, state, response is "plannedUpgrade" or "noResponse" or "notSupported");
    }

    /// <summary>The assets a service's segments name, directly or through a client group.</summary>
    public static async Task<HashSet<Guid>> AssetsOnPathAsync(CoveDbContext db, Guid serviceId, CancellationToken ct)
    {
        var segments = await db.ServiceSegments.AsNoTracking().Where(s => s.ServiceId == serviceId && s.RetiredAt == null).Select(s => new { s.TargetAssetId, s.InitiatorAssetId, s.InitiatorClientGroup }).ToListAsync(ct);
        var groups = segments.Where(s => s.InitiatorClientGroup != null).Select(s => s.InitiatorClientGroup!).Distinct().ToList();
        var members = await db.Assets.AsNoTracking().Where(a => a.RetiredAt == null && a.ClientGroup != null && groups.Contains(a.ClientGroup)).Select(a => a.Id).ToListAsync(ct);
        return [.. segments.SelectMany(s => new[] { s.TargetAssetId, s.InitiatorAssetId }).Where(a => a != null).Select(a => a!.Value), .. members];
    }

    /// <summary>Whether a statement about a product and release may be about this one. A release nobody stated rules nothing out.</summary>
    internal static bool IsAbout(string product, string? release, InstalledProduct i) => Same(i.Product, product) && (release is null || i.Release is null || Same(i.Release, release));

    /// <summary>What inventory lists of these products on the devices of each service's path, client groups included.</summary>
    internal static async Task<ILookup<Guid, InstalledProduct>> InstalledAsync(CoveDbContext db, IEnumerable<string> of, CancellationToken ct)
    {
        // Only the products somebody made a statement about are looked up, so a large software inventory is never read whole.
        var products = of.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var installs = (await db.Deployments.AsNoTracking().Where(d => d.RetiredAt == null && d.AssetId != null && products.Contains(d.Product)).Select(d => new { AssetId = d.AssetId!.Value, d.Product, d.Release }).ToListAsync(ct))
            .Concat(await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall && f.AssetId != null && f.Product != null && products.Contains(f.Product))
                .Select(f => new { AssetId = f.AssetId!.Value, Product = f.Product!, f.Release }).ToListAsync(ct)).ToList();
        var ids = installs.Select(i => i.AssetId).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => a.RetiredAt == null && ids.Contains(a.Id)).Select(a => new { a.Id, a.Name, a.ClientGroup }).ToDictionaryAsync(a => a.Id, ct);
        // Each service reads its own machines, so a product on many of them is not compared with every service.
        var (installsOn, members) = (installs.ToLookup(i => i.AssetId), assets.Values.Where(a => a.ClientGroup is not null).ToLookup(a => a.ClientGroup!, a => a.Id, StringComparer.OrdinalIgnoreCase));
        var segments = (await db.ServiceSegments.AsNoTracking().Where(s => s.RetiredAt == null && s.ServiceId != null).Select(s => new { ServiceId = s.ServiceId!.Value, s.TargetAssetId, s.InitiatorAssetId, s.InitiatorClientGroup }).ToListAsync(ct)).ToLookup(s => s.ServiceId);
        return (await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).Select(s => s.Id).ToListAsync(ct)).SelectMany(service =>
        {
            var direct = segments[service].SelectMany(s => new[] { s.TargetAssetId, s.InitiatorAssetId }).Where(a => a != null).Select(a => a!.Value).ToHashSet();
            var groups = segments[service].Where(s => s.InitiatorClientGroup != null).Select(s => s.InitiatorClientGroup!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return direct.Union(groups.SelectMany(g => members[g])).Where(assets.ContainsKey).SelectMany(id => installsOn[id])
                .Select(i => (service, Installed: new InstalledProduct(i.AssetId, assets[i.AssetId].Name, i.Product, i.Release)));
        }).ToLookup(x => x.service, x => x.Installed);
    }

    public static async Task<List<ServiceConstraintDto>> LoadAsync(CoveDbContext db, DateOnly today, CancellationToken ct) => await LoadAsync(db, await StatementsAsync(db, today, ct), ct);

    public static async Task<List<ServiceConstraintDto>> LoadAsync(CoveDbContext db, List<ProductStatement> statements, CancellationToken ct)
    {
        if (statements.Count == 0) return [];
        var installed = await InstalledAsync(db, statements.Select(s => s.Product), ct);
        var upgrades = (await (from c in db.UpgradeConsumers.AsNoTracking()
                               join u in db.SharedUpgrades.AsNoTracking() on c.UpgradeId equals u.Id
                               where u.Product != null && u.Status != "done" && u.Status != "cancelled"
                               select new { c.ServiceId, u.Product, u.TargetRelease }).ToListAsync(ct)).ToLookup(u => u.ServiceId);

        var result = new List<ServiceConstraintDto>();
        foreach (var service in await db.Services.AsNoTracking().Where(s => s.RetiredAt == null).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
        {
            var here = installed[service.Id];
            foreach (var s in statements)
            {
                var devices = here.Where(i => IsAbout(s.Product, s.Release, i)).Select(i => i.Device).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
                var planned = devices.Count == 0 && upgrades[service.Id].Any(u => Same(u.Product, s.Product) && (s.Release is null || !Same(u.TargetRelease, s.Release)));
                if (devices.Count == 0 && !planned) continue;
                result.Add(new(s.Id, service.Id, service.Name, s.Kind, s.Product, s.Release, planned ? "sharedUpgrade" : "installed", devices, s.Summary, s.Function, s.Supplier, s.Response, s.TargetRelease, s.CommittedDate, s.LeadDays, s.EarliestDate,
                    s.Reference, s.EvidenceState, s.HoldsUp));
            }
        }
        return result;
    }

    /// <summary>The latest date any statement allows, by the same rule as <see cref="TooLateFor"/>.</summary>
    public static DateOnly? NotBefore(IEnumerable<ServiceConstraintDto> constraints, string? purpose) =>
        constraints.Where(c => DateChecks.Concerns(c.Function, purpose)).Max(c => c.EarliestDate);

    /// <summary>Which statements are too late for a date. A supplier's statement about another function is left out; notice applies whatever the function.</summary>
    public static IEnumerable<string> TooLateFor(IEnumerable<ServiceConstraintDto> constraints, string? purpose, DateOnly due) =>
        constraints.Where(c => c.EarliestDate > due && DateChecks.Concerns(c.Function, purpose)).Select(c => c.Kind == FactKinds.ChangePath
            ? $"A change to {Name(c)} takes {DateChecks.Days(c.LeadDays!.Value)}' notice. Asked for today, that is {DateChecks.D(c.EarliestDate!.Value)}, after the due date of {DateChecks.D(due)}."
            : $"{c.Supplier ?? "The supplier"} promises {(c.TargetRelease is null ? "a newer release" : "release " + c.TargetRelease)} of {c.Product} for {DateChecks.D(c.EarliestDate!.Value)}, after the due date of {DateChecks.D(due)}.").Distinct();

    /// <summary>The statement that sets a date, in one sentence. Null when none allows exactly that date.</summary>
    public static string? Sets(IEnumerable<ServiceConstraintDto> constraints, string? purpose, DateOnly date) =>
        constraints.FirstOrDefault(c => c.EarliestDate == date && DateChecks.Concerns(c.Function, purpose)) is not { } c ? null : c.Kind == FactKinds.ChangePath
            ? $"A change to {Name(c)} takes {DateChecks.Days(c.LeadDays!.Value)}' notice."
            : $"{c.Supplier ?? "The supplier"} promises {(c.TargetRelease is null ? "a newer release" : "release " + c.TargetRelease)} of {c.Product} for {DateChecks.D(date)}.";

    private static string Name(ServiceConstraintDto c) => c.Release is null ? c.Product : c.Product + " " + c.Release;
}
