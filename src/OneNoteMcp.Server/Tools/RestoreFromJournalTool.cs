using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>restore_from_journal</c> (AD-8; story 2.11). Thin (AD-5): the policy is in <see cref="RestoreFromJournalUseCase"/>
/// and the write pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class RestoreFromJournalTool(ToolRunner runner, RestoreFromJournalUseCase useCase)
{
    public const string Name = "restore_from_journal";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: brings back a page as it was before an update_page_content, delete_page_content or delete_hierarchy_object, as a NEW page; it never overwrites or merges into an existing page. Call it only when the user asks to bring back a page's earlier version. "
        + "entryId is the meta.journalEntryId that write returned (or the entry ID its failure message names). Entries are kept for 30 days. "
        + "The page goes back into its own section if it still exists; else into the section at the same group/name path (warning restoredElsewhere); else into a section named Recovered directly under the notebook, created if needed (warning restoredElsewhere). "
        + "A page from a password-protected section goes back only into that section while it is still protected (ObjectNotFound otherwise; SectionLocked while it is locked); it needs no read grant. "
        + "The notebook must be open in OneNote (ObjectNotFound otherwise) and needs the user's write grant (a dialog asks the user to allow it with one click, or in the desktop chat the call fails with error.permissionRequestId for request_permission's permission form; only the user can grant, never run the grant command yourself). "
        + "Attachments and media files the entry kept a copy of (a delete's entry) are sent from a new temporary copy the server makes and deletes afterwards. Images missing from the snapshot, and attachments and media files with no kept copy whose own temporary copy is gone, aren't restored: warning binaryMissing, with counts. The new page is then re-read once: if any image, attachment or media file was sent, binaryMissing also counts those that aren't on it (look at the page before adding one again; ink and text aren't checked), readBackDiffers names a line whose style OneNote changed or didn't apply (each line's style and quickStyleIndex compared with what was sent, by position, as \"Outline n, line m\" or \"the title, line m\"; the CSS property with the values sent and read back; counts only for a password-protected section's entry), and readBackFailed means it couldn't be re-read (the restore stands: don't repeat it). Only page entries can be restored: a section's or section group's entry from delete_hierarchy_object returns NotSupported, saying where it went (its notebook's recycle bin). "
        + "Colours: when OneNote's page background is dark, the server briefly switches it to light for the write call, so the page's colours are kept (the user's setting keepColoursInDarkMode, on by default, changed with the plugin option in Claude Code or in settings.json; with it off, OneNote changes some colours a restore sends: a changed line colour is reported as readBackDiffers, a colour inside the text never). Warnings coloursMayChange and pageBackgroundLeftLight as for update_page_content. "
        + "If the content write fails after the page was created, the error names the new, possibly empty page: ask the user to delete it before retrying. If the call fails with outcomeUnknown: true, re-read the section's pages before trying again. "
        + "Success: {ok:true, meta:{correlationId, pageId, parentId}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> RestoreFromJournal(
        [Description("The journal entry's ID (a GUID): meta.journalEntryId from update_page_content, delete_page_content or delete_hierarchy_object.")] string entryId,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, entryId ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
