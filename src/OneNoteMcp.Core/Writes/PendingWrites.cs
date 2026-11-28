using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// AD-18's pending-write records (backlog 31): what makes an abandoned write visible to every server process. The gateway
/// begins one just before it sends a write to OneNote and disposes it when that call returns, with a result or an error. A
/// timeout, a cancel or the process ending removes nothing. A pipeline holding the write lock asks <see cref="BlockedFor"/>
/// whether another instance's record is still fresh.
/// <para>A record is <c>{startedUtc:yyyyMMddTHHmmssfff}-{pid}-{guid:N}.pending</c>, holding a schema version, a UTC time and
/// a monotonic time only (AD-13). <see cref="AgeLimit"/> is its only escape besides its call returning (Phill, 2026-11-28).
/// Age is measured on both clocks, and whichever reaches the limit first ends it. A record that can't be read or parsed
/// counts from its file's last-write time: doubt blocks inside the limit and never past it.</para>
/// <para>An own record whose delete failed is retried on a timer until it is gone or has aged out, and by the next
/// <see cref="Begin"/>. Dispose ends the timer after one last try; a record whose call hasn't returned stays, and its
/// late return still deletes it.</para>
/// </summary>
public sealed partial class PendingWrites : IDisposable
{
    /// <summary>How long a record blocks other processes' writes, from its writing. Fixed, not a setting (Phill, 2026-11-28).</summary>
    public static readonly TimeSpan AgeLimit = TimeSpan.FromMinutes(15);

    /// <summary>Test-only override of the folder (Conventions: env vars only for test overrides of paths).</summary>
    public const string DirectoryOverrideVariable = "ONENOTE_MCP_PENDING_WRITES_DIR";

    /// <summary>The folder's name beside the journal's default.</summary>
    public const string FolderName = "pending-writes";

    private const int SchemaVersion = 1;
    private const int MaxBytes = 4096;
    private const int DeleteAttempts = 4;

    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(25);

    private readonly string folder;
    private readonly TimeProvider clock;
    private readonly Action<string>? onProblem;
    private readonly Lock gate = new();

    // Guarded by gate. Own: every record of this instance that may be on disk, in flight or left over. Leftovers: those whose
    // call has returned (or whose creation failed) and that couldn't be deleted.
    private readonly HashSet<string> own = new(StringComparer.OrdinalIgnoreCase);
    // Each leftover's value is when it became one: past AgeLimit it blocks nobody, so retrying stops.
    private readonly Dictionary<string, long> leftovers = new(StringComparer.OrdinalIgnoreCase);
    private ITimer? retryTimer;
    private bool disposed;

    /// <param name="folder">The records' folder, <see cref="DefaultFolder"/> in the server; made by the first record.</param>
    /// <param name="clock">The clock the records' UTC and monotonic times come from.</param>
    /// <param name="onProblem">Told of each file problem, as a fixed text and an exception type name, never a path (AD-13); an exception from it is ignored.</param>
    public PendingWrites(string folder, TimeProvider? clock = null, Action<string>? onProblem = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        this.folder = folder;
        this.clock = clock ?? TimeProvider.System;
        this.onProblem = onProblem;
    }

