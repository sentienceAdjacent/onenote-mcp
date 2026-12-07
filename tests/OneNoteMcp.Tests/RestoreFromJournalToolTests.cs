using System.Collections.Concurrent;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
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
/// Story 2.11: <c>restore_from_journal</c> through the AD-7 write pipeline as a <c>Create</c>, one test per row of the
/// plan's I/O matrix and Q2–Q6. Notebook <c>W</c> holds an open section, a password-protected one, a section inside the
/// group <c>G</c>, and the recycle bin; entries are made by a real <see cref="PageSnapshot"/> of the synthetic page
/// (one protected, DPAPI) or written straight to the journal for the cases a snapshot can't make. Each test has a write
/// lock of its own and checks it is free again; refusals before step 7 leave no section, page or content write.
/// </summary>
public sealed class RestoreFromJournalToolTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W\";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string ProtectedId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string GroupId = "{GW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string InnerId = "{SI000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string RemadeId = "{SR000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string RecoveredId = "{SC000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string TemplateId = "{7E000000-0000-4000-8000-000000000001}{20}{B0}";
    private const string NewPageDate = "2026-11-12T01:00:00.000Z";
    private const string ClearedDate = "2026-11-12T01:00:05.000Z";
    private const string Title = "Synthetic Update";

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly WriteLock writeLock;
    private readonly PageTextCache cache = PageTextCache.WithDefaults();
    private readonly List<SectionSpec> sections =
    [
        new(SectionId, "Open", null, string.Empty),
        new(ProtectedId, "Vault", null, "encrypted=\"true\""),
        new(InnerId, "Inner", "G", string.Empty),
    ];

    private readonly List<TimeSpan> recheckDelays = [];

    private bool template;

    /// <summary>The whole result of the last <see cref="PermanentlyDeleteAsync"/>, for its warnings (backlog 40).</summary>
    private JsonElement lastDelete;

    /// <summary>What a re-read of the new page returns for the XML written to it (backlog 35): all of it, unless a test drops something.</summary>
    private Func<string, string> kept = xml => xml;

    /// <summary>The wait before the second re-read, with the call's token (backlog 35); none unless a test sets one.</summary>
    private Func<CancellationToken, Task> wait = _ => Task.CompletedTask;

    /// <summary>Runs in the wait before the second re-read, with the call's token (backlog 35).</summary>
    private Action<CancellationToken>? onRecheck;

    public RestoreFromJournalToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);

        gateway.Parents[NotebookId] = string.Empty;
        gateway.Parents[SectionId] = NotebookId;
        gateway.Parents[ProtectedId] = NotebookId;
        gateway.Parents[GroupId] = NotebookId;
        gateway.Parents[InnerId] = GroupId;
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        Self(GroupId, $"<one:SectionGroup {Ns} name=\"G\" ID=\"{GroupId}\" path=\"C:\\notebooks\\W\\G\" />");
        foreach (var section in sections)
        {
            Self(section.Id, section.Xml(withNs: true));
        }

        gateway.Pages[PageId] = Snapshot;
        gateway.OnCreated = (_, id) => gateway.Pages[id] = NewPage(id, NewPageDate, template);
        gateway.OnDelete = (page, _) => gateway.Pages[page] = NewPage(page, ClearedDate, withTemplate: false);
        gateway.OnUpdate = xml => gateway.Pages[(string)XDocument.Parse(xml).Root!.Attribute("ID")!] = kept(xml);
        Grant();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewId => FakeGateway.CreatedPageId(1);

    private string Folder => temp.Combine("journal");

    /// <summary>The old folders (AD-10), made up under the temp folder; null unless a test sets them.</summary>
    private LegacyLocations? legacy;

    private SettingsStore Store => new(temp.Combine("settings.json"), Folder, legacy: legacy);

    public void Dispose() => temp.Dispose();

    // --- Story #260 (AD-10): the old default journal, read in place as a second source ----------------------------------

    [Fact]
    public async Task AnEntryInTheOldDefaultJournal_IsRestored_AndTheOldFolderIsNotWritten()
    {
        var entryId = await EntryAsync(SectionId);
        legacy = LegacyLocations.Under(temp.Combine("Roaming"), temp.Combine("Local"));
        Directory.CreateDirectory(legacy.JournalFolder!);
        var source = Assert.Single(Directory.GetFiles(Folder, "*" + JournalFiles.Extension));
        var moved = Path.Combine(legacy.JournalFolder!, Path.GetFileName(source));
        File.Move(source, moved);
        var before = File.ReadAllBytes(moved);

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Single(gateway.CreateCalls);
        Assert.Equal(before, File.ReadAllBytes(moved));
        Assert.Equal([Path.GetFileName(moved)], Directory.GetFiles(legacy.JournalFolder!).Select(Path.GetFileName));
        Assert.Single(gateway.UpdateCalls);
    }

