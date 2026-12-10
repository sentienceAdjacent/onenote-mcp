using System.Globalization;
using System.Text.Json;

namespace OneNoteMcp.Core.Settings;

/// <summary>
/// The one Core type that owns <c>%USERPROFILE%\.onenote-mcp\settings.json</c> (AD-10 Where the files live). This is the read side only:
/// every <see cref="Read"/> reads the file again and returns a new snapshot, nothing is cached, and the store
/// never writes the file (<see cref="SettingsWriter"/> does). <c>notebooks{}</c> (write grants, AD-6) and
/// <c>protectedSections{}</c> (read grants, AD-21) are read here. Unknown keys are ignored.
/// </summary>
public sealed class SettingsStore
{
    /// <summary>Test-only override of the settings file path (Conventions: env vars only for test overrides of paths; <see cref="KeepColoursVariable"/> and <see cref="UpdateCheckVariable"/> are the two exceptions, AD-10).</summary>
    public const string PathOverrideVariable = "ONENOTE_MCP_SETTINGS_PATH";

    /// <summary>
    /// The Claude Code plugin's option for <c>keepColoursInDarkMode</c> (AD-10; backlog 63): <c>true</c> or <c>false</c>,
    /// ignoring case and surrounding spaces, wins over the file. Unset or empty leaves the file in charge; any other value
    /// is ignored and reported in <see cref="SettingsSnapshot.EnvironmentWarning"/>. Read at every <see cref="Read"/>.
    /// </summary>
    public const string KeepColoursVariable = "ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE";

    /// <summary>
    /// The plugin's and the desktop extension's option for `updateCheck` (AD-10, AD-22; #279), read as
    /// <see cref="KeepColoursVariable"/> is: `true` or `false` wins over the file, unset or empty leaves the file in charge,
    /// anything else is ignored and reported in <see cref="SettingsSnapshot.EnvironmentWarning"/>.
    /// </summary>
    public const string UpdateCheckVariable = "ONENOTE_MCP_UPDATE_CHECK";

    private readonly Func<string, string?> getEnvironmentVariable;

    /// <summary>The store for this process: the settings path and the default journal folder from its environment.</summary>
    public SettingsStore()
        : this(ResolvePath(Environment.GetEnvironmentVariable), Journal.JournalFiles.DefaultFolder(Environment.GetEnvironmentVariable), Writes.OpenedCopies.DefaultFolder(Environment.GetEnvironmentVariable), legacy: SharedFolders.Legacy(Environment.GetEnvironmentVariable))
    {
    }

    /// <param name="path">The settings file.</param>
    /// <param name="defaultJournalPath">
    /// The journal folder when the file sets no <c>journal.path</c> (story 2.8 decision Q1); null resolves it from this
    /// process's environment (<see cref="Journal.JournalFiles.DefaultFolder"/>).
    /// </param>
    /// <param name="openedCopiesPath">
    /// Where <c>open_package</c> unpacks copies (story 3.8 Q3); null resolves it from this process's environment
    /// (<see cref="Writes.OpenedCopies.DefaultFolder"/>). Not a <c>settings.json</c> setting.
    /// </param>
    /// <param name="getEnvironmentVariable">
    /// Where <see cref="KeepColoursVariable"/> and <see cref="UpdateCheckVariable"/> are read at every <see cref="Read"/>; null is this process's environment.
    /// </param>
    /// <param name="legacy">
    /// The folders used before the move (AD-10 Where the files live), or null for none, as when
    /// <see cref="PathOverrideVariable"/> is set: the old <c>settings.json</c> read for <c>oldSettingsNotCopied</c>, the old
    /// default journal read as a second source, the old opened-copies folder kept as a protected root, and the AppData roots
    /// <c>journalPathInAppData</c> tests against.
    /// </param>
    public SettingsStore(string path, string? defaultJournalPath = null, string? openedCopiesPath = null, Func<string, string?>? getEnvironmentVariable = null, LegacyLocations? legacy = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Path = path;
        Legacy = legacy;
        this.getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        OpenedCopiesFolder = openedCopiesPath ?? Writes.OpenedCopies.DefaultFolder(Environment.GetEnvironmentVariable);
        DefaultJournal = JournalSettings.Default(defaultJournalPath ?? Journal.JournalFiles.DefaultFolder(Environment.GetEnvironmentVariable));
    }

