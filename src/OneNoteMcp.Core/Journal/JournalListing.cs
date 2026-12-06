namespace OneNoteMcp.Core.Journal;

/// <summary>What <c>list_journal</c> lists: an ID to match ordinally (empty for any), an inclusive UTC time range over the file names' times, and how many entries.</summary>
public sealed record JournalFilter(string ObjectId, DateTime? StartUtc, DateTime? EndUtc, int Limit);

/// <summary>One listed entry, the UTC time in its file's name, and why its title may not be shown (null when it may).</summary>
public sealed record JournalListed(JournalEntryHeader Header, DateTime TakenAtUtc, string? TitleHidden);

/// <summary>
/// One listing, newest first. <see cref="More"/>: there are matches beyond the limit. <see cref="Stopped"/>: the time ran out;
/// <see cref="ResumeAtUtc"/> is then the time of the last entry looked at that the caller may see, or null when there was none.
/// It is never the time of an entry left out. Nothing says whether anything was left out, or couldn't be read, since such a file
/// may be a protected entry's (Phill, 2026-11-29).
/// </summary>
public sealed record JournalScan(IReadOnlyList<JournalListed> Entries, bool More, bool Stopped, DateTime? ResumeAtUtc);

/// <summary>
/// Lists the journal's entries newest first from their plain metadata (AD-8; backlog 27), for <c>list_journal</c>. The names
/// come from one read of the folder; the time in the name orders and filters them, so a file outside the range is never
/// opened. Nothing is ever written, and no lock is taken: other processes write and prune the same folder, so a file that
/// vanished is skipped silently. A link is never opened.
/// <para>Reading stops once one entry more than the limit matched.</para>
/// </summary>
public sealed class JournalListing
{
    /// <summary>How long one listing may go on reading the folder and opening files.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    /// <summary>How long one file may take before it counts as unreadable, so one hostile file can't use up the budget.</summary>
    public static readonly TimeSpan FileBudget = TimeSpan.FromSeconds(5);

    private readonly IReadOnlyList<string> folders;
    private readonly TimeProvider clock;

    public JournalListing(string folder, TimeProvider clock)
        : this([folder], clock)
    {
    }

    /// <summary>
    /// A listing over several journal folders, merged newest first (AD-10 Where the files live): the journal's folder first,
    /// then the old default journal, read in place as a second, read-only source. Only the first folder's failure to be
    /// listed fails the call; a later one that can't be listed is passed over, as if empty.
    /// </summary>
    public JournalListing(IReadOnlyList<string> folders, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(clock);
        if (folders.Count == 0 || folders.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("At least one journal folder, none empty, is needed.", nameof(folders));
        }

        this.folders = folders;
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
                    return new JournalScan(listed, false, true, lastSeen);
                case JournalHeaderStatus.Ok:
                    var checkedEntry = header!.SectionKey is null ? check(header) : TitleCheckResult.Protected([]);
                    if (header.SectionKey is null && checkedEntry.IsProtected && !(checkedEntry.SectionKeys.Count > 0 && checkedEntry.SectionKeys.All(granted)))
                    {
                        // Protected since the snapshot: left out as any protected entry is (Phill, 2026-11-29).
                        break;
                    }

                    lastSeen = file.TakenAtUtc;
                    if (!Matches(header, filter.ObjectId))
                    {
                        break;
                    }

                    if (listed.Count == filter.Limit)
                    {
                        return new JournalScan(listed, true, false, null);
                    }

                    listed.Add(new JournalListed(header, file.TakenAtUtc, checkedEntry.Hidden));
                    break;
            }
        }

        return new JournalScan(listed, false, false, null);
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
        for (var i = 0; i < folders.Count; i++)
        {
            try
            {
                AddFiles(folders[i], filter, start, files, ct);
            }
            catch (OneNoteException ex) when (i > 0 && ex.Code == ErrorCode.JournalFailed)
            {
                // The old journal is a second, read-only source: one that can't be listed doesn't fail the call.
            }
        }

        files.Sort((a, b) => a.TakenAtUtc != b.TakenAtUtc
            ? b.TakenAtUtc.CompareTo(a.TakenAtUtc)
            : string.CompareOrdinal(b.Name, a.Name));
        return files;
    }

    private void AddFiles(string folder, JournalFilter filter, long start, List<(string Path, string Name, Guid EntryId, DateTime TakenAtUtc, bool IsLink)> files, CancellationToken ct)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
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
    }
}
