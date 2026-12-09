using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Story 3.14's subpage level (E10). Thin (AD-5): the policy is in <see cref="SetPageLevelUseCase"/> and the write pipeline
/// (AD-7); the envelope comes from <see cref="ToolRunner"/>, so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class SetPageLevelTool(ToolRunner runner, SetPageLevelUseCase useCase)
{
    public const string Name = "set_page_level";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: makes a page a subpage, or a subpage a page, by setting its level in its section: 1 top-level, 2 subpage, 3 sub-subpage. "
        + "Call only when the user asks to indent, outdent or nest a page (for a new subpage, use create_page with parentPageId). "
        + "A subpage belongs to the nearest earlier page at a lower level; the page's own subpages move with it. "
        + "Pass the page's lastModifiedTime from get_hierarchy (scope children) as basis. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the section before trying again.")]
    public Task<CallToolResult> SetPageLevel(
        [Description("OneNote ID of the page whose level to set.")] string pageId,
        [Description("The page's new level, from 1 (a top-level page) to 3; its subpages move by the same amount.")] int level,
        [Description("{lastModifiedTime} of the page, unchanged from its section's get_hierarchy read (the lastModifiedTime attribute of its one:Page element). Nothing else.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.SetLevelAsync(context, pageId ?? string.Empty, level, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
