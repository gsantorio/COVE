using System.Text.Json.Serialization;
using Cove.Domain.Classification;

namespace Cove.Data.Certificates;

/// <param name="Date">The first day it applies (UTC), as the program states it.</param>
/// <param name="RootsOnly">It names root certificates only. The others count every authority in the chain.</param>
/// <param name="AnyPurpose">It covers email and other certificates too. False: TLS server certificates only.</param>
/// <param name="Says">What the source says, close to its own words.</param>
public sealed record RootProgram(string Id, string Name, DateOnly Date, [property: JsonIgnore] bool RootsOnly, [property: JsonIgnore] bool AnyPurpose, string Says, string Title, string Url);

/// <summary>
/// The programs that announced they stop trusting certificate authorities with an ECDSA P-256 key. Each source was opened on
/// <see cref="ReadOn"/>. They differ, so each keeps its own words. A P-256 key in a server's own certificate is not what they act on.
/// </summary>
public static class RootPrograms
{
    public static readonly DateOnly ReadOn = new(2026, 12, 27);

    public static readonly IReadOnlyList<RootProgram> All =
    [
        new("windows", "Windows", new(2027, 2, 23), true, true, "Microsoft will remove trust in the ECDSA P-256 root certificates of its program. It names roots only.",
            "Microsoft Trusted Root Program, December 4, 2026", "https://raw.githubusercontent.com/TrustedRootProgram/Program-Requirements/main/Announcements.md"),
        new("chrome", "Chrome", new(2027, 3, 15), false, false, "Site certificates under a root of the Chrome Root Store are blocked if any authority in the chain has a P-256 key, whenever they were issued. Private authorities trusted locally are not affected. The date could move earlier.",
            "Chrome Root Program, CCADB list", "https://groups.google.com/a/ccadb.org/g/public/c/E4M_IG6VT_o"),
        new("edge", "Edge", new(2027, 3, 15), false, false, "By this date, site certificates that chain to an authority with a P-256 key get a full-page warning, also in apps with WebView2. The post does not mention private authorities.",
            "Microsoft Edge Blog, December 4, 2026", "https://blogs.windows.com/msedgedev/2026/12/04/post-quantum-certificate-changes-coming-to-microsoft-edge/"),
        new("firefox", "Firefox", new(2027, 3, 15), false, false, "Intermediate and root certificates with a P-256 key are no longer trusted in public chains, for TLS.",
            "Mozilla, dev-security-policy, December 10, 2026", "https://groups.google.com/a/mozilla.org/g/dev-security-policy/c/Hz2eddjL68c"),
        new("apple", "Apple", new(2027, 3, 15), false, true, "Every authority certificate in Apple’s program with a P-256 key is blocked, for every purpose, email included.",
            "Apple Root Program policy 2.1, section 1.7.1", "https://raw.githubusercontent.com/apple/apple-root-program/main/policy.md"),
    ];

    public static readonly DateOnly First = All.Min(p => p.Date);
}

/// <summary>What the page needs beside the list: who announced what, and when it was read.</summary>
public sealed record RootProgramsDto(DateOnly ReadOn, IReadOnlyList<RootProgram> Programs)
{
    public static readonly RootProgramsDto Current = new(RootPrograms.ReadOn, RootPrograms.All);
}

/// <param name="Answer">affected, notAffected or unknown: whether a public chain above the certificate has an authority with a P-256 key.</param>
/// <param name="Date">The first day a program stops trusting it. Only when affected.</param>
/// <param name="Days">Whole days until then; negative once it has passed.</param>
/// <param name="BeforeEnd">That day comes before the certificate's own end, or its end is not known. With unknown: it lives past the first of the dates.</param>
/// <param name="Programs">The programs that act on this certificate, by their id.</param>
/// <param name="Basis">What the answer rests on, in a sentence or two.</param>
public sealed record ChainDistrustDto(string Answer, DateOnly? Date, int? Days, bool BeforeEnd, IReadOnlyList<string> Programs, string Basis)
{
    public const string Affected = "affected", NotAffected = "notAffected", Unknown = "unknown";

    /// <summary>The keys above it are on record and were read. False with notAffected: the authority is the organization's own, and nobody looked at its keys.</summary>
    public bool ChainRead { get; init; }

