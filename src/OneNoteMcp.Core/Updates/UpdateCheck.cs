using OneNoteMcp.Core.Results;

namespace OneNoteMcp.Core.Updates;

/// <summary>How one update check ended (#279), for the log. A reason names a status or an exception type, never a response body.</summary>
public enum UpdateCheckResult
{
    /// <summary>The setting `updateCheck` is off: no request was made.</summary>
    Disabled,

    /// <summary>The newest release that counts isn't newer than this server.</summary>
    UpToDate,

    /// <summary>A newer release is out; the next successful tool result carries the notice.</summary>
    NewerFound,

    /// <summary>The check failed or timed out. It isn't retried before its next scheduled time.</summary>
    Failed,
}

/// <param name="Result">How it ended.</param>
/// <param name="Tag">The newest release that counts, when one was found.</param>
/// <param name="Reason">Why it failed, for <see cref="UpdateCheckResult.Failed"/>.</param>
public sealed record UpdateCheckOutcome(UpdateCheckResult Result, string? Tag = null, string? Reason = null);

/// <summary>
/// The update notice (#279; spine AD-22): a background check asks the releases source for the newest release, and the
/// next successful tool result carries one AD-9 warning <see cref="ToolWarnings.UpdateAvailable"/> when it is newer than this
/// server, at most once per <see cref="NoticeInterval"/>. All state is in memory, per process. A tool call only reads it
/// (<see cref="TakeNotice"/>), never waits on a check. Thread-safe.
/// </summary>
/// <remarks>
/// Which releases count: never a draft or a tag that isn't a version; while this server is below 1.0.0 and not run by the
/// Claude Code plugin, prereleases count too (by semver, so a running 1.0.0-rc.1 still sees 1.0.0-rc.2); otherwise only
/// releases GitHub doesn't mark as prerelease and whose version has no pre-release part. The plugin counts stable releases
/// only at any version, because its catalog pins stable releases only (#338, AD-15), so a prerelease is an update it can't get.
/// </remarks>
public sealed class UpdateCheck
{
    /// <summary>The repository whose releases are checked. Frozen in every shipped binary: renaming or moving it breaks the check in every released server (AD-22).</summary>
    public const string Repository = "sentienceAdjacent/onenote-mcp";

    /// <summary>What a plugin user runs to update (README, AD-15).</summary>
    public const string PluginUpdateCommand = "/plugin marketplace update sentienceadjacent";

    /// <summary>The longest a check waits for the source.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The shortest time between two notices.</summary>
    public static readonly TimeSpan NoticeInterval = TimeSpan.FromHours(24);

    private static readonly ReleaseVersion FirstStable = ReleaseVersion.Parse("1.0.0");

    private readonly ReleaseVersion? current;
    private readonly string currentText;
    private readonly bool plugin;
    private readonly Func<bool> enabled;
    private readonly IReleaseSource source;
    private readonly TimeProvider clock;
    private readonly TimeSpan timeout;
    private readonly Lock gate = new();
    private string? newerTag;
    private DateTimeOffset? lastNotice;

    /// <param name="currentVersion">This server's version (`serverInfo.version`, AD-14).</param>
    /// <param name="plugin">True when the Claude Code plugin runs this server (`ONENOTE_MCP_PLUGIN=1`, AD-15): the notice names the plugin's update command, else the release page, and only stable releases count.</param>
    /// <param name="enabled">The setting `updateCheck` (AD-10), read at every check.</param>
    /// <param name="source">Where the releases come from.</param>
    /// <param name="clock">The clock for the timeout and the notice's 24 h gate.</param>
    /// <param name="timeout">The longest a check waits; <see cref="DefaultTimeout"/> when null.</param>
    public UpdateCheck(string currentVersion, bool plugin, Func<bool> enabled, IReleaseSource source, TimeProvider clock, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        ArgumentNullException.ThrowIfNull(enabled);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        currentText = currentVersion;
        ReleaseVersion.TryParse(currentVersion, out current);
        this.plugin = plugin;
        this.enabled = enabled;
        this.source = source;
        this.clock = clock;
        this.timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>
    /// One check. Never throws, except when <paramref name="cancellationToken"/> is cancelled. With the setting off the source
    /// isn't called and any notice found earlier is dropped. A source that ignores its token is left behind at the timeout.
    /// </summary>
    public async Task<UpdateCheckOutcome> CheckAsync(CancellationToken cancellationToken)
    {
        bool on;
        try
        {
            on = enabled();
        }
#pragma warning disable CA1031 // A check never fails the server; a settings read that throws counts as a failed check.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: $"the setting couldn't be read ({ex.GetType().Name})");
        }

        if (!on)
        {
            SetNewer(null);
            return new UpdateCheckOutcome(UpdateCheckResult.Disabled);
        }

        if (current is null)
        {
            return new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: "this server's version isn't a release version");
        }

