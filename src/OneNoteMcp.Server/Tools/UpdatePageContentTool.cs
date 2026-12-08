using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>UpdatePageContent</c>. Thin (AD-5): the policy is in <see cref="UpdatePageContentUseCase"/> and the write pipeline
/// (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class UpdatePageContentTool(ToolRunner runner, UpdatePageContentUseCase useCase)
{
    public const string Name = "update_page_content";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: changes a page with OneNote 2013 page XML. Call it only when the user asks to change a page. "
        + "Read the page first with get_page_content and pass its meta.basis unchanged as basis: a page changed since that read fails with StaleWrite (re-read, then redo the change); if only the page's date moved and its pageHash still matches, the write goes through with the warning dateMoved, which needs no action. Without basis the write runs with the warning noBasis. "
        + "The XML's root is one:Page with the page's ID. OneNote merges it into the page: an Outline sent with its objectID replaces that Outline's whole OE list, so send every OE get_page_content shows under it (nested and table-cell OEs too, with their objectIDs) and name the OEs to delete in removeObjectIds; leaving one out fails with InvalidArgument. "
        + "An Outline or OE sent without an objectID is added. An OE can't move between Outlines: send it without its objectID where it should go and name it for removal where it was. Outlines you don't send are kept. "
        + "The z (stacking order) of each one:Position isn't written: the server leaves it out, so resending an Outline as read doesn't re-stack the page. "
        + "Styles and note tags: OneNote reads each quickStyleIndex and one:Tag index against the definitions in the XML you send, so the server adds every one:QuickStyleDef and one:TagDef your content uses and your XML lacks, copied unchanged from the page (indexes are never renumbered); an index neither your XML nor the page defines fails with InvalidArgument. To use one of OneNote's styles, take the index of the page's QuickStyleDef with its name: Title is PageTitle, Heading 1 to Heading 6 are h1 to h6, Citation is cite, Quote is blockquote, Code is code, Normal is p. "
        + "The page's notebook needs the user's write grant (a dialog asks the user, or in the desktop chat the call fails with error.permissionRequestId for request_permission's permission form; only the user can grant, never run the grant command yourself). "
        + "A file on disk (an image or attachment) goes by its full local path; inline one:Data (base64) only for a small image you already have as data, or, if the user agrees, on a client that can't show dialogs. A file path in the XML (an InsertedFile, or a path or pathSource) that isn't already on that same element (an attachment's pathCache from your own get_page_content read counts as already there) must be a full local path, and the user confirms it in a dialog (in the desktop chat, in the permission form: the call fails with WriteNotGranted and error.permissionRequestId; call request_permission with it, then retry the same call); otherwise the call fails with WriteNotGranted, or InvalidArgument for a network, device or relative path. No DOCTYPE (InvalidXml). For now one:HTMLBlock fails with InvalidArgument, and so does text whose HTML uses a tag or attribute beyond OneNote's own formatting (a, b, br, cite, code, del, em, font, i, ins, p, s, small, span, strike, strong, sub, sup, u; style, lang, dir, href on a, face/size/color on font), a comment (except an equation in OneNote's own form, <!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\">...</math><![endif]-->, holding MathML presentation markup with no URL: send one back as read, or write a new one), a CSS function in style other than rgb()/hsl(), or a link of any other kind than these, which are allowed: an absolute http, https or mailto URL; an in-page onenote:# link; an onenote: link to a OneDrive or SharePoint notebook; an onenote: link to a notebook on a local drive or a network share (onenote:///C:/..., onenote:///\\\\server\\share\\..., or OneNote's copied onenote:Section.one#...&base-path=... form); a file link (file:///C:/... or file://server/share/...). A new file link, or a new link to a network share, that no text on the page already has asks the user in the same dialog as a file path (WriteNotGranted if they decline or the client can't show it); a new link to a local-drive notebook doesn't. "
        + "In a password-protected section you have no read grant for, the basis may carry only lastModifiedTime and the XML only new content (no objectIDs, no removeObjectIds; no attribute on one:Page but ID; directly under it only Outline, Image, InkDrawing, InsertedFile, MediaFile, QuickStyleDef and TagDef, so no Title, PageSettings or Meta), else ReadNotGranted; there the server adds no definitions, so send a QuickStyleDef or TagDef for every index your content uses, else InvalidArgument; the result then has no meta.basis and a readBackWithheld warning. "
        + "Every write first saves the page to the recovery journal: meta.journalEntryId is that entry, which restore_from_journal can bring back as a new page if the user asks. Afterwards the page is re-read: readBackDiffers names an attribute OneNote changed or didn't apply (for a style, the CSS property with the values sent and read back; colours compare by value, and the font OneNote adds isn't reported) or an OE it re-created under a new objectID (an OE holding a table, sent with its objectID, always comes back under a new one: that is expected, so use the new ID), imageLost an image gone from a sent Outline, mediaLost a recording or other media file gone from one (re-read the page before adding it again), readBackFailed a re-read that failed. Only what you sent is counted: a recording or image you leave out of the XML isn't reported. "
        + "Colours: when OneNote's page background is dark, the server briefly switches it to light for the write call, so the colours you send are kept (the user's setting keepColoursInDarkMode, on by default, changed with the plugin option in Claude Code or in settings.json; with it off, OneNote changes some colours a write sends, and the read-back reports a changed paragraph colour as readBackDiffers but not a colour inside the text). Warning coloursMayChange: the switch couldn't be made, so some colours may be stored differently; pageBackgroundLeftLight: the background couldn't be switched back and may stay light (tell the user, relay userAction). "
        + "When OneNote's page background is dark and the page is on screen, OneNote draws it white after such a write, so the server then shows the next page of its section (the one before, for its last page; for the only page of a section, a neighbouring section) and then the written page again in each window showing it; this may bring OneNote forward. Warning pageNotRedrawn: that couldn't be done, so the page may look white, or a window may be left on the other page or section (tell the user, relay userAction). "
        + "meta.basis is the page's new basis for the next write. If the call fails with outcomeUnknown: true, re-read the page before trying again. "
        + "Success: {ok:true, meta:{correlationId, basis?, journalEntryId}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> UpdatePageContent(
        [Description("OneNote ID of the page to change.")] string pageId,
        [Description("The change as OneNote 2013 page XML: a one:Page root whose ID is pageId, holding the Outlines (and title) to change or add.")] string xml,
        [Description("meta.basis from the get_page_content read the change is based on, unchanged.")] PageBasisArgument? basis = null,
        [Description("objectIDs of OEs to delete: each must be inside an Outline this call sends, and is left out of it. Its nested OEs go with it.")] string[]? removeObjectIds = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, xml ?? string.Empty, basis?.ToCore(), removeObjectIds, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
