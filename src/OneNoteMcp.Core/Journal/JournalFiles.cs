using System.Globalization;
using System.Text.RegularExpressions;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Journal;

/// <summary>
/// The journal's file names and its folder (AD-8, AD-10): the one place an entry's name is made and recognised, shared by
/// the writer, the pruner and <c>uninstall --purge</c>, and the one resolver of the default folder.
/// <para>An entry is <c>{takenAtUtc:yyyyMMddTHHmmssfff}-{pid}-{guid}.json.gz</c> (the GUID as 32 hex digits; the dashed
/// form is recognised too). It is written once, to <c>.{name}.tmp</c> in the same folder, then renamed. A
/// <c>PermanentDelete</c> section backup is <c>backups\{name without .json.gz}.one</c> (AD-8, story 5.6). A page delete's copy
/// of an attachment or recording is <c>files\{name without .json.gz}.{index}.bin</c>, written first to
/// <c>files\.{copy name}.tmp</c> (AD-8, backlog 40).</para>
/// </summary>
public static partial class JournalFiles
{
    /// <summary>Test-only override of the default journal folder (Conventions: env vars only for test overrides of paths).</summary>
    public const string DirectoryOverrideVariable = "ONENOTE_MCP_JOURNAL_DIR";

    /// <summary>The entry file's extension.</summary>
    public const string Extension = ".json.gz";

    private const string TimestampFormat = "yyyyMMdd'T'HHmmssfff";

    /// <summary>
    /// The journal folder when <c>settings.json</c> sets no <c>journal.path</c> (story 2.8 decision Q1):
    /// <see cref="DirectoryOverrideVariable"/> when set; else a <c>journal</c> folder beside the file
    /// <see cref="SettingsStore.PathOverrideVariable"/> names, when that is set; else
    /// <c>%USERPROFILE%\.onenote-mcp\journal</c> (AD-10 Where the files live; it was <c>%LOCALAPPDATA%\OneNoteMcp\journal</c>,
    /// now read as a second, read-only source). The server's settings, the pruner and <c>uninstall --purge</c> all use it,
    /// so a test that overrides the settings path never touches the real journal.
    /// </summary>
    public static string DefaultFolder(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var journal = getEnvironmentVariable(DirectoryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(journal))
        {
            return Path.GetFullPath(journal);
        }

        var settings = getEnvironmentVariable(SettingsStore.PathOverrideVariable);
        if (!string.IsNullOrWhiteSpace(settings)
            && Path.GetDirectoryName(Path.GetFullPath(settings)) is { Length: > 0 } settingsFolder)
        {
            return Path.Combine(settingsFolder, "journal");
        }

        return Path.Combine(SharedFolders.Default(), "journal");
    }

    /// <summary>The entry file's name for an entry taken at <paramref name="takenAtUtc"/> by process <paramref name="processId"/>.</summary>
    public static string EntryName(DateTime takenAtUtc, int processId, Guid entryId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{takenAtUtc.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture)}-{processId}-{entryId:N}{Extension}");

    /// <summary>The folder inside the journal folder that holds <c>PermanentDelete</c> backups (AD-8).</summary>
    public const string BackupsFolderName = "backups";

    /// <summary>A backup file's extension: OneNote's section format.</summary>
    public const string BackupExtension = ".one";

    /// <summary>
    /// The backup file's name for the entry named <paramref name="entryName"/>: the same name with <c>.one</c> in place of
    /// <c>.json.gz</c> (AD-8). The backup and its entry share the name, so the pruner removes them together.
    /// </summary>
    public static string BackupName(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        if (!entryName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Not a journal entry's name.", nameof(entryName));
        }

        return entryName[..^Extension.Length] + BackupExtension;
    }

    /// <summary>The name of the entry a backup belongs to (<c>.one</c> back to <c>.json.gz</c>); null when <paramref name="backupName"/> isn't a backup's.</summary>
    public static string? EntryNameOfBackup(string backupName) =>
        IsBackup(backupName) ? backupName[..^BackupExtension.Length] + Extension : null;

    /// <summary>True when <paramref name="fileName"/> (a name, not a path) is a backup's: an entry's name ending <c>.one</c>.</summary>
    public static bool IsBackup(string fileName) => BackupPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>The folder inside the journal folder that holds the copies of attachments and recordings (AD-8, backlog 40).</summary>
    public const string FilesFolderName = "files";

    /// <summary>A copy's extension.</summary>
    public const string CopyExtension = ".bin";

    /// <summary>
    /// The name of copy <paramref name="index"/> of the entry named <paramref name="entryName"/>: the entry's name without
    /// <c>.json.gz</c>, a dot, the index (the element's place among the page's <c>one:InsertedFile</c> and
    /// <c>one:MediaFile</c> elements, from 0), and <c>.bin</c>. A copy shares its entry's name, so the pruner removes them together.
    /// </summary>
    public static string CopyName(string entryName, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (!entryName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Not a journal entry's name.", nameof(entryName));
        }

        return string.Create(CultureInfo.InvariantCulture, $"{entryName[..^Extension.Length]}.{index}{CopyExtension}");
    }

