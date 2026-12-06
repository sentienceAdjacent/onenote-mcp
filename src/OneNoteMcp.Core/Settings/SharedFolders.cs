namespace OneNoteMcp.Core.Settings;

/// <summary>
/// Where OneNoteMcp keeps its shared files (AD-10 Where the files live; spike #253): one folder,
/// <c>%USERPROFILE%\.onenote-mcp</c>, which the Claude desktop app's MSIX virtualisation leaves shared with every other
/// client. Every default folder (settings, journal, opened copies, pending-write records, the page-background marker and the
/// logs) is resolved from <see cref="Default"/>; the tests' override variables stay as they were. <see cref="Legacy"/> names
/// the folders used before the move, which stay in place: the first-start copy reads the old <c>settings.json</c>
/// (<see cref="SettingsMove"/>), the old default journal is read as a second, read-only source, and the old opened-copies
/// folder stays a protected root and is still swept.
/// </summary>
public static class SharedFolders
{
    /// <summary>The shared folder's name, directly in the user profile.</summary>
    public const string FolderName = ".onenote-mcp";

    /// <summary>The old folders' name, in <c>%APPDATA%</c> and in <c>%LOCALAPPDATA%</c>.</summary>
    public const string OldFolderName = "OneNoteMcp";

    /// <summary><c>%USERPROFILE%\.onenote-mcp</c>.</summary>
    public static string Default() => In(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>The shared folder in the profile folder <paramref name="userProfile"/>.</summary>
    public static string In(string userProfile)
    {
        ArgumentException.ThrowIfNullOrEmpty(userProfile);
        return Path.Combine(userProfile, FolderName);
    }

    /// <summary>
    /// The locations used before the move, from this machine's real <c>%APPDATA%</c> and <c>%LOCALAPPDATA%</c>; null whenever
    /// <see cref="SettingsStore.PathOverrideVariable"/> is set, so a test never reaches the real folders. The old journal is
    /// left out (null) when <see cref="Journal.JournalFiles.DirectoryOverrideVariable"/> is set, too.
    /// </summary>
    public static LegacyLocations? Legacy(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(getEnvironmentVariable(SettingsStore.PathOverrideVariable)))
        {
            return null;
        }

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(roaming) || string.IsNullOrEmpty(local))
        {
            return null;
        }

        var legacy = LegacyLocations.Under(roaming, local);
        return string.IsNullOrWhiteSpace(getEnvironmentVariable(Journal.JournalFiles.DirectoryOverrideVariable))
            ? legacy
            : legacy with { JournalFolder = null };
    }

    /// <summary>True when the two paths name the same folder, ignoring case, separators and a trailing separator; false for a path that doesn't resolve.</summary>
    public static bool SamePath(string? a, string? b) =>
        Normal(a) is { } x && Normal(b) is { } y && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies under it, compared by whole path segment, ignoring case.</summary>
    public static bool IsAtOrUnder(string? path, string? folder) =>
        Normal(path) is { } p && Normal(folder) is { } f
        && (string.Equals(p, f, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(f.EndsWith('\\') ? f : f + "\\", StringComparison.OrdinalIgnoreCase));

    private static string? Normal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(path.Replace('/', '\\'));
            var trimmed = Path.TrimEndingDirectorySeparator(full);
            return trimmed.Length == 0 ? full : trimmed;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}

/// <summary>
/// The folders OneNoteMcp used before the move to <c>%USERPROFILE%\.onenote-mcp</c> (AD-10): <c>%APPDATA%\OneNoteMcp</c>
/// (<paramref name="RoamingFolder"/>, holding <paramref name="SettingsPath"/>) and <c>%LOCALAPPDATA%\OneNoteMcp</c>
/// (<paramref name="LocalFolder"/>, holding the old default journal and opened-copies folders). Nothing in them is ever
/// written, except the one in-place raise of the old <c>settings.json</c>'s <c>schemaVersion</c> after its copy, and
/// <c>uninstall --purge</c>.
/// </summary>
/// <param name="JournalFolder">The old default journal, read as a second source; null when the journal folder is overridden.</param>
public sealed record LegacyLocations(string SettingsPath, string? JournalFolder, string OpenedFolder, string LocalFolder, string RoamingFolder)
{
    /// <summary>The old locations under the AppData roots <paramref name="roaming"/> and <paramref name="local"/>.</summary>
    public static LegacyLocations Under(string roaming, string local)
    {
        ArgumentException.ThrowIfNullOrEmpty(roaming);
        ArgumentException.ThrowIfNullOrEmpty(local);
        var roamingFolder = Path.Combine(roaming, SharedFolders.OldFolderName);
        var localFolder = Path.Combine(local, SharedFolders.OldFolderName);
        return new LegacyLocations(
            Path.Combine(roamingFolder, "settings.json"),
            Path.Combine(localFolder, "journal"),
            Path.Combine(localFolder, Writes.OpenedCopies.FolderName),
            localFolder,
            roamingFolder);
    }

    /// <summary>The AppData roots, <c>%APPDATA%</c> and <c>%LOCALAPPDATA%</c>, that hold the old folders.</summary>
    public IReadOnlyList<string> AppDataRoots =>
        [.. new[] { Path.GetDirectoryName(RoamingFolder), Path.GetDirectoryName(LocalFolder) }.OfType<string>().Where(r => r.Length > 0)];
}
