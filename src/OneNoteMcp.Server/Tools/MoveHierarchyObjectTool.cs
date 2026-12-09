using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Stories 3.4 and 3.12: the move of a page, section or section group (AD-5: the move is its own tool, so the model never writes XML spanning two notebooks). Thin
/// (AD-5): the policy is in <see cref="MoveHierarchyObjectUseCase"/> and the write pipeline (AD-7); the envelope comes from
/// <see cref="ToolRunner"/>, so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class MoveHierarchyObjectTool(ToolRunner runner, MoveHierarchyObjectUseCase useCase)
{
    public const string Name = "move_hierarchy_object";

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
        "Writes to OneNote: moves a page into another section, or a section or section group into another notebook or section group, in the same or another open notebook. "
        + "Call only when the user asks to move something (among siblings, use reorder_hierarchy_children). position counts from 1; leave it out to put it last. "
        + "A moved page gets a new ID (meta.objectId) and leaves its subpages behind (warning subpagesLeftBehind). "
        + "Pass the item's lastModifiedTime from get_hierarchy as basis. "
        + "Both notebooks need the write grant. "
        + "On outcomeUnknown, re-read both parents before trying again.")]
    public Task<CallToolResult> MoveHierarchyObject(
        [Description("OneNote ID of the page, section or section group to move.")] string objectId,
        [Description("OneNote ID of the new parent: a section for a page; a notebook or section group for a section or section group.")] string parentId,
        [Description("Where the item goes, from 1: among the target section's pages for a page (before the page now there, a top-level page), among the new parent's sections or section groups for a section or group. Leave it out to put it last; in a password-protected section a page's position needs a read grant.")] int? position = null,
        [Description("{lastModifiedTime} of the item, unchanged from a get_hierarchy read (the lastModifiedTime attribute of its one:Page, one:Section or one:SectionGroup element). Nothing else.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.MoveAsync(context, objectId ?? string.Empty, parentId ?? string.Empty, position, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
