namespace OneNoteMcp.Core.Journal;

/// <summary>What <c>list_journal</c> lists: an ID to match ordinally (empty for any), an inclusive UTC time range over the file names' times, and how many entries.</summary>
public sealed record JournalFilter(string ObjectId, DateTime? StartUtc, DateTime? EndUtc, int Limit)
{
    /// <summary>True when a start or an end was given: the listing then says nothing about what it left out.</summary>
    public bool HasTimeRange => StartUtc is not null || EndUtc is not null;
}

/// <summary>One listed entry, the UTC time in its file's name, and why its title may not be shown (null when it may).</summary>
public sealed record JournalListed(JournalEntryHeader Header, DateTime TakenAtUtc, string? TitleHidden);

/// <summary>
/// One listing, newest first. <see cref="More"/>: there are matches beyond the limit. <see cref="Stopped"/>: the time ran out;
/// <see cref="ResumeAtUtc"/> is then the time of the last entry looked at that the caller may see, or null when there was none.
/// It is never the time of an entry left out. <see cref="LeftOut"/> and <see cref="Skipped"/>: whether the journal holds
/// protected entries the caller may not see, and files that couldn't be listed. Both are null unless no time range was given
/// and the whole journal was looked through, so that neither depends on the ID, the limit, a range or where the time ran out.
/// </summary>
public sealed record JournalScan(IReadOnlyList<JournalListed> Entries, bool More, bool Stopped, DateTime? ResumeAtUtc, bool? LeftOut, bool? Skipped);

/// <summary>
/// Lists the journal's entries newest first from their plain metadata (AD-8; backlog 27), for <c>list_journal</c>. The names
/// come from one read of the folder; the time in the name orders and filters them, so a file outside the range is never
/// opened. Nothing is ever written, and no lock is taken: other processes write and prune the same folder, so a file that
/// vanished is skipped silently. A link is never opened.
/// <para>
/// With a time range, reading stops once one entry more than the limit matched. Without one, every file's header is read, even
/// after the list is full: whether anything was left out is one yes or no for the whole journal (Phill, 2026-11-29), and an
/// answer for less of it, or work that ended at the first such entry, would tell when a left-out entry was taken.
/// </para>
/// </summary>
public sealed class JournalListing
{
    /// <summary>How long one listing may go on reading the folder and opening files.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    /// <summary>How long one file may take before it counts as unreadable, so one hostile file can't use up the budget.</summary>
    public static readonly TimeSpan FileBudget = TimeSpan.FromSeconds(5);

    private readonly string folder;
    private readonly TimeProvider clock;

    public JournalListing(string folder, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(clock);
        this.folder = folder;
        this.clock = clock;
    }

    /// <summary>Test seam: runs with the file's path before each is opened.</summary>
    internal Action<string>? BeforeOpen { get; set; }

    /// <summary>Test seam: runs with the path of each file the folder read meets.</summary>
    internal Action<string>? WhileEnumerating { get; set; }

