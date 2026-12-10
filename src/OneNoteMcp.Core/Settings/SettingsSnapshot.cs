namespace OneNoteMcp.Core.Settings;

/// <summary>How the last read of <c>settings.json</c> went (AD-10).</summary>
public enum SettingsStatus
{
    /// <summary>The file was read and every field it sets is valid.</summary>
    Ok,

    /// <summary>There is no file; every value is the default.</summary>
    Absent,

    /// <summary>The file is malformed or unreadable. Reads continue on the defaults; writes fail with <c>SettingsInvalid</c>.</summary>
    Invalid,

    /// <summary>The file's <c>schemaVersion</c> is newer than this server knows. The server runs read-only on the defaults.</summary>
    NewerSchema,
}

/// <summary>COM timeouts (AD-3). JSON shape: <c>"timeouts": {"callSeconds", "publishSeconds", "activationSeconds", "idleReleaseSeconds"}</c>.</summary>
/// <remarks>
/// <c>IdleRelease</c> defaults to 5 s (backlog 3): the reference keeps <c>ONENOTE.EXE</c> alive after its window closes,
/// and 5 s stays inside OneNote's own ~12 s shutdown. Above about 10 s, restarting OneNote right after closing it can
/// show "OneNote is cleaning up". The range stays as it is: the write probes pin one activation with a day.
/// </remarks>
public sealed record Timeouts(TimeSpan Call, TimeSpan Publish, TimeSpan Activation, TimeSpan IdleRelease)
{
    public static Timeouts Default { get; } = new(
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(300),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(5));
}

/// <summary>Recovery journal location and retention (AD-8). JSON shape: <c>"journal": {"path", "retentionDays", "maxSizeMB"}</c>.</summary>
public sealed record JournalSettings(string Path, int RetentionDays, int MaxSizeMB)
{
    /// <summary>The defaults, with the folder from this process's environment (<see cref="OneNoteMcp.Core.Journal.JournalFiles.DefaultFolder"/>).</summary>
    public static JournalSettings Default() => Default(OneNoteMcp.Core.Journal.JournalFiles.DefaultFolder(Environment.GetEnvironmentVariable));

    /// <summary>The defaults, with <paramref name="defaultPath"/> as the folder: 30 days, 2 GB (AD-8).</summary>
    public static JournalSettings Default(string defaultPath) => new(defaultPath, RetentionDays: 30, MaxSizeMB: 2048);
}

/// <summary>
/// Large-result delivery (AD-20). JSON shape: <c>"results": {"inlineMaxChars", "ttlMinutes", "maxStoreMB"}</c>, whole numbers
/// in the ranges AD-10 sets. A value out of range makes the file invalid, and reads then use these defaults.
/// </summary>
/// <param name="InlineMaxChars">The largest text block (AD-9) returned whole; a bigger result is stored and returned as an index.</param>
/// <param name="TtlMinutes">How long a stored result lives after its last read.</param>
/// <param name="MaxStoreMB">The result store's cap, counted as UTF-16 bytes; past it the least recently read results go first.</param>
public sealed record ResultSettings(int InlineMaxChars, int TtlMinutes, int MaxStoreMB)
{
    public const int InlineMaxCharsMin = 20_000;
    public const int InlineMaxCharsMax = 380_000;
    public const int TtlMinutesMin = 1;
    public const int TtlMinutesMax = 1_440;
    public const int MaxStoreMBMin = 16;
    public const int MaxStoreMBMax = 4_096;

    public static ResultSettings Default { get; } = new(InlineMaxChars: 100_000, TtlMinutes: 30, MaxStoreMB: 256);

    public TimeSpan Ttl => TimeSpan.FromMinutes(TtlMinutes);

    public long MaxStoreBytes => MaxStoreMB * 1024L * 1024L;
}

/// <summary>
/// The search page-text cache (AD-12). JSON shape: <c>"search": {"cacheMaxMB", "fillCacheAtStart"}</c>, a whole number in the range AD-10 sets and a true or false.
/// A value out of range makes the file invalid, and reads then use this default.
/// </summary>
/// <param name="CacheMaxMB">The cache's cap, counted as UTF-16 bytes; past it the least recently used pages go first. 0 turns the cache off.</param>
/// <param name="FillCacheAtStart">
/// Whether the server fills the cache in the background when it starts (#317): <c>search.fillCacheAtStart</c>, true or
/// false, default true. With <c>cacheMaxMB</c> 0 there is no fill either way.
/// </param>
public sealed record SearchSettings(int CacheMaxMB, bool FillCacheAtStart = true)
{
    public const int CacheMaxMBMin = 0;
    public const int CacheMaxMBMax = 1_024;

