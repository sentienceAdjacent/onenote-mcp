using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// A delete's <c>basis</c> argument (story 5.5): AD-17's basis closed to <c>{lastModifiedTime?, pageHash?}</c>, since a
/// delete compares no element hash. For a page both come from <c>get_page_content</c>'s <c>meta.basis</c>; for a section or
/// section group only <c>lastModifiedTime</c>, from its element in <c>get_hierarchy</c>.
/// </summary>
public sealed record DeleteBasisArgument(
    [property: Description("A page's meta.basis.lastModifiedTime from get_page_content, or a section's or section group's lastModifiedTime attribute from get_hierarchy, unchanged.")] string? LastModifiedTime = null,
    [property: Description("A page's meta.basis.pageHash from get_page_content, unchanged. Never for a section or section group.")] string? PageHash = null)
{
    public PageWriteBasis ToCore() => new(LastModifiedTime, PageHash);
}

/// <summary>
/// <c>delete_hierarchy_object</c>: <c>DeleteHierarchy</c> to the recycle bin (Phill, 2026-11-13, 5.5 plan Q1 (b); story
/// 5.6's permanent delete is a tool of its own). Thin (AD-5): the policy is in <see cref="SoftDeleteUseCase"/> and the write
/// pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>, so the tool never throws.
/// </summary>
[McpServerToolType]
public sealed class DeleteHierarchyObjectTool(ToolRunner runner, SoftDeleteUseCase useCase)
{
    public const string Name = SoftDeleteUseCase.OperationName;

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
        "Writes to OneNote: moves a page, section or section group to its notebook's recycle bin, where the user can restore it. "
        + "Call only when the user asks to delete one. "
        + "Pass basis from your read: a page's meta.basis without elementHashes, or a section's or group's lastModifiedTime from get_hierarchy; StaleWrite means re-read and decide again. "
        + "A page gets a new ID there (meta.recycleBinId). "
        + "Refused: a notebook, a page with subpages, a page in a password-protected section. "
        + "Saves a journal entry first (meta.journalEntryId). "
        + "On outcomeUnknown, re-read the hierarchy first.")]
    public Task<CallToolResult> DeleteHierarchyObject(
        [Description("OneNote ID of the page, section or section group to delete.")] string objectId,
        [Description("The basis the delete is based on: {lastModifiedTime, pageHash} for a page, {lastModifiedTime} for a section or section group.")] DeleteBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, objectId ?? string.Empty, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
