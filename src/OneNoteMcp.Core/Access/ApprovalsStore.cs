using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Access;

/// <summary>The kinds of permission request the form asks about (AD-6 Form route, Approval lifecycle).</summary>
public static class PermissionKinds
{
    public const string Write = "write";
    public const string Read = "read";

    /// <summary>A one-call permanent-delete confirmation (the typed name stays).</summary>
    public const string Delete = "delete";

    /// <summary>A one-call acceptance of new file paths and new links to files or network shares (AD-7 <c>PageWrite</c>).</summary>
    public const string Files = "files";

    /// <summary>A one-call choice of where <c>create_notebook</c> puts a new notebook (AD-7 <c>Create</c>).</summary>
    public const string Folder = "folder";

    /// <summary>A folder outside the export roots the user may add to them, lasting until removed (#337; AD-6, AD-11).</summary>
    public const string ExportFolder = "exportFolder";

    /// <summary>Removing a stored grant, made by <c>request_permission</c> (AD-6 Removing a permission).</summary>
    public const string Revoke = "revoke";

    /// <summary>The kinds whose Allow is a one-call approval, consumed by the first matching retry.</summary>
    public static bool IsOneCall(string kind) => kind is Delete or Files or Folder;
}

/// <summary>The answers the form gives (AD-6 Approval lifecycle).</summary>
public static class PermissionAnswers
{
    public const string Allow = "allow";
    public const string Deny = "deny";
}

/// <summary>
/// One entry of <c>approvals.json</c> (AD-6 Approval lifecycle, AD-10): a request for a grant the in-chat form asks the user
/// about, and its answer. It holds kinds, keys, names and paths, never page content. Names are as
/// <see cref="DialogText.Shown"/> made them. The asking process is <see cref="AskerPid"/> with <see cref="AskerStartUtc"/>;
/// only that process reads the entry for access. Dates are UTC.
/// </summary>
public sealed record PermissionRequest
{
    public required string Id { get; init; }

    /// <summary><see cref="PermissionKinds.Write"/> or <see cref="PermissionKinds.Read"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>The tool whose call made the request; recorded for the form's words, never matched.</summary>
    public required string Tool { get; init; }

    public required int AskerPid { get; init; }

    public required DateTime AskerStartUtc { get; init; }

    /// <summary>The target's key: a <c>NotebookKey</c> for a write, a <c>SectionKey</c> for a read.</summary>
    public required string Key { get; init; }

    public string NotebookName { get; init; } = string.Empty;

    /// <summary>The notebook's path as the dialog shows it (cut to <see cref="DialogText.MaxPathLength"/>).</summary>
    public string NotebookPath { get; init; } = string.Empty;

    public string? NotebookId { get; init; }

    /// <summary>The notebook's <c>NotebookKey</c>: a write's <see cref="Key"/>, or a read's section's notebook (information only).</summary>
    public string NotebookKey { get; init; } = string.Empty;

    public string? SectionId { get; init; }

    public string? SectionName { get; init; }

    public IReadOnlyList<string>? SectionGroups { get; init; }

    /// <summary>A read request's <c>once</c> window as the form offers it, in minutes.</summary>
    public int? OnceMinutes { get; init; }

    public required DateTimeOffset MadeAt { get; init; }

    /// <summary>When <c>request_permission</c> was first called for it.</summary>
    public DateTimeOffset? FormAskedAt { get; init; }

    /// <summary>When the form first fetched it (<c>get_permission_request</c>).</summary>
    public DateTimeOffset? FetchedAt { get; init; }

    /// <summary><see cref="PermissionAnswers.Allow"/>, <see cref="PermissionAnswers.Deny"/>, or null while pending.</summary>
    public string? Answer { get; init; }

    public DateTimeOffset? AnsweredAt { get; init; }

    /// <summary>A read Allow's lifetime: <c>once</c>, <c>hours</c> or <c>untilRevoked</c>.</summary>
    public string? Lifetime { get; init; }

    public int? Hours { get; init; }

    /// <summary>A read <c>once</c> Allow's window end, or a one-call approval's: the approval the asker uses until then.</summary>
    public DateTimeOffset? WindowEndsAt { get; init; }

    /// <summary>True once the asker's retry used a Deny (a one-shot record), or a one-call approval.</summary>
    public bool Consumed { get; init; }

    /// <summary>A delete: the object's ID, its kind (page, section, section group) and shown name.</summary>
    public string? ObjectId { get; init; }

    public string? ObjectKind { get; init; }

    public string? ObjectName { get; init; }

    /// <summary>A delete of a section: its page count, as the dialog shows it.</summary>
    public int? PageCount { get; init; }