    public static SearchSettings Default { get; } = new(CacheMaxMB: 64);

    public long CacheMaxBytes => CacheMaxMB * 1024L * 1024L;
}

/// <summary>
/// Read grants (AD-21). JSON shape: <c>"readGrants": {"onceMinutes"}</c>, a whole number in the range AD-10 sets. A value
/// out of range makes the file invalid, and reads then use this default.
/// </summary>
/// <param name="OnceMinutes">How long a <c>once</c> grant from the dialog covers its section, from when the user's answer arrives.</param>
public sealed record ReadGrantSettings(int OnceMinutes)
{
    public const int OnceMinutesMin = 1;
    public const int OnceMinutesMax = 60;

    public static ReadGrantSettings Default { get; } = new(OnceMinutes: 5);

    public TimeSpan OnceWindow => TimeSpan.FromMinutes(OnceMinutes);
}

/// <summary>
/// The folders an <c>ExternalWrite</c> target must sit under (AD-11). Every entry is an absolute path. <see cref="Paths"/> is
/// what exports may use: the file's <c>exportRoots</c>, or the default when it has none; and, when every root the file names
/// was approved from the chat (#337), the default first, then those (Fable F10: the default stays implicit, never written).
/// <see cref="ChatFolders"/> are the live approvals among them; <see cref="RetiredFolders"/> are approved folders no longer
/// in <c>exportRoots</c> (revoked from the chat, or removed by hand), which still count as protected roots (AD-21) but take
/// no export and trip no write-blocking guard (Fable F1).
/// </summary>
public sealed record ExportRoots(IReadOnlyList<string> Paths)
{
    /// <summary>The approvals from the chat whose folder is in <c>exportRoots</c> now (#337, Fable F8).</summary>
    public IReadOnlyList<ExportFolderRecord> ChatFolders { get; init; } = [];

    /// <summary>The folders approved from the chat that are no longer in <c>exportRoots</c> (#337, Fable F8): they keep protecting.</summary>
    public IReadOnlyList<string> RetiredFolders { get; init; } = [];

    /// <summary>The default export root, <c>Documents\OneNote Exports</c>.</summary>
    public static string DefaultPath() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OneNote Exports");

    public static ExportRoots Default() => new([DefaultPath()]);

    /// <summary>The live chat approval for <paramref name="root"/>, or null: a root the user wrote by hand, or the default.</summary>
    public ExportFolderRecord? ChatFolderFor(string root) =>
        ChatFolders.FirstOrDefault(r => Access.ExportFolders.SameFolder(r.Folder, root));
}

/// <summary>
/// One <c>exportRootsAdded{}</c> entry (#337; AD-10): a folder the user approved as an export root from the chat, keyed by its
/// canonical path. JSON shape: <c>{grantedAt, grantedVia, prompt?, revokedAt?}</c>, dates UTC ISO-8601, <c>grantedVia</c>
/// <c>elicitation</c>, <c>prompt</c> <c>form</c> when it came from the in-chat form. A record counts only while its folder is in
/// <c>exportRoots</c> (Fable F8); <see cref="RevokedAt"/> records a revoke from the chat.
/// </summary>
public sealed record ExportFolderRecord(string Folder, DateTimeOffset GrantedAt, string GrantedVia, string? Prompt = null, DateTimeOffset? RevokedAt = null);

