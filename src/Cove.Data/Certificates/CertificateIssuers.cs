using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Data.Tls;

namespace Cove.Data.Certificates;

/// <param name="Tls">Whether the program trusts it for web servers today. Some are kept for e-mail only.</param>
/// <param name="Key">Its public key as the source writes it, such as "EC secp384r1" or "RSA 4096 bits".</param>
public sealed record PublicRoot(string Name, string Organization, string Sha256, string Key, bool Tls)
{
    public AuthorityKey PublicKey { get; } = Key.StartsWith("EC ", StringComparison.Ordinal) ? new("EC", null, Key[3..]) : new("RSA", null);
}

/// <summary>The roots of a public trust program, shipped with a release: Certificates/public-roots.json, which names its source and the day it was read.</summary>
public static class PublicRoots
{
    private sealed record File(string Schema, string Title, string Url, DateOnly ReadOn, IReadOnlyList<PublicRoot> Roots);

    private static readonly File Shipped = Load();
    public static IReadOnlyList<PublicRoot> All => Shipped.Roots;
    public static string SourceTitle => Shipped.Title;
    public static string SourceUrl => Shipped.Url;
    public static DateOnly ReadOn => Shipped.ReadOn;

    internal static readonly Dictionary<string, PublicRoot> ByPrint = Shipped.Roots.ToDictionary(r => r.Sha256, StringComparer.OrdinalIgnoreCase);
    /// <summary>Four roots share the name GlobalSign. One that is trusted for web servers speaks for the name.</summary>
    internal static readonly Dictionary<string, PublicRoot> ByName = Shipped.Roots.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Tls).First(), StringComparer.OrdinalIgnoreCase);

    private static File Load()
    {
        using var stream = typeof(PublicRoots).Assembly.GetManifestResourceStream("Cove.public-roots.json")!;
        var file = JsonSerializer.Deserialize<File>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true })!;
        return file.Schema == "cove.public-roots/1" ? file : throw new InvalidOperationException("The list of public roots has an unknown schema.");
    }
}

/// <param name="Kind">public, own (or not public) or unknown.</param>
/// <param name="Certain">False when it rests on a name. Two authorities can have one name.</param>
/// <param name="Basis">What it rests on, in a sentence.</param>
/// <param name="IsAuthority">Another certificate on record names this one as its issuer, or it signed itself and is a public root.</param>
public sealed record CertificateIssuerDto(string Kind, bool Certain, string Basis, bool IsAuthority)
{
    public const string Public = "public", Own = "own", Unknown = "unknown";

    /// <summary>In use, from a public authority and for a server: it counts among the renewals to come.</summary>
    [JsonIgnore] public bool Renewed { get; init; }
    /// <summary>For an authority that is not public: its root is on record, or someone marked it as the organization's own. False while the chain stops short.</summary>
    [JsonIgnore] public bool TopKnown { get; init; }
    /// <summary>Nobody marked it as their own: its root is only missing from the shipped list, which is Mozilla's. Another program may still trust it.</summary>
    [JsonIgnore] public bool Unlisted { get; init; }
    /// <summary>The organization of the public root it leads to.</summary>
    [JsonIgnore] public string? Organization { get; init; }

    [JsonIgnore]
    public string Words => (Kind, Certain) switch
    {
        (Public, true) => "Public authority",
        (Public, _) => "Appears to be a public authority",
        (Own, true) => "Your own authority",
        (Own, _) => "Appears to be your own authority, or not public",
        _ => "Not known if public",
    };
}

