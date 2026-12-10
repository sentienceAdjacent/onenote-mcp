using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// AD-6's approval lifecycle for the in-chat permission form: write and read grants (entry 12), and the one-call
/// approvals for permanent deletes, file paths and new-notebook folders and the removal of a grant (entry 13). The asker's failed call
/// gets or makes one pending request per (asking process, kind, target key); <c>request_permission</c> marks that the form
/// was asked for; the form, on the answerer's connection, fetches the request's words and answers it. An Allow re-checks
/// the target through OneNote before the settings lock and writes a lasting grant at once (write; read for some hours or
/// until revoked), or opens a <c>once</c> window bound to the asker (read). A Deny is a one-shot record the asker's next
/// retry uses; the retry after that makes a new request. Requests live 10 minutes. The answering side refuses a request
/// made by its own process. Only an asker reads approvals for access, and only its own; every process reads the live
/// form <c>once</c> windows for the landing refusals and <c>list_grants</c>.
/// </summary>
public sealed class PermissionRequests
{
    /// <summary>How long after <c>request_permission</c> a form that hasn't fetched the request counts as not shown.</summary>
    public static readonly TimeSpan FetchGrace = TimeSpan.FromSeconds(30);

    private readonly ApprovalsStore store;
    private readonly ProcessIdentity self;
    private readonly TimeProvider clock;
    private readonly IOneNoteGateway gateway;
    private readonly SettingsWriter writer;
    private readonly FormConnection connection;
    private readonly Func<FolderAnswerCheck, CancellationToken, Task>? folderCheck;
    private readonly ExportFolderApproval? exportFolders;

    /// <param name="store">The approvals store (AD-10).</param>
    /// <param name="self">This process, as requests record their asker.</param>
    /// <param name="clock">The clock every lifetime runs on.</param>
    /// <param name="gateway">Re-checks the target at answer time.</param>
    /// <param name="writer">Stores lasting grants at answer time.</param>
    /// <param name="connection">This process's role: only an asker reads approvals for access.</param>
    /// <param name="folderCheck">
    /// <c>create_notebook</c>'s location checks, run again when a folder request is answered (AD-6 Approval lifecycle);
    /// throws when the chosen place fails one. Without it a folder Allow is refused.
    /// </param>
    /// <param name="exportFolders">Checks and stores an export folder at answer time (#337); without it an export-folder Allow is refused.</param>
    public PermissionRequests(ApprovalsStore store, ProcessIdentity self, TimeProvider clock, IOneNoteGateway gateway, SettingsWriter writer, FormConnection connection, Func<FolderAnswerCheck, CancellationToken, Task>? folderCheck = null, ExportFolderApproval? exportFolders = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(connection);
        this.store = store;
        this.self = self;
        this.clock = clock;
        this.gateway = gateway;
        this.writer = writer;
        this.connection = connection;
        this.folderCheck = folderCheck;
        this.exportFolders = exportFolders;
    }

    /// <summary>How long a one-call approval (delete, files, folder) lasts after the answer (AD-6 Approval lifecycle).</summary>
    public static readonly TimeSpan OneCallWindow = TimeSpan.FromMinutes(5);

    public ProcessIdentity Self => self;

    // --- The asker ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The write grant's form route (AD-6): a Deny not yet used ends as a declined answer (and is used); a pending request
    /// for the same notebook is returned again; otherwise a new one is made.
    /// </summary>
    public GrantPromptResult AskWrite(WriteGrantQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        return Ask(PermissionKinds.Write, question.Key, now => new PermissionRequest
        {
            Id = NewId(),
            Kind = PermissionKinds.Write,
            Tool = tool,
            AskerPid = self.Pid,
            AskerStartUtc = self.StartUtc,
            Key = question.Key,
            NotebookKey = question.Key,
            NotebookId = question.NotebookId,
            NotebookName = question.NotebookName,
            NotebookPath = question.NotebookPath,
            MadeAt = now,
        });
    }

    /// <summary>The read grant's form route (AD-21), as <see cref="AskWrite"/>.</summary>
    public GrantPromptResult AskRead(GrantQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        return Ask(PermissionKinds.Read, question.Key, now => new PermissionRequest
        {
            Id = NewId(),
            Kind = PermissionKinds.Read,
            Tool = tool,
            AskerPid = self.Pid,
            AskerStartUtc = self.StartUtc,
            Key = question.Key,
            NotebookKey = GrantKeys.NotebookKey(question.NotebookPath),
            NotebookName = question.NotebookName,
            SectionId = question.SectionId,
            SectionName = question.SectionName,
            SectionGroups = question.SectionGroups,
            OnceMinutes = question.OnceMinutes,
            MadeAt = now,
        });
    }

