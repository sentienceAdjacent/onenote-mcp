using Microsoft.Extensions.Logging;
using OneNoteMcp.Com;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Server.Logging;

/// <summary>
/// The startup lines. The settings line carries the status, the path and the field-naming reason, never the
/// settings values.
/// </summary>
public static partial class StartupLog
{
    public static void Started(ILogger logger, string version, int processId, SettingsSnapshot settings, FileLogStart fileLog)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fileLog);

        ServerStarted(logger, version, processId, settings.Status.ToString(), settings.Path, settings.Reason ?? "-", fileLog.FilePath ?? "-");
        if (settings.EnvironmentWarning is { } warning)
        {
            EnvironmentIgnored(logger, warning);
        }

        if (fileLog.FailureReason is { } failure)
        {
            FileLogDisabled(logger, fileLog.Directory, failure);
        }
    }

    /// <summary>The startup integrity line (AD-3): a warning on a mismatch, since every activation will then refuse.</summary>
    public static void Integrity(ILogger logger, IntegrityReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Matches)
        {
            IntegrityMatched(logger, report.Describe());
        }
        else
        {
            IntegrityMismatched(logger, report.Describe());
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "integrity check match=true {Levels}")]
    private static partial void IntegrityMatched(ILogger logger, string levels);

    [LoggerMessage(Level = LogLevel.Warning, Message = "integrity check match=false {Levels}: OneNote calls will fail with IntegrityMismatch")]
    private static partial void IntegrityMismatched(ILogger logger, string levels);

    [LoggerMessage(Level = LogLevel.Information, Message = "server started version={Version} pid={ProcessId} settingsStatus={SettingsStatus} settingsPath={SettingsPath} settingsReason={SettingsReason} logFile={LogFile}")]
    private static partial void ServerStarted(ILogger logger, string version, int processId, string settingsStatus, string settingsPath, string settingsReason, string logFile);

    /// <summary>
    /// The first-start copy of the old settings.json (AD-10 Where the files live): its outcome only, never a path (the folders
    /// are named by kind: old AppData folder, new profile folder).
    /// </summary>
    public static void SettingsMoved(ILogger logger, SettingsMoveOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(logger);
        switch (outcome)
        {
            case SettingsMoveOutcome.Copied:
                Moved(logger, "settings.json copied from the old AppData folder to the profile folder; the old file's schemaVersion was raised");
                break;
            case SettingsMoveOutcome.CopiedNotRaised:
                MoveProblem(logger, "settings.json copied from the old AppData folder to the profile folder, but the old file's schemaVersion couldn't be raised, so an older server still running may write it");
                break;
            case SettingsMoveOutcome.OldNotCopied:
                MoveProblem(logger, "the old settings.json in the AppData folder is invalid or newer, so it wasn't copied; reads warn oldSettingsNotCopied");
                break;
            case SettingsMoveOutcome.Failed:
                MoveProblem(logger, "the old settings.json couldn't be copied to the profile folder (lock busy, or the folder isn't writable); the next start tries again");
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "settings move: {Line}")]
    private static partial void Moved(ILogger logger, string line);

    [LoggerMessage(Level = LogLevel.Warning, Message = "settings move: {Line}")]
    private static partial void MoveProblem(ILogger logger, string line);

    [LoggerMessage(Level = LogLevel.Warning, Message = "setting from the environment ignored reason={Reason}")]
    private static partial void EnvironmentIgnored(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "file log disabled, logging to stderr only logDir={LogDir} reason={Reason}")]
    private static partial void FileLogDisabled(ILogger logger, string logDir, string reason);
}
