using System.Diagnostics;
using System.Runtime.InteropServices;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using Xunit;
using InteropPageInfo = OneNoteMcp.Com.Interop.PageInfo;
using IWindow = OneNoteMcp.Com.Interop.IWindow;
using PublishFormat = OneNoteMcp.Com.Interop.PublishFormat;
using InteropSpecialLocation = OneNoteMcp.Com.Interop.SpecialLocation;
using XMLSchema = OneNoteMcp.Com.Interop.XMLSchema;

namespace OneNoteMcp.Tests;

/// <summary>
/// Every row of story 5's I/O matrix (AD-3) against <see cref="FakeApplication"/>, with timeouts injected in
/// milliseconds, plus each port method's argument mapping.
/// </summary>
public sealed class ComGatewayLifecycleTests
{
    private const int RpcServerUnavailable = unchecked((int)0x800706BA);
    private const int RpcDisconnected = unchecked((int)0x80010108);
    private const int RpcCallFailed = unchecked((int)0x800706BE);
    private const int RpcCallRejected = unchecked((int)0x80010001);
    private const int RetryLater = unchecked((int)0x8001010A);
    private const int NotYetSynchronized = unchecked((int)0x8004201D);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Hang ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Hang_TimesOut_QueuedCallFailsComBusy_NextCallGetsFreshWorker()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();

        // The queued call runs under the publish timeout, far past the hung call's: only the poison can end it, however
        // late a loaded machine runs the hung call's timeout (#351). With one shared timeout, a queued call's own
        // deadline came 100 ms after the hung call's, and a timeout continuation woken later than that ended it first.
        using var gateway = Gateway(app, Settings(callMs: 400, publishMs: 60_000));

        // Activated first, so both calls below are queued at once, back to back, well inside the hung call's deadline.
        app.OnCall = _ => "<warm/>";
        Assert.Equal("<warm/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        app.OnCall = _ =>
        {
            entered.Set();
            gate.Wait();
            return "<late/>";
        };

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        var queued = gateway.PublishAsync("{s}", @"C:\exports\queued.one", ExportFormat.OneNote, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));

        var timeout = await Assert.ThrowsAsync<OneNoteException>(() => hung);
        Assert.Equal(ErrorCode.Timeout, timeout.Code);
        var busy = await Assert.ThrowsAsync<OneNoteException>(() => queued);
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
        Assert.Equal(1, gateway.AbandonedWorkers);
        Assert.Equal(0, gateway.AbandonedWritesTracked); // it never ran, so it isn't an outstanding write

        app.OnCall = _ => "<fresh/>";
        Assert.Equal("<fresh/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        var threads = app.Calls.Where(c => c.Method == "GetHierarchy").Select(c => c.ThreadId).ToList();
        Assert.Equal(3, threads.Count);
        Assert.Equal(threads[0], threads[1]);
        Assert.NotEqual(threads[1], threads[2]);
        Assert.Equal(2, app.Activations);
        Assert.DoesNotContain(app.Calls, c => c.Method == "Publish");

        // The abandoned call returns: its worker releases its reference and exits, clearing the count.
        gate.Set();
        await WaitUntil(() => gateway.AbandonedWorkers == 0);
    }

