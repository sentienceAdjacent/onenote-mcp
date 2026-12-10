using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// #337: which folders can be approved as export roots from the chat (<see cref="ExportFolders.Check"/>), on a made-up
/// machine whose folders are plain strings (nothing is read from the real user's profile), and the export target's
/// classification (<see cref="ExportTarget.Classify"/>). One test per rule of the plan's section 1.5 and each Fable finding.
/// </summary>
public sealed class ExportFolderCheckTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string Profile = @"C:\Users\me";
    private const string NoNotebooks = "<?xml version=\"1.0\"?>\n<one:Notebooks " + Ns + " />";

    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    private SettingsSnapshot Settings => new SettingsStore(temp.Combine(@"cfg\settings.json"), temp.Combine(@"cfg\journal"), temp.Combine(@"cfg\opened")).Read();

    private static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [@"Q:\PROGRA~1"] = @"Q:\Program Files",
        [@"C:\Users\me\DOWNLO~1"] = @"C:\Users\me\Downloads",
        [@"C:\Users\MYLONG~1\Downloads"] = @"C:\Users\mylongname\Downloads",
    };

    private static ExportFolderEnvironment Machine(
        Func<string, bool>? exists = null,
        Func<string, bool>? removable = null,
        Func<string, NotebookScan>? scan = null,
        Func<string, bool>? insideNotebook = null,
        bool profiles = true) => new()
    {
        SystemFolders = [@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", Profile + @"\AppData\Roaming", Profile + @"\AppData\Local", Profile + @"\AppData\LocalLow"],
        UserProfile = Profile,
        ProfilesDirectory = profiles ? @"C:\Users" : null,
        Downloads = Profile + @"\Downloads",
        Desktop = Profile + @"\Desktop",
        Documents = Profile + @"\Documents",
        DirectoryExists = exists ?? (_ => true),
        FileExists = _ => false,
        LongPath = p => Aliases.FirstOrDefault(a => p.StartsWith(a.Key, StringComparison.OrdinalIgnoreCase)) is { Key: not null } a ? a.Value + p[a.Key.Length..] : p,
        IsRemovable = removable ?? (_ => false),
        InsideANotebookFolder = insideNotebook ?? (_ => false),
        ScanForNotebooks = scan ?? (_ => NotebookScan.None),
    };

    private static readonly OneDriveFolders OneDrive = new([new OneDriveAccount(Profile + @"\OneDrive")]);

    private ExportFolderRefusal? Refusal(string folder, ExportFolderEnvironment? machine = null, string notebooks = NoNotebooks) =>
        ExportFolders.Refusal(new ExportFolderCandidate(folder + @"\x.pdf", folder, folder), Settings, notebooks, OneDrive, machine ?? Machine());

    private ExportFolderVerdict Verdict(string folder, ExportFolderEnvironment? machine = null) =>
        ExportFolders.Check(new ExportFolderCandidate(folder + @"\x.pdf", folder, folder), Settings, NoNotebooks, OneDrive, machine ?? Machine());

    // --- Approvable ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Profile + @"\Downloads", "Downloads")]
    [InlineData(Profile + @"\Desktop", "Desktop")]
    [InlineData(Profile + @"\Documents", "Documents")]
    [InlineData(Profile + @"\Documents\Trips", null)]
    [InlineData(@"D:\Shared exports", null)]
    public void AnOrdinaryFolder_IsApprovable_AndNamedOnlyWhenItIsExactlyAKnownFolder(string folder, string? known)
    {
        Assert.Null(Refusal(folder));
        Assert.Equal(known, Verdict(folder).KnownName);
    }

    [Fact]
    public void AFolderDeepInOneDrive_IsApprovable_AndSaysItIsSynced()
    {
        var verdict = Verdict(Profile + @"\OneDrive\Documents\Trips");

        Assert.True(verdict.Synced);
        Assert.False(Verdict(Profile + @"\Downloads").Synced);
    }

    [Fact]
    public void AFolderOnARemovableDrive_IsApprovable_AndSaysSo()
    {
        var verdict = Verdict(@"E:\Exports", Machine(removable: p => p.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase)));

        Assert.True(verdict.Removable);
        Assert.False(Verdict(@"D:\Exports").Removable);
    }

    // --- Never approvable ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    public void ADriveRoot_IsRefused(string folder) => Assert.Equal(ExportFolderRefusal.DriveRoot, Refusal(folder));

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Program Files\App")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\ProgramData\Thing")]
    [InlineData(Profile)]
    [InlineData(@"C:\Users")]
    [InlineData(Profile + @"\AppData")]
    [InlineData(Profile + @"\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData(Profile + @"\AppData\Local\Temp")]
    [InlineData(Profile + @"\AppData\LocalLow")]
    public void ASystemProfileOrApplicationDataFolder_OrOneAboveThem_IsRefused(string folder) =>
        Assert.Equal(ExportFolderRefusal.SystemFolder, Refusal(folder));

    [Theory]
    [InlineData(@"C:\Users\Public\Documents")]
    [InlineData(@"C:\Users\Default\Downloads")]
    [InlineData(@"C:\Users\someone\Downloads")]
    public void AnythingUnderTheProfilesFolderOutsideThisUsersProfile_IsRefused(string folder) =>
        Assert.Equal(ExportFolderRefusal.OtherProfile, Refusal(folder));

    [Theory]
    [InlineData(@"cfg")]
    [InlineData(@"cfg\journal\backups")]
    [InlineData(@"cfg\opened\copy")]
    [InlineData(@"")]
    public void OneNoteMcpsOwnFolders_InsideAndAbove_AreRefused(string relative) =>
        // The temporary folder is under the real profiles folder, so the made-up machine names none here.
        Assert.Equal(ExportFolderRefusal.OwnFolder, Refusal(Path.TrimEndingDirectorySeparator(temp.Combine(relative)), Machine(profiles: false)));

    [Theory]
    [InlineData(Profile + @"\OneDrive")]
    [InlineData(Profile + @"\OneDrive\Documents")]
    [InlineData(Profile + @"\OneDrive\Desktop")]
    public void AOneDriveFolderOrOneFolderBelowIt_KnownFolderMoveIncluded_IsRefused(string folder)
    {
        Assert.Equal(ExportFolderRefusal.TopLevelOneDrive, Refusal(folder));
        Assert.Contains("pick a folder inside it", ExportFolders.Reason(ExportFolderRefusal.TopLevelOneDrive), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"Q:\PROGRA~1\App")]
    [InlineData(Profile + @"\DOWNLO~1")]
    [InlineData(@"C:\Users\MYLONG~1\Downloads")]
    public void AShortName_IsRefused_WhateverItStandsFor(string folder) =>
        Assert.Equal(ExportFolderRefusal.ShortName, Refusal(folder));

    [Theory]
    [InlineData(Profile + "\\Downloads\\a\u202Eb")]
    [InlineData(Profile + "\\Downloads\\it\u2019s")]
    [InlineData(Profile + "\\Downloads\\a\u200Bb")]
    public void APathTheQuestionCantShowExactly_IsRefused(string folder) =>
        Assert.Equal(ExportFolderRefusal.NotShownExactly, Refusal(folder));

    [Fact]
    public void AFolderThatDoesntExist_IsRefused() =>
        Assert.Equal(ExportFolderRefusal.Missing, Refusal(@"D:\Not there", Machine(exists: _ => false)));

    [Fact]
    public void AFolderHoldingAnOpenNotebook_IsRefused()
    {
        var notebooks = $"<?xml version=\"1.0\"?>\n<one:Notebooks {Ns}><one:Notebook name=\"N\" ID=\"{{N}}{{1}}{{B0}}\" path=\"D:\\Shared\\Notes\" /></one:Notebooks>";

        Assert.Equal(ExportFolderRefusal.Notebook, Refusal(@"D:\Shared", notebooks: notebooks));
        Assert.Equal(ExportFolderRefusal.Notebook, Refusal(@"D:\Shared\Notes\Inside", notebooks: notebooks));
    }

    [Fact]
    public void AFolderInsideAClosedNotebook_IsRefused() =>
        Assert.Equal(ExportFolderRefusal.Notebook, Refusal(@"D:\Shared", Machine(insideNotebook: _ => true)));

    [Theory]
    [InlineData(NotebookScan.Found, ExportFolderRefusal.Notebook)]
    [InlineData(NotebookScan.TooMany, ExportFolderRefusal.CantCheck)]
    [InlineData(NotebookScan.Unreadable, ExportFolderRefusal.CantCheck)]
    public void TheScanBelow_FindsAClosedNotebook_AndFailsClosed(NotebookScan scan, ExportFolderRefusal refusal) =>
        Assert.Equal(refusal, Refusal(@"D:\Shared", Machine(scan: _ => scan)));

    [Fact]
    public void ARefusal_IsExportPathNotAllowed_NotRetryable_NamingTheCallersPathAndTheReason()
    {
        var error = Assert.Throws<OneNoteException>(() => Verdict(@"C:\Windows"));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.False(error.Retryable);
        Assert.Contains(@"C:\Windows\x.pdf", error.Message, StringComparison.Ordinal);
        Assert.Contains(ExportFolders.Reason(ExportFolderRefusal.SystemFolder), error.Message, StringComparison.Ordinal);
    }

    // --- The scan itself (Fable F3) --------------------------------------------------------------------------------------

    [Fact]
    public void TheScan_FindsATableOfContentsBelow_AndStopsAtItsDepth()
    {
        var root = Directory.CreateDirectory(temp.Combine("scan")).FullName;
        Assert.Equal(NotebookScan.None, ExportFolders.ScanForNotebooks(root));

        var deep = Directory.CreateDirectory(Path.Combine(root, "a", "b", "Trip notebook")).FullName;
        File.WriteAllText(Path.Combine(deep, "Open Notebook.ONETOC2"), string.Empty);
        Assert.Equal(NotebookScan.Found, ExportFolders.ScanForNotebooks(root));

        Directory.CreateDirectory(temp.Combine(@"scan2\1\2\3\4\5"));
        Assert.Equal(NotebookScan.TooMany, ExportFolders.ScanForNotebooks(temp.Combine("scan2")));
    }

    // --- The target (Fable F6) -------------------------------------------------------------------------------------------

    [Fact]
    public void Classify_OutsideEveryRoot_ReturnsTheFolders_AndNeverLooksAtTheTarget()
    {
        var root = temp.Combine("exports");
        var outside = Directory.CreateDirectory(temp.Combine("outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "taken.pdf"), "x");

        var located = ExportTarget.Classify(Path.Combine(outside, "taken.pdf"), new ExportRoots([root]), ExportFormat.Pdf);

        Assert.False(located.InsideRoots);
        Assert.Equal(FilePathGate.Canonical(outside, out _), located.Folder);
        Assert.Equal(outside, located.PlainFolder);
        Assert.Equal(ErrorCode.ExportPathNotAllowed, Assert.Throws<OneNoteException>(() => ExportTarget.Resolve(Path.Combine(outside, "taken.pdf"), new ExportRoots([root]), ExportFormat.Pdf)).Code);
    }

    [Fact]
    public void Classify_InsideARoot_StillRefusesAnExistingFile_AndARelativeNameIsNeverOutside()
    {
        var root = Directory.CreateDirectory(temp.Combine("exports")).FullName;
        File.WriteAllText(Path.Combine(root, "taken.pdf"), "x");

        var error = Assert.Throws<OneNoteException>(() => ExportTarget.Classify("taken.pdf", new ExportRoots([root]), ExportFormat.Pdf));
        Assert.Equal(ErrorCode.FileExists, error.Code);
        Assert.True(ExportTarget.Classify(@"sub\new.pdf", new ExportRoots([root]), ExportFormat.Pdf).InsideRoots);
    }
}
