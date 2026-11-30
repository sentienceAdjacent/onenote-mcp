using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>list_journal</c>: the server-side tool that lists recovery-journal entries (AD-8; AD-14 <c>verb_noun</c>; backlog 27). Thin (AD-5).</summary>
[McpServerToolType]
public sealed class ListJournalTool(ToolRunner runner, ListJournalUseCase useCase)
{
    public const string Name = "list_journal";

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
        "Read-only. Lists recovery-journal entries (the snapshots taken before writes and deletes), newest first, in meta.journalEntries. Use it when a write's meta.journalEntryId is lost: pass the page's ID as objectId, or a time range. It returns no page content and changes nothing. "
        + "Each entry: {entryId, operation (the tool that wrote), operationClass, snapshotKind, objectId, notebookName, parentNamePath, takenAtUtc, binaryComplete, recycleBinId?, and title or titleHidden}. Only an entry with snapshotKind page can be restored, with restore_from_journal(entryId). "
        + "title (cut to 1,000 characters; empty for an untitled entry) is shown only when the entry's section is found unprotected in an open notebook now; otherwise titleHidden is protectedSection (password-protected at the snapshot or now) or notChecked (the notebook isn't open, the section wasn't found, or OneNote couldn't be read: warning titlesNotChecked). "
        + "Entries of sections that are password-protected, at the snapshot or now, are listed only while the user's read grant for that section is held. With no startTime or endTime, the warning readNotGranted says that some in the journal were left out, whatever objectId and limit are; never how many. With one, nothing is said about it. It never opens a dialog. "
        + "A list that was cut (limit, or size) has the warning moreEntries, and one that ran out of time has journalScanStopped; whose advice gives the endTime to call again with, when there is one. The warning journalEntriesSkipped says some entry files couldn't be read (again only with no time range). "
        + "Entries are kept for 30 days by default. "
        + "Success: {ok:true, meta:{correlationId, journalEntries}, warnings:[{code, message, userAction?}]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> ListJournal(
        [Description("Only entries whose objectId, recycleBinId or parent section (or other parent) is exactly this OneNote ID. IDs change when a notebook is reopened, so an older entry may hold another one; then use a time range. Leave empty for any.")] string objectId = "",
        [Description("Only entries taken at or after this UTC ISO 8601 date and time, such as 2026-11-29T14:30:00Z. Leave empty for no start.")] string startTime = "",
        [Description("Only entries taken at or before this UTC ISO 8601 date and time. Leave empty for no end.")] string endTime = "",
        [Description("The most entries to list, 1 to 200. Defaults to 50.")] int limit = ListJournalUseCase.DefaultLimit,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, objectId ?? string.Empty, startTime ?? string.Empty, endTime ?? string.Empty, limit, ct),
            cancellationToken);
}
