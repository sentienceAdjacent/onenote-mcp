using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Tests;

/// <summary>The story-3 I/O matrix for <c>get_hierarchy</c>, through the real runner and envelope (AD-9).</summary>
public sealed class GetHierarchyToolTests
{
    private const string NotebooksXml =
        "<?xml version=\"1.0\"?>\n<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\">"
        + "<one:Notebook name=\"A &amp; B\" ID=\"{1}{1}{B0}\" path=\"https://example/a\" lastModifiedTime=\"2026-11-03T00:00:00.000Z\" />"
        + "</one:Notebooks>";

    [Fact]
    public async Task HappyPath_ReturnsOkEnvelope_WithXmlByteIdentical()
    {
        var gateway = new FakeGateway { HierarchyXml = NotebooksXml };

        var result = await Tool(gateway).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsError);
        var root = Structured(result);
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(NotebooksXml, root.GetProperty("xml").GetString());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("warnings").ValueKind);
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("meta").GetProperty("correlationId").GetString()));
        Assert.False(root.TryGetProperty("error", out _));
        Assert.Equal([(string.Empty, HierarchyScope.Notebooks)], gateway.Calls);
    }

    [Fact]
    public async Task TextBlock_IsTheHeaderLine_ThenTheXmlUnchanged()
    {
        // AD-9 (2026-11-06): the XML is no longer escaped into JSON in the text block.
        var result = await Tool(new FakeGateway { HierarchyXml = NotebooksXml }).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken);

        var text = TextBlockAssert.Matches(result);
        Assert.EndsWith("}\n" + NotebooksXml, text, StringComparison.Ordinal);
        var header = TextBlockAssert.Header(result);
        Assert.False(header.ContainsKey("xml"));
        Assert.True(header["ok"]!.GetValue<bool>());
        Assert.Empty(header["warnings"]!.AsArray());
    }

    [Fact]
    public async Task EachCall_GetsItsOwnCorrelationId()
    {
        var tool = Tool(new FakeGateway { HierarchyXml = NotebooksXml });

        var a = Structured(await tool.GetHierarchy(cancellationToken: TestContext.Current.CancellationToken));
        var b = Structured(await tool.GetHierarchy(cancellationToken: TestContext.Current.CancellationToken));

        Assert.NotEqual(CorrelationId(a), CorrelationId(b));
    }

    [Fact]
    public async Task StartNodeId_ReachesTheGatewayUnchanged()
    {
        var gateway = new FakeGateway { HierarchyXml = NotebooksXml };

        await Tool(gateway).GetHierarchy("{nope}", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([("{nope}", HierarchyScope.Notebooks)], gateway.Calls);
    }

    [Fact]
    public async Task NotRunning_IsRetryableError_WithoutHResult()
    {
        var gateway = new FakeGateway
        {
            Failure = new OneNoteException(ErrorCode.OneNoteNotRunning, "OneNote is not running. Start OneNote desktop, then retry."),
        };

        var result = await Tool(gateway).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        var root = Structured(result);
        Assert.False(root.GetProperty("ok").GetBoolean());
        var error = root.GetProperty("error");
        Assert.Equal("OneNoteNotRunning", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Equal("Start OneNote desktop, then retry.", error.GetProperty("userAction").GetString());
        Assert.Equal("OneNote is not running. Start OneNote desktop, then retry.", error.GetProperty("message").GetString());
        Assert.False(error.TryGetProperty("hresult", out _));
        Assert.False(error.TryGetProperty("outcomeUnknown", out _));
        Assert.False(string.IsNullOrEmpty(CorrelationId(root)));
        Assert.False(root.TryGetProperty("xml", out _));
        Assert.False(root.TryGetProperty("warnings", out _));
    }

    [Fact]
    public async Task MappedHResult_FromCom_IsObjectNotFound_NamingTheHResult()
    {
        var error = await ErrorFromCom(unchecked((int)0x80042014), "{nope}");

        Assert.Equal("ObjectNotFound", error.GetProperty("code").GetString());
        Assert.Equal("0x80042014", error.GetProperty("hresult").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Contains("hrObjectDoesNotExist", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("Re-read the hierarchy or page and use a current ID.", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnmappedHResult_FromCom_IsInternal_NamingTheHResult()
    {
        var error = await ErrorFromCom(unchecked((int)0x80004005));

        Assert.Equal("Internal", error.GetProperty("code").GetString());
        Assert.Equal("0x80004005", error.GetProperty("hresult").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Contains("E_FAIL", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("Report this error, with its HRESULT if it has one.", error.GetProperty("userAction").GetString());
    }

    [Fact]
    public async Task UnknownHResult_FromCom_IsInternal_WithHexOnly()
    {
        var error = await ErrorFromCom(unchecked((int)0x80041234));

        Assert.Equal("Internal", error.GetProperty("code").GetString());
        Assert.Equal("0x80041234", error.GetProperty("hresult").GetString());
        Assert.Equal("GetHierarchy failed: 0x80041234.", error.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(ErrorCode.ComUnavailable)]
    [InlineData(ErrorCode.Timeout)]
    public async Task ComUnavailableAndTimeout_AreRetryable_ForThisReadTool(ErrorCode code)
    {
        var gateway = new FakeGateway { Failure = new OneNoteException(code, "m") };

        var error = Structured(await Tool(gateway).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken)).GetProperty("error");

        Assert.True(error.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task OutcomeUnknown_IsCarried_NotRetryable_WithFixedUserAction()
    {
        var gateway = new FakeGateway
        {
            Failure = new OneNoteException(ErrorCode.ComUnavailable, "m", unchecked((int)0x800706BA), outcomeUnknown: true),
        };

        var error = Structured(await Tool(gateway).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken)).GetProperty("error");

        Assert.True(error.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(error.GetProperty("retryable").GetBoolean());
        Assert.Equal("Re-read, then retry if the change is absent.", error.GetProperty("userAction").GetString());
    }

    [Fact]
    public async Task UnexpectedException_NeverEscapesTheTool()
    {
        var result = await Tool(new ThrowingGateway(new InvalidOperationException("boom"))).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        var error = Structured(result).GetProperty("error");
        Assert.Equal("Internal", error.GetProperty("code").GetString());
        Assert.Equal("Unexpected InvalidOperationException.", error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task StrayCancellation_WhileTheCallsTokenIsNotCancelled_IsInternalEnvelope_NotAThrow()
    {
        var result = await Tool(new ThrowingGateway(new OperationCanceledException())).GetHierarchy(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        var error = Structured(result).GetProperty("error");
        Assert.Equal("Internal", error.GetProperty("code").GetString());
        Assert.False(error.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task ClientCancellation_IsCancelled_AndRetryable_NotAThrow()
    {
        // AD-9 (story 1.14 Q2): only the call's own token, cancelled, makes Cancelled.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancel.CancelAsync();

        var result = await Tool(new ThrowingGateway(new OperationCanceledException(cancel.Token))).GetHierarchy(cancellationToken: cancel.Token);

        Assert.True(result.IsError);
        var error = Structured(result).GetProperty("error");
        Assert.Equal("Cancelled", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("retryable").GetBoolean());
        Assert.Equal("The call was cancelled.", error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task MalformedXml_IsInvalidXml_WithACleanedMessage_AndNoInnerException()
    {
        // Story 1.14: the parser's own exception, whose message can quote content, never travels with the error (AD-13).
        var gateway = new FakeGateway { HierarchyXml = "<one:Notebooks xmlns:one='http://schemas.microsoft.com/office/onenote/2013/onenote'><one:Notebook name='secret text'" };

        var ex = await Assert.ThrowsAsync<OneNoteException>(() => new GetHierarchyUseCase(gateway).ExecuteAsync(
            new ToolCallContext("c"), string.Empty, HierarchyScope.Notebooks, TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.InvalidXml, ex.Code);
        Assert.Null(ex.InnerException);
        Assert.StartsWith("GetHierarchy returned XML the server can't read: The XML is not well-formed (line ", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    // --- compact (#324) ------------------------------------------------------------------------------------------

    [Fact]
    public async Task CompactFalse_IsByteIdentical_ToTheGateway()
    {
        var gateway = new FakeGateway();
        var full = FakeGateway.ReadFixture("mcp-test/hierarchy/root-pages.xml");

        var root = Structured(await Tool(gateway).GetHierarchy(scope: HierarchyScopeArgument.Pages, compact: false, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(full, root.GetProperty("xml").GetString());
    }

    [Fact]
    public async Task Compact_ThroughTheTool_KeepsEveryIdAndName_AndCutsPathsDatesAndColours()
    {
        var gateway = new FakeGateway();
        var full = FakeGateway.ReadFixture("mcp-test/hierarchy/root-pages.xml");

        var result = await Tool(gateway).GetHierarchy(scope: HierarchyScopeArgument.Pages, compact: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsError);
        var root = Structured(result);
        var xml = root.GetProperty("xml").GetString()!;
        Assert.Equal(CompactHierarchy.Cut(full), xml);
        Assert.True(xml.Length < full.Length);
        foreach (var gone in new[] { " path=", " lastModifiedTime=", " dateTime=", " color=" })
        {
            Assert.DoesNotContain(gone, xml, StringComparison.Ordinal);
        }

        var ids = XDocument.Parse(full).Descendants().Select(e => (string?)e.Attribute("ID")).Where(id => id is not null).ToList();
        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.Contains(id!, xml, StringComparison.Ordinal));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal([(string.Empty, HierarchyScope.Pages)], gateway.Calls);
        Assert.EndsWith("}\n" + xml, TextBlockAssert.Matches(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compact_LockedSections_SameWarnings_AndLockedKept()
    {
        var full = Structured(await Tool(new FakeGateway { HierarchyXml = HierarchyReadToolTests.LockedXml }).GetHierarchy(scope: HierarchyScopeArgument.Pages, cancellationToken: TestContext.Current.CancellationToken));
        var compact = Structured(await Tool(new FakeGateway { HierarchyXml = HierarchyReadToolTests.LockedXml }).GetHierarchy(scope: HierarchyScopeArgument.Pages, compact: true, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(2, compact.GetProperty("warnings").GetArrayLength());
        Assert.Equal(full.GetProperty("warnings").GetRawText(), compact.GetProperty("warnings").GetRawText());
        Assert.Equal(2, Regex.Count(compact.GetProperty("xml").GetString()!, "locked=\"true\""));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Compact_WithheldAndLocked_SameWarningsAndMeta_AsAFullRead(bool byPath, bool locked)
    {
        // AD-21 runs on the full read; the cut comes last, so meta.withheld and every warning are a full read's.
        using var h = new VaultHarness(locked: locked, byPath: byPath);

        var full = Grants.Ok(await h.Hierarchy(VaultGateway.NotebookId, HierarchyScope.Pages));
        var compact = Grants.Ok(await h.Hierarchy(VaultGateway.NotebookId, HierarchyScope.Pages, compact: true));

        Assert.Equal([VaultGateway.VaultId, VaultGateway.GroupVaultId], Grants.Withheld(compact));
        Assert.Equal(Grants.Withheld(full), Grants.Withheld(compact));
        Assert.Equal(Grants.WarningCodes(full), Grants.WarningCodes(compact));
        Assert.Equal(full.GetProperty("warnings").GetRawText(), compact.GetProperty("warnings").GetRawText());
        Assert.Contains(ToolWarnings.ReadNotGranted, Grants.WarningCodes(compact));
        Assert.Equal(CompactHierarchy.Cut(Grants.Xml(full)), Grants.Xml(compact));

        var vault = XDocument.Parse(Grants.Xml(compact)).Descendants().Single(e => (string?)e.Attribute("ID") == VaultGateway.VaultId);
        Assert.Empty(vault.Elements());
        if (!byPath)
        {
            Assert.Equal("true", (string?)vault.Attribute("encrypted"));
        }

        if (locked)
        {
            Assert.Equal("true", (string?)vault.Attribute("locked"));
            Assert.Contains(ToolWarnings.SectionLocked, Grants.WarningCodes(compact));
        }
    }

    private static GetHierarchyTool Tool(IOneNoteGateway gateway) =>
        new(new ToolRunner(NullLogger<ToolRunner>.Instance), new GetHierarchyUseCase(gateway));

    private static async Task<JsonElement> ErrorFromCom(int hresult, string startNodeId = "")
    {
        var app = new FakeApplication(() => throw new COMException("com", hresult));
        using var gateway = new ComGateway(new FixedProbe(true), () => app);

        var result = await Tool(gateway).GetHierarchy(startNodeId, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        return Structured(result).GetProperty("error");
    }

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.NotNull(result.StructuredContent);
        return result.StructuredContent.Value;
    }

    private static string? CorrelationId(JsonElement root) => root.GetProperty("meta").GetProperty("correlationId").GetString();

    private sealed class ThrowingGateway(Exception exception) : IOneNoteGateway
    {
        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct) => throw exception;

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => throw exception;

        public Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct) => throw exception;

        public Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct) => throw exception;

        public Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct) => throw exception;

        public Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct) => throw exception;

        public Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => throw exception;

        public Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => throw exception;

        public Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct) => throw exception;

        public Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct) => throw exception;

        public Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct) => throw exception;

        public Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct) => throw exception;

        public Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct) => throw exception;

        public Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct) => throw exception;

        public Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct) => throw exception;

        public Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct) => throw exception;


        public Task UpdateHierarchyAsync(string changesXml, CancellationToken ct) => throw exception;

        public Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct) => throw exception;

        public Task WaitForAbandonedWritesAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FixedProbe(bool running) : IProcessProbe
    {
        public bool IsOneNoteRunning() => running;

        public IntegrityReport CheckIntegrity() => new(0x2000, [new OneNoteIntegrity(1, 0x2000)]);
    }
}