/// <summary>What a certificate says about who stands above it.</summary>
public sealed record ChainLink(string Sha256, string? Subject, string? Issuer, string? IssuerSha256)
{
    public AuthorityKey? Key { get; init; }
    /// <summary>The method its issuer signed it with.</summary>
    public string? SignatureAlgorithm { get; init; }
    public bool SelfIssued => Subject is not null && string.Equals(Subject, Issuer, StringComparison.OrdinalIgnoreCase) && (IssuerSha256 is null || string.Equals(IssuerSha256, Sha256, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Tells a public authority from the organization's own, from what is on record and a shipped list: no question leaves the server.
/// It follows the chain upward, by fingerprint where the source gave one and else by name. A mark that a person made counts before any
/// name on the list. A chain that names no public root appears not to be public; one certificate without a chain says nothing.
/// </summary>
/// <param name="above">Every certificate that another one names as its issuer.</param>
/// <param name="added">The authorities an administrator added as the organization's own.</param>
public sealed partial class CertificateIssuers(IReadOnlyList<ChainLink> above, IReadOnlyList<AddedAuthority> added)
{
    private readonly Dictionary<string, ChainLink> _byPrint = above.DistinctBy(a => a.Sha256, StringComparer.OrdinalIgnoreCase).ToDictionary(a => a.Sha256, StringComparer.OrdinalIgnoreCase);
    private readonly ILookup<string, ChainLink> _byName = above.Where(a => a.Subject is not null).ToLookup(a => a.Subject!, StringComparer.OrdinalIgnoreCase);

    /// <param name="ownService">The organization's own certificate service listed it.</param>
    /// <returns>ForServers: the public root is one that web browsers trust for servers.</returns>
    public (CertificateIssuerDto Issuer, bool ForServers) Of(ChainLink certificate, bool ownService = false)
    {
        var chain = Chain(certificate);
        var authority = _byPrint.ContainsKey(certificate.Sha256) || (certificate.SelfIssued && PublicRoots.ByPrint.ContainsKey(certificate.Sha256));
        (CertificateIssuerDto, bool) Is(string kind, bool certain, string basis, PublicRoot? root = null, bool topKnown = true) => (new(kind, certain, basis, authority) { Organization = root?.Organization, TopKnown = topKnown }, root?.Tls ?? false);

        // By fingerprint, all the way up: no other certificate can have it.
        if (chain.Where(c => c.Certain).Select(c => PublicRoots.ByPrint.GetValueOrDefault(c.Link.Sha256)).FirstOrDefault(r => r is not null) is { } proven)
            return Is(CertificateIssuerDto.Public, true, $"Its chain leads to {proven.Name}, a public root of {proven.Organization}.", proven);
        if (ownService) return Is(CertificateIssuerDto.Own, true, "Your own certificate service issued it.");
        if (chain.Where(c => c.Certain).SelectMany(c => added.Where(a => Same(a.Sha256, c.Link.Sha256))).FirstOrDefault() is { } marked)
            return Is(CertificateIssuerDto.Own, true, $"Its chain leads to {marked.Name}, which an administrator added as an authority of your own.");

        // The names of the authorities, and of the last issuer where the chain on record stops short of it. The certificate's own name is its owner's choice.
        var names = chain.Skip(1).Select(c => c.Link.Subject).Concat(chain.Select(c => c.Link.Issuer)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.SelectMany(n => added.Where(a => Same(a.Name, n))).FirstOrDefault() is { } named)
            return Is(CertificateIssuerDto.Own, false, $"Its chain names {named.Name}, which an administrator added as an authority of your own.");
        if (names.Select(n => PublicRoots.ByName.GetValueOrDefault(n)).FirstOrDefault(r => r is not null) is { } like)
            return chain.Any(c => c.Link.SelfIssued && Same(c.Link.Subject, like.Name) && !PublicRoots.ByPrint.ContainsKey(c.Link.Sha256))
                ? Is(CertificateIssuerDto.Unknown, false, $"Its chain names {like.Name} like a public root, but the root on record is another certificate.")
                : Is(CertificateIssuerDto.Public, false, $"Its chain names {like.Name}, a public root of {like.Organization}.", like);

        if (chain.Count == 1 && !certificate.SelfIssued)
            return Is(CertificateIssuerDto.Unknown, false, certificate.Issuer is null ? "No issuer is on record." : "Only the name of its issuer is on record, not the chain above it.");
        var top = chain[^1].Link;
        var (unlisted, _) = Is(CertificateIssuerDto.Own, false, certificate.SelfIssued && chain.Count == 1
            ? "It names itself as its issuer and is not on the list of public roots."
            : $"Its chain leads to {(top.SelfIssued ? top.Subject : top.Issuer) ?? top.Subject ?? "an authority without a name"}, which is not on the list of public roots.", topKnown: top.SelfIssued);
        return (unlisted with { Unlisted = true }, false);
    }

    /// <summary>The certificate and everything on record above it, nearest first. Certain while each step went by fingerprint.</summary>
    private List<(ChainLink Link, bool Certain)> Chain(ChainLink certificate)
    {
        List<(ChainLink Link, bool Certain)> chain = [(certificate, true)];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { certificate.Sha256 };
        for (var i = 0; i < chain.Count; i++)
        {
            var (link, certain) = chain[i];
            if (link.SelfIssued) continue;
            if (link.IssuerSha256 is { } print && _byPrint.TryGetValue(print, out var exact)) { if (seen.Add(exact.Sha256)) chain.Add((exact, certain)); }
            else if (link.Issuer is { } name)
                foreach (var next in _byName[name])
                    if (seen.Add(next.Sha256)) chain.Add((next, false));
        }
        return chain;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
