using Microsoft.Extensions.Logging;

namespace OneNoteMcp.Server.Logging;

/// <summary>
/// The pending-write records' warnings (AD-18; backlog 31): a fixed text and an exception type name, never a path (AD-13).
/// </summary>
public static partial class PendingWritesLog
{
    public static void Problem(ILogger logger, string problem)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(problem);
        Log(logger, problem);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "pending writes: {Problem}")]
    private static partial void Log(ILogger logger, string problem);
}
