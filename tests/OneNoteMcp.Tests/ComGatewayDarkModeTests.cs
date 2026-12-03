using System.Runtime.InteropServices;
using OneNoteMcp.Com;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 59: the gateway's <c>UpdatePageContent</c> wraps the COM call in AD-7's page-background switch, on the STA, in
/// the spine's order (record, marker, set, call, put back, delete marker, end record); each busy retry switches on its own;
/// a call that throws is put back; <c>DeletePageContent</c> is never switched. Fake registry, liveness and COM only.
/// </summary>
public sealed class ComGatewayDarkModeTests : IDisposable
{
    private const string Date = "2026-11-11T10:20:30.000Z";
    private const int RpcCallRejected = unchecked((int)0x80010001);

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeDarkModeRegistry registry = new() { Theme = 4, Canvas = 0 };
    private readonly FakeLiveness liveness = new(100, new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DarkModeMarkerFile Marker => new(temp.Combine("dark"));

    private string PendingFolder => temp.Combine("pending");

    public void Dispose() => temp.Dispose();

    private ComGateway Gateway(FakeApplication app, bool keepColours = true, PendingWrites? pending = null) =>
        new(
            new ComGatewayLifecycleTests.TestProbe(),
            () => new GatewaySettings(Timeouts.Default, AllowSilentActivation: false, KeepColoursInDarkMode: keepColours),
            app.Factory,
            pending,
            new DarkModeSwitch(registry, liveness, Marker, clock));

    [Fact]
    public async Task TheSwitch_WrapsTheComCall_InsideThePendingWriteRecord_InTheSpinesOrder()
    {
        using var pending = new PendingWrites(PendingFolder, clock);
        var seen = new List<string>();
        var app = new FakeApplication
        {
            OnCall = call =>
            {
                if (call.Method == "UpdatePageContent")
                {
                    seen.Add($"record {Directory.GetFiles(PendingFolder).Length}");
                    seen.Add($"marker {File.Exists(Marker.Path)}");
                    seen.Add($"canvas {registry.Canvas}");
                    registry.Events.Add("COM");
                }

                return string.Empty;
            },
        };
        using var gateway = Gateway(app, pending: pending);

        var outcome = await gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct);

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome); // backlog 62: set and put back
        Assert.Equal(["record 1", "marker True", "canvas 1"], seen);
        Assert.Equal(["set 1", "COM", "set 0"], registry.Events);
        Assert.False(File.Exists(Marker.Path));
        Assert.Empty(Directory.GetFiles(PendingFolder));
    }

    [Fact]
    public async Task EachBusyRetry_SwitchesAndPutsBackOnItsOwn()
    {
        var attempts = 0;
        var app = new FakeApplication
        {
            OnCall = call =>
            {
                registry.Events.Add("COM");
                return Interlocked.Increment(ref attempts) == 1 ? throw new COMException("rejected", RpcCallRejected) : string.Empty;
            },
        };
        using var gateway = Gateway(app);

        var outcome = await gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct);

        Assert.Equal(ColourSwitchOutcome.SwitchDone, outcome); // the last attempt's outcome
        Assert.Equal(["set 1", "COM", "set 0", "set 1", "COM", "set 0"], registry.Events);
        Assert.Equal(0, registry.Canvas);
    }

    [Fact]
    public async Task ACallThatFails_IsPutBack_AndReturnsTheMappedError()
    {
        var app = new FakeApplication { OnCall = _ => throw new COMException("dialog", unchecked((int)0x80042030)) };
        using var gateway = Gateway(app);

        var error = await Assert.ThrowsAsync<OneNoteException>(() => gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct));

        Assert.Equal(ErrorCode.ModalDialogOpen, error.Code);
        Assert.Equal(0, registry.Canvas);
        Assert.False(File.Exists(Marker.Path));
    }

    [Fact]
    public async Task TheOutcome_ComesBackWithTheCall()
    {
        registry.SetFailure = new UnauthorizedAccessException();
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app);

        Assert.Equal(ColourSwitchOutcome.ColoursMayChange, await gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct));
    }

    [Fact]
    public async Task WithTheSettingOff_TheRegistryIsNeverTouched()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app, keepColours: false);

        Assert.Equal(ColourSwitchOutcome.None, await gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct));
        Assert.Equal(0, registry.Accesses);
    }

    [Fact]
    public async Task DeletePageContent_IsNeverSwitched()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app);

        await gateway.DeletePageContentAsync("{p}", "{o}", Date, Ct);

        Assert.Equal(0, registry.Accesses);
    }

    [Fact]
    public async Task AGatewayWithoutASwitch_LeavesTheRegistryAlone()
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = new ComGateway(new ComGatewayLifecycleTests.TestProbe(), () => GatewaySettings.Default, app.Factory);

        Assert.Equal(ColourSwitchOutcome.None, await gateway.UpdatePageContentAsync("<one:Page/>", Date, Ct));
        Assert.Equal(0, registry.Accesses);
    }

    [Fact]
    public async Task StartUpRecovery_RunsUnderTheWriteLock_OnlyIfItIsFreeAtOnce()
    {
        registry.Canvas = 1;
        Marker.Write(new DarkModeMarker(200, new DateTime(2026, 12, 3, 7, 0, 0, DateTimeKind.Utc), clock.GetUtcNow().UtcDateTime, 0));
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = Gateway(app);
        var writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}");

        using (await writeLock.AcquireAsync("busy", TimeSpan.Zero, Ct))
        {
            Assert.Equal(DarkModeRecovery.LockBusy, await gateway.RecoverDarkModeMarkerAsync(writeLock, Ct));
        }

        Assert.Equal(DarkModeRecovery.Removed, await gateway.RecoverDarkModeMarkerAsync(writeLock, Ct));
        Assert.Equal(0, registry.Canvas);
        Assert.Equal(0, app.Activations); // no COM for a registry recovery
    }

    [Fact]
    public void GatewaySettings_TakeTheSettingFromTheFile()
    {
        var path = temp.Combine("settings.json");
        File.WriteAllText(path, """{"schemaVersion": 1, "keepColoursInDarkMode": false}""");

        Assert.False(GatewaySettings.From(new SettingsStore(path, temp.Combine("journal")).Read()).KeepColoursInDarkMode);
        Assert.True(GatewaySettings.Default.KeepColoursInDarkMode);
    }
}
