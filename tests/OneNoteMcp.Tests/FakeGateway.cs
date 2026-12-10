using System.Globalization;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Tests;

/// <summary>
/// Fixture-backed <see cref="IOneNoteGateway"/> (AD-16). Every port method answers from <c>Fixtures/manifest.json</c>
/// with the captured file's text unchanged, or throws the error OneNote gave for that call. A call with no fixture
/// throws <see cref="ErrorCode.ObjectNotFound"/>, as OneNote does for an unknown ID. Like the real adapter, it throws
/// only <see cref="OneNoteException"/>.
/// </summary>
/// <remarks>
/// The story-3 scripting stays: <see cref="HierarchyXml"/>, when set, answers every <c>GetHierarchy</c>;
/// <see cref="Failure"/>, when set, is thrown by every method; <see cref="Calls"/> records <c>GetHierarchy</c> calls.
/// <see cref="NavigateCalls"/> records <c>NavigateTo</c> calls (story 1.21) and <see cref="SyncCalls"/> <c>SyncHierarchy</c> calls (story 4.3), <see cref="CloseCalls"/> <c>CloseNotebook</c> calls (story 4.4), and <see cref="CreateCalls"/> records
/// <c>CreateNewPage</c> calls (story 2.4) and <see cref="CreateSectionCalls"/> section creates (story 2.11); <see cref="UpdateCalls"/> and <see cref="DeleteCalls"/> record the page
/// writes (story 2.7), and <see cref="AbandonedWrites"/> scripts an outstanding abandoned write. None has a fixture.
/// <para>
/// Story 1.20's access check resolves a page's section (<c>GetHierarchyParent</c>, then <c>GetHierarchy</c> of the
/// parent at <c>Self</c>) and reads a search's scope at <c>Sections</c>. <see cref="Parents"/> and
/// <see cref="Hierarchies"/> answer those for the fixture pages that have no captured parent, all in unprotected
/// sections; tests add protected ones. An ID in neither still falls through to the manifest.
/// </para>
/// </remarks>
internal sealed class FakeGateway : IOneNoteGateway
{
    /// <summary>The committed fixtures: <c>tests/OneNoteMcp.Tests/Fixtures</c> in the source tree.</summary>
    public static readonly string DefaultDirectory = RepoPaths.Combine("tests", "OneNoteMcp.Tests", "Fixtures");

    private static readonly Lazy<Fixtures> Shared = new(() => Fixtures.Load(DefaultDirectory));

    private readonly Fixtures fixtures;

    public FakeGateway()
        : this(Shared.Value)
    {
    }

    private FakeGateway(Fixtures fixtures) => this.fixtures = fixtures;

    /// <summary>The committed manifest, for tests that look up fixture IDs.</summary>
    public static FixtureManifest Manifest => Shared.Value.Manifest;

    /// <summary>The section the fixture cloud and XPS pages are given (synthetic, unprotected).</summary>
    public const string SyntheticSectionId = "{5EC70000-0000-4000-8000-000000000001}{1}{B0}";

    /// <summary>The captured Fixtures section of MCP Test.</summary>
    public const string FixturesSectionId = "{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}{1}{B0}";

    /// <summary>When set, every <c>GetHierarchy</c> returns it, whatever the arguments.</summary>
    public string? HierarchyXml { get; set; }

    /// <summary><c>GetHierarchyParent</c> answers that win over the manifest, by object ID.</summary>
    public Dictionary<string, string> Parents { get; } = new(StringComparer.Ordinal)
    {
        ["{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}{1}{E19478355080928453447520102198986629748415351}"] = FixturesSectionId,
        ["{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}{1}{E19516938799045219860520175612925891145658211}"] = FixturesSectionId,
        ["{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}{1}{E19565193393940819141020118324689590846097081}"] = FixturesSectionId,
        ["{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}{1}{E19576028730475398412520134068976138901756251}"] = FixturesSectionId,
        ["{C10D0000-0000-4000-8000-000000000001}{11}{E1000000000000000000000000000000000000000001}"] = SyntheticSectionId,
        ["{5E000000-0000-4000-8000-000000000001}{11}{E1000000000000000000000000000000000000000002}"] = SyntheticSectionId,
    };

    /// <summary><c>GetHierarchy</c> answers that win over the manifest (not over <see cref="HierarchyXml"/>), by ID and scope.</summary>
    public Dictionary<(string Id, HierarchyScope Scope), string> Hierarchies { get; } = new()
    {
        [(SyntheticSectionId, HierarchyScope.Self)] =
            "<?xml version=\"1.0\"?>\n<one:Section xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" name=\"Synthetic\" ID=\"" + SyntheticSectionId + "\" path=\"C:\\synthetic\\Synthetic.one\" />",
        [(string.Empty, HierarchyScope.Sections)] =
            "<?xml version=\"1.0\"?>\n<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" />",
    };

