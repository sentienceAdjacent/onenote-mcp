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
        "Read-only. "
        + "Lists recovery-journal entries (snapshots taken before writes and deletes), newest first, in meta.journalEntries; no page content. "
        + "Use it when a write's meta.journalEntryId is lost: pass the page's ID as objectId, or a time range. "
        + "Only an entry with snapshotKind page can be restored, with restore_from_journal(entryId). "
        + "Entries of password-protected sections are listed only with the user's read grant, and a title that may not be shown is titleHidden. "
        + "Warnings moreEntries and journalScanStopped mean the list was cut.")]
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