    // --- The matrix ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RestoreInPlace_CreatesAPageInTheEntrysSection_AndWritesTheSnapshotWithEveryObjectIdStripped()
    {
        var entryId = await EntryAsync(SectionId);
        cache.Set(NewId, DateTimeOffset.UnixEpoch, "cached text", long.MaxValue);

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal((SectionId, NewPageStyle.BlankPageWithTitle), Assert.Single(gateway.CreateCalls));
        Assert.Empty(gateway.CreateSectionCalls);
        Assert.Empty(gateway.DeleteCalls);
        var (xml, date) = Assert.Single(gateway.UpdateCalls);
        Assert.Equal(NewPageDate, date); // the new page's own date: force false, the gateway's date rule holds
        var page = XDocument.Parse(xml).Root!;
        Assert.Equal(NewId, (string?)page.Attribute("ID"));
        Assert.DoesNotContain(page.DescendantsAndSelf(), e => e.Attribute("objectID") is not null);
        Assert.Equal(
            XDocument.Parse(Read).Root!.Descendants(XName.Get("T", OneNoteXml.Namespace2013)).Select(t => t.Value),
            page.Descendants(XName.Get("T", OneNoteXml.Namespace2013)).Select(t => t.Value));
        Assert.Empty(SchemaValidation.Problems(xml));
        var meta = root.GetProperty("meta");
        Assert.Equal(NewId, meta.GetProperty("pageId").GetString());
        Assert.Equal(SectionId, meta.GetProperty("parentId").GetString());
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.False(cache.TryGet(NewId, DateTimeOffset.UnixEpoch, out _));
        Assert.Equal(meta.GetProperty("correlationId").GetString(), Assert.Single(holds).CorrelationId);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AnExistingPage_IsNeverWritten_OnlyThePageCreateNewPageReturned()
    {
        var entryId = await EntryAsync(SectionId);
        template = true;

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.All(gateway.UpdateCalls, call => Assert.Equal(NewId, (string?)XDocument.Parse(call.PageXml).Root!.Attribute("ID")));
        Assert.All(gateway.DeleteCalls, call => Assert.Equal(NewId, call.PageId));
        Assert.DoesNotContain(gateway.UpdateCalls, call => call.PageXml.Contains(PageId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SectionRemade_AtTheSameNamePath_GetsThePage_WithRestoredElsewhere()
    {
        var entryId = await EntryAsync(SectionId);
        Replace(SectionId, new SectionSpec(RemadeId, "OPEN", null, string.Empty)); // names compare ignoring case

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(RemadeId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(RemadeId, root.GetProperty("meta").GetProperty("parentId").GetString());
        Assert.Contains("parentNamePath", Warning(root, "restoredElsewhere"), StringComparison.Ordinal);
        Assert.Empty(gateway.CreateSectionCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task SectionRemadeInAGroup_MatchesGroupAndName_SegmentBySegment()
    {
        var entryId = await EntryAsync(InnerId);
        Replace(InnerId, new SectionSpec(RemadeId, "inner", "g", string.Empty));
        sections.Add(new SectionSpec(RecoveredId, "Inner", null, string.Empty)); // the same name, but not in G

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(RemadeId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(["restoredElsewhere"], Codes(root));
    }

    [Fact]
    public async Task SectionGone_CreatesRecovered_UnderTheNotebookByParentId_AndPutsThePageThere()
    {
        var entryId = await EntryAsync(SectionId);
        sections.RemoveAll(s => s.Id == SectionId);

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal((NotebookId, "Recovered.one"), Assert.Single(gateway.CreateSectionCalls));
        Assert.Equal(FakeGateway.CreatedSectionId(1), Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(FakeGateway.CreatedSectionId(1), root.GetProperty("meta").GetProperty("parentId").GetString());
        Assert.Contains("Recovered", Warning(root, "restoredElsewhere"), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    // --- Backlog 40: the journal's copies of attachments and recordings ---------------------------------------------

    [Fact]
    public async Task APermanentlyDeletedPagesAttachmentAndRecording_ComeBackFromTheJournalsCopies_WithTheOriginalBytes()
    {
        byte[] text = [.. "55 bytes of text"u8], audio = [1, 2, 3, 4, 5, 6, 7, 8];
        var attachment = GuidFile(OneNoteTemp, text);
        var recording = GuidFile(OneNoteTemp, audio);
        gateway.Pages[PageId] = WithFiles(("InsertedFile", attachment), ("MediaFile", recording));
        var root = await PermanentlyDeleteAsync(PageId, Copier());
        Assert.DoesNotContain("filesNotKept", Codes(lastDelete));
        var entryId = root.GetProperty("journalEntryId").GetString()!;

        // OneNote's own copies are gone, as after a restart that moved them to its cache folder.
        File.Delete(attachment);
        File.Delete(recording);
        var sent = CaptureSentFiles();

        var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Empty(Codes(restored));
        Assert.Equal(2, sent.Count);
        Assert.All(sent, s =>
        {
            Assert.Equal(RestoreTemp, Path.GetDirectoryName(s.PathCache), ignoreCase: true);
            Assert.Matches(@"^\{[0-9a-f-]{36}\}\.bin$", Path.GetFileName(s.PathCache));
            Assert.False(File.Exists(s.PathCache), "the temporary copy is deleted after the restore");
        });
        Assert.Equal([text, audio], sent.Select(s => s.Bytes));
        var xml = Assert.Single(gateway.UpdateCalls).PageXml;
        Assert.DoesNotContain("pathSource", xml, StringComparison.Ordinal);
        Assert.DoesNotContain(OneNoteTemp, xml, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public async Task AProtectedEntrysCopy_IsDecrypted_IntoItsOwnSection()
    {
        byte[] secret = [.. "protected attachment"u8];
        var entryId = await CopyingEntryAsync(ProtectedId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, secret))), Copier());
        var copyFolder = Path.Combine(Folder, JournalFiles.FilesFolderName);
        Assert.DoesNotContain("protected attachment", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Assert.Single(Directory.GetFiles(copyFolder)))), StringComparison.Ordinal);
        var sent = CaptureSentFiles();

        var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(ProtectedId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(secret, Assert.Single(sent).Bytes);
        Assert.DoesNotContain("binaryMissing", Codes(restored));
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public async Task ACopyThatIsGoneOrAltered_FallsBackToTheTempRule_ElseIsBinaryMissing()
    {
        // In the real temp folder, as OneNote's own copies are: the 2026-11-12 rule may send one that still exists (Q7).
        var stays = GuidFile(Path.GetTempPath(), [1, 2, 3]);
        var goes = GuidFile(Path.GetTempPath(), [4, 5, 6]);
        try
        {
            var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", stays), ("InsertedFile", goes)), Copier(oneNoteTemp: Path.GetTempPath()));
            var copies = Directory.GetFiles(Path.Combine(Folder, JournalFiles.FilesFolderName)).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(2, copies.Count);
            File.Delete(copies[0]);
            File.WriteAllBytes(copies[1], [9, 9, 9]); // altered: its hash no longer matches
            File.Delete(goes);

            var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            var xml = Assert.Single(gateway.UpdateCalls).PageXml;
            var file = Assert.Single(XDocument.Parse(xml).Descendants(XName.Get("InsertedFile", OneNoteXml.Namespace2013)));
            Assert.Equal(stays, (string?)file.Attribute("pathCache"), ignoreCase: true);
            Assert.Contains("1 attachment", Warning(restored, "binaryMissing"), StringComparison.Ordinal);
            Assert.StartsWith("Attachments and media the journal didn't keep a copy of", WarningUserAction(restored, "binaryMissing"), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(stays);
            File.Delete(goes);
        }
    }

    [Fact]
    public async Task AWriteAbandonedAtTheDeadline_KeepsTheTemporaryCopies_UntilOneNoteLetsGoOfIt()
    {
        // Backlog 40 review: OneNote may still be reading the copy after the deadline; it goes only once the abandoned write settles.
        var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [1, 2, 3]))), Copier());
        var abandoned = new TaskCompletionSource();
        gateway.OnUpdateCall = async token =>
        {
            gateway.AbandonedWrites = abandoned;
            await Task.Delay(Timeout.Infinite, token);
        };

        var error = Error(await Tool(deadline: TimeSpan.FromMilliseconds(1500)).RestoreFromJournal(entryId, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        var copy = Assert.Single(Directory.GetFiles(RestoreTemp));
        abandoned.SetResult();
        for (var i = 0; i < 100 && File.Exists(copy); i++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.False(File.Exists(copy));
    }

    [Fact]
    public async Task AKeptCopyWhoseKindDoesntMatchItsElement_IsNotSent_AndTheElementFallsBack()
    {
        // Backlog 40 review: keptFiles say index 0 is a recording, but the element there is an attachment.
        var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [1, 2, 3]))), Copier());
        var path = EntryFile(entryId);
        var entry = JournalStore.Read(path);
        File.Delete(path);
        new JournalStore(Store.Read).WriteTo(Path.GetDirectoryName(path)!, entry with { KeptFiles = [entry.KeptFiles![0] with { Kind = MissingBinary.MediaKind }] });
        var sent = CaptureSentFiles();

        var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Empty(sent);
        Assert.Contains("1 attachment", Warning(restored, "binaryMissing"), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public async Task TheTemporaryCopy_IsStillThereAtTheReRead_AndGoneAfterTheRestore()
    {
        // Phill, Inbox, 2026-12-04 (A): the copies go only after the re-read.
        var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [1, 2, 3]))), Copier());
        var thereAtRead = new List<bool>();
        var reads = new ReadCounter(gateway, () =>
        {
            thereAtRead.Add(Directory.GetFiles(RestoreTemp).Length == 1);
            return null;
        });

        Ok(await Tool(reads).RestoreFromJournal(entryId, Ct));

        Assert.True(thereAtRead[^1], "the re-read after the write still found the temporary copy");
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public async Task AFailedProtectedRestore_WhoseCopyCantBeDeleted_SaysSoInItsMessage_CountsOnly()
    {
        // Phill, Inbox, 2026-12-04 (B): no contract change, a sentence in the error's message.
        var entryId = await CopyingEntryAsync(ProtectedId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [.. "secret"u8]))), Copier());
        FileStream? holder = null;
        gateway.OnUpdateCall = _ =>
        {
            holder = new FileStream(Directory.GetFiles(RestoreTemp).Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Task.CompletedTask;
        };
        gateway.UpdateFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "UpdatePageContent failed: hrModalDialogOpen.", unchecked((int)0x80042030));

        try
        {
            var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "ModalDialogOpen");

            var message = error.GetProperty("message").GetString()!;
            Assert.Contains("1 unencrypted temporary copy", message, StringComparison.Ordinal);
            Assert.DoesNotContain(RestoreTemp, message, StringComparison.OrdinalIgnoreCase);
            Assert.True(error.GetProperty("retryable").GetBoolean());
        }
        finally
        {
            holder?.Dispose();
        }
    }

    [Fact]
    public async Task AFailedPlainRestore_DeletesItsCopy_WithNoNote()
    {
        var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [1, 2, 3]))), Copier());
        gateway.UpdateFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "UpdatePageContent failed: hrModalDialogOpen.", unchecked((int)0x80042030));

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "ModalDialogOpen");

        Assert.DoesNotContain("temporary cop", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public async Task AProtectedEntrysCopyThatCantBeDeleted_IsTriedAgain_ThenWarnsFileCopyMayRemain()
    {
        var entryId = await CopyingEntryAsync(ProtectedId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [.. "secret"u8]))), Copier());
        FileStream? holder = null;
        var inner = gateway.OnUpdate;
        gateway.OnUpdate = xml =>
        {
            var cache = XDocument.Parse(xml).Descendants().Select(e => (string?)e.Attribute("pathCache")).OfType<string>().Single();
            holder = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // no FileShare.Delete: deletes fail
            inner?.Invoke(xml);
        };

        try
        {
            var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Contains("fileCopyMayRemain", Codes(restored));
            var message = Warning(restored, "fileCopyMayRemain");
            Assert.Contains("1 unencrypted temporary copy", message, StringComparison.Ordinal);
            Assert.DoesNotContain(RestoreTemp, message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
        }
        finally
        {
            holder?.Dispose();
        }
    }

    [Fact]
    public async Task APlainEntrysCopyThatCantBeDeleted_GivesNoWarning()
    {
        var entryId = await CopyingEntryAsync(SectionId, WithFiles(("InsertedFile", GuidFile(OneNoteTemp, [1, 2]))), Copier());
        FileStream? holder = null;
        var inner = gateway.OnUpdate;
        gateway.OnUpdate = xml =>
        {
            var cache = XDocument.Parse(xml).Descendants().Select(e => (string?)e.Attribute("pathCache")).OfType<string>().Single();
            holder = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            inner?.Invoke(xml);
        };

        try
        {
            var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.DoesNotContain("fileCopyMayRemain", Codes(restored));
        }
        finally
        {
            holder?.Dispose();
        }
    }

    [Fact]
    public async Task APermanentDeleteThatCantKeepAFile_WarnsFilesNotKept_AndStillDeletes()
    {
        gateway.Pages[PageId] = WithFiles(("InsertedFile", GuidFile(OneNoteTemp, new byte[11])), ("MediaFile", GuidFile(OneNoteTemp, new byte[3])));

        await PermanentlyDeleteAsync(PageId, Copier(new AttachmentCopyLimits(10, 100, 100, 0)));

        var warning = lastDelete.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("code").GetString() == "filesNotKept");
        Assert.Equal(
            $"The journal entry didn't keep a copy of 1 file of page {PageId}: 1 attachment over a size limit. These files can't be restored from this entry.",
            warning.GetProperty("message").GetString());
        Assert.DoesNotContain(OneNoteTemp, warning.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    // --- Story 5.6 AC 5: entries a permanent delete wrote -----------------------------------------------------------

    [Fact]
    public async Task APermanentlyDeletedPagesEntry_RestoresAsANewPage_WithTheSnapshotsContent()
    {
        var root = await PermanentlyDeleteAsync(PageId);
        var entryId = root.GetProperty("journalEntryId").GetString()!;

        var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(SectionId, Assert.Single(gateway.CreateCalls).SectionId);
        var page = XDocument.Parse(Assert.Single(gateway.UpdateCalls).PageXml).Root!;
        Assert.Equal(NewId, (string?)page.Attribute("ID"));
        Assert.Equal(
            XDocument.Parse(Read).Root!.Descendants(XName.Get("T", OneNoteXml.Namespace2013)).Select(t => t.Value),
            page.Descendants(XName.Get("T", OneNoteXml.Namespace2013)).Select(t => t.Value));
        Assert.Equal(NewId, restored.GetProperty("meta").GetProperty("pageId").GetString());
    }

    [Fact]
    public async Task APermanentlyDeletedSectionsPageEntry_RestoresIntoRecovered_SinceTheSectionIsGone()
    {
        var root = await PermanentlyDeleteAsync(SectionId);
        var pageEntry = Assert.Single(root.GetProperty("pageEntryIds").EnumerateArray()).GetString()!;
        sections.RemoveAll(s => s.Id == SectionId);

        var restored = Ok(await Tool().RestoreFromJournal(pageEntry, Ct));

        Assert.Equal((NotebookId, "Recovered.one"), Assert.Single(gateway.CreateSectionCalls));
        Assert.Equal(FakeGateway.CreatedSectionId(1), restored.GetProperty("meta").GetProperty("parentId").GetString());
        Assert.Contains("Recovered", Warning(restored, "restoredElsewhere"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APermanentDeletesPageEntry_UnderTheToolsOldName_StillRestores()
    {
        // #275 renamed permanently_delete_hierarchy_object to permanently_delete_object. Entries written before keep the
        // old name in operation, which restore never reads.
        var entryId = WriteEntry(Plain() with { Operation = "permanently_delete_hierarchy_object", OperationClass = nameof(OperationClass.PermanentDelete) });

        var restored = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(SectionId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(NewId, restored.GetProperty("meta").GetProperty("pageId").GetString());
    }

    [Fact]
    public async Task AnExistingRecovered_IsUsedAsFound_AndOneInAGroupDoesntCount()
    {
        var entryId = await EntryAsync(SectionId);
        sections.RemoveAll(s => s.Id == SectionId);
        sections.Add(new SectionSpec(InnerId + "x", "Recovered", "G", string.Empty));
        sections.Add(new SectionSpec(RecoveredId, "recovered", null, string.Empty));

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Empty(gateway.CreateSectionCalls);
        Assert.Equal(RecoveredId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(["restoredElsewhere"], Codes(root));
    }

    [Fact]
    public async Task ASectionInTheRecycleBin_IsNotLive()
    {
        var entryId = await EntryAsync(SectionId);
        Replace(SectionId, new SectionSpec(SectionId, "Open", null, "isInRecycleBin=\"true\""));

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Single(gateway.CreateSectionCalls);
    }

    [Fact]
    public async Task NotebookNotOpen_IsObjectNotFound_AskingToOpenItsPath_EvenWhenAnOpenNotebookHasTheEntrysNotebookId()
    {
        var entryId = await EntryAsync(SectionId);
        notebookPathOverride = @"C:\elsewhere\W"; // the same ID, another path: never matched by notebookId (AD-8)

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "ObjectNotFound");

        Assert.Contains(NotebookPath.TrimEnd('\\'), error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.True(error.GetProperty("retryable").GetBoolean()); // AD-9: retryable once the user opens it
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task NoWriteGrant_AndNoDialog_IsWriteNotGranted()
    {
        var entryId = await EntryAsync(SectionId);
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");

        Error(await Tool().RestoreFromJournal(entryId, Ct), "WriteNotGranted");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task NoWriteGrant_RaisesTheGrantDialog_AsCreatePageDoes_ThenRestores()
    {
        var entryId = await EntryAsync(SectionId);
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");
        var prompt = new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted));

        Ok(await RestoreWithPrompt(prompt, entryId));

        Assert.Equal(new WriteGrantQuestion(NotebookId, "W", NotebookPath, GrantKeys.NotebookKey(NotebookPath)), Assert.Single(prompt.WriteQuestions));
        Assert.Empty(prompt.Questions);
        Assert.Single(gateway.UpdateCalls);
    }

    [Fact]
    public async Task NoWriteGrant_DialogDeclined_IsWriteNotGranted()
    {
        var entryId = await EntryAsync(SectionId);
        File.WriteAllText(Store.Path, """{"schemaVersion": 1}""");

        Error(await RestoreWithPrompt(new FakePrompt(new GrantPromptResult(GrantPromptStatus.Declined)), entryId), "WriteNotGranted");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task TargetLocked_IsSectionLocked_Retryable_NoFallThrough()
    {
        var entryId = await EntryAsync(SectionId);
        Replace(SectionId, new SectionSpec(SectionId, "Open", null, "locked=\"true\""));

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "SectionLocked");

        Assert.True(error.GetProperty("retryable").GetBoolean());
        await AssertRefusedAsync();
    }

    /// <summary>Backlog 37: a restore still sends its page's title, without an objectID, where a page write may not.</summary>
    private static void AssertSentAnIdlessTitle(string pageXml)
    {
        var title = XDocument.Parse(pageXml).Root!.Element(XName.Get("Title", OneNoteXml.Namespace2013));
        Assert.NotNull(title);
        Assert.DoesNotContain(title.DescendantsAndSelf(), e => e.Attribute("objectID") is not null);
    }

    [Fact]
    public async Task Protected_SectionLive_IsRestoredThere_WithTheWriteGrantOnly_NoReadDialog_AndNothingNamesItsContent()
    {
        var entryId = await EntryAsync(ProtectedId);
        Assert.Contains("\"protected\"", RawEntry(entryId), StringComparison.Ordinal); // DPAPI on disk
        var prompt = new FakePrompt();

        var result = await RestoreWithPrompt(prompt, entryId);

        var root = Ok(result);
        Assert.Equal(ProtectedId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(ProtectedId, root.GetProperty("meta").GetProperty("parentId").GetString());
        Assert.Empty(prompt.Order); // neither the read-grant nor the write-grant dialog
        AssertSentAnIdlessTitle(Assert.Single(gateway.UpdateCalls).PageXml);
        AssertNamesNothing(result);
        await AssertLockFreeAsync();
    }

    [Theory]
    [InlineData("exportRoot")]
    [InlineData("backups")]
    public async Task D180_ProtectedByPath_SectionLive_IsRestoredThere_WithTheWriteGrantOnly_NoReadDialog_AndNothingNamesItsContent(string root)
    {
        // D180: the Vault carries no marker; it is protected only by its path, under an export root or the journal's
        // backups folder (entry 15), so its entry is protected and goes back only into it.
        var at = root == "exportRoot" ? @"C:\exports\Vault.one" : Path.Combine(Folder, JournalFiles.BackupsFolderName, "Vault.one");
        if (root == "exportRoot")
        {
            TestSettings.SetExportRoots(temp.Combine("settings.json"), @"C:\exports");
        }

        var vault = new SectionSpec(ProtectedId, "Vault", null, string.Empty, at);
        Replace(ProtectedId, vault);
        Self(ProtectedId, vault.Xml(withNs: true));
        var entryId = await EntryAsync(ProtectedId, Protection.From(Store.Read()));
        Assert.Contains("\"protected\"", RawEntry(entryId), StringComparison.Ordinal); // DPAPI on disk
        var prompt = new FakePrompt();

        var result = await RestoreWithPrompt(prompt, entryId);

        var ok = Ok(result);
        Assert.Equal(ProtectedId, Assert.Single(gateway.CreateCalls).SectionId);
        Assert.Equal(ProtectedId, ok.GetProperty("meta").GetProperty("parentId").GetString());
        Assert.Empty(prompt.Order);
        AssertSentAnIdlessTitle(Assert.Single(gateway.UpdateCalls).PageXml);
        AssertNamesNothing(result);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task Protected_SectionLocked_IsSectionLocked_RetryableAfterUnlock()
    {
        var entryId = await EntryAsync(ProtectedId);
        Replace(ProtectedId, new SectionSpec(ProtectedId, "Vault", null, "encrypted=\"true\" locked=\"true\""));

        var result = await Tool().RestoreFromJournal(entryId, Ct);

        Assert.True(Error(result, "SectionLocked").GetProperty("retryable").GetBoolean());
        AssertNamesNothing(result);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task Protected_SectionGone_IsObjectNotFound_NamingTheEntryFile_NeverParentNamePathOrRecovered()
    {
        var entryId = await EntryAsync(ProtectedId);
        sections.RemoveAll(s => s.Id == ProtectedId);
        sections.Add(new SectionSpec(RemadeId, "Vault", "G", "encrypted=\"true\"")); // the same name, protected, but another file: another key
        sections.Add(new SectionSpec(RecoveredId, "Recovered", null, string.Empty));

        var result = await Tool().RestoreFromJournal(entryId, Ct);

        var error = Error(result, "ObjectNotFound");
        Assert.Contains(Path.GetFileName(EntryFile(entryId)), error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.False(error.GetProperty("retryable").GetBoolean());
        AssertNamesNothing(result);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task Protected_SectionNoLongerProtected_IsObjectNotFound()
    {
        var entryId = await EntryAsync(ProtectedId);
        Replace(ProtectedId, new SectionSpec(ProtectedId, "Vault", null, string.Empty));

        var result = await Tool().RestoreFromJournal(entryId, Ct);

        var error = Error(result, "ObjectNotFound");
        Assert.True(error.GetProperty("retryable").GetBoolean()); // AD-9: retryable once the user protects it again
        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains("password-protect", userAction, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(EntryFile(entryId)), userAction, StringComparison.Ordinal);
        AssertNamesNothing(result);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData("hierarchy")]
    [InlineData("onenoteBackup")]
    public async Task HierarchyAndBackupEntries_AreNotSupported_BeforeAnyComCall(string kind)
    {
        var entryId = WriteEntry(Plain() with { SnapshotKind = kind, Xml = null, BackupFile = kind == "onenoteBackup" ? temp.Combine("journal\\backup-1.one") : null });

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "NotSupported");

        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains(kind == "onenoteBackup" ? "backup-1.one" : Path.GetFileName(EntryFile(entryId)), userAction, StringComparison.Ordinal);
        if (kind == "onenoteBackup")
        {
            Assert.Contains("backups folder inside the journal folder", userAction, StringComparison.Ordinal);
            Assert.Contains("copy it outside the journal folder and open the copy in OneNote", userAction, StringComparison.Ordinal);
        }

        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task SoftDeletedSectionEntry_IsNotSupported_SayingTheSectionIsInTheRecycleBinUnderItsId()
    {
        // Story 5.5 Q4: the entry can't bring a section back; the recycle bin can.
        var entryId = WriteEntry(Plain() with
        {
            SnapshotKind = JournalEntry.HierarchyKind,
            Operation = SoftDeleteUseCase.OperationName,
            OperationClass = nameof(OperationClass.SoftDelete),
            ObjectId = SectionId,
            ParentId = NotebookId,
            ParentNamePath = string.Empty,
            Xml = $"<one:Section {Ns} name=\"Open\" ID=\"{SectionId}\" path=\"C:\\notebooks\\W\\Open.one\"><one:Page ID=\"{PageId}\" name=\"{Title}\" /></one:Section>",
        });

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "NotSupported");

        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains(SectionId, userAction, StringComparison.Ordinal);
        Assert.Contains("recycle bin under the same ID", userAction, StringComparison.Ordinal);
        Assert.DoesNotContain(Title, error.GetRawText(), StringComparison.Ordinal);
        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task SoftDeletedGroupEntry_IsNotSupported_SayingItsSectionsAreInTheRecycleBin_AndTheEntryRecordsItsLayout()
    {
        var entryId = WriteEntry(Plain() with
        {
            SnapshotKind = JournalEntry.HierarchyKind,
            Operation = SoftDeleteUseCase.OperationName,
            OperationClass = nameof(OperationClass.SoftDelete),
            ObjectId = GroupId,
            ParentId = NotebookId,
            ParentNamePath = string.Empty,
            Title = "G",
            Xml = $"<one:SectionGroup {Ns} name=\"G\" ID=\"{GroupId}\" path=\"C:\\notebooks\\W\\G\"><one:Section name=\"Inner\" ID=\"{InnerId}\" path=\"C:\\notebooks\\W\\G\\Inner.one\" /></one:SectionGroup>",
        });

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "NotSupported");

        var userAction = error.GetProperty("userAction").GetString()!;
        Assert.Contains("one by one", userAction, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(EntryFile(entryId)), userAction, StringComparison.Ordinal);
        Assert.Contains("section group", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task SoftDeletedPageEntry_WithItsRecycleBinId_RestoresAsANewPage_Unchanged()
    {
        // Story 5.5 Q5: a page soft delete's entry is an ordinary page entry; the original stays in Deleted Pages.
        var entryId = WriteEntry(Plain() with
        {
            Operation = SoftDeleteUseCase.OperationName,
            OperationClass = nameof(OperationClass.SoftDelete),
            RecycleBinId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000099}",
        });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal((SectionId, NewPageStyle.BlankPageWithTitle), Assert.Single(gateway.CreateCalls));
        Assert.Single(gateway.UpdateCalls);
        Assert.Empty(gateway.DeleteHierarchyCalls);
        Assert.Equal(NewId, root.GetProperty("meta").GetProperty("pageId").GetString());
    }

    [Fact]
    public async Task UnknownEntry_IsObjectNotFound_WithNoComCall()
    {
        await EntryAsync(SectionId);
        gateway.Calls.Clear();

        var error = Error(await Tool().RestoreFromJournal(Guid.NewGuid().ToString("D"), Ct), "ObjectNotFound");

        Assert.Contains("30 days", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task UnknownEntry_WithNoJournalFolderYet_IsObjectNotFound()
    {
        Error(await Tool().RestoreFromJournal(Guid.NewGuid().ToString("N"), Ct), "ObjectNotFound");

        AssertNoComCall();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-guid")]
    public async Task BadArgument_IsInvalidArgument_NamingEntryId_AndNothingIsRead(string entryId)
    {
        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "InvalidArgument");

        Assert.Contains("entryId", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoComCall();
        Assert.False(Directory.Exists(Folder));
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task UnreadableEntry_IsJournalFailed_WithNoComCall()
    {
        var entryId = Guid.NewGuid();
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, JournalFiles.EntryName(clock.GetUtcNow().UtcDateTime, 1, entryId)), "not gzip");

        Error(await Tool().RestoreFromJournal(entryId.ToString("D"), Ct), "JournalFailed");

        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AFileFoundByNameHoldingAnotherEntry_IsJournalFailed_WithNoComCall()
    {
        var entryId = WriteEntry(Plain());
        var file = EntryFile(entryId);
        var asked = Guid.NewGuid();
        File.Move(file, file.Replace(Guid.Parse(entryId).ToString("N"), asked.ToString("N"), StringComparison.Ordinal));

        var error = Error(await Tool().RestoreFromJournal(asked.ToString("D"), Ct), "JournalFailed");

        Assert.Contains(entryId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANewerSchemaVersion_IsNotSupported_WithNoComCall()
    {
        var entryId = WriteEntry(Plain() with { SchemaVersion = JournalEntry.CurrentSchemaVersion + 1 });

        Error(await Tool().RestoreFromJournal(entryId, Ct), "NotSupported");

        AssertNoComCall();
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task SnapshotXmlThatIsntAPage_IsJournalFailed_BeforeAnyWrite()
    {
        var entryId = WriteEntry(Plain() with { Xml = $"<one:Section {Ns} />" });

        Error(await Tool().RestoreFromJournal(entryId, Ct), "JournalFailed");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task MissingBinaries_RestoreThePageWithout_Them_AndCountThemByKind()
    {
        // One image the snapshot lacked, and an attachment whose temporary copy isn't in the temp folder (Q2).
        var xml = WithInsertedFile(@"C:\Users\someone\Documents\report.docx", @"C:\Users\someone\Documents\report.docx");
        var entryId = WriteEntry(Plain() with
        {
            Xml = xml,
            BinaryComplete = false,
            MissingBinary = [new MissingBinary(MissingBinary.ImageKind, G(21), null), new MissingBinary(MissingBinary.AttachmentKind, "x", null)],
        });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        var sent = Assert.Single(gateway.UpdateCalls).PageXml;
        Assert.DoesNotContain("InsertedFile", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("report.docx", sent, StringComparison.Ordinal);
        var message = Warning(root, "binaryMissing");
        Assert.Contains("1 image", message, StringComparison.Ordinal);
        Assert.Contains("1 attachment", message, StringComparison.Ordinal);
        Assert.DoesNotContain("report", message, StringComparison.Ordinal);
        var userAction = WarningUserAction(root, "binaryMissing");
        Assert.Contains(ImagesAdvice, userAction, StringComparison.Ordinal);
        Assert.Contains(AttachmentsAdvice, userAction, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherAdvice, userAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMediaFileTheEntryListsAsMissing_IsCountedOnce()
    {
        // Backlog 34: the entry lists it, and restore drops it from the XML; only the drop counts.
        var xml = WithInsertedFile(@"C:\Users\someone\talk.wma", @"C:\Users\someone\talk.wma").Replace("InsertedFile", "MediaFile", StringComparison.Ordinal);
        var entryId = WriteEntry(Plain() with { Xml = xml, BinaryComplete = false, MissingBinary = [new MissingBinary(MissingBinary.MediaKind, G(90), null)] });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Contains("(1 media)", Warning(root, "binaryMissing"), StringComparison.Ordinal);
        Assert.Equal(AttachmentsAdvice, WarningUserAction(root, "binaryMissing"));
    }

    [Fact]
    public async Task OnlyAnAttachmentMissing_AdvisesAboutAttachmentsOnly()
    {
        // Seen live: "(1 attachment)" came with advice that opened with images.
        var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile(@"C:\Users\someone\Documents\report.docx", @"C:\Users\someone\Documents\report.docx") });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Contains("1 attachment", Warning(root, "binaryMissing"), StringComparison.Ordinal);
        var userAction = WarningUserAction(root, "binaryMissing");
        Assert.Equal(AttachmentsAdvice, userAction);
        Assert.DoesNotContain("Images", userAction, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnImageHeldByCallbackOrPath_IsDroppedAndCounted_InlineDataIsKept()
    {
        // Read is the piBasic form: its image is a one:CallbackID, which a page write can't send; here a one:File instead.
        var withFile = After(p => p.Descendants(XName.Get("CallbackID", OneNoteXml.Namespace2013)).Single()
            .ReplaceWith(new XElement(XName.Get("File", OneNoteXml.Namespace2013), new XAttribute("path", @"C:\Users\someone\secret.png"))));
        var entryId = WriteEntry(Plain() with { Xml = withFile });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        var sent = Assert.Single(gateway.UpdateCalls).PageXml;
        Assert.DoesNotContain("one:Image", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("secret.png", sent, StringComparison.Ordinal);
        Assert.Contains("1 image", Warning(root, "binaryMissing"), StringComparison.Ordinal);
        Assert.Empty(SchemaValidation.Problems(sent));
    }

    [Theory]
    [InlineData("<link rel=\"stylesheet\" href=\"file:///C:/x.css\">")]
    [InlineData("<img src=\"file:///C:/secret.png\">")]
    [InlineData("<!-- a comment -->")]
    [InlineData("<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi xlink:href=\"https://example.invalid/\">x</mi></math><![endif]-->")] // backlog 48
    public async Task TextWithRefusedHtml_IsRefusedLikeAPageWrite_BeforeAnyPageIsCreated(string html)
    {
        // Phill, 2026-11-13: restore runs the page-write HTML check on text runs too.
        XNamespace one = OneNoteXml.Namespace2013;
        var entryId = WriteEntry(Plain() with { Xml = After(p => p.Descendants(one + "T").First().Value = html) });

        var ex = Error(await Tool().RestoreFromJournal(entryId, Ct), "InvalidArgument");

        Assert.Contains("whose HTML page writes don't accept yet", ex.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(UpdatePageContentWrite.RefusedHtmlUserAction, ex.GetProperty("userAction").GetString());
        Assert.Empty(gateway.UpdateCalls);
        Assert.Empty(gateway.CreateCalls);
    }

    [Fact]
    public async Task TextWithAllowedHtml_Restores()
    {
        XNamespace one = OneNoteXml.Namespace2013;
        var entryId = WriteEntry(Plain() with
        {
            Xml = After(p => p.Descendants(one + "T").First().Value =
                "<span style=\"font-weight:bold\">a</span> <a href=\"https://example.com/\">b</a> <b>c</b>"),
        });

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Contains("example.com", Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextHoldingAnEquation_Restores_WithTheEquationBytesUnchanged()
    {
        // Backlog 48: OneNote's equation form passes the same MathML check as a page write (spike 46 found it refused).
        const string equation = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" display=\"block\"><mn>1</mn><mo>+</mo><mn>1</mn><mo>=</mo><mn>2</mn></math><![endif]-->";
        XNamespace one = OneNoteXml.Namespace2013;
        var entryId = WriteEntry(Plain() with
        {
            Xml = After(p => p.Descendants(one + "T").First().ReplaceNodes(new XCData("x " + equation))),
        });

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Contains("<![CDATA[x " + equation + "]]>", Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a href=\"onenote:///C:/Users/me/N/S.one#P&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")]
    [InlineData("<a href=\"onenote:S.one#P&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;base-path=C:/Users/me/N\">p</a>")]
    [InlineData("<a href=\"onenote:///\\\\host\\share\\N\\S.one#P\">p</a>")]
    [InlineData("<a href=\"file:///C:/x/a.docx\">f</a>")]
    [InlineData("<a href=\"file://host/share/a.docx\">f</a>")]
    public async Task TextWithALocalOrNetworkLink_Restores_WithNoDialog(string html)
    {
        // Backlog 47 (Phill, 2026-12-02, Q2): restore never asks, whatever the link's target.
        XNamespace one = OneNoteXml.Namespace2013;
        var entryId = WriteEntry(Plain() with { Xml = After(p => p.Descendants(one + "T").First().Value = html) });

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Contains("href=", Assert.Single(gateway.UpdateCalls).PageXml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnHtmlBlock_IsDroppedAndCountedAsOther_EvenWithInlineData_AndNestedInAnOE()
    {
        // Phill, 2026-11-13: a forged journal file must never carry what a page write refuses, so restore drops every
        // one:HTMLBlock (OneNote fetches the local files its HTML names) and counts it under binaryMissing.
        XNamespace one = OneNoteXml.Namespace2013;
        var withHtml = SnapshotWith(p =>
        {
            p.Add(new XElement(one + "Outline", new XElement(one + "OEChildren",
                new XElement(one + "OE", new XElement(one + "HTMLBlock",
                    new XElement(one + "Data", Convert.ToBase64String("<img src=\"file:///C:/secret-a.png\">"u8.ToArray())))))));
            p.Add(new XElement(one + "Outline", new XElement(one + "OEChildren",
                new XElement(one + "OE", new XElement(one + "HTMLBlock",
                    new XElement(one + "File", new XAttribute("path", @"C:\Users\someone\secret-b.htm")))))));
        });
        var entryId = WriteEntry(Plain() with { Xml = withHtml });

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        var sent = Assert.Single(gateway.UpdateCalls).PageXml;
        Assert.DoesNotContain("HTMLBlock", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-b", sent, StringComparison.Ordinal);
        var message = Warning(root, "binaryMissing");
        Assert.Contains("2 other", message, StringComparison.Ordinal);
        Assert.DoesNotContain("image", message, StringComparison.Ordinal);
        Assert.Equal(OtherAdvice, WarningUserAction(root, "binaryMissing"));
    }

    // --- Backlog 35: what OneNote kept of what was sent ----------------------------------------------------------------

    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    private static XElement PageOf(string xml) => XDocument.Parse(xml).Root!;

    /// <summary>The synthetic page with one attachment and one recording, both with a temporary copy, and its inline image.</summary>
    private static string WithFiles(string cacheFile) => SnapshotWith(p =>
        p.Descendants(One + "OEChildren").First().Add(
            new XElement(One + "OE", new XElement(One + "InsertedFile", new XAttribute("pathCache", cacheFile), new XAttribute("preferredName", "secret-name.docx"))),
            new XElement(One + "OE", new XElement(One + "MediaFile", new XAttribute("pathCache", cacheFile), new XAttribute("preferredName", "secret-name.wma")))));

    private async Task WithCacheFileAsync(Func<string, Task> test)
    {
        var cacheFile = TempCopy();
        try
        {
            await test(cacheFile);
            await AssertLockFreeAsync();
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    /// <summary>OneNote takes the write and keeps everything but the elements named.</summary>
    private void OneNoteDrops(params string[] names) =>
        kept = xml =>
        {
            var page = PageOf(xml);
            page.Descendants().Where(e => e.Name.Namespace == One && names.Contains(e.Name.LocalName)).Remove();
            return page.ToString();
        };

    private int PageReads => gateway.PageCalls.Count(c => c.PageId == NewId);

    [Theory]
    [InlineData("MediaFile", "1 media")]
    [InlineData("InsertedFile", "1 attachment")]
    [InlineData("Image", "1 image")]
    public async Task ABinaryOneNoteTookButDropped_IsCountedOnceByKind_WithOneWriteOnly(string element, string counted) =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            OneNoteDrops(element);

            var result = await Tool().RestoreFromJournal(entryId, Ct);

            var root = Ok(result);
            Assert.Equal(["binaryMissing"], Codes(root));
            Assert.Equal(
                $"The page was restored without some of its binaries ({counted}). Sent, but not on the new page when it was re-read after the write: {counted}.",
                Warning(root, "binaryMissing"));
            Assert.Equal(LostAdvice, WarningUserAction(root, "binaryMissing"));
            Assert.Single(gateway.UpdateCalls);
            Assert.Equal([RestoreFromJournalUseCase.RecheckDelay], recheckDelays);
            Assert.Equal(3, PageReads); // the template check, the re-read, and the second re-read
            Assert.DoesNotContain("secret-name", result.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
            Assert.Equal(NewId, root.GetProperty("meta").GetProperty("pageId").GetString());
        });

    [Fact]
    public async Task EveryBinaryKept_WarnsNothing_WithOneReReadAndNoWait() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Empty(Codes(root));
            Assert.Equal([(NewId, PageInfo.Basic), (NewId, PageInfo.Basic)], gateway.PageCalls);
            Assert.Empty(recheckDelays);
        });

    [Fact]
    public async Task NoBinarySent_IsReReadOnce_AndAStyleDiffIsReported()
    {
        // Backlog 61 (Phill): every restored page is re-read, for its styles; no binary sent, so no second read and no binaryMissing.
        var entryId = WriteEntry(Plain() with { Xml = SnapshotWith(p => p.Descendants(One + "Image").Remove()) });
        kept = xml =>
        {
            var page = PageOf(xml);
            page.Elements(One + "Outline").ElementAt(1).Descendants(One + "OE").First().SetAttributeValue("alignment", "right");
            page.Elements(One + "Outline").ElementAt(1).Descendants(One + "OE").First().SetAttributeValue("quickStyleIndex", "0");
            return page.ToString();
        };

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackDiffers"], Codes(root));
        Assert.Equal($"On page {NewId}, OneNote changed or didn't apply the attribute quickStyleIndex sent on Outline 2, line 1.", Warning(root, "readBackDiffers"));
        Assert.Equal(2, PageReads); // the template check and the one re-read
        Assert.Empty(recheckDelays);
    }

    [Fact]
    public async Task ATextOnlyPage_WhoseColourOneNoteChanged_WarnsOnce()
    {
        // The ticket's case: #538135 restored as #7BB955 on a page with no image, attachment or media file.
        var entryId = WriteEntry(Plain() with { Xml = SnapshotWith(p =>
        {
            p.Descendants(One + "Image").Remove();
            p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).SetAttributeValue("style", "color:#538135");
        }) });
        kept = xml =>
        {
            var page = PageOf(xml);
            page.Elements(One + "Outline").ElementAt(1).Descendants(One + "OE").First().SetAttributeValue("style", "color:#7BB955");
            return page.ToString();
        };

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackDiffers"], Codes(root));
        Assert.Equal(
            $"On page {NewId}, OneNote changed the style property color sent on Outline 2, line 1: sent #538135, read back #7BB955.",
            Warning(root, "readBackDiffers"));
        Assert.Equal(2, PageReads);
    }

    [Fact]
    public async Task ATextOnlyPageThatCantBeReRead_IsReadBackFailed_NamingStylesOnly()
    {
        var entryId = WriteEntry(Plain() with { Xml = SnapshotWith(p => p.Descendants(One + "Image").Remove()) });
        kept = xml =>
        {
            gateway.PageFailures[NewId] = new OneNoteException(ErrorCode.Timeout, "GetPageContent did not return within 30 s.");
            return xml;
        };

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackFailed"], Codes(root));
        Assert.Equal(
            $"The page was restored as {NewId}, but it couldn't be re-read afterwards (Timeout), so whether OneNote kept the styles sent wasn't checked.",
            Warning(root, "readBackFailed"));
        Assert.Equal(
            "Don't restore the entry again: the new page exists. Read the page (get_page_content), or ask the user to look at it in OneNote if you can't read it, to check that its styles are as they were.",
            WarningUserAction(root, "readBackFailed"));
    }

    [Fact]
    public void StylesTheComparisonCantRead_GiveNoStyleWarning_InsteadOfFailingTheReRead()
    {
        // The re-read answered: XML the style check can't read must not turn into readBackFailed and lose binaryMissing's counts.
        Assert.Empty(RestoreFromJournalUseCase.StyleWarnings(NewId, namesIds: true, "not xml", Snapshot));
        Assert.Empty(RestoreFromJournalUseCase.StyleWarnings(NewId, namesIds: true, Snapshot, "<notAPage/>"));
    }

    [Fact]
    public void InAProtectedSection_ATitleWithAnotherOeCount_IsCountedAsTheTitle_NotAnOutline()
    {
        var warning = Assert.Single(UpdatePageContentWrite.ReadBackWarnings(
            NewId,
            namesIds: false,
            [new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, InTitle: true), new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, OutlineIndex: 2)],
            RestoreFromJournalUseCase.StyleUserAction));

        Assert.Equal(
            $"After the write, page {NewId} differs from what was sent: 1 Outline(s) whose OEs came back in another number, 1 title whose OEs came back in another number.",
            warning.Message);
        Assert.Equal(RestoreFromJournalUseCase.StyleUserAction, warning.UserAction);
    }

    [Fact]
    public async Task APageNotSettledYet_IsReReadOnceMore_AndAFullSecondReadWarnsNothing() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            OneNoteDrops("MediaFile");
            onRecheck = _ => gateway.Pages[NewId] = gateway.UpdateCalls[^1].PageXml;

            Assert.Empty(Codes(Ok(await Tool().RestoreFromJournal(entryId, Ct))));

            Assert.Single(recheckDelays);
            Assert.Single(gateway.UpdateCalls);
        });

    [Theory]
    [InlineData("read")]
    [InlineData("xml")]
    [InlineData("other")]
    [InlineData("cancel")]
    public async Task ASecondReReadThatFails_LeavesTheFirstOnesCounts(string how) =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            OneNoteDrops("MediaFile");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            onRecheck = token =>
            {
                switch (how)
                {
                    case "read":
                        gateway.PageFailures[NewId] = new OneNoteException(ErrorCode.Timeout, "GetPageContent did not return within 30 s.");
                        break;
                    case "xml":
                        gateway.Pages[NewId] = "not xml";
                        break;
                    case "other":
                        gateway.PageFailures[NewId] = new ObjectDisposedException("gateway");
                        break;
                    default:
                        cts.Cancel();
                        token.ThrowIfCancellationRequested();
                        break;
                }
            };

            var root = Ok(await Tool().RestoreFromJournal(entryId, cts.Token));

            Assert.Equal(["binaryMissing"], Codes(root));
            Assert.Equal(
                "The page was restored without some of its binaries (1 media). Sent, but not on the new page when it was re-read after the write: 1 media. A second re-read, to confirm that, didn't complete.",
                Warning(root, "binaryMissing"));
            Assert.Single(gateway.UpdateCalls);
        });

    [Fact]
    public async Task TheWaitBeforeTheSecondReRead_GetsTheCallsToken_AndStopsWhenItIsCancelled() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            OneNoteDrops("MediaFile");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var stopped = false;
            wait = async token =>
            {
                await cts.CancelAsync();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), token); // ends early only if the token given is cancelled
                }
                catch (OperationCanceledException)
                {
                    stopped = true;
                    throw;
                }
            };

            var root = Ok(await Tool().RestoreFromJournal(entryId, cts.Token));

            Assert.True(stopped);
            Assert.Equal(2, PageReads); // the template check and the first re-read: no second one
            Assert.Equal(["binaryMissing"], Codes(root));
            Assert.EndsWith("didn't complete.", Warning(root, "binaryMissing"), StringComparison.Ordinal);
        });

    [Theory]
    [InlineData("read")]
    [InlineData("xml")]
    [InlineData("cancel")]
    public async Task AReReadThatFails_DoesntFailTheRestore_AndKeepsWhatWasAlreadyCounted(string how) =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with
            {
                Xml = WithFiles(cacheFile),
                MissingBinary = [new MissingBinary(MissingBinary.ImageKind, G(21), null)],
            });
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            kept = xml =>
            {
                switch (how)
                {
                    case "read":
                        gateway.PageFailures[NewId] = new OneNoteException(ErrorCode.Timeout, "GetPageContent did not return within 30 s.");
                        break;
                    case "cancel":
                        gateway.PageFailures[NewId] = new OperationCanceledException();
                        cts.Cancel();
                        break;
                    default:
                        return "not xml";
                }

                return xml;
            };

            var root = Ok(await Tool().RestoreFromJournal(entryId, cts.Token));

            Assert.Equal(["binaryMissing", "readBackFailed"], Codes(root));
            Assert.Contains("(1 image)", Warning(root, "binaryMissing"), StringComparison.Ordinal);
            var why = how switch { "read" => "Timeout", "cancel" => "the write's deadline or a cancel", _ => "InvalidXml" };
            Assert.Equal(
                $"The page was restored as {NewId}, but it couldn't be re-read afterwards ({why}), so whether OneNote kept the images, attachments, media and styles sent wasn't checked.",
                Warning(root, "readBackFailed"));
            Assert.Equal(NewId, root.GetProperty("meta").GetProperty("pageId").GetString());
            Assert.Single(gateway.UpdateCalls);
            Assert.Empty(recheckDelays);
        });

    [Fact]
    public async Task WhatRestoreLeftOut_AndWhatOneNoteDropped_AreAddedByKind_NeverCountedTwice() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            // Left out: one image the snapshot lacked, one recording with no temporary copy. Dropped: one image, one recording.
            var gone = Path.Combine(Path.GetTempPath(), "{" + Guid.NewGuid().ToString("D") + "}.bin");
            var page = PageOf(WithFiles(cacheFile));
            page.Descendants(One + "OEChildren").First().Add(
                new XElement(One + "OE", new XElement(One + "MediaFile", new XAttribute("pathCache", gone), new XAttribute("preferredName", "b.wma"))));
            var entryId = WriteEntry(Plain() with
            {
                Xml = page.ToString(),
                BinaryComplete = false,
                MissingBinary = [new MissingBinary(MissingBinary.ImageKind, G(21), null), new MissingBinary(MissingBinary.MediaKind, G(90), null), new MissingBinary(MissingBinary.MediaKind, G(91), null)],
            });
            OneNoteDrops("Image", "MediaFile");

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Equal(
                "The page was restored without some of its binaries (2 image, 2 media). Sent, but not on the new page when it was re-read after the write: 1 image, 1 media.",
                Warning(root, "binaryMissing"));
            Assert.Equal($"{ImagesAdvice} {AttachmentsAdvice} {LostAdvice}", WarningUserAction(root, "binaryMissing"));
        });

    [Fact]
    public async Task TheColourSwitchsWarnings_AreReportedOnce()
    {
        // Backlog 59 (AD-7): what the page-background switch did around the content write, as warnings.
        var entryId = await EntryAsync(SectionId);
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.ColoursMayChange | ColourSwitchOutcome.PageBackgroundLeftLight);

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["coloursMayChange", "pageBackgroundLeftLight"], Codes(root));
    }

    [Fact]
    public async Task ASwitchDone_NeverBounces()
    {
        // Backlog 62 (AD-11): a restore always creates a new page, which no window shows, so it reads no windows.
        var entryId = await EntryAsync(SectionId);
        gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.SwitchDone);
        gateway.Windows.Add(new OneNoteWindow(0x3001, true, true, string.Empty, string.Empty, SectionId, "{any page}", false, -1, false));

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.DoesNotContain("pageNotRedrawn", Codes(root));
        Assert.Equal(0, gateway.WindowsCalls);
        Assert.Empty(gateway.NavigateCalls);
    }

    [Fact]
    public async Task TheRetryWithoutFiles_ReportsItsColourWarningOnce_AfterTheReRead() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            // The first write fails (its switch is only logged); the retry's outcome survives the re-read's warnings.
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001)));
            gateway.UpdateOutcomes.Enqueue(ColourSwitchOutcome.PageBackgroundLeftLight);

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Equal(["binaryMissing", "pageBackgroundLeftLight"], Codes(root));
            Assert.Equal(2, gateway.UpdateCalls.Count);
        });

    [Theory]
    [InlineData(false, "(1 attachment, 1 media)")]
    [InlineData(true, "(1 image, 1 attachment, 1 media)")]
    public async Task FilesOneNoteRefused_ArentCountedAgainByTheReRead_WhichComparesTheWriteWithoutThem(bool dropImage, string counted) =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var entryId = WriteEntry(Plain() with { Xml = WithFiles(cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001)));
            if (dropImage)
            {
                OneNoteDrops("Image");
            }

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Equal(["binaryMissing"], Codes(root));
            var message = Warning(root, "binaryMissing");
            Assert.Contains(counted, message, StringComparison.Ordinal);
            Assert.Contains("OneNote refused the 2 attachment or media file(s)", message, StringComparison.Ordinal);
            Assert.Equal(dropImage, message.EndsWith("re-read after the write: 1 image.", StringComparison.Ordinal));
            Assert.Equal(2, gateway.UpdateCalls.Count); // the one empty-page retry, and nothing because of the re-read
        });

    [Fact]
    public async Task InAProtectedSection_TheReReadRunsUnderTheWriteGrant_AndCountsOnly()
    {
        var entryId = await EntryAsync(ProtectedId);
        OneNoteDrops("Image");
        var prompt = new FakePrompt();

        var result = await RestoreWithPrompt(prompt, entryId);

        var root = Ok(result);
        Assert.Equal(["binaryMissing"], Codes(root));
        Assert.Contains("(1 image)", Warning(root, "binaryMissing"), StringComparison.Ordinal);
        Assert.Empty(prompt.Order);
        AssertNamesNothing(result);
        await AssertLockFreeAsync();
    }

    // --- Styles read back (backlog 61) -----------------------------------------------------------------------------------

    private static XElement OeOf(XElement root, int n) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(n));

    /// <summary>The synthetic snapshot (its image inline, so the new page is re-read) with OE <paramref name="n"/>'s style set.</summary>
    private static string StyledSnapshot(int n, string style) => SnapshotWith(p => OeOf(p, n).SetAttributeValue("style", style));

    /// <summary>
    /// OneNote takes the write, but gives the OE at <paramref name="line"/> (1-based, document order) of Outline
    /// <paramref name="outline"/> the style <paramref name="style"/> (none when null), then applies <paramref name="also"/>.
    /// </summary>
    private void OneNoteRestyles(int outline, int line, string? style, Action<XElement>? also = null) =>
        kept = xml =>
        {
            var page = PageOf(xml);
            page.Elements(One + "Outline").ElementAt(outline - 1).Descendants(One + "OE").ElementAt(line - 1).SetAttributeValue("style", style);
            also?.Invoke(page);
            return page.ToString();
        };

    private const string ColourChanged = "OneNote changed the style property color sent on Outline 2, line 1: sent #538135, read back #7BB955.";

    [Fact]
    public async Task AColourOneNoteChanged_WarnsOnce_NamingThePropertyBothValuesAndTheLinesPosition()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "color:#538135") });
        OneNoteRestyles(2, 1, "color:#7BB955");

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackDiffers"], Codes(root));
        Assert.Equal($"On page {NewId}, {ColourChanged}", Warning(root, "readBackDiffers"));
        Assert.Equal(RestoreFromJournalUseCase.StyleUserAction, WarningUserAction(root, "readBackDiffers"));
        Assert.Single(gateway.UpdateCalls);
        Assert.Equal(2, PageReads); // the template check and the one re-read: no extra read for the styles
        Assert.Empty(recheckDelays);
    }

    [Fact]
    public async Task ANestedOrTableCellLine_IsNamedByItsPositionInDocumentOrder()
    {
        // Outline 1's OEs in document order: 21, 22 (nested), 23 (the table), 27 and 29 (its cells), 30 (the image).
        var entryId = WriteEntry(Plain() with { Xml = SnapshotWith(p => OeOf(p, 29).SetAttributeValue("style", "color:#538135")) });
        OneNoteRestyles(1, 5, "color:#7BB955");

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(
            $"On page {NewId}, OneNote changed the style property color sent on Outline 1, line 5: sent #538135, read back #7BB955.",
            Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task ATitleStyleOneNoteChanged_IsNamedAsTheTitle()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(10, "color:#538135") });
        kept = xml =>
        {
            var page = PageOf(xml);
            page.Element(One + "Title")!.Element(One + "OE")!.SetAttributeValue("style", "color:#7BB955");
            return page.ToString();
        };

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(
            $"On page {NewId}, OneNote changed the style property color sent on the title, line 1: sent #538135, read back #7BB955.",
            Warning(root, "readBackDiffers"));
    }

    [Fact]
    public async Task StylesReadBackAsSent_WithTheFontOneNoteAdds_WarnNothing()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "color:#538135") });
        OneNoteRestyles(2, 1, "font-family:Calibri;font-size:11.0pt;color:#538135");

        Assert.Empty(Codes(Ok(await Tool().RestoreFromJournal(entryId, Ct))));
    }

    [Fact]
    public async Task AStyleEqualToItsQuickStyle_DroppedOnReadBack_WarnsNothing()
    {
        // OE 41 has quickStyleIndex 1: Calibri 11.
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "font-family:Calibri;font-size:11pt") });
        OneNoteRestyles(2, 1, null);

        Assert.Empty(Codes(Ok(await Tool().RestoreFromJournal(entryId, Ct))));
    }

    [Fact]
    public async Task OtherAttributesAndColoursInTheText_AreNotCompared()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "color:#538135") });
        OneNoteRestyles(2, 1, "color:#538135", page =>
        {
            var oe = page.Elements(One + "Outline").ElementAt(1).Descendants(One + "OE").First();
            oe.SetAttributeValue("alignment", "right");
            oe.Element(One + "T")!.ReplaceNodes(new XCData("<span style='color:#7BB955'>Outline B, first</span>"));
        });

        Assert.Empty(Codes(Ok(await Tool().RestoreFromJournal(entryId, Ct))));
    }

    [Fact]
    public async Task AnOutlineWithAnotherOeCount_IsReportedOnce_AndItsOesArentCompared()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "color:#538135") });
        OneNoteRestyles(2, 1, "color:#7BB955", page => page.Elements(One + "Outline").ElementAt(1).Descendants(One + "OE").Last().Remove());

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackDiffers"], Codes(root));
        Assert.Equal(
            $"On page {NewId}, Outline 2 came back with a different number of OEs than were sent, so none of its OEs' styles were compared.",
            Warning(root, "readBackDiffers"));
    }

    [Fact]
    public async Task AnotherOutlineCount_IsOneWarning_AndTheOutlinesPairUpToTheShorterCount()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(21, "color:#538135") });
        OneNoteRestyles(1, 1, "color:#7BB955", page => page.Elements(One + "Outline").ElementAt(1).Remove());

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(
            [
                $"On page {NewId}, 1 Outline(s) came back where 2 were sent, so only the first 1 were compared, by position.",
                $"On page {NewId}, OneNote changed the style property color sent on Outline 1, line 1: sent #538135, read back #7BB955.",
            ],
            root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("message").GetString()));
        Assert.Equal(["readBackDiffers", "readBackDiffers"], Codes(root));
    }

    [Fact]
    public async Task AfterTheRetryWithoutFiles_TheStylesCompareWithTheRetrysXml() =>
        await WithCacheFileAsync(async cacheFile =>
        {
            var styled = PageOf(WithFiles(cacheFile));
            OeOf(styled, 41).SetAttributeValue("style", "color:#538135");
            var entryId = WriteEntry(Plain() with { Xml = styled.ToString() });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001)));
            OneNoteRestyles(2, 1, "color:#7BB955");

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Equal(2, gateway.UpdateCalls.Count);
            Assert.Equal(["binaryMissing", "readBackDiffers"], Codes(root));
            Assert.Equal($"On page {NewId}, {ColourChanged}", Warning(root, "readBackDiffers"));
        });

    [Fact]
    public async Task InAProtectedSection_AStyleOneNoteChanged_IsCountedOnly_WithNoValueOrPosition()
    {
        gateway.Pages[PageId] = StyledSnapshot(41, "color:#538135");
        var entryId = await EntryAsync(ProtectedId);
        OneNoteRestyles(2, 1, "color:#7BB955");

        var result = await RestoreWithPrompt(new FakePrompt(), entryId);

        var root = Ok(result);
        Assert.Equal(["readBackDiffers"], Codes(root));
        Assert.Equal(
            $"After the write, page {NewId} differs from what was sent: 1 style or attribute difference(s) OneNote changed, added or didn't apply.",
            Warning(root, "readBackDiffers"));
        var text = result.StructuredContent!.Value.GetRawText();
        foreach (var value in new[] { "538135", "7BB955", "Outline 2", "line 1", "color" })
        {
            Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
        }

        AssertNamesNothing(result);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AReReadThatFails_IsReadBackFailedAsBefore_WithNoStyleWarning()
    {
        var entryId = WriteEntry(Plain() with { Xml = StyledSnapshot(41, "color:#538135") });
        kept = xml =>
        {
            gateway.PageFailures[NewId] = new OneNoteException(ErrorCode.Timeout, "GetPageContent did not return within 30 s.");
            return xml;
        };

        var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(["readBackFailed"], Codes(root));
    }

    [Fact]
    public async Task RestoredElsewhere_KeepsItsWarning_AfterAShortfall()
    {
        var entryId = await EntryAsync(SectionId);
        sections.RemoveAll(s => s.Id == SectionId);
        OneNoteDrops("Image");

        Assert.Equal(["binaryMissing", "restoredElsewhere"], Codes(Ok(await Tool().RestoreFromJournal(entryId, Ct))));
    }

    [Fact]
    public async Task AttachmentKept_WhenItsTempCopyIsThere_IsSentWithPathCacheOnly()
    {
        var cacheFile = Path.Combine(Path.GetTempPath(), "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}.bin");
        File.WriteAllText(cacheFile, "attachment bytes");
        try
        {
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile(@"C:\Users\someone\Documents\report.docx", cacheFile) });

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            var file = XDocument.Parse(Assert.Single(gateway.UpdateCalls).PageXml).Descendants(XName.Get("InsertedFile", OneNoteXml.Namespace2013)).Single();
            Assert.Equal(cacheFile, (string?)file.Attribute("pathCache"));
            Assert.Null(file.Attribute("pathSource"));
            Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task AttachmentRefused_OnAnEmptyPage_IsSentOnceMoreWithoutIt_WithBinaryMissing()
    {
        var cacheFile = TempCopy();
        try
        {
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001)));

            var root = Ok(await Tool().RestoreFromJournal(entryId, Ct));

            Assert.Equal(2, gateway.UpdateCalls.Count);
            Assert.Contains("InsertedFile", gateway.UpdateCalls[0].PageXml, StringComparison.Ordinal);
            Assert.DoesNotContain("InsertedFile", gateway.UpdateCalls[1].PageXml, StringComparison.Ordinal);
            Assert.Equal(NewPageDate, gateway.UpdateCalls[1].ExpectedLastModified);
            Assert.Contains("refused", Warning(root, "binaryMissing"), StringComparison.Ordinal);
            await AssertLockFreeAsync();
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task AWriteThatCouldntBeRecorded_IsNotTakenForARefusedAttachment_NoSecondWrite()
    {
        // Backlog 31 review: it never reached OneNote, so the files must not be dropped and sent again without them.
        var cacheFile = TempCopy();
        try
        {
            using var temp = new TempDirectory();
            var folder = temp.Combine("pending-writes");
            File.WriteAllText(folder, "a file, not a folder");
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile) });
            gateway.UpdateFailures.Enqueue(Assert.Throws<OneNoteException>(() => new PendingWrites(folder).Begin()));

            var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "Internal");

            Assert.Single(gateway.UpdateCalls);
            Assert.Contains("pending-writes folder", error.GetProperty("message").GetString(), StringComparison.Ordinal);
            await AssertLockFreeAsync();
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task AttachmentRefused_ButThePageHoldsContent_FailsWithTheCode_NamingThePage_NoSecondWrite()
    {
        var cacheFile = TempCopy();
        try
        {
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.InvalidXml, "UpdatePageContent failed: hrInvalidXML.", unchecked((int)0x80042001)));
            // The re-read after the refusal (the second page read) finds content on the page: no second write (Q2, Q3).
            var partly = NewPage(NewId, NewPageDate, withTemplate: true);
            var reads = 0;
            var probe = new ReadCounter(gateway, () => ++reads == 2 ? partly : null);

            var error = Error(await Tool(probe).RestoreFromJournal(entryId, Ct), "InvalidXml");

            Assert.Single(gateway.UpdateCalls);
            Assert.Contains(NewId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Contains("delete", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
            await AssertLockFreeAsync();
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Theory]
    [InlineData(ErrorCode.Timeout, "Timeout")]
    [InlineData(ErrorCode.ComUnavailable, "ComUnavailable")]
    public async Task AttachmentKept_AndAnAmbiguousFailure_IsNotRetried(ErrorCode code, string expected)
    {
        // Follow-up review (2.11): the retry never follows an outcome that may have written (AD-9 ambiguous codes).
        var cacheFile = TempCopy();
        try
        {
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(code, "UpdatePageContent failed."));

            Error(await Tool().RestoreFromJournal(entryId, Ct), expected);

            Assert.Single(gateway.UpdateCalls);
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task AttachmentKept_AndModalDialogOpen_IsNotRetried()
    {
        var cacheFile = TempCopy();
        try
        {
            var entryId = WriteEntry(Plain() with { Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile) });
            gateway.UpdateFailures.Enqueue(new OneNoteException(ErrorCode.ModalDialogOpen, "UpdatePageContent failed: hrModalDialogOpen.", unchecked((int)0x80042030)));

            Error(await Tool().RestoreFromJournal(entryId, Ct), "ModalDialogOpen");

            Assert.Single(gateway.UpdateCalls);
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task ContentWriteFails_LeavesTheEmptyPage_FailsWithThatStepsCode_NamingThePage()
    {
        var entryId = await EntryAsync(SectionId);
        gateway.UpdateFailure = new OneNoteException(ErrorCode.ModalDialogOpen, "UpdatePageContent failed: hrModalDialogOpen.", unchecked((int)0x80042030));

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "ModalDialogOpen");

        Assert.Single(gateway.CreateCalls);
        Assert.Contains(NewId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(NewId, error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AnAmbiguousContentWriteFailure_IsOutcomeUnknown_NamingThePage()
    {
        var entryId = await EntryAsync(SectionId);
        gateway.UpdateFailure = new OneNoteException(ErrorCode.Timeout, "UpdatePageContent did not return within 30 s.");

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Contains(NewId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AClientCancelAfterCreateNewPage_IsOutcomeUnknown_AndNamesTheNewPage()
    {
        // 2.11 Q3: the pipeline's own step-7 cancel message carries the created page and the delete-it guidance.
        var entryId = await EntryAsync(SectionId);
        using var cts = new CancellationTokenSource();
        gateway.OnUpdateCall = async ct =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        var error = Error(await Tool().RestoreFromJournal(entryId, cts.Token), "Cancelled");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains(NewId, message, StringComparison.Ordinal);
        Assert.Contains("delete the empty page", message, StringComparison.Ordinal);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ASnapshotWhoseSentVariantFailsTheSchemaGate_IsRefusedBeforeCom()
    {
        // The gate runs on each variant step 7 may send (with kept files, and without them); a kept attachment carrying
        // an attribute the 2013 schema doesn't declare fails it before anything is created.
        var cacheFile = TempCopy();
        try
        {
            var entryId = WriteEntry(Plain() with
            {
                Xml = WithInsertedFile("C:\\x\\a.docx", cacheFile).Replace("preferredName=", "bogus=\"1\" preferredName=", StringComparison.Ordinal),
            });

            Error(await Tool().RestoreFromJournal(entryId, Ct), "InvalidXml");

            await AssertRefusedAsync();
        }
        finally
        {
            File.Delete(cacheFile);
        }
    }

    [Fact]
    public async Task AnAmbiguousCreateFailure_IsOutcomeUnknown_WithNoContentWrite()
    {
        var entryId = await EntryAsync(SectionId);
        gateway.CreateFailure = new OneNoteException(ErrorCode.ComUnavailable, "CreateNewPage failed: RPC_E_DISCONNECTED.");

        var error = Error(await Tool().RestoreFromJournal(entryId, Ct), "ComUnavailable");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.Empty(gateway.UpdateCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ATemplatedNewPage_HasEachTopLevelTemplateObjectDeleted_ThenIsWrittenWithTheDateAfterTheDeletes()
    {
        var entryId = await EntryAsync(SectionId);
        template = true;

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal((NewId, TemplateId, NewPageDate), Assert.Single(gateway.DeleteCalls));
        Assert.Equal(ClearedDate, Assert.Single(gateway.UpdateCalls).ExpectedLastModified);
    }

    [Fact]
    public async Task APageWithNoTitle_IsCreatedWithNoTitle()
    {
        var entryId = WriteEntry(Plain() with { Xml = SnapshotWith(p => p.Element(XName.Get("Title", OneNoteXml.Namespace2013))!.Remove()) });

        Ok(await Tool().RestoreFromJournal(entryId, Ct));

        Assert.Equal(NewPageStyle.BlankPageNoTitle, Assert.Single(gateway.CreateCalls).Style);
    }

    // --- Helpers ------------------------------------------------------------------------------------------------------

    private string? notebookPathOverride;

    private sealed record SectionSpec(string Id, string Name, string? Group, string Extra, string? At = null)
    {
        public string Path => At ?? (Group is null ? $"C:\\notebooks\\W\\{Name}.one" : $"C:\\notebooks\\W\\{Group}\\{Name}.one");

        public string Xml(bool withNs = false) =>
            $"<one:Section {(withNs ? Ns : string.Empty)} name=\"{Name}\" ID=\"{Id}\" path=\"{Path}\" {Extra} />";
    }

    private void Self(string id, string xml) => gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    private void Replace(string id, SectionSpec with)
    {
        var at = sections.FindIndex(s => s.Id == id);
        sections[at] = with;
    }

    /// <summary>Publishes <see cref="sections"/> as both reads the restore makes: all notebooks (step 1) and W's sections (step 3).</summary>
    private void Publish()
    {
        var body = new System.Text.StringBuilder();
        foreach (var section in sections)
        {
            body.Append(section.Group is null
                ? section.Xml()
                : $"<one:SectionGroup name=\"{section.Group}\" ID=\"{GroupId}\" path=\"C:\\notebooks\\W\\{section.Group}\">{section.Xml()}</one:SectionGroup>");
        }

        body.Append("<one:SectionGroup name=\"OneNote_RecycleBin\" ID=\"{RB}\" path=\"C:\\notebooks\\W\\OneNote_RecycleBin\" isRecycleBin=\"true\">")
            .Append("<one:Section name=\"Open\" ID=\"{SD}\" path=\"C:\\notebooks\\W\\OneNote_RecycleBin\\Open.one\" isInRecycleBin=\"true\" />")
            .Append("<one:Section name=\"Recovered\" ID=\"{SE}\" path=\"C:\\notebooks\\W\\OneNote_RecycleBin\\Recovered.one\" isInRecycleBin=\"true\" />")
            .Append("</one:SectionGroup>");
        var notebook = $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{notebookPathOverride ?? NotebookPath}\">{body}</one:Notebook>";
        gateway.Hierarchies[(NotebookId, HierarchyScope.Sections)] = "<?xml version=\"1.0\"?>\n" + notebook;
        gateway.Hierarchies[(string.Empty, HierarchyScope.Sections)] =
            $"<?xml version=\"1.0\"?>\n<one:Notebooks {Ns}>{notebook.Replace(" " + Ns, string.Empty, StringComparison.Ordinal)}</one:Notebooks>";
    }

    private void Grant() =>
        new SettingsWriter(Store, clock).SaveWriteGrant(
            new NotebookGrant(GrantKeys.NotebookKey(NotebookPath), "W", NotebookId, Write: true, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));

    /// <summary>
    /// Runs story 5.6's permanent delete of <paramref name="objectId"/> (the synthetic page, or section Open holding it) with
    /// a stored permanent-delete grant, and returns its success <c>meta</c>. Clears the calls it made.
    /// </summary>
    private async Task<JsonElement> PermanentlyDeleteAsync(string objectId, AttachmentCopies? copies = null)
    {
        gateway.Parents[PageId] = SectionId;
        Self(PageId, $"<one:Page {Ns} ID=\"{PageId}\" name=\"{Title}\" lastModifiedTime=\"2026-11-12T00:00:01.000Z\" />");
        var open = new SectionSpec(SectionId, "Open", null, "lastModifiedTime=\"2026-11-12T00:10:00.000Z\"");
        Self(SectionId, open.Xml(withNs: true));
        gateway.Hierarchies[(SectionId, HierarchyScope.Pages)] =
            $"<?xml version=\"1.0\"?>\n<one:Section {Ns} name=\"Open\" ID=\"{SectionId}\" path=\"{open.Path}\" lastModifiedTime=\"2026-11-12T00:10:00.000Z\"><one:Page ID=\"{PageId}\" name=\"{Title}\" pageLevel=\"1\" /></one:Section>";
        new SettingsWriter(Store, clock).SavePermanentDeleteGrant(GrantKeys.NotebookKey(NotebookPath));
        var journal = new JournalStore(Store.Read);
        var useCase = new PermanentDeleteUseCase(
            new PermanentDeleteServices(
                gateway,
                new WriteAccess(gateway, Store.Read),
                new ReadAccess(gateway, Store.Read, new SettingsWriter(Store, clock), clock),
                new PageSnapshot(gateway, journal, clock, copies),
                new HierarchySnapshot(gateway, journal, clock),
                new SectionBackup(gateway, journal, Store.Read, TimeProvider.System, TimeSpan.FromMilliseconds(10))),
            new WritePipeline(writeLock, gateway, cache, Store.Read, TimeProvider.System));

        var result = await new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            PermanentlyDeleteHierarchyObjectTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, objectId, null, token),
            Ct);

        Assert.False(result.IsError, result.StructuredContent?.GetRawText());
        Assert.Equal((objectId, true), (Assert.Single(gateway.DeleteHierarchyCalls).ObjectId, gateway.DeleteHierarchyCalls[0].Permanent));
        gateway.Calls.Clear();
        gateway.PageCalls.Clear();
        lastDelete = result.StructuredContent!.Value;
        return result.StructuredContent!.Value.GetProperty("meta");
    }

    /// <summary>A real snapshot of the synthetic page in <paramref name="sectionId"/>; returns the entry's ID. Clears the calls it made.</summary>
    private async Task<string> EntryAsync(string sectionId, Protection? protection = null)
    {
        gateway.Parents[PageId] = sectionId;
        var written = await new PageSnapshot(gateway, new JournalStore(Store.Read), clock)
            .TakeAsync(new PageSnapshotRequest("snapshot", UpdatePageContentWrite.OperationName, OperationClass.PageWrite, PageId, Read, protection ?? new Protection([])), Ct);
        gateway.Calls.Clear();
        gateway.PageCalls.Clear();
        return written.EntryId.ToString("D");
    }

    /// <summary>An unprotected page entry of the synthetic page in section Open, for <c>with</c> edits.</summary>
    private static JournalEntry Plain() => new()
    {
        EntryId = Guid.NewGuid(),
        CorrelationId = "c",
        Operation = UpdatePageContentWrite.OperationName,
        OperationClass = nameof(OperationClass.PageWrite),
        ObjectId = PageId,
        NotebookId = NotebookId,
        NotebookPath = GrantKeys.NotebookKey(NotebookPath),
        NotebookName = "W",
        ParentId = SectionId,
        ParentNamePath = "Open",
        Title = Title,
        TakenAtUtc = new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc),
        BinaryComplete = true,
        Xml = Snapshot,
    };

    /// <summary><see cref="Snapshot"/> after <paramref name="edit"/>.</summary>
    private static string SnapshotWith(Action<XElement> edit)
    {
        var page = XDocument.Parse(Snapshot);
        edit(page.Root!);
        return page.ToString();
    }

    /// <summary>The synthetic page as a piBinaryData read returns it: its image's binary inline, not by callback.</summary>
    private static string Snapshot => After(p =>
    {
        var callback = p.Descendants(XName.Get("CallbackID", OneNoteXml.Namespace2013)).Single();
        callback.ReplaceWith(new XElement(XName.Get("Data", OneNoteXml.Namespace2013), "iVBORw0KGgo="));
    });

    private string WriteEntry(JournalEntry entry) => new JournalStore(Store.Read).Write(entry).EntryId.ToString("D");

    private string EntryFile(string entryId) => JournalFiles.Find(Folder, Guid.Parse(entryId))!;

    private string RawEntry(string entryId)
    {
        using var file = File.OpenRead(EntryFile(entryId));
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }

    /// <summary>The synthetic page with an attachment in a new OE of the first Outline.</summary>
    private static string WithInsertedFile(string pathSource, string pathCache) => SnapshotWith(p =>
        p.Descendants(XName.Get("OEChildren", OneNoteXml.Namespace2013)).First().Add(
            new XElement(
                XName.Get("OE", OneNoteXml.Namespace2013),
                new XAttribute("objectID", G(90)),
                new XElement(
                    XName.Get("InsertedFile", OneNoteXml.Namespace2013),
                    new XAttribute("pathSource", pathSource),
                    new XAttribute("pathCache", pathCache),
                    new XAttribute("preferredName", "report.docx")))));

    private static string TempCopy()
    {
        var path = Path.Combine(Path.GetTempPath(), "{" + Guid.NewGuid().ToString("D") + "}.bin");
        File.WriteAllText(path, "bytes");
        return path;
    }

    /// <summary>A new page as OneNote makes it: a title line, and with <paramref name="withTemplate"/> one template Outline.</summary>
    private static string NewPage(string id, string date, bool withTemplate) =>
        $"<?xml version=\"1.0\"?>\n<one:Page {Ns} ID=\"{id}\" name=\"\" dateTime=\"{date}\" lastModifiedTime=\"{date}\" pageLevel=\"1\">"
        + "<one:Title><one:OE objectID=\"{7E000000-0000-4000-8000-000000000001}{10}{B0}\"><one:T><![CDATA[]]></one:T></one:OE></one:Title>"
        + (withTemplate
            ? $"<one:Outline objectID=\"{TemplateId}\"><one:OEChildren><one:OE objectID=\"{{7E000000-0000-4000-8000-000000000001}}{{21}}{{B0}}\"><one:T><![CDATA[template]]></one:T></one:OE></one:OEChildren></one:Outline>"
            : string.Empty)
        + "</one:Page>";

    private RestoreFromJournalUseCase UseCase(IOneNoteGateway? over = null, TimeSpan? deadline = null)
    {
        Publish();
        var g = over ?? gateway;
        return new RestoreFromJournalUseCase(
            g,
            new WriteAccess(g, Store.Read),
            new WritePipeline(writeLock, g, cache, Store.Read, TimeProvider.System, deadline, dialog: new WriteGrantDialog(g, new SettingsWriter(Store, clock), clock)),
            Store.Read,
            recheckDelay: RecheckAsync,
            tempFolder: () => RestoreTemp);
    }

    /// <summary>Where restore makes a kept copy's temporary file (backlog 40), instead of the real temp folder.</summary>
    private string RestoreTemp
    {
        get
        {
            var folder = temp.Combine("restore-temp");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>The stand-in for OneNote's temp folder at save (backlog 40).</summary>
    private string OneNoteTemp
    {
        get
        {
            var folder = temp.Combine("onenote-temp");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    private AttachmentCopies Copier(AttachmentCopyLimits? limits = null, string? oneNoteTemp = null) =>
        new(limits, () => oneNoteTemp ?? OneNoteTemp, () => null, _ => long.MaxValue);

    /// <summary>The synthetic page with one new OE per file in its first Outline: (element, pathCache).</summary>
    private static string WithFiles(params (string Element, string PathCache)[] files) => SnapshotWith(p =>
    {
        var n = 0;
        foreach (var (element, pathCache) in files)
        {
            p.Descendants(XName.Get("OEChildren", OneNoteXml.Namespace2013)).First().Add(
                new XElement(
                    XName.Get("OE", OneNoteXml.Namespace2013),
                    new XAttribute("objectID", G(90 + n++)),
                    new XElement(
                        XName.Get(element, OneNoteXml.Namespace2013),
                        new XAttribute("pathSource", @"C:\Users\someone\Documents\original.bin"),
                        new XAttribute("pathCache", pathCache),
                        new XAttribute("preferredName", "original.bin"))));
        }
    });

    private static string GuidFile(string folder, byte[] bytes)
    {
        var path = Path.Combine(folder, "{" + Guid.NewGuid().ToString("D") + "}.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A delete's snapshot (copying files) of the page XML <paramref name="xml"/> in <paramref name="sectionId"/>; returns the entry's ID.</summary>
    private async Task<string> CopyingEntryAsync(string sectionId, string xml, AttachmentCopies copies)
    {
        gateway.Parents[PageId] = sectionId;
        gateway.Pages[PageId] = xml;
        var written = await new PageSnapshot(gateway, new JournalStore(Store.Read), clock, copies)
            .TakeAsync(new PageSnapshotRequest("snapshot", "permanently_delete_object", OperationClass.PermanentDelete, PageId, xml, new Protection([]), CopyFiles: true), Ct);
        gateway.Calls.Clear();
        gateway.PageCalls.Clear();
        return written.EntryId.ToString("D");
    }

    /// <summary>Records, at each content write, the bytes of each file its pathCaches name (what OneNote would read then).</summary>
    private List<(string PathCache, byte[]? Bytes)> CaptureSentFiles()
    {
        var seen = new List<(string, byte[]?)>();
        var inner = gateway.OnUpdate;
        gateway.OnUpdate = xml =>
        {
            foreach (var cache in XDocument.Parse(xml).Descendants().Select(e => (string?)e.Attribute("pathCache")).OfType<string>())
            {
                seen.Add((cache, File.Exists(cache) ? File.ReadAllBytes(cache) : null));
            }

            inner?.Invoke(xml);
        };
        return seen;
    }

    private Task RecheckAsync(TimeSpan delay, CancellationToken ct)
    {
        recheckDelays.Add(delay);
        onRecheck?.Invoke(ct);
        return wait(ct);
    }

    private RestoreFromJournalTool Tool(IOneNoteGateway? over = null, TimeSpan? deadline = null) => new(new ToolRunner(NullLogger<ToolRunner>.Instance), UseCase(over, deadline));

    private Task<CallToolResult> RestoreWithPrompt(IGrantPrompt prompt, string entryId)
    {
        var useCase = UseCase();
        return new ToolRunner(NullLogger<ToolRunner>.Instance).RunAsync(
            RestoreFromJournalTool.Name,
            useCase,
            (context, token) => useCase.ExecuteAsync(context, entryId, token),
            Ct,
            prompt);
    }

    private void AssertNoComCall()
    {
        Assert.Empty(gateway.Calls);
        Assert.Empty(gateway.PageCalls);
    }

    /// <summary>Acceptance 1: nothing created or written, and the lock is free.</summary>
    private async Task AssertRefusedAsync()
    {
        Assert.Empty(gateway.CreateCalls);
        Assert.Empty(gateway.CreateSectionCalls);
        Assert.Empty(gateway.UpdateCalls);
        Assert.Empty(gateway.DeleteCalls);
        await AssertLockFreeAsync();
    }

    private async Task AssertLockFreeAsync()
    {
        using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(500), Ct);
    }

    /// <summary>Acceptance 2: no message, warning or userAction carries the protected page's title, content or parentNamePath.</summary>
    private static void AssertNamesNothing(CallToolResult result)
    {
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text)) + result.StructuredContent?.GetRawText();
        foreach (var secret in new[] { Title, "Synthetic update", "Outline A", "Vault" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static List<string> Codes(JsonElement root) =>
        [.. root.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()!)];

    private static string Warning(JsonElement root, string code) =>
        root.GetProperty("warnings").EnumerateArray().First(w => w.GetProperty("code").GetString() == code).GetProperty("message").GetString()!;

    private static string WarningUserAction(JsonElement root, string code) =>
        root.GetProperty("warnings").EnumerateArray().First(w => w.GetProperty("code").GetString() == code).GetProperty("userAction").GetString()!;

    private const string ImagesAdvice =
        "Images and ink missing from the snapshot weren't on this PC when it was taken; re-insert any you still have.";

    private const string AttachmentsAdvice =
        "Attachments and media come back only while OneNote's temporary copy still exists; re-insert any that are missing from the original files.";

    private const string LostAdvice =
        "For what was sent but wasn't on the re-read page, look at the new page first (get_page_content, or ask the user to look in OneNote if you can't read it): it may be there by now. Tell the user; if it's gone, add it again only from the original file.";

    private const string OtherAdvice =
        "Other embedded content, such as HTML blocks and printouts, isn't restored; add it back by hand if you need it.";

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

    /// <summary>Wraps the fake: <paramref name="answer"/> may replace a <c>GetPageContent</c> result (null keeps the fake's).</summary>
    private sealed class ReadCounter(FakeGateway inner, Func<string?> answer) : IOneNoteGateway
    {
        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct) => inner.GetHierarchyAsync(startNodeId, scope, ct);

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => inner.GetHierarchyParentAsync(objectId, ct);

        public async Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct)
        {
            var real = await inner.GetPageContentAsync(pageId, pageInfo, ct);
            return answer() ?? real;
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
