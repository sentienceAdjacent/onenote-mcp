using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OneNoteMcp.Core.Updates;

namespace OneNoteMcp.Server.Updates;

/// <summary>
/// The update check's schedule (#279; spine AD-22): one check when the server starts, in the background, then one every
/// <see cref="Interval"/>. A failure is logged and waits for the next scheduled check; nothing is retried sooner. Never
/// throws. Only <c>Program</c> adds it (<see cref="ServerSetup.AddUpdateCheck"/>), so test hosts never call out.
/// </summary>
public sealed partial class UpdateCheckService : BackgroundService
{
    /// <summary>The time between checks.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private readonly UpdateCheck check;
    private readonly TimeProvider clock;
    private readonly ILogger logger;

    public UpdateCheckService(UpdateCheck check, TimeProvider clock, ILogger<UpdateCheckService> logger)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        this.check = check;
        this.clock = clock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the startup path: the host goes on serving while the first check runs.
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Interval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>One check, logged. Never throws, except on a stop.</summary>
    internal async Task CheckOnceAsync(CancellationToken stoppingToken)
    {
        UpdateCheckOutcome outcome;
        try
        {
            outcome = await check.CheckAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The check is best-effort (AD-13): it never stops the server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            outcome = new UpdateCheckOutcome(UpdateCheckResult.Failed, Reason: ex.GetType().Name);
        }

        switch (outcome.Result)
        {
            case UpdateCheckResult.Disabled:
                Disabled(logger);
                break;
            case UpdateCheckResult.UpToDate:
                UpToDate(logger, outcome.Tag ?? "-");
                break;
            case UpdateCheckResult.NewerFound:
                NewerFound(logger, outcome.Tag ?? "-");
                break;
            default:
                Failed(logger, outcome.Reason ?? "-");
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "update check off (updateCheck is false): no request made")]
    private static partial void Disabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "update check: up to date newest={Tag}")]
    private static partial void UpToDate(ILogger logger, string tag);

    [LoggerMessage(Level = LogLevel.Information, Message = "update check: a newer release is out tag={Tag}")]
    private static partial void NewerFound(ILogger logger, string tag);

    [LoggerMessage(Level = LogLevel.Warning, Message = "update check failed reason={Reason}; the next check is in 24 h")]
    private static partial void Failed(ILogger logger, string reason);
}
