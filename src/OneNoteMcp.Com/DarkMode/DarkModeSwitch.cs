using System.Globalization;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Com.DarkMode;

/// <summary>What a marker recovery found and did (start-up, and <c>uninstall --purge</c>).</summary>
public enum DarkModeRecovery
{
    /// <summary>No marker.</summary>
    NoMarker,

    /// <summary>The marker was handled and deleted: put back, or left alone because the value or its age said so.</summary>
    Removed,

    /// <summary>Its owner process is alive, so it was left alone.</summary>
    LeftForLiveOwner,

    /// <summary>The value couldn't be put back (or read), so the marker was kept.</summary>
    PutBackFailed,

    /// <summary>The write lock wasn't free in time, so the marker wasn't looked at.</summary>
    LockBusy,
}

/// <summary>
/// AD-7 "Colours kept on a dark page background" (backlog 59). When OneNote shows pages on a dark background it stores
/// many palette colours that <c>UpdatePageContent</c> sends as other colours; with OneNote's
/// <c>DarkModeCanvasLightsOn</c> at 1 (a light page background) it keeps them. So, around each <c>UpdatePageContent</c>
/// call, on the STA thread, <see cref="Around"/>:
/// <list type="number">
/// <item>handles any marker it finds, setting on or off, before the dark check (a crash leaves the value at 1, which reads as light);</item>
/// <item>when the setting is on and the background is dark (Office's <c>UI Theme</c> 4, or 6 with Windows'
/// <c>AppsUseLightTheme</c> 0, and <c>DarkModeCanvasLightsOn</c> isn't 1), writes the crash marker, then sets the value to 1;</item>
/// <item>runs the call;</item>
/// <item>in a <c>finally</c>, puts the value back (deleting it if it was missing), only while it is still 1 and the marker is
/// under 10 minutes old, then deletes the marker.</item>
/// </list>
/// A switch that fails never fails the write: it is a <see cref="ColourSwitchOutcome"/> flag, and a failed put-back after a
/// call that threw is only logged. A switch set and put back around a call that returned is
/// <see cref="ColourSwitchOutcome.SwitchDone"/> (backlog 62); with busy retries, the last attempt's outcome is the one returned. Log lines carry registry values and outcomes, never a colour, a page or a path (AD-13).
/// Registry, process liveness and the clock are behind interfaces (AD-16).
/// </summary>
public sealed class DarkModeSwitch
{
    /// <summary>How long a marker may be put back from its writing. Fixed, not a setting (AD-7).</summary>
    public static readonly TimeSpan MarkerAgeLimit = TimeSpan.FromMinutes(10);

    internal const int BlackTheme = 4;
    internal const int SystemTheme = 6;
    internal const int LightsOn = 1;

    private readonly IDarkModeRegistry registry;
    private readonly IProcessLiveness liveness;
    private readonly DarkModeMarkerFile marker;
    private readonly TimeProvider clock;
    private readonly Action<string>? log;
    private readonly Lock gate = new();

    // Guarded by gate: this process's marker while its call runs, so a check from another thread leaves it alone.
    private DarkModeMarker? active;

    /// <param name="log">Told each switch, put-back and recovery as one line with the registry values; an exception from it is ignored.</param>
    public DarkModeSwitch(IDarkModeRegistry registry, IProcessLiveness liveness, DarkModeMarkerFile marker, TimeProvider? clock = null, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(liveness);
        ArgumentNullException.ThrowIfNull(marker);
        this.registry = registry;
        this.liveness = liveness;
        this.marker = marker;
        this.clock = clock ?? TimeProvider.System;
        this.log = log;
    }

    private enum Found
    {
        None,
        Cleared,
        LiveOwner,
        LeftLight,
    }

    /// <summary>The real switch: the current user's registry, this PC's processes and the marker in <see cref="DarkModeMarkerFile.DefaultFolder"/>.</summary>
    public static DarkModeSwitch ForThisUser(Func<string, string?> getEnvironmentVariable, Action<string>? log = null) =>
        ForThisUser(DarkModeMarkerFile.DefaultFolder(getEnvironmentVariable), log);

