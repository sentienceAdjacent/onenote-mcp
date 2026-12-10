namespace OneNoteMcp.Core.Results;

/// <summary>
/// The envelope's <c>meta</c> object. <c>correlationId</c> is on both the success and the error shape (AD-9). The other
/// fields carry a read tool's scalar result, like AD-11's <c>meta.outputPath</c>: <see cref="ParentId"/>
/// (<c>get_hierarchy_parent</c>; empty at a notebook), <see cref="Path"/> (<c>get_special_location</c>),
/// <see cref="Link"/> (the hyperlink tools), <see cref="Basis"/> and <see cref="BinaryUnavailable"/>
/// (<c>get_page_content</c>; AD-17, AD-4), <see cref="Binary"/> (<c>get_binary_page_content</c>),
/// <see cref="Filtered"/> and <see cref="PossiblyIncomplete"/> (the search tools; AD-12), <see cref="Result"/> (a
/// stored oversized result and every <c>read_result</c> response; AD-20), <see cref="Withheld"/> (the IDs of the
/// password-protected sections whose pages a broad read left out; AD-21), <see cref="Grants"/> (<c>list_grants</c>) and
/// <see cref="PageId"/> (the page <c>create_page</c> or <c>restore_from_journal</c> made; Phill, 2026-11-10, 2.4 plan Q2),
/// <see cref="ParentId"/> also for the section <c>restore_from_journal</c> wrote to, and <see cref="JournalEntryId"/> (the
/// recovery-journal entry a page write took, for <c>restore_from_journal</c>; Phill, 2026-11-12, 2.11 plan Q1), and
/// <see cref="ObjectId"/> (the section, section group or notebook a create made or found, with <see cref="ParentId"/> for a
/// section or group and <see cref="Path"/>, read back, for a notebook; Phill, 2026-11-13, 5.3 plan Q5; also the object a
/// delete removed, with <see cref="JournalEntryId"/>), and <see cref="RecycleBinId"/> (a soft-deleted page's new ID in
/// Deleted Pages, when it was read back; Phill, 2026-11-13, 5.5 plan Q6). A permanent delete (story 5.6) reports
/// <see cref="ObjectId"/>, <see cref="JournalEntryId"/> (its page, <c>hierarchy</c> or
/// <c>onenoteBackup</c> entry) and, for a section, <see cref="BackupFile"/> (the backup's file name only, never a path) and
/// <see cref="PageEntryIds"/> (its pages' entries in section order, 5.6 plan Q3 b). An export (<c>publish</c>, story 3.3)
/// reports <see cref="ObjectId"/> (the page exported) and <see cref="OutputPath"/> (AD-11: the file's canonical path, which
/// the caller tells the user). A page move (<c>move_hierarchy_object</c>, story 3.4) reports <see cref="ObjectId"/> (the
/// page's new ID), <see cref="ParentId"/> (the section it moved to), <see cref="JournalEntryId"/> (the source section's
/// <c>hierarchy</c> entry) and <see cref="JournalEntryIds"/> (both sections' entries, source then target; 3.4 plan Q1).
/// A page level change (<c>set_page_level</c>, story 3.14) reports <see cref="ObjectId"/> (the page), <see cref="ParentId"/>
/// (its section) and <see cref="JournalEntryId"/> (the section's <c>hierarchy</c> entry, absent when nothing changed); a
/// <c>create_page</c> with <c>parentPageId</c> adds <see cref="JournalEntryId"/> (the section's entry) to <see cref="PageId"/>.
/// A merge (<c>merge_sections</c>, story 3.6) reports <see cref="ObjectId"/> (the source, untouched), <see cref="ParentId"/>
/// (the destination), <see cref="JournalEntryId"/> (the destination's <c>hierarchy</c> entry) and <see cref="PageIds"/> (the
/// copies' new IDs in destination order; Phill, 2026-11-18, 3.6 plan Q1), left out for a password-protected destination
/// (Q6) and when the read-back failed.
/// A stored result whose first index wouldn't fit with its <see cref="Filtered"/> list (backlog 15; Phill, 2026-11-19, Q1 a)
/// carries <see cref="FilteredCount"/> and <see cref="FilteredResultId"/> instead: the list is a second stored result,
/// JSON text read with <c>read_result</c> (AD-20). When it still wouldn't fit, its <see cref="Withheld"/> list moves the same way
/// (D189), as <see cref="WithheldCount"/> and <see cref="WithheldResultId"/>: a JSON array of the section IDs.
/// <c>get_windows</c> (story 4.6) reports OneNote's open windows in <see cref="Windows"/>, an empty list when none is open.
/// <c>list_journal</c> (backlog 27) reports the journal entries it lists in <see cref="JournalEntries"/>, an empty list when there are none.
/// <c>list_protected_pages</c> (backlog 38) reports a protected section's pages in <see cref="PageDates"/>, ID and date only, an
/// empty list for a locked section; a list too long for the text block moves to a stored result as <see cref="PageDatesCount"/>
/// and <see cref="PageDatesResultId"/> (AD-20), a JSON array of the same items.
/// <c>update_page_elements</c> (#295) reports <see cref="NewObjectIds"/> (one entry per inserting edit, in edit order; null for one not
/// found in the read-back) and <see cref="ReplacedObjectIds"/> (elements OneNote re-created under a new ID at the same position, old
/// to new; spine AD-7 Element edits) beside <see cref="Basis"/> and <see cref="JournalEntryId"/>.
/// A full-text <c>find_pages</c> (#323) reports <see cref="Snippets"/>: one excerpt per kept page whose text the server had for the
/// match (read or cached), in document order, an empty list when none; never for a page kept on its title alone or in a
/// password-protected section, and null on a <c>titleOnly</c> search and on <c>find_meta</c>. A list too long for the text block
/// moves to a stored result as <see cref="SnippetsCount"/> and <see cref="SnippetsResultId"/> (AD-20), a JSON array of the same
/// items, after <see cref="Filtered"/> and <see cref="Withheld"/>.
/// They are null, and so omitted on the wire, on every other result.
/// </summary>
public sealed record ToolMeta(
    string CorrelationId,
    string? ParentId = null,
    string? Path = null,
    string? Link = null,
    PageBasisResult? Basis = null,
    int? BinaryUnavailable = null,
    string? Binary = null,
    IReadOnlyList<FilteredPage>? Filtered = null,
    bool? PossiblyIncomplete = null,
    ResultMeta? Result = null,
    IReadOnlyList<string>? Withheld = null,
    IReadOnlyList<GrantListing>? Grants = null,
    string? PageId = null,
    string? JournalEntryId = null,
    string? ObjectId = null,
    string? RecycleBinId = null,
    string? BackupFile = null,
    IReadOnlyList<string>? PageEntryIds = null,
    string? OutputPath = null,
    IReadOnlyList<string>? JournalEntryIds = null,
    IReadOnlyList<string>? PageIds = null,
    int? FilteredCount = null,
    string? FilteredResultId = null,
    IReadOnlyList<WindowListing>? Windows = null,
    int? WithheldCount = null,
    string? WithheldResultId = null,
    IReadOnlyList<JournalListingEntry>? JournalEntries = null,
    IReadOnlyList<PageDate>? PageDates = null,
    int? PageDatesCount = null,
    string? PageDatesResultId = null,
    PermissionRequestView? PermissionRequest = null,
    IReadOnlyList<NewObjectIdEntry?>? NewObjectIds = null,
    IReadOnlyDictionary<string, string>? ReplacedObjectIds = null,
    IReadOnlyList<PageSnippet>? Snippets = null,
    int? SnippetsCount = null,
    string? SnippetsResultId = null);

