using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>GetPageContent</c>. Thin (AD-5): the policy is in <see cref="GetPageContentUseCase"/>.</summary>
[McpServerToolType]
public sealed class GetPageContentTool(ToolRunner runner, GetPageContentUseCase useCase)
{
    public const string Name = "get_page_content";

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
        + "Returns a page's XML in the OneNote 2013 schema, unchanged, without binary data unless includeBinary. meta.basis records the version read: pass it back unchanged as basis on a later write to this page. compact cuts author and time attributes for a shorter read (same basis). format markdown gives a read-only Markdown view with one objectID marker per line, usable as update_page_elements targets; a replace needs XML from an XML read. "
        + "A page in a password-protected section needs the user's read grant (ReadNotGranted: relay userAction); warning fileCopyMayRemain there: tell the user.")]
    public Task<CallToolResult> GetPageContent(
        [Description("OneNote ID of the page.")] string pageId,
        [Description("True to include binary content (base64 one:Data) in the XML. Defaults to false.")] bool includeBinary = false,
        [Description("True to cut the author and time attributes below one:Page, for a shorter read. Defaults to false.")] bool compact = false,
        CancellationToken cancellationToken = default,
        [Description("xml (the default) for the page's XML; markdown for the page as Markdown with one objectID marker per line, for reading only. Can't be combined with includeBinary or compact.")]
        PageFormatArgument format = PageFormatArgument.Xml,
        [Description("With format markdown, true to add meta.basis.elementHashes (about 100 characters per line). Defaults to false. An XML read always carries them.")]
        bool includeHashes = false,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, includeBinary, compact, format.ToCore(), includeHashes, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
