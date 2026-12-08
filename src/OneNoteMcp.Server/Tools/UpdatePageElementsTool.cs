using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>update_page_elements</c> (#295). Thin (AD-5): the policy is in <see cref="UpdatePageElementsUseCase"/> and the write
/// pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class UpdatePageElementsTool(ToolRunner runner, UpdatePageElementsUseCase useCase)
{
    public const string Name = "update_page_elements";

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
        "Writes to OneNote: changes single lines (OEs) and table rows of a page by objectID, without resending the page. Call it only when the user asks to change a page. "
        + "Each edit is {op, target, xml}: replace an OE with one OE (its nested lines are kept; a table cell's text is an OE, so a cell edit is a replace; the OE that holds a table can't be replaced); "
        + "insertBefore or insertAfter an OE or a row; append an OE to an Outline, an OE or a table cell (one:Cell objectID), or a row to a table (one:Table objectID); remove an OE (with its nested lines; the OE holding a table removes the table) or a row. "
        + "xml is one one:OE or one:Row that declares the 2013 namespace itself (xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"), with no objectID but a replace's own on its root; a new row has one one:Cell per column. Take a replace's xml from a full or compact get_page_content read, not from a Markdown one, or its formatting is lost. "
        + "Edits apply in order, all or none; inserts at one anchor land in edit order; an element can be replaced or removed once per call, and edits can't name elements the same call inserts. The page title can't be edited here. Removing the last OE of an Outline, the last OE of a cell or the last row of a table fails with InvalidArgument, saying what to do instead. "
        + "basis: pass meta.basis from get_page_content (or the previous write); only the hashes of the elements you replace or remove are compared (StaleWrite if one changed since; InvalidArgument if the basis lacks one). The date isn't compared: if it moved, the write goes through with the warning dateMoved, which needs no action. "
        + "The server rebuilds each Outline you touch from the page as it is now and sends only those Outlines, so lines added elsewhere meanwhile are kept. OneNote marks every line of a rewritten Outline as last changed by this user, even lines you didn't edit; Outlines you don't touch are left alone. "
        + "OneNote gives the OE holding a table a new objectID whenever its Outline is written, and may do the same to other elements: meta.replacedObjectIds maps every element of a rewritten Outline whose ID changed (OEs, tables, rows, cells) from its old ID to its new one (use the new ones). meta.newObjectIds has one entry per insert, in edit order: the new element's objectID and, in descendantIds, a row's cells and their OEs (null if it wasn't found, with readBackDiffers). meta.basis carries the page's date and pageHash and the hashes of only what changed: merge them into the basis you hold. "
        + "The same checks as update_page_content apply: the notebook's write grant, the HTML allowlist, file paths and links confirmed by the user, styles and tags added from the page, the recovery journal (meta.journalEntryId), the read-back warnings, dark-background colours and redraw. "
        + "In a password-protected section you have no read grant for, it fails with ReadNotGranted: read the page first. If the call fails with outcomeUnknown: true, re-read the page before trying again. "
        + "Success: {ok:true, meta:{correlationId, basis?, journalEntryId, newObjectIds?, replacedObjectIds?}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> UpdatePageElements(
        [Description("OneNote ID of the page to change.")] string pageId,
        [Description("The edits, applied in order: each {op, target, xml?}.")] PageElementEditArgument[] edits,
        [Description("meta.basis from the read the edits are based on; it needs the hashes of the elements replaced or removed.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, pageId ?? string.Empty, [.. (edits ?? []).Select(e => (e ?? new PageElementEditArgument()).ToCore())], basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
