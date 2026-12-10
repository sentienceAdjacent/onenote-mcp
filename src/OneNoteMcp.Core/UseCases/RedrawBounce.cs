using System.Globalization;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// AD-11's redraw bounce (backlog 62; Phill, 2026-12-03). After an <c>UpdatePageContent</c> call around which AD-7's
/// page-background switch was done (<see cref="Writes.ColourSwitchOutcome.SwitchDone"/>), OneNote draws the written page white
/// while a window shows it; showing another page and then the written page clears it. So, after the write lock is released
/// and still inside the tool call, <see cref="RunAsync"/>:
/// <list type="number">
/// <item>reads OneNote's windows (<c>get_windows</c>' read, not user-visible); no window on the page: nothing more, no warning;</item>
/// <item>reads the page's section at <c>Pages</c> scope once, for the page after it in hierarchy order (subpages counted), or
/// the one before it when it is last;</item>
/// <item>for the only page of a section, finds a neighbour section instead (AD-11 Neighbour section; Phill, 2026-12-03): the
/// section's parent with <c>GetHierarchyParent</c>, then that parent at <c>Sections</c> scope, and among the sections
/// directly in it that aren't in the recycle bin, <c>encrypted</c> or <c>locked</c>, the nearest after the page's own, else
/// the nearest before (<see cref="HierarchyTarget.NeighbourSection"/>); showing a section opens its last-viewed page;</item>
/// <item>for every window whose current page is the written page, calls <c>Window.NavigateTo</c> with that other page (or
/// section), then with the written page.</item>
/// </list>
/// Each call has the gateway's per-call timeout (AD-3); the whole bounce has a cap (<see cref="DefaultCap"/>), after which the
/// remaining calls aren't made. The client's cancel stops the reads and a window's first call; once a window's first call
/// was sent, its second is always attempted, on the cap's token alone. Any failure gives one <see cref="ToolWarnings.PageNotRedrawn"/>,
/// naming page IDs (none without a read grant), the neighbour section's ID when one was used (named either way, AD-9),
/// and whether a window was left on the other page or section; the other windows are still tried. It never throws
/// for a OneNote, cancel or XML failure: the write's result always stands.
/// </summary>
public sealed class RedrawBounce
{
    /// <summary>The cap on the whole bounce (AD-11).</summary>
    public static readonly TimeSpan DefaultCap = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The wait after the write before the bounce starts. Zero: AD-11 tries it at once; backlog 62's live check sets it if
    /// that leaves the page white (spike 53's fallback is 2.5 s).
    /// </summary>
    internal static readonly TimeSpan DelayAfterWrite = TimeSpan.Zero;

    /// <summary>
    /// The wait between a window's two calls. Zero: AD-11 tries it with no gap; backlog 62's live check sets it if that leaves
    /// the page white (spike 53's fallback is 0.8 s).
    /// </summary>
    internal static readonly TimeSpan Gap = TimeSpan.Zero;

    /// <summary>The <see cref="ToolWarnings.PageNotRedrawn"/> userAction.</summary>
    public const string NotRedrawnUserAction =
        "Tell the user the page was written, but OneNote may still show it white or blank: switching to another page or section and back redraws it.";

    /// <summary>The <see cref="ToolWarnings.PageNotRedrawn"/> userAction when a window may have been left on the other page or section.</summary>
    public const string LeftOnOtherPageUserAction =
        "Tell the user the page was written, but a OneNote window may now show another page or section: switching back to the written page shows it, and if it looks white or blank, switching to another page or section and back redraws it.";

    private readonly IOneNoteGateway gateway;
    private readonly TimeSpan cap;
    private readonly TimeProvider clock;

