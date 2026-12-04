using System.Collections.Concurrent;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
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
/// Story 2.4: <c>create_page</c> through the AD-7 write pipeline, one test per row of the plan's I/O matrix, against
/// <see cref="FakeGateway"/> scripted with a synthetic notebook <c>W</c> and a temporary <c>settings.json</c>. Each test
/// has a write lock of its own (a unique mutex name), and checks it is free again after every outcome.
/// </summary>
public sealed class CreatePageToolTests : IDisposable
{
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W\";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string ProtectedId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LockedId = "{SL000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string GroupId = "{GW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string RecycleBinId = "{RBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string DeletedPagesId = "{SDW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string BinnedId = "{SBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string PageId = "{SW000000-0000-4000-8000-000000000001}{1}{E1}";
    private const string UnknownId = "{00000000-0000-4000-8000-00000000DEAD}{1}{B0}";

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly WriteLock writeLock;
    private readonly PageTextCache cache = PageTextCache.WithDefaults();

    public CreatePageToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);

        // Notebook W: Open (granted target), a protected unlocked section, a locked one, a group, the recycle bin.
        Parents[NotebookId] = string.Empty;
        Parents[SectionId] = NotebookId;
        Parents[ProtectedId] = NotebookId;
        Parents[LockedId] = NotebookId;
        Parents[GroupId] = NotebookId;
        Parents[RecycleBinId] = NotebookId;
        Parents[DeletedPagesId] = RecycleBinId;
        Parents[BinnedId] = RecycleBinId;
        Parents[PageId] = SectionId;
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        Self(SectionId, Section(SectionId, "Open", string.Empty));
        Self(ProtectedId, Section(ProtectedId, "Vault", "encrypted=\"true\""));
        Self(LockedId, Section(LockedId, "Locked vault", "encrypted=\"true\" locked=\"true\""));
        Self(GroupId, $"<one:SectionGroup {Ns} name=\"G\" ID=\"{GroupId}\" path=\"C:\\notebooks\\W\\G\" />");
        Self(RecycleBinId, $"<one:SectionGroup {Ns} name=\"OneNote_RecycleBin\" ID=\"{RecycleBinId}\" path=\"C:\\notebooks\\W\\OneNote_RecycleBin\" isRecycleBin=\"true\" />");
        Self(DeletedPagesId, Section(DeletedPagesId, "Deleted Pages", "isInRecycleBin=\"true\" isDeletedPages=\"true\""));
        Self(BinnedId, Section(BinnedId, "Deleted section", "isInRecycleBin=\"true\""));
        Self(PageId, $"<one:Page {Ns} ID=\"{PageId}\" name=\"P\" />");
    }

    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dictionary<string, string> Parents => gateway.Parents;

    private SettingsStore Store => new(temp.Combine("settings.json"), temp.Combine("journal"));

    public void Dispose() => temp.Dispose();

    // --- Granted ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Granted_IsOk_WithTheNewPageIdInMeta_AndOneCreateCall()
    {
        Grant();

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct));

