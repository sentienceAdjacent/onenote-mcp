using System.Net;
using System.Text;
using OneNoteMcp.Core.Updates;
using OneNoteMcp.Server.Updates;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>#279: the request the update check sends, through a fake handler. No test here reaches the network.</summary>
public sealed class GitHubReleaseSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Request_IsOneAnonymousGet_ToTheReleasesUrl_WithTheRequiredHeaders()
    {
        var handler = new FakeHandler(_ => Json("""[{"tag_name": "v0.14.0-rc.1", "prerelease": true, "draft": false}]"""));
        using var source = new GitHubReleaseSource(handler);

        var releases = await source.GetReleasesAsync(Ct);

        Assert.Equal([new ReleaseInfo("v0.14.0-rc.1", true, false)], releases);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=20", request.RequestUri!.AbsoluteUri);
        Assert.Equal("OneNoteMcp", request.Headers.UserAgent.ToString());
        Assert.Equal("application/vnd.github+json", request.Headers.Accept.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.Null(request.Content);
        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(h => h.Key).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently, "HTTP 301")]
    [InlineData(HttpStatusCode.Found, "HTTP 302")]
    [InlineData(HttpStatusCode.Forbidden, "HTTP 403")]
    [InlineData((HttpStatusCode)429, "HTTP 429")]
    [InlineData(HttpStatusCode.InternalServerError, "HTTP 500")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "HTTP 503")]
    public async Task ErrorStatus_FailsWithTheStatusCode(HttpStatusCode status, string reason)
    {
        using var source = new GitHubReleaseSource(new FakeHandler(_ => Json("""{"message": "rate limited"}""", status)));

        var ex = await Assert.ThrowsAsync<ReleaseSourceException>(() => source.GetReleasesAsync(Ct));

        Assert.Equal(reason, ex.Message);
    }

    [Fact]
    public async Task ErrorStatus_ThroughTheCheck_IsAFailureWithTheStatus()
    {
        using var source = new GitHubReleaseSource(new FakeHandler(_ => Json("{}", HttpStatusCode.Forbidden)));
        var check = new UpdateCheck("0.13.0-rc.1", plugin: false, () => true, source, TimeProvider.System);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.Failed, outcome.Result);
        Assert.Equal("HTTP 403", outcome.Reason);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task ResponseOver1MB_IsRefused()
    {
        var big = "[" + string.Join(",", Enumerable.Repeat("""{"tag_name": "v0.1.0", "body": "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx"}""", 20_000)) + "]";
        Assert.True(Encoding.UTF8.GetByteCount(big) > GitHubReleaseSource.MaxResponseBytes);
        using var source = new GitHubReleaseSource(new FakeHandler(_ => Json(big)));

        await Assert.ThrowsAsync<ReleaseSourceException>(() => source.GetReleasesAsync(Ct));
    }

    [Fact]
    public async Task ResponseOver1MB_WithoutALength_IsRefused()
    {
        var big = new string(' ', GitHubReleaseSource.MaxResponseBytes) + "[]";
        using var source = new GitHubReleaseSource(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnseekableStream(Encoding.UTF8.GetBytes(big))),
        }));

        await Assert.ThrowsAsync<ReleaseSourceException>(() => source.GetReleasesAsync(Ct));
    }

    [Fact]
    public async Task NotJson_IsAFailureThatDoesNotQuoteTheBody()
    {
        using var source = new GitHubReleaseSource(new FakeHandler(_ => Json("<html>secret page</html>")));

        var ex = await Assert.ThrowsAsync<ReleaseSourceException>(() => source.GetReleasesAsync(Ct));

        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>A stream with no length, so the content has no Content-Length and the cap applies while reading.</summary>
    private sealed class UnseekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
