using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// AD-6's approval lifecycle for the in-chat permission form, for write and read grants (entry 12). The asker's failed call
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

    /// <param name="store">The approvals store (AD-10).</param>
    /// <param name="self">This process, as requests record their asker.</param>
    /// <param name="clock">The clock every lifetime runs on.</param>
    /// <param name="gateway">Re-checks the target at answer time.</param>
    /// <param name="writer">Stores lasting grants at answer time.</param>
    /// <param name="connection">This process's role: only an asker reads approvals for access.</param>
    public PermissionRequests(ApprovalsStore store, ProcessIdentity self, TimeProvider clock, IOneNoteGateway gateway, SettingsWriter writer, FormConnection connection)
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
    }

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
    /// <c>answer_permission</c>: applies the user's Allow or Deny. An Allow first re-checks, outside the lock, that the
    /// notebook or section is still open at the request's key; a COM failure there or a settings file that can't be
    /// written refuses the answer and leaves the request pending. A read Allow needs <paramref name="lifetime"/>, one of
    /// <see cref="PermissionWords.LifetimeChoices"/>. Returns the request as answered.
    /// </summary>
    public async Task<PermissionRequestView> AnswerAsync(string id, bool allow, string? lifetime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        var seen = Find([.. store.Read()], id);
        RefuseOwn(seen);
        RefuseAnswered(seen, clock.GetUtcNow());

        (ReadGrantLifetime Lifetime, int? Hours)? chosen = null;
        string? liveName = null;
        string? liveId = null;
        if (allow)
        {
            if (seen.Kind == PermissionKinds.Read)
            {
                chosen = PermissionWords.ParseLifetime(lifetime)
                    ?? throw new OneNoteException(ErrorCode.InvalidArgument, "answer_permission needs a lifetime the form offers for a read request.", retryable: false);
            }

            // AD-6: the target must still be open at the same key. Through OneNote, before the settings lock is taken.
            (liveName, liveId) = await OpenAtKeyAsync(seen, ct).ConfigureAwait(false);
        }

        return store.Update((list, now) =>
        {
            var found = Find(list, id);
            RefuseOwn(found);
            RefuseAnswered(found, now);
            var answered = found with { Answer = allow ? PermissionAnswers.Allow : PermissionAnswers.Deny, AnsweredAt = now };
            if (allow && found.Kind == PermissionKinds.Write)
            {
                writer.SaveWriteGrant(new NotebookGrant(found.Key, liveName!, liveId!, Write: true, PermanentDelete: false, now, GrantedVia.Elicitation, GrantedVia.FormPrompt));
            }
            else if (allow && chosen is { } read)
            {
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
            }

            list[list.IndexOf(found)] = answered;
            return Words(answered);
        });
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

    /// <summary>The request with the words the form shows (the dialog's, with Deny), for the form's connection only.</summary>
    private static PermissionRequestView Words(PermissionRequest request)
    {
        if (request.Kind == PermissionKinds.Write)
        {
            var question = new WriteGrantQuestion(request.NotebookId ?? string.Empty, request.NotebookName, request.NotebookPath, request.Key);
            return Bare(request) with
            {
                Tool = request.Tool,
                Title = "Allow Claude to write to this OneNote notebook?",
                Message = PermissionWords.Write(question, "Deny"),
                NotebookName = request.NotebookName,
                NotebookPath = request.NotebookPath,
            };
        }

        var minutes = request.OnceMinutes ?? ReadGrantSettings.Default.OnceMinutes;
        var read = new GrantQuestion(request.SectionId ?? string.Empty, request.SectionName ?? string.Empty, request.NotebookName, request.SectionGroups ?? [], minutes, request.Key);
        return Bare(request) with
        {
            Tool = request.Tool,
            Title = "Allow Claude to read this protected OneNote section?",
            Message = PermissionWords.Read(read, "Deny"),
            NotebookName = request.NotebookName,
            SectionName = request.SectionName,
            SectionGroups = request.SectionGroups ?? [],
            Lifetimes = [.. PermissionWords.LifetimeChoices(minutes).Select(c => new LifetimeChoice(c.Value, c.Title))],
            Lifetime = request.Lifetime,
        };
    }
}