    /// <summary>The real switch with the marker in <paramref name="markerFolder"/>, as <c>uninstall --purge</c> uses it for an old folder's marker (AD-19).</summary>
    public static DarkModeSwitch ForThisUser(string markerFolder, Action<string>? log = null) =>
        new(new DarkModeRegistry(), new ProcessLiveness(), new DarkModeMarkerFile(markerFolder), TimeProvider.System, log);

    /// <summary>The marker file this switch uses.</summary>
    public DarkModeMarkerFile Marker => marker;

    /// <summary>
    /// Runs <paramref name="call"/> (the <c>UpdatePageContent</c> COM call) inside the switch, in AD-7's order, and returns
    /// what the switch did. An exception from <paramref name="call"/> propagates unchanged, after the value is put back.
    /// </summary>
    /// <param name="keepColours">The setting <c>keepColoursInDarkMode</c>: false switches nothing, but a marker found is still handled.</param>
    public ColourSwitchOutcome Around(bool keepColours, Action call)
    {
        ArgumentNullException.ThrowIfNull(call);
        DarkModeMarker? ours = null;
        var outcome = ColourSwitchOutcome.None;
        lock (gate)
        {
            var found = HandleMarker();
            if (found == Found.LeftLight)
            {
                // A switch left at 1 still couldn't be put back: don't record a second one over it. Colours are kept anyway.
                outcome = ColourSwitchOutcome.PageBackgroundLeftLight;
            }
            else if (keepColours)
            {
                if (found == Found.LiveOwner)
                {
                    // Another live process switched (the value is 1, or will be put back under this write).
                    outcome = ColourSwitchOutcome.ColoursMayChange;
                }
                else if (DarkCheck() is { Dark: true } check)
                {
                    ours = SwitchOn(check);
                    outcome = ours is null ? ColourSwitchOutcome.ColoursMayChange : ColourSwitchOutcome.None;
                    active = ours;
                }
            }
        }

        var returned = false;
        try
        {
            call();
            returned = true;
        }
        finally
        {
            if (ours is not null)
            {
                bool back;
                lock (gate)
                {
                    active = null;
                    back = PutBack(ours, "after its write");
                }

                if (back)
                {
                    if (returned)
                    {
                        // Set and put back around a call that returned: AD-11's redraw bounce is due (backlog 62).
                        outcome |= ColourSwitchOutcome.SwitchDone;
                    }
                }
                else
                {
                    if (returned)
                    {
                        outcome |= ColourSwitchOutcome.PageBackgroundLeftLight;
                    }
                    else
                    {
                        Log("Page background: the write failed, and the value couldn't be put back after it; the marker stays (logged only, AD-7).");
                    }
                }
            }
        }

        return outcome;
    }

    /// <summary>
    /// Handles a marker left by any process, as at start-up or before a call: the caller holds the write lock (AD-18). Never
    /// throws.
    /// </summary>
    public DarkModeRecovery Recover()
    {
        lock (gate)
        {
            return HandleMarker() switch
            {
                Found.None => DarkModeRecovery.NoMarker,
                Found.Cleared => DarkModeRecovery.Removed,
                Found.LiveOwner => DarkModeRecovery.LeftForLiveOwner,
                _ => DarkModeRecovery.PutBackFailed,
            };
        }
    }

    /// <summary>
    /// <see cref="Recover"/> under the write lock, waiting up to <paramref name="wait"/> for it: zero at start-up (only if it is
    /// free at once; otherwise the next <c>UpdatePageContent</c> call handles the marker), a short wait for
    /// <c>uninstall --purge</c>. Never throws but for <paramref name="ct"/>.
    /// </summary>
    public async Task<DarkModeRecovery> RecoverUnderLockAsync(WriteLock writeLock, TimeSpan wait, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(writeLock);
        if (!marker.Read().Exists)
        {
            return DarkModeRecovery.NoMarker;
        }

        WriteLockHold hold;
        try
        {
            hold = await writeLock.AcquireAsync("dark-mode-recovery", wait, ct).ConfigureAwait(false);
        }
        catch (OneNoteException ex) when (ex.Code == ErrorCode.ComBusy)
        {
            Log("Page background: a marker was found, but the write lock was busy, so it was left for the next page write.");
            return DarkModeRecovery.LockBusy;
        }
        catch (OneNoteException ex)
        {
            Log($"Page background: a marker was found, but the write lock couldn't be taken ({ex.Code}), so it was left.");
            return DarkModeRecovery.LockBusy;
        }

        using (hold)
        {
            return Recover();
        }
    }

