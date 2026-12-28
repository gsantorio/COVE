using System.Globalization;
using System.Text.Json;
using Cove.Connectors.CodeScan;
using Cove.Connectors.Readiness;
using Cove.Data.Planning;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>One recorded module validation, judged. The certificate's lines are what a person copied from NIST.</summary>
/// <param name="CertificateUrl">The certificate's page at NIST, where the reference is a certificate number.</param>
/// <param name="PostQuantum">Null when the record states no algorithms.</param>
/// <param name="CheckedOn">The day somebody last looked it up.</param>
/// <param name="Installed">The releases of the product that inventory lists on machines of the service, "Not on record" for one without a release. Empty in a list for the whole site.</param>
public sealed record ModuleValidationDto(Guid Id, string Product, string? Release, string? Certificate, string? CertificateUrl, string? Standard, string? ModuleName, string? ModuleVersion, string? Environment, string? Mode,
    string? StatusOnRecord, string Verdict, string Reason, IReadOnlyList<string>? PostQuantum, DateOnly? CheckedOn, string? Reference, string EvidenceState, IReadOnlyList<string> Installed);

public sealed record ServiceAgilityDto(Guid ServiceId, string Verdict, IReadOnlyList<AgilityFact> Facts, IReadOnlyList<ModuleValidationDto> Modules);

/// <summary>
/// How each system's cryptography can change, and what the validations of its modules are worth. Both are worked out from what is on record
/// each time they are read, by <see cref="Agility"/> and <see cref="ModuleValidation"/>. The site is the one in scope, by row-level security.
/// </summary>
public sealed class AgilityQueries(CoveDbContext db, ScopeQueries scope, WhatItTakesQueries takes, TimeProvider clock)
{
    private sealed record Stated(EvidenceFact Fact, Dictionary<string, string> Said)
    {
        public string? this[string name] => Said.GetValueOrDefault(name);
        public string Name => Fact.Release is null ? Fact.Product ?? Fact.SubjectKey : Fact.Product + " " + Fact.Release;
    }

