using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>GetWebHyperlinkToObject</c>. Thin (AD-5): the policy is in <see cref="GetWebHyperlinkToObjectUseCase"/>.</summary>
[McpServerToolType]
public sealed class GetWebHyperlinkToObjectTool(ToolRunner runner, GetWebHyperlinkToObjectUseCase useCase)
{
    public const string Name = "get_web_hyperlink_to_object";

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
        + "Returns in meta.link a web (https) link to an object in a OneDrive or SharePoint notebook; it doesn't open it. "
        + "Call it when the user asks for a web link or a link to share, and, in the Claude desktop app's chat (where a onenote: link can't be clicked), whenever the user asks for a link, offering there too to open the page in OneNote with navigate_to; elsewhere, for \"a link\" give get_hyperlink_to_object's. "
        + "A notebook on this PC gives an empty link and the warning webLinkUnavailable. "
        + "A protected page needs the user's read grant.")]
    public Task<CallToolResult> GetWebHyperlinkToObject(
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
