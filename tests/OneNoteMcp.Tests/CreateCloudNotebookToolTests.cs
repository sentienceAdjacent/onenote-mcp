using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 26: <c>create_notebook</c> in the user's personal OneDrive, through the AD-7 write pipeline against
/// <see cref="FakeGateway"/>: which folders are offered, the check before the create, the warning after it, and that no
/// path saves a write grant. Every account ID and address is a placeholder.
/// </summary>
public sealed class CreateCloudNotebookToolTests : IDisposable
{
    private const string Cid = "0123456789abcdef";
    private const string OtherCid = "fedcba9876543210";
    private const string Base = "https://d.docs.live.net/" + Cid + "/Documents/";
    private const string Name = "Trips Zq7";
    private const string Target = Base + Name + "/";
    private const string OpenId = "{NBO00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string FoundId = "{NBF00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string Section = "<one:Section name=\"Old\" ID=\"{SN000000-0000-4000-8000-000000000001}{1}{B0}\" path=\"x.one\" />";
    private const string RecycleBin = "<one:SectionGroup name=\"OneNote_RecycleBin\" ID=\"{RN000000-0000-4000-8000-000000000001}{1}{B0}\" path=\"r\" isRecycleBin=\"true\" />";

    private static readonly string NewId = FakeGateway.CreatedNotebookId(1);

    private readonly TempDirectory temp = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly List<TimeSpan> settles = [];
    private readonly WriteLock writeLock;
    private string? account = Cid;
    private OneDriveFolders synced = OneDriveFolders.None;
    private Func<OneDriveFolders>? syncedNow;
    private TimeSpan? deadline;
    private Func<TimeSpan, CancellationToken, Task>? onSettle;

    public CreateCloudNotebookToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);
        Directory.CreateDirectory(temp.Combine("cfg"));
        Directory.CreateDirectory(NotebooksFolder);
        OpenNotebooksAre((Base + "Existing/", OpenId));
        ReadBackAt(Target);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string NotebooksFolder => temp.Combine("notebooks");

    private SettingsStore Store => new(Path.Combine(temp.Combine("cfg"), "settings.json"));

    public void Dispose() => temp.Dispose();

    // --- Discovery --------------------------------------------------------------------------------------------------

    [Fact]
    public void Folders_AreTheParentsOfThePersonalAccountsNotebooks_Once_InOrder_LabelledWithoutTheAccount()
    {
        var found = Find(
            Cid,
            Base + "A/",
            "https://d.docs.live.net/" + Cid.ToUpperInvariant() + "/documents/B/",
            "https://d.docs.live.net/" + Cid + "/C/",
            "https://d.docs.live.net/" + Cid + "/Documents/My Notes/D",
            @"C:\notebooks\W");

        Assert.Equal(
            [
                (Base, "OneDrive > Documents"),
                ("https://d.docs.live.net/" + Cid + "/", "OneDrive"),
                ("https://d.docs.live.net/" + Cid + "/Documents/My Notes/", "OneDrive > Documents > My Notes"),
            ],
            found.Select(f => (f.Url, f.Label)));
    }

    [Fact]
    public void Folders_TheAccountIsComparedIgnoringCase() =>
        Assert.Single(Find(Cid.ToUpperInvariant(), Base + "A/"));

