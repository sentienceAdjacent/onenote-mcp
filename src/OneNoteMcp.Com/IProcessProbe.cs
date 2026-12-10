using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace OneNoteMcp.Com;

/// <summary>
/// Tells the gateway whether OneNote desktop is running, so it never activates OneNote silently, and whether it
/// runs at this process's integrity level, so COM is never called across a mismatch (AD-3).
/// </summary>
public interface IProcessProbe
{
    /// <summary>
    /// The check before connecting (activation, or a reconnect): true when an <c>ONENOTE.EXE</c> runs in this session
    /// that Windows Error Reporting isn't handling. A crashed one stays listed while WER dumps it; activating COM against
    /// it would start a hidden <c>-Embedding</c> copy (AD-3). A WER process whose command line can't be read might be
    /// handling any of them, so then none counts (fail safe).
    /// </summary>
    bool IsOneNoteRunning();

    /// <summary>
    /// The per-call check while a COM reference is live: true unless every <c>ONENOTE.EXE</c> has gone or is the
    /// target of a WER process whose command line names it (a real crash). A WER process whose command line can't be
    /// read doesn't count here (Phill, 2.7 Q3): it can't be tied to OneNote, and a working connection keeps going.
    /// </summary>
    bool IsOneNoteStillRunning() => IsOneNoteRunning();

    /// <summary>True when an <c>ONENOTE.EXE</c> in this session counts as crashing (see <see cref="IsOneNoteRunning"/>).</summary>
    bool IsOneNoteCrashing() => false;

    /// <summary>
    /// True when an <c>ONENOTE.EXE</c> in this session has an open window: a visible top-level window it owns, minimised
    /// or not (<see cref="Process.MainWindowHandle"/>). One without (closing, still starting, or started for COM with
    /// <c>-Embedding</c>) doesn't count as running unless <c>allowSilentActivation</c> is on (AD-3, backlog 3). Fails open:
    /// a window that can't be read counts as open, and so does every OneNote when this process can see no top-level
    /// windows at all (another desktop or window station). Never touches COM. The default keeps a probe that doesn't
    /// look at windows on the old behaviour.
    /// </summary>
    bool HasOneNoteWindow() => true;

    /// <summary>
    /// Whether an <c>ONENOTE.EXE</c> in this session is showing a modal box (#340, AD-3): a visible top-level window owned by
    /// a visible, disabled top-level window of the same process. True or false; null when it can't tell. Never reads a
    /// window's text, never changes a window, never touches COM, never throws. The default can't tell.
    /// </summary>
    bool? IsOneNoteShowingModalBox() => null;

    /// <summary>Compares this process's integrity level with every <c>ONENOTE.EXE</c> in this session. Never touches COM.</summary>
    IntegrityReport CheckIntegrity();
}

/// <summary>One <c>ONENOTE.EXE</c>'s integrity level: the mandatory-label RID, or null when its token can't be read.</summary>
public sealed record OneNoteIntegrity(int ProcessId, int? Level);

/// <summary>
/// The result of an integrity check. A level that can't be read counts as a mismatch: the only known cause is OneNote
/// running higher, and calling COM then hangs for 30–57 s (spike row "Probe elevated"). No OneNote at all is a match:
/// there is nothing to cross.
/// </summary>
public sealed record IntegrityReport(int? ServerLevel, IReadOnlyList<OneNoteIntegrity> OneNote)
{
    public bool Matches => ServerLevel is { } server && OneNote.All(o => o.Level == server);

    /// <summary><c>server=Medium onenote=[1234:High]</c>: levels and process IDs only.</summary>
    public string Describe() =>
        $"server={LevelName(ServerLevel)} onenote=[{string.Join(",", OneNote.Select(o => $"{o.ProcessId.ToString(CultureInfo.InvariantCulture)}:{LevelName(o.Level)}"))}]";