/// <summary>
/// One stored read grant, an entry of <c>protectedSections{}</c> (AD-10, AD-21), keyed by <see cref="Key"/>, the
/// section's <c>SectionKey</c>. <see cref="Name"/>, <see cref="NotebookKey"/> and <see cref="IdAtGrant"/> are for
/// information only and never compared for access. No <see cref="ExpiresAt"/> means <c>untilRevoked</c>; with one, an
/// <c>hours</c> grant. <see cref="Prompt"/> is <c>form</c> for a grant given in the in-chat permission form (AD-6 Form
/// route), else null. JSON shape: <c>{name, notebookKey, idAtGrant, grantedAt, grantedVia, expiresAt?, prompt?}</c>, dates
/// UTC ISO-8601.
/// </summary>
public sealed record ProtectedSectionGrant(
    string Key,
    string Name,
    string NotebookKey,
    string IdAtGrant,
    DateTimeOffset GrantedAt,
    string GrantedVia,
    DateTimeOffset? ExpiresAt = null,
    string? Prompt = null)
{
    /// <summary><c>hours</c> or <c>untilRevoked</c>.</summary>
    public string Lifetime => ExpiresAt is null ? Access.ReadGrantLifetimes.UntilRevoked : Access.ReadGrantLifetimes.Hours;

    /// <summary>True once an <c>hours</c> grant's <see cref="ExpiresAt"/> has passed.</summary>
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } end && now >= end;

    /// <summary>
    /// The one way a read grant is made (AD-21), by the grant CLI, the grant dialog and a <c>once</c> window alike.
    /// <paramref name="key"/> is the section's <c>SectionKey</c>; <see cref="NotebookKey"/> is computed from
    /// <paramref name="notebookPath"/> (empty when the notebook isn't known). <paramref name="now"/> becomes
    /// <see cref="GrantedAt"/>, and <paramref name="via"/> is a <see cref="Access.GrantedVia"/> value.
    /// </summary>
    public static ProtectedSectionGrant Create(
        string key,
        string sectionName,
        string sectionId,
        string notebookPath,
        DateTimeOffset now,
        string via,
        DateTimeOffset? expiresAt,
        string? prompt = null) =>
        new(key, sectionName, Access.GrantKeys.NotebookKey(notebookPath), sectionId, now, via, expiresAt, prompt);
}

/// <summary>
/// One stored write grant, an entry of <c>notebooks{}</c> (AD-6, AD-10), keyed by <see cref="Key"/>, the notebook's
/// <c>NotebookKey</c>. <see cref="Name"/> and <see cref="IdAtGrant"/> are for information only and never compared for
/// access. <see cref="Write"/> lets writes run; <see cref="PermanentDelete"/> counts only alongside it. JSON shape:
/// <c>{name, idAtGrant, write, permanentDelete, grantedAt, grantedVia, prompt?}</c>, the date UTC ISO-8601, <c>grantedVia</c>
/// one of <c>elicitation</c>, <c>cli</c> or <c>created</c>, and <c>prompt</c> <c>form</c> for a grant given in the in-chat
/// permission form (AD-6 Form route).
/// </summary>
public sealed record NotebookGrant(
    string Key,
    string Name,
    string IdAtGrant,
    bool Write,
    bool PermanentDelete,
    DateTimeOffset GrantedAt,
    string GrantedVia,
    string? Prompt = null);

/// <summary>
/// One immutable read of <c>settings.json</c> (AD-10). When the status is not <see cref="SettingsStatus.Ok"/>
/// every value is the default. <see cref="Reason"/> names the offending field and never quotes the file's content.
/// </summary>
public sealed class SettingsSnapshot
{
    public const int KnownSchemaVersion = 1;

    internal SettingsSnapshot(
        string path,
        SettingsStatus status,
        string? reason,
        bool allowSilentActivation,
        Timeouts timeouts,
        JournalSettings journal,
        ResultSettings results,
        SearchSettings search,
        ExportRoots exportRoots,
        IReadOnlyList<ProtectedSectionGrant>? protectedSectionEntries = null,
        bool duplicateGrantKeysOnly = false,
        ReadGrantSettings? readGrants = null,
        IReadOnlyList<NotebookGrant>? notebookEntries = null,
        bool duplicateSectionKeys = false,
        bool duplicateNotebookKeys = false,
        bool keepColoursInDarkMode = true,
        bool updateCheck = true)
    {
        Path = path;
        Status = status;
        Reason = reason;
        AllowSilentActivation = allowSilentActivation;
        KeepColoursInDarkMode = keepColoursInDarkMode;
        UpdateCheck = updateCheck;
        Timeouts = timeouts;
        Journal = journal;
        Results = results;
        Search = search;
        ExportRoots = exportRoots;
        ProtectedSectionEntries = protectedSectionEntries ?? [];
        DuplicateGrantKeysOnly = duplicateGrantKeysOnly;
        ReadGrants = readGrants ?? ReadGrantSettings.Default;

        // Stored read grants count as absent unless the file is valid (AD-21).
        var grants = new Dictionary<string, ProtectedSectionGrant>(Access.GrantKeys.Comparer);
        if (status == SettingsStatus.Ok)
        {
            foreach (var grant in ProtectedSectionEntries)
            {
                grants[grant.Key] = grant;
            }
        }

        ProtectedSections = grants;

        // Stored write grants, likewise: an invalid or newer file grants nothing (AD-10).
        NotebookEntries = notebookEntries ?? [];
        DuplicateSectionKeys = duplicateSectionKeys;
        DuplicateNotebookKeys = duplicateNotebookKeys;
        var notebooks = new Dictionary<string, NotebookGrant>(Access.GrantKeys.Comparer);
        if (status == SettingsStatus.Ok)
        {
            foreach (var grant in NotebookEntries)
            {
                notebooks[grant.Key] = grant;
            }
        }

        Notebooks = notebooks;
    }

