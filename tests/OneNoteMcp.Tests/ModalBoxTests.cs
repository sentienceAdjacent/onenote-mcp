using System.Text.Json;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>#340: the window check, the hung-call marker, and the shared envelope check the tool tests use.</summary>
public sealed class ModalBoxTests
{
    private static readonly IntPtr Main = 0x100;
    private static readonly IntPtr Box = 0x200;

    [Fact]
    public void AVisibleWindowOwnedByAVisibleDisabledWindowOfTheSameProcess_IsAModalBox() =>
        Assert.True(ProcessProbe.HasModalBox([Window(Main, 1, enabled: false), Window(Box, 1, owner: Main)]));

    [Fact]
    public void ADisabledWindowWithNoOwnedWindow_IsNot() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Main, 1, enabled: false)]));

    [Fact]
    public void AnOwnedWindowWhoseOwnerIsEnabled_IsNot_AsANonModalPopupIsnt() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Main, 1), Window(Box, 1, owner: Main)]));

    [Fact]
    public void AnOwnerThatIsntVisible_DoesntCount() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Main, 1, visible: false, enabled: false), Window(Box, 1, owner: Main)]));

    [Fact]
    public void AnOwnerInAnotherProcess_DoesntCount() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Main, 1, enabled: false), Window(Box, 2, owner: Main)]));

    [Fact]
    public void AnOwnedWindowThatIsntVisible_DoesntCount() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Main, 1, enabled: false), Window(Box, 1, visible: false, owner: Main)]));

    [Fact]
    public void AnOwnerThatIsntOneOfTheListedWindows_DoesntCount() =>
        Assert.False(ProcessProbe.HasModalBox([Window(Box, 1, owner: Main)]));

    [Fact]
    public void NoWindows_IsNoBox() => Assert.False(ProcessProbe.HasModalBox([]));

    [Fact]
    public void TheRealProbe_NeverThrows_AndNeedsNoOneNote()
    {
        // Whatever runs on this machine, the check answers; with no ONENOTE.EXE it says false.
        Assert.Null(Record.Exception(() => new ProcessProbe().IsOneNoteShowingModalBox()));
    }

    [Fact]
    public void WasHung_FindsAHungCallAnywhereInTheChain()
    {
        var hung = ModalBox.Hung("UpdateHierarchy", "30", write: true);
        var wrapped = new OneNoteException(hung.Code, "wrapped", innerException: new OneNoteException(hung.Code, "again", innerException: hung));

        Assert.True(OneNoteException.WasHung(hung));
        Assert.True(OneNoteException.WasHung(wrapped));
        Assert.False(OneNoteException.WasHung(new OneNoteException(ErrorCode.ModalDialogOpen, "0x80042030", unchecked((int)0x80042030))));
        Assert.False(OneNoteException.WasHung(null));
    }

    [Fact]
    public void IsAmbiguous_CoversAHungCall_AndAnyUnknownOutcome_ButNotAPlainModalDialog()
    {
        var hungRead = ModalBox.Hung("GetHierarchy", "30", write: false);

        Assert.True(WritePipeline.IsAmbiguous(ModalBox.Hung("UpdateHierarchy", "30", write: true)));
        Assert.True(WritePipeline.IsAmbiguous(hungRead));
        Assert.True(WritePipeline.IsAmbiguous(new OneNoteException(ErrorCode.ModalDialogOpen, "close", innerException: hungRead)));
        Assert.True(WritePipeline.IsAmbiguous(new OneNoteException(ErrorCode.ObjectNotFound, "partial", outcomeUnknown: true)));
        Assert.False(WritePipeline.IsAmbiguous(new OneNoteException(ErrorCode.ModalDialogOpen, "UpdateHierarchy failed: hrAppInModalUI (0x80042030).", unchecked((int)0x80042030))));
    }

    [Fact]
    public void TheEnvelope_KeepsTheBoxAdvice_ForAHungWrite_AndTheGenericOneWhenAPipelineMarksAnotherCallUnknown()
    {
        var write = ToolErrors.From(ModalBox.Hung("UpdateHierarchy", "30", write: true), OperationClass.HierarchyWrite);
        Assert.Equal(ErrorCode.ModalDialogOpen, write.Code);
        Assert.True(write.OutcomeUnknown);
        Assert.False(write.Retryable);
        Assert.Equal(ModalBox.WriteUserAction, write.UserAction);

        var read = ToolErrors.From(ModalBox.Hung("GetHierarchy", "30", write: false), OperationClass.Read);
        Assert.True(read.Retryable);
        Assert.Null(read.OutcomeUnknown);
        Assert.Equal(ModalBox.CallUserAction, read.UserAction);
    }

    [Fact]
    public void MoveAdvice_IsTheMoveTextOnlyForAWriteHungBehindABox()
    {
        Assert.Equal(ModalBox.MoveUserAction, ModalBox.MoveAdvice(ModalBox.Hung("UpdateHierarchy", "30", write: true)));
        Assert.Equal(ModalBox.CallUserAction, ModalBox.MoveAdvice(ModalBox.Hung("GetHierarchy", "30", write: false)));
        Assert.Equal("own", ModalBox.MoveAdvice(new OneNoteException(ErrorCode.ModalDialogOpen, "0x80042030", unchecked((int)0x80042030), userAction: "own")));
        Assert.Null(ModalBox.MoveAdvice(new OneNoteException(ErrorCode.Timeout, "t") { CallHung = true }));
        Assert.True(ModalBox.IsHeldBack(ModalBox.HeldBack("m")));
        Assert.False(ModalBox.IsHeldBack(ModalBox.Hung("UpdateHierarchy", "30", write: true)));
    }

    [Fact]
    public void TheAdvice_StaysNeutralAboutTheBoxesButtons()
    {
        // Phill, #340 Q4 and Fable F10: say what Continue left the one time it was measured; never imply Cancel is safe.
        foreach (var text in new[] { ModalBox.WriteUserAction, ModalBox.MoveUserAction, ModalBox.CallUserAction, ModalBox.HeldBackUserAction })
        {
            Assert.DoesNotContain("Cancel", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("answer", text, StringComparison.Ordinal);
        }

        // PR #353 review: what Continue left after a section move goes to moves only.
        Assert.Contains("Continue", ModalBox.MoveUserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("Continue", ModalBox.WriteUserAction, StringComparison.Ordinal);
        Assert.Contains("re-read", ModalBox.WriteUserAction, StringComparison.Ordinal);
        Assert.Contains("re-read", ModalBox.MoveUserAction, StringComparison.Ordinal);
    }

    [Fact]
    public void APipelineHeldBackByAnAbandonedWrite_IsModalDialogOpen_Retryable_WhileTheGatewaySeesABox()
    {
        var gateway = new FakeGateway { AbandonedWrites = new TaskCompletionSource(), ModalBox = true };

        var held = Assert.Throws<OneNoteException>(() => LockAndDeadline.ThrowIfAbandonedWriteOutstanding(gateway, "nothing was read or written"));
        Assert.Equal(ErrorCode.ModalDialogOpen, held.Code);
        Assert.True(held.Retryable);
        Assert.False(held.OutcomeUnknown);
        Assert.Equal(ModalBox.HeldBackUserAction, held.UserAction);
        Assert.EndsWith("so nothing was read or written.", held.Message, StringComparison.Ordinal);

        gateway.ModalBox = null;
        Assert.Equal(ErrorCode.ComBusy, Assert.Throws<OneNoteException>(() => LockAndDeadline.ThrowIfAbandonedWriteOutstanding(gateway, "x")).Code);
        gateway.ModalBox = true;
        gateway.AbandonedWrites.SetResult();
        LockAndDeadline.ThrowIfAbandonedWriteOutstanding(gateway, "x"); // nothing outstanding: no check, no error
    }

    private static ProcessProbe.WindowFacts Window(IntPtr handle, int pid, bool visible = true, bool enabled = true, IntPtr owner = default) =>
        new(handle, pid, visible, enabled, owner);
}

/// <summary>#340: a hung write behind a modal box as a tool test's fake gateway throws it, and the envelope it must give.</summary>
internal static class HungBox
{
    public static OneNoteException Write(string method) => ModalBox.Hung(method, "30", write: true);

    public static OneNoteException Call(string method) => ModalBox.Hung(method, "30", write: false);

    /// <summary>ModalDialogOpen, outcomeUnknown, not retryable, the box advice kept through every rewrap (Fable F1).</summary>
    public static void AssertWriteEnvelope(JsonElement error, string userAction = ModalBox.WriteUserAction)
    {
        Assert.Equal("ModalDialogOpen", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(userAction, error.GetProperty("userAction").GetString());
        Assert.Contains("a box is open in OneNote, which may be why", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.False(error.TryGetProperty("hresult", out _));
    }
}
