using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// Entry 13: the form route's four remaining kinds (AD-6 Approval lifecycle): the permanent-delete confirmation, new file
/// paths and links, the new notebook's folder, and removing a grant. An asker and an answerer (two
/// <see cref="PermissionRequests"/> with their own identities and roles) share one temporary settings folder, a fake clock
/// and a scripted notebook ("Notebook A"). One test per row of the plan's I/O matrix, at least.
/// </summary>
public sealed class FormKindsTests : IDisposable
{
    private static readonly ProcessIdentity AskerId = new(3111, new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc));
    private static readonly ProcessIdentity AnswererId = new(3222, new DateTime(2026, 12, 6, 8, 0, 1, DateTimeKind.Utc));

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly V gateway = new();
    private readonly SettingsStore settings;
    private readonly SettingsWriter writer;
    private readonly ApprovalsStore store;
    private readonly PermissionRequests asker;
    private readonly PermissionRequests answerer;
    private readonly List<FolderAnswerCheck> folderChecks = [];
    private OneNoteException? folderRefusal;
    private string? missingFolder;

    public FormKindsTests()
    {
        File.WriteAllText(temp.Combine("settings.json"), """{"schemaVersion": 1}""");
        settings = new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal"));
        writer = new SettingsWriter(settings, clock);
        store = ApprovalsStore.For(writer, clock);
        asker = Process(AskerId, ConnectionRole.Asker);
        answerer = Process(AnswererId, ConnectionRole.Answerer);
    }

    public void Dispose() => temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NotebookKey => GrantKeys.NotebookKey(V.NotebookPath);

    private PermissionRequests Process(ProcessIdentity identity, ConnectionRole role)
    {
        var connection = new FormConnection();
        connection.Decide(role);
        return new PermissionRequests(store, identity, clock, gateway, writer, connection, (answer, _) =>
        {
            folderChecks.Add(answer);
            if (missingFolder is { } missing && !answer.CreateFolder)
            {
                return Task.FromException(new MissingFolderException(missing, Path.Combine(missing, answer.NotebookName)));
            }

            return folderRefusal is { } refusal ? Task.FromException(refusal) : Task.CompletedTask;
        });
    }

    // --- Permanent delete ------------------------------------------------------------------------------------------------

    private static PermanentDeleteQuestion DeleteQuestion(string name = "Open page", string? notebookKey = null) =>
        new(V.OpenPageId, "page", name, "Notebook A", V.NotebookPath, "Open", NotebookKey: notebookKey ?? NotebookKey);

    private static PermanentDeleteUnconfirmed Unconfirmed(PermanentDeleteQuestion question, Action? confirm = null) =>
        new(question, V.NotebookId, confirm ?? (() => { }));

    private async Task<OneNoteException?> AskerDeleteAsync(PermanentDeleteQuestion? question = null)
    {
        try
        {
            await PermanentDeleteDialog.AskAsync(new FormGrantPrompt(asker, "permanently_delete_object"), Unconfirmed(question ?? DeleteQuestion()), Ct);
            return null;
        }
        catch (OneNoteException ex)
        {
            return ex;
        }
    }

    [Fact]
    public async Task Delete_OnTheAsker_IsPermanentDeleteNotGranted_Retryable_WithARequestId_AndTheSameRequestOnARetry()
    {
        var first = await AskerDeleteAsync();
        var second = await AskerDeleteAsync();

        Assert.Equal(ErrorCode.PermanentDeleteNotGranted, first!.Code);
        Assert.True(first.Retryable);
        Assert.Matches("^[0-9a-f]{16}$", first.PermissionRequestId);
        Assert.Contains("request_permission", first.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("Open page", first.Message + first.UserAction, StringComparison.Ordinal);
        Assert.Equal(first.PermissionRequestId, second!.PermissionRequestId);
        var made = Assert.Single(store.Read());
        Assert.Equal((PermissionKinds.Delete, V.OpenPageId, NotebookKey), (made.Kind, made.Key, made.NotebookKey));
    }

    [Fact]
    public async Task Delete_TheFormIsOneClick_WithItsButtons()
    {
        // Changed 2026-12-06 (Phill, story #255 live check): nothing is typed.
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;

        var view = answerer.Get(id);

        Assert.Equal(("Delete for good", "Cancel"), (view.AllowLabel, view.DenyLabel));
        Assert.Contains("Its title is \"Open page\"", view.Message, StringComparison.Ordinal);
        Assert.Contains("recovery journal for 30 days", view.Message, StringComparison.Ordinal);
        Assert.Contains("Delete for good to delete it for good, this once. Cancel to keep it.", view.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("type", view.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delete_Allow_TheRetryIsConfirmedOnce_ThenAsksAgain()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        var answered = await answerer.AnswerAsync(id, new PermissionAnswer(true), Ct);

        await PermanentDeleteDialog.AskAsync(new FormGrantPrompt(asker, "permanently_delete_object"), Unconfirmed(DeleteQuestion()), Ct);
        var again = await AskerDeleteAsync();

        Assert.Equal("allowed", answered.Status);
        Assert.Equal(ErrorCode.PermanentDeleteNotGranted, again!.Code);
        Assert.NotEqual(id, again.PermissionRequestId);
    }

    [Fact]
    public async Task Delete_Deny_IsARefusal_Retryable()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);

        var refused = await AskerDeleteAsync();

        Assert.Equal(ErrorCode.PermanentDeleteNotGranted, refused!.Code);
        Assert.True(refused.Retryable);
        Assert.Contains("cancelled it in the permission form", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_ANameChangedBeforeTheRetry_DropsTheApproval_AndAsksAgain()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        await answerer.AnswerAsync(id, new PermissionAnswer(true), Ct);

        var renamed = await AskerDeleteAsync(DeleteQuestion("Renamed"));
        var original = await AskerDeleteAsync();

        Assert.NotEqual(id, renamed!.PermissionRequestId);
        Assert.NotNull(original); // the approval was used up by the mismatch
    }

    [Fact]
    public async Task Delete_TheApprovalLastsFiveMinutesFromTheAnswer_NotFromTheRequest()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        clock.Advance(TimeSpan.FromMinutes(4));
        await answerer.AnswerAsync(id, new PermissionAnswer(true), Ct);

        clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));

        Assert.Null(await AskerDeleteAsync());
    }

    [Fact]
    public async Task Delete_AnApprovalUnusedForFiveMinutes_Lapses_AndTheRetryIsANewRequest()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        await answerer.AnswerAsync(id, new PermissionAnswer(true), Ct);

        clock.Advance(TimeSpan.FromMinutes(5));
        var lapsed = await AskerDeleteAsync();

        Assert.Equal(ErrorCode.PermanentDeleteNotGranted, lapsed!.Code);
        Assert.NotEqual(id, lapsed.PermissionRequestId);
    }

    [Fact]
    public async Task Delete_NeverFetched_TheThirtySecondFallback_GivesThePermanentDeleteCommand()
    {
        var id = (await AskerDeleteAsync())!.PermissionRequestId!;
        asker.Render(id, ConnectionRole.Asker);
        clock.Advance(TimeSpan.FromSeconds(30));

        var late = await AskerDeleteAsync();

        Assert.Equal(id, late!.PermissionRequestId);
        Assert.Contains("If no permission form appeared in the chat, ask the user to run", late.UserAction, StringComparison.Ordinal);
        Assert.Contains("--permanent-delete", late.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_AnswerRefused_WhenTheObjectsNameChanged_AndStaysPending()
    {
        var renamed = (await AskerDeleteAsync(DeleteQuestion("Old name")))!.PermissionRequestId!;

        var nameError = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(renamed, new PermissionAnswer(true), Ct));

        Assert.Equal(ErrorCode.InvalidArgument, nameError.Code);
        Assert.Equal("pending", answerer.Get(renamed).Status);
    }

    [Fact]
    public async Task Delete_AnswerRefused_WhenItsNotebookIsntOpenAtTheSameKey()
    {
        var id = (await AskerDeleteAsync(DeleteQuestion(notebookKey: @"C:\elsewhere\B")))!.PermissionRequestId!;

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, new PermissionAnswer(true), Ct));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
        Assert.True(error.Retryable);
    }

    // --- Files ------------------------------------------------------------------------------------------------------------

    private static FilePathsUnconfirmed Files(string[] paths, string[] links, string? notebookKey = null) =>
        new(V.OpenPageId, paths, links, notebookKey ?? NotebookKey, () => { });

    private async Task<OneNoteException?> AskerFilesAsync(FilePathsUnconfirmed unconfirmed)
    {
        try
        {
            await FilePathDialog.AskAsync(new FormGrantPrompt(asker, "update_page_content"), unconfirmed, Ct);
            return null;
        }
        catch (OneNoteException ex)
        {
            return ex;
        }
    }

    [Fact]
    public async Task Files_OnTheAsker_AreWriteNotGranted_Retryable_WithARequestId_AndTheFormListsThem()
    {
        var error = await AskerFilesAsync(Files([@"C:\data\a.png", @"C:\data\b.pdf"], [@"\\host\share\c.txt"]));

        Assert.Equal(ErrorCode.WriteNotGranted, error!.Code);
        Assert.True(error.Retryable);
        var view = answerer.Get(error.PermissionRequestId!);
        Assert.Equal([@"C:\data\a.png", @"C:\data\b.pdf"], view.Paths);
        Assert.Equal([@"\\host\share\c.txt"], view.Links);
        Assert.Contains(@"  C:\data\a.png", view.Message, StringComparison.Ordinal);
        Assert.Equal(("Allow", "Deny"), (view.AllowLabel, view.DenyLabel));
        Assert.DoesNotContain("a.png", error.Message + error.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_Allow_TheRetryWithTheSameSetsInAnyOrderAndCase_IsAccepted_Once()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png", @"C:\data\b.pdf"], [])))!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);

        Assert.Null(await AskerFilesAsync(Files([@"C:\DATA\B.pdf", @"C:\data\a.png"], [])));
        Assert.NotNull(await AskerFilesAsync(Files([@"C:\data\a.png", @"C:\data\b.pdf"], [])));
    }

    [Fact]
    public async Task Files_ADifferentSet_IsANewRequest()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);

        var other = await AskerFilesAsync(Files([@"C:\data\a.png", @"C:\data\other.png"], []));

        Assert.NotEqual(id, other!.PermissionRequestId);
    }

    [Fact]
    public async Task Files_Deny_IsWriteNotGranted_WithTheDeclinedAdvice()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);

        var refused = await AskerFilesAsync(Files([@"C:\data\a.png"], []));

        Assert.Equal(ErrorCode.WriteNotGranted, refused!.Code);
        Assert.True(refused.Retryable);
        Assert.Equal(FilePathsUnconfirmed.DeclinedUserAction, refused.UserAction);
    }

    [Fact]
    public async Task Files_AnswerRefused_WhenThePagesNotebookIsntOpenAtTheSameKey()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png"], [], @"C:\elsewhere\B")))!.PermissionRequestId!;

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Fact]
    public async Task Files_NeverFetched_TheThirtySecondFallback_NamesNoTerminal()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId!;
        asker.Render(id, ConnectionRole.Asker);
        clock.Advance(TimeSpan.FromSeconds(30));

        var late = await AskerFilesAsync(Files([@"C:\data\a.png"], []));

        Assert.Contains("If no permission form appeared in the chat, ask the user to insert the file in OneNote themselves.", late!.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("terminal", late.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_AndFolder_ApprovalsLapseFiveMinutesAfterTheAnswer()
    {
        var files = (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId!;
        await answerer.AnswerAsync(files, allow: true, lifetime: null, Ct);
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var folder = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        await answerer.AnswerAsync(folder, new PermissionAnswer(true, Location: "local", Folder: @"C:\Chosen"), Ct);

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.NotEqual(files, (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId);
        Assert.Equal(GrantPromptStatus.Pending, (await prompt.AskAsync(FolderQuestion(), Ct)).Status);
    }

    // --- The new notebook's folder ---------------------------------------------------------------------------------------

    private static NotebookLocationQuestion FolderQuestion(params string[] oneDrive) =>
        new("Recipes", @"C:\Notebooks", oneDrive, ProposedFolder: null);

    [Fact]
    public async Task Folder_OnTheAsker_IsPending_AndTheFormOffersThePrefillAndTheOneDriveFolders()
    {
        var first = await new FormNotebookLocationPrompt(asker, "create_notebook").AskAsync(FolderQuestion("OneDrive > Documents"), Ct);
        var again = await new FormNotebookLocationPrompt(asker, "create_notebook").AskAsync(FolderQuestion("OneDrive > Documents"), Ct);

        Assert.Equal(GrantPromptStatus.Pending, first.Status);
        Assert.Equal(first.PermissionRequestId, again.PermissionRequestId);
        var view = answerer.Get(first.PermissionRequestId!);
        Assert.Equal((@"C:\Notebooks", "Create here", "Cancel"), (view.Prefill, view.AllowLabel, view.DenyLabel));
        Assert.Equal(["OneDrive > Documents"], view.OneDriveFolders);
        Assert.Contains("ask Claude to remove the permission", view.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("OneNoteMcp grant", view.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Folder_AllowLocal_RunsTheFolderChecks_AndTheRetryGetsThePlace_Once()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;

        await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\Chosen"), Ct);
        var retry = await prompt.AskAsync(FolderQuestion(), Ct);
        var second = await prompt.AskAsync(FolderQuestion(), Ct);

        var check = Assert.Single(folderChecks);
        Assert.Equal((NotebookLocation.Local, @"C:\Chosen"), (check.Location, check.Folder));
        Assert.Equal((GrantPromptStatus.Accepted, NotebookLocation.Local, @"C:\Chosen"), (retry.Status, retry.Location, retry.Folder));
        Assert.Equal(GrantPromptStatus.Pending, second.Status);
    }

    [Fact]
    public async Task Folder_AllowOneDrive_TheRetryGetsTheIndex_WhileTheOfferedFoldersAreTheSame()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion("OneDrive > A", "OneDrive > B"), Ct)).PermissionRequestId!;
        await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "1"), Ct);

        var retry = await prompt.AskAsync(FolderQuestion("OneDrive > A", "OneDrive > B"), Ct);

        Assert.Equal((GrantPromptStatus.Accepted, NotebookLocation.OneDrive, (int?)1), (retry.Status, retry.Location, retry.OneDriveFolder));
        Assert.Equal(["OneDrive > A", "OneDrive > B"], Assert.Single(folderChecks).OfferedOneDriveFolders);
    }

    [Fact]
    public async Task Folder_AMissingLocalFolder_TheFormAsksToCreateIt_WithTheFullPath_AndRecordsNothing()
    {
        // Phill, 2026-12-06 (story #255).
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        missingFolder = @"C:\New\Deeper";

        var view = await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\New\Deeper"), Ct);

        Assert.Equal(("pending", @"C:\New\Deeper", @"C:\New\Deeper\Recipes"), (view.Status, view.MissingFolder, view.NotebookFolder));
        Assert.Equal(("Create folder and notebook", "Cancel"), (view.AllowLabel, view.DenyLabel));
        Assert.Contains(@"The folder C:\New\Deeper doesn't exist yet. Create folder and notebook creates it, with any missing folders above it, and then the new notebook in C:\New\Deeper\Recipes.", view.Message, StringComparison.Ordinal);
        Assert.Equal("pending", answerer.Get(id).Status);
        Assert.Equal(GrantPromptStatus.Pending, (await prompt.AskAsync(FolderQuestion(), Ct)).Status);
    }

    [Fact]
    public async Task Folder_AMissingLocalFolder_Yes_TheRetryCreatesIt()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        missingFolder = @"C:\New";
        await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\New"), Ct);

        var answered = await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\New", CreateFolder: true), Ct);
        var retry = await prompt.AskAsync(FolderQuestion(), Ct);

        Assert.Equal("allowed", answered.Status);
        Assert.True(folderChecks[^1].CreateFolder);
        Assert.Equal((GrantPromptStatus.Accepted, @"C:\New", true), (retry.Status, retry.Folder, retry.CreateFolder));
    }

    [Fact]
    public async Task Folder_AMissingLocalFolder_Cancel_IsDeclined_AndNothingIsAllowed()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        missingFolder = @"C:\New";
        await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\New"), Ct);

        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);
        var retry = await prompt.AskAsync(FolderQuestion(), Ct);

        Assert.Equal((GrantPromptStatus.Declined, true, false), (retry.Status, retry.InForm, retry.CreateFolder));
    }

    [Fact]
    public async Task Folder_TheOneDriveFoldersChangedBeforeTheRetry_DropsTheApproval_AndAsksAgain()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion("OneDrive > A"), Ct)).PermissionRequestId!;
        await answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\Chosen"), Ct);

        var retry = await prompt.AskAsync(FolderQuestion("OneDrive > B"), Ct);

        Assert.Equal(GrantPromptStatus.Pending, retry.Status);
        Assert.NotEqual(id, retry.PermissionRequestId);
    }

    [Fact]
    public async Task Folder_ACheckThatFails_RefusesTheAnswer_AndTheRequestStaysPending()
    {
        var id = (await new FormNotebookLocationPrompt(asker, "create_notebook").AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        folderRefusal = new OneNoteException(ErrorCode.InvalidArgument, "The chosen folder doesn't exist.", retryable: false);

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, new PermissionAnswer(true, Location: "local", Folder: @"C:\Missing"), Ct));

        Assert.Equal(ErrorCode.InvalidArgument, error.Code);
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Theory]
    [InlineData("local", null)]
    [InlineData("local", "  ")]
    [InlineData("0", null)]
    [InlineData("OneDrive", null)]
    public async Task Folder_AnAllowWithNoPlaceOrOneNotOffered_IsInvalidArgument(string location, string? folder)
    {
        var id = (await new FormNotebookLocationPrompt(asker, "create_notebook").AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, new PermissionAnswer(true, Location: location, Folder: folder), Ct));

        Assert.Equal(ErrorCode.InvalidArgument, error.Code);
        Assert.Empty(folderChecks);
    }

    [Fact]
    public async Task Folder_Deny_IsDeclinedInTheForm()
    {
        var prompt = new FormNotebookLocationPrompt(asker, "create_notebook");
        var id = (await prompt.AskAsync(FolderQuestion(), Ct)).PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);

        var refused = await prompt.AskAsync(FolderQuestion(), Ct);

        Assert.Equal((GrantPromptStatus.Declined, true), (refused.Status, refused.InForm));
    }

    // --- Removing a permission ---------------------------------------------------------------------------------------------

    private void SaveWriteGrant(bool permanentDelete = false)
    {
        writer.SaveWriteGrant(new NotebookGrant(NotebookKey, "Notebook A", V.NotebookId, Write: true, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));
        if (permanentDelete)
        {
            writer.SavePermanentDeleteGrant(NotebookKey);
        }
    }

    [Fact]
    public async Task Revoke_AllowRemovesTheWriteGrant_AndItsPermanentDeleteGrant()
    {
        SaveWriteGrant(permanentDelete: true);

        var request = asker.RequestRevoke("writeNotebook", NotebookKey);
        var view = answerer.Get(request.PermissionRequestId);
        var answered = await answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct);

        Assert.Equal(("revoke", "pending"), (request.Kind, request.Status));
        Assert.Null(request.Message);
        Assert.Equal(("Remove", "Keep it"), (view.AllowLabel, view.DenyLabel));
        Assert.Contains(V.NotebookPath, view.Message, StringComparison.Ordinal);
        Assert.Equal("allowed", answered.Status);
        Assert.Empty(settings.Read().Notebooks);
    }

    [Fact]
    public async Task Revoke_OfThePermanentDeleteGrant_KeepsTheWriteGrant()
    {
        SaveWriteGrant(permanentDelete: true);

        var request = asker.RequestRevoke("permanentDeleteNotebook", NotebookKey);
        await answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct);

        var grant = Assert.Single(settings.Read().Notebooks.Values);
        Assert.Equal((true, false), (grant.Write, grant.PermanentDelete));
    }

    [Fact]
    public async Task Revoke_KeepIt_ChangesNothing()
    {
        SaveWriteGrant();

        var request = asker.RequestRevoke("writeNotebook", NotebookKey);
        await answerer.AnswerAsync(request.PermissionRequestId, allow: false, lifetime: null, Ct);

        Assert.Single(settings.Read().Notebooks);
    }

    [Fact]
    public void Revoke_AgainBeforeTheAnswer_IsTheSameRequest()
    {
        SaveWriteGrant();

        Assert.Equal(asker.RequestRevoke("writeNotebook", NotebookKey).PermissionRequestId, asker.RequestRevoke("writeNotebook", NotebookKey.ToUpperInvariant()).PermissionRequestId);
    }

    [Fact]
    public void Revoke_OfAGrantThatIsntThere_IsObjectNotFound_AndMakesNoRequest()
    {
        var error = Assert.Throws<OneNoteException>(() => asker.RequestRevoke("writeNotebook", NotebookKey));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
        Assert.Contains("list_grants", error.UserAction, StringComparison.Ordinal);
        Assert.Empty(store.Read());
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<OneNoteException>(() => asker.RequestRevoke("everything", NotebookKey)).Code);
    }

    [Fact]
    public async Task Revoke_OnAnInvalidSettingsFile_IsRefused_AtTheRequest_AndAtTheAnswer()
    {
        SaveWriteGrant();
        var request = asker.RequestRevoke("writeNotebook", NotebookKey);
        var valid = File.ReadAllText(temp.Combine("settings.json"));

        File.WriteAllText(temp.Combine("settings.json"), "{ not json");
        Assert.Equal(ErrorCode.SettingsInvalid, Assert.Throws<OneNoteException>(() => asker.RequestRevoke("writeNotebook", NotebookKey)).Code);
        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.SettingsInvalid, error.Code);
        Assert.Equal("pending", answerer.Get(request.PermissionRequestId).Status);
        File.WriteAllText(temp.Combine("settings.json"), valid);
    }

    [Fact]
    public void Revoke_OnASettingsFileWithDuplicateKeys_OrANewerOne_IsSettingsInvalid()
    {
        SaveWriteGrant();
        var valid = File.ReadAllText(temp.Combine("settings.json"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(valid)!;
        var notebooks = json["notebooks"]!.AsObject();
        notebooks[NotebookKey.ToUpperInvariant()] = notebooks[NotebookKey]!.DeepClone();
        File.WriteAllText(temp.Combine("settings.json"), json.ToJsonString());

        Assert.Equal(ErrorCode.SettingsInvalid, Assert.Throws<OneNoteException>(() => asker.RequestRevoke("writeNotebook", NotebookKey)).Code);

        File.WriteAllText(temp.Combine("settings.json"), """{"schemaVersion": 99}""");
        Assert.Equal(ErrorCode.SettingsInvalid, Assert.Throws<OneNoteException>(() => asker.RequestRevoke("writeNotebook", NotebookKey)).Code);
        Assert.Empty(store.Read());
    }

    [Fact]
    public void Revoke_OnTheAnswerer_MakesNoRequest_ItFindsTheAskersOne()
    {
        SaveWriteGrant();
        var asked = asker.RequestRevoke("writeNotebook", NotebookKey);

        Assert.Equal(asked.PermissionRequestId, answerer.FindRevoke("writeNotebook", NotebookKey).PermissionRequestId);
        Assert.Equal(ErrorCode.ObjectNotFound, Assert.Throws<OneNoteException>(() => asker.FindRevoke("writeNotebook", NotebookKey)).Code);
        Assert.Single(store.Read());
    }

    [Fact]
    public async Task Revoke_AGrantGoneBeforeTheAnswer_IsRefused()
    {
        SaveWriteGrant();
        var request = asker.RequestRevoke("writeNotebook", NotebookKey);
        writer.RevokeWriteGrant(NotebookKey);

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
    }

    [Fact]
    public async Task Revoke_OfAReadGrant_AlsoEndsTheFormsOnceWindowsThere()
    {
        var sectionKey = GrantKeys.SectionKey(V.VaultPath);
        writer.SaveReadGrant(new ProtectedSectionGrant(sectionKey, "Vault", NotebookKey, V.VaultId, clock.GetUtcNow(), GrantedVia.Cli));
        var read = asker.AskRead(new GrantQuestion(V.VaultId, "Vault", "Notebook A", [], 5, sectionKey, V.NotebookPath), "get_page_content");
        await answerer.AnswerAsync(read.PermissionRequestId!, allow: true, lifetime: "once", Ct);
        Assert.Single(asker.OwnOnceWindows(clock.GetUtcNow()));

        var request = asker.RequestRevoke("readSection", sectionKey);
        await answerer.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct);

        Assert.Empty(settings.Read().ProtectedSections);
        Assert.Empty(asker.OwnOnceWindows(clock.GetUtcNow()));
        Assert.Empty(answerer.AllOnceWindows(clock.GetUtcNow()));
    }

    [Fact]
    public async Task Revoke_TheAnswererFindsTheRequestByItsGrant_WhenTheFormHasNoId()
    {
        SaveWriteGrant();
        var request = asker.RequestRevoke("writeNotebook", NotebookKey);

        var found = answerer.GetByGrant("writeNotebook", NotebookKey);

        Assert.Equal(request.PermissionRequestId, found.PermissionRequestId);
        Assert.Equal(ErrorCode.ObjectNotFound, Assert.Throws<OneNoteException>(() => asker.GetByGrant("writeNotebook", NotebookKey)).Code);
        await answerer.AnswerAsync(found.PermissionRequestId, allow: true, lifetime: null, Ct);
        Assert.Equal(ErrorCode.ObjectNotFound, Assert.Throws<OneNoteException>(() => answerer.GetByGrant("writeNotebook", NotebookKey)).Code);
    }

    [Fact]
    public async Task Revoke_TheAskersOwnProcess_CantAnswerIt()
    {
        SaveWriteGrant();
        var request = asker.RequestRevoke("writeNotebook", NotebookKey);

        var error = await Assert.ThrowsAsync<OneNoteException>(() => asker.AnswerAsync(request.PermissionRequestId, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, error.Code);
        Assert.Single(settings.Read().Notebooks);
    }

    // --- One-call approvals never open a read window ------------------------------------------------------------------------

    [Fact]
    public async Task OneCallApprovals_AreNeverReadWindows()
    {
        var id = (await AskerFilesAsync(Files([@"C:\data\a.png"], [])))!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);

        Assert.Empty(asker.OwnOnceWindows(clock.GetUtcNow()));
        Assert.Empty(answerer.AllOnceWindows(clock.GetUtcNow()));
    }

    // --- The asker's userActions --------------------------------------------------------------------------------------------

    /// <summary>
    /// Every static text in Core that tells the user to run the grant command (or how they would), found by reflection, is
    /// either mapped to the form or one of the texts that keep it on purpose: the dialogs' own words, the "no form appeared"
    /// fallback, and the duplicate-key advice (AD-6 Limits).
    /// </summary>
    [Fact]
    public void EveryCoreTextThatSendsTheUserToTheGrantCommand_IsMapped()
    {
        static bool SendsToTheCommand(string text) =>
            text.Contains("grant --", StringComparison.Ordinal)
            || text.Contains("can run the grant command", StringComparison.Ordinal)
            || text.Contains("runs the grant command", StringComparison.Ordinal)
            || text.Contains("with the OneNoteMcp grant command", StringComparison.Ordinal);

        const System.Reflection.BindingFlags Statics = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        var kept = new[] { typeof(FormRouteWords), typeof(GrantCli), typeof(PermissionWords) };
        var texts = typeof(WriteAccess).Assembly.GetTypes()
            .Where(t => !kept.Contains(t) && !t.ContainsGenericParameters)
            .SelectMany(t => t.GetFields(Statics).Where(f => f.FieldType == typeof(string)).Select(f => (Name: t.Name + "." + f.Name, Value: f.GetValue(null) as string))
                .Concat(t.GetProperties(Statics).Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0).Select(p => (Name: t.Name + "." + p.Name, Value: p.GetValue(null) as string))))
            .Where(x => x.Value is not null && SendsToTheCommand(x.Value))
            .ToList();
        texts.Add(("ToolErrors.UserAction(WriteNotGranted)", ToolErrors.UserAction(ErrorCode.WriteNotGranted)));

        Assert.NotEmpty(texts);
        // A fragment that only builds a mapped text (CreateHierarchyUseCase's grant advice) counts as mapped.
        Assert.All(texts, x => Assert.True(
            FormRouteWords.Mapped.Any(m => m.Contains(x.Value!, StringComparison.Ordinal)),
            $"{x.Name} names the grant command but isn't mapped to the form."));
    }

    [Fact]
    public void EveryMappedUserAction_NamesTheGrantCommand_AndItsFormTextLeadsWithTheForm()
    {
        Assert.Equal(16, FormRouteWords.Mapped.Count);
        foreach (var cli in FormRouteWords.Mapped)
        {
            var form = FormRouteWords.ForAsker(cli)!;
            Assert.Contains("grant", cli, StringComparison.Ordinal);
            Assert.NotEqual(cli, form);

            // #297 (change §4.9): the form should appear, not "shows"; the text leads with request_permission, and the
            // grant command it names comes after it, in the clause for a form the user doesn't see.
            Assert.DoesNotContain("shows the user a permission form", form, StringComparison.Ordinal);
            Assert.DoesNotContain("answers in the permission form in the chat", form, StringComparison.Ordinal);
            Assert.DoesNotContain("can run the grant command", form, StringComparison.Ordinal);
            Assert.DoesNotContain("runs the grant command", form, StringComparison.Ordinal);
            var asks = form.IndexOf("request_permission", StringComparison.Ordinal);
            var noForm = form.IndexOf("they don't see the form, they can run `OneNoteMcp grant --", StringComparison.Ordinal);
            Assert.True(asks >= 0, form);
            Assert.True(noForm > asks, form);
            Assert.Equal(noForm, form.IndexOf("OneNoteMcp grant", StringComparison.Ordinal) - "they don't see the form, they can run `".Length);
            Assert.Contains("` in a terminal instead", form, StringComparison.Ordinal);
        }

        Assert.Equal("Retry later.", FormRouteWords.ForAsker("Retry later."));
        Assert.Null(FormRouteWords.ForAsker(null));
    }
}
