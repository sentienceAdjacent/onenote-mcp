namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// Which tool calls are running in this process, so background work that uses the gateway (the search-cache fill, #317)
/// can yield to them: it waits for <see cref="WaitIdleAsync"/> before each gateway call it makes. It sees this process's
/// tool calls only. Thread-safe.
/// </summary>
public sealed class ToolActivity
{
    private readonly Lock gate = new();
    private int active;
    private long started;
    private TaskCompletionSource? idle;

    /// <summary>True while at least one tool call is running.</summary>
    public bool Busy
    {
        get
        {
            lock (gate)
            {
                return active > 0;
            }
        }
    }

    /// <summary>
    /// How many tool calls have started in this process so far. Background work compares it before and after a gateway
    /// call to tell whether a tool call (a write, say) may have run in between.
    /// </summary>
    public long Started
    {
        get
        {
            lock (gate)
            {
                return started;
            }
        }
    }

    /// <summary>Marks a tool call as running until the returned handle is disposed (once; later disposals do nothing).</summary>
    public IDisposable Enter()
    {
        lock (gate)
        {
            active++;
            started++;
        }

        return new Call(this);
    }

    /// <summary>Completes at once when no tool call is running, else when the last running one ends.</summary>
    public Task WaitIdleAsync(CancellationToken ct)
    {
        lock (gate)
        {
            if (active == 0)
            {
                return Task.CompletedTask;
            }

            idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return idle.Task.WaitAsync(ct);
        }
    }

    private void Exit()
    {
        TaskCompletionSource? released = null;
        lock (gate)
        {
            active--;
            if (active == 0)
            {
                released = idle;
                idle = null;
            }
        }

        released?.TrySetResult();
    }

    private sealed class Call(ToolActivity owner) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Exit();
            }
        }
    }
}