    /// <summary>AD-7's dark rule. Every other theme value, a missing one, or one that can't be read is light.</summary>
    internal static bool IsDark(int? officeTheme, int? appsUseLightTheme, int? canvasLightsOn) =>
        (officeTheme == BlackTheme || (officeTheme == SystemTheme && appsUseLightTheme == 0)) && canvasLightsOn != LightsOn;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Reads the three values; dark only when the rule says so and every value it needs could be read.</summary>
    private DarkState DarkCheck()
    {
        try
        {
            var theme = registry.OfficeTheme();
            var apps = theme == SystemTheme ? registry.AppsUseLightTheme() : null;
            if (!(theme == BlackTheme || (theme == SystemTheme && apps == 0)))
            {
                return new DarkState(false, null, string.Empty);
            }

            int? canvas;
            try
            {
                canvas = registry.CanvasLightsOn();
            }
#pragma warning disable CA1031 // A value that can't be read counts as light (AD-7): nothing is switched.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log($"Page background: DarkModeCanvasLightsOn couldn't be read ({ex.GetType().Name}), so it counts as light and nothing was switched.");
                return new DarkState(false, null, string.Empty);
            }

            var described = string.Create(
                CultureInfo.InvariantCulture,
                $"UI Theme {theme}, AppsUseLightTheme {(apps is { } a ? a.ToString(CultureInfo.InvariantCulture) : "not read")}, DarkModeCanvasLightsOn {DarkModeMarkerFile.Describe(canvas)}");
            return new DarkState(IsDark(theme, apps, canvas), canvas, described);
        }
#pragma warning disable CA1031 // Doubt counts as light (AD-7).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: the theme couldn't be read ({ex.GetType().Name}), so it counts as light.");
            return new DarkState(false, null, string.Empty);
        }
    }

    /// <summary>Writes the marker, then sets the value to 1. Null when either fails: the write then goes ahead unswitched.</summary>
    private DarkModeMarker? SwitchOn(DarkState check)
    {
        DarkModeMarker ours;
        try
        {
            ours = new DarkModeMarker(liveness.CurrentProcessId, liveness.CurrentProcessStartUtc, Now, check.CanvasBefore);
            marker.Write(ours);
        }
#pragma warning disable CA1031 // A switch that fails never fails the write (AD-7): coloursMayChange.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: dark ({check.Described}), but the marker couldn't be written ({ex.GetType().Name}), so nothing was switched.");
            return null;
        }

        try
        {
            registry.SetCanvasLightsOn(LightsOn);
        }