    /// <summary>A delete of a page whose name another page shares: its last-modified date, as shown.</summary>
    public string? LastModified { get; init; }

    /// <summary>Files: the page and the canonical paths and link targets the form lists.</summary>
    public string? PageId { get; init; }

    public IReadOnlyList<string>? Paths { get; init; }

    public IReadOnlyList<string>? Links { get; init; }

    /// <summary>A folder: the <c>folder</c> argument (null when none), the prefill shown, and the OneDrive labels offered.</summary>
    public string? Folder { get; init; }

    public string? Prefill { get; init; }

    public IReadOnlyList<string>? OneDriveLabels { get; init; }

    /// <summary>A folder Allow: <c>local</c> with <see cref="ChosenFolder"/>, or a OneDrive folder by <see cref="OneDriveIndex"/>.</summary>
    public string? Location { get; init; }

    public string? ChosenFolder { get; init; }

    public int? OneDriveIndex { get; init; }

    /// <summary>A folder Allow: the user agreed to create the chosen local folder, which didn't exist (Phill, 2026-12-06, story #255).</summary>
    public bool CreateFolder { get; init; }

    /// <summary>An export folder (#337): the folder as written (canonical is <see cref="Key"/>), its known name, and whether it syncs to OneDrive or is removable.</summary>
    public string? PlainFolder { get; init; }

    public string? KnownFolder { get; init; }

    public bool? Synced { get; init; }

    public bool? Removable { get; init; }

    /// <summary>A revoke: the grant's kind as <c>list_grants</c> shows it (<c>writeNotebook</c>, <c>permanentDeleteNotebook</c>, <c>readSection</c>, <c>exportFolder</c>).</summary>
    public string? GrantKind { get; init; }

    [JsonIgnore]
    public bool Pending => Answer is null;

    /// <summary>True when the request was made by the process <paramref name="identity"/>.</summary>
    public bool MadeBy(ProcessIdentity identity) =>
        AskerPid == identity.Pid && (AskerStartUtc - identity.StartUtc).Duration() <= ProcessIdentity.StartTolerance;

    /// <summary>
    /// True when nothing about it matters any more at <paramref name="now"/>: 10 minutes after it was made and after it was
    /// answered (so a late Deny still reaches the asker's next retry), and past any <c>once</c> window it opened.
    /// </summary>
    public bool IsExpired(DateTimeOffset now) =>
        now >= MadeAt + ApprovalsStore.RequestLife
        && (AnsweredAt is not { } answered || now >= answered + ApprovalsStore.RequestLife)
        && (WindowEndsAt is not { } end || now >= end);

    /// <summary>True when it can still be answered at <paramref name="now"/>: pending and less than 10 minutes old.</summary>
    public bool IsAnswerable(DateTimeOffset now) => Pending && now < MadeAt + ApprovalsStore.RequestLife;
}

/// <summary>A server process: its ID and start time, so a reused ID never passes for it (AD-6 Approval lifecycle).</summary>
public readonly record struct ProcessIdentity(int Pid, DateTime StartUtc)
{
    /// <summary>How far apart two readings of one start time may be after a round trip through the file.</summary>
    public static readonly TimeSpan StartTolerance = TimeSpan.FromMilliseconds(1);
}

/// <summary>
/// The owner of <c>approvals.json</c> (AD-10): the form route's pending requests and one-call approvals, beside the
/// settings file in use, so <c>ONENOTE_MCP_SETTINGS_PATH</c> isolates it and the plugin guard's settings-folder rule covers
/// it. Every change is one read-modify-write under <c>Local\OneNoteMcp.Settings</c> (<see cref="SettingsWriter.RunLocked"/>),
/// written to a temporary file and moved into place with <c>File.Replace</c>; expired entries are dropped on every write,
/// and at most <see cref="MaxPending"/> requests are pending, the oldest dropped first. The mutex is never held across a
/// wait. Reads take no lock: a write replaces the file whole. A file that can't be read counts as empty, and the next
/// write replaces it.
/// </summary>
public sealed class ApprovalsStore
{
    public const string FileName = "approvals.json";
    public const int SchemaVersion = 1;
    public const int MaxPending = 20;

    /// <summary>A request expires 10 minutes after it is made (AD-6 Approval lifecycle).</summary>
    public static readonly TimeSpan RequestLife = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly Action<Action> runLocked;
    private readonly TimeProvider clock;

