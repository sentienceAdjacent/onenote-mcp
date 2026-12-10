using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>GetHierarchy</c> at any scope. Thin (AD-5): the policy is in <see cref="GetHierarchyUseCase"/> and the
/// envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class GetHierarchyTool(ToolRunner runner, GetHierarchyUseCase useCase)
{
    public const string Name = "get_hierarchy";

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
        + "Returns OneNote hierarchy XML (notebooks, section groups, sections, pages) in the 2013 schema, unchanged. "
        + "A locked section adds a sectionLocked warning. "
        + "A password-protected section's pages are left out without the user's read grant: the section stays, its ID goes in meta.withheld, and a readNotGranted warning says how the user grants it (you can't). "
        + "Starting inside such a section needs that grant (ReadNotGranted). "
        + "compact keeps only IDs, names and kind flags, a much shorter list; a write's lastModifiedTime basis or a path needs a read without it.")]
    public Task<CallToolResult> GetHierarchy(
        [Description("OneNote object ID to start from. Omit or leave empty for all notebooks.")] string startNodeId = "",
        [Description("How deep to read: self (the start node only), children (its direct children), notebooks, sections or pages (down to that level). Defaults to notebooks.")]
        HierarchyScopeArgument scope = HierarchyScopeArgument.Notebooks,
        [Description("True to keep only ID, name, nickname, pageLevel, isInRecycleBin, isRecycleBin, isDeletedPages, locked, encrypted and readOnly on each notebook, section group, section and page: no paths, dates or colours. Defaults to false.")]
        bool compact = false,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, startNodeId ?? string.Empty, scope.ToCore(), compact, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
