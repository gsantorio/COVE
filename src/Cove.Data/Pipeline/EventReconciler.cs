using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// One connection event is counted once, however many sources saw it: a network sensor and the computer itself, or both
/// computers. Two records are the same event when the client's address and port, the server's address and port and the
/// time agree, and nothing either of them read from the handshake contradicts the other. Where a source gives no client
/// address and port, only the same computer, program, server name and exact time will do. One record counts and the other
/// names it; both stay as evidence. Two records of one source are never taken for one event.
/// </summary>
public sealed class EventReconciler(CoveDbContext db)
{
    /// <summary>Two clocks and two places on the network. The same client port to the same server is not used again this soon.</summary>
    private static readonly TimeSpan Drift = TimeSpan.FromSeconds(5);

    private sealed record Seen(Flow Flow, FlowRevision Rev)
    {
        public DateTimeOffset? At { get; } = Rev.FirstSeen ?? Rev.ObservedAt;
        public string? Client { get; } = Clean(Rev.SourceAddress);
        public string? Server { get; } = Clean(Rev.DestinationAddress);
        public string? Name { get; } = Clean(Rev.Sni);
        public string Transport { get; } = Rev.Transport ?? "TCP";
        public string? Group { get; } = Rev.SelectedGroup is null && Rev.SelectedGroupId is null ? null : AlgorithmRegistry.ClassifyGroup(Rev.SelectedGroup, Rev.SelectedGroupId) is var g && g.NumericId is { } n ? n.ToString() : g.RawName.ToLowerInvariant();
        public bool Sensor { get; } = Flow.Computer.StartsWith("zeek:", StringComparison.OrdinalIgnoreCase);
        /// <summary>The computer that opened the connection knows most about it, then a sensor in between, then the far side.</summary>
        public int Rank => Rev.ObservedRole == ObservedRole.Server ? 2 : Sensor ? 1 : 0;
        private static string? Clean(string? s) => s?.Trim().TrimEnd('.').ToLowerInvariant() is { Length: > 0 } v ? v : null;
    }

    private static bool Agree(string? a, string? b) => a is null || b is null || a == b;