    /// <summary>
    /// Runs the listing. <paramref name="granted"/> says whether a read grant is held for a section key;
    /// <paramref name="check"/> is asked for each plain entry (<see cref="TitleCheck"/>). Throws
    /// <see cref="ErrorCode.JournalFailed"/>, with no path in the message, when the folder can't be listed in time; a missing
    /// folder is an empty journal.
    /// </summary>
    public JournalScan Scan(JournalFilter filter, Func<string, bool> granted, Func<JournalEntryHeader, TitleCheckResult> check, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(check);

        var start = clock.GetTimestamp();
        var listed = new List<JournalListed>();
        bool more = false, leftOut = false, skipped = false;
        DateTime? lastSeen = null;
        foreach (var file in Files(filter, start, ct))
        {
            ct.ThrowIfCancellationRequested();
            var fileStart = clock.GetTimestamp();
            var status = JournalHeaderStatus.Unreadable;
            JournalEntryHeader? header = null;
            if (OutOfTime(start))
            {
                status = JournalHeaderStatus.OutOfTime;
            }
            else if (!file.IsLink)
            {
                BeforeOpen?.Invoke(file.Path);
                (status, header) = JournalEntryHeader.Read(file.Path, file.EntryId, granted, ct, () =>
                    OutOfTime(start) ? JournalHeaderStatus.OutOfTime
                    : clock.GetElapsedTime(fileStart) >= FileBudget ? JournalHeaderStatus.Unreadable
                    : null);
            }

            switch (status)
            {
                case JournalHeaderStatus.OutOfTime:
                    return new JournalScan(listed, more, true, lastSeen, null, null);
                case JournalHeaderStatus.Withheld:
                    leftOut = true;
                    break;
                case JournalHeaderStatus.Unreadable or JournalHeaderStatus.Newer:
                    skipped = true;
                    break;
                case JournalHeaderStatus.Ok:
                    var checkedEntry = header!.SectionKey is null ? check(header) : TitleCheckResult.Protected([]);
                    if (header.SectionKey is null && checkedEntry.IsProtected && !(checkedEntry.SectionKeys.Count > 0 && checkedEntry.SectionKeys.All(granted)))
                    {
                        // Protected since the snapshot: left out as any protected entry is (Phill, 2026-11-29).
                        leftOut = true;
                        break;
                    }

                    lastSeen = file.TakenAtUtc;
                    if (more || !Matches(header, filter.ObjectId))
                    {
                        break;
                    }

                    if (listed.Count < filter.Limit)
                    {
                        listed.Add(new JournalListed(header, file.TakenAtUtc, checkedEntry.Hidden));
                        break;
                    }

                    more = true;
                    if (filter.HasTimeRange)
                    {
                        return new JournalScan(listed, true, false, null, null, null);
                    }

                    break;
            }
        }

        return filter.HasTimeRange
            ? new JournalScan(listed, more, false, null, null, null)
            : new JournalScan(listed, more, false, null, leftOut, skipped);
    }

    private bool OutOfTime(long start) => clock.GetElapsedTime(start) >= Budget;

    private static bool Matches(JournalEntryHeader header, string objectId) =>
        objectId.Length == 0
        || string.Equals(header.ObjectId, objectId, StringComparison.Ordinal)
        || string.Equals(header.RecycleBinId, objectId, StringComparison.Ordinal)
        || string.Equals(header.ParentId, objectId, StringComparison.Ordinal);

    /// <summary>The entry files in the time range, newest first; the name, descending, breaks a tie. A name whose timestamp isn't a real date isn't an entry's, as for the pruner.</summary>
    private List<(string Path, string Name, Guid EntryId, DateTime TakenAtUtc, bool IsLink)> Files(JournalFilter filter, long start, CancellationToken ct)
    {
        var files = new List<(string Path, string Name, Guid EntryId, DateTime TakenAtUtc, bool IsLink)>();
        try
        {
            if (!Directory.Exists(folder))
            {
                return files;
            }

            foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*" + JournalFiles.Extension, SearchOption.TopDirectoryOnly))
            {
                WhileEnumerating?.Invoke(info.FullName);
                ct.ThrowIfCancellationRequested();
                if (OutOfTime(start))
                {
                    // The folder's order isn't by time, so part of it can't be listed newest first.
                    throw new OneNoteException(
                        ErrorCode.JournalFailed,
                        $"Reading the journal folder took over {Budget.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} s.",
                        userAction: "Tell the user that the journal folder is too slow, or holds too many files, to list.",
                        retryable: false);
                }

                var name = info.Name;
                if (JournalFiles.TryParseEntryId(name, out var entryId)
                    && JournalFiles.TryParseTimestamp(name, out var takenAtUtc)
                    && !(takenAtUtc < filter.StartUtc)
                    && !(takenAtUtc > filter.EndUtc))
                {
                    files.Add((info.FullName, name, entryId, takenAtUtc, info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new OneNoteException(ErrorCode.JournalFailed, $"The journal folder couldn't be listed ({ex.GetType().Name}).", innerException: ex);
        }

        files.Sort((a, b) => a.TakenAtUtc != b.TakenAtUtc
            ? b.TakenAtUtc.CompareTo(a.TakenAtUtc)
            : string.CompareOrdinal(b.Name, a.Name));
        return files;
    }
}
