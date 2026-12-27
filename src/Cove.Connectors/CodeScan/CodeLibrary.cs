namespace Cove.Connectors.CodeScan;

/// <summary>
/// A library that does cryptography, as a file of the project declares it. COVE does not look inside. <paramref name="Version"/> is as
/// written, null where the file gives none. <paramref name="DeclaredIn"/> is the path of that file and <paramref name="Purpose"/> says in
/// a few words what the library is for.
/// </summary>
public sealed record CodeLibrary(string Ecosystem, string Name, string? Version, string DeclaredIn, string Kind, string Purpose);

public static class CodeEcosystem
{
    public const string Npm = "npm";
    public const string PyPi = "pypi";
    public const string Maven = "maven";
    public const string Go = "go";
    public const string NuGet = "nuget";
    public static readonly IReadOnlyList<string> All = [Npm, PyPi, Maven, Go, NuGet];
}

public static class CodeLibraryKind
{
    /// <summary>Signs, agrees on keys, issues tokens, or does sign-in or TLS: it needs a look.</summary>
    public const string PublicKey = "publicKey";
    /// <summary>Offers post-quantum algorithms.</summary>
    public const string PostQuantum = "postQuantum";
    /// <summary>Only hashes, password hashing or symmetric encryption.</summary>
    public const string NotAtRisk = "notAtRisk";
    public static readonly IReadOnlyList<string> All = [PublicKey, PostQuantum, NotAtRisk];
}
