using Cove.Data.Queries;
using Cove.Domain.Normalized;
using Cove.Domain.Planning;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

/// <param name="LinkedBy">For a supplier's product: what ties the service to it, as in <see cref="ServiceConstraintDto"/>. Null elsewhere.</param>
public sealed record WaitingServiceDto(Guid Id, string Name, string? LinkedBy = null);

/// <param name="Id">The supplier's statement.</param>
/// <param name="NoAnswerSince">For noResponse: when it was first on record, without another answer since.</param>
/// <param name="NoticeDays">The longest notice an owner stated for a change to this product. It counts on top of what the supplier says.</param>
/// <param name="BomId">The newest bill of materials of exactly this product and release that lists cryptography.</param>
/// <param name="NotQuantumSafe">The algorithms in that bill that are not quantum-safe. Null without such a bill.</param>
public sealed record WaitedProductDto(Guid Id, string Product, string? Release, string? Function, string Response, string? TargetRelease, DateOnly? PromisedDate, DateOnly? NoAnswerSince, int? NoAnswerDays,
    DateOnly? FollowUpDate, int? NoticeDays, string? Reference, string EvidenceState, IReadOnlyList<WaitingServiceDto> Services, Guid? BomId, IReadOnlyList<string>? NotQuantumSafe);

/// <param name="LatestDate">The latest date this supplier promised for any of these products. Null when it promised none.</param>
/// <param name="Request">A request to this supplier, for a person to correct and send.</param>
public sealed record SupplierWaitDto(string Supplier, DateOnly? LatestDate, IReadOnlyList<WaitedProductDto> Products, string Request);

/// <param name="Blockers">Everything that holds systems up, these suppliers included, ranked by what each one frees.</param>
/// <param name="WithoutService">Statements that would hold work up, about products that no service on record uses.</param>
public sealed record SupplierWaitsDto(DateOnly AsOf, IReadOnlyList<SupplierWaitDto> Items, int Total, int WithoutService, string PurchaseClause, IReadOnlyList<BlockerDto> Blockers, NotKnownDto NotKnown);

/// <summary>Which suppliers hold work up, since when, what they promised and which services wait. The facts are those of <see cref="ServiceConstraints"/>, seen from the supplier.</summary>
public sealed class SupplierWaits(CoveDbContext db, CbomQueries cboms, ScopeQueries scope, WhatItTakesQueries takes, TimeProvider clock)
{
    public async Task<SupplierWaitsDto> LoadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var statements = await ServiceConstraints.StatementsAsync(db, today, ct);
        var constraints = await ServiceConstraints.LoadAsync(db, statements, ct);
        var services = constraints.ToLookup(c => c.Id, c => new WaitingServiceDto(c.ServiceId, c.ServiceName, c.LinkedBy));
        var holding = statements.Where(s => s.Kind == FactKinds.SupplierResponse && s.HoldsUp).ToList();
        var waited = holding.Where(s => services.Contains(s.Id)).ToList();
        var since = await SaidSinceAsync(db, [.. waited.Where(s => s.Response == "noResponse").Select(s => s.Id)], ct);
        var bills = await BillsAsync(waited, ct);
        var unsafeOf = await cboms.NotQuantumSafeAsync([.. bills.Values.Distinct()], ct);