/// <summary>
/// A permission request as the in-chat form's tools show it (AD-6 Form route). <c>request_permission</c>, on the model's
/// connection, gets only <see cref="PermissionRequestId"/>, <see cref="Kind"/>, <see cref="Status"/> (<c>pending</c>,
/// <c>allowed</c> or <c>denied</c>) and <see cref="ExpiresAt"/>: no names (AD-9). The app-only
/// <c>get_permission_request</c> and <c>answer_permission</c> add the words the form shows, every name as
/// <see cref="Access.DialogText.Shown"/> made it: <see cref="Title"/>, <see cref="Message"/> (the dialog's words, with Deny),
/// the notebook's name and path, a read's section and section groups, its <see cref="Lifetimes"/> to choose from, and once
/// answered the chosen <see cref="Lifetime"/>.
/// </summary>
public sealed record PermissionRequestView(
    string PermissionRequestId,
    string Kind,
    string Status,
    string? ExpiresAt = null,
    string? Tool = null,
    string? Title = null,
    string? Message = null,
    string? NotebookName = null,
    string? NotebookPath = null,
    string? SectionName = null,
    IReadOnlyList<string>? SectionGroups = null,
    IReadOnlyList<LifetimeChoice>? Lifetimes = null,
    string? Lifetime = null,
    string? ObjectKind = null,
    string? ObjectName = null,
    IReadOnlyList<string>? Paths = null,
    IReadOnlyList<string>? Links = null,
    string? Prefill = null,
    IReadOnlyList<string>? OneDriveFolders = null,
    string? GrantKind = null,
    string? MissingFolder = null,
    string? NotebookFolder = null,
    string? AllowLabel = null,
    string? DenyLabel = null);

