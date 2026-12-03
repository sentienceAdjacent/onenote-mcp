using System.ComponentModel;
using System.Diagnostics;

namespace OneNoteMcp.Com.DarkMode;

/// <summary>
/// Whether the server process that wrote a page-background marker is still alive (AD-7, backlog 59): its process ID and
/// its start time must both match, so a reused ID doesn't count. Faked in unit tests (AD-16).
/// </summary>
public interface IProcessLiveness
{
    /// <summary>This process's ID.</summary>
    int CurrentProcessId { get; }

    /// <summary>This process's start time, UTC.</summary>
    DateTime CurrentProcessStartUtc { get; }

    /// <summary>
    /// True while a process with <paramref name="processId"/> that started at <paramref name="startUtc"/> runs. A process whose
    /// start time can't be read counts as alive: doubt leaves a marker alone, and its 10 minutes still end it.
    /// </summary>
    bool IsAlive(int processId, DateTime startUtc);
}

/// <summary>The processes on this PC, through <see cref="Process"/>.</summary>
public sealed class ProcessLiveness : IProcessLiveness
{
    /// <summary>How far apart two readings of one process's start time may be, after the marker's round trip.</summary>
    internal static readonly TimeSpan StartTolerance = TimeSpan.FromMilliseconds(1);

    private readonly Lazy<DateTime> currentStart = new(() =>
    {
        using var current = Process.GetCurrentProcess();
        return current.StartTime.ToUniversalTime();
    });

    public int CurrentProcessId => Environment.ProcessId;

    public DateTime CurrentProcessStartUtc => currentStart.Value;

    public bool IsAlive(int processId, DateTime startUtc)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    return false;
                }

                return (process.StartTime.ToUniversalTime() - startUtc).Duration() <= StartTolerance;
            }
            catch (InvalidOperationException)
            {
                return false; // exited meanwhile
            }
            catch (Win32Exception)
            {
                return true; // can't be read: doubt counts as alive
            }
            catch (NotSupportedException)
            {
                return true;
            }
        }
    }
}
