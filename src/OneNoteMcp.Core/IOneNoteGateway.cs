using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Core;

/// <summary>
/// The one driven port (hexagonal paradigm). Implementations throw only <see cref="OneNoteException"/>.
/// Methods return tasks that run on the gateway's STA queue. These are the AD-7 <c>Read</c>-class COM methods, plus
/// <see cref="NavigateToAsync(string, string, CancellationToken)"/>, <see cref="GetWindowsAsync"/>, <see cref="SyncHierarchyAsync"/>, <see cref="ShowQuickFilingAsync"/> and <see cref="CloseNotebookAsync"/>, <c>AppState</c> calls (AD-7, AD-11), and the writes only the write pipeline makes (AD-7):
/// <see cref="CreateNewPageAsync"/>, <see cref="CreateSectionAsync"/>, <see cref="CreateSectionGroupAsync"/> and
/// <see cref="CreateNotebookAsync"/> (<c>Create</c>; in OneDrive <see cref="CheckCloudNotebookAsync"/> and <see cref="CreateCloudNotebookAsync"/>), <see cref="UpdatePageContentAsync"/> and
/// <see cref="DeletePageContentAsync"/> (<c>PageWrite</c>), <see cref="UpdateHierarchyAsync"/> (<c>HierarchyWrite</c>), and
/// <see cref="DeleteHierarchyAsync"/> (<c>SoftDelete</c>, and story 5.6's <c>PermanentDelete</c>), with <see cref="PublishAsync"/> (5.6's section backup, and story 3.3's <c>ExternalWrite</c>). Every XML result is 2013-schema, returned unchanged (AD-4).
/// IDs are opaque strings, passed through unchanged.
/// </summary>
public interface IOneNoteGateway
{
    /// <summary>Returns hierarchy XML. An empty <paramref name="startNodeId"/> means all notebooks.</summary>
    Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct);

    /// <summary>Returns the parent's ID. At a notebook OneNote returns an empty string (observed 2026-11-04, story 6), which marks the end of the chain (AD-6).</summary>
    Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct);

    /// <summary>Returns page XML with the detail <paramref name="pageInfo"/> asks for.</summary>
    Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct);

    /// <summary>
    /// Reads pages in order in one gateway turn (#333): a real gateway runs them as one STA work item under one call deadline,
    /// so no other call runs between them. It stops after the read that takes the turn to <paramref name="budget"/> or more,
    /// so it returns a prefix of <paramref name="pageIds"/>, in order, with at least one entry when any ID was given. A
    /// page that no longer exists is an entry with <see cref="PageContentRead.Xml"/> null; any other failure throws, and the
    /// turn's reads are lost. The default reads one page per call, for gateways that have no batch.
    /// </summary>
    async Task<IReadOnlyList<PageContentRead>> GetPageContentsAsync(IReadOnlyList<string> pageIds, PageInfo pageInfo, TimeSpan budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pageIds);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var reads = new List<PageContentRead>(pageIds.Count);
        foreach (var pageId in pageIds)
        {
            try
            {
                reads.Add(new PageContentRead(pageId, await GetPageContentAsync(pageId, pageInfo, ct).ConfigureAwait(false)));
            }
            catch (OneNoteException ex) when (ex.Code == ErrorCode.ObjectNotFound)
            {
                reads.Add(new PageContentRead(pageId, null));
            }

            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= budget)
            {
                break;
            }
        }

        return reads;
    }

    /// <summary>Returns one binary object of a page, base64-encoded, by its <c>callbackID</c>.</summary>
    Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct);

    /// <summary>Returns hierarchy XML of the pages matching <paramref name="query"/>. Never displays results in OneNote (AD-11).</summary>
    Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct);

    /// <summary>Returns hierarchy XML of the objects carrying metadata named <paramref name="name"/>.</summary>
    Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct);

    /// <summary>Returns a <c>onenote:</c> link. An empty <paramref name="pageContentObjectId"/> links to the hierarchy object itself.</summary>
    Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct);

    /// <summary>Returns a web link for a cloud notebook's object. An empty <paramref name="pageContentObjectId"/> links to the hierarchy object itself.</summary>
    Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct);

    /// <summary>Returns the folder path or section ID OneNote keeps for <paramref name="location"/>.</summary>
    Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct);

    /// <summary>
    /// User-visible (AD-11): shows <paramref name="hierarchyId"/> in OneNote's first open window, and may bring OneNote forward.
    /// A non-empty <paramref name="objectId"/> also selects that object on the page. Only <c>NavigateToUseCase</c> calls
    /// it, on the user's explicit request; no read use case does.
    /// </summary>
    Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct);

    /// <summary>
    /// User-visible (AD-11; story 4.6): <see cref="NavigateToAsync(string, string, CancellationToken)"/> when
    /// <paramref name="window"/> is null; otherwise, in one STA call, finds the open window whose <c>WindowHandle</c> is
    /// <paramref name="window"/> and calls its <c>Window.NavigateTo</c>, so only that window moves. A handle no open window
    /// has is <see cref="ErrorCode.InvalidArgument"/> with <see cref="OneNoteWindow.UnknownHandleUserAction"/>, and nothing is
    /// shown. Never asks for a new window (<c>fNewWindow</c> stays false). The handle is <c>WindowHandle</c>'s 32 significant
    /// bits as a signed number, as <c>get_windows</c> reports it (Decision Q1). A gateway that doesn't implement the window path refuses
    /// it with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task NavigateToAsync(string hierarchyId, string objectId, int? window, CancellationToken ct) =>
        window is null
            ? NavigateToAsync(hierarchyId, objectId, ct)
            : Task.FromException(new OneNoteException(ErrorCode.NotSupported, "Window.NavigateTo isn't available on this gateway.", retryable: false));

    /// <summary>
    /// User-visible (AD-11; story 4.7): <c>NavigateToUrl</c> of the <c>onenote:</c> link <paramref name="url"/>, with
    /// <c>fNewWindow</c> false. <c>AppState</c> (AD-7): never retried after a disconnect (AD-3), and never an abandoned write.
    /// Only <c>NavigateToUrlUseCase</c> calls it, after its step-1 and step-3 checks; an empty link is
    /// <see cref="ErrorCode.InvalidArgument"/> before COM. A gateway that doesn't implement it refuses with
    /// <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task NavigateToUrlAsync(string url, CancellationToken ct) =>
        Task.FromException(new OneNoteException(ErrorCode.NotSupported, "NavigateToUrl isn't available on this gateway.", retryable: false));

    /// <summary>
    /// User-visible (AD-11; story 4.7): <see cref="NavigateToUrlAsync(string, CancellationToken)"/> when
    /// <paramref name="window"/> is null; otherwise, in one STA call, finds the open window whose <c>WindowHandle</c> is
    /// <paramref name="window"/> (as <c>get_windows</c> reports it) and calls its <c>Window.NavigateToUrl</c>, so only that
    /// window moves. A handle no open window has is <see cref="ErrorCode.InvalidArgument"/> with
    /// <see cref="OneNoteWindow.UnknownHandleUserAction"/>, and nothing is sent, as story 4.6's <c>Window.NavigateTo</c>. A
    /// gateway that doesn't implement the window path refuses it with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task NavigateToUrlAsync(string url, int? window, CancellationToken ct) =>
        window is null
            ? NavigateToUrlAsync(url, ct)
            : Task.FromException(new OneNoteException(ErrorCode.NotSupported, "Window.NavigateToUrl isn't available on this gateway.", retryable: false));

    /// <summary>
    /// <c>AppState</c> (AD-7; story 4.6), a read for AD-3: OneNote's open windows, in <c>Item</c> order, from one STA call that
    /// reads <c>Windows</c>, <c>Count</c>, <c>CurrentWindow</c> and each window's getters, walking <c>Item(0)</c> …
    /// <c>Item(Count - 1)</c> (spike 4.12 W1) and releasing every wrapper before it returns. No window open: an empty list
    /// (W6). Not user-visible (W2). Retried once after a disconnect, like a read. Only <c>GetWindowsUseCase</c> calls it,
    /// through the <c>AppState</c> pipeline. A gateway that doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<IReadOnlyList<OneNoteWindow>> GetWindowsAsync(CancellationToken ct) =>
        Task.FromException<IReadOnlyList<OneNoteWindow>>(new OneNoteException(ErrorCode.NotSupported, "Windows isn't available on this gateway.", retryable: false));

    /// <summary>
    /// <c>AppState</c> (AD-7; story 4.3): <c>SyncHierarchy</c> of the notebook, section group, section or page
    /// <paramref name="hierarchyId"/>. OneNote returns as soon as it accepts the request, before any sync is done (spike 4.1
    /// S1), and reports an unknown or closed notebook's old ID as <c>0x80042014</c>, <see cref="ErrorCode.ObjectNotFound"/>
    /// (S2). An empty ID is refused with <see cref="ErrorCode.InvalidArgument"/> before COM. Never retried after a disconnect,
    /// and not tracked as an abandoned write when abandoned (AD-3). Only <c>SyncHierarchyUseCase</c> calls it, through the
    /// <c>AppState</c> pipeline, on the user's request. A gateway that doesn't implement it refuses with
    /// <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task SyncHierarchyAsync(string hierarchyId, CancellationToken ct) =>
        Task.FromException(new OneNoteException(ErrorCode.NotSupported, "SyncHierarchy isn't available on this gateway.", retryable: false));

    /// <summary>
    /// <c>AppState</c> (AD-7; story 4.9), user-visible (AD-11): shows OneNote's QuickFiling picker, unparented, with
    /// <paramref name="title"/> and <paramref name="description"/>, a tree of sections, and one default button for a section,
    /// in one STA call (<c>QuickFiling</c>, the cast, <c>Title</c>, <c>Description</c>, <c>TreeDepth</c>, <c>AddButton</c>,
    /// <c>Run</c>), and returns as soon as <c>Run</c> does (spike 4.13 F2), with the pending answer. The picker doesn't block
    /// OneNote (F4). The caller waits on <see cref="QuickFilingPicker.Answer"/> and always calls
    /// <see cref="QuickFilingPicker.Release"/> when its wait ends. Never retried after a disconnect, and not tracked as an
    /// abandoned write (AD-3). Only <c>QuickFilingUseCase</c> calls it, through the <c>AppState</c> pipeline, on the user's
    /// request. A gateway that doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<QuickFilingPicker> ShowQuickFilingAsync(string title, string description, CancellationToken ct) =>
        Task.FromException<QuickFilingPicker>(new OneNoteException(ErrorCode.NotSupported, "QuickFiling isn't available on this gateway.", retryable: false));

    /// <summary>
    /// <c>AppState</c> (AD-7; story 4.4): <c>CloseNotebook</c> of the open notebook <paramref name="notebookId"/>, always with
    /// <c>force: false</c> (Phill, 2026-11-12, epic 4 Q1 a). Sent as a write for AD-3: never retried after a disconnect, and
    /// tracked as an abandoned write when its caller stops waiting while it runs, so the write lock is kept until it
    /// settles (AD-18). An empty ID is refused with <see cref="ErrorCode.InvalidArgument"/> before COM. Only
    /// <c>CloseNotebookUseCase</c> calls it, through the <c>AppState</c> pipeline under the write lock, on the user's request.
    /// A gateway that doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task CloseNotebookAsync(string notebookId, CancellationToken ct) =>
        Task.FromException(new OneNoteException(ErrorCode.NotSupported, "CloseNotebook isn't available on this gateway.", retryable: false));

    /// <summary>
    /// A write (<c>Create</c>, AD-7): adds a page of <paramref name="style"/> to the section <paramref name="sectionId"/>
    /// and returns its ID. Never retried after a disconnect (AD-3). Only the write pipeline calls it, after the access
    /// check and under the write lock (AD-18).
    /// </summary>
    Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct);

    /// <summary>
    /// A write (<c>Create</c>, AD-7): <c>OpenHierarchy</c> with <c>cftSection</c>, creating the section
    /// <paramref name="sectionFileName"/> (a relative file name ending <c>.one</c>) under the object
    /// <paramref name="parentId"/>, and returns its ID. Only by parent ID, never by an absolute path. A name that fails
    /// <see cref="SectionFileNames.Problem"/> (or an empty parent ID) is refused with <see cref="ErrorCode.InvalidArgument"/>
    /// before COM. When a section of that name already exists there, OneNote returns its ID (spike 5.1 constraint 5).
    /// Never retried after a disconnect (AD-3). Only the write pipeline calls it, after the access check and under the
    /// write lock (AD-18): <c>create_section</c> (story 5.3), and <c>restore_from_journal</c> for its <c>Recovered</c> section.
    /// </summary>
    Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct);

    /// <summary>
    /// A write (<c>Create</c>, AD-7; story 5.3): <c>OpenHierarchy</c> with <c>cftFolder</c>, creating the section group
    /// <paramref name="groupName"/> (one relative folder name) under the notebook or section group
    /// <paramref name="parentId"/>, and returns its ID. Only by parent ID, never by an absolute path. A name that fails
    /// <see cref="SectionFileNames.NameProblem"/> (or an empty parent ID) is refused with
    /// <see cref="ErrorCode.InvalidArgument"/> before COM. What OneNote does for an existing group's name is unprobed (spike
    /// 5.1), so <c>create_section_group</c> never sends one. Never retried after a disconnect (AD-3). Only the write
    /// pipeline calls it, after the access check and under the write lock (AD-18).
    /// </summary>
    Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct);

    /// <summary>
    /// A write (<c>Create</c>, AD-7; story 5.3): <c>OpenHierarchy</c> with <c>cftNotebook</c>, creating a notebook in the
    /// local folder <paramref name="folderPath"/> and opening it, and returns its ID. The path must be a fully qualified
    /// local path (<c>C:\…</c>) whose last segment passes <see cref="SectionFileNames.NameProblem"/>; anything else, a URL,
    /// a UNC or device path included, is refused with <see cref="ErrorCode.InvalidArgument"/> before COM. The caller checks
    /// the folder is absent or empty first: OneNote creates a notebook in a non-empty folder too, and at an open notebook's
    /// path returns that notebook's ID. Never retried after a disconnect (AD-3). Only the write pipeline calls it, after
    /// the access check and under the write lock (AD-18).
    /// </summary>
    Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct);

    /// <summary>
    /// The check before a OneDrive create (backlog 26; AD-7 <c>Create</c>): <c>OpenHierarchy</c> with <c>cftNone</c> at
    /// <paramref name="url"/>, sent as a write, because it opens what it finds (and turns a plain folder into a notebook).
    /// It returns the ID of what it opened, and fails with HRESULT <c>0x80042006</c> when nothing was found, which offline
    /// doesn't show that nothing is there. Only a URL that passes <see cref="CloudNotebookCreate.UrlProblem"/>; anything else
    /// is <see cref="ErrorCode.InvalidArgument"/> before COM, and the message never quotes it. Never retried after a
    /// disconnect (AD-3). Only the write pipeline calls it, under the write lock (AD-18). A gateway that doesn't implement it
    /// refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<string> CheckCloudNotebookAsync(string url, CancellationToken ct) =>
        Task.FromException<string>(new OneNoteException(ErrorCode.NotSupported, "OpenHierarchy of a OneDrive address isn't available on this gateway.", retryable: false));

    /// <summary>
    /// A write (<c>Create</c>, AD-7; backlog 26): <c>OpenHierarchy</c> with <c>cftNotebook</c> at the OneDrive address
    /// <paramref name="url"/>, and returns the notebook's ID. At a notebook or folder that exists it opens that instead, with
    /// no error, so the caller checks first (<see cref="CheckCloudNotebookAsync"/>) and never treats the notebook as new. The
    /// same URL rule, and never retried, as the check. Only the write pipeline calls it, under the write lock (AD-18). A
    /// gateway that doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<string> CreateCloudNotebookAsync(string url, CancellationToken ct) =>
        Task.FromException<string>(new OneNoteException(ErrorCode.NotSupported, "OpenHierarchy of a OneDrive address isn't available on this gateway.", retryable: false));

    /// <summary>
    /// An <c>ExternalWrite</c> (AD-7; story 3.8): <c>OpenPackage</c> unpacks the <c>.onepkg</c> at
    /// <paramref name="packagePath"/> into the existing folder <paramref name="destinationFolder"/> and returns the path
    /// OneNote reports (spike 3.1 O1: the folder itself). It opens no notebook. Both must be fully qualified local paths;
    /// anything else is <see cref="ErrorCode.InvalidArgument"/> before COM. It runs under <c>timeouts.publishSeconds</c>
    /// and is never retried after a disconnect (AD-3). Only the write pipeline calls it, under the write lock (AD-18). A
    /// gateway that doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<string> OpenPackageAsync(string packagePath, string destinationFolder, CancellationToken ct) =>
        Task.FromException<string>(new OneNoteException(ErrorCode.NotSupported, "OpenPackage isn't available on this gateway.", retryable: false));

    /// <summary>
    /// <c>AppState</c> (AD-7; story 3.8): <c>OpenHierarchy</c> with <c>cftNone</c> of the existing local folder or file at
    /// <paramref name="path"/> (never a create), and returns the ID of what it opened. A fully qualified local path only;
    /// anything else is <see cref="ErrorCode.InvalidArgument"/> before COM. Never retried after a disconnect. A gateway that
    /// doesn't implement it refuses with <see cref="ErrorCode.NotSupported"/>.
    /// </summary>
    Task<string> OpenHierarchyAsync(string path, CancellationToken ct) =>
        Task.FromException<string>(new OneNoteException(ErrorCode.NotSupported, "OpenHierarchy isn't available on this gateway.", retryable: false));

    /// <summary>
    /// A write (<c>PageWrite</c>, AD-7): applies <paramref name="pageXml"/>, a 2013-schema page document, with
    /// <c>force: false</c>. <paramref name="expectedLastModified"/> is the page's <c>lastModifiedTime</c> exactly as
    /// OneNote wrote it; one that is empty, unparsable or the minimum date is refused with
    /// <see cref="ErrorCode.InvalidArgument"/> before COM. Never retried after a disconnect (AD-3). Only the write
    /// pipeline calls it, after the access check and under the write lock (AD-18). Returns what AD-7's page-background
    /// switch did around the call (backlog 59), for the pipeline to turn into warnings; a call that fails throws instead.
    /// </summary>
    Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct);

    /// <summary>
    /// A write (<c>PageWrite</c>, AD-7): deletes the object <paramref name="objectId"/> from the page
    /// <paramref name="pageId"/> with <c>force: false</c>. The date rules and callers are those of
    /// <see cref="UpdatePageContentAsync"/>.
    /// </summary>
    Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct);

    /// <summary>
    /// A write (<c>HierarchyWrite</c>, AD-7; story 5.4): <c>UpdateHierarchy</c> with the 2013 schema, applying
    /// <paramref name="changesXml"/>, a minimal hierarchy document that <c>OneNoteMcp.Xml</c> built and the AD-16 XSD gate
    /// passed (a rename: the node's element with <c>ID</c> and <c>name</c> or <c>nickname</c>; a reorder: the parent's
    /// element with ID-only children). It takes no date, so the optimistic check is the pipeline's own (AD-17). Empty XML
    /// is refused with <see cref="ErrorCode.InvalidArgument"/> before COM. Never retried after a disconnect (AD-3). Only
    /// the write pipeline calls it, after the access check and under the write lock (AD-18).
    /// </summary>
    Task UpdateHierarchyAsync(string changesXml, CancellationToken ct);

    /// <summary>
    /// A write (<c>HierarchyWrite</c>, AD-7 Merges; story 3.6): <c>MergeSections</c> of the section
    /// <paramref name="sourceId"/> into the section <paramref name="destinationId"/>. OneNote leaves the source and its
    /// pages untouched and puts copies under new IDs at the end of the destination (spike 3.1 Implication 4). It takes no
    /// date, so the optimistic check is the pipeline's own (AD-17). An empty ID is refused with
    /// <see cref="ErrorCode.InvalidArgument"/> before COM. Never retried after a disconnect (AD-3), and tracked if abandoned.
    /// Only the write pipeline calls it, after the access check and under the write lock (AD-18). The default throws
    /// <see cref="ErrorCode.NotSupported"/>, for test doubles that never merge.
    /// </summary>
    Task MergeSectionsAsync(string sourceId, string destinationId, CancellationToken ct) =>
        Task.FromException(new OneNoteException(ErrorCode.NotSupported, "MergeSections isn't available through this gateway."));

    /// <summary>
    /// A write (<c>SoftDelete</c> when <paramref name="permanent"/> is false, <c>PermanentDelete</c> when true; AD-7):
    /// <c>DeleteHierarchy</c> of the page, section or section group <paramref name="objectId"/>.
    /// <paramref name="expectedLastModified"/> is the target's hierarchy <c>lastModifiedTime</c> exactly as OneNote wrote
    /// it, a page's included (AD-17's page-delete exception); one that is empty, unparsable or the minimum date is refused
    /// with <see cref="ErrorCode.InvalidArgument"/> before COM, and so is an empty <paramref name="objectId"/>. Never
    /// retried after a disconnect (AD-3). Only the write pipeline calls it, after the access check and under the write lock
    /// (AD-18): <c>delete_hierarchy_object</c> (story 5.5), and story 5.6's permanent delete.
    /// </summary>
    Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct);

    /// <summary>
    /// A write (AD-7): <c>Publish</c> of the object <paramref name="objectId"/> in <paramref name="format"/> to the new file
    /// <paramref name="targetPath"/>, a fully qualified local path whose folder exists (OneNote raises a modal for a missing
    /// folder and refuses an existing file). Its callers: story 5.6's <c>PermanentDelete</c> section backup
    /// (<see cref="ExportFormat.OneNote"/>) and <c>publish</c> (stories 3.3 and 3.13: every member, for a page or a
    /// section, an <c>ExternalWrite</c>). A format that isn't an <see cref="ExportFormat"/> member is refused with
    /// <see cref="ErrorCode.NotSupported"/> before COM, so <c>pfOneNote2007</c> is never sent (AD-11); an empty ID or a
    /// path that isn't fully qualified and local is refused with <see cref="ErrorCode.InvalidArgument"/> before COM. It runs
    /// under <c>timeouts.publishSeconds</c>, not the call timeout, and is never retried after a disconnect (AD-3). The file
    /// may land after the call returns: the caller waits for it (<c>PublishedFile</c>). The default throws
    /// <see cref="ErrorCode.NotSupported"/>, for test doubles that never publish.
    /// </summary>
    Task PublishAsync(string objectId, string targetPath, ExportFormat format, CancellationToken ct) =>
        Task.FromException(new OneNoteException(ErrorCode.NotSupported, "Publish isn't available through this gateway."));

    /// <summary>
    /// Completes once no abandoned write is outstanding: a write that started in OneNote and whose caller stopped
    /// waiting (a timeout, or a cancel while it ran) and that hasn't returned yet (AD-3). Completes at once when there
    /// is none. Only the write pipeline waits on it, to keep the write lock until such a call settles.
    /// </summary>
    Task WaitForAbandonedWritesAsync(CancellationToken ct);

    /// <summary>
    /// Whether OneNote is showing a modal box now (#340, AD-3): true, false, or null when it can't tell. Never touches COM,
    /// never throws. The default can't tell, for test doubles and gateways that don't look.
    /// </summary>
    bool? IsShowingModalBox() => null;
}
