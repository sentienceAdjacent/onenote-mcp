namespace OneNoteMcp.Core;

/// <summary>
/// The only exception a gateway (real or fake) throws (AD-9). Messages never contain page content. Not sealed only so
/// Core can mark one case for itself (<c>WriteGrantMissing</c>, AD-7 step 1's dialog); every other error is this type.
/// </summary>
public class OneNoteException : Exception
{
    public OneNoteException(
        ErrorCode code,
        string message,
        int? hresult = null,
        Exception? innerException = null,
        bool outcomeUnknown = false,
        string? userAction = null,
        bool? retryable = null,
        string? permissionRequestId = null,
        bool userActionCoversUnknownOutcome = false)
        : base(message, innerException)
    {
        Code = code;
        ComHResult = hresult;
        OutcomeUnknown = outcomeUnknown;
        UserAction = userAction;
        Retryable = retryable;
        PermissionRequestId = permissionRequestId;
        UserActionCoversUnknownOutcome = userActionCoversUnknownOutcome;
    }

    public ErrorCode Code { get; }

    /// <summary>The COM HRESULT behind the error, when there was one.</summary>
    public int? ComHResult { get; }

    /// <summary>
    /// True when a write may or may not have reached OneNote (a timed-out or disconnected write, AD-3).
    /// It forces <c>retryable: false</c> in the envelope (AD-9).
    /// </summary>
    public bool OutcomeUnknown { get; }

    /// <summary>
    /// A userAction more specific than the code's default, for a server-side check that knows exactly what the caller
    /// must change. An unknown outcome's userAction still wins (AD-9), unless <see cref="UserActionCoversUnknownOutcome"/>
    /// is set. Never carries page content.
    /// </summary>
    public string? UserAction { get; }

    /// <summary>
    /// True when <see cref="UserAction"/> was written for this write's unknown outcome too, so it wins over AD-9's shared
    /// "re-read, then retry if the change is absent" (Phill, 2026-12-06, #233: a failed rename after a section group was
    /// created under a stand-in name must still say not to create it again). A pipeline that marks the outcome unknown
    /// keeps it.
    /// </summary>
    public bool UserActionCoversUnknownOutcome { get; }

    /// <summary>
    /// A retryable flag more specific than the code's entry in the per-code table (AD-9), for a server-side check that knows
    /// a retry of this exact call can't succeed (a stored result whose grant ended). Null keeps the table's value. An
    /// unknown outcome still forces <c>retryable: false</c>.
    /// </summary>
    public bool? Retryable { get; }

    /// <summary>
    /// The pending in-chat permission request this refusal belongs to (AD-6 Form route, AD-9): the model passes it to
    /// <c>request_permission</c>, waits for the user's answer and retries. Null on every other error.
    /// </summary>
    public string? PermissionRequestId { get; }

    /// <summary>
    /// True when the gateway gave up on this call while it was still running in OneNote: it outlived its deadline and its
    /// worker was abandoned (AD-3). Its code is <see cref="ErrorCode.Timeout"/>, or <see cref="ErrorCode.ModalDialogOpen"/>
    /// when OneNote showed a modal box at that moment (#340). A rewrap keeps this one as its inner exception, so test it with
    /// <see cref="WasHung"/>.
    /// </summary>
    public bool CallHung { get; init; }

    /// <summary>True when <paramref name="exception"/>, or a <see cref="OneNoteException"/> it wraps, is a hung call (<see cref="CallHung"/>).</summary>
    public static bool WasHung(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is OneNoteException { CallHung: true })
            {
                return true;
            }
        }

        return false;
    }
}