    /// <param name="path">The file: <see cref="Beside"/> the settings file in use.</param>
    /// <param name="runLocked">Runs an action under the settings mutex (<see cref="SettingsWriter.RunLocked"/>).</param>
    /// <param name="clock">The clock expiry runs on.</param>
    public ApprovalsStore(string path, Action<Action> runLocked, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(runLocked);
        ArgumentNullException.ThrowIfNull(clock);
        Path = path;
        this.runLocked = runLocked;
        this.clock = clock;
    }

    /// <summary>The store beside <paramref name="writer"/>'s settings file, locked with its mutex.</summary>
    public static ApprovalsStore For(SettingsWriter writer, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return new ApprovalsStore(Beside(writer.Store.Path), writer.RunLocked, clock);
    }

    /// <summary><c>approvals.json</c> in the folder of <paramref name="settingsPath"/>.</summary>
    public static string Beside(string settingsPath) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settingsPath))!, FileName);

    public string Path { get; }

    /// <summary>Every entry not expired now, without the lock.</summary>
    public IReadOnlyList<PermissionRequest> Read()
    {
        var now = clock.GetUtcNow();
        return [.. Load().Where(r => !r.IsExpired(now))];
    }

    /// <summary>
    /// One read-modify-write under the settings mutex: <paramref name="change"/> gets the live entries (expired ones already
    /// dropped) and the time, may change the list, and returns the result. The file is written when the list changed or an
    /// entry expired. Throws <see cref="ErrorCode.ComBusy"/> when the lock is busy too long and
    /// <see cref="ErrorCode.SettingsInvalid"/> when the file can't be written.
    /// </summary>
    public T Update<T>(Func<List<PermissionRequest>, DateTimeOffset, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        T result = default!;
        runLocked(() =>
        {
            var now = clock.GetUtcNow();
            var all = Load(forWrite: true);
            var live = all.Where(r => !r.IsExpired(now)).ToList();
            var before = JsonSerializer.Serialize(live, Json);
            result = change(live, now);

            // At most MaxPending pending requests: past that the oldest goes.
            var pending = live.Where(r => r.Pending && !r.IsExpired(now)).OrderBy(r => r.MadeAt).ToList();
            for (var i = 0; i < pending.Count - MaxPending; i++)
            {
                live.Remove(pending[i]);
            }

            live.RemoveAll(r => r.IsExpired(now));
            if (live.Count != all.Count || JsonSerializer.Serialize(live, Json) != before)
            {
                Write(live);
            }
        });
        return result;
    }

    /// <summary>
    /// The file's entries. For a read, anything unreadable counts as empty. For a write (<paramref name="forWrite"/>), only a
    /// file that isn't JSON counts as empty and is replaced; one that can't be opened now (a scanner holding it, no access)
    /// or that a newer server wrote is refused with <see cref="ErrorCode.SettingsInvalid"/>, so no other process's requests
    /// are lost and a newer file is never overwritten (AD-10).
    /// </summary>
    private List<PermissionRequest> Load(bool forWrite = false)
    {
        ApprovalsFile? file;
        try
        {
            if (!File.Exists(Path))
            {
                return [];
            }

            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file = JsonSerializer.Deserialize<ApprovalsFile>(stream, Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return forWrite
                ? throw new OneNoteException(ErrorCode.SettingsInvalid, $"approvals.json couldn't be read for writing ({ex.GetType().Name}).", innerException: ex, userAction: "Retry in a moment.")
                : [];
        }

        if (file is not null && file.SchemaVersion > SchemaVersion)
        {
            return forWrite
                ? throw new OneNoteException(ErrorCode.SettingsInvalid, "approvals.json was written by a newer version of OneNoteMcp, so this server leaves it alone.", userAction: SettingsSnapshot.NewerSchemaUserAction, retryable: false)
                : [];
        }

        return file?.SchemaVersion == SchemaVersion && file.Requests is { } requests
            ? [.. requests.Where(r => r is not null)]
            : [];
    }

    private void Write(List<PermissionRequest> requests)
    {
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        var temp = System.IO.Path.Combine(directory, $".approvals.{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temp, JsonSerializer.Serialize(new ApprovalsFile(SchemaVersion, requests), Json) + Environment.NewLine, new System.Text.UTF8Encoding(false));
            if (File.Exists(Path))
            {
                SettingsWriter.ReplaceWithRetry(temp, Path);
            }
            else
            {
                File.Move(temp, Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // A stray temporary file is harmless; uninstall --purge removes it.
            }

            throw new OneNoteException(ErrorCode.SettingsInvalid, $"approvals.json couldn't be written ({ex.GetType().Name}).", innerException: ex, userAction: "Check that the settings folder is writable, then retry.");
        }
    }

    private sealed record ApprovalsFile(int SchemaVersion, List<PermissionRequest>? Requests);
}
