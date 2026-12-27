using System.IO.Pipelines;
using System.Text;
using Cove.Api.Auth;
using Cove.Api.CodeReviews;
using Cove.Api.Endpoints;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.Http;

namespace Cove.IntegrationTests;

/// <summary>These tests fill the places for a review in memory, which the whole process shares. So they run while no other test does.</summary>
[CollectionDefinition(nameof(CodeScanUploadTests), DisableParallelization = true)]
public sealed class CodeScanUploadCollection;

/// <summary>The upload handler by itself: who has to wait for whom, and what a refused form is told. Needs no database.</summary>
[Collection(nameof(CodeScanUploadTests))]
public sealed class CodeScanUploadTests
{
    private const string Boundary = "example";

    private static DefaultHttpContext Request(string who, Stream body)
    {
        var site = new Site { Code = "west", Name = "West" };
        var http = new DefaultHttpContext();
        http.Items[SiteScopeMiddleware.AccessItem] = new Access { Subject = who, DisplayName = who, Kind = "user", Provider = "settings", Groups = [], Sites = [site], ActiveSite = site, Roles = ["analyst"] };
        http.Request.Method = "POST";
        http.Request.ContentType = "multipart/form-data; boundary=" + Boundary;
        http.Request.Body = body;
        return http;
    }

    private static MemoryStream Form(string name, int fields = 0, int size = 9)
    {
        var text = new StringBuilder($"--{Boundary}\r\nContent-Disposition: form-data; name=\"name\"\r\n\r\n{name}\r\n");
        for (var i = 0; i < fields; i++) text.Append($"--{Boundary}\r\nContent-Disposition: form-data; name=\"f{i}\"\r\n\r\nx\r\n");
        text.Append($"--{Boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.zip\"\r\n\r\n{new string('x', size)}\r\n--{Boundary}--\r\n");
        return new(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static async Task<(int Status, string Detail)> SendAsync(DefaultHttpContext http, CancellationToken ct = default, CodeScanOptions? limits = null)
    {
        // The queries are only reached by an upload that holds a zip.
        var result = await CodeScanEndpoints.UploadAsync(http, null!, new CoveOptions { CodeScan = limits ?? new() }, ct);
        http.Response.Body = new MemoryStream();
        http.RequestServices = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(
            Microsoft.Extensions.DependencyInjection.LoggingServiceCollectionExtensions.AddLogging(new Microsoft.Extensions.DependencyInjection.ServiceCollection()));
        await result.ExecuteAsync(http);
        return (http.Response.StatusCode, Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray()));
    }

    [Fact]
    public async Task Someone_who_sends_slowly_holds_up_only_their_own_next_upload()
    {
        using var stop = new CancellationTokenSource();
        // Three bodies that never arrive: more than there are places.
        var slow = Enumerable.Range(1, 3).Select(i => SendAsync(Request("slow" + i, new Pipe().Reader.AsStream()), stop.Token)).ToList();
        Assert.All(slow, s => Assert.False(s.IsCompleted));

        var other = await SendAsync(Request("other", Form("x"))).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(422, other.Status);
        Assert.Contains("not_a_zip", other.Detail);

        var second = await SendAsync(Request("slow1", Form("x"))).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(429, second.Status);
        Assert.Contains("Your other upload is still running", second.Detail);

        await stop.CancelAsync();
        foreach (var s in slow) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s);
        // Let go again after the first ended.
        Assert.Equal(422, (await SendAsync(Request("slow1", Form("x")))).Status);
    }

    [Fact]
    public async Task More_senders_than_places_are_refused_before_a_byte_of_theirs_is_read()
    {
        using var stop = new CancellationTokenSource();
        var slow = Enumerable.Range(1, CodeReviewIntake.MostInMemory).Select(i => SendAsync(Request("slow" + i, new Pipe().Reader.AsStream()), stop.Token)).ToList();
        for (var i = 0; i < 3; i++)
        {
            var body = Form("x");
            var http = Request("late" + i, body);
            var refused = await SendAsync(http).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal((429, "60", 0L), (refused.Status, http.Response.Headers.RetryAfter.ToString(), body.Position));
            Assert.Contains("code_scan_busy", refused.Detail);
        }
        await stop.CancelAsync();
        foreach (var s in slow) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s);
        // Every place is free again, and who was refused holds no turn.
        for (var i = 0; i <= CodeReviewIntake.MostInMemory; i++) Assert.Equal(422, (await SendAsync(Request("late0", Form("x")))).Status);
    }

    [Fact]
    public async Task Only_a_zip_that_is_too_large_is_called_too_large()
    {
        var limits = new CodeScanOptions { MaxUploadBytes = 20_000 };
        var large = await SendAsync(Request("a", Form("x", size: 30_000)), limits: limits);
        Assert.Equal(413, large.Status);
        foreach (var (form, said) in new[] { (Form(new string('n', 10_000)), "200 characters at most"), (Form("x", fields: 40), "The form holds more than") })
        {
            var refused = await SendAsync(Request("b", form), limits: limits);
            Assert.Equal(422, refused.Status);
            Assert.True(refused.Detail.Contains(said, StringComparison.Ordinal), refused.Detail);
            Assert.DoesNotContain("zip is larger", refused.Detail);
        }
    }
}
