using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Story 3.6: a section merged into another (epic 3 E6; AD-14: named after its COM method, <c>MergeSections</c>). Thin
/// (AD-5): the policy is in <see cref="MergeSectionsUseCase"/> and the write pipeline (AD-7); the envelope comes from
/// <see cref="ToolRunner"/>, so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class MergeSectionsTool(ToolRunner runner, MergeSectionsUseCase useCase)
{
    public const string Name = "merge_sections";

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
        "Writes to OneNote: copies every page of section sourceId to the end of section destinationId, in the same or another open notebook; the source is kept (meta.pageIds lists the copies). "
        + "Call it when the user asks to merge sections or to copy every page of one section into another (never re-create pages with create_page for that: formatting, images and tables would be lost). "
        + "Pass the source's lastModifiedTime from get_hierarchy as basis; merging twice copies twice. "
        + "Both notebooks need the write grant. "
        + "On outcomeUnknown, read the destination and remove partial copies before any retry.")]
    public Task<CallToolResult> MergeSections(
        [Description("OneNote ID of the section whose pages are copied. It stays as it was.")] string sourceId,
        [Description("OneNote ID of the section the copies go into, at its end.")] string destinationId,
        [Description("{lastModifiedTime} of the source section, unchanged from a get_hierarchy read (the lastModifiedTime attribute of its one:Section element). Nothing else.")] PageBasisArgument? basis = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.MergeAsync(context, sourceId ?? string.Empty, destinationId ?? string.Empty, basis?.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