    /// <summary>How long after a failed delete, and between retries, the next timed retry runs. Shorter in tests.</summary>
    internal TimeSpan LeftoverRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The records' folder: <see cref="DirectoryOverrideVariable"/> when set; else a <c>pending-writes</c> folder beside the
    /// file <see cref="SettingsStore.PathOverrideVariable"/> names, when that is set; else
    /// <c>%LOCALAPPDATA%\OneNoteMcp\pending-writes</c>. The same rule as the journal's default folder.
    /// </summary>
    public static string DefaultFolder(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        var pending = getEnvironmentVariable(DirectoryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(pending))
        {
            return Path.GetFullPath(pending);
        }

        var settings = getEnvironmentVariable(SettingsStore.PathOverrideVariable);
        if (!string.IsNullOrWhiteSpace(settings)
            && Path.GetDirectoryName(Path.GetFullPath(settings)) is { Length: > 0 } settingsFolder)
        {
            return Path.Combine(settingsFolder, FolderName);
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneNoteMcp", FolderName);
    }

    /// <summary>True when <paramref name="fileName"/> (a name, not a path) is a record's.</summary>
    public static bool IsRecord(string fileName) => RecordPattern().IsMatch(fileName ?? string.Empty);

    /// <summary>
    /// Records a write that is about to be sent. Dispose the result when its call has returned; that never throws. When the
    /// record can't be created the write must not be sent: <see cref="ErrorCode.Internal"/>, retryable.
    /// </summary>
    public IDisposable Begin()
    {
        RetryLeftovers();

        string? name = null;
        var created = false;
        try
        {
            Directory.CreateDirectory(folder);
            var startedUtc = clock.GetUtcNow().UtcDateTime;
            name = string.Create(
                CultureInfo.InvariantCulture,
                $"{startedUtc:yyyyMMdd'T'HHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}.pending");
            var json = string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"schemaVersion\":{SchemaVersion},\"startedUtc\":\"{startedUtc:O}\",\"startedMs\":{NowMs()}}}");

            // Before the file exists, so this instance never sees its own record as another's.
            lock (gate)
            {
                own.Add(name);
            }

            // No temp file: a half-written record is a fresh one that doesn't parse, which blocks, as it should.
            using var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
            created = true;
            stream.Write(Encoding.UTF8.GetBytes(json));
            stream.Flush();
        }
#pragma warning disable CA1031 // Any failure to record the write refuses it (AD-18: fail closed).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Report("A pending-write record couldn't be created, so a write wasn't sent", ex);
            if (name is not null)
            {
                if (created)
                {
                    Remove(name);
                }
                else
                {
                    Forget(name);
                }
            }

            // No path and no inner exception: Internal errors are logged in full, and paths never reach the log (AD-13).
            throw new OneNoteException(
                ErrorCode.Internal,
                $"The write wasn't sent to OneNote: its record couldn't be created in OneNoteMcp's pending-writes folder ({ex.GetType().Name}).",
                userAction: "Check that the user can write to OneNoteMcp's pending-writes folder and that the disk has free space, then retry.",
                retryable: true);
        }

