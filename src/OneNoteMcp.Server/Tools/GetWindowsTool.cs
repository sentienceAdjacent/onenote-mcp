using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>get_windows</c> (story 4.6; AD-14 names it by intent). Thin (AD-5): the policy is in <see cref="GetWindowsUseCase"/>.
/// Not user-visible (AD-11, spike 4.12 W2), but only on the user's request.
/// </summary>
[McpServerToolType]
public sealed class GetWindowsTool(ToolRunner runner, GetWindowsUseCase useCase)
{
    public const string Name = "get_windows";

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
        + "Lists OneNote's open windows in meta.windows: each one's handle, whether it is current (the one the user is in) or a sideNote, and the notebook, section group, section and page IDs it shows. "
        + "Call it only when the user asks, or refers to what they're looking at in OneNote (\"this page\"); never on your own. "
        + "It changes nothing on screen. "
        + "A page in a password-protected section without the user's read grant is left out, with readNotGranted. "
        + "Pass a handle as navigate_to's window (or navigate_to_url's).")]
    public Task<CallToolResult> GetWindows(CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, ct),
            cancellationToken);
}
