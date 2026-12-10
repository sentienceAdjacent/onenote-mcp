using OneNoteMcp.Com;
using OneNoteMcp.Com.Interop;
using OneNoteMcp.Core;
using Xunit;

namespace OneNoteMcp.Integration.WriteProbes;

/// <summary>
/// #340, scenario <c>modal-box-340</c> (opt-in, hitl: Phill present). Proves the gateway's modal-box check on a box that
/// can be raised every time: a guarded <c>Publish</c> (<c>pfOneNote</c>) of a run section into a folder that doesn't exist
/// under the probes' publish folder, which OneNote answers with a modal "We couldn't find that file" box that blocks the
/// call (spine AD-3, Modal dialogs; the <c>publish</c> tool never does this, as AD-7 creates the folder first). The call
/// runs through a side gateway with a 20 s limit, so it should end in <c>ModalDialogOpen</c> with <c>outcomeUnknown</c>,
/// not <c>Timeout</c>. This proves the window check, not the move case: the move's "hasn't finished downloading" box can't
/// be raised on demand (live check steps in the #340 plan).
/// <list type="bullet">
/// <item><c>box-facts</c>: the window facts as they are, then after Phill opens anything he wants recorded (File &gt;
/// Options, the QuickFiling picker): counts only, never text.</item>
/// <item><c>missing-folder</c>: the blocked publish, the facts while the box is up, a second call held back
/// (<c>ModalDialogOpen</c>, nothing sent), then Phill closes the box and the abandoned call is watched until it returns.</item>
/// <item><c>control</c>: the same publish into a folder that exists: no box, no <c>ModalDialogOpen</c>.</item>
/// </list>
/// </summary>
public sealed class ModalBoxProbe(ITestOutputHelper output)
{
    public const string ScenarioName = "modal-box-340";

    /// <summary>The side gateway's call and publish limit.</summary>
    public const int BoxCallSeconds = 20;