    /// <summary>The well-known name of a mandatory-label RID, else its hex.</summary>
    public static string LevelName(int? rid) => rid switch
    {
        null => "unreadable",
        0x0000 => "Untrusted",
        0x1000 => "Low",
        0x2000 => "Medium",
        0x2100 => "MediumPlus",
        0x3000 => "High",
        0x4000 => "System",
        { } other => "0x" + other.ToString("X4", CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// Looks for an <c>ONENOTE.EXE</c> process in the current Windows session only. Another user's OneNote
/// (in another session) doesn't count, because COM activation from here would start a new one in ours.
/// </summary>
public sealed class ProcessProbe : IProcessProbe
{
    private static readonly string[] WerProcessNames = ["WerFault", "WerFaultSecure"];

    public bool IsOneNoteRunning()
    {
        var oneNote = SessionProcessIds("ONENOTE");
        return oneNote.Count > 0 && Running(oneNote, WerCommandLines(), connecting: true).Count > 0;
    }

    public bool IsOneNoteStillRunning()
    {
        var oneNote = SessionProcessIds("ONENOTE");
        return oneNote.Count > 0 && Running(oneNote, WerCommandLines(), connecting: false).Count > 0;
    }

    public bool IsOneNoteCrashing()
    {
        var oneNote = SessionProcessIds("ONENOTE");
        return oneNote.Count > 0 && Running(oneNote, WerCommandLines(), connecting: true).Count < oneNote.Count;
    }

    /// <summary>
    /// The <c>ONENOTE.EXE</c> IDs that count as running: those no WER process targets. A WER process whose command line
    /// couldn't be read (null) might target any of them: when <paramref name="connecting"/>, none then counts (fail
    /// safe: never start a hidden copy); for a live reference's per-call check it is ignored (Phill, 2.7 Q3).
    /// </summary>
    internal static IReadOnlyList<int> Running(IReadOnlyList<int> oneNote, IReadOnlyList<string?> werCommandLines, bool connecting)
    {
        ArgumentNullException.ThrowIfNull(oneNote);
        ArgumentNullException.ThrowIfNull(werCommandLines);
        if (connecting && werCommandLines.Any(line => line is null))
        {
            return [];
        }

        var crashing = werCommandLines.Select(WerFaultTarget).OfType<int>().ToHashSet();
        return [.. oneNote.Where(pid => !crashing.Contains(pid))];
    }

    /// <summary>
    /// The process ID a <c>WerFault.exe</c> command line reports on: the value after <c>-p</c> or <c>/p</c>, any case
    /// (<c>WerFault.exe -u -p 1234 -s 568</c>). Null when there is none.
    /// </summary>
    internal static int? WerFaultTarget(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var tokens = commandLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            if ((tokens[i].Equals("-p", StringComparison.OrdinalIgnoreCase) || tokens[i].Equals("/p", StringComparison.OrdinalIgnoreCase))
                && int.TryParse(tokens[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                return pid;
            }
        }

        return null;
    }

    public bool HasOneNoteWindow() => AnyWithWindow(SessionProcessIds("ONENOTE"), HasMainWindow, CanSeeAnyWindow);

    /// <summary>
    /// Whether any of <paramref name="processIds"/> has an open window. Each doubt counts as open, so it never refuses a
    /// normally open OneNote: <paramref name="hasWindow"/> returning null (unreadable), and, when no OneNote shows a window,
    /// <paramref name="canSeeWindows"/> returning false. A server on another desktop or window station sees no top-level
    /// windows at all, so there "no window" can't be told apart from "can't see" (Fable F4, Phill 2026-11-16).
    /// </summary>
    internal static bool AnyWithWindow(IEnumerable<int> processIds, Func<int, bool?> hasWindow, Func<bool> canSeeWindows)
    {
        ArgumentNullException.ThrowIfNull(processIds);
        ArgumentNullException.ThrowIfNull(hasWindow);
        ArgumentNullException.ThrowIfNull(canSeeWindows);
        var any = false;
        foreach (var pid in processIds)
        {
            any = true;
            if (hasWindow(pid) ?? true)
            {
                return true;
            }
        }

        return any && !canSeeWindows();
    }

    public bool? IsOneNoteShowingModalBox()
    {
        try
        {
            var oneNote = SessionProcessIds("ONENOTE");
            if (oneNote.Count == 0)
            {
                return false;
            }

            var windows = OneNoteWindowFacts(oneNote);
            return windows.Count == 0 && !CanSeeAnyWindow() ? null : HasModalBox(windows);
        }
#pragma warning disable CA1031 // A doubt is "can't tell": the caller then keeps its old answer.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>One top-level window's facts for the modal-box check (#340): no text, no class name.</summary>
    internal readonly record struct WindowFacts(IntPtr Handle, int ProcessId, bool Visible, bool Enabled, IntPtr Owner);

    /// <summary>
    /// True when a visible window is owned by a visible, disabled window of the same process: Windows disables a modal
    /// box's owner while the box is up. An owner that isn't visible, or that belongs to another process, doesn't count
    /// (Fable F6), and nor does an enabled owner (a box that isn't modal to it).
    /// </summary>
    internal static bool HasModalBox(IReadOnlyList<WindowFacts> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var byHandle = new Dictionary<IntPtr, WindowFacts>();
        foreach (var window in windows)
        {
            byHandle.TryAdd(window.Handle, window);
        }

        foreach (var window in windows)
        {
            if (window.Visible && window.Owner != IntPtr.Zero && byHandle.TryGetValue(window.Owner, out var owner)
                && owner.ProcessId == window.ProcessId && owner.Visible && !owner.Enabled)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The top-level windows on this thread's desktop that belong to <paramref name="processIds"/>.</summary>
    internal static List<WindowFacts> OneNoteWindowFacts(IReadOnlyCollection<int> processIds)
    {
        ArgumentNullException.ThrowIfNull(processIds);
        var wanted = processIds.ToHashSet();
        var found = new List<WindowFacts>();
        NativeMethods.EnumWindowsProc collect = (hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (wanted.Contains((int)pid))
            {
                found.Add(new WindowFacts(
                    hwnd,
                    (int)pid,
                    NativeMethods.IsWindowVisible(hwnd),
                    NativeMethods.IsWindowEnabled(hwnd),
                    NativeMethods.GetWindow(hwnd, NativeMethods.GwOwner)));
            }

            return true;
        };
        NativeMethods.EnumWindows(collect, IntPtr.Zero);
        GC.KeepAlive(collect);
        return found;
    }

    /// <summary>
    /// The modal-box check's facts as one line, for a live probe's record (#340): counts only, no handles, text or names.
    /// </summary>
    internal static string DescribeOneNoteWindows()
    {
        var windows = OneNoteWindowFacts(SessionProcessIds("ONENOTE"));
        var visible = windows.Count(w => w.Visible);
        var disabled = windows.Count(w => w.Visible && !w.Enabled);
        var owned = windows.Count(w => w.Visible && w.Owner != IntPtr.Zero);
        return string.Create(CultureInfo.InvariantCulture, $"windows={windows.Count} visible={visible} visibleDisabled={disabled} visibleOwned={owned} modalBox={HasModalBox(windows)}");
    }

    /// <summary>True when <c>EnumWindows</c> finds at least one top-level window, visible or not, on this thread's desktop.</summary>
    internal static bool CanSeeAnyWindow()
    {
        var found = false;
        NativeMethods.EnumWindowsProc stopAtFirst = (_, _) =>
        {
            found = true;
            return false; // stop enumerating
        };
        NativeMethods.EnumWindows(stopAtFirst, IntPtr.Zero);
        GC.KeepAlive(stopAtFirst);
        return found;
    }

    /// <summary>
    /// <see cref="Process.MainWindowHandle"/> of a fresh <see cref="Process"/>: the first top-level window of the process
    /// that has no owner and is visible (<c>IsWindowVisible</c>, which a minimised window is). Null when it can't be read;
    /// false for a process that has gone.
    /// </summary>
    internal static bool? HasMainWindow(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.MainWindowHandle != IntPtr.Zero;
        }
        catch (ArgumentException)
        {
            return false; // exited between listing and looking
        }
        catch (InvalidOperationException)
        {
            return false; // exited between listing and looking
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    public IntegrityReport CheckIntegrity()
    {
        int? server;
        using (var current = Process.GetCurrentProcess())
        {
            server = IntegrityLevel(current.Id);
        }

        return BuildReport(server, SessionProcessIds("ONENOTE"), IntegrityLevel, ProcessExists);
    }

    /// <summary>
    /// Builds the report. An unreadable level counts only while its process still exists: an <c>ONENOTE.EXE</c> that
    /// exited between listing and opening is skipped, so a closing OneNote reads as not running, not as a mismatch.
    /// </summary>
    internal static IntegrityReport BuildReport(int? server, IEnumerable<int> processIds, Func<int, int?> level, Func<int, bool> exists)
    {
        var oneNote = new List<OneNoteIntegrity>();
        foreach (var pid in processIds)
        {
            var rid = level(pid);
            if (rid is null && !exists(pid))
            {
                continue;
            }

            oneNote.Add(new OneNoteIntegrity(pid, rid));
        }

        return new IntegrityReport(server, oneNote.AsReadOnly());
    }

    /// <summary>False only when the process is gone. Access denied (an elevated OneNote) counts as existing.</summary>
    private static bool ProcessExists(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// The command line of every WER process (<c>WerFault.exe</c>, <c>WerFaultSecure.exe</c>) in this session; null for
    /// one that couldn't be read. Empty when none runs.
    /// </summary>
    private static List<string?> WerCommandLines()
    {
        var lines = new List<string?>();
        foreach (var name in WerProcessNames)
        {
            foreach (var pid in SessionProcessIds(name))
            {
                if (CommandLine(pid) is { } line)
                {
                    lines.Add(line);
                }
                else if (ProcessExists(pid))
                {
                    // Unreadable while it still runs: it might be handling OneNote.
                    lines.Add(null);
                }
            }
        }

        return lines;
    }

    /// <summary>The process's command line (<c>ProcessCommandLineInformation</c>), or null when it can't be read.</summary>
    private static string? CommandLine(int processId)
    {
        using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid)
        {
            return null;
        }

        NativeMethods.NtQueryInformationProcess(process, NativeMethods.ProcessCommandLineInformation, IntPtr.Zero, 0, out var size);
        if (size <= 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NativeMethods.NtQueryInformationProcess(process, NativeMethods.ProcessCommandLineInformation, buffer, size, out _) != 0)
            {
                return null;
            }

            // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer }, the text following it in the buffer.
            var length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static List<int> SessionProcessIds(string processName)
    {
        int sessionId;
        using (var current = Process.GetCurrentProcess())
        {
            sessionId = current.SessionId;
        }

        var ids = new List<int>();
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == sessionId)
                    {
                        ids.Add(process.Id);
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process exited while we looked.
                }
            }
        }

        return ids;
    }

    /// <summary>The token's mandatory-label RID, or null when the process or its token can't be opened.</summary>
    private static int? IntegrityLevel(int processId)
    {
        using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid)
        {
            return null;
        }

        if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out var token))
        {
            return null;
        }

        using (token)
        {
            NativeMethods.GetTokenInformation(token, NativeMethods.TokenIntegrityLevel, IntPtr.Zero, 0, out var size);
            if (size == 0)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenIntegrityLevel, buffer, size, out _))
                {
                    return null;
                }

                // TOKEN_MANDATORY_LABEL { SID_AND_ATTRIBUTES Label }: the first field is the label SID pointer.
                var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
                var value = sid.Value; // S-1-16-<rid>
                var rid = value[(value.LastIndexOf('-') + 1)..];
                return int.TryParse(rid, NumberStyles.None, CultureInfo.InvariantCulture, out var level) ? level : null;
            }
            catch (Exception ex) when (ex is ArgumentException or Win32Exception)
            {
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static class NativeMethods
    {
        internal const uint ProcessQueryLimitedInformation = 0x1000;
        internal const uint TokenQuery = 0x0008;
        internal const int TokenIntegrityLevel = 25;
        internal const int ProcessCommandLineInformation = 60;

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(SafeProcessHandle processHandle, uint desiredAccess, out SafeAccessTokenHandle tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetTokenInformation(SafeAccessTokenHandle tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

        [return: MarshalAs(UnmanagedType.Bool)]
        internal delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

        /// <summary>Calls <paramref name="callback"/> for each top-level window on this thread's desktop until it returns false.</summary>
        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

        internal const uint GwOwner = 4;

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowEnabled(IntPtr hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        /// <summary>Returns an NTSTATUS: 0 on success; <c>STATUS_INFO_LENGTH_MISMATCH</c> with the size needed for a short buffer.</summary>
        [DllImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int NtQueryInformationProcess(SafeProcessHandle processHandle, int processInformationClass, IntPtr processInformation, int processInformationLength, out int returnLength);
    }
}
