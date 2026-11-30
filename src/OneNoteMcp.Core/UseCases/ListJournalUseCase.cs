using System.Globalization;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>list_journal</c> (AD-8, AD-21; backlog 27): a server-side <c>Read</c> tool (AD-7) that lists recovery-journal entries newest
/// first, from their plain metadata only, so a lost <c>meta.journalEntryId</c> can be found again. It takes no lock, changes no
/// file, opens no dialog and decrypts nothing.
/// <list type="bullet">
/// <item>The journal folder and the stored read grants come from one read of <c>settings.json</c> at the call's start.</item>
/// <item>Then one <c>GetHierarchy</c> of everything open at <c>sections</c> level, on every call, whatever the journal holds, so
/// neither the call nor its failure tells anything about the entries. When it fails (OneNote isn't running), the call is still ok:
/// no plain entry's section can be checked, so each is listed without its title, and <c>titlesNotChecked</c> says so.</item>
/// <item>Then the files are scanned off the caller's thread (<see cref="JournalListing"/>).</item>
/// <item>An entry protected at the snapshot is listed, without its title, only when a read grant for its exact <c>SectionKey</c> is
/// held at the call's start; a plain entry whose section <see cref="TitleCheck"/> finds protected now, only with one for that
/// section's current <c>SectionKey</c> (Phill, 2026-11-29). Otherwise both are left out alike: one <c>readNotGranted</c> warning
/// says some were, never how many, and only when no time range was given and the whole journal was looked through.</item>
/// <item>Every entry has a <c>title</c> (empty for an untitled one) or a <c>titleHidden</c>.</item>
/// <item>The oldest entries are dropped until the text block fits <c>results.inlineMaxChars</c> (AD-20), at least one kept.</item>
/// </list>
/// </summary>
public sealed class ListJournalUseCase(IOneNoteGateway gateway, ReadAccess access, Func<SettingsSnapshot> settings, TimeProvider clock, ITextBlockMeasure measure) : IUseCase
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    /// <summary>
    /// What to do about left-out entries. A grant is for a section's current path, and an entry goes by the path it was taken
    /// at, so it warns that a later grant may not list them.
    /// </summary>
    public static string LeftOutUserAction { get; } =
        "Listing them needs the user's permission to read the section, which you can't give. Tell the user, and if they want it, they can run "
        + GrantCli.Run("--read-section \"<section name>\"") + ", or accept the dialog that appears when you read one of the section's pages "
        + "(get_page_content) in a client that supports it, such as Claude Code. Then repeat this call. A grant given after the section was renamed, moved or deleted doesn't list entries taken while it was protected before that.";

    /// <summary>The longest title shown, in UTF-16 characters.</summary>
    public const int MaxTitleChars = 1_000;

    private static readonly string[] TimeFormats = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mmK"];

    public OperationClass Class => OperationClass.Read;

    /// <summary>Test seam: runs with each entry file's path before it is opened.</summary>
    internal Action<string>? BeforeOpen { get; set; }

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string objectId, string startTime, string endTime, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // A bad argument reads nothing.
        var filter = Filter(objectId ?? string.Empty, startTime ?? string.Empty, endTime ?? string.Empty, limit);
        var snapshot = settings();
        var granted = access.HeldReadGrants(snapshot);
        var (open, hierarchyWarnings) = await OpenAsync(snapshot, ct).ConfigureAwait(false);
        var listing = new JournalListing(snapshot.Journal.Path, clock) { BeforeOpen = BeforeOpen };
        var scan = await Task.Run(() => listing.Scan(filter, granted, header => TitleCheck.Check(header, open), ct), ct).ConfigureAwait(false);

        var entries = scan.Entries.Select(Listing).ToList();
        IReadOnlyList<ToolWarning> before =
        [
            .. InvalidSettings(snapshot) is { } invalid ? [invalid] : Array.Empty<ToolWarning>(),
            .. NotListedWarnings(scan),
            .. hierarchyWarnings,
        ];

        var inlineMax = context.Results?.InlineMaxChars ?? snapshot.Results.InlineMaxChars;
        for (var count = entries.Count; ; count--)
        {
            var cut = scan.More || count < entries.Count;
            var warnings = new List<ToolWarning>(before);
            if (cut)
            {
                warnings.Add(More(entries[count - 1].TakenAtUtc, bySize: count < entries.Count));
            }

            if (scan.Stopped && !(cut && filter.HasTimeRange))
            {
                warnings.Add(Stopped(scan, filter, cut));
            }

            var success = new ToolSuccess(null, new ToolMeta(context.CorrelationId, JournalEntries: entries[..count]), warnings);
            if (count <= 1 || measure.TextBlock(success) <= inlineMax)
            {
                return success;
            }
        }
    }

    private static JournalFilter Filter(string objectId, string startTime, string endTime, int limit)
    {
        if (limit is < 1 or > MaxLimit)
        {
            throw Invalid($"list_journal's argument \"limit\" must be from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}.", "Call again with a limit in that range, or without one.");
        }

        var start = Time(nameof(startTime), startTime);
        var end = Time(nameof(endTime), endTime);
        return start > end
            ? throw Invalid("list_journal's argument \"startTime\" is after \"endTime\".", "Call again with startTime at or before endTime.")
            : new JournalFilter(objectId, start, end, limit);
    }

    /// <summary>An ISO 8601 date and time as UTC (no offset means UTC); null when none was given.</summary>
    private static DateTime? Time(string name, string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(value, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.UtcDateTime
            : throw Invalid($"list_journal's argument \"{name}\" isn't an ISO 8601 date and time.", $"Call again with {name} as a UTC date and time such as 2026-11-29T14:30:00Z, or without it.");
    }

    private static OneNoteException Invalid(string message, string userAction) =>
        new(ErrorCode.InvalidArgument, message, userAction: userAction, retryable: false);

    /// <summary>Everything open, with each section's protection now; empty, with a warning, when it couldn't be read.</summary>
    private async Task<(IReadOnlyList<OpenHierarchyNotebook> Open, IReadOnlyList<ToolWarning> Warnings)> OpenAsync(SettingsSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Sections, ct).ConfigureAwait(false);
            var protection = access.Protection();
            var open = XmlReads.Readable(() => OpenHierarchyNodes.Find(xml, protection.UnderRoot), "GetHierarchy");

            // The call's own settingsInvalid warning already covers the protected locations.
            return (open, snapshot.Status is SettingsStatus.Invalid or SettingsStatus.NewerSchema ? [] : protection.Warnings);
        }
        catch (OneNoteException ex) when (ex.Code != ErrorCode.Cancelled)
        {
            return ([],
            [
                new ToolWarning(
                    ToolWarnings.TitlesNotChecked,
                    $"OneNote's hierarchy couldn't be read ({ex.Code}), so whether any entry's section is password-protected now isn't known: no title is shown (titleHidden notChecked).",
                    "If the titles matter, ask the user to check that OneNote is running and responding, then call again."),
            ]);
        }
    }

    private static JournalListingEntry Listing(JournalListed entry)
    {
        var header = entry.Header;
        return new JournalListingEntry(
            header.EntryId.ToString("D", CultureInfo.InvariantCulture),
            header.Operation,
            header.OperationClass,
            header.SnapshotKind,
            header.ObjectId,
            header.NotebookName,
            header.ParentNamePath,
            SettingsWriter.Format(entry.TakenAtUtc),
            header.BinaryComplete,
            header.RecycleBinId,
            entry.TitleHidden is null ? Cut(header.Title ?? string.Empty) : null,
            entry.TitleHidden);
    }

    /// <summary>The first <see cref="MaxTitleChars"/> characters, never ending inside a surrogate pair.</summary>
    private static string Cut(string title) =>
        title.Length <= MaxTitleChars ? title
        : title[..(char.IsHighSurrogate(title[MaxTitleChars - 1]) ? MaxTitleChars - 1 : MaxTitleChars)];

    private static ToolWarning? InvalidSettings(SettingsSnapshot snapshot)
    {
        if (snapshot.Status is not (SettingsStatus.Invalid or SettingsStatus.NewerSchema))
        {
            return null;
        }

        var why = snapshot.Status == SettingsStatus.NewerSchema
            ? "settings.json was written by a newer version of OneNoteMcp"
            : $"settings.json is invalid ({snapshot.Reason})";
        return new ToolWarning(
            ToolWarnings.SettingsInvalid,
            why + ", so its saved read grants count as absent, and the default journal folder was listed, whatever journal.path says. Protected locations are this server's last valid ones, or the defaults.",
            "Ask the user to fix settings.json, or to update OneNoteMcp if a newer version wrote it.");
    }

    private static IEnumerable<ToolWarning> NotListedWarnings(JournalScan scan)
    {
        if (scan.LeftOut == true)
        {
            yield return new ToolWarning(
                ToolWarnings.ReadNotGranted,
                "Some journal entries of password-protected sections without a read grant were left out. This is said of the whole journal, whatever objectId or limit was asked for.",
                LeftOutUserAction);
        }

        if (scan.Skipped == true)
        {
            yield return new ToolWarning(
                ToolWarnings.JournalEntriesSkipped,
                "Some journal entry files couldn't be listed: damaged, in use, too slow to read, a link, not the entry their name says, or written by a newer version of OneNoteMcp. This is said of the whole journal.",
                "If the entry you need isn't listed, tell the user, who can update OneNoteMcp or look at the journal folder.");
        }
    }

    private static ToolWarning More(string endTime, bool bySize) => new(
        ToolWarnings.MoreEntries,
        "There are more matching entries, older than the last one listed.",
        $"To see them, call list_journal again with the same arguments and endTime \"{endTime}\" (the last entry's takenAtUtc; that entry is listed again). If that returns nothing new, "
            + (bySize ? "ask the user to raise results.inlineMaxChars in settings.json: the list was cut to fit it." : "use a larger limit."));

    private static ToolWarning Stopped(JournalScan scan, JournalFilter filter, bool cut)
    {
        // Only ever the time of an entry the caller may see (JournalScan), so no left-out entry's time is given.
        var resume = !cut && scan.ResumeAtUtc is { } at && !(at >= filter.EndUtc) ? SettingsWriter.Format(at) : null;
        return new ToolWarning(
            ToolWarnings.JournalScanStopped,
            $"Looking through the journal took over {JournalListing.Budget.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s, so older entries weren't looked at"
                + (filter.HasTimeRange ? "." : ", and whether any were left out or skipped isn't said."),
            cut ? "Go on as moreEntries says."
                : resume is not null ? $"To go on, call list_journal again with the same arguments and endTime \"{resume}\" (some entries may be listed again)."
                : "Tell the user the journal folder is too slow, or holds too much, to search this way; an earlier endTime may still work.");
    }
}
