using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Cove.Api.Assistant;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CodeScan;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Cove.Api.CodeReviews;

/// <summary>
/// Keeps the token of a code host, as <see cref="AssistantKeys"/> does the key of COVE AI: encrypted with the server's key ring, under a
/// purpose of its own that includes the site. The stored text opens nothing in another site's row or in another part of COVE.
/// </summary>
public static class CodeHostTokens
{
    private static IDataProtector For(IDataProtectionProvider provider, Guid site) => provider.CreateProtector("cove.codehost.token.v1", site.ToString("N"));

    public static string Protect(IDataProtectionProvider provider, Guid site, string token) => For(provider, site).Protect(token);

    /// <exception cref="CryptographicException">The key ring that encrypted it is gone, or the text was moved or changed.</exception>
    public static string Open(IDataProtectionProvider provider, Guid site, string stored) => For(provider, site).Unprotect(stored);
}

/// <summary>The code host gave no archive. The message is plain, and never repeats what the host sent.</summary>
public sealed class CodeHostException(string code, string message) : Exception(message)
{
    public const string Refused = "code_host_refused";
    public const string Unreachable = "code_host_unreachable";
    public const string RedirectRefused = "code_host_redirect_refused";
    public const string TooLarge = "payload_too_large";
    public string Code { get; } = code;
}

/// <summary>
/// Reads one archive from a code host that an administrator set up. Only https, only that host and GitHub's own archive host; the token goes
/// to the host it was given for and to no other; the size is counted as it arrives. Nothing here writes to a code host.
/// </summary>
public sealed partial class CodeHostClient : IDisposable
{
    private const int MaxRedirects = 3;
    private readonly IDataProtectionProvider _protection;
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    /// <summary>Follows no redirect by itself, which could carry the token elsewhere, and keeps no cookies.</summary>
    public static void Shape(SocketsHttpHandler handler) => (handler.AllowAutoRedirect, handler.UseCookies, handler.PooledConnectionLifetime) = (false, false, TimeSpan.FromMinutes(5));

    public CodeHostClient(IOutgoingHttp outgoing, IDataProtectionProvider protection) : this(outgoing, protection, TimeSpan.FromMinutes(2)) { }

    internal CodeHostClient(IOutgoingHttp outgoing, IDataProtectionProvider protection, TimeSpan timeout)
    {
        _protection = protection;
        _timeout = timeout;
        // The limit covers the redirects and the whole download, so it is kept here and not by HttpClient, which stops counting at the headers.
        _http = new HttpClient(outgoing.Handler(Shape)) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>
    /// The address in the form COVE keeps, or null and what is wrong with it. A GitHub server and gitlab.com have no path; a GitLab of your
    /// own can stand below one.
    /// </summary>
    public static (string? Address, string? Problem) Address(string kind, string? text)
    {
        const string Form = "Give the address as https://, without a user name, a question mark or a #.";
        text = text?.Trim() ?? "";
        if (text.Length is 0 or > RepositoryAddress.MaxLength || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '?' or '#' or '\\' or '@')) return (null, Form);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return (null, Form);
        if (RepositoryAddress.Origin(url) is not { } origin) return (null, RepositoryAddress.NoSuchServer);
        if (RepositoryAddress.KindOf(url.IdnHost) is { } known && known != kind) return (null, $"{url.IdnHost} is {(known == CodeHostKind.GitHub ? "GitHub" : "GitLab")}. Choose that kind.");
        var path = url.AbsolutePath.TrimEnd('/');
        if (path.Length > 0 && (kind == CodeHostKind.GitHub || RepositoryAddress.KindOf(url.IdnHost) is not null))
            return (null, "Give the address of the server only, for example https://github.com. The repository is chosen for each review.");
        var address = origin + path;
        return address.Length > RepositoryAddress.MaxLength ? (null, Form) : (address, null);
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._-]+\z")]
    private static partial Regex Part();

