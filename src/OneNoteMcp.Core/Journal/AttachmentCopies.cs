using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Journal;

/// <summary>
/// One attachment or recording whose bytes a journal entry kept (AD-8, AD-10; backlog 40): its <see cref="Index"/> among the
/// page's <c>one:InsertedFile</c> and <c>one:MediaFile</c> elements in the entry's XML, the element's <c>objectID</c> (its
/// own, else its nearest ancestor's), its kind (<c>attachment</c> or <c>media</c>), its length in bytes, and, for an
/// unprotected entry only, the SHA-256 of its bytes as lower-case hex. A protected entry has no hash: a plain hash would
/// show that a known file was there, and DPAPI authenticates its copy instead.
/// </summary>
public sealed record KeptFile(int Index, string? ObjectId, string Kind, long Bytes, string? Sha256 = null);

/// <summary>
/// The limits on the journal's copies (Phill, Inbox, 2026-12-01 and 2026-12-03): 50 MB per file, 200 MB per entry, 500 MB
/// for all copies together, and none that would leave less than 1 GB free on the journal's drive. Not a setting (AD-10);
/// tests pass smaller ones.
/// </summary>
public sealed record AttachmentCopyLimits(long PerFileBytes, long PerEntryBytes, long TotalBytes, long MinFreeBytes)
{
    private const long MB = 1024L * 1024L;

    /// <summary>50 MB, 200 MB, 500 MB, 1 GB.</summary>
    public static AttachmentCopyLimits Default { get; } = new(50 * MB, 200 * MB, 500 * MB, 1024 * MB);
}

/// <summary>
/// What <see cref="AttachmentCopies.Copy"/> did for one entry: the files it kept, those it didn't (each with its
/// <see cref="MissingBinary.Reason"/>, in the page's order), and the copy files it wrote, for removal if the entry can't be
/// written.
/// </summary>
public sealed record CopiedFiles(IReadOnlyList<KeptFile> Kept, IReadOnlyList<(PageFile File, string Reason)> NotKept, IReadOnlyList<string> Paths)
{
    /// <summary>Nothing copied, nothing left out.</summary>
    public static CopiedFiles None { get; } = new([], [], []);
}

