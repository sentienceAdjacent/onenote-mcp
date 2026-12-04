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
        "Read-only. Lists every page of a password-protected section (or a section protected by its location) by ID and date only, in meta.pageDates as [{pageId, lastModifiedTime}], sorted by pageId, not in OneNote's order. "
        + "It needs no read grant and never asks for one; with a grant the list is the same. It never gives a page's title, text or level: read those with get_page_content, which asks the user for the section's read grant. "
        + "A locked section lists nothing (an empty list, with a sectionLocked warning). A section that isn't protected is InvalidArgument: use get_hierarchy for it. "
        + "lastModifiedTime is the page's date in the hierarchy, not the page XML's date that get_page_content's meta.basis gives; the two can differ, so a write basis built from this one may fail with StaleWrite even though nothing changed (then read the page and use its meta.basis). "
        + "When the list is too long to return whole, it comes as meta.pageDatesCount and meta.pageDatesResultId instead: read it (a JSON array of the same items) with read_result(pageDatesResultId, ref \"/\", offset). "
        + "Success: {ok:true, meta:{correlationId, pageDates (or pageDatesCount and pageDatesResultId)}, warnings:[{code, message, userAction?}]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> ListProtectedPages(
        [Description("OneNote ID of the protected section, from its one:Section element in get_hierarchy.")] string sectionId,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, sectionId ?? string.Empty, ct),
            cancellationToken);
}
