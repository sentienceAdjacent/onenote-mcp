using OneNoteMcp.Core;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 62: AD-11's redraw bounce (<see cref="RedrawBounce"/>) against <see cref="FakeGateway"/>, one test per row of the
/// plan's I/O matrix that the bounce itself decides. The rows the use case decides (switch not done, setting off, write
/// failed, restore) are in <see cref="UpdatePageContentToolTests"/> and <see cref="RestoreFromJournalToolTests"/>.
/// </summary>
public sealed class RedrawBounceTests
{
    private const string SectionId = "{5B000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string Page1 = "{5B000000-0000-4000-8000-000000000001}{1}{E1000000000000000000000000000000000000000001}";
    private const string Page2 = "{5B000000-0000-4000-8000-000000000001}{1}{E1000000000000000000000000000000000000000002}";
    private const string Page3 = "{5B000000-0000-4000-8000-000000000001}{1}{E1000000000000000000000000000000000000000003}";
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{5B000000-0000-4000-8000-000000000001}{1}{B9}";
    private const string Before = "{5B000000-0000-4000-8000-000000000001}{1}{B1}";
    private const string After = "{5B000000-0000-4000-8000-000000000001}{1}{B2}";
    private const string Skipped = "{5B000000-0000-4000-8000-000000000001}{1}{B3}";

    private readonly FakeGateway gateway = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PageOnScreen_IsShownTheNextPage_ThenItself_InThatWindow_WithNoWarning()
    {
        Pages((Page1, 1), (Page2, 1), (Page3, 1));
        Window(0x1001, Page1);

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal([(Page2, "", (int?)0x1001), (Page1, "", 0x1001)], gateway.NavigateCalls);
        Assert.Equal([(SectionId, HierarchyScope.Pages)], gateway.Calls);
    }

    [Fact]
    public async Task TheNextPage_CountsSubpages()
    {
        Pages((Page1, 1), (Page2, 2), (Page3, 1));
        Window(0x1001, Page1);

        await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Equal(Page2, gateway.NavigateCalls[0].HierarchyId);
    }

    [Fact]
    public async Task TheLastPage_IsShownThePageBeforeIt()
    {
        Pages((Page1, 1), (Page2, 1), (Page3, 2));
        Window(0x1001, Page3);

        var warnings = await Bounce().RunAsync(Page3, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal([(Page2, "", (int?)0x1001), (Page3, "", 0x1001)], gateway.NavigateCalls);
    }

    [Fact]
    public async Task TwoWindowsOnThePage_AreBothBounced_AndAThirdOnAnotherPageIsLeftAlone()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        Window(0x1002, Page2);
        Window(0x1003, Page1);

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal(
            [(Page2, "", (int?)0x1001), (Page1, "", 0x1001), (Page2, "", 0x1003), (Page1, "", 0x1003)],
            gateway.NavigateCalls);
    }