    /// <summary>
    /// The store a process with the environment <paramref name="getEnvironmentVariable"/> uses: what the parameterless
    /// constructor does with this process's environment, for tests of the overrides.
    /// </summary>
    public static SettingsStore FromEnvironment(Func<string, string?> getEnvironmentVariable) =>
        new(ResolvePath(getEnvironmentVariable), Journal.JournalFiles.DefaultFolder(getEnvironmentVariable), Writes.OpenedCopies.DefaultFolder(getEnvironmentVariable), getEnvironmentVariable, SharedFolders.Legacy(getEnvironmentVariable));

    public string Path { get; }

    /// <summary>The folders used before the move (AD-10), or null when there are none to look at (overridden settings path, tests).</summary>
    public LegacyLocations? Legacy { get; }

    /// <summary>The opened-copies folder every snapshot carries (story 3.8 Q3).</summary>
    public string OpenedCopiesFolder { get; }

    /// <summary><c>journal{}</c> when the file doesn't set it, or can't be read.</summary>
    public JournalSettings DefaultJournal { get; }

    /// <summary><see cref="PathOverrideVariable"/> when set, else <c>%USERPROFILE%\.onenote-mcp\settings.json</c> (AD-10).</summary>
    public static string ResolvePath(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var overridden = getEnvironmentVariable(PathOverrideVariable);
        return string.IsNullOrWhiteSpace(overridden)
            ? System.IO.Path.Combine(SharedFolders.Default(), "settings.json")
            : System.IO.Path.GetFullPath(overridden);
    }

