using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Journal;

/// <summary>
/// What <see cref="TitleCheck"/> found: <see cref="Hidden"/> is why the title isn't shown (null when it may be), and
/// <see cref="SectionKeys"/> the current <c>SectionKey</c>s of the protected sections it found, when that is why.
/// </summary>
public sealed record TitleCheckResult(string? Hidden, IReadOnlyList<string> SectionKeys)
{
    /// <summary>The section is found live and unprotected.</summary>
    public static TitleCheckResult Shown { get; } = new(null, []);

    /// <summary>Whether the section is protected now couldn't be told.</summary>
    public static TitleCheckResult Unknown { get; } = new(TitleCheck.NotChecked, []);

    /// <summary>True when the entry's section is protected now.</summary>
    public bool IsProtected => Hidden == TitleCheck.ProtectedSection;

    public static TitleCheckResult Protected(IReadOnlyList<string> sectionKeys) => new(TitleCheck.ProtectedSection, sectionKeys);
}

/// <summary>
/// Whether a plain entry's section is protected now (AD-21; backlog 27). If it is, the entry is listed only under a read grant
/// for that section's current <c>SectionKey</c>, without its title (Phill, 2026-11-29); if that can't be told, it is listed without
/// its title. Pure over one <c>GetHierarchy</c> read of everything open (<see cref="OpenHierarchyNodes"/>); it fails closed.
/// <list type="bullet">
/// <item>A page entry's section is its <c>parentId</c>; a <c>hierarchy</c> or <c>onenoteBackup</c> entry's node is its <c>objectId</c>.
/// One found protected in any open notebook, or open outside any, is protected.</item>
/// <item>Otherwise the entry's notebook must be open, by its <c>NotebookKey</c>, and hold that ID, the recycle bin included (a
/// section group or the notebook itself has no protection).</item>
/// <item>When a page's <c>parentId</c> isn't there (a reopen or protecting the section changes it), the live sections at
/// <c>parentNamePath</c>: any protected one is protected; exactly one, unprotected, shows the title only when nothing open holds a
/// protected section, because a protected and renamed or moved section could be the entry's own with a new one at its old name
/// (one that was deleted, or moved to a notebook that isn't open, can't be seen).</item>
/// <item>When a hierarchy entry's node isn't there, a live protected section in its notebook at <c>parentNamePath</c> plus the
/// node's name is protected; nothing else found that way shows the title. A section group isn't protected, whatever it holds.</item>
/// </list>
/// </summary>
public static class TitleCheck
{
    /// <summary>The entry's section is protected, at the snapshot or now.</summary>
    public const string ProtectedSection = "protectedSection";

    /// <summary>Whether the entry's section is protected now couldn't be told.</summary>
    public const string NotChecked = "notChecked";

    /// <summary>What the check finds for the plain entry <paramref name="header"/>.</summary>
    public static TitleCheckResult Check(JournalEntryHeader header, IReadOnlyList<OpenHierarchyNotebook> open)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(open);

        // Protected anywhere counts: a section moved to another open notebook keeps its ID, and may be protected there.
        var nodeId = header.SnapshotKind == JournalEntry.PageKind ? header.ParentId : header.ObjectId;
        var everywhere = open.SelectMany(n => n.Nodes).ToList();
        if (nodeId.Length > 0
            && everywhere.Where(n => n.IsProtected && string.Equals(n.Id, nodeId, StringComparison.Ordinal)).ToList() is { Count: > 0 } byId)
        {
            return Protected(byId);
        }

        var notebooks = open
            .Where(n => GrantKeys.NotebookKey(n.Path) is { Length: > 0 } key && GrantKeys.Comparer.Equals(key, header.NotebookPath))
            .ToList();
        var nodes = notebooks.SelectMany(n => n.Nodes).ToList();
        return header.SnapshotKind switch
        {
            JournalEntry.PageKind => Page(header, nodes, everywhere.Any(n => n.IsProtected)),
            JournalEntry.HierarchyKind or JournalEntry.OnenoteBackupKind =>
                nodes.Any(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal)) || notebooks.Any(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal))
                    ? TitleCheckResult.Shown
                    : Node(header, nodes),
            _ => TitleCheckResult.Unknown,
        };
    }

    private static TitleCheckResult Page(JournalEntryHeader header, List<OpenHierarchyNode> nodes, bool anyProtected)
    {
        var sections = nodes.Where(n => n.IsSection).ToList();
        if (header.ParentId.Length > 0 && sections.Any(s => string.Equals(s.Id, header.ParentId, StringComparison.Ordinal)))
        {
            return TitleCheckResult.Shown;
        }

        var byName = sections.Where(s => s.IsLive && JournalTargets.SamePath(s.NameSegments, header.ParentNamePath)).ToList();
        return byName.Where(s => s.IsProtected).ToList() is { Count: > 0 } found ? Protected(found)
            : byName.Count == 1 && !anyProtected ? TitleCheckResult.Shown
            : TitleCheckResult.Unknown;
    }

    /// <summary>
    /// A hierarchy entry's node whose ID is gone: its name path is <c>parentNamePath</c> and the node's name, which the entry's
    /// title holds. A protected section there is the node, as far as can be told; anything else is unknown, never shown.
    /// </summary>
    private static TitleCheckResult Node(JournalEntryHeader header, List<OpenHierarchyNode> nodes)
    {
        var path = header.ParentNamePath.Length == 0 ? header.Title ?? string.Empty : header.ParentNamePath + "/" + header.Title;
        var found = nodes.Where(n => n.IsSection && n.IsProtected && n.IsLive && JournalTargets.SamePath(n.NameSegments, path)).ToList();
        return found.Count > 0 ? Protected(found) : TitleCheckResult.Unknown;
    }

    private static TitleCheckResult Protected(IEnumerable<OpenHierarchyNode> found) =>
        TitleCheckResult.Protected([.. found.Select(n => GrantKeys.SectionKey(n.Path))]);
}
