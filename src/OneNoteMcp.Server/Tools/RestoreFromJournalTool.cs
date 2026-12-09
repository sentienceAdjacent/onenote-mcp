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
        "Writes to OneNote: brings back a page as it was before an update_page_content, delete_page_content or delete_hierarchy_object, as a NEW page; it never overwrites a page. "
        + "Call only when the user asks to bring back a page's earlier version. entryId is that write's meta.journalEntryId (list_journal finds a lost one). "
        + "The page goes back into its own section if it still exists, else elsewhere (warning restoredElsewhere). "
        + "Warning binaryMissing counts images and files that didn't come back. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the section's pages before trying again.")]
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