    /// <summary>The repository's path as this kind of host writes it, or null when it is not one. Nothing in it can lead to another address of the host.</summary>
    public static string? Repository(string kind, string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length > RepositoryAddress.MaxLength) return null;
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
        // The address of the page leaves one ".git" out as well, so a second one would name another repository there than here.
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = text.Split('/');
        return (kind == CodeHostKind.GitHub ? parts.Length == 2 : parts.Length is >= 2 and <= 20) && parts.All(p => Part().IsMatch(p) && p is not ("." or "..")) ? text : null;
    }

    /// <summary>A branch, tag or commit that stands in an address as it is: no empty part and no "." that would be left out of it.</summary>
    public static bool IsRef(string text) => RepositoryAddress.IsRef(text) && text.Split('/').All(p => p is not ("" or "."));

    /// <summary>The zip of one repository, in memory. The caller has checked <paramref name="repository"/> and <paramref name="reference"/>.</summary>
    /// <exception cref="CodeHostException">With a message that can be shown as it is.</exception>
    public Task<MemoryStream> FetchAsync(CodeHost host, string repository, string? reference, long maxBytes, CancellationToken ct)
    {
        if (Repository(host.Kind, repository) != repository || reference is not null && !IsRef(reference)) throw new ArgumentException("Check the repository and the ref first.");
        // GitHub takes a branch with its slashes as part of the path. GitLab wants the whole project path as one part of it.
        var url = host.Kind == CodeHostKind.GitHub
            ? $"{Api(host)}/repos/{repository}/zipball{(reference is null ? "" : "/" + reference)}"
            : $"{Api(host)}/projects/{Uri.EscapeDataString(repository)}/repository/archive.zip{(reference is null ? "" : "?sha=" + Uri.EscapeDataString(reference))}";
        return InTimeAsync(host, async time =>
        {
            using var response = await AskAsync(host, new Uri(url), time);
            if (response.StatusCode != HttpStatusCode.OK) throw Failure(host, response.StatusCode, archive: true);
            var said = response.Content.Headers.ContentLength;
            if (said > maxBytes) throw TooLarge();
            var zip = new MemoryStream((int)(said ?? 0));
            await using var stream = await response.Content.ReadAsStreamAsync(time);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, time)) > 0)
            {
                if (zip.Length + read > maxBytes) throw TooLarge();
                zip.Write(buffer, 0, read);
            }
            // A sign-in page or a proxy's notice also answers with 200.
            if (zip.Length < 2 || zip.GetBuffer() is not [(byte)'P', (byte)'K', ..]) throw new CodeHostException(CodeHostException.Refused, $"{host.Name} answered, but not with an archive. Check the address of the connection.");
            zip.Position = 0;
            return zip;
        }, ct);
    }

    /// <summary>Asks the host one small question with the saved token. Returns when the host took it.</summary>
    /// <exception cref="CodeHostException">With a message that can be shown as it is.</exception>
    public Task TestAsync(CodeHost host, CancellationToken ct) => InTimeAsync(host, async time =>
    {
        var status = await StatusAsync(host.Kind == CodeHostKind.GitHub ? "/rate_limit" : host.TokenProtected is null ? "/projects?per_page=1" : "/version");
        // A GitHub Enterprise Server counts no requests unless it is told to, and then has no such page. It has this one.
        if (status == HttpStatusCode.NotFound && host.Kind == CodeHostKind.GitHub) status = await StatusAsync("/meta");
        return status == HttpStatusCode.OK ? true : throw Failure(host, status, archive: false);

        async Task<HttpStatusCode> StatusAsync(string path)
        {
            using var response = await AskAsync(host, new Uri(Api(host) + path), time);
            // The body is not read. Its type tells an API from a page.
            return response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) != true ? HttpStatusCode.NotFound : response.StatusCode;
        }
    }, ct);

    private static string Api(CodeHost host) => host.Kind != CodeHostKind.GitHub ? host.BaseUrl + "/api/v4" : host.BaseUrl == "https://github.com" ? "https://api.github.com" : host.BaseUrl + "/api/v3";

    /// <summary>The whole of one question to a host, inside one time limit, with every failure put in plain words.</summary>
    private async Task<T> InTimeAsync<T>(CodeHost host, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(_timeout);
        try { return await work(time.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new CodeHostException(CodeHostException.Unreachable, $"{host.Name} did not answer in time."); }
        catch (Exception e) when (e is HttpRequestException or IOException or UriFormatException)
        {
            for (var inner = e; inner is not null; inner = inner.InnerException)
                if (inner is AuthenticationException)
                    throw new CodeHostException(CodeHostException.Unreachable, $"This server does not trust the certificate of {host.Name}. An instance administrator can add its certificate authority.");
            throw new CodeHostException(CodeHostException.Unreachable, $"{host.Name} could not be reached. Check its address, and whether this server may connect to it.");
        }
    }

    /// <summary>Sends the question and follows at most three redirects, each only to a host that may hold the answer.</summary>
    private async Task<HttpResponseMessage> AskAsync(CodeHost host, Uri first, CancellationToken ct)
    {
        string? token = null;
        if (host.TokenProtected is { } stored)
        {
            // The clear token lives in this call only: it is not kept, logged or put in a message.
            try { token = CodeHostTokens.Open(_protection, host.SiteId, stored); }
            catch (CryptographicException) { throw new CodeHostException(CodeHostException.Refused, $"The saved token of {host.Name} can no longer be read. A platform administrator has to enter it again under Connections."); }
        }
        var at = first;
        for (var followed = 0; ; followed++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, at);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue(new ProductHeaderValue("COVE")));
            if (host.Kind == CodeHostKind.GitHub)
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }
            if (token is not null && SameHost(at, first))
            {
                if (host.Kind == CodeHostKind.GitHub) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                else request.Headers.Add("PRIVATE-TOKEN", token);
            }
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return response;
            using (response)
            {
                if (followed == MaxRedirects || response.Headers.Location is not { } location || !Uri.TryCreate(at, location, out var next) || !MayFollow(host, first, next))
                    throw new CodeHostException(CodeHostException.RedirectRefused, $"{host.Name} redirected to an address that is not allowed. Check the address of the connection.");
                at = next;
            }
        }
    }

    private static bool SameHost(Uri a, Uri b) => a.Scheme == Uri.UriSchemeHttps && a.Port == b.Port && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>The host that was asked, or the one where GitHub keeps its archives.</summary>
    private static bool MayFollow(CodeHost host, Uri first, Uri next) =>
        next.Scheme == Uri.UriSchemeHttps && next.UserInfo.Length == 0 &&
        (SameHost(next, first) || host.Kind == CodeHostKind.GitHub && next.Port == first.Port && string.Equals(next.IdnHost, "codeload." + new Uri(host.BaseUrl).IdnHost, StringComparison.OrdinalIgnoreCase));

    private static CodeHostException TooLarge() => new(CodeHostException.TooLarge, "The archive is too large.");

    private static CodeHostException Failure(CodeHost host, HttpStatusCode status, bool archive) => (int)status switch
    {
        401 => new(CodeHostException.Refused, host.TokenProtected is null ? $"{host.Name} asks for a token, and none is set." : $"{host.Name} refused the token."),
        403 or 404 when archive => new(CodeHostException.Refused, host.TokenProtected is null
            ? $"{host.Name} did not give this repository. Check its name and the branch, tag or commit. If it is private, a platform administrator has to add a token under Connections."
            : $"{host.Name} did not give this repository. Check its name and the branch, tag or commit. If they are right, the token may not read this repository."),
        403 => new(CodeHostException.Refused, $"{host.Name} answered, but the token may not use its API. Check what the token is allowed to do."),
        404 => new(CodeHostException.Refused, $"{host.Name} answered, but not as a {(host.Kind == CodeHostKind.GitHub ? "GitHub" : "GitLab")} server. Check the address and the kind."),
        429 => new(CodeHostException.Refused, $"{host.Name} is limiting requests. Try again later."),
        >= 500 => new(CodeHostException.Unreachable, $"{host.Name} had a problem of its own (HTTP status {(int)status}). Try again later."),
        _ => new(CodeHostException.Refused, $"{host.Name} did not accept the request (HTTP status {(int)status})."),
    };
}
