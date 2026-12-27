using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cove.Connectors.Readiness;

/// <summary>What a server needs before it can offer quantum-safe key exchange. The same words go to the contract and the console.</summary>
public static class Takes
{
    /// <summary>A scan found it on offer. The only answer that is a finding and not a reading of versions.</summary>
    public const string QuantumSafeNow = "quantumSafeNow";
    /// <summary>The version on record can, and the scan did not find it on offer.</summary>
    public const string SettingOnly = "settingOnly";
    /// <summary>A later version can.</summary>
    public const string Upgrade = "upgrade";
    /// <summary>Support has ended, so no version of this product will.</summary>
    public const string Replace = "replace";
    /// <summary>Nothing on record says. Never "nothing to do".</summary>
    public const string NotKnown = "notKnown";
}

public static class ProductKind
{
    public const string Appliance = "appliance";
    public const string Server = "server";
    public const string Library = "library";
    public const string OperatingSystem = "os";
    public const string Runtime = "runtime";
    public const string Ssh = "ssh";

    /// <summary>
    /// Which product on a machine is likeliest to answer TLS: a device or a server that brings its own TLS first, then what other servers
    /// borrow it from, and a runtime only where nothing else is known, because many machines carry one that serves nothing.
    /// </summary>
    public static int Rank(string kind) => kind switch { Appliance => 0, Server => 1, Library or OperatingSystem => 2, _ => 3 };
    public static readonly IReadOnlyList<string> All = [Appliance, Server, Library, OperatingSystem, Runtime, Ssh];
}

/// <summary>The numbers a version starts with. Anything after them, such as the p1 of 9.6p1 or the w of 1.1.1w, is a patch and decides nothing here.</summary>
public sealed partial record ProductVersion(IReadOnlyList<int> Parts)
{
    [GeneratedRegex(@"\d+(\.\d+)*", RegexOptions.CultureInvariant)]
    private static partial Regex Numbers();

    /// <summary>Null when the text holds no usable number.</summary>
    public static ProductVersion? Parse(string? text)
    {
        if (text is null || Numbers().Match(text) is not { Success: true } match) return null;
        var parts = new List<int>();
        foreach (var part in match.Value.Split('.'))
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) parts.Add(number);
            else return null;
        return new(parts);
    }

    /// <summary>True when every number of this version starts the other: 9 and 9.7.</summary>
    public bool Starts(ProductVersion other) => Parts.Count <= other.Parts.Count && Parts.SequenceEqual(other.Parts.Take(Parts.Count));

    /// <summary>Whether this version is that one or later. Null when it is not exact enough to say: 9 against 9.7.</summary>
    public bool? AtLeast(ProductVersion other)
    {
        for (var i = 0; i < other.Parts.Count; i++)
        {
            if (i >= Parts.Count) return other.Parts.Skip(i).All(p => p == 0) ? true : null;
            if (Parts[i] != other.Parts[i]) return Parts[i] > other.Parts[i];
        }
        return true;
    }

    public override string ToString() => string.Join('.', Parts);
}

/// <summary>One product of the catalog. The file's "about" says what each field means.</summary>
public sealed record PqcProduct(string Id, string Name, string Kind, string Match, IReadOnlyList<string> First, string Source, DateOnly ReadOn,
    string? Not = null, bool Distribution = false, IReadOnlyList<string>? ByDefault = null, IReadOnlyList<string>? Signatures = null, string? Setting = null,
    DateOnly? Ended = null, string? MoveTo = null, string? Note = null, string? Release = null, string? OffByChoice = null)
{
    // The names come from other people's inventories, so a pattern has to take linear time.
    private const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture;
    private readonly Lazy<Regex> _match = new(() => new Regex(Match, Options));
    private readonly Lazy<Regex?> _not = new(() => Not is null ? null : new Regex(Not, Options));

    private readonly Lazy<Regex?> _release = new(() => Release is null ? null : new Regex(Release, Options));

    /// <summary>Whether this is the product, and which version. A name without one is still the product.</summary>
    public bool Is(string name, string? release, out ProductVersion? version)
    {
        version = null;
        var match = _match.Value.Match(name);
        if (!match.Success || _not.Value?.IsMatch(name) == true) return false;
        var stated = ProductVersion.Parse(release);
        // The name of a system or a device holds other numbers too (Windows 11, FortiGate 60F), so there only the pattern may read one.
        var named = match.Groups["v"] is { Success: true } v ? ProductVersion.Parse(v.Value)
            : stated is null && Kind is ProductKind.Library or ProductKind.Server or ProductKind.Runtime ? ProductVersion.Parse(name[match.Index..]) : null;
        version = named is null || (stated is not null && named.Starts(stated)) ? stated : named;
        if (version is not null && _release.Value?.IsMatch(version.ToString()) == false) version = null;
        return true;
    }

    /// <summary>
    /// Whether a version is one of these or later. A version whose release line has an entry is held to that one; any other needs the
    /// last. Null when the version is not exact enough to say.
    /// </summary>
    public static bool? Reaches(ProductVersion version, IReadOnlyList<string> first)
    {
        var steps = first.Select(f => ProductVersion.Parse(f)!).ToList();
        return steps.Count == 0 ? false : version.AtLeast(steps.FirstOrDefault(s => s.Parts[0] == version.Parts[0]) ?? steps[^1]);
    }
}

