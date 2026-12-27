using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>When the source records say the certificate of <see cref="Use"/> was seen, first and last in the window that was asked for.</summary>
internal sealed class CertificateSighting
{
    public required CertificateUse Use { get; init; }
    public required DateTimeOffset? First { get; init; }
    public required DateTimeOffset? Last { get; init; }
}

internal static class CertificateSightings
{
    /// <summary>
    /// A certificate that stays in place has a row for its first and its latest sighting. The source records hold those in between, so a
    /// row outside a window can stand for sightings inside it. Answers the rows that do, as far as it was known at <paramref name="asOf"/>.
    /// A certificate seen in one connection is an event of its own, and each has its row.
    /// </summary>
    /// <param name="outside">The rows that are not in the window themselves.</param>
    public static IQueryable<CertificateSighting> Between(CoveDbContext db, IQueryable<CertificateUse> outside, DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset asOf) =>
        (from u in outside
         where u.FlowRunId == null && u.ObservedAt != null
         join r in db.SourceRecordRevisions.AsNoTracking() on u.SourceRevisionId equals r.Id
         // Each is one look into the index, however often the certificate was seen.
         select new CertificateSighting
         {
             Use = u,
             First = db.SourceRecordRevisions.Where(h => h.SourceInstanceId == r.SourceInstanceId && h.RecordKind == r.RecordKind && h.NativeKey == r.NativeKey && !h.AmbiguousContent
                 && h.IngestedAt <= asOf && (start == null || h.ObservedAt >= start) && (end == null || h.ObservedAt < end)).Min(h => h.ObservedAt),
             Last = db.SourceRecordRevisions.Where(h => h.SourceInstanceId == r.SourceInstanceId && h.RecordKind == r.RecordKind && h.NativeKey == r.NativeKey && !h.AmbiguousContent
                 && h.IngestedAt <= asOf && (start == null || h.ObservedAt >= start) && (end == null || h.ObservedAt < end)).Max(h => h.ObservedAt),
         }).Where(s => s.Last != null);
}