    [Fact]
    public async Task QueuedCallReachesItsOwnDeadlineFirst_TimesOutWithoutPoisoningTheWorker()
    {
        // The other order (#351): a call's deadline covers its queue wait, so a queued call whose own deadline passes
        // while the call ahead is still inside its (longer) deadline times out itself. It never ran, so the worker isn't
        // poisoned. Under load the same happens when the hung call's timeout runs late; Timeout is its honest outcome.
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        using var gateway = Gateway(app, Settings(callMs: 300, publishMs: 60_000));
        app.OnCall = _ => "<warm/>";
        Assert.Equal("<warm/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        app.OnCall = call =>
        {
            if (call.Method == "Publish")
            {
                entered.Set();
                gate.Wait();
            }

            return "<ok/>";
        };

        var slow = gateway.PublishAsync("{s}", @"C:\exports\slow.one", ExportFormat.OneNote, Ct);
        var queued = gateway.GetHierarchyParentAsync("{p}", Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));

        var timeout = await Assert.ThrowsAsync<OneNoteException>(() => queued);
        Assert.Equal(ErrorCode.Timeout, timeout.Code);
        Assert.Contains("waiting for an earlier call", timeout.Message, StringComparison.Ordinal);
        Assert.Equal(0, gateway.AbandonedWorkers);

        gate.Set();
        await slow;
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations);
        Assert.Single(app.Calls.Select(c => c.ThreadId).Distinct());
        Assert.DoesNotContain(app.Calls, c => c.Method == "GetHierarchyParent");
    }

    [Fact]
    public async Task CancellingAStartedHungCall_StillPoisonsAtTheDeadline_NextCallGetsFreshWorker()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var app = new FakeApplication();
        app.OnCall = _ =>
        {
            entered.Set();
            gate.Wait();
            return "<late/>";
        };
        using var gateway = Gateway(app, Settings(callMs: 300));

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, cancel.Token);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hung);

        // The worker is poisoned at the call's original deadline, not left running with the queue behind it.
        await WaitUntil(() => gateway.AbandonedWorkers == 1);
        app.OnCall = _ => "<fresh/>";
        Assert.Equal("<fresh/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        var threads = app.Calls.Select(c => c.ThreadId).Distinct().ToList();
        Assert.Equal(2, threads.Count);

        gate.Set();
        await WaitUntil(() => gateway.AbandonedWorkers == 0);
    }

    // --- A modal box at the deadline (#340) ------------------------------------------------------------------------

    private const string Date = "2026-11-11T10:20:30.000Z";

    [Fact]
    public async Task AHungWrite_WithAModalBoxUp_IsModalDialogOpen_OutcomeUnknown_AndStaysAnAbandonedWrite()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "UpdateHierarchy" && !gate.IsSet ? Hang(gate) : "<ok/>";
        var probe = new TestProbe { ModalBox = true };
        using var gateway = Gateway(app, Settings(callMs: 300), probe);

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<one:Notebook/>", Ct));

            Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
            Assert.True(error.OutcomeUnknown);
            Assert.True(error.CallHung);
            Assert.True(error.UserActionCoversUnknownOutcome);
            Assert.Equal(ModalBox.WriteUserAction, error.UserAction);
            Assert.Null(error.ComHResult);
            Assert.Equal("UpdateHierarchy did not return within 0.3 s; a box is open in OneNote, which may be why. The connection to OneNote was reset.", error.Message);
            Assert.Equal(1, probe.ModalBoxChecks);
            Assert.Equal(1, gateway.OutstandingWrites);
            Assert.Equal(1, gateway.AbandonedWorkers);

            // Phill's Q2: while the box is up, the next write is ModalDialogOpen, retryable, never outcomeUnknown, nothing
            // sent; once no box shows, it is ComBusy as before.
            var calls = app.Calls.Count;
            var held = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct));
            Assert.Equal(ErrorCode.ModalDialogOpen, held.Code);
            Assert.False(held.OutcomeUnknown);
            Assert.False(held.CallHung);
            Assert.True(held.Retryable);
            Assert.Equal(ModalBox.HeldBackUserAction, held.UserAction);
            Assert.StartsWith("UpdatePageContent wasn't sent:", held.Message, StringComparison.Ordinal);
            probe.ModalBox = false;
            Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct))).Code);
            Assert.Equal(calls, app.Calls.Count);

            var settled = gateway.WaitForAbandonedWritesAsync(Ct);
            Assert.False(settled.IsCompleted);
            gate.Set();
            await settled.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(0, gateway.OutstandingWrites);
        }
        finally
        {
            gate.Set();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AHungWrite_WithNoBoxOrNoAnswer_StaysTimeout(bool? box)
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "UpdateHierarchy" && !gate.IsSet ? Hang(gate) : "<ok/>";
        var probe = new TestProbe { ModalBox = box };
        using var gateway = Gateway(app, Settings(callMs: 300), probe);

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<one:Notebook/>", Ct));

            Assert.Equal(ErrorCode.Timeout, error.Code);
            Assert.True(error.CallHung);
            Assert.False(error.OutcomeUnknown); // the pipeline marks it (AD-9), as before
            Assert.Equal("UpdateHierarchy did not return within 0.3 s; the connection to OneNote was reset.", error.Message);
            Assert.Equal(1, gateway.OutstandingWrites);

            // Without a box the held-back write is ComBusy, as before.
            Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct))).Code);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AModalBoxCheckThatThrows_CantTell_SoTheCallStaysTimeout()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "UpdateHierarchy" && !gate.IsSet ? Hang(gate) : "<ok/>";
        var probe = new TestProbe { ModalBox = true, OnModalBoxCheck = () => throw new InvalidOperationException("no windows") };
        using var gateway = Gateway(app, Settings(callMs: 300), probe);

        try
        {
            Assert.Null(gateway.IsShowingModalBox());
            Assert.Equal(ErrorCode.Timeout, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<one:Notebook/>", Ct))).Code);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AHungRead_WithAModalBoxUp_IsModalDialogOpen_NotOutcomeUnknown_AndNotAnAbandonedWrite()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = _ => gate.IsSet ? "<ok/>" : Hang(gate);
        var probe = new TestProbe { ModalBox = true };
        using var gateway = Gateway(app, Settings(callMs: 300), probe);

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

            Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
            Assert.False(error.OutcomeUnknown);
            Assert.True(error.CallHung);
            Assert.False(error.UserActionCoversUnknownOutcome);
            Assert.Null(error.Retryable); // ModalDialogOpen's own row: retryable (AD-9)
            Assert.Equal(ModalBox.CallUserAction, error.UserAction);
            Assert.Equal(0, gateway.OutstandingWrites);
            Assert.Equal(1, gateway.AbandonedWorkers);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AHungAppStateCall_WithAModalBoxUp_IsModalDialogOpen_LeavingOutcomeUnknownToItsPipeline()
    {
        // Fable F3: only a write is tracked as abandoned, and only it is marked outcomeUnknown here; an AppState pipeline
        // decides for its own call (AD-7).
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "SyncHierarchy" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300), new TestProbe { ModalBox = true });

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync("{n}", Ct));

            Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
            Assert.False(error.OutcomeUnknown);
            Assert.True(error.CallHung);
            Assert.Equal(0, gateway.OutstandingWrites);
            Assert.Equal(0, gateway.AbandonedWritesTracked);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AHungPublish_WithAModalBoxUp_IsModalDialogOpen_OutcomeUnknown()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "Publish" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300), new TestProbe { ModalBox = true });

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.PublishAsync("{s}", @"C:\exports\x.pdf", ExportFormat.Pdf, Ct));

            Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
            Assert.True(error.OutcomeUnknown);
            Assert.StartsWith("Publish did not return within 0.3 s; a box is open in OneNote", error.Message, StringComparison.Ordinal);
            Assert.Equal(1, gateway.OutstandingWrites);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AHungConnect_WithAModalBoxUp_IsModalDialogOpen_Retryable_NotOutcomeUnknown()
    {
        // Fable F4: activation waits as a read, so a connect that hangs while a box is up is a plain, retryable ModalDialogOpen.
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var first = true;
        using var gateway = new ComGateway(new TestProbe { ModalBox = true }, () => Settings(activationMs: 300), () =>
        {
            if (first)
            {
                first = false;
                gate.Wait();
            }

            return app;
        });

        try
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

            Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
            Assert.False(error.OutcomeUnknown);
            Assert.Null(error.Retryable);
            Assert.StartsWith("Connecting to OneNote did not return within 0.3 s; a box is open in OneNote, which may be why.", error.Message, StringComparison.Ordinal);
            Assert.Equal(1, gateway.AbandonedWorkers);
        }
        finally
        {
            gate.Set();
        }

        await WaitUntil(() => gateway.AbandonedWorkers == 0);
    }

    [Fact]
    public async Task ACallThatReturnsDuringTheModalBoxCheck_KeepsItsOwnResult_AndPoisonsNothing()
    {
        // Fable F8: the check runs before the worker is poisoned, and the call's state is read again after it.
        using var gate = new ManualResetEventSlim(false);
        using var returned = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = _ =>
        {
            gate.Wait();
            returned.Set();
            return "<late/>";
        };
        var probe = new TestProbe
        {
            ModalBox = true,
            OnModalBoxCheck = () =>
            {
                gate.Set();
                returned.Wait(TimeSpan.FromSeconds(5));
                Thread.Sleep(200); // the STA thread completes the call's task just after the fake returns
            },
        };
        using var gateway = Gateway(app, Settings(callMs: 300), probe);

        Assert.Equal("<late/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, probe.ModalBoxChecks);
        Assert.Equal(0, gateway.AbandonedWorkers);
        Assert.Equal("<late/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations); // the same worker went on
    }

    [Fact]
    public async Task OnlyTheStartedHungCall_AsksForAModalBox_NotTheCallsQueuedBehindIt()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = _ =>
        {
            entered.Set();
            gate.Wait();
            return "<late/>";
        };
        var probe = new TestProbe { ModalBox = true };
        using var gateway = Gateway(app, Settings(callMs: 400), probe);

        try
        {
            var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
            await Task.Delay(100, Ct);
            var queued = gateway.GetHierarchyParentAsync("{p}", Ct);

            Assert.Equal(ErrorCode.ModalDialogOpen, (await Assert.ThrowsAsync<OneNoteException>(() => hung)).Code);
            Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => queued)).Code);
            Assert.Equal(1, probe.ModalBoxChecks);
        }
        finally
        {
            gate.Set();
        }
    }

    // --- Abandoned bound ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TwoAbandonedWorkers_EveryCallIsComUnavailable_UntilAnAbandonedCallReturns()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = _ =>
        {
            gate.Wait();
            return "<late/>";
        };
        using var gateway = Gateway(app, Settings(callMs: 200));

        for (var i = 0; i < ComGateway.MaxAbandonedWorkers; i++)
        {
            var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
            Assert.Equal(ErrorCode.Timeout, ex.Code);
        }

        Assert.Equal(2, gateway.AbandonedWorkers);
        var activations = app.Activations;
        var calls = app.Calls.Count;

        var unavailable = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(ErrorCode.ComUnavailable, unavailable.Code);
        Assert.Equal(activations, app.Activations);
        Assert.Equal(calls, app.Calls.Count);

        app.OnCall = _ => "<ok/>";
        gate.Set();
        await WaitUntil(() => gateway.AbandonedWorkers == 0);
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
    }

    // --- Disconnect ---------------------------------------------------------------------------------------------

    public static TheoryData<string> ReconnectTriggers => ["0x800706BA", "0x80010108", "InvalidComObjectException"];

    [Theory]
    [MemberData(nameof(ReconnectTriggers))]
    public async Task Disconnect_ReactivatesWithEveryRule_AndRetriesTheReadOnce(string trigger)
    {
        var probe = new TestProbe();
        var app = new FakeApplication();
        var failures = 1;
        app.OnCall = _ => Interlocked.Decrement(ref failures) >= 0 ? throw Trigger(trigger) : "<ok/>";
        var settingsReads = 0;
        using var gateway = new ComGateway(probe, () =>
        {
            Interlocked.Increment(ref settingsReads);
            return Settings();
        }, app.Factory);

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(2, app.Activations);
        Assert.Equal(2, app.Calls.Count);
        Assert.Equal(2, probe.IntegrityChecks);
        Assert.Equal(2, settingsReads);
    }

    [Theory]
    [MemberData(nameof(ReconnectTriggers))]
    public async Task Disconnect_Twice_IsComUnavailable(string trigger)
    {
        var app = new FakeApplication { OnCall = _ => throw Trigger(trigger) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetPageContentAsync("{p}", PageInfo.Basic, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Equal(2, app.Calls.Count);
        Assert.Equal(2, app.Activations);
        Assert.NotNull(ex.ComHResult);
    }

    [Fact]
    public async Task RpcCallFailed_IsNotAReconnectTrigger()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("bad xml?", RpcCallFailed) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.Internal, ex.Code);
        Assert.Single(app.Calls);
        Assert.Equal(1, app.Activations);
    }

    [Fact]
    public async Task RawSeam_WithoutRetry_DoesNotRetryADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.InvokeAsync(
            a =>
            {
                a.GetHierarchyParent("{w}", out var parent);
                return parent;
            },
            Ct,
            retryOnDisconnect: false));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    // --- Busy ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(RpcCallRejected)]
    [InlineData(RetryLater)]
    public async Task Busy_IsRetriedWithBackoff_ThenSucceeds(int hresult)
    {
        var app = new FakeApplication();
        var busy = 3;
        app.OnCall = _ => Interlocked.Decrement(ref busy) >= 0 ? throw new COMException("busy", hresult) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 5000));

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(4, app.Calls.Count);
        Assert.Equal(1, app.Activations);
    }

    [Fact]
    public async Task Busy_StopsBeforeTheDeadline_WithComBusy_AndNeverPoisons()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("busy", RpcCallRejected) };
        using var gateway = Gateway(app, Settings(callMs: 600));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        // Stopping before the deadline shows as ComBusy, not Timeout, with no worker poisoned. No wall-clock bound: a
        // loaded machine wakes the backoff late (#271); the late wake has its own test below.
        Assert.Equal(ErrorCode.ComBusy, ex.Code);
        Assert.Equal(RpcCallRejected, ex.ComHResult);
        Assert.True(app.Calls.Count > 1);
        Assert.Equal(0, gateway.AbandonedWorkers);

        app.OnCall = _ => "<ok/>";
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Single(app.Calls.Select(c => c.ThreadId).Distinct());
    }

    [Fact]
    public async Task Busy_ABackoffThatWakesPastTheDeadline_StopsWithComBusy_WithoutAnotherAttempt()
    {
        // A loaded machine can wake a backoff late (#271). An attempt sent after that could run into the deadline,
        // time out and poison the worker, so busy stops there with ComBusy instead.
        var app = new FakeApplication { OnCall = _ => throw new COMException("busy", RpcCallRejected) };
        using var gateway = new ComGateway(new TestProbe(), () => Settings(callMs: 600), app.Factory)
        {
            BackoffDelay = (backoff, ct) => Task.Delay(backoff + TimeSpan.FromMilliseconds(700), ct),
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.ComBusy, ex.Code);
        Assert.Equal(RpcCallRejected, ex.ComHResult);
        Assert.Single(app.Calls);
        Assert.Equal(0, gateway.AbandonedWorkers);

        app.OnCall = _ => "<ok/>";
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Single(app.Calls.Select(c => c.ThreadId).Distinct());
    }

    // --- Not synced ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task NotYetSynchronized_IsComBusyAtOnce_NoRetry()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("sync", NotYetSynchronized) };
        using var gateway = Gateway(app, Settings(callMs: 5000));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetPageContentAsync("{p}", PageInfo.Basic, Ct));

        Assert.Equal(ErrorCode.ComBusy, ex.Code);
        Assert.Single(app.Calls);
    }

    // --- Not running --------------------------------------------------------------------------------------------

    [Fact]
    public async Task NotRunning_IsOneNoteNotRunning_NothingCreated_NoIntegrityCheck()
    {
        var probe = new TestProbe { Running = false };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(0, app.Activations);
        Assert.Equal(0, probe.IntegrityChecks);
    }

    [Fact]
    public async Task NotRunning_WithAllowSilentActivation_Activates()
    {
        var probe = new TestProbe { Running = false };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(silent: true), app.Factory);

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations);
        Assert.Equal(1, probe.IntegrityChecks);
    }

    [Fact]
    public async Task OneNoteCloses_ReferenceIsDropped_AndNotRunningIsReported()
    {
        var probe = new TestProbe();
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(gateway.HasApplication);

        probe.Running = false;
        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        await WaitUntil(() => !gateway.HasApplication);
        Assert.Single(app.Calls);
    }

    // --- No open window (backlog 3) -----------------------------------------------------------------------------

    [Fact]
    public async Task NoWindow_IsOneNoteNotRunning_NothingCreated_NoIntegrityCheck()
    {
        // A closing (or still starting, or COM-started) ONENOTE.EXE: connecting would pin it, or start a hidden copy.
        var probe = new TestProbe { HasWindow = false };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.NoWindowMessage, ex.Message);
        Assert.Equal(ComGateway.NoWindowUserAction, ex.UserAction);
        Assert.Equal(0, app.Activations);
        Assert.Equal(0, probe.IntegrityChecks);
    }

    [Fact]
    public async Task NoWindow_WithAllowSilentActivation_Activates()
    {
        var probe = new TestProbe { HasWindow = false };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(silent: true), app.Factory);

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations);
        Assert.Equal(2, app.Calls.Count);
    }

    [Fact]
    public async Task WindowCloses_UnderALiveReference_ReferenceIsDropped_AndNothingIsCreated()
    {
        var probe = new TestProbe();
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(gateway.HasApplication);

        probe.HasWindow = false;
        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.NoWindowMessage, ex.Message);
        await WaitUntil(() => !gateway.HasApplication);
        Assert.Equal(1, app.Activations);
        Assert.Single(app.Calls);

        // The window is back (OneNote restarted, or it was still starting): the next call connects again.
        probe.HasWindow = true;
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(2, app.Activations);
    }

    [Fact]
    public async Task WindowCloses_WithAllowSilentActivation_LiveReferenceIsKept()
    {
        var probe = new TestProbe();
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(silent: true), app.Factory);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);

        probe.HasWindow = false;
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(1, app.Activations);
        Assert.Equal(2, app.Calls.Count);
    }

    [Fact]
    public async Task NotRunning_KeepsItsOwnMessage_WithoutAskingForAWindow()
    {
        var probe = new TestProbe { Running = false, HasWindow = false };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.NotEqual(ComGateway.NoWindowMessage, ex.Message);
        Assert.Equal(0, probe.WindowChecks);
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, new[] { 2 }, new int[0], true)] // one of two has a window
    [InlineData(new[] { 1, 2 }, new int[0], new int[0], false)] // none has one: closing, starting or COM-started
    [InlineData(new[] { 1 }, new int[0], new[] { 1 }, true)] // unreadable counts as open: never refuse on doubt
    [InlineData(new int[0], new int[0], new int[0], false)] // no OneNote at all
    public void ProcessProbe_AnyWithWindow_FailsOpen(int[] pids, int[] withWindow, int[] unreadable, bool expected)
    {
        bool? HasWindow(int pid) => unreadable.Contains(pid) ? null : withWindow.Contains(pid);

        Assert.Equal(expected, ProcessProbe.AnyWithWindow(pids, HasWindow, canSeeWindows: () => true));
    }

    [Fact]
    public void ProcessProbe_AnyWithWindow_CountsAsOpen_WhenThisProcessCanSeeNoWindowsAtAll()
    {
        // Fable F4 (Phill, 2026-11-16): a server on another desktop or window station sees no top-level windows, so
        // "no window" there means "can't tell". That fails open: never refuse a OneNote the server can't see.
        Assert.True(ProcessProbe.AnyWithWindow([1, 2], _ => false, canSeeWindows: () => false));
    }

    [Fact]
    public void ProcessProbe_AnyWithWindow_LooksForWindowsOnlyWhenNoOneNoteHasOne()
    {
        var looked = 0;
        bool CanSee()
        {
            looked++;
            return true;
        }

        Assert.True(ProcessProbe.AnyWithWindow([1], _ => true, CanSee));
        Assert.True(ProcessProbe.AnyWithWindow([1], _ => null, CanSee));
        Assert.False(ProcessProbe.AnyWithWindow([], _ => false, CanSee));
        Assert.Equal(0, looked);

        Assert.False(ProcessProbe.AnyWithWindow([1], _ => false, CanSee));
        Assert.Equal(1, looked);
    }

    [Fact]
    public void ProcessProbe_CanSeeAnyWindow_IsTrueOnADesktopWithWindows()
    {
        var hwnd = MinimisedWindow.Create();
        try
        {
            Assert.True(ProcessProbe.CanSeeAnyWindow());
        }
        finally
        {
            MinimisedWindow.DestroyWindow(hwnd);
        }
    }

    [Fact]
    public void ProcessProbe_HasMainWindow_CountsAMinimisedWindow()
    {
        // A real top-level window of this process, created minimised (a tool window, so nothing shows in the taskbar):
        // a minimised OneNote must still count as open. MainWindowHandle wants unowned and IsWindowVisible.
        var hwnd = MinimisedWindow.Create();
        try
        {
            Assert.True(MinimisedWindow.IsIconic(hwnd));
            Assert.Equal(true, ProcessProbe.HasMainWindow(Environment.ProcessId));
        }
        finally
        {
            MinimisedWindow.DestroyWindow(hwnd);
        }
    }

    [Fact]
    public void ProcessProbe_HasMainWindow_IsFalseForAProcessThatHasGone()
    {
        Assert.Equal(false, ProcessProbe.HasMainWindow(int.MaxValue));
    }

    [Fact]
    public void ProcessProbe_HasWindow_DefaultsToTrue_ForOtherProbes()
    {
        // PinnedOneNoteProbe and any probe that predates backlog 3 keep today's behaviour.
        IProcessProbe probe = new LegacyProbe();
        Assert.True(probe.HasOneNoteWindow());
    }

    // --- Integrity ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task IntegrityMismatch_IsFast_AndComIsNeverCreated()
    {
        var probe = new TestProbe { Integrity = new IntegrityReport(0x2000, [new OneNoteIntegrity(42, 0x3000)]) };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        stopwatch.Stop();

        Assert.Equal(ErrorCode.IntegrityMismatch, ex.Code);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"integrity check took {stopwatch.Elapsed}");
        Assert.Equal(0, app.Activations);
        Assert.Contains("server=Medium onenote=[42:High]", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)] // the crash breaker's report, or a server level that can't be read
    [InlineData(true)] // OneNote exited after the running and window checks: a "match" with nothing to match
    public async Task IntegrityCheckFindsNoOneNote_IsOneNoteNotRunning_NothingCreated(bool serverReadable)
    {
        var probe = new TestProbe { Integrity = new IntegrityReport(serverReadable ? 0x2000 : null, []) };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var ex = await Record.ExceptionAsync(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        var error = Assert.IsType<OneNoteException>(ex);
        Assert.Equal(ErrorCode.OneNoteNotRunning, error.Code);
        Assert.Equal("OneNote is not running. Start OneNote desktop, then retry.", error.Message);
        Assert.Null(error.UserAction);
        Assert.Equal(0, app.Activations);
        Assert.Equal(1, probe.IntegrityChecks);
    }

    [Fact]
    public async Task IntegrityCheckFindsNoOneNote_WhileOneCrashes_UsesTheCrashWording()
    {
        var probe = new TestProbe { Integrity = new IntegrityReport(0x2000, []), Crashing = true };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(), app.Factory);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.CrashingMessage, ex.Message);
        Assert.Equal(ComGateway.CrashingUserAction, ex.UserAction);
        Assert.Equal(0, app.Activations);
    }

    [Fact]
    public async Task IntegrityCheckFindsNoOneNote_WithAllowSilentActivation_Activates()
    {
        var probe = new TestProbe { Integrity = new IntegrityReport(0x2000, []) };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(silent: true), app.Factory);

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations);
    }

    [Fact]
    public async Task IntegrityCheckFindsNoOneNote_UnreadableServer_WithAllowSilentActivation_IsStillAMismatch()
    {
        var probe = new TestProbe { Integrity = new IntegrityReport(null, []) };
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(probe, () => Settings(silent: true), app.Factory);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.IntegrityMismatch, ex.Code);
        Assert.Contains("server=unreadable onenote=[]", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, app.Activations);
    }

    [Fact]
    public void IntegrityReport_UnreadableLevel_IsAMismatch()
    {
        Assert.False(new IntegrityReport(0x2000, [new OneNoteIntegrity(1, 0x2000), new OneNoteIntegrity(2, null)]).Matches);
        Assert.False(new IntegrityReport(null, []).Matches);
        Assert.True(new IntegrityReport(0x2000, []).Matches);
        Assert.True(new IntegrityReport(0x2000, [new OneNoteIntegrity(1, 0x2000)]).Matches);
        Assert.Equal("server=Medium onenote=[2:unreadable]", new IntegrityReport(0x2000, [new OneNoteIntegrity(2, null)]).Describe());
    }

    [Fact]
    public void IntegrityReport_SkipsAOneNoteThatExited_ButKeepsAnUnreadableLiveOne()
    {
        int? Level(int pid) => pid == 1 ? 0x2000 : null;
        bool Exists(int pid) => pid != 2; // 2 exited between listing and opening; 3 is alive but its token is denied

        var report = ProcessProbe.BuildReport(0x2000, [1, 2, 3], Level, Exists);
        Assert.Equal([1, 3], report.OneNote.Select(o => o.ProcessId));
        Assert.False(report.Matches);

        var onlyExited = ProcessProbe.BuildReport(0x2000, [2], Level, Exists);
        Assert.Empty(onlyExited.OneNote);
        Assert.True(onlyExited.Matches); // the process check decides not-running
    }

    [Fact]
    public void StartupLog_Integrity_InfoOnMatch_WarningOnMismatch()
    {
        var logger = new CapturingLogger();

        Server.Logging.StartupLog.Integrity(logger, new IntegrityReport(0x2000, [new OneNoteIntegrity(7, 0x2000)]));
        Server.Logging.StartupLog.Integrity(logger, new IntegrityReport(0x3000, [new OneNoteIntegrity(7, 0x2000)]));

        Assert.Equal(2, logger.Entries.Count);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, logger.Entries[0].Level);
        Assert.Equal("integrity check match=true server=Medium onenote=[7:Medium]", logger.Entries[0].Message);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, logger.Entries[1].Level);
        Assert.StartsWith("integrity check match=false server=High onenote=[7:Medium]", logger.Entries[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StartupLog_Started_WarnsOnce_WhenAnEnvironmentSettingWasIgnored()
    {
        // Backlog 63: an invalid ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE never stops the server; the startup log says so once.
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");
        var fileLog = new Server.Logging.FileLogStart(null, temp.Path, null, null);
        var invalid = new SettingsStore(path, getEnvironmentVariable: n => n == SettingsStore.KeepColoursVariable ? "yes" : null).Read();
        var valid = new SettingsStore(path, getEnvironmentVariable: n => n == SettingsStore.KeepColoursVariable ? "false" : null).Read();

        var logger = new CapturingLogger();
        Server.Logging.StartupLog.Started(logger, "1.0.0", 1, invalid, fileLog);
        var warning = Assert.Single(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        Assert.Contains(SettingsStore.KeepColoursVariable, warning.Message, StringComparison.Ordinal);

        var quiet = new CapturingLogger();
        Server.Logging.StartupLog.Started(quiet, "1.0.0", 1, valid, fileLog);
        Assert.DoesNotContain(quiet.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public void ProcessProbe_ReadsThisProcessIntegrityLevel()
    {
        var report = new ProcessProbe().CheckIntegrity();

        Assert.NotNull(report.ServerLevel);
        Assert.InRange(report.ServerLevel.Value, 0x1000, 0x4000);
    }

    // --- Activation hang ----------------------------------------------------------------------------------------

    [Fact]
    public async Task ActivationHang_TimesOut_PoisonsTheWorker_NextCallActivatesAFreshOne()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var first = true;
        using var gateway = new ComGateway(new TestProbe(), () => Settings(activationMs: 300), () =>
        {
            if (first)
            {
                first = false;
                gate.Wait();
            }

            return app;
        });

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        await Task.Delay(100, Ct);
        var queued = gateway.GetHierarchyParentAsync("{p}", Ct);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => hung);
        Assert.Equal(ErrorCode.Timeout, ex.Code);
        var busy = await Assert.ThrowsAsync<OneNoteException>(() => queued);
        Assert.Equal(ErrorCode.ComBusy, busy.Code); // as Hang: a call waiting behind the hung activation fails ComBusy
        Assert.Equal(1, gateway.AbandonedWorkers);

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        gate.Set();
        await WaitUntil(() => gateway.AbandonedWorkers == 0);
    }

    // --- Idle ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Idle_ReleasesTheReference_NextCallReactivates()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(idleMs: 200));

        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(gateway.HasApplication);
        await WaitUntil(() => !gateway.HasApplication);

        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.Equal(2, app.Activations);
    }

    [Fact]
    public async Task Idle_Burst_ActivatesOnce()
    {
        // One tool's COM calls (a search post-filter, a write pipeline) come milliseconds apart: one activation.
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(idleMs: 2000));

        for (var i = 0; i < 20; i++)
        {
            await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        }

        Assert.Equal(1, app.Activations);
        Assert.Equal(20, app.Calls.Count);
    }

    [Fact]
    public async Task Idle_Gap_ReactivatesThroughEveryActivationCheck()
    {
        var probe = new TestProbe();
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(idleMs: 150), probe);

        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        await WaitUntil(() => !gateway.HasApplication);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);

        Assert.Equal(2, app.Activations);
        Assert.Equal(2, probe.IntegrityChecks);
        Assert.Equal(2, probe.WindowChecks); // the connecting window check, once per activation
    }

    [Fact]
    public async Task Idle_NeverReleasesDuringALongCall()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication
        {
            OnCall = _ =>
            {
                entered.Set();
                gate.Wait();
                return "<ok/>";
            },
        };
        using var gateway = Gateway(app, Settings(idleMs: 100));

        var call = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        await Task.Delay(400, Ct);
        Assert.True(gateway.HasApplication);

        gate.Set();
        Assert.Equal("<ok/>", await call);
        await WaitUntil(() => !gateway.HasApplication);
    }

    [Fact]
    public async Task Idle_ReleaseRacingTheNextCall_NeverFailsIt()
    {
        // Gaps scattered around a 15 ms grace (about the timer's resolution): some calls start just as the release is
        // queued and find the reference released under them.
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(idleMs: 15));

        for (var i = 0; i < 120; i++)
        {
            Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
            await Task.Delay(i % 4 * 8, Ct); // 0, 8, 16, 24 ms
        }

        Assert.Equal(120, app.Calls.Count);
        Assert.True(app.Activations > 1, $"expected releases between calls, got {app.Activations} activation(s)");
    }

    [Fact]
    public async Task Settings_AreReadAtEveryActivation()
    {
        var reads = 0;
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = new ComGateway(new TestProbe(), () =>
        {
            Interlocked.Increment(ref reads);
            return Settings(idleMs: 150);
        }, app.Factory);

        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.Equal(1, reads);

        await WaitUntil(() => !gateway.HasApplication);
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.Equal(2, reads);
    }

    // --- Port method argument mapping ---------------------------------------------------------------------------

    [Fact]
    public async Task PortMethods_MapTheirArguments_AndAlwaysPassXs2013()
    {
        var app = new FakeApplication { OnCall = c => $"<{c.Method}/>" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("<GetHierarchyParent/>", await gateway.GetHierarchyParentAsync("{o}", Ct));
        Assert.Equal("<GetPageContent/>", await gateway.GetPageContentAsync("{p}", PageInfo.BinaryData, Ct));
        Assert.Equal("<GetBinaryPageContent/>", await gateway.GetBinaryPageContentAsync("{p}", "{cb}", Ct));
        Assert.Equal("<FindPages/>", await gateway.FindPagesAsync("{s}", "query", includeUnindexed: true, Ct));
        Assert.Equal("<FindMeta/>", await gateway.FindMetaAsync("{s}", "meta", includeUnindexed: false, Ct));
        Assert.Equal("<GetHyperlinkToObject/>", await gateway.GetHyperlinkToObjectAsync("{h}", "{oe}", Ct));
        Assert.Equal("<GetWebHyperlinkToObject/>", await gateway.GetWebHyperlinkToObjectAsync("{h}", string.Empty, Ct));
        Assert.Equal("<GetSpecialLocation/>", await gateway.GetSpecialLocationAsync(SpecialLocation.UnfiledNotesSection, Ct));

        var calls = app.Calls.ToDictionary(c => c.Method, c => c.Args);
        Assert.Equal(["{o}"], calls["GetHierarchyParent"]);
        Assert.Equal(["{p}", InteropPageInfo.piBinaryData, XMLSchema.xs2013], calls["GetPageContent"]);
        Assert.Equal(["{p}", "{cb}"], calls["GetBinaryPageContent"]);
        Assert.Equal(["{s}", "query", true, false, XMLSchema.xs2013], calls["FindPages"]); // fDisplay is always false (AD-11)
        Assert.Equal(["{s}", "meta", false, XMLSchema.xs2013], calls["FindMeta"]);
        Assert.Equal(["{h}", "{oe}"], calls["GetHyperlinkToObject"]);
        Assert.Equal(["{h}", string.Empty], calls["GetWebHyperlinkToObject"]);
        Assert.Equal([InteropSpecialLocation.slUnfiledNotesSection], calls["GetSpecialLocation"]);
    }

    [Fact]
    public async Task NavigateTo_PassesItsIds_AndNeverANewWindow()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.NavigateToAsync("{p}", "{oe}", Ct);
        await gateway.NavigateToAsync("{s}", string.Empty, Ct);

        Assert.Equal(
            [["{p}", "{oe}", false], ["{s}", string.Empty, false]], // fNewWindow is always false (AD-11)
            app.Calls.Where(c => c.Method == "NavigateTo").Select(c => c.Args));
    }

    [Fact]
    public async Task NavigateTo_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // AppState, not a read: a disconnect that reached COM isn't repeated (AD-3).
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToAsync("{p}", string.Empty, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        app.OnCall = _ => throw new COMException("modal", unchecked((int)0x80042030));
        var modal = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToAsync("{p}", string.Empty, Ct));
        Assert.Equal(ErrorCode.ModalDialogOpen, modal.Code);
    }

    [Fact]
    public async Task SyncHierarchy_PassesItsId_AndRefusesAnEmptyOneBeforeCom()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.SyncHierarchyAsync("{n}", Ct);
        var empty = await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync(string.Empty, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, empty.Code);
        Assert.Equal([["{n}"]], app.Calls.Where(c => c.Method == "SyncHierarchy").Select(c => c.Args));
    }

    [Fact]
    public async Task SyncHierarchy_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // AppState, not a read: a disconnect that reached COM isn't repeated (AD-3).
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync("{n}", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        app.OnCall = _ => throw new COMException("gone", unchecked((int)0x80042014));
        Assert.Equal(ErrorCode.ObjectNotFound, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync("{gone}", Ct))).Code);
        app.OnCall = _ => throw new COMException("modal", unchecked((int)0x80042030));
        Assert.Equal(ErrorCode.ModalDialogOpen, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync("{n}", Ct))).Code);
    }

    [Fact]
    public async Task NavigateToUrl_PassesTheLink_WithFNewWindowFalse_AndRefusesAnEmptyOneBeforeCom()
    {
        // Story 4.7: fNewWindow is always false (AD-11; epic 4 Q7 a).
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x/Probes.one", Ct);
        var empty = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync(string.Empty, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, empty.Code);
        Assert.Equal([["onenote:https://d.docs.live.net/x/Probes.one", false]], app.Calls.Where(c => c.Method == "NavigateToUrl").Select(c => c.Args));
    }

    [Fact]
    public async Task NavigateToUrl_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // AppState, not a read: a disconnect that reached COM isn't repeated (AD-3).
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        app.OnCall = _ => throw new COMException("gone", unchecked((int)0x80042014));
        var missing = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x", Ct));
        Assert.Equal((ErrorCode.ObjectNotFound, (int?)unchecked((int)0x80042014)), (missing.Code, missing.ComHResult));
    }

    [Fact]
    public async Task NavigateToUrl_WithAWindow_CallsThatWindowsNavigateToUrlOnly_AndReleasesEveryWrapper()
    {
        // Story 4.7: Window.NavigateToUrl on the window found by handle, in one STA call, as story 4.6's Window.NavigateTo.
        var first = new FakeWindow(0x10);
        var second = new FakeWindow(0x20);
        var third = new FakeWindow(0x30);
        var collection = new FakeWindows(first, second, third) { Current = first };
        var app = new FakeApplication { OnWindows = () => collection, OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        var released = new List<(object Wrapper, int ThreadId)>();
        gateway.ReleaseWrapper = w => released.Add((w, Environment.CurrentManagedThreadId));

        await gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x/Probes.one", 0x20, Ct);

        Assert.Equal(["onenote:https://d.docs.live.net/x/Probes.one"], second.UrlNavigations);
        Assert.Empty(first.UrlNavigations);
        Assert.Empty(third.UrlNavigations);
        Assert.Empty(second.Navigations);
        Assert.DoesNotContain(app.Calls, c => c.Method == "NavigateToUrl"); // Application.NavigateToUrl isn't called
        Assert.Equal([0u, 1u], collection.Indices); // stops at the match
        var sta = Assert.Single(app.Calls, c => c.Method == "Windows").ThreadId;
        Assert.Equal(3, released.Count); // the collection, Item(0) and Item(1)
        Assert.All(released, r => Assert.Equal(sta, r.ThreadId));
    }

    [Fact]
    public async Task NavigateToUrl_WithAHandleNoWindowHas_IsInvalidArgument_AndSendsNothing()
    {
        var first = new FakeWindow(0x10);
        var collection = new FakeWindows(first);
        var app = new FakeApplication { OnWindows = () => collection, OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x", 0x99, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(OneNoteWindow.UnknownHandleUserAction, ex.UserAction);
        Assert.False(ex.OutcomeUnknown);
        Assert.Empty(first.UrlNavigations);
        Assert.DoesNotContain(app.Calls, c => c.Method == "NavigateToUrl");
        Assert.Equal([0u], collection.Indices); // never Item(Count)
        Assert.Equal(2, released.Count);
    }

    [Fact]
    public async Task NavigateToUrl_WithAWindow_RefusesAnEmptyLinkBeforeCom()
    {
        var app = new FakeApplication { OnWindows = () => new FakeWindows(new FakeWindow(0x10)), OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync(string.Empty, 0x10, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Contains("Window.NavigateToUrl", ex.Message, StringComparison.Ordinal);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task ATimedOutNavigateToUrl_IsNotAnAbandonedWrite()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "NavigateToUrl" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300));

        try
        {
            var timeout = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToUrlAsync("onenote:https://d.docs.live.net/x", Ct));
            Assert.Equal(ErrorCode.Timeout, timeout.Code);
            Assert.Equal(0, gateway.AbandonedWritesTracked);
            Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task ATimedOutSyncHierarchy_IsNotAnAbandonedWrite_SoAWriteAfterItIsNotComBusy()
    {
        // Story 4.3 acceptance: an AppState call abandoned at step 7 doesn't hold back the writes after it (AD-3, AD-7).
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "SyncHierarchy" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300));

        try
        {
            var timeout = await Assert.ThrowsAsync<OneNoteException>(() => gateway.SyncHierarchyAsync("{n}", Ct));
            Assert.Equal(ErrorCode.Timeout, timeout.Code);
            Assert.Equal(0, gateway.OutstandingWrites);
            Assert.Equal(0, gateway.AbandonedWritesTracked);
            Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);

            // The write runs, on a fresh worker, while the sync is still hung.
            await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);
            Assert.Contains(app.Calls, c => c.Method == "UpdatePageContent");
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task CloseNotebook_PassesItsId_WithForceFalse_AndRefusesAnEmptyOneBeforeCom()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.CloseNotebookAsync("{n}", Ct);
        var empty = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync(string.Empty, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, empty.Code);
        // Never force (epic 4 Q1 a).
        Assert.Equal([["{n}", false]], app.Calls.Where(c => c.Method == "CloseNotebook").Select(c => c.Args));
    }

    [Fact]
    public async Task CloseNotebook_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // Sent as a write (story 4.4): a disconnect that reached COM isn't repeated (AD-3).
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync("{n}", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        app.OnCall = _ => throw new COMException("not synced", NotYetSynchronized);
        Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync("{n}", Ct))).Code);
        app.OnCall = _ => throw new COMException("gone", RpcCallFailed);
        var crashed = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync("{n}", Ct));
        Assert.Equal(RpcCallFailed, crashed.ComHResult);
        Assert.Equal(3, app.Calls.Count(c => c.Method == "CloseNotebook"));
    }

    [Fact]
    public async Task ATimedOutCloseNotebook_IsAnAbandonedWrite_UntilItReturns()
    {
        // Story 4.4 (AD-3, AD-7 AppState): a close that may still finish holds back every other non-read call.
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "CloseNotebook" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300));

        try
        {
            var timeout = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync("{n}", Ct));
            Assert.Equal(ErrorCode.Timeout, timeout.Code);
            Assert.Equal(1, gateway.OutstandingWrites);
            Assert.Equal(1, gateway.AbandonedWritesTracked);
            var settled = gateway.WaitForAbandonedWritesAsync(Ct);
            Assert.False(settled.IsCompleted);

            var busy = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct));
            Assert.Equal(ErrorCode.ComBusy, busy.Code);
            Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.CloseNotebookAsync("{n}", Ct))).Code);
            Assert.Single(app.Calls, c => c.Method == "CloseNotebook");

            gate.Set();
            await settled.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(0, gateway.OutstandingWrites);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task GetWindows_WalksItem0ToCountMinus1_MarksTheCurrentByHandle_AndReleasesEveryWrapperOnTheSta()
    {
        // Story 4.6 (spike 4.12 W1): Item(Count) is E_INVALIDARG, so the walk never asks for it; every wrapper is released
        // in the STA delegate's finally (OneMore, research row 10).
        var first = new FakeWindow(0x1A2B) { CurrentNotebookId = "{n}", CurrentSectionId = "{s}", CurrentPageId = "{p}", Active = false, DockedLocation = 0 };
        var second = new FakeWindow(0x3C4D) { CurrentNotebookId = "{n2}", CurrentSectionGroupId = "{g}", CurrentSectionId = "{s2}", CurrentPageId = string.Empty, Active = true, FullPageView = true, DockedLocation = 2, SideNote = true };
        var collection = new FakeWindows(first, second) { Current = second };
        var app = new FakeApplication { OnWindows = () => collection };
        using var gateway = Gateway(app, Settings());
        var released = new List<(object Wrapper, int ThreadId)>();
        gateway.ReleaseWrapper = w => released.Add((w, Environment.CurrentManagedThreadId));

        var windows = await gateway.GetWindowsAsync(Ct);

        Assert.Equal([0u, 1u], collection.Indices);
        Assert.Equal(
            [
                new OneNoteWindow(0x1A2B, false, false, "{n}", string.Empty, "{s}", "{p}", false, 0, false),
                new OneNoteWindow(0x3C4D, true, true, "{n2}", "{g}", "{s2}", string.Empty, true, 2, true),
            ],
            windows);
        var sta = Assert.Single(app.Calls, c => c.Method == "Windows").ThreadId;
        Assert.Equal(4, released.Count); // the collection, CurrentWindow, and each Item
        Assert.All(released, r => Assert.Equal(sta, r.ThreadId));
        Assert.Single(released, r => ReferenceEquals(r.Wrapper, collection));
        Assert.Equal(2, released.Count(r => ReferenceEquals(r.Wrapper, second))); // once as CurrentWindow, once as Item(1)
        Assert.Single(released, r => ReferenceEquals(r.Wrapper, first));
    }

    [Fact]
    public async Task GetWindows_NoWindowOpen_IsAnEmptyList_AndTheCollectionIsReleased()
    {
        // Spike 4.12 W6: Count 0 and CurrentWindow null.
        var collection = new FakeWindows();
        var app = new FakeApplication { OnWindows = () => collection };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        Assert.Empty(await gateway.GetWindowsAsync(Ct));
        Assert.Empty(collection.Indices);
        Assert.Same(collection, Assert.Single(released));
    }

    [Fact]
    public async Task GetWindows_AGetterThatFails_StillReleasesWhatWasObtained_AndMapsTheFailure()
    {
        var bad = new ThrowingWindow(0x2);
        var good = new FakeWindow(0x1);
        var collection = new FakeWindows(good, bad) { Current = good };
        var app = new FakeApplication { OnWindows = () => collection };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetWindowsAsync(Ct));

        Assert.Equal(ErrorCode.ModalDialogOpen, ex.Code);
        Assert.Equal(4, released.Count);
        Assert.Contains(released, w => ReferenceEquals(w, bad));
    }

    [Fact]
    public async Task GetWindows_IsAReadForTheDisconnectRule_RetriedOnce()
    {
        // Spine AD-7 AppState: get_windows' calls are reads for AD-3's disconnect rule (retried once).
        var collection = new FakeWindows(new FakeWindow(0x1)) { Current = null };
        var failures = 1;
        var app = new FakeApplication { OnWindows = () => failures-- > 0 ? throw new COMException("gone", RpcServerUnavailable) : collection };
        using var gateway = Gateway(app, Settings());
        gateway.ReleaseWrapper = _ => { };

        var windows = await gateway.GetWindowsAsync(Ct);

        Assert.Single(windows);
        Assert.False(windows[0].Current);
        Assert.Equal(2, app.Calls.Count(c => c.Method == "Windows"));
        Assert.Equal(2, app.Activations);
    }

    [Fact]
    public async Task NavigateTo_WithAWindow_CallsThatWindowsNavigateToOnly_AndReleasesEveryWrapper()
    {
        var first = new FakeWindow(0x10);
        var second = new FakeWindow(0x20);
        var third = new FakeWindow(0x30);
        var collection = new FakeWindows(first, second, third) { Current = first };
        var app = new FakeApplication { OnWindows = () => collection, OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        await gateway.NavigateToAsync("{p}", "{oe}", 0x20, Ct);

        Assert.Equal([("{p}", "{oe}")], second.Navigations);
        Assert.Empty(first.Navigations);
        Assert.Empty(third.Navigations);
        Assert.DoesNotContain(app.Calls, c => c.Method == "NavigateTo"); // Application.NavigateTo isn't called
        Assert.Equal([0u, 1u], collection.Indices); // stops at the match
        Assert.Equal(3, released.Count); // the collection, Item(0) and Item(1)
    }

    [Fact]
    public async Task NavigateTo_WithAHandleNoWindowHas_IsInvalidArgument_AndNavigatesNothing()
    {
        var first = new FakeWindow(0x10);
        var second = new FakeWindow(0x20);
        var collection = new FakeWindows(first, second);
        var app = new FakeApplication { OnWindows = () => collection, OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToAsync("{p}", string.Empty, 0x99, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(OneNoteWindow.UnknownHandleUserAction, ex.UserAction);
        Assert.Equal(OneNoteWindow.UnknownHandleMessage(0x99), ex.Message);
        Assert.False(ex.OutcomeUnknown);
        Assert.Empty(first.Navigations);
        Assert.Empty(second.Navigations);
        Assert.DoesNotContain(app.Calls, c => c.Method == "NavigateTo");
        Assert.Equal([0u, 1u], collection.Indices); // never Item(Count)
        Assert.Equal(3, released.Count);
    }

    [Fact]
    public async Task NavigateTo_MatchesTheHandleOnItsLow32Bits_SoASignExtendedHandleIsFound()
    {
        var first = new FakeWindow(0x10);
        var second = new FakeWindow(0xFFFF_FFFF_8000_0020);
        var collection = new FakeWindows(first, second);
        var app = new FakeApplication { OnWindows = () => collection, OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        gateway.ReleaseWrapper = _ => { };

        await gateway.NavigateToAsync("{p}", string.Empty, OneNoteWindow.HandleOf(0x8000_0020), Ct);

        Assert.Equal([("{p}", string.Empty)], second.Navigations);
        Assert.Empty(first.Navigations);
    }

    [Fact]
    public async Task NavigateTo_WithAWindow_IsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnWindows = () => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.NavigateToAsync("{p}", string.Empty, 0x10, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls, c => c.Method == "Windows");
    }

    [Fact]
    public async Task NavigateTo_WithoutAWindow_IsUnchanged_AndReadsNoWindow()
    {
        var app = new FakeApplication { OnWindows = () => throw new InvalidOperationException("not read"), OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.NavigateToAsync("{p}", string.Empty, window: null, Ct);

        Assert.Equal([["{p}", string.Empty, false]], app.Calls.Where(c => c.Method == "NavigateTo").Select(c => c.Args));
        Assert.DoesNotContain(app.Calls, c => c.Method == "Windows");
    }

    /// <summary>A window whose <c>Active</c> getter fails as OneNote does while a modal dialog is open.</summary>
    private sealed class ThrowingWindow(ulong handle) : IWindow
    {
        public ulong WindowHandle { get; } = handle;

        public string CurrentPageId => string.Empty;

        public string CurrentSectionId => string.Empty;

        public string CurrentSectionGroupId => string.Empty;

        public string CurrentNotebookId => string.Empty;

        public void NavigateTo(string bstrHierarchyObjectID, string bstrObjectID) => throw new NotSupportedException();

        public void NavigateToUrl(string bstrUrl) => throw new NotSupportedException();

        public bool GetFullPageView() => false;

        public bool GetActive() => throw new COMException("modal", unchecked((int)0x80042030));

        public int GetDockedLocation() => -1;

        public bool GetSideNote() => false;

        void IWindow.SetFullPageViewPlaceholder() => throw new NotSupportedException();

        void IWindow.SetActivePlaceholder() => throw new NotSupportedException();

        void IWindow.SetDockedLocationPlaceholder() => throw new NotSupportedException();

        void IWindow.ApplicationPlaceholder() => throw new NotSupportedException();

        void IWindow.SetDockedLocationMethodPlaceholder() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(NewPageStyle.Default, 0)] // npsDefault
    [InlineData(NewPageStyle.BlankPageWithTitle, 1)] // npsBlankPageWithTitle
    [InlineData(NewPageStyle.BlankPageNoTitle, 2)] // npsBlankPageNoTitle
    public async Task CreateNewPage_PassesTheSectionAndMappedStyle_AndReturnsTheNewId(NewPageStyle style, int expected)
    {
        var app = new FakeApplication { OnCall = _ => "{new}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{new}", await gateway.CreateNewPageAsync("{s}", style, Ct));

        Assert.Equal([["{s}", (Com.Interop.NewPageStyle)expected]], app.Calls.Where(c => c.Method == "CreateNewPage").Select(c => c.Args));
    }

    [Fact]
    public async Task CreateNewPage_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // A write: a disconnect that reached COM is never repeated (AD-3); the pipeline then reports outcomeUnknown.
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateNewPageAsync("{s}", NewPageStyle.BlankPageWithTitle, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        app.OnCall = _ => throw new COMException("locked", unchecked((int)0x8004201B));
        var locked = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateNewPageAsync("{s}", NewPageStyle.BlankPageWithTitle, Ct));
        Assert.Equal(ErrorCode.SectionLocked, locked.Code);
    }

    [Fact]
    public async Task CreateSection_OpensTheRelativeNameUnderTheParentId_WithCftSection_AndReturnsTheNewId()
    {
        var app = new FakeApplication { OnCall = _ => "{section}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{section}", await gateway.CreateSectionAsync("{nb}", "Recovered.one", Ct));

        // OpenHierarchy(bstrPath, bstrRelativeToObjectID, ..., cftSection): a relative name by parent ID, never an absolute path (AD-7).
        Assert.Equal([["Recovered.one", "{nb}", Com.Interop.CreateFileType.cftSection]], app.Calls.Where(c => c.Method == "OpenHierarchy").Select(c => c.Args));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Recovered")]
    [InlineData("..\\Recovered.one")]
    [InlineData("a/Recovered.one")]
    [InlineData("C:\\x\\Recovered.one")]
    [InlineData("Re:covered.one")]
    [InlineData("Re*covered.one")]
    [InlineData("Recovered..one")]
    [InlineData(".one")]
    [InlineData("NUL.one")]
    [InlineData("Recovered .one")]
    public async Task CreateSection_RefusesABadName_WithInvalidArgument_BeforeCom(string name)
    {
        var app = new FakeApplication { OnCall = _ => "{section}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionAsync("{nb}", name, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task CreateSection_RefusesAnEmptyParent_BeforeCom()
    {
        var app = new FakeApplication { OnCall = _ => "{section}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionAsync(string.Empty, "Recovered.one", Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task CreateSection_IsNotRetriedAfterADisconnect()
    {
        // A write: a disconnect that reached COM is never repeated (AD-3); the pipeline then reports outcomeUnknown.
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionAsync("{nb}", "Recovered.one", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    [Fact]
    public async Task UpdateHierarchy_SendsTheXmlWithTheXs2013Schema()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());
        const string xml = "<one:Section xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" ID=\"{s}\" name=\"Plans\" />";

        await gateway.UpdateHierarchyAsync(xml, Ct);

        Assert.Equal([[xml, Com.Interop.XMLSchema.xs2013]], app.Calls.Where(c => c.Method == "UpdateHierarchy").Select(c => c.Args));
    }

    [Fact]
    public async Task UpdateHierarchy_RefusesEmptyXml_BeforeCom()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync(string.Empty, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task UpdateHierarchy_IsNotRetriedAfterADisconnect_AndFailuresMapLikeAnyCall()
    {
        // A write: a disconnect that reached COM is never repeated (AD-3); the pipeline then reports outcomeUnknown.
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<x/>", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        // Story 5.4's remaps: a sibling's name, a recording, the recycle bin.
        app.OnCall = _ => throw new COMException("name", unchecked((int)0x80042017));
        Assert.Equal(ErrorCode.InvalidArgument, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<x/>", Ct))).Code);
        app.OnCall = _ => throw new COMException("recording", unchecked((int)0x80042024));
        var busy = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<x/>", Ct));
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
        Assert.True(busy.Retryable);
        Assert.Equal(3, app.Calls.Count); // 0x80042024 isn't retried with backoff: one call each.
        app.OnCall = _ => throw new COMException("bin", unchecked((int)0x8004202E));
        Assert.Equal(ErrorCode.ObjectNotFound, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdateHierarchyAsync("<x/>", Ct))).Code);
    }

    [Fact]
    public async Task MergeSections_SendsTheSourceThenTheDestination()
    {
        // Story 3.6: one MergeSections(source, destination), a write (AD-7 HierarchyWrite).
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.MergeSectionsAsync("{source}", "{destination}", Ct);

        Assert.Equal([["{source}", "{destination}"]], app.Calls.Where(c => c.Method == "MergeSections").Select(c => c.Args));
    }

    [Theory]
    [InlineData("", "{destination}")]
    [InlineData("{source}", "")]
    public async Task MergeSections_RefusesAnEmptyId_BeforeCom(string source, string destination)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.MergeSectionsAsync(source, destination, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task MergeSections_IsNotRetriedAfterADisconnect_AndItsHResultsMapLikeAnyCall()
    {
        // A write: a disconnect that reached COM is never repeated (AD-3); the pipeline then reports outcomeUnknown.
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.MergeSectionsAsync("{s}", "{d}", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);

        // hrMergeFailed stays Internal (AD-9; the merge write adds outcomeUnknown); a locked section is SectionLocked.
        app.OnCall = _ => throw new COMException("merge", unchecked((int)0x8004201F));
        var failed = await Assert.ThrowsAsync<OneNoteException>(() => gateway.MergeSectionsAsync("{s}", "{d}", Ct));
        Assert.Equal(ErrorCode.Internal, failed.Code);
        Assert.Equal(unchecked((int)0x8004201F), failed.ComHResult);
        app.OnCall = _ => throw new COMException("locked", unchecked((int)0x8004201B));
        Assert.Equal(ErrorCode.SectionLocked, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.MergeSectionsAsync("{s}", "{d}", Ct))).Code);
        app.OnCall = _ => throw new COMException("dialog", unchecked((int)0x80042030));
        Assert.Equal(ErrorCode.ModalDialogOpen, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.MergeSectionsAsync("{s}", "{d}", Ct))).Code);
        Assert.Equal(4, app.Calls.Count);
    }

    [Fact]
    public async Task CreateSectionGroup_OpensTheNameUnderTheParentId_WithCftFolder_AndReturnsTheNewId()
    {
        var app = new FakeApplication { OnCall = _ => "{group}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{group}", await gateway.CreateSectionGroupAsync("{nb}", "Archive", Ct));

        // A relative folder name by parent ID, never an absolute path (AD-7), and no extension.
        Assert.Equal([["Archive", "{nb}", Com.Interop.CreateFileType.cftFolder]], app.Calls.Where(c => c.Method == "OpenHierarchy").Select(c => c.Args));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("..\\Archive")]
    [InlineData("a/Archive")]
    [InlineData("C:\\x\\Archive")]
    [InlineData("Arch*ive")]
    [InlineData("Archive.")]
    [InlineData("CON")]
    [InlineData("OneNote_RecycleBin")]
    public async Task CreateSectionGroup_RefusesABadName_WithInvalidArgument_BeforeCom(string name)
    {
        var app = new FakeApplication { OnCall = _ => "{group}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionGroupAsync("{nb}", name, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Theory]
    [InlineData("Notes 2.0")]
    [InlineData("v1.one")]
    public async Task CreateSectionGroup_RefusesAPeriod_WithInvalidArgument_AndTheRenameAdvice_BeforeCom(string name)
    {
        // Sitting 2026-11-15: OneNote's cftFolder create fails 0x80042018 for a '.' in the name (defence in depth).
        var app = new FakeApplication { OnCall = _ => "{group}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionGroupAsync("{nb}", name, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(SectionFileNames.GroupPeriodUserAction, ex.UserAction);
        Assert.False(ex.Retryable!.Value);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task CreateSectionGroup_RefusesAnEmptyParent_BeforeCom_AndIsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        Assert.Equal(ErrorCode.InvalidArgument, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionGroupAsync(string.Empty, "Archive", Ct))).Code);
        Assert.Empty(app.Calls);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateSectionGroupAsync("{nb}", "Archive", Ct));
        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    [Fact]
    public async Task CreateNotebook_OpensTheFolder_WithNoParent_AndCftNotebook()
    {
        var app = new FakeApplication { OnCall = _ => "{notebook}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{notebook}", await gateway.CreateNotebookAsync(@"C:\Notebooks\Notebook A", Ct));

        Assert.Equal([[@"C:\Notebooks\Notebook A", string.Empty, Com.Interop.CreateFileType.cftNotebook]], app.Calls.Where(c => c.Method == "OpenHierarchy").Select(c => c.Args));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Notebook A")]
    [InlineData(@"Notebooks\Notebook A")]
    [InlineData(@"C:Notebook A")]
    [InlineData(@"\\server\share\Notebook A")]
    [InlineData(@"\\?\C:\Notebook A")]
    [InlineData(@"\\.\C:\Notebook A")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook A")]
    [InlineData(@"C:\Notebooks\CON")]
    [InlineData(@"C:\Notebooks\Notebook A.")]
    [InlineData(@"C:\")]
    public async Task CreateNotebook_RefusesAnythingButALocalFolderWithAValidName_BeforeCom(string path)
    {
        var app = new FakeApplication { OnCall = _ => "{notebook}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateNotebookAsync(path, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    // --- Backlog 26: a notebook in OneDrive --------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloudNotebook_CheckAndCreate_SendTheUrl_WithNoParent_AndTheirOwnFileType(bool create)
    {
        const string url = "https://d.docs.live.net/0123456789abcdef/Documents/My Notes/Notebook A/";
        var app = new FakeApplication { OnCall = _ => "{notebook}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{notebook}", create ? await gateway.CreateCloudNotebookAsync(url, Ct) : await gateway.CheckCloudNotebookAsync(url, Ct));

        Assert.Equal(
            [[url, string.Empty, create ? Com.Interop.CreateFileType.cftNotebook : Com.Interop.CreateFileType.cftNone]],
            app.Calls.Where(c => c.Method == "OpenHierarchy").Select(c => c.Args));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\Notebooks\Notebook A")]
    [InlineData("http://d.docs.live.net/0123/Documents/Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook A")]
    [InlineData("https://d.docs.live.net/0123/")]
    [InlineData("https://d.docs.live.net/")]
    [InlineData("https://d.docs.live.net//Notebook A/")]
    [InlineData("https://d.docs.live.net/not-hex/Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents//Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook A//")]
    [InlineData("https://d.docs.live.net/0123/./Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents/../Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook A/?x=1/")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook #1/")]
    [InlineData("https://d.docs.live.net/0123/Documents/Notebook%20A/")]
    [InlineData("https://d.docs.live.net/0123/Doc%75ments/Notebook A/")]
    [InlineData(@"https://d.docs.live.net/0123/Documents\x/Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Docu\x202Ements/Notebook A/")]
    [InlineData("https://d.docs.live.net/0123/Documents/CON/")]
    [InlineData("https://user@d.docs.live.net/0123/Documents/Notebook A/")]
    [InlineData("https://d.docs.live.net:443/0123/Documents/Notebook A/")]
    [InlineData("https://d.docs.live.net.example.org/0123/Documents/Notebook A/")]
    [InlineData("https://contoso-my.sharepoint.com/personal/Documents/Notebook A/")]
    [InlineData(" https://d.docs.live.net/0123/Documents/Notebook A/")]
    public async Task CloudNotebook_AnyOtherAddress_IsInvalidArgument_BeforeCom_NeverQuotingIt(string url)
    {
        var app = new FakeApplication { OnCall = _ => "{notebook}" };
        using var gateway = Gateway(app, Settings());

        foreach (var ex in new[]
        {
            await Assert.ThrowsAsync<OneNoteException>(() => gateway.CheckCloudNotebookAsync(url, Ct)),
            await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateCloudNotebookAsync(url, Ct)),
        })
        {
            Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
            Assert.DoesNotContain("docs.live", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("0123", ex.Message, StringComparison.Ordinal);
        }

        Assert.Empty(app.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloudNotebook_NeitherCall_IsRetriedAfterADisconnect(bool create)
    {
        const string url = "https://d.docs.live.net/0123/Documents/Notebook A/";
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => create ? gateway.CreateCloudNotebookAsync(url, Ct) : gateway.CheckCloudNotebookAsync(url, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    [Fact]
    public async Task CloudNotebook_NothingThere_KeepsItsHResult()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("x", OneNoteHResults.FileDoesNotExist) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CheckCloudNotebookAsync("https://d.docs.live.net/0123/Documents/Notebook A/", Ct));

        Assert.Equal(OneNoteHResults.FileDoesNotExist, ex.ComHResult);
    }

    // --- Story 3.8: OpenPackage and OpenHierarchy of an existing path ---------------------------------------------------

    [Fact]
    public async Task OpenPackage_PassesBothPaths_AndReturnsThePathOut()
    {
        var app = new FakeApplication { OnCall = _ => @"C:\Exports\Copy" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal(@"C:\Exports\Copy", await gateway.OpenPackageAsync(@"C:\Downloads\Trip.onepkg", @"C:\Exports\Copy", Ct));

        Assert.Equal([[@"C:\Downloads\Trip.onepkg", @"C:\Exports\Copy"]], app.Calls.Where(c => c.Method == "OpenPackage").Select(c => c.Args));
    }

    [Theory]
    [InlineData("", @"C:\Exports\Copy")]
    [InlineData(@"Trip.onepkg", @"C:\Exports\Copy")]
    [InlineData(@"\\server\share\Trip.onepkg", @"C:\Exports\Copy")]
    [InlineData(@"C:\Downloads\Trip.onepkg", @"Copy")]
    [InlineData(@"C:\Downloads\Trip.onepkg", @"\\server\share\Copy")]
    public async Task OpenPackage_ANonLocalPath_IsInvalidArgument_BeforeCom(string package, string destination)
    {
        var app = new FakeApplication { OnCall = _ => "x" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.OpenPackageAsync(package, destination, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task OpenPackage_IsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.OpenPackageAsync(@"C:\Downloads\Trip.onepkg", @"C:\Exports\Copy", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    [Fact]
    public async Task OpenHierarchy_OfAnExistingPath_NeverCreates_AndReturnsTheId()
    {
        var app = new FakeApplication { OnCall = _ => "{copy}" };
        using var gateway = Gateway(app, Settings());

        Assert.Equal("{copy}", await gateway.OpenHierarchyAsync(@"C:\Exports\Copy", Ct));

        Assert.Equal([[@"C:\Exports\Copy", string.Empty, Com.Interop.CreateFileType.cftNone]], app.Calls.Where(c => c.Method == "OpenHierarchy").Select(c => c.Args));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Copy")]
    [InlineData(@"\\server\share\Copy")]
    public async Task OpenHierarchy_ANonLocalPath_IsInvalidArgument_BeforeCom(string path)
    {
        var app = new FakeApplication { OnCall = _ => "{copy}" };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.OpenHierarchyAsync(path, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task CreateNotebook_IsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateNotebookAsync(@"C:\Notebooks\Notebook A", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls);
    }

    [Fact]
    public async Task GetHierarchy_PassesStartScopeAndXs2013()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings());

        await gateway.GetHierarchyAsync("{n}", HierarchyScope.Pages, Ct);

        Assert.Equal(["{n}", Com.Interop.HierarchyScope.hsPages, XMLSchema.xs2013], app.Calls.Single().Args);
    }

    [Theory]
    [InlineData(PageInfo.Basic, 0)]
    [InlineData(PageInfo.BinaryData, 1)]
    [InlineData(PageInfo.Selection, 2)]
    [InlineData(PageInfo.BinaryDataSelection, 3)]
    [InlineData(PageInfo.FileType, 4)]
    [InlineData(PageInfo.BinaryDataFileType, 5)]
    [InlineData(PageInfo.SelectionFileType, 6)]
    [InlineData(PageInfo.All, 7)]
    public void MapPageInfo_MatchesTypeLibraryValues(PageInfo pageInfo, int expected) =>
        Assert.Equal(expected, (int)ComGateway.MapPageInfo(pageInfo));

    [Theory]
    [InlineData(SpecialLocation.BackUpFolder, 0)]
    [InlineData(SpecialLocation.UnfiledNotesSection, 1)]
    [InlineData(SpecialLocation.DefaultNotebookFolder, 2)]
    public void MapSpecialLocation_MatchesTypeLibraryValues(SpecialLocation location, int expected) =>
        Assert.Equal(expected, (int)ComGateway.MapSpecialLocation(location));

    // --- Worker -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task StaThread_WorkQueuedAfterDispose_FailsInsteadOfHanging()
    {
        var sta = new StaThread("test-sta");
        sta.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => sta.InvokeAsync(() => 1, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
        await sta.Exited.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task StaThread_Poison_FailsQueuedWork_AndExitsWhenTheRunningItemReturns()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var sta = new StaThread("test-sta");
        var running = sta.InvokeAsync(
            () =>
            {
                entered.Set();
                gate.Wait();
                return 1;
            },
            Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        var queued = sta.InvokeAsync(() => 2, Ct);

        sta.Poison(() => new OneNoteException(ErrorCode.ComBusy, "poisoned"));

        Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => queued)).Code);
        Assert.Equal(ErrorCode.ComBusy, (await Assert.ThrowsAsync<OneNoteException>(() => sta.InvokeAsync(() => 3, Ct))).Code);
        Assert.False(sta.Exited.IsCompleted);

        gate.Set();
        Assert.Equal(1, await running);
        await sta.Exited.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    // --- Page writes (story 2.7) --------------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-11-11T10:20:30.000Z")]
    [InlineData("2026-11-11T12:20:30.000+02:00")]
    [InlineData("2026-11-11T10:20:30")] // no offset: UTC
    public async Task UpdatePageContent_PassesTheXml_AUtcDate_Xs2013_AndNoForce(string date)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.UpdatePageContentAsync("<one:Page/>", date, Ct);

        var args = app.Calls.Single(c => c.Method == "UpdatePageContent").Args;
        Assert.Equal(["<one:Page/>", new DateTime(2026, 11, 11, 10, 20, 30, DateTimeKind.Utc), XMLSchema.xs2013, false], args);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)args[1]!).Kind);
    }

    [Fact]
    public async Task DeletePageContent_PassesThePageObjectAUtcDate_AndNoForce()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.DeletePageContentAsync("{p}", "{oe}", "2026-11-11T10:20:30.000Z", Ct);

        var args = app.Calls.Single(c => c.Method == "DeletePageContent").Args;
        Assert.Equal(["{p}", "{oe}", new DateTime(2026, 11, 11, 10, 20, 30, DateTimeKind.Utc), false], args);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)args[2]!).Kind);
    }

    [Fact]
    public async Task Publish_SendsOneNoteFormat_ToTheGivenFile()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.PublishAsync("{s}", @"C:\journal\backups\x.one", ExportFormat.OneNote, Ct);

        Assert.Equal(["{s}", @"C:\journal\backups\x.one", PublishFormat.pfOneNote, string.Empty], app.Calls.Single(c => c.Method == "Publish").Args);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"relative\x.one")]
    [InlineData(@"\\server\share\x.one")]
    [InlineData(@"\\?\C:\x.one")]
    [InlineData("https://d.docs.live.net/abc/x.one")]
    [InlineData(@"C:\folder\")]
    public async Task Publish_ToAPathThatIsntALocalFile_IsInvalidArgument_BeforeCom(string path)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.PublishAsync("{s}", path, ExportFormat.OneNote, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, error.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task Publish_RunsUnderThePublishTimeout_NotTheCallTimeout()
    {
        // callSeconds 100 ms, publishSeconds 5 s: a 400 ms Publish finishes; a 400 ms page write times out.
        var app = new FakeApplication { OnCall = _ => { Thread.Sleep(400); return string.Empty; } };
        using var gateway = Gateway(app, new GatewaySettings(
            new Timeouts(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1)),
            AllowSilentActivation: false));

        await gateway.PublishAsync("{s}", @"C:\journal\backups\x.one", ExportFormat.OneNote, Ct);

        Assert.Single(app.Calls, c => c.Method == "Publish");
    }

    [Fact]
    public async Task Publish_IsNotRetriedAfterADisconnect()
    {
        // DeleteHierarchy's no-retry test is story 5.5's, below.
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var publish = await Assert.ThrowsAsync<OneNoteException>(() => gateway.PublishAsync("{s}", @"C:\journal\backups\x.one", ExportFormat.OneNote, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, publish.Code);
        Assert.Single(app.Calls, c => c.Method == "Publish");
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("0001-01-01T00:00:00Z")]
    [InlineData("0001-01-01T00:00:00")] // MinValue with no offset: also skips the check (live, DeleteHierarchy, 2026-11-12)
    [InlineData("1899-12-30T00:00:00Z")] // OADate 0 would skip OneNote's date check
    [InlineData("1899-12-30T02:00:00+02:00")] // the same instant, written with an offset
    [InlineData("0050-06-01T00:00:00Z")] // would overflow ToOADate (Internal 0x80131516 before)
    [InlineData(null)]
    public async Task PageWrites_WithABadDate_AreInvalidArgument_BeforeCom(string? date)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var update = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", date!, Ct));
        var delete = await Assert.ThrowsAsync<OneNoteException>(() => gateway.DeletePageContentAsync("{p}", "{oe}", date!, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, update.Code);
        Assert.Equal(ErrorCode.InvalidArgument, delete.Code);
        Assert.Contains("lastModifiedTime", update.UserAction, StringComparison.Ordinal);
        Assert.Empty(app.Calls);
        Assert.Equal(0, app.Activations);
    }

    [Fact]
    public async Task PageWrite_Busy_IsRetriedWithBackoff()
    {
        // A rejected call never ran (COM's message filter refuses it before dispatch), so a write retries it too.
        var attempts = 0;
        var app = new FakeApplication
        {
            OnCall = _ => Interlocked.Increment(ref attempts) == 1 ? throw new COMException("rejected", RpcCallRejected) : string.Empty,
        };
        using var gateway = Gateway(app, Settings());

        await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);

        Assert.Equal(2, app.Calls.Count(c => c.Method == "UpdatePageContent"));
    }

    [Fact]
    public async Task PageWrites_AreNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var update = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct));
        var delete = await Assert.ThrowsAsync<OneNoteException>(() => gateway.DeletePageContentAsync("{p}", "{oe}", "2026-11-11T10:20:30.000Z", Ct));

        Assert.Equal(ErrorCode.ComUnavailable, update.Code);
        Assert.Equal(ErrorCode.ComUnavailable, delete.Code);
        Assert.Single(app.Calls, c => c.Method == "UpdatePageContent");
        Assert.Single(app.Calls, c => c.Method == "DeletePageContent");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteHierarchy_PassesTheObjectAUtcDate_AndThePermanentFlag(bool permanent)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        await gateway.DeleteHierarchyAsync("{section}", "2026-11-13T10:20:30.000Z", permanent, Ct);

        var args = app.Calls.Single(c => c.Method == "DeleteHierarchy").Args;
        Assert.Equal(["{section}", new DateTime(2026, 11, 13, 10, 20, 30, DateTimeKind.Utc), permanent], args);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)args[1]!).Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("0001-01-01T00:00:00Z")]
    [InlineData("0001-01-01T00:00:00")] // MinValue with no offset skips OneNote's date check (live, DeleteHierarchy, 2026-11-12)
    [InlineData("1899-12-30T00:00:00Z")]
    [InlineData(null)]
    public async Task DeleteHierarchy_WithABadDate_IsInvalidArgument_BeforeCom(string? date)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.DeleteHierarchyAsync("{section}", date!, permanent: false, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Contains("lastModifiedTime", ex.UserAction, StringComparison.Ordinal);
        Assert.Empty(app.Calls);
        Assert.Equal(0, app.Activations);
    }

    [Fact]
    public async Task DeleteHierarchy_RefusesAnEmptyId_BeforeCom_AndIsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        Assert.Equal(ErrorCode.InvalidArgument, (await Assert.ThrowsAsync<OneNoteException>(() => gateway.DeleteHierarchyAsync(string.Empty, "2026-11-13T10:20:30.000Z", false, Ct))).Code);
        Assert.Empty(app.Calls);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.DeleteHierarchyAsync("{section}", "2026-11-13T10:20:30.000Z", false, Ct));
        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls, c => c.Method == "DeleteHierarchy");
    }

    [Fact]
    public async Task AWriteThatTimesOut_IsOutstanding_OtherNonReadCallsAreComBusy_ReadsRun_UntilItSettles()
    {
        using var gate = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c => c.Method == "UpdatePageContent" && !gate.IsSet ? Hang(gate) : "<ok/>";
        using var gateway = Gateway(app, Settings(callMs: 300));

        var timeout = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct));
        Assert.Equal(ErrorCode.Timeout, timeout.Code);
        Assert.Equal(1, gateway.OutstandingWrites);
        Assert.Equal(1, gateway.AbandonedWritesTracked);
        var settled = gateway.WaitForAbandonedWritesAsync(Ct);
        Assert.False(settled.IsCompleted);

        // Every non-read call is refused before COM.
        var calls = app.Calls.Count;
        foreach (var call in new Func<Task>[]
        {
            () => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct),
            () => gateway.DeletePageContentAsync("{p}", "{oe}", "2026-11-11T10:20:30.000Z", Ct),
            () => gateway.CreateNewPageAsync("{s}", NewPageStyle.Default, Ct),
            () => gateway.NavigateToAsync("{p}", string.Empty, Ct),
            () => gateway.SyncHierarchyAsync("{n}", Ct),
            () => gateway.InvokeAsync(_ => true, Ct, retryOnDisconnect: false),
        })
        {
            var busy = await Assert.ThrowsAsync<OneNoteException>(call);
            Assert.Equal(ErrorCode.ComBusy, busy.Code);
        }

        Assert.Equal(calls, app.Calls.Count);

        // Reads run, on a fresh worker.
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal("<ok/>", await gateway.InvokeAsync(_ => "<ok/>", Ct));

        // The hung write returns: the count drops, the wait completes, and writes run again.
        gate.Set();
        await settled.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(0, gateway.OutstandingWrites);
        Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);
        await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);
        await gateway.NavigateToAsync("{p}", string.Empty, Ct);
    }

    [Fact]
    public async Task AWriteCancelledWhileRunning_IsOutstanding_UntilItReturns()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method == "DeletePageContent" && !gate.IsSet)
            {
                entered.Set();
                return Hang(gate);
            }

            return string.Empty;
        };
        using var gateway = Gateway(app, Settings());

        var write = gateway.DeletePageContentAsync("{p}", "{oe}", "2026-11-11T10:20:30.000Z", cancel.Token);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);

        Assert.Equal(1, gateway.OutstandingWrites);
        Assert.Equal(1, gateway.AbandonedWritesTracked);
        var busy = await Assert.ThrowsAsync<OneNoteException>(() => gateway.CreateNewPageAsync("{s}", NewPageStyle.Default, Ct));
        Assert.Equal(ErrorCode.ComBusy, busy.Code);

        gate.Set();
        await gateway.WaitForAbandonedWritesAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(0, gateway.OutstandingWrites);
    }

    [Fact]
    public async Task AWriteAbandonedWhileQueued_NeverRan_AndIsNotTracked()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method == "GetHierarchy")
            {
                entered.Set();
                return Hang(gate);
            }

            return string.Empty;
        };
        using var gateway = Gateway(app, Settings(callMs: 1000));

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));

        // Queued halfway through the hung read's 1 s, so its own deadline ends about 0.5 s after the read's: the read's
        // timeout poisons the worker, which fails the queued write ComBusy. Ending at its own deadline instead (Timeout,
        // abandoned while queued) would take a 0.5 s scheduling stall; it never ran either, so both pass. No timing
        // window decides the result.
        await Task.Delay(500, Ct);
        var queued = gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);

        Assert.Equal(ErrorCode.Timeout, (await Assert.ThrowsAsync<OneNoteException>(() => hung)).Code);
        Assert.Contains((await Assert.ThrowsAsync<OneNoteException>(() => queued)).Code, new[] { ErrorCode.ComBusy, ErrorCode.Timeout });

        // Never ran, so never counted as abandoned: a tracked write would have raised the counter even though a
        // write that never ran settles at once.
        Assert.DoesNotContain(app.Calls, c => c.Method == "UpdatePageContent");
        Assert.Equal(0, gateway.AbandonedWritesTracked);
        Assert.Equal(0, gateway.OutstandingWrites);
        Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);
        await gateway.NavigateToAsync("{p}", string.Empty, Ct);

        gate.Set();
    }

    [Fact]
    public async Task ACrashingOneNote_IsNotRunning_WithTheCrashWording_AndNothingIsActivated()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var probe = new TestProbe { Running = false, Crashing = true };
        using var gateway = Gateway(app, Settings(), probe);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.CrashingMessage, ex.Message);
        Assert.Equal(ComGateway.CrashingUserAction, ex.UserAction);
        Assert.Equal(0, app.Activations);
    }

    [Fact]
    public async Task ANotRunningOneNote_KeepsTheCodesDefaultUserAction()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(), new TestProbe { Running = false });

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Null(ex.UserAction);
    }

    [Fact]
    public async Task AWriteStillQueuedAtItsOwnDeadline_NeverRan_AndIsNotTracked()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method == "GetHierarchy")
            {
                entered.Set();
                return Hang(gate);
            }

            return string.Empty;
        };
        using var gateway = Gateway(app, Settings(callMs: 400));

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));

        // Queued right away: its own deadline ends just after the hung read's, so it is abandoned while still queued
        // (TryAbandon succeeds) or failed by the poisoned worker; either way it never reaches COM.
        var queued = gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);

        Assert.Equal(ErrorCode.Timeout, (await Assert.ThrowsAsync<OneNoteException>(() => hung)).Code);
        Assert.Contains((await Assert.ThrowsAsync<OneNoteException>(() => queued)).Code, new[] { ErrorCode.Timeout, ErrorCode.ComBusy });

        Assert.DoesNotContain(app.Calls, c => c.Method == "UpdatePageContent");
        Assert.Equal(0, gateway.AbandonedWritesTracked);
        Assert.Equal(0, gateway.OutstandingWrites);
        Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);

        gate.Set();
    }

    [Fact]
    public async Task AWriteCancelledWhileQueued_NeverRan_AndIsNotTracked()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method == "GetHierarchy")
            {
                entered.Set();
                return Hang(gate);
            }

            return string.Empty;
        };
        using var gateway = Gateway(app, Settings(callMs: 5000));

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // Already queued when the call returns: with a live reference, nothing before the enqueue awaits.
        var queued = gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Equal(0, gateway.AbandonedWritesTracked);
        Assert.Equal(0, gateway.OutstandingWrites);
        Assert.True(gateway.WaitForAbandonedWritesAsync(Ct).IsCompleted);

        gate.Set();
        Assert.Equal(string.Empty, await hung);
        Assert.DoesNotContain(app.Calls, c => c.Method == "UpdatePageContent");
    }

    [Theory]
    [InlineData(@"C:\WINDOWS\system32\WerFault.exe -u -p 123 -s 456", 123)]
    [InlineData("WerFault.exe /P 123", 123)]
    [InlineData("\"C:\\Program Files\\x\\WerFault.exe\" -P 77", 77)]
    [InlineData(@"C:\WINDOWS\system32\WerFault.exe -u -s 456", null)]
    [InlineData("WerFault.exe -p", null)]
    [InlineData("WerFault.exe -p abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void WerFaultTarget_ReadsThePidAfterP(string? commandLine, int? expected) =>
        Assert.Equal(expected, ProcessProbe.WerFaultTarget(commandLine));

    [Fact]
    public void Running_WhenConnecting_ExcludesTheOneNoteWerTargets_AndAnUnreadableWerLineExcludesEveryOne()
    {
        Assert.Equal([1, 2], ProcessProbe.Running([1, 2], [], connecting: true));
        Assert.Equal([1], ProcessProbe.Running([1, 2], ["WerFault.exe -u -p 2 -s 9"], connecting: true));
        Assert.Equal([1, 2], ProcessProbe.Running([1, 2], ["WerFault.exe -u -p 3 -s 9", "WerFault.exe -k"], connecting: true));
        Assert.Empty(ProcessProbe.Running([1, 2], ["WerFault.exe -u -p 3 -s 9", null], connecting: true));
    }

    [Fact]
    public void Running_ForALiveReference_IgnoresAnUnreadableWerLine_ButStillExcludesANamedTarget()
    {
        // 2.7 Q3: an unreadable WER process can't be tied to OneNote, so a working connection keeps going ...
        Assert.Equal([1, 2], ProcessProbe.Running([1, 2], [null], connecting: false));
        Assert.Equal([1, 2], ProcessProbe.Running([1, 2], ["WerFault.exe -u -p 3 -s 9", null], connecting: false));

        // ... but a WER process that names our ONENOTE.EXE is a real crash, per call as before.
        Assert.Equal([1], ProcessProbe.Running([1, 2], ["WerFault.exe -u -p 2 -s 9", null], connecting: false));
        Assert.Empty(ProcessProbe.Running([2], ["WerFault.exe -u -p 2 -s 9"], connecting: false));
    }

    [Fact]
    public async Task AnUnreadableWerProcess_DoesNotDropALiveReference_ReadsAndWritesKeepGoing()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var probe = new TestProbe();
        using var gateway = Gateway(app, Settings(), probe);
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        Assert.Equal(1, app.Activations);

        // A WER process whose command line can't be read appears: connecting would refuse, the live reference doesn't.
        probe.Running = false;
        probe.Crashing = true;
        probe.StillRunning = true;

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);
        await gateway.CreateNewPageAsync("{s}", NewPageStyle.Default, Ct);

        Assert.True(gateway.HasApplication);
        Assert.Equal(1, app.Activations);
        Assert.Single(app.Calls, c => c.Method == "UpdatePageContent");
    }

    [Fact]
    public async Task AnUnreadableWerProcess_StillBlocksConnecting_WithTheCrashWording()
    {
        // No live reference: the connecting rule applies, so no hidden copy is started.
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var probe = new TestProbe { Running = false, Crashing = true, StillRunning = true };
        using var gateway = Gateway(app, Settings(), probe);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.CrashingMessage, ex.Message);
        Assert.Equal(0, app.Activations);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public async Task AWerProcessNamingOurOneNote_DropsALiveReference_AndTheNextCallFailsNotRunning()
    {
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        var probe = new TestProbe();
        using var gateway = Gateway(app, Settings(), probe);
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        var calls = app.Calls.Count;

        // WerFault -p <our ONENOTE.EXE>: a real crash, so the per-call check acts as before.
        probe.Running = false;
        probe.Crashing = true;
        probe.StillRunning = false;

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(ComGateway.CrashingMessage, ex.Message);
        Assert.Equal(calls, app.Calls.Count);
        await WaitUntil(() => !gateway.HasApplication);
        Assert.Equal(1, app.Activations);
    }

    // --- Pending-write records (backlog 31) -----------------------------------------------------------------------

    [Fact]
    public async Task AWrite_HasARecordWhileItsComCallRuns_AndNoneAfterAResultOrAnError_AReadNeverHasOne()
    {
        using var temp = new TempDirectory();
        var during = new List<(string Method, int Records)>();
        Exception? failure = null;
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            during.Add((c.Method, Directory.GetFiles(temp.Path).Length));
            return failure is null ? "<ok/>" : throw failure;
        };
        using var gateway = Gateway(app, Settings(), pendingWrites: new PendingWrites(temp.Path));

        await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);
        Assert.Empty(Directory.GetFiles(temp.Path));
        await gateway.CloseNotebookAsync("{n}", Ct);
        Assert.Empty(Directory.GetFiles(temp.Path));
        await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        await gateway.SyncHierarchyAsync("{n}", Ct);

        foreach (var hresult in new[] { NotYetSynchronized, RpcCallFailed, RpcServerUnavailable })
        {
            failure = new COMException("m", hresult);
            await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct));
            Assert.Empty(Directory.GetFiles(temp.Path));
        }

        Assert.Equal(
            [("UpdatePageContent", 1), ("CloseNotebook", 1), ("GetHierarchy", 0), ("SyncHierarchy", 0), ("UpdatePageContent", 1), ("UpdatePageContent", 1), ("UpdatePageContent", 1)],
            during);
    }

    [Fact]
    public async Task ABusyWrite_IsRecordedAtEachSend()
    {
        using var temp = new TempDirectory();
        var busy = 2;
        var during = new List<int>();
        var app = new FakeApplication();
        app.OnCall = _ =>
        {
            during.Add(Directory.GetFiles(temp.Path).Length);
            return Interlocked.Decrement(ref busy) >= 0 ? throw new COMException("busy", RpcCallRejected) : "<ok/>";
        };
        using var gateway = Gateway(app, Settings(), pendingWrites: new PendingWrites(temp.Path));

        await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct);

        Assert.Equal([1, 1, 1], during);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnAbandonedWrite_KeepsItsRecord_UntilTheLateReturn_AndSettlesOnlyAfterItIsGone(bool cancelled, bool lateError)
    {
        using var temp = new TempDirectory();
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method != "UpdatePageContent")
            {
                return "<ok/>";
            }

            entered.Set();
            gate.Wait();
            return lateError ? throw new COMException("late", RpcCallFailed) : string.Empty;
        };
        using var gateway = Gateway(app, Settings(callMs: cancelled ? 5000 : 300), pendingWrites: new PendingWrites(temp.Path));
        var otherProcess = new PendingWrites(temp.Path);

        try
        {
            var write = gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", cancel.Token);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
            if (cancelled)
            {
                await cancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            }
            else
            {
                Assert.Equal(ErrorCode.Timeout, (await Assert.ThrowsAsync<OneNoteException>(() => write)).Code);
            }

            Assert.Single(Directory.GetFiles(temp.Path));
            Assert.NotNull(otherProcess.BlockedFor());

            // Reads are never refused, and leave it alone.
            if (!cancelled)
            {
                Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
                Assert.Single(Directory.GetFiles(temp.Path));
            }

            // Counted as the wait completes, on the thread that completes it: the record is already gone.
            var settled = gateway.WaitForAbandonedWritesAsync(CancellationToken.None).ContinueWith(
                _ => Directory.GetFiles(temp.Path).Length,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            Assert.False(settled.IsCompleted);

            gate.Set();
            Assert.Equal(0, await settled.WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.Null(otherProcess.BlockedFor());
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AWriteAbandonedWhileQueued_NeverHadARecord()
    {
        using var temp = new TempDirectory();
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var app = new FakeApplication();
        app.OnCall = c =>
        {
            if (c.Method == "GetHierarchy")
            {
                entered.Set();
                return Hang(gate);
            }

            return string.Empty;
        };

        // Any record would make the folder.
        var folder = temp.Combine("pending-writes");
        using var gateway = Gateway(app, Settings(callMs: 5000), pendingWrites: new PendingWrites(folder));

        var hung = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var queued = gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        gate.Set();
        await hung;

        Assert.False(Directory.Exists(folder));
        Assert.DoesNotContain(app.Calls, c => c.Method == "UpdatePageContent");
    }

    [Fact]
    public async Task AWriteThatCantBeRecorded_IsInternal_Retryable_AndNeverReachesCom_ReadsStillRun()
    {
        using var temp = new TempDirectory();
        var folder = temp.Combine("pending-writes");
        File.WriteAllText(folder, "a file, not a folder");
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(), pendingWrites: new PendingWrites(folder));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", Ct));

        Assert.Equal(ErrorCode.Internal, ex.Code);
        Assert.True(ex.Retryable);
        Assert.False(ex.OutcomeUnknown);
        Assert.False(WritePipeline.IsAmbiguous(ex)); // so no pipeline makes it outcomeUnknown
        Assert.Empty(app.Calls);
        Assert.Equal(0, gateway.AbandonedWritesTracked);
        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
    }

    [Fact]
    public async Task ReadsAndLockFreeCalls_GoThrough_WithAnotherProcesssRecord()
    {
        using var temp = new TempDirectory();
        using var record = new PendingWrites(temp.Path).Begin();
        var app = new FakeApplication { OnCall = _ => "<ok/>" };
        using var gateway = Gateway(app, Settings(), pendingWrites: new PendingWrites(temp.Path));

        Assert.Equal("<ok/>", await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, Ct));
        await gateway.SyncHierarchyAsync("{n}", Ct);
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    // --- QuickFiling (story 4.9) ------------------------------------------------------------------------------------

    [Fact]
    public async Task QuickFiling_OneStaDelegate_SetsTitleDescriptionDepthAndOneButton_ThenRun_AndReturnsBeforeTheAnswer()
    {
        var dialog = new FakeQuickFilingDialog();
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings());

        var picker = await gateway.ShowQuickFilingAsync("Choose a section", "For the notes", Ct);

        Assert.False(picker.Answer.IsCompleted);
        var sta = Assert.Single(app.Calls, c => c.Method == "QuickFiling").ThreadId;
        Assert.Equal(["put_Title", "put_Description", "put_TreeDepth", "AddButton", "Run"], dialog.Members.Select(m => m.Member));
        Assert.All(dialog.Members, m => Assert.Equal(sta, m.ThreadId));
        Assert.Equal("Choose a section", dialog.Title);
        Assert.Equal("For the notes", dialog.Description);
        Assert.Equal(OneNoteMcp.Com.Interop.HierarchyElement.heSections, dialog.TreeDepth);
        Assert.Equal(
            [(ComGateway.QuickFilingButton, OneNoteMcp.Com.Interop.HierarchyElement.heSections, OneNoteMcp.Com.Interop.HierarchyElement.heNone, true)],
            dialog.Buttons);
        Assert.IsType<QuickFilingCallback>(dialog.Callback);
        Assert.Equal(1, gateway.PickerHolds);
        picker.Release();
    }

    [Fact]
    public async Task QuickFiling_WhileAPickerIsHeld_IdleTimeDoesNotRelease_AfterLettingGoItDoes_AndTheDialogIsReleasedOnTheSta()
    {
        // Acceptance 1 (AD-3, epic 4 A8): a waiting picker keeps the COM reference; once the wait ends, idle release applies.
        var dialog = new FakeQuickFilingDialog();
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings(idleMs: 100));
        var released = new List<(object Wrapper, int ThreadId)>();
        gateway.ReleaseWrapper = w =>
        {
            lock (released)
            {
                released.Add((w, Environment.CurrentManagedThreadId));
            }
        };

        var picker = await gateway.ShowQuickFilingAsync("t", string.Empty, Ct);
        await Task.Delay(500, Ct);
        Assert.True(gateway.HasApplication);
        Assert.Empty(released);

        picker.Release();
        picker.Release(); // idempotent
        await WaitUntil(() => !gateway.HasApplication);
        Assert.Equal(0, gateway.PickerHolds);
        var sta = Assert.Single(app.Calls, c => c.Method == "QuickFiling").ThreadId;
        lock (released)
        {
            var dropped = Assert.Single(released);
            Assert.Same(dialog, dropped.Wrapper);
            Assert.Equal(sta, dropped.ThreadId);
        }
    }

    [Fact]
    public async Task QuickFiling_TheCallbackOnAnotherThread_CompletesTheAnswer_QueuesNoStaWork_AndEndsTheHold()
    {
        // Acceptance 2 (spike 4.13: OneNote calls back on an MTA thread, never the STA that called Run).
        var dialog = new FakeQuickFilingDialog();
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings(idleMs: 100));
        var releasedCount = 0;
        gateway.ReleaseWrapper = _ => Interlocked.Increment(ref releasedCount);

        var picker = await gateway.ShowQuickFilingAsync("t", string.Empty, Ct);
        var sta = Assert.Single(app.Calls, c => c.Method == "QuickFiling").ThreadId;
        var callsBefore = app.Calls.Count;
        var callbackThread = 0;
        var mta = new Thread(() =>
        {
            callbackThread = Environment.CurrentManagedThreadId;
            dialog.Answer("{S}{1}{B0}", 0);
        });
        mta.SetApartmentState(ApartmentState.MTA);
        mta.Start();
        Assert.True(mta.Join(TimeSpan.FromSeconds(5)));

        var answer = await picker.Answer.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(new QuickFilingAnswer("{S}{1}{B0}", 0), answer);
        Assert.NotEqual(sta, callbackThread);
        Assert.All(dialog.Members.Where(m => m.Member is "get_SelectedItem" or "get_PressedButton"), m => Assert.Equal(callbackThread, m.ThreadId));
        Assert.Equal(callsBefore, app.Calls.Count); // nothing sent to the application
        Assert.Equal(0, Volatile.Read(ref releasedCount)); // no STA work queued by the callback

        // The answer ended the hold: idle release applies even before the caller lets go.
        await WaitUntil(() => gateway.PickerHolds == 0);
        await WaitUntil(() => !gateway.HasApplication);
        picker.Release();
    }

    [Fact]
    public async Task QuickFiling_ALateAnswerAfterLettingGo_IsANoOp()
    {
        var dialog = new FakeQuickFilingDialog();
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings());
        gateway.ReleaseWrapper = _ => { };

        var picker = await gateway.ShowQuickFilingAsync("t", string.Empty, Ct);
        picker.Release();
        Assert.Equal(0, gateway.PickerHolds);

        var ex = Record.Exception(() => dialog.Answer("{S}{1}{B0}", 0));

        Assert.Null(ex);
        await Task.Delay(100, Ct);
        Assert.Equal(0, gateway.PickerHolds);
        Assert.True(picker.Released);
    }

    [Fact]
    public async Task QuickFiling_AGetterThatFailsInTheCallback_FaultsTheAnswerWithItsMappedError_AndNeverThrowsIntoOneNote()
    {
        var dialog = new FakeQuickFilingDialog { GetterFailure = new COMException("dialog", unchecked((int)0x80042030)) };
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings());
        gateway.ReleaseWrapper = _ => { };

        var picker = await gateway.ShowQuickFilingAsync("t", string.Empty, Ct);
        var thrown = Record.Exception(() => dialog.Callback!.OnDialogClosed(dialog));
        var nullDialog = Record.Exception(() => dialog.Callback!.OnDialogClosed(null!));

        Assert.Null(thrown);
        Assert.Null(nullDialog);
        var ex = await Assert.ThrowsAsync<OneNoteException>(() => picker.Answer);
        Assert.Equal(ErrorCode.ModalDialogOpen, ex.Code);
        Assert.False(ex.OutcomeUnknown);
        picker.Release();
    }

    [Fact]
    public async Task QuickFiling_RunThatFails_IsMapped_EndsTheHold_AndReleasesTheDialog()
    {
        var dialog = new FakeQuickFilingDialog { OnRun = () => throw new COMException("dialog", unchecked((int)0x80042030)) };
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = w =>
        {
            lock (released)
            {
                released.Add(w);
            }
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.ShowQuickFilingAsync("t", string.Empty, Ct));

        Assert.Equal(ErrorCode.ModalDialogOpen, ex.Code);
        Assert.Equal(0, gateway.PickerHolds);
        await WaitUntil(() =>
        {
            lock (released)
            {
                return released.Count == 1;
            }
        });
    }

    [Fact]
    public async Task QuickFiling_ASetterThatFails_ReleasesTheDialog_AndNeverRuns()
    {
        var app = new FakeApplication { OnQuickFiling = () => new ThrowingTitleDialog() };
        using var gateway = Gateway(app, Settings());
        var released = new List<object>();
        gateway.ReleaseWrapper = released.Add;

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.ShowQuickFilingAsync("t", string.Empty, Ct));

        Assert.Equal(ErrorCode.ModalDialogOpen, ex.Code);
        Assert.IsType<ThrowingTitleDialog>(Assert.Single(released));
        Assert.Equal(0, gateway.PickerHolds);
    }

    [Fact]
    public async Task QuickFiling_IsNotRetriedAfterADisconnect()
    {
        var app = new FakeApplication { OnQuickFiling = () => throw new COMException("gone", RpcServerUnavailable) };
        using var gateway = Gateway(app, Settings());

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.ShowQuickFilingAsync("t", string.Empty, Ct));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Single(app.Calls, c => c.Method == "QuickFiling");
        Assert.Equal(0, gateway.PickerHolds);
    }

    [Fact]
    public async Task QuickFiling_ATimedOutRun_IsTimeout_AndLetsGo()
    {
        using var gate = new ManualResetEventSlim(false);
        var dialog = new FakeQuickFilingDialog { OnRun = () => gate.Wait() };
        var app = new FakeApplication { OnQuickFiling = () => dialog };
        using var gateway = Gateway(app, Settings(callMs: 300));
        gateway.ReleaseWrapper = _ => { };

        try
        {
            var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.ShowQuickFilingAsync("t", string.Empty, Ct));
            Assert.Equal(ErrorCode.Timeout, ex.Code);
            Assert.Equal(0, gateway.PickerHolds);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task QuickFiling_ACallThatTimesOutBeforeRun_NeverRuns_AndReleasesTheDialog()
    {
        // Review: the caller let go (its deadline) while the STA call was still in QuickFiling: Run is skipped there.
        using var gate = new ManualResetEventSlim(false);
        var dialog = new FakeQuickFilingDialog();
        var app = new FakeApplication
        {
            OnQuickFiling = () =>
            {
                gate.Wait();
                return dialog;
            },
        };
        using var gateway = Gateway(app, Settings(callMs: 300));
        var released = new List<object>();
        gateway.ReleaseWrapper = w =>
        {
            lock (released)
            {
                released.Add(w);
            }
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => gateway.ShowQuickFilingAsync("t", string.Empty, Ct));
        Assert.Equal(ErrorCode.Timeout, ex.Code);
        gate.Set();

        await WaitUntil(() =>
        {
            lock (released)
            {
                return released.Count == 1;
            }
        });
        Assert.DoesNotContain(dialog.Members, m => m.Member == "Run");
        Assert.Null(dialog.Callback);
        Assert.Equal(0, gateway.PickerHolds);
        lock (released)
        {
            Assert.Same(dialog, released[0]);
        }
    }

    [Fact]
    public void QuickFilingCallback_IsExposedToComThroughTheCallbackInterface()
    {
        // In-process only (a CCW of our own object): OneNote can QI the callback for its IID and IDispatch (spike 4.13).
        var unknown = Marshal.GetIUnknownForObject(new QuickFilingCallback());
        try
        {
            foreach (var iid in new[] { typeof(OneNoteMcp.Com.Interop.IQuickFilingDialogCallback).GUID, new Guid("00020400-0000-0000-C000-000000000046") })
            {
                Assert.Equal(0, Marshal.QueryInterface(unknown, iid, out var pointer));
                Marshal.Release(pointer);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private sealed class ThrowingTitleDialog : OneNoteMcp.Com.Interop.IQuickFilingDialog
    {
        public string Title { get => string.Empty; set => throw new COMException("dialog", unchecked((int)0x80042030)); }

        public string Description { get; set; } = string.Empty;

        public OneNoteMcp.Com.Interop.HierarchyElement TreeDepth { get; set; }

        public string SelectedItem => string.Empty;

        public uint PressedButton => 0;

        public void AddButton(string bstrText, OneNoteMcp.Com.Interop.HierarchyElement allowedElements, OneNoteMcp.Com.Interop.HierarchyElement allowedReadOnlyElements, bool fDefault) => throw new NotSupportedException();

        public void Run(OneNoteMcp.Com.Interop.IQuickFilingDialogCallback piCallback) => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.GetCheckboxTextPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetCheckboxTextPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.GetCheckboxStatePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetCheckboxStatePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.GetWindowHandlePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.GetParentWindowHandlePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetParentWindowHandlePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.GetPositionPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetPositionPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetRecentResultsPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetTreeCollapsedStatePlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.SetNotebookFilterOutPlaceholder() => throw new NotSupportedException();

        void OneNoteMcp.Com.Interop.IQuickFilingDialog.AddInitialEditorPlaceholder() => throw new NotSupportedException();
    }

    // --- Helpers ------------------------------------------------------------------------------------------------

    private static string Hang(ManualResetEventSlim gate)
    {
        gate.Wait();
        return string.Empty;
    }

    private static ComGateway Gateway(FakeApplication app, GatewaySettings settings, TestProbe? probe = null, PendingWrites? pendingWrites = null) =>
        new(probe ?? new TestProbe(), () => settings, app.Factory, pendingWrites);

    private static GatewaySettings Settings(int callMs = 5000, int activationMs = 5000, int idleMs = 60_000, bool silent = false, int? publishMs = null) =>
        new(
            new Timeouts(
                TimeSpan.FromMilliseconds(callMs),
                TimeSpan.FromMilliseconds(publishMs ?? callMs),
                TimeSpan.FromMilliseconds(activationMs),
                TimeSpan.FromMilliseconds(idleMs)),
            silent);

    private static Exception Trigger(string trigger) => trigger switch
    {
        "0x800706BA" => new COMException("gone", RpcServerUnavailable),
        "0x80010108" => new COMException("disconnected", RpcDisconnected),
        _ => new InvalidComObjectException("dead RCW"),
    };

    private static async Task WaitUntil(Func<bool> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Condition not met within 5 s.");
            await Task.Delay(20, Ct);
        }
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static class MinimisedWindow
    {
        private const uint WsOverlappedWindow = 0x00CF0000;
        private const uint WsVisible = 0x10000000;
        private const uint WsMinimize = 0x20000000;
        private const uint WsExToolWindow = 0x00000080;

        public static IntPtr Create()
        {
            var hwnd = CreateWindowEx(WsExToolWindow, "STATIC", "backlog-3 minimised test window", WsOverlappedWindow | WsVisible | WsMinimize, 0, 0, 200, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, hwnd);
            return hwnd;
        }

        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hwnd);
    }

    private sealed class LegacyProbe : IProcessProbe
    {
        public bool IsOneNoteRunning() => true;

        public IntegrityReport CheckIntegrity() => new(0x2000, []);
    }

    internal sealed class TestProbe : IProcessProbe
    {
        private int integrityChecks;
        private int windowChecks;
        private volatile bool running = true;
        private volatile bool hasWindow = true;

        public bool Running
        {
            get => running;
            set => running = value;
        }

        public IntegrityReport Integrity { get; set; } = new(0x2000, [new OneNoteIntegrity(1, 0x2000)]);

        public int IntegrityChecks => Volatile.Read(ref integrityChecks);

        public bool Crashing { get; set; }

        /// <summary>The per-call answer for a live reference; <see cref="Running"/> when not set.</summary>
        public bool? StillRunning { get; set; }

        public bool IsOneNoteRunning() => Running;

        public bool IsOneNoteStillRunning() => StillRunning ?? Running;

        public bool IsOneNoteCrashing() => Crashing;

        /// <summary>Whether a session <c>ONENOTE.EXE</c> has an open window (backlog 3). True by default.</summary>
        public bool HasWindow
        {
            get => hasWindow;
            set => hasWindow = value;
        }

        public int WindowChecks => Volatile.Read(ref windowChecks);

        public bool HasOneNoteWindow()
        {
            Interlocked.Increment(ref windowChecks);
            return HasWindow;
        }

        private int modalBoxChecks;
        private volatile object? modalBox;

        /// <summary>The modal-box check's answer (#340); null (can't tell) by default.</summary>
        public bool? ModalBox
        {
            get => (bool?)modalBox;
            set => modalBox = value;
        }

        /// <summary>Runs inside each modal-box check, before it answers.</summary>
        public Action? OnModalBoxCheck { get; set; }

        public int ModalBoxChecks => Volatile.Read(ref modalBoxChecks);

        public bool? IsOneNoteShowingModalBox()
        {
            Interlocked.Increment(ref modalBoxChecks);
            OnModalBoxCheck?.Invoke();
            return ModalBox;
        }

        public IntegrityReport CheckIntegrity()
        {
            Interlocked.Increment(ref integrityChecks);
            return Integrity;
        }
    }
}