/// <summary>How a piece of software is known.</summary>
public static class OnRecord
{
    public const string Installed = "installed";
    public const string System = "operatingSystem";
    public const string Greeting = "sshGreeting";
}

/// <summary>Something on record for a machine: installed software, its operating system, or what its SSH server says of itself.</summary>
/// <param name="Where">One of <see cref="OnRecord"/>.</param>
/// <param name="Source">The connection that said it.</param>
public sealed record SoftwareOnRecord(string Name, string? Release, string Where, string? Source);

/// <summary>What an answer rests on: one product on record, and what the catalog says about it.</summary>
/// <param name="Found">The product as the source wrote it, with its version.</param>
/// <param name="CanFrom">The first version that can, in words: "9.7 or 10.1". Null when none will.</param>
public sealed record TakesBasis(string Product, string Found, string? Version, string Where, string? Source, string Verdict, string? CanFrom, string? ByDefaultFrom, string? SignaturesFrom, string? Note, string SourceUrl, DateOnly ReadOn);

/// <param name="Step">What to do, in one or two sentences.</param>
/// <param name="Basis">The product that decided first.</param>
public sealed record WhatItTakes(string Verdict, string? Step, IReadOnlyList<TakesBasis> Basis);

/// <summary>
/// The products and versions that can do quantum-safe key exchange, shipped with each release as pqc-catalog.json. It says what a version
/// can do. What a server does is for a scan to find.
/// </summary>
public sealed record PqcCatalog(string Version, DateOnly ReadOn, string About, IReadOnlyList<PqcProduct> Products)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<PqcCatalog> Embedded = new(() =>
    {
        using var stream = typeof(PqcCatalog).Assembly.GetManifestResourceStream("pqc-catalog.json") ?? throw new InvalidOperationException("The catalog is not embedded.");
        return JsonSerializer.Deserialize<PqcCatalog>(stream, Json) ?? throw new InvalidOperationException("The catalog is empty.");
    });

    public static PqcCatalog Current => Embedded.Value;

    /// <summary>Whether a name is a product of the catalog at all.</summary>
    public bool Knows(string name) => Products.Any(p => p.Is(name, null, out _));

    private sealed record Judged(PqcProduct Product, SoftwareOnRecord On, ProductVersion? Version, string Verdict, string Step);

    private const string NoSoftware = "No software on record says what this server runs. Import its installed software.";
    private const string NotListed = "The software on record is not in the catalog. Ask its vendor which version supports quantum-safe key exchange.";
    // The worst first. An unknown stands above "only a setting", so one product that can never covers for another that nobody can judge.
    private static readonly string[] Worst = [Takes.Replace, Takes.Upgrade, Takes.NotKnown, Takes.SettingOnly];

    /// <summary>What a server that is not quantum-safe needs, from what is on record for its machine.</summary>
    /// <param name="ssh">Whether the server is an SSH server, which brings its own cryptography, or one for TLS.</param>
    /// <param name="hasSoftware">Whether an inventory lists any software for the machine, in the catalog or not.</param>
    /// <param name="noTls13">The scan found that the server speaks TLS 1.2 at most.</param>
    /// <param name="supportEnded">The day support for a product and release ended, where an owner recorded one.</param>
    public WhatItTakes Judge(bool ssh, IReadOnlyCollection<SoftwareOnRecord> software, bool hasSoftware, bool noTls13, DateOnly today, Func<SoftwareOnRecord, DateOnly?>? supportEnded = null)
    {
        // What the server says of itself is about this very server. An installed package is only about its machine.
        var greetings = software.Where(s => s.Where == OnRecord.Greeting).ToList();
        var asked = !ssh ? software.Except(greetings) : greetings.Count > 0 ? greetings : software.Where(s => s.Where == OnRecord.Installed);
        var windows = software.Any(s => s.Name.Contains("Windows", StringComparison.OrdinalIgnoreCase));
        var judged = new List<Judged>();
        foreach (var on in asked.Distinct())
            foreach (var product in Products.Where(p => (p.Kind == ProductKind.Ssh) == ssh))
                if (product.Is(on.Name, on.Release, out var version))
                    judged.Add(Judge(product, on, version, windows, noTls13, today, supportEnded?.Invoke(on)));
        // On a known distribution its own release answers for the packages it carries.
        if (judged.Any(j => j.Product.Distribution)) judged.RemoveAll(j => j.Product.Kind == ProductKind.Library && j.Verdict == Takes.NotKnown);
        if (judged.Count == 0) return new(Takes.NotKnown, hasSoftware || greetings.Count > 0 ? NotListed : NoSoftware, []);
        var ordered = judged.OrderBy(j => ProductKind.Rank(j.Product.Kind)).ThenBy(j => Array.IndexOf(Worst, j.Verdict)).ThenBy(j => j.Product.Name, StringComparer.Ordinal).ToList();
        var decided = ordered[0];
        return new(decided.Verdict, decided.Step, [.. ordered.Take(MaxBasis).Select(Basis)]);
    }

    private const int MaxBasis = 5;

    private static Judged Judge(PqcProduct product, SoftwareOnRecord on, ProductVersion? version, bool windows, bool noTls13, DateOnly today, DateOnly? ownerSaysEnded)
    {
        Judged As(string verdict, string step) => new(product, on, version, verdict, step);
        static string Day(DateOnly day) => day.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        bool ByDefault(ProductVersion v) => PqcProduct.Reaches(v, product.ByDefault ?? []) == true;
        var firsts = Words(product.First);
        if (product.Ended is { } ended)
            return As(Takes.Replace, $"Support for {product.Name} ended on {Day(ended)}. Move to {product.MoveTo}.");
        var can = version is null ? null : PqcProduct.Reaches(version, product.First);
        if (can == true)
        {
            var first = noTls13 && product.Kind != ProductKind.Ssh ? "Turn on TLS 1.3 first; quantum-safe key exchange needs it. " : "";
            return As(Takes.SettingOnly, $"{product.Name} {version} supports quantum-safe key exchange. {first}{(product.OffByChoice is not null && ByDefault(version!) ? product.OffByChoice : product.Setting) ?? "Turn it on as its vendor describes."}");
        }
        // Support that ended by the owner's own record: a system or a device is then replaced, while other software only needs its next version.
        if (ownerSaysEnded is { } day && day <= today && product.Kind is ProductKind.OperatingSystem or ProductKind.Appliance)
            return As(Takes.Replace, $"Support ended on {Day(day)}, by the lifecycle on record. Move to {product.MoveTo ?? $"{product.Name} {firsts}"} or later.");
        if (version is null) return As(Takes.NotKnown, $"{product.Name} supports quantum-safe key exchange from version {firsts}. The version here is not on record.");
        if (can is null) return As(Takes.NotKnown, $"{product.Name} supports quantum-safe key exchange from version {firsts}. The version on record, {version}, is not exact enough.");
        // Distributions carry changes back into older version numbers, so on them a low number proves nothing.
        if (product.Kind == ProductKind.Library && !windows || product.Kind == ProductKind.Ssh && on.Where == OnRecord.Installed && !windows)
            return As(Takes.NotKnown, $"{product.Name} supports quantum-safe key exchange from version {firsts}. On Linux and similar systems the package version does not settle it; the system's exact release does.");
        var next = product.First.Where(f => ProductVersion.Parse(f)!.Parts[0] == version.Parts[0]).ToList();
        var target = next.Count > 0 ? next : [.. product.First.Where(f => ProductVersion.Parse(f)!.AtLeast(version) == true)];
        var step = $"Upgrade to {product.MoveTo ?? $"{product.Name} {Words(target)}"} or later.";
        // Where the new version does not offer it by itself, the setting is part of the work.
        var offered = ProductVersion.Parse(product.MoveTo) is { } to ? ByDefault(to) : target.All(t => ByDefault(ProductVersion.Parse(t)!));
        return As(Takes.Upgrade, offered ? step : $"{step} Then turn it on: {Lower(product.Setting ?? "see its vendor's page.")}");
    }

    private static TakesBasis Basis(Judged j) => new(j.Product.Name, j.On.Release is null || j.On.Name.Contains(j.On.Release, StringComparison.OrdinalIgnoreCase) ? j.On.Name : $"{j.On.Name} {j.On.Release}",
        j.Version?.ToString(), j.On.Where, j.On.Source, j.Verdict, Words(j.Product.First), Words(j.Product.ByDefault), Words(j.Product.Signatures), j.Product.Note, j.Product.Source, j.Product.ReadOn);

    private static string? Words(IReadOnlyList<string>? versions) => versions is { Count: > 0 } ? string.Join(" or ", versions) : null;
    private static string Lower(string text) => char.ToLowerInvariant(text[0]) + text[1..];

    /// <summary>What an SSH server said of itself, as the scan kept it in the context of its result. Null when it is not there.</summary>
    public static string? Greeting(string? testContext)
    {
        const string before = "The server said: ", after = ". Methods offered: ";
        var start = testContext?.IndexOf(before, StringComparison.Ordinal) ?? -1;
        if (start < 0) return null;
        var end = testContext!.IndexOf(after, start += before.Length, StringComparison.Ordinal);
        // "SSH-2.0-OpenSSH_9.6p1 Ubuntu-3": the software is what follows the protocol's own version.
        return end > start && testContext[start..end].Split('-', 3) is ["SSH", _, var software] ? software : null;
    }
}