    [Theory]
    [InlineData("https://d.docs.live.net/" + OtherCid + "/Documents/A/")]
    [InlineData("https://contoso-my.sharepoint.com/personal/" + Cid + "/Documents/A/")]
    [InlineData("https://d.docs.live.net.example.org/" + Cid + "/Documents/A/")]
    [InlineData("http://d.docs.live.net/" + Cid + "/Documents/A/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/My%20Notes/A/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/Notes #1/A/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/../A/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/Documents//A/")]
    [InlineData("https://d.docs.live.net/" + Cid + "/Docu\x202Ements/A/")]
    [InlineData(@"C:\notebooks\W")]
    [InlineData("")]
    public void Folders_AnythingElse_IsntOffered(string path) => Assert.Empty(Find(Cid, path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Folders_NoPersonalAccount_OffersNone(string? cid) => Assert.Empty(Find(cid, Base + "A/"));

    [Fact]
    public void Folders_ANotebooksOwnName_MayHoldAnything() =>
        // Only the folder it is in is used.
        Assert.Equal(Base, Assert.Single(Find(Cid, Base + "A%20#1/")).Url);

    [Fact]
    public async Task TheDialog_GetsLabelsOnly_NeverTheAddressOrTheAccount()
    {
        var prompt = Choosing(0);

        Ok(await RunAsync(prompt));

        var question = Assert.Single(prompt.Questions);
        Assert.Equal(["OneDrive > Documents"], question.OneDriveFolders);
        Assert.DoesNotContain(question.OneDriveFolders, l => l.Contains(Cid, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NoPersonalAccount_OffersNothing_AndReadsNoNotebooksBeforeTheDialog()
    {
        account = null;
        var readsAtDialog = -1;
        var prompt = new Prompt(new NotebookLocationResult(GrantPromptStatus.Declined)) { OnAsk = () => readsAtDialog = gateway.Calls.Count };

        Error(await RunAsync(prompt), "Cancelled");

        Assert.Empty(Assert.Single(prompt.Questions).OneDriveFolders);
        Assert.Equal(0, readsAtDialog);
    }

    [Fact]
    public async Task UnreadableNotebooks_OfferNoOneDrive_AndTheDialogStillShows()
    {
        gateway.Hierarchies[(string.Empty, HierarchyScope.Notebooks)] = "not xml";
        var prompt = new Prompt(new NotebookLocationResult(GrantPromptStatus.Declined));

        Error(await RunAsync(prompt), "Cancelled");

        Assert.Empty(Assert.Single(prompt.Questions).OneDriveFolders);
    }

    // --- Answers and names ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task AnIndexTheDialogDidntOffer_IsInvalidArgument_NoLock_NoCom(int? index)
    {
        Error(await RunAsync(Choosing(index)), "InvalidArgument");

        AssertNothingSent();
        Assert.Empty(holds);
    }

    [Theory]
    [InlineData("Trips #1")]
    [InlineData("100% trips")]
    public async Task ANameWithAHashOrPercent_IsInvalidArgument_InOneDrive_NoLock_NoCom(string name)
    {
        var error = Error(await RunAsync(Choosing(0), name), "InvalidArgument");

        Assert.Equal(CloudNotebookCreate.NameUserAction, error.GetProperty("userAction").GetString());
        Assert.DoesNotContain(name, error.GetRawText(), StringComparison.Ordinal);
        AssertNothingSent();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task ANameWithAHash_IsStillFine_OnThisPc()
    {
        Ok(await RunAsync(new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, NotebooksFolder)), "Trips #1"));

        Assert.Single(gateway.CreateNotebookCalls);
        Assert.Empty(gateway.CloudCalls);
    }

    [Fact]
    public async Task ALocalAnswerWithNoFolder_IsInvalidArgument_AlsoWhenOneDriveIsOffered()
    {
        Error(await RunAsync(new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, " "))), "InvalidArgument");

        AssertNothingSent();
    }

    [Fact]
    public async Task ALocalCreate_WhenOneDriveIsOffered_StillGetsItsGrant_AndNoSettle()
    {
        var local = FilePathGate.Canonical(Path.Combine(NotebooksFolder, Name), out _)!;
        ReadBackAt(local);

        var root = Ok(await RunAsync(new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, NotebooksFolder))));

        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal(GrantedVia.Created, Store.Read().Notebooks[GrantKeys.NotebookKey(local)].GrantedVia);
        Assert.Empty(settles);
        Assert.Empty(gateway.CloudCalls);
    }

