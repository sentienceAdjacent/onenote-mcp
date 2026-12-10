using System.Globalization;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// The lock-and-deadline core both AD-7 pipelines share (<see cref="WritePipeline"/> and the <c>AppState</c> pipeline): the
/// capped lock wait, the abandoned-write wait and its <see cref="ErrorCode.ComBusy"/> check, the release now or in the
/// background, and the <see cref="ErrorCode.Timeout"/> shape. Each pipeline keeps its own messages, step order and deadline
/// arithmetic.
/// </summary>
internal static class LockAndDeadline
{
    /// <summary>
    /// Takes <paramref name="writeLock"/>, waiting up to <paramref name="lockWait"/> capped by <paramref name="remaining"/>
    /// (what is left of the deadline). A wait the deadline ended becomes <paramref name="deadlineExpired"/>'s error; one the
    /// lock wait ended stays <see cref="ErrorCode.ComBusy"/>.
    /// </summary>
    public static async Task<WriteLockHold> AcquireAsync(
        WriteLock writeLock,
        string correlationId,
        TimeSpan lockWait,
        TimeSpan remaining,
        Func<Exception, OneNoteException> deadlineExpired,
        CancellationToken token)
    {
        var cappedByDeadline = remaining <= lockWait;
        var wait = cappedByDeadline ? (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) : lockWait;
        try
        {
            return await writeLock.AcquireAsync(correlationId, wait, token).ConfigureAwait(false);
        }
        catch (OneNoteException ex) when (ex.Code == ErrorCode.ComBusy && cappedByDeadline)
        {
            // The wait ended because the deadline did, not the lock wait.
            throw deadlineExpired(ex);
        }
    }

    /// <summary>The gateway's wait for abandoned writes; a gateway that fails to answer counts as having none outstanding.</summary>
    public static Task AbandonedWrites(IOneNoteGateway gateway)
    {
        try
        {
            return gateway.WaitForAbandonedWritesAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // Called from finally too: it must never replace the call's own outcome.
        catch (Exception)
#pragma warning restore CA1031
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// <see cref="ErrorCode.ComBusy"/>, retryable, while an abandoned write may still be changing OneNote: first this process's
    /// own, as the gateway reports it (AD-3), then, with <paramref name="pendingWrites"/>, another process's, as its
    /// pending-write record says (AD-18; backlog 31). Pass records only while holding the write lock: without it, another
    /// process's record may be a normal write in progress. <paramref name="consequence"/> ends the message's "so ...".
    /// </summary>
    public static void ThrowIfAbandonedWriteOutstanding(IOneNoteGateway gateway, string consequence, PendingWrites? pendingWrites = null)
    {
        if (!AbandonedWrites(gateway).IsCompleted)
        {
            // #340 (Phill, Q2): when OneNote shows a box, the earlier write may be waiting on it; say so, nothing sent.
            if (ShowsModalBox(gateway))
            {
                throw ModalBox.HeldBack($"An earlier write that OneNote may still be making hasn't finished, and a box is open in OneNote that it may be waiting on, so {consequence}.");
            }

            throw new OneNoteException(
                ErrorCode.ComBusy,
                $"An earlier write that OneNote may still be making hasn't finished, so {consequence}.",
                retryable: true);
        }

        if (pendingWrites?.BlockedFor() is { } left)
        {
            // #340 (PR #353 review): the other process's write may be waiting on a box, too.
            if (ShowsModalBox(gateway))
            {
                throw ModalBox.HeldBack($"Another OneNoteMcp server process (another session) started a write that OneNote may still be making, and a box is open in OneNote that it may be waiting on, so {consequence}.");
            }

            var minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
            throw new OneNoteException(
                ErrorCode.ComBusy,
                $"Another OneNoteMcp server process (another session) started a write that OneNote may still be making, so {consequence}.",
                userAction: string.Create(
                    CultureInfo.InvariantCulture,
                    $"Wait, then retry: it goes through once that write has finished, or at the latest in about {minutes} {(minutes == 1 ? "minute" : "minutes")}. Re-read what that session was changing before redoing it."),
                retryable: true);
        }
    }

    /// <summary>The gateway's modal-box check; a gateway that fails to answer counts as showing none.</summary>
    private static bool ShowsModalBox(IOneNoteGateway gateway)
    {
        try
        {
            return gateway.IsShowingModalBox() == true;
        }
#pragma warning disable CA1031 // A check that fails must not replace the ComBusy answer.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    /// <summary>
    /// Releases <paramref name="hold"/> now when <paramref name="settling"/> is done; otherwise in the background, once it
    /// settles or <paramref name="remaining"/> (what is left of the deadline) runs out, whichever is first, running
    /// <paramref name="beforeBackgroundRelease"/> just before. The caller's result isn't held back.
    /// </summary>
    public static void Release(WriteLockHold hold, Task settling, TimeSpan remaining, TimeProvider clock, Action? beforeBackgroundRelease = null)
    {
        if (settling.IsCompleted)
        {
            hold.Dispose();
        }
        else
        {
            _ = ReleaseWhenSettledAsync(hold, settling, remaining, clock, beforeBackgroundRelease);
        }
    }

    /// <summary>The deadline's <see cref="ErrorCode.Timeout"/>: retryable unless the outcome is unknown.</summary>
    public static OneNoteException Timeout(string message, bool unknown, Exception inner) => new(
        ErrorCode.Timeout,
        message,
        innerException: inner,
        outcomeUnknown: unknown,
        retryable: unknown ? null : true); // nothing sent, or nothing changed: safe to retry (AD-18)

    private static async Task ReleaseWhenSettledAsync(WriteLockHold hold, Task settling, TimeSpan remaining, TimeProvider clock, Action? beforeRelease)
    {
        try
        {
            await settling.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The deadline ran out, or the wait failed: release either way.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            beforeRelease?.Invoke();
            hold.Dispose();
        }
    }
}
