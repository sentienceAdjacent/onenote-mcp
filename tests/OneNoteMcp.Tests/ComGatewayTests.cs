using System.Runtime.InteropServices;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using Xunit;
using PublishFormat = OneNoteMcp.Com.Interop.PublishFormat;

namespace OneNoteMcp.Tests;

public sealed class ComGatewayTests
{
    [Fact]
    public async Task NotRunning_NeverCreatesCom_AndThrowsOneNoteNotRunning()
    {
        var created = 0;
        using var gateway = new ComGateway(new FixedProbe(false), () =>
        {
            Interlocked.Increment(ref created);
            throw new InvalidOperationException("COM must not be created when OneNote is not running.");
        });

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.OneNoteNotRunning, ex.Code);
        Assert.Equal(0, created);
    }

    [Fact]
    public async Task ActivationComFailure_AfterTheIntegrityCheckMatched_IsComUnavailable_WithNamedHResult()
    {
        // FixedProbe(true) reports matching integrity levels, so 0x80080005 can't be an elevation mismatch (AD-9, story 1.14 Q3).
        using var gateway = new ComGateway(new FixedProbe(true), () => throw new COMException("fail", unchecked((int)0x80080005)));

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Equal(unchecked((int)0x80080005), ex.ComHResult);
        Assert.Equal("Connecting to OneNote failed: CO_E_SERVER_EXEC_FAILURE (0x80080005).", ex.Message);
        Assert.Equal("Restart OneNote, then retry.", ex.UserAction);
        Assert.IsType<COMException>(ex.InnerException);

        var error = Core.Results.ToolErrors.From(ex, OperationClass.Read);
        Assert.True(error.Retryable);
        Assert.Equal("Restart OneNote, then retry.", error.UserAction);
    }

    [Fact]
    public async Task CallComFailure_IsMappedByFamily_WithNamedHResult()
    {
        var app = new FakeApplication(() => throw new COMException("nope", unchecked((int)0x80042014)));
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync("{nope}", HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.ObjectNotFound, ex.Code);
        Assert.Equal("GetHierarchy failed: hrObjectDoesNotExist (0x80042014).", ex.Message);
        Assert.False(ex.OutcomeUnknown);
    }

    [Fact]
    public async Task ServerUnavailable_IsComUnavailable()
    {
        var app = new FakeApplication(() => throw new COMException("gone", unchecked((int)0x800706BA)));
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.ComUnavailable, ex.Code);
        Assert.Contains("RPC_S_SERVER_UNAVAILABLE", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerUnavailable_DropsReference_SoNextCallRecreatesApplication()
    {
        var created = 0;
        var app = new FakeApplication(() => throw new COMException("gone", unchecked((int)0x800706BA)));
        using var gateway = new ComGateway(new FixedProbe(true), () =>
        {
            created++;
            return app;
        });

        var first = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));
        Assert.Equal(unchecked((int)0x800706BA), first.ComHResult);

        app.OnGetHierarchy = () => "<ok/>";
        var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken);

        // The first call activated, failed, re-activated for its one retry and failed again; the next call re-activates.
        Assert.Equal("<ok/>", xml);
        Assert.Equal(3, created);
    }

    [Fact]
    public async Task NonComException_FromCall_IsWrappedAsInternal_WithHResult()
    {
        var inner = new ArgumentException("bad arg");
        var app = new FakeApplication(() => throw inner);
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.Internal, ex.Code);
        Assert.Equal(inner.HResult, ex.ComHResult);
        Assert.Contains($"0x{inner.HResult:X8}", ex.Message, StringComparison.Ordinal);
        Assert.Contains("E_INVALIDARG", ex.Message, StringComparison.Ordinal);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public async Task NonComException_FromActivation_IsWrappedAsInternal()
    {
        using var gateway = new ComGateway(new FixedProbe(true), () => throw new UnauthorizedAccessException("denied"));

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.Internal, ex.Code);
        Assert.IsType<UnauthorizedAccessException>(ex.InnerException);
    }

    [Theory]
    [InlineData(HierarchyScope.Self, 0)]
    [InlineData(HierarchyScope.Children, 1)]
    [InlineData(HierarchyScope.Notebooks, 2)]
    [InlineData(HierarchyScope.Sections, 3)]
    [InlineData(HierarchyScope.Pages, 4)]
    public void MapScope_MatchesTypeLibraryValues(HierarchyScope scope, int expected) =>
        Assert.Equal(expected, (int)ComGateway.MapScope(scope));

    [Theory]
    [InlineData(ExportFormat.OneNote, (int)PublishFormat.pfOneNote)]
    [InlineData(ExportFormat.Pdf, (int)PublishFormat.pfPDF)]
    [InlineData(ExportFormat.Xps, (int)PublishFormat.pfXPS)]
    [InlineData(ExportFormat.Word, (int)PublishFormat.pfWord)]
    [InlineData(ExportFormat.Mhtml, (int)PublishFormat.pfMHTML)]
    [InlineData(ExportFormat.Html, (int)PublishFormat.pfHTML)]
    [InlineData(ExportFormat.Emf, (int)PublishFormat.pfEMF)]
    [InlineData(ExportFormat.OneNotePackage, (int)PublishFormat.pfOneNotePackage)]
    public async Task Publish_MapsEachCoreFormat_ToItsComFormat(ExportFormat format, int expectedValue)
    {
        var expected = (PublishFormat)expectedValue;
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        await gateway.PublishAsync("{p}", @"C:\exports\x.pdf", format, TestContext.Current.CancellationToken);

        Assert.Equal(["{p}", @"C:\exports\x.pdf", expected, string.Empty], app.Calls.Single(c => c.Method == "Publish").Args);
    }

    [Theory]
    [InlineData(8)] // pfOneNote2007's value, which ends ONENOTE.EXE (AD-11)
    [InlineData(99)]
    [InlineData(-1)]
    public async Task Publish_AValueThatIsntAnExportFormat_IsNotSupported_BeforeCom(int raw)
    {
        var app = new FakeApplication { OnCall = _ => string.Empty };
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.PublishAsync("{p}", @"C:\exports\x.pdf", (ExportFormat)raw, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.NotSupported, ex.Code);
        Assert.Empty(app.Calls);
    }

    [Fact]
    public void ExportFormat_HasEightMembers_AndNoneIsOneNote2007()
    {
        var values = Enum.GetValues<ExportFormat>();
        Assert.Equal(8, values.Length);
        Assert.DoesNotContain(Enum.GetNames<ExportFormat>(), n => n.Contains("2007", StringComparison.Ordinal));
    }

    private sealed class FixedProbe(bool running) : IProcessProbe
    {
        public bool IsOneNoteRunning() => running;

        public IntegrityReport CheckIntegrity() => new(0x2000, [new OneNoteIntegrity(1, 0x2000)]);
    }

    // --- #333: batch page reads ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0x80042014u)] // hrObjectDoesNotExist
    [InlineData(0x80042005u)] // hrPageDoesNotExist
    [InlineData(0x80042004u)] // hrSectionDoesNotExist
    public async Task GetPageContents_ReadsInOrderOnTheSta_KeepsADeletedPage(uint notFound)
    {
        var app = new FakeApplication
        {
            OnCall = c => (string)c.Args[0]! == "{gone}" ? throw new COMException("gone", unchecked((int)notFound)) : $"<xml {(string)c.Args[0]!}/>",
        };
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var reads = await gateway.GetPageContentsAsync(["{a}", "{gone}", "{b}"], PageInfo.Basic, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal([new PageContentRead("{a}", "<xml {a}/>"), new PageContentRead("{gone}", null), new PageContentRead("{b}", "<xml {b}/>")], reads);
        var calls = app.Calls.Where(c => c.Method == "GetPageContent").ToList();
        Assert.Equal(["{a}", "{gone}", "{b}"], calls.Select(c => (string)c.Args[0]!));
        Assert.Single(calls.Select(c => c.ThreadId).Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, calls[0].ThreadId);
    }

    [Fact]
    public async Task GetPageContents_StopsOnceTheBudgetIsSpent_AfterOneRead()
    {
        var app = new FakeApplication { OnCall = c => "<xml/>" };
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var reads = await gateway.GetPageContentsAsync(["{a}", "{b}", "{c}"], PageInfo.Basic, TimeSpan.Zero, TestContext.Current.CancellationToken);

        Assert.Equal("{a}", Assert.Single(reads).PageId);
        Assert.Single(app.Calls, c => c.Method == "GetPageContent");
    }

    [Fact]
    public async Task GetPageContents_AnyOtherError_FailsTheTurn_Mapped()
    {
        var app = new FakeApplication
        {
            OnCall = c => (string)c.Args[0]! == "{b}" ? throw new COMException("locked", unchecked((int)0x8004201B)) : "<xml/>",
        };
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var ex = await Assert.ThrowsAsync<OneNoteException>(
            () => gateway.GetPageContentsAsync(["{a}", "{b}", "{c}"], PageInfo.Basic, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.SectionLocked, ex.Code);
        Assert.Equal(["{a}", "{b}"], app.Calls.Where(c => c.Method == "GetPageContent").Select(c => (string)c.Args[0]!));
    }
}
