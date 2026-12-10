namespace OneNoteMcp.Core.Writes;

/// <summary>
/// One write of one operation class (AD-7): the steps <see cref="WritePipeline"/> runs, in its order, under its lock and
/// deadline. A class supplies the target's access check (1), the current-state read (3), validation (4) and the COM call
/// (7), and names the pages it wrote. Steps 5 (optimistic check, AD-17), 6 (snapshot, AD-8) and the step after 7 (the
/// <c>PageWrite</c> read-back) are hooks that do nothing unless a class needs them, so a later class adds them without
/// reshaping the runner. Each instance serves one
/// call, so a step may keep what an earlier step read.
/// </summary>
/// <typeparam name="TResult">What the COM call returns, such as a new page's ID.</typeparam>
public abstract class WriteOperation<TResult>
{
    /// <summary>The AD-7 class this write belongs to.</summary>
    public abstract OperationClass Class { get; }

    /// <summary>Step 1: the access check (AD-6). Runs before the lock.</summary>
    public abstract Task AuthorizeAsync(CancellationToken ct);

    /// <summary>
    /// True when the operation re-resolves its own notebooks under the lock (the move tools, story 3.4; the permanent
    /// delete, backlog 33), so the pipeline's generic re-resolve of every grant step 1 checked is skipped (AD-7; story
    /// 3.12). False by default.
    /// </summary>
    public virtual bool ReResolvesNotebooks => false;

    /// <summary>Step 3: reads the current state, under the lock.</summary>
    public abstract Task ReadAsync(CancellationToken ct);

    /// <summary>Step 4: validates the write against step 3's read. Throws to refuse it before COM.</summary>
    public abstract void Validate();

    /// <summary>Step 5: the optimistic check (AD-17). None by default.</summary>
    public virtual Task CheckBasisAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Step 6: the snapshot (AD-8). None by default.</summary>
    public virtual Task SnapshotAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Step 7: the COM call. A failure here can leave the outcome unknown; the runner decides (AD-9).</summary>
    public abstract Task<TResult> CallAsync(CancellationToken ct);

    /// <summary>
    /// A step between 7 and 8, under the lock, after a successful COM call: the <c>PageWrite</c> read-back (AD-7). It
    /// returns the result to report, by default <paramref name="result"/> unchanged. It never fails the write, which
    /// already happened: the runner hands any exception it throws, its deadline and a cancellation included, to
    /// <see cref="AfterCallFailed"/>.
    /// </summary>
    public virtual Task<TResult> AfterCallAsync(TResult result, CancellationToken ct) => Task.FromResult(result);

    /// <summary>The result to report when <see cref="AfterCallAsync"/> threw <paramref name="exception"/>; by default <paramref name="result"/> unchanged.</summary>
    public virtual TResult AfterCallFailed(TResult result, Exception exception) => result;

    /// <summary>
    /// A sentence the runner appends to the message of a step-7 cancel or deadline it reports itself, so those failures
    /// carry what the operation's own step-7 errors do (a page write's journal entry, a restore's created page; story
    /// 2.11). IDs only, never content (AD-9). None by default.
    /// </summary>
    public virtual string? FailureNote => null;

    /// <summary><paramref name="message"/> followed by <see cref="FailureNote"/> when there is one (story 3.11: shared by the moves and the restore).</summary>
    protected string WithNote(string message) => FailureNote is { } note ? $"{message} {note}" : message;

    /// <summary>
    /// Runs step 7's COM <paramref name="call"/>; a <see cref="OneNoteException"/> it throws comes back with the same code,
    /// HRESULT, flags and userAction, and its message followed by <see cref="FailureNote"/> when there is one (a page
    /// write's or a delete's journal entry, 2.11 plan Q1). The pipeline still decides <c>outcomeUnknown</c> (AD-9).
    /// </summary>
    protected async Task CallNamingFailureNoteAsync(Func<Task> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (OneNoteException ex) when (FailureNote is { } note)
        {
            throw new OneNoteException(
                ex.Code,
                $"{ex.Message} {note}",
                ex.ComHResult,
                ex,
                ex.OutcomeUnknown,
                ex.UserAction,
                ex.Retryable,
                userActionCoversUnknownOutcome: ex.UserActionCoversUnknownOutcome);
        }
    }

    /// <summary>The pages this write wrote or may have written, dropped from the search page-text cache whatever the outcome (AD-7, AD-12).</summary>
    public virtual IReadOnlyCollection<string> WrittenPageIds => [];
}