    /// <summary>It fails before its own end date, so its end date says nothing of it.</summary>
    [JsonIgnore] public bool StopsEarly => Answer == Affected && BeforeEnd;
}

/// <summary>A key as far as it matters here. Curve is null when the source gave the size and not the curve.</summary>
public sealed record AuthorityKey(string? Algorithm, int? Bits, string? Curve = null)
{
    private static readonly HashSet<string> EllipticNames = new(StringComparer.OrdinalIgnoreCase) { "id-ecPublicKey", "ecPublicKey", "ec-public-key", "EC", "ECC", "ECDSA", "id-ecc" };

    private string? Name => Algorithm is null ? null : AlgorithmRegistry.CertificateName(Algorithm.Trim());
    /// <summary>The curve, from its own field or from a name such as ECDSA_P256.</summary>
    private string? Named => Curve is { Length: > 0 } c ? AlgorithmRegistry.CurveName(c.Trim()) : Name is { } n && Is256(n) ? "P-256" : null;
    private static bool Is256(string name) => new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToLowerInvariant() is "p256" or "prime256v1" or "secp256r1" or "nistp256" or "ecdsap256" or "ecp256" or "ecsecp256r1" or "ecprime256v1";

    public bool Elliptic => Name is { } n && EllipticNames.Contains(n) || Named is not null;
    /// <summary>
    /// Null: not known. An elliptic-curve key of 256 bits whose curve no source named counts: in a public chain the rules allow P-256, P-384
    /// and P-521 only (Baseline Requirements 2.3.2, section 6.1.5). It is still shown as "256-bit" and not as P-256.
    /// </summary>
    public bool? P256 => Named is { } curve ? Is256(curve) : Name is null ? null : !Elliptic ? false : Bits is { } bits ? bits == 256 : null;
    public string Words => Named is { } curve && Is256(curve) ? "a 256-bit elliptic curve key (P-256)" : "a 256-bit elliptic curve key";

