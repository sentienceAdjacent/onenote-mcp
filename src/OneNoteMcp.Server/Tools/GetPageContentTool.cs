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
        "Read-only. Returns a page's XML in the OneNote 2013 schema, unchanged. Binary content (image and attachment data) is left out unless includeBinary is true. "
        + "meta.basis {lastModifiedTime, pageHash, elementHashes} records the version of the page that was read, and is the same whatever includeBinary is; pass it back unchanged on a later write to this page, so a write against a page that changed since is refused. "
        + "With includeBinary, images whose binary isn't on this PC (a notebook stored online that hasn't downloaded them) are missing from the XML: their count is in meta.binaryUnavailable, with a warning with code binaryUnavailable. "
        + "Image binaries can also be read one at a time with get_binary_page_content and the callbackID from the image's one:CallbackID element, which appears only in the default XML (includeBinary false); with includeBinary the binary is inline in one:Data instead. "
        + "With compact true, the author and time attributes (author, authorInitials, authorResolutionID, lastModifiedBy, lastModifiedByInitials, lastModifiedByResolutionID, creationTime, lastModifiedTime) are cut, each with the whitespace before it, from every element below one:Page, which makes a large page much shorter; one:Page keeps all its attributes and every other byte is unchanged. meta.basis is the same as without compact, so a write can still pass it back. "
        + "With format \"markdown\" (default \"xml\"), the page comes as Markdown in the field markdown instead of xml, for reading only (no write takes Markdown): the title as # lines, each Outline as a line holding only its marker, each OE as a line (two spaces of indent per level, - for a bullet, its number for a numbered item, # marks for a heading style), each table row as a | line with a delimiter row after the first, and images, files, recordings, ink, equations and other objects as placeholders such as [image]. "
        + "Each line ends with one marker <!--id:OBJECTID--> naming its element's objectID (an Outline, an OE, a table row, the table on its delimiter row, or a page-level object); page text never forms a marker, because every < in it is written &lt;, and Markdown's special characters in it are escaped with a backslash. "
        + "Use the markers as update_page_elements targets: an OE's or a row's for insertBefore, insertAfter and remove; an Outline's, an OE's or a table's (on its delimiter row, for a row) for append. The title's and a page-level object's markers only name them: they can't be targets. A cell has no marker: edit cells from an XML read. A replace needs the OE's XML from an XML read (format xml, or compact, or read_result on an oversized XML read): the Markdown drops formatting, tags, styles and objects, so a replace built from it would drop them too. "
        + "With format markdown, meta.basis is {lastModifiedTime, pageHash}, plus elementHashes only when includeHashes is true; includeBinary and compact can't be combined with it (InvalidArgument). A large Markdown result is parted by line: its index lists line refs (/0, /1, …), and each part's elementHashes, when asked for, are those of the lines it holds. "
        + "A page in a password-protected section needs the user's read grant: the user may be shown a dialog to grant it, and without a grant the call fails with ReadNotGranted, whose userAction says how the user grants it (you can't grant it yourself). "
        + "When such a page holds an attached file or a recording, a warning with code fileCopyMayRemain says OneNote may have left an unencrypted copy of it on this PC, which the server can't remove: tell the user. "
        + ToolMetaKeys.LargeResultNote
        + "Success: {ok:true, xml (or markdown), meta:{correlationId, basis, binaryUnavailable?}, warnings:[{code, message, userAction?}]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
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
