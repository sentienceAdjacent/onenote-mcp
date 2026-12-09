using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>navigate_to_url</c> (story 4.7; AD-14). Thin (AD-5): the policy is in <see cref="NavigateToUrlUseCase"/>. User-visible
/// (AD-11); its annotations are <c>navigate_to</c>'s.
/// </summary>
[McpServerToolType]
public sealed class NavigateToUrlTool(ToolRunner runner, NavigateToUrlUseCase useCase)
{
    public const string Name = NavigateToUrlUseCase.OperationName;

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
        "User-visible: changes what OneNote shows, and may bring OneNote to the front. "
        + "Call only when the user explicitly asks to follow a OneNote link. "
        + "Follows a onenote: link to a page, section or notebook stored online that is open in OneNote. "
        + "With window, a handle from get_windows, only that window moves. "
        + "For a notebook on this PC, call navigate_to with the object's ID instead. "
        + "A warning (landed, landedElsewhere or landingUnconfirmed) then says \"OneNote's current page is …\". "
        + "It has a 120 s deadline; on outcomeUnknown, ask the user what OneNote shows before calling again.")]
    public Task<CallToolResult> NavigateToUrl(
        [Description("The onenote: link to follow, exactly as get_hyperlink_to_object returned it (onenote:https://…).")] string url,
        [Description("Handle of the OneNote window to follow it in, exactly as get_windows returns it. Omit to let OneNote choose.")]
        int? window = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, url ?? string.Empty, window, ct),
            cancellationToken);
}
