using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 38: <c>list_protected_pages</c> through the real tool, runner and result store over <see cref="FakeGateway"/>. A
/// marked section of three pages listed out of ID order, each with a title, a level, other attributes and a child element,
/// none of which may come back; a locked one. The Vault matrix (both protection modes, grants) is in
/// <see cref="ProtectedSectionToolTestsBase"/>.
/// </summary>
public sealed class ListProtectedPagesToolTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string SectionId = "{SP380000-0000-4000-8000-000000000001}{1}{B0}";
    private const string LockedId = "{SL380000-0000-4000-8000-000000000001}{1}{B0}";
    private const string PageA = "{SP380000-0000-4000-8000-000000000001}{1}{E1A}";
    private const string PageB = "{SP380000-0000-4000-8000-000000000001}{1}{E1B}";
    private const string PageC = "{SP380000-0000-4000-8000-000000000001}{1}{E1C}";
    private const string Secret = "Secret title";

    private readonly FakeClock clock = new();
    private readonly FakeGateway gateway = new();
    private readonly ResultStore store;

    public ListProtectedPagesToolTests()
    {
        store = new ResultStore(clock, () => new ResultSettings(InlineMax, TtlMinutes: 30, MaxStoreMB: 16));

        // OneNote's order C, A, B; dates differ per page.
        gateway.Hierarchies[(SectionId, HierarchyScope.Pages)] = Section(SectionId, string.Empty,
            Page(PageC, "2026-12-01T18:00:03.000Z", level: 2),
            Page(PageA, "2026-12-01T18:00:01.000Z", level: 1),
            Page(PageB, null, level: 1));
        gateway.Hierarchies[(LockedId, HierarchyScope.Pages)] = Section(LockedId, "locked=\"true\"", Page(PageA, "2026-12-01T18:00:01.000Z", level: 1));
    }

    private int InlineMax { get; set; } = 100_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => store.Dispose();

    [Fact]
    public async Task ThreePages_AreListedByIdAndDateOnly_SortedById_NotInOneNotesOrder()
    {
        var root = Ok(await Tool().ListProtectedPages(SectionId, Ct));

        var pages = root.GetProperty("meta").GetProperty("pageDates").EnumerateArray().ToList();
        Assert.Equal([PageA, PageB, PageC], pages.Select(p => p.GetProperty("pageId").GetString()));
        Assert.Equal("2026-12-01T18:00:01.000Z", pages[0].GetProperty("lastModifiedTime").GetString());
        Assert.False(pages[1].TryGetProperty("lastModifiedTime", out _));
        Assert.Equal("2026-12-01T18:00:03.000Z", pages[2].GetProperty("lastModifiedTime").GetString());
        Assert.All(pages, p => Assert.DoesNotContain(p.EnumerateObject(), o => o.Name is not ("pageId" or "lastModifiedTime")));
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal([(SectionId, HierarchyScope.Pages)], gateway.Calls.Where(c => c.StartNodeId == SectionId));
        AssertNoPageDetail(root.GetRawText());
    }

    [Fact]
    public async Task ALockedSection_ListsNothing_WithSectionLocked_EvenIfItsXmlHadPages()
    {
        var root = Ok(await Tool().ListProtectedPages(LockedId, Ct));

        Assert.Empty(root.GetProperty("meta").GetProperty("pageDates").EnumerateArray());
        var warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(ToolWarnings.SectionLocked, warning.GetProperty("code").GetString());
        Assert.Contains(LockedId, warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(PageA, root.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AListTooLongForTheTextBlock_MovesWhole_ToAStoredJsonArray_ReadWithReadResult()
    {
        InlineMax = 300;

        var root = Ok(await Tool().ListProtectedPages(SectionId, Ct));

        var meta = root.GetProperty("meta");
        Assert.False(meta.TryGetProperty("pageDates", out _));
        Assert.Equal(3, meta.GetProperty("pageDatesCount").GetInt32());
        var listId = meta.GetProperty("pageDatesResultId").GetString()!;
        var read = new ReadResultUseCase(store, EnvelopeMeasure.Instance);
        var text = new System.Text.StringBuilder();
        while (true)
        {
            var part = await read.ExecuteAsync(new ToolCallContext("c"), listId, "/", null, null, null, text.Length, null, Ct);
            var chunk = part.Meta.Binary ?? string.Empty;
            text.Append(chunk);
            if (chunk.Length == 0 || text.Length >= part.Meta.Result!.TotalChars)
            {
                break;
            }
        }

        using var list = JsonDocument.Parse(text.ToString());
        Assert.Equal([PageA, PageB, PageC], list.RootElement.EnumerateArray().Select(p => p.GetProperty("pageId").GetString()));
        AssertNoPageDetail(text.ToString());
    }

    [Fact]
    public async Task AListThatFits_StaysInline_AndStoresNothing()
    {
        Ok(await Tool().ListProtectedPages(SectionId, Ct));

        Assert.Equal(0, store.Count);
    }

    private ListProtectedPagesTool Tool() =>
        new(new ToolRunner(NullLogger<ToolRunner>.Instance, new ResultDelivery(store, EnvelopeMeasure.Instance)), new ListProtectedPagesUseCase(gateway));

    private static JsonElement Ok(CallToolResult result)
    {
        Assert.NotNull(result.StructuredContent);
        Assert.False(result.IsError, result.StructuredContent.Value.GetRawText());
        TextBlockAssert.Matches(result);
        return result.StructuredContent.Value;
    }

    private static void AssertNoPageDetail(string json)
    {
        Assert.DoesNotContain(Secret, json, StringComparison.Ordinal);
        Assert.DoesNotContain("pageLevel", json, StringComparison.Ordinal);
        Assert.DoesNotContain("isCurrentlyViewed", json, StringComparison.Ordinal);
        Assert.DoesNotContain("dateTime\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("meta-content", json, StringComparison.Ordinal);
    }

    private static string Section(string id, string extra, params string[] pages) =>
        $"<?xml version=\"1.0\"?>\n<one:Section {Ns} name=\"Vault\" ID=\"{id}\" path=\"C:\\vaults\\Vault.one\" encrypted=\"true\" lastModifiedTime=\"2026-12-01T18:00:09.000Z\" {extra}>{string.Concat(pages)}</one:Section>";

    private static string Page(string id, string? date, int level) =>
        $"<one:Page ID=\"{id}\" name=\"{Secret} {id}\" dateTime=\"2026-11-01T00:00:00.000Z\" pageLevel=\"{level}\" isCurrentlyViewed=\"true\""
        + (date is null ? string.Empty : $" lastModifiedTime=\"{date}\"")
        + "><one:Meta name=\"tag\" content=\"meta-content\" /></one:Page>";
}
