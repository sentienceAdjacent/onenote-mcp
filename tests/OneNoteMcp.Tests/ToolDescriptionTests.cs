using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// GitHub #320: every tool description fits <see cref="ToolMetaKeys.DescriptionMaxLength"/> and leaves the envelope's
/// success and failure shapes and the large-result text to the server's instructions, which say them once.
/// </summary>
public sealed class ToolDescriptionTests
{
    private static readonly List<Tool> Tools = WireTools();

    public static TheoryData<string> ToolNames()
    {
        var names = new TheoryData<string>();
        foreach (var tool in Tools)
        {
            names.Add(tool.Name);
        }

        return names;
    }

    [Fact]
    public void TheCap_Is600()
    {
        Assert.Equal(600, ToolMetaKeys.DescriptionMaxLength);
        Assert.Equal(41, Tools.Count);
    }

    [Theory]
    [MemberData(nameof(ToolNames))]
    public void EachDescription_FitsTheCap(string name)
    {
        var description = Description(name);
        Assert.False(string.IsNullOrWhiteSpace(description), name);
        Assert.True(description.Length <= ToolMetaKeys.DescriptionMaxLength, $"{name}'s description is {description.Length} characters long.");
    }

    [Theory]
    [MemberData(nameof(ToolNames))]
    public void NoDescription_RepeatsTheEnvelopeOrTheLargeResultText(string name)
    {
        var description = Description(name);
        foreach (var shape in new[] { "Success:", "Failure (isError)", "isError", "{ok:", "ok:true", "ok:false", "correlationId", "totalChars, expiresAt", "envelope" })
        {
            Assert.DoesNotContain(shape, description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OnlyTheFiveVisibleTools_SayUserVisible()
    {
        // AD-11: navigate_to, navigate_to_url, quick_filing, open_notebook and close_notebook, and no other tool.
        var visible = Tools.Where(t => t.Description!.Contains("User-visible", StringComparison.Ordinal)).Select(t => t.Name).Order(StringComparer.Ordinal);
        Assert.Equal(
            new[] { CloseNotebookTool.Name, NavigateToTool.Name, NavigateToUrlTool.Name, OpenNotebookTool.Name, QuickFilingTool.Name }.Order(StringComparer.Ordinal),
            visible);
    }

    [Theory]
    [InlineData(UpdatePageContentTool.Name)]
    [InlineData(UpdatePageElementsTool.Name)]
    public void ThePageWrites_DescribeTheDarkModeRedraw(string name)
    {
        // AD-11 (backlog 62): the redraw bounce is a side effect in dark mode, said in both descriptions.
        Assert.Contains(
            "When OneNote's page background is dark and the page is on screen, the server then shows the next page (for a section's only page, a neighbouring section) and the written page again; this may bring OneNote forward (pageNotRedrawn if it couldn't).",
            Description(name),
            StringComparison.Ordinal);
    }

    [Fact]
    public void NoDescription_NamesAToolByItsPrefixedName()
    {
        Assert.All(Tools, t => Assert.DoesNotContain("mcp__", t.Description!, StringComparison.Ordinal));
    }

    private static string Description(string name) => Assert.Single(Tools, t => t.Name == name).Description!;

    private static List<Tool> WireTools()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddOneNoteMcp();
        using var services = collection.BuildServiceProvider();
        return services.GetServices<McpServerTool>().Select(t => t.ProtocolTool).ToList();
    }
}
