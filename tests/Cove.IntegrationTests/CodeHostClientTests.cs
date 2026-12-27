using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using Cove.Api.CodeReviews;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CodeScan;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Cove.IntegrationTests;

/// <summary>Plays every code host at the one place where COVE's calls leave. No test here, or anywhere, calls a real one.</summary>
internal sealed class StandInCodeHost : HttpMessageHandler, IOutgoingHttp
{
    /// <summary>What a host says that must reach nobody.</summary>
    public const string Said = "what-the-host-said";
    public List<HttpRequestMessage> Seen { get; } = [];
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } = (_, _) => throw new InvalidOperationException("No call was expected.");
    public IEnumerable<string> Urls => Seen.Select(r => r.RequestUri!.AbsoluteUri);

    public HttpMessageHandler Handler(Action<SocketsHttpHandler>? shape = null) => this;

    public void Answers(params HttpResponseMessage[] inTurn)
    {
        var next = Seen.Count;
        var first = next;
        Answer = (_, _) => Task.FromResult(inTurn[next++ - first]);
    }

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status) { Content = new StringContent($$"""{"message":"{{Said}}"}""", Encoding.UTF8, "application/json"), ReasonPhrase = Said };
    public static HttpResponseMessage To(string location, HttpStatusCode status = HttpStatusCode.Found)
    {
        var response = Status(status);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }
    public static HttpResponseMessage Zip(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Seen.Add(request);
        return Answer(request, ct);
    }
}

/// <summary>What COVE asks a code host, where it lets itself be sent, and what it tells people. Needs no database.</summary>
public sealed class CodeHostClientTests
{
    private const string Token = "made-up-token-of-a-code-host";
    private const string GitHub = "https://github.com", Enterprise = "https://github.example.test", GitLab = "https://gitlab.example.test/code";
    private const string Archive = "https://codeload.github.com/example/payroll/legacy.zip/refs/heads/main?token=made-up";
    private static readonly byte[] Bytes = "PK made up"u8.ToArray();
    private static readonly EphemeralDataProtectionProvider Protection = new();
    private readonly StandInCodeHost _host = new();

    private static CodeHost Host(string address, bool token = true)
    {
        var site = Guid.NewGuid();
        return new()
        {
            SiteId = site,
            Name = "Our host",
            Kind = address == GitLab ? CodeHostKind.GitLab : CodeHostKind.GitHub,
            BaseUrl = address,
            TokenProtected = token ? CodeHostTokens.Protect(Protection, site, Token) : null,
            ChangedBy = "test",
            ChangedByName = "Test",
        };
    }

    private async Task<byte[]> FetchAsync(CodeHost host, string repository = "example/payroll", string? reference = null, long max = 1000, TimeSpan? timeout = null)
    {
        using var client = new CodeHostClient(_host, Protection, timeout ?? TimeSpan.FromSeconds(20));
        return (await client.FetchAsync(host, repository, reference, max, CancellationToken.None)).ToArray();
    }

    private async Task<string> RefusedAsync(string code, CodeHost host, long max = 1000, TimeSpan? timeout = null)
    {
        var refused = await Assert.ThrowsAsync<CodeHostException>(() => FetchAsync(host, max: max, timeout: timeout));
        Assert.Equal(code, refused.Code);
        foreach (var secret in new[] { StandInCodeHost.Said, Token, "codeload", "evil" }) Assert.DoesNotContain(secret, refused.ToString(), StringComparison.Ordinal);
        return refused.Message;
    }

    private static string? TokenOf(HttpRequestMessage request) =>
        request.Headers.Authorization?.ToString() ?? (request.Headers.TryGetValues("PRIVATE-TOKEN", out var values) ? values.Single() : null);