    private async Task<List<Stated>> StatedAsync(DateOnly today, CancellationToken ct, params string[] kinds) =>
        [.. (await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && kinds.Contains(f.FactKind) && (f.ValidTo == null || f.ValidTo >= today)).OrderBy(f => f.Product).ThenBy(f => f.Release).ThenBy(f => f.NativeKey).ToListAsync(ct))
            .Select(f => new Stated(f, JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json) ?? []))];

    /// <summary>Every validation on record, whether or not a system runs the module.</summary>
    public async Task<List<ModuleValidationDto>> ModulesAsync(CancellationToken ct)
    {
        var today = Today;
        return [.. (await StatedAsync(today, ct, FactKinds.ModuleValidation)).Select(s => Module(s, today, null))];
    }

    /// <summary>One service, or every service of the site. A service nobody described is in the result, with "not known".</summary>
    /// <param name="code">Whether the reader may read code reviews. Without that right no review counts, and none is mentioned.</param>
    public async Task<List<ServiceAgilityDto>> ServicesAsync(Guid? serviceId, QueryWindow window, bool code, CancellationToken ct)
    {
        var services = await db.Services.AsNoTracking().Where(s => s.RetiredAt == null && (serviceId == null || s.Id == serviceId)).OrderBy(s => s.Name).ThenBy(s => s.Id).Select(s => new { s.Id, s.SystemId }).ToListAsync(ct);
        if (services.Count == 0) return [];
        var today = Today;
        var facts = await StatedAsync(today, ct, FactKinds.ChangePath, FactKinds.ProductLifecycle, FactKinds.SigningTrust, FactKinds.ModuleValidation);
        var products = facts.Where(f => f.Fact.Product is not null).ToList();
        var installed = await ServiceConstraints.InstalledAsync(db, products.Select(f => f.Fact.Product!), ct);
        var ids = services.Select(s => s.Id).ToList();
        var places = (await db.ServiceSegments.AsNoTracking().Where(g => g.RetiredAt == null && g.ServiceId != null && ids.Contains(g.ServiceId.Value) && g.TargetEndpointId != null).Select(g => new { ServiceId = g.ServiceId!.Value, Endpoint = g.TargetEndpointId!.Value }).ToListAsync(ct)).ToLookup(g => g.ServiceId, g => g.Endpoint);
        var servers = (places.Count == 0 ? [] : (await takes.AddAsync(await scope.CapabilityAsync(window, ct), ct)).Endpoints).SelectMany(e => e.EndpointIds.Select(id => (id, e))).ToLookup(x => x.id, x => x.e);
        var appliances = PqcCatalog.Current.Products.Where(p => p.Kind == ProductKind.Appliance).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var reviews = code ? await FixedInCodeAsync([.. services.Select(s => s.SystemId).OfType<Guid>().Distinct()], ct) : Enumerable.Empty<(Guid, AgilityFact)>().ToLookup(x => x.Item1, x => x.Item2);

        return [.. services.Select(service =>
        {
            var here = installed[service.Id].ToList();
            var about = products.Where(f => here.Exists(i => ServiceConstraints.IsAbout(f.Fact.Product!, f.Fact.Release, i))).ToList();
            var found = new List<AgilityFact?>();
            // What the owner says about the software of a machine answers for that machine where the catalog cannot.
            var answered = new HashSet<Guid>();
            foreach (var f in about.Where(f => f.Fact.FactKind == FactKinds.ChangePath))
            {
                found.Add(Agility.FromChangePath(f["pathKind"], f["needsEquipment"] == "true", f.Name, int.TryParse(f["leadDays"], NumberStyles.None, CultureInfo.InvariantCulture, out var days) ? days : null, f.Fact.EvidenceState, f.Fact.Reference));
                answered.UnionWith(here.Where(i => ServiceConstraints.IsAbout(f.Fact.Product!, f.Fact.Release, i)).Select(i => i.AssetId));
            }
            found.AddRange(about.Where(f => f.Fact.FactKind == FactKinds.ProductLifecycle).Select(f => Agility.FromLifecycle(ServiceConstraints.Date(f["endOfSupportDate"]), f.Name, today, f.Fact.EvidenceState, f.Fact.Reference)));
            found.AddRange(facts.Where(f => f.Fact.FactKind == FactKinds.SigningTrust && (f.Fact.ServiceId == service.Id || (f.Fact.SystemId is { } system && system == service.SystemId) || (f.Fact.SubjectType == FactSubjects.Product && about.Contains(f))))
                .Select(f => Agility.FromTrust(f["purpose"], f["anchorUpdatable"], f.Name, f.Fact.EvidenceState, f.Fact.Reference)));
            foreach (var e in places[service.Id].SelectMany(id => servers[id]).DistinctBy(e => e.EndpointId))
                if (Agility.FromServer(e.Takes, e.Takes?.Basis.FirstOrDefault() is { } decided && appliances.Contains(decided.Product), $"{e.Hostname ?? e.AssetName}:{e.Port}") is { } fact && (fact.Verdict != AgilityVerdict.NotKnown || !answered.Contains(e.AssetId)))
                    found.Add(fact);
            if (service.SystemId is { } own) found.AddRange(reviews[own]);
            var agility = Agility.Of(found.OfType<AgilityFact>());
            return new ServiceAgilityDto(service.Id, agility.Verdict, agility.Facts, Modules([.. products.Where(f => f.Fact.FactKind == FactKinds.ModuleValidation)], here, today));
        })];
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>The newest review of each project tied to these systems, where it found an algorithm written in a program.</summary>
    private async Task<ILookup<Guid, AgilityFact>> FixedInCodeAsync(List<Guid> systems, CancellationToken ct)
    {
        var newest = await db.CodeScans.AsNoTracking().Where(s => s.SystemId != null && systems.Contains(s.SystemId.Value)
            && !db.CodeScans.Any(o => o.SystemId == s.SystemId && o.NameKey == s.NameKey && (o.UploadedAt > s.UploadedAt || (o.UploadedAt == s.UploadedAt && o.Id.CompareTo(s.Id) > 0)))).Select(s => new { s.Id, s.Name, SystemId = s.SystemId!.Value }).ToListAsync(ct);
        var ids = newest.Select(s => s.Id).ToList();
        var counts = (await db.CodeScanFindings.AsNoTracking().Where(f => ids.Contains(f.CodeScanId) && f.Classification == CryptoClass.Classical).GroupBy(f => new { f.CodeScanId, f.Path, f.RuleId }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            .Where(g => CodeRules.Current.IsFixedInCode(g.Key.Path, g.Key.RuleId)).GroupBy(g => g.Key.CodeScanId).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        return newest.Select(s => (s.SystemId, Fact: Agility.FromCode(s.Name, counts.GetValueOrDefault(s.Id)))).Where(x => x.Fact is not null).ToLookup(x => x.SystemId, x => x.Fact!);
    }

    /// <summary>
    /// The validations of the modules these machines run. A certificate is about one exact version, so a record about another release than the
    /// installed one never says "validated" here, and neither does one whose release nobody recorded.
    /// </summary>
    private static List<ModuleValidationDto> Modules(IReadOnlyList<Stated> records, IReadOnlyList<InstalledProduct> here, DateOnly today)
    {
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var result = new List<ModuleValidationDto>();
        foreach (var product in records.GroupBy(r => r.Fact.Product!, StringComparer.OrdinalIgnoreCase))
        {
            var releases = here.Where(i => Same(i.Product, product.Key)).Select(i => i.Release).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var open = releases.Where(r => r is null || !product.Any(f => Same(f.Fact.Release, r))).ToList();
            foreach (var record in product)
            {
                if (record.Fact.Release is { } exact && releases.Exists(r => Same(r, exact))) result.Add(Module(record, today, [exact]));
                if (open.Count == 0) continue;
                var judged = Module(record, today, [.. open.Select(r => r ?? "Not on record")]);
                // The word "revoked" or "historical" about another release is no verdict on this one either.
                result.Add(judged with
                {
                    Verdict = ModuleVerdict.NotKnown,
                    Reason = record.Fact.Release is null ? "The record names no release, so it is not known whether it covers the one installed."
                    : open.TrueForAll(r => r is null) ? $"The record is about release {record.Fact.Release}. The installed release is not on record."
                    : $"The record is about release {record.Fact.Release}. Installed: {string.Join(", ", open.OfType<string>())}."
                });
            }
        }
        return result;
    }

    private static ModuleValidationDto Module(Stated s, DateOnly today, IReadOnlyList<string>? installed)
    {
        var certificate = s["validationReference"];
        var judged = ModuleValidation.Judge(certificate, s["standard"], s["status"], ServiceConstraints.Date(s["sunsetDate"]), s["approvedAlgorithms"], today);
        var number = certificate?.Trim().TrimStart('#');
        return new(s.Fact.Id, s.Fact.Product ?? s.Fact.SubjectKey, s.Fact.Release, certificate, number is { Length: > 0 and <= 6 } && number.All(char.IsAsciiDigit) ? $"{ModuleValidation.Program}/certificate/{number}" : null, s["standard"], s["moduleName"], s["moduleVersion"],
            s["operatingEnvironment"], s["mode"], s["status"], judged.Verdict, judged.Reason, judged.PostQuantum, ServiceConstraints.Date(s["assuranceReviewDate"]), s.Fact.Reference, s.Fact.EvidenceState, installed ?? []);
    }
}
