using Microsoft.Extensions.Logging;

namespace OneNoteMcp.Server.Logging;

/// <summary>
/// AD-7's page-background switch (backlog 59): each switch, put-back and recovery, with the registry values only, never a
/// colour, page content or a path (AD-13).
/// </summary>
public static partial class DarkModeLog
{
    public static void Line(ILogger logger, string line)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(line);
        Log(logger, line);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "dark mode: {Line}")]
    private static partial void Log(ILogger logger, string line);
}