        IReadOnlyList<ReleaseInfo> releases;
        using var timeoutSource = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        try
        {
            releases = await source.GetReleasesAsync(linked.Token).WaitAsync(timeout, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && timeoutSource.IsCancellationRequested))
        {
            return new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: "timed out");
        }
        catch (ReleaseSourceException ex)
        {
            return new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: ex.Message);
        }
#pragma warning disable CA1031 // Any failure is logged only (AD-13); the next check runs on schedule.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: ex.GetType().Name);
        }

        var newest = Newest(releases ?? []);
        if (newest is { } n && n.Version > current)
        {
            SetNewer(n.Tag);
            return new UpdateCheckOutcome(UpdateCheckResult.NewerFound, n.Tag);
        }

        SetNewer(null);
        return new UpdateCheckOutcome(UpdateCheckResult.UpToDate, newest?.Tag);
    }

    /// <summary>
    /// The notice for this tool result, or null: a newer release is known and no notice went out in the last
    /// <see cref="NoticeInterval"/>. Taking it starts that interval. Memory only; never waits.
    /// </summary>
    public ToolWarning? TakeNotice()
    {
        // No settings read here: the setting is read at each check, which drops a found notice when it is off.
        lock (gate)
        {
            if (newerTag is null)
            {
                return null;
            }

            var now = clock.GetUtcNow();
            if (lastNotice is { } last && now - last < NoticeInterval)
            {
                return null;
            }

            lastNotice = now;
            return Notice(newerTag);
        }
    }

    private (string Tag, ReleaseVersion Version)? Newest(IReadOnlyList<ReleaseInfo> releases)
    {
        var allowPrerelease = !plugin && current! < FirstStable;
        (string Tag, ReleaseVersion Version)? newest = null;
        foreach (var release in releases)
        {
            if (release is null || release.Draft || !ReleaseVersion.TryParse(release.Tag, out var version))
            {
                continue;
            }

            if (!allowPrerelease && (release.Prerelease || version.IsPreRelease))
            {
                continue;
            }

            if (newest is null || version > newest.Value.Version)
            {
                newest = (release.Tag, version);
            }
        }

        return newest;
    }

    private void SetNewer(string? tag)
    {
        lock (gate)
        {
            newerTag = tag;
        }
    }

    private ToolWarning Notice(string tag)
    {
        var message = $"A newer version of OneNoteMcp is out: {tag}. This server is {currentText}.";
        var userAction = plugin
            ? $"Tell the user once, not again in this conversation: to update the OneNote plugin in Claude Code, run {PluginUpdateCommand}, then restart Claude Code. The plugin catalog usually lists a new release within a few minutes of it coming out, so if the update finds nothing yet, try again later."
            : $"Tell the user once, not again in this conversation: the new release is at https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}. Nothing updates by itself. If they use the Claude desktop app, the extension updates by dragging the new onenote-com-mcp.mcpb onto Settings > Desktop app > Extensions (it replaces the old one), and the guide plugin updates separately under Customize > Plugins > OneNote MCP guide > Update.";
        return new ToolWarning(ToolWarnings.UpdateAvailable, message, userAction);
    }
}
