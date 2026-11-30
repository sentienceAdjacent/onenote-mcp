namespace OneNoteMcp.Core.Journal;

/// <summary>What <c>list_journal</c> lists: an ID to match ordinally (empty for any), an inclusive UTC time range over the file names' times, and how many entries.</summary>
public sealed record JournalFilter(string ObjectId, DateTime? StartUtc, DateTime? EndUtc, int Limit);

/// <summary>What a listing left out among the entries it looked at: protected ones without a read grant, damaged ones, and ones a newer server wrote.</summary>
public sealed record JournalLeftOut(int Withheld, int Unreadable, int Newer);

/// <summary>One listed entry, the UTC time in its file's name, and what was left out among the entries newer than it.</summary>
public sealed record JournalListed(JournalEntryHeader Header, DateTime TakenAtUtc, JournalLeftOut LeftOut);

/// <summary>
/// One listing, newest first. <see cref="More"/>: there are matches beyond the limit, and <see cref="LeftOut"/> then covers only
/// what is newer than the last entry listed. <see cref="StoppedAtUtc"/>: the deadline passed, and this is the time of the
/// newest entry not looked at.
/// </summary>
public sealed record JournalScan(IReadOnlyList<JournalListed> Entries, bool More, JournalLeftOut LeftOut, DateTime? StoppedAtUtc);

/// <summary>
/// Lists the journal's entries newest first from their plain metadata (AD-8; backlog 27), for <c>list_journal</c>. The names
/// come from one read of the folder; the time in the name orders and filters them, so a file outside the range is never
/// opened. Each remaining file's header is read (<see cref="JournalEntryHeader"/>) until one entry more than the limit matched,
/// or <see cref="Budget"/> has passed (checked between files; at least one file is always looked at). Nothing is ever written,
/// and no lock is taken: other processes write and prune the same folder, so a file that vanished is skipped silently.
/// <para>What is withheld or unreadable is counted before the ID filter, so the counts never tell whether an entry the caller
/// may not see has the ID asked for.</para>
/// </summary>
public sealed class JournalListing
{
    /// <summary>How long one listing may go on opening files.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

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

    /// <summary>
    /// Runs the listing. <paramref name="granted"/> says whether a read grant is held for a section key. Throws
    /// <see cref="ErrorCode.JournalFailed"/>, with no path in the message, when the folder can't be listed; a missing folder is
    /// an empty journal.
    /// </summary>
    public JournalScan Scan(JournalFilter filter, Func<string, bool> granted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(granted);

        var start = clock.GetTimestamp();
        var listed = new List<JournalListed>();
        var leftOut = new JournalLeftOut(0, 0, 0);
        var first = true;
        foreach (var file in Files(filter))
        {
            ct.ThrowIfCancellationRequested();
            if (!first && clock.GetElapsedTime(start) >= Budget)
            {
                return new JournalScan(listed, false, leftOut, file.TakenAtUtc);
            }

            first = false;
            BeforeOpen?.Invoke(file.Path);
            var (status, header) = JournalEntryHeader.Read(file.Path, file.EntryId, granted, ct);
            switch (status)
            {
                case JournalHeaderStatus.Withheld:
                    leftOut = leftOut with { Withheld = leftOut.Withheld + 1 };
                    break;
                case JournalHeaderStatus.Unreadable:
                    leftOut = leftOut with { Unreadable = leftOut.Unreadable + 1 };
                    break;
                case JournalHeaderStatus.Newer:
                    leftOut = leftOut with { Newer = leftOut.Newer + 1 };
                    break;
                case JournalHeaderStatus.Ok when Matches(header!, filter.ObjectId):
                    if (listed.Count == filter.Limit)
                    {
                        return new JournalScan(listed, true, listed[^1].LeftOut, null);
                    }

                    listed.Add(new JournalListed(header!, file.TakenAtUtc, leftOut));
                    break;
            }
        }

        return new JournalScan(listed, false, leftOut, null);
    }

    private static bool Matches(JournalEntryHeader header, string objectId) =>
        objectId.Length == 0
        || string.Equals(header.ObjectId, objectId, StringComparison.Ordinal)
        || string.Equals(header.RecycleBinId, objectId, StringComparison.Ordinal)
        || string.Equals(header.ParentId, objectId, StringComparison.Ordinal);

    /// <summary>The entry files in the time range, newest first; the name, descending, breaks a tie. A name whose timestamp isn't a real date isn't an entry's, as for the pruner.</summary>
    private List<(string Path, string Name, Guid EntryId, DateTime TakenAtUtc)> Files(JournalFilter filter)
    {
        var files = new List<(string Path, string Name, Guid EntryId, DateTime TakenAtUtc)>();
        try
        {
            if (!Directory.Exists(folder))
            {
                return files;
            }

            foreach (var path in Directory.EnumerateFiles(folder, "*" + JournalFiles.Extension, SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                if (JournalFiles.TryParseEntryId(name, out var entryId)
                    && JournalFiles.TryParseTimestamp(name, out var takenAtUtc)
                    && !(takenAtUtc < filter.StartUtc)
                    && !(takenAtUtc > filter.EndUtc))
                {
                    files.Add((path, name, entryId, takenAtUtc));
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