    [Theory]
    [InlineData(GitHub, "example/payroll", null, "https://api.github.com/repos/example/payroll/zipball")]
    [InlineData(GitHub, "example/payroll", "release/7", "https://api.github.com/repos/example/payroll/zipball/release/7")]
    [InlineData(Enterprise, "example/payroll", "main", "https://github.example.test/api/v3/repos/example/payroll/zipball/main")]
    [InlineData(GitLab, "example/hr/payroll", null, "https://gitlab.example.test/code/api/v4/projects/example%2Fhr%2Fpayroll/repository/archive.zip")]
    [InlineData(GitLab, "example/payroll", "release/7", "https://gitlab.example.test/code/api/v4/projects/example%2Fpayroll/repository/archive.zip?sha=release%2F7")]
    public async Task Each_kind_of_host_is_asked_in_its_own_way(string address, string repository, string? reference, string expected)
    {
        _host.Answers(StandInCodeHost.Zip(Bytes));
        Assert.Equal(Bytes, await FetchAsync(Host(address), repository, reference));
        var asked = Assert.Single(_host.Seen);
        Assert.Equal((HttpMethod.Get, expected), (asked.Method, asked.RequestUri!.AbsoluteUri));
        Assert.Equal("COVE", asked.Headers.UserAgent.ToString());
        Assert.Equal(address == GitLab ? Token : "Bearer " + Token, TokenOf(asked));
        Assert.Equal(address == GitLab ? "" : "application/vnd.github+json", asked.Headers.Accept.ToString());
        Assert.Equal(address != GitLab, asked.Headers.TryGetValues("X-GitHub-Api-Version", out var version) && version.Single() == "2022-11-28");
    }

    [Fact]
    public async Task Without_a_token_none_is_sent()
    {
        _host.Answers(StandInCodeHost.Zip(Bytes), StandInCodeHost.Zip(Bytes));
        await FetchAsync(Host(GitHub, token: false));
        await FetchAsync(Host(GitLab, token: false));
        Assert.All(_host.Seen, r => Assert.Null(TokenOf(r)));
    }

