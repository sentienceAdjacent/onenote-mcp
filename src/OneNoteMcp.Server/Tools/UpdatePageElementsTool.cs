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
        "Writes to OneNote: changes lines (OEs) and table rows by objectID. "
        + "Call only when the user asks to change a page. "
        + "Each edit is {op, target, xml}, op replace, insertBefore, insertAfter, append or remove; all or none. "
        + "Pass meta.basis from your last read or write; merge the result's in and use meta.replacedObjectIds. "
        + "When OneNote's page background is dark and the page is on screen, the server then shows the next page (for a section's only page, a neighbouring section) and the written page again; this may bring OneNote forward (pageNotRedrawn if it couldn't). "
        + "On outcomeUnknown, re-read first.")]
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
