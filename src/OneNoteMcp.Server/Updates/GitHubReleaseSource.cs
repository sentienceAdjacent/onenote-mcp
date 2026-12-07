using System.Globalization;
using System.Net.Http.Headers;
using OneNoteMcp.Core.Updates;

namespace OneNoteMcp.Server.Updates;

/// <summary>
/// GitHub's public releases API for the update check (#279; spine AD-22): one anonymous
/// `GET https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=20` with `User-Agent: OneNoteMcp` and
/// `Accept: application/vnd.github+json`. No token, no notebook data or ID; GitHub sees the IP address, as with any web request. A status other than success
/// throws <see cref="ReleaseSourceException"/> naming the status code (a redirect included: none is followed); a body over <see cref="MaxResponseBytes"/> is refused.
/// </summary>
public sealed class GitHubReleaseSource : IReleaseSource, IDisposable
{
    /// <summary>The one URL the server ever requests.</summary>
    public static readonly Uri ReleasesUrl = new($"https://api.github.com/repos/{UpdateCheck.Repository}/releases?per_page=20");

    /// <summary>The User-Agent GitHub requires; no version, which the check doesn't need (plan Design Notes 3).</summary>
    public const string UserAgent = "OneNoteMcp";

    public const string Accept = "application/vnd.github+json";

    /// <summary>The largest response read: 20 releases are a few tens of KB.</summary>
    public const int MaxResponseBytes = 1024 * 1024;

    private readonly HttpClient client;

    /// <param name="handler">The HTTP handler; tests pass a fake, so no test calls out. Null is a default handler.</param>
    public GitHubReleaseSource(HttpMessageHandler? handler = null)
    {
        // One URL only: no redirect is followed, so a 3xx is a failure with its status (AD-22).
        client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
        {
            // The update check's own 10 s timeout governs; this is only a backstop.
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, null));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(Accept));

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReleaseSourceException(string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)response.StatusCode}"));
        }

        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
        {
            throw new ReleaseSourceException("the response is over 1 MB");
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    throw new ReleaseSourceException("the response is over 1 MB");
                }

                buffer.Write(chunk, 0, read);
            }

            return GitHubReleases.Parse(System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        }
    }

    public void Dispose() => client.Dispose();
}