    /// <summary>
    /// The permanent-delete confirmation's form route (AD-6): an approval for this object, made by this tool, whose shown name
    /// still equals the one shown now, is used once and accepted with the expected text; one that no longer matches is
    /// dropped and the user is asked again. A Deny ends as a refusal. One click: nothing is typed (changed 2026-12-06).
    /// </summary>
    public GrantPromptResult AskDelete(PermanentDeleteQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (question.NotebookKey.Length == 0 || question.ObjectId.Length == 0)
        {
            return GrantPromptResult.Unsupported;
        }

        var (result, _) = AskOneCall(
            PermissionKinds.Delete,
            question.ObjectId,
            r => string.Equals(r.Tool, tool, StringComparison.Ordinal) && string.Equals(r.ObjectName, question.ObjectName, StringComparison.Ordinal),
            now => new PermissionRequest
            {
                Id = NewId(),
                Kind = PermissionKinds.Delete,
                Tool = tool,
                AskerPid = self.Pid,
                AskerStartUtc = self.StartUtc,
                Key = question.ObjectId,
                NotebookKey = question.NotebookKey,
                NotebookName = question.NotebookName,
                NotebookPath = question.NotebookPath,
                ObjectId = question.ObjectId,
                ObjectKind = question.Kind,
                ObjectName = question.ObjectName,
                SectionName = question.SectionName,
                PageCount = question.PageCount,
                LastModified = question.LastModified,
                MadeAt = now,
            });
        return result;
    }

    /// <summary>
    /// The file-path form route (AD-7 user-gated file paths): one request per page and set of paths and link targets, so an
    /// approval matches only the same page with the same sets, whatever their order or case.
    /// </summary>
    public GrantPromptResult AskFiles(FilePathQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (question.NotebookKey.Length == 0)
        {
            return GrantPromptResult.Unsupported;
        }

        var paths = Sorted(question.Paths);
        var links = Sorted(question.Links ?? []);
        var key = string.Join("\n", [question.PageId, .. paths, "|", .. links]);
        return AskOneCall(PermissionKinds.Files, key, _ => true, now => new PermissionRequest
        {
            Id = NewId(),
            Kind = PermissionKinds.Files,
            Tool = tool,
            AskerPid = self.Pid,
            AskerStartUtc = self.StartUtc,
            Key = key,
            NotebookKey = question.NotebookKey,
            PageId = question.PageId,
            Paths = question.Paths,
            Links = question.Links ?? [],
            MadeAt = now,
        }).Result;
    }

