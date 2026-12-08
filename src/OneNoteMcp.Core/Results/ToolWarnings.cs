namespace OneNoteMcp.Core.Results;

/// <summary>The warning codes (AD-4, AD-9). A warning is a degraded but successful detail; its message never carries page content.</summary>
public static class ToolWarnings
{
    /// <summary>A section in the returned hierarchy is password-locked; its pages can't be read until it is unlocked in OneNote.</summary>
    public const string SectionLocked = "sectionLocked";

    /// <summary>OneNote returned no web link, as it does for an object in a notebook that isn't stored online.</summary>
    public const string WebLinkUnavailable = "webLinkUnavailable";

    /// <summary>
    /// A page's binary content isn't on this PC, as with an image in a notebook stored online that hasn't been
    /// downloaded (AD-4). From <c>get_binary_page_content</c> it can also mean the callbackID is wrong: OneNote returns
    /// the same code for both.
    /// </summary>
    public const string BinaryUnavailable = "binaryUnavailable";

    /// <summary>
    /// An oversized result's XML couldn't be indexed by element, so it was stored as one span with an empty index (AD-20).
    /// Nothing is lost: <c>read_result</c> offset reads of <c>/</c> reach every character.
    /// </summary>
    public const string ResultNotIndexed = "resultNotIndexed";

    /// <summary>
    /// A password-protected section's pages were withheld because there is no read grant for it (AD-21). The message
    /// names the section's ID only. Its userAction says how the user grants it.
    /// </summary>
    public const string ReadNotGranted = "readNotGranted";

    /// <summary>
    /// The user granted a read for some hours or until revoked, but <c>settings.json</c> couldn't be written (invalid,
    /// written by a newer version, or not writable), so the grant works like <c>once</c>: it covers the section for
    /// <c>readGrants.onceMinutes</c>, in this server's memory only (AD-21).
    /// </summary>
    public const string GrantNotSaved = "grantNotSaved";

    /// <summary>
    /// <c>list_grants</c> read a <c>settings.json</c> that is invalid or written by a newer version: its grants count as
    /// absent (AD-10, AD-21). The listed entries, if any, are shown so the user can see what to fix.
    /// </summary>
    public const string SettingsInvalid = "settingsInvalid";

    /// <summary>
    /// Entry 15 (Phill, 2026-11-17, Q1): an <c>exportRoots</c> entry holds a notebook of the user's, or sits inside one, so
    /// that notebook's sections count as password-protected (AD-21, protected by path). The read went on; writes fail with
    /// <c>SettingsInvalid</c> until the user changes the setting. The message names the root (the user's own setting).
    /// </summary>
    public const string ExportRootHoldsNotebooks = "exportRootHoldsNotebooks";

    /// <summary>
    /// Story 3.8: <c>open_package</c> opened the copy, but no page was listed within the wait (spike 3.1 O1: an opened copy
    /// lists late). Expected for a package whose sections are all empty, locked or protected (O5).
    /// </summary>
    public const string PagesNotListed = "pagesNotListed";

    /// <summary>
    /// A page write in a password-protected section with no read grant: the read-back ran, but what OneNote kept, and a
    /// basis for the next write, are withheld from the result (AD-7, AD-21). Count-free; the counts-only
    /// <c>readBackDiffers</c>, <c>imageLost</c> and <c>mediaLost</c> warnings may come with it.
    /// </summary>
    public const string ReadBackWithheld = "readBackWithheld";

    /// <summary>A write ran without a basis, so it was checked against the page as it was just read, not as the caller last read it (AD-17).</summary>
    public const string NoBasis = "noBasis";

    /// <summary>The basis lacked a date or a hash the write compares; that check was skipped or filled from the server's own read (AD-17).</summary>
    public const string PartialBasis = "partialBasis";

    /// <summary>
    /// The basis date differed from the page's current one but its <c>pageHash</c> matched, so an
    /// <c>update_page_content</c> or <c>delete_page_content</c> went on with the current date; no action is needed (AD-17).
    /// </summary>
    public const string DateMoved = "dateMoved";

