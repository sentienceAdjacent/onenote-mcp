using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>restore_from_recycle_bin</c> (story 3.5; AD-8). Thin (AD-5): the policy is in
/// <see cref="RestoreFromRecycleBinUseCase"/> and the write pipeline (AD-7); the envelope comes from
/// <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class RestoreFromRecycleBinTool(ToolRunner runner, RestoreFromRecycleBinUseCase useCase)
{
    public const string Name = "restore_from_recycle_bin";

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
        "Writes to OneNote: brings a soft-deleted page or section back out of its notebook's recycle bin. "
        + "Call only when the user asks to restore something deleted. objectId is its ID in the recycle bin (get_hierarchy scope pages shows it). "
        + "It goes to parentId, or back where it was deleted from, found in the journal; with no journal entry (deleted in OneNote, or older than the journal's retention period), ask the user where and pass parentId. "
        + "A restored page gets a NEW ID (meta.objectId). "
        + "Needs the write grant. "
        + "On outcomeUnknown, re-read the target and the recycle bin first.")]
    public Task<CallToolResult> RestoreFromRecycleBin(
        [Description("OneNote ID of the page in Deleted Pages, or of the section in the recycle bin.")] string objectId,
        [Description("OneNote ID of where it goes: a section for a page; a notebook or section group for a section (in another notebook, it is restored in its own notebook and then moved). Leave it out to restore it where it was deleted from; a password-protected section always goes there.")] string? parentId = null,
        [Description("The journal entry ID (a GUID) to restore from, from the candidates a refusal listed. Leave it out otherwise.")] string? entryId = null,
        [Description("Where the item goes, from 1: among the target section's pages for a page (before the page now there, a top-level page), among the target's sections for a section. Leave it out to put it last; in a password-protected section a page's position needs a read grant.")] int? position = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.RestoreAsync(context, objectId ?? string.Empty, parentId, entryId, position, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