    /// <summary>
    /// The new-notebook folder's form route (AD-7 <c>Create</c>): one request per notebook name and <c>folder</c> argument.
    /// An approval matches only while the OneDrive folders offered now are the ones the form offered (its answer may be an
    /// index into them); the caller then runs every folder check again on the place chosen.
    /// </summary>
    public NotebookLocationResult AskFolder(NotebookLocationQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        var key = question.NotebookName + "\n" + (question.ProposedFolder ?? string.Empty);
        var (result, approval) = AskOneCall(
            PermissionKinds.Folder,
            key,
            r => (r.OneDriveLabels ?? []).SequenceEqual(question.OneDriveFolders, StringComparer.Ordinal),
            now => new PermissionRequest
            {
                Id = NewId(),
                Kind = PermissionKinds.Folder,
                Tool = tool,
                AskerPid = self.Pid,
                AskerStartUtc = self.StartUtc,
                Key = key,
                NotebookName = DialogText.Shown(question.NotebookName, out _),
                Folder = question.ProposedFolder,
                Prefill = question.Folder,
                OneDriveLabels = question.OneDriveFolders,
                MadeAt = now,
            });
        return result.Status switch
        {
            GrantPromptStatus.Accepted when approval is not null => approval.Location == NotebookLocations.Local
                ? new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, approval.ChosenFolder, CreateFolder: approval.CreateFolder)
                : new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.OneDrive, OneDriveFolder: approval.OneDriveIndex),
            GrantPromptStatus.Pending => new NotebookLocationResult(GrantPromptStatus.Pending, PermissionRequestId: result.PermissionRequestId, FormNotShown: result.FormNotShown),
            GrantPromptStatus.Declined => new NotebookLocationResult(GrantPromptStatus.Declined, InForm: true),
            _ => NotebookLocationResult.Unsupported,
        };
    }

    /// <summary>
    /// The export folder's form route (#337; AD-6, AD-11): lasting, like a write grant. A Deny not yet used ends as a declined
    /// answer (and is used); a pending request for the same canonical folder is returned again; otherwise a new one is made.
    /// The answer adds the folder to the export roots, so a retry after an Allow needs no approval from here.
    /// </summary>
    public GrantPromptResult AskExportFolder(ExportFolderQuestion question, string tool)
    {
        ArgumentNullException.ThrowIfNull(question);
        return Ask(PermissionKinds.ExportFolder, question.Folder, now => new PermissionRequest
        {
            Id = NewId(),
            Kind = PermissionKinds.ExportFolder,
            Tool = tool,
            AskerPid = self.Pid,
            AskerStartUtc = self.StartUtc,
            Key = question.Folder,
            PlainFolder = question.PlainFolder,
            KnownFolder = question.KnownName,
            Synced = question.Synced,
            Removable = question.Removable,
            MadeAt = now,
        });
    }

    private static List<string> Sorted(IEnumerable<string> items) => [.. items.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The get-or-make of a one-call kind, in one read-modify-write: a Deny not yet used ends as a declined answer (and is
    /// used); a live, unused approval is used, and accepted when it still matches, else dropped; a pending request is
    /// returned again; otherwise a new one is made.
    /// </summary>
    private (GrantPromptResult Result, PermissionRequest? Approval) AskOneCall(string kind, string key, Func<PermissionRequest, bool> matches, Func<DateTimeOffset, PermissionRequest> make) =>
        store.Update((list, now) =>
        {
            var own = list.Where(r => r.MadeBy(self) && r.Kind == kind && GrantKeys.Comparer.Equals(r.Key, key)).ToList();
            if (own.FirstOrDefault(r => r.Answer == PermissionAnswers.Deny && !r.Consumed) is { } denied)
            {
                list[list.IndexOf(denied)] = denied with { Consumed = true };
                return (new GrantPromptResult(GrantPromptStatus.Declined, InForm: true), (PermissionRequest?)null);
            }

            foreach (var approved in own.Where(r => r.Answer == PermissionAnswers.Allow && !r.Consumed && r.WindowEndsAt is { } end && now < end))
            {
                list[list.IndexOf(approved)] = approved with { Consumed = true };
                if (matches(approved))
                {
                    return (new GrantPromptResult(GrantPromptStatus.Accepted), approved);
                }
            }

            if (own.FirstOrDefault(r => r.IsAnswerable(now)) is { } pending)
            {
                var notShown = pending.FormAskedAt is { } asked && pending.FetchedAt is null && now - asked >= FetchGrace;
                return (new GrantPromptResult(GrantPromptStatus.Pending, PermissionRequestId: pending.Id, FormNotShown: notShown), null);
            }

            var made = make(now);
            list.Add(made);
            return (new GrantPromptResult(GrantPromptStatus.Pending, PermissionRequestId: made.Id), null);
        });

    // --- Removing a permission (AD-6) -------------------------------------------------------------------------------------

    /// <summary>
    /// <c>request_permission</c> with <c>kind: revoke</c>: makes, or returns again, this process's pending request to remove
    /// the grant <paramref name="grantKind"/> at <paramref name="grantKey"/>, as <c>list_grants</c> shows it. The grant must
    /// exist now; an invalid or newer <c>settings.json</c> is refused (AD-6 Limits: the CLI revoke stays the way out there).
    /// Returns the request with no names (the model sees it); the form was asked for by this call.
    /// </summary>
    public PermissionRequestView RequestRevoke(string grantKind, string grantKey)
    {
        var grant = FindGrant(grantKind, grantKey, clock.GetUtcNow());
        var key = RevokeKey(grantKind, grant.Key);
        return store.Update((list, now) =>
        {
            if (list.FirstOrDefault(r => r.MadeBy(self) && r.Kind == PermissionKinds.Revoke && GrantKeys.Comparer.Equals(r.Key, key) && r.IsAnswerable(now)) is { } pending)
            {
                return Bare(pending);
            }

            var made = new PermissionRequest
            {
                Id = NewId(),
                Kind = PermissionKinds.Revoke,
                Tool = FormRoute.RequestPermission,
                AskerPid = self.Pid,
                AskerStartUtc = self.StartUtc,
                Key = key,
                GrantKind = grantKind,
                NotebookKey = grant.Key,
                NotebookName = DialogText.Shown(grant.Name, out _),
                NotebookPath = DialogText.Shown(grant.Key, out _, DialogText.MaxPathLength),
                MadeAt = now,
                FormAskedAt = now,
            };
            list.Add(made);
            return Bare(made);
        });
    }

    /// <summary>
    /// <c>request_permission</c> with <c>kind: revoke</c> on the answerer (the form's own connection, where the host may look
    /// the form's tool up): it makes no request, which only another process could answer, but returns the newest pending
    /// revoke request for that grant made by another process, with no names; none is <see cref="ErrorCode.ObjectNotFound"/>.
    /// </summary>
    public PermissionRequestView FindRevoke(string grantKind, string grantKey)
    {
        ArgumentNullException.ThrowIfNull(grantKind);
        ArgumentNullException.ThrowIfNull(grantKey);
        var key = RevokeKey(grantKind, grantKey);
        var now = clock.GetUtcNow();
        return store.Read()
            .Where(r => r.Kind == PermissionKinds.Revoke && GrantKeys.Comparer.Equals(r.Key, key) && r.IsAnswerable(now) && !r.MadeBy(self))
            .OrderByDescending(r => r.MadeAt)
            .Select(Bare)
            .FirstOrDefault() ?? throw Unknown();
    }

    /// <summary>The kinds of grant a revoke names, as <c>list_grants</c> shows them.</summary>
    public static IReadOnlyList<string> RevokableKinds { get; } = ["writeNotebook", "permanentDeleteNotebook", "readSection", ExportFolderKind];

    /// <summary>The kind of an export folder's grant (#337), as <c>list_grants</c> shows it.</summary>
    public const string ExportFolderKind = "exportFolder";

    private static string RevokeKey(string grantKind, string grantKey) => grantKind + "\n" + grantKey;

    /// <summary>The stored grant (or, for a read, a live form <c>once</c> window) of that kind at that key: its stored key and name.</summary>
    private (string Key, string Name) FindGrant(string grantKind, string grantKey, DateTimeOffset now)
    {
        if (!RevokableKinds.Contains(grantKind, StringComparer.Ordinal))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "grantKind must be writeNotebook, permanentDeleteNotebook, readSection or exportFolder, as list_grants shows it.", retryable: false);
        }

        var snapshot = writer.Store.Read();
        if (snapshot.Status is SettingsStatus.Invalid or SettingsStatus.NewerSchema)
        {
            snapshot.EnsureWritable();
        }

        (string Key, string Name)? found = grantKind switch
        {
            "writeNotebook" => snapshot.NotebookEntries.Where(g => g.Write && GrantKeys.Comparer.Equals(g.Key, grantKey)).Select(g => (g.Key, g.Name)).FirstOrDefault(),
            "permanentDeleteNotebook" => snapshot.NotebookEntries.Where(g => g.Write && g.PermanentDelete && GrantKeys.Comparer.Equals(g.Key, grantKey)).Select(g => (g.Key, g.Name)).FirstOrDefault(),

            // #337: only a folder approved from the chat and still an export root; the roots the user wrote are theirs to remove.
            ExportFolderKind => snapshot.ExportRoots.ChatFolders.Where(r => ExportFolders.SameFolder(r.Folder, grantKey)).Select(r => (r.Folder, string.Empty)).FirstOrDefault(),
            _ => snapshot.ProtectedSectionEntries.Where(g => GrantKeys.Comparer.Equals(g.Key, grantKey)).Select(g => (g.Key, g.Name))
                .Concat(AllOnceWindows(now).Where(g => GrantKeys.Comparer.Equals(g.Key, grantKey)).Select(g => (g.Key, g.Name)))
                .FirstOrDefault(),
        };
        return found is { Key.Length: > 0 } hit
            ? hit
            : throw new OneNoteException(
                ErrorCode.ObjectNotFound,
                "There is no grant of that kind at that key, so there is nothing to remove.",
                userAction: "Call list_grants and pass a row's kind as grantKind and its key as grantKey.",
                retryable: false);
    }

    private GrantPromptResult Ask(string kind, string key, Func<DateTimeOffset, PermissionRequest> make)
    {
        if (key.Length == 0)
        {
            return GrantPromptResult.Unsupported;
        }

        return store.Update((list, now) =>
        {
            var own = list.Where(r => r.MadeBy(self) && r.Kind == kind && GrantKeys.Comparer.Equals(r.Key, key)).ToList();
            if (own.FirstOrDefault(r => r.Answer == PermissionAnswers.Deny && !r.Consumed) is { } denied)
            {
                list[list.IndexOf(denied)] = denied with { Consumed = true };
                return new GrantPromptResult(GrantPromptStatus.Declined, InForm: true);
            }

            if (own.FirstOrDefault(r => r.IsAnswerable(now)) is { } pending)
            {
                var notShown = pending.FormAskedAt is { } asked && pending.FetchedAt is null && now - asked >= FetchGrace;
                return new GrantPromptResult(GrantPromptStatus.Pending, PermissionRequestId: pending.Id, FormNotShown: notShown);
            }

            var made = make(now);
            list.Add(made);
            return new GrantPromptResult(GrantPromptStatus.Pending, PermissionRequestId: made.Id);
        });
    }

    /// <summary>
    /// This process's form <c>once</c> windows open at <paramref name="now"/>, as read grants: only when this process is an
    /// asker, and only windows bound to it. Each window's <see cref="ProtectedSectionGrant.GrantedAt"/> is the answer's time.
    /// </summary>
    public IReadOnlyList<ProtectedSectionGrant> OwnOnceWindows(DateTimeOffset now) =>
        connection.Role == ConnectionRole.Asker ? Windows(now, own: true) : [];

    /// <summary>Every process's form <c>once</c> windows open at <paramref name="now"/>, for the landing refusals and <c>list_grants</c>.</summary>
    public IReadOnlyList<ProtectedSectionGrant> AllOnceWindows(DateTimeOffset now) => Windows(now, own: false);

    private List<ProtectedSectionGrant> Windows(DateTimeOffset now, bool own) =>
    [
        .. store.Read()
            .Where(r => r.Kind == PermissionKinds.Read && r.Answer == PermissionAnswers.Allow && r.WindowEndsAt is { } end && now < end && r.AnsweredAt is not null)
            .Where(r => !own || r.MadeBy(self))
            .Select(r => new ProtectedSectionGrant(r.Key, r.SectionName ?? string.Empty, r.NotebookKey, r.SectionId ?? string.Empty, r.AnsweredAt!.Value, GrantedVia.Elicitation, r.WindowEndsAt, GrantedVia.FormPrompt)),
    ];

    // --- request_permission -----------------------------------------------------------------------------------------

    /// <summary>
    /// <c>request_permission</c> for <paramref name="id"/>: records that the form was asked for, the first time, and returns
    /// the request's state, with no names (the model sees it). On the asker the request must be this process's own.
    /// </summary>
    public PermissionRequestView Render(string id, ConnectionRole role)
    {
        ArgumentNullException.ThrowIfNull(id);
        return store.Update((list, now) =>
        {
            var found = Find(list, id);
            if (role == ConnectionRole.Asker && !found.MadeBy(self))
            {
                throw Unknown();
            }

            if (found.FormAskedAt is null && found.Pending)
            {
                list[list.IndexOf(found)] = found with { FormAskedAt = now };
            }

            return Bare(found);
        });
    }

    // --- The answerer -----------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>get_permission_request</c>: the request's words for the form, recording the first fetch. A request made by this
    /// process is refused.
    /// </summary>
    public PermissionRequestView Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return store.Update((list, now) =>
        {
            var found = Find(list, id);
            RefuseOwn(found);
            if (found.FetchedAt is null)
            {
                var fetched = found with { FetchedAt = now };
                list[list.IndexOf(found)] = fetched;
                found = fetched;
            }

            return Words(found);
        });
    }

    /// <summary>
    /// <c>get_permission_request</c> by grant (Phill, 2026-12-06, decision 2): the newest pending revoke request for the grant
    /// <paramref name="grantKind"/> at <paramref name="grantKey"/>, made by another process, for a form whose host didn't
    /// pass the request's ID. Records the first fetch, as <see cref="Get"/> does.
    /// </summary>
    public PermissionRequestView GetByGrant(string grantKind, string grantKey)
    {
        ArgumentNullException.ThrowIfNull(grantKind);
        ArgumentNullException.ThrowIfNull(grantKey);
        var key = RevokeKey(grantKind, grantKey);
        return store.Update((list, now) =>
        {
            var found = list
                .Where(r => r.Kind == PermissionKinds.Revoke && GrantKeys.Comparer.Equals(r.Key, key) && r.IsAnswerable(now) && !r.MadeBy(self))
                .OrderByDescending(r => r.MadeAt)
                .FirstOrDefault() ?? throw Unknown();
            if (found.FetchedAt is null)
            {
                var fetched = found with { FetchedAt = now };
                list[list.IndexOf(found)] = fetched;
                found = fetched;
            }

            return Words(found);
        });
    }

    /// <summary>
    /// <c>answer_permission</c>: applies the user's Allow or Deny, as <see cref="AnswerAsync(string, PermissionAnswer, CancellationToken)"/>, with no
    /// folder.
    /// </summary>
    public Task<PermissionRequestView> AnswerAsync(string id, bool allow, string? lifetime, CancellationToken ct) =>
        AnswerAsync(id, new PermissionAnswer(allow, lifetime), ct);

    /// <summary>
    /// <c>answer_permission</c>: applies the user's Allow or Deny. An Allow first re-checks, outside the lock, per kind (AD-6
    /// Approval lifecycle): the notebook or section still open at the request's key (write, read, delete, files), a delete's
    /// object still named as shown, the folder checks and the offered OneDrive list (folder), the grant still there (revoke).
    /// A COM failure there, or a settings file that can't be written, refuses the answer and leaves the request pending. A
    /// read Allow needs a lifetime the form offers; a delete Allow is one click (changed 2026-12-06, superseding decision 1);
    /// a folder Allow carries the place chosen. Returns the request as answered.
    /// </summary>
    public async Task<PermissionRequestView> AnswerAsync(string id, PermissionAnswer answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(answer);
        var allow = answer.Allow;
        var seen = Find([.. store.Read()], id);
        RefuseOwn(seen);
        RefuseAnswered(seen, clock.GetUtcNow());

        (ReadGrantLifetime Lifetime, int? Hours)? chosen = null;
        string? liveName = null;
        string? liveId = null;
        (string Location, string? Folder, int? Index)? place = null;
        string? openNotebooks = null;
        if (allow)
        {
            switch (seen.Kind)
            {
                case PermissionKinds.Read:
                    chosen = PermissionWords.ParseLifetime(answer.Lifetime)
                        ?? throw new OneNoteException(ErrorCode.InvalidArgument, "answer_permission needs a lifetime the form offers for a read request.", retryable: false);
                    (liveName, liveId) = await OpenAtKeyAsync(seen, ct).ConfigureAwait(false);
                    break;
                case PermissionKinds.Write:
                    // AD-6: the target must still be open at the same key. Through OneNote, before the settings lock is taken.
                    (liveName, liveId) = await OpenAtKeyAsync(seen, ct).ConfigureAwait(false);
                    break;
                case PermissionKinds.Delete:
                    await DeleteStillAsShownAsync(seen, ct).ConfigureAwait(false);
                    break;
                case PermissionKinds.Files:
                    await InSameNotebookAsync(seen.PageId ?? string.Empty, seen.NotebookKey, ct).ConfigureAwait(false);
                    break;
                case PermissionKinds.Folder:
                    place = ChosenPlace(seen, answer);
                    var check = folderCheck ?? throw new OneNoteException(ErrorCode.Internal, "This server can't check a new notebook's folder, so nothing was allowed.", retryable: false);
                    try
                    {
                        await check(
                            new FolderAnswerCheck(
                                seen.NotebookName,
                                place.Value.Location == NotebookLocations.Local ? NotebookLocation.Local : NotebookLocation.OneDrive,
                                place.Value.Folder,
                                place.Value.Index,
                                seen.OneDriveLabels ?? [],
                                answer.CreateFolder),
                            ct).ConfigureAwait(false);
                    }
                    catch (MissingFolderException missing)
                    {
                        // Phill, 2026-12-06 (story #255): nothing is recorded; the form shows the full path and asks whether
                        // to create it, and a yes answers again with createFolder.
                        return MissingFolderView(seen, missing);
                    }

                    break;
                case PermissionKinds.Revoke:
                    FindGrant(seen.GrantKind ?? string.Empty, seen.NotebookKey, clock.GetUtcNow());
                    break;
                case PermissionKinds.ExportFolder:
                    // #337, Fable F5: OneNote's open notebooks, read before any lock; a failure refuses the answer. The folder's
                    // checks run inside the settings lock, below.
                    var approval = exportFolders ?? throw new OneNoteException(ErrorCode.Internal, "This server can't check an export folder, so nothing was allowed.", retryable: false);
                    openNotebooks = await approval.OpenNotebooksAsync(ct).ConfigureAwait(false);
                    approval.Check(ExportCandidate(seen), writer.Store.Read(), openNotebooks);
                    break;
            }
        }

        return store.Update((list, now) =>
        {
            var found = Find(list, id);
            RefuseOwn(found);
            RefuseAnswered(found, now);
            var answered = found with { Answer = allow ? PermissionAnswers.Allow : PermissionAnswers.Deny, AnsweredAt = now };
            if (allow)
            {
                switch (found.Kind)
                {
                    case PermissionKinds.Write:
                        writer.SaveWriteGrant(new NotebookGrant(found.Key, liveName!, liveId!, Write: true, PermanentDelete: false, now, GrantedVia.Elicitation, GrantedVia.FormPrompt));
                        break;
                    case PermissionKinds.Read when chosen is { } read:
                        answered = answered with { Lifetime = ReadGrantLifetimes.Name(read.Lifetime), Hours = read.Hours };
                        if (read.Lifetime == ReadGrantLifetime.Once)
                        {
                            // AD-6: an invalid or newer settings.json refuses the answer, as for the lasting kinds. The window is the
                            // one the form offered (the asker's readGrants.onceMinutes when it asked), from the answer.
                            var snapshot = writer.Store.Read();
                            if (snapshot.Status is SettingsStatus.Invalid or SettingsStatus.NewerSchema)
                            {
                                snapshot.EnsureWritable();
                            }

                            var minutes = found.OnceMinutes ?? snapshot.ReadGrants.OnceMinutes;
                            answered = answered with { WindowEndsAt = now + TimeSpan.FromMinutes(minutes) };
                        }
                        else
                        {
                            writer.SaveReadGrant(new ProtectedSectionGrant(
                                found.Key,
                                liveName!,
                                found.NotebookKey,
                                liveId!,
                                now,
                                GrantedVia.Elicitation,
                                read.Lifetime == ReadGrantLifetime.Hours ? now.AddHours(read.Hours!.Value) : null,
                                GrantedVia.FormPrompt));
                        }

                        break;
                    case PermissionKinds.Delete or PermissionKinds.Files:
                        answered = answered with { WindowEndsAt = now + OneCallWindow };
                        break;
                    case PermissionKinds.Folder when place is { } chosenPlace:
                        answered = answered with { WindowEndsAt = now + OneCallWindow, Location = chosenPlace.Location, ChosenFolder = chosenPlace.Folder, OneDriveIndex = chosenPlace.Index, CreateFolder = answer.CreateFolder && chosenPlace.Location == NotebookLocations.Local };
                        break;
                    case PermissionKinds.Revoke:
                        Revoke(list, found, now);
                        break;
                    case PermissionKinds.ExportFolder when exportFolders is not null && openNotebooks is not null:
                        exportFolders.Commit(ExportCandidate(found), openNotebooks, GrantedVia.FormPrompt);
                        break;
                }
            }

            list[list.IndexOf(found)] = answered;
            return Words(answered);
        });
    }

    /// <summary>
    /// Removes the grant a revoke request names, under the settings lock, as <c>grant --revoke</c> would (AD-6), after checking
    /// again that the file is writable and the grant there. A read revoke also ends every live form <c>once</c> window at that
    /// key (decision 3).
    /// </summary>
    private void Revoke(List<PermissionRequest> list, PermissionRequest request, DateTimeOffset now)
    {
        var kind = request.GrantKind ?? string.Empty;
        var key = request.NotebookKey;
        FindGrant(kind, key, now);
        var removed = kind switch
        {
            "writeNotebook" => writer.RevokeWriteGrant(key),
            "permanentDeleteNotebook" => writer.RevokePermanentDeleteGrant(key),
            ExportFolderKind => writer.RevokeExportRoot(key, now),
            _ => writer.RevokeReadGrant(key),
        };
        if (kind == "readSection")
        {
            foreach (var window in list.Where(r => r.Kind == PermissionKinds.Read && r.Answer == PermissionAnswers.Allow && r.WindowEndsAt is { } end && now < end && GrantKeys.Comparer.Equals(r.Key, key)).ToList())
            {
                list[list.IndexOf(window)] = window with { WindowEndsAt = now };
                removed++;
            }
        }

        if (removed == 0)
        {
            throw new OneNoteException(ErrorCode.ObjectNotFound, "That grant is already gone, so there was nothing to remove.", userAction: "Nothing to do.", retryable: false);
        }
    }

    /// <summary>An export-folder request's folder, as the checks take it; the canonical folder stands for the caller's path.</summary>
    private static ExportFolderCandidate ExportCandidate(PermissionRequest request) => new(request.Key, request.Key, request.PlainFolder ?? request.Key);

    /// <summary>A folder answer's place: <c>local</c> with a folder, or the index of a OneDrive folder the form offered.</summary>
    private static (string Location, string? Folder, int? Index) ChosenPlace(PermissionRequest request, PermissionAnswer answer)
    {
        if (answer.Location == NotebookLocations.Local)
        {
            return string.IsNullOrWhiteSpace(answer.Folder)
                ? throw new OneNoteException(ErrorCode.InvalidArgument, "Enter a folder on this PC for the new notebook.", retryable: false)
                : (NotebookLocations.Local, answer.Folder, null);
        }

        var offered = request.OneDriveLabels ?? [];
        for (var i = 0; i < offered.Count; i++)
        {
            if (answer.Location == NotebookLocations.OneDriveFolder(i))
            {
                return (answer.Location, null, i);
            }
        }

        throw new OneNoteException(ErrorCode.InvalidArgument, "The location chosen isn't one the form offered.", retryable: false);
    }

    /// <summary>A delete request's object: still there, still named as shown, still in a notebook open at the same key.</summary>
    private async Task DeleteStillAsShownAsync(PermissionRequest request, CancellationToken ct)
    {
        var objectId = request.ObjectId ?? string.Empty;
        var xml = await gateway.GetHierarchyAsync(objectId, HierarchyScope.Self, ct).ConfigureAwait(false);
        var found = XmlReads.Readable(() => HierarchyTarget.Read(xml), $"GetHierarchy({objectId})");
        if (!string.Equals(DialogText.Shown(found.Name, out _), request.ObjectName, StringComparison.Ordinal))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                "Its name changed since Claude asked, so nothing was allowed.",
                userAction: "Choose Cancel; if Claude still needs it, its retry asks again with the new name.",
                retryable: false);
        }

        await InSameNotebookAsync(objectId, request.NotebookKey, ct).ConfigureAwait(false);
    }

    /// <summary>Refuses unless <paramref name="objectId"/>'s notebook is open at <paramref name="notebookKey"/> (AD-6 Notebook resolution).</summary>
    private async Task InSameNotebookAsync(string objectId, string notebookKey, CancellationToken ct)
    {
        var notebook = await new HierarchyWalk(gateway).OwningNotebookAsync(objectId, ct).ConfigureAwait(false);
        if (notebook is null || notebook.Path.Length == 0 || !GrantKeys.Comparer.Equals(GrantKeys.NotebookKey(notebook.Path), notebookKey))
        {
            throw NotOpen("Its notebook isn't open in OneNote at the same place any more, so nothing was allowed.");
        }
    }

    /// <summary>The name and ID of the notebook (write) or section (read) open at the request's key now; refused when none is.</summary>
    private async Task<(string Name, string Id)> OpenAtKeyAsync(PermissionRequest request, CancellationToken ct)
    {
        var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Sections, ct).ConfigureAwait(false);
        if (request.Kind == PermissionKinds.Write)
        {
            var notebook = OpenNotebooks.Find(xml).FirstOrDefault(n => n.Key.Length > 0 && GrantKeys.Comparer.Equals(n.Key, request.Key));
            return notebook is not null
                ? (notebook.DisplayName, notebook.Id)
                : throw NotOpen("The notebook isn't open in OneNote at the same place any more, so nothing was granted.");
        }

        var section = XmlReads.Readable(() => NotebookSections.Find(xml), "GetHierarchy")
            .FirstOrDefault(s => s.Path.Length > 0 && GrantKeys.Comparer.Equals(GrantKeys.SectionKey(s.Path), request.Key));
        return section is not null
            ? (section.Name, section.Id)
            : throw NotOpen("The section isn't open in OneNote at the same place any more, so nothing was granted.");
    }

    private static OneNoteException NotOpen(string message) =>
        new(ErrorCode.ObjectNotFound, message, userAction: "Open it in OneNote and answer again, or let the request expire.", retryable: true);

    private static PermissionRequest Find(List<PermissionRequest> list, string id) =>
        list.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal)) ?? throw Unknown();

    private static OneNoteException Unknown() => new(
        ErrorCode.ObjectNotFound,
        "There is no live permission request with this ID: it expired, was never made, or was made in another conversation.",
        userAction: "Retry the original call; if it still needs permission, it returns a new permissionRequestId.",
        retryable: false);

    private void RefuseOwn(PermissionRequest request)
    {
        if (request.MadeBy(self))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                "This permission request was made by this connection, so it can't be answered here: only the permission form can answer it.",
                retryable: false);
        }
    }

    private static void RefuseAnswered(PermissionRequest request, DateTimeOffset now)
    {
        if (!request.Pending)
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "This permission request was already answered.", userAction: "Nothing to do: the answer stands.", retryable: false);
        }

        if (!request.IsAnswerable(now))
        {
            throw new OneNoteException(ErrorCode.ObjectNotFound, "This permission request expired, so it can't be answered.", userAction: "Ask Claude to retry the original call; it makes a new request.", retryable: false);
        }
    }

    private static string NewId() => System.Security.Cryptography.RandomNumberGenerator.GetHexString(16, lowercase: true);

    private static string Status(PermissionRequest request) => request.Answer switch
    {
        PermissionAnswers.Allow => "allowed",
        PermissionAnswers.Deny => "denied",
        _ => "pending",
    };

    /// <summary>The request's state without names, for the model's connection (AD-9).</summary>
    private static PermissionRequestView Bare(PermissionRequest request) =>
        new(request.Id, request.Kind, Status(request), ExpiresAt: SettingsWriter.Format(request.MadeAt + ApprovalsStore.RequestLife));

    /// <summary>
    /// A folder request whose chosen local folder doesn't exist yet (Phill, 2026-12-06, story #255): the request, still
    /// pending, with the question whether to create it, the full path that would be created and the notebook's folder in it,
    /// and the buttons "Create folder and notebook" and "Cancel". For the form's connection only.
    /// </summary>
    private static PermissionRequestView MissingFolderView(PermissionRequest request, MissingFolderException missing) =>
        Words(request) with
        {
            Title = "Create the missing folder?",
            Message = PermissionWords.MissingFolder(new MissingFolderQuestion(request.NotebookName, missing.Folder, missing.NotebookFolder), "Create folder and notebook", "Cancel"),
            MissingFolder = missing.Folder,
            NotebookFolder = missing.NotebookFolder,
            AllowLabel = "Create folder and notebook",
            DenyLabel = "Cancel",
        };

    /// <summary>
    /// The request with the words the form shows (the dialog's, with the form's buttons), for the form's connection only.
    /// Each kind's buttons follow the change proposal's sketch (decision 4).
    /// </summary>
    private static PermissionRequestView Words(PermissionRequest request)
    {
        var bare = Bare(request) with { Tool = request.Tool, NotebookName = request.NotebookName };
        switch (request.Kind)
        {
            case PermissionKinds.Write:
                var question = new WriteGrantQuestion(request.NotebookId ?? string.Empty, request.NotebookName, request.NotebookPath, request.Key);
                return bare with
                {
                    Title = "Allow Claude to write to this OneNote notebook?",
                    Message = PermissionWords.Write(question, "Deny", form: true),
                    NotebookPath = request.NotebookPath,
                    AllowLabel = "Allow",
                    DenyLabel = "Deny",
                };

            case PermissionKinds.Delete:
                var delete = new PermanentDeleteQuestion(
                    request.ObjectId ?? string.Empty,
                    request.ObjectKind ?? string.Empty,
                    request.ObjectName ?? string.Empty,
                    request.NotebookName,
                    request.NotebookPath,
                    request.SectionName,
                    request.PageCount,
                    request.LastModified);
                return bare with
                {
                    Title = "Delete this for good?",
                    Message = PermissionWords.PermanentDelete(delete, "Delete for good", "Cancel"),
                    NotebookPath = request.NotebookPath,
                    ObjectKind = request.ObjectKind,
                    ObjectName = request.ObjectName,
                    SectionName = request.SectionName,
                    AllowLabel = "Delete for good",
                    DenyLabel = "Cancel",
                };

            case PermissionKinds.Files:
                var files = new FilePathQuestion(request.PageId ?? string.Empty, request.Paths ?? [], request.Links ?? []);
                return bare with
                {
                    Title = "Let Claude put files or file links on this OneNote page?",
                    Message = PermissionWords.Files(files, "Allow", "Deny"),
                    Paths = request.Paths ?? [],
                    Links = request.Links ?? [],
                    AllowLabel = "Allow",
                    DenyLabel = "Deny",
                };

            case PermissionKinds.Folder:
                var labels = request.OneDriveLabels ?? [];
                return bare with
                {
                    Title = "Where should the new notebook go?",
                    Message = PermissionWords.Folder(request.NotebookName, labels.Count > 0, "Cancel", form: true),
                    Prefill = request.Prefill,
                    OneDriveFolders = labels,
                    AllowLabel = "Create here",
                    DenyLabel = "Cancel",
                };

            case PermissionKinds.ExportFolder:
                var exportFolder = new ExportFolderQuestion(request.Key, request.PlainFolder ?? request.Key, request.KnownFolder, request.Synced == true, request.Removable == true);
                return bare with
                {
                    Title = PermissionWords.ExportFolderTitle(exportFolder),
                    Message = PermissionWords.ExportFolder(exportFolder, "Allow", "Deny", form: true),
                    NotebookPath = request.Key,
                    AllowLabel = "Allow",
                    DenyLabel = "Deny",
                };

            case PermissionKinds.Revoke:
                var (title, message) = PermissionWords.Revoke(request.GrantKind ?? string.Empty, request.NotebookName, request.NotebookPath);
                return bare with
                {
                    Title = title,
                    Message = message,
                    GrantKind = request.GrantKind,
                    NotebookPath = request.NotebookPath,
                    AllowLabel = "Remove",
                    DenyLabel = "Keep it",
                };
        }

        var minutes = request.OnceMinutes ?? ReadGrantSettings.Default.OnceMinutes;
        var read = new GrantQuestion(request.SectionId ?? string.Empty, request.SectionName ?? string.Empty, request.NotebookName, request.SectionGroups ?? [], minutes, request.Key);
        return bare with
        {
            Title = "Allow Claude to read this protected OneNote section?",
            Message = PermissionWords.Read(read, "Deny"),
            SectionName = request.SectionName,
            SectionGroups = request.SectionGroups ?? [],
            Lifetimes = [.. PermissionWords.LifetimeChoices(minutes).Select(c => new LifetimeChoice(c.Value, c.Title))],
            Lifetime = request.Lifetime,
            AllowLabel = "Allow",
            DenyLabel = "Deny",
        };
    }
}

/// <summary>
/// The form's answer (<c>answer_permission</c>): Allow or Deny, a read's lifetime, and a folder's
/// place (<c>location</c>: <c>local</c> or a OneDrive folder's index as the form offered it; <c>folder</c> for local).
/// </summary>
public sealed record PermissionAnswer(bool Allow, string? Lifetime = null, string? Location = null, string? Folder = null, bool CreateFolder = false);

/// <summary>
/// A folder request's answer, for <c>create_notebook</c>'s location checks at answer time (AD-6 Approval lifecycle): the
/// notebook's name, the place chosen, and the OneDrive folders the form offered, which must still be the ones offered now.
/// </summary>
/// <see cref="CreateFolder"/> is the user's yes to creating a local folder that doesn't exist yet (Phill, 2026-12-06, story #255).
public sealed record FolderAnswerCheck(string NotebookName, NotebookLocation Location, string? Folder, int? OneDriveIndex, IReadOnlyList<string> OfferedOneDriveFolders, bool CreateFolder = false);