        var items = waited.GroupBy(NameOf, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var products = g.Select(s =>
            {
                DateOnly? asked = since.TryGetValue(s.Id, out var at) ? DateOnly.FromDateTime(at.UtcDateTime) : null;
                Guid? bill = bills.TryGetValue(s.Id, out var b) && unsafeOf.ContainsKey(b) ? b : null;
                var notice = statements.Where(c => c.Kind == FactKinds.ChangePath && c.LeadDays > 0 && Same(c.Product, s.Product) && (c.Release is null || s.Release is null || Same(c.Release, s.Release))).Max(c => c.LeadDays);
                return new WaitedProductDto(s.Id, s.Product, s.Release, s.Function, s.Response!, s.TargetRelease, s.CommittedDate, asked, asked is { } a ? Math.Max(0, today.DayNumber - a.DayNumber) : null,
                    s.FollowUpDate, notice, s.Reference, s.EvidenceState, [.. services[s.Id]], bill, bill is { } id ? unsafeOf[id] : null);
            }).OrderByDescending(p => p.PromisedDate ?? DateOnly.MinValue).ThenByDescending(p => p.NoAnswerDays).ThenBy(p => p.Product, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id).ToList();
            return new SupplierWaitDto(g.Key, products.Max(p => p.PromisedDate), products, SupplierRequest.Text([.. products.Select(p => new RequestedProduct(Name(p), Said(p), p.Reference, p.NotQuantumSafe, [.. p.Services.Select(x => x.Name)]))]));
        }).OrderByDescending(w => w.LatestDate ?? DateOnly.MinValue).ThenByDescending(w => w.Products.Max(p => p.NoAnswerDays) ?? -1).ThenBy(w => w.Supplier, StringComparer.OrdinalIgnoreCase).ToList();
        // One supplier has one row, however its name is written.
        var spelled = items.ToDictionary(i => i.Supplier, i => i.Supplier, StringComparer.OrdinalIgnoreCase);
        var (blockers, notKnown) = await Blockers.LoadAsync(db, scope, takes, [.. waited.Select(s => s with { Supplier = spelled[NameOf(s)] })], constraints, now, ct);
        return new(today, items, items.Count, holding.Count - waited.Count, SupplierRequest.PurchaseClause, blockers, notKnown);
    }

    internal static string NameOf(ProductStatement s) => s.Supplier ?? "Not stated";

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Name(WaitedProductDto p) => p.Release is null ? p.Product : p.Product + " " + p.Release;

    private static string? Said(WaitedProductDto p) => p.Response switch
    {
        "noResponse" => null,
        "notSupported" => "You told us it will not support this.",
        _ => $"You {(p.PromisedDate is { } d ? $"promised {Target(p)} for {DateChecks.D(d)}" : $"announced {Target(p)} without a date")}.",
    };
    private static string Target(WaitedProductDto p) => p.TargetRelease is null ? "a newer release" : "release " + p.TargetRelease;

    /// <summary>
    /// A file that is delivered again carries a new date, so the date on the row says when somebody last looked. The revisions behind it say
    /// since when the supplier has said this, or has not answered: the oldest one with nothing else after it. An owner can also state the day.
    /// </summary>
    internal static async Task<Dictionary<Guid, DateTimeOffset>> SaidSinceAsync(CoveDbContext db, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = (await db.EvidenceFacts.AsNoTracking().Where(f => ids.Contains(f.Id)).Select(f => new { f.Id, f.SourceInstanceId, f.NativeKey, f.ValidFrom, f.ObservedAt, f.FirstKnownAt }).ToListAsync(ct))
            .Concat(await db.SupplierStatements.AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.SourceInstanceId, s.NativeKey, ValidFrom = (DateOnly?)null, s.ObservedAt, s.FirstKnownAt }).ToListAsync(ct)).ToList();
        var keys = rows.Select(r => r.NativeKey).Distinct().ToList();
        var kinds = new[] { RecordKinds.EvidenceFact, RecordKinds.SupplierStatement };
        var revisions = (await db.SourceRecordRevisions.AsNoTracking().Where(r => kinds.Contains(r.RecordKind) && keys.Contains(r.NativeKey)).Select(r => new { r.SourceInstanceId, r.NativeKey, At = r.ObservedAt ?? r.IngestedAt, r.ExtractJson }).ToListAsync(ct))
            .ToLookup(r => (r.SourceInstanceId, r.NativeKey));
        return rows.ToDictionary(r => r.Id, r =>
        {
            if (r.ValidFrom is { } stated) return new DateTimeOffset(stated.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var said = revisions[(r.SourceInstanceId, r.NativeKey)].OrderByDescending(x => x.At).Select(x => (x.At, Response: Response(x.ExtractJson))).ToList();
            return said.Count == 0 ? r.ObservedAt ?? r.FirstKnownAt : said.TakeWhile(x => x.Response == said[0].Response).Last().At;
        });
    }

    private static string? Response(string extract) => Canonical.Deserialize(extract) switch
    {
        SupplierStatementRecord s => s.StatementKind,
        EvidenceFactRecord f => f.Attributes.GetValueOrDefault("response"),
        _ => null,
    };

    /// <summary>The newest bill for each statement, by the exact product and release. A bill of another release says nothing about this one.</summary>
    private async Task<Dictionary<Guid, Guid>> BillsAsync(List<ProductStatement> statements, CancellationToken ct)
    {
        var names = statements.Select(s => s.Product.ToLowerInvariant()).Distinct().ToList();
        if (names.Count == 0) return [];
        var bills = await db.BomDocuments.AsNoTracking().Where(d => d.RetiredAt == null && d.RootName != null && names.Contains(d.RootName.ToLower())
                && db.BomComponents.Any(c => c.DocumentId == d.Id && c.RetiredAt == null && c.CryptoAssetType != null))
            .OrderByDescending(d => d.FirstKnownAt).ThenBy(d => d.Id).Select(d => new { d.Id, d.RootName, d.RootVersion }).ToListAsync(ct);
        return statements.Select(s => (s.Id, Bill: bills.Find(b => Same(b.RootName, s.Product) && Same(b.RootVersion, s.Release)))).Where(x => x.Bill is not null).ToDictionary(x => x.Id, x => x.Bill!.Id);
    }
}