    private static bool SameEvent(Seen a, Seen b)
    {
        if (a.Rev.DestinationPort is null || a.Rev.DestinationPort != b.Rev.DestinationPort || a.Transport != b.Transport || a.At is not { } x || b.At is not { } y) return false;
        // The server: the same address, or the same name when one of them gives no address.
        if (a.Server is not null && b.Server is not null ? a.Server != b.Server : a.Name is null || a.Name != b.Name) return false;
        if (!Agree(a.Name, b.Name) || !Agree(a.Group, b.Group) || !Agree(a.Rev.ProtocolVersion, b.Rev.ProtocolVersion)) return false;
        // Cipher suites are compared only where both use the IANA name; tools have names of their own for older ones.
        if (a.Rev.CipherSuiteName is { } c && b.Rev.CipherSuiteName is { } d && c.StartsWith("TLS_", StringComparison.Ordinal) && d.StartsWith("TLS_", StringComparison.Ordinal) && c != d) return false;
        if (a.Client is not null && b.Client is not null && a.Rev.SourcePort is > 0 && b.Rev.SourcePort is > 0)
            return a.Client == b.Client && a.Rev.SourcePort == b.Rev.SourcePort && (x - y).Duration() <= Drift;
        return x == y && a.Rev.ObservedRole == b.Rev.ObservedRole && a.Name == b.Name && a.Rev.ProcessName is not null && a.Rev.ProcessName == b.Rev.ProcessName
            && string.Equals(a.Flow.Computer.Trim(), b.Flow.Computer.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Works out again which of these events, and of the ones around them, are the same. Returns the records whose counting changed.</summary>
    public async Task<HashSet<Guid>> PairAsync(IReadOnlyCollection<Guid> flowIds, DateTimeOffset now, CancellationToken ct)
    {
        var changed = new HashSet<Guid>();
        if (flowIds.Count == 0 || await db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted).Select(f => f.SourceInstanceId).Distinct().Take(2).CountAsync(ct) < 2) return changed;
        // Everything a source still holds: a record that counts, or one that another record is counted for.
        var held = db.Flows.IgnoreQueryFilters(CoveDbContext.Uncounted).Where(f => f.RetiredAt == null || f.SupersededById != null);
        var order = new List<Guid>();
        foreach (var batch in flowIds.Chunk(2000)) order.AddRange(await held.Where(f => batch.Contains(f.Id) && f.ObservedAt != null).OrderBy(f => f.ObservedAt).Select(f => f.Id).ToListAsync(ct));
        foreach (var batch in order.Chunk(500))
        {
            // Tracked, because the flows are written below: AsNoTracking on one side of a join turns it off for both.
            async Task<List<Seen>> LoadAsync(IQueryable<Flow> q) =>
                [.. (await (from f in q join r in db.FlowRevisions on f.CurrentRevisionId equals r.Id select new { f, r }).ToListAsync(ct)).Select(x => new Seen(x.f, x.r))];
            var mine = await LoadAsync(held.Where(f => batch.Contains(f.Id)));
            var times = mine.Where(m => m.At != null).Select(m => m.At!.Value).ToList();
            if (times.Count == 0) continue;
            var (from, to) = (times.Min() - 2 * Drift, times.Max() + 2 * Drift);
            // The time shown for a long connection is its last packet, so the search reaches a day past its first.
            var late = to.AddDays(1);
            var ports = mine.Where(m => m.Rev.DestinationPort != null).Select(m => m.Rev.DestinationPort).Distinct().ToList();
            var senders = mine.Where(m => m.Rev.SourcePort is > 0).Select(m => m.Rev.SourcePort).Distinct().ToList();
            var computers = mine.Select(m => m.Flow.Computer).Distinct().ToList();
            var around = await LoadAsync(from f in held
                                         where f.ObservedAt >= @from && f.ObservedAt <= late && !batch.Contains(f.Id)
                                         where db.FlowRevisions.Any(r => r.Id == f.CurrentRevisionId && ports.Contains(r.DestinationPort) && (r.FirstSeen ?? r.ObservedAt) >= @from && (r.FirstSeen ?? r.ObservedAt) <= to
                                             && (senders.Contains(r.SourcePort) || computers.Contains(f.Computer)))
                                         select f);
            var pool = mine.Concat(around).Where(s => s.At is not null && s.Rev.DestinationPort is not null)
                .OrderBy(s => s.Rank).ThenBy(s => s.Rev.HandshakeCompletion == HandshakeCompletion.EndpointConfirmed ? 0 : 1).ThenBy(s => s.Flow.FirstIngestedAt).ThenBy(s => s.Flow.Id).ToList();
            var leads = new Dictionary<int, List<(Seen Lead, HashSet<Guid> Sources)>>();
            foreach (var s in pool)
            {
                if (!leads.TryGetValue(s.Rev.DestinationPort!.Value, out var there)) leads[s.Rev.DestinationPort.Value] = there = [];
                var found = there.FirstOrDefault(l => !l.Sources.Contains(s.Flow.SourceInstanceId) && SameEvent(l.Lead, s));
                Guid? into = null;
                if (found.Lead is null) there.Add((s, [s.Flow.SourceInstanceId]));
                else { found.Sources.Add(s.Flow.SourceInstanceId); into = found.Lead.Flow.Id; }
                if (s.Flow.SupersededById == into) continue;
                s.Flow.SupersededById = into;
                s.Flow.RetiredAt = into is null ? null : now;
                Unmatch(s.Flow);
                changed.Add(s.Flow.Id);
            }
            var silent = pool.Where(s => s.Flow.SupersededById != null && changed.Contains(s.Flow.Id)).Select(s => s.Flow.Id).ToList();
            db.MatchCandidates.RemoveRange(await db.MatchCandidates.Where(m => m.SubjectKind == "flow" && m.Status == "open" && silent.Contains(m.SubjectId)).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return changed;
    }

    /// <summary>A record that does not count belongs to no service either; when it counts again it is matched afresh.</summary>
    public static void Unmatch(Flow f)
    {
        f.ClientAssetId = null; f.EndpointId = null; f.SegmentId = null; f.ServiceId = null;
        f.MatchStatus = MatchStatus.Unresolved;
    }
}
