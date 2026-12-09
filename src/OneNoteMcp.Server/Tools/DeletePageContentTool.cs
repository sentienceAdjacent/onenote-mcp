using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>DeletePageContent</c>. Thin (AD-5): the policy is in <see cref="DeletePageContentUseCase"/> and the write pipeline
/// (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class DeletePageContentTool(ToolRunner runner, DeletePageContentUseCase useCase)
{
    public const string Name = "delete_page_content";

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
        "Writes to OneNote: deletes one whole Outline (a block of content) from a page. "
        + "Call only when the user asks to remove a block of a page. objectId is a one:Outline's objectID; to delete an OE, use update_page_content's removeObjectIds. "
        + "Read the page with get_page_content and pass its meta.basis unchanged as basis; StaleWrite means re-read and decide again. "
        + "Saves the page to the recovery journal first (meta.journalEntryId) and returns its new meta.basis. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the page before trying again.")]
    public Task<CallToolResult> DeletePageContent(
        [Description("OneNote ID of the page that holds the Outline.")] string pageId,
        [Description("objectID of the one:Outline to delete, from get_page_content.")] string objectId,
        [Description("meta.basis from the get_page_content read the delete is based on, unchanged.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, objectId ?? string.Empty, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
