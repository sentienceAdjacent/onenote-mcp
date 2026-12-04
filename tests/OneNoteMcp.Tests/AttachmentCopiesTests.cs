using System.Security.Cryptography;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 40: the journal's copies of attachments and recordings (<see cref="AttachmentCopies"/>): the forms a copy is
/// read from (Q6), the limits at their edges (by small test limits, so no test writes 500 MB), the total and free-space
/// check (Q3, Q4), failures left out and counted (Q5), DPAPI for a protected entry, the read-back at restore, and the
/// warning (Q8). Real files in a test folder stand in for OneNote's temp and cache folders.
/// </summary>
public sealed class AttachmentCopiesTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";

    /// <summary>Per file 50, per entry 200, all copies 500, and 1,000 bytes kept free: the real limits in bytes instead of MB.</summary>
    private static readonly AttachmentCopyLimits Small = new(PerFileBytes: 50, PerEntryBytes: 200, TotalBytes: 500, MinFreeBytes: 1000);

    private static readonly DateTime TakenAt = new(2026, 12, 3, 1, 2, 3, DateTimeKind.Utc);

    private readonly TempDirectory temp = new();
    private readonly Guid entryId = Guid.NewGuid();
    private long free = long.MaxValue;

    public AttachmentCopiesTests()
    {
        Directory.CreateDirectory(OneNoteTemp);
        Directory.CreateDirectory(Cache);
    }

    public void Dispose() => temp.Dispose();

    private string Journal => temp.Combine("journal");

    private string Files => Path.Combine(Journal, JournalFiles.FilesFolderName);

    private string OneNoteTemp => temp.Combine("onenote-temp");

    private string Cache => temp.Combine("cache");

    private string RestoreTemp
    {
        get
        {
            var folder = temp.Combine("restore-temp");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    private string EntryName => JournalFiles.EntryName(TakenAt, 77, entryId);

    // --- Q6: the forms read at save ----------------------------------------------------------------------------------

    [Fact]
    public void KnownForm_AcceptsTheThreeForms()
    {
        var direct = GuidFile(OneNoteTemp, 5);
        var dntFolder = Path.Combine(OneNoteTemp, "OneNote", "16.0", "Exported", "{" + Guid.NewGuid().ToString("D") + "}", "DNT");
        var dnt = GuidFile(dntFolder, 5);
        var cached = Bytes(Path.Combine(Cache, "0000082B.bin"), 5);

        Assert.Equal(direct, AttachmentCopies.KnownForm(direct, OneNoteTemp, Cache), ignoreCase: true);
        Assert.Equal(dnt, AttachmentCopies.KnownForm(dnt, OneNoteTemp, Cache), ignoreCase: true);
        Assert.Equal(cached, AttachmentCopies.KnownForm(cached, OneNoteTemp, Cache), ignoreCase: true);
    }

    [Fact]
    public void KnownForm_RefusesEverythingElse()
    {
        var named = Bytes(Path.Combine(OneNoteTemp, "report.docx"), 5);
        var deeper = GuidFile(Path.Combine(OneNoteTemp, "sub"), 5);
        var shortInTemp = Bytes(Path.Combine(OneNoteTemp, "0000082B.bin"), 5);
        var guidInCache = GuidFile(Cache, 5);
        var notBase32 = Bytes(Path.Combine(Cache, "0000082Z.bin"), 5);
        var dntWrongParent = GuidFile(Path.Combine(OneNoteTemp, "OneNote", "16.0", "Elsewhere", "{" + Guid.NewGuid().ToString("D") + "}", "DNT"), 5);
        var folderNamedLikeOne = Path.Combine(OneNoteTemp, "{" + Guid.NewGuid().ToString("D") + "}.bin");
        Directory.CreateDirectory(folderNamedLikeOne);
        var gone = Path.Combine(OneNoteTemp, "{" + Guid.NewGuid().ToString("D") + "}.bin");

        foreach (var path in new[] { named, deeper, shortInTemp, guidInCache, notBase32, dntWrongParent, folderNamedLikeOne, gone, "relative\\{00000000-0000-0000-0000-000000000000}.bin", string.Empty })
        {
            Assert.Null(AttachmentCopies.KnownForm(path, OneNoteTemp, Cache));
        }

        Assert.Null(AttachmentCopies.KnownForm(Bytes(Path.Combine(Cache, "0000082C.bin"), 5), OneNoteTemp, cacheFolder: null));
    }

    // --- Limits ------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFileAtThePerFileLimit_IsKept_AndOneByteOver_IsLeftOutAsOverLimit()
    {
        var over = GuidFile(OneNoteTemp, 51);
        var exact = GuidFile(OneNoteTemp, 50);

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", over), ("InsertedFile", exact)));

        var kept = Assert.Single(copied.Kept);
        Assert.Equal((1, 50L), (kept.Index, kept.Bytes));
        var (file, reason) = Assert.Single(copied.NotKept);
        Assert.Equal((0, MissingBinary.OverLimitReason), (file.Index, reason));
        Assert.Equal([JournalFiles.CopyName(EntryName, 1)], Directory.GetFiles(Files).Select(Path.GetFileName));
    }

    [Fact]
    public void FiveFilesOf45_KeepFour_TheFifthIsOverTheEntryLimit()
    {
        var files = Enumerable.Range(0, 5).Select(_ => ("MediaFile", (string?)GuidFile(OneNoteTemp, 45))).ToArray();

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(files));

        Assert.Equal([0, 1, 2, 3], copied.Kept.Select(k => k.Index));
        Assert.Equal(180, copied.Kept.Sum(k => k.Bytes));
        Assert.Equal((4, MissingBinary.OverLimitReason), (copied.NotKept.Single().File.Index, copied.NotKept.Single().Reason));
    }

    [Fact]
    public void CopiesAlready490_ANewFileOf20_IsLeftOutAsTotalFull_AndNothingIsRemoved()
    {
        var other = Bytes(Path.Combine(Files, JournalFiles.CopyName(JournalFiles.EntryName(TakenAt.AddDays(-1), 77, Guid.NewGuid()), 0)), 490);
        var stranger = Bytes(Path.Combine(Files, "notes.txt"), 400); // not a copy's name: not counted

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 20))));

        Assert.Empty(copied.Kept);
        Assert.Equal(MissingBinary.TotalFullReason, Assert.Single(copied.NotKept).Reason);
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(stranger));
    }

    [Fact]
    public void CopiesAlready480_ANewFileOf20_FillsTheTotalExactly_AndIsKept()
    {
        Bytes(Path.Combine(Files, JournalFiles.CopyName(JournalFiles.EntryName(TakenAt.AddDays(-1), 77, Guid.NewGuid()), 0)), 480);

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 20))));

        Assert.Single(copied.Kept);
        Assert.Empty(copied.NotKept);
    }

    [Theory]
    [InlineData(1019L, false)]
    [InlineData(1020L, true)]
    public void AFileThatWouldLeaveLessThanTheMinimumFree_IsLeftOutAsTotalFull(long freeBytes, bool kept)
    {
        free = freeBytes;

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 20))));

        Assert.Equal(kept, copied.Kept.Count == 1);
        Assert.Equal(kept ? [] : [MissingBinary.TotalFullReason], copied.NotKept.Select(n => n.Reason));
    }

    [Fact]
    public void FreeSpaceThatCantBeRead_IsUnreadable_NotTotalFull()
    {
        var copies = new AttachmentCopies(Small, () => OneNoteTemp, () => Cache, _ => null);

        var copied = copies.Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 20))));

        Assert.Empty(copied.Kept);
        Assert.Equal(MissingBinary.UnreadableReason, Assert.Single(copied.NotKept).Reason);
    }

    [Fact]
    public void TheRealFreeSpace_IsReadForALocalFolder_AndUnknownForOneThatIsntThere()
    {
        Assert.True(FileHandleInspector.FreeBytes(OneNoteTemp) > 0);
        Assert.Null(FileHandleInspector.FreeBytes(temp.Combine("not-there")));
    }

    // --- The handle checks (backlog 40 review) -------------------------------------------------------------------------

    [Fact]
    public void AFileWithASecondHardLink_IsUnreadable_ThroughTheRealHandleChecks()
    {
        var source = GuidFile(OneNoteTemp, 5);
        Assert.True(CreateHardLinkW(Path.Combine(temp.Path, "elsewhere.bin"), source, IntPtr.Zero), "the test needs a hard link");

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", source)));

        Assert.Empty(copied.Kept);
        Assert.Equal(MissingBinary.UnreadableReason, Assert.Single(copied.NotKept).Reason);
    }

    [Theory]
    [InlineData("elsewhere")]
    [InlineData("reparse")]
    [InlineData("links")]
    [InlineData("unknown")]
    public void AHandleWhoseFileIsntWhatThePathSaid_IsUnreadable(string what)
    {
        var copies = Copies();
        copies.Inspector = new FakeInspector(FileHandleInspector.Instance)
        {
            Final = what switch { "elsewhere" => Path.Combine(temp.Path, "swapped", "{00000000-0000-0000-0000-000000000000}.bin"), "unknown" => "", _ => null },
            Reparse = what == "reparse",
            Links = what == "links" ? 2u : null,
        };

        var copied = copies.Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 5))));

        Assert.Empty(copied.Kept);
        Assert.Equal(MissingBinary.UnreadableReason, Assert.Single(copied.NotKept).Reason);
    }

    [Fact]
    public void AnUnexpectedException_DeletesTheCopiesAlreadyWritten_AndIsRethrown()
    {
        var copies = Copies();
        var calls = 0;
        copies.Inspector = new FakeInspector(FileHandleInspector.Instance) { OnFinalPath = () => { if (++calls == 2) throw new InvalidOperationException("boom"); } };

        Assert.Throws<InvalidOperationException>(() => copies.Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 5)), ("InsertedFile", GuidFile(OneNoteTemp, 6)))));

        Assert.Empty(Directory.GetFiles(Files));
    }

    // --- Q5: anything else is left out and counted ---------------------------------------------------------------------

    [Fact]
    public void UnknownForm_Locked_Gone_OrNoPathCache_AreLeftOutAsUnreadable_AndTheRestIsKept()
    {
        var named = Bytes(Path.Combine(OneNoteTemp, "report.docx"), 5);
        var locked = GuidFile(OneNoteTemp, 5);
        var gone = Path.Combine(OneNoteTemp, "{" + Guid.NewGuid().ToString("D") + "}.bin");
        var good = GuidFile(OneNoteTemp, 7);
        using var holder = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", named), ("InsertedFile", locked), ("MediaFile", gone), ("InsertedFile", null), ("MediaFile", good)));

        Assert.Equal([4], copied.Kept.Select(k => k.Index));
        Assert.Equal([0, 1, 2, 3], copied.NotKept.Select(n => n.File.Index));
        Assert.All(copied.NotKept, n => Assert.Equal(MissingBinary.UnreadableReason, n.Reason));
        Assert.DoesNotContain(Directory.GetFiles(Files), f => JournalFiles.IsCopyTemp(Path.GetFileName(f)));
    }

    // --- Plain and protected copies, and the read-back ---------------------------------------------------------------

    [Fact]
    public void APlainCopy_HoldsTheBytes_WithLengthAndHash_AndMaterialisesToANewGuidFile()
    {
        var source = GuidFile(OneNoteTemp, 33);
        var bytes = File.ReadAllBytes(source);

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", source)));

        var kept = Assert.Single(copied.Kept);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), kept.Sha256);
        Assert.Equal(MissingBinary.AttachmentKind, kept.Kind);
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(copied.Paths)));

        var made = Copies().Materialise(Journal, EntryName, entryId, isProtected: false, kept, RestoreTemp);

        Assert.NotNull(made);
        Assert.Equal(RestoreTemp, Path.GetDirectoryName(made), ignoreCase: true);
        Assert.Matches(@"^\{[0-9a-f-]{36}\}\.bin$", Path.GetFileName(made));
        Assert.Equal(bytes, File.ReadAllBytes(made));
    }

    [Fact]
    public void AnAlteredOrMissingPlainCopy_MaterialisesNothing_AndLeavesNoTemporaryFile()
    {
        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: false, Xml(("InsertedFile", GuidFile(OneNoteTemp, 10))));
        var kept = Assert.Single(copied.Kept);
        var copy = Assert.Single(copied.Paths);
        var bytes = File.ReadAllBytes(copy);
        bytes[0] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);

        Assert.Null(Copies().Materialise(Journal, EntryName, entryId, isProtected: false, kept, RestoreTemp));
        Assert.Null(Copies().Materialise(Journal, EntryName, entryId, isProtected: false, kept with { Sha256 = null }, RestoreTemp));
        File.Delete(copy);
        Assert.Null(Copies().Materialise(Journal, EntryName, entryId, isProtected: false, kept, RestoreTemp));
        Assert.Empty(Directory.GetFiles(RestoreTemp));
    }

    [Fact]
    public void AProtectedCopy_IsEncrypted_HasNoHash_AndDecryptsOnlyForItsEntryAndIndex()
    {
        var source = Bytes(GuidPath(OneNoteTemp), 0);
        File.WriteAllText(source, "secret attachment text");
        var bytes = File.ReadAllBytes(source);

        var copied = Copies().Copy(Journal, EntryName, entryId, isProtected: true, Xml(("InsertedFile", source)));

        var kept = Assert.Single(copied.Kept);
        Assert.Null(kept.Sha256);
        Assert.Equal(bytes.Length, kept.Bytes);
        var onDisk = File.ReadAllBytes(Assert.Single(copied.Paths));
        Assert.DoesNotContain("secret", System.Text.Encoding.UTF8.GetString(onDisk), StringComparison.Ordinal);

        var made = Copies().Materialise(Journal, EntryName, entryId, isProtected: true, kept, RestoreTemp);
        Assert.Equal(bytes, File.ReadAllBytes(made!));

        // Bound to the entry and the index: moved to another entry, or read as another index, it doesn't decrypt.
        var otherEntry = Guid.NewGuid();
        var otherName = JournalFiles.EntryName(TakenAt, 77, otherEntry);
        File.Copy(copied.Paths[0], Path.Combine(Files, JournalFiles.CopyName(otherName, 0)));
        File.Copy(copied.Paths[0], Path.Combine(Files, JournalFiles.CopyName(EntryName, 1)));
        Assert.Null(Copies().Materialise(Journal, otherName, otherEntry, isProtected: true, kept, RestoreTemp));
        Assert.Null(Copies().Materialise(Journal, EntryName, entryId, isProtected: true, kept with { Index = 1 }, RestoreTemp));
        Assert.Single(Directory.GetFiles(RestoreTemp));
    }

    // --- missingBinary and the warning -------------------------------------------------------------------------------

    [Fact]
    public void Apply_TakesOutWhatWasKept_AndGivesTheRestTheirReason_ImagesUntouched()
    {
        MissingBinary image = new(MissingBinary.ImageKind, "i", null);
        MissingBinary a = new(MissingBinary.AttachmentKind, "a", null);
        MissingBinary m = new(MissingBinary.MediaKind, "m", null);
        var copied = new CopiedFiles(
            [new KeptFile(0, "a", MissingBinary.AttachmentKind, 5, "x")],
            [(new PageFile(1, MissingBinary.MediaKind, "m", null), MissingBinary.OverLimitReason)],
            []);

        Assert.Equal([image, m with { Reason = MissingBinary.OverLimitReason }], AttachmentCopies.Apply([image, a, m], pageFiles: 2, copied));

        // The reads disagree on the count: matched by kind and objectID.
        Assert.Equal([image, m with { Reason = MissingBinary.OverLimitReason }], AttachmentCopies.Apply([image, a, m], pageFiles: 3, copied));
        Assert.Equal([image, a, m], AttachmentCopies.Apply([image, a, m], pageFiles: 2, CopiedFiles.None));
    }

    [Fact]
    public void Apply_WhenTheCountsDisagree_FilesWithoutAnObjectId_StayListedWithNoReason_NeverPairedByPosition()
    {
        MissingBinary first = new(MissingBinary.AttachmentKind, null, null);
        MissingBinary second = new(MissingBinary.AttachmentKind, null, null);
        var copied = new CopiedFiles(
            [new KeptFile(0, null, MissingBinary.AttachmentKind, 5, "x")],
            [(new PageFile(1, MissingBinary.AttachmentKind, null, null), MissingBinary.OverLimitReason)],
            []);

        var result = AttachmentCopies.Apply([first, second], pageFiles: 3, copied);

        Assert.Equal([first, second], result);
        Assert.All(result, m => Assert.Null(m.Reason));
    }

    [Fact]
    public void Warning_CountsByKindAndReason_NamesNoFile()
    {
        var notKept = new[]
        {
            new MissingBinary(MissingBinary.AttachmentKind, "a", null) { Reason = MissingBinary.OverLimitReason },
            new MissingBinary(MissingBinary.AttachmentKind, "b", null) { Reason = MissingBinary.OverLimitReason },
            new MissingBinary(MissingBinary.MediaKind, "c", null) { Reason = MissingBinary.TotalFullReason },
            new MissingBinary(MissingBinary.MediaKind, "d", null) { Reason = MissingBinary.UnreadableReason },
            new MissingBinary(MissingBinary.ImageKind, "e", null),
        };

        var warning = new AttachmentCopies().Warning(notKept, "of page P");

        Assert.NotNull(warning);
        Assert.Equal(ToolWarnings.FilesNotKept, warning.Code);
        Assert.Equal(
            "The journal entry didn't keep a copy of 4 files of page P: 2 attachments over a size limit, 1 media file because the journal's copies were full or its drive low on space, 1 media file that couldn't be read or stored. These files can't be restored from this entry.",
            warning.Message);
        Assert.Contains("50 MB per file, 200 MB per entry and 500 MB in all", warning.UserAction, StringComparison.Ordinal);
        Assert.Contains("1 GB stays free", warning.UserAction, StringComparison.Ordinal);
        Assert.Null(new AttachmentCopies().Warning([new MissingBinary(MissingBinary.AttachmentKind, "a", null)], "of page P"));
    }

    // --- Helpers -----------------------------------------------------------------------------------------------------

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    /// <summary>The real checks, with one answer replaced: a final path ("" for unknown), a reparse flag, a link count.</summary>
    private sealed class FakeInspector(IFileHandleInspector real) : IFileHandleInspector
    {
        public string? Final { get; init; }

        public bool Reparse { get; init; }

        public uint? Links { get; init; }

        public Action? OnFinalPath { get; init; }

        public string? FinalPath(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
        {
            OnFinalPath?.Invoke();
            return Final is null ? real.FinalPath(handle) : Final.Length == 0 ? null : Final;
        }

        public bool IsReparsePoint(Microsoft.Win32.SafeHandles.SafeFileHandle handle) => Reparse || real.IsReparsePoint(handle);

        public uint? LinkCount(Microsoft.Win32.SafeHandles.SafeFileHandle handle) => Links ?? real.LinkCount(handle);

        public string? FolderFinalPath(string folder) => real.FolderFinalPath(folder);
    }

    private AttachmentCopies Copies() => new(Small, () => OneNoteTemp, () => Cache, _ => free);

    private static string GuidPath(string folder) => Path.Combine(folder, "{" + Guid.NewGuid().ToString("D") + "}.bin");

    private static string GuidFile(string folder, int bytes) => Bytes(GuidPath(folder), bytes);

    private static string Bytes(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var content = new byte[bytes];
        Random.Shared.NextBytes(content);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>A page holding each file, as a piBinaryData read names it: an element with its <c>pathCache</c> (none when null).</summary>
    private static string Xml(params (string Element, string? PathCache)[] files)
    {
        var oes = string.Concat(files.Select((f, i) =>
            $"<one:OE objectID=\"{{F0000000-0000-4000-8000-000000000001}}{{{i + 10}}}{{B0}}\"><one:{f.Element} preferredName=\"x.bin\"{(f.PathCache is null ? string.Empty : $" pathCache=\"{f.PathCache}\"")} /></one:OE>"));
        return $"<?xml version=\"1.0\"?><one:Page {Ns} ID=\"{{P}}{{1}}{{E1}}\" name=\"Files\"><one:Outline><one:OEChildren>{oes}</one:OEChildren></one:Outline></one:Page>";
    }
}
