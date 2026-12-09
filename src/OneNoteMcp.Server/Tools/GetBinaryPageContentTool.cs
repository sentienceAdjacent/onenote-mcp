using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>GetBinaryPageContent</c>. Thin (AD-5): the policy is in <see cref="GetBinaryPageContentUseCase"/>.</summary>
[McpServerToolType]
public sealed class GetBinaryPageContentTool(ToolRunner runner, GetBinaryPageContentUseCase useCase)
{
    public const string Name = "get_binary_page_content";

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
        + "Returns one binary object of a page, such as an image, base64 in meta.binary. "
        + "Take callbackID from the object's one:CallbackID in get_page_content's default XML (includeBinary false). "
        + "No binary on this PC (an online notebook's image not yet downloaded) or a wrong callbackID gives ok with the warning binaryUnavailable; it never fetches the image (navigate_to, if the user asks, makes OneNote download it). "
        + "A page in a password-protected section needs the user's read grant (ReadNotGranted: relay userAction).")]
    public Task<CallToolResult> GetBinaryPageContent(
        [Description("OneNote ID of the page.")] string pageId,
        [Description("The callbackID of the binary object, from its one:CallbackID element in get_page_content's default XML (includeBinary false).")] string callbackId,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, callbackId ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