    /// <summary>
    /// After a page write, the re-read page differs from what was sent: an attribute OneNote changed or didn't apply, an OE
    /// re-created under a new objectID, or OE lists of another length (AD-7). Names objectIDs and attribute names, and for a
    /// style the CSS property with its sent and read-back values (backlog 60); never page text. After a
    /// hierarchy rename or reorder (story 5.4): the node reads back with another name, or the parent's children in another
    /// order or at another page level; IDs and counts only.
    /// </summary>
    public const string ReadBackDiffers = "readBackDiffers";

    /// <summary>After a page write, an Outline that was sent has fewer images than were sent in it (AD-7).</summary>
    public const string ImageLost = "imageLost";

    /// <summary>After a page write, an Outline that was sent has fewer media files (recordings) than were sent in it (AD-7; Phill, 2026-11-28, backlog 34).</summary>
    public const string MediaLost = "mediaLost";

    /// <summary>The page (or, after a rename or reorder, the node; after a restore from the journal, the new page) couldn't be re-read after a write that succeeded, so what OneNote kept wasn't checked (AD-7, AD-8).</summary>
    public const string ReadBackFailed = "readBackFailed";

    /// <summary>
    /// <c>restore_from_journal</c> restored the page without some of its binaries: images the snapshot lacked, and each
    /// attachment, media file or other object it couldn't send (no copy kept by the journal and no temporary copy left, a
    /// path outside the temp folder, or refused by OneNote) (AD-8; 2.11 plan Q2; backlog 40), or each image, attachment or
    /// media file that was sent but wasn't on the new page when it was re-read (backlog 35). Counts by kind only, never IDs
    /// or content.
    /// </summary>
    public const string BinaryMissing = "binaryMissing";

    /// <summary>
    /// Backlog 40 (Q8): a page delete's journal entry didn't keep a copy of some of the page's attachments or recordings:
    /// over a size limit (50 MB per file, 200 MB per entry), the journal's copies full (500 MB in all, or less than 1 GB
    /// free on its drive), or OneNote's copy couldn't be read or checked. Built at the snapshot but carried only by a delete's success result (a failed call's error has no warnings), and worded so it holds either way. Counts by kind and reason only,
    /// never a path, a file name or content (AD-13).
    /// </summary>
    public const string FilesNotKept = "filesNotKept";

    /// <summary>
    /// <c>restore_from_journal</c> couldn't use the entry's <c>parentId</c>, so it restored the page into the section at
    /// the entry's <c>parentNamePath</c>, or into the notebook's <c>Recovered</c> section (AD-8). Names which, never the
    /// path itself; <c>meta.parentId</c> is the section used.
    /// </summary>
    public const string RestoredElsewhere = "restoredElsewhere";

    /// <summary>
    /// A create found a live section or section group of the same kind and name (ignoring case) already under the parent,
    /// so it made nothing and returned that object's ID in <c>meta.objectId</c> (AD-7 <c>Create</c>). From
    /// <c>open_notebook</c> (story 4.5, plan Q1 a): the notebook at that path is already open, so nothing was opened, and
    /// <c>meta.objectId</c> is its current ID. Names the ID only.
    /// </summary>
    public const string AlreadyExisted = "alreadyExisted";

    /// <summary>
    /// <c>create_notebook</c> made the notebook, but couldn't give it its automatic write grant (AD-6 <c>grantedVia:
    /// created</c>): the notebook couldn't be read back, OneNote put it somewhere other than the folder the server checked,
    /// or <c>settings.json</c> couldn't be written; or it is in OneDrive, where a create never gets one (backlog 26) and the
    /// message also says when it may be an existing notebook. The create stands. Its userAction says how the user grants writes.
    /// </summary>
    public const string CreatedNotGranted = "createdNotGranted";

    /// <summary>
    /// A rename or reorder asked for what the hierarchy already shows (the same exact name, or the same order), so nothing
    /// was sent to OneNote and no journal entry was taken (story 5.4). Names the node's ID only.
    /// </summary>
    public const string Unchanged = "unchanged";

