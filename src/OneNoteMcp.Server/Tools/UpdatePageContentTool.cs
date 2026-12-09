using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>UpdatePageContent</c>. Thin (AD-5): the policy is in <see cref="UpdatePageContentUseCase"/> and the write pipeline
/// (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class UpdatePageContentTool(ToolRunner runner, UpdatePageContentUseCase useCase)
{
    public const string Name = "update_page_content";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: changes a page with 2013 page XML (root one:Page with its ID). "
        + "Call only when the user asks to change a page. "
        + "Pass get_page_content's meta.basis unchanged as basis. "
        + "An Outline sent with its objectID replaces its whole OE list: send it whole, naming OEs to delete in removeObjectIds. "
        + "When OneNote's page background is dark and the page is on screen, the server then shows the next page (for a section's only page, a neighbouring section) and the written page again; this may bring OneNote forward (pageNotRedrawn if it couldn't). "
        + "On outcomeUnknown, re-read first.")]
    public Task<CallToolResult> UpdatePageContent(
        [Description("OneNote ID of the page to change.")] string pageId,
        [Description("The change as OneNote 2013 page XML: a one:Page root whose ID is pageId, holding the Outlines (and title) to change or add.")] string xml,
        [Description("meta.basis from the get_page_content read the change is based on, unchanged.")] PageBasisArgument? basis = null,
        [Description("objectIDs of OEs to delete: each must be inside an Outline this call sends, and is left out of it. Its nested OEs go with it.")] string[]? removeObjectIds = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, xml ?? string.Empty, basis?.ToCore(), removeObjectIds, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
