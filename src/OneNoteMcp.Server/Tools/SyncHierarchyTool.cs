using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>SyncHierarchy</c> (story 4.3). Thin (AD-5): the policy is in <see cref="SyncHierarchyUseCase"/>. Not user-visible, but only on the user's request (AD-11).</summary>
[McpServerToolType]
public sealed class SyncHierarchyTool(ToolRunner runner, SyncHierarchyUseCase useCase)
{
    public const string Name = "sync_hierarchy";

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
        "Asks OneNote to sync a notebook, section group, section or page with where it is stored. "
        + "Call only when the user asks for a sync; never on your own, after a write or otherwise. "
        + "It changes no content and nothing on screen. ok means OneNote accepted the request, not that a sync ran or finished: every ok carries the warning syncRequested; tell the user they can check it under File > Info > View Sync Status. "
        + "It has a 120 s deadline; an outcomeUnknown is never retried.")]
    public Task<CallToolResult> SyncHierarchy(
        [Description("OneNote ID of the notebook, section group, section or page to sync.")] string hierarchyId,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, hierarchyId ?? string.Empty, ct),
            cancellationToken);
}
