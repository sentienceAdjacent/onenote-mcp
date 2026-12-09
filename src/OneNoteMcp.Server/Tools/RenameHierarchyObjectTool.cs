using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Story 5.4's <c>UpdateHierarchy</c> rename (Phill, 2026-11-13, 5.4 plan Q1). Thin (AD-5): the policy is in
/// <see cref="UpdateHierarchyUseCase"/> and the write pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>,
/// so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class RenameHierarchyObjectTool(ToolRunner runner, UpdateHierarchyUseCase useCase)
{
    public const string Name = "rename_hierarchy_object";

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
        "Writes to OneNote: renames a section, section group or notebook (a notebook's shown name; its folder keeps its name). "
        + "Call only when the user asks to rename one; a page's name is its title (change it with update_page_content). name is one name as OneNote shows it (no path characters, at most 128 characters). "
        + "Pass the node's lastModifiedTime from get_hierarchy as basis. "
        + "Renaming a password-protected section ends its read grant. "
        + "Saves a journal entry first. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the node before trying again.")]
    public Task<CallToolResult> RenameHierarchyObject(
        [Description("OneNote ID of the section, section group or notebook to rename.")] string objectId,
        [Description("The new name as OneNote shows it, such as Plans.")] string name,
        [Description("{lastModifiedTime} of the node, unchanged from its get_hierarchy read (the lastModifiedTime attribute of its element). Nothing else.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.RenameAsync(context, objectId ?? string.Empty, name ?? string.Empty, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
