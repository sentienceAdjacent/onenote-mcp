using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// Backlog 47 (Phill, Inbox, 2026-12-02, Q1 to Q3): which new links in a page write's text the user confirms in the
/// file-path dialog. A new <c>file:</c> link always asks, and so does a new <c>onenote:</c> link to a network share
/// (<c>\\host\share\…</c>) or to a drive letter that isn't known to be local (a mapped network drive, or one whose type
/// can't be read: it fails closed); a new <c>onenote:</c> link to a local drive never asks. A link is new when no real link
/// on the page read names its target (<see cref="PageWriteScan.NewLinkTargets"/>). Nothing here follows or opens a link:
/// only the drive letter's type is looked up. Targets never go into messages or logs.
/// </summary>
public static class LinkTargetGate
{
    /// <summary>True when a new link to <paramref name="target"/> needs the user's confirmation.</summary>
    public static bool NeedsConfirmation(LinkTarget target) => NeedsConfirmation(target, IsNotLocalDrive);

    /// <summary><see cref="NeedsConfirmation(LinkTarget)"/> with the drive test as a seam for tests: true for a drive root (<c>X:\</c>) not known to be local.</summary>
    internal static bool NeedsConfirmation(LinkTarget target, Func<string, bool> isNotLocalDrive)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(isNotLocalDrive);
        return target.Kind == LinkTargetKind.File || target.IsUnc || isNotLocalDrive(target.Path[..3]);
    }

    /// <summary>
    /// The line the dialog shows for <paramref name="target"/>, or null when its path holds a control, invisible or
    /// text-direction character, which could disguise it there (such a link is refused). A drive letter not known to be
    /// local is marked "(network drive)", so the dialog's sign-in warning visibly applies to it.
    /// </summary>
    public static string? Shown(LinkTarget target) => Shown(target, IsNotLocalDrive);

    /// <summary><see cref="Shown(LinkTarget)"/> with the drive test as a seam for tests.</summary>
    internal static string? Shown(LinkTarget target, Func<string, bool> isNotLocalDrive)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(isNotLocalDrive);
        if (ScreenText.HasHidden(target.Path))
        {
            return null;
        }

        var kind = target.Kind == LinkTargetKind.File ? "link to a file: " : "link to a OneNote notebook: ";
        return kind + target.Path + (!target.IsUnc && isNotLocalDrive(target.Path[..3]) ? " (network drive)" : string.Empty);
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
}
