using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>list_protected_pages</c> (backlog 38; AD-14 <c>verb_noun</c>, no COM method of its own): a protected section's page IDs and
/// dates, without a read grant. Thin (AD-5): the policy is in <see cref="ListProtectedPagesUseCase"/>.
/// </summary>
[McpServerToolType]
public sealed class ListProtectedPagesTool(ToolRunner runner, ListProtectedPagesUseCase useCase)
{
    public const string Name = "list_protected_pages";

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
        + "Lists every page of a password-protected section by ID and date only, in meta.pageDates [{pageId, lastModifiedTime}], sorted by pageId. "
        + "It needs no read grant and never asks; it never gives titles, text or levels (get_page_content does, with the user's grant). "
        + "A locked section lists nothing (warning sectionLocked); an unprotected one is InvalidArgument (use get_hierarchy). "
        + "The dates are hierarchy dates: a write basis built from them may get a spurious StaleWrite, so prefer get_page_content's meta.basis.")]
    public Task<CallToolResult> ListProtectedPages(
        [Description("OneNote ID of the protected section, from its one:Section element in get_hierarchy.")] string sectionId,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, sectionId ?? string.Empty, ct),
            cancellationToken);
}