        return new Pending(this, name);
    }

    /// <summary>
    /// How long until the last fresh record of another instance ages out, or null when there is none. Stale records of others
    /// are deleted on the way. Never throws: a folder that can't be listed doesn't block, and is reported.
    /// </summary>
    public TimeSpan? BlockedFor()
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(folder);
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
#pragma warning disable CA1031 // The check never fails a call (AD-18).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Report("The pending-write records couldn't be listed, so none of them counted", ex);
            return null;
        }

        TimeSpan? longest = null;
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            if (IsRecord(name) && !IsOwn(name) && Remaining(path) is { } left && (longest is null || left > longest))
            {
                longest = left;
            }
        }

        return longest;
    }

    /// <summary>What is left of another instance's record, or null when it doesn't block; a stale one is deleted.</summary>
    private TimeSpan? Remaining(string path)
    {
        Record? record = null;
        try
        {
            record = Parse(Read(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Its call returned meanwhile.
            return null;
        }
#pragma warning disable CA1031 // Unreadable counts from its last-write time, below.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // The clock is read after the file, so a record written meanwhile is never taken for a future one.
        TimeSpan? left;
        if (record is not null)
        {
            left = Remaining(record);
        }
        else if (LastWriteUtc(path) is { } written)
        {
            var age = clock.GetUtcNow().UtcDateTime - written;
            left = age >= TimeSpan.Zero && age < AgeLimit ? AgeLimit - age : null;
        }
        else
        {
            // Gone, or undatable: it can't be aged, so it doesn't block.
            return null;
        }

        if (left is null)
        {
            TryDelete(path, attempts: 1);
        }

        return left;
    }

    private TimeSpan? Remaining(Record record)
    {
        // As doubles: a garbage start can't overflow, and real values are exact. A start later than now is from before a
        // restart (the counter starts again at boot), or garbage.
        var monotonicMs = (double)NowMs() - record.StartedMs;
        if (monotonicMs < 0 || monotonicMs >= AgeLimit.TotalMilliseconds)
        {
            return null;
        }

        // Negative when the clock was set back since: the monotonic age then decides.
        var utcAge = clock.GetUtcNow().UtcDateTime - record.StartedUtc;
        if (utcAge >= AgeLimit)
        {
            return null;
        }

        var left = AgeLimit - TimeSpan.FromMilliseconds(monotonicMs);
        return utcAge > TimeSpan.Zero && AgeLimit - utcAge < left ? AgeLimit - utcAge : left;
    }

    private static byte[]? Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length > MaxBytes ? null : buffer[..length];
    }

    /// <summary>The record, or null for anything that isn't a version 1 record; may throw on malformed JSON.</summary>
    private static Record? Parse(byte[]? content)
    {
        if (content is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(content);
        var root = json.RootElement;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out var number) && number == SchemaVersion
            && root.TryGetProperty("startedUtc", out var utc) && utc.ValueKind == JsonValueKind.String
            && DateTime.TryParseExact(utc.GetString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startedUtc)
            && startedUtc.Kind == DateTimeKind.Utc
            && root.TryGetProperty("startedMs", out var ms) && ms.ValueKind == JsonValueKind.Number
            && ms.TryGetInt64(out var startedMs)
            ? new Record(startedUtc, startedMs)
            : null;
    }

    private static DateTime? LastWriteUtc(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTimeUtc : null;
        }
#pragma warning disable CA1031 // Undatable: the caller doesn't block on it.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>The monotonic time in whole ms: one counter for every process on the machine, restarted at boot.</summary>
    private long NowMs() => (long)(clock.GetTimestamp() * 1000.0 / clock.TimestampFrequency);

    private bool IsOwn(string name)
    {
        lock (gate)
        {
            return own.Contains(name);
        }
    }

    private void Forget(string name)
    {
        lock (gate)
        {
            own.Remove(name);
            leftovers.Remove(name);
        }
    }

    /// <summary>Deletes an own record, or reports it and keeps it for the timed retry and the next <see cref="Begin"/>.</summary>
    private void Remove(string name)
    {
        if (TryDelete(Path.Combine(folder, name), DeleteAttempts) is { } failure)
        {
            lock (gate)
            {
                leftovers.TryAdd(name, clock.GetTimestamp());
                ScheduleRetry();
            }

            Report("A pending-write record couldn't be deleted, so other OneNoteMcp processes may refuse writes until it ages out", failure);
        }
        else
        {
            Forget(name);
        }
    }

    private void RetryLeftovers()
    {
        string[] names;
        lock (gate)
        {
            names = [.. leftovers.Keys];
        }

        foreach (var name in names)
        {
            if (TryDelete(Path.Combine(folder, name), attempts: 1) is null)
            {
                Forget(name);
            }
        }
    }

    /// <summary>The timed retry: once more, then again later while any leftover could still block another process.</summary>
    private void OnRetry()
    {
        try
        {
            RetryLeftovers();
            lock (gate)
            {
                foreach (var name in leftovers.Where(l => clock.GetElapsedTime(l.Value) >= AgeLimit).Select(l => l.Key).ToList())
                {
                    // Aged out: it blocks nobody now, and another instance's check deletes it.
                    leftovers.Remove(name);
                }

                if (leftovers.Count > 0)
                {
                    ScheduleRetry();
                }
            }
        }
#pragma warning disable CA1031 // On a timer thread: nothing may escape. The next Begin retries what is left.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Sets the one-shot retry timer. Called under <see cref="gate"/>; never throws.</summary>
    private void ScheduleRetry()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            retryTimer ??= clock.CreateTimer(static state => ((PendingWrites)state!).OnRetry(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            retryTimer.Change(LeftoverRetryDelay, Timeout.InfiniteTimeSpan);
        }
#pragma warning disable CA1031 // A retry that can't be set never fails a call: the next Begin retries.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Ends the timed retry, after one last try at what is left. Records in flight are kept.</summary>
    public void Dispose()
    {
        ITimer? timer;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            timer = retryTimer;
            retryTimer = null;
        }

        timer?.Dispose();
        RetryLeftovers();
    }

    /// <summary>Deletes a file; null when it is gone, else why it isn't.</summary>
    private static Exception? TryDelete(string path, int attempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
#pragma warning disable CA1031 // A failed delete never fails a call.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                if (attempt >= attempts)
                {
                    return ex;
                }
            }

            Thread.Sleep(DeleteRetryDelay);
        }
    }

    private void Report(string what, Exception ex)
    {
        try
        {
            onProblem?.Invoke($"{what} ({ex.GetType().Name}).");
        }
#pragma warning disable CA1031 // The report is for the log only.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private sealed record Record(DateTime StartedUtc, long StartedMs);

    private sealed class Pending(PendingWrites owner, string name) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Remove(name);
            }
        }
    }

    /// <summary>A record's name: a timestamp, a process ID and a GUID (32 hex digits).</summary>
    [GeneratedRegex(@"^\d{8}T\d{9}-\d+-[0-9a-f]{32}\.pending$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecordPattern();
}
