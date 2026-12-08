using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Tools;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// GitHub #310's wording: the tool descriptions say that search returns only the matches and their parents, that
/// merge_sections covers copying every page of one section into another, and which link tool answers "a link".
/// </summary>
public sealed class LiveRunWordingTests
{
    [Theory]
    [InlineData(FindPagesTool.Name)]
    [InlineData(FindMetaTool.Name)]
    public void SearchDescriptions_SayOnlyTheMatchesAndTheirParentsComeBack(string name)
    {
        Assert.Contains("returns only the matching pages and the notebooks, section groups and sections they're in", Description(name), StringComparison.Ordinal);
    }

    [Fact]
    public void MergeSections_CoversCopyingEveryPage_AndRulesOutRetypingWithCreatePage()
    {
        var description = Description(MergeSectionsTool.Name);

        Assert.Contains("or to copy every page of one section into another", description, StringComparison.Ordinal);
        Assert.Contains("never re-create pages with create_page", description, StringComparison.Ordinal);
        Assert.DoesNotContain("only when the user asks to merge", description, StringComparison.Ordinal);
    }

    [Fact]
    public void LinkTools_ALinkIsTheOneNoteLink_TheWebLinkOnlyWhenAsked()
    {
        Assert.Contains("the link to give when the user asks for a link", Description(GetHyperlinkToObjectTool.Name), StringComparison.Ordinal);
        Assert.Contains("only when the user asks for a web link or a link to share", Description(GetWebHyperlinkToObjectTool.Name), StringComparison.Ordinal);
    }

    private static string Description(string name)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddOneNoteMcp();
        using var services = collection.BuildServiceProvider();
        return Assert.Single(services.GetServices<McpServerTool>().Select(t => t.ProtocolTool), t => t.Name == name).Description!;
    }
}