    public OneNoteException? Failure { get; set; }

    public List<(string StartNodeId, HierarchyScope Scope)> Calls { get; } = [];

    /// <summary>The text of a fixture file, relative to <c>Fixtures/</c>.</summary>
    public static string ReadFixture(string relativePath) => Shared.Value.Read(relativePath);

    /// <summary>Runs on each <c>GetHierarchy</c> before it answers, with its start node and scope.</summary>
    public Action<string, HierarchyScope>? OnGetHierarchy { get; set; }

    public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct)
    {
        // A spent token fails the read, as the real gateway does, so a read that must outlive a cancel is proven (3.6).
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<string>(ct);
        }

        Calls.Add((startNodeId, scope));
        OnGetHierarchy?.Invoke(startNodeId, scope);
        return HierarchyXml is not null && Failure is null ? Task.FromResult(HierarchyXml)
            : Failure is null && Hierarchies.TryGetValue((startNodeId, scope), out var xml) ? Task.FromResult(xml)
            : Serve(nameof(IOneNoteGateway.GetHierarchyAsync), startNodeId, scope.ToString());
    }

    /// <summary>Every <c>GetHierarchyParent</c> call's object ID, in order (backlog 62).</summary>
    public List<string> ParentCalls { get; } = [];

    /// <summary>Runs on each <c>GetHierarchyParent</c> before it answers, with its object ID (backlog 62: a hook to fail or observe).</summary>
    public Action<string>? OnGetHierarchyParent { get; set; }

    public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct)
    {
        ParentCalls.Add(objectId);
        OnGetHierarchyParent?.Invoke(objectId);
        return Failure is null && Parents.TryGetValue(objectId, out var parent)
            ? Task.FromResult(parent)
            : Serve(nameof(IOneNoteGateway.GetHierarchyParentAsync), objectId);
    }

    /// <summary>
    /// <c>GetPageContent</c> answers that win over the manifest, by page ID, whatever the <c>PageInfo</c> (story 2.9). A
    /// test changes an entry from <see cref="OnUpdate"/>, so a write's read-back sees the page as written.
    /// </summary>
    public Dictionary<string, string> Pages { get; } = new(StringComparer.Ordinal);

    /// <summary>When an entry is set, <c>GetPageContent</c> of that page throws it (story 2.9's read-back failure).</summary>
    public Dictionary<string, Exception> PageFailures { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs with the sent XML after each <c>UpdatePageContent</c> call that succeeds (story 2.9).</summary>
    public Action<string>? OnUpdate { get; set; }

    /// <summary>Every <c>GetPageContent</c> call, in order (story 2.9).</summary>
    public List<(string PageId, PageInfo PageInfo)> PageCalls { get; } = [];

    public Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct)
    {
        PageCalls.Add((pageId, pageInfo));
        return Failure is null && PageFailures.TryGetValue(pageId, out var failure) ? Task.FromException<string>(failure)
            : Failure is null && Pages.TryGetValue(pageId, out var xml) ? Task.FromResult(xml)
            : Serve(nameof(IOneNoteGateway.GetPageContentAsync), pageId, pageInfo.ToString());
    }

    public Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct) =>
        Serve(nameof(IOneNoteGateway.GetBinaryPageContentAsync), pageId, callbackId);

    public Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct) =>
        Serve(nameof(IOneNoteGateway.FindPagesAsync), startNodeId, query, Bool(includeUnindexed));

    public Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct) =>
        Serve(nameof(IOneNoteGateway.FindMetaAsync), startNodeId, name, Bool(includeUnindexed));

    /// <summary>
    /// <c>GetHyperlinkToObject</c> answers that win over the manifest, by hierarchy ID, for an empty object ID (story 4.7:
    /// <c>navigate_to_url</c>'s landing check). <see cref="HyperlinkFailure"/>, when set, is thrown instead.
    /// </summary>
    public Dictionary<string, string> Hyperlinks { get; } = new(StringComparer.Ordinal);

    /// <summary>When set, <c>GetHyperlinkToObject</c> alone throws it (story 4.7).</summary>
    public Exception? HyperlinkFailure { get; set; }

    /// <summary>Every <c>GetHyperlinkToObject</c> call's hierarchy ID, in order, failing ones included (story 4.7).</summary>
    public List<string> HyperlinkCalls { get; } = [];

    public Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct)
    {
        HyperlinkCalls.Add(hierarchyId);
        return HyperlinkFailure is { } failure ? Task.FromException<string>(failure)
            : Failure is null && pageContentObjectId.Length == 0 && Hyperlinks.TryGetValue(hierarchyId, out var link) ? Task.FromResult(link)
            : Serve(nameof(IOneNoteGateway.GetHyperlinkToObjectAsync), hierarchyId, pageContentObjectId);
    }

    public Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) =>
        Serve(nameof(IOneNoteGateway.GetWebHyperlinkToObjectAsync), hierarchyId, pageContentObjectId);

    public Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct) =>
        Serve(nameof(IOneNoteGateway.GetSpecialLocationAsync), location.ToString());

    /// <summary>
    /// Every <c>NavigateTo</c> call, in order, with its window handle (story 4.6; null for OneNote's first window). It returns
    /// no content, so it has no fixture: it records and succeeds. A handle none of <see cref="Windows"/> has is refused with
    /// <see cref="ErrorCode.InvalidArgument"/> and not recorded, as the real gateway navigates nothing.
    /// </summary>
    public List<(string HierarchyId, string ObjectId, int? Window)> NavigateCalls { get; } = [];

    /// <summary>When set, <c>NavigateTo</c> alone throws it (story 4.3).</summary>
    public Exception? NavigateFailure { get; set; }

    /// <summary>When set, runs inside <c>NavigateTo</c> before it answers, with the call's token (story 4.3: a hook to hang, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnNavigateCall { get; set; }

    public Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct) =>
        NavigateToAsync(hierarchyId, objectId, window: null, ct);

    public async Task NavigateToAsync(string hierarchyId, string objectId, int? window, CancellationToken ct)
    {
        if (Failure is null && window is { } handle && !Windows.Any(w => OneNoteWindow.HandleOf(w.Handle) == handle))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, OneNoteWindow.UnknownHandleMessage(handle), userAction: OneNoteWindow.UnknownHandleUserAction, retryable: false);
        }

        NavigateCalls.Add((hierarchyId, objectId, window));
        if (OnNavigateCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? NavigateFailure) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>
    /// Every <c>NavigateToUrl</c> call's link, in order (story 4.7). It returns no content, so it has no fixture: it records
    /// and succeeds.
    /// </summary>
    public List<string> NavigateUrlCalls { get; } = [];

    /// <summary>The window handle of each <see cref="NavigateUrlCalls"/> entry, in order (null for app-level <c>NavigateToUrl</c>).</summary>
    public List<int?> NavigateUrlWindows { get; } = [];

    /// <summary>When set, <c>NavigateToUrl</c> alone throws it (story 4.7).</summary>
    public Exception? NavigateUrlFailure { get; set; }

    /// <summary>When set, runs inside <c>NavigateToUrl</c> before it answers, with the call's token (a hook to hang, observe, cancel or move a window).</summary>
    public Func<CancellationToken, Task>? OnNavigateUrlCall { get; set; }

    public Task NavigateToUrlAsync(string url, CancellationToken ct) =>
        NavigateToUrlAsync(url, window: null, ct);

    /// <summary>
    /// A handle none of <see cref="Windows"/> has is refused with <see cref="ErrorCode.InvalidArgument"/> and not recorded, as
    /// the real gateway sends nothing (story 4.7, as 4.6's <c>NavigateTo</c>).
    /// </summary>
    public async Task NavigateToUrlAsync(string url, int? window, CancellationToken ct)
    {
        if (Failure is null && window is { } handle && !Windows.Any(w => OneNoteWindow.HandleOf(w.Handle) == handle))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, OneNoteWindow.UnknownHandleMessage(handle), userAction: OneNoteWindow.UnknownHandleUserAction, retryable: false);
        }

        NavigateUrlCalls.Add(url);
        NavigateUrlWindows.Add(window);
        if (OnNavigateUrlCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? NavigateUrlFailure) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>The windows <c>GetWindows</c> returns (story 4.6), in order; none by default.</summary>
    public List<OneNoteWindow> Windows { get; } = [];

    /// <summary>How many <c>GetWindows</c> calls reached the gateway (story 4.6).</summary>
    public int WindowsCalls { get; private set; }

    /// <summary>When set, <c>GetWindows</c> alone throws it (story 4.6).</summary>
    public Exception? WindowsFailure { get; set; }

    /// <summary>When set, runs inside <c>GetWindows</c> before it answers, with the call's token (a hook to hang, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnWindowsCall { get; set; }

    public async Task<IReadOnlyList<OneNoteWindow>> GetWindowsAsync(CancellationToken ct)
    {
        WindowsCalls++;
        if (OnWindowsCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? WindowsFailure) is { } failure)
        {
            throw failure;
        }

        return [.. Windows];
    }

    /// <summary>Every <c>SyncHierarchy</c> call's ID, in order (story 4.3). It returns nothing, so it has no fixture: it records and succeeds.</summary>
    public List<string> SyncCalls { get; } = [];

    /// <summary>When set, <c>SyncHierarchy</c> alone throws it (story 4.3).</summary>
    public Exception? SyncFailure { get; set; }

    /// <summary>When set, runs inside <c>SyncHierarchy</c> before it answers, with the call's token (a hook to hang, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnSyncCall { get; set; }

    public async Task SyncHierarchyAsync(string hierarchyId, CancellationToken ct)
    {
        SyncCalls.Add(hierarchyId);
        AppStateLog.Add("sync " + hierarchyId);
        if (OnSyncCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? SyncFailure) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Every <c>QuickFiling</c> call's title and description, in order (story 4.9).</summary>
    public List<(string Title, string Description)> QuickFilingCalls { get; } = [];

    /// <summary>When set, <c>QuickFiling</c> alone throws it (story 4.9).</summary>
    public Exception? QuickFilingFailure { get; set; }

    /// <summary>When set, runs inside <c>QuickFiling</c> before it answers, with the call's token (a hook to hang, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnQuickFilingCall { get; set; }

    /// <summary>When set, each picker answers with it at once; otherwise a test answers through <see cref="PendingAnswers"/>.</summary>
    public QuickFilingAnswer? QuickFilingAnswer { get; set; }

    /// <summary>Each shown picker's answer source, in order: a test completes one to answer for the user (story 4.9).</summary>
    public List<TaskCompletionSource<QuickFilingAnswer>> PendingAnswers { get; } = [];

    /// <summary>Each shown picker, in order (story 4.9).</summary>
    public List<QuickFilingPicker> Pickers { get; } = [];

    /// <summary>How many times a picker's let-go ran (once per picker, however often <c>Release</c> is called).</summary>
    public int PickerReleases => Volatile.Read(ref pickerReleases);

    private int pickerReleases;

    public async Task<QuickFilingPicker> ShowQuickFilingAsync(string title, string description, CancellationToken ct)
    {
        QuickFilingCalls.Add((title, description));
        if (OnQuickFilingCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? QuickFilingFailure) is { } failure)
        {
            throw failure;
        }

        var answer = new TaskCompletionSource<QuickFilingAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (QuickFilingAnswer is { } scripted)
        {
            answer.SetResult(scripted);
        }

        PendingAnswers.Add(answer);
        var picker = new QuickFilingPicker(answer.Task, () => Interlocked.Increment(ref pickerReleases));
        Pickers.Add(picker);
        return picker;
    }

    /// <summary>
    /// The <c>SyncHierarchy</c> and <c>CloseNotebook</c> calls in the order they were made, as <c>"sync &lt;id&gt;"</c> and
    /// <c>"close &lt;id&gt;"</c> (story 4.4). A test's settle can add its own line, to check the sync, settle, close order.
    /// </summary>
    public List<string> AppStateLog { get; } = [];

    /// <summary>Every <c>CloseNotebook</c> call's ID, in order (story 4.4). It returns nothing, so it has no fixture: it records and succeeds.</summary>
    public List<string> CloseCalls { get; } = [];

    /// <summary>When set, <c>CloseNotebook</c> alone throws it (story 4.4).</summary>
    public Exception? CloseFailure { get; set; }

    /// <summary>When set, runs inside <c>CloseNotebook</c> before it answers, with the call's token (a hook to hang, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnCloseCall { get; set; }

    public async Task CloseNotebookAsync(string notebookId, CancellationToken ct)
    {
        CloseCalls.Add(notebookId);
        AppStateLog.Add("close " + notebookId);
        if (OnCloseCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? CloseFailure) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Every <c>CreateNewPage</c> call, in order (story 2.4). It has no fixture: it records and returns <see cref="CreatedPageId"/>.</summary>
    public List<(string SectionId, NewPageStyle Style)> CreateCalls { get; } = [];

    /// <summary>When set, <c>CreateNewPage</c> alone throws it, so the steps before the call still succeed.</summary>
    public Exception? CreateFailure { get; set; }

    /// <summary>When set, runs inside <c>CreateNewPage</c> before it answers, with the call's token (a hook to observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnCreate { get; set; }

    /// <summary>The synthetic ID the <paramref name="n"/>th create (from 1) returns.</summary>
    public static string CreatedPageId(int n) =>
        string.Create(CultureInfo.InvariantCulture, $"{{C4EA7E00-0000-4000-8000-000000000001}}{{1}}{{E{n:D44}}}");

    public async Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct)
    {
        CreateCalls.Add((sectionId, style));
        if (OnCreate is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? CreateFailure) is { } failure)
        {
            throw failure;
        }

        var created = CreatedPageId(CreateCalls.Count);
        OnCreated?.Invoke(sectionId, created);
        return created;
    }

    /// <summary>Runs with the section and the new page's ID after each <c>CreateNewPage</c> call that succeeds (story 2.11), so a test can serve the new page.</summary>
    public Action<string, string>? OnCreated { get; set; }

    /// <summary>Every <c>OpenHierarchy</c> section create, in order (story 2.11). It has no fixture: it records and returns <see cref="CreatedSectionId"/>.</summary>
    public List<(string ParentId, string SectionFileName)> CreateSectionCalls { get; } = [];

    /// <summary>When set, the section create alone throws it.</summary>
    public Exception? CreateSectionFailure { get; set; }

    /// <summary>Runs with the parent, the file name and the new section's ID after each section create that succeeds.</summary>
    public Action<string, string, string>? OnCreateSection { get; set; }

    /// <summary>The synthetic ID the <paramref name="n"/>th section create (from 1) returns.</summary>
    public static string CreatedSectionId(int n) =>
        string.Create(CultureInfo.InvariantCulture, $"{{5EC7C4EA-0000-4000-8000-{n:D12}}}{{1}}{{B0}}");

    public Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct)
    {
        CreateSectionCalls.Add((parentId, sectionFileName));
        if ((Failure ?? CreateSectionFailure) is { } failure)
        {
            return Task.FromException<string>(failure);
        }

        var created = CreatedSectionId(CreateSectionCalls.Count);
        OnCreateSection?.Invoke(parentId, sectionFileName, created);
        return Task.FromResult(created);
    }

    /// <summary>Every <c>OpenHierarchy</c> section-group create, in order (story 5.3). It has no fixture: it records and returns <see cref="CreatedGroupId"/>.</summary>
    public List<(string ParentId, string GroupName)> CreateGroupCalls { get; } = [];

    /// <summary>When set, the section-group create alone throws it.</summary>
    public Exception? CreateGroupFailure { get; set; }

    /// <summary>The synthetic ID the <paramref name="n"/>th section-group create (from 1) returns.</summary>
    public static string CreatedGroupId(int n) =>
        string.Create(CultureInfo.InvariantCulture, $"{{6C70C4EA-0000-4000-8000-{n:D12}}}{{1}}{{B0}}");

    public Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct)
    {
        CreateGroupCalls.Add((parentId, groupName));
        if ((Failure ?? CreateGroupFailure) is { } failure)
        {
            return Task.FromException<string>(failure);
        }

        return Task.FromResult(CreatedGroupId(CreateGroupCalls.Count));
    }

    /// <summary>Every <c>OpenHierarchy</c> notebook create, in order (story 5.3). It has no fixture: it records and returns <see cref="CreatedNotebookId"/>.</summary>
    public List<string> CreateNotebookCalls { get; } = [];

    /// <summary>When set, the notebook create alone throws it.</summary>
    public Exception? CreateNotebookFailure { get; set; }

    /// <summary>When set, the notebook create returns its answer instead of <see cref="CreatedNotebookId"/>, after recording the call.</summary>
    public Func<string, string>? OnCreateNotebook { get; set; }

    /// <summary>The synthetic ID the <paramref name="n"/>th notebook create (from 1) returns.</summary>
    public static string CreatedNotebookId(int n) =>
        string.Create(CultureInfo.InvariantCulture, $"{{4B0BC4EA-0000-4000-8000-{n:D12}}}{{1}}{{B0}}");

    public Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct)
    {
        CreateNotebookCalls.Add(folderPath);
        if ((Failure ?? CreateNotebookFailure) is { } failure)
        {
            return Task.FromException<string>(failure);
        }

        return Task.FromResult(OnCreateNotebook?.Invoke(folderPath) ?? CreatedNotebookId(CreateNotebookCalls.Count));
    }

    /// <summary>Every OneDrive check and create (backlog 26), in order, as ("check" or "create", URL).</summary>
    public List<(string Call, string Url)> CloudCalls { get; } = [];

    /// <summary>Answers the OneDrive check with what it returns or throws; by default <c>0x80042006</c>, nothing there.</summary>
    public Func<CancellationToken, Task<string>>? OnCloudCheck { get; set; }

    /// <summary>Answers the OneDrive create with what it returns or throws; by default <see cref="CreatedNotebookId"/> 1.</summary>
    public Func<CancellationToken, Task<string>>? OnCloudCreate { get; set; }

    public Task<string> CheckCloudNotebookAsync(string url, CancellationToken ct)
    {
        CloudCalls.Add(("check", url));
        return OnCloudCheck?.Invoke(ct)
            ?? Task.FromException<string>(new OneNoteException(ErrorCode.Internal, "OpenHierarchy failed: hrFileDoesNotExist (0x80042006).", OneNoteHResults.FileDoesNotExist));
    }

    public Task<string> CreateCloudNotebookAsync(string url, CancellationToken ct)
    {
        CloudCalls.Add(("create", url));
        return OnCloudCreate?.Invoke(ct) ?? Task.FromResult(CreatedNotebookId(1));
    }

    /// <summary>Every <c>OpenPackage</c> call (story 3.8), in order.</summary>
    public List<(string Package, string Destination)> OpenPackageCalls { get; } = [];

    /// <summary>Thrown by <c>OpenPackage</c> when set.</summary>
    public Exception? OpenPackageFailure { get; set; }

    /// <summary>
    /// What <c>OpenPackage</c> does: by default it writes <c>Open Notebook.onetoc2</c> into the destination (as an unpack
    /// would) and returns the destination, as spike 3.1 O1 saw.
    /// </summary>
    public Func<string, string, string>? OnOpenPackage { get; set; }

    public Task<string> OpenPackageAsync(string packagePath, string destinationFolder, CancellationToken ct)
    {
        OpenPackageCalls.Add((packagePath, destinationFolder));
        if ((Failure ?? OpenPackageFailure) is { } failure)
        {
            return Task.FromException<string>(failure);
        }

        if (OnOpenPackage is { } hook)
        {
            return Task.FromResult(hook(packagePath, destinationFolder));
        }

        File.WriteAllText(Path.Combine(destinationFolder, "Open Notebook.onetoc2"), "toc");
        return Task.FromResult(destinationFolder);
    }

    /// <summary>Every <c>OpenHierarchy</c> (open an existing path) call (story 3.8), in order.</summary>
    public List<string> OpenHierarchyCalls { get; } = [];

    /// <summary>Thrown by <c>OpenHierarchy</c> when set.</summary>
    public Exception? OpenHierarchyFailure { get; set; }

    /// <summary>The ID <c>OpenHierarchy</c> returns.</summary>
    public string OpenedId { get; set; } = "{CPY00000-0000-4000-8000-000000000001}{1}{B0}";

    /// <summary>When set, runs inside <c>OpenHierarchy</c> before it answers, with the path and the call's token (story 4.5: a hook to observe, hang or list the opened notebook).</summary>
    public Func<string, CancellationToken, Task>? OnOpenHierarchyCall { get; set; }

    public async Task<string> OpenHierarchyAsync(string path, CancellationToken ct)
    {
        OpenHierarchyCalls.Add(path);
        if (OnOpenHierarchyCall is { } hook)
        {
            await hook(path, ct).ConfigureAwait(false);
        }

        if ((Failure ?? OpenHierarchyFailure) is { } failure)
        {
            throw failure;
        }

        return OpenedId;
    }

    /// <summary>Every <c>UpdatePageContent</c> call, in order (story 2.7). It has no fixture: it records and succeeds.</summary>
    public List<(string PageXml, string ExpectedLastModified)> UpdateCalls { get; } = [];

    /// <summary>When set, <c>UpdatePageContent</c> alone throws it.</summary>
    public Exception? UpdateFailure { get; set; }

    /// <summary>Failures for the next <c>UpdatePageContent</c> calls, one per call, before <see cref="UpdateFailure"/> (story 2.11).</summary>
    public Queue<Exception> UpdateFailures { get; } = new();

    /// <summary>Every <c>DeletePageContent</c> call, in order (story 2.7). It has no fixture: it records and succeeds.</summary>
    public List<(string PageId, string ObjectId, string ExpectedLastModified)> DeleteCalls { get; } = [];

    /// <summary>When set, <c>DeletePageContent</c> alone throws it.</summary>
    public Exception? DeleteFailure { get; set; }

    /// <summary>
    /// When set, <c>WaitForAbandonedWritesAsync</c> waits on it, as if an abandoned write were outstanding until it
    /// completes; when null there is none, and the wait completes at once.
    /// </summary>
    public TaskCompletionSource? AbandonedWrites { get; set; }

    /// <summary>When set, runs inside <c>UpdatePageContent</c> before it answers, with the call's token (story 2.11: a hook to cancel during the call).</summary>
    public Func<CancellationToken, Task>? OnUpdateCall { get; set; }

    /// <summary>What each <c>UpdatePageContent</c> call that returns reports of the page-background switch (backlog 59), in order; none after the queue runs out.</summary>
    public Queue<ColourSwitchOutcome> UpdateOutcomes { get; } = new();

    public async Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct)
    {
        UpdateCalls.Add((pageXml, expectedLastModified));
        if (OnUpdateCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if (Failure is null && UpdateFailures.TryDequeue(out var next))
        {
            throw next;
        }

        if ((Failure ?? UpdateFailure) is { } failure)
        {
            throw failure;
        }

        OnUpdate?.Invoke(pageXml);
        return UpdateOutcomes.TryDequeue(out var outcome) ? outcome : ColourSwitchOutcome.None;
    }

    public Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct)
    {
        DeleteCalls.Add((pageId, objectId, expectedLastModified));
        if ((Failure ?? DeleteFailure) is { } failure)
        {
            return Task.FromException(failure);
        }

        OnDelete?.Invoke(pageId, objectId);
        return Task.CompletedTask;
    }

    /// <summary>Runs with the page and object IDs after each <c>DeletePageContent</c> call that succeeds (story 2.10).</summary>
    public Action<string, string>? OnDelete { get; set; }

    /// <summary>Every <c>UpdateHierarchy</c> call's XML, in order (story 5.4). It has no fixture: it records and succeeds.</summary>
    public List<string> UpdateHierarchyCalls { get; } = [];

    /// <summary>When set, <c>UpdateHierarchy</c> alone throws it.</summary>
    public Exception? UpdateHierarchyFailure { get; set; }

    /// <summary>Runs with the sent XML after each <c>UpdateHierarchy</c> call that succeeds (story 5.4), so a test can serve the changed hierarchy to the read-back.</summary>
    public Action<string>? OnUpdateHierarchy { get; set; }

    /// <summary>When set, runs inside <c>UpdateHierarchy</c> before it answers, with the call's token (a hook to observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnUpdateHierarchyCall { get; set; }

    public async Task UpdateHierarchyAsync(string changesXml, CancellationToken ct)
    {
        UpdateHierarchyCalls.Add(changesXml);
        if (OnUpdateHierarchyCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? UpdateHierarchyFailure) is { } failure)
        {
            throw failure;
        }

        OnUpdateHierarchy?.Invoke(changesXml);
    }

    /// <summary>Every <c>MergeSections</c> call, source then destination, in order (story 3.6). It has no fixture: it records and succeeds.</summary>
    public List<(string SourceId, string DestinationId)> MergeSectionsCalls { get; } = [];

    /// <summary>When set, <c>MergeSections</c> alone throws it, after <see cref="OnMergeSectionsCall"/> (a partial copy first, if the hook makes one).</summary>
    public Exception? MergeSectionsFailure { get; set; }

    /// <summary>
    /// Runs with the source and destination after each <c>MergeSections</c> call that succeeds, so a test can copy the
    /// source's pages into the destination under new IDs, as OneNote does (spike 3.1 Implication 4).
    /// </summary>
    public Action<string, string>? OnMergeSections { get; set; }

    /// <summary>When set, runs inside <c>MergeSections</c> before it answers, with the call's token (a hook to make a partial copy, observe or cancel).</summary>
    public Func<CancellationToken, Task>? OnMergeSectionsCall { get; set; }

    public async Task MergeSectionsAsync(string sourceId, string destinationId, CancellationToken ct)
    {
        MergeSectionsCalls.Add((sourceId, destinationId));
        if (OnMergeSectionsCall is { } hook)
        {
            await hook(ct).ConfigureAwait(false);
        }

        if ((Failure ?? MergeSectionsFailure) is { } failure)
        {
            throw failure;
        }

        OnMergeSections?.Invoke(sourceId, destinationId);
    }

    /// <summary>Every <c>DeleteHierarchy</c> call, in order (story 5.5). It has no fixture: it records and succeeds.</summary>
    public List<(string ObjectId, string ExpectedLastModified, bool Permanent)> DeleteHierarchyCalls { get; } = [];

    /// <summary>When set, <c>DeleteHierarchy</c> alone throws it.</summary>
    public Exception? DeleteHierarchyFailure { get; set; }

    /// <summary>Runs with the object ID after each <c>DeleteHierarchy</c> call that succeeds (story 5.5), so a test can move it to the recycle bin.</summary>
    public Action<string>? OnDeleteHierarchy { get; set; }

    public Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct)
    {
        DeleteHierarchyCalls.Add((objectId, expectedLastModified, permanent));
        if ((Failure ?? DeleteHierarchyFailure) is { } failure)
        {
            return Task.FromException(failure);
        }

        OnDeleteHierarchy?.Invoke(objectId);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Every <c>Publish</c> call, in order, with its format (stories 5.6 and 3.3). It has no fixture: by default it writes
    /// <see cref="PublishedBytes"/> to the target.
    /// </summary>
    public List<(string ObjectId, string TargetPath, ExportFormat Format)> PublishCalls { get; } = [];

    /// <summary>When set, <c>Publish</c> alone throws it, writing nothing.</summary>
    public Exception? PublishFailure { get; set; }

    /// <summary>What a successful <c>Publish</c> writes; null writes nothing (a file that never lands), empty an empty file.</summary>
    public byte[]? PublishedBytes { get; set; } = [0x4F, 0x4E, 0x45, 0x21];

    /// <summary>When set, runs instead of the default file write, with the call's arguments and token.</summary>
    public Func<string, string, CancellationToken, Task>? OnPublish { get; set; }

    public async Task PublishAsync(string objectId, string targetPath, ExportFormat format, CancellationToken ct)
    {
        PublishCalls.Add((objectId, targetPath, format));
        if ((Failure ?? PublishFailure) is { } failure)
        {
            throw failure;
        }

        if (OnPublish is { } hook)
        {
            await hook(objectId, targetPath, ct).ConfigureAwait(false);
            return;
        }

        if (PublishedBytes is { } bytes)
        {
            await File.WriteAllBytesAsync(targetPath, bytes, ct).ConfigureAwait(false);
        }
    }

    public Task WaitForAbandonedWritesAsync(CancellationToken ct) =>
        AbandonedWrites is { } pending ? pending.Task.WaitAsync(ct) : Task.CompletedTask;

    /// <summary>The modal-box check's answer (#340); null (can't tell) by default.</summary>
    public bool? ModalBox { get; set; }

    public bool? IsShowingModalBox() => ModalBox;

    private static string Bool(bool value) => value ? "true" : "false";

    private Task<string> Serve(string asyncMethod, params string?[] args)
    {
        if (Failure is not null)
        {
            return Task.FromException<string>(Failure);
        }

        var method = asyncMethod[..^"Async".Length];
        if (!fixtures.Entries.TryGetValue(FixtureManifest.Key(method, [.. args.Select(a => a ?? string.Empty)]), out var entry))
        {
            // OneNote's own words for an unknown ID (hrObjectDoesNotExist); no content in the message (AD-9).
            return Task.FromException<string>(new OneNoteException(
                ErrorCode.ObjectNotFound,
                $"{method} failed: hrObjectDoesNotExist (0x80042014).",
                unchecked((int)0x80042014)));
        }

        if (entry.Error is { } error)
        {
            return Task.FromException<string>(new OneNoteException(
                Enum.Parse<ErrorCode>(error.Code),
                error.Message,
                error.HResult is null ? null : unchecked((int)uint.Parse(error.HResult.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
        }

        return Task.FromResult(fixtures.Read(entry.File!));
    }

    private sealed class Fixtures
    {
        private readonly string directory;
        private readonly Dictionary<string, string> texts = new(StringComparer.Ordinal);

        private Fixtures(string directory, FixtureManifest manifest)
        {
            this.directory = directory;
            Manifest = manifest;
            Entries = manifest.Entries.ToDictionary(e => e.Key, StringComparer.Ordinal);
        }

        public FixtureManifest Manifest { get; }

        public Dictionary<string, FixtureEntry> Entries { get; }

        public static Fixtures Load(string directory) =>
            new(directory, FixtureManifest.Load(Path.Combine(directory, FixtureManifest.FileName)));

        public string Read(string relativePath)
        {
            lock (texts)
            {
                if (!texts.TryGetValue(relativePath, out var text))
                {
                    // UTF-8 without a BOM, as the capture writes it: the bytes on disk are the string served.
                    text = File.ReadAllText(Path.Combine(directory, relativePath), new System.Text.UTF8Encoding(false));
                    texts.Add(relativePath, text);
                }

                return text;
            }
        }
    }
}
