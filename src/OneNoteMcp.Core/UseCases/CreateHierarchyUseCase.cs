using System.Globalization;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>OpenHierarchy</c> creates (story 5.3): a section, a section group or a notebook, each through the write pipeline
/// (AD-7) as a <c>Create</c>.
/// <list type="bullet">
/// <item><b>Section and section group</b>, by parent ID plus a relative name, never an absolute path. Step 1 checks the
/// name (<see cref="SectionFileNames"/>), then the write grant on the parent's notebook, the parent itself when it is a
/// notebook (with AD-6's grant dialog). Step 3 reads the parent at <c>Children</c>; step 4 refuses a parent that isn't a
/// live notebook or section group with <see cref="ErrorCode.ObjectNotFound"/>. A live child of the same kind and name
/// (ignoring case) is returned with the warning <c>alreadyExisted</c> and no COM call; one of the other kind is refused with
/// <see cref="ErrorCode.InvalidArgument"/> (Phill, 2026-11-13, 5.3 Q4). A section's name gets <c>.one</c> unless it ends
/// with it (Q2). A section group's name with a <c>.</c> is created under a stand-in name and then renamed, and refused
/// with <see cref="ErrorCode.NotSupported"/> in a notebook stored on OneDrive (Phill, 2026-12-06, #233). The result is
/// <c>meta.objectId</c> and <c>meta.parentId</c> (Q5).</item>
/// <item><b>Notebook</b>, in a local folder the user chose in a dialog (Q3): <c>&lt;folder&gt;\&lt;name&gt;</c>, made
/// canonical. It needs no grant, but <c>settings.json</c> must be writable. Under the lock the server checks the folder is
/// absent or empty (<see cref="ErrorCode.FileExists"/> otherwise), and not inside or around an open notebook or inside
/// OneNoteMcp's own folders (<see cref="ErrorCode.InvalidArgument"/>). The proposed folder, before the dialog, and the
/// folder the user accepted are also refused (<see cref="ErrorCode.InvalidArgument"/>) when they or a folder above them hold
/// a <c>*.onetoc2</c> file, which marks a closed notebook too, or are inside a OneDrive-synced folder, which is checked again
/// under the lock (OneDrive would put the notebook online past the checks below). After the call, still under the lock, it reads the
/// notebook back at <c>Children</c> scope and writes its write grant (<c>grantedVia: created</c>) under
/// <c>Local\OneNoteMcp.Settings</c>, inside the write lock (AD-7), only when the read-back path's key equals the checked
/// folder's, the ID wasn't open before and the notebook holds no section or section group outside its recycle bin;
/// otherwise the create stands with the warning <c>createdNotGranted</c>. The result is <c>meta.objectId</c> and
/// <c>meta.path</c>. A URL in <c>folder</c> is <see cref="ErrorCode.NotSupported"/>.</item>
/// <item><b>Notebook in OneDrive</b> (backlog 26), when the user picks one of the OneDrive folders the dialog offers: those
/// holding an open notebook of their personal account (<see cref="OneDriveNotebookFolders"/>). The server builds the URL and
/// runs <see cref="CreateCloudNotebookWrite"/>, which checks first that nothing is there and never saves a write grant, so
/// the create always carries the warning <c>createdNotGranted</c>.</item>
/// </list>
/// Messages and warnings carry IDs only, never a name, a path, a URL or a OneDrive account ID (AD-9, AD-13).
/// </summary>
public sealed class CreateHierarchyUseCase : IUseCase
{
    /// <summary>What to do when the parent isn't a live notebook or section group.</summary>
    public const string NotAContainerUserAction =
        "Pass the ID of a notebook or section group that isn't in the recycle bin. Read the hierarchy (get_hierarchy with scope sections) and use a one:Notebook or one:SectionGroup ID.";

    /// <summary>What to do about a name the server refuses.</summary>
    public const string NameUserAction =
        "Use a name of at most 128 characters with no path separators, no '..', no characters a Windows file name can't hold (< > : \" | ? *), no control, invisible or text-direction characters, no leading or trailing space or dot, and not a reserved name such as CON or OneNote_RecycleBin.";

    /// <summary>What to do when a dotted section group was created under its stand-in name but the rename failed (#233).</summary>
    public const string StandInKeptUserAction =
        "The section group exists, under the ID the message names, with a name without the '.'. Don't call create_section_group again: it would make a second group. With the user's OK, rename it with rename_hierarchy_object (once any OneNote dialog is closed), or delete it. If outcomeUnknown is true, re-read the parent with get_hierarchy first.";

    /// <summary>What to do about a new section group's name with a '.' in a notebook stored on OneDrive (#233 Q2).</summary>
    public const string GroupPeriodUserAction = SectionFileNames.GroupPeriodUserAction;

    /// <summary>What to do when the client can't show the notebook-location dialog (story 5.3 build directions, an assumption).</summary>
    public const string NoDialogUserAction =
        "create_notebook asks the user where the notebook goes, and this client can't show that dialog. Ask the user to create the notebook in OneNote (File > New), or to use a client that shows dialogs (Claude Code does).";

    /// <summary>What to do when the user declined or dismissed the location dialog.</summary>
    public const string DeclinedUserAction =
        "The user didn't choose a location, so no notebook was created. Ask the user whether, and where, they want it before trying again.";

