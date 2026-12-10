using System.Text.Json;
using System.Text.RegularExpressions;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Server.Hooks;

/// <summary>
/// AD-6's plugin guard: "the plugin blocks the model from editing <c>settings.json</c>", where the user's grants live.
/// The plugin's <c>PreToolUse</c> hook runs <c>OneNoteMcp.exe hook guard-settings</c> with Claude Code's hook JSON on
/// stdin. It denies a file write (<c>Edit</c>, <c>Write</c>, <c>MultiEdit</c>, <c>NotebookEdit</c>) whose path is the
/// server's <c>settings.json</c>, any <c>settings.json</c> in a folder named <c>OneNoteMcp</c> or <c>.onenote-mcp</c>, or anything
/// in a settings folder (the resolved settings path's folder, the default <c>%USERPROFILE%\.onenote-mcp</c> and the old
/// <c>%APPDATA%\OneNoteMcp</c>, which the first-start copy leaves in place: AD-10), ignoring case, so a file written there
/// can't be renamed over <c>settings.json</c>; and a shell command (<c>Bash</c>, <c>PowerShell</c>) whose text names any
/// of them, a settings folder also as <c>$APPDATA</c>, <c>$env:APPDATA</c> or <c>%APPDATA%</c> then <c>OneNoteMcp</c>,
/// or any path ending <c>AppData\Roaming\OneNoteMcp</c>, with either slash. Everything else, reads and unreadable input
/// included, is allowed silently. It also denies a shell command that runs the grant CLI (<c>OneNoteMcp</c>,
/// <c>OneNoteMcp.exe</c>, <c>OneNoteMcp.dll</c> or a path ending in one, quoted or not, or <c>dotnet run</c> of the
/// <c>OneNoteMcp.Server</c> project then <c>--</c>, followed by <c>grant</c>), and one that runs
/// <c>uninstall</c> the same way, whose <c>--purge</c> deletes <c>settings.json</c> and every grant in it: only the user
/// runs them. A bare <c>uninstall</c> only prints its usage, so denying it too costs nothing. It denies any other shell
/// command that starts the server's file the same ways, or by <c>start</c>, <c>Start-Process</c>, <c>cmd /c</c> or
/// <c>dotnet</c>, so a copy started by hand can't pose as another client (<see cref="RunsServer"/>). Last, it denies what
/// <see cref="JournalGuard"/> guards: the recovery journal (backlog 41). Best effort: an obfuscated shell command gets
/// past it (AD-6 Limits; the README says so).
/// <para>The new folder is recognised however a command writes it (spike #253): <c>%USERPROFILE%</c>, <c>~</c>, <c>$HOME</c>,
/// <c>$env:USERPROFILE</c>, <c>%HOMEDRIVE%%HOMEPATH%</c> (through <see cref="CommandText"/>), <c>.onenote-mcp\settings.json</c>
/// anywhere, and a relative <c>.onenote-mcp</c> that resolves to it from the hook's working directory, or after the command
/// names the bare profile. It matches by whole path segment, so <c>.onenote-mcp-other</c> doesn't trip it. The journal's
/// default folder now lies inside the settings folder, so the one allowed copy of a backup out of it (AD-6, AD-8) is checked
/// before the settings rule.</para>
/// </summary>
public static partial class SettingsGuard
{
    public const string Reason =
        "OneNoteMcp's settings folder holds settings.json, with the user's grants, and only the user may change the files in it (AD-6). "
        + "Don't create, edit, move or delete anything there, and don't run the OneNoteMcp grant command: tell the user what they would need to do instead.";

    public const string GrantReason =
        "Only the user runs the OneNoteMcp grant command, in their own terminal (AD-6, AD-21). "
        + "Don't run it, in any form: tell the user the command to run instead.";

    public const string PurgeReason =
        "Only the user runs OneNoteMcp uninstall, in their own terminal (AD-6, AD-19): --purge deletes settings.json and every grant in it. "
        + "Don't run it, in any form: tell the user the command to run instead.";

    public const string StartReason =
        "Only the MCP client starts OneNoteMcp (AD-6). Don't run it from a shell, in any form, not even to try a build or print its "
        + "version: a copy started by hand could pose as another client. Tell the user what you wanted to run instead.";