    /// <summary>True when a signature of this method cannot have come from this key: one is RSA and the other is on a curve.</summary>
    public bool CannotHaveMade(string? signature)
    {
        if (signature is null || Name is not { } name) return false;
        var made = AlgorithmRegistry.CertificateName(signature.Trim());
        var (curve, rsa) = (made.Contains("ecdsa", StringComparison.OrdinalIgnoreCase), made.Contains("rsa", StringComparison.OrdinalIgnoreCase));
        return Elliptic ? rsa : curve && name.Contains("rsa", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed partial class CertificateIssuers
{
    private sealed record Found(bool? P256, string Basis, bool RootToo = false);

    /// <summary>
    /// Whether browsers, Windows and Apple stop trusting this certificate because of an authority above it. Null for an authority itself.
    /// It follows what is on record, by the same steps as <see cref="Of"/>; where the last authority is not on record, the shipped list of
    /// public roots gives its key. What is missing or ambiguous stays unknown and is never "not affected".
    /// </summary>
    /// <param name="servesTls">It was seen as a server's own certificate, or its root is trusted for servers.</param>
    public ChainDistrustDto? Distrust(ChainLink certificate, CertificateIssuerDto issuer, bool servesTls, DateTimeOffset? notAfter, DateTimeOffset now)
    {
        if (issuer.IsAuthority) return null;
        bool Outlives(DateOnly day) => notAfter is not { } end || end > Start(day);
        ChainDistrustDto Say(string answer, string basis) => new(answer, null, null, answer == ChainDistrustDto.Unknown && Outlives(RootPrograms.First), [], basis);

        if (issuer.Kind == CertificateIssuerDto.Own)
        {
            if (!issuer.TopKnown) return Say(ChainDistrustDto.Unknown, $"{issuer.Basis} The root itself is not on record. If the authority is your own, Chrome, Firefox, Apple and Windows do not act on it. Edge did not say.");
            if (!issuer.Unlisted) return Say(ChainDistrustDto.NotAffected, $"{issuer.Basis} Chrome, Firefox, Apple and Windows named public authorities only. Edge did not say whether private ones are included.");
            // The shipped list is Mozilla's. Missing from it is no proof that no other program trusts the root, so the keys decide.
            var keys = certificate.SelfIssued ? new(false, "No authority stands above it.") : Above(certificate, new(StringComparer.OrdinalIgnoreCase) { certificate.Sha256 });
            return keys.P256 is false
                ? Say(ChainDistrustDto.NotAffected, $"{issuer.Basis} {keys.Basis}") with { ChainRead = true }
                : Say(ChainDistrustDto.Unknown, $"{keys.Basis} The root is not on Mozilla’s list. Microsoft or Apple may still trust it, and then their dates apply.") with { ChainRead = keys.P256 is true };
        }
        if (issuer.Kind == CertificateIssuerDto.Unknown) return Say(ChainDistrustDto.Unknown, issuer.Basis);

        var found = Above(certificate, new(StringComparer.OrdinalIgnoreCase) { certificate.Sha256 });
        if (found.P256 is not true) return Say(found.P256 is false ? ChainDistrustDto.NotAffected : ChainDistrustDto.Unknown, found.Basis) with { ChainRead = found.P256 is false };
        var programs = RootPrograms.All.Where(p => (!p.RootsOnly || found.RootToo) && (p.AnyPurpose || servesTls)).ToList();
        var date = programs.Min(p => p.Date);
        return new(ChainDistrustDto.Affected, date, (int)Math.Floor((Start(date) - now).TotalDays), Outlives(date), [.. programs.Select(p => p.Id)], found.Basis) { ChainRead = true };
    }

    private static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>What stands above this certificate. Several certificates that fit must agree, or it is not known which one signed.</summary>
    private Found Above(ChainLink certificate, HashSet<string> seen)
    {
        var issuer = certificate.Issuer ?? "its issuer";
        List<ChainLink> held = certificate.IssuerSha256 is { } print && _byPrint.TryGetValue(print, out var exact) ? [exact]
            : certificate.IssuerSha256 is null && certificate.Issuer is { } name ? [.. _byName[name].Where(a => !KeyOf(a).CannotHaveMade(certificate.SignatureAlgorithm))] : [];
        held = [.. held.Where(a => !seen.Contains(a.Sha256))];
        if (held.Count > 0) return Agreed([.. held.Select(a => At(a, new(seen, seen.Comparer) { a.Sha256 }))], issuer);

        // Servers often leave out the root. Its key is on the shipped list.
        var roots = certificate.IssuerSha256 is { } p && PublicRoots.ByPrint.TryGetValue(p, out var listed) ? [listed]
            : PublicRoots.All.Where(r => Same(r.Name, certificate.Issuer) && !r.PublicKey.CannotHaveMade(certificate.SignatureAlgorithm)).ToList();
        return roots.Count == 0 ? new(null, $"The authority {issuer} is not on record and not on the list of public roots.")
            : Agreed([.. roots.Select(r => new Found(r.PublicKey.P256, r.PublicKey.P256 is true ? $"{r.Name}, the public root above it, has {r.PublicKey.Words}." : $"No authority in the chain on record has a 256-bit elliptic curve key, and {r.Name} is a public root without one.", true))], issuer);
    }

    /// <summary>One authority, and what stands above it. The one nearest to the certificate is the one to name.</summary>
    private Found At(ChainLink authority, HashSet<string> seen)
    {
        var (key, name) = (KeyOf(authority), authority.Subject ?? "An authority without a name");
        var above = authority.SelfIssued ? new Found(false, "No authority in the chain on record has a 256-bit elliptic curve key.") : Above(authority, seen);
        if (key.P256 is true) return new(true, $"{name}, an authority in its chain, has {key.Words}.", authority.SelfIssued || above is { P256: true, RootToo: true });
        // A public root can also be on record as signed by an older root. Browsers stop at the one they know.
        if (key.P256 is false && PublicRoots.All.Any(r => Same(r.Name, authority.Subject) && r.PublicKey.P256 is false)) return new(false, "No authority in the chain on record has a 256-bit elliptic curve key.");
        if (above.P256 is true) return above;
        return key.P256 is null ? new(null, $"The key of the authority {name} is not on record.") : above;
    }

    private static Found Agreed(List<Found> all, string issuer) =>
        all.Select(f => f.P256).Distinct().Count() > 1 ? new(null, $"More than one certificate fits the name {issuer}, with different keys.") : all[0] with { RootToo = all.TrueForAll(f => f.RootToo) };

    private static AuthorityKey KeyOf(ChainLink link) => link.Key is { P256: not null } known ? known : PublicRoots.ByPrint.GetValueOrDefault(link.Sha256)?.PublicKey ?? link.Key ?? new(null, null);
}
