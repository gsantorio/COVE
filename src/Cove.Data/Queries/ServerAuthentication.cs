using Cove.Domain.Classification;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Queries;

/// <summary>
/// How a server proves who it is. This is a fact of its own beside key exchange: a server can keep recorded traffic secret
/// from a quantum computer and still have an identity that such a computer could forge.
/// </summary>
/// <param name="State">quantumSafe, notQuantumSafe or unknown.</param>
/// <param name="Signature">What it signed the test handshake with, when the scan read it. Null for SSH.</param>
/// <param name="KeyAlgorithm">The key of the certificate it presented last.</param>
public sealed record ServerAuthenticationDto(string State, string? Signature, string? KeyAlgorithm, int? KeyBits)
{
    public const string QuantumSafe = "quantumSafe";
    public const string NotQuantumSafe = "notQuantumSafe";
    public const string NotKnown = "unknown";

    /// <summary>For a reader who may not see certificates: the answer without the names behind it.</summary>
    public ServerAuthenticationDto StateOnly() => new(State, null, null, null);

    /// <summary>
    /// The weakest known part decides: the signature of the handshake, the certificate's key, and the signature its issuer put on it.
    /// Quantum-safe needs both parts of the certificate. Null when nothing is known.
    /// </summary>
    public static ServerAuthenticationDto? Of(string? signature, Certificate? certificate)
    {
        if (signature is null && certificate is null) return null;
        var (key, issued) = (AlgorithmRegistry.ClassifySignature(certificate?.SubjectKeyAlgorithm, certificate?.SubjectKeyBits), AlgorithmRegistry.ClassifySignature(certificate?.SignatureAlgorithm));
        AlgorithmClass[] parts = signature is null ? [key, issued] : [AlgorithmRegistry.ClassifySignature(signature), key, issued];
        var verdicts = parts.Select(VerdictOf).ToList();
        var state = verdicts.Contains(CryptoClass.Classical) ? NotQuantumSafe : verdicts.TrueForAll(AlgorithmRegistry.IsPqSelection) ? QuantumSafe : NotKnown;
        return new(state, signature, certificate?.SubjectKeyAlgorithm, certificate?.SubjectKeyBits);
    }

    /// <summary>For SSH: a list of host key methods. As with key exchange, one quantum-safe method on offer counts.</summary>
    public static ServerAuthenticationDto? OfHostKeys(IReadOnlyCollection<string> methods)
    {
        if (methods.Count == 0) return null;
        var read = methods.Select(m => VerdictOf(AlgorithmRegistry.ClassifySsh(CryptoFunction.HandshakeAuthentication, m))).ToList();
        return new(read.Exists(AlgorithmRegistry.IsPqSelection) ? QuantumSafe : read.Contains(CryptoClass.Unknown) ? NotKnown : NotQuantumSafe, null, null, null);
    }

    private static string VerdictOf(AlgorithmClass part) => AlgorithmRegistry.Verdict(part.Classification, part.Weakness is not null);

    /// <summary>Web servers and the like (not SSH) that accept quantum-safe key exchange, by how they prove who they are.</summary>
    public static (int All, int NotQuantumSafe, int NotKnown) Behind(IEnumerable<EndpointCapabilityDto> endpoints)
    {
        var offering = endpoints.Where(e => e.Status == "offered" && e.Protocol != AlgorithmRegistry.Ssh).ToList();
        return (offering.Count, offering.Count(e => e.Authentication?.State == NotQuantumSafe), offering.Count(e => e.Authentication is null or { State: NotKnown }));
    }

    /// <summary>The certificate each of these servers presented last, by "host:port" in small letters. The authorities above it are left out.</summary>
    internal static async Task<Dictionary<string, Certificate>> PresentedAsync(CoveDbContext db, IReadOnlyCollection<string> hosts, DateTimeOffset end, DateTimeOffset asOf, CancellationToken ct)
    {
        if (hosts.Count == 0) return [];
        var names = hosts.Concat(hosts.Select(h => h.ToLowerInvariant())).Distinct(StringComparer.Ordinal).ToList();
        var seen = await db.CertificateUses.AsNoTracking()
            .Where(u => u.Hostname != null && u.Port != null && names.Contains(u.Hostname) && u.Role == "serverLeaf" && u.ObservedAt < end && db.SourceRecordRevisions.Any(r => r.Id == u.SourceRevisionId && r.IngestedAt <= asOf))
            .GroupBy(u => new { Host = u.Hostname!, Port = u.Port!.Value, u.Sha256 }).Select(g => new { g.Key, At = g.Max(u => u.ObservedAt) }).ToListAsync(ct);
        var last = seen.GroupBy(u => $"{u.Key.Host.ToLowerInvariant()}:{u.Key.Port}").ToDictionary(g => g.Key, g => g.OrderByDescending(u => u.At).ThenBy(u => u.Key.Sha256, StringComparer.Ordinal).First().Key.Sha256);
        var shas = last.Values.Distinct().ToList();
        var known = await db.Certificates.AsNoTracking().Where(c => shas.Contains(c.Sha256)).ToDictionaryAsync(c => c.Sha256, StringComparer.OrdinalIgnoreCase, ct);
        return last.Where(p => known.ContainsKey(p.Value)).ToDictionary(p => p.Key, p => known[p.Value]);
    }
}