    /// <summary>What to do about a folder on this PC that is inside a OneDrive-synced folder (Phill, 2026-12-01, backlog 26).</summary>
    public const string InOneDriveUserAction =
        "Call create_notebook again without folder. In the dialog the user can pick one of the OneDrive folders it lists (those holding an open notebook of their personal OneDrive), or enter a folder on this PC that is outside OneDrive (their Documents folder may be inside it). Otherwise ask the user to create the notebook in OneNote (File > New).";

    private static readonly string GrantAdvice =
        "writing to it needs the user's permission, which you can't give. Ask the user whether to grant it: they can run "
        + GrantCli.Run("--write \"<notebook name>\"") + ", or accept the dialog the next write to it shows. Never run the grant command yourself.";

    /// <summary>How the user grants writes to a notebook that was created without its automatic grant (AD-6).</summary>
    public static string NotGrantedUserAction { get; } =
        "The notebook was created, but " + GrantAdvice;

    /// <summary>The same for a OneDrive create that may have opened a notebook the user already had (backlog 26).</summary>
    public static string MayExistUserAction { get; } =
        "Ask the user to check in OneNote whether this is a new notebook or one they already had, before anything else is done with it. Also, " + GrantAdvice;

    private readonly IOneNoteGateway gateway;
    private readonly WriteAccess access;
    private readonly WritePipeline pipeline;
    private readonly Func<SettingsSnapshot> settings;
    private readonly SettingsWriter writer;
    private readonly TimeProvider clock;
    private readonly Func<string?> personalOneDrive;
    private readonly Func<TimeSpan, CancellationToken, Task> settle;
    private readonly Func<OneDriveFolders> oneDriveFolders;

    /// <param name="gateway">The gateway the creates and their reads go through.</param>
    /// <param name="access">Step 1's write-grant check for a section or group's parent.</param>
    /// <param name="pipeline">The AD-7 step runner.</param>
    /// <param name="settings">Reads <c>settings.json</c>: a notebook create needs it writable, and its folders are OneNoteMcp's own.</param>
    /// <param name="writer">Writes a new notebook's automatic grant.</param>
    /// <param name="clock">Dates the automatic grant.</param>
    /// <param name="personalOneDrive">The signed-in personal OneDrive account's ID (<c>cid</c>), or null for none; when null, no OneDrive folder is ever offered.</param>
    /// <param name="settle">Waits a OneDrive create's settle out (<see cref="CloudSettle.Time"/>); a test passes its own.</param>
    /// <param name="oneDriveFolders">The OneDrive folders on this machine (backlog 13's seam): a local notebook isn't created in one; none known when null.</param>
    public CreateHierarchyUseCase(
        IOneNoteGateway gateway,
        WriteAccess access,
        WritePipeline pipeline,
        Func<SettingsSnapshot> settings,
        SettingsWriter writer,
        TimeProvider clock,
        Func<string?>? personalOneDrive = null,
        Func<TimeSpan, CancellationToken, Task>? settle = null,
        Func<OneDriveFolders>? oneDriveFolders = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(clock);
        this.gateway = gateway;
        this.access = access;
        this.pipeline = pipeline;
        this.settings = settings;
        this.writer = writer;
        this.clock = clock;
        this.personalOneDrive = personalOneDrive ?? (static () => null);
        this.settle = settle ?? Task.Delay;
        this.oneDriveFolders = oneDriveFolders ?? (static () => OneDriveFolders.None);
    }

    public OperationClass Class => OperationClass.Create;

    /// <summary><c>create_section</c>: a section named <paramref name="name"/> under the notebook or section group <paramref name="parentId"/>.</summary>
    public Task<ToolSuccess> CreateSectionAsync(ToolCallContext context, string parentId, string name, CancellationToken ct) =>
        CreateInParentAsync(context, HierarchyKind.Section, parentId, name, ct);

    /// <summary><c>create_section_group</c>: a section group named <paramref name="name"/> under the notebook or section group <paramref name="parentId"/>.</summary>
    public Task<ToolSuccess> CreateSectionGroupAsync(ToolCallContext context, string parentId, string name, CancellationToken ct) =>
        CreateInParentAsync(context, HierarchyKind.SectionGroup, parentId, name, ct);

