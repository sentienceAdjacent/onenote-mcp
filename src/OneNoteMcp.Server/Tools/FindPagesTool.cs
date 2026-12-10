using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>FindPages</c>. Thin (AD-5): the policy is in <see cref="FindPagesUseCase"/>.</summary>
[McpServerToolType]
public sealed class FindPagesTool(ToolRunner runner, FindPagesUseCase useCase)
{
    public const string Name = "find_pages";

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
        + "Full-text search: every query term must be in a page's title or text, ignoring case, unindexed pages too. "
        + "Its XML returns only the matching pages and the notebooks, section groups and sections they're in; meta.filtered: removed pages. "
        + "meta.snippets: up to 200 characters around the match per page read; none for title matches or protected sections. "
        + "titleOnly: true matches titles only, reading no page: fast. "
        + "Give exactly one of startNodeId or fromRoot: true. "
        + "Results may be incomplete: say so. "
        + "Protected sections without a read grant aren't searched: meta.withheld, readNotGranted.")]
    public Task<CallToolResult> FindPages(
        [Description("The words to search for, separated by spaces. Every word must appear on a page for it to match.")] string query,
        [Description("OneNote ID of the notebook, section group or section to search under. Leave empty only with fromRoot: true.")] string startNodeId = "",
        [Description("True to search every open notebook. Only with an empty startNodeId. Defaults to false.")] bool fromRoot = false,
        [Description("True to match page titles only, without reading any page: much faster. Use it first when the user names a page. Defaults to false.")] bool titleOnly = false,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, query ?? string.Empty, startNodeId ?? string.Empty, fromRoot, titleOnly, ct),
            cancellationToken);
}
