using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Journal;

/// <summary>
/// Whether <c>list_journal</c> may show a plain entry's title (AD-21; backlog 27): only when the section it came from is found
/// live and unprotected now, since a section protected after the snapshot would otherwise show its page's title here. Pure over
/// one <c>GetHierarchy</c> read of the open notebooks (<see cref="OpenHierarchyNodes"/>); it fails closed.
/// <list type="bullet">
/// <item>The entry's notebook must be open, by its <c>NotebookKey</c>.</item>
/// <item>A page's section is its <c>parentId</c> in that notebook, the recycle bin included. When that ID isn't there (a reopen
/// or protecting the section changes it), the live sections at <c>parentNamePath</c>: one protected hides the title; exactly one,
/// unprotected, shows it only when no open notebook holds a protected section, because a protected and renamed or moved section
/// could be the entry's own with a new one at its old name (one moved to a notebook that isn't open can't be seen).</item>
/// <item>A <c>hierarchy</c> or <c>onenoteBackup</c> entry's node is its <c>objectId</c>: a section goes by its protection, a section
/// group or the notebook itself shows its name.</item>
/// <item>An ID found protected in any open notebook counts as protected.</item>
/// </list>
/// </summary>
public static class TitleCheck
{
    /// <summary>The entry's section is protected, at the snapshot or now.</summary>
    public const string ProtectedSection = "protectedSection";

    /// <summary>Whether the entry's section is protected now couldn't be told.</summary>
    public const string NotChecked = "notChecked";

    /// <summary>Why <paramref name="header"/>'s title is hidden (<see cref="ProtectedSection"/> or <see cref="NotChecked"/>); null when it may be shown.</summary>
    public static string? Hidden(JournalEntryHeader header, IReadOnlyList<OpenHierarchyNotebook> open)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(open);
        if (header.SectionKey is not null)
        {
            return ProtectedSection;
        }

        // Protected anywhere hides it: a section moved to another open notebook keeps its ID, and may be protected there.
        var sectionId = header.SnapshotKind == JournalEntry.PageKind ? header.ParentId : header.ObjectId;
        var everywhere = open.SelectMany(n => n.Nodes).ToList();
        if (sectionId.Length > 0 && everywhere.Any(n => n.IsProtected && string.Equals(n.Id, sectionId, StringComparison.Ordinal)))
        {
            return ProtectedSection;
        }

        var notebooks = open
            .Where(n => GrantKeys.NotebookKey(n.Path) is { Length: > 0 } key && GrantKeys.Comparer.Equals(key, header.NotebookPath))
            .ToList();
        var nodes = notebooks.SelectMany(n => n.Nodes).ToList();
        switch (header.SnapshotKind)
        {
            case JournalEntry.PageKind:
                return Page(header, nodes, everywhere.Any(n => n.IsProtected));
            case JournalEntry.HierarchyKind or JournalEntry.OnenoteBackupKind:
                return nodes.Any(n => string.Equals(n.Id, header.ObjectId, StringComparison.Ordinal))
                    || notebooks.Any(n => string.Equals(n.Id, header.ObjectId, StringComparison.Ordinal))
                        ? null
                        : NotChecked;
            default:
                return NotChecked;
        }
    }

    private static string? Page(JournalEntryHeader header, List<OpenHierarchyNode> nodes, bool anyProtected)
    {
        var sections = nodes.Where(n => n.IsSection).ToList();
        if (header.ParentId.Length > 0 && sections.Any(s => string.Equals(s.Id, header.ParentId, StringComparison.Ordinal)))
        {
            return null;
        }

        var byName = sections.Where(s => s.IsLive && JournalTargets.SamePath(s.NameSegments, header.ParentNamePath)).ToList();
        return byName.Any(s => s.IsProtected) ? ProtectedSection
            : byName.Count == 1 && !anyProtected ? null
            : NotChecked;
    }
}
