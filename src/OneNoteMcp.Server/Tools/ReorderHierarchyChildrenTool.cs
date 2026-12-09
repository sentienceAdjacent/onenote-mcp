using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Story 5.4's <c>UpdateHierarchy</c> reorder (Phill, 2026-11-13, 5.4 plan Q1). Thin (AD-5): the policy is in
/// <see cref="UpdateHierarchyUseCase"/> and the write pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>,
/// so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class ReorderHierarchyChildrenTool(ToolRunner runner, UpdateHierarchyUseCase useCase)
{
    public const string Name = "reorder_hierarchy_children";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: puts the children of a notebook, section group or section in a new order (its sections and section groups, or a section's pages). "
        + "Call only when the user asks to reorder or sort them. "
        + "Read the parent with get_hierarchy (scope children) and pass childIds, every child's ID exactly once in the new order (not the recycle bin), and the parent's lastModifiedTime as basis. "
        + "Sections come before section groups; a page moves with its subpages. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the parent before trying again.")]
    public Task<CallToolResult> ReorderHierarchyChildren(
        [Description("OneNote ID of the notebook, section group or section whose children to reorder.")] string parentId,
        [Description("The ID of every live child of parentId, each once, in the new order.")] string[] childIds,
        [Description("{lastModifiedTime} of the parent, unchanged from its get_hierarchy read (the lastModifiedTime attribute of its element). Nothing else.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ReorderAsync(context, parentId ?? string.Empty, childIds, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