    [Fact]
    public async Task AOnePageSection_IsShownTheNeighbourSectionAfterIt_ThenItself_WithNoWarning()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(Before), Section(SectionId), Section(After));

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal([(After, "", (int?)0x1001), (Page1, "", 0x1001)], gateway.NavigateCalls);
        Assert.Equal([SectionId], gateway.ParentCalls);
        Assert.Equal([(SectionId, HierarchyScope.Pages), (NotebookId, HierarchyScope.Sections)], gateway.Calls);
    }

    [Fact]
    public async Task AOnePageSection_ThatIsItsParentsLast_IsShownTheSectionBeforeIt()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(Skipped), Section(Before), Section(SectionId));

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal([(Before, "", (int?)0x1001), (Page1, "", 0x1001)], gateway.NavigateCalls);
    }

    [Theory]
    [InlineData("<one:Section ID=\"" + Skipped + "\" name=\"x\" isInRecycleBin=\"true\" />")]
    [InlineData("<one:Section ID=\"" + Skipped + "\" name=\"x\" encrypted=\"true\" />")]
    [InlineData("<one:Section ID=\"" + Skipped + "\" name=\"x\" encrypted=\"true\" locked=\"true\" />")]
    [InlineData("<one:Section ID=\"" + Skipped + "\" name=\"x\" locked=\"true\" />")]
    [InlineData("<one:SectionGroup ID=\"" + Skipped + "\" name=\"g\"><one:Section ID=\"{5B000000-0000-4000-8000-000000000001}{1}{B4}\" name=\"y\" /></one:SectionGroup>")]
    [InlineData("<one:SectionGroup ID=\"" + Skipped + "\" name=\"r\" isRecycleBin=\"true\"><one:Section ID=\"{5B000000-0000-4000-8000-000000000001}{1}{B4}\" name=\"y\" isInRecycleBin=\"true\" /></one:SectionGroup>")]
    public async Task APassedOverSectionAfterIt_IsSkipped_ForTheNearestBefore(string passedOver)
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(Before), Section(SectionId), passedOver);

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal([(Before, "", (int?)0x1001), (Page1, "", 0x1001)], gateway.NavigateCalls);
    }

    [Fact]
    public async Task PassedOverSectionsAfterIt_AreSkipped_ForTheNearestAfter()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(
            Section(Before),
            Section(SectionId),
            $"<one:Section ID=\"{Skipped}\" name=\"x\" locked=\"true\" />",
            $"<one:SectionGroup ID=\"{{5B000000-0000-4000-8000-000000000001}}{{1}}{{B5}}\" name=\"g\" />",
            Section(After));

        await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Equal(After, gateway.NavigateCalls[0].HierarchyId);
    }

    [Fact]
    public async Task AOnePageSection_WithNoNeighbourToShow_GetsNoNavigateTo_AndWarnsPageNotRedrawn()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(
            $"<one:Section ID=\"{Skipped}\" name=\"x\" encrypted=\"true\" />",
            Section(SectionId),
            $"<one:SectionGroup ID=\"{After}\" name=\"g\"><one:Section ID=\"{Before}\" name=\"y\" /></one:SectionGroup>");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        Assert.Empty(gateway.NavigateCalls);
        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("only page in its section, and no section next to its own could be shown first", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AParentReadThatFails_WarnsPageNotRedrawn_WithNoNavigateTo()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(SectionId), Section(After));
        gateway.OnGetHierarchyParent = _ => throw new OneNoteException(ErrorCode.Internal, "GetHierarchyParent failed.");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("the sections next to it couldn't be read", warning.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task TheParentsSectionsReadThatFails_WarnsPageNotRedrawn_WithNoNavigateTo()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(SectionId), Section(After));
        gateway.OnGetHierarchy = (_, scope) =>
        {
            if (scope == HierarchyScope.Sections)
            {
                throw new OneNoteException(ErrorCode.Internal, "GetHierarchy failed.");
            }
        };

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("the sections next to it couldn't be read", warning.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task AFirstNavigateToTheNeighbourSectionThatFails_LeavesTheWindowOnThePage()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(SectionId), Section(After));
        gateway.OnNavigateCall = _ => throw new OneNoteException(ErrorCode.ModalDialogOpen, "A dialog is open.");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        Assert.Equal([(After, "", (int?)0x1001)], gateway.NavigateCalls);
        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains($"couldn't be shown section {After} first, so it stayed on page {Page1}", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFirstNavigateToHungBehindAModalBox_IsUncertain_NotARefusal()
    {
        // #340, Fable F2: a hung call may have moved the window, whatever its code; only OneNote's own refusal means it didn't.
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        gateway.OnNavigateCall = _ => throw HungBox.Call("NavigateTo");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        Assert.Equal(ToolWarnings.PageNotRedrawn, warning.Code);
        Assert.Contains($"may have been left on page {Page2}", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stayed on page", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASecondNavigateToAfterTheNeighbourSectionThatFails_SaysTheWindowWasLeftOnThatSection()
    {
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(SectionId), Section(After));
        var calls = 0;
        gateway.OnNavigateCall = _ => ++calls == 2
            ? throw new OneNoteException(ErrorCode.Internal, "NavigateTo failed.")
            : Task.CompletedTask;

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        Assert.Equal(2, gateway.NavigateCalls.Count);
        Assert.Equal(ToolWarnings.PageNotRedrawn, warning.Code);
        Assert.Contains($"A OneNote window was left on section {After} instead of page {Page1}.", warning.Message, StringComparison.Ordinal);
        Assert.Equal(RedrawBounce.LeftOnOtherPageUserAction, warning.UserAction);
        Assert.Contains("another page or section", warning.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAReadGrant_ANeighbourSectionsWarningNamesTheSectionId_ButNoPageId()
    {
        // AD-21 withholds page IDs; the neighbour section's ID is named either way (section IDs only, AD-9).
        Pages((Page1, 1));
        Window(0x1001, Page1);
        Parent(Section(SectionId), Section(After));
        var calls = 0;
        gateway.OnNavigateCall = _ => ++calls == 2
            ? throw new OneNoteException(ErrorCode.Internal, "NavigateTo failed.")
            : Task.CompletedTask;

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: false, Ct));

        Assert.DoesNotContain(Page1, warning.Message, StringComparison.Ordinal);
        Assert.StartsWith("This page was written", warning.Message, StringComparison.Ordinal);
        Assert.Contains($"A OneNote window was left on section {After} instead of this page.", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APageNoWindowShows_ReadsOnlyTheWindows_AndGivesNoWarning()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page2);

        var warnings = await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct);

        Assert.Empty(warnings);
        Assert.Equal(1, gateway.WindowsCalls);
        Assert.Empty(gateway.Calls);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task AWindowsReadThatFails_WarnsPageNotRedrawn()
    {
        gateway.WindowsFailure = new OneNoteException(ErrorCode.Internal, "Windows failed.");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("windows couldn't be read", warning.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.Calls);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task ASectionReadThatFails_WarnsPageNotRedrawn_WithNoNavigateTo()
    {
        Window(0x1001, Page1);
        gateway.OnGetHierarchy = (_, _) => throw new OneNoteException(ErrorCode.Internal, "GetHierarchy failed.");

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("section's pages couldn't be read", warning.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task ASectionThatDoesntListThePage_WarnsPageNotRedrawn_WithNoNavigateTo()
    {
        Pages((Page2, 1), (Page3, 1));
        Window(0x1001, Page1);

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task AFirstNavigateToThatFails_LeavesTheWindowOnThePage_AndTheOtherWindowsAreStillTried()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        Window(0x1002, Page1);
        var calls = 0;
        gateway.OnNavigateCall = _ => ++calls == 1
            ? throw new OneNoteException(ErrorCode.ModalDialogOpen, "A dialog is open.")
            : Task.CompletedTask;

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        // The first window's second call isn't made: OneNote refused the first, so the window didn't move.
        Assert.Equal([(Page2, "", (int?)0x1001), (Page2, "", 0x1002), (Page1, "", 0x1002)], gateway.NavigateCalls);
        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains($"stayed on page {Page1}", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASecondNavigateToThatFails_SaysTheWindowWasLeftOnTheNextPage_NamingBothIds()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        var calls = 0;
        gateway.OnNavigateCall = _ => ++calls == 2
            ? throw new OneNoteException(ErrorCode.Internal, "NavigateTo failed.")
            : Task.CompletedTask;

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        Assert.Equal(2, gateway.NavigateCalls.Count);
        AssertNotRedrawn(warning, leftOn: Page2);
        Assert.Contains($"A OneNote window was left on page {Page2} instead of page {Page1}.", warning.Message, StringComparison.Ordinal);
        Assert.Equal(RedrawBounce.LeftOnOtherPageUserAction, warning.UserAction);
    }

    [Fact]
    public async Task ACancelBetweenTheTwoCalls_StillMakesTheSecond_OnATokenThatIsntCancelled()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        Window(0x1002, Page1);
        using var client = new CancellationTokenSource();
        var tokens = new List<bool>();
        gateway.OnNavigateCall = token =>
        {
            tokens.Add(token.IsCancellationRequested);
            if (tokens.Count == 1)
            {
                client.Cancel();
            }

            return Task.CompletedTask;
        };

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, client.Token));

        // The first window gets both calls, the second uncancelled; the second window's calls aren't started.
        Assert.Equal([(Page2, "", (int?)0x1001), (Page1, "", 0x1001)], gateway.NavigateCalls);
        Assert.Equal([false, false], tokens);
        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("cancelled", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelBetweenTheTwoCalls_WithASecondThatFails_Warns()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        using var client = new CancellationTokenSource();
        var calls = 0;
        gateway.OnNavigateCall = _ =>
        {
            if (++calls == 1)
            {
                client.Cancel();
                return Task.CompletedTask;
            }

            throw new OneNoteException(ErrorCode.Internal, "NavigateTo failed.");
        };

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, client.Token));

        Assert.Equal(2, gateway.NavigateCalls.Count);
        AssertNotRedrawn(warning, leftOn: Page2);
    }

    [Fact]
    public async Task TheCap_StopsTheRemainingCalls_AndWarns()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        Window(0x1002, Page1);
        gateway.OnNavigateCall = token => Task.Delay(Timeout.Infinite, token); // hangs until the cap

        var warning = Assert.Single(await Bounce(TimeSpan.FromMilliseconds(200)).RunAsync(Page1, SectionId, namesIds: true, Ct));

        // The first call hung past the cap: its second isn't made, nor any call for the other window.
        Assert.Equal([(Page2, "", (int?)0x1001)], gateway.NavigateCalls);
        Assert.Contains("time limit", warning.Message, StringComparison.Ordinal);
        Assert.Contains($"may have been left on page {Page2}", warning.Message, StringComparison.Ordinal);
        Assert.Equal(ToolWarnings.PageNotRedrawn, warning.Code);
    }

    [Fact]
    public async Task AWindowsReadThatHangsPastTheCap_Warns()
    {
        gateway.OnWindowsCall = token => Task.Delay(Timeout.Infinite, token);

        var warning = Assert.Single(await Bounce(TimeSpan.FromMilliseconds(100)).RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("time limit", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAReadGrant_TheWarningNamesNoPageId()
    {
        // AD-21: a write in a protected section with no read grant names nothing inside it, the neighbour page included.
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        var calls = 0;
        gateway.OnNavigateCall = _ => ++calls == 2
            ? throw new OneNoteException(ErrorCode.Internal, "NavigateTo failed.")
            : Task.CompletedTask;

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: false, Ct));

        Assert.Equal(ToolWarnings.PageNotRedrawn, warning.Code);
        Assert.DoesNotContain(Page1, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Page2, warning.Message, StringComparison.Ordinal);
        Assert.StartsWith("This page was written", warning.Message, StringComparison.Ordinal);
        Assert.Contains("A OneNote window was left on the other page instead of this page.", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClientCancelDuringTheWindowsRead_SaysTheCallWasCancelled()
    {
        using var client = new CancellationTokenSource();
        gateway.OnWindowsCall = _ =>
        {
            client.Cancel();
            throw new OperationCanceledException(client.Token);
        };

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, client.Token));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains("the call was cancelled before OneNote's windows were read", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("couldn't be read", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWindowClosedBeforeItsFirstCall_IsSaidToHaveClosed()
    {
        Pages((Page1, 1), (Page2, 1));
        Window(0x1001, Page1);
        gateway.OnGetHierarchy = (_, _) => gateway.Windows.Clear(); // the window closes after the windows read: its handle is unknown

        var warning = Assert.Single(await Bounce().RunAsync(Page1, SectionId, namesIds: true, Ct));

        AssertNotRedrawn(warning, leftOn: null);
        Assert.Contains($"closed before it could be shown page {Page2} first", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stayed on", warning.Message, StringComparison.Ordinal);
    }

    private RedrawBounce Bounce(TimeSpan? cap = null) => new(gateway, cap);

    private void Pages(params (string Id, int Level)[] pages) =>
        gateway.Hierarchies[(SectionId, HierarchyScope.Pages)] =
            $"<one:Section {Ns} name=\"S\" ID=\"{SectionId}\">"
            + string.Concat(pages.Select(p => $"<one:Page ID=\"{p.Id}\" name=\"p\" pageLevel=\"{p.Level}\" />"))
            + "</one:Section>";

    /// <summary>The section's parent is a notebook whose direct children are <paramref name="children"/>, read at <c>Sections</c> scope.</summary>
    private void Parent(params string[] children)
    {
        gateway.Parents[SectionId] = NotebookId;
        gateway.Hierarchies[(NotebookId, HierarchyScope.Sections)] =
            $"<one:Notebook {Ns} name=\"N\" ID=\"{NotebookId}\">" + string.Concat(children) + "</one:Notebook>";
    }

    private static string Section(string id) => $"<one:Section ID=\"{id}\" name=\"s\" />";

    private void Window(ulong handle, string pageId) =>
        gateway.Windows.Add(new OneNoteWindow(handle, gateway.Windows.Count == 0, false, "{N}", string.Empty, SectionId, pageId, false, -1, false));

    private static void AssertNotRedrawn(ToolWarning warning, string? leftOn)
    {
        Assert.Equal(ToolWarnings.PageNotRedrawn, warning.Code);
        Assert.StartsWith($"Page {Page1} was written", warning.Message, StringComparison.Ordinal);
        if (leftOn is null)
        {
            Assert.EndsWith("No window was left on another page or section.", warning.Message, StringComparison.Ordinal);
            Assert.Equal(RedrawBounce.NotRedrawnUserAction, warning.UserAction);
        }
        else
        {
            Assert.Contains($"page {leftOn} instead of page {Page1}", warning.Message, StringComparison.Ordinal);
        }
    }
}
