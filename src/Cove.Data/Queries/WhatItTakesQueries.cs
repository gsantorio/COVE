using Cove.Connectors.Readiness;
using Cove.Domain;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>
/// What each server that is not quantum-safe needs: a setting, an upgrade, a replacement, or nobody can say yet. Worked out from the
/// inventory of the site each time it is read, against the catalog this release came with. Nothing is stored.
/// </summary>
public sealed class WhatItTakesQueries(CoveDbContext db, TimeProvider clock)
{
    private sealed record Installed(Guid AssetId, string Product, string? Release, Guid Source, bool System);

    /// <summary>The same result, with an answer on every address a test has settled. One without a current test gets none: the test comes first.</summary>
    public async Task<CapabilityDto> AddAsync(CapabilityDto capability, CancellationToken ct)
    {
        var catalog = PqcCatalog.Current;
        var open = capability.Endpoints.Where(e => e.Status is "negative" or "conflicting").ToList();
        if (open.Count == 0) return Answered(_ => null);

        // One address can stand for the records of several connections, and so can the machine behind it.
        var ids = open.SelectMany(e => e.EndpointIds).Distinct().ToList();
        var places = await db.Endpoints.AsNoTracking().Where(e => ids.Contains(e.Id) || (e.SupersededById != null && ids.Contains(e.SupersededById.Value)))
            .Select(e => new { e.Id, e.SupersededById, e.AssetId }).ToListAsync(ct);
        var direct = places.Select(p => p.AssetId).Distinct().ToList();
        // An address only a scan found stays with the scan's own row. Where an inventory's row stands for that machine, it knows the software.
        direct = await db.Assets.AsNoTracking().Where(a => direct.Contains(a.Id)).Select(a => a.SupersededById ?? a.Id).Union(db.Assets.Where(a => direct.Contains(a.Id)).Select(a => a.Id)).ToListAsync(ct);
        var machines = await db.Assets.AsNoTracking().Where(a => direct.Contains(a.Id) || (a.SupersededById != null && direct.Contains(a.SupersededById.Value)))
            .Select(a => new { a.Id, a.SupersededById, a.OperatingSystem, a.SourceInstanceId, a.RetiredAt }).ToListAsync(ct);
        var assets = machines.Select(m => m.Id).ToList();
        var rowsOf = machines.ToLookup(m => m.SupersededById ?? m.Id, m => m.Id);
        var machinesOf = machines.SelectMany(m => rowsOf[m.SupersededById ?? m.Id].Select(row => (m.Id, Row: row))).ToLookup(x => x.Id, x => x.Row);
        var assetsOf = places.SelectMany(p => new[] { p.Id, p.SupersededById ?? p.Id }.Distinct().Select(id => (id, p.AssetId))).ToLookup(x => x.id, x => x.AssetId);

        // A row that was replaced by another connection's is retired too, but what it says still describes the machine.
        var deployed = db.Deployments.AsNoTracking().Where(d => (d.RetiredAt == null || d.SupersededById != null) && d.AssetId != null && assets.Contains(d.AssetId.Value) && d.FirstKnownAt <= capability.Window.AsOf);
        var facts = db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.SoftwareInstall && f.Product != null && f.AssetId != null && assets.Contains(f.AssetId.Value) && f.FirstKnownAt <= capability.Window.AsOf);
        // An inventory lists hundreds of programs for each machine and few of them matter, so the names are sorted out first.
        var known = (await deployed.Select(d => d.Product).Union(facts.Select(f => f.Product!)).ToListAsync(ct)).Where(catalog.Knows).ToList();
        var described = (await deployed.Select(d => d.AssetId!.Value).Union(facts.Select(f => f.AssetId!.Value)).ToListAsync(ct)).ToHashSet();
        var installed = (await deployed.Where(d => known.Contains(d.Product)).Select(d => new Installed(d.AssetId!.Value, d.Product, d.Release, d.SourceInstanceId, false)).ToListAsync(ct))
            .Concat((await facts.Where(f => known.Contains(f.Product!)).Select(f => new { AssetId = f.AssetId!.Value, Product = f.Product!, f.Release, f.SourceInstanceId, f.AttributesJson }).ToListAsync(ct))
                .Select(f => new Installed(f.AssetId, f.Product, f.Release, f.SourceInstanceId, f.AttributesJson.Contains("\"operatingSystem\"", StringComparison.Ordinal)))).ToLookup(i => i.AssetId);
        // The row holds the newest scan. For a period in the past the answer can rest on an earlier one, which the history has.
        var newest = open.Select(e => e.Evidence.FirstOrDefault()).OfType<ScanEvidenceDto>().ToList();
        var (rows, revisions) = (newest.Select(s => s.Id).ToList(), newest.Select(s => s.EvidenceId).OfType<Guid>().ToList());
        var contexts = await db.ScanResults.AsNoTracking().Where(s => rows.Contains(s.Id)).Select(s => new { s.Id, Revision = s.CurrentRevisionId, s.TestContext }).ToDictionaryAsync(s => (s.Id, s.Revision), s => s.TestContext, ct);
        var earlier = (await db.SourceRecordRevisions.AsNoTracking().Where(r => revisions.Contains(r.Id) && !db.ScanResults.Any(s => rows.Contains(s.Id) && s.CurrentRevisionId == r.Id)).Select(r => new { r.Id, r.ExtractJson }).ToListAsync(ct))
            .ToDictionary(r => r.Id, r => (Canonical.Deserialize(r.ExtractJson) as ScanResultRecord)?.TestContext);
        string? Context(ScanEvidenceDto s) => contexts.TryGetValue((s.Id, s.EvidenceId), out var now) ? now : s.EvidenceId is { } then ? earlier.GetValueOrDefault(then) : null;
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var ended = await SupportEndedAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        return Answered(endpoint =>
        {
            var own = endpoint.EndpointIds.SelectMany(id => assetsOf[id]).SelectMany(id => machinesOf[id]).ToHashSet();
            var software = own.SelectMany(id => installed[id])
                .Select(i => new SoftwareOnRecord(i.Product, i.Release, i.System ? OnRecord.System : OnRecord.Installed, sources.GetValueOrDefault(i.Source))).ToList();
            software.AddRange(machines.Where(m => own.Contains(m.Id) && !string.IsNullOrWhiteSpace(m.OperatingSystem)).Select(m => new SoftwareOnRecord(m.OperatingSystem!, null, OnRecord.System, sources.GetValueOrDefault(m.SourceInstanceId))));
            var last = endpoint.Evidence.FirstOrDefault();
            if (last is not null && PqcCatalog.Greeting(Context(last)) is { } greeting) software.Add(new(greeting, null, OnRecord.Greeting, last.Source));
            var old = last?.Notes.Any(n => n.StartsWith("result: ", StringComparison.Ordinal) && n.Contains("at most", StringComparison.Ordinal)) == true;
            return catalog.Judge(endpoint.Protocol == "SSH", software, own.Any(described.Contains), old, today, on => ended.GetValueOrDefault((on.Name.ToLowerInvariant(), on.Release)));
        });

