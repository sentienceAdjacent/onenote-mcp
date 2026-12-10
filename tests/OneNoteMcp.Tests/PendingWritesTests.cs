using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using OneNoteMcp.Core;
using OneNoteMcp.Core.AppState;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>A clock whose UTC time and monotonic counter are moved together or apart.</summary>
internal sealed class TwoClocks : TimeProvider
{
    private DateTimeOffset utc = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private long ticks = TimeSpan.FromHours(5).Ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => utc;

    public override long GetTimestamp() => ticks;

    public void Advance(TimeSpan by)
    {
        MoveUtc(by);
        MoveMonotonic(by);
    }

    public void MoveUtc(TimeSpan by) => utc += by;

    public void MoveMonotonic(TimeSpan by) => ticks += by.Ticks;
}

/// <summary>
/// Backlog 31: the pending-write records (AD-18), on temporary folders and a fake clock. Two <see cref="PendingWrites"/> on one
/// folder stand for two server processes. The pipelines' own rows are here too, with scripted operations and
/// <see cref="FakeGateway"/>; the gateway's are in <see cref="ComGatewayLifecycleTests"/>.
/// </summary>
public sealed class PendingWritesTests : IDisposable
{
    private const string ForeignName = "20261128T115900000-4242-0123456789abcdef0123456789abcdef.pending";

    private readonly TempDirectory temp = new();
    private readonly TwoClocks clock = new();
    private readonly List<string> problems = [];
    private readonly PendingWrites processA;
    private readonly PendingWrites processB;