/// <summary>One lifetime a read request offers: the value the form sends back and the title it shows.</summary>
public sealed record LifetimeChoice(string Value, string Title);

/// <summary>
/// One page of a protected section as <c>list_protected_pages</c> shows it (AD-21 Page dates; backlog 38): its ID and its
/// hierarchy <c>lastModifiedTime</c> as OneNote wrote it, null (so omitted) when OneNote gave none. Nothing else of the page.
/// </summary>
public sealed record PageDate(string PageId, string? LastModifiedTime);

/// <summary>
/// One recovery-journal entry as <c>list_journal</c> shows it (AD-8; backlog 27): its plain metadata only, never content, a file
/// path or name, or a section key. <see cref="EntryId"/> is what <c>restore_from_journal</c> takes (for
/// <see cref="SnapshotKind"/> <c>page</c> only). <see cref="TakenAtUtc"/> is the time in the entry's file name, UTC ISO-8601.
/// <see cref="Title"/> is cut to 1,000 characters and present only when the entry's section was found unprotected now;
/// otherwise <see cref="TitleHidden"/> is <c>protectedSection</c> or <c>notChecked</c>. Every entry has exactly one of them: an
/// untitled one a hidden title too, or an empty <see cref="Title"/>.
/// </summary>
public sealed record JournalListingEntry(
    string EntryId,
    string Operation,
    string OperationClass,
    string SnapshotKind,
    string ObjectId,
    string NotebookName,
    string ParentNamePath,
    string TakenAtUtc,
    bool BinaryComplete,
    string? RecycleBinId = null,
    string? Title = null,
    string? TitleHidden = null);

/// <summary>
/// One grant as <c>list_grants</c> shows it (AD-6, AD-10). <see cref="Kind"/> is <c>readSection</c> for an AD-21 read
/// grant, whose <see cref="Key"/> is its <c>SectionKey</c>, <see cref="Status"/> <c>active</c>, <c>sectionNotOpen</c>
/// or <c>expired</c>, and <see cref="Lifetime"/> <c>once</c> (this process's live window, never stored), <c>hours</c> or
/// <c>untilRevoked</c>. It is <c>writeNotebook</c> for an AD-6 write grant, whose <see cref="Key"/> and
/// <see cref="NotebookKey"/> are its <c>NotebookKey</c>, <see cref="Status"/> <c>active</c> or <c>notebookNotOpen</c>,
/// and <see cref="Lifetime"/> always <c>untilRevoked</c>. <see cref="Name"/> and <see cref="IdAtGrant"/> are stored for
/// information only. Dates are UTC ISO-8601. <see cref="Prompt"/> is <c>form</c> for a grant given in the in-chat permission
/// form (AD-6 Form route), else omitted.
/// </summary>
public sealed record GrantListing(
    string Kind,
    string Key,
    string Name,
    string NotebookKey,
    string IdAtGrant,
    string GrantedAt,
    string GrantedVia,
    string Lifetime,
    string Status,
    string? ExpiresAt = null,
    string? Prompt = null);

/// <summary>
/// One OneNote window as <c>get_windows</c> shows it (story 4.6; spike 4.12), in OneNote's <c>Item</c> order.
/// <see cref="Handle"/> names it for <c>navigate_to</c>'s <c>window</c> argument (an inner pane's handle, not the frame's;
/// W1), as <see cref="OneNoteMcp.Core.OneNoteWindow.HandleOf"/> gives it. <see cref="Current"/> is true for OneNote's current window. An ID OneNote returned empty is null, so omitted on the
/// wire, never an empty ID (W5): <see cref="PageId"/> is also omitted for a page in a protected section without a read grant
/// at the call's start (AD-21). <see cref="DockedLocation"/> is <c>default</c>, <c>none</c>, <c>left</c>, <c>right</c>,
/// <c>top</c> or <c>bottom</c>, or OneNote's number for any other value. <see cref="SideNote"/> is true for a quick note
/// (W3).
/// </summary>
public sealed record WindowListing(
    int Handle,
    bool Current,
    bool Active,
    bool FullPageView,
    string DockedLocation,
    bool SideNote,
    string? NotebookId = null,
    string? SectionGroupId = null,
    string? SectionId = null,
    string? PageId = null);