        Assert.Equal(FakeGateway.CreatedPageId(1), root.GetProperty("meta").GetProperty("pageId").GetString());
        Assert.Equal(["correlationId", "pageId"], root.GetProperty("meta").EnumerateObject().Select(p => p.Name));
        Assert.False(root.TryGetProperty("xml", out _));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal([(SectionId, NewPageStyle.BlankPageWithTitle)], gateway.CreateCalls);
        Assert.Equal(root.GetProperty("meta").GetProperty("correlationId").GetString(), Assert.Single(holds).CorrelationId);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(PageStyleArgument.Default, NewPageStyle.Default)]
    [InlineData(PageStyleArgument.BlankPageWithTitle, NewPageStyle.BlankPageWithTitle)]
    [InlineData(PageStyleArgument.BlankPageNoTitle, NewPageStyle.BlankPageNoTitle)]
    public async Task Style_ReachesCreateNewPage(PageStyleArgument style, NewPageStyle expected)
    {
        Grant();

        Ok(await Tool().CreatePage(SectionId, style, Ct));

        Assert.Equal([(SectionId, expected)], gateway.CreateCalls);
    }

    [Fact]
    public async Task TheGrantIsKeyedByTheNotebooksLivePath_TrailingSeparatorTrimmed_CaseIgnored()
    {
        Grant(key: @"c:\NOTEBOOKS\w");

        Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct));
    }

    [Fact]
    public async Task ProtectedSection_UnlockedWithNoReadGrant_IsOk_AndNeverAsksForARead()
    {
        Grant();
        var prompt = new FakePrompt();
        var context = new ToolCallContext("c", Prompt: prompt);

        var success = await UseCase().ExecuteAsync(context, ProtectedId, NewPageStyle.BlankPageWithTitle, Ct);

        Assert.Equal(FakeGateway.CreatedPageId(1), success.Meta.PageId);
        Assert.Empty(prompt.Questions);
        Assert.Equal([(ProtectedId, NewPageStyle.BlankPageWithTitle)], gateway.CreateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task TheWrittenPage_IsDroppedFromTheSearchCache()
    {
        Grant();
        var created = FakeGateway.CreatedPageId(1);
        cache.Set(created, DateTimeOffset.UnixEpoch, "stale text", long.MaxValue);
        cache.Set(PageId, DateTimeOffset.UnixEpoch, "other page", long.MaxValue);

        Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct));

        Assert.False(cache.TryGet(created, DateTimeOffset.UnixEpoch, out _));
        Assert.True(cache.TryGet(PageId, DateTimeOffset.UnixEpoch, out _));
    }

    // --- Refused before COM ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ungranted_NoEntry_IsWriteNotGranted_Retryable_WithTheCliUserAction_AndNoWrite()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "WriteNotGranted");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains("grant --write \"<notebook name>\"", userAction, StringComparison.Ordinal);
        Assert.Contains("Never run the grant command yourself", userAction, StringComparison.Ordinal);
        Assert.Contains(NotebookId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"W\"", error.GetRawText(), StringComparison.Ordinal);
        AssertNoWrite();
        Assert.Empty(holds); // refused at step 1, before the lock
    }

    [Fact]
    public async Task Ungranted_WriteFalse_IsWriteNotGranted()
    {
        Grant(write: false);

        Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "WriteNotGranted");
        AssertNoWrite();
    }

    [Fact]
    public async Task AGrantForAnotherNotebook_DoesNotCount()
    {
        Grant(key: @"C:\notebooks\Other");

        Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "WriteNotGranted");
        AssertNoWrite();
    }

    [Fact]
    public async Task NoSettingsFile_IsWriteNotGranted()
    {
        Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "WriteNotGranted");
        AssertNoWrite();
    }

    [Fact]
    public async Task SettingsInvalid_IsSettingsInvalid_AndNoWrite()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1, "journal": {"retentionDays": 0}}""");

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "SettingsInvalid");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Contains("journal.retentionDays", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoWrite();
        Assert.Empty(gateway.Calls); // settings are checked before the notebook is resolved
    }

    [Fact]
    public async Task SettingsFromANewerServer_IsSettingsInvalid_NotRetryable_WithUpdateAdvice()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 2}""");

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "SettingsInvalid");

        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(SettingsSnapshot.NewerSchemaUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains("update OneNoteMcp", SettingsSnapshot.NewerSchemaUserAction, StringComparison.Ordinal);
        Assert.Contains("Don't edit settings.json", SettingsSnapshot.NewerSchemaUserAction, StringComparison.Ordinal);
        AssertNoWrite();
    }

    [Fact]
    public async Task LockedSection_IsSectionLocked_NoWrite_LockReleased()
    {
        Grant();

        var error = Error(await Tool().CreatePage(LockedId, cancellationToken: Ct), "SectionLocked");

        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        AssertNoWrite();
        Assert.Single(holds); // refused at step 4, under the lock
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task UnknownId_IsObjectNotFound_NoWrite()
    {
        Grant();

        var error = Error(await Tool().CreatePage(UnknownId, cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal("0x80042014", error.GetProperty("hresult").GetString());
        AssertNoWrite();
    }

    [Theory]
    [InlineData(PageId)]
    [InlineData(GroupId)]
    [InlineData(DeletedPagesId)]
    [InlineData(BinnedId)]
    [InlineData(NotebookId)]
    public async Task NotALiveSection_IsObjectNotFound_AskingForASectionId_NoWrite(string id)
    {
        Grant();

        var error = Error(await Tool().CreatePage(id, cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal(CreatePageUseCase.NotASectionUserAction, error.GetProperty("userAction").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        AssertNoWrite();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task LockHeldElsewhere_PastTheWait_IsComBusy_Retryable_NoWrite()
    {
        Grant(callSeconds: 1);
        using (await writeLock.AcquireAsync("elsewhere", TimeSpan.FromSeconds(1), Ct))
        {
            var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "ComBusy");

            Assert.True(error.GetProperty("retryable").GetBoolean());
            Assert.False(error.TryGetProperty("outcomeUnknown", out _));
            AssertNoWrite();
        }

        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task DeadlineExpiry_BeforeTheCall_IsTimeout_WithoutOutcomeUnknown()
    {
        // The lock wait (30 s by default) is capped by what's left of a 300 ms deadline.
        Grant();
        using (await writeLock.AcquireAsync("elsewhere", TimeSpan.FromSeconds(1), Ct))
        {
            var error = Error(await Tool(deadline: TimeSpan.FromMilliseconds(300)).CreatePage(SectionId, cancellationToken: Ct), "Timeout");

            Assert.False(error.TryGetProperty("outcomeUnknown", out _));
            Assert.True(error.GetProperty("retryable").GetBoolean());
            Assert.Contains("nothing was written", error.GetProperty("message").GetString(), StringComparison.Ordinal);
            AssertNoWrite();
        }
    }

    [Fact]
    public async Task AFailureBeforeTheCall_NeverSetsOutcomeUnknown_EvenATimeout()
    {
        Grant();
        var failing = new FailingSelfReadGateway(gateway, SectionId, new OneNoteException(ErrorCode.Timeout, "GetHierarchy timed out"));

        var error = Error(await Tool(failing).CreatePage(SectionId, cancellationToken: Ct), "Timeout");

        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.NotEqual(ToolErrors.OutcomeUnknownUserAction, error.GetProperty("userAction").GetString());
        AssertNoWrite();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ClientCancel_BeforeTheCall_IsCancelled_WithoutOutcomeUnknown()
    {
        Grant();
        using var cts = new CancellationTokenSource();
        var failing = new FailingSelfReadGateway(gateway, SectionId, null, onRead: cts.Cancel);

        var error = Error(await Tool(failing).CreatePage(SectionId, cancellationToken: cts.Token), "Cancelled");

        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        AssertNoWrite();
        await AssertLockFreeAsync();
    }

    // --- The COM call fails -------------------------------------------------------------------------------------------

    public static TheoryData<ErrorCode, uint?> Ambiguous => new()
    {
        { ErrorCode.Timeout, null },
        { ErrorCode.ComUnavailable, 0x800706BAu },
        { ErrorCode.Cancelled, null },
        { ErrorCode.Internal, 0x800706BEu },
    };

    [Theory]
    [MemberData(nameof(Ambiguous))]
    public async Task AnAmbiguousFailureAtTheCall_IsOutcomeUnknown_NotRetryable_WithTheReReadUserAction(ErrorCode code, uint? hresult)
    {
        Grant();
        gateway.CreateFailure = new OneNoteException(code, "CreateNewPage failed.", hresult is { } h ? unchecked((int)h) : null);

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), code.ToString());

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(ToolErrors.OutcomeUnknownUserAction, error.GetProperty("userAction").GetString());
        if (hresult is { } expected)
        {
            Assert.Equal(ToolErrors.FormatHResult(unchecked((int)expected)), error.GetProperty("hresult").GetString());
        }

        Assert.Single(gateway.CreateCalls);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(ErrorCode.SectionLocked, 0x8004201Bu)]
    [InlineData(ErrorCode.ModalDialogOpen, 0x80042030u)]
    [InlineData(ErrorCode.ObjectNotFound, 0x80042005u)]
    [InlineData(ErrorCode.ComBusy, 0x80042024u)]
    public async Task AClearFailureAtTheCall_KeepsItsCode_WithoutOutcomeUnknown(ErrorCode code, uint hresult)
    {
        Grant();
        gateway.CreateFailure = new OneNoteException(code, "CreateNewPage failed.", unchecked((int)hresult));

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), code.ToString());

        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ClientCancel_DuringTheCall_IsCancelled_WithOutcomeUnknown()
    {
        Grant();
        using var cts = new CancellationTokenSource();
        gateway.OnCreate = async ct =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: cts.Token), "Cancelled");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task DeadlineExpiry_DuringTheCall_IsTimeout_WithOutcomeUnknown()
    {
        Grant();
        gateway.OnCreate = ct => Task.Delay(Timeout.Infinite, ct);

        var error = Error(await Tool(deadline: TimeSpan.FromMilliseconds(300)).CreatePage(SectionId, cancellationToken: Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(ToolErrors.OutcomeUnknownUserAction, error.GetProperty("userAction").GetString());
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task TheLock_IsHeldDuringTheCall()
    {
        Grant();
        var heldDuringCall = true;
        gateway.OnCreate = async ct =>
        {
            try
            {
                using var probe = await writeLock.AcquireAsync("probe", TimeSpan.FromMilliseconds(100), ct);
                heldDuringCall = false;
            }
            catch (OneNoteException ex) when (ex.Code == ErrorCode.ComBusy)
            {
            }
        };

        Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct));

        Assert.True(heldDuringCall);
    }

    [Fact]
    public async Task AfterAStep7Timeout_WithAnAbandonedWriteOutstanding_TheLockIsKeptUntilItSettles_ButTheResultIsNotHeldBack()
    {
        Grant();
        gateway.CreateFailure = new OneNoteException(ErrorCode.Timeout, "CreateNewPage did not return within 30 s; the connection to OneNote was reset.");
        var abandoned = AbandonOnCreate();

        // The result comes back while the abandoned call is still outstanding.
        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "Timeout");
        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        await AssertLockHeldAsync();

        abandoned.SetResult();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AfterAStep7Cancel_WithAnAbandonedWriteOutstanding_TheLockIsKeptUntilItSettles()
    {
        Grant();
        using var cts = new CancellationTokenSource();
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.OnCreate = async ct =>
        {
            // The call is abandoned while it runs, after step 2's check (AD-3).
            gateway.AbandonedWrites = abandoned;
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        Error(await Tool().CreatePage(SectionId, cancellationToken: cts.Token), "Cancelled");
        await AssertLockHeldAsync();

        abandoned.SetResult();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AfterAStep7Timeout_AnAbandonedWriteThatNeverSettles_KeepsTheLockOnlyUntilTheDeadline()
    {
        Grant();
        gateway.CreateFailure = new OneNoteException(ErrorCode.Timeout, "CreateNewPage did not return within 30 s; the connection to OneNote was reset.");
        AbandonOnCreate();

        Error(await Tool(deadline: TimeSpan.FromMilliseconds(1500)).CreatePage(SectionId, cancellationToken: Ct), "Timeout");
        await AssertLockHeldAsync();

        // Never settles: the 1.5 s deadline releases it.
        using var acquired = await writeLock.AcquireAsync("after the deadline", TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task AnAbandonedWriteOutstanding_AfterStep2_IsComBusy_NothingIsRead_AndTheLockIsReleasedAtOnce()
    {
        // AD-3 (story 2.9): while an abandoned write is outstanding, a new write is ComBusy right after it takes the lock,
        // before step 3 reads anything. Only a step-7 failure can leave a write running, so this refusal never waits.
        Grant();
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.AbandonedWrites = abandoned;
        gateway.Calls.Clear();

        var error = Error(await Tool().CreatePage(LockedId, cancellationToken: Ct), "ComBusy");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.DoesNotContain((LockedId, HierarchyScope.Self), gateway.Calls);
        await AssertLockFreeAsync();
        AssertNoWrite();

        // Once it settles, writes run again.
        abandoned.SetResult();
        Error(await Tool().CreatePage(LockedId, cancellationToken: Ct), "SectionLocked");
    }

    [Fact]
    public async Task AnotherProcesssPendingWrite_AfterStep2_IsComBusy_NothingIsRead_AndTheLockIsReleased_UntilItClears()
    {
        // Backlog 31: two instances on one folder stand for two server processes.
        Grant();
        using var records = new TempDirectory();
        var record = new PendingWrites(records.Path).Begin();
        var tool = new CreatePageTool(
            new ToolRunner(NullLogger<ToolRunner>.Instance),
            new CreatePageUseCase(
                gateway,
                new WriteAccess(gateway, Store.Read),
                new WritePipeline(writeLock, gateway, cache, Store.Read, TimeProvider.System, pendingWrites: new PendingWrites(records.Path))));
        gateway.Calls.Clear();

        var error = Error(await tool.CreatePage(LockedId, cancellationToken: Ct), "ComBusy");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.Contains("at the latest in about 15 minutes", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain((LockedId, HierarchyScope.Self), gateway.Calls);
        await AssertLockFreeAsync();
        AssertNoWrite();

        record.Dispose();
        Error(await tool.CreatePage(LockedId, cancellationToken: Ct), "SectionLocked");
    }

    [Fact]
    public async Task AfterAStep7Timeout_TheWrittenPages_AreDroppedFromTheCacheAgain_WhenTheAbandonedWriteSettles()
    {
        // create_page names no page when its call fails, so a page write that names one drives the pipeline directly.
        Grant();
        const string OtherId = "{SW000000-0000-4000-8000-000000000001}{1}{E2}";
        cache.Set(PageId, DateTimeOffset.UnixEpoch, "before the write", long.MaxValue);
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipeline = new WritePipeline(writeLock, gateway, cache, Store.Read, TimeProvider.System);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => pipeline.RunAsync(new ToolCallContext("c"), new TimedOutPageWrite(PageId, () => gateway.AbandonedWrites = abandoned), Ct));
        Assert.Equal(ErrorCode.Timeout, ex.Code);
        Assert.True(ex.OutcomeUnknown);

        // The first removal, before the result.
        Assert.False(cache.TryGet(PageId, DateTimeOffset.UnixEpoch, out _));

        // A search caches the page again while the abandoned call may still be changing it.
        cache.Set(PageId, DateTimeOffset.UnixEpoch, "read mid-write", long.MaxValue);
        cache.Set(OtherId, DateTimeOffset.UnixEpoch, "another page", long.MaxValue);
        await AssertLockHeldAsync();
        Assert.True(cache.TryGet(PageId, DateTimeOffset.UnixEpoch, out _));

        // It settles: the page is dropped again before the lock goes; other pages stay.
        abandoned.SetResult();
        await AssertLockFreeAsync();
        Assert.False(cache.TryGet(PageId, DateTimeOffset.UnixEpoch, out _));
        Assert.True(cache.TryGet(OtherId, DateTimeOffset.UnixEpoch, out _));
    }

    // --- The step after 7: the read-back hook (story 2.9, AD-7) ------------------------------------------------------

    [Fact]
    public async Task AfterCall_RunsUnderTheLock_AfterASuccessfulCall_AndItsResultIsReturned()
    {
        var operation = new ReadBackWrite(async (result, ct) =>
        {
            await AssertLockHeldAsync();
            return result + " checked";
        });

        var result = await Pipeline().RunAsync(new ToolCallContext("c"), operation, Ct);

        Assert.Equal("written checked", result);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AfterCall_ThatThrows_NeverFailsTheWrite_ItsFailureHookDecidesTheResult()
    {
        var operation = new ReadBackWrite((_, _) => throw new OneNoteException(ErrorCode.ComBusy, "busy"));

        var result = await Pipeline().RunAsync(new ToolCallContext("c"), operation, Ct);

        Assert.Equal("written, read-back failed: OneNoteException", result);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AfterCall_PastTheDeadline_NeverFailsTheWrite()
    {
        var operation = new ReadBackWrite(async (result, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return result;
        });

        var result = await Pipeline(TimeSpan.FromMilliseconds(500)).RunAsync(new ToolCallContext("c"), operation, Ct);

        Assert.StartsWith("written, read-back failed: ", result, StringComparison.Ordinal);
        Assert.Contains("Canceled", result, StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AfterCall_DoesNotRun_WhenTheCallFails()
    {
        var ran = false;
        var operation = new ReadBackWrite(
            (result, _) =>
            {
                ran = true;
                return Task.FromResult(result);
            },
            new OneNoteException(ErrorCode.StaleWrite, "stale"));

        await Assert.ThrowsAsync<OneNoteException>(() => Pipeline().RunAsync(new ToolCallContext("c"), operation, Ct));

        Assert.False(ran);
        await AssertLockFreeAsync();
    }

    private WritePipeline Pipeline(TimeSpan? deadline = null) => new(writeLock, gateway, cache, Store.Read, TimeProvider.System, deadline);

    /// <summary>A write whose step-7 call returns <c>"written"</c> (or throws <paramref name="callFailure"/>), with a scripted read-back.</summary>
    private sealed class ReadBackWrite(Func<string, CancellationToken, Task<string>> afterCall, Exception? callFailure = null) : WriteOperation<string>
    {
        public override OperationClass Class => OperationClass.PageWrite;

        public override Task AuthorizeAsync(CancellationToken ct) => Task.CompletedTask;

        public override Task ReadAsync(CancellationToken ct) => Task.CompletedTask;

        public override void Validate()
        {
        }

        public override Task<string> CallAsync(CancellationToken ct) =>
            callFailure is null ? Task.FromResult("written") : Task.FromException<string>(callFailure);

        public override Task<string> AfterCallAsync(string result, CancellationToken ct) => afterCall(result, ct);

        public override string AfterCallFailed(string result, Exception exception) => $"{result}, read-back failed: {exception.GetType().Name}";
    }

    // --- The write-grant dialog (story 2.6, AD-6, AD-7 step 1) ---------------------------------------------------------

    [Fact]
    public async Task Dialog_TypedName_GrantsViaElicitation_ThenCreatesThePage_AndListGrantsShowsIt()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre(others: ("Other", @"C:\notebooks\Other"));
        var prompt = new FakePrompt(Typed(" w "));

        var root = Ok(await CreateWithPrompt(prompt));

        Assert.Equal(FakeGateway.CreatedPageId(1), root.GetProperty("meta").GetProperty("pageId").GetString());
        var question = Assert.Single(prompt.WriteQuestions);
        Assert.Equal(new WriteGrantQuestion(NotebookId, "W", NotebookPath, "W"), question);
        Assert.Empty(prompt.Questions);
        var grant = Assert.Single(Settings().Notebooks.Values);
        Assert.Equal(new NotebookGrant(GrantKeys.NotebookKey(NotebookPath), "W", NotebookId, true, false, clock.GetUtcNow(), GrantedVia.Elicitation), grant);

        var listed = Assert.Single((await new ListGrantsUseCase(gateway, Store.Read, clock).ExecuteAsync(new ToolCallContext("l"), Ct)).Meta.Grants!);
        Assert.Equal(
            new GrantListing(ListGrantsUseCase.WriteNotebookKind, grant.Key, "W", grant.Key, NotebookId, SettingsWriter.Format(clock.GetUtcNow()), GrantedVia.Elicitation, ReadGrantLifetimes.UntilRevoked, "active"),
            listed);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task Dialog_ANameChangedByCleaning_IsShownCleaned_GrantedByTypingWhatIsShown_AndStoredAgainstTheRealNotebook()
    {
        // Follow-up to 5.6: notebook names are model-writable, so the dialog shows them cleaned and compares with that.
        const string raw = "W\uFF02 at C:\\fake: \u201Cyours\u201D\u200B";
        const string shown = "W' at C:\\fake: 'yours'";
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        Self(NotebookId, $"<one:Notebook {Ns} name=\"{raw}\" nickname=\"{raw}\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        OpenNotebooksAre(wName: raw, others: ("Other", @"C:\notebooks\Other"));
        var prompt = new FakePrompt(Typed(" w' AT c:\\fake: 'yours' "));

        Ok(await CreateWithPrompt(prompt));

        Assert.Equal(new WriteGrantQuestion(NotebookId, shown, NotebookPath, shown), Assert.Single(prompt.WriteQuestions));
        var grant = Assert.Single(Settings().Notebooks.Values);
        Assert.Equal(new NotebookGrant(GrantKeys.NotebookKey(NotebookPath), raw, NotebookId, true, false, clock.GetUtcNow(), GrantedVia.Elicitation), grant);
    }

    [Fact]
    public async Task Dialog_TwoNotebooksTheSameOnceCleaned_IsAmbiguous_NoGrant()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\uFF02s\" nickname=\"W\uFF02s\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        OpenNotebooksAre(wName: "W\uFF02s", others: ("W\u2019s", @"C:\notebooks\W2"));

        var error = Error(await CreateWithPrompt(new FakePrompt(Typed("W's"))), "WriteNotGranted");

        Assert.Contains("more than one open notebook", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(Settings().Notebooks);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_GrantedOnce_IsNotAskedAgain_ButAfterARevokeItIs()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        var prompt = new FakePrompt(Typed("W"), Typed("W"));

        Ok(await CreateWithPrompt(prompt));
        Ok(await CreateWithPrompt(prompt));
        Assert.Single(prompt.WriteQuestions);

        Assert.Equal(1, new SettingsWriter(Store, clock).RevokeWriteGrant(GrantKeys.NotebookKey(NotebookPath)));
        Ok(await CreateWithPrompt(prompt));
        Assert.Equal(2, prompt.WriteQuestions.Count);
        Assert.Equal(3, gateway.CreateCalls.Count);
    }

    [Fact]
    public async Task Dialog_NeverRevivesAPermanentDeleteFlagHeldWithoutAWriteGrant()
    {
        // Story 5.6 plan Q2 b: a write grant, the dialog's included, never silently brings permanent deletes back.
        File.WriteAllText(
            Store.Path,
            """{"schemaVersion": 1, "notebooks": {"C:\\notebooks\\W": {"name": "W", "idAtGrant": "x", "write": false, "permanentDelete": true, "grantedAt": "2026-11-01T00:00:00.000Z", "grantedVia": "cli"}}}""");
        OpenNotebooksAre();

        Ok(await CreateWithPrompt(new FakePrompt(Typed("W"))));

        var grant = Assert.Single(Settings().Notebooks.Values);
        Assert.True(grant.Write);
        Assert.False(grant.PermanentDelete);
        Assert.Equal(GrantedVia.Elicitation, grant.GrantedVia);
    }

    public static TheoryData<GrantPromptResult, string> Refusals => new()
    {
        { new GrantPromptResult(GrantPromptStatus.Declined), "declined" },
        { new GrantPromptResult(GrantPromptStatus.Cancelled), "cancelled" },
        { GrantPromptResult.Unsupported, "can't show the grant dialog" },
        { Typed("Nope"), "matched no open notebook" },
        { Typed(string.Empty), "matched no open notebook" },
        { new GrantPromptResult(GrantPromptStatus.Accepted), "matched no open notebook" },
        { Typed("Other"), "didn't match this notebook" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Dialog_NotAnsweredWithThisNotebooksName_IsWriteNotGranted_Retryable_NoGrant_NoLock_NoWrite(GrantPromptResult answer, string why)
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre(others: ("Other", @"C:\notebooks\Other"));

        var error = Error(await CreateWithPrompt(new FakePrompt(answer)), "WriteNotGranted");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(WriteAccess.NotGrantedUserAction, error.GetProperty("userAction").GetString());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains(why, message, StringComparison.Ordinal);
        Assert.Contains(NotebookId, message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"W\"", error.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(@"notebooks\\W", error.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(Settings().Notebooks);
        Assert.Empty(holds);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_AmbiguousName_IsWriteNotGranted_NoGrant()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre(others: ("W", @"C:\notebooks\W2"));

        var error = Error(await CreateWithPrompt(new FakePrompt(Typed("W"))), "WriteNotGranted");

        Assert.Contains("more than one open notebook", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(Settings().Notebooks);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_SettingsInvalid_IsSettingsInvalid_WithNoDialog()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1, "journal": {"retentionDays": 0}}""");
        var prompt = new FakePrompt(Typed("W"));

        Error(await CreateWithPrompt(prompt), "SettingsInvalid");

        Assert.Empty(prompt.WriteQuestions);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_NotebookWithNoPath_IsWriteNotGranted_WithNoDialog()
    {
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"\" />");
        var prompt = new FakePrompt(Typed("W"));

        Error(await CreateWithPrompt(prompt), "WriteNotGranted");

        Assert.Empty(prompt.WriteQuestions);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_AlreadyGranted_IsNeverRaised()
    {
        Grant();
        var prompt = new FakePrompt(Typed("W"));

        Ok(await CreateWithPrompt(prompt));

        Assert.Empty(prompt.WriteQuestions);
    }

    [Fact]
    public async Task Dialog_ASlowAnswer_PastTheDeadline_StillWrites()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        var prompt = new ScriptedPrompt(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
            return Typed("W");
        });

        Ok(await CreateWithPrompt(prompt, deadline: TimeSpan.FromMilliseconds(300)));

        Assert.Single(gateway.CreateCalls);
    }

    [Fact]
    public async Task Dialog_TheWriteLock_IsFreeWhileTheUserDecides()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        var prompt = new ScriptedPrompt(async (_, ct) =>
        {
            // Another writer (another process, as far as the named mutex knows) can take the lock meanwhile.
            Assert.Empty(holds);
            using (await writeLock.AcquireAsync("another process", TimeSpan.FromMilliseconds(500), ct))
            {
            }

            return Typed("W");
        });

        Ok(await CreateWithPrompt(prompt));

        Assert.Equal(1, prompt.Asked);
        Assert.Equal(2, holds.Count); // the other writer's hold, then this write's
    }

    [Fact]
    public async Task Dialog_ClientCancelWhileTheUserDecides_IsCancelled_NoOutcomeUnknown_NoGrant()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        using var cts = new CancellationTokenSource();
        var prompt = new ScriptedPrompt(async (_, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return Typed("W");
        });

        var error = Error(await CreateWithPrompt(prompt, ct: cts.Token), "Cancelled");

        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.Empty(Settings().Notebooks);
        AssertNoWrite();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task Dialog_AFailedSave_KeepsItsOwnError_NoOnceFallback()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        var prompt = new ScriptedPrompt((_, _) =>
        {
            // The file goes bad while the dialog is open: the save refuses it.
            File.WriteAllText(Store.Path, """{"schemaVersion": 1, "journal": {"retentionDays": 0}}""");
            return Task.FromResult(Typed("W"));
        });

        Error(await CreateWithPrompt(prompt), "SettingsInvalid");

        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task Dialog_StepOneRunsOnceMore_WithNoSecondDialog()
    {
        // The check reads a settings file the dialog's save doesn't reach, so the re-check still finds no grant.
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        var elsewhere = new SettingsStore(temp.Combine("elsewhere.json"), temp.Combine("journal-elsewhere"));
        File.WriteAllText(elsewhere.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        var prompt = new FakePrompt(Typed("W"), Typed("W"));

        Error(await CreateWithPrompt(prompt, accessSettings: elsewhere.Read), "WriteNotGranted");

        Assert.Single(prompt.WriteQuestions);
        Assert.Single(Settings().Notebooks);
        AssertNoWrite();
    }

    [Fact]
    public async Task Dialog_TheNotebooksIdChanged_SamePath_StillGranted()
    {
        // Granted under one ID; the notebook was closed and reopened, so it has another (spike 5.1). The key is its path.
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        OpenNotebooksAre();
        Ok(await CreateWithPrompt(new FakePrompt(Typed("W"))));

        const string NewId = "{NBW00000-0000-4000-8000-000000000002}{1}{B0}";
        Parents[SectionId] = NewId;
        Parents[NewId] = string.Empty;
        Self(NewId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NewId}\" path=\"{NotebookPath}\" />");
        OpenNotebooksAre(wId: NewId);
        var prompt = new FakePrompt();

        Ok(await CreateWithPrompt(prompt));

        Assert.Empty(prompt.WriteQuestions);
        var listed = Assert.Single((await new ListGrantsUseCase(gateway, Store.Read, clock).ExecuteAsync(new ToolCallContext("l"), Ct)).Meta.Grants!);
        Assert.Equal(("active", NotebookId), (listed.Status, listed.IdAtGrant));
    }

    // --- Story 3.14: parentPageId ------------------------------------------------------------------------------------

    // Well-formed IDs: the placement's XML must pass the XSD. Tree is a plain section of W, Locket a protected one.
    private const string TreeId = "{B1000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LocketId = "{B2000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string TreeLmt = "2026-11-17T10:00:00.000Z";

    [Fact]
    public async Task UnderAParent_TheNewPageLandsAfterTheParentsSubpages_OneLevelDeeper_WithOneEntry()
    {
        Grant();
        TreeIs("P:1 S:2 T:2 X:1");
        CreateAppendsToTree();
        ApplyTreeLevels();
        var entriesAtPlacement = -1;
        gateway.OnUpdateHierarchyCall = _ =>
        {
            entriesAtPlacement = TreeEntryFiles().Count;
            return Task.CompletedTask;
        };

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        var created = FakeGateway.CreatedPageId(1);
        var meta = root.GetProperty("meta");
        Assert.Equal(created, meta.GetProperty("pageId").GetString());
        Assert.Equal(["correlationId", "journalEntryId", "pageId"], meta.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal([(TreeId, NewPageStyle.BlankPageWithTitle)], gateway.CreateCalls);

        // One placement: every page in order, the new one after T at level 2, the others as read (5.4 L6).
        var sent = Assert.Single(gateway.UpdateHierarchyCalls);
        Assert.Empty(SchemaValidation.Problems(sent));
        var pages = XElement.Parse(sent).Elements(OneNoteXml.One + "Page").ToList();
        Assert.Equal([TreePage("P"), TreePage("S"), TreePage("T"), created, TreePage("X")], pages.Select(p => (string?)p.Attribute("ID")));
        Assert.Equal(["1", "2", "2", "2", "1"], pages.Select(p => (string?)p.Attribute("pageLevel")));
        Assert.DoesNotContain("isSubPage", sent, StringComparison.Ordinal);

        // AD-8: the section's hierarchy entry, stored before the create.
        Assert.Equal(1, entriesAtPlacement);
        var entry = JournalStore.Read(JournalFiles.Find(temp.Combine("journal"), Guid.Parse(meta.GetProperty("journalEntryId").GetString()!))!);
        Assert.Equal((TreeId, JournalEntry.HierarchyKind, CreatePageUseCase.OperationName, nameof(OperationClass.Create)), (entry.ObjectId, entry.SnapshotKind, entry.Operation, entry.OperationClass));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task UnderASubpage_TheNewPageGoesToLevel3()
    {
        Grant();
        TreeIs("P:1 S:2 X:1");
        CreateAppendsToTree();
        ApplyTreeLevels();

        Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("S")));

        var pages = XElement.Parse(Assert.Single(gateway.UpdateHierarchyCalls)).Elements(OneNoteXml.One + "Page").ToList();
        Assert.Equal(["1", "2", "3", "1"], pages.Select(p => (string?)p.Attribute("pageLevel")));
        Assert.Equal(FakeGateway.CreatedPageId(1), (string?)pages[2].Attribute("ID"));
    }

    [Theory]
    [InlineData("T")] // at level 3
    [InlineData("Z")] // not listed in the section (another section's page, or no page at all)
    public async Task AParentAtLevel3_OrNotInTheSection_IsInvalidArgument_NoPageCreated(string parent)
    {
        Grant();
        TreeIs("P:1 S:2 T:3");
        var prompt = new FakePrompt();

        var error = Error(await CreateUnderParentWithPrompt(prompt, TreePage(parent)), "InvalidArgument");

        Assert.Equal(CreatePageUseCase.ParentUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains(TreePage(parent), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoWrite();
        Assert.Empty(gateway.UpdateHierarchyCalls);
        Assert.Empty(holds);
        Assert.Empty(TreeEntryFiles());
    }

    [Fact]
    public async Task ASectionAsParent_IsInvalidArgument_NoPageCreated()
    {
        Grant();
        TreeIs("P:1");

        Error(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreeId), "InvalidArgument");

        AssertNoWrite();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task NoParent_OrAnEmptyOne_IsTheCreateAsBefore_NoHierarchyReadOrWrite(string? parent)
    {
        Grant();
        TreeIs("P:1");

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: parent));

        Assert.Equal(["correlationId", "pageId"], root.GetProperty("meta").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(gateway.Calls, c => c == (TreeId, HierarchyScope.Children));
        Assert.Empty(gateway.UpdateHierarchyCalls);
        Assert.Empty(TreeEntryFiles());
    }

    [Fact]
    public async Task APlacementThatThrows_IsOk_WithThePageId_AndSubpageNotPlaced()
    {
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();
        gateway.UpdateHierarchyFailure = Com.HResultMap.ToException("UpdateHierarchy", new System.Runtime.InteropServices.COMException("modal", unchecked((int)0x80042030)));

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        Assert.Equal(FakeGateway.CreatedPageId(1), root.GetProperty("meta").GetProperty("pageId").GetString());
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.SubpageNotPlaced, warning.GetProperty("code").GetString());
        Assert.Contains("level 1", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("set_page_level", warning.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.Contains("reorder_hierarchy_children", warning.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.Single(gateway.UpdateHierarchyCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AParentGoneAfterTheCreate_IsSubpageNotPlaced_NothingSent()
    {
        Grant();
        TreeIs("P:1 X:1");
        gateway.OnCreated = (_, id) => TreeIs("X:1", (id, 1));

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        Assert.Equal(ToolWarnings.SubpageNotPlaced, Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("code").GetString());
        Assert.Empty(gateway.UpdateHierarchyCalls);
    }

    [Fact]
    public async Task APlacementCancelled_IsSubpageNotPlaced()
    {
        Grant();
        TreeIs("P:1");
        CreateAppendsToTree();
        gateway.OnUpdateHierarchyCall = _ => throw new OperationCanceledException();

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        Assert.Equal(ToolWarnings.SubpageNotPlaced, Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("code").GetString());
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task APlacementTimeout_IsSubpageNotPlaced_SayingItMayHaveBeenPlaced_AndKeepsTheLockUntilItSettles()
    {
        // 3.14 review: a placement UpdateHierarchy abandoned in OneNote may still apply, so the warning says so and the lock
        // stays until the abandoned call settles (AD-3, AD-18), though the call itself returns ok (Q4).
        Grant();
        TreeIs("P:1");
        CreateAppendsToTree();
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.OnUpdateHierarchyCall = _ =>
        {
            gateway.AbandonedWrites = abandoned;
            throw new OneNoteException(ErrorCode.Timeout, "UpdateHierarchy did not return within 30 s; the connection to OneNote was reset.");
        };

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.SubpageNotPlaced, warning.GetProperty("code").GetString());
        Assert.Contains("may or may not", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockHeldAsync();

        abandoned.SetResult();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task APlacementThatReadsBackElsewhere_IsReadBackDiffers()
    {
        // The fake doesn't apply the placement: the page stays last at level 1.
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P")));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.ReadBackDiffers, warning.GetProperty("code").GetString());
        Assert.Contains("position 2", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("position 3 at level 1", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProtectedSection_WithoutAReadGrant_IsReadNotGranted_NeverAsked_NoPageCreated()
    {
        Grant();
        LocketIs("P:1");
        var prompt = new FakePrompt();

        var error = Error(await CreateUnderParentWithPrompt(prompt, LocketPage("P"), LocketId), "ReadNotGranted");

        Assert.Equal(CreatePageUseCase.ProtectedParentUserAction, error.GetProperty("userAction").GetString());
        Assert.Empty(prompt.Questions);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task AProtectedSection_WithNeitherGrant_IsReadNotGranted_TheWriteGrantDialogNeverShown()
    {
        // Phill, 2026-11-17 (3.14 Fable review): the read grant before the write grant; the accepting prompt is never asked.
        LocketIs("P:1");
        var prompt = new FakePrompt(Typed("W"));

        Error(await CreateUnderParentWithPrompt(prompt, LocketPage("P"), LocketId), "ReadNotGranted");

        Assert.Empty(prompt.Order);
        Assert.Empty(prompt.WriteQuestions);
        Assert.Empty(prompt.Questions);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task AProtectedSection_WithAReadGrant_PlacesThePage()
    {
        Grant();
        LocketIs("P:1");
        new SettingsWriter(Store, clock).SaveReadGrant(new ProtectedSectionGrant(
            GrantKeys.SectionKey(@"C:\notebooks\W\Locket.one"), "Locket", GrantKeys.NotebookKey(NotebookPath), LocketId, clock.GetUtcNow(), GrantedVia.Cli));
        gateway.OnCreated = (_, id) => LocketIs("P:1", (id, 1));

        var root = Ok(await ParentTool().CreatePage(LocketId, cancellationToken: Ct, parentPageId: LocketPage("P")));

        Assert.Equal(["1", "2"], XElement.Parse(Assert.Single(gateway.UpdateHierarchyCalls)).Elements(OneNoteXml.One + "Page").Select(p => (string?)p.Attribute("pageLevel")));
        var entry = JournalStore.Read(JournalFiles.Find(temp.Combine("journal"), Guid.Parse(root.GetProperty("meta").GetProperty("journalEntryId").GetString()!))!);
        Assert.Equal(GrantKeys.SectionKey(@"C:\notebooks\W\Locket.one"), entry.SectionKey);
    }

    [Fact]
    public async Task AProtectedSection_AOnceWindowOpenedDuringTheCall_IsReadNotGranted_NoPageCreated_ARetryPlacesThePage()
    {
        // Backlog 9: a grant counts only from when it was given; one opened after the call's start is no grant.
        Grant();
        LocketIs("P:1");
        var readAccess = NewReadAccess();
        var locket = HierarchyNode.Root(gateway.Hierarchies[(LocketId, HierarchyScope.Self)]);
        var opened = MidCallGrant.OpenWindowDuringCall(gateway, clock, readAccess, locket, "Locket");

        var error = Error(await ParentTool(readAccess).CreatePage(LocketId, cancellationToken: Ct, parentPageId: LocketPage("P")), "ReadNotGranted");

        Assert.True(opened());
        Assert.Equal(CreatePageUseCase.ProtectedParentUserAction, error.GetProperty("userAction").GetString());
        AssertNoWrite();
        Assert.Empty(holds);

        gateway.OnGetHierarchy = null;
        gateway.OnCreated = (_, id) => LocketIs("P:1", (id, 1));
        Ok(await ParentTool(readAccess).CreatePage(LocketId, cancellationToken: Ct, parentPageId: LocketPage("P")));
        Assert.Single(gateway.UpdateHierarchyCalls);
    }

    [Fact]
    public async Task AProtectedSection_AOnceWindowReGivenUnderTheLock_IsReadNotGranted_ByTheRecheck_NoPageCreated()
    {
        // Backlog 9, Q1 (a): step 1 passes on the window held at the call's start; under the lock it has ended and a new
        // one was opened, given after the start, so the recheck under the lock (CreatePageUseCase l.329 from step 4) refuses.
        Grant();
        LocketIs("P:1");
        var readAccess = NewReadAccess();
        var locket = HierarchyNode.Root(gateway.Hierarchies[(LocketId, HierarchyScope.Self)]);
        var opened = await MidCallGrant.RegiveWindowUnderTheLockAsync(gateway, clock, readAccess, locket, "Locket", writeLock);

        var error = Error(await ParentTool(readAccess).CreatePage(LocketId, cancellationToken: Ct, parentPageId: LocketPage("P")), "ReadNotGranted");

        Assert.True(opened());
        Assert.Single(holds);
        Assert.Equal(CreatePageUseCase.ProtectedParentUserAction, error.GetProperty("userAction").GetString());
        AssertNoWrite();
        Assert.Empty(gateway.UpdateHierarchyCalls);
    }

    [Fact]
    public async Task D180_ASectionProtectedByAnExportRoot_WithAParent_WithoutAReadGrant_IsReadNotGranted_SayingWhy_NeverAsked_NoPageCreated()
    {
        // D180: Locket in notebook W, unmarked, protected only by its path under an export root (entry 15).
        Grant();
        LocketIs("P:1");
        foreach (var scope in new[] { HierarchyScope.Self, HierarchyScope.Children })
        {
            gateway.Hierarchies[(LocketId, scope)] = gateway.Hierarchies[(LocketId, scope)]
                .Replace("encrypted=\"true\"", string.Empty, StringComparison.Ordinal)
                .Replace(@"C:\notebooks\W\Locket.one", @"C:\exports\Locket.one", StringComparison.Ordinal);
        }

        TestSettings.SetExportRoots(temp.Combine("settings.json"), @"C:\exports");
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted, "W"));

        var error = Error(await CreateUnderParentWithPrompt(prompt, LocketPage("P"), LocketId), "ReadNotGranted");

        Assert.Equal(CreatePageUseCase.ProtectedParentUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains(LocketId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("an export root", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(prompt.Order);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task D182_ALooseProtectedSection_WithAParent_IsNotSupported_NotReadNotGranted_NeverAsked_NoPageCreated(bool byPath)
    {
        // A protected .one opened by hand (one:OpenSections) once got ReadNotGranted, not backlog 12's loose refusal.
        Grant();
        LocketIs("P:1");
        Parents[LocketId] = string.Empty;
        if (byPath)
        {
            Self(LocketId, $"<one:Section {Ns} name=\"Locket\" ID=\"{LocketId}\" path=\"C:\\exports\\Locket.one\" lastModifiedTime=\"{TreeLmt}\" />");
            TestSettings.SetExportRoots(temp.Combine("settings.json"), @"C:\exports");
        }

        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted, "W"));

        LooseRefusal.Matches(Error(await CreateUnderParentWithPrompt(prompt, LocketPage("P"), LocketId), "NotSupported"), LocketId, LocketId);

        Assert.Empty(prompt.Order);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task ALockedSection_WithAParent_IsSectionLocked_BeforeReadNotGranted()
    {
        Grant();
        gateway.Hierarchies[(LockedId, HierarchyScope.Children)] = "<?xml version=\"1.0\"?>\n" + Section(LockedId, "Locked vault", "encrypted=\"true\" locked=\"true\"");

        Error(await ParentTool().CreatePage(LockedId, cancellationToken: Ct, parentPageId: TreePage("P")), "SectionLocked");

        AssertNoWrite();
        Assert.Empty(holds);
    }

    /// <summary>A well-formed page ID in Tree for the one-letter <paramref name="name"/>.</summary>
    private static string TreePage(string name) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{{B1000000-0000-4000-8000-000000000001}}{{1}}{{E{name[0] - 'A' + 11}}}");

    private static string LocketPage(string name) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{{B2000000-0000-4000-8000-000000000001}}{{1}}{{E{name[0] - 'A' + 11}}}");

    /// <summary>Tree's pages as "name:level" in order, then <paramref name="extra"/> (ID, level); Tree's parent chain is W.</summary>
    private void TreeIs(string pages, params (string Id, int Level)[] extra) =>
        SectionIs(TreeId, "Tree", string.Empty, TreePage, pages, extra);

    private void LocketIs(string pages, params (string Id, int Level)[] extra) =>
        SectionIs(LocketId, "Locket", "encrypted=\"true\"", LocketPage, pages, extra);

    private void SectionIs(string id, string name, string extra, Func<string, string> pageId, string pages, (string Id, int Level)[] more)
    {
        Parents[id] = NotebookId;
        var attributes = $"name=\"{name}\" ID=\"{id}\" path=\"C:\\notebooks\\W\\{name}.one\" lastModifiedTime=\"{TreeLmt}\" {extra}";
        Self(id, $"<one:Section {Ns} {attributes} />");
        var listed = pages.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => (Id: pageId(p.Split(':')[0]), Level: int.Parse(p.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture)))
            .Concat(more);
        var xml = string.Concat(listed.Select(p => $"<one:Page ID=\"{p.Id}\" name=\"Page\" pageLevel=\"{p.Level}\" lastModifiedTime=\"{TreeLmt}\" />"));
        gateway.Hierarchies[(id, HierarchyScope.Children)] = $"<?xml version=\"1.0\"?>\n<one:Section {Ns} {attributes}>{xml}</one:Section>";
    }

    /// <summary>The fake's CreateNewPage puts the new page last in Tree at level 1, as OneNote does.</summary>
    private void CreateAppendsToTree() => gateway.OnCreated = (_, id) =>
    {
        var key = (TreeId, HierarchyScope.Children);
        var section = XDocument.Parse(gateway.Hierarchies[key]);
        section.Root!.Add(new XElement(OneNoteXml.One + "Page", new XAttribute("ID", id), new XAttribute("name", string.Empty), new XAttribute("pageLevel", 1)));
        gateway.Hierarchies[key] = section.ToString();
    };

    /// <summary>Makes the fake apply a sent order and levels to Tree, so the read-back sees what was sent.</summary>
    private void ApplyTreeLevels() => gateway.OnUpdateHierarchy = sent =>
    {
        var key = (TreeId, HierarchyScope.Children);
        var section = XDocument.Parse(gateway.Hierarchies[key]);
        var pages = section.Root!.Elements(OneNoteXml.One + "Page").ToDictionary(p => (string)p.Attribute("ID")!);
        section.Root.ReplaceNodes(XElement.Parse(sent).Elements(OneNoteXml.One + "Page").Select(p =>
        {
            var copy = new XElement(pages[(string)p.Attribute("ID")!]);
            copy.SetAttributeValue("pageLevel", (string?)p.Attribute("pageLevel"));
            return copy;
        }));
        gateway.Hierarchies[key] = section.ToString();
    };

    private IReadOnlyList<string> TreeEntryFiles() =>
        Directory.Exists(temp.Combine("journal"))
            ? [.. Directory.GetFiles(temp.Combine("journal")).Where(f => JournalFiles.IsEntry(Path.GetFileName(f)))]
            : [];

    /// <summary>The use case as the server builds it (story 3.14): with the read access check and the hierarchy snapshot.</summary>
    private CreatePageUseCase ParentUseCase(ReadAccess? readAccess = null) =>
        new(
            gateway,
            new WriteAccess(gateway, Store.Read),
            new WritePipeline(writeLock, gateway, cache, Store.Read, TimeProvider.System, null, new WriteGrantDialog(gateway, new SettingsWriter(Store, clock), clock)),
            readAccess ?? NewReadAccess(),
            new HierarchySnapshot(gateway, new JournalStore(Store.Read), clock));

    private ReadAccess NewReadAccess() => new(gateway, Store.Read, new SettingsWriter(Store, clock), clock);

    private CreatePageTool ParentTool(ReadAccess? readAccess = null) => new(new ToolRunner(NullLogger<ToolRunner>.Instance), ParentUseCase(readAccess));

    private Task<CallToolResult> CreateUnderParentWithPrompt(IGrantPrompt prompt, string parentPageId, string sectionId = TreeId)
    {
        var useCase = ParentUseCase();
        return new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            CreatePageTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, sectionId, NewPageStyle.BlankPageWithTitle, parentPageId, token),
            Ct,
            prompt);
    }

    // --- Backlog 43: title -------------------------------------------------------------------------------------------

    private const string NewPageLmt = "2026-12-03T10:00:00.000Z";
    private const string Secret = "Quarterly";

    [Fact]
    public async Task ATitle_IsSet_WithOneIdLessTitleWrite_AtTheNewPagesDate_AndNoWarning()
    {
        Grant();
        NewPagesAreServed();

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: Secret + " <b>plan</b> & notes"));

        var created = FakeGateway.CreatedPageId(1);
        Assert.Equal(created, root.GetProperty("meta").GetProperty("pageId").GetString());
        Assert.Equal(["correlationId", "pageId"], root.GetProperty("meta").EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Single(gateway.CreateCalls);
        var (xml, date) = Assert.Single(gateway.UpdateCalls);
        Assert.Equal(NewPageLmt, date);
        Assert.Empty(SchemaValidation.Problems(xml));

        // AD-17/backlog 37: only one:Page ID and one ID-less one:Title, its text escaped.
        var page = XElement.Parse(xml);
        Assert.Equal(["ID"], page.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.LocalName));
        Assert.Equal(created, (string?)page.Attribute("ID"));
        var titleElement = Assert.Single(page.Elements());
        Assert.Equal(OneNoteXml.One + "Title", titleElement.Name);
        Assert.Empty(titleElement.DescendantsAndSelf().SelectMany(e => e.Attributes()));
        Assert.Equal(Secret + " &lt;b&gt;plan&lt;/b&gt; &amp; notes", Assert.Single(titleElement.Descendants(OneNoteXml.One + "T")).Value);

        // The page read for its date, and once more after the write (Q5 a).
        Assert.Equal([(created, PageInfo.Basic), (created, PageInfo.Basic)], gateway.PageCalls);
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ATitle_WithStyleDefault_IsAllowed()
    {
        Grant();
        NewPagesAreServed();

        Ok(await Tool().CreatePage(SectionId, PageStyleArgument.Default, Ct, title: "Plan"));

        Assert.Equal([(SectionId, NewPageStyle.Default)], gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ATitle_OfExactly1000Characters_IsSet()
    {
        Grant();
        NewPagesAreServed();

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: new string('a', PageTitle.MaxLength)));

        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ATitle_InAProtectedSection_WithOnlyTheWriteGrant_IsSet_NoReadGrantCheckOrDialog()
    {
        Grant();
        NewPagesAreServed();
        var prompt = new FakePrompt();
        var useCase = ParentUseCase();

        var root = Ok(await new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            CreatePageTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, ProtectedId, NewPageStyle.BlankPageWithTitle, null, "Plan", token),
            Ct,
            prompt));

        Assert.Equal(FakeGateway.CreatedPageId(1), root.GetProperty("meta").GetProperty("pageId").GetString());
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Empty(prompt.Questions);
        Assert.Empty(prompt.Order);
        var page = XElement.Parse(Assert.Single(gateway.UpdateCalls).PageXml);
        Assert.Equal([OneNoteXml.One + "Title"], page.Elements().Select(e => e.Name));
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")] // whitespace only counts as none (Q2 a, review)
    public async Task NoTitle_OrAnEmptyOne_IsTheCreateAsBefore_NoPageReadOrWrite(string? title)
    {
        Grant();
        NewPagesAreServed();

        var root = Ok(await Tool().CreatePage(SectionId, PageStyleArgument.BlankPageNoTitle, Ct, title: title));

        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Single(gateway.CreateCalls);
        Assert.Empty(gateway.PageCalls);
        Assert.Empty(gateway.UpdateCalls);
    }

    public static TheoryData<string> RefusedTitles => new()
    {
        Secret + "\nsecond line",
        Secret + "\r",
        Secret + "\tplan",
        Secret + "\u200Bplan",
        Secret + "\u202Eplan",
        Secret + new string('a', PageTitle.MaxLength + 1 - Secret.Length),
    };

    [Theory]
    [MemberData(nameof(RefusedTitles))]
    public async Task ARefusedTitle_IsInvalidArgument_BeforeAnything_EchoingNothing_NoPageCreated(string title)
    {
        Grant();
        var prompt = new FakePrompt(Typed("W"));
        var logger = new LargeResultTests.ListLogger();
        var useCase = UseCase();

        var result = await new ToolRunner(logger).RunAsync(
            CreatePageTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, SectionId, NewPageStyle.BlankPageWithTitle, null, title, token),
            Ct,
            prompt);

        var error = Error(result, "InvalidArgument");
        Assert.Equal(CreatePageUseCase.TitleUserAction, error.GetProperty("userAction").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.DoesNotContain(Secret, result.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.All(logger.Lines, line => Assert.DoesNotContain(Secret, line, StringComparison.Ordinal));
        Assert.Empty(prompt.Order);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task ATitle_WithBlankPageNoTitle_IsInvalidArgument_NoPageCreated()
    {
        Grant();

        var error = Error(await Tool().CreatePage(SectionId, PageStyleArgument.BlankPageNoTitle, Ct, title: Secret), "InvalidArgument");

        Assert.Contains("blankPageNoTitle", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error.GetRawText(), StringComparison.Ordinal);
        AssertNoWrite();
        Assert.Empty(holds);
    }

    [Fact]
    public async Task ATitleWriteThatFails_IsOk_WithThePageId_AndTitleNotSet_OneCreate_NoReadBack()
    {
        Grant();
        NewPagesAreServed();
        gateway.UpdateFailure = Com.HResultMap.ToException("UpdatePageContent", new System.Runtime.InteropServices.COMException("modal", unchecked((int)0x80042030)));
        var logger = new LargeResultTests.ListLogger();

        var result = await new CreatePageTool(new ToolRunner(logger), UseCase()).CreatePage(SectionId, cancellationToken: Ct, title: Secret);

        var root = Ok(result);
        var created = FakeGateway.CreatedPageId(1);
        Assert.Equal(created, root.GetProperty("meta").GetProperty("pageId").GetString());
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains(created, warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("ModalDialogOpen", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("wasn't written", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreatePageUseCase.TitleNotSetUserAction, warning.GetProperty("userAction").GetString());
        Assert.Single(gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls); // never retried
        Assert.Single(gateway.PageCalls); // the date read only
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        Assert.NotEmpty(logger.Lines);
        Assert.All(logger.Lines, line => Assert.DoesNotContain(Secret, line, StringComparison.Ordinal));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ADateReadThatFails_IsTitleNotSet_NothingSent()
    {
        Grant();
        gateway.OnCreated = (_, id) => gateway.PageFailures[id] = new OneNoteException(ErrorCode.ComBusy, "GetPageContent failed.");

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        Assert.Equal(ToolWarnings.TitleNotSet, Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("code").GetString());
        Assert.Single(gateway.CreateCalls);
        Assert.Empty(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ATitleWriteTimeout_IsTitleNotSet_SayingItMayHaveBeenSet_AndKeepsTheLockUntilItSettles()
    {
        Grant();
        NewPagesAreServed();
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.OnUpdateCall = _ =>
        {
            gateway.AbandonedWrites = abandoned;
            throw new OneNoteException(ErrorCode.Timeout, "UpdatePageContent did not return within 30 s; the connection to OneNote was reset.");
        };

        var logger = new LargeResultTests.ListLogger();

        var root = Ok(await new CreatePageTool(new ToolRunner(logger), UseCase()).CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains("may or may not", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreatePageUseCase.TitleMayBeSetUserAction, warning.GetProperty("userAction").GetString());
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        Assert.NotEmpty(logger.Lines);
        Assert.All(logger.Lines, line => Assert.DoesNotContain(Secret, line, StringComparison.Ordinal));
        Assert.Single(gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls);
        await AssertLockHeldAsync();

        abandoned.SetResult();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ATitleWriteCancelled_IsTitleNotSet_SayingItMayHaveBeenSet()
    {
        Grant();
        NewPagesAreServed();
        gateway.OnUpdateCall = _ => throw new OperationCanceledException();

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains("may or may not", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Single(gateway.CreateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ATemplateTitle_IsNeverOverwritten_TitleNotSet_NothingSent()
    {
        Grant();
        NewPagesAreServed(templateTitle: "Template " + Secret);

        var root = Ok(await Tool().CreatePage(SectionId, PageStyleArgument.Default, Ct, title: "Plan"));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains("template", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreatePageUseCase.TitleKeptUserAction, warning.GetProperty("userAction").GetString());
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ATitleWriteRefusedAsStale_IsTitleNotSet_SayingThePageChanged_WithTheKeepItAction_NeverRetried()
    {
        // Review: 0x80042010 means the page changed after the date read, perhaps a typed title; nothing may overwrite it.
        Grant();
        NewPagesAreServed();
        gateway.UpdateFailure = Com.HResultMap.ToException("UpdatePageContent", new System.Runtime.InteropServices.COMException("stale", unchecked((int)0x80042010)));

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains("changed after the server read it", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreatePageUseCase.TitleKeptUserAction, warning.GetProperty("userAction").GetString());
        Assert.Contains("Don't overwrite", CreatePageUseCase.TitleKeptUserAction, StringComparison.Ordinal);
        Assert.Single(gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls);
        Assert.Single(gateway.PageCalls); // no read-back after a write OneNote refused
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task InAProtectedSection_ATitleAlreadyThere_AndAStaleTitleWrite_GiveTheSameNeutralMessage()
    {
        // Review: nothing from inside a protected page is returned, so the warning doesn't say which reason held (AD-21).
        Grant();
        NewPagesAreServed(templateTitle: "Template " + Secret);
        var kept = Assert.Single(Ok(await RunProtected("Plan")).GetProperty("warnings").EnumerateArray());

        gateway.Pages.Clear();
        NewPagesAreServed();
        gateway.UpdateFailure = Com.HResultMap.ToException("UpdatePageContent", new System.Runtime.InteropServices.COMException("stale", unchecked((int)0x80042010)));
        var stale = Assert.Single(Ok(await RunProtected("Plan")).GetProperty("warnings").EnumerateArray());

        foreach (var warning in new[] { kept, stale })
        {
            Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
            Assert.DoesNotContain("its title already held text", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Equal(CreatePageUseCase.TitleKeptUserAction, warning.GetProperty("userAction").GetString());
            Assert.DoesNotContain(Secret, warning.GetRawText(), StringComparison.Ordinal);
        }

        Assert.Equal(
            kept.GetProperty("message").GetString()!.Replace(FakeGateway.CreatedPageId(1), "P", StringComparison.Ordinal),
            stale.GetProperty("message").GetString()!.Replace(FakeGateway.CreatedPageId(2), "P", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATitleWriteTimeout_WithAParent_SkipsThePlacement_NothingSent_BothWarnings_LockKeptUntilItSettles()
    {
        // Review (AD-18): while the abandoned title write may still run in OneNote, no placement is read or sent.
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();
        ServeNewPagesToo();
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.OnUpdateCall = _ =>
        {
            gateway.AbandonedWrites = abandoned;
            throw new OneNoteException(ErrorCode.Timeout, "UpdatePageContent did not return within 30 s; the connection to OneNote was reset.");
        };
        var hierarchyReadsAfterCreate = 0;
        var created = false;
        gateway.OnCreate = _ =>
        {
            created = true;
            return Task.CompletedTask;
        };
        gateway.OnGetHierarchy = (_, _) =>
        {
            if (created)
            {
                hierarchyReadsAfterCreate++;
            }
        };

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P"), title: Secret));

        var warnings = root.GetProperty("warnings").EnumerateArray().ToList();
        Assert.Equal([ToolWarnings.TitleNotSet, ToolWarnings.SubpageNotPlaced], warnings.Select(w => w.GetProperty("code").GetString()));
        Assert.Contains("may or may not", warnings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("title write may still be running", warnings[1].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(CreatePageUseCase.PlacementSkippedUserAction, warnings[1].GetProperty("userAction").GetString());
        Assert.Empty(gateway.UpdateHierarchyCalls);
        Assert.Equal(0, hierarchyReadsAfterCreate);
        Assert.Single(gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls);
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        await AssertLockHeldAsync();

        abandoned.SetResult();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ThePipelinesDeadline_ExpiringDuringTheTitleWrite_IsOk_TitleNotSet_MayOrMayNot_NothingLogged()
    {
        Grant();
        NewPagesAreServed();
        gateway.OnUpdateCall = ct => Task.Delay(Timeout.Infinite, ct);
        var logger = new LargeResultTests.ListLogger();

        var result = await new CreatePageTool(new ToolRunner(logger), UseCase(deadline: TimeSpan.FromMilliseconds(300))).CreatePage(SectionId, cancellationToken: Ct, title: Secret);

        var root = Ok(result);
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.TitleNotSet, warning.GetProperty("code").GetString());
        Assert.Contains("may or may not", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(FakeGateway.CreatedPageId(1), root.GetProperty("meta").GetProperty("pageId").GetString());
        Assert.Single(gateway.CreateCalls);
        Assert.Single(gateway.UpdateCalls);
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        Assert.NotEmpty(logger.Lines);
        Assert.All(logger.Lines, line => Assert.DoesNotContain(Secret, line, StringComparison.Ordinal));
        await AssertLockFreeAsync();
    }

    private async Task<CallToolResult> RunProtected(string title)
    {
        var useCase = ParentUseCase();
        return await new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            CreatePageTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, ProtectedId, NewPageStyle.BlankPageWithTitle, null, title, token),
            Ct,
            new FakePrompt());
    }

    [Fact]
    public async Task ATitleThatReadsBackDifferent_IsReadBackDiffers_WithoutText()
    {
        Grant();
        NewPagesAreServed(apply: false);
        var logger = new LargeResultTests.ListLogger();

        var root = Ok(await new CreatePageTool(new ToolRunner(logger), UseCase()).CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.ReadBackDiffers, warning.GetProperty("code").GetString());
        Assert.DoesNotContain("has none", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.NotEmpty(logger.Lines);
        Assert.All(logger.Lines, line => Assert.DoesNotContain(Secret, line, StringComparison.Ordinal));
        Assert.Contains(FakeGateway.CreatedPageId(1), warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATitleReReadThatFails_IsReadBackFailed()
    {
        Grant();
        NewPagesAreServed();
        gateway.OnUpdate = _ => gateway.PageFailures[FakeGateway.CreatedPageId(1)] = new OneNoteException(ErrorCode.ComBusy, "GetPageContent failed.");

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: Secret));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.ReadBackFailed, warning.GetProperty("code").GetString());
        Assert.Contains("title", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ATitleWrite_OnADarkPageBackground_CarriesTheColourWarning()
    {
        Grant();
        NewPagesAreServed();
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.ColoursMayChange);

        var root = Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct, title: "Plan"));

        Assert.Equal([ToolWarnings.ColoursMayChange], root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task ATitle_WithAParent_IsSetBeforeThePlacement()
    {
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();
        ApplyTreeLevels();
        ServeNewPagesToo();
        var order = new List<string>();
        gateway.OnUpdateCall = _ =>
        {
            order.Add("title");
            return Task.CompletedTask;
        };
        gateway.OnUpdateHierarchyCall = _ =>
        {
            order.Add("placement");
            return Task.CompletedTask;
        };

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P"), title: "Plan"));

        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal(["title", "placement"], order);
        Assert.Single(gateway.CreateCalls);
    }

    [Fact]
    public async Task ATitle_WithAParent_BothFailing_IsOk_WithEachItsOwnWarning_OneCreate()
    {
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();
        ServeNewPagesToo();
        gateway.UpdateFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "modal", unchecked((int)0x80042030));
        gateway.UpdateHierarchyFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "modal", unchecked((int)0x80042030));

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P"), title: Secret));

        Assert.Equal(
            [ToolWarnings.TitleNotSet, ToolWarnings.SubpageNotPlaced],
            root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()));
        Assert.Single(gateway.CreateCalls);
        Assert.DoesNotContain(Secret, root.GetRawText(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ATitleReadBackDiffering_AndAPlacementReReadFailing_KeepBothWarnings()
    {
        Grant();
        TreeIs("P:1 X:1");
        CreateAppendsToTree();
        ServeNewPagesToo(apply: false);
        gateway.OnUpdateHierarchy = _ => gateway.Hierarchies.Remove((TreeId, HierarchyScope.Children));

        var root = Ok(await ParentTool().CreatePage(TreeId, cancellationToken: Ct, parentPageId: TreePage("P"), title: "Plan"));

        Assert.Equal(
            [ToolWarnings.ReadBackDiffers, ToolWarnings.ReadBackFailed],
            root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()));
    }

    /// <summary>Serves each new page as OneNote makes it (an empty title, or a template's), and by default applies a title write to it.</summary>
    private void NewPagesAreServed(string? templateTitle = null, bool apply = true)
    {
        gateway.OnCreated = (_, id) => gateway.Pages[id] = NewPage(id, templateTitle);
        if (apply)
        {
            gateway.OnUpdate = ApplyTitle;
        }
    }

    /// <summary>As <see cref="NewPagesAreServed"/>, on top of the create hook already set (Tree's).</summary>
    private void ServeNewPagesToo(bool apply = true)
    {
        var before = gateway.OnCreated;
        gateway.OnCreated = (section, id) =>
        {
            before?.Invoke(section, id);
            gateway.Pages[id] = NewPage(id, null);
        };
        if (apply)
        {
            gateway.OnUpdate = ApplyTitle;
        }
    }

    private void ApplyTitle(string sent)
    {
        var page = XElement.Parse(sent);
        var id = (string)page.Attribute("ID")!;
        var text = page.Descendants(OneNoteXml.One + "T").Single().Value;
        gateway.Pages[id] = NewPage(id, null).Replace("<![CDATA[]]>", "<![CDATA[" + text + "]]>", StringComparison.Ordinal);
    }

    private static string NewPage(string id, string? title) =>
        $"<?xml version=\"1.0\"?>\n<one:Page {Ns} ID=\"{id}\" name=\"{title}\" dateTime=\"{NewPageLmt}\" lastModifiedTime=\"{NewPageLmt}\" pageLevel=\"1\" lang=\"en-US\">"
        + "<one:Title lang=\"en-US\"><one:OE objectID=\"{C4EA7E00-0000-4000-8000-000000000001}{12}{B0}\" lastModifiedTime=\"" + NewPageLmt + "\">"
        + $"<one:T><![CDATA[{title}]]></one:T></one:OE></one:Title></one:Page>";

    // --- AD-7: the notebook re-resolved under the lock (story 3.12) --------------------------------------------------

    [Fact]
    public async Task ASectionMovedToAnotherNotebookAfterStep1_IsWriteNotGranted_Retryable_NoPageCreated()
    {
        // Epic 2's create-page race (deferred-work, story 2.4): step 1 granted W; before the lock the section moves to X,
        // which is granted too. The grant step 1 checked no longer covers the section, so the write is refused.
        const string XId = "{NBX00000-0000-4000-8000-000000000009}{1}{B0}";
        const string XPath = @"C:\notebooks\X\";
        Grant();
        new SettingsWriter(Store, clock).SaveWriteGrant(
            new NotebookGrant(GrantKeys.NotebookKey(XPath), "X", XId, true, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));
        Parents[XId] = string.Empty;
        Self(XId, $"<one:Notebook {Ns} name=\"X\" nickname=\"X\" ID=\"{XId}\" path=\"{XPath}\" />");
        var moved = false;
        gateway.OnGetHierarchy = (id, scope) =>
        {
            // Step 1's walk ends at W's self read; the lock comes next.
            if (!moved && id == NotebookId && scope == HierarchyScope.Self)
            {
                moved = true;
                Parents[SectionId] = XId;
            }
        };

        var error = Error(await Tool().CreatePage(SectionId, cancellationToken: Ct), "WriteNotGranted");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(WriteAccess.NotebookChangedUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains(SectionId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(NotebookId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoWrite();
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ASectionThatStaysInItsNotebook_StillCreates_AfterTheReResolve()
    {
        Grant();
        var notebookSelfReads = 0;
        gateway.OnGetHierarchy = (id, scope) => notebookSelfReads += id == NotebookId && scope == HierarchyScope.Self ? 1 : 0;

        Ok(await Tool().CreatePage(SectionId, cancellationToken: Ct));

        // Step 1's walk, then the walk under the lock.
        Assert.Equal(2, notebookSelfReads);
    }

    // --- The tool ---------------------------------------------------------------------------------------------------

    [Fact]
    public void UseCase_IsCreate()
    {
        Assert.Equal(OperationClass.Create, UseCase().Class);
    }

    // --- Helpers ----------------------------------------------------------------------------------------------------

    private void Self(string id, string xml) =>
        gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    private static string Section(string id, string name, string extra) =>
        $"<one:Section {Ns} name=\"{name}\" ID=\"{id}\" path=\"C:\\notebooks\\W\\{name}.one\" {extra} />";

    private void Grant(bool write = true, string? key = null, int? callSeconds = null)
    {
        if (callSeconds is { } seconds)
        {
            File.WriteAllText(Store.Path, "{\"schemaVersion\": 1, \"timeouts\": {\"callSeconds\": " + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}");
        }

        new SettingsWriter(Store, clock).SaveWriteGrant(
            new NotebookGrant(key ?? GrantKeys.NotebookKey(NotebookPath), "W", NotebookId, write, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));
    }

    private CreatePageUseCase UseCase(IOneNoteGateway? over = null, TimeSpan? deadline = null, Func<SettingsSnapshot>? accessSettings = null)
    {
        var g = over ?? gateway;
        return new CreatePageUseCase(
            g,
            new WriteAccess(g, accessSettings ?? Store.Read),
            new WritePipeline(writeLock, g, cache, Store.Read, TimeProvider.System, deadline, new WriteGrantDialog(g, new SettingsWriter(Store, clock), clock)));
    }

    private CreatePageTool Tool(IOneNoteGateway? over = null, TimeSpan? deadline = null) =>
        new(new ToolRunner(NullLogger<ToolRunner>.Instance), UseCase(over, deadline));

    /// <summary>A <c>create_page</c> call through the runner with <paramref name="prompt"/> as the call's grant dialog.</summary>
    private Task<CallToolResult> CreateWithPrompt(IGrantPrompt prompt, string? sectionId = null, TimeSpan? deadline = null, Func<SettingsSnapshot>? accessSettings = null, CancellationToken? ct = null)
    {
        var useCase = UseCase(deadline: deadline, accessSettings: accessSettings);
        return new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            CreatePageTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, sectionId ?? SectionId, NewPageStyle.BlankPageWithTitle, token),
            ct ?? Ct,
            prompt);
    }

    /// <summary>The open notebooks as <c>GetHierarchy("", sections)</c> returns them: W, plus <paramref name="others"/> (name, path).</summary>
    private void OpenNotebooksAre(string wId = NotebookId, string wName = "W", params (string Name, string Path)[] others)
    {
        var xml = new System.Text.StringBuilder("<?xml version=\"1.0\"?>\n<one:Notebooks " + Ns + ">");
        xml.Append($"<one:Notebook name=\"{wName}\" nickname=\"{wName}\" ID=\"{wId}\" path=\"{NotebookPath}\">{Section(SectionId, "Open", string.Empty)}</one:Notebook>");
        var n = 0;
        foreach (var (name, path) in others)
        {
            xml.Append($"<one:Notebook name=\"{name}\" nickname=\"{name}\" ID=\"{{NBX0000{++n}-0000-4000-8000-000000000001}}{{1}}{{B0}}\" path=\"{path}\" />");
        }

        gateway.Hierarchies[(string.Empty, HierarchyScope.Sections)] = xml.Append("</one:Notebooks>").ToString();
    }

    private static GrantPromptResult Typed(string name) => new(GrantPromptStatus.Accepted, name);

    private SettingsSnapshot Settings() => Store.Read();

    /// <summary>A write-grant dialog driven by a delegate; the read dialog is never expected.</summary>
    private sealed class ScriptedPrompt(Func<WriteGrantQuestion, CancellationToken, Task<GrantPromptResult>> answer) : IGrantPrompt
    {
        public int Asked { get; private set; }

        public Task<GrantPromptResult> AskAsync(GrantQuestion question, CancellationToken ct) =>
            throw new InvalidOperationException("create_page never asks for a read grant.");

        public Task<GrantPromptResult> AskWriteAsync(WriteGrantQuestion question, CancellationToken ct)
        {
            Asked++;
            return answer(question, ct);
        }
    }

    /// <summary>The step-7 call leaves an abandoned write outstanding (AD-3) until the returned source completes.</summary>
    private TaskCompletionSource AbandonOnCreate()
    {
        var abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.OnCreate = _ =>
        {
            gateway.AbandonedWrites = abandoned;
            return Task.CompletedTask;
        };
        return abandoned;
    }

    private void AssertNoWrite() => Assert.Empty(gateway.CreateCalls);

    private async Task AssertLockFreeAsync()
    {
        using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(500), Ct);
    }

    private async Task AssertLockHeldAsync()
    {
        var busy = await Assert.ThrowsAsync<OneNoteException>(() => writeLock.AcquireAsync("held?", TimeSpan.FromMilliseconds(100), Ct));
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
    }

    private static JsonElement Ok(CallToolResult result)
    {
        Assert.NotNull(result.StructuredContent);
        var root = result.StructuredContent.Value;
        Assert.False(result.IsError, root.GetRawText());
        Assert.True(root.GetProperty("ok").GetBoolean());
        TextBlockAssert.Matches(result);
        return root;
    }

    private static JsonElement Error(CallToolResult result, string code)
    {
        Assert.True(result.IsError);
        TextBlockAssert.Matches(result);
        var error = result.StructuredContent!.Value.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        return error;
    }

    /// <summary>A page write whose step-7 call times out after it may have written <paramref name="pageId"/>.</summary>
    private sealed class TimedOutPageWrite(string pageId, Action? onCall = null) : WriteOperation<string>
    {
        public override OperationClass Class => OperationClass.Create;

        public override IReadOnlyCollection<string> WrittenPageIds => [pageId];

        public override Task AuthorizeAsync(CancellationToken ct) => Task.CompletedTask;

        public override Task ReadAsync(CancellationToken ct) => Task.CompletedTask;

        public override void Validate()
        {
        }

        public override Task<string> CallAsync(CancellationToken ct)
        {
            onCall?.Invoke();
            return Task.FromException<string>(new OneNoteException(ErrorCode.Timeout, "UpdatePageContent did not return within 30 s; the connection to OneNote was reset."));
        }
    }

    /// <summary>Wraps a gateway: step 3's read of <c>sectionId</c> at <c>self</c> throws, or runs a hook first.</summary>
    private sealed class FailingSelfReadGateway(FakeGateway inner, string sectionId, OneNoteException? failure, Action? onRead = null) : IOneNoteGateway
    {
        private int selfReads;

        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct)
        {
            if (startNodeId == sectionId && scope == HierarchyScope.Self && ++selfReads == 1)
            {
                onRead?.Invoke();
                ct.ThrowIfCancellationRequested();
                if (failure is not null)
                {
                    return Task.FromException<string>(failure);
                }
            }

            return inner.GetHierarchyAsync(startNodeId, scope, ct);
        }

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => inner.GetHierarchyParentAsync(objectId, ct);

        public Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct) => inner.GetPageContentAsync(pageId, pageInfo, ct);

        public Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct) => inner.GetBinaryPageContentAsync(pageId, callbackId, ct);

        public Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct) => inner.FindPagesAsync(startNodeId, query, includeUnindexed, ct);

        public Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct) => inner.FindMetaAsync(startNodeId, name, includeUnindexed, ct);

        public Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => inner.GetHyperlinkToObjectAsync(hierarchyId, pageContentObjectId, ct);

        public Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => inner.GetWebHyperlinkToObjectAsync(hierarchyId, pageContentObjectId, ct);

        public Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct) => inner.GetSpecialLocationAsync(location, ct);

        public Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct) => inner.NavigateToAsync(hierarchyId, objectId, ct);

        public Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct) => inner.CreateNewPageAsync(sectionId, style, ct);

        public Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct) => inner.CreateSectionAsync(parentId, sectionFileName, ct);

        public Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct) => inner.CreateSectionGroupAsync(parentId, groupName, ct);

        public Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct) => inner.CreateNotebookAsync(folderPath, ct);

        public Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct) => inner.UpdatePageContentAsync(pageXml, expectedLastModified, ct);

        public Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct) => inner.DeletePageContentAsync(pageId, objectId, expectedLastModified, ct);


        public Task UpdateHierarchyAsync(string changesXml, CancellationToken ct) => inner.UpdateHierarchyAsync(changesXml, ct);

        public Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct) => inner.DeleteHierarchyAsync(objectId, expectedLastModified, permanent, ct);

        public Task WaitForAbandonedWritesAsync(CancellationToken ct) => inner.WaitForAbandonedWritesAsync(ct);
    }
}