    [Fact]
    public async Task ModalBox340()
    {
        ProbeSession.RequireScenario(ScenarioName);
        using var s = new ProbeSession(ScenarioName, output, ProbeSession.ProbeCallSeconds);
        var t = new ProbeTarget("local", await s.SetupAsync("setup", s.McpTestIdAsync), TestNotebook.NotebookName, Cloud: false);
        var stamp = HierarchyProbes.Stamp();
        var run = await s.SetupAsync("run-group", () => HierarchyProbes.RunGroupAsync(s, t, stamp));
        var c = new Round2Context(s, t, run, stamp);
        string? section = null;

        await s.StepAsync("box-facts", async () =>
        {
            s.Recorder.Row("box-facts-idle", "Modal box", "EnumWindows", null, null, new { facts = ProcessProbe.DescribeOneNoteWindows() });
            if (await s.ReportPauseAsync("box-facts-open", "Optional: open File > Options in OneNote, or ask Claude for the QuickFiling picker, and leave it open; then continue. Skip if you only want the publish check."))
            {
                s.Recorder.Row("box-facts-open", "Modal box", "EnumWindows", null, null, new { facts = ProcessProbe.DescribeOneNoteWindows(), modalBox = new ProcessProbe().IsOneNoteShowingModalBox() });
                await s.ReportPauseAsync("box-facts-close", "Close whatever you opened in OneNote, then continue.");
            }
        });

        await s.StepAsync("box-setup", async () =>
        {
            (section, _) = await Round2.SectionAsync(c, run, $"probe box {stamp}", [$"probe box p1 {stamp}"]);
        });

        await s.StepAsync("missing-folder", async () =>
        {
            if (section is null)
            {
                s.Recorder.Row("missing-folder", "Modal box", "Publish(pfOneNote)", null, null, new { notProbed = "no section: step box-setup didn't run or failed" });
                return;
            }

            Directory.CreateDirectory(ProbeSession.PublishDir);
            var missing = Path.Combine(ProbeSession.PublishDir, $"missing-{stamp}");
            Assert.False(Directory.Exists(missing), "the missing folder exists already");
            var target = Path.Combine(missing, "probe.one");
            await s.ObservePauseAsync(
                "missing-folder-before",
                $"OneNote will show a box (\"We couldn't find that file\" or similar) in a moment. Don't answer it: the probe waits about {BoxCallSeconds} s and then asks you to close it.");

            if (!await s.EnsureNothingShownAsync(section, "Publish"))
            {
                s.Recorder.Row("missing-folder", "Modal box", "Publish(pfOneNote)", null, ProbeSession.NotShownRefusal, null);
                return;
            }

            var side = s.CreateSideGateway(BoxCallSeconds, BoxCallSeconds);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            OneNoteException? failure = null;
            try
            {
                await TestNotebook.PublishAsync(s.Gateway, section, target, PublishFormat.pfOneNote, ProbeSession.PublishDir, s.Throwaways, ProbeSession.Ct, side);
            }
            catch (OneNoteException ex)
            {
                failure = ex;
            }

            var ms = watch.ElapsedMilliseconds;
            var facts = ProcessProbe.DescribeOneNoteWindows();
            OneNoteException? held = null;
            try
            {
                // Refused before COM while the publish is outstanding: never sent.
                await side.InvokeAsync(_ => true, ProbeSession.Ct, retryOnDisconnect: false, method: "held-back check (no COM call)");
            }
            catch (OneNoteException ex)
            {
                held = ex;
            }

            s.Recorder.Row("missing-folder", "Modal box", "Publish(pfOneNote)", new { callSeconds = BoxCallSeconds, folderExisted = false }, null, new
            {
                ms,
                code = failure?.Code.ToString() ?? "ok",
                outcomeUnknown = failure?.OutcomeUnknown,
                callHung = failure?.CallHung,
                userActionIsTheBoxAdvice = failure?.UserAction == ModalBox.WriteUserAction,
                message = failure?.Message,
                facts,
                heldBack = new { code = held?.Code.ToString(), retryable = held?.Retryable, outcomeUnknown = held?.OutcomeUnknown },
                pass = failure?.Code == ErrorCode.ModalDialogOpen && failure.OutcomeUnknown && held?.Code == ErrorCode.ModalDialogOpen,
            });

            await s.ReportPauseAsync("missing-folder-close", "Close OneNote's box now (OK or Cancel; say which and what it said), then continue.");
            var settled = side.WaitForAbandonedWritesAsync(ProbeSession.Ct);
            var returned = await Task.WhenAny(settled, Task.Delay(TimeSpan.FromSeconds(30), ProbeSession.Ct)) == settled;
            s.Recorder.Row("missing-folder-after", "Modal box", "-", null, null, new
            {
                abandonedCallReturned = returned,
                facts = ProcessProbe.DescribeOneNoteWindows(),
                folderExistsNow = Directory.Exists(missing),
                files = ProbeSession.Snapshot(missing),
            });
        });

        await s.StepAsync("control", async () =>
        {
            if (section is null)
            {
                s.Recorder.Row("control", "Modal box", "Publish(pfOneNote)", null, null, new { notProbed = "no section" });
                return;
            }

            var side = s.CreateSideGateway(BoxCallSeconds, BoxCallSeconds);
            var landing = await s.PublishFreshAsync($"control-{stamp}", section, PublishFormat.pfOneNote, "probe.one", callGateway: side, stopOnTimeout: false, poll: TimeSpan.FromSeconds(10));
            s.Recorder.Row("control", "Modal box", "Publish(pfOneNote)", new { callSeconds = BoxCallSeconds, folderExisted = true }, landing.Attempt, new
            {
                landing.Summary,
                facts = ProcessProbe.DescribeOneNoteWindows(),
                pass = landing.Attempt.Ok && landing.Attempt.Code is null,
            });
        });

        s.Finish();
    }
}
