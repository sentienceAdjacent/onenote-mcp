using System.Runtime.InteropServices;
using OneNoteMcp.Com;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Writes;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 59, AD-7 "Colours kept on a dark page background": every row of the plan's I/O matrix against a fake registry,
/// fake process liveness and a hand-moved clock, with the marker in a temp folder. Nothing here touches the real registry
/// or %LOCALAPPDATA%.
/// </summary>
public sealed class DarkModeSwitchTests : IDisposable
{
    private const int Self = 100;
    private const int Other = 200;

    private static readonly DateTime SelfStart = new(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OtherStart = new(2026, 12, 3, 7, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeDarkModeRegistry registry = new();
    private readonly FakeLiveness liveness = new(Self, SelfStart);
    private readonly List<string> log = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DarkModeMarkerFile Marker => new(temp.Combine("dark"));

    public void Dispose() => temp.Dispose();

    private DarkModeSwitch Switch(DarkModeMarkerFile? marker = null) => new(registry, liveness, marker ?? Marker, clock, log.Add);

    private DarkModeMarker WriteMarker(int pid, DateTime start, TimeSpan age, int? before)
    {
        var marker = new DarkModeMarker(pid, start, clock.GetUtcNow().UtcDateTime - age, before);
        Marker.Write(marker);
        return marker;
    }

    // --- The dark rule ---------------------------------------------------------------------------------------------------

    [Fact]
    public void DarkTheme4_CanvasMissing_SetsOneForTheCall_ThenDeletesItAgain_WithNoWarning()
    {
        registry.Theme = 4;
        int? during = -1;
        var markerDuring = false;

        var outcome = Switch().Around(true, () =>
        {
            during = registry.Canvas;
            markerDuring = File.Exists(Marker.Path);
            registry.Events.Add("COM");
        });

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome);
        Assert.Equal(1, during);
        Assert.True(markerDuring);
        Assert.Null(registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
        Assert.Equal(["set 1", "COM", "delete"], registry.Events);
        Assert.Contains(log, l => l.Contains("UI Theme 4", StringComparison.Ordinal) && l.Contains("DarkModeCanvasLightsOn missing", StringComparison.Ordinal));
    }

    [Fact]
    public void DarkTheme6_WithWindowsDark_Canvas0_SetsOne_ThenPutsBack0()
    {
        registry.Theme = 6;
        registry.Apps = 0;
        registry.Canvas = 0;

        var outcome = Switch().Around(true, () => registry.Events.Add("COM"));

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome);
        Assert.Equal(0, registry.Canvas);
        Assert.Equal(["set 1", "COM", "set 0"], registry.Events);
        Assert.False(File.Exists(Marker.Path));
    }

    [Theory]
    [InlineData(7, null, null)] // Colorful: measured light
    [InlineData(6, 1, null)] // system setting, Windows light
    [InlineData(6, null, null)] // system setting, Windows value missing
    [InlineData(4, null, 1)] // Black, but the page background is already light
    [InlineData(0, null, null)]
    [InlineData(3, 0, null)] // Dark Gray: unmeasured, light until backlog 59's live check says otherwise
    [InlineData(5, 0, null)] // White
    [InlineData(null, 0, null)] // UI Theme missing or unreadable
    public void ALightBackground_WritesNothing(int? theme, int? apps, int? canvas)
    {
        registry.Theme = theme;
        registry.Apps = apps;
        registry.Canvas = canvas;
        var called = false;

        var outcome = Switch().Around(true, () => called = true);

        Assert.True(called);
        Assert.Equal(ColourSwitchOutcome.None, outcome);
        Assert.Equal(0, registry.Writes);
        Assert.Equal(canvas, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void AnUnreadableCanvasValue_CountsAsLight()
    {
        registry.Theme = 4;
        registry.CanvasUnreadable = true;

        var outcome = Switch().Around(true, () => { });

        Assert.Equal(ColourSwitchOutcome.None, outcome);
        Assert.Equal(0, registry.Writes);
    }

    [Fact]
    public void AThemeThatThrows_CountsAsLight()
    {
        registry.ThemeFailure = new UnauthorizedAccessException();

        var outcome = Switch().Around(true, () => { });

        Assert.Equal(ColourSwitchOutcome.None, outcome);
        Assert.Equal(0, registry.Writes);
    }

    [Theory]
    [InlineData(4, null, null, true)]
    [InlineData(4, null, 0, true)]
    [InlineData(4, 1, 2, true)]
    [InlineData(4, null, 1, false)]
    [InlineData(6, 0, null, true)]
    [InlineData(6, 1, null, false)]
    [InlineData(6, null, null, false)]
    [InlineData(7, 0, null, false)]
    [InlineData(null, 0, null, false)]
    public void IsDark_FollowsOneMoresRule(int? theme, int? apps, int? canvas, bool dark) =>
        Assert.Equal(dark, DarkModeSwitch.IsDark(theme, apps, canvas));

    // --- The setting -----------------------------------------------------------------------------------------------------

    [Fact]
    public void SettingOff_TouchesNoRegistryValue()
    {
        registry.Theme = 4;
        var called = false;

        var outcome = Switch().Around(false, () => called = true);

        Assert.True(called);
        Assert.Equal(ColourSwitchOutcome.None, outcome);
        Assert.Equal(0, registry.Accesses);
    }

    [Fact]
    public void SettingOff_StillRecoversADeadOwnersMarker()
    {
        registry.Canvas = 1;
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(2), before: 0);

        var outcome = Switch().Around(false, () => { });

        Assert.Equal(ColourSwitchOutcome.None, outcome);
        Assert.Equal(0, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    // --- Failures ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ACallThatThrows_PutsTheValueBack_DeletesTheMarker_AndRethrowsTheSameError()
    {
        registry.Theme = 4;
        registry.Canvas = 0;
        var failure = new COMException("dialog", unchecked((int)0x80042030));

        var thrown = Assert.Throws<COMException>(() => Switch().Around(true, () => throw failure));

        Assert.Same(failure, thrown);
        Assert.Equal(0, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void ASetThatFails_LetsTheWriteGoAhead_WithColoursMayChange_AndNoMarker()
    {
        registry.Theme = 4;
        registry.SetFailure = new UnauthorizedAccessException("denied");
        var called = false;

        var outcome = Switch().Around(true, () => called = true);

        Assert.True(called);
        Assert.Equal(ColourSwitchOutcome.ColoursMayChange, outcome);
        Assert.Null(registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void AMarkerThatCantBeWritten_LetsTheWriteGoAhead_WithColoursMayChange_AndNoSwitch()
    {
        registry.Theme = 4;
        var blocked = temp.Combine("blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        var called = false;

        var outcome = Switch(new DarkModeMarkerFile(blocked)).Around(true, () => called = true);

        Assert.True(called);
        Assert.Equal(ColourSwitchOutcome.ColoursMayChange, outcome);
        Assert.Equal(0, registry.Writes);
    }

    [Fact]
    public void APutBackThatFails_IsPageBackgroundLeftLight_KeepsTheMarker_AndIsRetriedBeforeTheNextCall()
    {
        registry.Theme = 4;
        registry.Canvas = 0;
        registry.PutBackFailures = 1;
        var gateSwitch = Switch();

        var first = gateSwitch.Around(true, () => { });

        Assert.Equal(ColourSwitchOutcome.PageBackgroundLeftLight, first);
        Assert.Equal(1, registry.Canvas);
        Assert.True(File.Exists(Marker.Path));

        // Within the 10 minutes: the next call puts it back first, then switches for itself as usual.
        clock.Advance(TimeSpan.FromMinutes(3));
        registry.Events.Clear();
        var second = gateSwitch.Around(true, () => registry.Events.Add("COM"));

        Assert.Equal(ColourSwitchOutcome.SwitchDone, second);
        Assert.Equal(["set 0", "set 1", "COM", "set 0"], registry.Events);
        Assert.Equal(0, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void APutBackThatFailsAgain_DoesntSwitchOverIt_AndStillWarns()
    {
        registry.Theme = 4;
        registry.Canvas = 0;
        registry.PutBackFailures = 2;
        var gateSwitch = Switch();
        gateSwitch.Around(true, () => { });
        var marker = Marker.Read().Marker;

        var second = gateSwitch.Around(true, () => { });

        Assert.Equal(ColourSwitchOutcome.PageBackgroundLeftLight, second);
        Assert.Equal(marker, Marker.Read().Marker); // the first switch's record, with its value before, is kept
        Assert.Equal(0, Marker.Read().Marker!.ValueBefore);
    }

    [Fact]
    public void APutBackThatFailsAfterAFailedCall_IsOnlyLogged()
    {
        registry.Theme = 4;
        registry.PutBackFailures = 1;

        Assert.Throws<InvalidOperationException>(() => Switch().Around(true, () => throw new InvalidOperationException("call failed")));

        Assert.True(File.Exists(Marker.Path));
        Assert.Contains(log, l => l.Contains("logged only", StringComparison.Ordinal));
    }

    [Fact]
    public void AValueChangedDuringTheCall_IsLeftAlone_AndTheMarkerDeleted()
    {
        registry.Theme = 4;
        registry.Canvas = 0;

        var outcome = Switch().Around(true, () => registry.Canvas = 0); // the user switched the background back meanwhile

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome);
        Assert.Equal(0, registry.Canvas);
        Assert.Equal(["set 1"], registry.Events);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void ACallThatReturnsAfterTenMinutes_LeavesTheValue_AndDeletesItsMarker()
    {
        registry.Theme = 4;
        registry.Canvas = 0;

        var outcome = Switch().Around(true, () => clock.Advance(TimeSpan.FromMinutes(10)));

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome); // AD-7 Accepted gaps: a log line only; set and put back as far as the switch knows
        Assert.Equal(1, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
        Assert.Contains(log, l => l.Contains("10 minutes old or more", StringComparison.Ordinal));
    }

    // --- Markers ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ALiveForeignMarker_IsLeftAlone_AndTheWriteIsntSwitched_WithColoursMayChange()
    {
        registry.Theme = 4;
        registry.Canvas = 1;
        liveness.Alive.Add((Other, OtherStart));
        var marker = WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: null);

        var outcome = Switch().Around(true, () => { });

        Assert.Equal(ColourSwitchOutcome.ColoursMayChange, outcome);
        Assert.Equal(0, registry.Writes);
        Assert.Equal(marker, Marker.Read().Marker);
    }

    [Fact]
    public void ALiveForeignMarker_WithTheSettingOff_GivesNoWarning()
    {
        liveness.Alive.Add((Other, OtherStart));
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: null);

        Assert.Equal(ColourSwitchOutcome.None, Switch().Around(false, () => { }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void ADeadOwnersMarker_UnderTenMinutes_WithTheValueStill1_IsPutBack_AndDeleted(int? before)
    {
        registry.Canvas = 1;
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(9), before);

        var result = Switch().Recover();

        Assert.Equal(DarkModeRecovery.Removed, result);
        Assert.Equal(before, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void AReusedProcessId_DoesntCountAsTheOwnerAlive()
    {
        registry.Canvas = 1;
        liveness.Alive.Add((Other, OtherStart.AddMinutes(30))); // the same ID, started later: another process
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: 0);

        Assert.Equal(DarkModeRecovery.Removed, Switch().Recover());
        Assert.Equal(0, registry.Canvas);
    }

    [Fact]
    public void ADeadOwnersMarker_WithTheValueNoLonger1_LeavesTheValue_AndDeletesTheMarker()
    {
        registry.Canvas = 0;
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: null);

        Assert.Equal(DarkModeRecovery.Removed, Switch().Recover());
        Assert.Equal(0, registry.Canvas);
        Assert.Equal(0, registry.Writes);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void ALiveOwnersMarker_IsLeftAloneByRecovery()
    {
        registry.Canvas = 1;
        liveness.Alive.Add((Other, OtherStart));
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: null);

        Assert.Equal(DarkModeRecovery.LeftForLiveOwner, Switch().Recover());
        Assert.Equal(1, registry.Canvas);
        Assert.True(File.Exists(Marker.Path));
    }

    [Fact]
    public void ADeadOwnersPutBackThatFails_KeepsTheMarker()
    {
        registry.Canvas = 1;
        registry.PutBackFailures = 1;
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: null);

        Assert.Equal(DarkModeRecovery.PutBackFailed, Switch().Recover());
        Assert.True(File.Exists(Marker.Path));
    }

    [Theory]
    [InlineData(10)] // exactly the limit
    [InlineData(60)]
    [InlineData(-1)] // written in the future
    public void AStaleOrFutureMarker_IsDeleted_AndTheValueLeftAlone(int ageMinutes)
    {
        registry.Canvas = 1;
        liveness.Alive.Add((Other, OtherStart));
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(ageMinutes), before: 0);

        Assert.Equal(DarkModeRecovery.Removed, Switch().Recover());
        Assert.Equal(1, registry.Canvas);
        Assert.Equal(0, registry.Writes);
        Assert.False(File.Exists(Marker.Path));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion": 2, "pid": 200, "processStart": "2026-12-03T07:00:00Z", "writtenUtc": "2026-11-06T12:00:00Z", "valueBefore": 0}""")]
    [InlineData("""{"schemaVersion": 1, "pid": 200, "processStart": "2026-12-03T07:00:00Z", "writtenUtc": "2026-11-06T12:00:00Z", "valueBefore": "zero"}""")]
    public void AnUnreadableMarker_IsDeleted_AndTheValueLeftAlone(string content)
    {
        registry.Canvas = 1;
        Directory.CreateDirectory(Marker.Folder);
        File.WriteAllText(Marker.Path, content);

        Assert.Equal(DarkModeRecovery.Removed, Switch().Recover());
        Assert.Equal(1, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public void NoMarker_IsNoMarker()
    {
        Assert.Equal(DarkModeRecovery.NoMarker, Switch().Recover());
        Assert.Equal(0, registry.Accesses);
    }

    [Fact]
    public async Task RecoveryUnderTheLock_LeavesTheMarker_WhenTheLockIsBusy()
    {
        registry.Canvas = 1;
        WriteMarker(Other, OtherStart, TimeSpan.FromMinutes(1), before: 0);
        var writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}");
        using (await writeLock.AcquireAsync("other", TimeSpan.Zero, Ct))
        {
            Assert.Equal(DarkModeRecovery.LockBusy, await Switch().RecoverUnderLockAsync(writeLock, TimeSpan.Zero, Ct));
            Assert.Equal(1, registry.Canvas);
            Assert.True(File.Exists(Marker.Path));
        }

        Assert.Equal(DarkModeRecovery.Removed, await Switch().RecoverUnderLockAsync(writeLock, TimeSpan.Zero, Ct));
        Assert.Equal(0, registry.Canvas);
    }

    [Fact]
    public void TheMarker_HoldsTheOwnerItsStartTheTimeAndTheValueBefore()
    {
        var written = new DarkModeMarker(Self, SelfStart, new DateTime(2026, 12, 3, 9, 30, 15, 123, DateTimeKind.Utc).AddTicks(4567), null);
        Marker.Write(written);

        Assert.Equal(written, Marker.Read().Marker);
        var json = File.ReadAllText(Marker.Path);
        Assert.Contains("\"schemaVersion\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"valueBefore\":\"missing\"", json, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Marker.Folder, "*.tmp"));

        Marker.Write(written with { ValueBefore = 0 });
        Assert.Equal(0, Marker.Read().Marker!.ValueBefore);
    }

    [Fact]
    public void TheMarkerFolder_IsTheOverride_ElseBesideTheSettingsOverride_ElseLocalAppData()
    {
        Assert.Equal(Path.GetFullPath(@"C:\x\dark"), DarkModeMarkerFile.DefaultFolder(name => name == DarkModeMarkerFile.DirectoryOverrideVariable ? @"C:\x\dark" : null));
        Assert.Equal(@"C:\x\cfg", DarkModeMarkerFile.DefaultFolder(name => name == Core.Settings.SettingsStore.PathOverrideVariable ? @"C:\x\cfg\settings.json" : null));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneNoteMcp"),
            DarkModeMarkerFile.DefaultFolder(_ => null));
    }

    [Fact]
    public void LogLines_NameRegistryValuesOnly()
    {
        registry.Theme = 4;
        registry.Canvas = 0;

        Switch().Around(true, () => { });

        Assert.NotEmpty(log);
        Assert.All(log, l => Assert.DoesNotContain(temp.Path, l, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A registry for AD-7's switch, in memory, recording every access and each write in order.</summary>
internal sealed class FakeDarkModeRegistry : IDarkModeRegistry
{
    private readonly Lock gate = new();

    public int? Theme { get; set; }

    public int? Apps { get; set; }

    public int? Canvas { get; set; }

    public bool CanvasUnreadable { get; set; }

    public Exception? ThemeFailure { get; set; }

    public Exception? SetFailure { get; set; }

    /// <summary>How many put-backs (a write of any value but 1, or a delete) fail before they work again.</summary>
    public int PutBackFailures { get; set; }

    /// <summary>The writes, in order: "set N" and "delete"; tests add their own markers (such as "COM").</summary>
    public List<string> Events { get; } = [];

    public int Accesses { get; private set; }

    public int Writes { get; private set; }

    public int? OfficeTheme()
    {
        Touch();
        return ThemeFailure is { } failure ? throw failure : Theme;
    }

    public int? AppsUseLightTheme()
    {
        Touch();
        return Apps;
    }

    public int? CanvasLightsOn()
    {
        Touch();
        return CanvasUnreadable ? throw new InvalidDataException("not a DWORD") : Canvas;
    }

    public void SetCanvasLightsOn(int value)
    {
        Touch();
        if (value == 1 && SetFailure is { } failure)
        {
            throw failure;
        }

        if (value != 1)
        {
            FailPutBack();
        }

        lock (gate)
        {
            Writes++;
            Canvas = value;
            Events.Add($"set {value}");
        }
    }

    public void DeleteCanvasLightsOn()
    {
        Touch();
        FailPutBack();
        lock (gate)
        {
            Writes++;
            Canvas = null;
            Events.Add("delete");
        }
    }

    private void FailPutBack()
    {
        if (PutBackFailures > 0)
        {
            PutBackFailures--;
            throw new UnauthorizedAccessException("put-back denied");
        }
    }

    private void Touch()
    {
        lock (gate)
        {
            Accesses++;
        }
    }
}

/// <summary>Process liveness for AD-7's markers: this process, and the (ID, start time) pairs that are alive.</summary>
internal sealed class FakeLiveness(int processId, DateTime startUtc) : IProcessLiveness
{
    public HashSet<(int Pid, DateTime Start)> Alive { get; } = [];

    public int CurrentProcessId => processId;

    public DateTime CurrentProcessStartUtc => startUtc;

    public bool IsAlive(int processId, DateTime startUtc) => Alive.Contains((processId, startUtc));
}
