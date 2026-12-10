using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;
using static OneNoteMcp.Tests.PageWriteCheckTests;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 2.9: <c>update_page_content</c> through the AD-7 write pipeline, one test per row of the plan's I/O matrix,
/// against <see cref="FakeGateway"/> scripted with notebook <c>W</c> (an open section, a password-protected one, a locked
/// one, the recycle bin), the synthetic page <c>synthetic/update-page-Basic.xml</c>, a temporary <c>settings.json</c> and
/// journal folder. Each test has a write lock of its own and checks it is free again after every outcome; refusals in
/// steps 3–5 leave no COM write and no journal entry.
/// </summary>
public sealed class UpdatePageContentToolTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W\";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string ProtectedId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LockedId = "{SL000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string RecycleBinId = "{RBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string DeletedPagesId = "{SDW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string VaultPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000002}";
    private const string LockedPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000003}";
    private const string BinnedPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000004}";
    private const string RecycledSectionId = "{SRW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string UnflaggedBinnedPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000005}";
    private const string FlaggedLivePageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000006}";
    private const string ReadDate = "2026-11-12T00:00:00.000Z";

    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly WriteLock writeLock;
    private readonly PageTextCache cache = PageTextCache.WithDefaults();

    public UpdatePageContentToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);

        gateway.Parents[NotebookId] = string.Empty;
        gateway.Parents[SectionId] = NotebookId;
        gateway.Parents[ProtectedId] = NotebookId;
        gateway.Parents[LockedId] = NotebookId;
        gateway.Parents[RecycleBinId] = NotebookId;
        gateway.Parents[DeletedPagesId] = RecycleBinId;
        gateway.Parents[PageId] = SectionId;
        gateway.Parents[VaultPageId] = ProtectedId;
        gateway.Parents[LockedPageId] = LockedId;
        gateway.Parents[BinnedPageId] = DeletedPagesId;
        gateway.Parents[RecycledSectionId] = RecycleBinId;
        gateway.Parents[UnflaggedBinnedPageId] = RecycledSectionId;
        gateway.Parents[FlaggedLivePageId] = SectionId;
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        Self(SectionId, Section(SectionId, "Open", string.Empty));
        Self(ProtectedId, Section(ProtectedId, "Vault", "encrypted=\"true\""));
        Self(LockedId, Section(LockedId, "Locked vault", "encrypted=\"true\" locked=\"true\""));
        Self(RecycleBinId, $"<one:SectionGroup {Ns} name=\"OneNote_RecycleBin\" ID=\"{RecycleBinId}\" path=\"C:\\notebooks\\W\\OneNote_RecycleBin\" isRecycleBin=\"true\" />");
        Self(DeletedPagesId, Section(DeletedPagesId, "Deleted Pages", "isInRecycleBin=\"true\" isDeletedPages=\"true\""));
        Self(PageId, $"<one:Page {Ns} ID=\"{PageId}\" name=\"Synthetic Update\" />");
        Self(VaultPageId, $"<one:Page {Ns} ID=\"{VaultPageId}\" name=\"Synthetic Update\" />");
        Self(LockedPageId, $"<one:Page {Ns} ID=\"{LockedPageId}\" name=\"Synthetic Update\" />");
        Self(BinnedPageId, $"<one:Page {Ns} ID=\"{BinnedPageId}\" name=\"Synthetic Update\" isInRecycleBin=\"true\" />");
        Self(RecycledSectionId, Section(RecycledSectionId, "Binned section", "isInRecycleBin=\"true\""));
        Self(UnflaggedBinnedPageId, $"<one:Page {Ns} ID=\"{UnflaggedBinnedPageId}\" name=\"Synthetic Update\" />");
        Self(FlaggedLivePageId, $"<one:Page {Ns} ID=\"{FlaggedLivePageId}\" name=\"Synthetic Update\" isInRecycleBin=\"true\" />");
        gateway.Pages[PageId] = Read;
        gateway.Pages[VaultPageId] = Read.Replace(PageId, VaultPageId, StringComparison.Ordinal);
        Grant();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => temp.Combine("journal");

    private SettingsStore Store => new(temp.Combine("settings.json"), Folder);

    public void Dispose() => temp.Dispose();

    // --- The matrix ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnEditOfAPageWithAnAttachment_KeepsNoCopy_ItsEntryListsTheFileAsBefore()
    {
        // Backlog 40 Q1: update_page_content never copies, even with a copier that could.
        var oneNoteTemp = temp.Combine("onenote-temp");
        Directory.CreateDirectory(oneNoteTemp);
        var attachment = Path.Combine(oneNoteTemp, "{" + Guid.NewGuid().ToString("D") + "}.bin");
        File.WriteAllText(attachment, "hello");
        copies = new AttachmentCopies(null, () => oneNoteTemp, () => null, _ => long.MaxValue);
        var page = XDocument.Parse(Read);
        page.Descendants(One + "OEChildren").First().Add(
            new XElement(One + "OE", new XAttribute("objectID", G(95)),
                new XElement(One + "InsertedFile", new XAttribute("pathCache", attachment), new XAttribute("preferredName", "x.txt"))));
        gateway.Pages[PageId] = page.ToString();
        AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");

        Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), null, cancellationToken: Ct));

        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.Null(entry.KeptFiles);
        var file = Assert.Single(entry.MissingBinary, m => m.Kind == MissingBinary.AttachmentKind);
        Assert.Null(file.Reason);
        Assert.False(Directory.Exists(Path.Combine(Folder, JournalFiles.FilesFolderName)));
    }

    [Fact]
    public async Task FreshEdit_IsOk_WithOneJournalEntry_TheCallersDateGoesToCom_AndMetaBasisComesFromTheReadBack()
    {
        cache.Set(PageId, DateTimeOffset.UnixEpoch, "cached text", long.MaxValue);
        var sent = Sent(EditedOutlineB());
        var written = AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");

        // The same instant as the read's date, written differently: compared as UTC instants, passed to COM unchanged.
        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(date: "2026-11-12T00:00:00Z"), cancellationToken: Ct));

        var (xml, date) = Assert.Single(gateway.UpdateCalls);
        // Backlog 2: the caller's XML, less z; backlog 45: plus the page's definition of the style its OEs use.
        Assert.Equal(Sent(BasicDef(1) + EditedOutlineB().Replace(" z=\"1\"", string.Empty, StringComparison.Ordinal)), xml);
        Assert.Equal("2026-11-12T00:00:00Z", date);
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        var basis = root.GetProperty("meta").GetProperty("basis");
        Assert.Equal(PageBasis.From(written).PageHash, basis.GetProperty("pageHash").GetString());
        Assert.Equal("2026-11-12T00:05:00.000Z", basis.GetProperty("lastModifiedTime").GetString());
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.Equal("update_page_content", entry.Operation);
        Assert.Equal(nameof(OperationClass.PageWrite), entry.OperationClass);
        Assert.Equal(root.GetProperty("meta").GetProperty("correlationId").GetString(), entry.CorrelationId);
        Assert.Equal(entry.EntryId.ToString("D"), root.GetProperty("meta").GetProperty("journalEntryId").GetString()); // 2.11 Q1
        Assert.False(cache.TryGet(PageId, DateTimeOffset.UnixEpoch, out _));
        Assert.Equal(root.GetProperty("meta").GetProperty("correlationId").GetString(), Assert.Single(holds).CorrelationId);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task TheColourSwitchsOutcome_BecomesItsWarnings_EachOnce_NamingNoColour()
    {
        // Backlog 59 (AD-7, AD-9): the gateway returns what the page-background switch did; the pipeline warns.
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.ColoursMayChange | ColourSwitchOutcome.PageBackgroundLeftLight);
        AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        var warnings = root.GetProperty("warnings").EnumerateArray().ToList();
        Assert.Equal(["coloursMayChange", "pageBackgroundLeftLight"], warnings.Select(w => w.GetProperty("code").GetString()));
        Assert.Contains("View › Switch Background", warnings[1].GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.All(warnings, w => Assert.DoesNotContain("#", w.GetProperty("message").GetString(), StringComparison.Ordinal));
        Assert.True(root.GetProperty("meta").TryGetProperty("basis", out _)); // the write stands, with its read-back
        await AssertLockFreeAsync();
    }

    // --- AD-11's redraw bounce (backlog 62); the bounce's own rows are in RedrawBounceTests ------------------------------

    [Fact]
    public async Task ASwitchDone_WithThePageOnScreen_BouncesItsWindow_AfterTheLockIsReleased_WithNoWarning()
    {
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.SwitchDone);
        AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");
        OnScreen();
        var lockFreeAtBounce = new List<bool>();
        gateway.OnNavigateCall = async _ =>
        {
            try
            {
                using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(500), Ct);
                lockFreeAtBounce.Add(true);
            }
            catch (OneNoteException)
            {
                lockFreeAtBounce.Add(false);
            }
        };

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        Assert.Empty(Codes(root));
        Assert.Equal([(NextPageId, "", (int?)0x2001), (PageId, "", 0x2001)], gateway.NavigateCalls);
        Assert.Equal([true, true], lockFreeAtBounce);
        Assert.True(root.GetProperty("meta").TryGetProperty("basis", out _));
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData(ColourSwitchOutcome.None)] // not needed, or the setting keepColoursInDarkMode is off
    [InlineData(ColourSwitchOutcome.ColoursMayChange)] // the set failed, or another live process's marker
    [InlineData(ColourSwitchOutcome.PageBackgroundLeftLight)] // the put-back failed
    [InlineData(ColourSwitchOutcome.ColoursMayChange | ColourSwitchOutcome.PageBackgroundLeftLight)]
    public async Task ASwitchNotDone_ReadsNoWindows(ColourSwitchOutcome outcome)
    {
        gateway.UpdateOutcomes.Enqueue(outcome);
        AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");
        OnScreen();

        Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        Assert.Equal(0, gateway.WindowsCalls);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task AFailedWrite_IsTheErrorAsBefore_WithNoBounce()
    {
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.SwitchDone);
        gateway.UpdateFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "UpdatePageContent failed: a dialog is open.", unchecked((int)0x80042030));
        OnScreen();

        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), nameof(ErrorCode.ModalDialogOpen));

        Assert.Equal(0, gateway.WindowsCalls);
        Assert.Empty(gateway.NavigateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AWindowsReadThatFails_LeavesTheWriteOk_WithPageNotRedrawn_AfterTheWritesOwnWarnings()
    {
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.SwitchDone | ColourSwitchOutcome.ColoursMayChange);
        AfterWrite(p => SetText(p, 41, "changed"), "2026-11-12T00:05:00.000Z");
        gateway.WindowsFailure = new OneNoteException(ErrorCode.ComUnavailable, "Windows failed.");

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        Assert.Equal(["coloursMayChange", "pageNotRedrawn"], Codes(root));
        Assert.Contains(PageId, Warning(root, "pageNotRedrawn"), StringComparison.Ordinal);
        Assert.True(root.GetProperty("meta").TryGetProperty("basis", out _));
        await AssertLockFreeAsync();
    }

    private const string NextPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000062}";

    /// <summary>Backlog 62: one window shows the page, and its section lists it with a page after it.</summary>
    private void OnScreen()
    {
        gateway.Hierarchies[(SectionId, HierarchyScope.Pages)] =
            $"<one:Section {Ns} name=\"Open\" ID=\"{SectionId}\"><one:Page ID=\"{PageId}\" name=\"a\" pageLevel=\"1\" /><one:Page ID=\"{NextPageId}\" name=\"b\" pageLevel=\"1\" /></one:Section>";
        gateway.Windows.Add(new OneNoteWindow(0x2001, true, true, NotebookId, string.Empty, SectionId, PageId, false, -1, false));
    }

    [Fact]
    public async Task ASectionMovedToAnotherGrantedNotebookAfterStep1_IsWriteNotGranted_Retryable_NothingWritten()
    {
        // Backlog 18 (AD-7, story 3.12): step 1 granted W; before the lock the page's section moves to X, granted too.
        Grant();
        NotebookMoveKit.AddGrantedX(gateway, Store, clock);
        var moved = NotebookMoveKit.MoveOnRead(gateway, NotebookId, HierarchyScope.Self, () => gateway.Parents[SectionId] = NotebookMoveKit.XId);

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "WriteNotGranted");

        Assert.True(moved.Moved(), "the section never moved: the test's trigger read didn't happen");
        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(WriteAccess.NotebookChangedUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task StaleHash_IsStaleWrite_WithNoSnapshot_AndNoComWrite()
    {
        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(hash: (G(40), new string('0', 64))), cancellationToken: Ct), "StaleWrite");

        Assert.Contains(G(40), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AStalePageLevelImage_IsStaleWrite_NamingIt_NotOnlyThePageWideCheck()
    {
        // Backlog 5: an image placed on the page, outside every Outline, has its own hash. The page's date is unchanged,
        // as for a page that isn't open in OneNote, so only that hash can catch the change.
        var read = WithPageImage(Read, width: "40.0");
        var basis = PageBasis.From(read);
        gateway.Pages[PageId] = WithPageImage(Read, width: "80.0");
        var image = XDocument.Parse(read).Descendants(One + "Image").Single(e => (string?)e.Attribute("objectID") == G(70));
        image.Element(One + "Position")!.SetAttributeValue("x", "500.0");

        var error = Error(
            await Tool().UpdatePageContent(PageId, Sent(image.ToString(SaveOptions.DisableFormatting)), new PageBasisArgument(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes), cancellationToken: Ct),
            "StaleWrite");

        Assert.Contains(G(70), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TextBesideARecording_IsWrittenOnAFreshBasis_ThoughOneNoteRenamedItsTempCopy(bool resendPaths)
    {
        // Backlog 34 (measured 2026-11-28, backlog 24 D184): the write's own read shows a new pathCache, and nothing else differs.
        var issued = new IssuedPathCaches();
        gateway.Pages[PageId] = WithRecording(Read, temp.Combine("{1}.bin"));
        var read = await new GetPageContentUseCase(gateway, Services(gateway).ReadAccess, issued).ExecuteAsync(new ToolCallContext("r"), PageId, false, Ct);
        gateway.Pages[PageId] = WithRecording(Read, temp.Combine("{2}.bin"));
        var outline = XDocument.Parse(OutlineOf(read.Xml!, 40)).Root!;
        outline.Descendants(One + "T").First().ReplaceNodes(new XCData("Edited beside the recording"));
        if (!resendPaths)
        {
            var recording = outline.Descendants(One + "MediaFile").Single();
            recording.Attribute("pathCache")!.Remove();
            recording.Attribute("pathSource")!.Remove();
        }

        var basis = PageBasis.From(read.Xml!);
        var prompt = new FakePrompt();
        var success = await UseCase(issued: issued).ExecuteAsync(
            new ToolCallContext("c", Prompt: prompt), PageId, Sent(outline.ToString(SaveOptions.DisableFormatting)), new PageWriteBasis(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes), null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Empty(success.Warnings);
        Assert.Single(gateway.UpdateCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordingResentExactlyAsRead_AsksNothing_OnlyWithTheReadsMemory(bool remembered)
    {
        // Backlog 49 (live 2026-12-02: no dialog through the server): pathSource matches the write's own read, and the
        // pathCache OneNote renamed since is one this server's read returned. Spike 46's rig wrote without that memory and
        // was refused. The attachment's twins are AnAttachmentResentAsAReadReturnedIt_NeedsNoDialog_ThoughOneNoteRenamedItsTempCopy
        // and AnAttachmentWithATempNameNoReadReturned_StillAsks.
        var issued = new IssuedPathCaches();
        gateway.Pages[PageId] = WithRecording(Read, temp.Combine("{1}.bin"));
        var read = await new GetPageContentUseCase(gateway, Services(gateway).ReadAccess, remembered ? issued : null).ExecuteAsync(new ToolCallContext("r"), PageId, false, Ct);
        gateway.Pages[PageId] = WithRecording(Read, temp.Combine("{2}.bin"));
        var basis = PageBasis.From(read.Xml!);
        var prompt = new FakePrompt();
        var call = UseCase(issued: issued).ExecuteAsync(
            new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(read.Xml!, 40)), new PageWriteBasis(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes), null, Ct);

        if (remembered)
        {
            var success = await call;
            Assert.Empty(prompt.Order);
            Assert.Empty(success.Warnings);
            Assert.Single(gateway.UpdateCalls);
        }
        else
        {
            await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => call);
            Assert.Single(prompt.FileQuestions);
            await AssertRefusedAsync();
        }
    }

    [Fact]
    public async Task ARecordingGoneAfterTheWrite_IsOk_WithMediaLost_AndItsEntryIsBinaryIncomplete()
    {
        // Phill, 2026-11-28 (backlog 34): as imageLost, and the journal entry doesn't hold the recording's bytes.
        var page = WithRecording(Read, temp.Combine("{1}.bin"));
        gateway.Pages[PageId] = page;
        gateway.OnUpdate = _ => gateway.Pages[PageId] = page.Replace("MediaFile", "InsertedFile", StringComparison.Ordinal);
        var basis = PageBasis.From(page);

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(OutlineOf(page, 40)), new PageBasisArgument(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes), cancellationToken: Ct));

        Assert.Equal(["mediaLost"], Codes(root));
        Assert.Contains(G(40), Warning(root, "mediaLost"), StringComparison.Ordinal);
        Assert.Contains("1 media file(s)", Warning(root, "mediaLost"), StringComparison.Ordinal);
        var userAction = root.GetProperty("warnings")[0].GetProperty("userAction").GetString();
        Assert.StartsWith("Re-read the page first", userAction, StringComparison.Ordinal);
        Assert.Contains("doesn't hold the audio", userAction, StringComparison.Ordinal);
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.False(entry.BinaryComplete);
        Assert.Contains(new MissingBinary("media", G(96), null), entry.MissingBinary);
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_ALostRecording_IsMediaLost_WithCountsOnly()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE><one:MediaFile preferredName=\"talk.wma\" /></one:OE></one:OEChildren></one:Outline>", VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XElement(One + "T", "gone"))))));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, new PageWriteBasis(ReadDate), null, Ct);

        Assert.Equal(["mediaLost", "readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.Contains("1 fewer media file(s)", success.Warnings[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("Re-read the page first", success.Warnings[0].UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("{B0}", success.Warnings[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dropped.wav", false)]
    [InlineData("renamed.wav", true)]
    public async Task APageLevelMediaFile_IsCheckedByItsOwnHash_WhichANewTempCopyDoesntMove(string nameNow, bool stale)
    {
        // Backlog 34 (Phill, 2026-11-28): hashed like a page-level image. The page's date is unchanged, so only that hash can catch the rename.
        var issued = new IssuedPathCaches();
        gateway.Pages[PageId] = WithPageMedia("{1}.bin", "dropped.wav");
        var read = await new GetPageContentUseCase(gateway, Services(gateway).ReadAccess, issued).ExecuteAsync(new ToolCallContext("r"), PageId, false, Ct);
        gateway.Pages[PageId] = WithPageMedia("{2}.bin", nameNow);
        var media = XDocument.Parse(read.Xml!).Descendants(One + "MediaFile").Single();
        media.Element(One + "Position")!.SetAttributeValue("x", "500.0");
        var basis = PageBasis.From(read.Xml!);

        var call = UseCase(issued: issued).ExecuteAsync(
            new ToolCallContext("c", Prompt: new FakePrompt()), PageId, Sent(media.ToString(SaveOptions.DisableFormatting)), new PageWriteBasis(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes), null, Ct);

        if (stale)
        {
            var error = await Assert.ThrowsAsync<OneNoteException>(() => call);
            Assert.Equal(ErrorCode.StaleWrite, error.Code);
            Assert.Contains(G(73), error.Message, StringComparison.Ordinal);
            await AssertRefusedAsync();
        }
        else
        {
            var success = await call;
            Assert.Empty(success.Warnings);
            Assert.Single(gateway.UpdateCalls);
        }
    }

    /// <summary>The page with a page-level media file <c>73</c>, its temp copy named <paramref name="cache"/>.</summary>
    private string WithPageMedia(string cache, string name)
    {
        var root = XDocument.Parse(Read);
        root.Root!.Add(new XElement(One + "MediaFile", new XAttribute("objectID", G(73)), new XAttribute("pathCache", temp.Combine(cache)), new XAttribute("pathSource", temp.Combine("dropped.wav")), new XAttribute("preferredName", name),
            new XElement(One + "Position", new XAttribute("x", "400.0"), new XAttribute("y", "86.4"), new XAttribute("z", "3")),
            new XElement(One + "Size", new XAttribute("width", "80.0"), new XAttribute("height", "20.0"))));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary><paramref name="page"/> with a new OE <c>96</c> in Outline <c>40</c> holding a recording as OneNote writes it, its temp copy at <paramref name="cache"/>.</summary>
    private string WithRecording(string page, string cache)
    {
        var root = XDocument.Parse(page);
        var outline = root.Descendants(One + "Outline").Single(o => (string?)o.Attribute("objectID") == G(40));
        outline.Element(One + "OEChildren")!.Add(new XElement(One + "OE", new XAttribute("objectID", G(96)),
            new XElement(One + "MediaFile", new XAttribute("pathCache", cache), new XAttribute("pathSource", temp.Combine("talk.wma")), new XAttribute("preferredName", "talk.wma"))));
        return root.ToString();
    }

    /// <summary><paramref name="page"/> with a page-level image <c>70</c> (outside every Outline) of the given width.</summary>
    private static string WithPageImage(string page, string width)
    {
        var root = XDocument.Parse(page);
        root.Root!.Add(new XElement(One + "Image", new XAttribute("objectID", G(70)), new XAttribute("format", "png"),
            new XElement(One + "Position", new XAttribute("x", "400.0"), new XAttribute("y", "86.4"), new XAttribute("z", "3")),
            new XElement(One + "Size", new XAttribute("width", width), new XAttribute("height", "40.0")),
            new XElement(One + "CallbackID", new XAttribute("callbackID", G(80)))));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    [Fact]
    public async Task MovedDate_MatchingPageHash_IsWritten_WithStep3sDate_AndWarnsDateMoved()
    {
        // Spine AD-17 "A date that moved with nothing else": OneNote moved the date, the page's content didn't change.
        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(date: "2026-11-11T23:00:00.000Z"), cancellationToken: Ct));

        Assert.Equal(["dateMoved"], Codes(root));
        Assert.Equal(ReadDate, Assert.Single(gateway.UpdateCalls).ExpectedLastModified);
        Assert.Single(Directory.GetFiles(Folder));
        var warning = root.GetProperty("warnings")[0];
        var message = warning.GetProperty("message").GetString()!;
        Assert.Contains(PageId, message, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-11-1", message, StringComparison.Ordinal);
        Assert.Equal(PageWrite.DateMovedUserAction, warning.GetProperty("userAction").GetString());
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task MovedDate_DifferentPageHash_IsStaleWrite_WithNoComWrite()
    {
        var basis = BasisArgument(date: "2026-11-11T23:00:00.000Z") with { PageHash = new string('1', 64) };

        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), basis, cancellationToken: Ct), "StaleWrite");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task MovedDate_NoPageHash_IsStaleWrite_WithNoComWrite()
    {
        var basis = BasisArgument(date: "2026-11-11T23:00:00.000Z") with { PageHash = null };

        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), basis, cancellationToken: Ct), "StaleWrite");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task MovedDate_MatchingPageHash_AStaleTarget_IsStaleWrite_WithNoComWrite()
    {
        var basis = BasisArgument(date: "2026-11-11T23:00:00.000Z", hash: (G(40), new string('0', 64)));

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), basis, cancellationToken: Ct), "StaleWrite");

        Assert.Contains(G(40), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ABasisDateThatIsntADate_IsInvalidArgument()
    {
        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(date: "yesterday"), cancellationToken: Ct), "InvalidArgument");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task NoBasis_RunsWithStep3sDate_AndWarnsNoBasis()
    {
        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), cancellationToken: Ct));

        Assert.Equal(ReadDate, Assert.Single(gateway.UpdateCalls).ExpectedLastModified);
        Assert.Equal(["noBasis"], Codes(root));
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task PartialBasis_AMissingHash_SkipsThatCheck_AndWarnsPartialBasis()
    {
        var basis = new PageBasisArgument(ReadDate, null, new Dictionary<string, string>());

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), basis, cancellationToken: Ct));

        Assert.Equal(["partialBasis"], Codes(root));
        Assert.Contains(G(40), Warning(root, "partialBasis"), StringComparison.Ordinal);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task PartialBasis_AMissingDate_TakesStep3sDate()
    {
        var current = PageBasis.From(Read);
        var basis = new PageBasisArgument(null, null, current.ElementHashes);

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), basis, cancellationToken: Ct));

        Assert.Equal(["partialBasis"], Codes(root));
        Assert.Equal(ReadDate, Assert.Single(gateway.UpdateCalls).ExpectedLastModified);
    }

    [Fact]
    public async Task HashesForUnsentElements_AreIgnored()
    {
        // Outline A changed since the read (its hash in the basis is stale), but only Outline B is sent.
        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(hash: (G(20), new string('0', 64))), cancellationToken: Ct));

        Assert.Empty(Codes(root));
    }

    [Fact]
    public async Task OeOmitted_IsInvalidArgument_WithItsOwnUserAction()
    {
        var error = Error(await Tool().UpdatePageContent(PageId, Sent(OutlineAsRead(40, o => Drop(o, 42))), BasisArgument(), cancellationToken: Ct), "InvalidArgument");

        Assert.Equal(UpdatePageContentWrite.OmittedUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains(G(42), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task OeRemoved_ByName_IsOk()
    {
        var body = OutlineAsRead(40, o => Drop(o, 42));
        AfterWrite(p => Drop(p, 42));

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(body), BasisArgument(), [G(42)], Ct));

        Assert.Empty(Codes(root));
        Assert.Equal(Sent(BasicDef(1) + body.Replace(" z=\"1\"", string.Empty, StringComparison.Ordinal)), Assert.Single(gateway.UpdateCalls).PageXml);
    }

    [Fact]
    public async Task AnOutlineWithItsLastOesRemoved_IsInvalidArgument_NamingDeletePageContent()
    {
        // Backlog 51: before, the schema gate refused it with no hint.
        var sent = Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.RemoveNodes()));

        var error = Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), [G(41), G(42)], Ct), "InvalidArgument");

        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains("delete_page_content", userAction, StringComparison.Ordinal);
        Assert.Contains($"objectId {G(40)}", userAction, StringComparison.Ordinal);
        Assert.Contains(G(40), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnOutlineSentWithNoList_AndEveryOeRemoved_IsInvalidArgument_NamingDeletePageContent()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.Remove()));

        var error = Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), [G(41), G(42)], Ct), "InvalidArgument");

        Assert.Contains($"delete_page_content with objectId {G(40)}", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnOeWithAnEmptyNestedList_IsInvalidArgument_ToLeaveTheListOut()
    {
        var sent = Sent(OutlineAsRead(20, o => Drop(o, 22)));

        var error = Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), [G(22)], Ct), "InvalidArgument");

        Assert.Equal(UpdatePageContentWrite.EmptyOeChildrenUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains(G(21), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnOeSentWithoutItsNestedList_AndTheNestedOeRemoved_IsOk()
    {
        var body = OutlineAsRead(20, o => o.Descendants().Single(e => (string?)e.Attribute("objectID") == G(21)).Element(One + "OEChildren")!.Remove());
        AfterWrite(p => Drop(p, 22));

        Ok(await Tool().UpdatePageContent(PageId, Sent(body), BasisArgument(), [G(22)], Ct));

        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task XmlThatIsntWellFormed_IsStillInvalidXml_BeforeCom()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.RemoveNodes())) + "<";

        Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), [G(41), G(42)], Ct), "InvalidXml");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnEmptyOutlineNotOnThePage_GetsNoDeletePageContentAdvice()
    {
        // Its objectID isn't one of this page's Outlines, so the schema gate speaks, as before backlog 51.
        var sent = Sent(OutlineAsRead(40, o => { o.SetAttributeValue("objectID", G(77)); o.Element(One + "OEChildren")!.RemoveNodes(); }));

        var error = Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct), "InvalidXml");

        Assert.DoesNotContain("delete_page_content", error.ToString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANewEmptyOutline_IsStillInvalidXml()
    {
        Error(await Tool().UpdatePageContent(PageId, Sent("<one:Outline><one:OEChildren /></one:Outline>"), BasisArgument(), cancellationToken: Ct), "InvalidXml");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task SentPositions_ReachComWithoutZ_KeepingXAndY()
    {
        // Backlog 2 (Z probe 57): Outline B as read carries z="1"; the new Outline's Position has none.
        var outlineB = EditedOutlineB();
        Assert.Contains("z=\"1\"", outlineB, StringComparison.Ordinal);
        var sent = Sent(outlineB + "<one:Outline><one:Position x=\"36.0\" y=\"300.0\" /><one:OEChildren><one:OE><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>");
        AfterWrite(p => SetText(p, 41, "changed"));

        Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        var positions = XDocument.Parse(Assert.Single(gateway.UpdateCalls).PageXml).Descendants(One + "Position").ToList();
        Assert.Equal(2, positions.Count);
        Assert.All(positions, p => Assert.Null(p.Attribute("z")));
        Assert.Equal(["36.0|200.0", "36.0|300.0"], positions.Select(p => $"{(string?)p.Attribute("x")}|{(string?)p.Attribute("y")}"));
    }

    [Fact]
    public async Task ABadZ_IsStillInvalidXml_BeforeCom()
    {
        // Backlog 2: the schema gate runs on the caller's XML, before z is cut.
        var sent = Sent(EditedOutlineB().Replace("z=\"1\"", "z=\"-1\"", StringComparison.Ordinal));

        Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct), "InvalidXml");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task UnknownObjectId_IsUnknownObjectId()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("objectID", G(77))));

        Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct), "UnknownObjectId");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task RootIdThatIsntThePage_IsInvalidArgument()
    {
        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB(), VaultPageId), BasisArgument(), cancellationToken: Ct), "InvalidArgument");

        Assert.Equal(UpdatePageContentWrite.PageIdUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task BadSchema_IsInvalidXml_WithLineAndPositionOnly()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE objectID=\"secret-value\"><one:T>secret text</one:T></one:OE></one:OEChildren></one:Outline>");

        var error = Error(await Tool().UpdatePageContent(PageId, sent, cancellationToken: Ct), "InvalidXml");

        var message = error.GetProperty("message").GetString()!;
        Assert.Matches(@"line \d+, position \d+ \(one:OE\)", message);
        Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnIgnoredQuickStyleIndex_IsOk_WithReadBackDiffers()
    {
        // OneNote drops a changed quickStyleIndex on an existing OE (spike 2.2 constraint 7): the page reads back as before.
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("quickStyleIndex", "0")));

        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        var message = Warning(root, "readBackDiffers");
        Assert.Contains(G(41), message, StringComparison.Ordinal);
        Assert.Contains("quickStyleIndex", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOeComingBackUnderANewId_SaysItIsExpected_OnlyWhenItHoldsATable(bool table)
    {
        // Backlog 52 (spike 46; live check 2026-12-03): OneNote gives the OE holding a table a new objectID on every write of its
        // Outline; the table and its cells keep theirs. That is said to be expected, with no re-read; any other OE keeps the old text.
        static void Tabled(XElement oe)
        {
            oe.Elements(One + "T").Remove();
            oe.Add(new XElement(One + "Table",
                new XElement(One + "Columns", new XElement(One + "Column", new XAttribute("index", "0"), new XAttribute("width", "80"))),
                new XElement(One + "Row", new XElement(One + "Cell", new XElement(One + "OEChildren", new XElement(One + "OE", new XElement(One + "T", "a1")))))));
        }

        XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o => { if (table) { Tabled(Oe41(o)); } }));
        AfterWrite(p =>
        {
            var oe = Oe41(p);
            if (table)
            {
                Tabled(oe);
            }

            oe.SetAttributeValue("objectID", G(91));
        });

        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        var warning = root.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("code").GetString() == "readBackDiffers");
        var message = warning.GetProperty("message").GetString()!;
        Assert.Contains($"came back as {G(91)}", message, StringComparison.Ordinal);
        Assert.Equal(table, message.Contains("as expected", StringComparison.Ordinal));
        Assert.Equal(table ? UpdatePageContentWrite.TableOeUserAction : UpdatePageContentWrite.ReadBackUserAction, warning.GetProperty("userAction").GetString());
    }

    [Fact]
    public async Task AnImageGoneAfterTheWrite_IsOk_WithImageLost()
    {
        AfterWrite(p => p.Descendants(One + "Image").Single().ReplaceWith(new XElement(One + "T", "gone")));

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(OutlineAsRead(20)), BasisArgument(), cancellationToken: Ct));

        Assert.Equal(["imageLost"], Codes(root));
        Assert.Contains(G(20), Warning(root, "imageLost"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReadBackThatThrows_IsOk_WithReadBackFailed_AndNoBasis(bool cancelled)
    {
        Exception failure = cancelled ? new OperationCanceledException() : new OneNoteException(ErrorCode.ComBusy, "busy");
        gateway.OnUpdate = _ => gateway.PageFailures[PageId] = failure;

        var root = Ok(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        Assert.Equal(["readBackFailed"], Codes(root));
        Assert.False(root.GetProperty("meta").TryGetProperty("basis", out _));
        Assert.Single(gateway.UpdateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ReadBack_RunsUnderTheLock_AfterTheCall()
    {
        // Step 3's read, the snapshot's piBinaryData read, then the read-back, with the write lock still held (AD-18).
        var lockHeldAtReadBack = false;
        var reads = 0;
        var probe = new ProbingGateway(gateway, async () =>
        {
            if (++reads == 3)
            {
                var busy = await Assert.ThrowsAsync<OneNoteException>(() => writeLock.AcquireAsync("held?", TimeSpan.FromMilliseconds(100), Ct));
                lockHeldAtReadBack = busy.Code == ErrorCode.ComBusy;
            }
        });

        var root = Ok(await Tool(probe).UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct));

        Assert.Empty(Codes(root));
        Assert.True(lockHeldAtReadBack);
        Assert.Equal([(PageId, PageInfo.Basic), (PageId, PageInfo.BinaryData), (PageId, PageInfo.Basic)], gateway.PageCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_IsOk_NeverAsks_NamesNothingInsideThePage_AndSaysTheReadBackIsWithheld()
    {
        var prompt = new FakePrompt();
        var sent = Sent(NewOutline("alignment=\"right\""), VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XElement(One + "T", "new"))))));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, sent, null, null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Null(success.Meta.Basis);
        Assert.Equal(["noBasis", "readBackDiffers", "readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.All(success.Warnings, w => Assert.DoesNotContain("{B0}", w.Message, StringComparison.Ordinal));
        Assert.Contains("1 style or attribute difference(s)", success.Warnings[1].Message, StringComparison.Ordinal);
        Assert.DoesNotMatch("[0-9]", success.Warnings[2].Message.Replace(VaultPageId, string.Empty, StringComparison.Ordinal));
        Assert.Single(gateway.UpdateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AStyledWrite_WhereOneNoteOnlyAddedItsDefaultFont_HasNoReadBackDiffers()
    {
        // Backlog 60, measured 2026-12-03: OneNote adds its default font to every styled OE it writes.
        static XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o => Oe41(o).SetAttributeValue("style", "color:#538135")));
        AfterWrite(p => Oe41(p).SetAttributeValue("style", "font-family:Aptos;font-size:11.0pt;color:#538135"));

        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        Assert.Empty(Codes(root));
    }

    [Fact]
    public async Task AStyleColourOneNoteChanged_IsReadBackDiffers_NamingThePropertyAndBothValues()
    {
        static XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o => Oe41(o).SetAttributeValue("style", "color:#538135;font-weight:bold")));
        AfterWrite(p => Oe41(p).SetAttributeValue("style", "font-family:Aptos;color:#7BB955"));

        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        Assert.Equal(["readBackDiffers", "readBackDiffers"], Codes(root));
        var messages = root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("message").GetString()!).ToList();
        Assert.Equal($"On page {PageId}, OneNote changed the style property color sent on {G(41)}: sent #538135, read back #7BB955.", messages[0]);
        Assert.Equal($"On page {PageId}, OneNote didn't apply the style property font-weight sent on {G(41)}: sent bold, not read back.", messages[1]);
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_AStyleOneNoteChanged_IsCountsOnly_WithNoValues()
    {
        var sent = Sent(NewOutline("style=\"color:#538135\""), VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XAttribute("style", "color:#7BB955"), new XElement(One + "T", "new"))))));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, new PageWriteBasis(ReadDate), null, Ct);

        Assert.Equal(["readBackDiffers", "readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.Contains("1 style or attribute difference(s) OneNote changed, added or didn't apply", success.Warnings[0].Message, StringComparison.Ordinal);
        Assert.All(success.Warnings, w =>
        {
            Assert.DoesNotContain("{B0}", w.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("538135", w.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("7BB955", w.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("color", w.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_TwoStylePropertiesThatDiffer_CountAsTwoDifferences()
    {
        var sent = Sent(NewOutline("style=\"color:#538135;font-weight:bold\""), VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XAttribute("style", "color:#7BB955"), new XElement(One + "T", "new"))))));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, new PageWriteBasis(ReadDate), null, Ct);

        Assert.Equal(["readBackDiffers", "readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.Contains("2 style or attribute difference(s) OneNote changed, added or didn't apply", success.Warnings[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("font-weight", success.Warnings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_AReadBackWithNoDifference_StillSaysItIsWithheld()
    {
        var sent = Sent(NewOutline(string.Empty), VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XElement(One + "T", "new"))))));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, new PageWriteBasis(ReadDate), null, Ct);

        Assert.Equal(["readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.Null(success.Meta.Basis);
    }

    [Fact]
    public async Task ProtectedWithAOnceWindowOpenedDuringTheCall_NoHashOrObjectId_IsCountsOnly_Withheld_AndNoMetaBasis()
    {
        // Backlog 9: step 3's NamesIds (PageWrite l.118) counts a grant only from when it was given, so a window opened under
        // the lock, after step 1 passed and before that check, degrades the write as if there were none.
        var readAccess = NewReadAccess(gateway);
        var opened = MidCallGrant.OpenWindowDuringCall(gateway, clock, readAccess, VaultSection(), "Vault", MidCallGrant.UnderTheLock(writeLock));
        var sent = Sent(NewOutline("alignment=\"right\""), VaultPageId);
        VaultAfterWrite(p => p.Add(new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), new XElement(One + "T", "new"))))));

        var success = await UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct);

        Assert.True(opened());
        Assert.Single(holds);
        Assert.Null(success.Meta.Basis);
        Assert.Equal(["noBasis", "readBackDiffers", "readBackWithheld"], success.Warnings.Select(w => w.Code));
        Assert.All(success.Warnings, w => Assert.DoesNotContain("{B0}", w.Message, StringComparison.Ordinal));
        Assert.Contains("1 style or attribute difference(s)", success.Warnings[1].Message, StringComparison.Ordinal);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ProtectedWithAOnceWindowOpenedDuringTheCall_AnObjectId_IsReadNotGranted_ARetryWrites()
    {
        // Backlog 9: a grant opened after the call's start is no grant; the retry starts inside the window and passes.
        var readAccess = NewReadAccess(gateway);
        var opened = MidCallGrant.OpenWindowDuringCall(gateway, clock, readAccess, VaultSection(), "Vault");
        var sent = Sent(OutlineAsRead(40), VaultPageId);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, [], Ct));

        Assert.True(opened());
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Equal(UpdatePageContentWrite.ReadFirstUserAction, ex.UserAction);
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();

        gateway.OnGetHierarchy = null;
        var success = await UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, [], Ct);
        Assert.Single(gateway.UpdateCalls);
        Assert.DoesNotContain("readBackWithheld", success.Warnings.Select(w => w.Code));
    }

    [Fact]
    public async Task ProtectedWithAOnceWindowReGivenUnderTheLock_AnObjectId_IsReadNotGranted_ByTheRecheck()
    {
        // Backlog 9, Q1 (a): step 1 passes on the window held at the call's start; under the lock it has ended and a new
        // one was opened, given after the start, so step 3's recheck (PageWrite l.118) refuses before the page is read.
        var readAccess = NewReadAccess(gateway);
        var opened = await MidCallGrant.RegiveWindowUnderTheLockAsync(gateway, clock, readAccess, VaultSection(), "Vault", writeLock);
        var sent = Sent(OutlineAsRead(40), VaultPageId);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, [], Ct));

        Assert.True(opened());
        Assert.Single(holds);
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    private HierarchyNode VaultSection() => HierarchyNode.Root(gateway.Hierarchies[(ProtectedId, HierarchyScope.Self)]);

    // --- Date-only basis without a read grant (AD-17 as amended by 5.2; Phill, 2026-11-12, story 2.9 security review) --

    public static TheoryData<string> OraclesWithoutAReadGrant => ["existing objectID", "element hash", "pageHash", "removeObjectIds", "objectID on a new element"];

    [Theory]
    [MemberData(nameof(OraclesWithoutAReadGrant))]
    public async Task ProtectedWithoutAReadGrant_AnyHashObjectIdOrRemoval_IsReadNotGranted_BeforeThePageIsRead(string oracle)
    {
        var prompt = new FakePrompt();
        var (xml, basis, remove) = oracle switch
        {
            "existing objectID" => (Sent(OutlineAsRead(40), VaultPageId), (PageWriteBasis?)null, (IReadOnlyList<string>?)null),
            "element hash" => (Sent(NewOutline(string.Empty), VaultPageId), new PageWriteBasis(ReadDate, ElementHashes: new Dictionary<string, string> { [G(40)] = "00" }), null),
            "pageHash" => (Sent(NewOutline(string.Empty), VaultPageId), new PageWriteBasis(ReadDate, PageHash: "00"), null),
            "removeObjectIds" => (Sent(NewOutline(string.Empty), VaultPageId), null, [G(42)]),
            _ => (Sent($"<one:Outline objectID=\"{G(99)}\"><one:OEChildren><one:OE><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>", VaultPageId), null, null),
        };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, xml, basis, remove, Ct));

        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Equal(UpdatePageContentWrite.ReadFirstUserAction, ex.UserAction);
        Assert.Contains(ProtectedId, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("{5E9", ex.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.PageCalls);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    // --- Page-level items without an ID (AD-17; backlog 37, Phill 2026-12-01) --------------------------------------------

    private const string IdlessTitle = "<one:Title><one:OE><one:T>Replaced</one:T></one:OE></one:Title>";

    /// <summary>Items a write may not send there: a body, or, starting with a space, root attributes.</summary>
    private static readonly Dictionary<string, string> PageLevelItems = new(StringComparer.Ordinal)
    {
        ["Title"] = IdlessTitle,
        ["Title attributes"] = "<one:Title showDate=\"false\" showTime=\"false\"><one:OE><one:T></one:T></one:OE></one:Title>",
        ["PageSettings"] = "<one:PageSettings color=\"#FFEECC\" />",
        ["Meta"] = "<one:Meta name=\"m\" content=\"c\" />",
        ["XPSFile"] = "<one:XPSFile xpsFileIndex=\"0\"><one:Data>AAAA</one:Data></one:XPSFile>",
        ["MediaPlaylist"] = "<one:MediaPlaylist><one:MediaReference mediaID=\"{5E900000-0000-4000-8000-0000000000AA}\" /></one:MediaPlaylist>",
        ["MeetingInfo"] = "<one:MeetingInfo broadcastActive=\"false\" />",
        ["FutureObject"] = "<one:FutureObject />",
        ["name"] = " name=\"Replaced\"",
        ["dateTime"] = " dateTime=\"2020-01-01T00:00:00.000Z\"",
        ["pageLevel"] = " pageLevel=\"2\"",
        ["isSubPage"] = " isSubPage=\"true\"",
        ["isCollapsed"] = " isCollapsed=\"true\"",
        ["isUnread"] = " isUnread=\"true\"",
        ["stationeryName"] = " stationeryName=\"s\"",
        ["lastModifiedTime"] = " lastModifiedTime=\"2020-01-01T00:00:00.000Z\"",
        ["lang"] = " lang=\"en-US\"",
        ["style"] = " style=\"color:red\"",
        ["quickStyleIndex"] = " quickStyleIndex=\"1\"",
    };

    public static TheoryData<string> PageLevelItemNames => [.. PageLevelItems.Keys];

    private static string WithItem(string item, string pageId)
    {
        var sent = PageLevelItems[item];
        return sent[0] == ' '
            ? Sent(NewOutline(string.Empty), pageId).Replace("<one:Page ", "<one:Page" + sent + " ", StringComparison.Ordinal)
            : Sent(sent, pageId);
    }

    [Theory]
    [MemberData(nameof(PageLevelItemNames))]
    public async Task ProtectedWithoutAReadGrant_APageLevelItemWithoutAnId_IsReadNotGranted_BeforeThePageIsRead(string item)
    {
        var prompt = new FakePrompt();

        var ex = await Assert.ThrowsAsync<OneNoteException>(() =>
            UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, WithItem(item, VaultPageId), null, null, Ct));

        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Equal(UpdatePageContentWrite.ReadFirstUserAction, ex.UserAction);
        Assert.Contains(ProtectedId, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Replaced", ex.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.PageCalls);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Theory]
    [MemberData(nameof(PageLevelItemNames))]
    public async Task ProtectedWithAReadGrant_APageLevelItem_IsWritten(string item)
    {
        GrantVaultRead();

        await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, WithItem(item, VaultPageId), null, null, Ct);

        Assert.Single(gateway.UpdateCalls);
    }

    [Theory]
    [MemberData(nameof(PageLevelItemNames))]
    public async Task InAPlainSection_APageLevelItem_IsWritten(string item)
    {
        await UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, WithItem(item, PageId), null, null, Ct);

        Assert.Single(gateway.UpdateCalls);
    }

    public static TheoryData<string, string> NewContent => new()
    {
        { "Outline", NewOutline(string.Empty) },
        { "Image", "<one:Image><one:Data>AAAA</one:Data></one:Image>" },
        { "InkDrawing", "<one:InkDrawing><one:Data>AAAA</one:Data></one:InkDrawing>" },
        { "InsertedFile", @"<one:InsertedFile pathSource=""C:\a.txt"" preferredName=""a.txt"" />" },
        { "MediaFile", @"<one:MediaFile pathSource=""C:\a.wav"" preferredName=""a.wav"" />" },
        { "QuickStyleDef", "<one:QuickStyleDef index=\"7\" name=\"h1\" font=\"Calibri\" fontSize=\"16.0\" />" + NewOutline("quickStyleIndex=\"7\"") }, // Q1
        { "TagDef", "<one:TagDef index=\"7\" name=\"To Do\" type=\"0\" symbol=\"3\" />" + NewOutline(string.Empty) }, // Q1
    };

    [Theory]
    [MemberData(nameof(NewContent))]
    public async Task ProtectedWithoutAReadGrant_NewContentAndDefinitions_AreWritten(string kind, string body)
    {
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, Sent(body, VaultPageId), null, null, Ct);

        Assert.Equal(kind is "InsertedFile" or "MediaFile" ? 1 : 0, prompt.FileQuestions.Count);
        Assert.Contains("readBackWithheld", success.Warnings.Select(w => w.Code));
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ProtectedWithAOnceWindowOpenedDuringTheCall_ATitleWithoutAnId_IsReadNotGranted_ARetryWrites()
    {
        var readAccess = NewReadAccess(gateway);
        var opened = MidCallGrant.OpenWindowDuringCall(gateway, clock, readAccess, VaultSection(), "Vault");
        var sent = Sent(IdlessTitle, VaultPageId);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct));

        Assert.True(opened());
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        await AssertRefusedAsync();

        gateway.OnGetHierarchy = null;
        await UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ProtectedWithAOnceWindowReGivenUnderTheLock_ATitleWithoutAnId_IsReadNotGranted_ByTheRecheck()
    {
        var readAccess = NewReadAccess(gateway);
        var opened = await MidCallGrant.RegiveWindowUnderTheLockAsync(gateway, clock, readAccess, VaultSection(), "Vault", writeLock);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() =>
            UseCase(readAccess: readAccess).ExecuteAsync(new ToolCallContext("c"), VaultPageId, Sent(IdlessTitle, VaultPageId), null, null, Ct));

        Assert.True(opened());
        Assert.Single(holds);
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ProtectedByAnExportRoot_WithoutAReadGrant_ATitleWithoutAnId_IsReadNotGranted_BeforeThePageIsRead()
    {
        Self(ProtectedId, $"<one:Section {Ns} name=\"Vault\" ID=\"{ProtectedId}\" path=\"C:\\exports\\Vault.one\" />");
        TestSettings.SetExportRoots(temp.Combine("settings.json"), @"C:\exports");

        var ex = await Assert.ThrowsAsync<OneNoteException>(() =>
            UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, Sent(IdlessTitle, VaultPageId), null, null, Ct));

        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task D180_ProtectedByAnExportRoot_WithoutAReadGrant_AnObjectId_IsReadNotGranted_SayingWhy_BeforeThePageIsRead()
    {
        // D180: the Vault carries no marker; it is protected only by its path under an export root (entry 15).
        Self(ProtectedId, $"<one:Section {Ns} name=\"Vault\" ID=\"{ProtectedId}\" path=\"C:\\exports\\Vault.one\" />");
        TestSettings.SetExportRoots(temp.Combine("settings.json"), @"C:\exports");
        var prompt = new FakePrompt();

        var ex = await Assert.ThrowsAsync<OneNoteException>(() =>
            UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, Sent(OutlineAsRead(40), VaultPageId), null, null, Ct));

        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Equal(UpdatePageContentWrite.ReadFirstUserAction, ex.UserAction);
        Assert.Contains(ProtectedId, ex.Message, StringComparison.Ordinal);
        Assert.Contains("an export folder", ex.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.PageCalls);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ProtectedWithAStoredReadGrant_MayCarryHashesAndObjectIds()
    {
        GrantVaultRead();
        var sent = Sent(OutlineAsRead(40), VaultPageId);

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, [], Ct);

        Assert.Single(gateway.UpdateCalls);
        Assert.DoesNotContain("readBackWithheld", success.Warnings.Select(w => w.Code));
    }

    // --- DOCTYPE (AD-16 as amended by 5.2) -------------------------------------------------------------------------------

    [Fact]
    public async Task ADoctype_IsInvalidXml_BeforeAnyOtherCheck_AndNoEntityIsExpanded()
    {
        File.Delete(Store.Path); // no write grant either: the DOCTYPE is refused first
        gateway.Calls.Clear();
        var prompt = new FakePrompt();
        var xml = "<?xml version=\"1.0\"?>\n<!DOCTYPE one:Page [<!ENTITY x \"expanded\">]>\n"
            + $"<one:Page {Ns} ID=\"{PageId}\"><one:Outline><one:OEChildren><one:OE><one:T>&x;</one:T></one:OE></one:OEChildren></one:Outline></one:Page>";

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, xml, null, null, Ct));

        Assert.Equal(ErrorCode.InvalidXml, ex.Code);
        Assert.Contains("DOCTYPE", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("expanded", ex.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.Calls);
        Assert.Empty(gateway.PageCalls);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task BrokenXml_IsInvalidXml_InStep1_WithItsPositionOnly()
    {
        gateway.Calls.Clear();

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, $"<one:Page {Ns} ID=\"{PageId}\"><one:Outline>secret", null, null, Ct));

        Assert.Equal(ErrorCode.InvalidXml, ex.Code);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.Calls);
        await AssertRefusedAsync();
    }

    // --- User-gated file paths (AD-7 as amended by 5.2) -------------------------------------------------------------------

    [Fact]
    public async Task ANewFilePath_ConfirmedInTheDialog_IsWritten_AndTheDialogNamesItCanonical()
    {
        var path = temp.Combine("a.txt");
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(path)), null, null, Ct);

        var question = Assert.Single(prompt.FileQuestions);
        Assert.Equal(PageId, question.PageId);
        Assert.Equal([FilePathGate.Canonical(path, out _)!], question.Paths);
        Assert.Single(gateway.UpdateCalls);
        Assert.All(success.Warnings, w => Assert.DoesNotContain(path, w.Message, StringComparison.OrdinalIgnoreCase));
    }

    public static TheoryData<string, bool, string> UnconfirmedPaths => new()
    {
        { "declined", true, FilePathsUnconfirmed.DeclinedUserAction },
        { "cancelled", true, FilePathsUnconfirmed.DeclinedUserAction },
        { "unsupported", false, FilePathsUnconfirmed.NoDialogUserAction },
        { "no prompt", false, FilePathsUnconfirmed.NoDialogUserAction },
    };

    [Theory]
    [MemberData(nameof(UnconfirmedPaths))]
    public async Task ANewFilePath_NotConfirmed_IsWriteNotGranted_AndNothingIsWritten(string answer, bool retryable, string userAction)
    {
        var path = temp.Combine("secret.txt");
        FakePrompt? prompt = answer switch
        {
            "declined" => new FakePrompt(new GrantPromptResult(GrantPromptStatus.Declined)),
            "cancelled" => new FakePrompt(new GrantPromptResult(GrantPromptStatus.Cancelled)),
            "unsupported" => new FakePrompt(GrantPromptResult.Unsupported),
            _ => null,
        };

        var ex = await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(path)), null, null, Ct));

        var error = ToolErrors.From(ex, OperationClass.PageWrite);
        Assert.Equal(ErrorCode.WriteNotGranted, ex.Code);
        Assert.Equal(retryable, error.Retryable);
        Assert.Equal(userAction, error.UserAction);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(prompt is null ? 0 : 1, prompt?.FileQuestions.Count ?? 0);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData(@"\\?\C:\a.txt")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"folder\a.txt")]
    [InlineData(@"C:a.txt")]
    [InlineData("https://example.invalid/a.txt")]
    public async Task ANetworkDeviceOrRelativePath_IsInvalidArgument_WithNoDialog(string path)
    {
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(path)), null, null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(UpdatePageContentWrite.PathUserAction, ex.UserAction);
        Assert.DoesNotContain(path, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnAttachmentResentAsAReadReturnedIt_NeedsNoDialog_ThoughOneNoteRenamedItsTempCopy()
    {
        // Live sitting B3 (2026-11-12): every read names a new temp copy, and OneNote's InsertedFile has no objectID.
        var source = temp.Combine("kept.txt");
        var issued = new IssuedPathCaches();
        gateway.Pages[PageId] = WithAttachment(Read, source, temp.Combine("{1}.bin"));
        var read = await new GetPageContentUseCase(gateway, Services(gateway).ReadAccess, issued).ExecuteAsync(new ToolCallContext("r"), PageId, false, Ct);
        gateway.Pages[PageId] = WithAttachment(Read, source, temp.Combine("{2}.bin"));
        var prompt = new FakePrompt();

        await UseCase(issued: issued).ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(read.Xml!, 40)), null, null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task AnAttachmentWithATempNameNoReadReturned_StillAsks()
    {
        var source = temp.Combine("kept.txt");
        gateway.Pages[PageId] = WithAttachment(Read, source, temp.Combine("{2}.bin"));
        var prompt = new FakePrompt();

        await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase(issued: new IssuedPathCaches()).ExecuteAsync(
            new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(WithAttachment(Read, source, temp.Combine("{1}.bin")), 40)), null, null, Ct));

        Assert.Single(prompt.FileQuestions);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(@"~\a.txt")]
    [InlineData(@"%USERPROFILE%\a.txt")]
    [InlineData(@"$env:USERPROFILE\a.txt")]
    [InlineData("$HOME/a.txt")]
    public async Task ANewPathWithTildeOrAVariable_IsInvalidArgument_AskingTheUser_WithNoDialog(string path)
    {
        // #337 (Phill, 2026-12-10): never expanded, never guessed.
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(path)), null, null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.False(ex.Retryable);
        Assert.StartsWith("This path uses '~' or an environment variable", ex.UserAction, StringComparison.Ordinal);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APathWithAVariableAlreadyOnThePage_ResentUnchanged_IsNotRefused()
    {
        // #337: only paths new against the read are checked, so a page holding one can be written back.
        var path = temp.Combine("%TEMP%");
        gateway.Pages[PageId] = WithFile(Read, path);
        var prompt = new FakePrompt();

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(WithFile(Read, path), 40)), null, null, Ct);

        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task APathUnchangedOnTheSameExistingElement_NeedsNoDialog()
    {
        var path = temp.Combine("kept.txt");
        gateway.Pages[PageId] = WithFile(Read, path);
        var prompt = new FakePrompt();

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(WithFile(Read, path), 40)), null, null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task AFilePathInAProtectedSectionWithoutAReadGrant_IsAlwaysNew()
    {
        var path = temp.Combine("vault.txt");
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, Sent(FileOutline(path), VaultPageId), null, null, Ct);

        Assert.Single(prompt.FileQuestions);
        // Step 1 never reads the page without a grant: the only reads are step 3's piBasic, the snapshot and the read-back.
        Assert.Equal([(VaultPageId, PageInfo.Basic), (VaultPageId, PageInfo.BinaryData), (VaultPageId, PageInfo.Basic)], gateway.PageCalls);
        Assert.Single(gateway.UpdateCalls);
    }

    // --- The HTML stopgap (Phill, 2026-11-12, until the html-local-ref probe runs) ---------------------------------------

    public static TheoryData<string> HtmlBlocks =>
    [
        "<one:HTMLBlock><one:File path=\"C:\\x\\block.html\" /></one:HTMLBlock>",
        "<one:HTMLBlock><one:Data><![CDATA[<p>hello</p>]]></one:Data></one:HTMLBlock>",
    ];

    [Theory]
    [MemberData(nameof(HtmlBlocks))]
    public async Task AnHtmlBlock_IsInvalidArgument_BeforeAnyPathDialog_InAProtectedSectionToo(string block)
    {
        foreach (var page in new[] { PageId, VaultPageId })
        {
            var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));
            var sent = Sent($"<one:Outline><one:OEChildren>{block}</one:OEChildren></one:Outline>", page);

            var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), page, sent, null, null, Ct));

            Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
            Assert.Equal(UpdatePageContentWrite.HtmlBlockUserAction, ex.UserAction);
            Assert.DoesNotContain("hello", ex.Message, StringComparison.Ordinal);
            Assert.Empty(prompt.Order);
            await AssertRefusedAsync();
        }
    }

    public static TheoryData<string> RefusedHtml =>
    [
        "<img src=\"file:///C:/x/a.png\">",
        "<a href=\"C:\\x\\notes.txt\">notes</a>",
        "<a href='\\\\server\\share\\a.txt'>s</a>",
        "<img src=//host/a.png>",
        "<span>see &#102;ile:///C:/x</span>",
        "<a href=\"notes.txt\">notes</a>",
        "<a href=\"jav&#x09ascript:x\">x</a>",
        "<img src=\"https://example.invalid/a.png\">",
        "<span style=\"background:url(C:\\x\\a.png)\">x</span>",
        "<!-- a comment -->",
        "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi href=\"https://example.invalid/\">x</mi></math><![endif]-->",
        "<!--[if mathML]><math><semantics><mi>x</mi><annotation-xml encoding=\"text/html\"><img src=\"file:///C:/x/a.png\"></annotation-xml></semantics></math><![endif]-->",
    ];

    [Theory]
    [MemberData(nameof(RefusedHtml))]
    public async Task ATextWithRefusedHtml_IsInvalidArgument_WithThePathDialogRouteOrInlineData(string html)
    {
        var sent = Sent($"<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[{html}]]></one:T></one:OE></one:OEChildren></one:Outline>");

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, sent, null, null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(UpdatePageContentWrite.RefusedHtmlUserAction, ex.UserAction);
        Assert.DoesNotContain("C:", ex.Message.Replace(PageId, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnExistingTextWithALocalLink_SentBackUnchanged_IsAllowed_SoOtherEditsStillWork()
    {
        // OE 41 already links to a local file; the caller edits OE 42 in the same Outline and resends 41 unchanged.
        var withLink = After(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).Element(One + "T")!
            .ReplaceNodes(new XCData("<a href=\"file:///C:/x/notes.txt\">notes</a>")));
        gateway.Pages[PageId] = withLink;
        var sent = Sent(OutlineOf(withLink, 40));
        var edited = XElement.Parse(sent);
        edited.Descendants().Single(e => (string?)e.Attribute("objectID") == G(42)).Element(One + "T")!.Value = "edited";

        await UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, edited.ToString(), null, null, Ct);

        Assert.Single(gateway.UpdateCalls);

        // Backlog 47 reverses what was asserted here (the same link added on another OE was refused): a link whose target
        // is already on the page, added again on another OE, is written with no dialog (Phill, 2026-12-02, Q2).
        var added = XElement.Parse(sent);
        added.Descendants().Single(e => (string?)e.Attribute("objectID") == G(42)).Element(One + "T")!.ReplaceNodes(new XCData("<a href=\"file:///C:/x/notes.txt\">n</a>"));
        var prompt = new FakePrompt();
        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, added.ToString(), null, null, Ct);
        Assert.Empty(prompt.Order);
        Assert.Equal(2, gateway.UpdateCalls.Count);
    }

    // --- Equations (backlog 48; Phill, Inbox, 2026-12-02) ----------------------------------------------------------------

    /// <summary>An equation exactly as OneNote returned it in a one:T (live read, 2026-12-02).</summary>
    private const string Equation = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" display=\"block\"><mn>1</mn><mo>+</mo><mn>1</mn><mo>=</mo><mn>2</mn></math><![endif]-->";

    [Theory]
    [InlineData(Equation)]
    [InlineData("<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" display=\"block\"><mi>x</mi><mo>=</mo><mfrac><mrow><mo>−</mo><mi>b</mi><mo>±</mo><msqrt><msup><mi>b</mi><mn>2</mn></msup><mo>−</mo><mn>4</mn><mi>a</mi><mi>c</mi></msqrt></mrow><mrow><mn>2</mn><mi>a</mi></mrow></mfrac></math><![endif]-->")] // the quadratic formula, as OneNote returned it (live check, 2026-12-02)
    public async Task ALineHoldingAnEquation_ChangedAndCopied_IsWritten_WithTheEquationBytesUnchanged(string equation)
    {
        // OE 41 holds an equation; the caller changes the text beside it and copies the line into OE 42.
        var withEquation = After(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).Element(One + "T")!
            .ReplaceNodes(new XCData("x " + equation)));
        gateway.Pages[PageId] = withEquation;
        var edited = XElement.Parse(Sent(OutlineOf(withEquation, 40)));
        edited.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).Element(One + "T")!.ReplaceNodes(new XCData("changed " + equation));
        edited.Descendants().Single(e => (string?)e.Attribute("objectID") == G(42)).Element(One + "T")!.ReplaceNodes(new XCData(equation));

        await UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, edited.ToString(), null, null, Ct);

        var sent = Assert.Single(gateway.UpdateCalls).PageXml;
        Assert.Contains("<![CDATA[changed " + equation + "]]>", sent, StringComparison.Ordinal);
        Assert.Contains("<![CDATA[" + equation + "]]>", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewEquation_IsWritten_UnderTheSameCheck()
    {
        // Phill, Inbox, 2026-12-02, Q1: an equation not on the page is allowed under the same MathML allowlist.
        await UseCase().ExecuteAsync(new ToolCallContext("c"), PageId, Sent(LinkOutline("a sum: " + Equation)), null, null, Ct);

        Assert.Contains(Equation, Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    // --- Links to local notebooks and files (backlog 47; Phill, Inbox, 2026-12-02, Q1 to Q3) ----------------------------

    /// <summary>The four local link forms exactly as OneNote returned them in a page's one:T HTML (live read, 2026-12-02; user name and GUIDs redacted).</summary>
    public static TheoryData<string, bool> OneNoteLocalHrefs => new()
    {
        { "onenote:///C:/Users/someone/AppData/Local/OneNoteMcp-Test/MCP%20Test/Seed.one#onenote-mcp-sentinel-03027f7e3e354d18a77cce462f1e9892&amp;section-id={11111111-2222-3333-4444-555555555555}&amp;page-id={11111111-2222-3333-4444-555555555555}&amp;end", false },
        { "onenote:Originals.one#section-id={11111111-2222-3333-4444-555555555555}&amp;end&amp;base-path=C:\\Users\\someone\\AppData\\Local\\OneNoteMcp-Test\\MCP%20Test%20Throwaway%20Content", false },
        { "onenote:Originals.one#Text%20and%20Styles&amp;section-id={11111111-2222-3333-4444-555555555555}&amp;page-id={11111111-2222-3333-4444-555555555555}&amp;end&amp;base-path=C:\\Users\\someone\\AppData\\Local\\OneNoteMcp-Test\\MCP%20Test%20Throwaway%20Content", false },
        { "file:///C:/Users/someone/Downloads/Example%20file%20(draft)%20v2.doc", true },
    };

    [Theory]
    [MemberData(nameof(OneNoteLocalHrefs))]
    public async Task AnOneNoteMadeLocalLink_OnAChangedLine_IsWritten_AskingOnlyForANewFileLink(string href, bool asks)
    {
        // OE 42's text changes to hold the link, which no line on the page has yet.
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));
        var sent = XElement.Parse(Sent(OutlineOf(Read, 40)));
        sent.Descendants().Single(e => (string?)e.Attribute("objectID") == G(42)).Element(One + "T")!
            .ReplaceNodes(new XCData($"changed <a href=\"{href}\">link</a>"));

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, sent.ToString(), null, null, Ct);

        Assert.Equal(asks ? ["paths"] : [], prompt.Order);
        Assert.Contains(href, Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OneNoteLocalHrefs))]
    public async Task AnOneNoteMadeLocalLink_AlreadyOnThePage_OnAChangedLine_NeedsNoDialog(string href, bool asks)
    {
        _ = asks;
        // OE 41 already holds the link; the caller changes it, and copies it onto OE 42.
        var withLink = After(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).Element(One + "T")!
            .ReplaceNodes(new XCData($"<a href=\"{href}\">link</a>")));
        gateway.Pages[PageId] = withLink;
        var sent = XElement.Parse(Sent(OutlineOf(withLink, 40)));
        sent.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).Element(One + "T")!
            .ReplaceNodes(new XCData($"edited <a href=\"{href}\">link</a>"));
        sent.Descendants().Single(e => (string?)e.Attribute("objectID") == G(42)).Element(One + "T")!
            .ReplaceNodes(new XCData($"copy <a href=\"{href}\">link</a>"));
        var prompt = new FakePrompt();

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, sent.ToString(), null, null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Single(gateway.UpdateCalls);
    }

    private static string LinkOutline(string html) =>
        $"<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[{html}]]></one:T></one:OE></one:OEChildren></one:Outline>";

    [Theory]
    [InlineData("<a href=\"onenote:///C:/Users/me/N/S.one#P&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")]
    [InlineData("<a href=\"onenote:///C:\\Users\\me\\N\\S.one#section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;end\">s</a>")]
    [InlineData("<a href=\"onenote:S.one#P&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;base-path=C:/Users/me/N\">p</a>")]
    public async Task ANewLinkToALocalDriveNotebook_IsWritten_WithNoDialog(string html)
    {
        var prompt = new FakePrompt();

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(LinkOutline(html)), null, null, Ct);

        Assert.Empty(prompt.Order);
        Assert.Contains("onenote:", Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a href=\"file:///C:/x/secret.docx\">f</a>", @"link to a file: C:\x\secret.docx")]
    [InlineData("<a href=\"file://host/share/secret.docx\">f</a>", @"link to a file: \\host\share\secret.docx")]
    [InlineData("<a href=\"onenote:///\\\\host\\share\\N\\secret.one#P\">p</a>", @"link to a OneNote notebook: \\host\share\N\secret.one")]
    [InlineData("<a href=\"onenote:S.one#P&amp;base-path=\\\\host\\share\\secret\">p</a>", @"link to a OneNote notebook: \\host\share\secret\S.one")]
    public async Task ANewFileOrNetworkLink_AsksTheUser_AndIsWrittenOnlyWhenAccepted(string html, string shown)
    {
        var declined = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Declined));

        var ex = await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: declined), PageId, Sent(LinkOutline(html)), null, null, Ct));

        var error = ToolErrors.From(ex, OperationClass.PageWrite);
        Assert.Equal(ErrorCode.WriteNotGranted, ex.Code);
        Assert.True(error.Retryable);
        Assert.Equal(FilePathsUnconfirmed.LinksDeclinedUserAction, error.UserAction);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.OrdinalIgnoreCase);
        var question = Assert.Single(declined.FileQuestions);
        Assert.Empty(question.Paths);
        Assert.Equal([shown], question.Links);
        await AssertRefusedAsync();

        var accepted = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));
        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: accepted), PageId, Sent(LinkOutline(html)), null, null, Ct);

        Assert.Single(accepted.FileQuestions);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ANewFileLink_OnAClientWithoutDialogs_IsWriteNotGranted_NotRetryable()
    {
        var ex = await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase().ExecuteAsync(
            new ToolCallContext("c"), PageId, Sent(LinkOutline("<a href=\"file:///C:/x/a.docx\">f</a>")), null, null, Ct));

        var error = ToolErrors.From(ex, OperationClass.PageWrite);
        Assert.False(error.Retryable);
        Assert.Equal(FilePathsUnconfirmed.LinksNoDialogUserAction, error.UserAction);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANewPathAndANewFileLink_AreAskedInOneDialog()
    {
        var path = temp.Combine("a.txt");
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Declined));

        var ex = await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase().ExecuteAsync(
            new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(path) + LinkOutline("<a href=\"file:///C:/x/a.docx\">f</a>")), null, null, Ct));

        var question = Assert.Single(prompt.FileQuestions);
        Assert.Equal([FilePathGate.Canonical(path, out _)!], question.Paths);
        Assert.Equal([@"link to a file: C:\x\a.docx"], question.Links);
        Assert.Equal(FilePathsUnconfirmed.DeclinedUserAction + " " + FilePathsUnconfirmed.LinksDeclinedUserAction, ex.UserAction);
        Assert.Contains("1 file path(s) and 1 new link(s)", ex.Message, StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANewFileLinkWithAHiddenCharacter_IsInvalidArgument_WithNoDialog()
    {
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(
            new ToolCallContext("c", Prompt: prompt), PageId, Sent(LinkOutline("<a href=\"file:///C:/x/gnp.%E2%80%AEexe\">f</a>")), null, null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(UpdatePageContentWrite.RefusedHtmlUserAction, ex.UserAction); // the HTML check refuses it first (review of backlog 47)
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANewFileLink_InAProtectedSectionWithoutAReadGrant_IsAskedOnce_AndStep4Agrees()
    {
        // Steps 1 and 4 decide "new" from the same read-grant rule: here neither has the page, so the link is new in both,
        // and the user's confirmation in step 1 carries to step 4.
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        await UseCase().ExecuteAsync(new ToolCallContext("c", Prompt: prompt), VaultPageId, Sent(LinkOutline("<a href=\"file:///C:/x/a.docx\">f</a>"), VaultPageId), null, null, Ct);

        Assert.Equal(["paths"], prompt.Order);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public void TheFilePathDialog_NamesEachNewLink_AndWarnsAboutNetworkSignIn()
    {
        var request = OneNoteMcp.Server.Grants.ElicitationGrantPrompt.FilePathRequest(
            new FilePathQuestion(PageId, [], [@"link to a file: \\host\share\a.docx"]));

        Assert.Contains(@"link to a file: \\host\share\a.docx", request.Message, StringComparison.Ordinal);
        Assert.Contains("sign-in", request.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("copies each file's content", request.Message, StringComparison.Ordinal);
        Assert.Empty(request.RequestedSchema!.Properties);
    }

    [Fact]
    public async Task APathThatBecameNewWhileTheUserDecided_IsRetryable_NotNoDialog()
    {
        var kept = temp.Combine("kept.txt");
        var reads = 0;
        gateway.Pages[PageId] = WithFile(Read, kept);
        var probe = new ProbingGateway(gateway, () =>
        {
            // The second read is step 1's rerun after the dialog: by then OneNote holds another path on that element.
            if (++reads == 2)
            {
                gateway.Pages[PageId] = WithFile(Read, temp.Combine("other.txt"));
            }

            return Task.CompletedTask;
        });
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));
        var sent = Sent(OutlineOf(WithFile(Read, kept), 40) + FileOutline(temp.Combine("a.txt")));

        var ex = await Assert.ThrowsAsync<FilePathsUnconfirmed>(() => UseCase(probe).ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, sent, null, null, Ct));

        Assert.True(ex.Retryable);
        Assert.Equal(FilePathsUnconfirmed.ChangedUserAction, ex.UserAction);
        Assert.Single(prompt.FileQuestions);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APathThatChangedBetweenStep1AndStep3_IsWriteNotGranted_InStep4()
    {
        var path = temp.Combine("kept.txt");
        var reads = 0;
        gateway.Pages[PageId] = WithFile(Read, path);
        var probe = new ProbingGateway(gateway, () =>
        {
            // The second read is step 3's: by then OneNote holds another path on that element.
            if (++reads == 2)
            {
                gateway.Pages[PageId] = WithFile(Read, temp.Combine("other.txt"));
            }

            return Task.CompletedTask;
        });
        var prompt = new FakePrompt();

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(probe).ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(OutlineOf(WithFile(Read, path), 40)), null, null, Ct));

        Assert.Equal(ErrorCode.WriteNotGranted, ex.Code);
        Assert.True(ex.Retryable);
        Assert.Empty(prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task Step1Order_AReadNotGrantedOrMissingWriteGrant_FailsBeforeAnyPathDialog()
    {
        File.Delete(Store.Path);
        var protectedPrompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));
        var vault = Sent(OutlineAsRead(40) + FileOutline(temp.Combine("a.txt")), VaultPageId);

        var readNotGranted = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(withDialog: true).ExecuteAsync(new ToolCallContext("c", Prompt: protectedPrompt), VaultPageId, vault, null, null, Ct));

        Assert.Equal(ErrorCode.ReadNotGranted, readNotGranted.Code);
        Assert.Empty(protectedPrompt.Order);

        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Declined), new GrantPromptResult(GrantPromptStatus.Accepted));
        var notGranted = await Assert.ThrowsAsync<OneNoteException>(() => UseCase(withDialog: true).ExecuteAsync(new ToolCallContext("c", Prompt: prompt), PageId, Sent(FileOutline(temp.Combine("a.txt"))), null, null, Ct));

        Assert.Equal(ErrorCode.WriteNotGranted, notGranted.Code);
        Assert.Equal(["write"], prompt.Order);
        await AssertRefusedAsync();
    }

    [Fact]
    public void TheFilePathDialog_NamesEachPath_AndIsAcceptOrDecline()
    {
        var request = OneNoteMcp.Server.Grants.ElicitationGrantPrompt.FilePathRequest(new FilePathQuestion(PageId, [@"C:\a\one.txt", @"C:\b\two.png"]));

        Assert.Contains(@"C:\a\one.txt", request.Message, StringComparison.Ordinal);
        Assert.Contains(@"C:\b\two.png", request.Message, StringComparison.Ordinal);
        Assert.Empty(request.RequestedSchema!.Properties);
        Assert.Equal(GrantPromptStatus.Accepted, OneNoteMcp.Server.Grants.ElicitationGrantPrompt.ReadFilePaths(new ElicitResult { Action = "accept" }).Status);
        Assert.Equal(GrantPromptStatus.Declined, OneNoteMcp.Server.Grants.ElicitationGrantPrompt.ReadFilePaths(new ElicitResult { Action = "decline" }).Status);
        Assert.Equal(GrantPromptStatus.Cancelled, OneNoteMcp.Server.Grants.ElicitationGrantPrompt.ReadFilePaths(new ElicitResult { Action = "cancel" }).Status);
    }

    [Fact]
    public async Task ProtectedWithAStoredReadGrant_NamesIds_AndReturnsMetaBasis()
    {
        new SettingsWriter(Store, clock).SaveReadGrant(new ProtectedSectionGrant(
            GrantKeys.SectionKey(@"C:\notebooks\W\Vault.one"), "Vault", GrantKeys.NotebookKey(NotebookPath), ProtectedId, clock.GetUtcNow(), GrantedVia.Cli));
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("quickStyleIndex", "0")), VaultPageId);

        var success = await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct);

        Assert.NotNull(success.Meta.Basis);
        Assert.Contains(G(41), success.Warnings.Single(w => w.Code == "readBackDiffers").Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAbandonedWriteOutstanding_IsComBusy_NothingReadOrWritten()
    {
        gateway.AbandonedWrites = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Calls.Clear();

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "ComBusy");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Empty(gateway.PageCalls);
        Assert.DoesNotContain((PageId, HierarchyScope.Self), gateway.Calls);
        await AssertRefusedAsync();
        gateway.AbandonedWrites.SetResult();
    }

    [Fact]
    public async Task AnAmbiguousStep7Failure_IsOutcomeUnknown_WithNoReadBack()
    {
        gateway.UpdateFailure = new OneNoteException(ErrorCode.Timeout, "UpdatePageContent did not return within 30 s; the connection to OneNote was reset.");

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.Equal([(PageId, PageInfo.Basic), (PageId, PageInfo.BinaryData)], gateway.PageCalls);
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));

        // 2.11 Q1: a failure after the snapshot names the entry; the error's meta stays {correlationId} (AD-9).
        Assert.Contains(entry.EntryId.ToString("D"), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AWriteHungBehindAModalBox_IsModalDialogOpen_OutcomeUnknown_KeepingTheBoxAdvice_AndTheEntry()
    {
        gateway.UpdateFailure = HungBox.Write("UpdatePageContent");

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "ModalDialogOpen");

        HungBox.AssertWriteEnvelope(error);
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.Contains(entry.EntryId.ToString("D"), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AClientCancelDuringTheComCall_IsOutcomeUnknown_AndNamesTheJournalEntry()
    {
        // 2.11: the pipeline's own step-7 cancel message carries the operation's note (Q1's entry ID).
        using var cts = new CancellationTokenSource();
        gateway.OnUpdateCall = async ct =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: cts.Token), "Cancelled");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.Contains(entry.EntryId.ToString("D"), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task OneNoteRefusingTheXml_IsInvalidXml_TellingTheCallerToReRead()
    {
        // Backlog 50: OneNote can move the page's date on a write it refuses (spike 46), so a resend on the old basis would
        // be StaleWrite; the advice is to re-read first. The journal note stays in the message.
        gateway.UpdateFailure = new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001));

        var error = Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "InvalidXml");

        Assert.Equal(UpdatePageContentWrite.RefusedByOneNoteUserAction, error.GetProperty("userAction").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.False(error.TryGetProperty("outcomeUnknown", out var unknown) && unknown.GetBoolean());
        var entry = JournalStore.Read(Assert.Single(Directory.GetFiles(Folder)));
        Assert.Contains(entry.EntryId.ToString("D"), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task TheServersOwnInvalidXml_KeepsTheDefaultAdvice()
    {
        // Backlog 50: XML refused before step 7 never reached OneNote, so the page's date can't have moved.
        var error = Error(await Tool().UpdatePageContent(PageId, $"<one:Page {Ns} ID=\"{PageId}\"><one:Outline>", BasisArgument(), cancellationToken: Ct), "InvalidXml");

        Assert.Equal(ToolErrors.UserAction(ErrorCode.InvalidXml), error.GetProperty("userAction").GetString());
        Assert.Empty(gateway.UpdateCalls);
    }

    [Fact]
    public async Task ASnapshotThatFails_IsJournalFailed_WithNoComWrite()
    {
        File.WriteAllText(Folder, "a file where the journal folder should be");

        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), BasisArgument(), cancellationToken: Ct), "JournalFailed");

        Assert.Empty(gateway.UpdateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task OeMoved_IsInvalidArgument_WithTheRecreateAndRemoveUserAction()
    {
        var sent = Sent(OutlineAsRead(20, o => o.Element(One + "OEChildren")!.Add(Element(41))) + OutlineAsRead(40, o => Drop(o, 41)));

        var error = Error(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), [G(41)], Ct), "InvalidArgument");

        Assert.Equal(UpdatePageContentWrite.MovedUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task StaleTitle_IsStaleWrite()
    {
        var title = new XElement(One + "Title", Element(10));
        SetText(title, 10, "New title");

        Error(await Tool().UpdatePageContent(PageId, Sent(Text(title)), BasisArgument(hash: (G(10), new string('0', 64))), cancellationToken: Ct), "StaleWrite");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task FreshTitle_IsOk()
    {
        var title = new XElement(One + "Title", Element(10));
        SetText(title, 10, "New title");

        Ok(await Tool().UpdatePageContent(PageId, Sent(Text(title)), BasisArgument(), cancellationToken: Ct));

        Assert.Single(gateway.UpdateCalls);
    }

    // --- Step 3 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASectionId_IsObjectNotFound()
    {
        var error = Error(await Tool().UpdatePageContent(SectionId, Sent(EditedOutlineB(), SectionId), cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal(PageWrite.NotAPageUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageInTheRecycleBin_IsObjectNotFound()
    {
        var error = Error(await Tool().UpdatePageContent(BinnedPageId, Sent(EditedOutlineB(), BinnedPageId), cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal(PageWrite.RecycledPageUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnUnflaggedPageInARecycledSection_IsObjectNotFound_WithRestoreFirstAdvice()
    {
        // OneMore lesson 8: the recycle-bin flags sit on sections, so the section check must catch an unflagged page.
        var error = Error(await Tool().UpdatePageContent(UnflaggedBinnedPageId, Sent(EditedOutlineB(), UnflaggedBinnedPageId), cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal(PageWrite.RecycledPageUserAction, error.GetProperty("userAction").GetString());
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AFlaggedPageInALiveSection_IsObjectNotFound_WithRestoreFirstAdvice()
    {
        var error = Error(await Tool().UpdatePageContent(FlaggedLivePageId, Sent(EditedOutlineB(), FlaggedLivePageId), cancellationToken: Ct), "ObjectNotFound");

        Assert.Equal(PageWrite.RecycledPageUserAction, error.GetProperty("userAction").GetString());
        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageInALockedSection_IsSectionLocked_BeforeThePageIsRead()
    {
        // New content only: the locked section is protected with no read grant, so an objectID would be ReadNotGranted first.
        Error(await Tool().UpdatePageContent(LockedPageId, Sent(NewOutline(string.Empty), LockedPageId), cancellationToken: Ct), "SectionLocked");

        Assert.Empty(gateway.PageCalls);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task NoWriteGrant_IsWriteNotGranted()
    {
        File.Delete(Store.Path);

        Error(await Tool().UpdatePageContent(PageId, Sent(EditedOutlineB()), cancellationToken: Ct), "WriteNotGranted");

        await AssertRefusedAsync();
    }

    // --- Style and tag definitions (backlog 45) --------------------------------------------------------------------------

    [Fact]
    public async Task TheTaggedBoxResent_ReachesComWithThePagesTagAndStyleDefinitions_AndWritesCleanly()
    {
        var styled = AddStyledPage();
        var body = SentDefinitionsTests.AsRead(40);
        var basis = PageBasis.From(styled);

        var root = Ok(await Tool().UpdatePageContent(
            StyledPageId,
            SentDefinitionsTests.Sent(body),
            new PageBasisArgument(basis.LastModifiedTime, basis.PageHash, new Dictionary<string, string>(basis.ElementHashes, StringComparer.Ordinal)),
            cancellationToken: Ct));

        Assert.Empty(Codes(root));
        var defs = string.Concat(Enumerable.Range(0, 5).Select(i => SentDefinitionsTests.ReadDef("TagDef", i)))
            + SentDefinitionsTests.ReadDef("QuickStyleDef", 1) + SentDefinitionsTests.ReadDef("QuickStyleDef", 10);
        Assert.Equal(SentDefinitionsTests.Sent(defs + body.Replace(" z=\"1\"", string.Empty, StringComparison.Ordinal)), Assert.Single(gateway.UpdateCalls).PageXml);
        Assert.Single(Directory.GetFiles(Folder));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AnIndexNeitherTheXmlNorThePageDefines_IsInvalidArgument_NamingIt_BeforeCom()
    {
        var error = Error(await Tool().UpdatePageContent(PageId, Sent(NewOutline("quickStyleIndex=\"12\"")), BasisArgument(), cancellationToken: Ct), "InvalidArgument");

        Assert.Contains("one:QuickStyleDef index 12", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.False(error.GetProperty("retryable").GetBoolean());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_AnIndexTheXmlDoesntDefine_IsInvalidArgument_WithACountOnly_ThoughThePageDefinesIt()
    {
        // Phill, 2026-12-02, Q1: without a read grant nothing is added, so new content brings its own definitions.
        var sent = Sent("<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"1\"><one:Tag index=\"3\" /><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>", VaultPageId);

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(UpdatePageContentWrite.UndefinedWithoutReadGrantUserAction, ex.UserAction);
        Assert.Contains(" 2 style or tag index(es)", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("index 1", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("index 3", ex.Message, StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ProtectedWithoutAReadGrant_NewContentWithItsOwnDefinitions_IsSentUnchanged()
    {
        var sent = Sent("<one:TagDef index=\"3\" name=\"To Do\" type=\"0\" symbol=\"3\" /><one:QuickStyleDef index=\"1\" name=\"p\" font=\"Calibri\" fontSize=\"11.0\" />"
            + "<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"1\"><one:Tag index=\"3\" /><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>", VaultPageId);

        await UseCase().ExecuteAsync(new ToolCallContext("c"), VaultPageId, sent, null, null, Ct);

        Assert.Equal(sent, Assert.Single(gateway.UpdateCalls).PageXml);
    }

    private const string StyledPageId = SentDefinitionsTests.PageId;

    /// <summary>Puts the styled and tagged synthetic page in the open section; returns its piBasic XML.</summary>
    private string AddStyledPage()
    {
        gateway.Parents[StyledPageId] = SectionId;
        Self(StyledPageId, $"<one:Page {Ns} ID=\"{StyledPageId}\" name=\"Synthetic Styles And Tags\" />");
        return gateway.Pages[StyledPageId] = SentDefinitionsTests.Read;
    }

    /// <summary>The basic read's <c>one:QuickStyleDef</c> at <paramref name="index"/>, exactly as its text reads.</summary>
    private static string BasicDef(int index) =>
        System.Text.RegularExpressions.Regex.Match(Read, $"<one:QuickStyleDef index=\"{index}\"[^>]*/>").Value;

    // --- Warnings --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadBackWarnings_AreCappedAt20PerCode_ThenOneSummary()
    {
        // 25 new OEs whose alignment OneNote "ignores".
        var sent = Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.Add(
            Enumerable.Range(0, 25).Select(_ => new XElement(One + "OE", new XAttribute("alignment", "right"), new XElement(One + "T", "n"))))));
        AfterWrite(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(40)).Element(One + "OEChildren")!.Add(
            Enumerable.Range(0, 25).Select(i => new XElement(One + "OE", new XAttribute("objectID", G(100 + i)), new XAttribute("alignment", "left"), new XElement(One + "T", "n")))));

        var root = Ok(await Tool().UpdatePageContent(PageId, sent, BasisArgument(), cancellationToken: Ct));

        var warnings = root.GetProperty("warnings").EnumerateArray().ToList();
        Assert.Equal(21, warnings.Count);
        Assert.All(warnings, w => Assert.Equal("readBackDiffers", w.GetProperty("code").GetString()));
        Assert.StartsWith("5 more readBackDiffers", warnings[^1].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    // --- Helpers ------------------------------------------------------------------------------------------------------

    private void Self(string id, string xml) => gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    private static string Section(string id, string name, string extra) =>
        $"<one:Section {Ns} name=\"{name}\" ID=\"{id}\" path=\"C:\\notebooks\\W\\{name}.one\" {extra} />";

    private void Grant() =>
        new SettingsWriter(Store, clock).SaveWriteGrant(
            new NotebookGrant(GrantKeys.NotebookKey(NotebookPath), "W", NotebookId, Write: true, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));

    private static void SetText(XElement root, int n, string text) =>
        root.DescendantsAndSelf().Single(e => (string?)e.Attribute("objectID") == G(n)).Element(One + "T")!.Value = text;

    /// <summary>Outline B as read, with its first OE's text changed.</summary>
    private static string EditedOutlineB() => OutlineAsRead(40, o => SetText(o, 41, "changed"));

    /// <summary>After a successful write, the page reads back as the read page changed by <paramref name="edit"/>; returns that XML.</summary>
    private string AfterWrite(Action<XElement> edit, string? lastModified = null)
    {
        var after = After(p =>
        {
            edit(p);
            if (lastModified is not null)
            {
                p.SetAttributeValue("lastModifiedTime", lastModified);
            }
        });
        gateway.OnUpdate = _ => gateway.Pages[PageId] = after;
        return after;
    }

    /// <summary>The read's basis, with <paramref name="date"/> or a hash replaced.</summary>
    private static PageBasisArgument BasisArgument(string? date = null, (string Id, string Hash)? hash = null)
    {
        var basis = PageBasis.From(Read);
        var hashes = new Dictionary<string, string>(basis.ElementHashes, StringComparer.Ordinal);
        if (hash is { } h)
        {
            hashes[h.Id] = h.Hash;
        }

        return new PageBasisArgument(date ?? basis.LastModifiedTime, basis.PageHash, hashes);
    }

    private PageWriteServices Services(IOneNoteGateway g, IssuedPathCaches? issued = null, ReadAccess? readAccess = null) => new(
        g,
        new WriteAccess(g, Store.Read),
        readAccess ?? NewReadAccess(g),
        new PageSnapshot(g, new JournalStore(Store.Read), clock, copies),
        issued);

    /// <summary>Backlog 40: the attachment copier the page snapshot uses; the real one unless a test sets it.</summary>
    private AttachmentCopies? copies;

    private ReadAccess NewReadAccess(IOneNoteGateway g) => new(g, Store.Read, new SettingsWriter(Store, clock), clock);

    private UpdatePageContentUseCase UseCase(IOneNoteGateway? over = null, bool withDialog = false, IssuedPathCaches? issued = null, ReadAccess? readAccess = null)
    {
        var g = over ?? gateway;
        var dialog = withDialog ? new WriteGrantDialog(g, new SettingsWriter(Store, clock), clock) : null;
        return new UpdatePageContentUseCase(Services(g, issued, readAccess), new WritePipeline(writeLock, g, cache, Store.Read, TimeProvider.System, dialog: dialog));
    }

    /// <summary>
    /// <paramref name="page"/> with a new OE <c>96</c> in Outline <c>40</c> holding an attachment as OneNote writes it: an
    /// InsertedFile with no objectID, its source at <paramref name="source"/> and its temp copy at <paramref name="cache"/>.
    /// </summary>
    private static string WithAttachment(string page, string source, string cache)
    {
        var root = XDocument.Parse(page);
        var outline = root.Descendants(One + "Outline").Single(o => (string?)o.Attribute("objectID") == G(40));
        outline.Element(One + "OEChildren")!.Add(new XElement(One + "OE", new XAttribute("objectID", G(96)),
            new XElement(One + "InsertedFile", new XAttribute("pathCache", cache), new XAttribute("pathSource", source), new XAttribute("preferredName", "kept.txt"))));
        return root.ToString();
    }

    /// <summary>A new Outline (no objectIDs) holding one OE with <paramref name="oeAttributes"/>.</summary>
    private static string NewOutline(string oeAttributes) =>
        $"<one:Outline><one:OEChildren><one:OE {oeAttributes}><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>";

    /// <summary>A new Outline whose OE inserts the file at <paramref name="path"/>.</summary>
    private static string FileOutline(string path) =>
        $"<one:Outline><one:OEChildren><one:OE><one:InsertedFile pathSource=\"{System.Security.SecurityElement.Escape(path)}\" preferredName=\"a.txt\" /></one:OE></one:OEChildren></one:Outline>";

    /// <summary><paramref name="page"/> with a new OE <c>96</c> in Outline <c>40</c> holding InsertedFile <c>95</c> at <paramref name="path"/>.</summary>
    private static string WithFile(string page, string path)
    {
        var root = XDocument.Parse(page);
        var outline = root.Descendants(One + "Outline").Single(o => (string?)o.Attribute("objectID") == G(40));
        outline.Element(One + "OEChildren")!.Add(new XElement(One + "OE", new XAttribute("objectID", G(96)),
            new XElement(One + "InsertedFile", new XAttribute("objectID", G(95)), new XAttribute("pathSource", path), new XAttribute("preferredName", "a.txt"))));
        return root.ToString();
    }

    /// <summary>Outline <paramref name="n"/> of <paramref name="page"/>, as sent text.</summary>
    private static string OutlineOf(string page, int n) =>
        Text(new XElement(XDocument.Parse(page).Descendants().Single(e => (string?)e.Attribute("objectID") == G(n))));

    /// <summary>After a successful write to the vault page, it reads back as the read page changed by <paramref name="edit"/>.</summary>
    private void VaultAfterWrite(Action<XElement> edit)
    {
        var root = XDocument.Parse(gateway.Pages[VaultPageId]);
        edit(root.Root!);
        gateway.OnUpdate = _ => gateway.Pages[VaultPageId] = root.ToString();
    }

    private void GrantVaultRead() =>
        new SettingsWriter(Store, clock).SaveReadGrant(new ProtectedSectionGrant(
            GrantKeys.SectionKey(@"C:\notebooks\W\Vault.one"), "Vault", GrantKeys.NotebookKey(NotebookPath), ProtectedId, clock.GetUtcNow(), GrantedVia.Cli));

    private UpdatePageContentTool Tool(IOneNoteGateway? over = null) => new(new ToolRunner(NullLogger<ToolRunner>.Instance), UseCase(over));

    private async Task AssertRefusedAsync()
    {
        Assert.Empty(gateway.UpdateCalls);
        Assert.False(Directory.Exists(Folder) && Directory.EnumerateFileSystemEntries(Folder).Any());
        await AssertLockFreeAsync();
    }

    private async Task AssertLockFreeAsync()
    {
        using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(500), Ct);
    }

    private static List<string> Codes(JsonElement root) =>
        [.. root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()!)];

    private static string Warning(JsonElement root, string code) =>
        root.GetProperty("warnings").EnumerateArray().First(w => w.GetProperty("code").GetString() == code).GetProperty("message").GetString()!;

    private static JsonElement Ok(CallToolResult result)
    {
        Assert.NotNull(result.StructuredContent);
        var root = result.StructuredContent.Value;
        Assert.False(result.IsError, root.GetRawText());
        Assert.True(root.GetProperty("ok").GetBoolean());
        TextBlockAssert.Matches(result);
        return root;
    }

    private static JsonElement Error(CallToolResult result, string code)
    {
        Assert.True(result.IsError, result.StructuredContent?.GetRawText());
        TextBlockAssert.Matches(result);
        var error = result.StructuredContent!.Value.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        return error;
    }

    /// <summary>Wraps the fake: runs <paramref name="onPageRead"/> before each <c>GetPageContent</c>.</summary>
    private sealed class ProbingGateway(FakeGateway inner, Func<Task> onPageRead) : IOneNoteGateway
    {
        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct) => inner.GetHierarchyAsync(startNodeId, scope, ct);

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => inner.GetHierarchyParentAsync(objectId, ct);

        public async Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct)
        {
            await onPageRead();
            return await inner.GetPageContentAsync(pageId, pageInfo, ct);
        }

        public Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct) => inner.GetBinaryPageContentAsync(pageId, callbackId, ct);

        public Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct) => inner.FindPagesAsync(startNodeId, query, includeUnindexed, ct);

        public Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct) => inner.FindMetaAsync(startNodeId, name, includeUnindexed, ct);

        public Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => inner.GetHyperlinkToObjectAsync(hierarchyId, pageContentObjectId, ct);

        public Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => inner.GetWebHyperlinkToObjectAsync(hierarchyId, pageContentObjectId, ct);

        public Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct) => inner.GetSpecialLocationAsync(location, ct);

        public Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct) => inner.NavigateToAsync(hierarchyId, objectId, ct);

        public Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct) => inner.CreateNewPageAsync(sectionId, style, ct);

        public Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct) => inner.CreateSectionAsync(parentId, sectionFileName, ct);

        public Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct) => inner.CreateSectionGroupAsync(parentId, groupName, ct);

        public Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct) => inner.CreateNotebookAsync(folderPath, ct);

        public Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct) => inner.UpdatePageContentAsync(pageXml, expectedLastModified, ct);

        public Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct) => inner.DeletePageContentAsync(pageId, objectId, expectedLastModified, ct);


        public Task UpdateHierarchyAsync(string changesXml, CancellationToken ct) => inner.UpdateHierarchyAsync(changesXml, ct);

        public Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct) => inner.DeleteHierarchyAsync(objectId, expectedLastModified, permanent, ct);

        public Task WaitForAbandonedWritesAsync(CancellationToken ct) => inner.WaitForAbandonedWritesAsync(ct);
    }
}