    /// <summary>
    /// A page soft delete succeeded, but the page's new ID in Deleted Pages couldn't be told apart, or the journal entry
    /// couldn't be rewritten with it (AD-7 <c>SoftDelete</c>; story 5.5 Q3): the entry has no <c>recycleBinId</c>, so a
    /// later restore matches by name. <c>meta.recycleBinId</c> is present only when the ID was found and the rewrite alone
    /// failed. It needs no userAction.
    /// </summary>
    public const string RecycleBinIdMissing = "recycleBinIdMissing";

    /// <summary>
    /// An export of content from a password-protected section, made under the section's read grant: the file OneNote wrote
    /// is plaintext, outside the section's encryption (AD-21 Copies outside OneNote; story 3.3). Names the page's and the
    /// section's IDs only. Its userAction says to tell the user.
    /// </summary>
    public const string ExportNotEncrypted = "exportNotEncrypted";

    /// <summary>
    /// <c>get_page_content</c> read a page with an attachment or a recording in a protected section, under its read grant:
    /// OneNote may have left an unencrypted copy of it on this PC, which the server can't remove (AD-21 Files on a protected
    /// page; backlog 42; Phill, 2026-12-01). On every such read. Names the page's ID only, never a path, a file name or a count.
    /// </summary>
    public const string FileCopyMayRemain = "fileCopyMayRemain";

    /// <summary>
    /// A page move left the page's subpages in the source section, where OneNote promotes them to level 1 (AD-7 Moves;
    /// spike 3.1 M1d; story 3.4). Names the source section's ID and the count step 3 read, never a name.
    /// </summary>
    public const string SubpagesLeftBehind = "subpagesLeftBehind";

    /// <summary>
    /// A section or section-group move touching a cloud notebook held the write lock for a settle before its read-back
    /// (AD-7 Moves; spike 3.1 Implication 16; story 3.12). Names the moved item's ID and the wait. Its userAction says to
    /// check the move synced before relying on it.
    /// </summary>
    public const string Settled = "settled";

    /// <summary>
    /// After a section or section-group move, a moved section reads back at a location whose key (compared percent-decoded)
    /// holds a stored read grant or a live <c>once</c> window, which now covers it (AD-21; 3.12 security review, Phill
    /// 2026-11-17). The move stands. Names the moved item's ID and a count only. Its userAction says to tell the user.
    /// </summary>
    public const string ReadGrantAtLocation = "readGrantAtLocation";

    /// <summary>
    /// <c>create_page</c> with <c>parentPageId</c> made the page, but couldn't make it a subpage (an exception, the parent
    /// gone, the deadline or a cancel): it is at the end of the section at level 1, or, when the placement was sent and failed
    /// ambiguously, it may or may not have been placed (story 3.14 Q4 and review). Names the page's,
    /// the parent's and the section's IDs only. Its userAction names <c>set_page_level</c> and
    /// <c>reorder_hierarchy_children</c>.
    /// </summary>
    public const string SubpageNotPlaced = "subpageNotPlaced";

    /// <summary>
    /// <c>create_page</c> with <c>title</c> made the page, but didn't set its title (backlog 43 Q4 a): the page's read, the
    /// title write or the schema gate failed, or the page's title already held text when read (a template's, or one the user typed meanwhile), or OneNote refused the write as stale (the page changed after the read), and what is there is never overwritten; in a protected section those two give one message that doesn't say which held
    /// (Q3 a); after a title write sent and failed ambiguously (a timeout, a cancel, the deadline), it says the title may or
    /// may not have been set. Never retried. Names the page's ID and an error code only, never the title's text.
    /// </summary>
    public const string TitleNotSet = "titleNotSet";

    /// <summary>
    /// <c>restore_from_recycle_bin</c> matched the recycled item to its soft-delete journal entry by name, not by its
    /// recycle-bin ID or section ID (AD-8; story 3.5 Q6): a reopen or a missing <c>recycleBinId</c>. Names the entry's ID and
    /// the parent the item was restored under, never a name. Its userAction says to check it is the item the user meant.
    /// </summary>
    public const string RestoredByName = "restoredByName";