/// <summary>
/// The journal's copies of a page's attachments and recordings (AD-8; backlog 40, Phill's decisions Q1 to Q8 of
/// 2026-12-03). At save, under the write lock, <see cref="Copy"/> reads each file only from a <c>pathCache</c> the
/// snapshot's own piBinaryData read named, only when it is in a known form (<see cref="KnownForm"/>), opened once without
/// write sharing and copied from that handle, into <c>files\{entry name without .json.gz}.{index}.bin</c> beside the entry;
/// a protected entry's copies are DPAPI-encrypted (current user), bound to the entry and the file's index. A file over a
/// limit, or that can't be read or stored, is left out and counted; the write still goes through. At restore,
/// <see cref="Materialise"/> writes a kept copy to a new <c>{GUID}.bin</c> the server makes in the temp folder, checked
/// against its length and hash (plain) or decrypted (protected). Paths and file names never go into messages or logs (AD-13).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class AttachmentCopies
{
    private const string EntropyPrefix = "OneNoteMcp.journal.file:";
    private const int BufferSize = 81920;

    private readonly Func<string> tempFolder;
    private readonly Func<string?> cacheFolder;
    private readonly Func<string, long?> freeBytes;

    /// <param name="limits">The limits; <see cref="AttachmentCopyLimits.Default"/> when null.</param>
    /// <param name="tempFolder">The user's temp folder; <see cref="Path.GetTempPath"/> when null.</param>
    /// <param name="cacheFolder">OneNote's default cache folder; <see cref="DefaultCacheFolder"/> when null.</param>
    /// <param name="freeBytes">The free bytes on the drive of a folder, null when unknown; the real drive's when null.</param>
    public AttachmentCopies(AttachmentCopyLimits? limits = null, Func<string>? tempFolder = null, Func<string?>? cacheFolder = null, Func<string, long?>? freeBytes = null)
    {
        Limits = limits ?? AttachmentCopyLimits.Default;
        this.tempFolder = tempFolder ?? Path.GetTempPath;
        this.cacheFolder = cacheFolder ?? DefaultCacheFolder;
        this.freeBytes = freeBytes ?? FileHandleInspector.FreeBytes;
    }

    /// <summary>Test seam (backlog 40 review): the checks made on each opened source file's handle.</summary>
    internal IFileHandleInspector Inspector { get; set; } = FileHandleInspector.Instance;

    /// <summary>The limits this instance keeps to.</summary>
    public AttachmentCopyLimits Limits { get; }

    /// <summary>
    /// OneNote's default cache folder, <c>%LOCALAPPDATA%\Microsoft\OneNote\16.0\cache</c>, from the known-folder API, never
    /// the registry (Q6: a registry value is writable by any program running as the user); null when Windows gives no
    /// local application data folder.
    /// </summary>
    public static string? DefaultCacheFolder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "Microsoft", "OneNote", "16.0", "cache");
    }

    /// <summary>
    /// Q6: the canonical path of <paramref name="pathCache"/> when it is a regular file, not itself a link, in one of the
    /// forms OneNote was seen to use: <c>{GUID}.bin</c> directly in <paramref name="tempFolder"/>;
    /// <c>{GUID}.bin</c> in <c>OneNote\16.0\Exported\{GUID}\DNT</c> under it (a protected page's); or an 8-character
    /// <c>[0-9A-V]{8}.bin</c> directly in <paramref name="cacheFolder"/>, which must not itself be reached through a link.
    /// Both folders are made canonical the same way (<see cref="FilePathGate.Canonical(string, out FilePathRefusal)"/>).
    /// Null for anything else, a path that doesn't exist included.
    /// </summary>
    public static string? KnownForm(string? pathCache, string tempFolder, string? cacheFolder)
    {
        if (string.IsNullOrEmpty(pathCache) || string.IsNullOrEmpty(tempFolder))
        {
            return null;
        }

        try
        {
            var file = FilePathGate.Canonical(pathCache, out _);
            var temp = FilePathGate.Canonical(tempFolder, out _);
            if (file is null || temp is null || !IsPlainFile(Path.GetFullPath(pathCache)) || !IsPlainFile(file))
            {
                return null;
            }

            if (!string.IsNullOrEmpty(cacheFolder))
            {
                // Q6: the cache folder is refused when it is reached through a link (a junction or symbolic link on it or above it).
                var canonicalCache = FilePathGate.Canonical(cacheFolder, out _);
                cacheFolder = canonicalCache is not null && SameFolder(canonicalCache, Path.GetFullPath(cacheFolder)) ? canonicalCache : null;
            }

            return InForm(file, temp, cacheFolder) ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="file"/> (a resolved path) is in one of Q6's forms against the resolved folders
    /// <paramref name="temp"/> and <paramref name="cache"/> (null: no cache form): checked on the path before the open and
    /// again on the opened handle's final path.
    /// </summary>
    private static bool InForm(string file, string temp, string? cache)
    {
        var name = Path.GetFileName(file);
        var parent = Path.GetDirectoryName(file);
        if (parent is null)
        {
            return false;
        }

        if (GuidName().IsMatch(name))
        {
            if (SameFolder(parent, temp))
            {
                return true;
            }

            // Temp\OneNote\16.0\Exported\{GUID}\DNT\{GUID}.bin
            return string.Equals(Path.GetFileName(parent), "DNT", StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(parent) is { } guidFolder
                && GuidFolder().IsMatch(Path.GetFileName(guidFolder))
                && Path.GetDirectoryName(guidFolder) is { } exported
                && SameFolder(exported, Path.Combine(temp, "OneNote", "16.0", "Exported"));
        }

        return CacheName().IsMatch(name) && cache is not null && SameFolder(parent, cache);
    }

    /// <summary>The cache folder for the handle check: null when it is unset or reached through a link (Q6).</summary>
    private static string? CacheFor(string? cache)
    {
        if (string.IsNullOrEmpty(cache))
        {
            return null;
        }

        var canonical = FilePathGate.Canonical(cache, out _);
        return canonical is not null && SameFolder(canonical, Path.GetFullPath(cache)) ? canonical : null;
    }

    /// <summary>
    /// The checks on the opened handle (backlog 40 review): not a reparse point, one hard link only, and its final path,
    /// after every link, in a Q6 form against the folders' own final paths. So what is copied is what was checked.
    /// </summary>
    private bool HandlePasses(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string temp, string? cache)
    {
        if (Inspector.IsReparsePoint(handle) || Inspector.LinkCount(handle) != 1 || Inspector.FinalPath(handle) is not { } final)
        {
            return false;
        }

        var tempFinal = Inspector.FolderFinalPath(temp);
        var cacheFinal = cache is null ? null : Inspector.FolderFinalPath(cache);
        return tempFinal is not null && InForm(final, tempFinal, cacheFinal);
    }

    /// <summary>
    /// Copies the attachments and recordings named in <paramref name="binaryXml"/> (the snapshot's own piBinaryData read)
    /// into <paramref name="journalFolder"/>'s <c>files</c> folder, under the names of the entry <paramref name="entryName"/>,
    /// in the page's order, to the limits: a file over the per-file limit or what is left of the entry's is left out as
    /// <see cref="MissingBinary.OverLimitReason"/>; one that would take the copies past their total, or leave less than the
    /// minimum free on the drive, as <see cref="MissingBinary.TotalFullReason"/> (the copies folder is summed once per
    /// call, Q4); any other failure as <see cref="MissingBinary.UnreadableReason"/> (Q5), a copies folder that can't be summed
    /// and free space that can't be read included. Each file is opened once without write sharing, checked through that
    /// handle, and copied from it. It throws <see cref="OneNoteXmlException"/> for XML that isn't well-formed, and rethrows
    /// any unexpected exception after deleting the copies it already wrote. Copies never push out anything else (Q3).
    /// </summary>
    public CopiedFiles Copy(string journalFolder, string entryName, Guid entryId, bool isProtected, string binaryXml)
    {
        ArgumentException.ThrowIfNullOrEmpty(journalFolder);
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        var files = ImageCount.Files(binaryXml ?? string.Empty);
        if (files.Count == 0)
        {
            return CopiedFiles.None;
        }

        var folder = Path.Combine(journalFolder, JournalFiles.FilesFolderName);
        var temp = SafeTempFolder();
        var cache = SafeCacheFolder();
        var kept = new List<KeptFile>();
        var notKept = new List<(PageFile, string)>();
        var paths = new List<string>();
        long entryBytes = 0;
        long? total = null;
        string? current = null;
        try
        {
            foreach (var file in files)
            {
                var copyPath = Path.Combine(folder, JournalFiles.CopyName(entryName, file.Index));
                var tempPath = Path.Combine(folder, JournalFiles.CopyTempName(Path.GetFileName(copyPath)));
                current = tempPath;
                try
                {
                    var source = temp is null ? null : KnownForm(file.PathCache, temp, cache);
                    if (source is null)
                    {
                        notKept.Add((file, MissingBinary.UnreadableReason));
                        continue;
                    }

                    using var stream = new FileStream(source, new FileStreamOptions
                    {
                        Mode = FileMode.Open,
                        Access = FileAccess.Read,
                        Share = FileShare.Read, // no write sharing: the bytes can't change while they are copied
                        Options = FileOptions.SequentialScan,
                        BufferSize = 0,
                    });
                    if (!HandlePasses(stream.SafeFileHandle, temp!, CacheFor(cache)))
                    {
                        notKept.Add((file, MissingBinary.UnreadableReason));
                        continue;
                    }

                    var length = stream.Length;
                    if (length > Limits.PerFileBytes || entryBytes + length > Limits.PerEntryBytes)
                    {
                        notKept.Add((file, MissingBinary.OverLimitReason));
                        continue;
                    }

                    // Unknown totals or free space say nothing about fullness: such a file is unreadable, not totalFull.
                    Directory.CreateDirectory(folder);
                    total ??= CopiesBytes(folder);
                    if (total is not { } sum || freeBytes(folder) is not { } free)
                    {
                        notKept.Add((file, MissingBinary.UnreadableReason));
                        continue;
                    }

                    if (sum + length > Limits.TotalBytes || free - length < Limits.MinFreeBytes)
                    {
                        notKept.Add((file, MissingBinary.TotalFullReason));
                        continue;
                    }

                    var hash = isProtected
                        ? WriteProtected(stream, length, tempPath, entryId, file.Index)
                        : WritePlain(stream, length, tempPath);
                    if (hash is null)
                    {
                        TryDelete(tempPath);
                        notKept.Add((file, MissingBinary.UnreadableReason));
                        continue;
                    }

                    File.Move(tempPath, copyPath, overwrite: false);
                    paths.Add(copyPath);
                    entryBytes += length;
                    total += length;
                    kept.Add(new KeptFile(file.Index, file.ObjectId, file.Kind, length, isProtected ? null : hash));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
                {
                    TryDelete(tempPath);
                    notKept.Add((file, MissingBinary.UnreadableReason));
                }
            }
        }
        catch (Exception)
        {
            // Anything else (out of memory on a large protected file, say): no copy may outlive this call without an entry.
            if (current is not null)
            {
                TryDelete(current);
            }

            foreach (var path in paths)
            {
                TryDelete(path);
            }

            throw;
        }

        return new CopiedFiles(kept, notKept, paths);
    }

    /// <summary>
    /// <paramref name="missing"/> (<see cref="ImageCount.MissingBinaries"/> of a snapshot, in the piBasic read's order)
    /// with each file <paramref name="copied"/> kept taken out, and each it left out given its reason. The k-th file of
    /// <paramref name="missing"/> is the k-th of the page when both reads list as many; otherwise files are matched by kind
    /// and <c>objectID</c>, in order, and a file with no <c>objectID</c> stays listed with no reason.
    /// </summary>
    public static IReadOnlyList<MissingBinary> Apply(IReadOnlyList<MissingBinary> missing, int pageFiles, CopiedFiles copied)
    {
        ArgumentNullException.ThrowIfNull(missing);
        ArgumentNullException.ThrowIfNull(copied);
        if (copied.Kept.Count == 0 && copied.NotKept.Count == 0)
        {
            return missing;
        }

        var outcome = new Dictionary<int, string?>();
        foreach (var file in copied.Kept)
        {
            outcome[file.Index] = null;
        }

        foreach (var (file, reason) in copied.NotKept)
        {
            outcome[file.Index] = reason;
        }

        var listed = missing.Count(IsFile);
        var result = new List<MissingBinary>(missing.Count);
        if (listed == pageFiles)
        {
            var index = 0;
            foreach (var item in missing)
            {
                if (!IsFile(item))
                {
                    result.Add(item);
                    continue;
                }

                if (!outcome.TryGetValue(index++, out var reason))
                {
                    result.Add(item);
                }
                else if (reason is not null)
                {
                    result.Add(item with { Reason = reason });
                }
            }

            return result;
        }

        // The two reads disagree on how many files the page has: match by kind and objectID, first come first served.
        var keptLeft = copied.Kept.Select(k => (k.Kind, k.ObjectId)).ToList();
        var notKeptLeft = copied.NotKept.Select(n => (n.File.Kind, n.File.ObjectId, n.Reason)).ToList();
        foreach (var item in missing)
        {
            if (!IsFile(item))
            {
                result.Add(item);
                continue;
            }

            // Without an objectID there is nothing to match by: left as missing, with no reason, never paired by position.
            if (item.ObjectId is null)
            {
                result.Add(item);
                continue;
            }

            var k = keptLeft.FindIndex(x => x.Kind == item.Kind && x.ObjectId == item.ObjectId);
            if (k >= 0)
            {
                keptLeft.RemoveAt(k);
                continue;
            }

            var n = notKeptLeft.FindIndex(x => x.Kind == item.Kind && x.ObjectId == item.ObjectId);
            if (n >= 0)
            {
                result.Add(item with { Reason = notKeptLeft[n].Reason });
                notKeptLeft.RemoveAt(n);
            }
            else
            {
                result.Add(item);
            }
        }

        return result;
    }

    /// <summary>
    /// Restore's half (backlog 40): writes kept copy <paramref name="kept"/> of the entry named <paramref name="entryName"/>
    /// in <paramref name="journalFolder"/> to a new <c>{GUID}.bin</c> in <paramref name="tempFolder"/> (created new, never
    /// overwriting), and returns its path. A plain copy must have the length and SHA-256 the entry gives; a protected one
    /// must decrypt with the entry's and the index's entropy and have that length. Null, with nothing left behind, when the
    /// copy is gone, too large, altered, can't be decrypted or the temp file can't be written; the caller then falls back
    /// to the 2026-11-12 temp rule (Q7). Never throws for a file.
    /// </summary>
    public string? Materialise(string journalFolder, string entryName, Guid entryId, bool isProtected, KeptFile kept, string tempFolder)
    {
        ArgumentNullException.ThrowIfNull(kept);
        if (string.IsNullOrEmpty(journalFolder) || string.IsNullOrEmpty(entryName) || string.IsNullOrEmpty(tempFolder)
            || kept.Index < 0 || kept.Bytes < 0 || kept.Bytes > Limits.PerFileBytes
            || (!isProtected && (kept.Sha256 is not { Length: 64 })))
        {
            return null;
        }

        string? target = null;
        try
        {
            var copy = Path.Combine(journalFolder, JournalFiles.FilesFolderName, JournalFiles.CopyName(entryName, kept.Index));
            target = Path.Combine(tempFolder, "{" + Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture) + "}.bin");
            using var source = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
            if (isProtected)
            {
                // DPAPI adds a few hundred bytes; a blob much larger than its file is not one this server wrote.
                if (source.Length > kept.Bytes + (1024 * 1024))
                {
                    return null;
                }

                var blob = new byte[source.Length];
                source.ReadExactly(blob);
                var plain = ProtectedData.Unprotect(blob, Entropy(entryId, kept.Index), DataProtectionScope.CurrentUser);
                try
                {
                    if (plain.LongLength != kept.Bytes)
                    {
                        return null;
                    }

                    using var output = CreateNew(target);
                    output.Write(plain);
                    output.Flush(flushToDisk: true);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            else
            {
                if (source.Length != kept.Bytes)
                {
                    return null;
                }

                string hash;
                using (var output = CreateNew(target))
                {
                    hash = CopyHashing(source, output, kept.Bytes) ?? string.Empty;
                    output.Flush(flushToDisk: true);
                }

                if (!string.Equals(hash, kept.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(target);
                    return null;
                }
            }

            var made = target;
            target = null;
            return made;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException or EndOfStreamException)
        {
            return null;
        }
        finally
        {
            if (target is not null)
            {
                TryDelete(target);
            }
        }
    }

    /// <summary>
    /// Q8's warning <c>filesNotKept</c> for the files a deleting call's snapshots left out, by kind and reason, counts only
    /// (AD-13); null when none was left out. <paramref name="whose"/> names whose files, such as "of page {id}".
    /// </summary>
    public ToolWarning? Warning(IEnumerable<MissingBinary> notKept, string whose)
    {
        ArgumentNullException.ThrowIfNull(notKept);
        var groups = notKept
            .Where(m => m.Reason is not null && IsFile(m))
            .GroupBy(m => (m.Kind, m.Reason))
            .Select(g => (g.Key.Kind, g.Key.Reason, Count: g.Count()))
            .ToList();
        if (groups.Count == 0)
        {
            return null;
        }

        string[] reasons = [MissingBinary.OverLimitReason, MissingBinary.TotalFullReason, MissingBinary.UnreadableReason];
        string[] kinds = [MissingBinary.AttachmentKind, MissingBinary.MediaKind];
        var parts = new List<string>();
        foreach (var reason in reasons)
        {
            foreach (var kind in kinds)
            {
                if (groups.FirstOrDefault(g => g.Kind == kind && g.Reason == reason) is { Count: > 0 } group)
                {
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"{group.Count} {(kind == MissingBinary.MediaKind ? "media file" : "attachment")}{(group.Count == 1 ? string.Empty : "s")} {Why(reason)}"));
                }
            }
        }

        var total = groups.Sum(g => g.Count);
        return new ToolWarning(
            ToolWarnings.FilesNotKept,
            string.Create(CultureInfo.InvariantCulture, $"The journal entry didn't keep a copy of {total} file{(total == 1 ? string.Empty : "s")} {whose}: {string.Join(", ", parts)}. These files can't be restored from this entry."),
            string.Create(CultureInfo.InvariantCulture, $"Tell the user. If the page is restored from the journal (restore_from_journal), those files come back only while OneNote's own temporary copy still exists. The journal keeps copies up to {Mb(Limits.PerFileBytes)} per file, {Mb(Limits.PerEntryBytes)} per entry and {Mb(Limits.TotalBytes)} in all, and only while {Mb(Limits.MinFreeBytes)} stays free on its drive; copies go when their entry is pruned (journal.retentionDays)."));
    }

    private static string Why(string reason) => reason switch
    {
        MissingBinary.OverLimitReason => "over a size limit",
        MissingBinary.TotalFullReason => "because the journal's copies were full or its drive low on space",
        _ => "that couldn't be read or stored",
    };

    private static string Mb(long bytes) =>
        bytes % (1024L * 1024L * 1024L) == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024L * 1024L * 1024L)} GB")
            : string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.##} MB");

    private static bool IsFile(MissingBinary item) => item.Kind is MissingBinary.AttachmentKind or MissingBinary.MediaKind;

    /// <summary>Copies exactly <paramref name="length"/> bytes and returns their SHA-256 as hex; null when the source holds more or fewer.</summary>
    private static string? CopyHashing(Stream source, Stream output, long length)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long copied = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            copied += read;
            if (copied > length)
            {
                return null;
            }

            sha.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
        }

        return copied == length ? Convert.ToHexStringLower(sha.GetHashAndReset()) : null;
    }

    private static string? WritePlain(Stream source, long length, string tempPath)
    {
        using var output = CreateNew(tempPath);
        var hash = CopyHashing(source, output, length);
        output.Flush(flushToDisk: true);
        return hash;
    }

    /// <summary>One DPAPI call on the whole file (at most the per-file limit in memory, about twice that at peak); returns a marker, not a hash.</summary>
    private static string? WriteProtected(Stream source, long length, string tempPath, Guid entryId, int index)
    {
        var plain = new byte[length];
        try
        {
            source.ReadExactly(plain);
            if (source.ReadByte() != -1)
            {
                return null;
            }

            var blob = ProtectedData.Protect(plain, Entropy(entryId, index), DataProtectionScope.CurrentUser);
            using var output = CreateNew(tempPath);
            output.Write(blob);
            output.Flush(flushToDisk: true);
            return string.Empty;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Binds a protected copy to its entry and its index, so a copy moved to another entry or index won't decrypt.</summary>
    private static byte[] Entropy(Guid entryId, int index) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{EntropyPrefix}{entryId:D}:{index}"));

    private static FileStream CreateNew(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize);

    /// <summary>The bytes the copies folder holds now (copies and their temporary files); null when it can't be listed.</summary>
    private static long? CopiesBytes(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return 0;
            }

            long sum = 0;
            foreach (var info in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (JournalFiles.IsCopy(info.Name) || JournalFiles.IsCopyTemp(info.Name))
                {
                    sum += info.Length;
                }
            }

            return sum;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A regular file that exists and isn't a link, a folder or a device.</summary>
    private static bool IsPlainFile(string path)
    {
        var info = new FileInfo(path);
        return info.Exists
            && (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0
            && info.LinkTarget is null;
    }

    private string? SafeTempFolder()
    {
        try
        {
            return tempFolder();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private string? SafeCacheFolder()
    {
        try
        {
            return cacheFolder();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A copy's temporary file is removed by the pruner after a day.
        }
    }

    /// <summary>OneNote's temporary copy of a file: <c>{GUID}.bin</c>.</summary>
    [GeneratedRegex(@"^\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}\.bin$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GuidName();

    /// <summary>The DNT form's folder: a GUID, with or without braces.</summary>
    [GeneratedRegex(@"^\{?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GuidFolder();

    /// <summary>OneNote's cache-folder name: eight characters of 0 to 9 and A to V (spike 36, one machine's folder).</summary>
    [GeneratedRegex(@"^[0-9A-V]{8}\.bin$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CacheName();
}