    public PendingWritesTests()
    {
        processA = New();
        processB = New();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => temp.Combine("pending-writes");

    public void Dispose() => temp.Dispose();

    private PendingWrites New() => new(Folder, clock, problems.Add);

    private string[] Files() => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : [];

    private string Foreign(string content, TimeSpan? writtenAgo = null, string name = ForeignName)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime - (writtenAgo ?? TimeSpan.Zero));
        return path;
    }

    private string Json(TimeSpan utcAgo, long startedMs) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            startedUtc = (clock.GetUtcNow().UtcDateTime - utcAgo).ToString("O", CultureInfo.InvariantCulture),
            startedMs,
        });

    private long NowMs => clock.GetTimestamp() / TimeSpan.TicksPerMillisecond;

    // --- The record ------------------------------------------------------------------------------------------------

    [Fact]
    public void Begin_WritesOneRecord_WithAVersionAndTwoTimesOnly_AndDisposeRemovesIt()
    {
        var record = processA.Begin();

        var path = Assert.Single(Files());
        Assert.True(PendingWrites.IsRecord(Path.GetFileName(path)));
        Assert.Matches(new Regex("^20261128T120000000-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-[0-9a-f]{32}[.]pending$"), Path.GetFileName(path));
        using (var json = JsonDocument.Parse(File.ReadAllText(path)))
        {
            Assert.Equal(["schemaVersion", "startedUtc", "startedMs"], json.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("2026-11-28T12:00:00.0000000Z", json.RootElement.GetProperty("startedUtc").GetString());
            Assert.Equal(NowMs, json.RootElement.GetProperty("startedMs").GetInt64());
        }

        record.Dispose();
        record.Dispose(); // idempotent
        Assert.Empty(Files());
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(ForeignName, true)]
    [InlineData("20261128T115900000-4242-0123456789ABCDEF0123456789ABCDEF.PENDING", true)]
    [InlineData("20261128T115900000-4242-01234567-89ab-cdef-0123-456789abcdef.pending", false)]
    [InlineData("." + ForeignName, false)]
    [InlineData(ForeignName + ".tmp", false)]
    [InlineData("notes.pending", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRecord_MatchesTheExactNameOnly(string? name, bool expected) => Assert.Equal(expected, PendingWrites.IsRecord(name!));

    [Fact]
    public void TheDefaultFolder_FollowsItsOwnOverride_ThenTheSettingsOverride_ThenTheSharedFolder()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".onenote-mcp", "pending-writes");

        Assert.Equal(local, PendingWrites.DefaultFolder(_ => null));
        Assert.Equal(local, PendingWrites.DefaultFolder(v => v == PendingWrites.DirectoryOverrideVariable ? "  " : null));
        Assert.Equal(@"D:\Scratch\p", PendingWrites.DefaultFolder(v => v == PendingWrites.DirectoryOverrideVariable ? @"D:\Scratch\p" : @"D:\Other\settings.json"));
        Assert.Equal(@"D:\Scratch\pending-writes", PendingWrites.DefaultFolder(v => v == SettingsStore.PathOverrideVariable ? @"D:\Scratch\settings.json" : null));
    }

    [Fact]
    public void TheAgeLimit_OutlivesTheLongestLockHold()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), PendingWrites.AgeLimit);
        Assert.True(PendingWrites.AgeLimit >= WritePipeline.PublishingDeadline + TimeSpan.FromSeconds(300));
    }

    // --- Who it blocks, and for how long ---------------------------------------------------------------------------

    [Fact]
    public void AnotherProcesssRecord_Blocks_UntilItsCallReturns_AndItsOwnProcessIgnoresIt()
    {
        var record = processA.Begin();

        Assert.Equal(PendingWrites.AgeLimit, processB.BlockedFor());
        Assert.Null(processA.BlockedFor());

        record.Dispose();
        Assert.Null(processB.BlockedFor());
    }

    [Fact]
    public void JustUnderTheLimit_Blocks_AndAtTheLimitItDoesnt_AndTheFileIsDeleted()
    {
        using var record = processA.Begin();

        clock.Advance(new TimeSpan(0, 14, 59));
        Assert.Equal(TimeSpan.FromSeconds(1), processB.BlockedFor());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(processB.BlockedFor());
        Assert.Empty(Files());
    }

    [Fact]
    public void AnExpiredRecordThatCantBeDeleted_IsIgnored()
    {
        var path = Foreign(Json(TimeSpan.FromMinutes(20), NowMs - 1_200_000));
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.Null(processB.BlockedFor());

        Assert.True(File.Exists(path));
        Assert.Empty(problems);
    }

    [Fact]
    public void TwoRecords_BlockUntilTheLastFreshOneAgesOutOrClears()
    {
        var first = processA.Begin();
        clock.Advance(TimeSpan.FromMinutes(10));
        var second = New().Begin();

        Assert.Equal(TimeSpan.FromMinutes(15), processB.BlockedFor());

        // The first has expired, the second is fresh.
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(TimeSpan.FromMinutes(9), processB.BlockedFor());
        Assert.Single(Files());

        second.Dispose();
        Assert.Null(processB.BlockedFor());
        first.Dispose(); // deleted by the check: harmless
        Assert.Empty(problems);
    }

    [Fact]
    public void AnEndedProcesssRecord_StillBlocks_UntilTheLimit()
    {
        // Never disposed, and its name's process ID is nobody's: no liveness check is an escape.
        Foreign(Json(TimeSpan.FromMinutes(5), NowMs - 300_000), name: "20261128T115500000-2147483647-0123456789abcdef0123456789abcdef.pending");

        Assert.Equal(TimeSpan.FromMinutes(10), processB.BlockedFor());
    }

    [Fact]
    public void TheClockSetBack_KeepsTheBlock_UntilTheMonotonicAgeIsTheLimit()
    {
        using var record = processA.Begin();
        clock.MoveUtc(TimeSpan.FromHours(-3));
        clock.Advance(TimeSpan.FromMinutes(14));

        Assert.Equal(TimeSpan.FromMinutes(1), processB.BlockedFor());

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(processB.BlockedFor());
    }

    [Fact]
    public void TheSmallerRemainingTimeOfTheTwoClocks_Counts()
    {
        using var record = processA.Begin();
        clock.Advance(TimeSpan.FromMinutes(2));
        clock.MoveUtc(TimeSpan.FromMinutes(8));

        Assert.Equal(TimeSpan.FromMinutes(5), processB.BlockedFor());

        // UTC alone at the limit ends it.
        clock.MoveUtc(TimeSpan.FromMinutes(5));
        Assert.Null(processB.BlockedFor());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3_600_000)]
    public void AMonotonicTimeLaterThanNow_DoesntBlock(long aheadMs)
    {
        // A restart since: the counter started again at boot.
        var path = Foreign(Json(TimeSpan.FromMinutes(1), NowMs + aheadMs));

        Assert.Null(processB.BlockedFor());
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void AbsurdMonotonicTimes_DontBlock_AndDontThrow(long startedMs)
    {
        Foreign(Json(TimeSpan.Zero, startedMs));

        Assert.Null(processB.BlockedFor());
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00.0000000Z", false)]
    [InlineData("9999-12-31T23:59:59.9999999Z", true)] // future: the monotonic age bounds it
    public void AbsurdUtcTimes_AreBoundedByTheMonotonicAge_AndDontThrow(string utc, bool blocks)
    {
        Foreign($"{{\"schemaVersion\":1,\"startedUtc\":\"{utc}\",\"startedMs\":{NowMs - 60_000}}}");

        Assert.Equal(blocks ? TimeSpan.FromMinutes(14) : null, processB.BlockedFor());
    }

    // --- Doubtful records ------------------------------------------------------------------------------------------

    public static readonly TheoryData<string> Unparseable = new()
    {
        string.Empty,
        "{",
        "not json",
        "[]",
        "null",
        "{}",
        "{\"schemaVersion\":2,\"startedUtc\":\"2026-11-28T11:00:00.0000000Z\",\"startedMs\":1}",
        "{\"schemaVersion\":\"1\",\"startedUtc\":\"2026-11-28T11:00:00.0000000Z\",\"startedMs\":1}",
        "{\"schemaVersion\":1,\"startedUtc\":\"2026-11-28T11:00:00.0000000\",\"startedMs\":1}",
        "{\"schemaVersion\":1,\"startedUtc\":\"yesterday\",\"startedMs\":1}",
        "{\"schemaVersion\":1,\"startedUtc\":\"" + '\\' + "ud800\",\"startedMs\":1}", // a lone surrogate
        "{\"schemaVersion\":1,\"startedUtc\":\"2026-11-28T11:00:00.0000000Z\",\"startedMs\":1e300}",
        "{\"schemaVersion\":1,\"startedUtc\":\"2026-11-28T11:00:00.0000000Z\"}",
        "{\"schemaVersion\":1,\"startedUtc\":\"2026-11-28T11:00:00.0000000Z\",\"startedMs\":1}" + new string(' ', 4096),
    };

    [Theory]
    [MemberData(nameof(Unparseable))]
    public void AnUnparseableRecord_BlocksUntil15MinutesAfterItsLastWrite_ThenIsDeleted(string content)
    {
        var path = Foreign(content, TimeSpan.FromMinutes(14));

        Assert.Equal(TimeSpan.FromMinutes(1), processB.BlockedFor());

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(processB.BlockedFor());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ALockedRecord_BlocksUntil15MinutesAfterItsLastWrite_AndNeverThrows()
    {
        var path = Foreign(Json(TimeSpan.Zero, NowMs), TimeSpan.FromMinutes(5));
        using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(TimeSpan.FromMinutes(10), processB.BlockedFor());

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(processB.BlockedFor());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void ACorruptRecordWithAFutureLastWrite_DoesntBlock_AndIsDeleted()
    {
        var path = Foreign("{", TimeSpan.FromMinutes(-1));

        Assert.Null(processB.BlockedFor());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ForeignFileNames_AreIgnored_AndNeverDeleted()
    {
        var stale = Foreign("{", TimeSpan.FromHours(1), "notes.txt");
        var fresh = Foreign("{", TimeSpan.Zero, "x-" + ForeignName);
        Directory.CreateDirectory(Path.Combine(Folder, ForeignName));

        Assert.Null(processB.BlockedFor());
        Assert.True(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(Directory.Exists(Path.Combine(Folder, ForeignName)));
    }

    [Fact]
    public void AMissingFolder_HasNoRecords_AndIsNoProblem()
    {
        Assert.Null(processB.BlockedFor());
        Assert.Empty(problems);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void AFolderThatCantBeListed_DoesntBlock_AndIsReported_WithoutItsPath()
    {
        File.WriteAllText(Folder, "a file, not a folder");

        Assert.Null(processB.BlockedFor());
        var problem = Assert.Single(problems);
        Assert.Contains("IOException", problem, StringComparison.Ordinal);
        Assert.DoesNotContain(temp.Path, problem, StringComparison.OrdinalIgnoreCase);

        // A report that throws is ignored.
        Assert.Null(new PendingWrites(Folder, clock, _ => throw new InvalidOperationException("log failed")).BlockedFor());
    }

    // --- Failing to write or delete --------------------------------------------------------------------------------

    [Fact]
    public void ARecordThatCantBeCreated_RefusesTheWrite_Internal_Retryable_WithoutAPath()
    {
        File.WriteAllText(Folder, "a file, not a folder");

        var ex = Assert.Throws<OneNoteException>(() => processA.Begin());

        Assert.Equal(ErrorCode.Internal, ex.Code);
        Assert.True(ex.Retryable);
        Assert.False(ex.OutcomeUnknown);
        Assert.Null(ex.InnerException); // Internal errors are logged in full (AD-13)
        Assert.DoesNotContain(temp.Path, ex.Message + ex.UserAction + string.Concat(problems), StringComparison.OrdinalIgnoreCase);
        Assert.Single(problems);
    }

    [Fact]
    public void AnOwnRecordThatCantBeDeleted_StaysOwn_IsReported_AndIsDeletedAtTheNextBegin()
    {
        using var inFlight = processA.Begin();
        var kept = Assert.Single(Files());
        var record = processA.Begin();
        var path = Assert.Single(Files(), f => f != kept);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            record.Dispose();

            Assert.True(File.Exists(path));
            Assert.Contains("IOException", Assert.Single(problems), StringComparison.Ordinal);
            Assert.DoesNotContain(temp.Path, problems[0], StringComparison.OrdinalIgnoreCase);
            Assert.Null(processA.BlockedFor());
            Assert.NotNull(processB.BlockedFor());
        }

        // Only the left-over goes: a record still in flight is kept.
        using var next = processA.Begin();
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(kept));
        Assert.Equal(2, Files().Length);
    }

    [Fact]
    public async Task AnOwnRecordThatCantBeDeleted_IsRetriedOnATimer_WithoutAnotherWrite_AndStopsBlocking()
    {
        using var owner = New();
        var record = owner.Begin();
        var path = Assert.Single(Files());
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            record.Dispose();
            Assert.NotNull(processB.BlockedFor());
        }

        // No further Begin, and the clock never moves: only the timed retry can free it. Wait for the file itself: while
        // something else holds it (a scanner), it can't be read, and then it can already read as not blocking although it
        // is still there; its real last-write time is later than this fake clock's, for one (backlog 70).
        Assert.True(await EventuallyAsync(() => !File.Exists(path)));
        Assert.Null(processB.BlockedFor());
        Assert.Single(problems); // the failure is reported once, not at each retry
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTimedRetry_StopsOnceDisposed_OrOnceTheRecordHasAgedOut(bool dispose)
    {
        var owner = new PendingWrites(Folder, clock, problems.Add) { LeftoverRetryDelay = TimeSpan.FromMilliseconds(20) };
        var record = owner.Begin();
        var path = Assert.Single(Files());
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            record.Dispose();
            if (dispose)
            {
                owner.Dispose(); // its last try is blocked too, and never throws
                owner.Dispose();
            }
            else
            {
                clock.Advance(PendingWrites.AgeLimit);
            }

            await Task.Delay(300, Ct);
        }

        await Task.Delay(300, Ct);
        Assert.True(File.Exists(path));
        owner.Dispose();
    }

    [Fact]
    public void Dispose_TriesTheLeftOverOnceMore_AndKeepsARecordInFlight_WhoseLateReturnStillDeletesIt()
    {
        var owner = new PendingWrites(Folder, clock, problems.Add) { LeftoverRetryDelay = TimeSpan.FromHours(1) };
        var inFlight = owner.Begin();
        var kept = Assert.Single(Files());
        var record = owner.Begin();
        var leftOver = Assert.Single(Files(), f => f != kept);
        using (new FileStream(leftOver, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            record.Dispose();
        }

        owner.Dispose();
        Assert.Equal([kept], Files());

        inFlight.Dispose();
        Assert.Empty(Files());
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50, Ct);
        }

        return condition();
    }

    // --- The pipelines ---------------------------------------------------------------------------------------------

    private WritePipeline Writes(FakeGateway gateway, WriteLock writeLock, PendingWrites? records, TimeSpan? deadline = null) =>
        new(writeLock, gateway, null, new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal")).Read, deadline: deadline, pendingWrites: records);

    private static AppStatePipeline AppStates(FakeGateway gateway, WriteLock writeLock, PendingWrites? records) =>
        new(gateway, writeLock: writeLock, pendingWrites: records);

    private static async Task<OneNoteException> RefusedAsync(Func<Task> call, WriteLock writeLock)
    {
        var busy = await Assert.ThrowsAsync<OneNoteException>(call);
        Assert.Equal(ErrorCode.ComBusy, busy.Code);
        Assert.True(busy.Retryable);
        Assert.False(busy.OutcomeUnknown);
        Assert.True(await AppStatePipelineTests.CanTakeAsync(writeLock));
        return busy;
    }

    [Fact]
    public async Task AWrite_WithAnotherProcesssRecord_IsComBusy_NothingReadOrSent_TheLockIsFree_AndGoesThroughAtTheLimit()
    {
        var writeLock = AppStatePipelineTests.TestLock();
        var gateway = new FakeGateway();
        using var record = processA.Begin();
        clock.Advance(new TimeSpan(0, 5, 30));
        var write = new ScriptedWrite();

        var busy = await RefusedAsync(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct), writeLock);

        Assert.Contains("Another OneNoteMcp server process (another session)", busy.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was read or written", busy.Message, StringComparison.Ordinal);
        Assert.Contains("at the latest in about 10 minutes", busy.UserAction, StringComparison.Ordinal); // 9 min 30 s, rounded up
        Assert.Contains("Re-read what that session was changing", busy.UserAction, StringComparison.Ordinal);
        Assert.Equal(["authorize"], write.Steps);
        Assert.Empty(gateway.Calls);

        clock.Advance(new TimeSpan(0, 9, 29));
        busy = await RefusedAsync(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct), writeLock);
        Assert.Contains("in about 1 minute.", busy.UserAction, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromSeconds(1));
        write.Steps.Clear();
        Assert.Equal("done", await Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct));
        Assert.Equal(["authorize", "read", "call"], write.Steps);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task AWrite_WithAnotherProcesssRecord_AndABoxUp_IsModalDialogOpen_Retryable_NothingReadOrSent()
    {
        // #340 (PR #353 review): the other process's write may be waiting on the box too; without a box, ComBusy as before.
        var writeLock = AppStatePipelineTests.TestLock();
        var gateway = new FakeGateway { ModalBox = true };
        using var record = processA.Begin();
        var write = new ScriptedWrite();

        var held = await Assert.ThrowsAsync<OneNoteException>(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct));

        Assert.Equal(ErrorCode.ModalDialogOpen, held.Code);
        Assert.True(held.Retryable);
        Assert.False(held.OutcomeUnknown);
        Assert.Equal(ModalBox.HeldBackUserAction, held.UserAction);
        Assert.Contains("Another OneNoteMcp server process (another session)", held.Message, StringComparison.Ordinal);
        Assert.Contains("a box is open in OneNote that it may be waiting on, so nothing was read or written", held.Message, StringComparison.Ordinal);
        Assert.Equal(["authorize"], write.Steps);
        Assert.Empty(gateway.Calls);
        Assert.True(await AppStatePipelineTests.CanTakeAsync(writeLock));

        gateway.ModalBox = false;
        Assert.Equal(ErrorCode.ComBusy, (await RefusedAsync(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct), writeLock)).Code);
    }

    [Fact]
    public async Task AWrite_GoesThrough_OnceTheOtherProcesssCallReturns_AndWithItsOwnRecord()
    {
        var writeLock = AppStatePipelineTests.TestLock();
        var gateway = new FakeGateway();
        var record = processA.Begin();

        Assert.Equal("done", await Writes(gateway, writeLock, processA).RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct));
        await RefusedAsync(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct), writeLock);

        record.Dispose();
        Assert.Equal("done", await Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct));
    }

    [Fact]
    public async Task AProcessThatEndedMidWrite_LeavesItsMutexAbandoned_AndItsRecordStillBlocks()
    {
        var held = new List<WriteLockHeld>();
        var writeLock = new WriteLock(AppStatePipelineTests.TestLock().Name, held.Add);
        using var keepAlive = new Mutex(initiallyOwned: false, writeLock.Name);
        var ended = new Thread(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, writeLock.Name);
            mutex.WaitOne();
            _ = New().Begin(); // its instance and its thread are gone; the record stays
        });
        ended.Start();
        ended.Join();

        // The abandoned mutex counts as acquired; the record is what refuses the write.
        var write = new ScriptedWrite();
        await RefusedAsync(() => Writes(new FakeGateway(), writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct), writeLock);
        Assert.True(held[0].Abandoned);
        Assert.Equal(["authorize"], write.Steps);

        clock.Advance(PendingWrites.AgeLimit);
        Assert.Equal("done", await Writes(new FakeGateway(), writeLock, processB).RunAsync(new ToolCallContext("c"), write, Ct));
    }

    [Fact]
    public async Task AWriteStillInComAfterItsDeadline_IsStillSeen_OnceItsLockIsReleased()
    {
        // A's write is still in COM at its deadline: its pipeline releases the lock in the background, and its record stays.
        var writeLock = AppStatePipelineTests.TestLock();
        var gatewayA = new FakeGateway();
        IDisposable? record = null;
        var hung = new ScriptedWrite
        {
            OnCall = () =>
            {
                record = processA.Begin();
                gatewayA.AbandonedWrites = new TaskCompletionSource();
                throw new OneNoteException(ErrorCode.Timeout, "m");
            },
        };
        var pipelineA = Writes(gatewayA, writeLock, processA, TimeSpan.FromMilliseconds(500));
        Assert.True((await Assert.ThrowsAsync<OneNoteException>(() => pipelineA.RunAsync(new ToolCallContext("a"), hung, Ct))).OutcomeUnknown);

        await RefusedAsync(() => Writes(new FakeGateway(), writeLock, processB).RunAsync(new ToolCallContext("b"), new ScriptedWrite(), Ct), writeLock);

        record!.Dispose();
        Assert.Equal("done", await Writes(new FakeGateway(), writeLock, processB).RunAsync(new ToolCallContext("b"), new ScriptedWrite(), Ct));
    }

    [Fact]
    public async Task TheOwnGatewaysCheck_ComesFirst_WithItsOwnMessage()
    {
        using var record = processA.Begin();
        var writeLock = AppStatePipelineTests.TestLock();
        var gateway = new FakeGateway { AbandonedWrites = new TaskCompletionSource() };

        var busy = await RefusedAsync(() => Writes(gateway, writeLock, processB).RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct), writeLock);

        Assert.Equal("An earlier write that OneNote may still be making hasn't finished, so nothing was read or written.", busy.Message);
        Assert.Null(busy.UserAction);
    }

    [Fact]
    public async Task ALockTakingAppStateCall_WithAnotherProcesssRecord_IsComBusy_NothingReadOrSent_TheLockIsFree()
    {
        using var record = processA.Begin();
        var writeLock = AppStatePipelineTests.TestLock();
        var call = new ScriptedAppState(takesLock: true);

        var busy = await RefusedAsync(() => AppStates(new FakeGateway(), writeLock, processB).RunAsync(call, Ct, "c"), writeLock);

        Assert.Contains("nothing was read or sent to OneNote", busy.Message, StringComparison.Ordinal);
        Assert.Equal(["validate"], call.Steps);

        clock.Advance(PendingWrites.AgeLimit);
        Assert.True(await AppStates(new FakeGateway(), writeLock, processB).RunAsync(call, Ct, "c"));
    }

    [Fact]
    public async Task ALockFreeAppStateCall_GoesThrough_WithAnotherProcesssRecord()
    {
        using var record = processA.Begin();
        var call = new ScriptedAppState(takesLock: false);

        Assert.True(await AppStates(new FakeGateway(), AppStatePipelineTests.TestLock(), processB).RunAsync(call, Ct, "c"));
        Assert.Equal(["validate", "read", "call"], call.Steps);
    }

    [Fact]
    public async Task TheServer_SharesOneInstance_BetweenTheGatewayAndBothPipelines()
    {
        var writeLock = AppStatePipelineTests.TestLock();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOneNoteMcp();
        services.AddSingleton(processB);
        services.AddSingleton(writeLock);

        // The real gateway is built, never called; the pipelines get a fake one.
        using (var real = services.BuildServiceProvider())
        {
            var field = typeof(OneNoteMcp.Com.ComGateway).GetField("pendingWrites", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.Same(processB, field.GetValue(real.GetRequiredService<IOneNoteGateway>()));
        }

        services.AddSingleton<IOneNoteGateway>(new FakeGateway());
        using var provider = services.BuildServiceProvider();
        using var record = processA.Begin();

        await RefusedAsync(() => provider.GetRequiredService<WritePipeline>().RunAsync(new ToolCallContext("c"), new ScriptedWrite(), Ct), writeLock);
        await RefusedAsync(() => provider.GetRequiredService<AppStatePipeline>().RunAsync(new ScriptedAppState(takesLock: true), Ct, "c"), writeLock);
    }

    private sealed class ScriptedWrite : WriteOperation<string>
    {
        public List<string> Steps { get; } = [];

        public Action? OnCall { get; init; }

        public override OperationClass Class => OperationClass.Create;

        public override Task AuthorizeAsync(CancellationToken ct)
        {
            Steps.Add("authorize");
            return Task.CompletedTask;
        }

        public override Task ReadAsync(CancellationToken ct)
        {
            Steps.Add("read");
            return Task.CompletedTask;
        }

        public override void Validate()
        {
        }

        public override Task<string> CallAsync(CancellationToken ct)
        {
            Steps.Add("call");
            OnCall?.Invoke();
            return Task.FromResult("done");
        }
    }

    private sealed class ScriptedAppState(bool takesLock) : AppStateOperation<bool>
    {
        public List<string> Steps { get; } = [];

        public override bool ChangesState => true;

        public override bool TakesWriteLock => takesLock;

        public override void Validate() => Steps.Add("validate");

        public override Task ReadAsync(CancellationToken ct)
        {
            Steps.Add("read");
            return Task.CompletedTask;
        }

        public override Task<bool> CallAsync(CancellationToken ct)
        {
            Steps.Add("call");
            return Task.FromResult(true);
        }
    }
}