    // --- A folder on this PC inside OneDrive (Phill, 2026-12-01) --------------------------------------------------------

    [Fact]
    public async Task AChosenLocalFolderInOneDrive_IsInvalidArgument_PointsToTheOneDriveChoices_NoLock_NoCom()
    {
        synced = new OneDriveFolders([new OneDriveAccount(NotebooksFolder)]);
        var inside = Directory.CreateDirectory(Path.Combine(NotebooksFolder, "Inside")).FullName;

        foreach (var chosen in new[] { NotebooksFolder, inside, inside.ToUpperInvariant() })
        {
            var error = Error(await RunProposingAsync(new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, chosen)), proposed: null), "InvalidArgument");

            Assert.Equal(CreateHierarchyUseCase.InOneDriveUserAction, error.GetProperty("userAction").GetString());
            Assert.DoesNotContain(chosen, error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        AssertNothingSent();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task AProposedLocalFolderInOneDrive_IsInvalidArgument_WithoutAskingTheUser()
    {
        synced = new OneDriveFolders([new OneDriveAccount(NotebooksFolder)]);
        var prompt = Choosing(0);

        Error(await RunProposingAsync(prompt, proposed: Path.Combine(NotebooksFolder, "Inside")), "InvalidArgument");

        Assert.Empty(prompt.Questions);
        AssertNothingSent();
    }

    [Fact]
    public async Task AFolderThatBecomesSyncedAfterTheDialog_IsRefusedUnderTheLock()
    {
        // Known only from the third read on: the proposed and chosen folders passed (the prefill isn't asked for).
        var asked = 0;
        syncedNow = () => ++asked > 2 ? new OneDriveFolders([new OneDriveAccount(NotebooksFolder)]) : OneDriveFolders.None;

        Error(await RunAsync(new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, NotebooksFolder))), "InvalidArgument");

        AssertNothingSent();
        Assert.Single(holds);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheDefaultNotebookFolder_IsOnlySuggested_OutsideOneDrive(bool inside)
    {
        var fallback = FakeGateway.ReadFixture("mcp-test/special/DefaultNotebookFolder.txt").Trim();
        synced = new OneDriveFolders([new OneDriveAccount(inside ? fallback : fallback + " 2")]);
        var prompt = Choosing(0);

        Ok(await RunProposingAsync(prompt, proposed: null));

        Assert.Equal(inside ? null : fallback, Assert.Single(prompt.Questions).Folder);
    }