    [Theory]
    [InlineData(GitHub, Archive)]
    [InlineData(Enterprise, "https://codeload.github.example.test/example/payroll/zip/main")]
    public async Task The_archive_host_of_GitHub_is_followed_without_the_token(string address, string archive)
    {
        _host.Answers(StandInCodeHost.To(archive), StandInCodeHost.Zip(Bytes));
        Assert.Equal(Bytes, await FetchAsync(Host(address)));
        Assert.Equal(archive, _host.Urls.Last());
        Assert.Equal(["Bearer " + Token, null], _host.Seen.Select(TokenOf));
        // Not under another name either.
        Assert.DoesNotContain(Token, _host.Seen[1].Headers.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_host_is_followed_and_gets_the_token()
    {
        _host.Answers(StandInCodeHost.To("/repositories/7/zipball", HttpStatusCode.MovedPermanently), StandInCodeHost.To(Archive), StandInCodeHost.Zip(Bytes));
        await FetchAsync(Host(GitHub));
        Assert.Equal("https://api.github.com/repositories/7/zipball", _host.Urls.ElementAt(1));
        Assert.Equal(["Bearer " + Token, "Bearer " + Token, null], _host.Seen.Select(TokenOf));
    }

    [Theory]
    [InlineData(GitHub, "https://evil.example.test/a.zip")]
    [InlineData(GitHub, "https://codeload.github.com.evil.example.test/a.zip")]
    [InlineData(GitHub, "https://codeload.github.com@evil.example.test/a.zip")]
    [InlineData(GitHub, "https://codeload.github.com:8443/a.zip")]
    [InlineData(GitHub, "http://codeload.github.com/a.zip")]
    [InlineData(GitHub, "http://api.github.com/a.zip")]
    [InlineData(GitHub, "//evil.example.test/a.zip")]
    [InlineData(GitHub, "file:///etc/passwd")]
    [InlineData(GitHub, "http://169.254.169.254/latest")]
    [InlineData(Enterprise, "https://codeload.github.com/a.zip")]
    [InlineData(GitLab, "https://codeload.gitlab.example.test/a.zip")]
    [InlineData(GitLab, "http://gitlab.example.test/a.zip")]
    [InlineData(GitLab, "https://gitlab.example.test:8443/a.zip")]
    [InlineData(GitLab, null)]
    public async Task Any_other_place_is_refused_before_it_is_called(string address, string? location)
    {
        _host.Answers(location is null ? StandInCodeHost.Status(HttpStatusCode.Found) : StandInCodeHost.To(location));
        await RefusedAsync("code_host_redirect_refused", Host(address));
        Assert.Single(_host.Seen);
    }

    [Fact]
    public async Task Three_redirects_are_followed_and_a_fourth_is_not()
    {
        var there = StandInCodeHost.To;
        _host.Answers(there("/1", HttpStatusCode.Found), there("/2", HttpStatusCode.Found), there("/3", HttpStatusCode.Found), StandInCodeHost.Zip(Bytes));
        Assert.Equal(Bytes, await FetchAsync(Host(GitLab)));
        _host.Seen.Clear();
        _host.Answers(there("/1", HttpStatusCode.Found), there("/2", HttpStatusCode.Found), there("/3", HttpStatusCode.Found), there("/4", HttpStatusCode.Found));
        await RefusedAsync("code_host_redirect_refused", Host(GitLab));
        Assert.Equal(4, _host.Seen.Count);
    }

    /// <summary>A body that never ends, and says nothing about its size.</summary>
    private sealed class Endless : Stream
    {
        public long Sent { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { buffer.AsSpan(offset, count).Fill((byte)'P'); Sent += count; return count; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_size_is_counted_as_it_arrives()
    {
        var endless = new Endless();
        _host.Answers(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(endless) });
        await RefusedAsync("payload_too_large", Host(GitHub), max: 200_000);
        Assert.InRange(endless.Sent, 200_001, 400_000);

        // One that says it is too large is not read at all.
        var unread = new Endless();
        var large = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(unread) };
        large.Content.Headers.ContentLength = 200_001;
        _host.Answers(large);
        await RefusedAsync("payload_too_large", Host(GitHub), max: 200_000);
        Assert.Equal(0, unread.Sent);

        _host.Answers(StandInCodeHost.Zip(Bytes));
        Assert.Equal(Bytes, await FetchAsync(Host(GitHub), max: Bytes.Length));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "code_host_refused")]
    [InlineData(HttpStatusCode.Forbidden, "code_host_refused")]
    [InlineData(HttpStatusCode.NotFound, "code_host_refused")]
    [InlineData(HttpStatusCode.TooManyRequests, "code_host_refused")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "code_host_refused")]
    [InlineData(HttpStatusCode.OK, "code_host_refused")] // a page, not an archive
    [InlineData(HttpStatusCode.InternalServerError, "code_host_unreachable")]
    public async Task What_the_host_says_reaches_nobody(HttpStatusCode status, string code)
    {
        _host.Answers(StandInCodeHost.Status(status), StandInCodeHost.Status(status));
        await RefusedAsync(code, Host(GitHub));
        await RefusedAsync(code, Host(GitLab, token: false));
    }

    [Fact]
    public async Task A_host_that_does_not_answer_is_told_apart()
    {
        _host.Answer = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };
        Assert.Contains("in time", await RefusedAsync("code_host_unreachable", Host(GitHub), timeout: TimeSpan.FromMilliseconds(100)));
        _host.Answer = (_, _) => throw new HttpRequestException(StandInCodeHost.Said);
        Assert.Contains("could not be reached", await RefusedAsync("code_host_unreachable", Host(GitHub)));
        _host.Answer = (_, _) => throw new HttpRequestException(StandInCodeHost.Said, new AuthenticationException(StandInCodeHost.Said));
        Assert.Contains("certificate", await RefusedAsync("code_host_unreachable", Host(GitHub)));

        // A download that stalls half way counts against the same limit.
        _host.Answers(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new System.IO.Pipelines.Pipe().Reader.AsStream()) });
        Assert.Contains("in time", await RefusedAsync("code_host_unreachable", Host(GitHub), timeout: TimeSpan.FromMilliseconds(100)));

        // The person who asked went away: that is no failure of the host.
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        using var client = new CodeHostClient(_host, Protection);
        _host.Answer = (_, ct) => Task.FromCanceled<HttpResponseMessage>(ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.FetchAsync(Host(GitHub), "example/payroll", null, 10, gone.Token));
    }

    [Fact]
    public async Task A_token_of_another_site_or_a_lost_key_ring_opens_nothing_and_calls_nobody()
    {
        var host = Host(GitHub);
        host.SiteId = Guid.NewGuid();
        Assert.Contains("enter it again", await RefusedAsync("code_host_refused", host));
        Assert.Empty(_host.Seen);
    }

    [Theory]
    [InlineData("github", "example/payroll", "example/payroll")]
    [InlineData("github", " example/payroll.git ", "example/payroll")]
    [InlineData("github", "example/payroll.git.git", null)]
    [InlineData("gitlab", "example/payroll.git.GIT", null)]
    [InlineData("github", "example", null)]
    [InlineData("github", "example/hr/payroll", null)]
    [InlineData("github", "example/..", null)]
    [InlineData("github", "./payroll", null)]
    [InlineData("github", "example/pay roll", null)]
    [InlineData("github", "example/payroll?ref=x", null)]
    [InlineData("github", "example/payroll#x", null)]
    [InlineData("github", "example/%2e%2e", null)]
    [InlineData("github", "https://github.com/example/payroll", null)]
    [InlineData("github", "example\\payroll", null)]
    [InlineData("github", "example/payroll\n", "example/payroll")]
    [InlineData("github", "example/pay\nroll", null)]
    [InlineData("github", "/payroll", null)]
    [InlineData("github", null, null)]
    [InlineData("gitlab", "example/hr/payroll", "example/hr/payroll")]
    [InlineData("gitlab", "payroll", null)]
    [InlineData("gitlab", "example/../payroll", null)]
    [InlineData("gitlab", "a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t", "a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t")]
    [InlineData("gitlab", "a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t/u", null)]
    public void Only_the_path_of_a_repository_is_taken(string kind, string? typed, string? kept) => Assert.Equal(kept, CodeHostClient.Repository(kind, typed));

    [Theory]
    [InlineData("main", true)]
    [InlineData("release/7.1_a-b", true)]
    [InlineData("-main", false)]
    [InlineData("a..b", false)]
    [InlineData("a/./b", false)]
    [InlineData(".", false)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData("/a", false)]
    [InlineData("a?b", false)]
    [InlineData("a%2fb", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    public void Only_a_plain_ref_is_taken(string typed, bool taken) => Assert.Equal(taken, CodeHostClient.IsRef(typed));

    [Theory]
    [InlineData("github", "https://GitHub.com/", "https://github.com")]
    [InlineData("github", "https://github.example.test:8443", "https://github.example.test:8443")]
    [InlineData("gitlab", "https://gitlab.example.test/code/", "https://gitlab.example.test/code")]
    [InlineData("github", "https://github.com/example/payroll", null)]
    [InlineData("gitlab", "https://gitlab.com/example", null)]
    [InlineData("gitlab", "https://github.com", null)]
    [InlineData("github", "https://gitlab.com", null)]
    [InlineData("github", "http://github.example.test", null)]
    [InlineData("github", "github.com", null)]
    [InlineData("github", "https://someone:secret@github.example.test", null)]
    [InlineData("github", "https://@github.example.test", null)]
    [InlineData("gitlab", "https://gitlab.example.test?x=1", null)]
    [InlineData("gitlab", "https://gitlab.example.test#x", null)]
    [InlineData("gitlab", "", null)]
    public void Only_the_https_address_of_a_server_is_taken(string kind, string typed, string? kept)
    {
        var (address, problem) = CodeHostClient.Address(kind, typed);
        Assert.Equal((kept, kept is null), (address, problem is not null));
        Assert.DoesNotContain("secret", problem ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("git.example.test", "git.example.test", 443)]
    [InlineData("git.example.test:8443", "git.example.test", 8443)]
    [InlineData("git.example.test.", "git.example.test.", 443)]
    [InlineData("b\u00fccher.example.test:8443", "xn--bcher-kva.example.test", 8443)]
    [InlineData("\u4f8b\u3048.example.test", "xn--r8jz45g.example.test", 443)]
    [InlineData("192.0.2.7:8443", "192.0.2.7", 8443)]
    [InlineData("0xC0.2.7", "192.2.0.7", 443)]
    [InlineData("[2001:db8::1]", null, 0)]
    [InlineData("[2001:db8::1]:8443", null, 0)]
    [InlineData("[::ffff:192.0.2.7]", null, 0)]
    [InlineData("\u200dab.example.test", null, 0)]
    public void What_is_kept_of_an_address_leads_back_to_the_same_server(string server, string? host, int port)
    {
        var (address, problem) = CodeHostClient.Address("gitlab", $"https://{server}/code");
        Assert.Equal(host is not null, RepositoryAddress.TryParse($"https://{server}/example/payroll.git", out var repository, out var other));
        if (host is null)
        {
            Assert.Null(address);
            Assert.Equal((RepositoryAddress.NoSuchServer, RepositoryAddress.NoSuchServer), (problem, other));
            return;
        }
        foreach (var kept in new[] { address!, repository! })
        {
            var again = new Uri(kept);
            Assert.Equal((host, port), (again.IdnHost, again.Port));
        }
        Assert.Equal(address, CodeHostClient.Address("gitlab", address).Address);
        Assert.True(RepositoryAddress.TryParse(repository, out var twice, out _));
        Assert.Equal(repository, twice);
    }

    [Fact]
    public async Task A_stored_address_that_cannot_be_read_is_an_unreachable_host()
    {
        using var client = new CodeHostClient(_host, Protection);
        var refused = await Assert.ThrowsAsync<CodeHostException>(() => client.TestAsync(Host("https://2001:db8::1"), CancellationToken.None));
        Assert.Equal("code_host_unreachable", refused.Code);
        Assert.Empty(_host.Seen);
    }

    [Theory]
    [InlineData(GitHub, true, "https://api.github.com/rate_limit")]
    [InlineData(GitLab, true, "https://gitlab.example.test/code/api/v4/version")]
    [InlineData(GitLab, false, "https://gitlab.example.test/code/api/v4/projects?per_page=1")]
    public async Task A_test_asks_one_small_question(string address, bool token, string expected)
    {
        using var client = new CodeHostClient(_host, Protection);
        _host.Answers(StandInCodeHost.Status(HttpStatusCode.OK));
        await client.TestAsync(Host(address, token), CancellationToken.None);
        Assert.Equal(expected, Assert.Single(_host.Urls));

        _host.Answers(StandInCodeHost.Status(HttpStatusCode.Unauthorized));
        var refused = await Assert.ThrowsAsync<CodeHostException>(() => client.TestAsync(Host(address, token), CancellationToken.None));
        Assert.Contains(token ? "refused the token" : "asks for a token", refused.Message);
    }

    [Fact]
    public async Task A_test_of_a_GitHub_server_that_counts_no_requests_asks_for_another_page()
    {
        using var client = new CodeHostClient(_host, Protection);
        _host.Answers(StandInCodeHost.Status(HttpStatusCode.NotFound), StandInCodeHost.Status(HttpStatusCode.OK));
        await client.TestAsync(Host(Enterprise), CancellationToken.None);
        Assert.Equal(["https://github.example.test/api/v3/rate_limit", "https://github.example.test/api/v3/meta"], _host.Urls);

        // A page that is not an API is not a code host.
        _host.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<p>Welcome", MediaTypeHeaderValue.Parse("text/html")) });
        Assert.Contains("not as a GitHub server", (await Assert.ThrowsAsync<CodeHostException>(() => client.TestAsync(Host(Enterprise), CancellationToken.None))).Message);
    }

    [Fact]
    public void The_handler_follows_no_redirect_and_keeps_no_cookie()
    {
        using var handler = new SocketsHttpHandler();
        CodeHostClient.Shape(handler);
        Assert.Equal((false, false), (handler.AllowAutoRedirect, handler.UseCookies));
    }
}
