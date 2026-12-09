using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>FindMeta</c>. Thin (AD-5): the policy is in <see cref="FindMetaUseCase"/>.</summary>
[McpServerToolType]
public sealed class FindMetaTool(ToolRunner runner, FindMetaUseCase useCase)
{
    public const string Name = "find_meta";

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
        + "Finds pages carrying a one:Meta element of the given name (case-sensitive), unindexed pages included. "
        + "Its hierarchy XML returns only the matching pages and the notebooks, section groups and sections they're in, under the start node; removed pages are listed in meta.filtered. "
        + "Give exactly one of startNodeId or fromRoot: true. "
        + "Results may be incomplete (a syncing notebook can lack pages): say so. "
        + "Sections without the user's read grant aren't searched: their IDs are in meta.withheld, with a readNotGranted warning.")]
    public Task<CallToolResult> FindMeta(
        [Description("The one:Meta name to find, compared exactly.")] string name,
        [Description("OneNote ID of the notebook, section group or section to search under. Leave empty only with fromRoot: true.")] string startNodeId = "",
        [Description("True to search every open notebook. Only with an empty startNodeId. Defaults to false.")] bool fromRoot = false,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, name ?? string.Empty, startNodeId ?? string.Empty, fromRoot, ct),
            cancellationToken);
}
