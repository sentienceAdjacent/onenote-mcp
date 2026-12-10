using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Core.Settings;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// #337 (Phill, 2026-12-10), superseding entry 15 Q1: an export folder protects only loose OneNote copies (a <c>.one</c> or
/// <c>.onepkg</c> whose folder holds no <c>.onetoc2</c>), never a notebook, so it has no guard; and entry 15 Q2's
/// invalid-settings fallback (this run's last valid roots keep protecting; at startup the default root and the backups
/// folder do, with a warning).
/// </summary>
public sealed class ExportRootGuardTests
{
    // --- The loose-copy rule --------------------------------------------------------------------------------------------

    private static Protection Rule(params string[] notebookFolders) =>
        new([], exportRoots: [@"C:\exports"], holdsNotebookToc: f => notebookFolders.Contains(f, StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData(@"C:\exports\Vault.one")]
    [InlineData(@"C:\exports\sub\Trip.ONE")]
    [InlineData(@"C:\exports\Trip.onepkg")]
    public void ALooseCopyUnderAnExportFolder_IsProtected(string path) => Assert.True(Rule().UnderRoot(path));

    [Fact]
    public void ANotebookUnderAnExportFolder_IsNeverProtected_NorItsSections()
    {
        var rule = Rule(@"C:\exports\Work");

        Assert.False(rule.UnderRoot(@"C:\exports\Work"));
        Assert.False(rule.UnderRoot(@"C:\exports\Work\Notes.one"));
        Assert.True(rule.UnderRoot(@"C:\exports\Loose.one"));
    }

    [Theory]
    [InlineData(@"C:\exports\x.pdf")]
    [InlineData(@"C:\exports\Work")]
    [InlineData(@"C:\exports2\Vault.one")]
    [InlineData(@"C:\elsewhere\Vault.one")]
    public void OtherFilesFoldersAndPlaces_AreNotProtectedByTheExportFolder(string path) => Assert.False(Rule().UnderRoot(path));

    [Fact]
    public void ANotebookTocDroppedBesideAnExportedCopy_UnprotectsIt_AnAcceptedGapLikeMovingItOut()
    {
        // #337 (Phill, 2026-12-10, point 7): decided not to refuse; moving or renaming the copy out does the same.
        Assert.True(Rule().UnderRoot(@"C:\exports\Vault.one"));
        Assert.False(Rule(@"C:\exports").UnderRoot(@"C:\exports\Vault.one"));
    }

    [Fact]
    public void TheFullRoots_StillProtectEverythingUnderThem()
    {
        var rule = new Protection([@"C:\backups"], exportRoots: [@"C:\exports"], holdsNotebookToc: _ => true);

        Assert.True(rule.UnderRoot(@"C:\backups\Notebook\S.one"));
        Assert.True(rule.UnderRoot(@"C:\backups\Notebook"));
    }

    // --- Through the tools ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANotebookKeptInAnExportFolder_IsNotProtected_InASectionGroupToo_ButALooseCopyThereIs()
    {
        // Real folders: the notebook's .onetoc2 is at its top only; a section group's subfolder and the recycle bin hold none.
        using var temp = new TempDirectory();
        var exports = Directory.CreateDirectory(temp.Combine("exports")).FullName;
        var notebook = Directory.CreateDirectory(Path.Combine(exports, "Work")).FullName;
        File.WriteAllText(Path.Combine(notebook, "Open Notebook.onetoc2"), string.Empty);
        Directory.CreateDirectory(Path.Combine(notebook, "Group"));
        Directory.CreateDirectory(Path.Combine(notebook, "OneNote_RecycleBin"));
        TestSettings.SetExportRoots(temp.Combine("settings.json"), exports);
        var store = new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal"));
        var access = new ReadAccess(new FakeGateway(), store.Read, writer: null, TimeProvider.System);

        var protection = await access.ProtectionAsync(TestContext.Current.CancellationToken);

        Assert.Empty(protection.Warnings);
        Assert.False(protection.UnderRoot(notebook));
        Assert.False(protection.UnderRoot(Path.Combine(notebook, "Notes.one")));
        Assert.False(protection.UnderRoot(Path.Combine(notebook, "Group", "Inner.one")));
        Assert.False(protection.UnderRoot(Path.Combine(notebook, "OneNote_RecycleBin", "Deleted.one")));
        Assert.True(protection.UnderRoot(Path.Combine(exports, "Trip.one")));
        Assert.True(protection.UnderRoot(Path.Combine(exports, "sub", "Trip.onepkg")));
    }

    [Fact]
    public async Task InvalidSettings_AfterAValidRead_TheLastValidRootsStillProtect()
    {
        using var h = new VaultHarness(byPath: true);
        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);

        File.WriteAllText(h.SettingsPath, "{ not json");

        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task InvalidSettings_AtStartup_ProtectsTheDefaultsOnly_AndWarns()
    {
        using var h = new VaultHarness(byPath: true, prime: false);
        File.WriteAllText(h.SettingsPath, "{ not json");

        // C:\vaults isn't the default root, so with no valid read this run the vault isn't protected by path; the read
        // says the protection rule is running on the defaults.
        var root = Grants.Ok(await h.PageContent(V.VaultPageId));
        Assert.Contains(ToolWarnings.SettingsInvalid, Grants.WarningCodes(root));
    }
}