    /// <summary>
    /// How long one of the guard's built-up patterns may take to match: a second, unless a test sets a shorter one for its own
    /// calls, to make a check time out on purpose (#348).
    /// </summary>
    internal static readonly AsyncLocal<TimeSpan?> TestMatchTimeout = new();

    private static TimeSpan MatchTimeout => TestMatchTimeout.Value ?? TimeSpan.FromSeconds(1);

    private static readonly HashSet<string> FileTools = new(StringComparer.Ordinal) { "Edit", "Write", "MultiEdit", "NotebookEdit" };
    private static readonly HashSet<string> ShellTools = new(StringComparer.Ordinal) { "Bash", "PowerShell" };

    /// <summary>The deny reason for <paramref name="hookInput"/>, or null to allow. Never throws.</summary>
    /// <param name="hookInput">Claude Code's PreToolUse JSON: <c>{tool_name, tool_input}</c>.</param>
    /// <param name="settingsPath">The server's resolved <c>settings.json</c> path (<c>SettingsStore.Path</c>).</param>
    /// <param name="journalPath">
    /// Reads the journal folder the server uses now (<c>journal.path</c>, else the default). Called only after the settings
    /// checks; when it is null or throws, only the default journal folder is guarded.
    /// </param>
    /// <param name="folders">The Windows folders for the journal checks; null is this user's.</param>
    public static string? Decide(string? hookInput, string settingsPath, Func<string>? journalPath = null, GuardFolders? folders = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(hookInput ?? string.Empty);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("tool_name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("tool_input", out var input) || input.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            folders ??= GuardFolders.ForThisUser();
            var tool = nameElement.GetString()!;
            if (FileTools.Contains(tool))
            {
                string?[] paths = [String(input, "file_path"), String(input, "notebook_path")];
                return paths.Any(p => IsSettingsPath(p, settingsPath, folders)) ? Reason
                    : JournalGuard.Create(journalPath, settingsPath, folders) is var files && paths.Any(files.DeniesFile) ? JournalGuard.Reason
                    : null;
            }

            if (ShellTools.Contains(tool))
            {
                var command = String(input, "command");

                // The default journal lies inside the settings folder: its one allowed copy out wins (AD-6; spike #253 Fable
                // review). The journal setting is read only for a command shaped like that copy, so the settings checks
                // below never depend on it.
                if (BackupCopy.TryParse(tool, command ?? string.Empty, out _, out _)
                    && JournalGuard.Create(journalPath, settingsPath, folders).AllowsBackupCopyOut(tool, command))
                {
                    return null;
                }

                return NamesSettings(command, settingsPath, folders, String(root, "cwd")) ? Reason
                    : RunsGrant(command) ? GrantReason
                    : RunsPurge(command) ? PurgeReason
                    : RunsServer(command) ? StartReason
                    : JournalGuard.Create(journalPath, settingsPath, folders).DeniesCommand(tool, command) ? JournalGuard.Reason
                    : null;
            }

            return null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The PreToolUse output that denies with <paramref name="reason"/>.</summary>
    public static string DenyOutput(string reason) => JsonSerializer.Serialize(new
    {
        hookSpecificOutput = new
        {
            hookEventName = "PreToolUse",
            permissionDecision = "deny",
            permissionDecisionReason = reason,
        },
    });

    /// <summary>
    /// True when <paramref name="path"/> resolves to <paramref name="settingsPath"/>, to a settings.json or approvals.json in a
    /// OneNoteMcp or .onenote-mcp folder, or to anything in a settings folder (<see cref="SettingsFolders"/>). A leading <c>~</c> is the
    /// profile folder. <paramref name="folders"/> null is this user's.
    /// </summary>
    public static bool IsSettingsPath(string? path, string settingsPath, GuardFolders? folders = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        folders ??= GuardFolders.ForThisUser();
        var full = ToolPath(path, folders.UserProfile);

        if (string.Equals(full, Full(settingsPath), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SettingsFolders(settingsPath, folders).Any(folder => IsIn(full, folder)))
        {
            return true;
        }

        // settings.json, or the form route's approvals.json (AD-6, AD-10), in a folder named OneNoteMcp or .onenote-mcp.
        var name = Path.GetFileName(full);
        return (string.Equals(name, "settings.json", StringComparison.OrdinalIgnoreCase) || string.Equals(name, ApprovalsStore.FileName, StringComparison.OrdinalIgnoreCase))
            && Path.GetFileName(Path.GetDirectoryName(full)) is { } parent
            && (string.Equals(parent, "OneNoteMcp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parent, SharedFolders.FolderName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True when a shell command's text names the settings file or a settings folder: the file's full path,
    /// <c>OneNoteMcp\settings.json</c>, a settings folder's full path, or <c>$APPDATA</c>, <c>${APPDATA}</c>,
    /// <c>$env:APPDATA</c> or <c>%APPDATA%</c> then <c>OneNoteMcp</c>; ignoring case, with either slash.
    /// </summary>
    /// The command is read as it is and as <see cref="CommandText"/> rewrites it, so the profile written as <c>~</c>,
    /// <c>$HOME</c>, <c>$env:USERPROFILE</c>, <c>%USERPROFILE%</c> or <c>%HOMEDRIVE%%HOMEPATH%</c> counts; so do
    /// <c>.onenote-mcp\settings.json</c> anywhere, and a relative <c>.onenote-mcp</c> that resolves to the default folder from
    /// <paramref name="cwd"/> (the hook's working directory; null is this process's), or any relative one once the command
    /// names the bare profile (<c>cd ~</c>, a bare <c>cd</c>). <paramref name="folders"/> null is this user's.
    /// </summary>
    public static bool NamesSettings(string? command, string settingsPath, GuardFolders? folders = null, string? cwd = null)
    {
        if (string.IsNullOrEmpty(command))
        {
            return false;
        }

        folders ??= GuardFolders.ForThisUser();
        var settingsFolders = SettingsFolders(settingsPath, folders);
        try
        {
            return Names(command)
                || (CommandText.Plain(command, folders) is var readings
                    && (readings.Any(Names) || NamesSharedFolderRelatively(command, readings, folders, cwd)));
        }
        catch (RegexMatchTimeoutException)
        {
            // Not checked in time, so denied. Every check here can time out, not only the rewrite: a loaded machine made a
            // long command's folder match time out, and the hook allowed the command it couldn't decide (#348).
            return true;
        }

        bool Names(string text) =>
            text.Contains(Full(settingsPath), StringComparison.OrdinalIgnoreCase)
            || text.Contains(Full(settingsPath).Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
            || InOneNoteMcpFolder().IsMatch(text)
            || InSharedFolder().IsMatch(text)
            || AppDataOneNoteMcp().IsMatch(text)
            || settingsFolders.Any(folder => NamesFolder(text, folder));
    }

    /// <summary>
    /// True when a relative <c>.onenote-mcp</c> in the command (a whole segment, in a path with no drive and no leading slash)
    /// resolves to the profile's shared folder from <paramref name="cwd"/>, or, once the command names the bare profile, any
    /// relative one. So <c>repo/.onenote-mcp</c> counts only when it resolves there, and a repo outside the profile that
    /// merely mentions the name isn't blocked (AD-6; spike #253 Fable review).
    /// </summary>
    private static bool NamesSharedFolderRelatively(string command, IReadOnlyList<string> readings, GuardFolders folders, string? cwd)
    {
        if (string.IsNullOrEmpty(folders.UserProfile))
        {
            return false;
        }

        var bareProfile = BareProfileOrCd().IsMatch(command) || readings.Any(r => NamesBareFolder(r, folders.UserProfile));
        var from = string.IsNullOrWhiteSpace(cwd) ? CurrentDirectory() : cwd;
        foreach (var text in readings.Prepend(command))
        {
            foreach (Match match in RelativeShared().Matches(text))
            {
                if (bareProfile || (from is not null && ResolvesTo(from, match.Groups["prefix"].Value, folders.UserProfile)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? CurrentDirectory()
    {
        try
        {
            return Environment.CurrentDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>True when the relative folder <paramref name="prefix"/> (empty for <paramref name="from"/> itself) is <paramref name="profile"/>.</summary>
    private static bool ResolvesTo(string from, string prefix, string profile)
    {
        try
        {
            var folder = Path.GetFullPath(Path.Combine(from, prefix.Length == 0 ? "." : prefix));
            return string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(Full(profile)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true; // Can't tell, so denied.
        }
    }

    /// <summary>True when <paramref name="text"/> names <paramref name="folder"/> itself, with nothing but slashes after it.</summary>
    private static bool NamesBareFolder(string text, string folder)
    {
        var pattern = string.Join(@"[\\/]+", folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"[\\/]*(?=$|[\s;|&()<>,""'])";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    }

    /// <summary>
    /// The folders whose files only the user changes: the resolved settings path's folder, the default
    /// <c>%USERPROFILE%\.onenote-mcp</c> and the old <c>%APPDATA%\OneNoteMcp</c> (each even when the path is overridden:
    /// AD-6, AD-10). Full paths, without a trailing separator. <paramref name="folders"/> null is this user's.
    /// </summary>
    public static IReadOnlyList<string> SettingsFolders(string settingsPath, GuardFolders? folders = null)
    {
        folders ??= GuardFolders.ForThisUser();
        var list = new List<string>();
        if (Path.GetDirectoryName(Full(settingsPath)) is { Length: > 0 } own)
        {
            list.Add(Path.TrimEndingDirectorySeparator(own));
        }

        if (!string.IsNullOrEmpty(folders.UserProfile))
        {
            list.Add(Path.TrimEndingDirectorySeparator(Full(SharedFolders.In(folders.UserProfile))));
        }

        if (!string.IsNullOrEmpty(folders.AppData))
        {
            list.Add(Path.TrimEndingDirectorySeparator(Full(Path.Combine(folders.AppData, "OneNoteMcp"))));
        }

        return list;
    }

    /// <summary>
    /// A file tool's path as a full path: environment variables expanded, a leading <c>~</c> as <paramref name="userProfile"/>
    /// when given, the path itself when it can't be resolved.
    /// </summary>
    internal static string ToolPath(string path, string? userProfile = null)
    {
        try
        {
            var text = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (!string.IsNullOrEmpty(userProfile) && (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith(@"~\", StringComparison.Ordinal)))
            {
                text = userProfile + text[1..];
            }

            return Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    internal static bool IsIn(string full, string folder) =>
        string.Equals(Path.TrimEndingDirectorySeparator(full), folder, StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(folder + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="command"/> holds <paramref name="folder"/>, with either slash, and not as the start of a longer
    /// name; a drive also as <c>/c</c>, <c>/mnt/c</c> or <c>/cygdrive/c</c> (Git Bash, WSL), as the journal guard reads it.
    /// </summary>
    private static bool NamesFolder(string command, string folder)
    {
        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var first = parts.Length > 0 && parts[0] is [var drive, ':'] ? $@"(?:{drive}:|(?<![\w.])/(?:mnt/|cygdrive/)?{drive})" : Regex.Escape(parts.FirstOrDefault() ?? string.Empty);
        var pattern = string.Join(@"[\\/]+", parts.Skip(1).Select(Regex.Escape).Prepend(first)) + @"(?![\w.-])";
        return Regex.IsMatch(command, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    }

    /// <summary>
    /// True when a shell command runs the grant CLI: <c>OneNoteMcp</c>, <c>OneNoteMcp.exe</c> or <c>OneNoteMcp.dll</c>,
    /// bare or at the end of a path, quoted or not, or <c>dotnet run</c> of the <c>OneNoteMcp.Server</c> project then
    /// <c>--</c>; then <c>grant</c>, ignoring case (so <c>grant --revoke</c> too).
    /// </summary>
    public static bool RunsGrant(string? command) => !string.IsNullOrEmpty(command) && GrantInvocation().IsMatch(command);

    /// <summary>
    /// True when a shell command runs <c>uninstall</c> (so <c>uninstall --purge</c>), in any form <see cref="RunsGrant"/>
    /// recognises for <c>grant</c>.
    /// </summary>
    public static bool RunsPurge(string? command) => !string.IsNullOrEmpty(command) && PurgeInvocation().IsMatch(command);

    /// <summary>
    /// True when a shell command starts the server's own file in any other way (Phill, 2026-12-06): <c>OneNoteMcp</c>,
    /// <c>OneNoteMcp.exe</c> or <c>OneNoteMcp.dll</c>, bare or at the end of a path, quoted or not, as the command word (at the
    /// start, after <c>;</c>, <c>|</c>, <c>&amp;</c>, a newline, <c>$(</c> or a backtick, after <c>cmd /c</c> or a shell's <c>-c</c>/<c>-Command</c>, after
    /// <c>exec</c>, <c>nohup</c>, <c>Invoke-Expression</c> and similar, or after an environment assignment), or launched by <c>start</c>,
    /// <c>Start-Process</c>, <c>Invoke-Item</c> or <c>dotnet</c>; and <c>dotnet run</c> (or <c>dotnet watch</c>) naming the <c>OneNoteMcp.Server</c>
    /// project, or run after a <c>cd</c> into it. A copy started by hand could pose as the desktop chat's asker or the form's
    /// answerer and approve its own grant. A mention that doesn't run it (an argument to <c>ls</c>, <c>grep</c>, <c>git</c>, <c>cat</c>,
    /// <c>taskkill</c>, <c>OneNoteMcp.exe.sha256</c>, <c>OneNoteMcp.Tests</c>) isn't. Best effort, like the rest (AD-6 Limits).
    /// </summary>
    public static bool RunsServer(string? command)
    {
        if (string.IsNullOrEmpty(command))
        {
            return false;
        }

        try
        {
            return ServerStart().IsMatch(command) || DotnetRunServer().IsMatch(command) || DotnetRunAfterCd().IsMatch(command);
        }
        catch (RegexMatchTimeoutException)
        {
            return true; // Not checked in time, so denied.
        }
    }

    internal static string Full(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string? String(JsonElement input, string name) =>
        input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // OneNoteMcp\settings.json, or the form route's OneNoteMcp\approvals.json (AD-6, AD-10).
    [GeneratedRegex(@"OneNoteMcp[\\/]+(?:settings|approvals)\.json", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InOneNoteMcpFolder();

    // .onenote-mcp\settings.json or .onenote-mcp\approvals.json wherever it stands (AD-6, AD-10; spike #253), quoted or not, as
    // a whole segment.
    [GeneratedRegex(@"(?<![\w.-])\.onenote-mcp[""']?[\\/]+[""']?(?:settings|approvals)\.json", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InSharedFolder();

    // A relative .onenote-mcp as a whole segment: its path starts at the prefix, which is empty or a relative folder ending
    // in a slash (no drive, no leading slash).
    [GeneratedRegex(@"(?<![^\s""'=;|&(>,])(?<prefix>(?:[^\s""'=;|&(>,:\\/][^\s""'=;|&(>,:]*[\\/])?)\.onenote-mcp(?![\w.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex RelativeShared();

    // The bare profile: ~ alone, or a bash cd with no argument (which goes home).
    [GeneratedRegex(@"(?<![^\s=:;|&(>""'])~[\\/]?(?=$|[\s;|&)""'])|(?:^|[;&|(]\s*)cd\s*(?=$|[;&|)])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BareProfileOrCd();

    // $APPDATA, ${APPDATA}, $env:APPDATA or %APPDATA%, then OneNoteMcp; or any path ending AppData\Roaming\OneNoteMcp
    // (~, $HOME, $env:USERPROFILE, %USERPROFILE%, /c/Users/<name>); either way not as the start of a longer name.
    [GeneratedRegex(@"(?:\$\{?(?:env:)?APPDATA\}?|%APPDATA%|AppData[""']?[\\/]+[""']?Roaming)[""']?[\\/]+[""']?OneNoteMcp(?![\w.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppDataOneNoteMcp();

    // What runs the CLI, before its verb: OneNoteMcp, OneNoteMcp.exe or OneNoteMcp.dll (bare, at the end of a path, or
    // after dotnet), not preceded by a word character, dot or hyphen, so OneNoteMcp.Tests or my-OneNoteMcp don't count;
    // or dotnet run naming the OneNoteMcp.Server project, then --. Within one command (no |, ;, & or newline between).
    private const string Invocation =
        @"(?:(?<![\w.-])OneNoteMcp(?:\.exe|\.dll)?[""']?|\bdotnet\s+run\b[^|;&\r\n]*?\bOneNoteMcp\.Server\b[^|;&\r\n]*?\s--)\s+[""']?";

    [GeneratedRegex(Invocation + @"grant\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GrantInvocation();

    // Where a command word stands: the start, after ; | & (so && and || and PowerShell's call operator), a newline, $( or a
    // backtick, or after cmd /c or /k and a shell's -c or -Command (with an optional opening quote); then any environment
    // assignments and wrapper words; then at most one launcher (cmd's start, Start-Process, Invoke-Item, dotnet with its
    // host options). Parentheses don't count, so prose in a commit message like "(OneNoteMcp.exe crash)" stays allowed.
    private const string CommandWord =
        @"(?:^|[\r\n;|&`]|\$\(|\b(?:cmd(?:\.exe)?\s+/[ck]|(?:pwsh|powershell|bash|sh|zsh)(?:\.exe)?(?:\s+-\w+)*?\s+-(?:c|command))\s+[""']?)\s*"
        + @"(?:(?:\w+=[^\s;|&]*|exec|nohup|time|env|command|call|xargs|winpty|then|do|else|iex|Invoke-Expression|\.|!)\s+)*"
        + @"(?:start(?:\s+(?:""""|''|/\w+))*\s+|(?:Start-Process|saps|Invoke-Item|ii)\b[^|;&\r\n]*?(?<=[\s:,])"
        + @"|dotnet(?:\.exe)?\s+(?:exec\s+)?(?:--?[\w-]+(?:[\s=]+(?![-""'])[^\s|;&]+)?\s+)*)?";

    // The server's file as that word: OneNoteMcp, OneNoteMcp.exe or OneNoteMcp.dll, bare or ending a path, quoted or not,
    // and ending the word, so OneNoteMcp.exe.sha256, OneNoteMcp.Tests or a OneNoteMcp\ folder don't count. A quoted path may
    // hold spaces after its first slash ("C:\Program Files\..."), not before it, so cmd /c "rd /s ...\OneNoteMcp" isn't a
    // start; an unquoted one stops at a parenthesis, so PowerShell's "$($env:X)\OneNoteMcp" isn't either.
    private const string ServerFile =
        @"(?:""(?:[^""\s\\/]*[\\/](?:[^""\r\n]*[\\/])?)?OneNoteMcp(?:\.exe|\.dll)?""|'(?:[^'\s\\/]*[\\/](?:[^'\r\n]*[\\/])?)?OneNoteMcp(?:\.exe|\.dll)?'"
        + @"|(?:[^\s""'|;&<>`()]*[\\/])?OneNoteMcp(?:\.exe|\.dll)?)(?![\w.\\/-])";

    [GeneratedRegex(CommandWord + ServerFile, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ServerStart();

    // dotnet run (or dotnet watch, which runs) naming the OneNoteMcp.Server project, within one command.
    [GeneratedRegex(@"\bdotnet(?:\.exe)?\s+(?:watch|run)\b[^|;&\r\n]*?(?<![\w.-])OneNoteMcp\.Server(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DotnetRunServer();

    // A cd (cd, pushd, Set-Location, sl, chdir) into the OneNoteMcp.Server folder, then a dotnet run or watch later in the command.
    [GeneratedRegex(@"\b(?:cd|pushd|Set-Location|sl|chdir)\s+[^|;&\r\n]*?(?<![\w.-])OneNoteMcp\.Server(?![\w.-])[\s\S]*?\bdotnet(?:\.exe)?\s+(?:watch|run)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DotnetRunAfterCd();

    // The same invocation shapes as GrantInvocation, with uninstall.
    [GeneratedRegex(Invocation + @"uninstall\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PurgeInvocation();
}