    /// <summary>
    /// <c>restore_from_recycle_bin</c> restored a section in its own notebook, but the move to the other notebook the caller
    /// named was refused or failed (AD-8; story 3.5 Q7). The section stays restored in its own notebook (<c>meta.parentId</c>);
    /// after an outcome-unknown or cancelled move it may or may not have moved, and <c>meta.parentId</c> is absent (3.5 Fable finding 4).
    /// Gives the move's error code and message (IDs only); its userAction says to move it with <c>move_hierarchy_object</c>.
    /// </summary>
    public const string RestoredNotMoved = "restoredNotMoved";

    /// <summary>
    /// <c>sync_hierarchy</c> (story 4.3, 4.3 plan Q1): OneNote accepted the sync request. It returns before any sync is done
    /// (spike 4.1 S1) and offers no way to see one complete, so the warning says the sync was requested, not that it ran or
    /// finished. Every ok from <c>sync_hierarchy</c> carries it. Names no ID.
    /// </summary>
    public const string SyncRequested = "syncRequested";

    /// <summary>
    /// <c>close_notebook</c> (story 4.4; Phill, 2026-11-22, 4.4 plan Q1 a): OneNote closed the notebook. Every ok from
    /// <c>close_notebook</c> carries it. It says the server asked OneNote to sync the notebook and waited about 10 s first,
    /// that every ID in the notebook changes when it reopens, that OneNote's view may go blank, and that its grants
    /// survive; its userAction gives the reopen route (a local notebook by its path, a cloud one in OneNote). Names no ID.
    /// </summary>
    public const string NotebookClosed = "notebookClosed";

    /// <summary>
    /// <c>open_notebook</c> (story 4.5; AD-7 <c>AppState</c>, AD-9): OneNote opened the notebook, but its contents and
    /// OneNote's own notebook list may lag (spike 4.1: a cloud notebook of 11 sections listed in 16 s, OneNote's list about a
    /// minute late). Every ok from an open that sent <c>OpenHierarchy</c> carries it. Names no ID or path.
    /// </summary>
    public const string NotebookListMayLag = "notebookListMayLag";

    /// <summary>
    /// <c>quick_filing</c> (story 4.9; 4.9 plan OQ1 a): the user closed the picker with Cancel or Esc, so nothing was chosen
    /// (spike 4.13 F5: no item, <c>PressedButton</c> <c>0xFFFFFFFF</c>). The call is ok. Names no ID.
    /// </summary>
    public const string PickerCancelled = "pickerCancelled";

    /// <summary>
    /// <c>quick_filing</c> (story 4.9; AD-7 <c>AppState</c>, 4.9 plan OQ1 a): the user didn't answer within the fixed 300 s, so
    /// nothing was chosen. The picker may still be on screen (nothing on the server's side closes it, spike 4.13 F6-F8), and a
    /// choice made in it now is ignored. The call is ok. Its userAction says to ask the user to close it and call again.
    /// </summary>
    public const string PickerLeftOpen = "pickerLeftOpen";

    /// <summary>
    /// <c>navigate_to_url</c> (story 4.7; Decision OQ1 a): the landing check read the navigated window and found the link's
    /// page, section or notebook there. Informational, as <see cref="SyncRequested"/> is: its message says "OneNote's current
    /// page is …" with IDs only, never "OneNote shows …" (a window in the background may not have repainted, spike 4.12 N1 C).
    /// </summary>
    public const string Landed = "landed";

    /// <summary>
    /// <c>navigate_to_url</c> (story 4.7; Phill, 2026-11-25 live check): beside <see cref="Landed"/>, the window's section or
    /// section group is in a notebook's recycle bin (<c>isRecycleBin</c>, <c>isInRecycleBin</c> or <c>isDeletedPages</c>): a
    /// soft-deleted page's link opened it in Deleted Pages, keeping its page-id GUID. Informational; its userAction offers
    /// <c>restore_from_recycle_bin</c>. A read that fails leaves it out.
    /// </summary>
    public const string LandedInRecycleBin = "landedInRecycleBin";

    /// <summary>
    /// <c>navigate_to_url</c> (story 4.7; spine AD-7 <c>AppState</c>): OneNote returned ok, but the navigated window's current
    /// page, section or notebook isn't the one the link names, or the link names a page and the window has none (a missing page
    /// lands elsewhere, spike 4.12 N3; a locked section's page lands on the section with no page, N6). IDs only.
    /// </summary>
    public const string LandedElsewhere = "landedElsewhere";