    /// <summary>The settings file this snapshot was read from.</summary>
    public string Path { get; }

    public SettingsStatus Status { get; }

    /// <summary>Why the file is <see cref="SettingsStatus.Invalid"/> or <see cref="SettingsStatus.NewerSchema"/>; null otherwise.</summary>
    public string? Reason { get; }

    /// <summary>True when a newer server wrote the file: this server must not write anything (AD-10, AD-19).</summary>
    public bool ReadOnly => Status == SettingsStatus.NewerSchema;

    public bool AllowSilentActivation { get; }

    /// <summary>
    /// <c>keepColoursInDarkMode</c> (AD-10; backlog 59): true, the default, lets the gateway switch OneNote's page background to
    /// light around each <c>UpdatePageContent</c> call when it is dark, so the colours a write sends are kept (AD-7). The
    /// plugin option's environment variable, when set, wins over the file (<see cref="SettingsStore.KeepColoursVariable"/>,
    /// backlog 63).
    /// </summary>
    public bool KeepColoursInDarkMode { get; internal set; }

    /// <summary>
    /// `updateCheck` (AD-10, AD-22; #279): true, the default, lets the server ask GitHub's public releases API for a newer
    /// release in the background and add the `updateAvailable` warning to a tool result at most once a day. False makes no
    /// request at all. An invalid or newer file reads as false (fail closed). The environment variable, when set, wins over the file (<see cref="SettingsStore.UpdateCheckVariable"/>).
    /// </summary>
    public bool UpdateCheck { get; internal set; }

    /// <summary>
    /// Why an environment variable the store reads was ignored (backlog 63; #279), or null. It names each ignored variable,
    /// joined with `; ` when both are, and never quotes a value; the server logs it once, at startup.
    /// </summary>
    public string? EnvironmentWarning { get; internal set; }

    public Timeouts Timeouts { get; }

    public JournalSettings Journal { get; }

    public ResultSettings Results { get; }

    public SearchSettings Search { get; }

    /// <summary><c>readGrants{}</c> (AD-10, AD-21): the <c>once</c> grant's window.</summary>
    public ReadGrantSettings ReadGrants { get; }

    public ExportRoots ExportRoots { get; }

    /// <summary>
    /// Where <c>open_package</c> unpacks copies (story 3.8, Phill's Q3 (a)): a protected root (AD-21), set by the store
    /// whatever the file's status, since it isn't read from the file.
    /// </summary>
    public string OpenedCopies { get; internal set; } = Writes.OpenedCopies.DefaultFolder(Environment.GetEnvironmentVariable);

    /// <summary>
    /// The folders used before the move (AD-10 Where the files live), set by the store; null when the store has none
    /// (an overridden settings path, tests). Their old journal's <c>backups</c> folder and old opened-copies folder stay
    /// protected roots (AD-21).
    /// </summary>
    public LegacyLocations? Legacy { get; internal set; }

    /// <summary>
    /// The old default journal (<c>%LOCALAPPDATA%\OneNoteMcp\journal</c>), read in place as a second, read-only source (AD-8,
    /// AD-10): set only when that folder exists and isn't <see cref="Journal"/>'s own folder. New entries never go there.
    /// </summary>
    public string? OldJournalPath { get; internal set; }

    /// <summary>
    /// The journal folders to read, newest entries first across both: <see cref="Journal"/>'s folder, then
    /// <see cref="OldJournalPath"/> when set.
    /// </summary>
    public IReadOnlyList<string> JournalSources => OldJournalPath is { } old ? [Journal.Path, old] : [Journal.Path];

