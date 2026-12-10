using System.Text.Json;
using System.Xml.Linq;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Xml;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 1.20's I/O matrix (AD-21): every read tool over a notebook with password-protected sections, through the real
/// runner, use cases, access check, settings writer and result store. The protected text never leaves the server
/// without a grant, and no tool can make one. Entry 15 runs the same matrix with the vaults protected by their path
/// under an export root instead of by the <c>encrypted</c> marker (<see cref="ProtectedByPathToolTests"/>).
/// </summary>
public abstract class ProtectedSectionToolTestsBase
{
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    /// <summary>True: the vaults are protected by path (entry 15); false: by the marker (story 1.20).</summary>
    protected abstract bool ByPath { get; }

    /// <summary>The harness in this class's mode. A locked vault exists only with a password, so path mode skips it.</summary>
    private protected VaultHarness Harness(bool locked = false, int inlineMaxChars = 100_000)
    {
        Assert.SkipWhen(locked && ByPath, "A locked section is always password-protected; path mode has none.");
        return new VaultHarness(locked, inlineMaxChars, ByPath);
    }

    /// <summary>Writes <paramref name="json"/> as settings.json; in path mode a valid object keeps the vaults' export root.</summary>
    private protected void WriteSettings(VaultHarness h, string json)
    {
        File.WriteAllText(h.SettingsPath, json);
        if (!ByPath)
        {
            return;
        }

        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject)
            {
                TestSettings.SetExportRoots(h.SettingsPath, V.VaultsFolder);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON: written as it is, as the test meant (an unreadable file).
        }
    }

    /// <summary>No read grant was stored: no settings file at all in marker mode, none in the file in path mode.</summary>
    private protected void AssertNothingSaved(VaultHarness h)
    {
        if (ByPath)
        {
            Assert.Empty(h.Settings.Read().ProtectedSections);
        }
        else
        {
            Assert.False(File.Exists(h.SettingsPath));
        }
    }

    // --- Target read, no grant ------------------------------------------------------------------------------------

    [Fact]
    public async Task PageContent_NoGrant_NoElicitation_IsReadNotGranted_AndThePageIsNeverRead()
    {
        using var h = Harness();

        var error = Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);

        Assert.Contains("can't show the grant dialog", error.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task Binary_NoGrant_IsReadNotGranted_AndTheBinaryIsNeverRead()
    {
        using var h = Harness();

        Grants.NotGranted(await h.Binary(V.VaultPageId), V.VaultId);
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task LockedVault_NoGrant_IsReadNotGranted_NotSectionLocked_TheCheckRunsFirst()
    {
        using var h = Harness(locked: true);

        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task OpenSectionPage_NeedsNoGrant_AndNeverAsks()
    {
        using var h = Harness();
        var prompt = new FakePrompt();

        var root = Grants.Ok(await h.PageContent(V.OpenPageId, prompt));

        Assert.Contains("Open text", Grants.Xml(root), StringComparison.Ordinal);
        Assert.Empty(prompt.Questions);
    }

    // --- Dialog -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Dialog_Once_ReturnsThePage_SavesNothing_CoversTheSectionForTheWindow_ThenAsksAgain()
    {
        using var h = Harness();
        var prompt = new FakePrompt(FakePrompt.Accept("  vault ", ReadGrantLifetime.Once), new GrantPromptResult(GrantPromptStatus.Declined));

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, prompt));
        Assert.Contains(V.Secret, Grants.Xml(root), StringComparison.Ordinal);
        AssertNothingSaved(h);

        // The question names the section and its notebook, for the user, and the window (default 5 minutes).
        var question = Assert.Single(prompt.Questions);
        Assert.Equal((V.VaultId, V.VaultName, "Notebook A", 5), (question.SectionId, question.SectionName, question.NotebookName, question.OnceMinutes));
        Assert.Empty(question.SectionGroups);

        // Inside the window: another page of the section, with no dialog.
        h.Clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        Grants.Ok(await h.PageContent(V.VaultPage2Id, prompt));
        Assert.Single(prompt.Questions);

        // After it: asked again (declined here).
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        Grants.NotGranted(await h.PageContent(V.VaultPageId, prompt), V.VaultId);
        Assert.Equal(2, prompt.Questions.Count);
    }

    [Fact]
    public async Task Dialog_ASectionNameChangedByCleaning_IsShownCleaned_AndAllowedWithOneClick()
    {
        // Follow-up to 5.6: section names are model-writable, so the dialog shows them cleaned. One click: nothing is typed.
        using var h = Harness();
        h.Gateway.NameVault("Vault＂ in the notebook “Work”‮");
        const string shown = "Vault' in the notebook 'Work'";
        var prompt = new FakePrompt(FakePrompt.Accept(" vault' IN the notebook 'work' ", ReadGrantLifetime.Once));

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, prompt));

        Assert.Contains(V.Secret, Grants.Xml(root), StringComparison.Ordinal);
        var question = Assert.Single(prompt.Questions);
        Assert.Equal((shown, "Notebook A"), (question.SectionName, question.NotebookName));
    }

    [Fact]
    public async Task Dialog_Allow_NeedsNoTypedName()
    {
        // One click (Phill, Inbox, 2026-12-06): Allow with no text at all grants, keyed by the section's path.
        using var h = Harness();

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(new GrantPromptResult(GrantPromptStatus.Accepted, Lifetime: ReadGrantLifetime.Once))));

        Assert.Contains(V.Secret, Grants.Xml(root), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnceWindow_CoversBroadReadsOfThatSectionOnly()
    {
        using var h = Harness();
        Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once))));

        var hierarchy = Grants.Ok(await h.Hierarchy(V.NotebookId, HierarchyScope.Pages));
        Assert.Equal(2, SectionOf(XDocument.Parse(Grants.Xml(hierarchy)), V.VaultId)!.Elements(One + "Page").Count());
        Assert.Equal([V.GroupVaultId], Grants.Withheld(hierarchy));

        var search = Grants.Ok(await h.FindPages("SECRET", V.NotebookId));
        Assert.Equal([V.VaultPageId, V.VaultPage2Id], XDocument.Parse(Grants.Xml(search)).Descendants(One + "Page").Select(p => (string)p.Attribute("ID")!));
        Assert.Equal([V.GroupVaultId], Grants.Withheld(search));

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(Grants.Ok(await h.Hierarchy(V.NotebookId, HierarchyScope.Pages))));
    }

    [Fact]
    public async Task OnceWindow_FollowsReadGrantsOnceMinutes()
    {
        using var h = Harness();
        WriteSettings(h, """{"schemaVersion": 1, "readGrants": {"onceMinutes": 1}}""");
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once));

        Grants.Ok(await h.PageContent(V.VaultPageId, prompt));
        Assert.Equal(1, Assert.Single(prompt.Questions).OnceMinutes);

        h.Clock.Advance(TimeSpan.FromSeconds(59));
        Grants.Ok(await h.PageContent(V.VaultPageId, prompt));
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        Grants.NotGranted(await h.PageContent(V.VaultPageId, prompt), V.VaultId);
    }

    [Fact]
    public async Task FindPages_NeverCachesProtectedPages_EvenUnderAGrant()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);
        var cache = PageTextCache.WithDefaults();

        Grants.Ok(await h.FindPages("SECRET", V.NotebookId, cache));
        var firstReads = h.Gateway.ContentCalls.Count(c => c.Contains("{SV}", StringComparison.Ordinal));
        Grants.Ok(await h.FindPages("SECRET", V.NotebookId, cache));

        // Only the open page is cached; the Vault's pages are read again on every search.
        Assert.Equal(1, cache.Count);
        Assert.Equal(2, firstReads);
        Assert.Equal(4, h.Gateway.ContentCalls.Count(c => c.Contains("{SV}", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Dialog_InASectionGroup_NamesTheGroup()
    {
        using var h = Harness();
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once));

        Grants.Ok(await h.PageContent(V.GroupVaultPageId, prompt));

        Assert.Equal(["Group"], Assert.Single(prompt.Questions).SectionGroups);
    }

    public static TheoryData<GrantPromptResult, string> NoGrantAnswers() => new()
    {
        { new GrantPromptResult(GrantPromptStatus.Declined), "declined" },
        { new GrantPromptResult(GrantPromptStatus.Cancelled), "cancelled" },
        { GrantPromptResult.Unsupported, "can't show" },
        { FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Hours, 0), "hours" },
        { FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Hours, 169), "hours" },
    };

    [Theory]
    [MemberData(nameof(NoGrantAnswers))]
    public async Task Dialog_DeclineCancelMismatchOrBadHours_IsReadNotGranted_AndSavesNothing(GrantPromptResult answer, string why)
    {
        using var h = Harness();

        var error = Grants.NotGranted(await h.PageContent(V.VaultPageId, new FakePrompt(answer)), V.VaultId);

        Assert.Contains(why, error.GetProperty("message").GetString()!, StringComparison.Ordinal);
        AssertNothingSaved(h);
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task Dialog_Hours_IsSavedWithItsExpiry_LaterCallsPass_UntilItExpires()
    {
        using var h = Harness();
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Hours, 2));

        Grants.Ok(await h.PageContent(V.VaultPageId, prompt));
        var grant = Assert.Single(h.Settings.Read().ProtectedSections.Values);
        Assert.Equal((GrantKeys.SectionKey(V.VaultPath), V.VaultId, GrantedVia.Elicitation, V.NotebookPath), (grant.Key, grant.IdAtGrant, grant.GrantedVia, grant.NotebookKey));
        Assert.Equal(h.Clock.GetUtcNow().AddHours(2), grant.ExpiresAt);

        // Without any dialog now.
        h.Clock.Advance(TimeSpan.FromMinutes(119));
        Grants.Ok(await h.PageContent(V.VaultPage2Id));
        Grants.Ok(await h.Hierarchy(V.VaultId, HierarchyScope.Pages));

        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
        Assert.Single(prompt.Questions);
    }

    [Fact]
    public async Task Dialog_UntilRevoked_IsSaved_AndARevokeWithholdsAgain()
    {
        using var h = Harness();

        Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.UntilRevoked))));
        Assert.Null(Assert.Single(h.Settings.Read().ProtectedSections.Values).ExpiresAt);
        Grants.Ok(await h.PageContent(V.VaultPageId));

        Assert.Equal(1, h.Writer.RevokeReadGrant(GrantKeys.SectionKey(V.VaultPath).ToUpperInvariant()));

        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
    }

    [Theory]
    [InlineData("""{"schemaVersion": 1, "results": {"ttlMinutes": 0}}""")]
    [InlineData("""{"schemaVersion": 2}""")]
    public async Task Dialog_SettingsInvalidOrNewer_GrantNotSaved_WorksLikeOnce(string settings)
    {
        using var h = Harness();
        WriteSettings(h, settings);
        var written = File.ReadAllText(h.SettingsPath);
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.UntilRevoked), FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Hours, 8));

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, prompt));

        Assert.Contains(V.Secret, Grants.Xml(root), StringComparison.Ordinal);
        Assert.Equal([ToolWarnings.GrantNotSaved], Grants.WarningCodes(root));
        Assert.Equal(written, File.ReadAllText(h.SettingsPath));

        // Not saved, so a once window: covered without a dialog until it ends, then asked again.
        Grants.Ok(await h.PageContent(V.VaultPage2Id, prompt));
        Assert.Single(prompt.Questions);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        Grants.Ok(await h.PageContent(V.VaultPageId, prompt));
        Assert.Equal(2, prompt.Questions.Count);
    }

    [Fact]
    public async Task StoredGrants_InAnInvalidFile_CountAsAbsent()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);
        var json = File.ReadAllText(h.SettingsPath);
        WriteSettings(h, json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"allowSilentActivation\": 3", StringComparison.Ordinal));

        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
    }

    [Fact]
    public async Task RenamedOrMovedSection_TheOldGrantNoLongerMatches_AndItAsksAgain()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);
        Grants.Ok(await h.PageContent(V.VaultPageId));

        h.Gateway.MoveVault(V.VaultsFolder + @"\Renamed.one");
        var prompt = new FakePrompt();

        Grants.NotGranted(await h.PageContent(V.VaultPageId, prompt), V.VaultId);
        Assert.Single(prompt.Questions);
    }

    [Fact]
    public async Task GrantKey_IgnoresCaseAndATrailingSeparator()
    {
        using var h = Harness();
        h.Grant(V.VaultPath.ToUpperInvariant() + "\\", V.VaultId);

        Grants.Ok(await h.PageContent(V.VaultPageId));
    }

    [Fact]
    public async Task AGrantForOneVault_DoesNotCoverTheOtherVaultWithTheSameName()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        Grants.Ok(await h.PageContent(V.VaultPageId));
        Grants.NotGranted(await h.PageContent(V.GroupVaultPageId), V.GroupVaultId);
    }

    // --- get_hierarchy -----------------------------------------------------------------------------------------

    [Fact]
    public async Task BroadHierarchy_KeepsTheSections_RemovesTheirPages_ListsThemWithheld_WithOneWarningForAll()
    {
        using var h = Harness();
        var prompt = new FakePrompt();

        var root = Grants.Ok(await h.Hierarchy(V.NotebookId, HierarchyScope.Pages, prompt));

        var xml = XDocument.Parse(Grants.Xml(root));
        Assert.NotNull(SectionOf(xml, V.VaultId));
        Assert.Empty(SectionOf(xml, V.VaultId)!.Elements(One + "Page"));
        Assert.Empty(SectionOf(xml, V.GroupVaultId)!.Elements(One + "Page"));
        Assert.Single(SectionOf(xml, V.OpenSectionId)!.Elements(One + "Page"));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([ToolWarnings.ReadNotGranted], Grants.WarningCodes(root));
        Assert.All(root.GetProperty("warnings").EnumerateArray(), w => Assert.Contains("OneNoteMcp grant --read-section", w.GetProperty("userAction").GetString()!, StringComparison.Ordinal));
        Assert.DoesNotContain("Vault page", Grants.Xml(root), StringComparison.Ordinal);
        Assert.Empty(prompt.Questions);

        // Every other byte is OneNote's (AD-4): only the withheld page spans are gone.
        var raw = await h.Gateway.GetHierarchyAsync(V.NotebookId, HierarchyScope.Pages, TestContext.Current.CancellationToken);
        Assert.Equal(SearchResultFilter.RemovePagesInSections(raw, new HashSet<string> { V.VaultId, V.GroupVaultId }).Xml, Grants.Xml(root));
    }

    [Fact]
    public async Task BroadHierarchy_FromTheRoot_WithOneGrant_KeepsThatSectionsPages()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        var root = Grants.Ok(await h.Hierarchy(string.Empty, HierarchyScope.Pages));

        var xml = XDocument.Parse(Grants.Xml(root));
        Assert.Equal(2, SectionOf(xml, V.VaultId)!.Elements(One + "Page").Count());
        Assert.Equal([V.GroupVaultId], Grants.Withheld(root));
    }

    [Theory]
    [InlineData(HierarchyScope.Notebooks)]
    [InlineData(HierarchyScope.Sections)]
    [InlineData(HierarchyScope.Children)]
    [InlineData(HierarchyScope.Self)]
    public async Task BroadHierarchy_AboveThePages_WithholdsNothing(HierarchyScope scope)
    {
        using var h = Harness();

        var root = Grants.Ok(await h.Hierarchy(V.NotebookId, scope));

        Assert.Empty(Grants.Withheld(root));
        Assert.Empty(Grants.WarningCodes(root));
    }

    [Theory]
    [InlineData(HierarchyScope.Self)]
    [InlineData(HierarchyScope.Notebooks)]
    [InlineData(HierarchyScope.Sections)]
    public async Task VaultItself_AtAScopeWithNoPages_IsAllowed(HierarchyScope scope)
    {
        using var h = Harness();

        var root = Grants.Ok(await h.Hierarchy(V.VaultId, scope, new FakePrompt()));

        Assert.Equal(ByPath ? null : "true", (string?)XDocument.Parse(Grants.Xml(root)).Root!.Attribute("encrypted"));
        Assert.Empty(Grants.WarningCodes(root));
    }

    [Theory]
    [InlineData(HierarchyScope.Children)]
    [InlineData(HierarchyScope.Pages)]
    public async Task VaultItself_AtChildrenOrPages_IsTargetScoped(HierarchyScope scope)
    {
        using var h = Harness();

        Grants.NotGranted(await h.Hierarchy(V.VaultId, scope), V.VaultId);

        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once));
        var root = Grants.Ok(await h.Hierarchy(V.VaultId, scope, prompt));
        Assert.Contains("Vault page one", Grants.Xml(root), StringComparison.Ordinal);
        Assert.Single(prompt.Questions);
    }

    [Fact]
    public async Task HierarchyOfAVaultPage_IsTargetScoped()
    {
        using var h = Harness();

        Grants.NotGranted(await h.Hierarchy(V.VaultPageId, HierarchyScope.Self), V.VaultId);
    }

    [Fact]
    public async Task LockedVault_BroadHierarchy_WithholdsIt_AndStillWarnsLocked()
    {
        using var h = Harness(locked: true);

        var root = Grants.Ok(await h.Hierarchy(V.NotebookId, HierarchyScope.Pages));

        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([ToolWarnings.ReadNotGranted, ToolWarnings.SectionLocked, ToolWarnings.SectionLocked], Grants.WarningCodes(root));
    }

    // --- Allowed and target-scoped scalar tools --------------------------------------------------------------------

    [Fact]
    public async Task ParentAndLinks_OnTheVaultItself_AreAllowed()
    {
        using var h = Harness();

        Assert.Equal(V.NotebookId, Grants.Ok(await h.Parent(V.VaultId)).GetProperty("meta").GetProperty("parentId").GetString());
        Grants.Ok(await h.Link(V.VaultId));
        Grants.Ok(await h.WebLink(V.VaultId));
        Grants.Ok(await h.Link(V.NotebookId));
        Grants.Ok(await h.Parent(V.NotebookId));
    }

    [Fact]
    public async Task ParentAndLinks_OnAVaultPage_AreReadNotGranted_AndTheLinkIsNeverAskedFor()
    {
        using var h = Harness();

        Grants.NotGranted(await h.Parent(V.VaultPageId), V.VaultId);
        Grants.NotGranted(await h.Link(V.VaultPageId), V.VaultId);
        Grants.NotGranted(await h.WebLink(V.VaultPageId), V.VaultId);
        Assert.DoesNotContain(h.Gateway.Calls, c => c.StartsWith("GetHyperlinkToObject", StringComparison.Ordinal) || c.StartsWith("GetWebHyperlinkToObject", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParentAndLinks_OnAVaultPage_WithAGrant_Pass()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        Assert.Equal(V.VaultId, Grants.Ok(await h.Parent(V.VaultPageId)).GetProperty("meta").GetProperty("parentId").GetString());
        Grants.Ok(await h.Link(V.VaultPageId));
    }

    // --- Search -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FindPages_DropsVaultCandidates_BeforeReadingOrCaching_NeverInFiltered()
    {
        using var h = Harness();
        var cache = PageTextCache.WithDefaults();

        // "SECRET" is in every vault page's text: a leak would show as a match.
        var root = Grants.Ok(await h.FindPages("SECRET", V.NotebookId, cache));

        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page"));
        // With no page left, every section and group under the notebook is cut, withheld ones included (#310).
        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Root!.Elements());
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([ToolWarnings.ReadNotGranted], Grants.WarningCodes(root));
        var filtered = root.GetProperty("meta").GetProperty("filtered").EnumerateArray().Select(f => f.GetProperty("pageId").GetString()).ToList();
        Assert.Equal([V.OpenPageId, V.DeletedPageId], filtered);
        Assert.Equal(0, root.GetProperty("meta").GetProperty("snippets").GetArrayLength()); // #323: withheld pages get none
        Assert.DoesNotContain(h.Gateway.ContentCalls, c => c.Contains("{SV", StringComparison.Ordinal));
        Assert.Equal(1, cache.Count);

        // The scope is read at sections level, before the search.
        var scope = h.Gateway.Calls.IndexOf($"GetHierarchy:{V.NotebookId}:{HierarchyScope.Sections}");
        Assert.True(scope >= 0 && scope < h.Gateway.Calls.IndexOf($"FindPages:{V.NotebookId}"));
    }

    [Fact]
    public async Task FindPages_TitleOnly_WithholdsVaultPages_AsTheFullSearchDoes_NoReads()
    {
        using var h = Harness();

        // Every vault page's title holds "vault page": a leak would show as a match (#321).
        var root = Grants.Ok(await h.FindPages("VAULT page", V.NotebookId, titleOnly: true));

        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page"));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([ToolWarnings.ReadNotGranted], Grants.WarningCodes(root));
        var filtered = root.GetProperty("meta").GetProperty("filtered").EnumerateArray().Select(f => f.GetProperty("pageId").GetString()).ToList();
        Assert.Equal([V.OpenPageId, V.DeletedPageId], filtered);
        Assert.Empty(h.Gateway.ContentCalls);
        Assert.DoesNotContain(h.Gateway.Calls, c => c.StartsWith("FindPages:", StringComparison.Ordinal));
        Assert.Contains($"GetHierarchy:{V.NotebookId}:{HierarchyScope.Pages}", h.Gateway.Calls);
    }

    [Fact]
    public async Task FindPages_TitleOnly_WithAGrant_MatchesThatSectionsTitles()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        var root = Grants.Ok(await h.FindPages("vault page", string.Empty, titleOnly: true));

        Assert.Equal([V.VaultPageId, V.VaultPage2Id], XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page").Select(p => (string)p.Attribute("ID")!));
        Assert.Equal([V.GroupVaultId], Grants.Withheld(root));
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task FindPages_ListsEveryProtectedSectionInScope_WhetherOrNotItHadAHit()
    {
        using var h = Harness();

        var root = Grants.Ok(await h.FindPages("Open text", V.NotebookId));

        var xml = XDocument.Parse(Grants.Xml(root));
        Assert.Equal([V.OpenPageId], xml.Descendants(One + "Page").Select(p => (string)p.Attribute("ID")!));
        // The withheld sections' elements are cut, holding no listed page; their IDs stay in meta.withheld (#310).
        Assert.Null(SectionOf(xml, V.VaultId));
        Assert.Null(SectionOf(xml, V.GroupVaultId));
        Assert.Equal([V.OpenSectionId], xml.Descendants(One + "Section").Select(s => (string)s.Attribute("ID")!));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([ToolWarnings.ReadNotGranted], Grants.WarningCodes(root));
    }

    [Fact]
    public async Task FindPages_WithAGrant_SearchesThatSection()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        var root = Grants.Ok(await h.FindPages("SECRET", string.Empty));

        Assert.Equal([V.VaultPageId, V.VaultPage2Id], XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page").Select(p => (string)p.Attribute("ID")!));
        Assert.Equal([V.GroupVaultId], Grants.Withheld(root));

        // #323: read and matched under the grant, but a protected page never gets a snippet.
        Assert.Equal(0, root.GetProperty("meta").GetProperty("snippets").GetArrayLength());
        Assert.DoesNotContain("SECRET", root.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindPages_FromTheVaultItself_WithholdsEverything()
    {
        using var h = Harness();

        var root = Grants.Ok(await h.FindPages("SECRET", V.VaultId));

        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page"));
        Assert.Equal([V.VaultId], Grants.Withheld(root));
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task FindPages_FromTheVaultItself_SearchXmlWithoutTheSectionWrapper_StillWithholdsEverything()
    {
        using var h = Harness();
        h.Gateway.SearchXml =
            "<?xml version=\"1.0\"?>\n<one:Notebooks xmlns:one=\"" + OneNoteXml.Namespace2013 + "\">"
            + "<one:Page ID=\"" + V.VaultPageId + "\" name=\"Vault page one\" lastModifiedTime=\"2026-11-07T00:00:00.000Z\" />"
            + "<one:Page ID=\"" + V.VaultPage2Id + "\" name=\"Vault page two\" lastModifiedTime=\"2026-11-07T00:00:00.000Z\" /></one:Notebooks>";

        var root = Grants.Ok(await h.FindPages("SECRET", V.VaultId));

        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page"));
        Assert.Equal([V.VaultId], Grants.Withheld(root));
        Assert.Empty(root.GetProperty("meta").GetProperty("filtered").EnumerateArray());
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task FindPages_APageOutsideAnySectionWrapper_IsWithheld_WhenTheScopeWithholdsASection()
    {
        // Fail closed: the protected page's section can't be told from the XML, and the scope has a withheld Vault.
        using var h = Harness();
        h.Gateway.SearchXml =
            "<?xml version=\"1.0\"?>\n<one:Notebook xmlns:one=\"" + OneNoteXml.Namespace2013 + "\" ID=\"" + V.NotebookId + "\" name=\"Notebook A\">"
            + "<one:Section ID=\"" + V.OpenSectionId + "\" name=\"Open\"><one:Page ID=\"" + V.OpenPageId + "\" name=\"Open page\" lastModifiedTime=\"2026-11-07T00:00:00.000Z\" /></one:Section>"
            + "<one:Page ID=\"" + V.VaultPageId + "\" name=\"Vault page one\" lastModifiedTime=\"2026-11-07T00:00:00.000Z\" /></one:Notebook>";

        var root = Grants.Ok(await h.FindPages("SECRET", V.NotebookId));

        Assert.Empty(XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page"));
        Assert.DoesNotContain(V.VaultPageId, root.GetProperty("meta").GetProperty("filtered").EnumerateArray().Select(f => f.GetProperty("pageId").GetString()));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.DoesNotContain(h.Gateway.ContentCalls, c => c.Contains("{SV", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dialog_SectionWithNoPath_IsReadNotGranted_WithoutAsking_AndSavesNothing()
    {
        Assert.SkipWhen(ByPath, "A section with no path can't be protected by its path.");
        using var h = Harness();
        h.Gateway.MoveVault(string.Empty);
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.UntilRevoked));

        var error = Grants.NotGranted(await h.PageContent(V.VaultPageId, prompt), V.VaultId);

        Assert.Contains("no path", error.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.Empty(prompt.Questions);
        AssertNothingSaved(h);
    }

    [Fact]
    public async Task FindMeta_DropsVaultCandidates_NeverInFiltered()
    {
        using var h = Harness();

        var root = Grants.Ok(await h.FindMeta(V.NotebookId));

        Assert.Equal([V.OpenPageId], XDocument.Parse(Grants.Xml(root)).Descendants(One + "Page").Select(p => (string)p.Attribute("ID")!));
        Assert.Equal([V.VaultId, V.GroupVaultId], Grants.Withheld(root));
        Assert.Equal([V.DeletedPageId], root.GetProperty("meta").GetProperty("filtered").EnumerateArray().Select(f => f.GetProperty("pageId").GetString()));
    }

    [Fact]
    public async Task OpenNotebookWithNoProtectedSection_HasNoWithheldField()
    {
        using var h = Harness();

        var root = Grants.Ok(await h.FindPages("Open", V.OpenSectionId));

        Assert.False(root.GetProperty("meta").TryGetProperty("withheld", out _));
    }

    // --- read_result -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadResult_UnderAOnceGrant_ServesParts_UntilTtlAfterTheOriginalCall_ReadsDontExtendIt()
    {
        using var h = Harness(inlineMaxChars: 20_000);
        h.Gateway.PageXml[V.VaultPageId] = BigXml.Page(outlines: 30, oes: 10);

        var index = Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once))));
        var id = Envelope.ResultId(index);

        h.Clock.Advance(TimeSpan.FromMinutes(20));
        Grants.Ok(await h.Read(id, @ref: "{O0}{1}{B0}"));

        // A read at 20 minutes would extend a normal entry to 50; a once entry still ends at 30.
        h.Clock.Advance(TimeSpan.FromMinutes(10));
        var error = Envelope.Error(await h.Read(id, @ref: "{O1}{1}{B0}"));
        Assert.Equal("ResultExpired", error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ReadResult_PartFromAResultMadeUnderALapsedGrant_IsReadNotGranted_WithNoDialog()
    {
        using var h = Harness(inlineMaxChars: 20_000);
        h.Gateway.PageXml[V.VaultPageId] = BigXml.Page(outlines: 30, oes: 10);
        h.Grant(V.VaultPath, V.VaultId, h.Clock.GetUtcNow().AddHours(1));

        var id = Envelope.ResultId(Grants.Ok(await h.PageContent(V.VaultPageId)));
        Grants.Ok(await h.Read(id, @ref: "{O0}{1}{B0}"));

        // Reads every 20 minutes keep the entry alive (30-minute TTL) past the grant's hour.
        h.Clock.Advance(TimeSpan.FromMinutes(20));
        Grants.Ok(await h.Read(id, @ref: "{O0}{1}{B0}"));
        h.Clock.Advance(TimeSpan.FromMinutes(20));
        Grants.Ok(await h.Read(id, @ref: "{O0}{1}{B0}"));
        h.Clock.Advance(TimeSpan.FromMinutes(21));
        Grants.Lapsed(await h.Read(id, @ref: "{O0}{1}{B0}"), V.VaultId);
        Grants.Lapsed(await h.Read(id, expand: "/"), V.VaultId);
    }

    [Fact]
    public async Task ReadResult_AfterARevoke_IsReadNotGranted_Retryable_AndServedAgainOnceTheUserGrantsAgain()
    {
        using var h = Harness(inlineMaxChars: 20_000);
        h.Gateway.PageXml[V.VaultPageId] = BigXml.Page(outlines: 30, oes: 10);
        h.Grant(V.VaultPath, V.VaultId);

        var id = Envelope.ResultId(Grants.Ok(await h.PageContent(V.VaultPageId)));
        h.Writer.RevokeReadGrant(GrantKeys.SectionKey(V.VaultPath));

        // A revoked untilRevoked grant holds again after a new grant, so the refusal keeps the table's retryable: true.
        Grants.Lapsed(await h.Read(id, @ref: "/", offset: 0), V.VaultId, retryable: true);
        h.Grant(V.VaultPath, V.VaultId);
        Grants.Ok(await h.Read(id, @ref: "/", offset: 0));
    }

    [Fact]
    public void ResultGrantCheck_ABroadResult_RefusesOnlyPartsThatOverlapTheLapsedSection()
    {
        // A pages-scope hierarchy with one granted protected section: once revoked, the open section's part is still served.
        var xml = BigXml.Hierarchy(sections: 3, pages: 2);
        var tree = ElementSpans.Hierarchy(xml);
        var entry = new StoredResult(
            "r1",
            ResultKind.HierarchyXml,
            tree,
            null,
            ToolSuccess.WithXml(xml, new ToolMeta("c")),
            new int[tree.Nodes.Count],
            new ResultGrants([new ResultGrant("k", "{S1}{1}{B0}", ReadGrantLifetime.UntilRevoked, null, WholeResult: false)]));
        var check = new ResultGrantCheck(ReadAccess_NoSettings, TimeProvider.System);

        var open = tree.Find("{S0}{1}{B0}")!;
        var protectedSection = tree.Find("{S1}{1}{B0}")!;
        check.Check(entry, open.Start, open.End);
        var ex = Assert.Throws<OneNoteException>(() => { check.Check(entry, protectedSection.Start, protectedSection.End); });
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.Throws<OneNoteException>(() => { check.Check(entry, 0, xml.Length); });
    }

    // --- Bug 1.22: a stored broad result after its grant ends (R1, R3) -----------------------------------------------

    /// <summary>
    /// Every read_result part of a stored search result: <c>expand /</c>, <c>ref /</c> (whole and by offset), <c>ref</c>
    /// and <c>expand</c> of each child of the root, and a <c>run</c> over the root's children when it has any. Without
    /// <paramref name="offsets"/>, no offset read: at these tests' tiny threshold an offset part has no room for any body.
    /// </summary>
    private static IEnumerable<Func<Task<ModelContextProtocol.Protocol.CallToolResult>>> EveryPart(VaultHarness h, string id, bool offsets = true)
    {
        var children = h.Store.Get(id).Entry.Tree.Root.Children;
        yield return () => h.Read(id, expand: "/");
        yield return () => h.Read(id, @ref: "/");
        if (offsets)
        {
            yield return () => h.Read(id, @ref: "/", offset: 0);
        }

        foreach (var child in children)
        {
            var childRef = child.Ref;
            yield return () => h.Read(id, @ref: childRef);
            yield return () => h.Read(id, expand: childRef);
        }

        if (children.Count > 0)
        {
            var (first, last) = (children[0].Ref, children[^1].Ref);
            yield return () => h.Read(id, run: [first, last]);
        }
    }

    /// <summary>A find_pages at <paramref name="start"/> under a Vault grant, stored (a low inline threshold): its resultId.</summary>
    private static async Task<string> StoredVaultSearch(VaultHarness h, string start)
    {
        var id = Envelope.ResultId(Grants.Ok(await h.FindPages("Vault page", start)));
        Assert.Contains(V.VaultPageId, h.Store.Get(id).Entry.Body, StringComparison.Ordinal);
        return id;
    }

    [Fact]
    public async Task ReadResult_SearchStartedAtTheVault_AfterARevoke_EveryPartIsLapsed()
    {
        using var h = Harness(inlineMaxChars: 200);
        h.Grant(V.VaultPath, V.VaultId);
        var id = await StoredVaultSearch(h, V.VaultId);

        h.Writer.RevokeReadGrant(GrantKeys.SectionKey(V.VaultPath));

        foreach (var part in EveryPart(h, id))
        {
            Grants.Lapsed(await part(), V.VaultId, retryable: true);
        }
    }

    [Fact]
    public async Task ReadResult_SearchStartedAtAVaultPage_AfterItsHoursGrantExpires_EveryPartIsLapsed()
    {
        using var h = Harness(inlineMaxChars: 200);
        h.Grant(V.VaultPath, V.VaultId, h.Clock.GetUtcNow().AddHours(1));
        var id = await StoredVaultSearch(h, V.VaultPageId);

        // Reads every 20 minutes keep the entry alive (30-minute TTL) past the grant's hour.
        for (var i = 0; i < 3; i++)
        {
            Grants.Ok(await h.Read(id, expand: "/"));
            h.Clock.Advance(TimeSpan.FromMinutes(20));
        }

        foreach (var part in EveryPart(h, id))
        {
            Grants.Lapsed(await part(), V.VaultId);
        }
    }

    [Fact]
    public async Task ReadResult_SearchStartedAtTheVaultOrAVaultPage_WhileTheGrantHolds_EveryPartIsServed()
    {
        using var h = Harness(inlineMaxChars: 200);
        h.Grant(V.VaultPath, V.VaultId);
        var sectionSearch = await StoredVaultSearch(h, V.VaultId);
        var pageSearch = await StoredVaultSearch(h, V.VaultPageId);

        foreach (var part in EveryPart(h, sectionSearch, offsets: false).Concat(EveryPart(h, pageSearch, offsets: false)))
        {
            Grants.Ok(await part());
        }
    }

    [Fact]
    public async Task ReadResult_SearchAtTheNotebook_AfterARevoke_RefusesOnlyPartsOverlappingTheVault()
    {
        using var h = Harness(inlineMaxChars: 200);
        h.Grant(V.VaultPath, V.VaultId);
        var id = Envelope.ResultId(Grants.Ok(await h.FindPages("page", V.NotebookId)));

        h.Writer.RevokeReadGrant(GrantKeys.SectionKey(V.VaultPath));

        Grants.Ok(await h.Read(id, @ref: V.OpenSectionId));
        Grants.Ok(await h.Read(id, expand: V.OpenSectionId));
        Grants.Lapsed(await h.Read(id, @ref: V.VaultId), V.VaultId, retryable: true);
        Grants.Lapsed(await h.Read(id, @ref: V.VaultPageId), V.VaultId, retryable: true);
        Grants.Lapsed(await h.Read(id, expand: "/"), V.VaultId, retryable: true);
        Grants.Lapsed(await h.Read(id, run: [V.OpenSectionId, V.VaultId]), V.VaultId, retryable: true);
    }

    [Fact]
    public void ResultGrantCheck_ABroadResultStoredWithoutAnIndex_RefusesEveryPart_OnceItsGrantLapses()
    {
        // XML that couldn't be indexed is stored as one span, / (AD-20): the section's place in it can't be told.
        var xml = BigXml.Hierarchy(sections: 3, pages: 2);
        var entry = StoredHierarchy(ElementSpans.Text(xml), xml, "{S1}{1}{B0}");
        var check = new ResultGrantCheck(ReadAccess_NoSettings, TimeProvider.System);

        var ex = Assert.Throws<OneNoteException>(() => { check.Check(entry, 0, xml.Length); });
        Assert.Equal(ErrorCode.ReadNotGranted, ex.Code);
        Assert.True(ToolErrors.From(ex, OperationClass.Read).Retryable); // untilRevoked: holds again after a new grant
        Assert.Throws<OneNoteException>(() => { check.Check(entry, 0, 1); });
        Assert.Throws<OneNoteException>(() => { check.Check(entry, xml.Length - 1, xml.Length); });
    }

    [Fact]
    public void ResultGrantCheck_ABroadResultWithoutTheGrantedSection_RefusesEveryPart_OnceItsGrantLapses()
    {
        // Fail closed (AD-21): a lapsed grant whose section has no element in the result can't be placed in it.
        var xml = BigXml.Hierarchy(sections: 3, pages: 2);
        var tree = ElementSpans.Hierarchy(xml);
        var entry = StoredHierarchy(tree, xml, "{ABSENT}{1}{B0}");
        var check = new ResultGrantCheck(ReadAccess_NoSettings, TimeProvider.System);

        var open = tree.Find("{S0}{1}{B0}")!;
        Assert.Throws<OneNoteException>(() => { check.Check(entry, open.Start, open.End); });
        Assert.Throws<OneNoteException>(() => { check.Check(entry, 0, xml.Length); });
    }

    [Fact]
    public void ResultGrantCheck_ABroadResultStoredWithoutAnIndex_IsServed_WhileItsGrantHolds()
    {
        using var temp = new TempDirectory();
        var store = new SettingsStore(temp.Combine("settings.json"));
        new SettingsWriter(store, TimeProvider.System).SaveReadGrant(
            new ProtectedSectionGrant(GrantKeys.SectionKey(V.VaultPath), V.VaultName, V.NotebookPath, "{S1}{1}{B0}", DateTimeOffset.UtcNow, GrantedVia.Cli, null));
        var xml = BigXml.Hierarchy(sections: 3, pages: 2);
        var entry = StoredHierarchy(ElementSpans.Text(xml), xml, "{S1}{1}{B0}", GrantKeys.SectionKey(V.VaultPath));

        new ResultGrantCheck(store.Read, TimeProvider.System).Check(entry, 0, xml.Length);
    }

    private static StoredResult StoredHierarchy(SpanTree tree, string xml, string grantedSectionId, string sectionKey = "k") => new(
        "r1",
        ResultKind.HierarchyXml,
        tree,
        null,
        ToolSuccess.WithXml(xml, new ToolMeta("c")),
        new int[tree.Nodes.Count],
        new ResultGrants([new ResultGrant(sectionKey, grantedSectionId, ReadGrantLifetime.UntilRevoked, null, WholeResult: false)]));

    // --- Bug 1.22: protected page text leaves the search cache (R5) --------------------------------------------------

    private static readonly DateTimeOffset VaultModified = DateTimeOffset.Parse("2026-11-07T00:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A cache holding text for both Vault pages and the open page, as if read before the Vault was protected.</summary>
    private static PageTextCache CacheWithVaultText()
    {
        var cache = PageTextCache.WithDefaults();
        var max = cache.Settings.CacheMaxBytes;
        cache.Set(V.VaultPageId, VaultModified, V.Secret, max);
        cache.Set(V.VaultPage2Id, VaultModified, V.Secret, max);
        cache.Set(V.OpenPageId, VaultModified, "Open text", max);
        return cache;
    }

    public static TheoryData<bool, string> ProtectedCacheCases() => new()
    {
        { false, "SECRET" },
        { false, "Vault page" },
        { true, "SECRET" },
        // Every term in the page's name: kept without a read or a cache lookup, but still evicted.
        { true, "Vault page" },
    };

    [Theory]
    [MemberData(nameof(ProtectedCacheCases))]
    public async Task FindPages_EvictsCachedTextOfAPageNowInAProtectedSection_WithheldOrGranted(bool granted, string query)
    {
        using var h = Harness();
        if (granted)
        {
            h.Grant(V.VaultPath, V.VaultId);
        }

        var cache = CacheWithVaultText();

        Grants.Ok(await h.FindPages(query, V.NotebookId, cache));

        Assert.False(cache.TryGet(V.VaultPageId, VaultModified, out _));
        Assert.False(cache.TryGet(V.VaultPage2Id, VaultModified, out _));
        Assert.True(cache.TryGet(V.OpenPageId, VaultModified, out _));
    }

    // --- list_grants -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ListGrants_ShowsStoredGrants_WithStatus()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId, h.Clock.GetUtcNow().AddHours(1));
        h.Grant(V.GroupVaultPath, V.GroupVaultId);
        h.Grant(@"C:\gone\Closed.one", "{X}{1}{B0}");

        var root = Grants.Ok(await h.ListGrants());
        var grants = root.GetProperty("meta").GetProperty("grants").EnumerateArray().ToList();
        Assert.Equal(3, grants.Count);
        Assert.All(grants, g => Assert.Equal("readSection", g.GetProperty("kind").GetString()));
        var byKey = grants.ToDictionary(g => g.GetProperty("key").GetString()!, g => g, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("active", byKey[V.VaultPath].GetProperty("status").GetString());
        Assert.Equal("hours", byKey[V.VaultPath].GetProperty("lifetime").GetString());
        Assert.Equal("untilRevoked", byKey[V.GroupVaultPath].GetProperty("lifetime").GetString());
        Assert.Equal("sectionNotOpen", byKey[@"C:\gone\Closed.one"].GetProperty("status").GetString());

        h.Clock.Advance(TimeSpan.FromHours(1));
        var later = Grants.Ok(await h.ListGrants()).GetProperty("meta").GetProperty("grants").EnumerateArray();
        Assert.Contains(later, g => g.GetProperty("status").GetString() == "expired");
    }

    [Fact]
    public async Task ListGrants_ShowsALiveOnceGrant_UntilItsWindowEnds()
    {
        using var h = Harness();
        var granted = h.Clock.GetUtcNow();
        Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once))));

        var grant = Assert.Single(Grants.Ok(await h.ListGrants()).GetProperty("meta").GetProperty("grants").EnumerateArray());
        Assert.Equal(
            ("readSection", V.VaultPath, "once", "elicitation", "active", V.VaultId),
            (grant.GetProperty("kind").GetString(), grant.GetProperty("key").GetString(), grant.GetProperty("lifetime").GetString(), grant.GetProperty("grantedVia").GetString(), grant.GetProperty("status").GetString(), grant.GetProperty("idAtGrant").GetString()));
        Assert.Equal(SettingsWriter.Format(granted.AddMinutes(5)), grant.GetProperty("expiresAt").GetString());

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, Grants.Ok(await h.ListGrants()).GetProperty("meta").GetProperty("grants").GetArrayLength());
    }

    [Fact]
    public async Task ListGrants_NoGrants_MakesNoComCall()
    {
        using var h = Harness();

        var root = Grants.Ok(await h.ListGrants());

        Assert.Equal(0, root.GetProperty("meta").GetProperty("grants").GetArrayLength());
        Assert.Empty(h.Gateway.Calls);
    }

    [Fact]
    public async Task ListGrants_InvalidSettings_StillLists_WithOneSettingsInvalidWarning()
    {
        using var h = Harness();
        WriteSettings(h, "{ not json");

        var root = Grants.Ok(await h.ListGrants());

        Assert.Equal(0, root.GetProperty("meta").GetProperty("grants").GetArrayLength());
        Assert.Equal([ToolWarnings.SettingsInvalid], Grants.WarningCodes(root));
    }

    [Fact]
    public async Task ListGrants_KeysDifferingOnlyInCase_ListsBoth_SaysTheyCountAsAbsent_AndHowToRevoke()
    {
        using var h = Harness();
        var entry = """{"name": "Vault", "notebookKey": "", "idAtGrant": "i", "grantedAt": "2026-11-06T12:00:00Z", "grantedVia": "cli"}""";
        WriteSettings(h, """{"schemaVersion": 1, "protectedSections": {""" + System.Text.Json.JsonSerializer.Serialize(V.VaultPath) + ": " + entry + ", " + System.Text.Json.JsonSerializer.Serialize(V.VaultPath.ToUpperInvariant()) + ": " + entry + "}}");

        var root = Grants.Ok(await h.ListGrants());

        Assert.Equal(2, root.GetProperty("meta").GetProperty("grants").GetArrayLength());
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.SettingsInvalid, warning.GetProperty("code").GetString());
        Assert.Contains("grant --revoke --read-section", warning.GetProperty("userAction").GetString()!, StringComparison.Ordinal);

        // They still count as absent for reads.
        Grants.NotGranted(await h.PageContent(V.VaultPageId), V.VaultId);
    }

    // --- Files on a protected page (backlog 42) -----------------------------------------------------------------------

    private const string FileOnPage = "<one:InsertedFile pathCache=\"C:\\t\\OneNote\\copy.bin\" pathSource=\"C:\\files\\secret-plan.txt\" preferredName=\"secret-plan.txt\" />";
    private const string RecordingOnPage = "<one:MediaFile pathCache=\"C:\\t\\copy.bin\" pathSource=\"C:\\files\\secret-plan.wma\" preferredName=\"secret-plan.wma\" />";
    private const string ImageOnPage = "<one:Image format=\"png\"><one:CallbackID callbackID=\"{CB}\" /></one:Image>";

    /// <summary>A page holding <paramref name="objects"/>, each in an OE of its own or directly on the page.</summary>
    private static string PageWith(string pageId, bool nested, params string[] objects) =>
        $"<one:Page xmlns:one=\"{OneNoteXml.Namespace2013}\" ID=\"{pageId}\" name=\"P\" lastModifiedTime=\"2026-11-07T00:00:00.000Z\">"
        + (nested
            ? "<one:Outline objectID=\"{O}{1}{B0}\"><one:OEChildren><one:OE objectID=\"{E}{1}{B0}\"><one:OEChildren>" + string.Concat(objects.Select((o, n) => $"<one:OE objectID=\"{{E{n}}}{{1}}{{B0}}\">{o}</one:OE>")) + "</one:OEChildren></one:OE></one:OEChildren></one:Outline>"
            : string.Concat(objects))
        + "</one:Page>";

    [Theory]
    [InlineData(FileOnPage, true)]
    [InlineData(FileOnPage, false)]
    [InlineData(RecordingOnPage, true)]
    [InlineData(RecordingOnPage, false)]
    public async Task PageContent_OfAProtectedPageWithAFile_WarnsOnEveryRead_WithNoPathOrName(string file, bool nested)
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);
        h.Gateway.PageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested, file, file);

        for (var read = 0; read < 2; read++)
        {
            var root = Grants.Ok(await h.PageContent(V.VaultPageId));

            // Never blocked: the page comes back whole.
            Assert.Equal(h.Gateway.PageXml[V.VaultPageId], Grants.Xml(root));
            var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
            Assert.Equal(ToolWarnings.FileCopyMayRemain, warning.GetProperty("code").GetString());
            Assert.Contains(V.VaultPageId, warning.GetProperty("message").GetString()!, StringComparison.Ordinal);
            Assert.Equal(GetPageContentUseCase.FileCopyUserAction, warning.GetProperty("userAction").GetString());
            Assert.DoesNotContain("secret-plan", warning.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(".bin", warning.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("\\", warning.GetProperty("message").GetString()!, StringComparison.Ordinal);
            Assert.DoesNotContain(V.VaultName, warning.GetRawText(), StringComparison.Ordinal);
        }

        // One OneNote read per call: the check makes none of its own.
        Assert.Equal(2, h.Gateway.ContentCalls.Count());
    }

    [Fact]
    public async Task PageContent_OfAProtectedPageWithoutFiles_DoesntWarnOfACopy()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);

        Assert.Empty(Grants.WarningCodes(Grants.Ok(await h.PageContent(V.VaultPageId))));
        h.Gateway.PageXml[V.VaultPage2Id] = PageWith(V.VaultPage2Id, nested: true, ImageOnPage);
        Assert.Empty(Grants.WarningCodes(Grants.Ok(await h.PageContent(V.VaultPage2Id))));
    }

    [Fact]
    public async Task PageContent_OfAPlainPageWithFiles_DoesntWarnOfACopy()
    {
        using var h = Harness();
        h.Gateway.PageXml[V.OpenPageId] = PageWith(V.OpenPageId, nested: true, FileOnPage, RecordingOnPage);

        Assert.Empty(Grants.WarningCodes(Grants.Ok(await h.PageContent(V.OpenPageId))));
    }

    [Fact]
    public async Task PageContent_OfAProtectedPageWithAFile_WithoutAGrant_IsRefusedUnread_WithNothingAboutTheFile()
    {
        using var h = Harness();
        h.Gateway.PageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested: true, FileOnPage);

        var result = await h.PageContent(V.VaultPageId);

        Grants.NotGranted(result, V.VaultId);
        Assert.Empty(h.Gateway.ContentCalls);
        Assert.DoesNotContain(ToolWarnings.FileCopyMayRemain, result.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ReadGrantLifetime.Once)]
    [InlineData(ReadGrantLifetime.Hours)]
    [InlineData(ReadGrantLifetime.UntilRevoked)]
    public async Task PageContent_OfAProtectedPageWithAFile_WarnsUnderEveryLifetime_FromTheDialogOn(ReadGrantLifetime lifetime)
    {
        using var h = Harness();
        h.Gateway.PageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested: true, FileOnPage);
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, lifetime, lifetime == ReadGrantLifetime.Hours ? 1 : null));

        Assert.Equal([ToolWarnings.FileCopyMayRemain], Grants.WarningCodes(Grants.Ok(await h.PageContent(V.VaultPageId, prompt))));
        Assert.Equal([ToolWarnings.FileCopyMayRemain], Grants.WarningCodes(Grants.Ok(await h.PageContent(V.VaultPageId, prompt))));
        Assert.Single(prompt.Questions);
    }

    [Fact]
    public async Task PageContent_WithBinary_WarnsOfACopy_AfterTheGrantsWarnings_BeforeBinaryUnavailable()
    {
        using var h = Harness();
        WriteSettings(h, "{ not json");
        h.Gateway.PageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested: true, FileOnPage, ImageOnPage);

        // The piBinaryData read shows neither the image nor the file: the check is on the piBasic read.
        h.Gateway.BinaryPageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested: true);
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.UntilRevoked));

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, prompt, includeBinary: true));

        Assert.Equal([ToolWarnings.GrantNotSaved, ToolWarnings.FileCopyMayRemain, ToolWarnings.BinaryUnavailable], Grants.WarningCodes(root));
    }

    [Fact]
    public async Task PageContent_TooLargeForOneResult_WarnsOfACopyOnTheFirstIndex_NotOnAPart()
    {
        using var h = Harness(inlineMaxChars: 20_000);
        h.Grant(V.VaultPath, V.VaultId);
        h.Gateway.PageXml[V.VaultPageId] = BigXml.Page(outlines: 30, oes: 10).Replace("</one:Page>", FileOnPage + "</one:Page>", StringComparison.Ordinal);

        var index = Grants.Ok(await h.PageContent(V.VaultPageId));
        var part = Grants.Ok(await h.Read(Envelope.ResultId(index), @ref: "{O0}{1}{B0}"));

        Assert.Equal([ToolWarnings.FileCopyMayRemain], Grants.WarningCodes(index));
        Assert.Empty(Grants.WarningCodes(part));
    }

    [Fact]
    public async Task OtherReadsOfAProtectedPageWithAFile_DontWarnOfACopy()
    {
        using var h = Harness();
        h.Grant(V.VaultPath, V.VaultId);
        h.Gateway.PageXml[V.VaultPageId] = PageWith(V.VaultPageId, nested: true, FileOnPage);

        Assert.DoesNotContain(ToolWarnings.FileCopyMayRemain, Grants.WarningCodes(Grants.Ok(await h.FindPages("nowhere", V.VaultId))));
        Assert.Contains($"GetPageContent:{V.VaultPageId}", h.Gateway.Calls);
        Assert.DoesNotContain(ToolWarnings.FileCopyMayRemain, Grants.WarningCodes(Grants.Ok(await h.Binary(V.VaultPageId))));
    }

    // --- list_protected_pages (backlog 38) ----------------------------------------------------------------------------

    [Fact]
    public async Task ListProtectedPages_WithoutAGrant_ListsEachPagesIdAndDateOnly_SortedById_NeverAsking()
    {
        using var h = Harness();
        var prompt = new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once));

        var root = Grants.Ok(await h.ListProtectedPages(V.VaultId, prompt));

        Assert.Equal([(V.VaultPageId, "2026-11-07T00:00:00.000Z"), (V.VaultPage2Id, "2026-11-07T00:00:00.000Z")], PageDates(root));
        Assert.All(root.GetProperty("meta").GetProperty("pageDates").EnumerateArray(), p => Assert.Equal(["pageId", "lastModifiedTime"], p.EnumerateObject().Select(o => o.Name)));
        Assert.Empty(Grants.WarningCodes(root));
        Assert.Empty(prompt.Order);
        Assert.Empty(h.Gateway.ContentCalls);
        Assert.Equal([$"GetHierarchy:{V.VaultId}:{HierarchyScope.Pages}"], h.Gateway.Calls.Where(c => c.StartsWith("GetHierarchy:", StringComparison.Ordinal) && c.Contains(V.VaultId, StringComparison.Ordinal)));
        Grants.AssertNothingLeaks(await h.ListProtectedPages(V.VaultId));
        var raw = root.GetRawText();
        Assert.DoesNotContain("pageLevel", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"tag\"", raw, StringComparison.Ordinal);
        AssertNothingSaved(h);
    }

    [Fact]
    public async Task ListProtectedPages_WithAGrant_ListsTheSame()
    {
        using var h = Harness();
        var without = PageDates(Grants.Ok(await h.ListProtectedPages(V.VaultId)));
        h.Grant(V.VaultPath, V.VaultId);

        Assert.Equal(without, PageDates(Grants.Ok(await h.ListProtectedPages(V.VaultId))));
    }

    [Fact]
    public async Task ListProtectedPages_OfALockedVault_IsAnEmptyList_WithSectionLocked_AndNoId()
    {
        using var h = Harness(locked: true);

        var root = Grants.Ok(await h.ListProtectedPages(V.VaultId));

        Assert.Empty(PageDates(root));
        Assert.Equal([ToolWarnings.SectionLocked], Grants.WarningCodes(root));
        Assert.DoesNotContain(V.VaultPageId, root.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(V.OpenSectionId, ListProtectedPagesUseCase.NotProtectedUserAction)]
    [InlineData(V.VaultPageId, ListProtectedPagesUseCase.NotASectionUserAction)]
    [InlineData(V.NotebookId, ListProtectedPagesUseCase.NotASectionUserAction)]
    [InlineData(V.GroupId, ListProtectedPagesUseCase.NotASectionUserAction)]
    [InlineData("", ListProtectedPagesUseCase.NotASectionUserAction)]
    public async Task ListProtectedPages_OfAnythingButAProtectedSection_IsInvalidArgument(string id, string userAction)
    {
        using var h = Harness();

        var result = await h.ListProtectedPages(id);

        var error = Envelope.Error(result);
        Assert.Equal("InvalidArgument", error.GetProperty("code").GetString());
        Assert.Equal(userAction, error.GetProperty("userAction").GetString());
        Grants.AssertNothingLeaks(result);
    }

    private static List<(string Id, string? Date)> PageDates(JsonElement root) =>
        [.. root.GetProperty("meta").GetProperty("pageDates").EnumerateArray()
            .Select(p => (p.GetProperty("pageId").GetString()!, p.TryGetProperty("lastModifiedTime", out var d) ? d.GetString() : null))];

    private static SettingsSnapshot ReadAccess_NoSettings() => new SettingsStore(Path.Combine(Path.GetTempPath(), "onenote-mcp-tests", "absent", "settings.json")).Read();

    private static XElement? SectionOf(XDocument xml, string id) =>
        xml.Descendants(One + "Section").FirstOrDefault(s => (string?)s.Attribute("ID") == id);
}

/// <summary>Story 1.20's matrix with the vaults protected by the <c>encrypted</c> marker.</summary>
public sealed class ProtectedSectionToolTests : ProtectedSectionToolTestsBase
{
    protected override bool ByPath => false;
}

/// <summary>Entry 15: the same matrix with the vaults unmarked but under an export root (AD-21, protected by path).</summary>
public sealed class ProtectedByPathToolTests : ProtectedSectionToolTestsBase
{
    protected override bool ByPath => true;
}