    public SettingsSnapshot Read()
    {
        var snapshot = ReadFile(Path);
        snapshot.OpenedCopies = OpenedCopiesFolder;

        // #279 (AD-10): an unusable file may hold "updateCheck": false, so the check fails closed; the variable still wins.
        if (snapshot.Status is SettingsStatus.Invalid or SettingsStatus.NewerSchema)
        {
            snapshot.UpdateCheck = false;
        }

        ApplyEnvironment(snapshot);
        ApplyLocations(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Parses <paramref name="bytes"/> as this store reads its own file: for the first-start copy (<see cref="SettingsMove"/>),
    /// which checks the old file's bytes before copying them. No environment variable and no location is applied.
    /// </summary>
    internal SettingsSnapshot ParseAt(string path, byte[] bytes) => Parse(path, bytes, DefaultJournal);

    /// <summary>
    /// AD-10 Where the files live, per read: the old default journal as a second source when its folder exists and isn't the
    /// journal itself, and the warnings <c>oldSettingsNotCopied</c> and <c>journalPathInAppData</c>. Nothing here happens
    /// without <see cref="Legacy"/>.
    /// </summary>
    private void ApplyLocations(SettingsSnapshot snapshot)
    {
        snapshot.Legacy = Legacy;
        if (Legacy is null)
        {
            return;
        }

        if (Legacy.JournalFolder is { } oldJournal
            && !SharedFolders.SamePath(oldJournal, snapshot.Journal.Path)
            && Directory.Exists(oldJournal))
        {
            snapshot.OldJournalPath = oldJournal;
        }

        var warnings = new List<Results.ToolWarning>();
        if (snapshot.Status == SettingsStatus.Absent && OldSettingsProblem() is { } reason)
        {
            warnings.Add(new Results.ToolWarning(
                Results.ToolWarnings.OldSettingsNotCopied,
                $"There is no settings.json in %USERPROFILE%\\.onenote-mcp, and the old %APPDATA%\\OneNoteMcp\\settings.json wasn't copied there ({reason}), so the defaults apply and none of its grants does.",
                "Tell the user. They can fix the old settings.json and restart the server, or grant access again; the warning goes once a settings.json exists in %USERPROFILE%\\.onenote-mcp."));
        }

        if (Legacy.AppDataRoots.Any(root => SharedFolders.IsAtOrUnder(snapshot.Journal.Path, root)))
        {
            warnings.Add(new Results.ToolWarning(
                Results.ToolWarnings.JournalPathInAppData,
                "journal.path in settings.json is under %APPDATA% or %LOCALAPPDATA%. The Claude desktop app would write new journal entries to its own private copy of that folder, so the journal would be split between the two apps.",
                "Tell the user. To keep one journal, they can set journal.path to a folder outside %APPDATA% and %LOCALAPPDATA%, or remove it to use %USERPROFILE%\\.onenote-mcp\\journal."));
        }

        snapshot.LocationWarnings = warnings;
    }

    /// <summary>Why the old <c>settings.json</c> wasn't copied, when it is invalid or newer; null when it is absent or valid.</summary>
    private string? OldSettingsProblem()
    {
        var old = ReadFile(Legacy!.SettingsPath);
        return old.Status switch
        {
            SettingsStatus.Invalid => old.Reason,
            SettingsStatus.NewerSchema => SettingsMove.AlreadyMoved(Legacy.SettingsPath) ? "already moved" : old.Reason,
            _ => null,
        };
    }

    /// <summary>
    /// <see cref="KeepColoursVariable"/> (Phill, 2026-12-03, backlog 63 Q1) and <see cref="UpdateCheckVariable"/> (#279) over
    /// the file: a set option wins whatever the file says or whether it could be read; unset or empty changes nothing;
    /// anything else changes nothing and adds to <see cref="SettingsSnapshot.EnvironmentWarning"/>, which names each ignored
    /// variable and never quotes its value.
    /// </summary>
    private void ApplyEnvironment(SettingsSnapshot snapshot)
    {
        var ignored = new List<string>();
        if (EnvironmentBool(KeepColoursVariable, ignored) is { } keep)
        {
            snapshot.KeepColoursInDarkMode = keep;
        }

        if (EnvironmentBool(UpdateCheckVariable, ignored) is { } check)
        {
            snapshot.UpdateCheck = check;
        }

        if (ignored.Count > 0)
        {
            snapshot.EnvironmentWarning = string.Join("; ", ignored);
        }
    }

    /// <summary>The variable as `true` or `false` (case and surrounding spaces ignored), or null when unset, empty or invalid; an invalid one is added to <paramref name="ignored"/>.</summary>
    private bool? EnvironmentBool(string variable, List<string> ignored)
    {
        var value = getEnvironmentVariable(variable)?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        ignored.Add($"{variable}: must be true or false, so it was ignored");
        return null;
    }

    private SettingsSnapshot ReadFile(string path)
    {
        byte[] bytes;
        try
        {
            // No File.Exists pre-check: it returns false on a permission error, which would read as Absent.
            // A path that is a folder throws UnauthorizedAccessException, so it reads as Invalid.
            // Share everything so a future writer's File.Replace is never blocked by a reader.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return SettingsSnapshot.Defaults(path, SettingsStatus.Absent, journal: DefaultJournal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SettingsSnapshot.Defaults(path, SettingsStatus.Invalid, $"settings.json: could not be read ({ex.GetType().Name})", DefaultJournal);
        }

        return Parse(path, bytes, DefaultJournal);
    }

    private static SettingsSnapshot Parse(string path, byte[] bytes, JournalSettings defaultJournal)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, SettingsJson.Options(allowDuplicateProperties: true));
        }
        catch (JsonException ex)
        {
            // JsonException's message can quote the offending text; report only the position.
            var line = ex.LineNumber is { } l ? (l + 1).ToString(CultureInfo.InvariantCulture) : "?";
            return SettingsSnapshot.Defaults(path, SettingsStatus.Invalid, $"settings.json: not valid JSON (line {line})", defaultJournal);
        }