    private async Task<ToolSuccess> CreateInParentAsync(ToolCallContext context, HierarchyKind kind, string parentId, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var operation = new CreateInParent(gateway, access, kind, parentId ?? string.Empty, name ?? string.Empty);
        var (id, existed, created) = await pipeline.RunAsync(context, operation, ct).ConfigureAwait(false);
        IReadOnlyList<ToolWarning> warnings = existed
            ? [new ToolWarning(ToolWarnings.AlreadyExisted, $"A {Noun(kind)} with this name already exists under {parentId}, so nothing was created: meta.objectId is {id}.")]
            : created;
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, ParentId: parentId, ObjectId: id), warnings);
    }

    /// <summary>
    /// <c>create_notebook</c>: a notebook named <paramref name="name"/>, in the folder, or OneDrive folder, the user chooses in
    /// <paramref name="prompt"/>'s dialog, prefilled with <paramref name="folder"/> or OneNote's default notebook folder.
    /// </summary>
    public async Task<ToolSuccess> CreateNotebookAsync(ToolCallContext context, string name, string? folder, INotebookLocationPrompt? prompt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // #337 (Phill, 2026-12-10): '~' and environment variables are refused before anything else: never expanded, never guessed.
        FilePathText.Refuse(folder, "folder", "nothing was created");

        // Step 1, before the lock and outside the deadline: the name, settings writable (the auto-grant must be savable),
        // the proposed folder, then the user's choice of location.
        if (SectionFileNames.NameProblem(name) is { } problem)
        {
            throw BadName("notebook", problem);
        }

        settings().EnsureWritable();

        if (folder is not null)
        {
            // Refused before the dialog only when it could never be accepted; one that doesn't exist yet the user may change.
            CheckNotInANotebook(CheckNotInOneDrive(CheckFolderArgument(folder, "The proposed folder", mustExist: false), "The proposed folder"), "The proposed folder");
        }

        if (prompt is null)
        {
            throw NoDialog();
        }

        var prefill = folder ?? await DefaultFolderAsync(ct).ConfigureAwait(false);
        var oneDrive = await OneDriveFoldersAsync(ct).ConfigureAwait(false);
        var answer = await prompt.AskAsync(new NotebookLocationQuestion(name, prefill, [.. oneDrive.Select(f => f.Label)], folder), ct).ConfigureAwait(false);
        EnsureAccepted(answer);
        if (answer.Location == NotebookLocation.OneDrive)
        {
            return await CreateInOneDriveAsync(context, name, answer.OneDriveFolder, oneDrive, ct).ConfigureAwait(false);
        }

        var (parent, missing) = ChosenFolder(answer, name);
        if (missing && !answer.CreateFolder)
        {
            // Phill, 2026-12-06 (story #255): a folder that doesn't exist yet is created, with any missing folders above it,
            // only after the user says yes; nothing is created on a no.
            await ConfirmCreateFolderAsync(prompt, name, parent, ct).ConfigureAwait(false);
        }

        var target = TargetFolder(parent, name);
        var created = await pipeline.RunAsync(context, new CreateNotebook(this, target, missing ? parent : null), ct).ConfigureAwait(false);
        IReadOnlyList<ToolWarning> warnings = created.NotGranted is { } why
            ? [new ToolWarning(ToolWarnings.CreatedNotGranted, $"Notebook {created.Id} was created, but it has no write grant: {why}", NotGrantedUserAction)]
            : [];
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, Path: created.Path, ObjectId: created.Id), warnings);
    }

    /// <summary>
    /// A OneDrive create (backlog 26): <paramref name="choice"/> is an index into <paramref name="offered"/>, the list this
    /// dialog showed; anything else is <see cref="ErrorCode.InvalidArgument"/>.
    /// </summary>
    private async Task<ToolSuccess> CreateInOneDriveAsync(ToolCallContext context, string name, int? choice, IReadOnlyList<OneDriveNotebookFolder> offered, CancellationToken ct)
    {
        if (choice is not { } index || index < 0 || index >= offered.Count)
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "The location chosen isn't one the dialog offered, so nothing was created.", userAction: "Retry, and have the user choose one of the locations the dialog lists.", retryable: false);
        }

        if (CloudNotebookCreate.NameProblem(name) is { } problem)
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, $"The new notebook's name {problem}, so nothing was created.", userAction: CloudNotebookCreate.NameUserAction, retryable: false);
        }

        var write = new CreateCloudNotebookWrite(gateway, settings, offered[index].Url + name + "/", settle, ct);
        var created = await pipeline.RunAsync(context, write, ct).ConfigureAwait(false);
        var warning = created.MayExist is { } why
            ? new ToolWarning(ToolWarnings.CreatedNotGranted, $"OneNote returned notebook {created.Id} for the create in OneDrive, but it may be an existing notebook rather than a new one, and no write grant was saved for it: {why}", MayExistUserAction)
            : new ToolWarning(ToolWarnings.CreatedNotGranted, $"Notebook {created.Id} was created in OneDrive, where a new notebook never gets write access automatically, so no write grant was saved for it.", NotGrantedUserAction);
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, Path: created.Path, ObjectId: created.Id), [warning]);
    }

    /// <summary>
    /// The location checks of a place the user chose in the in-chat form, run again when the form's answer arrives (AD-6
    /// Approval lifecycle, AD-7 <c>Create</c>): <c>settings.json</c> writable; a local folder as <see cref="ChosenFolder"/>
    /// checks it; a OneDrive choice only while the OneDrive folders offered now are the ones the form offered. Throws as the
    /// create would; the checks under the lock run again on the retry.
    /// </summary>
    public async Task CheckLocationAsync(FolderAnswerCheck answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        settings().EnsureWritable();
        if (answer.Location == NotebookLocation.Local)
        {
            var (folder, missing) = ChosenFolder(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, answer.Folder), answer.NotebookName);
            if (missing && !answer.CreateFolder)
            {
                // Phill, 2026-12-06 (story #255): the form shows the full path and asks whether to create it.
                throw new MissingFolderException(folder, Path.Combine(folder, answer.NotebookName));
            }

            return;
        }

        var offered = await OneDriveFoldersAsync(ct).ConfigureAwait(false);
        if (!offered.Select(f => f.Label).SequenceEqual(answer.OfferedOneDriveFolders, StringComparer.Ordinal)
            || answer.OneDriveIndex is not { } index || index < 0 || index >= offered.Count)
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                "The OneDrive folders on offer changed since Claude asked, so nothing was allowed.",
                userAction: "Choose Cancel; if Claude still needs the notebook, its retry asks again.",
                retryable: false);
        }
    }

    /// <summary>
    /// The OneDrive folders the dialog offers; none without a personal account, or when the open notebooks can't be read (the
    /// dialog is then as it is without OneDrive).
    /// </summary>
    private async Task<IReadOnlyList<OneDriveNotebookFolder>> OneDriveFoldersAsync(CancellationToken ct)
    {
        if (personalOneDrive() is not { Length: > 0 } account)
        {
            return [];
        }

        try
        {
            var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, ct).ConfigureAwait(false);
            return OneDriveNotebookFolders.Find(OpenNotebooks.Find(xml), account);
        }
        catch (OneNoteException) when (!ct.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>OneNote's default notebook folder when it is a local path outside OneDrive, for the dialog's prefill; null (a blank field) otherwise.</summary>
    private async Task<string?> DefaultFolderAsync(CancellationToken ct)
    {
        var path = await gateway.GetSpecialLocationAsync(SpecialLocation.DefaultNotebookFolder, ct).ConfigureAwait(false);
        return NotebookFolders.Normal(path) is not null && FilePathGate.Canonical(path, out _) is { } canonical && !NotebookFolderPath.InOneDrive(canonical, oneDriveFolders()) ? path : null;
    }

    /// <summary>Throws for a declined or dismissed dialog, or a client that can't show it.</summary>
    private static void EnsureAccepted(NotebookLocationResult answer)
    {
        switch (answer.Status)
        {
            case GrantPromptStatus.Accepted:
                break;
            case GrantPromptStatus.Unsupported:
                throw NoDialog();
            case GrantPromptStatus.Pending:
                // AD-7 Create, AD-6 Form route: the user chooses the place in the in-chat form; the retry creates there.
                throw new OneNoteException(
                    ErrorCode.WriteNotGranted,
                    $"create_notebook needs the user to choose where the notebook goes: permission request {answer.PermissionRequestId} is waiting for the user's answer, so no notebook was created yet.",
                    userAction: WriteGrantDialog.FormUserActionWith(answer.PermissionRequestId!, answer.FormNotShown, "If no permission form appeared in the chat, ask the user to create the notebook in OneNote (File > New)."),
                    retryable: true,
                    permissionRequestId: answer.PermissionRequestId);
            case GrantPromptStatus.Declined when answer.InForm:
                throw new OneNoteException(
                    ErrorCode.Cancelled,
                    "The user cancelled choosing a location in the permission form, so no notebook was created.",
                    userAction: DeclinedUserAction,
                    retryable: false);
            default:
                throw new OneNoteException(
                    ErrorCode.Cancelled,
                    $"The user {(answer.Status == GrantPromptStatus.Declined ? "declined" : "dismissed")} the notebook-location dialog, so no notebook was created.",
                    userAction: DeclinedUserAction,
                    retryable: false);
        }
    }

    /// <summary>
    /// The local folder the user chose, checked, and whether it is missing; it throws for none or a bad one. A folder that
    /// doesn't exist yet passes every other check first (local, outside OneDrive, not inside a notebook, open or closed) and
    /// then the path-length limit: the new notebook's folder inside it must fit in
    /// <see cref="NotebookFolders.MaxNewFolderPathLength"/> characters (Phill, 2026-12-06, story #255).
    /// </summary>
    private (string Folder, bool Missing) ChosenFolder(NotebookLocationResult answer, string name)
    {
        if (string.IsNullOrWhiteSpace(answer.Folder))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "No folder was chosen for the new notebook, so nothing was created.", userAction: "Retry, and have the user enter a folder on this PC.", retryable: false);
        }

        // The dialog's folder field is editable, so the folder the user accepted is checked again.
        var folder = CheckNotInANotebook(CheckNotInOneDrive(CheckFolderArgument(answer.Folder, "The chosen folder", mustExist: false), "The chosen folder"), "The chosen folder");
        if (Directory.Exists(folder))
        {
            return (folder, false);
        }

        if (File.Exists(folder))
        {
            throw NotAFolder();
        }

        if (TargetFolder(folder, name).Length > NotebookFolders.MaxNewFolderPathLength)
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"The new notebook's folder would be more than {NotebookFolders.MaxNewFolderPathLength} characters long, too long for Windows, so nothing was created."),
                userAction: "Choose a shorter folder, or a shorter notebook name.",
                retryable: false);
        }

        return (folder, true);
    }

    private static OneNoteException NotAFolder() => new(
        ErrorCode.InvalidArgument,
        "The chosen folder doesn't exist or isn't a folder, so no notebook was created.",
        userAction: "Choose an existing folder on this PC, or one the user agrees to create; the notebook is created in a new folder inside it.",
        retryable: false);

    /// <summary>
    /// Asks the user, through <paramref name="prompt"/>, whether to create the missing <paramref name="folder"/> (with any
    /// missing folders above it) and the notebook in it. Returns on yes; a no is <see cref="ErrorCode.Cancelled"/>, and a
    /// prompt that can't ask is today's refusal of a folder that doesn't exist.
    /// </summary>
    private static async Task ConfirmCreateFolderAsync(INotebookLocationPrompt prompt, string name, string folder, CancellationToken ct)
    {
        var shown = DialogText.Shown(name, out _);
        var status = await prompt.ConfirmCreateFolderAsync(new MissingFolderQuestion(shown, folder, Path.Combine(folder, shown)), ct).ConfigureAwait(false);
        switch (status)
        {
            case GrantPromptStatus.Accepted:
                return;
            case GrantPromptStatus.Unsupported:
                throw NotAFolder();
            default:
                throw new OneNoteException(
                    ErrorCode.Cancelled,
                    "The user didn't allow creating the missing folder, so nothing was created.",
                    userAction: DeclinedUserAction,
                    retryable: false);
        }
    }

    /// <summary>
    /// <paramref name="folder"/> (canonical) when it isn't inside a OneDrive-synced folder; otherwise
    /// <see cref="ErrorCode.InvalidArgument"/> (Phill, 2026-12-01, backlog 26; the live check made a notebook in a synced
    /// Documents folder, and OneNote reported it online, past the OneDrive create's checks). The message never names the path.
    /// </summary>
    private string CheckNotInOneDrive(string folder, string what) =>
        NotebookFolderPath.InOneDrive(folder, oneDriveFolders())
            ? throw new OneNoteException(ErrorCode.InvalidArgument, $"{what} is inside a OneDrive-synced folder, so no notebook was created.", userAction: InOneDriveUserAction, retryable: false)
            : folder;

    /// <summary>
    /// <paramref name="folder"/> (canonical) when neither it nor any folder above it holds a <c>*.onetoc2</c> file, so it
    /// isn't inside a notebook, open or closed (security review, Phill, 2026-11-13); otherwise
    /// <see cref="ErrorCode.InvalidArgument"/>, as for a folder inside an open notebook. The message never names the path.
    /// </summary>
    private static string CheckNotInANotebook(string folder, string what) =>
        NotebookFolders.InsideANotebookFolder(folder)
            ? throw new OneNoteException(
                ErrorCode.InvalidArgument,
                $"{what} is inside a notebook's folder (it, or a folder above it, holds a notebook's .onetoc2 file), so no notebook was created.",
                userAction: InsideANotebookUserAction,
                retryable: false)
            : folder;

    /// <summary>What to do about a folder inside a notebook, open or closed.</summary>
    private const string InsideANotebookUserAction =
        "Choose a folder outside every notebook, open or closed (no folder on the way to it may hold a .onetoc2 file), and outside OneNoteMcp's own folders.";

    /// <summary>
    /// <paramref name="folder"/> (a parent folder) made canonical; a URL is <see cref="ErrorCode.NotSupported"/>,
    /// and a UNC, device or relative path, or (with <paramref name="mustExist"/>) a folder that doesn't exist, is <see cref="ErrorCode.InvalidArgument"/>. The message names what was checked, never the path.
    /// </summary>
    private static string CheckFolderArgument(string folder, string what, bool mustExist)
    {
        if (CloudNotebookCreate.IsUrl(folder))
        {
            throw UrlFolder();
        }

        var canonical = FilePathGate.Canonical(folder, out var refusal)
            ?? throw new OneNoteException(
                ErrorCode.InvalidArgument,
                $"{what} {RefusalPhrase(refusal)}, so no notebook was created.",
                userAction: "Choose a folder on this PC (C:\\…): not a network share, a mapped network drive or a device path.",
                retryable: false);
        if (mustExist && !Directory.Exists(canonical))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                $"{what} doesn't exist or isn't a folder, so no notebook was created.",
                userAction: "Choose an existing folder on this PC; the notebook is created in a new folder inside it.",
                retryable: false);
        }

        return canonical;
    }

    /// <summary>The new notebook's own folder: <paramref name="parent"/>\<paramref name="name"/>, canonical (links followed).</summary>
    private static string TargetFolder(string parent, string name) =>
        FilePathGate.Canonical(Path.Combine(parent, name), out var refusal)
            ?? throw new OneNoteException(
                ErrorCode.InvalidArgument,
                $"The new notebook's folder {RefusalPhrase(refusal)}, so no notebook was created.",
                userAction: "Choose a folder on this PC (C:\\…): not a network share, a mapped network drive or a device path.",
                retryable: false);

    private static string RefusalPhrase(FilePathRefusal refusal) => refusal switch
    {
        FilePathRefusal.Network => "is on a network share or a mapped network drive, or leads to one",
        FilePathRefusal.Device => "is a device path",
        FilePathRefusal.InvalidCharacters => "contains characters a Windows path can't hold",
        FilePathRefusal.TooManyLinks => "goes through too many links",
        _ => "isn't a fully qualified local path",
    };

    private static OneNoteException NoDialog() =>
        new(ErrorCode.NotSupported, "create_notebook needs the user to choose the notebook's location in a dialog, and this client can't show one, so nothing was created.", userAction: NoDialogUserAction, retryable: false);

    private static OneNoteException UrlFolder() =>
        new(ErrorCode.NotSupported, "A web address can't be given as the new notebook's folder, so nothing was created.", userAction: CloudNotebookCreate.UrlFolderUserAction, retryable: false);

    private static OneNoteException BadName(string noun, string problem) =>
        new(ErrorCode.InvalidArgument, $"The new {noun}'s name {problem}, so nothing was created.", userAction: NameUserAction, retryable: false);

    private static string Noun(HierarchyKind kind) => HierarchyRules.Noun(kind);

    private static OneNoteException NotAContainer(string parentId, string why) =>
        new(ErrorCode.ObjectNotFound, $"Object {parentId} {why}, so nothing was created.", userAction: NotAContainerUserAction);

    /// <summary>What a section or section-group create made: its ID, whether it already existed, and its warnings.</summary>
    private sealed record ParentCreated(string Id, bool Existed, IReadOnlyList<ToolWarning> Warnings);

    /// <summary>
    /// The <c>Create</c> class's steps for one section or section group (story 5.3). A section group whose name holds a
    /// <c>.</c> can't be made by <c>OpenHierarchy</c> (<c>0x80042018</c>, sitting 2026-11-15), so step 7 runs the recipe proven
    /// live on 2026-11-15 itself (Phill, 2026-12-06, #233 Q1 a): it creates the group under a stand-in name without the
    /// <c>.</c> (<see cref="SectionFileNames.GroupStandIn"/>, Q3), then renames it to the asked name with one
    /// <c>UpdateHierarchy</c>, as <c>rename_hierarchy_object</c> would, and reads it back. In a notebook stored on OneDrive,
    /// where that rename never reaches OneDrive, it is refused before COM with <see cref="ErrorCode.NotSupported"/>, as the
    /// rename is (Q2). Neither write is retried (AD-3), and the create has no journal entry (AD-7).
    /// </summary>
    private sealed class CreateInParent(IOneNoteGateway gateway, WriteAccess access, HierarchyKind kind, string parentId, string name) : WriteOperation<ParentCreated>
    {
        private HierarchyParent? parent;
        private string? existingId;
        private string notebookPath = string.Empty;
        private string? standIn;
        private string? createdId;

        public override OperationClass Class => OperationClass.Create;

        /// <summary>After the create, a failure names the new group, which kept the stand-in name (#233).</summary>
        public override string? FailureNote => createdId is { } id && standIn is not null
            ? $"Section group {id} was created, but with a name without the '.', which it keeps; don't call create_section_group again, but rename it with rename_hierarchy_object or delete it."
            : null;

        /// <summary>The name as OneNote shows it: a section's file name without <c>.one</c>.</summary>
        private string ShownName => kind == HierarchyKind.Section ? SectionFileNames.SectionName(name) : name;

        /// <summary>A section group whose name holds a <c>.</c>: made under a stand-in name, then renamed (#233).</summary>
        private bool Dotted => kind == HierarchyKind.SectionGroup && SectionFileNames.GroupPeriodProblem(name) is not null;

        public override Task AuthorizeAsync(CancellationToken ct)
        {
            // The name first, before settings or the notebook are read (AD-7 step 1).
            var problem = SectionFileNames.NameProblem(name);
            if (problem is null && kind == HierarchyKind.Section)
            {
                problem = SectionFileNames.Problem(SectionFileNames.ToSectionFileName(name));
            }

            if (problem is not null)
            {
                throw BadName(Noun(kind), problem);
            }

            return access.CheckContainerAsync(parentId, () => NotAContainer(parentId, "isn't inside a notebook"), ct);
        }

        public override async Task ReadAsync(CancellationToken ct)
        {
            var xml = await gateway.GetHierarchyAsync(parentId, HierarchyScope.Children, ct).ConfigureAwait(false);
            parent = XmlReads.Readable(() => HierarchyChildren.Read(xml), "GetHierarchy");
            if (!Dotted)
            {
                return;
            }

            // AD-7: the notebook's path says whether it is stored on OneDrive, where the rename half never reaches OneDrive.
            var node = XmlReads.Readable(() => HierarchyNode.Root(xml), "GetHierarchy");
            notebookPath = node.Kind switch
            {
                HierarchyKind.Notebook => node.Path,
                HierarchyKind.SectionGroup => (await new HierarchyWalk(gateway).OwningNotebookAsync(parentId, ct).ConfigureAwait(false))?.Path ?? string.Empty,
                _ => string.Empty,
            };
        }

        public override void Validate()
        {
            var node = parent ?? throw new InvalidOperationException("Validate runs after ReadAsync.");
            if (HierarchyRules.RecycleBinProblem(node.IsRecycleBin, node.InRecycleBin) is { } binned)
            {
                throw NotAContainer(parentId, binned);
            }

            if (node.Kind is not (HierarchyKind.Notebook or HierarchyKind.SectionGroup))
            {
                throw NotAContainer(parentId, "isn't a notebook or section group");
            }

            // Shared with story 5.4's rename (HierarchyRules): live children only, ignoring case.
            var named = HierarchyRules.Named(node, ShownName);
            if (named.FirstOrDefault(c => c.Kind == kind) is { } same)
            {
                existingId = same.Id;
                return;
            }

            if (named.FirstOrDefault() is { } child)
            {
                // Phill, 2026-11-13, 5.3 Q4: a section and a section group never share a name under one parent.
                throw new OneNoteException(
                    ErrorCode.InvalidArgument,
                    $"A {Noun(child.Kind)} with this name ({child.Id}) already exists under {parentId}, so no {Noun(kind)} was created.",
                    userAction: "Choose another name: a section and a section group can't share a name under one parent.",
                    retryable: false);
            }

            if (!Dotted)
            {
                return;
            }

            // Phill, 2026-12-06, #233 Q2: refused where rename_hierarchy_object refuses a section group.
            if (CloudNotebookCreate.IsUrl(notebookPath))
            {
                throw new OneNoteException(
                    ErrorCode.NotSupported,
                    $"The new section group's name contains a '.', which OneNote can't create a section group with, and {parentId} is in a notebook stored on OneDrive, where the rename that would give it the '.' never reaches OneDrive, so nothing was created.",
                    userAction: GroupPeriodUserAction,
                    retryable: false);
            }

            // Q3: the name without its '.', then " 2", " 3"… on a live sibling of either kind, ignoring case.
            standIn = SectionFileNames.GroupStandIn(name, candidate => HierarchyRules.Named(node, candidate).Count > 0)
                ?? throw new OneNoteException(ErrorCode.Internal, $"The server found no free name without the '.' to create the section group under {parentId} with, so nothing was created.");
        }

        public override async Task<ParentCreated> CallAsync(CancellationToken ct)
        {
            // An existing name makes no COM call (AD-7 Create).
            if (existingId is { } existing)
            {
                return new ParentCreated(existing, true, []);
            }

            if (kind == HierarchyKind.Section)
            {
                return new ParentCreated(await gateway.CreateSectionAsync(parentId, SectionFileNames.ToSectionFileName(name), ct).ConfigureAwait(false), false, []);
            }

            if (standIn is not { } first)
            {
                return new ParentCreated(await gateway.CreateSectionGroupAsync(parentId, name, ct).ConfigureAwait(false), false, []);
            }

            // #233: create under the stand-in, then rename to the asked name, as the recipe proven live on 2026-11-15.
            var id = await gateway.CreateSectionGroupAsync(parentId, first, ct).ConfigureAwait(false);
            createdId = id;
            try
            {
                var xml = HierarchyUpdate.Rename(HierarchyKind.SectionGroup, id, name);
                HierarchyWriteSteps.EnsureSchemaValid(xml);
                await gateway.UpdateHierarchyAsync(xml, ct).ConfigureAwait(false);
            }
            catch (OneNoteException ex)
            {
                // Never retryable: calling create_section_group again would make a second group under the next stand-in,
                // since alreadyExisted matches the asked name, not the stand-in (#233 review).
                throw new OneNoteException(ex.Code, WithNote(ex.Message), ex.ComHResult, ex, ex.OutcomeUnknown, StandInKeptUserAction, retryable: false, userActionCoversUnknownOutcome: true);
            }

            return new ParentCreated(id, false, []);
        }

        /// <summary>Between 7 and 8, for a dotted group only: re-reads it and adds <c>readBackDiffers</c> when its name isn't the one sent.</summary>
        public override async Task<ParentCreated> AfterCallAsync(ParentCreated result, CancellationToken ct)
        {
            if (result.Existed || standIn is null)
            {
                return result;
            }

            var xml = await gateway.GetHierarchyAsync(result.Id, HierarchyScope.Self, ct).ConfigureAwait(false);
            var after = XmlReads.Readable(() => HierarchyTarget.Read(xml), "GetHierarchy");
            return string.Equals(after.Name, name, StringComparison.Ordinal)
                ? result
                : result with
                {
                    Warnings = [new ToolWarning(
                        ToolWarnings.ReadBackDiffers,
                        $"Section group {result.Id} reads back with a name other than the one sent: OneNote changed or didn't apply it.",
                        "Read it with get_hierarchy (scope self) to see the name OneNote kept.")],
                };
        }

        /// <summary>The read-back threw: the group stands, with the warning <c>readBackFailed</c>.</summary>
        public override ParentCreated AfterCallFailed(ParentCreated result, Exception exception)
        {
            var why = exception switch
            {
                OneNoteException one => one.Code.ToString(),
                OperationCanceledException => "the write's deadline or a cancel",
                _ => exception.GetType().Name,
            };
            return result with
            {
                Warnings = [new ToolWarning(
                    ToolWarnings.ReadBackFailed,
                    $"Section group {result.Id} was created and renamed, but it couldn't be re-read afterwards ({why}), so the name OneNote kept wasn't checked.",
                    "Re-read it with get_hierarchy to check the change.")],
            };
        }
    }

    /// <summary>What a notebook create made: its ID, its read-back path (null when unread), and why it has no grant (null when granted).</summary>
    private sealed record NotebookCreated(string Id, string? Path, string? NotGranted);

    /// <summary>The <c>Create</c> class's steps for one notebook (story 5.3), with the auto-grant after the call.</summary>
    /// <param name="createParent">
    /// The folder to create, with any missing folders above it, when the user agreed to create it (Phill, 2026-12-06, story
    /// #255): created in step 4, under the lock, after every check and right before the notebook; null when it exists.
    /// </param>
    private sealed class CreateNotebook(CreateHierarchyUseCase owner, string target, string? createParent = null) : WriteOperation<NotebookCreated>
    {
        /// <summary>The sentence a step-7 failure adds (story 5.3): a notebook made this way has no grant yet.</summary>
        private const string NoGrantNote = "If a notebook was created, it has no write grant yet.";

        private HashSet<string>? openIds;
        private string? readBackPath;
        private IReadOnlyList<string> openPaths = [];
        private FolderState state;

        public override OperationClass Class => OperationClass.Create;

        public override string? FailureNote => NoGrantNote;

        public override Task AuthorizeAsync(CancellationToken ct)
        {
            // No grant: a new notebook gets one after the call. Settings must still be writable so it can be saved.
            owner.settings().EnsureWritable();
            return Task.CompletedTask;
        }

        public override async Task ReadAsync(CancellationToken ct)
        {
            var xml = await owner.gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, ct).ConfigureAwait(false);
            var open = OpenNotebooks.Find(xml);
            openIds = new HashSet<string>(open.Select(n => n.Id), StringComparer.Ordinal);
            openPaths = NotebookFolders.WithCanonical(open.SelectMany(n => NotebookFolderPath.OpenForms(n.Path, null)));
            state = NotebookFolders.State(target);
        }

        public override void Validate()
        {
            owner.CheckNotInOneDrive(target, "The new notebook's folder");
            if (openPaths.Any(p => NotebookFolders.Same(target, p)))
            {
                throw new OneNoteException(ErrorCode.FileExists, "The new notebook's folder is an open notebook's folder, so nothing was created.", userAction: FolderTakenUserAction, retryable: false);
            }

            if (openPaths.Any(p => NotebookFolders.Inside(target, p) || NotebookFolders.Inside(p, target)))
            {
                throw new OneNoteException(ErrorCode.InvalidArgument, "The new notebook's folder is inside an open notebook's folder, or holds one, so nothing was created.", userAction: FolderRefusedUserAction, retryable: false);
            }

            if (NotebookFolders.OwnFolders(owner.settings()).Any(f => NotebookFolders.Same(target, f) || NotebookFolders.Inside(target, f)))
            {
                throw new OneNoteException(ErrorCode.InvalidArgument, "The new notebook's folder is inside one of OneNoteMcp's own folders, so nothing was created.", userAction: FolderRefusedUserAction, retryable: false);
            }

            switch (state)
            {
                case FolderState.NotEmpty:
                case FolderState.File:
                    throw new OneNoteException(ErrorCode.FileExists, "The new notebook's folder already exists and isn't empty, so nothing was created.", userAction: FolderTakenUserAction, retryable: false);
                case FolderState.Unreadable:
                    throw new OneNoteException(ErrorCode.FileExists, "The new notebook's folder exists and couldn't be checked for files, so nothing was created.", userAction: FolderTakenUserAction, retryable: false);
            }

            if (createParent is not null)
            {
                try
                {
                    Directory.CreateDirectory(createParent);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    throw new OneNoteException(
                        ErrorCode.InvalidArgument,
                        $"The folder for the new notebook couldn't be created ({ex.GetType().Name}), so nothing was created.",
                        innerException: ex,
                        userAction: "Choose an existing folder, or one the user can create on this PC.",
                        retryable: false);
                }
            }
        }

        public override async Task<NotebookCreated> CallAsync(CancellationToken ct)
        {
            try
            {
                var id = await owner.gateway.CreateNotebookAsync(target, ct).ConfigureAwait(false);
                return new NotebookCreated(id, null, "the notebook wasn't read back.");
            }
            catch (OneNoteException ex) when (WritePipeline.IsAmbiguous(ex))
            {
                // The pipeline still decides outcomeUnknown (AD-9); the message says the grant isn't there.
                throw new OneNoteException(ex.Code, $"{ex.Message} {NoGrantNote}", ex.ComHResult, ex, ex.OutcomeUnknown, ex.UserAction, ex.Retryable, userActionCoversUnknownOutcome: ex.UserActionCoversUnknownOutcome);
            }
        }

        /// <summary>
        /// Between 7 and 8, under the write lock: read the notebook back and write its grant (AD-6 <c>grantedVia:
        /// created</c>) under the settings mutex, which <see cref="SettingsWriter"/> takes inside the write lock (AD-7).
        /// </summary>
        public override async Task<NotebookCreated> AfterCallAsync(NotebookCreated result, CancellationToken ct)
        {
            // At Children scope, so one read gives the path and whether the notebook already holds anything.
            var xml = await owner.gateway.GetHierarchyAsync(result.Id, HierarchyScope.Children, ct).ConfigureAwait(false);
            var node = XmlReads.Readable(() => HierarchyNode.Root(xml), "GetHierarchy");
            var contents = XmlReads.Readable(() => HierarchyChildren.Read(xml), "GetHierarchy");
            if (node.Kind != HierarchyKind.Notebook || node.Path.Length == 0)
            {
                return result with { NotGranted = "OneNote didn't report a notebook with a path for it." };
            }

            var key = GrantKeys.NotebookKey(node.Path);
            if (!GrantKeys.Comparer.Equals(key, GrantKeys.NotebookKey(target)))
            {
                // meta.path is only ever the folder the caller and the user chose (AD-9), so a path elsewhere isn't reported.
                return result with { NotGranted = "OneNote put it somewhere other than the folder the server checked." };
            }

            readBackPath = node.Path;
            var read = result with { Path = node.Path };

            if (openIds?.Contains(result.Id) == true)
            {
                return read with { NotGranted = "OneNote returned a notebook that was already open." };
            }

            if (contents.Children.Count > 0)
            {
                // Security review, Phill, 2026-11-13: only an empty notebook is surely new. The recycle bin and what is in
                // it don't count (HierarchyChildren skips them).
                return read with { NotGranted = "It already holds sections or section groups, so it may be an existing notebook OneNote opened rather than a new one." };
            }

            ct.ThrowIfCancellationRequested();
            owner.writer.SaveWriteGrant(new NotebookGrant(key, node.DisplayName, result.Id, Write: true, PermanentDelete: false, owner.clock.GetUtcNow(), GrantedVia.Created));
            return read with { NotGranted = null };
        }

        /// <summary>The read-back or the grant save failed (<see cref="ErrorCode.ComBusy"/>, IO, the deadline): the create stands, ungranted.</summary>
        public override NotebookCreated AfterCallFailed(NotebookCreated result, Exception exception) =>
            result with
            {
                Path = readBackPath,
                NotGranted = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{(readBackPath is null ? "it couldn't be read back" : "its grant couldn't be saved")} ({(exception is OneNoteException one ? one.Code.ToString() : exception.GetType().Name)})."),
            };

        private const string FolderTakenUserAction =
            "Choose a name or folder where nothing exists yet: a new notebook goes in a new or empty folder.";

        private const string FolderRefusedUserAction =
            "Choose a folder outside every open notebook and outside OneNoteMcp's own folders.";
    }
}
