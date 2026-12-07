using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// Backlog 47 (Phill, Inbox, 2026-12-02, Q1 to Q3): which new links in a page write's text the user confirms in the
/// file-path dialog. A new <c>file:</c> link always asks, and so does a new <c>onenote:</c> link to a network share
/// (<c>\\host\share\…</c>) or to a drive letter that isn't known to be local (a mapped network drive, or one whose type
/// can't be read: it fails closed); a new <c>onenote:</c> link to a local drive that stays local never asks. Backlog 67 (Phill, Inbox,
/// 2026-12-06): a local-drive target is also resolved as file paths are (<see cref="FilePathGate"/>): each link or
/// junction along it has its own immediate target read, one hop at a time, and a network or device hop is never touched.
/// A target that leads off the local drives, or can't be resolved, asks and is marked in the dialog. A link is new when
/// no real link on the page read names its target (<see cref="PageWriteScan.NewLinkTargets"/>). Nothing here opens a
/// link. Targets never go into messages or logs.
/// </summary>
public static class LinkTargetGate
{
    private const string NetworkDriveMark = " (network drive)";
    private const string ThroughLinkMark = " (leads to a network location)";

    /// <summary>Where a target that isn't a UNC path leads.</summary>
    private enum Reach
    {
        /// <summary>The written drive is local, and so is wherever its links lead.</summary>
        Local,

        /// <summary>The written drive letter isn't known to be local (today's rule).</summary>
        NetworkDrive,

        /// <summary>The written drive is local, but a link on the path leads off the local drives, or the path can't be resolved (fails closed).</summary>
        ThroughLink,
    }

    /// <summary>True when a new link to <paramref name="target"/> needs the user's confirmation.</summary>
    public static bool NeedsConfirmation(LinkTarget target) => NeedsConfirmation(target, IsNotLocalDrive, FilePathGate.FileSystem);

    /// <summary><see cref="NeedsConfirmation(LinkTarget)"/> with the drive test as a seam for tests: true for a drive root (<c>X:\</c>) not known to be local. No links are followed.</summary>
    internal static bool NeedsConfirmation(LinkTarget target, Func<string, bool> isNotLocalDrive) => NeedsConfirmation(target, isNotLocalDrive, NoLinks.Instance);

    /// <summary><see cref="NeedsConfirmation(LinkTarget)"/> with the drive test and the link reader as seams for tests.</summary>
    internal static bool NeedsConfirmation(LinkTarget target, Func<string, bool> isNotLocalDrive, FilePathGate.ILinkReader links)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(isNotLocalDrive);
        ArgumentNullException.ThrowIfNull(links);
        return target.Kind == LinkTargetKind.File || target.IsUnc || ReachOf(target.Path, isNotLocalDrive, links) != Reach.Local;
    }

    /// <summary>
    /// The line the dialog shows for <paramref name="target"/>, or null when its path holds a control, invisible or
    /// text-direction character, which could disguise it there (such a link is refused). A drive letter not known to be
    /// local is marked "(network drive)", and a local path whose links lead off the local drives (or can't be resolved)
    /// "(leads to a network location)", so the dialog's sign-in warning visibly applies to it. The path is shown as
    /// written (what the page will hold), never as resolved.
    /// </summary>
    public static string? Shown(LinkTarget target) => Shown(target, IsNotLocalDrive, FilePathGate.FileSystem);

    /// <summary><see cref="Shown(LinkTarget)"/> with the drive test as a seam for tests. No links are followed.</summary>
    internal static string? Shown(LinkTarget target, Func<string, bool> isNotLocalDrive) => Shown(target, isNotLocalDrive, NoLinks.Instance);

    /// <summary><see cref="Shown(LinkTarget)"/> with the drive test and the link reader as seams for tests.</summary>
    internal static string? Shown(LinkTarget target, Func<string, bool> isNotLocalDrive, FilePathGate.ILinkReader links)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(isNotLocalDrive);
        ArgumentNullException.ThrowIfNull(links);
        if (ScreenText.HasHidden(target.Path))
        {
            return null;
        }

        var kind = target.Kind == LinkTargetKind.File ? "link to a file: " : "link to a OneNote notebook: ";
        var mark = target.IsUnc ? string.Empty : ReachOf(target.Path, isNotLocalDrive, links) switch
        {
            Reach.NetworkDrive => NetworkDriveMark,
            Reach.ThroughLink => ThroughLinkMark,
            _ => string.Empty,
        };
        return kind + target.Path + mark;
    }

    /// <summary>
    /// Where the local-looking <paramref name="path"/> (<c>X:\…</c>) leads. The written root is checked first (today's
    /// rule); then the path is resolved with <see cref="FilePathGate.Canonical(string, FilePathGate.ILinkReader, out FilePathRefusal)"/>,
    /// which reads each link's immediate target and refuses a network or device hop before touching it. Any refusal, or
    /// a resolved drive not known to be local, is <see cref="Reach.ThroughLink"/> (fails closed).
    /// </summary>
    private static Reach ReachOf(string path, Func<string, bool> isNotLocalDrive, FilePathGate.ILinkReader links)
    {
        if (isNotLocalDrive(path[..3]))
        {
            return Reach.NetworkDrive;
        }

        // Every hop's drive gets the same fail-closed test as the written root, not only Canonical's network-drive one.
        var resolved = FilePathGate.Canonical(path, new LocalOnly(links, isNotLocalDrive), out _);
        return resolved is null || resolved.Length < 3 || isNotLocalDrive(resolved[..3]) ? Reach.ThroughLink : Reach.Local;
    }

    /// <summary>
    /// True unless the drive's type reads as fixed, removable, optical or RAM: a mapped network drive, a drive that doesn't
    /// exist or whose type is unknown, and a lookup that fails all count as not local, so the link asks (fails closed).
    /// </summary>
    private static bool IsNotLocalDrive(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// <paramref name="links"/> with every drive root not known to be local also read as a network drive, so <see cref="FilePathGate.Canonical(string, FilePathGate.ILinkReader, out FilePathRefusal)"/>
    /// refuses a hop to such a drive before touching it (fails closed). A reparse point the reader can't name a target for
    /// (a cloud-files placeholder, an app execution alias, an unknown tag; .NET's link target reads only links and
    /// junctions) is reported as a device target, which Canonical refuses there, so nothing below it is read (fails closed).
    /// </summary>
    private sealed class LocalOnly(FilePathGate.ILinkReader links, Func<string, bool> isNotLocalDrive) : FilePathGate.ILinkReader
    {
        /// <summary>A target <see cref="FilePathGate"/> classifies as a device path, standing in for a reparse point with no readable target.</summary>
        private const string Unreadable = @"\\?\unreadable-reparse-point";

        public string? ImmediateTarget(string path) => links.ImmediateTarget(path) ?? (links.IsReparsePoint(path) ? Unreadable : null);

        public bool IsReparsePoint(string path) => links.IsReparsePoint(path);

        public bool IsNetworkDrive(string root) => isNotLocalDrive(root) || links.IsNetworkDrive(root);
    }

    /// <summary>A reader that reports no links, for the drive-only test seams; the drive test is left to their <c>isNotLocalDrive</c>.</summary>
    private sealed class NoLinks : FilePathGate.ILinkReader
    {
        public static NoLinks Instance { get; } = new();

        public string? ImmediateTarget(string path) => null;

        public bool IsNetworkDrive(string root) => false;
    }
}