        using (document)
        {
            try
            {
                return Validate(path, document.RootElement, defaultJournal);
            }
            catch (InvalidSettingException ex)
            {
                return SettingsSnapshot.Defaults(path, SettingsStatus.Invalid, ex.Message, defaultJournal);
            }
        }
    }

    /// <summary>
    /// Reads every settings area in a fixed order, so the first field that fails is the one reported. A newer
    /// <c>schemaVersion</c> stops the read. <c>notebooks</c> and then <c>protectedSections</c> are read last, so a key
    /// that differs only in case is the file's only problem when it is reported.
    /// </summary>
    private static SettingsSnapshot Validate(string path, JsonElement root, JournalSettings defaultJournal)
    {
        if (ReadSchemaVersion(root) > SettingsSnapshot.KnownSchemaVersion)
        {
            // A newer shape may differ in any field, so none of it is read (AD-10, AD-19).
            return SettingsSnapshot.Defaults(path, SettingsStatus.NewerSchema, "schemaVersion: newer than this server supports", defaultJournal);
        }

        var allowSilentActivation = ReadAllowSilentActivation(root);
        var keepColoursInDarkMode = ReadKeepColoursInDarkMode(root);
        var updateCheck = ReadUpdateCheck(root);
        var timeouts = ReadTimeouts(root);
        var journal = ReadJournal(root, defaultJournal);
        var results = ReadResults(root);
        var search = ReadSearch(root);
        var readGrants = ReadReadGrants(root);
        var exportRoots = ReadExportRoots(root);

        // Read last, so a duplicate key is the file's only problem when it is reported (AD-6: the CLI's revoke still runs).
        var notebooks = ReadNotebooks(root, out var duplicateNotebook);
        var grants = ReadProtectedSections(root, out var duplicateSection);
        if (duplicateNotebook || duplicateSection)
        {
            var where = (duplicateNotebook, duplicateSection) switch
            {
                (true, true) => "notebooks and protectedSections",
                (true, false) => "notebooks",
                _ => "protectedSections",
            };
            return new SettingsSnapshot(
                path,
                SettingsStatus.Invalid,
                $"{where}: two keys differ only in case",
                allowSilentActivation: false,
                Timeouts.Default,
                defaultJournal,
                ResultSettings.Default,
                SearchSettings.Default,
                ExportRoots.Default(),
                grants,
                duplicateGrantKeysOnly: true,
                notebookEntries: notebooks,
                duplicateSectionKeys: duplicateSection,
                duplicateNotebookKeys: duplicateNotebook);
        }

        return new SettingsSnapshot(
            path, SettingsStatus.Ok, reason: null, allowSilentActivation, timeouts, journal, results, search, exportRoots, grants, readGrants: readGrants, notebookEntries: notebooks, keepColoursInDarkMode: keepColoursInDarkMode, updateCheck: updateCheck);
    }

    /// <summary>
    /// <c>notebooks{}</c> (AD-6, AD-10): every write grant, in file order. <paramref name="duplicate"/> is true when two
    /// keys are equal ignoring case, exact duplicates included, which the parse allows (<see cref="SettingsJson.Options"/>).
    /// </summary>
    private static IReadOnlyList<NotebookGrant> ReadNotebooks(JsonElement root, out bool duplicate)
    {
        var grants = new List<NotebookGrant>();
        duplicate = false;
        if (root.TryGetProperty("notebooks", out var notebooks))
        {
            RequireObject(notebooks, "notebooks");
            var seen = new HashSet<string>(Access.GrantKeys.Comparer);
            foreach (var entry in notebooks.EnumerateObject())
            {
                grants.Add(NotebookEntry(entry));
                duplicate |= !seen.Add(entry.Name);
            }
        }

        return grants.AsReadOnly();
    }

    /// <summary>One <c>notebooks{}</c> entry. Reasons name fields and never quote the file's values.</summary>
    private static NotebookGrant NotebookEntry(JsonProperty entry)
    {
        const string Field = "notebooks";
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new InvalidSettingException($"{Field}: a key is empty");
        }

        var value = entry.Value;
        RequireObject(value, $"{Field} entry");
        var grantedVia = RequiredString(value, "grantedVia", Field);
        if (grantedVia is not (Access.GrantedVia.Elicitation or Access.GrantedVia.Cli or Access.GrantedVia.Created))
        {
            throw new InvalidSettingException($"{Field} entry grantedVia: must be elicitation, cli or created");
        }

        return new NotebookGrant(
            entry.Name,
            RequiredString(value, "name", Field),
            RequiredString(value, "idAtGrant", Field),
            RequiredBool(value, "write", Field),
            RequiredBool(value, "permanentDelete", Field),
            Date(value, "grantedAt", Field) ?? throw new InvalidSettingException($"{Field} entry grantedAt: missing"),
            grantedVia,
            Prompt(value, Field));
    }

    /// <summary>
    /// A grant's optional <c>prompt</c> member (AD-6 Form route, AD-10): absent or null is none; otherwise it must be
    /// <c>form</c>. <c>schemaVersion</c> stays 1, since released readers ignore unknown members.
    /// </summary>
    private static string? Prompt(JsonElement parent, string field)
    {
        if (!parent.TryGetProperty("prompt", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String && value.GetString() == Access.GrantedVia.FormPrompt
            ? Access.GrantedVia.FormPrompt
            : throw new InvalidSettingException($"{field} entry prompt: must be form");
    }

    /// <summary>A true-or-false member of <paramref name="parent"/>, or null when it is absent; any other value makes the file invalid.</summary>
    private static bool? OptionalBool(JsonElement parent, string name, string field)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidSettingException($"{field}: must be true or false"),
        };
    }

    private static bool RequiredBool(JsonElement parent, string name, string field) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : throw new InvalidSettingException($"{field} entry {name}: must be true or false");

    /// <summary><c>schemaVersion</c>: required, a whole number, and not older than this server's. A newer one is returned.</summary>
    private static long ReadSchemaVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidSettingException("(root): must be a JSON object");
        }

        if (!root.TryGetProperty("schemaVersion", out var version))
        {
            throw new InvalidSettingException("schemaVersion: missing");
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out var schemaVersion))
        {
            throw new InvalidSettingException("schemaVersion: must be a whole number");
        }

        if (schemaVersion < SettingsSnapshot.KnownSchemaVersion)
        {
            throw new InvalidSettingException("schemaVersion: must be 1");
        }

        return schemaVersion;
    }

    private static bool ReadAllowSilentActivation(JsonElement root)
    {
        if (!root.TryGetProperty("allowSilentActivation", out var silent))
        {
            return false;
        }

        return silent.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidSettingException("allowSilentActivation: must be true or false"),
        };
    }

    /// <summary><c>keepColoursInDarkMode</c> (AD-10; backlog 59): a boolean, true when missing; anything else makes the file invalid.</summary>
    private static bool ReadKeepColoursInDarkMode(JsonElement root)
    {
        if (!root.TryGetProperty("keepColoursInDarkMode", out var keep))
        {
            return true;
        }

        return keep.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidSettingException("keepColoursInDarkMode: must be true or false"),
        };
    }

    /// <summary>`updateCheck` (AD-10, AD-22; #279): a boolean, true when missing; anything else makes the file invalid.</summary>
    private static bool ReadUpdateCheck(JsonElement root)
    {
        if (!root.TryGetProperty("updateCheck", out var check))
        {
            return true;
        }

        return check.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidSettingException("updateCheck: must be true or false"),
        };
    }

    private static Timeouts ReadTimeouts(JsonElement root)
    {
        var timeouts = Timeouts.Default;
        if (!root.TryGetProperty("timeouts", out var t))
        {
            return timeouts;
        }

        RequireObject(t, "timeouts");
        return new Timeouts(
            Seconds(t, "callSeconds", timeouts.Call),
            Seconds(t, "publishSeconds", timeouts.Publish),
            Seconds(t, "activationSeconds", timeouts.Activation),
            Seconds(t, "idleReleaseSeconds", timeouts.IdleRelease));
    }

    private static JournalSettings ReadJournal(JsonElement root, JournalSettings defaultJournal)
    {
        var journal = defaultJournal;
        if (!root.TryGetProperty("journal", out var j))
        {
            return journal;
        }

        RequireObject(j, "journal");
        return new JournalSettings(
            AbsolutePath(j, "path", "journal.path") ?? journal.Path,
            PositiveInt(j, "retentionDays", "journal.retentionDays") ?? journal.RetentionDays,
            PositiveInt(j, "maxSizeMB", "journal.maxSizeMB") ?? journal.MaxSizeMB);
    }

    private static ResultSettings ReadResults(JsonElement root)
    {
        var results = ResultSettings.Default;
        if (!root.TryGetProperty("results", out var r))
        {
            return results;
        }

        RequireObject(r, "results");
        return new ResultSettings(
            RangedInt(r, "inlineMaxChars", "results.inlineMaxChars", ResultSettings.InlineMaxCharsMin, ResultSettings.InlineMaxCharsMax) ?? results.InlineMaxChars,
            RangedInt(r, "ttlMinutes", "results.ttlMinutes", ResultSettings.TtlMinutesMin, ResultSettings.TtlMinutesMax) ?? results.TtlMinutes,
            RangedInt(r, "maxStoreMB", "results.maxStoreMB", ResultSettings.MaxStoreMBMin, ResultSettings.MaxStoreMBMax) ?? results.MaxStoreMB);
    }

    private static SearchSettings ReadSearch(JsonElement root)
    {
        var search = SearchSettings.Default;
        if (!root.TryGetProperty("search", out var q))
        {
            return search;
        }

        RequireObject(q, "search");
        return new SearchSettings(
            RangedInt(q, "cacheMaxMB", "search.cacheMaxMB", SearchSettings.CacheMaxMBMin, SearchSettings.CacheMaxMBMax) ?? search.CacheMaxMB,
            OptionalBool(q, "fillCacheAtStart", "search.fillCacheAtStart") ?? search.FillCacheAtStart);
    }

    private static ReadGrantSettings ReadReadGrants(JsonElement root)
    {
        var readGrants = ReadGrantSettings.Default;
        if (!root.TryGetProperty("readGrants", out var rg))
        {
            return readGrants;
        }

        RequireObject(rg, "readGrants");
        return new ReadGrantSettings(
            RangedInt(rg, "onceMinutes", "readGrants.onceMinutes", ReadGrantSettings.OnceMinutesMin, ReadGrantSettings.OnceMinutesMax) ?? readGrants.OnceMinutes);
    }

    /// <summary>
    /// <c>exportRoots</c> and <c>exportRootsAdded{}</c> (AD-10, AD-11; #337). An approval counts only while its folder is in
    /// <c>exportRoots</c> and it has no <c>revokedAt</c> (Fable F8); the others are retired and keep protecting. When
    /// <c>exportRootsIncludeDefault</c> is true (written by the first approval into a file that named no roots), the computed
    /// default root comes first whatever else the file names, so it is never written into the file (Fable F10) and a root the
    /// user adds by hand later can't push it out.
    /// </summary>
    private static ExportRoots ReadExportRoots(JsonElement root)
    {
        var records = ReadExportRootsAdded(root);
        List<string>? written = null;
        if (root.TryGetProperty("exportRoots", out var roots))
        {
            if (roots.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidSettingException("exportRoots: must be an array of absolute paths");
            }

            written = [];
            var index = 0;
            foreach (var entry in roots.EnumerateArray())
            {
                written.Add(RequireAbsolutePath(entry, $"exportRoots[{index.ToString(CultureInfo.InvariantCulture)}]"));
                index++;
            }
        }

        var live = records.Where(r => r.RevokedAt is null && written is not null && written.Any(w => Access.ExportFolders.SameFolder(w, r.Folder))).ToList();
        var retired = records.Where(r => !live.Contains(r)).Select(r => r.Folder).ToList();
        List<string> paths;
        if (written is null)
        {
            paths = [ExportRoots.DefaultPath()];
        }
        else if (OptionalBool(root, SettingsJson.ExportRootsIncludeDefault, SettingsJson.ExportRootsIncludeDefault) == true)
        {
            var defaultPath = ExportRoots.DefaultPath();
            paths = [defaultPath, .. written.Where(w => !Access.ExportFolders.SameFolder(w, defaultPath))];
        }
        else
        {
            paths = written;
        }

        return new ExportRoots(paths.AsReadOnly()) { ChatFolders = live.AsReadOnly(), RetiredFolders = retired.AsReadOnly() };
    }

    /// <summary>
    /// <c>exportRootsAdded{}</c> (#337; AD-10): each key an absolute path, each entry <c>{grantedAt, grantedVia: elicitation,
    /// prompt?, revokedAt?}</c>. Two keys that are the same folder ignoring case make the file invalid.
    /// </summary>
    private static List<ExportFolderRecord> ReadExportRootsAdded(JsonElement root)
    {
        const string Field = "exportRootsAdded";
        var records = new List<ExportFolderRecord>();
        if (!root.TryGetProperty(Field, out var added))
        {
            return records;
        }

        RequireObject(added, Field);
        foreach (var entry in added.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || !System.IO.Path.IsPathFullyQualified(entry.Name))
            {
                throw new InvalidSettingException($"{Field}: each key must be an absolute path");
            }

            if (records.Any(r => Access.ExportFolders.SameFolder(r.Folder, entry.Name)))
            {
                throw new InvalidSettingException($"{Field}: two keys name the same folder");
            }

            var value = entry.Value;
            RequireObject(value, $"{Field} entry");
            if (RequiredString(value, "grantedVia", Field) != Access.GrantedVia.Elicitation)
            {
                throw new InvalidSettingException($"{Field} entry grantedVia: must be elicitation");
            }

            records.Add(new ExportFolderRecord(
                entry.Name,
                Date(value, "grantedAt", Field) ?? throw new InvalidSettingException($"{Field} entry grantedAt: missing"),
                Access.GrantedVia.Elicitation,
                Prompt(value, Field),
                Date(value, "revokedAt", Field)));
        }

        return records;
    }

    /// <summary>
    /// <c>protectedSections{}</c>: every entry, in file order. <paramref name="duplicate"/> is true when two keys differ
    /// only in case (AD-6). Two identical keys are both read too, since the parse allows them (<see cref="SettingsJson.Options"/>).
    /// </summary>
    private static IReadOnlyList<ProtectedSectionGrant> ReadProtectedSections(JsonElement root, out bool duplicate)
    {
        var grants = new List<ProtectedSectionGrant>();
        duplicate = false;
        if (root.TryGetProperty("protectedSections", out var sections))
        {
            RequireObject(sections, "protectedSections");
            var seen = new HashSet<string>(Access.GrantKeys.Comparer);
            foreach (var entry in sections.EnumerateObject())
            {
                grants.Add(Grant(entry));
                duplicate |= !seen.Add(entry.Name);
            }
        }

        return grants.AsReadOnly();
    }

    /// <summary>One <c>protectedSections{}</c> entry. Reasons name fields and never quote the file's values.</summary>
    private static ProtectedSectionGrant Grant(JsonProperty entry)
    {
        const string Field = "protectedSections";
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new InvalidSettingException($"{Field}: a key is empty");
        }

        var value = entry.Value;
        RequireObject(value, $"{Field} entry");
        var grantedVia = RequiredString(value, "grantedVia", Field);
        if (grantedVia is not (Access.GrantedVia.Elicitation or Access.GrantedVia.Cli))
        {
            throw new InvalidSettingException($"{Field} entry grantedVia: must be elicitation or cli");
        }

        return new ProtectedSectionGrant(
            entry.Name,
            RequiredString(value, "name", Field),
            RequiredString(value, "notebookKey", Field),
            RequiredString(value, "idAtGrant", Field),
            Date(value, "grantedAt", Field) ?? throw new InvalidSettingException($"{Field} entry grantedAt: missing"),
            grantedVia,
            Date(value, "expiresAt", Field),
            Prompt(value, Field));
    }

    private static string RequiredString(JsonElement parent, string name, string field)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidSettingException($"{field} entry {name}: must be a string");
        }

        return value.GetString()!;
    }

    /// <summary>An ISO-8601 date-time, read as UTC, or null when absent.</summary>
    private static DateTimeOffset? Date(JsonElement parent, string name, string field)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String
            || !SettingsJson.TryParseUtc(value.GetString(), out var date))
        {
            throw new InvalidSettingException($"{field} entry {name}: must be an ISO-8601 date-time");
        }

        return date;
    }

    private static void RequireObject(JsonElement element, string field)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidSettingException($"{field}: must be an object");
        }
    }

    /// <summary>The largest timeout whose milliseconds fit an int, the limit of CancelAfter and Task.Delay.</summary>
    private const int MaxTimeoutSeconds = int.MaxValue / 1000;

    private static TimeSpan Seconds(JsonElement parent, string name, TimeSpan fallback) =>
        PositiveInt(parent, name, $"timeouts.{name}", MaxTimeoutSeconds) is { } seconds ? TimeSpan.FromSeconds(seconds) : fallback;

    private static int? PositiveInt(JsonElement parent, string name, string field, int max = int.MaxValue)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < 1 || number > max)
        {
            throw new InvalidSettingException(max == int.MaxValue
                ? $"{field}: must be a whole number greater than 0"
                : $"{field}: must be a whole number from 1 to {max.ToString(CultureInfo.InvariantCulture)}");
        }

        return number;
    }

    /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, or null when absent (AD-10's ranged fields).</summary>
    private static int? RangedInt(JsonElement parent, string name, string field, int min, int max)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
        {
            throw new InvalidSettingException(
                $"{field}: must be a whole number from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}");
        }

        return number;
    }

    private static string? AbsolutePath(JsonElement parent, string name, string field) =>
        parent.TryGetProperty(name, out var value) ? RequireAbsolutePath(value, field) : null;

    private static string RequireAbsolutePath(JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidSettingException($"{field}: must be a string");
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text) || !System.IO.Path.IsPathFullyQualified(text))
        {
            throw new InvalidSettingException($"{field}: must be an absolute path");
        }

        return text;
    }

    /// <summary>Carries a field-naming reason out of validation. Never escapes the store.</summary>
    private sealed class InvalidSettingException(string reason) : Exception(reason);
}