    /// <summary>
    /// <c>navigate_to_url</c> (story 4.7; Decision OQ1 a; epic 4 A7's fallback): OneNote returned ok, but the landing check
    /// couldn't run: its reads failed, no window was open, or the <c>window</c> argument's window was gone. The call stays ok.
    /// </summary>
    public const string LandingUnconfirmed = "landingUnconfirmed";

    /// <summary>
    /// <c>list_journal</c> (backlog 27): there are more matching entries than it returned (the limit, or the text block's size).
    /// Its userAction gives the <c>endTime</c> to call again with, the last entry's time, so that entry comes again.
    /// </summary>
    public const string MoreEntries = "moreEntries";

    /// <summary>
    /// <c>list_journal</c> (backlog 27): its time to look through the journal ran out. Its userAction gives the <c>endTime</c> to go
    /// on with, always the time of an entry the caller may see, never of one left out.
    /// </summary>
    public const string JournalScanStopped = "journalScanStopped";

    /// <summary>
    /// <c>list_journal</c> (backlog 27): OneNote's hierarchy couldn't be read, so no title was shown (<c>titleHidden: notChecked</c>).
    /// Names the error code only.
    /// </summary>
    public const string TitlesNotChecked = "titlesNotChecked";

    /// <summary>
    /// A page write or restore (AD-7 Colours kept on a dark page background; backlog 59): OneNote's page background is dark
    /// and couldn't be switched to light around the write (the registry value or the crash marker couldn't be written, or
    /// another server process's switch was live), so OneNote may have changed some colours it sent. Names no colour or value.
    /// </summary>
    public const string ColoursMayChange = "coloursMayChange";

    /// <summary>
    /// A page write or restore (AD-7; backlog 59): the write went through, but OneNote's page background, switched to light for
    /// it, couldn't be put back, so it may stay light. Its userAction says how the user switches it back (View › Switch
    /// Background). Names no colour or value.
    /// </summary>
    public const string PageBackgroundLeftLight = "pageBackgroundLeftLight";

    /// <summary>
    /// <c>update_page_content</c> (AD-11 redraw bounce; backlog 62): the write went through with the page background switched to
    /// light and put back, and a OneNote window showed the page, but the server couldn't show it again (the windows or the
    /// section, or for a one-page section its parent's sections, couldn't be read, the section has no other page and no
    /// neighbour section, a <c>NavigateTo</c> failed, or the 30 s cap ran out), so OneNote may still draw it white. Names page
    /// IDs (none without a read grant) and, after a neighbour-section bounce, that section's ID, and says whether a window was
    /// left on another page or section. Its userAction says to switch to another page or section and back. The write stands.
    /// </summary>
    public const string PageNotRedrawn = "pageNotRedrawn";

    /// <summary>
    /// AD-10 Where the files live (spike #253): there is no <c>settings.json</c> in <c>%USERPROFILE%\.onenote-mcp</c>, and the old
    /// <c>%APPDATA%\OneNoteMcp\settings.json</c> wasn't copied there because it is invalid or newer (or already moved), so the
    /// defaults apply and its grants don't. Carried by reads until a new <c>settings.json</c> exists. Names the reason (a field),
    /// never the file's content.
    /// </summary>
    public const string OldSettingsNotCopied = "oldSettingsNotCopied";

    /// <summary>
    /// AD-10 Where the files live (spike #253): <c>journal.path</c> is under <c>%APPDATA%</c> or <c>%LOCALAPPDATA%</c>, where the
    /// Claude desktop app would write new entries to its private copy, so the journal would be split between the two apps.
    /// Writes go on.
    /// </summary>
    public const string JournalPathInAppData = "journalPathInAppData";

    /// <summary>
    /// #279 (spine AD-22): a newer release of OneNoteMcp is out than this server. On a successful tool result only, at most
    /// once per 24 h per server process, found by a background check that never delays a call. Names the release's tag and
    /// this server's version; its userAction says to tell the user once, with the plugin's update command in the Claude Code
    /// plugin, else the release page. Turned off by the setting `updateCheck` (AD-10).
    /// </summary>
    public const string UpdateAvailable = "updateAvailable";
}
