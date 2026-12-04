using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>list_protected_pages</c> (AD-21 Page dates; backlog 38, Phill, Inbox, 2026-12-04, Q1-Q5): a <c>Read</c> tool that lists
/// every page of an unlocked protected section by ID and date only, without a read grant and never asking for one.
/// <list type="bullet">
/// <item>One <c>GetHierarchy</c> of the section at <c>pages</c> scope. The date is each page's hierarchy
/// <c>lastModifiedTime</c>, as OneNote wrote it (Q2): no page is read.</item>
/// <item>Only <c>ID</c> and <c>lastModifiedTime</c> are taken from each <c>one:Page</c>: no title, level or other attribute,
/// and no child element (Q4). The list is sorted by ID, ordinally, never in OneNote's order (Q3).</item>
/// <item>Sections protected by path count as protected, the same as marked ones (Q5).</item>
/// <item>A locked section lists nothing, with a <c>sectionLocked</c> warning. A section that isn't protected, or an ID that
/// isn't a section's, is <see cref="ErrorCode.InvalidArgument"/>.</item>
/// <item>A read grant changes nothing: the list is the same with or without one.</item>
/// </list>
/// A list too long for the text block moves to a stored result of its own (AD-20; <c>meta.pageDatesCount</c> and
/// <c>meta.pageDatesResultId</c>), so no ID is lost.
/// </summary>
public sealed class ListProtectedPagesUseCase(IOneNoteGateway gateway, ReadAccess access) : IUseCase
{
    public ListProtectedPagesUseCase(IOneNoteGateway gateway)
        : this(gateway, ReadAccess.WithoutStoredGrants(gateway))
    {
    }

    /// <summary>The <c>userAction</c> for a section that isn't protected.</summary>
    public const string NotProtectedUserAction =
        "This section isn't protected, so list its pages with get_hierarchy (startNodeId: the section's ID, scope: pages), which gives their titles too.";

    public const string NotASectionUserAction =
        "Pass the ID of a password-protected section, from its one:Section element in get_hierarchy.";

    public OperationClass Class => OperationClass.Read;

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string sectionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrEmpty(sectionId))
        {
            throw Invalid("The argument sectionId is empty, so nothing was read.", NotASectionUserAction);
        }

        var xml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Pages, ct).ConfigureAwait(false);
        var section = XmlReads.Readable(() => HierarchyNode.Root(xml), $"GetHierarchy({sectionId})");
        if (section.Kind != HierarchyKind.Section)
        {
            throw Invalid($"Object {sectionId} isn't a section, so no pages were listed.", NotASectionUserAction);
        }

        var protection = await access.ProtectionAsync(ct).ConfigureAwait(false);
        if (!protection.IsProtected(section))
        {
            throw Invalid($"Section {sectionId} isn't protected, so list_protected_pages lists nothing for it.", NotProtectedUserAction);
        }

        // A locked section lists nothing, as OneNote does (backlog 28 decision 1), whatever the XML holds.
        if (section.Locked)
        {
            return Success(context, [], [
                .. protection.Warnings,
                new ToolWarning(
                    ToolWarnings.SectionLocked,
                    $"Section {sectionId} is locked, so none of its pages are listed.",
                    "Unlock the section in OneNote, then call again. " + ToolErrors.AddInAccessOptionNote),
            ]);
        }

        var pages = XmlReads.Readable(() => PermanentDeleteReads.PageDates(xml), $"GetHierarchy({sectionId})")
            .Select(p => new PageDate(p.Id, p.LastModifiedTime))
            .OrderBy(p => p.PageId, StringComparer.Ordinal)
            .ToList();
        return Success(context, pages, protection.Warnings);
    }

    private static ToolSuccess Success(ToolCallContext context, IReadOnlyList<PageDate> pages, IReadOnlyList<ToolWarning> warnings) =>
        new(null, new ToolMeta(context.CorrelationId, PageDates: pages), warnings);

    private static OneNoteException Invalid(string message, string userAction) =>
        new(ErrorCode.InvalidArgument, message, userAction: userAction, retryable: false);
}
