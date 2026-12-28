using Cove.Data.Certificates;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

public sealed record LifetimeSourceDto(string Title, string Url, DateOnly ReadOn);
/// <param name="Name">Null: no owner on record.</param>
/// <param name="RenewalsPerYear">One count for each step, in the order of the steps.</param>
public sealed record OwnerRenewalsDto(string? Name, int Certificates, IReadOnlyList<int> RenewalsPerYear);
/// <param name="Certificates">Those in use from public authorities.</param>
/// <param name="Longer">How many of them were issued for longer than their successor may last. They stay valid.</param>
/// <param name="Owners">Null when the reader may not see owners.</param>
public sealed record PublicLifetimesDto(LifetimeSourceDto Source, IReadOnlyList<LifetimeStep> Steps, int Certificates, int Longer, IReadOnlyList<int> RenewalsPerYear, IReadOnlyList<OwnerRenewalsDto>? Owners)
{
    /// <summary>Authorities among these that shorten their certificates before the rules do. The renewals count it.</summary>
    public IReadOnlyList<IssuerLifetimes> IssuerLimits { get; init; } = [];
}

/// <summary>The renewals that shorter public certificates bring, by the owner who does them.</summary>
public sealed class LifetimeQueries(CoveDbContext db)
{
    /// <param name="listed">The certificates as <see cref="InventoryQueries.CertificatesAsync"/> describes them.</param>
    public async Task<PublicLifetimesDto> OfAsync(IReadOnlyList<CertificateDto> listed, bool owners, CancellationToken ct)
    {
        var renewed = listed.Where(c => c.Issuer is { Renewed: true }).ToList();
        return Count(renewed, owners ? await OwnersAsync(renewed, ct) : null);
    }

    public static PublicLifetimesDto Count(IReadOnlyList<CertificateDto> renewed, IReadOnlyDictionary<Guid, string>? owners)
    {
        static IReadOnlyList<int> Renewals(IEnumerable<CertificateDto> some)
        {
            var lives = some.Select(c => (Days: c is { NotBefore: { } from, NotAfter: { } to } ? CertificateLifetimes.DaysOf(from, to) : (int?)null, Own: CertificateLifetimes.OwnOf(c.Issuer?.Organization))).ToList();
            return [.. CertificateLifetimes.Steps.Select(s => lives.Sum(c => CertificateLifetimes.RenewalsPerYear(c.Days, CertificateLifetimes.LongestOn(new(s.From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), c.Own))))];
        }
        var groups = owners is null ? null : renewed.GroupBy(c => owners.GetValueOrDefault(c.Id)).Select(g => new OwnerRenewalsDto(g.Key, g.Count(), Renewals(g)))
            .OrderBy(g => g.Name is null).ThenByDescending(g => g.RenewalsPerYear[^1]).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(new(CertificateLifetimes.SourceTitle, CertificateLifetimes.SourceUrl, CertificateLifetimes.ReadOn), CertificateLifetimes.Steps, renewed.Count, renewed.Count(c => c.RenewalLimitDays is not null), Renewals(renewed), groups)
        {
            IssuerLimits = [.. renewed.Select(c => CertificateLifetimes.OwnOf(c.Issuer?.Organization)).OfType<IssuerLifetimes>().Distinct()],
        };
    }

    /// <summary>A certificate has no owner of its own: it is the owner of the system at the address that presents it. Several owners are one group, as they share the work.</summary>
    private async Task<Dictionary<Guid, string>> OwnersAsync(List<CertificateDto> renewed, CancellationToken ct)
    {
        static string Place(string host, int port) => $"{host.ToLowerInvariant()}:{port}";
        var hosts = renewed.SelectMany(c => c.Uses).Select(u => u.Hostname).OfType<string>().Distinct().ToList();
        if (hosts.Count == 0) return [];
        // The system whose service people reach there, as in the Owner column of the page.
        var places = await (from g in db.ServiceSegments.AsNoTracking()
                            where g.RetiredAt == null && g.InitiatorClientGroup != null
                            join e in db.Endpoints.AsNoTracking() on g.TargetEndpointId equals e.Id
                            where e.Hostname != null && hosts.Contains(e.Hostname)
                            join s in db.Services.AsNoTracking() on g.ServiceId equals s.Id
                            join o in db.OwnerAssignments.AsNoTracking() on s.SystemId equals o.SubjectId
                            where o.SubjectKind == "system" && o.Responsibility == "service" && o.EffectiveTo == null
                            select new { e.Hostname, e.Port, o.SubjectId, o.EffectiveFrom, Name = o.OwnerName ?? o.OwnerReference ?? "Unnamed owner" }).ToListAsync(ct);
        var at = places.GroupBy(p => (Place(p.Hostname!, p.Port), p.SubjectId)).Select(g => (Place: g.Key.Item1, g.MaxBy(p => p.EffectiveFrom)!.Name)).ToLookup(p => p.Place, p => p.Name);
        return renewed.Select(c => (c.Id, Names: c.Uses.Where(u => u.Hostname is not null && u.Port is not null).SelectMany(u => at[Place(u.Hostname!, u.Port!.Value)]).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(x => x.Names.Count > 0).ToDictionary(x => x.Id, x => string.Join(", ", x.Names));
    }
}