        CapabilityDto Answered(Func<EndpointCapabilityDto, WhatItTakes?> judge) => capability with
        {
            CatalogReadOn = catalog.ReadOn,
            Endpoints = [.. capability.Endpoints.Select(e => e with
            {
                Takes = e.Status switch { "offered" => new(Takes.QuantumSafeNow, null, []), "negative" or "conflicting" => judge(e), _ => null },
            })],
        };
    }

    /// <summary>The same without products, versions and sources, for a role that may not read details.</summary>
    public static WhatItTakes? VerdictOnly(WhatItTakes? takes) => takes is null ? null : takes with { Step = null, Basis = [] };

    /// <summary>The day support ends for a product and release, where somebody recorded one.</summary>
    private async Task<Dictionary<(string, string?), DateOnly?>> SupportEndedAsync(CancellationToken ct) =>
        (await db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.ProductLifecycle && f.Product != null).ToListAsync(ct))
            .GroupBy(f => (f.Product!.ToLowerInvariant(), f.Release))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.ObservedAt).Select(f => EndOf(f.AttributesJson)).First());

    private static DateOnly? EndOf(string attributes)
    {
        using var json = System.Text.Json.JsonDocument.Parse(attributes);
        return json.RootElement.TryGetProperty("endOfSupportDate", out var date) && DateOnly.TryParse(date.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var day) ? day : null;
    }
}
