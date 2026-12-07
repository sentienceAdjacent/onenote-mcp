namespace OneNoteMcp.Core.Updates;

/// <summary>
/// One release as the releases source lists it (#279): its tag, and GitHub's own prerelease and draft flags. Nothing else
/// of the response is kept.
/// </summary>
public sealed record ReleaseInfo(string Tag, bool Prerelease, bool Draft);

/// <summary>
/// Where the update check gets the published releases (#279). The server's is GitHub's public releases API; tests pass a
/// fake, so no test makes a network call. A failure throws; <see cref="UpdateCheck"/> catches and reports it.
/// </summary>
public interface IReleaseSource
{
    Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken);
}

/// <summary>A releases source that failed for a reason it can name, such as an HTTP status (#279). The reason never quotes the response.</summary>
public sealed class ReleaseSourceException : Exception
{
    public ReleaseSourceException()
    {
    }

    public ReleaseSourceException(string message)
        : base(message)
    {
    }

    public ReleaseSourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
