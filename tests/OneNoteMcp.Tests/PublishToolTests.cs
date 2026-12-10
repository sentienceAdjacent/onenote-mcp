using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 3.3: <c>publish</c>, a page as PDF, through the AD-7 write pipeline as an <c>ExternalWrite</c>, one test per row
/// of the plan's I/O matrix, against <see cref="FakeGateway"/>: notebook <c>W</c> with a plain section, a password-protected
/// section, a locked one and a section group, a page in each section, and a temporary <c>settings.json</c> whose only export
/// root is a folder under a temporary directory (absent until the first export creates it). Each test has a write lock of
/// its own. Refusals leave no <c>Publish</c> call and no file.
/// </summary>
public sealed class PublishToolTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string VaultId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LockedId = "{SL000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string GroupId = "{GF000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NestedLockedId = "{SN000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string BinId = "{RB000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string InnerGroupId = "{GI000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string PageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000001}";
    private const string VaultPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000002}";
    private const string LockedPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000003}";
    private const string Date = "2026-11-16T00:00:00.000Z";

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly WriteLock writeLock;

    public PublishToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);
        WriteSettings();

        gateway.Parents[NotebookId] = string.Empty;
        foreach (var id in new[] { SectionId, VaultId, LockedId, GroupId })
        {
            gateway.Parents[id] = NotebookId;
        }

        gateway.Parents[PageId] = SectionId;
        gateway.Parents[VaultPageId] = VaultId;
        gateway.Parents[LockedPageId] = LockedId;

        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" lastModifiedTime=\"{Date}\" />");
        Section(SectionId, "Open", string.Empty);
        Section(VaultId, "Vault", "encrypted=\"true\"");
        Section(LockedId, "Locked vault", "encrypted=\"true\" locked=\"true\"");
        Self(GroupId, $"<one:SectionGroup {Ns} name=\"Group\" ID=\"{GroupId}\" path=\"{NotebookPath}\\Group\" lastModifiedTime=\"{Date}\" />");
        NotebookSections(topLocked: false, nestedLocked: false);
        // No Self node for LockedPageId: OneNote hides a locked section's pages, so GetHierarchy of one fails while its
        // parent chain still answers (the 3.3 sitting, 2026-11-17: the page read as ObjectNotFound before this was modelled).
        foreach (var id in new[] { PageId, VaultPageId })
        {
            Self(id, $"<one:Page {Ns} ID=\"{id}\" name=\"Secret title\" lastModifiedTime=\"{Date}\" />");
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The only export root, absent until an export creates it.</summary>
    private string Root => temp.Combine("exports");

    private string CanonicalRoot => FilePathGate.Canonical(Root, out _)!;

    private SettingsStore Store => new(temp.Combine("settings.json"), temp.Combine("journal"));

    public void Dispose() => temp.Dispose();

    // --- Happy path -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APage_IsPublishedAsPdf_UnderTheFirstRoot_CreatedIfMissing()
    {
        Assert.False(Directory.Exists(Root));

        var root = Ok(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct));

        var expected = Path.Combine(CanonicalRoot, "x.pdf");
        var meta = root.GetProperty("meta");
        Assert.Equal(PageId, meta.GetProperty("objectId").GetString());
        Assert.Equal(expected, meta.GetProperty("outputPath").GetString());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal((PageId, expected, ExportFormat.Pdf), Assert.Single(gateway.PublishCalls));
        Assert.True(File.Exists(expected));
        Assert.True(new FileInfo(expected).Length > 0);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ARelativePathWithAFolder_IsResolvedUnderTheFirstRoot_AndItsFolderCreated()
    {
        var root = Ok(await Tool().Publish(PageId, @"sub\deeper\x.pdf", PublishFormatArgument.Pdf, Ct));

        var expected = Path.Combine(CanonicalRoot, "sub", "deeper", "x.pdf");
        Assert.Equal(expected, root.GetProperty("meta").GetProperty("outputPath").GetString());
        Assert.True(File.Exists(expected));
    }

    [Fact]
    public async Task AnAbsolutePathUnderARoot_IsAccepted_AndAnUppercaseExtensionToo()
    {
        WriteSettings(extraRoot: temp.Combine("second"));
        var target = Path.Combine(temp.Combine("second"), "Y.PDF");

        var root = Ok(await Tool().Publish(PageId, target, PublishFormatArgument.Pdf, Ct));

        Assert.Equal(FilePathGate.Canonical(target, out _), root.GetProperty("meta").GetProperty("outputPath").GetString());
        Assert.True(File.Exists(target));
    }

    // --- Outside every root ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"..\x.pdf")]
    [InlineData(@"sub\..\..\x.pdf")]
    [InlineData("<elsewhere>")]
    [InlineData("<sibling>")]
    [InlineData("<another drive>")]
    public async Task APathOutsideEveryRoot_IsExportPathNotAllowed_AndNothingIsWritten(string path)
    {
        path = path switch
        {
            "<elsewhere>" => temp.Combine(@"elsewhere\x.pdf"),
            "<sibling>" => temp.Combine(@"exports-evil\x.pdf"), // shares the root's prefix, not its folder
            "<another drive>" => UnusedDriveLetter() + @":\x.pdf",
            _ => path,
        };

        Error(await Tool().Publish(PageId, path, PublishFormatArgument.Pdf, Ct), "ExportPathNotAllowed");

        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(@"~\Downloads\Seed.pdf")]
    [InlineData(@"%USERPROFILE%\Downloads\Seed.pdf")]
    public async Task APathWithTildeOrAVariable_IsInvalidArgument_AndNothingIsCreatedUnderTheRoot(string path)
    {
        // #337's live check (2026-12-10): "~\Downloads\Seed.pdf" was taken as relative and made "~\Downloads" in the root.
        var error = Error(await Tool().Publish(PageId, path, PublishFormatArgument.Pdf, Ct), "InvalidArgument");

        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Contains("Ask the user which folder they meant", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.Empty(gateway.Calls);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(PublishFormatArgument.One, "x.one")]
    [InlineData(PublishFormatArgument.Onepkg, "x.onepkg")]
    public async Task AOneNoteCopy_IntoANotebooksFolder_IsExportPathNotAllowed(PublishFormatArgument format, string name)
    {
        // #337 (Phill, 2026-12-10): a section file there would join the notebook, and wouldn't count as a loose copy.
        var notebook = Directory.CreateDirectory(Path.Combine(Root, "Notebook")).FullName;
        File.WriteAllText(Path.Combine(notebook, "Open Notebook.onetoc2"), string.Empty);
        GrantRead(SectionId, "Open");

        var target = format == PublishFormatArgument.Onepkg ? NotebookId : SectionId;
        Error(await Tool().Publish(target, Path.Combine("Notebook", "inner", name), format, Ct), "ExportPathNotAllowed");

        Assert.Empty(gateway.PublishCalls);
        Ok(await Tool().Publish(SectionId, Path.Combine("Notebook", "x.pdf"), PublishFormatArgument.Pdf, Ct));
    }

    [Fact]
    public async Task AJunctionInsideTheRootThatLeadsOut_IsExportPathNotAllowed()
    {
        Directory.CreateDirectory(Root);
        var outside = Directory.CreateDirectory(temp.Combine("outside")).FullName;
        var link = Path.Combine(Root, "link");
        Junction(link, outside);
        try
        {
            Error(await Tool().Publish(PageId, @"link\x.pdf", PublishFormatArgument.Pdf, Ct), "ExportPathNotAllowed");

            Assert.Empty(gateway.PublishCalls);
            Assert.Empty(Directory.GetFiles(outside));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task ALinkAtThePathWhoseTargetIsntAPdf_IsExportPathNotAllowed()
    {
        // A junction named x.pdf, inside the root, leading to a folder inside the root too: only the name is wrong.
        var real = Directory.CreateDirectory(Path.Combine(Root, "real")).FullName;
        var link = Path.Combine(Root, "x.pdf");
        Junction(link, real);
        try
        {
            var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "ExportPathNotAllowed");

            Assert.Contains("doesn't end in .pdf", error.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Empty(gateway.PublishCalls);
            Assert.Empty(Directory.GetFileSystemEntries(real));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void ARelativeName_UnderAFirstRootThatIsntALocalFolder_IsExportPathNotAllowed_NamingNoRoot()
    {
        var roots = new ExportRoots([@"\\server\share\exports", temp.Combine("second")]);

        var error = Assert.Throws<OneNoteException>(() => ExportTarget.Resolve("x.pdf", roots, ExportFormat.Pdf));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
        Assert.Contains("first export root isn't a usable local folder", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("server", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRootItself_IsNeverATarget()
    {
        var roots = new ExportRoots([temp.Combine("r.pdf")]);

        var error = Assert.Throws<OneNoteException>(() => ExportTarget.Resolve(temp.Combine("r.pdf"), roots, ExportFormat.Pdf));

        Assert.Equal(ErrorCode.ExportPathNotAllowed, error.Code);
    }

    [Fact]
    public void NoExportRoots_RefusesEveryPath_RelativeOrAbsolute()
    {
        var roots = new ExportRoots([]);

        Assert.Equal(ErrorCode.ExportPathNotAllowed, Assert.Throws<OneNoteException>(() => ExportTarget.Resolve("x.pdf", roots, ExportFormat.Pdf)).Code);
        Assert.Equal(ErrorCode.ExportPathNotAllowed, Assert.Throws<OneNoteException>(() => ExportTarget.Resolve(temp.Combine("x.pdf"), roots, ExportFormat.Pdf)).Code);
    }

    // --- Bad paths ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\x.pdf")]
    [InlineData(@"\\?\C:\x.pdf")]
    [InlineData(@"\\.\C:\x.pdf")]
    [InlineData("C:x.pdf")]
    [InlineData(@"\x.pdf")]
    [InlineData("a<b.pdf")]
    [InlineData("a|b.pdf")]
    [InlineData("a*.pdf")]
    [InlineData("a\tb.pdf")]
    [InlineData(@"x:y.pdf")]
    [InlineData(@"sub\x:y.pdf")]
    [InlineData("<stream>")]
    [InlineData("x.docx")]
    [InlineData("x.pdf.txt")]
    [InlineData("x")]
    [InlineData("x.pdf ")]
    [InlineData("x.pdf.")]
    [InlineData("https://example.com/x.pdf")]
    public async Task ABadPath_IsInvalidArgument_BeforeCom(string path)
    {
        if (path == "<stream>")
        {
            path = Path.Combine(Root, "a.txt:b.pdf");
        }

        Error(await Tool().Publish(PageId, path, PublishFormatArgument.Pdf, Ct), "InvalidArgument");

        await AssertRefusedAsync();
    }

    // --- The file exists ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnExistingFile_IsFileExists_AndLeftUntouched()
    {
        Directory.CreateDirectory(Root);
        var existing = Path.Combine(Root, "x.pdf");
        File.WriteAllText(existing, "mine");

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "FileExists");

        Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(gateway.PublishCalls);
        Assert.Equal("mine", File.ReadAllText(existing));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AnExistingFolderOfThatName_IsFileExists()
    {
        Directory.CreateDirectory(Path.Combine(Root, "x.pdf"));

        Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "FileExists");

        Assert.Empty(gateway.PublishCalls);
    }

    [Fact]
    public async Task AFileThatAppearsUnderTheLock_IsFileExists_AndLeftUntouched()
    {
        // Step 1 reads the page's section once (the walk); step 3 reads it again under the lock. The file appears between.
        var target = Path.Combine(Root, "x.pdf");
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == SectionId && scope == HierarchyScope.Self && ++sectionReads == 2)
                {
                    Directory.CreateDirectory(Root);
                    File.WriteAllText(target, "raced");
                }
            },
        };

        Error(await Tool(hooked).Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "FileExists");

        Assert.Equal(2, sectionReads);
        Assert.Empty(gateway.PublishCalls);
        Assert.Equal("raced", File.ReadAllText(target));
        await AssertLockFreeAsync();
    }

    // --- Protected sections ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AProtectedPage_WithoutAReadGrant_IsReadNotGranted_AndItsAdviceSpeaksOfAPage()
    {
        var result = await Tool().Publish(VaultPageId, "x.pdf", PublishFormatArgument.Pdf, Ct);

        var error = Error(result, "ReadNotGranted");
        Assert.Contains(VaultId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(PublishUseCase.ReadFirstUserAction, error.GetProperty("userAction").GetString());
        Assert.StartsWith("Exporting a page", PublishUseCase.ReadFirstUserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("password", PublishUseCase.ReadFirstUserAction, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Vault", result.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", result.StructuredContent.Value.GetRawText(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageInALockedProtectedSection_WithoutAReadGrant_IsSectionLocked_NotReadNotGranted()
    {
        // Backlog 14 (Phill, 2026-11-19, (a)): publish checks locked first, from the section's own attributes (an exception to
        // AD-21's order), so the agent doesn't ask for a read grant that can't help until the user unlocks it.
        var result = await Tool().Publish(LockedPageId, "x.pdf", PublishFormatArgument.Pdf, Ct);

        var error = Error(result, "SectionLocked");
        Assert.Contains(LockedId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", result.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageMovedIntoALockedProtectedSectionBeforeTheLock_IsSectionLocked_NotReadNotGranted()
    {
        // Backlog 14, step 4: step 1 walks the page to its plain section; right after that read, the page moves into the
        // locked Vault, with no read grant. Under the lock, locked comes first, as in step 1.
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == SectionId && scope == HierarchyScope.Self)
                {
                    gateway.Parents[PageId] = LockedId;
                }
            },
        };

        var error = Error(await Tool(hooked).Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SectionLocked");

        Assert.Contains(LockedId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageMovedIntoAProtectedSectionBeforeTheLock_IsReadNotGranted()
    {
        // Step 1 walks the page to its plain section; right after that read, the page moves to the Vault. Step 3 walks
        // it again under the lock and finds the Vault, which has no read grant.
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == SectionId && scope == HierarchyScope.Self)
                {
                    gateway.Parents[PageId] = VaultId;
                }
            },
        };

        var error = Error(await Tool(hooked).Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "ReadNotGranted");

        Assert.Contains(VaultId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ASectionProtectedBeforeTheLock_IsReadNotGranted()
    {
        // Step 1 reads the plain section; by step 3's read (the second) it is password-protected, with no read grant.
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == SectionId && scope == HierarchyScope.Self && ++sectionReads == 2)
                {
                    Section(SectionId, "Open", "encrypted=\"true\"");
                }
            },
        };

        var error = Error(await Tool(hooked).Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "ReadNotGranted");

        Assert.Equal(2, sectionReads);
        Assert.Contains(SectionId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AFolderThatCantBeCreated_IsInternal_NamingNoPath()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "sub"), "a file where the folder should be");

        var error = Error(await Tool().Publish(PageId, @"sub\x.pdf", PublishFormatArgument.Pdf, Ct), "Internal");

        var message = error.GetProperty("message").GetString()!;
        Assert.DoesNotContain(temp.Path, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sub", message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(gateway.PublishCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AProtectedLockedPage_WithAReadGrant_IsSectionLocked_BeforeCom()
    {
        GrantRead(LockedId, "Locked vault");

        Error(await Tool().Publish(LockedPageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SectionLocked");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AProtectedUnlockedPage_WithAReadGrant_IsPublished_WithExportNotEncrypted()
    {
        GrantRead(VaultId, "Vault");

        var root = Ok(await Tool().Publish(VaultPageId, "x.pdf", PublishFormatArgument.Pdf, Ct));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal("exportNotEncrypted", warning.GetProperty("code").GetString());
        Assert.Contains(VaultId, warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", root.GetRawText(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(CanonicalRoot, "x.pdf")));
    }

    [Fact]
    public async Task AProtectedPage_AOnceWindowOpenedDuringTheCall_IsReadNotGranted_ARetryPublishes()
    {
        // Backlog 9: a grant counts only from when it was given; one opened after the call's start is no grant.
        var readAccess = NewReadAccess(gateway);
        var vault = HierarchyNode.Root(gateway.Hierarchies[(VaultId, HierarchyScope.Self)]);
        var opened = MidCallGrant.OpenWindowDuringCall(gateway, clock, readAccess, vault, "Vault");

        var result = await new PublishTool(Runner(), UseCase(readAccess: readAccess)).Publish(VaultPageId, "x.pdf", PublishFormatArgument.Pdf, Ct);

        Assert.True(opened());
        Assert.Contains(VaultId, Error(result, "ReadNotGranted").GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();

        gateway.OnGetHierarchy = null;
        Ok(await new PublishTool(Runner(), UseCase(readAccess: readAccess)).Publish(VaultPageId, "x.pdf", PublishFormatArgument.Pdf, Ct));
        Assert.True(File.Exists(Path.Combine(CanonicalRoot, "x.pdf")));
    }

    [Fact]
    public async Task AProtectedPage_AOnceWindowReGivenUnderTheLock_IsReadNotGranted_ByTheRecheck()
    {
        // Backlog 9, Q1 (a): step 1 passes on the window held at the call's start; under the lock it has ended and a new
        // one was opened, given after the start, so the recheck under the lock (PublishUseCase l.422 from Validate) refuses.
        var readAccess = NewReadAccess(gateway);
        var vault = HierarchyNode.Root(gateway.Hierarchies[(VaultId, HierarchyScope.Self)]);
        var opened = await MidCallGrant.RegiveWindowUnderTheLockAsync(gateway, clock, readAccess, vault, "Vault", writeLock);

        var result = await new PublishTool(Runner(), UseCase(readAccess: readAccess)).Publish(VaultPageId, "x.pdf", PublishFormatArgument.Pdf, Ct);

        Assert.True(opened());
        Assert.Single(holds);
        Assert.Contains(VaultId, Error(result, "ReadNotGranted").GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    // --- Story 3.13: every format, for a page and a section -------------------------------------------------------------

    public static TheoryData<string, PublishFormatArgument, string, ExportFormat> PageAndSectionFormats()
    {
        var data = new TheoryData<string, PublishFormatArgument, string, ExportFormat>();
        foreach (var id in new[] { PageId, SectionId })
        {
            data.Add(id, PublishFormatArgument.Pdf, "x.pdf", ExportFormat.Pdf);
            data.Add(id, PublishFormatArgument.Xps, "x.xps", ExportFormat.Xps);
            data.Add(id, PublishFormatArgument.Docx, "x.docx", ExportFormat.Word);
            data.Add(id, PublishFormatArgument.Mhtml, "x.mht", ExportFormat.Mhtml);
            data.Add(id, PublishFormatArgument.Html, "x.htm", ExportFormat.Html);
            if (id == PageId)
            {
                // A section's EMF is refused (the 3.13 sitting): ASectionAsEmf_IsNotSupported_BeforeCom.
                data.Add(id, PublishFormatArgument.Emf, "x.emf", ExportFormat.Emf);
            }

            data.Add(id, PublishFormatArgument.One, "x.one", ExportFormat.OneNote);
            data.Add(id, PublishFormatArgument.Onepkg, "x.onepkg", ExportFormat.OneNotePackage);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PageAndSectionFormats))]
    public async Task APageOrASection_IsPublished_InEachFormat(string objectId, PublishFormatArgument format, string path, ExportFormat sent)
    {
        var root = Ok(await Tool().Publish(objectId, path, format, Ct));

        var expected = Path.Combine(CanonicalRoot, path);
        Assert.Equal(objectId, root.GetProperty("meta").GetProperty("objectId").GetString());
        Assert.Equal(expected, root.GetProperty("meta").GetProperty("outputPath").GetString());
        Assert.Equal((objectId, expected, sent), Assert.Single(gateway.PublishCalls));
        Assert.True(File.Exists(expected));
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());

        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ASectionAsEmf_IsNotSupported_BeforeCom()
    {
        // The 3.13 sitting (2026-11-17): a 4-page section's EMF showed only its first page, so Phill had it refused.
        var error = Error(await Tool().Publish(SectionId, "x.emf", PublishFormatArgument.Emf, Ct), "NotSupported");

        Assert.Contains(SectionId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        var userAction = error.GetProperty("userAction").GetString();
        Assert.Contains("each page as EMF", userAction, StringComparison.Ordinal);
        Assert.Contains("PDF", userAction, StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(PublishFormatArgument.Mhtml, "x.mhtml")]
    [InlineData(PublishFormatArgument.Mhtml, "x.MHT")]
    [InlineData(PublishFormatArgument.Html, "x.html")]
    [InlineData(PublishFormatArgument.Docx, @"sub\x.DOCX")]
    public async Task TheOtherAcceptedExtensions_AreAccepted(PublishFormatArgument format, string path)
    {
        Ok(await Tool().Publish(PageId, path, format, Ct));

        Assert.True(File.Exists(Path.Combine(CanonicalRoot, path)));
    }

    [Theory]
    [InlineData(PublishFormatArgument.Docx, "x.pdf")]
    [InlineData(PublishFormatArgument.Pdf, "x.xps")]
    [InlineData(PublishFormatArgument.Mhtml, "x.htm")]
    [InlineData(PublishFormatArgument.Html, "x.mht")]
    [InlineData(PublishFormatArgument.One, "x.onepkg")]
    [InlineData(PublishFormatArgument.Onepkg, "x.one")]
    [InlineData(PublishFormatArgument.Emf, "x.wmf")]
    public async Task AnExtensionThatDoesntFitTheFormat_IsInvalidArgument_BeforeCom(PublishFormatArgument format, string path)
    {
        var error = Error(await Tool().Publish(PageId, path, format, Ct), "InvalidArgument");

        Assert.Contains(path, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(8)]
    [InlineData(99)]
    [InlineData(-1)]
    public async Task AFormatOutsideTheEnum_IsNotSupported_BeforeCom(int raw)
    {
        var useCase = UseCase();
        var result = await Runner().RunAsync(
            PublishTool.Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, PageId, "x.one", (ExportFormat)raw, ct),
            Ct);

        Error(result, "NotSupported");
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnHtmlExport_WhoseFilesFolderExists_IsFileExists()
    {
        Directory.CreateDirectory(Path.Combine(Root, "x_files"));

        Error(await Tool().Publish(PageId, "x.html", PublishFormatArgument.Html, Ct), "FileExists");

        Assert.Empty(gateway.PublishCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AnHtmlFilesFolderThatAppearsUnderTheLock_IsFileExists()
    {
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == SectionId && scope == HierarchyScope.Self && ++sectionReads == 2)
                {
                    Directory.CreateDirectory(Path.Combine(Root, "x_files"));
                }
            },
        };

        var error = Error(await Tool(hooked).Publish(PageId, "x.htm", PublishFormatArgument.Html, Ct), "FileExists");

        Assert.Contains("x_files", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(gateway.PublishCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ASectionExportThatNeverLands_IsTimeout_NamingTheSectionTheFormatAndThePath()
    {
        WriteSettings(publishSeconds: 1);
        gateway.PublishedBytes = null;

        var error = Error(await Tool().Publish(SectionId, "x.docx", PublishFormatArgument.Docx, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains($"Word document of section {SectionId}", message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(CanonicalRoot, "x.docx"), message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task APdfExport_IgnoresAFilesFolderBesideIt()
    {
        Directory.CreateDirectory(Path.Combine(Root, "x_files"));

        Ok(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct));
    }

    [Fact]
    public async Task APackageThatLandsLate_AndEmptyFirst_CountsOnceItIsOnDisk()
    {
        Task? late = null;
        gateway.OnPublish = (_, target, _) =>
        {
            late = Task.Run(async () =>
            {
                await Task.Delay(150);
                await File.WriteAllBytesAsync(target, []);
                await Task.Delay(150);
                await File.WriteAllBytesAsync(target, [0x4D, 0x53, 0x43, 0x46]);
            });
            return Task.CompletedTask;
        };

        Ok(await Tool().Publish(SectionId, "x.onepkg", PublishFormatArgument.Onepkg, Ct));

        await late!;
        Assert.Equal(4, new FileInfo(Path.Combine(CanonicalRoot, "x.onepkg")).Length);
    }

    [Fact]
    public async Task AProtectedSection_WithoutAReadGrant_IsReadNotGranted_AndItsAdviceSpeaksOfASection()
    {
        var error = Error(await Tool().Publish(VaultId, "x.onepkg", PublishFormatArgument.Onepkg, Ct), "ReadNotGranted");

        Assert.Contains(VaultId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(PublishUseCase.ReadFirstSectionUserAction, error.GetProperty("userAction").GetString());
        Assert.StartsWith("Exporting this section", PublishUseCase.ReadFirstSectionUserAction, StringComparison.Ordinal);
        // Fable F6: it works for a section with no pages too, through get_hierarchy of the section.
        Assert.Contains("get_hierarchy", PublishUseCase.ReadFirstSectionUserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("password", PublishUseCase.ReadFirstSectionUserAction, StringComparison.OrdinalIgnoreCase);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ALockedProtectedSection_WithoutAReadGrant_IsSectionLocked_NotReadNotGranted()
    {
        // Backlog 14 (Phill, 2026-11-19, (a)): the 3.10 sitting's reproduction, a locked protected section exported as PDF.
        var error = Error(await Tool().Publish(LockedId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SectionLocked");

        Assert.Contains(LockedId, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        // Fable F9: no grant is held, so the advice names both steps: unlock, then the grant dialog asks.
        Assert.Equal(PublishUseCase.UnlockThenGrantUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AProtectedLockedSection_WithAReadGrant_IsSectionLocked_BeforeCom()
    {
        GrantRead(LockedId, "Locked vault");

        var error = Error(await Tool().Publish(LockedId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SectionLocked");

        // With the grant held, only unlocking is left: the plain SectionLocked advice.
        Assert.NotEqual(PublishUseCase.UnlockThenGrantUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    // --- Entry 15: protected by path (AD-21) -------------------------------------------------------------------------------

    [Fact]
    public async Task APageInASectionUnderAnExportRoot_WithoutAReadGrant_IsReadNotGranted_BeforeCom()
    {
        TestSettings.SetExportRoots(Store.Path, Root, @"C:\notebooks\W");

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "ReadNotGranted");

        Assert.Contains(SectionId, error.GetProperty("message").GetString()!, StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task APageInASectionUnderAnExportRoot_WithAReadGrant_IsPublished_WithExportNotEncrypted()
    {
        TestSettings.SetExportRoots(Store.Path, Root, @"C:\notebooks\W");
        GrantRead(SectionId, "Open");

        var root = Ok(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct));

        Assert.Equal("exportNotEncrypted", Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task ANotebookPackage_HoldingAPathProtectedSection_NeedsItsReadGrant_MarkedOnesStayExempt()
    {
        // 3.15 Q3 (Phill, 2026-11-17): Open is plaintext in a package, so it needs its grant; the marked vaults keep H1.
        TestSettings.SetExportRoots(Store.Path, Root, @"C:\notebooks\W");

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "ReadNotGranted");
        Assert.Contains(SectionId, error.GetProperty("message").GetString()!, StringComparison.Ordinal);
        // Backlog 14 (F7's notebook arm): the advice speaks of the notebook's sections, not of a page.
        Assert.Equal(PublishUseCase.ReadFirstNotebookUserAction, error.GetProperty("userAction").GetString());
        Assert.Empty(gateway.PublishCalls);

        GrantRead(SectionId, "Open");
        var root = Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));
        Assert.Equal("exportNotEncrypted", Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetProperty("code").GetString());
        Assert.Single(gateway.PublishCalls);
    }

    [Fact]
    public async Task AProtectedUnlockedSection_WithAReadGrant_IsPublished_WithExportNotEncrypted_NamingTheFormat()
    {
        GrantRead(VaultId, "Vault");

        var root = Ok(await Tool().Publish(VaultId, "x.docx", PublishFormatArgument.Docx, Ct));

        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal("exportNotEncrypted", warning.GetProperty("code").GetString());
        var message = warning.GetProperty("message").GetString()!;
        Assert.Contains(VaultId, message, StringComparison.Ordinal);
        Assert.Contains("Word", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Vault\"", root.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASectionThatBecameLockedBeforeTheLock_IsSectionLocked()
    {
        GrantRead(VaultId, "Vault");
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == VaultId && scope == HierarchyScope.Self && ++sectionReads == 2)
                {
                    Section(VaultId, "Vault", "encrypted=\"true\" locked=\"true\"");
                }
            },
        };

        Error(await Tool(hooked).Publish(VaultId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SectionLocked");

        await AssertRefusedAsync();
    }

    // --- Not a page or a section, not an ID ------------------------------------------------------------------------------

    [Fact]
    public async Task ASectionGroup_IsNotSupported_WithTheSectionBySectionRecipe()
    {
        var error = Error(await Tool().Publish(GroupId, "x.pdf", PublishFormatArgument.Pdf, Ct), "NotSupported");

        Assert.Contains("section group", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("one by one", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    // --- Notebooks (story 3.7): a package only, no read grant (AD-21 Exports, H1) ------------------------------------------

    [Fact]
    public async Task ANotebook_IsPublishedAsAPackage_WithNoReadGrant_AndNoWarning_ThoughItHoldsProtectedSections()
    {
        // Notebook W holds the Vault (protected, unlocked) and a protected section in its group; no read grant is held.
        var root = Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        var expected = Path.Combine(CanonicalRoot, "w.onepkg");
        var meta = root.GetProperty("meta");
        Assert.Equal(NotebookId, meta.GetProperty("objectId").GetString());
        Assert.Equal(expected, meta.GetProperty("outputPath").GetString());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal((NotebookId, expected, ExportFormat.OneNotePackage), Assert.Single(gateway.PublishCalls));
        Assert.True(File.Exists(expected));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ANotebook_SkipsTheGrantAndLockedChecks_EvenWhenItsOwnNodeReadsAsProtectedAndLocked()
    {
        // A fixture where the section checks would fire if they ran for a notebook: its self read carries encrypted and
        // locked (HierarchyNode reads Encrypted for sections only, so this guards the Locked check and any later change
        // that reads protection on a notebook). No read grant is held.
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" lastModifiedTime=\"{Date}\" encrypted=\"true\" locked=\"true\" />");

        var root = Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.Single(gateway.PublishCalls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ANotebookHoldingALockedSection_AnywhereInItsTree_IsSectionLocked_BeforeCom(bool topLocked, bool nestedLocked)
    {
        // The 3.7 sitting (Phill, 2026-11-17): packing a notebook with a locked section raises a modal dialog in OneNote
        // that blocks the call, so a locked section anywhere, inside a section group too, refuses the package up front.
        NotebookSections(topLocked, nestedLocked);

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "SectionLocked");

        var message = error.GetProperty("message").GetString()!;
        Assert.Contains(NotebookId, message, StringComparison.Ordinal);
        Assert.Contains(topLocked ? LockedId : NestedLockedId, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Locked vault", error.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("unlock it, or export the other sections one by one", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookWhoseSectionLocksBeforeTheLock_IsSectionLocked_AndNothingIsPublished()
    {
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == NotebookId && scope == HierarchyScope.Sections && ++sectionReads == 2)
                {
                    NotebookSections(topLocked: false, nestedLocked: true);
                }
            },
        };

        Error(await Tool(hooked).Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "SectionLocked");

        Assert.Equal(2, sectionReads);
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(true, false, "false")]
    [InlineData(false, true, "false")]
    [InlineData(false, true, "0")]
    public async Task ANotebookHoldingASectionNotFullyDownloaded_AnywhereInItsTree_IsNotSupported_BeforeCom(bool top, bool nested, string value)
    {
        // The 3.7 sitting S3 (Phill, 2026-11-17): a section with areAllPagesAvailable="false" raised OneNote's pack dialog,
        // and answering Yes writes the package without those pages, so it is refused up front. The flag marks a page stub
        // added from another computer that never synced (the backlog 10 sitting), so the advice is backlog 11's.
        NotebookSections(topLocked: false, nestedLocked: false, topNotDownloaded: top ? value : null, nestedNotDownloaded: nested ? value : null);

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "NotSupported");

        var message = error.GetProperty("message").GetString()!;
        Assert.Contains(NotebookId, message, StringComparison.Ordinal);
        Assert.Contains(top ? SectionId : NestedLockedId, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Locked vault", error.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"Open\"", error.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("hasn't synced from the computer that added it", message, StringComparison.Ordinal);
        Assert.DoesNotContain("downloaded to this PC", message, StringComparison.Ordinal);
        Assert.Equal(PublishUseCase.NotebookNotDownloadedUserAction, error.GetProperty("userAction").GetString());
        Assert.Contains("delete its placeholder page", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("so they download", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookWithAllPagesAvailableTrue_IsPublished()
    {
        NotebookSections(topLocked: false, nestedLocked: false, topNotDownloaded: "true", nestedNotDownloaded: "true");

        Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        Assert.Single(gateway.PublishCalls);
    }

    [Fact]
    public async Task ANotebookWhoseSectionStopsBeingAvailableBeforeTheLock_IsNotSupported_AndNothingIsPublished()
    {
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == NotebookId && scope == HierarchyScope.Sections && ++sectionReads == 2)
                {
                    NotebookSections(topLocked: false, nestedLocked: false, nestedNotDownloaded: "false");
                }
            },
        };

        Error(await Tool(hooked).Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "NotSupported");

        Assert.Equal(2, sectionReads);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnEmptyNotebook_IsNotSupported_BeforeCom_NamingOnlyItsId()
    {
        // Backlog 65 (run 012): packing a notebook with nothing to pack raised OneNote's modal "can't be saved as .onepkg"
        // dialog, so the call timed out and later writes hit 0x80042030. Refused before COM (Phill, 2026-12-04, Q1, Q2).
        NotebookSectionsXml(string.Empty);

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "NotSupported");

        var message = error.GetProperty("message").GetString()!;
        Assert.Contains(NotebookId, message, StringComparison.Ordinal);
        Assert.Contains("no section outside its recycle bin", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"W\"", error.GetRawText(), StringComparison.Ordinal);
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal(PublishUseCase.NotebookNothingToPackUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData("isInRecycleBin=\"true\"", true)]
    [InlineData("isDeletedPages=\"true\"", true)]
    [InlineData("", true)]
    [InlineData("isInRecycleBin=\"true\"", false)]
    public async Task ANotebookWithSectionsOnlyInItsRecycleBin_IsNotSupported_BeforeCom(string flag, bool inBinGroup)
    {
        // Q1: only a section outside the recycle bin counts. The bin group is skipped whatever its sections carry, and a
        // section flagged isInRecycleBin or isDeletedPages counts as in the bin wherever it sits.
        var section = $"<one:Section name=\"Gone\" ID=\"{SectionId}\" path=\"{NotebookPath}\\OneNote_RecycleBin\\Gone.one\" {flag} />";
        NotebookSectionsXml(inBinGroup
            ? $"<one:SectionGroup name=\"OneNote_RecycleBin\" ID=\"{BinId}\" path=\"{NotebookPath}\\OneNote_RecycleBin\" isRecycleBin=\"true\">{section}</one:SectionGroup>"
            : section);

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "NotSupported");

        Assert.Equal(PublishUseCase.NotebookNothingToPackUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookWithOneEmptyLiveSection_IsPublished()
    {
        // Q1: an empty live section counts as packable; a recycle bin beside it changes nothing.
        NotebookSectionsXml(
            $"<one:Section name=\"Open\" ID=\"{SectionId}\" path=\"{NotebookPath}\\Open.one\" />"
            + $"<one:SectionGroup name=\"OneNote_RecycleBin\" ID=\"{BinId}\" path=\"{NotebookPath}\\OneNote_RecycleBin\" isRecycleBin=\"true\" />");

        Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        Assert.Single(gateway.PublishCalls);
    }

    [Fact]
    public async Task ANotebookWhoseOnlyLiveSectionIsInASectionGroup_IsPublished()
    {
        // Q1: sections at any depth count, inside section groups too.
        NotebookSectionsXml(
            $"<one:SectionGroup name=\"Group\" ID=\"{GroupId}\" path=\"{NotebookPath}\\Group\">"
            + $"<one:SectionGroup name=\"Inner\" ID=\"{InnerGroupId}\" path=\"{NotebookPath}\\Group\\Inner\">"
            + $"<one:Section name=\"Deep\" ID=\"{SectionId}\" path=\"{NotebookPath}\\Group\\Inner\\Deep.one\" />"
            + "</one:SectionGroup></one:SectionGroup>");

        Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        Assert.Single(gateway.PublishCalls);
    }

    [Fact]
    public async Task ANotebookEmptiedBeforeTheLock_IsNotSupported_AndNothingIsPublished()
    {
        var sectionReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == NotebookId && scope == HierarchyScope.Sections && ++sectionReads == 2)
                {
                    NotebookSectionsXml(string.Empty);
                }
            },
        };

        var error = Error(await Tool(hooked).Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "NotSupported");

        Assert.Equal(2, sectionReads);
        Assert.Equal(PublishUseCase.NotebookNothingToPackUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Theory]
    [InlineData(PublishFormatArgument.Pdf, "w.pdf")]
    [InlineData(PublishFormatArgument.Xps, "w.xps")]
    [InlineData(PublishFormatArgument.Docx, "w.docx")]
    [InlineData(PublishFormatArgument.Mhtml, "w.mht")]
    [InlineData(PublishFormatArgument.Html, "w.html")]
    [InlineData(PublishFormatArgument.Emf, "w.emf")]
    [InlineData(PublishFormatArgument.One, "w.one")]
    public async Task ANotebook_InAnyOtherFormat_IsNotSupported_BeforeCom_AskingForAPackage(PublishFormatArgument format, string path)
    {
        var error = Error(await Tool().Publish(NotebookId, path, format, Ct), "NotSupported");

        Assert.Contains($"Notebook {NotebookId}", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("onepkg", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebook_WithTheDefaultFormat_IsNotSupported_AskingForAPackage()
    {
        var error = Error(await Tool().Publish(NotebookId, "w.pdf", cancellationToken: Ct), "NotSupported");

        Assert.Contains("onepkg", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookPackage_WithAnExtensionThatDoesntFit_IsInvalidArgument_BeforeCom()
    {
        Error(await Tool().Publish(NotebookId, "w.pdf", PublishFormatArgument.Onepkg, Ct), "InvalidArgument");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookPackage_OverAnExistingFile_IsFileExists_AndTheFileIsUntouched()
    {
        Directory.CreateDirectory(Root);
        var existing = Path.Combine(Root, "w.onepkg");
        File.WriteAllBytes(existing, [1, 2, 3]);

        Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "FileExists");

        Assert.Empty(gateway.PublishCalls);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(existing));
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task ANotebookClosedBeforeTheLock_IsObjectNotFound_AndNothingIsPublished()
    {
        var notebookReads = 0;
        var hooked = new HookedGateway(gateway)
        {
            BeforeHierarchy = (id, scope) =>
            {
                if (id == NotebookId && scope == HierarchyScope.Self && ++notebookReads == 2)
                {
                    gateway.Hierarchies.Remove((NotebookId, HierarchyScope.Self));
                }
            },
        };

        Error(await Tool(hooked).Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "ObjectNotFound");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ANotebookPackageThatLandsLate_AndEmptyFirst_CountsOnceItIsOnDisk()
    {
        Task? late = null;
        gateway.OnPublish = (_, target, _) =>
        {
            late = Task.Run(async () =>
            {
                await Task.Delay(150);
                await File.WriteAllBytesAsync(target, []);
                await Task.Delay(150);
                await File.WriteAllBytesAsync(target, [0x4D, 0x53, 0x43, 0x46]);
            });
            return Task.CompletedTask;
        };

        Ok(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct));

        await late!;
        Assert.Equal(4, new FileInfo(Path.Combine(CanonicalRoot, "w.onepkg")).Length);
    }

    [Fact]
    public async Task ANotebookPackageThatNeverLands_IsTimeout_OutcomeUnknown_NamingTheNotebookAndThePath()
    {
        WriteSettings(publishSeconds: 1);
        gateway.PublishedBytes = null;

        var error = Error(await Tool().Publish(NotebookId, "w.onepkg", PublishFormatArgument.Onepkg, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains($"OneNote package of notebook {NotebookId}", message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(CanonicalRoot, "w.onepkg"), message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnEmptyObjectId_IsInvalidArgument()
    {
        Error(await Tool().Publish(string.Empty, "x.pdf", PublishFormatArgument.Pdf, Ct), "InvalidArgument");

        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AnInvalidSettingsFile_IsSettingsInvalid_AndNothingIsWritten()
    {
        File.WriteAllText(Store.Path, "{ not json");

        Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "SettingsInvalid");

        await AssertRefusedAsync();
    }

    // --- Step 7: the landing wait and COM failures ----------------------------------------------------------------------

    [Fact]
    public async Task AFileThatNeverLands_IsTimeout_OutcomeUnknown_NamingThePath()
    {
        WriteSettings(publishSeconds: 1);
        gateway.PublishedBytes = null;

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains("never appeared", message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(gateway.PublishCalls);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task AFileStillOpenForWriting_IsTimeout_OutcomeUnknown_NamingThePath()
    {
        WriteSettings(publishSeconds: 1);
        FileStream? held = null;
        gateway.OnPublish = async (_, target, ct) =>
        {
            held = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
            await held.WriteAsync(new byte[] { 0x25, 0x50, 0x44, 0x46 }, ct);
            await held.FlushAsync(ct);
        };

        try
        {
            var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "Timeout");

            Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
            var message = error.GetProperty("message").GetString()!;
            Assert.Contains("still open", message, StringComparison.Ordinal);
            Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            held?.Dispose();
        }
    }

    [Fact]
    public async Task APublishThatFails_KeepsItsMappedCode_AndNamesThePath()
    {
        gateway.PublishFailure = new OneNoteException(ErrorCode.FileExists, "Publish failed: hrFileAlreadyExists (0x8004201A).", unchecked((int)0x8004201A));

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "FileExists");

        Assert.Equal("0x8004201A", error.GetProperty("hresult").GetString());
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task APublishHungBehindAModalBox_IsModalDialogOpen_OutcomeUnknown_KeepingTheBoxAdvice_NamingThePath()
    {
        gateway.PublishFailure = HungBox.Write("Publish");

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "ModalDialogOpen");

        HungBox.AssertWriteEnvelope(error);
        Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task APublishThatTimesOutInCom_IsOutcomeUnknown_NamingThePath()
    {
        gateway.PublishFailure = new OneNoteException(ErrorCode.Timeout, "Publish timed out.");

        var error = Error(await Tool().Publish(PageId, "x.pdf", PublishFormatArgument.Pdf, Ct), "Timeout");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.Contains(Path.Combine(CanonicalRoot, "x.pdf"), error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    // --- Helpers --------------------------------------------------------------------------------------------------------

    private void WriteSettings(int? publishSeconds = null, string? extraRoot = null)
    {
        var settings = new Dictionary<string, object>
        {
            ["schemaVersion"] = 1,
            ["exportRoots"] = extraRoot is null ? new[] { Root } : new[] { Root, extraRoot },
        };
        if (publishSeconds is { } seconds)
        {
            settings["timeouts"] = new Dictionary<string, object> { ["publishSeconds"] = seconds };
        }

        File.WriteAllText(temp.Combine("settings.json"), JsonSerializer.Serialize(settings));
    }

    private void Self(string id, string xml) => gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    /// <summary>
    /// W's sections-scope read: Open, the Vault (protected, unlocked), optionally Locked vault (locked), and Group holding
    /// a protected section that is optionally locked.
    /// </summary>
    private void NotebookSections(bool topLocked, bool nestedLocked, string? topNotDownloaded = null, string? nestedNotDownloaded = null)
    {
        var openAvailable = topNotDownloaded is null ? string.Empty : $" areAllPagesAvailable=\"{topNotDownloaded}\"";
        var innerAvailable = nestedNotDownloaded is null ? string.Empty : $" areAllPagesAvailable=\"{nestedNotDownloaded}\"";
        var locked = topLocked
            ? $"<one:Section name=\"Locked vault\" ID=\"{LockedId}\" path=\"{NotebookPath}\\Locked vault.one\" encrypted=\"true\" locked=\"true\" />"
            : string.Empty;
        var nested = nestedLocked ? " locked=\"true\"" : string.Empty;
        gateway.Hierarchies[(NotebookId, HierarchyScope.Sections)] = "<?xml version=\"1.0\"?>\n"
            + $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\">"
            + $"<one:Section name=\"Open\" ID=\"{SectionId}\" path=\"{NotebookPath}\\Open.one\"{openAvailable} />"
            + $"<one:Section name=\"Vault\" ID=\"{VaultId}\" path=\"{NotebookPath}\\Vault.one\" encrypted=\"true\" />"
            + locked
            + $"<one:SectionGroup name=\"Group\" ID=\"{GroupId}\" path=\"{NotebookPath}\\Group\">"
            + $"<one:Section name=\"Locked vault\" ID=\"{NestedLockedId}\" path=\"{NotebookPath}\\Group\\Inner.one\" encrypted=\"true\"{nested}{innerAvailable} />"
            + "</one:SectionGroup></one:Notebook>";
    }

    /// <summary>W's sections-scope read with <paramref name="inner"/> as everything inside the notebook (backlog 65).</summary>
    private void NotebookSectionsXml(string inner) =>
        gateway.Hierarchies[(NotebookId, HierarchyScope.Sections)] = "<?xml version=\"1.0\"?>\n"
            + $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\">{inner}</one:Notebook>";

    private void Section(string id, string name, string extra) =>
        Self(id, $"<one:Section {Ns} name=\"{name}\" ID=\"{id}\" path=\"{NotebookPath}\\{name}.one\" lastModifiedTime=\"{Date}\" {extra} />");

    private void GrantRead(string sectionId, string name) =>
        new SettingsWriter(Store, clock).SaveReadGrant(new ProtectedSectionGrant(
            GrantKeys.SectionKey($@"{NotebookPath}\{name}.one"),
            name,
            GrantKeys.NotebookKey(NotebookPath),
            sectionId,
            clock.GetUtcNow(),
            GrantedVia.Cli));

    private PublishUseCase UseCase(IOneNoteGateway? over = null, ReadAccess? readAccess = null, bool guard = false)
    {
        var used = over ?? gateway;
        return new PublishUseCase(
            used,
            readAccess ?? NewReadAccess(used),
            Store.Read,
            new WritePipeline(writeLock, used, null, Store.Read, TimeProvider.System, oneDrive: guard ? () => OneDriveFolders.None : null),
            TimeProvider.System,
            TimeSpan.FromMilliseconds(10));
    }

    private ReadAccess NewReadAccess(IOneNoteGateway used) => new(used, Store.Read, new SettingsWriter(Store, clock), clock);

    private static ToolRunner Runner() => new(NullLogger<ToolRunner>.Instance);

    private PublishTool Tool(IOneNoteGateway? over = null) => new(Runner(), UseCase(over));

    /// <summary>A drive letter nothing is mounted on (so it is neither the root's drive nor a network drive).</summary>
    private static char UnusedDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).Reverse().First(c => !used.Contains(c));
    }

    private static void Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    private async Task AssertRefusedAsync()
    {
        Assert.Empty(gateway.PublishCalls);
        Assert.False(Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories).Any());
        await AssertLockFreeAsync();
    }

    private async Task AssertLockFreeAsync()
    {
        using var probe = await writeLock.AcquireAsync("free?", TimeSpan.FromMilliseconds(2000), Ct);
    }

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

    /// <summary>The fake gateway, with a hook before each <c>GetHierarchy</c>; <c>Publish</c> goes through to it.</summary>
    private sealed class HookedGateway(FakeGateway inner) : IOneNoteGateway
    {
        public Action<string, HierarchyScope>? BeforeHierarchy { get; init; }

        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct)
        {
            BeforeHierarchy?.Invoke(startNodeId, scope);
            return inner.GetHierarchyAsync(startNodeId, scope, ct);
        }

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => inner.GetHierarchyParentAsync(objectId, ct);

        public Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct) => inner.GetPageContentAsync(pageId, pageInfo, ct);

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

        public Task PublishAsync(string objectId, string targetPath, ExportFormat format, CancellationToken ct) => inner.PublishAsync(objectId, targetPath, format, ct);

        public Task WaitForAbandonedWritesAsync(CancellationToken ct) => inner.WaitForAbandonedWritesAsync(ct);
    }
}