    /// <summary>The name of the entry a copy belongs to; null when <paramref name="copyName"/> isn't a copy's.</summary>
    public static string? EntryNameOfCopy(string copyName) =>
        CopyPattern().Match(copyName ?? string.Empty) is { Success: true } match ? match.Groups["entry"].Value + Extension : null;

    /// <summary>True when <paramref name="fileName"/> (a name, not a path) is a copy's.</summary>
    public static bool IsCopy(string fileName) => CopyPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>The temporary name a copy is written to before the rename: <c>.{copy name}.tmp</c>.</summary>
    public static string CopyTempName(string copyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(copyName);
        return "." + copyName + ".tmp";
    }

    /// <summary>True when <paramref name="fileName"/> is a copy's temporary name, left by a copy that didn't finish.</summary>
    public static bool IsCopyTemp(string fileName) => CopyTempPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>The temporary name an entry is written to before the rename: <c>.{name}.tmp</c>.</summary>
    public static string TempName(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        return "." + entryName + ".tmp";
    }

    /// <summary>
    /// The full path of entry <paramref name="entryId"/>'s file in <paramref name="folder"/>, found by its name
    /// (<c>*-{entryId}.json.gz</c>, 32 hex digits or dashed) with no scan of the entries' contents; null when there is
    /// none, or the folder doesn't exist (story 2.11). Temporary files never match. When more than one file matches (only
    /// a copied file could do that), the first by ordinal name is taken. I/O failures propagate.
    /// </summary>
    public static string? Find(string folder, Guid entryId)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!Directory.Exists(folder))
        {
            return null;
        }

        string[] suffixes =
        [
            "-" + entryId.ToString("N", CultureInfo.InvariantCulture) + Extension,
            "-" + entryId.ToString("D", CultureInfo.InvariantCulture) + Extension,
        ];
        return suffixes
            .SelectMany(suffix => Directory.EnumerateFiles(folder, "*" + suffix, SearchOption.TopDirectoryOnly)
                .Where(path => Path.GetFileName(path) is var name && IsEntry(name) && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>True when <paramref name="fileName"/> (a name, not a path) is a journal entry's.</summary>
    public static bool IsEntry(string fileName) => EntryPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>True when <paramref name="fileName"/> is an entry's temporary name, left by a write that didn't finish.</summary>
    public static bool IsTemp(string fileName) => TempPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>The entry ID in an entry's name (32 hex digits or dashed); false for any other name.</summary>
    public static bool TryParseEntryId(string fileName, out Guid entryId)
    {
        entryId = Guid.Empty;
        return EntryPattern().Match(fileName ?? string.Empty) is { Success: true } match
            && Guid.TryParse(match.Groups["id"].Value, out entryId);
    }

    /// <summary>
    /// The UTC time in an entry's name, its temporary name, its backup's name, or a copy's name or temporary name; false
    /// for any other name, or one whose timestamp isn't a real date.
    /// </summary>
    public static bool TryParseTimestamp(string fileName, out DateTime takenAtUtc)
    {
        var match = EntryPattern().Match(fileName ?? string.Empty);
        if (!match.Success)
        {
            match = TempPattern().Match(fileName ?? string.Empty);
        }

        if (!match.Success)
        {
            match = BackupPattern().Match(fileName ?? string.Empty);
        }

        if (!match.Success)
        {
            match = CopyPattern().Match(fileName ?? string.Empty);
        }

        if (!match.Success)
        {
            match = CopyTempPattern().Match(fileName ?? string.Empty);
        }

        if (match.Success
            && DateTime.TryParseExact(
                match.Groups["ts"].Value,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out takenAtUtc))
        {
            return true;
        }

        takenAtUtc = default;
        return false;
    }

    /// <summary>An entry's name: a timestamp, a process ID and a GUID (32 hex digits, or dashed).</summary>
    [GeneratedRegex(
        @"^(?<ts>\d{8}T\d{9})-\d+-(?<id>[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.json\.gz$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex EntryPattern();

    /// <summary>A backup's name (AD-8): an entry's name with <c>.one</c> in place of <c>.json.gz</c>.</summary>
    [GeneratedRegex(
        @"^(?<ts>\d{8}T\d{9})-\d+-(?:[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.one$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex BackupPattern();

    /// <summary>A copy's name (AD-8, backlog 40): an entry's name without <c>.json.gz</c>, a dot, the index, <c>.bin</c>.</summary>
    [GeneratedRegex(
        @"^(?<entry>(?<ts>\d{8}T\d{9})-\d+-(?:[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}))\.(?:0|[1-9]\d{0,8})\.bin$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex CopyPattern();

    /// <summary>A copy's temporary name: <c>.</c>, a copy's name, <c>.tmp</c>.</summary>
    [GeneratedRegex(
        @"^\.(?<ts>\d{8}T\d{9})-\d+-(?:[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.(?:0|[1-9]\d{0,8})\.bin\.tmp$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex CopyTempPattern();

    /// <summary>An entry's temporary name: <c>.</c>, an entry's name, <c>.tmp</c>.</summary>
    [GeneratedRegex(
        @"^\.(?<ts>\d{8}T\d{9})-\d+-(?:[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.json\.gz\.tmp$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex TempPattern();
}