    // --- Under the lock, before COM -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(Target)]
    [InlineData(Base + "TRIPS ZQ7")]
    public async Task AnOpenNotebookAtTheTarget_IsFileExists_BeforeCom(string open)
    {
        OpenNotebooksAre((Base + "Existing/", OpenId), (open, FoundId));

        Error(await RunAsync(Choosing(0)), "FileExists");

        AssertNothingSent();
        Assert.Single(holds);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData("https://d.docs.live.net/" + Cid + "/DOCUMENTS/")]
    [InlineData(Target + "Inner/")]
    public async Task ATargetInsideOrAroundAnOpenNotebook_IsInvalidArgument_BeforeCom(string open)
    {
        OpenNotebooksAre((Base + "Existing/", OpenId), (open, FoundId));

        Error(await RunAsync(Choosing(0)), "InvalidArgument");

        AssertNothingSent();
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(Target, false)]
    [InlineData(Target, true)]
    [InlineData(Base + "TRIPS ZQ7", false)]
    public async Task AStoredWriteGrantAtTheTarget_IsInvalidArgument_BeforeCom_AndKept(string path, bool permanentDelete)
    {
        var key = GrantKeys.NotebookKey(path);
        SaveGrant(key, write: true, permanentDelete);

        var error = Error(await RunAsync(Choosing(0)), "InvalidArgument");

        Assert.Equal(CreateCloudNotebookWrite.StoredGrantUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains("--revoke --write", CreateCloudNotebookWrite.StoredGrantUserAction, StringComparison.Ordinal);
        Assert.False(error.GetProperty("retryable").GetBoolean());
        AssertNoAddress(error);
        Assert.Empty(gateway.CloudCalls);
        Assert.Equal(permanentDelete, Assert.Single(Store.Read().Notebooks).Value.PermanentDelete);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AGrantSavedWhileTheDialogIsOpen_IsStillSeen()
    {
        var prompt = new Prompt(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.OneDrive, OneDriveFolder: 0))
        {
            OnAsk = () => SaveGrant(GrantKeys.NotebookKey(Target), write: true),
        };

        Error(await RunAsync(prompt), "InvalidArgument");

        Assert.Empty(gateway.CloudCalls);
    }

    [Theory]
    [InlineData(Base + "Existing/", true)]
    [InlineData(Base, true)]
    [InlineData(Target + "Inner/", true)]
    [InlineData(Target, false)]
    public async Task AGrantElsewhere_OrAnEntryWithoutWrite_IsNoObstacle(string path, bool write)
    {
        SaveGrant(GrantKeys.NotebookKey(path), write, permanentDelete: !write);

        Ok(await RunAsync(Choosing(0)));

        Assert.Equal(write, Assert.Single(Store.Read().Notebooks).Value.Write);
    }

    [Fact]
    public async Task AnOpenNotebookWhoseNameOnlyStartsTheSame_IsNoObstacle()
    {
        OpenNotebooksAre((Base + "Existing/", OpenId), (Base + Name + " 2/", FoundId));

        Ok(await RunAsync(Choosing(0)));
    }

    [Fact]
    public async Task InvalidSettings_AreStillSettingsInvalid_BeforeTheDialog()
    {
        File.WriteAllText(Path.Combine(temp.Combine("cfg"), "settings.json"), "{ not json");
        var prompt = Choosing(0);

        Error(await RunAsync(prompt), "SettingsInvalid");

        Assert.Empty(prompt.Questions);
        Assert.Empty(gateway.CloudCalls);
    }

    // --- The check ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NothingThere_ChecksThenCreates_OnceEach_AtTheServersUrl()
    {
        Ok(await RunAsync(Choosing(0)));

        Assert.Equal([("check", Target), ("create", Target)], gateway.CloudCalls);
        Assert.Empty(gateway.CreateNotebookCalls);
        Assert.Empty(gateway.OpenHierarchyCalls);
        Assert.Single(holds);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(ErrorCode.ObjectNotFound)]
    [InlineData(ErrorCode.ComBusy)]
    public async Task NothingThere_IsRecognisedByItsHResult_WhateverTheCodeOrMessage(ErrorCode code)
    {
        gateway.OnCloudCheck = _ => throw new OneNoteException(code, "m", OneNoteHResults.FileDoesNotExist);

        Ok(await RunAsync(Choosing(0)));

        Assert.Equal(["check", "create"], gateway.CloudCalls.Select(c => c.Call));
    }

    [Theory]
    [InlineData(FoundId)]
    [InlineData("")]
    public async Task SomethingThere_IsFileExists_SaysItWasOpened_LeftOpen_AndMayHaveBeenAFolder_AndNeverCreates(string id)
    {
        gateway.OnCloudCheck = _ => Task.FromResult(id);

        var error = Error(await RunAsync(Choosing(0)), "FileExists");

        var message = error.GetProperty("message").GetString();
        foreach (var text in new[] { message, error.GetProperty("userAction").GetString() })
        {
            Assert.Contains("left open", text, StringComparison.Ordinal);
            Assert.Contains("plain folder", text, StringComparison.Ordinal);
        }

        Assert.Equal(id.Length > 0, message!.Contains(FoundId, StringComparison.Ordinal));
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        AssertOnlyChecked();
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(ErrorCode.Internal, unchecked((int)0x80042018))]
    [InlineData(ErrorCode.FileExists, unchecked((int)0x8004201A))]
    [InlineData(ErrorCode.ComBusy, unchecked((int)0x8004201D))]
    [InlineData(ErrorCode.Internal, null)]
    public async Task AnyOtherDefiniteError_EndsTheCall_NothingCreated_NotOutcomeUnknown(ErrorCode code, int? hresult)
    {
        // The message names 0x80042006, which must not count.
        gateway.OnCloudCheck = _ => throw new OneNoteException(code, "hrFileDoesNotExist (0x80042006)", hresult);

        var error = Error(await RunAsync(Choosing(0)), code.ToString());

        Assert.Contains("nothing was created", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        AssertOnlyChecked();
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(ErrorCode.Timeout, null)]
    [InlineData(ErrorCode.Cancelled, null)]
    [InlineData(ErrorCode.ComUnavailable, null)]
    [InlineData(ErrorCode.Internal, WritePipeline.CallFailedHResult)]
    public async Task AnAmbiguousCheck_IsOutcomeUnknown_AndSaysTheCreateWasntSent(ErrorCode code, int? hresult)
    {
        gateway.OnCloudCheck = _ => throw new OneNoteException(code, "m", hresult);

        var error = Error(await RunAsync(Choosing(0)), code.ToString());

        AssertUnsent(error);
        AssertOnlyChecked();
    }

    [Fact]
    public async Task ACheckTheDeadlineCuts_IsTimeout_OutcomeUnknown_AndSaysTheCreateWasntSent()
    {
        deadline = TimeSpan.FromSeconds(1);
        gateway.OnCloudCheck = HangAsync;

        AssertUnsent(Error(await RunAsync(Choosing(0)), "Timeout"));
        AssertOnlyChecked();
    }

    [Fact]
    public async Task ACheckTheClientCancels_IsCancelled_OutcomeUnknown_AndSaysTheCreateWasntSent()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        gateway.OnCloudCheck = async ct =>
        {
            await cts.CancelAsync();
            return await HangAsync(ct);
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().CreateNotebookAsync(new ToolCallContext("c"), Name, NotebooksFolder, Choosing(0), cts.Token));

        Assert.Equal(ErrorCode.Cancelled, ex.Code);
        Assert.True(ex.OutcomeUnknown);
        Assert.Contains("the create wasn't sent", ex.Message, StringComparison.Ordinal);
        AssertOnlyChecked();
    }

    [Fact]
    public async Task ACancelAfterTheCheck_SendsNoCreate()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        gateway.OnCloudCheck = async _ =>
        {
            await cts.CancelAsync();
            throw new OneNoteException(ErrorCode.Internal, "m", OneNoteHResults.FileDoesNotExist);
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().CreateNotebookAsync(new ToolCallContext("c"), Name, NotebooksFolder, Choosing(0), cts.Token));

        Assert.Equal(ErrorCode.Cancelled, ex.Code);

        // Conservative: OneNote said nothing is there, but a cancel in step 7 is always outcomeUnknown (spine AD-7 Create).
        Assert.True(ex.OutcomeUnknown);
        Assert.Contains("the create wasn't sent", ex.Message, StringComparison.Ordinal);
        AssertOnlyChecked();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAbandonedCall_KeepsTheLock_UntilItReturns(bool check)
    {
        var abandoned = new TaskCompletionSource();
        Func<CancellationToken, Task<string>> hang = _ =>
        {
            gateway.AbandonedWrites = abandoned;
            throw new OneNoteException(ErrorCode.Timeout, "m");
        };
        if (check)
        {
            gateway.OnCloudCheck = hang;
        }
        else
        {
            gateway.OnCloudCreate = hang;
        }

        Error(await RunAsync(Choosing(0)), "Timeout");

        await AssertLockHeldAsync();
        abandoned.SetResult();
        using var free = await writeLock.AcquireAsync("free?", TimeSpan.FromSeconds(5), Ct);
    }

    // --- The create -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ErrorCode.Timeout, null)]
    [InlineData(ErrorCode.Cancelled, null)]
    [InlineData(ErrorCode.ComUnavailable, null)]
    [InlineData(ErrorCode.Internal, WritePipeline.CallFailedHResult)]
    public async Task AnAmbiguousCreate_IsOutcomeUnknown_NotRetried_NoGrant(ErrorCode code, int? hresult)
    {
        gateway.OnCloudCreate = _ => throw new OneNoteException(code, "m", hresult);

        var error = Error(await RunAsync(Choosing(0)), code.ToString());

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.Contains("If a notebook was created, no write grant was saved", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(["check", "create"], gateway.CloudCalls.Select(c => c.Call));
        Assert.Empty(settles);
        AssertNoGrant();
    }

    [Fact]
    public async Task ACreateTheDeadlineCuts_IsTimeout_OutcomeUnknown_NoGrant()
    {
        deadline = TimeSpan.FromSeconds(1);
        gateway.OnCloudCreate = HangAsync;

        var error = Error(await RunAsync(Choosing(0)), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        AssertNoGrant();
    }

    [Fact]
    public async Task ADefiniteCreateFailure_IsNotOutcomeUnknown()
    {
        gateway.OnCloudCreate = _ => throw new OneNoteException(ErrorCode.Internal, "m", unchecked((int)0x80042018));

        Assert.False(Error(await RunAsync(Choosing(0)), "Internal").TryGetProperty("outcomeUnknown", out _));
        AssertNoGrant();
        await AssertLockFreeAsync();
    }

    // --- After the create -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANewNotebook_IsOk_WithItsPath_OneCreatedNotGrantedWarning_AndNoGrant()
    {
        var root = Ok(await RunAsync(Choosing(0)));

        Assert.Equal(NewId, root.GetProperty("meta").GetProperty("objectId").GetString());
        Assert.Equal(Target, root.GetProperty("meta").GetProperty("path").GetString());
        var warning = Warning(root);
        Assert.Equal(CreateHierarchyUseCase.NotGrantedUserAction, warning.GetProperty("userAction").GetString());
        Assert.DoesNotContain("existing", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoGrant();
    }

    [Fact]
    public async Task TheSettle_Is10Seconds_UnderTheLock_BeforeTheRead()
    {
        var readBefore = true;
        onSettle = async (_, _) =>
        {
            readBefore = gateway.Calls.Contains((NewId, HierarchyScope.Children));
            await AssertLockHeldAsync();
        };

        // A failed assert inside the settle would show as a failed read-back: no path.
        Assert.True(Ok(await RunAsync(Choosing(0))).GetProperty("meta").TryGetProperty("path", out _));

        Assert.False(readBefore);
        Assert.Equal([TimeSpan.FromSeconds(10)], settles);
        Assert.Single(gateway.Calls, c => c == (NewId, HierarchyScope.Children));
    }

    [Theory]
    [InlineData(Section)]
    [InlineData(RecycleBin)]
    public async Task ANotebookThatHoldsAnything_MayBeAnExistingOne(string children)
    {
        ReadBackAt(Target, children);

        var root = Ok(await RunAsync(Choosing(0)));

        AssertMayExist(root);
        Assert.Equal(Target, root.GetProperty("meta").GetProperty("path").GetString());
    }

    [Fact]
    public async Task ANotebookReadBackElsewhere_MayBeAnExistingOne_AndItsPathIsntReported()
    {
        ReadBackAt(Base + "Somewhere else/");

        var root = Ok(await RunAsync(Choosing(0)));

        AssertMayExist(root);
        Assert.False(root.GetProperty("meta").TryGetProperty("path", out _));
    }

    [Fact]
    public async Task ANotebookThatWasOpenBefore_MayBeAnExistingOne()
    {
        gateway.OnCloudCreate = _ => Task.FromResult(OpenId);
        ReadBackAt(Target, id: OpenId);

        AssertMayExist(Ok(await RunAsync(Choosing(0))));
    }

    [Fact]
    public async Task AReadBackDifferingOnlyInCaseOrTheFinalSlash_IsTheSamePlace()
    {
        ReadBackAt(Target.TrimEnd('/').ToUpperInvariant());

        Assert.Equal(CreateHierarchyUseCase.NotGrantedUserAction, Warning(Ok(await RunAsync(Choosing(0)))).GetProperty("userAction").GetString());
    }

    [Fact]
    public async Task AFailedReadBack_StandsAsCreated_AndMayBeAnExistingOne()
    {
        gateway.Hierarchies.Remove((NewId, HierarchyScope.Children));

        var root = Ok(await RunAsync(Choosing(0)));

        AssertMayExist(root);
        Assert.False(root.GetProperty("meta").TryGetProperty("path", out _));
    }

    [Fact]
    public async Task TheDeadlineDuringTheSettle_StandsAsCreated_WithTheWarning()
    {
        deadline = TimeSpan.FromSeconds(1);
        onSettle = (_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct);

        AssertMayExist(Ok(await RunAsync(Choosing(0))));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ACancelDuringTheSettle_StandsAsCreated_WithTheWarning()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        onSettle = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };

        var success = await UseCase().CreateNotebookAsync(new ToolCallContext("c"), Name, NotebooksFolder, Choosing(0), cts.Token);

        Assert.Equal(NewId, success.Meta.ObjectId);
        Assert.Equal(ToolWarnings.CreatedNotGranted, Assert.Single(success.Warnings).Code);
        AssertNoGrant();
    }

    // --- Structure ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheWrite_HoldsNothingThatCanSaveAGrant()
    {
        // Structural, not a flag: no field of it is the settings writer, or an object that holds one.
        var fields = typeof(CreateCloudNotebookWrite).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotEmpty(fields);
        Assert.DoesNotContain(fields, f => f.FieldType == typeof(SettingsWriter) || f.FieldType == typeof(SettingsStore) || f.FieldType == typeof(CreateHierarchyUseCase) || f.FieldType == typeof(WriteAccess));
    }

    // --- Helpers --------------------------------------------------------------------------------------------------------------

    private static IReadOnlyList<OneDriveNotebookFolder> Find(string? cid, params string[] paths) =>
        OneDriveNotebookFolders.Find(paths.Select((p, i) => new OpenNotebook($"{{{i}}}", "n", "n", p, p.Length == 0 ? string.Empty : GrantKeys.NotebookKey(p))), cid);

    private static async Task<string> HangAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        return string.Empty;
    }

    private void OpenNotebooksAre(params (string Path, string Id)[] open) =>
        gateway.Hierarchies[(string.Empty, HierarchyScope.Notebooks)] =
            $"<?xml version=\"1.0\"?>\n<one:Notebooks {Ns}>" + string.Concat(open.Select(n => $"<one:Notebook name=\"n\" nickname=\"n\" ID=\"{n.Id}\" path=\"{n.Path}\" />")) + "</one:Notebooks>";

    private void ReadBackAt(string path, string children = "", string? id = null) =>
        gateway.Hierarchies[(id ?? NewId, HierarchyScope.Children)] =
            $"<?xml version=\"1.0\"?>\n<one:Notebook {Ns} name=\"n\" nickname=\"n\" ID=\"{id ?? NewId}\" path=\"{path}\">{children}</one:Notebook>";

    private CreateHierarchyUseCase UseCase() => new(
        gateway,
        new WriteAccess(gateway, Store.Read),
        new WritePipeline(writeLock, gateway, PageTextCache.WithDefaults(), Store.Read, TimeProvider.System, deadline),
        Store.Read,
        new SettingsWriter(Store, TimeProvider.System),
        TimeProvider.System,
        () => account,
        (delay, ct) =>
        {
            settles.Add(delay);
            return onSettle?.Invoke(delay, ct) ?? Task.CompletedTask;
        },
        () => syncedNow?.Invoke() ?? synced);

    private Task<CallToolResult> RunAsync(Prompt prompt, string name = Name) => RunProposingAsync(prompt, NotebooksFolder, name);

    private Task<CallToolResult> RunProposingAsync(Prompt prompt, string? proposed, string name = Name)
    {
        var useCase = UseCase();
        return new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            CreateNotebookTool.Name,
            useCase,
            (context, ct) => useCase.CreateNotebookAsync(context, name, proposed, prompt, ct),
            Ct);
    }

    private static Prompt Choosing(int? index) =>
        new(new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.OneDrive, OneDriveFolder: index));