    /// <summary>
    /// AD-10's location warnings, carried by every read whose access check carries protection warnings and by
    /// <c>list_journal</c> and <c>list_grants</c>: <c>oldSettingsNotCopied</c> and <c>journalPathInAppData</c>. Empty when none applies.
    /// </summary>
    public IReadOnlyList<Results.ToolWarning> LocationWarnings { get; internal set; } = [];

    /// <summary>
    /// The stored read grants by <c>SectionKey</c>, compared ignoring case (AD-21). Empty unless the status is
    /// <see cref="SettingsStatus.Ok"/>: an invalid or newer file's grants count as absent.
    /// </summary>
    public IReadOnlyDictionary<string, ProtectedSectionGrant> ProtectedSections { get; }

    /// <summary>
    /// Every <c>protectedSections{}</c> entry as written, duplicates included. Filled when the file is valid, or when
    /// <see cref="DuplicateGrantKeysOnly"/>, so <c>grant --revoke</c> can remove one (AD-6); empty otherwise.
    /// </summary>
    public IReadOnlyList<ProtectedSectionGrant> ProtectedSectionEntries { get; }

    /// <summary>
    /// True when the file is <see cref="SettingsStatus.Invalid"/> only because two keys in <c>notebooks{}</c>, or two in
    /// <c>protectedSections{}</c>, are equal ignoring case (AD-6). The CLI's revoke still runs on such a file.
    /// <see cref="DuplicateSectionKeys"/> and <see cref="DuplicateNotebookKeys"/> say which.
    /// </summary>
    public bool DuplicateGrantKeysOnly { get; }

    /// <summary>With <see cref="DuplicateGrantKeysOnly"/>: two <c>protectedSections{}</c> keys are equal ignoring case.</summary>
    public bool DuplicateSectionKeys { get; }

    /// <summary>With <see cref="DuplicateGrantKeysOnly"/>: two <c>notebooks{}</c> keys are equal ignoring case.</summary>
    public bool DuplicateNotebookKeys { get; }

    /// <summary>
    /// The stored write grants by <c>NotebookKey</c>, compared ignoring case (AD-6). Empty unless the status is
    /// <see cref="SettingsStatus.Ok"/>: an invalid or newer file's grants count as absent, and writes fail anyway.
    /// </summary>
    public IReadOnlyDictionary<string, NotebookGrant> Notebooks { get; }

    /// <summary>
    /// Every <c>notebooks{}</c> entry as written, duplicates included. Filled when the file is valid, or when
    /// <see cref="DuplicateGrantKeysOnly"/>, so a revoke can remove one (story 2.6); empty otherwise.
    /// </summary>
    public IReadOnlyList<NotebookGrant> NotebookEntries { get; }

    /// <summary>Every default, with the given status. Used for an absent, invalid or newer file.</summary>
    internal static SettingsSnapshot Defaults(string path, SettingsStatus status, string? reason = null, JournalSettings? journal = null) =>
        new(path, status, reason, allowSilentActivation: false, Timeouts.Default, journal ?? JournalSettings.Default(), ResultSettings.Default, SearchSettings.Default, ExportRoots.Default());

    /// <summary>
    /// What to do when a newer OneNoteMcp wrote <c>settings.json</c> (Phill, 2026-11-10, 2.4 plan Q7): a retry in this
    /// server can't succeed, and editing the file is the wrong fix.
    /// </summary>
    public const string NewerSchemaUserAction =
        "A newer version of OneNoteMcp wrote settings.json, so this server can't write. Ask the user to update OneNoteMcp "
        + "(the onenote-com-mcp plugin) and restart the client. Don't edit settings.json.";

    /// <summary>
    /// Throws <see cref="ErrorCode.SettingsInvalid"/> when the file is invalid or newer than this server (AD-10). A newer
    /// file's error is <c>retryable: false</c>, with <see cref="NewerSchemaUserAction"/>.
    /// </summary>
    public void EnsureWritable()
    {
        switch (Status)
        {
            case SettingsStatus.Invalid:
                throw new OneNoteException(ErrorCode.SettingsInvalid, $"settings.json is invalid ({Reason}), so writes are disabled.");
            case SettingsStatus.NewerSchema:
                throw new OneNoteException(
                    ErrorCode.SettingsInvalid,
                    "settings.json was written by a newer version of OneNoteMcp, so this server runs read-only. Update OneNoteMcp to write.",
                    userAction: NewerSchemaUserAction,
                    retryable: false);
        }
    }
}
