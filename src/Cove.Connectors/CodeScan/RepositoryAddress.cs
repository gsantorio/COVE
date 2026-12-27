using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Cove.Domain.Entities;

namespace Cove.Connectors.CodeScan;

/// <summary>The address of a repository's page, and the links to a line of it. Nothing here calls the host.</summary>
public static partial class RepositoryAddress
{
    public const int MaxLength = 400;
    public const int MaxRef = 200;
    /// <summary>What a link uses when no branch, tag or commit is known: the default branch.</summary>
    public const string DefaultRef = "HEAD";

    [GeneratedRegex(@"\A[A-Za-z0-9._][A-Za-z0-9._/-]*\z")]
    private static partial Regex RefText();
    [GeneratedRegex(@"-([0-9a-f]{7,40})\z")]
    private static partial Regex CommitEnding();

    /// <summary>The address in the form COVE keeps. The problem is a sentence for the person who typed it.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out string? url, [NotNullWhen(false)] out string? problem)
    {
        url = null;
        problem = "Give the address of the repository as https://, without a user name, a question mark or a #.";
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '?' or '#' or '\\')) return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0) return false;
        // "https://@host" has an empty user name, which Uri does not report.
        if (text.Split('/') is not [_, _, var authority, ..] || authority.Contains('@')) return false;
        if (Origin(uri) is not { } origin)
        {
            problem = NoSuchServer;
            return false;
        }
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4].TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            problem = "Give the address of the repository with .git once at most.";
            return false;
        }
        var github = KindOf(uri.IdnHost) == CodeHostKind.GitHub;
        // The page of a branch or a file would make links that lead nowhere.
        if (path.Length == 0 || path.Contains("/-/", StringComparison.Ordinal) || github && path.Count(c => c == '/') != 2)
        {
            problem = $"Give the address of the repository itself, for example https://{(github ? "github.com" : uri.IdnHost)}/example/payroll.";
            return false;
        }
        var whole = origin + path;
        if (whole.Length > MaxLength)
        {
            problem = $"The address of the repository can have {MaxLength} characters at most.";
            return false;
        }
        (url, problem) = (whole, null);
        return true;
    }

    public const string NoSuchServer = "The server in this address cannot be used. Give its name, not an IPv6 address.";

    /// <summary>
    /// The https address of a server in the form COVE keeps, or null when that text would not lead back to the same server: an IPv6 address,
    /// which would lose its brackets, or a name that cannot be written in plain letters.
    /// </summary>
    public static string? Origin(Uri url)
    {
        if (url.HostNameType == UriHostNameType.IPv6) return null;
        try
        {
            var origin = $"https://{url.IdnHost}{(url.IsDefaultPort ? "" : ":" + url.Port)}";
            return Uri.TryCreate(origin, UriKind.Absolute, out var again) && again.IdnHost == url.IdnHost && again.Port == url.Port ? origin : null;
        }
        catch (UriFormatException) { return null; }
    }

    /// <summary>What COVE knows without asking: the two public hosts. Another host needs a code host connection of the site.</summary>
    public static string? KindOf(string host) => host.ToLowerInvariant() switch
    {
        "github.com" => CodeHostKind.GitHub,
        "gitlab.com" => CodeHostKind.GitLab,
        _ => null,
    };

    /// <summary>A branch, tag or commit that is safe in an address.</summary>
    public static bool IsRef(string text) => text.Length <= MaxRef && RefText().IsMatch(text) && !text.Contains("..", StringComparison.Ordinal);

    /// <summary>Whether a folder is named as GitHub and GitLab name the one they wrap an archive in: with a commit at the end.</summary>
    internal static bool IsArchiveFolder(string? name) => name is not null && CommitEnding().IsMatch(name);

    /// <summary>
    /// Whether a folder is named after the repository, alone or with a branch or a tag behind it: "Download ZIP" on GitHub makes "payroll-main".
    /// </summary>
    internal static bool IsNamedAfter(string folder, string url)
    {
        var name = Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]);
        return folder.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (folder.Length == name.Length || folder[name.Length] == '-');
    }

    /// <summary>
    /// The commit in the name of the folder that GitHub and GitLab wrap an archive in, or null. A short one has to hold a digit and a
    /// letter: "payroll-2026122" is more likely a date.
    /// </summary>
    /// <param name="fetched">COVE got the archive from the host itself, so the ending is a commit whatever it looks like.</param>
    public static string? CommitIn(string? wrapper, bool fetched = false) =>
        wrapper is not null && CommitEnding().Match(wrapper) is { Success: true } match && match.Groups[1].Value is var commit
            && (fetched || commit.Length == 40 || commit.Any(char.IsAsciiDigit) && commit.Any(char.IsAsciiLetter)) ? commit : null;

    /// <summary>The page of one line, or null where COVE does not know the host's form or the path was shortened.</summary>
    public static string? LinkTo(string? url, string? kind, string? reference, string path, int line)
    {
        if (url is null || path.StartsWith('…')) return null;
        var between = kind switch { CodeHostKind.GitHub => "/blob/", CodeHostKind.GitLab => "/-/blob/", _ => null };
        return between is null ? null : $"{url}{between}{Escaped(reference ?? DefaultRef)}/{Escaped(path)}#L{line}";
    }

    private static string Escaped(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
