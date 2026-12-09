using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>CreateNewPage</c>, the first write tool. Thin (AD-5): the policy is in <see cref="CreatePageUseCase"/> and the
/// write pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class CreatePageTool(ToolRunner runner, CreatePageUseCase useCase)
{
    public const string Name = "create_page";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: adds an empty page at the end of a section and returns meta.pageId. "
        + "Call only when the user asks for a new page; each call adds another. title gives it a title (one line of plain text). parentPageId makes it a subpage of a level 1 or 2 page of that section (journaled; in a password-protected section it needs the read grant). "
        + "Warnings subpageNotPlaced and titleNotSet mean the page stands: don't create it again. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the section's pages before trying again.")]
    public Task<CallToolResult> CreatePage(
        [Description("OneNote ID of the section to add the page to.")] string sectionId,
        [Description("The new page's layout: blankPageWithTitle (an empty page with a title line; the default), blankPageNoTitle (no title line), or default (the section's own page template, which may add content).")]
        PageStyleArgument style = PageStyleArgument.BlankPageWithTitle,
        CancellationToken cancellationToken = default,
        McpServer? server = null,
        [Description("OneNote ID of a page in the section (level 1 or 2) to add the new page under as a subpage. Leave it out for a top-level page.")]
        string? parentPageId = null,
        [Description("The new page's title, as plain text (one line, at most 1,000 characters). Leave it out, or pass an empty or whitespace-only string, for a page with an empty title line.")]
        string? title = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, sectionId ?? string.Empty, style.ToCore(), parentPageId, title, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
