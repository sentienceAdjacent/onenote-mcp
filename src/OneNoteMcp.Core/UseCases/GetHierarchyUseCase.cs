using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>GetHierarchy</c> at any scope. Returns the XML unchanged (AD-4), with one <c>sectionLocked</c> warning per locked
/// section in it, except for AD-21's withholding and, when asked, the compact listing's cut (#324,
/// <see cref="CompactHierarchy"/>), which runs last so warnings, <c>meta.withheld</c> and grants are a full read's.
/// Throws only <see cref="OneNoteException"/>.
/// <list type="bullet">
/// <item>A broad read, from above a password-protected section, keeps the section's <c>one:Section</c> and removes its
/// <c>one:Page</c> elements unless there is a read grant for it, listing it in <c>meta.withheld</c> with a
/// <c>readNotGranted</c> warning. It never asks, and finds the sections in its own XML with no extra COM call.</item>
/// <item>A start node that is a protected section, at scope <c>children</c> or <c>pages</c>, or a page in one, is
/// target-scoped: it needs a read grant, asked for through the dialog when the client supports it, and is
/// <c>ReadNotGranted</c> without one. The section itself at scope <c>self</c>, <c>notebooks</c> or <c>sections</c>
/// returns no pages and needs none.</item>
/// </list>
/// </summary>
public sealed class GetHierarchyUseCase(IOneNoteGateway gateway, ReadAccess access) : IUseCase
{
    public GetHierarchyUseCase(IOneNoteGateway gateway)
        : this(gateway, ReadAccess.WithoutStoredGrants(gateway))
    {
    }

    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string startNodeId, HierarchyScope scope, CancellationToken ct) =>
        ExecuteAsync(context, startNodeId, scope, compact: false, ct);

    /// <summary>As the full read; with <paramref name="compact"/>, the returned XML keeps only <see cref="CompactHierarchy.KeptAttributes"/> on its hierarchy nodes.</summary>
    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string startNodeId, HierarchyScope scope, bool compact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        var start = startNodeId ?? string.Empty;
        var xml = await gateway.GetHierarchyAsync(start, scope, ct).ConfigureAwait(false);
        var root = Readable(() => HierarchyNode.Root(xml));

        // AD-21 runs before the locked check and before anything is returned.
        IReadOnlyList<ToolWarning> accessWarnings = [];
        IReadOnlyList<string>? withheld = null;
        LargeResults.ResultGrants grants = LargeResults.ResultGrants.None;
        var protection = await access.ProtectionAsync(ct).ConfigureAwait(false);
        if (root.Kind == HierarchyKind.Page)
        {
            var target = await access.CheckObjectAsync(context, start, ct).ConfigureAwait(false);
            (accessWarnings, grants) = (target.Warnings, target.ResultGrants);
        }
        else if (protection.IsProtected(root))
        {
            if (scope is HierarchyScope.Children or HierarchyScope.Pages)
            {
                var target = await access.CheckSectionAsync(context, root, ct).ConfigureAwait(false);
                (accessWarnings, grants) = (target.Warnings, target.ResultGrants);
            }
            else
            {
                accessWarnings = protection.Warnings;
            }
        }
        else
        {
            // Pages appear only at scope pages here (children of a notebook or group are sections and groups).
            var broad = access.CheckBroad(Readable(() => EncryptedSections.Find(xml, protection.UnderRoot)), includesPages: scope == HierarchyScope.Pages, protection);
            xml = Readable(() => SearchResultFilter.RemovePagesInSections(xml, broad.Withheld.ToHashSet(StringComparer.Ordinal))).Xml;
            (accessWarnings, withheld, grants) = (broad.Warnings, broad.Meta, broad.ResultGrants);
        }

        var locked = Readable(() => LockedSections.Find(xml));

        // The section's ID is the only detail in the message: never its name or anything else from the notebook (AD-9).
        var warnings = accessWarnings
            .Concat(locked.Select(id => new ToolWarning(
                ToolWarnings.SectionLocked,
                $"Section {id} is locked; its pages can't be read until it is unlocked in OneNote.",
                "Unlock the section in OneNote, then read it again. " + ToolErrors.AddInAccessOptionNote)))
            .ToList();

        // #324: the cut runs after every check above, so they all saw the full read.
        if (compact)
        {
            xml = Readable(() => CompactHierarchy.Cut(xml));
        }

        return new ToolSuccess(xml, new ToolMeta(context.CorrelationId, Withheld: withheld), warnings)
        {
            Source = new ResultSource(ResultKind.HierarchyXml),
            Grants = grants,
        };
    }

    private static T Readable<T>(Func<T> read) => XmlReads.Readable(read, "GetHierarchy");
}
