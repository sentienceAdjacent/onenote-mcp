using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Search;

/// <summary>
/// Runs the search-cache fill (#317, <see cref="PageTextCacheFill"/>) once per server process, in the background, and
/// logs one line when it ends, with its start and finish times (#333). It first waits for the client to connect: the connection's role is decided when the
/// client first lists or calls tools (<see cref="FormConnection"/>). It skips the fill when no client has connected
/// within <see cref="ClientWait"/>, in the permission form's own process (<see cref="ConnectionRole.Answerer"/>), and when
/// OneNote isn't running with a window, so it never starts OneNote (AD-3). Never throws. Only <c>Program</c> adds it
/// (<see cref="ServerSetup.AddPageTextCacheFill"/>), so test hosts never fill.
/// </summary>
public sealed partial class PageTextCacheFillService : BackgroundService
{
    /// <summary>How long the fill waits for the client to connect before it gives up.</summary>
    public static readonly TimeSpan ClientWait = TimeSpan.FromSeconds(60);

    /// <summary>How often it looks whether the client has connected.</summary>
    internal static readonly TimeSpan ClientPoll = TimeSpan.FromMilliseconds(250);

    private readonly PageTextCacheFill fill;
    private readonly Func<ConnectionRole?> role;
    private readonly Func<bool> oneNoteRunning;
    private readonly TimeProvider clock;
    private readonly ILogger logger;

    /// <param name="fill">The fill.</param>
    /// <param name="role">This process's connection role, or null until the client has connected.</param>
    /// <param name="oneNoteRunning">True when OneNote runs with a window; it must never touch COM.</param>
    /// <param name="clock">The wait's clock.</param>
    /// <param name="logger">The log.</param>
    public PageTextCacheFillService(PageTextCacheFill fill, Func<ConnectionRole?> role, Func<bool> oneNoteRunning, TimeProvider clock, ILogger<PageTextCacheFillService> logger)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(oneNoteRunning);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        this.fill = fill;
        this.role = role;
        this.oneNoteRunning = oneNoteRunning;
        this.clock = clock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the startup path: the host goes on serving while the fill waits and runs.
        await Task.Yield();
        try
        {
            await RunOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>The wait, the checks and the fill, logged. Never throws, except on a stop.</summary>
    public async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (await SkipReasonAsync(stoppingToken).ConfigureAwait(false) is { } reason)
            {
                Skipped(logger, reason);
                return;
            }

            var result = await fill.RunAsync(stoppingToken).ConfigureAwait(false);
            Finished(logger, result.Outcome.ToString(), result.Pages, result.Read, result.Cached, result.ElapsedMs, Utc(result.StartedAt), Utc(result.FinishedAt), result.Entries, result.Bytes, result.Error?.ToString() ?? "-");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The fill is best-effort: a search reads what isn't cached, so it never stops the server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Failed(logger, ex.GetType().Name);
        }
    }

    /// <summary>Why the fill doesn't run, or null when it should.</summary>
    public async Task<string?> SkipReasonAsync(CancellationToken stoppingToken)
    {
        var started = clock.GetTimestamp();
        ConnectionRole? decided;
        while ((decided = role()) is null)
        {
            if (clock.GetElapsedTime(started) >= ClientWait)
            {
                return "noClient";
            }

            await Task.Delay(ClientPoll, clock, stoppingToken).ConfigureAwait(false);
        }

        if (decided == ConnectionRole.Answerer)
        {
            return "permissionForm";
        }

        return oneNoteRunning() ? null : "oneNoteNotRunning";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "search cache fill skipped reason={Reason}")]
    private static partial void Skipped(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "search cache fill finished outcome={Outcome} pages={Pages} read={Read} cached={Cached} ms={ElapsedMs} started={Started} finished={FinishedAt} entries={Entries} cacheBytes={CacheBytes} error={Error}")]
    private static partial void Finished(ILogger logger, string outcome, int pages, int read, int cached, long elapsedMs, string started, string finishedAt, int entries, long cacheBytes, string error);

    /// <summary>A UTC time to the millisecond, for the log line (#333).</summary>
    internal static string Utc(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Warning, Message = "search cache fill failed reason={Reason}")]
    private static partial void Failed(ILogger logger, string reason);
}
