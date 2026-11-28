using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.AppState;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 31 end to end: two "server processes", each with its own real <see cref="ComGateway"/> over a fake COM object, its
/// own <see cref="PendingWrites"/> on one shared temporary folder and both pipelines, sharing one test mutex.
/// </summary>
public sealed class PendingWritesEndToEndTests : IDisposable
{
    private const string LockWaitMessage = "Another write held the write lock";
    private const string RecordMessage = "Another OneNoteMcp server process (another session)";

    private readonly TempDirectory temp = new();
    private readonly TwoClocks clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => temp.Combine("pending-writes");

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAbandonedWrite_RefusesTheOtherProcess_WhileItHangs_AndAfterItsLockIsGone_UntilTheAgeLimit(bool appState)
    {
        using var gate = new ManualResetEventSlim(false);
        var writeLock = AppStatePipelineTests.TestLock();
        var pipelineClock = new ManualClock();
        using var a = new Process(this, writeLock, pipelineClock, gate);
        using var b = new Process(this, writeLock);
        try
        {
            // A's call hangs in COM past its timeout: outcomeUnknown, its record stays, its pipeline keeps the lock.
            var abandoned = await Assert.ThrowsAsync<OneNoteException>(() => appState ? a.CloseAsync() : a.WriteAsync());
            Assert.Equal(ErrorCode.Timeout, abandoned.Code);
            Assert.True(abandoned.OutcomeUnknown);
            Assert.Equal(1, a.Gateway.OutstandingWrites);
            Assert.Single(Directory.GetFiles(Folder));

            // While A holds the lock, B waits for it and gives up; the record is what is left when the lock isn't.
            Assert.False(await AppStatePipelineTests.CanTakeAsync(writeLock));
            await AssertRefusedAsync(b.CloseAsync, LockWaitMessage);
            await AssertRefusedAsync(b.WriteAsync, LockWaitMessage);

            // A's deadline runs out: its lock goes, its call is still in COM.
            pipelineClock.Advance(WritePipeline.DefaultDeadline);
            Assert.True(await AppStatePipelineTests.CanTakeAsync(writeLock, TimeSpan.FromSeconds(20)));
            Assert.Equal(1, a.Gateway.OutstandingWrites);
            await AssertRefusedAsync(b.WriteAsync, RecordMessage);
            await AssertRefusedAsync(b.CloseAsync, RecordMessage);
            clock.Advance(PendingWrites.AgeLimit - TimeSpan.FromSeconds(1));
            await AssertRefusedAsync(b.WriteAsync, RecordMessage);
            Assert.Empty(b.App.Calls);

            // A's own handling is its gateway's, whatever the record says.
            Assert.StartsWith("An earlier write", (await Assert.ThrowsAsync<OneNoteException>(a.WriteAsync)).Message, StringComparison.Ordinal);

            // At the age limit B goes through, its own record gone again, though A's call never returned.
            clock.Advance(TimeSpan.FromSeconds(1));
            await b.WriteAsync();
            await b.CloseAsync();
            Assert.Equal(["UpdatePageContent", "CloseNotebook"], b.App.Calls.Select(c => c.Method));
            Assert.Empty(Directory.GetFiles(Folder));
            Assert.StartsWith("An earlier write", (await Assert.ThrowsAsync<OneNoteException>(a.WriteAsync)).Message, StringComparison.Ordinal);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task AnAbandonedWriteThatReturnsLate_LetsTheOtherProcessThroughAtOnce()
    {
        using var gate = new ManualResetEventSlim(false);
        var writeLock = AppStatePipelineTests.TestLock();
        var pipelineClock = new ManualClock();
        using var a = new Process(this, writeLock, pipelineClock, gate);
        using var b = new Process(this, writeLock);
        try
        {
            await Assert.ThrowsAsync<OneNoteException>(a.WriteAsync);
            pipelineClock.Advance(WritePipeline.DefaultDeadline);
            Assert.True(await AppStatePipelineTests.CanTakeAsync(writeLock, TimeSpan.FromSeconds(20)));
            await AssertRefusedAsync(b.WriteAsync, RecordMessage);

            gate.Set();
            await a.Gateway.WaitForAbandonedWritesAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await b.WriteAsync();
            await a.WriteAsync();
        }
        finally
        {
            gate.Set();
        }
    }

    private static async Task AssertRefusedAsync(Func<Task> call, string message)
    {
        var busy = await Assert.ThrowsAsync<OneNoteException>(call);
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
        Assert.False(busy.OutcomeUnknown);
        Assert.StartsWith(message, busy.Message, StringComparison.Ordinal);
    }

    /// <summary>One "server process". With a gate, its COM calls hang until it is set, and time out. A pipeline
    /// clock moves only by hand, so the test decides when the deadline that frees the lock runs out, not the machine's speed.</summary>
    private sealed class Process : IDisposable
    {
        private readonly PendingWrites records;
        private readonly WritePipeline writes;
        private readonly AppStatePipeline appStates;

        public Process(PendingWritesEndToEndTests test, WriteLock writeLock, TimeProvider? pipelineClock = null, ManualResetEventSlim? gate = null)
        {
            var settingsPath = test.temp.Combine("settings.json");
            File.WriteAllText(settingsPath, """{ "schemaVersion": 1, "timeouts": { "callSeconds": 1 } }""");
            var store = new SettingsStore(settingsPath, test.temp.Combine("journal"));
            var call = TimeSpan.FromMilliseconds(gate is null ? 30_000 : 1500);
            var settings = new GatewaySettings(new Timeouts(call, call, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)), AllowSilentActivation: false);
            App.OnCall = _ =>
            {
                gate?.Wait();
                return string.Empty;
            };
            records = new PendingWrites(test.Folder, test.clock);
            Gateway = new ComGateway(new ComGatewayLifecycleTests.TestProbe(), () => settings, App.Factory, records);
            writes = new WritePipeline(writeLock, Gateway, null, store.Read, pipelineClock, pendingWrites: records);
            appStates = new AppStatePipeline(Gateway, pipelineClock, writeLock: writeLock, lockWait: () => TimeSpan.FromMilliseconds(200), pendingWrites: records);
        }

        public FakeApplication App { get; } = new();

        public ComGateway Gateway { get; }

        public Task WriteAsync() => writes.RunAsync(new ToolCallContext("w"), new Write(Gateway), Ct);

        public Task CloseAsync() => appStates.RunAsync(new Close(Gateway), Ct, "c");

        public void Dispose()
        {
            Gateway.Dispose();
            records.Dispose();
        }
    }

    private sealed class Write(ComGateway gateway) : WriteOperation<bool>
    {
        public override OperationClass Class => OperationClass.PageWrite;

        public override Task AuthorizeAsync(CancellationToken ct) => Task.CompletedTask;

        public override Task ReadAsync(CancellationToken ct) => Task.CompletedTask;

        public override void Validate()
        {
        }

        public override async Task<bool> CallAsync(CancellationToken ct)
        {
            await gateway.UpdatePageContentAsync("<one:Page/>", "2026-11-11T10:20:30.000Z", ct);
            return true;
        }
    }

    private sealed class Close(ComGateway gateway) : AppStateOperation<bool>
    {
        public override bool ChangesState => true;

        public override bool TakesWriteLock => true;

        public override void Validate()
        {
        }

        public override Task ReadAsync(CancellationToken ct) => Task.CompletedTask;

        public override async Task<bool> CallAsync(CancellationToken ct)
        {
            await gateway.CloseNotebookAsync("{n}", ct);
            return true;
        }
    }

    /// <summary>A clock whose time and timers move only with <see cref="Advance"/>.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly Lock gate = new();
        private readonly List<ManualTimer> timers = [];
        private long now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (gate)
            {
                now += by.Ticks;
                due = [.. timers.Where(t => t.Due <= now)];
                timers.RemoveAll(due.Contains);
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public long Due { get; private set; }

            public void Fire() => fire();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock.gate)
                {
                    clock.timers.Remove(this);
                    if (dueTime != Timeout.InfiniteTimeSpan)
                    {
                        Due = clock.now + dueTime.Ticks;
                        clock.timers.Add(this);
                    }
                }

                return true;
            }

            public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
