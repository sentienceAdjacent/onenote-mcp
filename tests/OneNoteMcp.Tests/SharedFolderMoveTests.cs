using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story #260 (AD-10 Where the files live; spike #253): the first-start copy of the old settings.json, the in-place raise
/// of its schemaVersion, the two new warnings, the old default journal as a second, read-only source, and the old locations
/// kept as protected roots. Every folder is made up under a temporary folder: nothing reaches the real profile or AppData.
/// </summary>
public sealed class SharedFolderMoveTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    private string Shared => temp.Combine(Path.Combine("Profile", ".onenote-mcp"));

    private string NewSettings => Path.Combine(Shared, "settings.json");

    private LegacyLocations Legacy => LegacyLocations.Under(temp.Combine("Roaming"), temp.Combine("Local"));

    private SettingsStore Store(LegacyLocations? legacy = null, string? journal = null) =>
        new(NewSettings, journal ?? Path.Combine(Shared, "journal"), Path.Combine(Shared, "opened"), _ => null, legacy ?? Legacy);

    private const string GrantedKey = @"c:
otebooksa";

    private static string ValidOld() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        notebooks = new Dictionary<string, object>
        {
            [GrantedKey] = new { name = "A", idAtGrant = "{NB}{1}{B0}", write = true, permanentDelete = false, grantedAt = "2026-11-01T10:00:00.000Z", grantedVia = "cli" },
        },
        timeouts = new { callSeconds = 45 },
    });

    private string WriteOld(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Legacy.SettingsPath)!);
        File.WriteAllText(Legacy.SettingsPath, text);
        return Legacy.SettingsPath;
    }

    private static long SchemaVersion(string path) => JsonNode.Parse(File.ReadAllText(path))!["schemaVersion"]!.GetValue<long>();

    private static void Locked(Action action) => action();

    // --- The first-start copy ---------------------------------------------------------------------------------------------

    [Fact]
    public void Copy_ValidOldFile_IsCopiedByteForByte_AndTheOldSchemaVersionIsRaisedInPlace()
    {
        var old = WriteOld(ValidOld());
        var bytes = File.ReadAllBytes(old);

        var outcome = SettingsMove.Run(Store(), Locked);

        Assert.Equal(SettingsMoveOutcome.Copied, outcome);
        Assert.Equal(bytes, File.ReadAllBytes(NewSettings));
        Assert.Equal(SettingsMove.MovedSchemaVersion, SchemaVersion(old));
        Assert.Equal(45, JsonNode.Parse(File.ReadAllText(old))!["timeouts"]!["callSeconds"]!.GetValue<int>()); // the rest is kept
        Assert.Empty(Directory.GetFiles(Shared, "*.tmp"));
    }

    [Fact]
    public void Copy_AnExistingInstallsGrants_StillWork_AndAnOlderServerReadingTheOldFileGoesReadOnly()
    {
        var old = WriteOld(ValidOld());

        SettingsMove.Run(Store(), Locked);

        var snapshot = Store().Read();
        Assert.Equal(SettingsStatus.Ok, snapshot.Status);
        Assert.True(snapshot.Notebooks[GrantedKey].Write);
        Assert.Empty(snapshot.LocationWarnings);

        // What a released server sees: its own path, a schemaVersion it doesn't know.
        var older = new SettingsStore(old, temp.Combine("j"), temp.Combine("o")).Read();
        Assert.Equal(SettingsStatus.NewerSchema, older.Status);
        Assert.Throws<OneNoteMcp.Core.OneNoteException>(older.EnsureWritable);
    }

    [Fact]
    public void Copy_WhenTheNewFileExists_ChangesNothing()
    {
        var old = WriteOld(ValidOld());
        Directory.CreateDirectory(Shared);
        File.WriteAllText(NewSettings, "{\"schemaVersion\": 1}");

        Assert.Equal(SettingsMoveOutcome.NewExists, SettingsMove.Run(Store(), Locked));
        Assert.Equal("{\"schemaVersion\": 1}", File.ReadAllText(NewSettings));
        Assert.Equal(1, SchemaVersion(old));
    }

    [Fact]
    public void Copy_AnotherProcessCopiedWhileThisOneWaited_CopiesAndRaisesNothing()
    {
        var old = WriteOld(ValidOld());
        var store = Store();

        // The process that got the mutex first wrote the new file before this one's action ran.
        var outcome = SettingsMove.Run(store, action =>
        {
            Directory.CreateDirectory(Shared);
            File.WriteAllText(NewSettings, "{\"schemaVersion\": 1}");
            action();
        });

        Assert.Equal(SettingsMoveOutcome.NewExists, outcome);
        Assert.Equal(1, SchemaVersion(old));
        Assert.Equal("{\"schemaVersion\": 1}", File.ReadAllText(NewSettings));
    }

    [Fact]
    public void Copy_TwoProcessesStartingTogether_CopyOnce_AndRaiseOnce()
    {
        var old = WriteOld(ValidOld());
        var mutex = new object();
        void Lock(Action action)
        {
            lock (mutex)
            {
                action();
            }
        }

        var outcomes = new SettingsMoveOutcome[2];
        Parallel.For(0, 2, i => outcomes[i] = SettingsMove.Run(Store(), Lock));

        Assert.Single(outcomes, SettingsMoveOutcome.Copied);
        Assert.Single(outcomes, SettingsMoveOutcome.NewExists);
        Assert.Equal(SettingsMove.MovedSchemaVersion, SchemaVersion(old));
    }

    [Theory]
    [InlineData("{ not json", "not valid JSON")]
    [InlineData("{\"schemaVersion\": 1, \"timeouts\": 3}", "timeouts")]
    [InlineData("{\"schemaVersion\": 7}", "newer")]
    public void Copy_InvalidOrNewerOldFile_IsNotCopiedNorChanged_AndReadsWarnUntilANewFileExists(string text, string reason)
    {
        var old = WriteOld(text);

        Assert.Equal(SettingsMoveOutcome.OldNotCopied, SettingsMove.Run(Store(), Locked));
        Assert.False(File.Exists(NewSettings));
        Assert.Equal(text, File.ReadAllText(old));

        var snapshot = Store().Read();
        Assert.Equal(SettingsStatus.Absent, snapshot.Status);
        var warning = Assert.Single(snapshot.LocationWarnings);
        Assert.Equal(ToolWarnings.OldSettingsNotCopied, warning.Code);
        Assert.Contains(reason, warning.Message, StringComparison.OrdinalIgnoreCase);

        Directory.CreateDirectory(Shared);
        File.WriteAllText(NewSettings, "{\"schemaVersion\": 1}");
        Assert.Empty(Store().Read().LocationWarnings);
    }

    [Fact]
    public void Copy_AnOldFileAlreadyMoved_ReadsAsAlreadyMoved()
    {
        WriteOld(ValidOld());
        SettingsMove.Run(Store(), Locked);
        File.Delete(NewSettings);

        var warning = Assert.Single(Store().Read().LocationWarnings);

        Assert.Equal(ToolWarnings.OldSettingsNotCopied, warning.Code);
        Assert.Contains("already moved", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Copy_NoOldFile_CopiesNothing_AndWarnsNothing()
    {
        Assert.Equal(SettingsMoveOutcome.NoOldFile, SettingsMove.Run(Store(), Locked));
        Assert.False(File.Exists(NewSettings));
        Assert.Empty(Store().Read().LocationWarnings);
    }

    [Fact]
    public void Copy_WithTheSettingsOverride_HasNoOldLocations()
    {
        var env = (string name) => name == SettingsStore.PathOverrideVariable ? temp.Combine("s.json") : null;

        Assert.Null(SharedFolders.Legacy(env));
        Assert.Equal(SettingsMoveOutcome.NoLegacy, SettingsMove.Run(SettingsStore.FromEnvironment(env), Locked));
    }

    [Fact]
    public void Legacy_WithoutOverrides_NamesTheOldAppDataFolders_AndTheJournalOverrideDropsTheOldJournal()
    {
        var legacy = SharedFolders.Legacy(_ => null)!;
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.Equal(Path.Combine(roaming, "OneNoteMcp", "settings.json"), legacy.SettingsPath);
        Assert.Equal(Path.Combine(local, "OneNoteMcp", "journal"), legacy.JournalFolder);
        Assert.Equal(Path.Combine(local, "OneNoteMcp", "opened"), legacy.OpenedFolder);
        Assert.Null(SharedFolders.Legacy(name => name == JournalFiles.DirectoryOverrideVariable ? temp.Combine("j") : null)!.JournalFolder);
    }

    [Fact]
    public void Copy_AnOldFileWithARepeatedKey_IsStillRaised()
    {
        var old = WriteOld("{\"schemaVersion\": 1, \"allowSilentActivation\": false, \"allowSilentActivation\": false}");

        Assert.Equal(SettingsMoveOutcome.Copied, SettingsMove.Run(Store(), Locked));
        Assert.Contains("\"schemaVersion\": " + SettingsMove.MovedSchemaVersion, File.ReadAllText(old), StringComparison.Ordinal);
    }

    [Fact]
    public void AGrantWritten_BeforeAnyCopy_CopiesTheOldFileFirst()
    {
        WriteOld(ValidOld());
        var store = Store();

        new SettingsWriter(store, TimeProvider.System).SaveReadGrant(
            new ProtectedSectionGrant(@"c:\notebooks\a\vault.one", "Vault", GrantedKey, "{S}{1}{B0}", DateTimeOffset.UnixEpoch, "cli", null));

        var snapshot = store.Read();
        Assert.True(snapshot.Notebooks[GrantedKey].Write); // the old grant came across
        Assert.Single(snapshot.ProtectedSections);
        Assert.Equal(SettingsMove.MovedSchemaVersion, SchemaVersion(Legacy.SettingsPath));
    }

    [Fact]
    public void ThePruner_LeavesTheOldJournal_WhileTheOldSettingsWerentCopied()
    {
        WriteOld("{ not json");
        Directory.CreateDirectory(Legacy.JournalFolder!);
        var expired = Path.Combine(Legacy.JournalFolder!, JournalFiles.EntryName(Now.AddDays(-60), 1, Guid.NewGuid()));
        File.WriteAllText(expired, "x");

        new JournalPruner(Store().Read, new Fixed(Now)).Prune();

        Assert.True(File.Exists(expired));
    }

    // --- journalPathInAppData ---------------------------------------------------------------------------------------------

    private void WriteNewSettings(string journalPath)
    {
        Directory.CreateDirectory(Shared);
        File.WriteAllText(NewSettings, JsonSerializer.Serialize(new { schemaVersion = 1, journal = new { path = journalPath } }));
    }

    [Theory]
    [InlineData("Local", "x")]
    [InlineData("Roaming", "journal")]
    [InlineData("Local", "OneNoteMcp")]
    public void AJournalPathUnderAppData_Warns_AndTheFileStaysValid(string root, string folder)
    {
        WriteNewSettings(temp.Combine(Path.Combine(root, folder)));

        var snapshot = Store().Read();

        Assert.Equal(SettingsStatus.Ok, snapshot.Status);
        Assert.Equal(ToolWarnings.JournalPathInAppData, Assert.Single(snapshot.LocationWarnings).Code);
    }

    [Fact]
    public void AJournalPathOutsideAppData_DoesNotWarn_NorDoesALongerFolderName()
    {
        WriteNewSettings(temp.Combine("Elsewhere"));
        Assert.Empty(Store().Read().LocationWarnings);

        WriteNewSettings(temp.Combine("Local-other"));
        Assert.Empty(Store().Read().LocationWarnings);
    }

    [Fact]
    public void TheLocationWarnings_ReachReads_ThroughTheProtectionRule()
    {
        WriteNewSettings(temp.Combine(Path.Combine("Local", "x")));
        var store = Store();
        var access = new ReadAccess(new FakeGateway(), store.Read, null, TimeProvider.System);

        Assert.Contains(access.Protection().Warnings, w => w.Code == ToolWarnings.JournalPathInAppData);
    }

    // --- The old default journal ------------------------------------------------------------------------------------------

    private static JournalEntry Entry(DateTime takenAtUtc) => JournalTests.Entry() with { EntryId = Guid.NewGuid(), TakenAtUtc = takenAtUtc };

    private static string Write(string folder, JournalEntry entry) =>
        new JournalStore(() => throw new InvalidOperationException("settings aren't read by WriteTo")).WriteTo(folder, entry).Path;

    [Fact]
    public void TheOldJournal_IsASecondSource_OnlyWhenItExists_AndIsntTheJournalItself()
    {
        Assert.Null(Store().Read().OldJournalPath);

        Directory.CreateDirectory(Legacy.JournalFolder!);
        var snapshot = Store().Read();
        Assert.Equal(Legacy.JournalFolder, snapshot.OldJournalPath);
        Assert.Equal([snapshot.Journal.Path, Legacy.JournalFolder!], snapshot.JournalSources);

        // journal.path naming the old default makes it the one journal (AD-10).
        WriteNewSettings(Legacy.JournalFolder!);
        snapshot = Store().Read();
        Assert.Null(snapshot.OldJournalPath);
        Assert.Equal([Legacy.JournalFolder!], snapshot.JournalSources);
    }

    [Fact]
    public void ListJournal_SeesBothFolders_NewestFirst()
    {
        var journal = Path.Combine(Shared, "journal");
        var newest = Write(journal, Entry(Now.AddHours(-1)));
        var middle = Write(Legacy.JournalFolder!, Entry(Now.AddHours(-2)));
        var oldest = Write(journal, Entry(Now.AddHours(-3)));
        var snapshot = Store().Read();

        var scan = new JournalListing(snapshot.JournalSources, new FakeClock())
            .Scan(new JournalFilter(string.Empty, null, null, 50), _ => true, _ => TitleCheckResult.Shown, TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { newest, middle, oldest }.Select(p => JournalFiles.TryParseEntryId(Path.GetFileName(p), out var id) ? id : Guid.Empty),
            scan.Entries.Select(e => e.Header.EntryId));
    }

    [Fact]
    public void ThePruner_PrunesTheOldJournal_WithTheSameSettings()
    {
        Directory.CreateDirectory(Legacy.JournalFolder!);
        var expired = Path.Combine(Legacy.JournalFolder!, JournalFiles.EntryName(Now.AddDays(-60), 1, Guid.NewGuid()));
        var recent = Path.Combine(Legacy.JournalFolder!, JournalFiles.EntryName(Now.AddDays(-2), 1, Guid.NewGuid()));
        File.WriteAllText(expired, "x");
        File.WriteAllText(recent, "x");

        var result = new JournalPruner(Store().Read, new Fixed(Now)).Prune();

        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(recent));
        Assert.Equal(1, result.RemovedByAge);
    }

    // --- Protected roots ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheOldBackupsAndOpenedFolders_StayProtected()
    {
        var roots = Protection.RootsOf(Store().Read());

        Assert.Contains(Path.Combine(Legacy.JournalFolder!, JournalFiles.BackupsFolderName), roots);
        Assert.Contains(Legacy.OpenedFolder, roots);
        Assert.Contains(Path.Combine(Shared, "opened"), roots);
        Assert.True(Protection.From(Store().Read()).UnderRoot(Path.Combine(Legacy.OpenedFolder, "Copy", "S.one")));
    }

    private sealed class Fixed(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }
}