    private sealed class Prompt(NotebookLocationResult answer) : INotebookLocationPrompt
    {
        public List<NotebookLocationQuestion> Questions { get; } = [];

        public Action? OnAsk { get; init; }

        public Task<NotebookLocationResult> AskAsync(NotebookLocationQuestion question, CancellationToken ct)
        {
            Questions.Add(question);
            OnAsk?.Invoke();
            return Task.FromResult(answer);
        }
    }

    private void SaveGrant(string key, bool write, bool permanentDelete = false) =>
        new SettingsWriter(Store, TimeProvider.System).SaveWriteGrant(new NotebookGrant(key, "Old", OpenId, write, permanentDelete, DateTimeOffset.UnixEpoch, GrantedVia.Cli));

    private void AssertNothingSent()
    {
        Assert.Empty(gateway.CloudCalls);
        Assert.Empty(gateway.CreateNotebookCalls);
        AssertNoGrant();
    }

    private void AssertOnlyChecked()
    {
        Assert.Equal([("check", Target)], gateway.CloudCalls);
        Assert.Empty(gateway.CreateNotebookCalls);
        Assert.Empty(settles);
        AssertNoGrant();
    }

    private void AssertNoGrant() => Assert.Empty(Store.Read().Notebooks);

    private static void AssertUnsent(JsonElement error)
    {
        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.Contains("the create wasn't sent", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private void AssertMayExist(JsonElement root)
    {
        var warning = Warning(root);
        Assert.Contains("may be an existing notebook", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreateHierarchyUseCase.MayExistUserAction, warning.GetProperty("userAction").GetString());
        AssertNoGrant();
    }

    private static JsonElement Warning(JsonElement root)
    {
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.CreatedNotGranted, warning.GetProperty("code").GetString());
        Assert.Contains(root.GetProperty("meta").GetProperty("objectId").GetString()!, warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoAddress(warning);
        return warning;
    }

    private async Task AssertLockFreeAsync()
    {
        using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(500), Ct);
    }

    private async Task AssertLockHeldAsync()
    {
        var busy = await Task.Run(() => Assert.ThrowsAsync<OneNoteException>(() => writeLock.AcquireAsync("held?", TimeSpan.FromMilliseconds(100), Ct)), Ct);
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
    }

    /// <summary>No message, warning or error carries the account ID, the address or the notebook's name (AD-9, AD-13).</summary>
    private static void AssertNoAddress(JsonElement element)
    {
        var text = element.GetRawText();
        Assert.DoesNotContain(Cid, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("docs.live", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Name, text, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement Ok(CallToolResult result)
    {
        var root = result.StructuredContent!.Value;
        Assert.False(result.IsError, root.GetRawText());
        return root;
    }

    private static JsonElement Error(CallToolResult result, string code)
    {
        Assert.True(result.IsError, result.StructuredContent?.GetRawText());
        var error = result.StructuredContent!.Value.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        AssertNoAddress(error);
        return error;
    }
}
