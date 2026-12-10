using System.Text.Json;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// #337: approving a new export folder from the chat. <c>publish</c> to a folder outside every export root asks the user,
/// through the dialog or the in-chat form, once every other step-1 check passed; an Allow adds the folder to exportRoots, and
/// a revoke takes it out again while it keeps protecting. Against <see cref="FakeGateway"/> (notebook W with a plain, a
/// protected and a locked section, a page in each), a temporary settings folder and a made-up machine
/// (<see cref="ExportFolderEnvironment"/>), so nothing looks at the real user's folders.
/// </summary>
public sealed class ExportFolderApprovalTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string VaultId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LockedId = "{SL000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string PageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000001}";
    private const string VaultPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000002}";
    private const string LockedPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000003}";
    private const string Date = "2026-11-16T00:00:00.000Z";

    private static readonly ProcessIdentity AskerId = new(1111, new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc));
    private static readonly ProcessIdentity AnswererId = new(2222, new DateTime(2026, 12, 6, 8, 0, 1, DateTimeKind.Utc));

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly WriteLock writeLock = new($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}");

    public ExportFolderApprovalTests()
    {
        Directory.CreateDirectory(temp.Combine("cfg"));
        Directory.CreateDirectory(Approved);
        WriteSettings(Root);
        OpenNotebooks();

        gateway.Parents[NotebookId] = string.Empty;
        foreach (var id in new[] { SectionId, VaultId, LockedId })
        {
            gateway.Parents[id] = NotebookId;
        }

        gateway.Parents[PageId] = SectionId;
        gateway.Parents[VaultPageId] = VaultId;
        gateway.Parents[LockedPageId] = LockedId;
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" lastModifiedTime=\"{Date}\" />");
        Self(SectionId, $"<one:Section {Ns} name=\"Open\" ID=\"{SectionId}\" path=\"{NotebookPath}\\Open.one\" lastModifiedTime=\"{Date}\" />");
        Self(VaultId, $"<one:Section {Ns} name=\"Vault\" ID=\"{VaultId}\" path=\"{NotebookPath}\\Vault.one\" encrypted=\"true\" lastModifiedTime=\"{Date}\" />");
        Self(LockedId, $"<one:Section {Ns} name=\"Locked\" ID=\"{LockedId}\" path=\"{NotebookPath}\\Locked.one\" encrypted=\"true\" locked=\"true\" lastModifiedTime=\"{Date}\" />");
        foreach (var id in new[] { PageId, VaultPageId })
        {
            Self(id, $"<one:Page {Ns} ID=\"{id}\" name=\"Secret title\" lastModifiedTime=\"{Date}\" />");
        }
    }

    public void Dispose() => temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The export root the user wrote by hand.</summary>
    private string Root => temp.Combine("exports");

    /// <summary>An existing folder outside every root, the one the user is asked about.</summary>
    private string Approved => temp.Combine("approved");

    private string CanonicalApproved => FilePathGate.Canonical(Approved, out _)!;

    private string SettingsPath => temp.Combine(@"cfg\settings.json");

    private SettingsStore Store => new(SettingsPath, temp.Combine(@"cfg\journal"), temp.Combine(@"cfg\opened"));

    private SettingsWriter Writer => new(Store, clock);

    /// <summary>A made-up machine: its system and profile folders are under the temporary folder's "machine" folder.</summary>
    private ExportFolderEnvironment Machine => new()
    {
        SystemFolders = [temp.Combine(@"machine\Windows")],
        UserProfile = temp.Combine(@"machine\Users\me"),
        ProfilesDirectory = temp.Combine(@"machine\Users"),
        Downloads = Approved,
        LongPath = p => p,
        IsRemovable = _ => false,
    };

    private ExportFolderApproval Approval(ExportFolderEnvironment? machine = null, OneDriveFolders? oneDrive = null) =>
        new(gateway, Writer, clock, () => oneDrive ?? OneDriveFolders.None, () => machine ?? Machine);

    private PublishUseCase UseCase(ExportFolderApproval? approval = null, bool guard = false)
    {
        var rootGuard = guard ? new ExportRootGuard(gateway, clock) : null;
        return new PublishUseCase(
            gateway,
            new ReadAccess(gateway, Store.Read, Writer, clock, rootGuard),
            Store.Read,
            new WritePipeline(writeLock, gateway, null, Store.Read, TimeProvider.System, guard: rootGuard),
            TimeProvider.System,
            TimeSpan.FromMilliseconds(10),
            approval ?? Approval());
    }

    private Task<ToolSuccess> PublishAsync(string objectId, string path, IGrantPrompt? prompt, ExportFolderApproval? approval = null, bool guard = false) =>
        UseCase(approval, guard).ExecuteAsync(new ToolCallContext("t", Prompt: prompt), objectId, path, ExportFormat.Pdf, Ct);

    private async Task<OneNoteException> RefusedAsync(string objectId, string path, IGrantPrompt? prompt, ExportFolderApproval? approval = null, bool guard = false) =>
        await Assert.ThrowsAnyAsync<OneNoteException>(() => PublishAsync(objectId, path, prompt, approval, guard));

    private void WriteSettings(params string[] roots) =>
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Dictionary<string, object> { ["schemaVersion"] = 1, ["exportRoots"] = roots }));

    private void Self(string id, string xml) => gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    /// <summary>OneNote's open notebooks: W, and any others at <paramref name="paths"/>.</summary>
    private void OpenNotebooks(params string[] paths) =>
        gateway.Hierarchies[(string.Empty, HierarchyScope.Notebooks)] = "<?xml version=\"1.0\"?>\n"
            + $"<one:Notebooks {Ns}><one:Notebook name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />"
            + string.Concat(paths.Select((p, i) => $"<one:Notebook name=\"N{i}\" nickname=\"N{i}\" ID=\"{{NB{i}}}{{1}}{{B0}}\" path=\"{p}\" />"))
            + "</one:Notebooks>";

    private PermissionRequests Process(ProcessIdentity identity, ConnectionRole role, ExportFolderApproval? approval = null)
    {
        var connection = new FormConnection();
        connection.Decide(role);
        var writer = Writer;
        return new PermissionRequests(ApprovalsStore.For(writer, clock), identity, clock, gateway, writer, connection, exportFolders: approval ?? Approval());
    }

    // --- The dialog ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Allow_AddsTheFolderAfterTheRootsTheUserWrote_AndTheExportLandsThere()
    {
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted);

        var result = await PublishAsync(PageId, Path.Combine(Approved, "Trip.pdf"), prompt);

        var asked = Assert.Single(prompt.Asked);
        Assert.Equal(CanonicalApproved, asked.Folder);
        Assert.Equal("Downloads", asked.KnownName);
        Assert.Equal(Path.Combine(CanonicalApproved, "Trip.pdf"), result.Meta.OutputPath);
        Assert.True(File.Exists(Path.Combine(Approved, "Trip.pdf")));
        var roots = Store.Read().ExportRoots;
        Assert.Equal([Root, CanonicalApproved], roots.Paths);
        var record = Assert.Single(roots.ChatFolders);
        Assert.Equal((CanonicalApproved, GrantedVia.Elicitation, (string?)null), (record.Folder, record.GrantedVia, record.Prompt));
    }

    [Fact]
    public async Task Allow_WithNoRootsWritten_WritesOnlyTheNewFolder_AndTheDefaultStaysImplicit()
    {
        File.WriteAllText(SettingsPath, """{"schemaVersion": 1}""");

        await PublishAsync(PageId, Path.Combine(Approved, "Trip.pdf"), new ScriptedPrompt(GrantPromptStatus.Accepted));

        using var file = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal([CanonicalApproved], file.RootElement.GetProperty("exportRoots").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([ExportRoots.DefaultPath(), CanonicalApproved], Store.Read().ExportRoots.Paths);
    }

    [Fact]
    public async Task TheImplicitDefault_StaysFirst_WhenTheUserAddsARootByHandLater()
    {
        File.WriteAllText(SettingsPath, """{"schemaVersion": 1}""");
        await PublishAsync(PageId, Path.Combine(Approved, "Trip.pdf"), new ScriptedPrompt(GrantPromptStatus.Accepted));
        var other = Directory.CreateDirectory(temp.Combine("other")).FullName;

        WriteSettingsKeepingRecords(CanonicalApproved, other);

        var snapshot = Store.Read();
        Assert.Equal([ExportRoots.DefaultPath(), CanonicalApproved, other], snapshot.ExportRoots.Paths);
        Assert.Contains(ExportRoots.DefaultPath(), Protection.RootsOf(snapshot));
    }

    [Fact]
    public void AnEmptyRootListTheUserWrote_GetsNoDefault_EvenWithRecords()
    {
        File.WriteAllText(SettingsPath, """{"schemaVersion": 1, "exportRoots": [], "exportRootsAdded": {"D:/x": {"grantedAt": "2026-12-10T00:00:00.000Z", "grantedVia": "elicitation"}}}""");

        var snapshot = Store.Read();
        Assert.True(snapshot.Status == SettingsStatus.Ok, snapshot.Reason);
        Assert.Empty(snapshot.ExportRoots.Paths);
    }

    [Fact]
    public async Task AClientThatCantAsk_IsNotMadeToReadOneNote()
    {
        await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(GrantPromptStatus.Unsupported));

        Assert.DoesNotContain(gateway.Calls, c => c.Scope == HierarchyScope.Notebooks);
    }

    [Fact]
    public async Task ASecondExportToTheSameFolder_AsksNothing()
    {
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted);
        await PublishAsync(PageId, Path.Combine(Approved, "one.pdf"), prompt);
        await PublishAsync(PageId, Path.Combine(Approved, @"sub\two.pdf"), prompt);

        Assert.Single(prompt.Asked);
    }

    [Theory]
    [InlineData(GrantPromptStatus.Declined)]
    [InlineData(GrantPromptStatus.Cancelled)]
    public async Task DeclineOrCancel_IsExportPathNotAllowed_Retryable_AndNothingChanges(GrantPromptStatus status)
    {
        var before = File.ReadAllText(SettingsPath);

        var error = await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(status));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.True(error.Retryable);
        Assert.Equal(before, File.ReadAllText(SettingsPath));
        Assert.Empty(gateway.PublishCalls);
    }

    [Fact]
    public async Task AClientThatCantAsk_GetsTodaysRefusal_NotRetryable()
    {
        var error = await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(GrantPromptStatus.Unsupported));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.False(error.Retryable);
        Assert.Equal(ExportTarget.NotAllowedUserAction, error.UserAction);
    }

    [Fact]
    public async Task NoPromptAtAll_IsTodaysRefusal_AndOneNoteIsNotAskedForItsNotebooks()
    {
        var error = await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), prompt: null);

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.False(error.Retryable);
        Assert.DoesNotContain(gateway.Calls, c => c.Scope == HierarchyScope.Notebooks);
    }

    [Theory]
    [InlineData(LockedPageId, ErrorCode.SectionLocked)]
    [InlineData(VaultPageId, ErrorCode.ReadNotGranted)]
    public async Task ALockedOrUngrantedSection_IsRefusedBeforeAnyQuestion(string pageId, ErrorCode code)
    {
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted);

        var error = await RefusedAsync(pageId, Path.Combine(Approved, "x.pdf"), prompt);

        Assert.Equal(code, error.Code);
        Assert.Empty(prompt.Asked);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
    }

    [Fact]
    public async Task AFolderNeverOffered_IsRefusedWithoutAQuestion_NamingTheReason()
    {
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted);

        var error = await RefusedAsync(PageId, temp.Combine(@"cfg\x.pdf"), prompt);

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.False(error.Retryable);
        Assert.Contains(ExportFolders.Reason(ExportFolderRefusal.OwnFolder), error.Message, StringComparison.Ordinal);
        Assert.Empty(prompt.Asked);
    }

    [Fact]
    public async Task AFileOutsideTheRoots_IsNeverProbedBeforeApproval_AndIsFileExistsAfter()
    {
        var target = Path.Combine(Approved, "taken.pdf");
        File.WriteAllText(target, "x");

        // Fable F6: declined, the answer is the folder's, not whether a file is there.
        var declined = await RefusedAsync(PageId, target, new ScriptedPrompt(GrantPromptStatus.Declined));
        Assert.Equal(ErrorCode.ExportPathNotAllowed, declined.Code);

        var allowed = await RefusedAsync(PageId, target, new ScriptedPrompt(GrantPromptStatus.Accepted));
        Assert.Equal(ErrorCode.FileExists, allowed.Code);
        Assert.Single(Store.Read().ExportRoots.ChatFolders);
    }

    [Fact]
    public async Task ANotebookOpenedUnderTheFolderWhileTheUserDecides_RefusesTheApproval()
    {
        // Fable F5: the open notebooks are read again after the answer, and the folder checked inside the settings lock.
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted, () => OpenNotebooks(Path.Combine(Approved, "Mine")));

        var error = await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), prompt);

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.Contains(ExportFolders.Reason(ExportFolderRefusal.Notebook), error.Message, StringComparison.Ordinal);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
    }

    [Fact]
    public async Task OneNoteCantListItsNotebooks_RefusesTheApproval()
    {
        var prompt = new ScriptedPrompt(GrantPromptStatus.Accepted, () => gateway.Hierarchies.Remove((string.Empty, HierarchyScope.Notebooks)));
        gateway.OnGetHierarchy = (id, scope) =>
        {
            if (scope == HierarchyScope.Notebooks && !gateway.Hierarchies.ContainsKey((string.Empty, HierarchyScope.Notebooks)))
            {
                throw new OneNoteException(ErrorCode.OneNoteNotRunning, "OneNote isn't running.");
            }
        };

        await Assert.ThrowsAnyAsync<OneNoteException>(() => PublishAsync(PageId, Path.Combine(Approved, "x.pdf"), prompt));

        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
    }

    // --- The in-chat form ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Form_TheRefusalCarriesARequest_TheAllowAddsTheFolder_AndTheRetryGoesThrough()
    {
        var asker = Process(AskerId, ConnectionRole.Asker);
        var answerer = Process(AnswererId, ConnectionRole.Answerer);
        var prompt = new FormGrantPrompt(asker, "publish");
        var path = Path.Combine(Approved, "Trip.pdf");

        var pending = await RefusedAsync(PageId, path, prompt);
        Assert.Equal(ErrorCode.ExportPathNotAllowed, pending.Code);
        Assert.True(pending.Retryable);
        Assert.Matches("^[0-9a-f]{16}$", pending.PermissionRequestId);
        Assert.DoesNotContain(CanonicalApproved, pending.UserAction, StringComparison.OrdinalIgnoreCase);

        var words = answerer.Get(pending.PermissionRequestId!);
        Assert.Equal("Allow exports to your Downloads folder?", words.Title);
        Assert.Contains(CanonicalApproved, words.Message, StringComparison.Ordinal);

        await answerer.AnswerAsync(pending.PermissionRequestId!, allow: true, lifetime: null, Ct);
        var record = Assert.Single(Store.Read().ExportRoots.ChatFolders);
        Assert.Equal(GrantedVia.FormPrompt, record.Prompt);

        await PublishAsync(PageId, path, prompt);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Form_Deny_TheNextRetryIsDeclinedOnce_ThenAsksAgain()
    {
        var asker = Process(AskerId, ConnectionRole.Asker);
        var answerer = Process(AnswererId, ConnectionRole.Answerer);
        var prompt = new FormGrantPrompt(asker, "publish");
        var path = Path.Combine(Approved, "x.pdf");
        var first = await RefusedAsync(PageId, path, prompt);
        await answerer.AnswerAsync(first.PermissionRequestId!, allow: false, lifetime: null, Ct);

        var denied = await RefusedAsync(PageId, path, prompt);
        Assert.Equal(ErrorCode.ExportPathNotAllowed, denied.Code);
        Assert.Null(denied.PermissionRequestId);
        Assert.Contains("denied", denied.Message, StringComparison.Ordinal);

        var again = await RefusedAsync(PageId, path, prompt);
        Assert.NotNull(again.PermissionRequestId);
        Assert.NotEqual(first.PermissionRequestId, again.PermissionRequestId);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
    }

    [Fact]
    public async Task Form_AnAnswerWhenTheFolderNoLongerPasses_IsRefused_AndTheRequestStaysPending()
    {
        var asker = Process(AskerId, ConnectionRole.Asker);
        var answerer = Process(AnswererId, ConnectionRole.Answerer);
        var pending = await RefusedAsync(PageId, Path.Combine(Approved, "x.pdf"), new FormGrantPrompt(asker, "publish"));
        OpenNotebooks(Path.Combine(Approved, "Mine"));

        var error = await Assert.ThrowsAnyAsync<OneNoteException>(() => answerer.AnswerAsync(pending.PermissionRequestId!, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.Equal("pending", answerer.Get(pending.PermissionRequestId!).Status);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
    }

    // --- Removing it -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Revoke_TakesTheFolderOutOfTheRoots_ItKeepsProtecting_AndListGrantsNoLongerShowsIt()
    {
        await PublishAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(GrantPromptStatus.Accepted));
        var listed = (await new ListGrantsUseCase(gateway, Store.Read, clock).ExecuteAsync(new ToolCallContext("t"), Ct)).Meta.Grants!;
        var row = Assert.Single(listed, g => g.Kind == ListGrantsUseCase.ExportFolderKind);
        Assert.Equal(CanonicalApproved, row.Key);

        var asker = Process(AskerId, ConnectionRole.Asker);
        var answerer = Process(AnswererId, ConnectionRole.Answerer);
        var request = asker.RequestRevoke(PermissionRequests.ExportFolderKind, CanonicalApproved);
        Assert.Equal("Stop Claude saving exports in this folder?", answerer.Get(request.PermissionRequestId).Title);
        await answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct);

        var snapshot = Store.Read();
        Assert.Equal([Root], snapshot.ExportRoots.Paths);
        Assert.Empty(snapshot.ExportRoots.ChatFolders);
        Assert.Equal([CanonicalApproved], snapshot.ExportRoots.RetiredFolders);
        Assert.Contains(CanonicalApproved, Protection.RootsOf(snapshot));
        listed = (await new ListGrantsUseCase(gateway, Store.Read, clock).ExecuteAsync(new ToolCallContext("t"), Ct)).Meta.Grants!;
        Assert.DoesNotContain(listed, g => g.Kind == ListGrantsUseCase.ExportFolderKind);
    }

    [Fact]
    public void Revoke_OfARootTheUserWrote_IsRefused()
    {
        var error = Assert.Throws<OneNoteException>(() => Process(AskerId, ConnectionRole.Asker).RequestRevoke(PermissionRequests.ExportFolderKind, Root));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
    }

    [Fact]
    public async Task ARevokedFolderThatNowHoldsANotebook_DoesntBlockWrites()
    {
        // Fable F1: a retired folder protects, but trips no write-blocking guard.
        await PublishAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(GrantPromptStatus.Accepted));
        Writer.RevokeExportRoot(CanonicalApproved, clock.GetUtcNow());
        OpenNotebooks(Path.Combine(Approved, "Mine"));

        await PublishAsync(PageId, "y.pdf", prompt: null, guard: true);

        Assert.True(File.Exists(Path.Combine(Root, "y.pdf")));
    }

    [Fact]
    public async Task ALiveChatFolderThatNowHoldsANotebook_BlocksWrites_AndSaysHowToRemoveIt()
    {
        await PublishAsync(PageId, Path.Combine(Approved, "x.pdf"), new ScriptedPrompt(GrantPromptStatus.Accepted));
        OpenNotebooks(Path.Combine(Approved, "Mine"));

        var error = await RefusedAsync(PageId, "y.pdf", prompt: null, guard: true);

        Assert.Equal(ErrorCode.SettingsInvalid, error.Code);
        Assert.Contains("grantKind exportFolder", error.UserAction, StringComparison.Ordinal);
    }

    // --- The settings records (Fable F8, F10) --------------------------------------------------------------------------

    [Fact]
    public void ARecord_CountsOnlyWhileItsFolderIsARoot_AndReApprovalClearsRevokedAt()
    {
        var approval = Approval();
        var candidate = new ExportFolderCandidate("x", CanonicalApproved, CanonicalApproved);
        var xml = gateway.Hierarchies[(string.Empty, HierarchyScope.Notebooks)];

        approval.Save(candidate, xml, prompt: null);
        Assert.Single(Store.Read().ExportRoots.ChatFolders);

        // Removed by hand from exportRoots: reads as revoked, and keeps protecting.
        WriteSettingsKeepingRecords(Root);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);
        Assert.Equal([CanonicalApproved], Store.Read().ExportRoots.RetiredFolders);

        // Back in exportRoots by hand, but revoked from the chat: still retired.
        approval.Save(candidate, xml, prompt: null);
        Writer.RevokeExportRoot(CanonicalApproved, clock.GetUtcNow());
        WriteSettingsKeepingRecords(Root, CanonicalApproved);
        Assert.Empty(Store.Read().ExportRoots.ChatFolders);

        // Approved again: the record is replaced, revokedAt gone.
        approval.Save(candidate, xml, prompt: GrantedVia.FormPrompt);
        var record = Assert.Single(Store.Read().ExportRoots.ChatFolders);
        Assert.Null(record.RevokedAt);
        Assert.Equal(GrantedVia.FormPrompt, record.Prompt);
        Assert.DoesNotContain("revokedAt", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void AFailingRecheckInsideTheLock_WritesNothing()
    {
        var before = File.ReadAllText(SettingsPath);
        var notebooks = "<?xml version=\"1.0\"?>\n" + $"<one:Notebooks {Ns}><one:Notebook name=\"M\" ID=\"{{M}}{{1}}{{B0}}\" path=\"{Path.Combine(Approved, "Mine")}\" /></one:Notebooks>";

        Assert.Throws<OneNoteException>(() => Approval().Save(new ExportFolderCandidate("x", CanonicalApproved, CanonicalApproved), notebooks, prompt: null));

        Assert.Equal(before, File.ReadAllText(SettingsPath));
    }

    [Theory]
    [InlineData("""{"schemaVersion": 1, "exportRootsAdded": {"C:\\a": {"grantedAt": "2026-12-10T00:00:00.000Z", "grantedVia": "elicitation"}, "c:\\A\\": {"grantedAt": "2026-12-10T00:00:00.000Z", "grantedVia": "elicitation"}}}""")]
    [InlineData("""{"schemaVersion": 1, "exportRootsAdded": {"C:\\a": {"grantedAt": "2026-12-10T00:00:00.000Z", "grantedVia": "cli"}}}""")]
    [InlineData("""{"schemaVersion": 1, "exportRootsAdded": {"relative": {"grantedAt": "2026-12-10T00:00:00.000Z", "grantedVia": "elicitation"}}}""")]
    [InlineData("""{"schemaVersion": 1, "exportRootsAdded": []}""")]
    public void AMalformedExportRootsAdded_MakesTheFileInvalid(string json)
    {
        File.WriteAllText(SettingsPath, json);

        Assert.Equal(SettingsStatus.Invalid, Store.Read().Status);
    }

    // --- The words -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Downloads", false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public void TheQuestion_ShowsTheFullPath_AndSaysWhenItSyncsOrIsRemovable(string? known, bool synced, bool removable)
    {
        var question = new ExportFolderQuestion(@"D:TripsExports", @"D:TripsExports", known, synced, removable);

        var title = PermissionWords.ExportFolderTitle(question);
        var dialog = PermissionWords.ExportFolder(question);
        var form = PermissionWords.ExportFolder(question, "Allow", "Deny", form: true);

        Assert.Equal(known is null ? "Allow exports to this folder?" : "Allow exports to your Downloads folder?", title);
        Assert.Contains(@"D:TripsExports", dialog, StringComparison.Ordinal);
        Assert.Equal(synced, dialog.Contains("synced to OneDrive", StringComparison.Ordinal));
        Assert.Equal(removable, dialog.Contains("removable drive", StringComparison.Ordinal));
        Assert.Contains("settings.json", dialog, StringComparison.Ordinal);
        Assert.Contains("ask Claude to remove the export folder", form, StringComparison.Ordinal);
        Assert.StartsWith(title + " ", Server.Grants.ElicitationGrantPrompt.ExportFolderRequest(question).Message, StringComparison.Ordinal);
        Assert.Empty(Server.Grants.ElicitationGrantPrompt.ExportFolderRequest(question).RequestedSchema!.Properties);
    }

    private void WriteSettingsKeepingRecords(params string[] roots)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        node["exportRoots"] = new System.Text.Json.Nodes.JsonArray([.. roots.Select(r => (System.Text.Json.Nodes.JsonNode?)r)]);
        File.WriteAllText(SettingsPath, node.ToJsonString());
    }

    /// <summary>A prompt that answers the export-folder question with <paramref name="status"/>, after <paramref name="meanwhile"/>.</summary>
    private sealed class ScriptedPrompt(GrantPromptStatus status, Action? meanwhile = null) : IGrantPrompt
    {
        public List<ExportFolderQuestion> Asked { get; } = [];

        public bool CanAskExportFolder => status != GrantPromptStatus.Unsupported;

        public Task<GrantPromptResult> AskAsync(GrantQuestion question, CancellationToken ct) => throw new InvalidOperationException("no read question expected");

        public Task<GrantPromptResult> AskWriteAsync(WriteGrantQuestion question, CancellationToken ct) => throw new InvalidOperationException("no write question expected");

        public Task<GrantPromptResult> AskExportFolderAsync(ExportFolderQuestion question, CancellationToken ct)
        {
            Asked.Add(question);
            meanwhile?.Invoke();
            return Task.FromResult(new GrantPromptResult(status));
        }
    }
}