    /// <param name="gateway">The gateway the write used.</param>
    /// <param name="cap">The cap on the whole bounce; <see cref="DefaultCap"/> when null (tests set a shorter one).</param>
    /// <param name="clock">The clock for the cap and the waits; the system's when null.</param>
    public RedrawBounce(IOneNoteGateway gateway, TimeSpan? cap = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        this.gateway = gateway;
        this.cap = cap ?? DefaultCap;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Bounces every window showing <paramref name="pageId"/>, a page of section <paramref name="sectionId"/>. Returns no warning,
    /// or one <see cref="ToolWarnings.PageNotRedrawn"/>. With <paramref name="namesIds"/> false (a protected section with no read
    /// grant, AD-21) the warning names no page ID: "this page" and "the other page" instead; a neighbour section's ID is named
    /// either way (section IDs only, AD-9).
    /// </summary>
    public async Task<IReadOnlyList<ToolWarning>> RunAsync(string pageId, string? sectionId, bool namesIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pageId);

        // The cap isn't linked to the client's token: it alone bounds a window's second call.
        using var capped = new CancellationTokenSource(cap, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, capped.Token);
        var names = new Names(pageId, namesIds);

        IReadOnlyList<OneNoteWindow> windows;
        try
        {
            if (DelayAfterWrite > TimeSpan.Zero)
            {
                await Task.Delay(DelayAfterWrite, clock, linked.Token).ConfigureAwait(false);
            }

            windows = await gateway.GetWindowsAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OneNoteException or OperationCanceledException)
        {
            return Warn(names, [Stopped(capped, ct, "OneNote's windows couldn't be read after the write", "OneNote's windows were read")], left: null);
        }

        var showing = windows.Where(w => string.Equals(w.PageId, pageId, StringComparison.Ordinal)).ToList();
        if (showing.Count == 0)
        {
            return [];
        }

        string? other;
        try
        {
            if (string.IsNullOrEmpty(sectionId))
            {
                return Warn(names, ["its section isn't known, so no other page could be found to show first"], left: null);
            }

            var pages = HierarchyTarget.Read(await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Pages, linked.Token).ConfigureAwait(false)).Children;
            var index = -1;
            for (var i = 0; i < pages.Count; i++)
            {
                if (string.Equals(pages[i].Id, pageId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return Warn(names, ["it wasn't listed among its section's pages, so no other page could be found to show first"], left: null);
            }

            other = index + 1 < pages.Count ? pages[index + 1].Id : index > 0 ? pages[index - 1].Id : null;
        }
        catch (Exception ex) when (ex is OneNoteException or OperationCanceledException or OneNoteXmlException)
        {
            return Warn(names, [Stopped(capped, ct, "its section's pages couldn't be read", "its section's pages were read")], left: null);
        }

        string? otherSection = null;
        if (other is null)
        {
            try
            {
                var parent = await gateway.GetHierarchyParentAsync(sectionId, linked.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(parent))
                {
                    return Warn(names, ["it is the only page in its section, and its section's notebook or section group isn't known, so no other section could be found to show first"], left: null);
                }

                otherSection = HierarchyTarget.NeighbourSection(
                    await gateway.GetHierarchyAsync(parent, HierarchyScope.Sections, linked.Token).ConfigureAwait(false),
                    sectionId);
            }
            catch (Exception ex) when (ex is OneNoteException or OperationCanceledException or OneNoteXmlException)
            {
                return Warn(names, [Stopped(capped, ct, "it is the only page in its section, and the sections next to it couldn't be read", "the sections next to its own were read")], left: null);
            }

            if (otherSection is null)
            {
                return Warn(
                    names,
                    ["it is the only page in its section, and no section next to its own could be shown first (sections in the recycle bin, password-protected or locked are passed over, and section groups aren't entered)"],
                    left: null);
            }
        }

        names = names with { Other = other, OtherSection = otherSection };
        var problems = new List<string>();
        var left = false;
        var maybeLeft = false;
        foreach (var window in showing)
        {
            if (capped.IsCancellationRequested)
            {
                problems.Add("the time limit for showing it again ran out before every window was done");
                break;
            }

            if (ct.IsCancellationRequested)
            {
                problems.Add("the call was cancelled before every window was done");
                break;
            }

            var handle = OneNoteWindow.HandleOf(window.Handle);
            var first = await TryNavigateAsync(other ?? otherSection!, handle, linked.Token).ConfigureAwait(false);
            if (first is Sent.Closed)
            {
                problems.Add($"a window that showed it closed before it could be shown {names.Shown} first");
                continue;
            }

            if (first is Sent.Refused)
            {
                // OneNote answered with an error: the window didn't move.
                problems.Add($"a window couldn't be shown {names.Shown} first, so it stayed on {names.ThisPage}");
                continue;
            }

            if (Gap > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(Gap, clock, capped.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The cap: the second call is skipped below.
                }
            }

            // Once the first call was sent, the second is always attempted, even after the client cancels (AD-11).
            var second = capped.IsCancellationRequested ? Sent.Uncertain : await TryNavigateAsync(pageId, handle, capped.Token).ConfigureAwait(false);
            if (second is Sent.Done)
            {
                if (first is not Sent.Done)
                {
                    problems.Add($"a window's call to show {names.Shown} first didn't complete, though it was shown {names.ThisPage} again");
                }

                continue;
            }

            if (second is Sent.Closed)
            {
                problems.Add($"a window closed before it could be shown {names.ThisPage} again");
            }
            else if (first is Sent.Done)
            {
                left = true;
                problems.Add($"a window was shown {names.Shown} but couldn't be shown {names.ThisPage} again, so it was left on {names.Shown}");
            }
            else
            {
                maybeLeft = true;
                problems.Add($"a window's calls to show {names.Shown} and then {names.ThisPage} didn't complete, so it may have been left on {names.Shown}");
            }
        }

        return problems.Count == 0 ? [] : Warn(names, problems, left ? true : maybeLeft ? false : null);
    }

    private enum Sent
    {
        Done,

        /// <summary>OneNote answered with an error: nothing moved.</summary>
        Refused,

        /// <summary>The window's handle is no longer an open window's (<see cref="ErrorCode.InvalidArgument"/>): it closed.</summary>
        Closed,

        /// <summary>A timeout, an unknown outcome, the cap or a cancel: the window may have moved.</summary>
        Uncertain,
    }

    private async Task<Sent> TryNavigateAsync(string target, int handle, CancellationToken token)
    {
        try
        {
            await gateway.NavigateToAsync(target, string.Empty, handle, token).ConfigureAwait(false);
            return Sent.Done;
        }
        catch (OneNoteException ex)
        {
            return ex.OutcomeUnknown || ex.Code is ErrorCode.Timeout or ErrorCode.Cancelled || OneNoteException.WasHung(ex) ? Sent.Uncertain
                : ex.Code == ErrorCode.InvalidArgument ? Sent.Closed
                : Sent.Refused;
        }
        catch (OperationCanceledException)
        {
            return Sent.Uncertain;
        }
    }

    /// <summary>Why a read stopped: the cap, the client's cancel, or the read itself failing.</summary>
    private static string Stopped(CancellationTokenSource capped, CancellationToken ct, string failed, string done) =>
        capped.IsCancellationRequested ? failed + " before the time limit for showing it again ran out"
        : ct.IsCancellationRequested ? "the call was cancelled before " + done
        : failed;

    /// <param name="left">True: a window was left on the other page or section; false: one may have been; null: none was.</param>
    private static ToolWarning[] Warn(Names names, IReadOnlyList<string> problems, bool? left)
    {
        var where = left switch
        {
            null => "No window was left on another page or section.",
            true => $"A OneNote window was left on {names.Shown} instead of {names.ThisPage}.",
            false => $"A OneNote window may have been left on {names.Shown} instead of {names.ThisPage}.",
        };
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"{names.Written} was written, but OneNote may still draw it white in a window that shows it: the server switched the page background to light for the write and couldn't show the page again, because {string.Join("; ", problems)}. {where}");
        return [new ToolWarning(ToolWarnings.PageNotRedrawn, message, left is null ? NotRedrawnUserAction : LeftOnOtherPageUserAction)];
    }

    /// <summary>
    /// How the message names the pages: by ID, or, without a read grant (AD-21), by role only. A neighbour section
    /// (<see cref="OtherSection"/>) is named by its ID either way (section IDs only, AD-9).
    /// </summary>
    private sealed record Names(string PageId, bool NamesIds, string? Other = null, string? OtherSection = null)
    {
        public string Written => NamesIds ? $"Page {PageId}" : "This page";

        public string ThisPage => NamesIds ? $"page {PageId}" : "this page";

        /// <summary>What a window is shown first: the neighbour section, or the other page.</summary>
        public string Shown => OtherSection is not null ? $"section {OtherSection}"
            : NamesIds && Other is not null ? $"page {Other}" : "the other page";
    }
}