#pragma warning disable CA1031 // As above: no permission or a policy leaves the write unswitched.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: dark ({check.Described}), but DarkModeCanvasLightsOn couldn't be set to 1 ({ex.GetType().Name}), so nothing was switched.");
            DeleteIfSame(ours);
            return null;
        }

        Log($"Page background: dark ({check.Described}); DarkModeCanvasLightsOn set to 1 for the write.");
        return ours;
    }

    /// <summary>
    /// The marker rules (AD-7), before every call and at recovery: an unreadable, future or 10-minute-old marker is deleted and
    /// the value left alone; a live owner's (another process's, or this process's running call's) is left; otherwise the
    /// value is put back as <see cref="PutBack"/> allows. Caller holds <see cref="gate"/>. Never throws.
    /// </summary>
    private Found HandleMarker()
    {
        try
        {
            var read = marker.Read();
            if (!read.Exists)
            {
                return Found.None;
            }

            if (read.Marker is not { } found)
            {
                Log("Page background: a marker that couldn't be read was deleted; the value was left alone.");
                TryDelete();
                return Found.Cleared;
            }

            var age = Now - found.WrittenUtc;
            if (age < TimeSpan.Zero || age >= MarkerAgeLimit)
            {
                Log($"Page background: a marker {(age < TimeSpan.Zero ? "written in the future" : "10 minutes old or more")} was deleted; the value was left alone (before: {found.DescribeValueBefore()}).");
                DeleteIfSame(found);
                return Found.Cleared;
            }

            var own = found.ProcessId == liveness.CurrentProcessId
                && (found.ProcessStartUtc - liveness.CurrentProcessStartUtc).Duration() <= ProcessLiveness.StartTolerance;
            if (own && found == active)
            {
                return Found.LiveOwner;
            }

            if (!own && liveness.IsAlive(found.ProcessId, found.ProcessStartUtc))
            {
                Log(string.Create(CultureInfo.InvariantCulture, $"Page background: a marker of live process {found.ProcessId} was left alone."));
                return Found.LiveOwner;
            }

            return PutBack(found, own ? "for this process's earlier write" : "for a server process that has ended") ? Found.Cleared : Found.LeftLight;
        }
#pragma warning disable CA1031 // The marker rules never fail a write: an unexpected failure leaves everything as it is.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: the marker couldn't be checked ({ex.GetType().Name}), so nothing was switched.");
            return Found.LiveOwner;
        }
    }

    /// <summary>
    /// Puts the value back to what <paramref name="switched"/> recorded, only while it is still 1 and the marker is under 10
    /// minutes old; otherwise leaves it. Deletes the marker unless the value couldn't be read or written (then false: the
    /// marker stays for a retry). Never throws.
    /// </summary>
    private bool PutBack(DarkModeMarker switched, string why)
    {
        var age = Now - switched.WrittenUtc;
        if (age < TimeSpan.Zero || age >= MarkerAgeLimit)
        {
            Log($"Page background: the switch {why} is 10 minutes old or more, so the value was left alone and may stay light (before: {switched.DescribeValueBefore()}).");
            DeleteIfSame(switched);
            return true;
        }

        int? current;
        try
        {
            current = registry.CanvasLightsOn();
        }
#pragma warning disable CA1031 // Can't tell whether it is still ours: keep the marker and retry later.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: DarkModeCanvasLightsOn couldn't be read to put it back {why} ({ex.GetType().Name}); the marker stays.");
            return false;
        }

        if (current != LightsOn)
        {
            Log($"Page background: DarkModeCanvasLightsOn is {DarkModeMarkerFile.Describe(current)}, not 1, so it was left alone {why}.");
            DeleteIfSame(switched);
            return true;
        }

        try
        {
            if (switched.ValueBefore is { } before)
            {
                registry.SetCanvasLightsOn(before);
            }
            else
            {
                registry.DeleteCanvasLightsOn();
            }
        }
#pragma warning disable CA1031 // A failed put-back is a warning or a log line, never a failed write (AD-7).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: DarkModeCanvasLightsOn couldn't be put back to {switched.DescribeValueBefore()} {why} ({ex.GetType().Name}); the marker stays.");
            return false;
        }

        Log($"Page background: DarkModeCanvasLightsOn put back to {switched.DescribeValueBefore()} {why}.");
        DeleteIfSame(switched);
        return true;
    }

    /// <summary>Deletes the marker only while it is still <paramref name="expected"/>, so another process's newer one is kept.</summary>
    private void DeleteIfSame(DarkModeMarker expected)
    {
        if (marker.Read().Marker == expected)
        {
            TryDelete();
        }
    }

    private void TryDelete()
    {
        try
        {
            marker.Delete();
        }
#pragma warning disable CA1031 // A marker left behind is handled by the marker rules next time.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"Page background: the marker couldn't be deleted ({ex.GetType().Name}).");
        }
    }

    private void Log(string line)
    {
        try
        {
            log?.Invoke(line);
        }
#pragma warning disable CA1031 // The log is never a reason to fail.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private readonly record struct DarkState(bool Dark, int? CanvasBefore, string Described);
}
