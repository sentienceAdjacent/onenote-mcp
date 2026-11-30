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
/// <item>The journal folder and the stored read grants come from one read of <c>settings.json</c> at the call's start. The files
/// are scanned off the caller's thread (<see cref="JournalListing"/>).</item>
/// <item>A protected entry is listed, without its title, only when a read grant for its exact <c>SectionKey</c> is held at the
/// call's start; otherwise it is only counted, in <c>meta.withheldEntries</c> and one <c>readNotGranted</c> warning.</item>
/// <item>A plain entry's title is shown only when <see cref="TitleCheck"/> finds its section unprotected now. That needs one
/// <c>GetHierarchy</c> of the open notebooks at <c>sections</c> level, made only when a listed plain entry has a title; when it
/// fails, the titles stay hidden and the call is still ok.</item>
/// <item>The oldest entries are dropped until the text block fits <c>results.inlineMaxChars</c> (AD-20), at least one kept.</item>
/// </list>
/// </summary>
public sealed class ListJournalUseCase(IOneNoteGateway gateway, ReadAccess access, Func<SettingsSnapshot> settings, TimeProvider clock, ITextBlockMeasure measure) : IUseCase
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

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
        var listing = new JournalListing(snapshot.Journal.Path, clock) { BeforeOpen = BeforeOpen };
        var scan = await Task.Run(() => listing.Scan(filter, granted, ct), ct).ConfigureAwait(false);

        var (hidden, titleWarnings) = await TitlesAsync(scan.Entries, snapshot, ct).ConfigureAwait(false);
        var entries = scan.Entries.Select((e, i) => Listing(e, hidden[i])).ToList();
        IReadOnlyList<ToolWarning> before = InvalidSettings(snapshot) is { } invalid ? [invalid] : [];

        var inlineMax = context.Results?.InlineMaxChars ?? snapshot.Results.InlineMaxChars;
        for (var count = entries.Count; ; count--)
        {
            var cut = scan.More || count < entries.Count;
            var leftOut = cut ? scan.Entries[count - 1].LeftOut : scan.LeftOut;
            var warnings = new List<ToolWarning>([.. before, .. LeftOutWarnings(leftOut), .. titleWarnings]);
            if (cut)
            {
                // A cut list goes on from its own last entry, so a deadline further back no longer matters.
                warnings.Add(More(entries[count - 1].TakenAtUtc, bySize: count < entries.Count));
            }
            else if (scan.StoppedAtUtc is { } stoppedAt)
            {
                warnings.Add(Stopped(stoppedAt, filter.EndUtc));
            }

            var success = new ToolSuccess(
                null,
                new ToolMeta(context.CorrelationId, JournalEntries: entries[..count], WithheldEntries: leftOut.Withheld),
                warnings);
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

    /// <summary>Why each entry's title is hidden, in order; null to show it (or when it has none).</summary>
    private async Task<(IReadOnlyList<string?> Hidden, IReadOnlyList<ToolWarning> Warnings)> TitlesAsync(IReadOnlyList<JournalListed> entries, SettingsSnapshot snapshot, CancellationToken ct)
    {
        IReadOnlyList<OpenHierarchyNotebook> open = [];
        IReadOnlyList<ToolWarning> warnings = [];
        if (entries.Any(e => HasTitle(e.Header)))
        {
            try
            {
                var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Sections, ct).ConfigureAwait(false);
                var protection = access.Protection();
                open = XmlReads.Readable(() => OpenHierarchyNodes.Find(xml, protection.UnderRoot), "GetHierarchy");

                // The call's own settingsInvalid warning already covers the protected locations.
                warnings = snapshot.Status is SettingsStatus.Invalid or SettingsStatus.NewerSchema ? [] : protection.Warnings;
            }
            catch (OneNoteException ex) when (ex.Code != ErrorCode.Cancelled)
            {
                warnings =
                [
                    new ToolWarning(
                        ToolWarnings.TitlesNotChecked,
                        $"OneNote's hierarchy couldn't be read ({ex.Code}), so whether the entries' sections are password-protected now isn't known and no title is shown (titleHidden notChecked).",
                        "If the titles matter, ask the user to check that OneNote is running and responding, then call again."),
                ];
            }
        }

        return ([.. entries.Select(e => e.Header.SectionKey is not null || HasTitle(e.Header) ? TitleCheck.Hidden(e.Header, open) : null)], warnings);
    }

    private static bool HasTitle(JournalEntryHeader header) => !string.IsNullOrEmpty(header.Title);

    private static JournalListingEntry Listing(JournalListed entry, string? hidden)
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
            hidden is null && HasTitle(header) ? Cut(header.Title!) : null,
            hidden);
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

    private static IEnumerable<ToolWarning> LeftOutWarnings(JournalLeftOut leftOut)
    {
        if (leftOut.Withheld > 0)
        {
            yield return new ToolWarning(
                ToolWarnings.ReadNotGranted,
                $"Left out of the list: {Entries(leftOut.Withheld)} from password-protected sections without a read grant, counted whatever objectId was asked for.",
                ReadAccess.WithheldUserAction);
        }

        if (leftOut.Unreadable + leftOut.Newer > 0)
        {
            yield return new ToolWarning(
                ToolWarnings.JournalEntriesSkipped,
                $"Journal entry files skipped: {leftOut.Unreadable.ToString(CultureInfo.InvariantCulture)} unreadable (damaged, in use, or not the entry their name says), {leftOut.Newer.ToString(CultureInfo.InvariantCulture)} newer than this server reads.",
                leftOut.Newer > 0 ? "Use a newer version of the OneNote MCP server to list the newer ones." : null);
        }
    }

    private static string Entries(int count) =>
        count == 1 ? "1 journal entry" : count.ToString(CultureInfo.InvariantCulture) + " journal entries";

    private static ToolWarning More(string endTime, bool bySize) => new(
        ToolWarnings.MoreEntries,
        "There are more matching entries, older than the last one listed.",
        $"To see them, call list_journal again with the same arguments and endTime \"{endTime}\" (the last entry's takenAtUtc; that entry is listed again). If that returns nothing new, "
            + (bySize ? "ask the user to raise results.inlineMaxChars in settings.json: the list was cut to fit it." : "use a larger limit."));

    private static ToolWarning Stopped(DateTime stoppedAtUtc, DateTime? endUtc)
    {
        // Rounded up, so it isn't an entry's own time, but never past the caller's endTime.
        var ticks = (stoppedAtUtc.Ticks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;
        var second = new DateTime(Math.Min(ticks, DateTime.MaxValue.Ticks), DateTimeKind.Utc);
        var endTime = SettingsWriter.Format(endUtc < second ? endUtc.Value : second);
        return new ToolWarning(
            ToolWarnings.JournalScanStopped,
            $"Looking through the journal took over {JournalListing.Budget.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s, so older entries weren't looked at.",
            $"To go on, call list_journal again with the same arguments and endTime \"{endTime}\" (some entries may be listed again). If that stops at the same time again, tell the user the journal folder is too slow to search.");
    }
}
