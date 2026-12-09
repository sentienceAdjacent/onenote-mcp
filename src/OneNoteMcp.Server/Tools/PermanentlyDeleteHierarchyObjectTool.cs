using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>DeleteHierarchy</c> with <c>permanent=true</c> (story 5.6; 5.5 plan Q1 b: soft and permanent deletes are separate
/// tools). Thin (AD-5): the policy is in <see cref="PermanentDeleteUseCase"/> and the write pipeline (AD-7); the envelope
/// comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class PermanentlyDeleteHierarchyObjectTool(ToolRunner runner, PermanentDeleteUseCase useCase)
{
    public const string Name = "permanently_delete_object";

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
        "Writes to OneNote: deletes a page, a section or an empty section group for good, skipping the recycle bin. "
        + "Call only when the user explicitly asks to delete something for good, and ask in the chat and wait for a yes first. "
        + "Pass basis from your read (a page's meta.basis without elementHashes; a section's lastModifiedTime). "
        + "It needs the write grant and the user's permanent-delete permission, asked in a dialog or the permission form (call request_permission with error.permissionRequestId, then retry). "
        + "A copy is saved first. "
        + "On outcomeUnknown, re-read the hierarchy first.")]
    public Task<CallToolResult> PermanentlyDeleteHierarchyObject(
        [Description("OneNote ID of the page, section or section group to delete permanently.")] string objectId,
        [Description("The read the delete is based on: {lastModifiedTime, pageHash} from get_page_content's meta.basis for a page, {lastModifiedTime} from get_hierarchy for a section or section group.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, objectId ?? string.Empty, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
