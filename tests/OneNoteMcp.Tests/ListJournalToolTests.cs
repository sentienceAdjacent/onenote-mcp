using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server;
using OneNoteMcp.Xml;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 27: <c>list_journal</c> through the real runner, over a temporary journal and <see cref="VaultGateway"/>'s notebook
/// (an open section, two protected ones). Every entry's XML, title where hidden, section key and path are planted secrets.
/// </summary>
public sealed class ListJournalToolTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 6, 11, 0, 0, DateTimeKind.Utc);

    private readonly VaultHarness h = new();
    private readonly string folder;

    public ListJournalToolTests()
    {
        folder = h.Settings.Read().Journal.Path;
    }

    public void Dispose() => h.Dispose();

    // --- What is listed ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoArguments_ListsNewestFirst_WithTheDocumentedFieldsOnly()
    {
        var page = Write(Plain(1) with { RecycleBinId = "{RBP}", RestoredFrom = Guid.NewGuid(), BinaryComplete = false, MissingBinary = [new MissingBinary("attachment", null, "MISSING-ID")] });
        var backup = Write(Plain(2) with { SnapshotKind = JournalEntry.OnenoteBackupKind, ObjectId = V.OpenSectionId, Title = "Open", BackupFile = "BACKUP-FILE.one" });
        var group = Write(Plain(3) with { SnapshotKind = JournalEntry.HierarchyKind, Operation = "rename_hierarchy_object", OperationClass = "HierarchyWrite", ObjectId = V.GroupId, ParentId = V.NotebookId, ParentNamePath = string.Empty, Title = "Group" });

        var result = await h.ListJournal();

        var root = Grants.Ok(result);
        var entries = Entries(root);
        Assert.Equal([group.EntryId, backup.EntryId, page.EntryId], entries.Select(Id));
        Assert.Equal(
            ["entryId", "operation", "operationClass", "snapshotKind", "objectId", "notebookName", "parentNamePath", "takenAtUtc", "binaryComplete", "recycleBinId", "title"],
            entries[2].EnumerateObject().Select(p => p.Name));
        Assert.Equal("{RBP}", entries[2].GetProperty("recycleBinId").GetString());
        Assert.False(entries[2].GetProperty("binaryComplete").GetBoolean());
        Assert.Equal("update_page_content", entries[2].GetProperty("operation").GetString());
        Assert.Equal("PageWrite", entries[2].GetProperty("operationClass").GetString());
        Assert.Equal("page", entries[2].GetProperty("snapshotKind").GetString());
        Assert.Equal("Notebook A", entries[2].GetProperty("notebookName").GetString());
        Assert.Equal("Open", entries[2].GetProperty("parentNamePath").GetString());
        Assert.StartsWith("2026-11-06T11:01:00", entries[2].GetProperty("takenAtUtc").GetString(), StringComparison.Ordinal);
        Assert.Equal(["Group", "Open", "Title 1"], entries.Select(Title));
        Assert.Equal(0, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        AssertNoSecrets(result, "MISSING-ID", "BACKUP-FILE", V.NotebookPath.Replace(@"\", @"\\", StringComparison.Ordinal), page.RestoredFrom!.Value.ToString());
        Assert.Equal(["GetHierarchy::Sections"], h.Gateway.Calls);
    }

    [Fact]
    public async Task AnEntryWithoutTheOptionalMembers_HasEveryMemberTheOutputSchemaRequires()
    {
        // Nulls are omitted on the wire, so a required null member would make a validating client refuse the result.
        Write(Plain(1) with { Title = null });

        var entry = Assert.Single(Entries(Grants.Ok(await h.ListJournal())));

        var tool = ContractSnapshot.Tools().Single(t => t!["name"]!.GetValue<string>() == "list_journal")!;
        var required = tool["outputSchema"]!["properties"]!["meta"]!["properties"]!["journalEntries"]!["items"]!["required"]!.AsArray();
        Assert.All(required, name => Assert.True(entry.TryGetProperty(name!.GetValue<string>(), out _), name!.GetValue<string>()));
        Assert.False(entry.TryGetProperty("recycleBinId", out _));
    }

    [Theory]
    [InlineData("{P2}{1}{E1}")]
    [InlineData("{BIN2}")]
    [InlineData("{PARENT2}")]
    public async Task ObjectId_MatchesTheEntrysOwnID_ItsRecycleBinID_OrItsParent(string id)
    {
        Write(Plain(1) with { ObjectId = "{P1}{1}{E1}" });
        var wanted = Write(Plain(2) with { ObjectId = "{P2}{1}{E1}", RecycleBinId = "{BIN2}", ParentId = "{PARENT2}" });
        Write(Plain(3) with { ObjectId = "{P3}{1}{E1}" });

        Assert.Equal(wanted.EntryId, Id(Assert.Single(Entries(Grants.Ok(await h.ListJournal(id))))));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal(id.ToLowerInvariant()))));
    }

    [Fact]
    public async Task AnUnknownId_AnEmptyJournal_OrAMissingFolder_IsAnEmptyList_WithNoComCall()
    {
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
        Write(Plain(1));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal("{NONE}"))));
        Directory.Delete(folder, recursive: true);
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
        Assert.Empty(h.Gateway.Calls);
    }

    [Fact]
    public async Task ATimeWindow_IsInclusive_AndNeverOpensAFileOutsideIt()
    {
        Write(Plain(1));
        var second = Write(Plain(2));
        var third = Write(Plain(3));
        Write(Plain(4));
        var opened = new List<string>();

        var root = Grants.Ok(await h.ListJournal(start: "2026-11-06T11:02:00.000Z", end: "2026-11-06T12:03:00+01:00", beforeOpen: opened.Add));

        Assert.Equal([third.EntryId, second.EntryId], Entries(root).Select(Id));
        Assert.Equal(2, opened.Count);
        Assert.Equal(2, Entries(Grants.Ok(await h.ListJournal(start: "2026-11-06T11:03"))).Count); // no offset is UTC
    }

    [Theory]
    [InlineData("not a date", "", 50)]
    [InlineData("11/06/2026", "", 50)]
    [InlineData("", "2026-13-01T00:00:00Z", 50)]
    [InlineData("2026-11-06T11:00:01Z", "2026-11-06T11:00:00Z", 50)]
    [InlineData("", "", 0)]
    [InlineData("", "", -1)]
    [InlineData("", "", 201)]
    public async Task ABadArgument_IsInvalidArgument_AndReadsNothing(string start, string end, int limit)
    {
        Write(Plain(1));
        var opened = new List<string>();

        var result = await h.ListJournal(start: start, end: end, limit: limit, beforeOpen: opened.Add);

        Assert.True(result.IsError);
        Assert.Equal("InvalidArgument", result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(opened);
        Assert.Empty(h.Gateway.Calls);
    }

    [Fact]
    public async Task MoreThanTheLimit_IsCut_AndTheAdvisedEndTimeGoesOn()
    {
        var all = Enumerable.Range(1, 5).Select(i => Write(Plain(i))).Reverse().ToList();
        var opened = new List<string>();

        var root = Grants.Ok(await h.ListJournal(limit: 2, beforeOpen: opened.Add));

        Assert.Equal([all[0].EntryId, all[1].EntryId], Entries(root).Select(Id));
        Assert.Equal(["moreEntries"], Grants.WarningCodes(root));
        Assert.Equal(3, opened.Count); // it stops early
        var last = Entries(root)[1].GetProperty("takenAtUtc").GetString()!;
        Assert.Contains(last, Warning(root, "moreEntries").GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.Equal([all[1].EntryId, all[2].EntryId], Entries(Grants.Ok(await h.ListJournal(end: last, limit: 2))).Select(Id));
        Assert.Empty(Grants.WarningCodes(Grants.Ok(await h.ListJournal(limit: 5))));
    }

    [Fact]
    public async Task AListOverTheInlineThreshold_DropsItsOldestEntries_AndFits()
    {
        using var small = new VaultHarness(inlineMaxChars: 20_000);
        var store = new JournalStore(small.Settings.Read);
        for (var i = 0; i < 200; i++)
        {
            store.Write(Plain(i) with { TakenAtUtc = T0.AddSeconds(i), Title = new string('é', 5_000) });
        }

        var result = await small.ListJournal(limit: 200);

        var root = Grants.Ok(result);
        Assert.InRange(((TextContentBlock)result.Content[0]).Text.Length, 1, 20_000);
        Assert.InRange(Entries(root).Count, 1, 199);
        Assert.Equal(["moreEntries"], Grants.WarningCodes(root));
        Assert.All(Entries(root), e => Assert.Equal(ListJournalUseCase.MaxTitleChars, Title(e)!.Length));
    }

    [Fact]
    public async Task TheLargestListAllowed_FitsTheDefaultThreshold()
    {
        for (var i = 0; i < 200; i++)
        {
            Write(Plain(i) with { TakenAtUtc = T0.AddSeconds(i), Title = new string('x', 900) });
        }

        var result = await h.ListJournal(limit: 200);

        Grants.Ok(result);
        Assert.InRange(((TextContentBlock)result.Content[0]).Text.Length, 1, 100_000);
    }

    [Fact]
    public async Task AListThatNeverFits_KeepsItsNewestEntry_AndDoesntAdviseALargerLimit()
    {
        using var tiny = new VaultHarness(inlineMaxChars: 100);
        var store = new JournalStore(tiny.Settings.Read);
        store.Write(Plain(1));
        var newest = store.Write(Plain(2)).EntryId;

        var root = Grants.Ok(await tiny.ListJournal());

        Assert.Equal(newest, Id(Assert.Single(Entries(root))));
        var advice = Warning(root, "moreEntries").GetProperty("userAction").GetString()!;
        Assert.Contains("results.inlineMaxChars", advice, StringComparison.Ordinal);
        Assert.DoesNotContain("larger limit", advice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongTitle_IsNeverCutInsideASurrogatePair()
    {
        Write(Plain(1) with { Title = "x" + string.Concat(Enumerable.Repeat("😀", 600)) });

        var title = Title(Assert.Single(Entries(Grants.Ok(await h.ListJournal()))))!;

        Assert.Equal(ListJournalUseCase.MaxTitleChars - 1, title.Length);
        Assert.EndsWith("😀", title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLog_HoldsTheCallLineOnly()
    {
        Write(Plain(1) with { Title = "PLAIN-TITLE" });
        Write(Vault(2));
        File.WriteAllText(Path.Combine(folder, JournalFiles.EntryName(T0.AddMinutes(3), 1, Guid.NewGuid())), "damaged");
        h.Grant(V.VaultPath, V.VaultId);
        var logger = new LargeResultTests.ListLogger();
        var runner = new ToolRunner(logger, new Core.LargeResults.ResultDelivery(h.Store, EnvelopeMeasure.Instance));
        var useCase = new ListJournalUseCase(h.Gateway, h.Access, h.Settings.Read, h.Clock, EnvelopeMeasure.Instance);

        var result = await runner.RunAsync("list_journal", useCase, (c, ct) => useCase.ExecuteAsync(c, V.VaultPageId, "2026-11-06T11:00:00Z", string.Empty, 50, ct), TestContext.Current.CancellationToken);

        Assert.Single(Entries(Grants.Ok(result)));
        var line = Assert.Single(logger.Lines);
        Assert.Contains("tool=list_journal result=ok", line, StringComparison.Ordinal);
        Assert.All(["PLAIN-TITLE", "VAULT-TITLE", V.Secret, V.VaultPath, V.NotebookPath, V.VaultPageId, "2026-11-06", folder], s => Assert.DoesNotContain(s, line, StringComparison.OrdinalIgnoreCase));
    }

    // --- Protected entries -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AProtectedEntry_WithNoGrant_IsLeftOut_AndOnlyCounted()
    {
        var hidden = Write(Vault(1));
        Write(Plain(2));
        Write(Vault(3));

        var result = await h.ListJournal();

        var root = Grants.Ok(result);
        Assert.Single(Entries(root));
        Assert.Equal(2, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        Assert.Equal(["readNotGranted"], Grants.WarningCodes(root));
        Grants.AssertNothingLeaks(result);
        AssertNoSecrets(result, hidden.EntryId.ToString(), hidden.ObjectId, "VAULT-TITLE");
    }

    [Theory]
    [InlineData(V.VaultPageId)]
    [InlineData(V.VaultId)]
    [InlineData("{NONE}")]
    [InlineData("{P2}{1}{E1}")]
    public async Task TheCount_IsTheSame_WhateverIdIsAskedFor(string id)
    {
        // Taken before the ID filter: it never tells whether a protected entry has the ID.
        Write(Vault(1));
        Write(Plain(2) with { ObjectId = "{P2}{1}{E1}" });

        var root = Grants.Ok(await h.ListJournal(id));

        Assert.Equal(1, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        Assert.Equal(id == "{P2}{1}{E1}" ? 1 : 0, Entries(root).Count);
    }

    [Fact]
    public async Task ACutList_CountsOnlyWhatIsNewerThanItsLastEntry()
    {
        Write(Vault(1));
        Write(Plain(2));
        Write(Vault(3));
        Write(Plain(4));
        Write(Vault(5));

        var root = Grants.Ok(await h.ListJournal(limit: 1));

        Assert.Equal(1, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        Assert.Equal(["readNotGranted", "moreEntries"], Grants.WarningCodes(root));
    }

    [Fact]
    public async Task AProtectedEntry_WithAGrantHeld_IsListedWithoutItsTitle_AndNeedsNoOneNote()
    {
        var wanted = Write(Vault(1) with { RecycleBinId = "{R}" });
        Write(Vault(2) with { SectionKey = V.GroupVaultPath });
        h.Grant(V.VaultPath, V.VaultId, h.Clock.GetUtcNow().AddHours(1));
        h.Gateway.HierarchyError = new OneNoteException(ErrorCode.OneNoteNotRunning, "OneNote is not running.");

        var result = await h.ListJournal(V.VaultPageId);

        var root = Grants.Ok(result);
        var entry = Assert.Single(Entries(root));
        Assert.Equal(wanted.EntryId, Id(entry));
        Assert.Equal("{R}", entry.GetProperty("recycleBinId").GetString());
        Assert.Null(Title(entry));
        Assert.Equal("protectedSection", entry.GetProperty("titleHidden").GetString());
        Assert.Equal(1, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        AssertNoSecrets(result, "VAULT-TITLE", "Vault.one");
        Assert.Empty(h.Gateway.Calls);

        h.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal(V.VaultPageId))));
    }

    [Fact]
    public async Task AOnceWindow_AllowsIt_WhileItIsOpen()
    {
        Write(Vault(1));
        Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once))));
        Assert.Single(Entries(Grants.Ok(await h.ListJournal())));
        h.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
    }

    [Fact]
    public async Task AGrantForAnotherSpellingOfThePath_DoesNotCount()
    {
        Write(Vault(1) with { SectionKey = @"C:\vaults\Va%75lt.one" });
        h.Grant(V.VaultPath, V.VaultId);

        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
    }

    // --- Titles ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(V.VaultId, "Open", "protectedSection")] // the section's ID, protected now
    [InlineData("{OLD}", "Vault", "protectedSection")] // a new ID since it was protected, found by name path
    [InlineData("{OLD}", "Open", "notChecked")] // could be the protected one, renamed: the notebook holds protected sections
    [InlineData("{OLD}", "Gone", "notChecked")]
    [InlineData("", "", "notChecked")]
    public async Task APlainEntry_WhoseSectionIsProtectedNow_OrCantBeTold_IsListedWithoutItsTitle(string parentId, string path, string hidden)
    {
        Write(Plain(1) with { ParentId = parentId, ParentNamePath = path, Title = "PLAIN-TITLE" });

        var result = await h.ListJournal();

        var entry = Assert.Single(Entries(Grants.Ok(result)));
        Assert.Null(Title(entry));
        Assert.Equal(hidden, entry.GetProperty("titleHidden").GetString());
        AssertNoSecrets(result, "PLAIN-TITLE");
    }

    [Fact]
    public async Task APlainEntry_WhoseSectionIsProtectedByItsPathNow_HasNoTitle_EvenWithAGrant()
    {
        using var byPath = new VaultHarness(byPath: true);
        new JournalStore(byPath.Settings.Read).Write(Plain(1) with { ParentId = V.VaultId });
        byPath.Grant(V.VaultPath, V.VaultId);

        Assert.Equal("protectedSection", Assert.Single(Entries(Grants.Ok(await byPath.ListJournal()))).GetProperty("titleHidden").GetString());
    }

    [Fact]
    public async Task AClosedNotebook_HidesTheTitle()
    {
        Write(Plain(1) with { NotebookPath = @"C:\notebooks\Closed" });

        Assert.Equal("notChecked", Assert.Single(Entries(Grants.Ok(await h.ListJournal()))).GetProperty("titleHidden").GetString());
    }

    [Theory]
    [InlineData(ErrorCode.OneNoteNotRunning)]
    [InlineData(ErrorCode.Timeout)]
    [InlineData(ErrorCode.ModalDialogOpen)]
    public async Task WithoutOneNote_EntriesAreListed_TitlesHidden(ErrorCode code)
    {
        Write(Plain(1));
        h.Gateway.HierarchyError = new OneNoteException(code, "GATEWAY-MESSAGE");

        var result = await h.ListJournal();

        var root = Grants.Ok(result);
        Assert.Equal("notChecked", Assert.Single(Entries(root)).GetProperty("titleHidden").GetString());
        Assert.Contains(code.ToString(), Warning(root, "titlesNotChecked").GetProperty("message").GetString(), StringComparison.Ordinal);
        AssertNoSecrets(result, "GATEWAY-MESSAGE", "Title 1");
    }

    [Fact]
    public async Task HierarchyXmlThatCantBeRead_HidesTheTitles()
    {
        Write(Plain(1));
        var access = new ReadAccess(new StubGateway { Hierarchy = "<not xml" }, h.Settings.Read, writer: null, h.Clock);
        var useCase = new ListJournalUseCase(new StubGateway { Hierarchy = "<not xml" }, access, h.Settings.Read, h.Clock, EnvelopeMeasure.Instance);

        var success = await useCase.ExecuteAsync(new ToolCallContext("c"), string.Empty, string.Empty, string.Empty, 50, TestContext.Current.CancellationToken);

        Assert.Equal("notChecked", Assert.Single(success.Meta.JournalEntries!).TitleHidden);
        Assert.Equal("titlesNotChecked", Assert.Single(success.Warnings).Code);
    }

    [Theory]
    [InlineData("{MOVED}", "Twin2", "protectedSection")] // the section moved, with its ID, to another open notebook and is protected there
    [InlineData("{OLD}", "G/S", "notChecked")] // it could be the protected one in the other notebook, with a new one at its old place
    [InlineData("{S}", "x", null)] // found by its own ID, unprotected
    public void TitleCheck_LooksInEveryOpenNotebook_ForAProtectedSection(string parentId, string path, string? expected)
    {
        var other = OpenHierarchyNodes.Find(
            NotebookXml("<one:Section ID='{MOVED}' name='m' path='C:\\m\\m.one' encrypted='true'/>").Replace("'C:\\n\\'", "'C:\\m\\'", StringComparison.Ordinal),
            _ => false);

        Assert.Equal(expected, TitleCheck.Hidden(Header("page", "{P}", parentId, path), [.. Open(string.Empty), .. other]));
    }

    [Fact]
    public async Task ACancelledHierarchyRead_IsCancelled()
    {
        Write(Plain(1));
        h.Gateway.HierarchyError = new OneNoteException(ErrorCode.Cancelled, "cancelled");

        var result = await h.ListJournal();

        Assert.Equal("Cancelled", result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnEntryWithNoTitle_NeedsNoComCall_AndHasNeitherField()
    {
        Write(Plain(1) with { Title = string.Empty });

        var entry = Assert.Single(Entries(Grants.Ok(await h.ListJournal())));

        Assert.Null(Title(entry));
        Assert.False(entry.TryGetProperty("titleHidden", out _));
        Assert.Empty(h.Gateway.Calls);
    }

    [Theory]
    [InlineData("{S}", "x", null)] // by ID
    [InlineData("{OLD}", "g/s", null)] // by name path, ignoring case, no protected section in the notebook
    [InlineData("{OLD}", "Twin", "notChecked")] // two sections at the path
    [InlineData("{OLD}", "OneNote_RecycleBin/Binned", "notChecked")] // the recycle bin isn't a live place
    [InlineData("{BINNED}", "x", null)] // but a section there is found by its ID
    public void TitleCheck_InANotebookWithNoProtectedSection(string parentId, string path, string? expected) =>
        Assert.Equal(expected, TitleCheck.Hidden(Header("page", "{P}", parentId, path), Open(string.Empty)));

    [Fact]
    public void TitleCheck_AProtectedSectionInTheRecycleBin_StopsTheNamePathMatch() =>
        Assert.Equal("notChecked", TitleCheck.Hidden(Header("page", "{P}", "{OLD}", "G/S"), Open("encrypted=\"true\"")));

    [Theory]
    [InlineData("hierarchy", "{G}", null)]
    [InlineData("hierarchy", "{NB}", null)]
    [InlineData("onenoteBackup", "{S}", null)]
    [InlineData("hierarchy", "{BINNED}", "protectedSection")]
    [InlineData("hierarchy", "{GONE}", "notChecked")]
    [InlineData("somethingNew", "{S}", "notChecked")]
    public void TitleCheck_AHierarchyEntry_GoesByItsNode(string kind, string objectId, string? expected) =>
        Assert.Equal(expected, TitleCheck.Hidden(Header(kind, objectId, "{NB}", string.Empty), Open("encrypted=\"true\"")));

    [Fact]
    public void TitleCheck_AnIdFoundProtectedAndNot_IsProtected()
    {
        var xml = NotebookXml("<one:Section ID='{S}' name='a' path='C:\\n\\a.one'/><one:Section ID='{S}' name='b' path='C:\\n\\b.one' encrypted='true'/>");
        Assert.Equal("protectedSection", TitleCheck.Hidden(Header("page", "{P}", "{S}", "a"), OpenHierarchyNodes.Find(xml, _ => false)));
    }

    // --- Files that can't be listed ----------------------------------------------------------------------------------

    [Fact]
    public async Task DamagedNewerAndMisnamedFiles_AreSkippedAndCounted_AVanishedOneIsNot()
    {
        var good = Write(Plain(1));
        File.WriteAllBytes(Path.Combine(folder, JournalFiles.EntryName(T0.AddMinutes(2), 1, Guid.NewGuid())), Encoding.UTF8.GetBytes("damaged"));
        Write(Plain(3) with { SchemaVersion = 2 });
        var misnamed = PathOf(Write(Plain(4)));
        File.Move(misnamed, Path.Combine(folder, JournalFiles.EntryName(T0.AddMinutes(4), 1, Guid.NewGuid())));
        var vanishing = PathOf(Write(Plain(5)));
        using var inUse = new FileStream(PathOf(Write(Plain(6))), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(Path.Combine(folder, "notes.json.gz"), "not an entry");
        File.WriteAllText(Path.Combine(folder, "." + JournalFiles.EntryName(T0, 1, Guid.NewGuid()) + ".tmp"), "a write in progress");

        var root = Grants.Ok(await h.ListJournal(beforeOpen: path =>
        {
            if (path == vanishing)
            {
                File.Delete(path);
            }
        }));

        Assert.Equal(good.EntryId, Id(Assert.Single(Entries(root))));
        Assert.Equal(["journalEntriesSkipped"], Grants.WarningCodes(root));
        var message = Warning(root, "journalEntriesSkipped").GetProperty("message").GetString()!;
        Assert.Contains("3 unreadable", message, StringComparison.Ordinal);
        Assert.Contains("1 newer", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFolderThatCantBeListed_IsJournalFailed_WithNoPath()
    {
        File.WriteAllText(h.SettingsPath, JsonSerializer.Serialize(new { schemaVersion = 1, journal = new { path = Path.Combine(folder, "a", "b") } }));
        Directory.CreateDirectory(Path.Combine(folder, "a", "b"));
        using var denied = new DeniedFolder(Path.Combine(folder, "a", "b"));

        var result = await h.ListJournal();

        var error = result.StructuredContent!.Value.GetProperty("error");
        Assert.Equal("JournalFailed", error.GetProperty("code").GetString());
        Assert.DoesNotContain(folder.Replace(@"\", @"\\", StringComparison.Ordinal), result.StructuredContent.Value.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheJournalFolder_IsReadFromSettingsAtEveryCall()
    {
        Write(Plain(1));
        Assert.Single(Entries(Grants.Ok(await h.ListJournal())));
        File.WriteAllText(h.SettingsPath, JsonSerializer.Serialize(new { schemaVersion = 1, journal = new { path = Path.Combine(folder, "moved") } }));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
    }

    [Theory]
    [InlineData("{ not json", "invalid")]
    [InlineData("{\"schemaVersion\": 99}", "newer version")]
    public async Task AnInvalidOrNewerSettingsFile_MeansNoStoredGrants_AndSaysSo(string settings, string why)
    {
        Write(Vault(1));
        Write(Plain(2));
        h.Grant(V.VaultPath, V.VaultId);
        Assert.Equal(2, Entries(Grants.Ok(await h.ListJournal())).Count);
        File.WriteAllText(h.SettingsPath, settings);

        var root = Grants.Ok(await h.ListJournal());

        Assert.Single(Entries(root));
        Assert.Equal(1, root.GetProperty("meta").GetProperty("withheldEntries").GetInt32());
        Assert.Contains(why, Warning(root, "settingsInvalid").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheBudget_StopsTheScan_ButNeverBeforeTheFirstFile()
    {
        var newest = Write(Plain(3));
        var second = Write(Plain(2));
        Write(Plain(1));
        var clock = new SteppedClock();
        var first = new JournalListing(folder, clock) { BeforeOpen = _ => clock.Step(TimeSpan.FromSeconds(21)) };
        var scan = first.Scan(new JournalFilter(string.Empty, null, null, 50), _ => false, TestContext.Current.CancellationToken);
        Assert.Equal(newest.EntryId, Assert.Single(scan.Entries).Header.EntryId);
        Assert.Equal(second.TakenAtUtc, scan.StoppedAtUtc);
        Assert.False(scan.More);
    }

    [Fact]
    public async Task AStoppedScan_SaysWhereToGoOn_RoundedUpToTheSecond()
    {
        Write(Plain(3));
        Write(Plain(2) with { TakenAtUtc = T0.AddMinutes(2).AddMilliseconds(250) });
        var clock = new SteppedClock();
        var useCase = new ListJournalUseCase(h.Gateway, h.Access, h.Settings.Read, clock, EnvelopeMeasure.Instance) { BeforeOpen = _ => clock.Step(TimeSpan.FromSeconds(21)) };

        var success = await useCase.ExecuteAsync(new ToolCallContext("c"), string.Empty, string.Empty, string.Empty, 50, TestContext.Current.CancellationToken);

        Assert.Single(success.Meta.JournalEntries!);
        var warning = Assert.Single(success.Warnings);
        Assert.Equal("journalScanStopped", warning.Code);
        Assert.Contains("2026-11-06T11:02:01", warning.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("11:02:00.250", warning.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledCall_IsCancelled()
    {
        Write(Plain(1));
        using var source = new CancellationTokenSource();
        var useCase = new ListJournalUseCase(h.Gateway, h.Access, h.Settings.Read, h.Clock, EnvelopeMeasure.Instance) { BeforeOpen = _ => source.Cancel() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            useCase.ExecuteAsync(new ToolCallContext("c"), string.Empty, string.Empty, string.Empty, 50, source.Token));
    }

    [Fact]
    public async Task Listing_ChangesNoFile()
    {
        Write(Plain(1));
        Write(Vault(2));
        Dictionary<string, (string Bytes, DateTime Written)> Snapshot() => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, p => (Convert.ToHexString(File.ReadAllBytes(p)), File.GetLastWriteTimeUtc(p)));
        var before = Snapshot();

        await h.ListJournal();

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task EntriesAtTheSameMillisecond_HaveAStableOrder()
    {
        var entries = Enumerable.Range(0, 6).Select(_ => Write(Plain(1))).ToList();

        var first = Entries(Grants.Ok(await h.ListJournal())).Select(Id).ToList();

        Assert.Equal(entries.Select(e => e.EntryId).Order(), first.Order());
        Assert.Equal(first, Entries(Grants.Ok(await h.ListJournal())).Select(Id));
    }

    // --- Helpers -----------------------------------------------------------------------------------------------------

    private JournalEntry Write(JournalEntry entry)
    {
        new JournalStore(h.Settings.Read).Write(entry);
        return entry;
    }

    private string PathOf(JournalEntry entry) => JournalFiles.Find(folder, entry.EntryId)!;

    private static JournalEntry Plain(int minute) => new()
    {
        EntryId = Guid.NewGuid(),
        CorrelationId = "c",
        Operation = "update_page_content",
        OperationClass = "PageWrite",
        ObjectId = V.OpenPageId,
        NotebookId = V.NotebookId,
        NotebookPath = V.NotebookPath,
        NotebookName = "Notebook A",
        ParentId = V.OpenSectionId,
        ParentNamePath = "Open",
        Title = "Title " + minute.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TakenAtUtc = T0.AddMinutes(minute),
        BinaryComplete = true,
        Xml = "<one:Page>" + V.Secret + "</one:Page>",
    };

    private static JournalEntry Vault(int minute) => Plain(minute) with
    {
        ObjectId = V.VaultPageId,
        ParentId = V.VaultId,
        ParentNamePath = "Vault",
        SectionKey = V.VaultPath,
        Title = "VAULT-TITLE",
    };

    private static JournalEntryHeader Header(string kind, string objectId, string parentId, string path) => new()
    {
        SnapshotKind = kind, ObjectId = objectId, NotebookPath = @"c:\N", ParentId = parentId, ParentNamePath = path, Title = "t",
    };

    private static IReadOnlyList<OpenHierarchyNotebook> Open(string binned) => OpenHierarchyNodes.Find(
        NotebookXml(
            "<one:Section ID='{T1}' name='Twin' path='C:\\n\\t1.one'/><one:Section ID='{T2}' name='Twin' path='C:\\n\\t2.one'/>"
            + "<one:SectionGroup ID='{G}' name='G' path='C:\\n\\G'><one:Section ID='{S}' name='S' path='C:\\n\\G\\S.one'/></one:SectionGroup>"
            + $"<one:SectionGroup ID='{{RB}}' name='OneNote_RecycleBin' isRecycleBin='true'><one:Section ID='{{BINNED}}' name='Binned' path='C:\\n\\b.one' {binned}/></one:SectionGroup>"),
        _ => false);

    private static string NotebookXml(string content) =>
        $"<one:Notebooks xmlns:one='{OneNoteXml.Namespace2013}'><one:Notebook ID='{{NB}}' name='N' path='C:\\n\\'>{content}</one:Notebook></one:Notebooks>";

    private static List<JsonElement> Entries(JsonElement root) => [.. root.GetProperty("meta").GetProperty("journalEntries").EnumerateArray()];

    private static Guid Id(JsonElement entry) => Guid.Parse(entry.GetProperty("entryId").GetString()!);

    private static string? Title(JsonElement entry) => entry.TryGetProperty("title", out var title) ? title.GetString() : null;

    private static JsonElement Warning(JsonElement root, string code) =>
        root.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("code").GetString() == code);

    private static void AssertNoSecrets(CallToolResult result, params string[] more)
    {
        var text = ((TextContentBlock)result.Content[0]).Text + result.StructuredContent?.GetRawText();
        Assert.All([V.Secret, "sectionKey", "notebookPath", "missingBinary", "correlationId\":\"c\"", .. more], s => Assert.DoesNotContain(s, text, StringComparison.Ordinal));
    }

    /// <summary>A clock whose timestamps move only by <see cref="Step"/>.</summary>
    private sealed class SteppedClock : TimeProvider
    {
        private long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ticks;

        public void Step(TimeSpan by) => ticks += by.Ticks;
    }

    /// <summary>A folder this user may not list, until disposed.</summary>
    private sealed class DeniedFolder : IDisposable
    {
        private readonly DirectoryInfo folder;
        private readonly System.Security.AccessControl.FileSystemAccessRule rule = new(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny);

        public DeniedFolder(string path)
        {
            folder = new DirectoryInfo(path);
            var security = FileSystemAclExtensions.GetAccessControl(folder);
            security.AddAccessRule(rule);
            FileSystemAclExtensions.SetAccessControl(folder, security);
        }

        public void Dispose()
        {
            var security = FileSystemAclExtensions.GetAccessControl(folder);
            security.RemoveAccessRule(rule);
            FileSystemAclExtensions.SetAccessControl(folder, security);
        }
    }
}
