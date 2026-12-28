using System.Text.Json;
using Cove.Connectors.CycloneDx;
using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>One key, certificate or algorithm of a sign-in or domain file, judged with today's registry.</summary>
/// <param name="Basis">read: from the certificate or key in the file. stated: the file only says so.</param>
public sealed record IdentityUseDto(string Kind, string Use, string? For, string Name, string Classification, string? Weakness, string? WeaknessReason, string? UnknownReason, string? Note, string Basis,
    string? KeyId, string? CertificateSha256, string? CertificateName, DateTimeOffset? NotAfter);
/// <param name="Origin">One of <see cref="IdentityOrigin"/>.</param>
/// <param name="UnresolvedReason">Why the system the person named could not be found. Null when none was named.</param>
public sealed record IdentitySourceDto(Guid Id, string Origin, string Name, CbomSystemDto? System, string? UnresolvedReason, string EvidenceState, DateTimeOffset? SavedAt, string Source, IReadOnlyList<IdentityUseDto> Uses);
public sealed record IdentityListDto(IReadOnlyList<IdentitySourceDto> Items, int Total, bool Cut, string NamesRead);

/// <summary>
/// What signs outside TLS: sign-in tokens, SAML messages and DNS zones, as public files state it. A list of its own. The key exchange of a
/// system never reads from here.
/// </summary>
public sealed class IdentityQueries(CoveDbContext db)
{
    public const int MaxRows = 500;

    internal sealed record Judgment(IdentityItem Item, IdentityClass Class);
    internal sealed record Source(EvidenceFact Row, string Origin, string Name, IReadOnlyList<Judgment> Judged);

    /// <param name="tied">Only what is about a system of the site.</param>
    internal static async Task<List<Source>> ReadAsync(CoveDbContext db, DateTimeOffset asOf, Guid? serviceId, CancellationToken ct, int? limit = null, bool tied = false)
    {
        var q = db.EvidenceFacts.AsNoTracking().Where(f => f.RetiredAt == null && f.FactKind == FactKinds.IdentitySignatures && f.FirstKnownAt <= asOf && (serviceId == null || f.ServiceId == serviceId) && (!tied || f.ServiceId != null))
            .OrderBy(f => f.SubjectKey).ThenBy(f => f.Id).AsQueryable();
        if (limit is { } most) q = q.Take(most);
        return [.. (await q.ToListAsync(ct)).Select(f =>
        {
            var stated = JsonSerializer.Deserialize<Dictionary<string, string>>(f.AttributesJson, Canonical.Json) ?? [];
            var (origin, name) = (stated.GetValueOrDefault("origin", ""), stated.GetValueOrDefault("name", f.SubjectKey));
            var items = stated.TryGetValue("items", out var json) ? JsonSerializer.Deserialize<List<IdentityItem>>(json, Canonical.Json) ?? [] : [];
            return new Source(f, origin, name, [.. items.Select(i => new Judgment(i, AlgorithmRegistry.ClassifyIdentity(origin, i)))]);
        })];
    }

    public async Task<IdentityListDto> ListAsync(DateTimeOffset asOf, Guid? serviceId, CancellationToken ct)
    {
        var rows = await ReadAsync(db, asOf, serviceId, ct, MaxRows + 1);
        var ids = rows.Select(r => r.Row.ServiceId).OfType<Guid>().Distinct().ToList();
        var services = await db.Services.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var sources = await db.SourceInstances.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var items = rows.Take(MaxRows).Select(r => new IdentitySourceDto(r.Row.Id, r.Origin, r.Name, r.Row.ServiceId is { } s && services.TryGetValue(s, out var system) ? new(s, system) : null, r.Row.UnresolvedReason,
            r.Row.EvidenceState, r.Row.ObservedAt, sources.GetValueOrDefault(r.Row.SourceInstanceId, ""), [.. r.Judged.Select(Dto)])).ToList();
        return new(items, items.Count, rows.Count > MaxRows, AlgorithmRegistry.IdentityNamesRead);
    }

    private static IdentityUseDto Dto(Judgment j)
    {
        var (item, read) = (j.Item, j.Class.Algorithm);
        return new(item.Kind, item.Use, item.For, j.Class.Name, AlgorithmRegistry.Verdict(read.Classification, read.Weakness is not null), read.Weakness, read.WeaknessReason, read.UnknownReason, j.Class.Note,
            item.Kind == IdentityKind.Algorithm ? "stated" : "read", item.KeyId, item.CertificateSha256, item.CertificateName, item.NotAfter);
    }

    /// <summary>As assets of a system's cryptography list. A certificate is judged as every certificate there: by its key and the signature on it.</summary>
    internal static IEnumerable<CbomAsset> Assets(Source source) => source.Judged.Select(j =>
    {
        var (item, read) = (j.Item, j.Class.Algorithm);
        CbomAsset Asset(string key, string type, string name, string? function, string verdict, bool weak, string? reason) =>
            new(key, type, name, function, verdict, weak, EvidenceState.Declared, CbomOrigin.Identity, source.Name, 1, null, null, reason, null);
        if (item.CertificateSha256 is not { } sha)
            return Asset(Cbom.KeyOf(CbomAssetType.Algorithm, Cbom.Canonical(read, j.Class.Name), j.Class.Function), CbomAssetType.Algorithm, j.Class.Name, j.Class.Function, read.Classification, read.Weakness is not null, read.UnknownReason);
        var (key, signature) = (AlgorithmRegistry.ClassifySignature(item.KeyAlgorithm, item.KeyBits), AlgorithmRegistry.ClassifySignature(item.SignatureAlgorithm));
        var verdict = Cbom.OfCertificate(key, signature);
        return Asset(Cbom.KeyOf(CbomAssetType.Certificate, sha, null), CbomAssetType.Certificate, item.CertificateName ?? "Certificate " + sha[..12], null, verdict, key.Weakness is not null || signature.Weakness is not null,
            verdict == CryptoClass.Unknown ? key.UnknownReason ?? signature.UnknownReason : null) with
        { Certificate = new(sha, item.CertificateName, null, null, item.NotAfter) };
    });
}
