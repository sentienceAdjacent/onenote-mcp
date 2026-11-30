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
        Assert.Equal(["correlationId", "journalEntries"], root.GetProperty("meta").EnumerateObject().Select(p => p.Name).Order());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        AssertNoSecrets(result, "MISSING-ID", "BACKUP-FILE", V.NotebookPath.Replace(@"\", @"\\", StringComparison.Ordinal), page.RestoredFrom!.Value.ToString());
        Assert.Equal(["GetHierarchy::Sections"], h.Gateway.Calls);
    }

    [Fact]
    public async Task AnEntryWithoutTheOptionalMembers_HasEveryMemberTheOutputSchemaRequires()
    {
        // Nulls are omitted on the wire, so a required null member would make a validating client refuse the result.
        Write(Plain(1) with { ParentId = "{GONE}" });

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
    public async Task AnUnknownId_AnEmptyJournal_OrAMissingFolder_IsAnEmptyList()
    {
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
        Write(Plain(1));
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal("{NONE}"))));
        Directory.Delete(folder, recursive: true);
        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
    }

    [Fact]
    public async Task EveryCall_MakesTheSameOneComCall_WhateverTheJournalHolds()
    {
        // So neither the call nor its failure's warning tells that an entry needing the check exists.
        Grants.Ok(await h.ListJournal());
        Write(Vault(1));
        Grants.Ok(await h.ListJournal());
        Write(Plain(2) with { ParentId = V.VaultId });
        Grants.Ok(await h.ListJournal("{NONE}"));
        Assert.Equal(Enumerable.Repeat("GetHierarchy::Sections", 3), h.Gateway.Calls);

        h.Gateway.HierarchyError = new OneNoteException(ErrorCode.OneNoteNotRunning, "x");
        Assert.Contains("titlesNotChecked", Grants.WarningCodes(Grants.Ok(await h.ListJournal("{NONE}"))));
        Directory.Delete(folder, recursive: true);
        Assert.Equal(["titlesNotChecked"], Grants.WarningCodes(Grants.Ok(await h.ListJournal())));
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
        Assert.Equal(5, opened.Count); // with no range the whole journal is looked through, for the one yes or no
        opened.Clear();
        Assert.Equal(2, Entries(Grants.Ok(await h.ListJournal(start: "2026-11-06T11:00", limit: 2, beforeOpen: opened.Add))).Count);
        Assert.Equal(3, opened.Count); // with one it stops early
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

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task LeftOutEntries_AreOneYesOrNo_TheSameHoweverMany(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Write(Vault(i));
        }

        Write(Plain(10));

        var result = await h.ListJournal();

        var root = Grants.Ok(result);
        Assert.Single(Entries(root));
        Assert.Equal(["readNotGranted"], Grants.WarningCodes(root));
        Assert.Equal(
            "Some journal entries of password-protected sections without a read grant were left out. This is said of the whole journal, whatever objectId or limit was asked for.",
            Warning(root, "readNotGranted").GetProperty("message").GetString());
        Assert.Equal(ListJournalUseCase.LeftOutUserAction, Warning(root, "readNotGranted").GetProperty("userAction").GetString());
        Assert.Contains("renamed, moved or deleted", ListJournalUseCase.LeftOutUserAction, StringComparison.Ordinal);
        Grants.AssertNothingLeaks(result);
        AssertNoSecrets(result, "VAULT-TITLE", V.VaultPageId, "withheld");
    }

    [Theory]
    [InlineData(V.VaultPageId, 50)]
    [InlineData(V.VaultId, 1)]
    [InlineData("{NONE}", 50)]
    [InlineData("{P2}{1}{E1}", 1)]
    [InlineData("", 1)]
    [InlineData("", 200)]
    public async Task TheLeftOutFlag_IsOfTheWholeJournal_WhateverIdAndLimit(string id, int limit)
    {
        // The left-out entry is the oldest: an early stop at the limit, or the ID filter, would miss it.
        Write(Vault(1));
        Write(Plain(2) with { ObjectId = "{P2}{1}{E1}" });
        Write(Plain(3));
        Write(Plain(4));

        Assert.Contains("readNotGranted", Grants.WarningCodes(Grants.Ok(await h.ListJournal(id, limit: limit))));
    }

    [Fact]
    public async Task TheLeftOutFlag_OfAPlainEntryProtectedNow_IsTakenBeforeTheIdFilterToo()
    {
        Write(Plain(1) with { ParentId = V.VaultId });
        Write(Plain(2));

        Assert.Equal(["readNotGranted"], Grants.WarningCodes(Grants.Ok(await h.ListJournal("{NONE}"))));
        Assert.Equal(["readNotGranted"], Grants.WarningCodes(Grants.Ok(await h.ListJournal(V.VaultId))));
    }

    [Fact]
    public async Task WithNothingLeftOut_TheresNoFlag()
    {
        Write(Plain(1));
        Assert.Empty(Grants.WarningCodes(Grants.Ok(await h.ListJournal())));
    }

    [Theory]
    [InlineData("2026-11-06T11:00", "")]
    [InlineData("", "2026-11-06T13:00")]
    [InlineData("2026-11-06T11:00", "2026-11-06T13:00")]
    public async Task WithATimeRange_NothingIsSaidAboutLeftOutOrSkippedEntries(string start, string end)
    {
        Write(Plain(1));
        Write(Plain(2));
        var without = Grants.Ok(await h.ListJournal(start: start, end: end));
        Write(Vault(3));
        Write(Plain(4) with { ParentId = V.VaultId });
        Write(Plain(5) with { SchemaVersion = 2 });
        File.WriteAllText(Path.Combine(folder, JournalFiles.EntryName(T0.AddMinutes(6), 1, Guid.NewGuid())), "damaged");

        var with = Grants.Ok(await h.ListJournal(start: start, end: end));

        Assert.Equal(Comparable(without), Comparable(with));
    }

    [Fact]
    public async Task AResumeCall_SaysNothingAboutThem()
    {
        Write(Plain(1));
        Write(Vault(2));
        Write(Plain(3));
        var first = Grants.Ok(await h.ListJournal(limit: 1));
        Assert.Equal(["readNotGranted", "moreEntries"], Grants.WarningCodes(first));

        var resumed = Grants.Ok(await h.ListJournal(end: Entries(first)[0].GetProperty("takenAtUtc").GetString()!, limit: 2));

        Assert.Equal(2, Entries(resumed).Count);
        Assert.Empty(Grants.WarningCodes(resumed));
    }

    [Fact]
    public async Task ALeftOutPlainEntry_CantBeToldFromALeftOutProtectedOne()
    {
        using var other = new VaultHarness();
        Write(Plain(1));
        new JournalStore(other.Settings.Read).Write(Plain(1) with { EntryId = Assert.Single(Entries(Grants.Ok(await h.ListJournal()))).GetProperty("entryId").GetGuid() });
        Write(Vault(2));
        new JournalStore(other.Settings.Read).Write(Plain(2) with { ParentId = V.VaultId, ParentNamePath = "Vault" });

        Assert.Equal(Comparable(Grants.Ok(await h.ListJournal())), Comparable(Grants.Ok(await other.ListJournal())));
        Assert.Equal(h.Gateway.Calls.Distinct(), other.Gateway.Calls.Distinct());
    }

    [Fact]
    public async Task TheFlag_IsTheSame_AfterASizeCut()
    {
        using var small = new VaultHarness(inlineMaxChars: 20_000);
        var store = new JournalStore(small.Settings.Read);
        store.Write(Vault(0) with { TakenAtUtc = T0.AddDays(-1) });
        for (var i = 0; i < 100; i++)
        {
            store.Write(Plain(i) with { TakenAtUtc = T0.AddSeconds(i), Title = new string('x', 900) });
        }

        var root = Grants.Ok(await small.ListJournal(limit: 200));

        Assert.InRange(Entries(root).Count, 1, 99);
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
        Assert.Contains("readNotGranted", Grants.WarningCodes(root));
        AssertNoSecrets(result, "VAULT-TITLE", "Vault.one");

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGrantThatExpiresMidCall_CountsForTheWholeCall(bool stored)
    {
        Write(Vault(1));
        Write(Vault(2));
        Write(Plain(3) with { ParentId = V.VaultId });
        if (stored)
        {
            h.Grant(V.VaultPath, V.VaultId, h.Clock.GetUtcNow().AddMinutes(5));
        }
        else
        {
            Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once))));
        }

        var root = Grants.Ok(await h.ListJournal(beforeOpen: _ => h.Clock.Advance(TimeSpan.FromMinutes(10))));

        Assert.Equal(3, Entries(root).Count);
        Assert.Empty(Grants.WarningCodes(root));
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
    [InlineData("{OLD}", "Open", "notChecked")] // could be the protected one, renamed: the notebook holds protected sections
    [InlineData("{OLD}", "Gone", "notChecked")]
    [InlineData("", "", "notChecked")]
    public async Task APlainEntry_WhoseSectionsProtectionCantBeTold_IsListedWithoutItsTitle(string parentId, string path, string hidden)
    {
        Write(Plain(1) with { ParentId = parentId, ParentNamePath = path, Title = "PLAIN-TITLE" });

        var result = await h.ListJournal();

        var entry = Assert.Single(Entries(Grants.Ok(result)));
        Assert.Null(Title(entry));
        Assert.Equal(hidden, entry.GetProperty("titleHidden").GetString());
        AssertNoSecrets(result, "PLAIN-TITLE");
    }

    [Theory]
    [InlineData(V.VaultId, "Open")] // the section's ID, protected now
    [InlineData("{OLD}", "Vault")] // a new ID since it was protected, found by name path
    public async Task APlainEntry_WhoseSectionIsProtectedNow_NeedsAGrantForItsCurrentKey(string parentId, string path)
    {
        Write(Plain(1) with { ParentId = parentId, ParentNamePath = path, Title = "PLAIN-TITLE" });
        Write(Plain(2) with { SnapshotKind = JournalEntry.HierarchyKind, ObjectId = V.VaultId, ParentId = V.NotebookId, Title = "PLAIN-TITLE" });

        Assert.Empty(Entries(Grants.Ok(await h.ListJournal())));
        h.Gateway.MoveVault(@"C:\vaults\Renamed.one");
        h.Grant(V.VaultPath, V.VaultId); // the old key
        var root = Grants.Ok(await h.ListJournal());
        Assert.Empty(Entries(root));
        Assert.Equal(["readNotGranted"], Grants.WarningCodes(root));

        h.Grant(@"C:\vaults\Renamed.one", V.VaultId);
        var result = await h.ListJournal();
        Assert.Equal(["protectedSection", "protectedSection"], Entries(Grants.Ok(result)).Select(e => e.GetProperty("titleHidden").GetString()));
        Assert.Empty(Grants.WarningCodes(Grants.Ok(result)));
        AssertNoSecrets(result, "PLAIN-TITLE");
    }

    [Fact]
    public async Task APlainEntry_WhoseSectionIsProtectedNow_IsListed_WhenOneNoteCantBeRead()
    {
        Write(Plain(1) with { ParentId = V.VaultId });
        h.Gateway.HierarchyError = new OneNoteException(ErrorCode.OneNoteNotRunning, "x");

        Assert.Equal("notChecked", Assert.Single(Entries(Grants.Ok(await h.ListJournal()))).GetProperty("titleHidden").GetString());
    }

    [Fact]
    public void TitleCheck_SeveralProtectedSectionsFound_NamesEveryKey()
    {
        var open = OpenHierarchyNodes.Find(NotebookXml("<one:Section ID='{S}' name='a' path='C:\\n\\a.one' encrypted='true'/><one:Section ID='{S}' name='b' path='C:\\n\\b.one' encrypted='true'/>"), _ => false);
        var result = TitleCheck.Check(Header("page", "{P}", "{S}", "a"), open);
        Assert.Equal([@"C:\n\a.one", @"C:\n\b.one"], result.SectionKeys);

        var entry = Write(Plain(1) with { ParentId = "{S}" });
        JournalScan Scan(params string[] granted) => new JournalListing(folder, h.Clock).Scan(new JournalFilter(string.Empty, null, null, 50), granted.Contains, x => TitleCheck.Check(x, open), TestContext.Current.CancellationToken);
        Assert.Empty(Scan(@"C:\n\a.one").Entries); // one of two isn't enough
        Assert.Equal(entry.EntryId, Assert.Single(Scan(@"C:\n\a.one", @"C:\n\b.one").Entries).Header.EntryId);
    }

    [Theory]
    [InlineData("{LOOSE}", "x", "protectedSection")] // the entry's section, open outside any notebook
    [InlineData("{OLD}", "G/S", "notChecked")] // a protected section open outside any notebook stops the name-path match
    [InlineData("{S}", "x", null)]
    public void TitleCheck_IncludesSectionsOutsideAnyNotebook(string parentId, string path, string? expected)
    {
        var xml = $"<one:Notebooks xmlns:one='{OneNoteXml.Namespace2013}'><one:Notebook ID='{{NB}}' name='N' path='C:\\n\\'><one:SectionGroup ID='{{G}}' name='G'><one:Section ID='{{S}}' name='S' path='C:\\n\\s.one'/></one:SectionGroup></one:Notebook>"
            + "<one:OpenSections><one:Section ID='{LOOSE}' name='L' path='C:\\l\\L.one' encrypted='true'/></one:OpenSections></one:Notebooks>";
        Assert.Equal(expected, TitleCheck.Check(Header("page", "{P}", parentId, path), OpenHierarchyNodes.Find(xml, _ => false)).Hidden);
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

        Assert.Equal(expected, TitleCheck.Check(Header("page", "{P}", parentId, path), [.. Open(string.Empty), .. other]).Hidden);
    }

    [Fact]
    public async Task ACancelledHierarchyRead_IsCancelled()
    {
        Write(Plain(1));
        h.Gateway.HierarchyError = new OneNoteException(ErrorCode.Cancelled, "cancelled");

        var result = await h.ListJournal();

        Assert.Equal("Cancelled", result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(V.OpenSectionId, "", null)]
    [InlineData(V.OpenSectionId, null, null)]
    [InlineData("{GONE}", "", "notChecked")]
    [InlineData("{GONE}", null, "notChecked")]
    public async Task AnUntitledEntry_HasATitleOrTitleHidden_AsATitledOneWould(string parentId, string? title, string? hidden)
    {
        Write(Plain(1) with { ParentId = parentId, ParentNamePath = "Gone", Title = title });

        var entry = Assert.Single(Entries(Grants.Ok(await h.ListJournal())));

        Assert.Equal(hidden is null ? string.Empty : null, Title(entry));
        Assert.Equal(hidden, entry.TryGetProperty("titleHidden", out var value) ? value.GetString() : null);
    }

    [Theory]
    [InlineData("{S}", "x", null)] // by ID
    [InlineData("{OLD}", "g/s", null)] // by name path, ignoring case, no protected section in the notebook
    [InlineData("{OLD}", "Twin", "notChecked")] // two sections at the path
    [InlineData("{OLD}", "OneNote_RecycleBin/Binned", "notChecked")] // the recycle bin isn't a live place
    [InlineData("{BINNED}", "x", null)] // but a section there is found by its ID
    public void TitleCheck_InANotebookWithNoProtectedSection(string parentId, string path, string? expected) =>
        Assert.Equal(expected, TitleCheck.Check(Header("page", "{P}", parentId, path), Open(string.Empty)).Hidden);

    [Fact]
    public void TitleCheck_AProtectedSectionInTheRecycleBin_StopsTheNamePathMatch() =>
        Assert.Equal("notChecked", TitleCheck.Check(Header("page", "{P}", "{OLD}", "G/S"), Open("encrypted=\"true\"")).Hidden);

    [Theory]
    [InlineData("hierarchy", "{G}", null)]
    [InlineData("hierarchy", "{NB}", null)]
    [InlineData("onenoteBackup", "{S}", null)]
    [InlineData("hierarchy", "{BINNED}", "protectedSection")]
    [InlineData("hierarchy", "{GONE}", "notChecked")]
    [InlineData("somethingNew", "{S}", "notChecked")]
    public void TitleCheck_AHierarchyEntry_GoesByItsNode(string kind, string objectId, string? expected) =>
        Assert.Equal(expected, TitleCheck.Check(Header(kind, objectId, "{NB}", string.Empty), Open("encrypted=\"true\"")).Hidden);

    [Fact]
    public void TitleCheck_AnIdFoundProtectedAndNot_IsProtected()
    {
        var xml = NotebookXml("<one:Section ID='{S}' name='a' path='C:\\n\\a.one'/><one:Section ID='{S}' name='b' path='C:\\n\\b.one' encrypted='true'/>");
        Assert.Equal("protectedSection", TitleCheck.Check(Header("page", "{P}", "{S}", "a"), OpenHierarchyNodes.Find(xml, _ => false)).Hidden);
    }

    // --- Files that can't be listed ----------------------------------------------------------------------------------

    [Fact]
    public async Task DamagedNewerAndMisnamedFiles_AreSkippedAndSaid_AVanishedOneIsNot()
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
        Assert.DoesNotMatch("[0-9]", message);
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
        Assert.Contains("readNotGranted", Grants.WarningCodes(root));
        Assert.Contains(why, Warning(root, "settingsInvalid").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheBudget_StopsTheScan_AtTheLastEntryTheCallerMaySee()
    {
        Write(Plain(1));
        Write(Vault(2)); // where the time runs out
        Write(Vault(3));
        var seen = Write(Plain(4));
        Write(Vault(5));
        var clock = new SteppedClock();
        var opened = 0;
        var scan = Scan(clock, _ =>
        {
            if (++opened == 3)
            {
                clock.Step(TimeSpan.FromSeconds(21));
            }
        });

        Assert.Equal(seen.EntryId, Assert.Single(scan.Entries).Header.EntryId);
        Assert.Equal(seen.TakenAtUtc, scan.ResumeAtUtc); // never 11:02, 11:03 or 11:05
        Assert.Equal((true, false, null, null), (scan.Stopped, scan.More, scan.LeftOut, scan.Skipped));
    }

    [Fact]
    public void TheBudget_IsCheckedInsideAFile_AndASlowFileIsSkipped()
    {
        Write(Plain(2) with { CorrelationId = new string('c', 200_000) });
        var older = Write(Plain(1));
        var clock = new SteppedClock();
        JournalScan Run(TimeSpan step)
        {
            var first = true;
            clock = new SteppedClock();
            return Scan(clock, _ =>
            {
                if (first)
                {
                    first = false;
                    clock.OnRead = () => clock.Step(step);
                }
                else
                {
                    clock.OnRead = null;
                }
            });
        }

        // Each clock read during the first file moves it: past 5 s that file is given up and the next is listed.
        var skipped = Run(TimeSpan.FromSeconds(1));
        Assert.Equal(older.EntryId, Assert.Single(skipped.Entries).Header.EntryId);
        Assert.Equal((false, true), (skipped.Stopped, skipped.Skipped));

        // Past 20 s the listing stops.
        var stopped = Run(TimeSpan.FromSeconds(21));
        Assert.Empty(stopped.Entries);
        Assert.Equal((true, null), (stopped.Stopped, stopped.ResumeAtUtc));
    }

    [Fact]
    public void TheBudget_EndsInsideAFile_ThatIsItselfQuickEnough()
    {
        Write(Plain(1));
        Write(Plain(2));
        var clock = new SteppedClock();
        var opened = 0;
        var scan = Scan(clock, _ => clock.Step(TimeSpan.FromSeconds(++opened == 1 ? 17 : 3.5)));

        Assert.Empty(scan.Entries); // the first is too slow; the second starts at 17 s and passes 20 s while it is read
        Assert.True(scan.Stopped);
    }

    [Fact]
    public void AStoppedSearchForAnId_GoesOnFromTheLastEntrySeen_MatchingOrNot()
    {
        Write(Plain(1));
        var seen = Write(Plain(2));
        var clock = new SteppedClock();
        var opened = 0;
        var listing = new JournalListing(folder, clock) { BeforeOpen = _ => clock.Step(TimeSpan.FromSeconds(++opened == 2 ? 21 : 0)) };

        var scan = listing.Scan(new JournalFilter("{NONE}", null, null, 50), _ => false, _ => TitleCheckResult.Shown, TestContext.Current.CancellationToken);

        Assert.Empty(scan.Entries);
        Assert.Equal(seen.TakenAtUtc, scan.ResumeAtUtc);
    }

    [Fact]
    public void TheBudgetAndTheToken_AreCheckedWhileTheFolderIsRead()
    {
        Write(Plain(1));
        Write(Plain(2));
        var clock = new SteppedClock();
        var slow = new JournalListing(folder, clock) { WhileEnumerating = _ => clock.Step(TimeSpan.FromSeconds(21)) };
        var error = Assert.Throws<OneNoteException>(() => slow.Scan(new JournalFilter(string.Empty, null, null, 50), _ => false, _ => TitleCheckResult.Unknown, TestContext.Current.CancellationToken));
        Assert.Equal(ErrorCode.JournalFailed, error.Code);
        Assert.DoesNotContain(folder, error.Message, StringComparison.OrdinalIgnoreCase);

        using var source = new CancellationTokenSource();
        var met = 0;
        var cancelled = new JournalListing(folder, new SteppedClock()) { WhileEnumerating = _ => { met++; source.Cancel(); } };
        Assert.Throws<OperationCanceledException>(() => cancelled.Scan(new JournalFilter(string.Empty, null, null, 50), _ => false, _ => TitleCheckResult.Unknown, source.Token));
        Assert.Equal(1, met);
    }

    [Fact]
    public async Task AStoppedScan_AdvisesNoTimePastTheCallers_AndNoFlag()
    {
        Write(Plain(1));
        Write(Vault(2));
        Write(Plain(3) with { TakenAtUtc = T0.AddMinutes(3).AddMilliseconds(250) });
        Write(Plain(4));
        Write(Vault(5));

        async Task<(Core.Results.ToolSuccess Success, Core.Results.ToolWarning Warning)> Run(string end, int stopAt, int limit = 50)
        {
            var clock = new SteppedClock();
            var opened = 0;
            var useCase = new ListJournalUseCase(h.Gateway, h.Access, h.Settings.Read, clock, EnvelopeMeasure.Instance)
            {
                BeforeOpen = _ =>
                {
                    if (++opened == stopAt)
                    {
                        clock.Step(TimeSpan.FromSeconds(21));
                    }
                },
            };
            var success = await useCase.ExecuteAsync(new ToolCallContext("c"), string.Empty, string.Empty, end, limit, TestContext.Current.CancellationToken);
            return (success, Assert.Single(success.Warnings, w => w.Code == "journalScanStopped"));
        }

        // Stopped in the left-out entry at 11:02: the advice is the last entry seen, 11:03:00.250, exactly.
        var open = await Run(string.Empty, 4);
        Assert.Contains("endTime \"2026-11-06T11:03:00.250Z\"", open.Warning.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain(open.Success.Warnings, w => w.Code == "readNotGranted");
        Assert.Contains("isn't said", open.Warning.Message, StringComparison.Ordinal);

        // With that endTime and a stop right after it there's nothing to go on with: never the caller's own or a later time.
        var resumed = await Run("2026-11-06T11:03:00.250Z", 2);
        Assert.DoesNotContain("endTime \"", resumed.Warning.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("isn't said", resumed.Warning.Message, StringComparison.Ordinal);

        // The list was full when the time ran out: moreEntries has the endTime, this has none.
        var full = await Run(string.Empty, 4, limit: 1);
        Assert.Contains(full.Success.Warnings, w => w.Code == "moreEntries");
        Assert.DoesNotContain("endTime", full.Warning.UserAction, StringComparison.Ordinal);

        // Nothing seen at all.
        Assert.DoesNotContain("endTime \"", (await Run(string.Empty, 1)).Warning.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resuming_AtTheSameMillisecond_AndMillisecondsApart_LosesNothing()
    {
        var all = new[] { 0, 0, 0, 1, 2, 2, 3 }.Select(ms => Write(Plain(1) with { TakenAtUtc = T0.AddMilliseconds(ms) })).Select(e => e.EntryId).ToHashSet();
        var found = new HashSet<Guid>();
        var end = string.Empty;
        for (var call = 0; call < 10; call++)
        {
            var root = Grants.Ok(await h.ListJournal(end: end, limit: 4));
            found.UnionWith(Entries(root).Select(Id));
            if (!Grants.WarningCodes(root).Contains("moreEntries"))
            {
                break;
            }

            var next = Entries(root)[^1].GetProperty("takenAtUtc").GetString()!;
            Assert.NotEqual(end, next);
            Assert.Contains($"endTime \"{next}\"", Warning(root, "moreEntries").GetProperty("userAction").GetString(), StringComparison.Ordinal);
            end = next;
        }

        Assert.Equal(all, found);

        // More at one millisecond than the limit: the advice says to use a larger one, which then works.
        var stuck = Grants.Ok(await h.ListJournal(end: "2026-11-06T11:00:00.000Z", limit: 2));
        Assert.Contains("larger limit", Warning(stuck, "moreEntries").GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.Equal(3, Entries(Grants.Ok(await h.ListJournal(end: "2026-11-06T11:00:00.000Z", limit: 3))).Count);
    }

    [Fact]
    public async Task ALinkedEntryFile_IsNeverOpened()
    {
        var target = PathOf(Write(Plain(1)));
        var outside = h.SettingsPath + ".entry";
        File.Move(target, outside);
        try
        {
            File.CreateSymbolicLink(target, outside);
        }
        catch (IOException)
        {
            Assert.Skip("This user may not create symbolic links.");
        }

        var opened = new List<string>();
        var root = Grants.Ok(await h.ListJournal(beforeOpen: opened.Add));

        Assert.Empty(Entries(root));
        Assert.Empty(opened);
        Assert.Equal(["journalEntriesSkipped"], Grants.WarningCodes(root));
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

    private JournalScan Scan(TimeProvider clock, Action<string> beforeOpen) =>
        new JournalListing(folder, clock) { BeforeOpen = beforeOpen }.Scan(new JournalFilter(string.Empty, null, null, 50), _ => false, _ => TitleCheckResult.Shown, TestContext.Current.CancellationToken);

    /// <summary>A result without what differs on every call.</summary>
    private static string Comparable(JsonElement root) =>
        root.GetRawText().Replace(root.GetProperty("meta").GetProperty("correlationId").GetString()!, "CORRELATION", StringComparison.Ordinal);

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

        public Action? OnRead { get; set; }

        public override long GetTimestamp()
        {
            OnRead?.Invoke();
            return ticks;
        }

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
