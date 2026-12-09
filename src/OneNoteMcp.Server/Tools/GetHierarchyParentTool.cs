using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>GetHierarchyParent</c>. Thin (AD-5): the policy is in <see cref="GetHierarchyParentUseCase"/>.</summary>
[McpServerToolType]
public sealed class GetHierarchyParentTool(ToolRunner runner, GetHierarchyParentUseCase useCase)
{
    public const string Name = "get_hierarchy_parent";

    [McpServerTool(
        Name = Name,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Read-only. "
        + "Returns the ID of a OneNote object's parent in meta.parentId: a page's section, a section's section group or notebook; the empty string for a notebook. "
        + "One step only: call it again to walk further up. "
        + "A page in a password-protected section needs the user's read grant (ReadNotGranted: relay userAction).")]
    public Task<CallToolResult> GetHierarchyParent(
        [Description("OneNote ID of the page, section, section group or notebook.")] string objectId,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, objectId ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
