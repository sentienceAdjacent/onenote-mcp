using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>GetHyperlinkToObject</c>. Thin (AD-5): the policy is in <see cref="GetHyperlinkToObjectUseCase"/>.</summary>
[McpServerToolType]
public sealed class GetHyperlinkToObjectTool(ToolRunner runner, GetHyperlinkToObjectUseCase useCase)
{
    public const string Name = "get_hyperlink_to_object";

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
        + "Returns in meta.link a onenote: link to a notebook, section group, section, page or object on a page; it doesn't open it. "
        + "This is the link to give when the user asks for a link: it opens in the OneNote app. "
        + "In the Claude desktop app's chat a onenote: link shows as plain text that can't be clicked, so there, when the user asks for a link, offer to open the page in OneNote with navigate_to (only if they say yes) and give the web link from get_web_hyperlink_to_object. "
        + "A protected page needs the user's read grant.")]
    public Task<CallToolResult> GetHyperlinkToObject(
        [Description("OneNote ID of the notebook, section group, section or page.")] string hierarchyId,
        [Description("objectID of an element on that page, such as an outline or paragraph. Omit or leave empty to link to the hierarchy object itself.")]
        string pageContentObjectId = "",
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, hierarchyId ?? string.Empty, pageContentObjectId ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
