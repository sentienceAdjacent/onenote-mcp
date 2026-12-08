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
using static OneNoteMcp.Tests.ElementEditsTests;
using static OneNoteMcp.Tests.PageWriteCheckTests;

namespace OneNoteMcp.Tests;

/// <summary>
/// #295: <c>update_page_elements</c> through the AD-7 write pipeline, one test per row of the plan's I/O matrix that needs
/// the pipeline (the rebuild's own rows are in <see cref="ElementEditsTests"/>), against <see cref="FakeGateway"/> scripted
/// with notebook <c>W</c> (an open section and a password-protected one), the synthetic page
/// <c>synthetic/update-page-Basic.xml</c>, a temporary <c>settings.json</c> and journal folder.
/// </summary>
public sealed class UpdatePageElementsToolTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string NotebookId = "{NBW00000-0000-4000-8000-000000000001}{1}{B0}";
    private const string NotebookPath = @"C:\notebooks\W\";
    private const string SectionId = "{SW000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string ProtectedId = "{SP000000-0000-4000-8000-000000000001}{1}{B0}";
    private const string VaultPageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000002}";
    private const string ReadDate = "2026-11-12T00:00:00.000Z";
    private const string AfterDate = "2026-11-12T00:05:00.000Z";

    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ConcurrentQueue<WriteLockHeld> holds = new();
    private readonly WriteLock writeLock;
    private readonly PageTextCache cache = PageTextCache.WithDefaults();

    public UpdatePageElementsToolTests()
    {
        writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}", holds.Enqueue);
        gateway.Parents[NotebookId] = string.Empty;
        gateway.Parents[SectionId] = NotebookId;
        gateway.Parents[ProtectedId] = NotebookId;
        gateway.Parents[PageId] = SectionId;
        gateway.Parents[VaultPageId] = ProtectedId;
        Self(NotebookId, $"<one:Notebook {Ns} name=\"W\" nickname=\"W\" ID=\"{NotebookId}\" path=\"{NotebookPath}\" />");
        Self(SectionId, $"<one:Section {Ns} name=\"Open\" ID=\"{SectionId}\" path=\"C:\\notebooks\\W\\Open.one\" />");
        Self(ProtectedId, $"<one:Section {Ns} name=\"Vault\" ID=\"{ProtectedId}\" path=\"C:\\notebooks\\W\\Vault.one\" encrypted=\"true\" />");
        Self(PageId, $"<one:Page {Ns} ID=\"{PageId}\" name=\"Synthetic Update\" />");
        Self(VaultPageId, $"<one:Page {Ns} ID=\"{VaultPageId}\" name=\"Synthetic Update\" />");
        gateway.Pages[PageId] = Read;
        gateway.Pages[VaultPageId] = Read.Replace(PageId, VaultPageId, StringComparison.Ordinal);
        new SettingsWriter(Store, clock).SaveWriteGrant(
            new NotebookGrant(GrantKeys.NotebookKey(NotebookPath), "W", NotebookId, Write: true, PermanentDelete: false, clock.GetUtcNow(), GrantedVia.Cli));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => temp.Combine("journal");

    private SettingsStore Store => new(temp.Combine("settings.json"), Folder);

    public void Dispose() => temp.Dispose();

    // --- The matrix ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CellEdit_SendsOnlyItsOutline_WithStep3sDate_TakesAJournalEntry_AndReturnsASmallBasis()
    {
        AfterWrite(page =>
        {
            SetText(page, 27, "Cell one, edited");
            Id(page, 23).SetAttributeValue("objectID", G(83)); // backlog 52: the table's OE comes back under a new ID
        });

        var root = Ok(await Tool().UpdatePageElements(PageId, [Edit("replace", 27, Oe("Cell one, edited"))], Basis(), cancellationToken: Ct));

        var (xml, date) = Assert.Single(gateway.UpdateCalls);
        var sent = XDocument.Parse(xml).Root!;
        Assert.Equal([G(20)], sent.Elements(One + "Outline").Select(o => (string?)o.Attribute("objectID")));
        Assert.Null(sent.Descendants(One + "Position").Single().Attribute("z"));
        Assert.Equal(ReadDate, date);
        Assert.Single(Directory.GetFiles(Folder));

        var meta = root.GetProperty("meta");
        Assert.Equal(G(83), meta.GetProperty("replacedObjectIds").GetProperty(G(23)).GetString());
        Assert.False(meta.TryGetProperty("newObjectIds", out _));
        Assert.Equal(AfterDate, meta.GetProperty("basis").GetProperty("lastModifiedTime").GetString());
        var keys = meta.GetProperty("basis").GetProperty("elementHashes").EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(new HashSet<string> { G(20), G(83), G(27) }, keys);
        Assert.False(string.IsNullOrEmpty(meta.GetProperty("journalEntryId").GetString()));
        Assert.Equal(["readBackDiffers"], Codes(root)); // the table OE's new ID, as update_page_content reports it
        await AssertLockFreeAsync();
    }

    [Fact]
    public async Task RowAppend_ReportsTheNewRowsIds_InNewObjectIds()
    {
        AfterWrite(page => page.Descendants(One + "Row").Single().AddAfterSelf(new XElement(One + "Row", new XAttribute("objectID", G(70)),
            new XElement(One + "Cell", new XAttribute("objectID", G(71)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(72)), new XElement(One + "T", "a")))),
            new XElement(One + "Cell", new XAttribute("objectID", G(73)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(74)), new XElement(One + "T", "b")))))));

        var root = Ok(await Tool().UpdatePageElements(PageId, [Edit("append", 24, Row("a", "b"))], null, cancellationToken: Ct));

        var entry = Assert.Single(root.GetProperty("meta").GetProperty("newObjectIds").EnumerateArray());
        Assert.Equal(G(70), entry.GetProperty("objectId").GetString());
        Assert.Equal([G(71), G(72), G(73), G(74)], entry.GetProperty("descendantIds").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(Codes(root)); // insert-only and no basis: no noBasis (#295 plan D4)
        var keys = root.GetProperty("meta").GetProperty("basis").GetProperty("elementHashes").EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(new HashSet<string> { G(20), G(23), G(72), G(74) }, keys);
    }

    [Fact]
    public async Task AnInsertNotFoundInTheReadBack_IsNull_WithReadBackDiffers()
    {
        AfterWrite(_ => { });

        var root = Ok(await Tool().UpdatePageElements(PageId, [Edit("append", 40, Oe("lost"))], null, cancellationToken: Ct));

        Assert.Equal(JsonValueKind.Null, Assert.Single(root.GetProperty("meta").GetProperty("newObjectIds").EnumerateArray()).ValueKind);
        Assert.Contains("readBackDiffers", Codes(root));
    }

    [Fact]
    public async Task ConcurrentLine_AddedBeforeTheLock_IsKept()
    {
        // Another writer adds OE 43 to Outline B after the caller's read; the server rebuilds from the page as it is now.
        var changed = After(page => Id(page, 42).AddAfterSelf(new XElement(One + "OE", new XAttribute("objectID", G(43)), new XElement(One + "T", "someone else's"))));
        gateway.Pages[PageId] = changed;
        AfterWrite(page => SetText(page, 41, "mine"));

        Ok(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("mine"))], Basis(), cancellationToken: Ct));

        var (xml, _) = Assert.Single(gateway.UpdateCalls);
        Assert.Contains(G(43), xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovedDate_IsDateMoved_NeverStaleWrite_AndStep3sDateGoesToCom()
    {
        AfterWrite(page => SetText(page, 41, "x"));

        var root = Ok(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("x"))], Basis(date: "2026-11-11T00:00:00.000Z"), cancellationToken: Ct));

        Assert.Equal(["dateMoved"], Codes(root));
        Assert.Equal(ReadDate, Assert.Single(gateway.UpdateCalls).ExpectedLastModified);
    }

    [Fact]
    public async Task StaleTarget_IsStaleWrite_WithNoSnapshotAndNoCom()
    {
        var error = Error(await Tool().UpdatePageElements(PageId, [Edit("remove", 42)], Basis(hash: (G(42), new string('0', 64))), cancellationToken: Ct), "StaleWrite");
        Assert.Contains(G(42), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task MissingTargetHash_IsInvalidArgument_AndAPageHashIsIgnored()
    {
        var basis = new PageBasisArgument(ReadDate, "not the page hash", new Dictionary<string, string>());
        var error = Error(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("x"))], basis, cancellationToken: Ct), "InvalidArgument");
        Assert.Equal(UpdatePageElementsWrite.MissingHashUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();

        // With the target's hash only, the wrong pageHash doesn't matter.
        AfterWrite(page => SetText(page, 41, "x"));
        var only = new PageBasisArgument(null, "not the page hash", new Dictionary<string, string> { [G(41)] = PageBasis.From(Read).ElementHashes[G(41)] });
        Ok(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("x"))], only, cancellationToken: Ct));
    }

    [Fact]
    public async Task ABasisDateThatIsntADate_IsInvalidArgument()
    {
        Error(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("x"))], Basis(date: "yesterday"), cancellationToken: Ct), "InvalidArgument");
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task EditRefusals_NameTheEdit_AndReachNeitherJournalNorCom()
    {
        var unknown = Error(await Tool().UpdatePageElements(PageId, [Edit("remove", 99)], Basis(), cancellationToken: Ct), "UnknownObjectId");
        Assert.Contains("Edit 1", unknown.GetProperty("message").GetString(), StringComparison.Ordinal);
        Error(await Tool().UpdatePageElements(PageId, [Edit("replace", 10, Oe("x"))], Basis(), cancellationToken: Ct), "InvalidArgument");
        var cells = Error(await Tool().UpdatePageElements(PageId, [Edit("append", 24, Row("one"))], Basis(), cancellationToken: Ct), "InvalidArgument");
        Assert.Equal(UpdatePageElementsWrite.CellCountUserAction, cells.GetProperty("userAction").GetString());
        var last = Error(await Tool().UpdatePageElements(PageId, [Edit("remove", 27)], Basis(), cancellationToken: Ct), "InvalidArgument");
        Assert.Equal(UpdatePageElementsWrite.EmptyCellUserAction, last.GetProperty("userAction").GetString());
        Error(await Tool().UpdatePageElements(PageId, [Edit("append", 40, "<one:OE><one:T>x</one:T></one:OE>")], Basis(), cancellationToken: Ct), "InvalidXml");
        Error(await Tool().UpdatePageElements(PageId, [], Basis(), cancellationToken: Ct), "InvalidArgument");
        Error(await Tool().UpdatePageElements(PageId, [new PageElementEditArgument(Target: G(41))], Basis(), cancellationToken: Ct), "InvalidArgument");
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task AFragmentTheSchemaRefusesWhereItGoes_IsInvalidXml_PointingAtTheEdits()
    {
        var row = $"<one:Row {Ns}><one:Cell /><one:Cell /></one:Row>";

        var error = Error(await Tool().UpdatePageElements(PageId, [Edit("append", 24, row)], null, cancellationToken: Ct), "InvalidXml");

        Assert.Equal(UpdatePageElementsWrite.SchemaUserAction, error.GetProperty("userAction").GetString());
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task ProtectedSection_WithoutAReadGrant_IsReadNotGranted_BeforeThePageIsRead()
    {
        var reads = gateway.PageCalls.Count;
        var error = Error(await Tool().UpdatePageElements(VaultPageId, [Edit("append", 40, Oe("x"))], null, cancellationToken: Ct), "ReadNotGranted");
        Assert.DoesNotContain(G(40), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(reads, gateway.PageCalls.Count);
        await AssertRefusedAsync();
    }

    [Fact]
    public async Task OneNoteRefusingTheXml_SaysToFixTheEdits()
    {
        gateway.UpdateFailure = new OneNoteException(ErrorCode.InvalidXml, "refused");

        var error = Error(await Tool().UpdatePageElements(PageId, [Edit("replace", 41, Oe("x"))], Basis(), cancellationToken: Ct), "InvalidXml");

        Assert.Equal(UpdatePageElementsWrite.RefusedByOneNoteUserAction, error.GetProperty("userAction").GetString());
    }

    // --- Helpers ------------------------------------------------------------------------------------------------------

    private void Self(string id, string xml) => gateway.Hierarchies[(id, HierarchyScope.Self)] = "<?xml version=\"1.0\"?>\n" + xml;

    private static XElement Id(XElement root, int n) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(n));

    private static void SetText(XElement root, int n, string text) => Id(root, n).Element(One + "T")!.Value = text;

    private static PageElementEditArgument Edit(string op, int target, string? xml = null) =>
        new(JsonSerializer.Deserialize<PageElementOpArgument>($"\"{op}\""), G(target), xml);

    /// <summary>After a successful write, the page reads back as the current page changed by <paramref name="edit"/>, dated <see cref="AfterDate"/>.</summary>
    private void AfterWrite(Action<XElement> edit)
    {
        var page = XDocument.Parse(gateway.Pages[PageId]);
        edit(page.Root!);
        page.Root!.SetAttributeValue("lastModifiedTime", AfterDate);
        var after = page.ToString();
        gateway.OnUpdate = _ => gateway.Pages[PageId] = after;
    }

    private static PageBasisArgument Basis(string? date = null, (string Id, string Hash)? hash = null)
    {
        var basis = PageBasis.From(Read);
        var hashes = new Dictionary<string, string>(basis.ElementHashes, StringComparer.Ordinal);
        if (hash is { } h)
        {
            hashes[h.Id] = h.Hash;
        }

        return new PageBasisArgument(date ?? basis.LastModifiedTime, basis.PageHash, hashes);
    }

    private PageWriteServices Services() => new(
        gateway,
        new WriteAccess(gateway, Store.Read),
        new ReadAccess(gateway, Store.Read, new SettingsWriter(Store, clock), clock),
        new PageSnapshot(gateway, new JournalStore(Store.Read), clock, null));

    private UpdatePageElementsTool Tool() =>
        new(new ToolRunner(NullLogger<ToolRunner>.Instance), new UpdatePageElementsUseCase(Services(), new WritePipeline(writeLock, gateway, cache, Store.Read, TimeProvider.System)));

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
}
