using System.Globalization;

namespace OneNoteMcp.Core;

/// <summary>
/// #340 (AD-3, AD-9): what the server says when a call to OneNote outlived its deadline while OneNote showed a modal box,
/// and when a later call is held back while that box is still up. A box being open doesn't prove it is what blocked the
/// call (Fable F5), so every text says "may". The advice stays neutral about the box's buttons: what Cancel does was never
/// measured (Phill, 2026-12-10, #340 Q4).
/// </summary>
public static class ModalBox
{
    /// <summary>
    /// A hung write's userAction, and a hung state change's once its pipeline marks it unknown; it covers the unknown
    /// outcome, so the envelope keeps it (AD-9).
    /// </summary>
    public const string WriteUserAction =
        "OneNote is showing a box that waits for an answer, and this change may be waiting on it. Ask the user to answer the box in OneNote. "
        + "Then re-read before anything else: the change may have been made, partly made, or not made. "
        + "Retry only if the re-read shows the change absent.";

    /// <summary>
    /// A hung move's userAction (move_hierarchy_object: a section, section group or page): <see cref="WriteUserAction"/> with
    /// what Continue left the one time it was measured, after a section move (spike 3.1 M3). Only moves get that sentence
    /// (Phill, PR #353 review).
    /// </summary>
    public const string MoveUserAction =
        "OneNote is showing a box that waits for an answer, and this change may be waiting on it. Ask the user to answer the box in OneNote. "
        + "Then re-read before anything else: the change may have been made, partly made, or not made. "
        + "The one time this was measured, a section move answered with Continue left a copy of the section, with a new ID, in the new place, and the original where it was. "
        + "Retry only if the re-read shows the change absent.";

    /// <summary>A hung read's or app-state call's userAction: nothing it does needs a re-read.</summary>
    public const string CallUserAction =
        "OneNote is showing a box that may be waiting for an answer. Ask the user to answer it in OneNote, then retry.";

    /// <summary>The userAction for a call held back while an earlier write may be waiting on the box.</summary>
    public const string HeldBackUserAction =
        "OneNote is showing a box that waits for an answer, and an earlier change may be waiting on it. Ask the user to answer the box in OneNote, "
        + "then re-read what that earlier change touched before retrying this call.";

    /// <summary>
    /// The error for a call that outlived its deadline while OneNote showed a modal box. A write's outcome is unknown, with
    /// <see cref="WriteUserAction"/>; any other call's isn't, as for a <see cref="ErrorCode.Timeout"/> (a pipeline that
    /// changes state still marks it unknown, AD-7).
    /// </summary>
    public static OneNoteException Hung(string method, string seconds, bool write) => new(
        ErrorCode.ModalDialogOpen,
        string.Create(CultureInfo.InvariantCulture, $"{method} did not return within {seconds} s; a box is open in OneNote, which may be why. The connection to OneNote was reset."),
        outcomeUnknown: write,
        userAction: write ? WriteUserAction : CallUserAction,
        userActionCoversUnknownOutcome: write)
    {
        CallHung = true,
    };

    /// <summary>True when <paramref name="exception"/> is a call that hung while OneNote showed a modal box (<see cref="Hung"/>).</summary>
    public static bool IsHungBehindBox(OneNoteException exception) =>
        exception is { Code: ErrorCode.ModalDialogOpen } && OneNoteException.WasHung(exception);

    /// <summary>True when <paramref name="exception"/> is <see cref="HeldBack"/>'s refusal: nothing was sent.</summary>
    public static bool IsHeldBack(OneNoteException exception) =>
        exception is { Code: ErrorCode.ModalDialogOpen, UserAction: HeldBackUserAction };

    /// <summary>
    /// A move's userAction for <paramref name="exception"/>: <see cref="MoveUserAction"/> for a write hung behind a box
    /// (its own advice covers the unknown outcome), else the exception's own.
    /// </summary>
    public static string? MoveAdvice(OneNoteException exception) =>
        IsHungBehindBox(exception) && exception.UserActionCoversUnknownOutcome ? MoveUserAction : exception.UserAction;

    /// <summary>The retryable error for a call held back, nothing sent, while an earlier write may be waiting on the box.</summary>
    public static OneNoteException HeldBack(string message) => new(
        ErrorCode.ModalDialogOpen,
        message,
        userAction: HeldBackUserAction,
        retryable: true);
}
