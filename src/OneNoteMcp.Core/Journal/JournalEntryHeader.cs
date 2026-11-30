using System.IO.Compression;
using System.Text.Json;

namespace OneNoteMcp.Core.Journal;

/// <summary>How reading one entry file's header went.</summary>
public enum JournalHeaderStatus
{
    /// <summary>The header was read; its entry is plain, or the caller holds a read grant for its section.</summary>
    Ok,

    /// <summary>
    /// A protected entry whose section the caller holds no read grant for: nothing of it is returned. Any file in which a
    /// <c>sectionKey</c> without a grant was met is this, whatever else is wrong with it, so damage never tells it apart.
    /// </summary>
    Withheld,

    /// <summary>Damaged, in use, a link, too slow to read, or not the entry its file name says.</summary>
    Unreadable,

    /// <summary>Its <c>schemaVersion</c> is newer than <see cref="JournalEntry.CurrentSchemaVersion"/>.</summary>
    Newer,

    /// <summary>The file was gone when it was opened (pruned meanwhile).</summary>
    Vanished,

    /// <summary>The listing's time ran out while the file was being read.</summary>
    OutOfTime,
}

/// <summary>
/// The plain metadata of one journal entry, read for <c>list_journal</c> (AD-8; backlog 27) without its content. A protected
/// entry (one with a <see cref="SectionKey"/>) never has a <see cref="Title"/> here.
/// <para>
/// <see cref="Read(string, Guid, Func{string, bool}, CancellationToken)"/> streams the gzip JSON one buffer at a time and
/// stops at the top-level <c>xml</c> member, so a 100 MB snapshot costs one buffer; everything listed precedes it
/// (<see cref="JournalEntry"/>'s declaration order). A protected entry's <c>protected</c> blob is passed over, never kept or
/// decrypted, and isn't even reached when the caller holds no grant for the <c>sectionKey</c> before it. Every other member it
/// doesn't want is skipped without being kept. It fails closed: what it isn't sure of is <see cref="JournalHeaderStatus.Unreadable"/>.
/// <c>schemaVersion</c>, <c>takenAtUtc</c> and <c>binaryComplete</c> must have come before <c>xml</c> (or the end), so an altered
/// file with <c>xml</c> moved ahead of <c>sectionKey</c> isn't taken for a plain entry.
/// </para>
/// </summary>
public sealed record JournalEntryHeader
{
    /// <summary>The longest raw JSON value of a wanted member, or of any member's name, in bytes.</summary>
    internal const int ValueCap = 64 * 1024;

    /// <summary>The most an entry may decompress to before its reading is given up.</summary>
    internal const long DecompressedCap = 1024L * 1024 * 1024;

    /// <summary>The most members an entry's top level may have; a real entry has about 20.</summary>
    internal const int MemberCap = 256;

    /// <summary>How much is decompressed at a time; the token is checked once per buffer.</summary>
    internal const int BufferSize = 16 * 1024;

    public Guid EntryId { get; init; }

    public string Operation { get; init; } = string.Empty;

    public string OperationClass { get; init; } = string.Empty;

    public string SnapshotKind { get; init; } = JournalEntry.PageKind;

    public string ObjectId { get; init; } = string.Empty;

    /// <summary>The notebook's <c>NotebookKey</c>: used to find the notebook, never listed.</summary>
    public string NotebookPath { get; init; } = string.Empty;

    public string NotebookName { get; init; } = string.Empty;

    /// <summary>Used by the ID filter and the title check, never listed.</summary>
    public string ParentId { get; init; } = string.Empty;

    public string ParentNamePath { get; init; } = string.Empty;

    /// <summary>The protection marker: used for the grant check, never listed.</summary>
    public string? SectionKey { get; init; }

    public string? RecycleBinId { get; init; }

    /// <summary>A plain entry's title; null for a protected entry.</summary>
    public string? Title { get; init; }

    public bool BinaryComplete { get; init; }

    /// <summary>
    /// Reads the header of the entry file at <paramref name="path"/>, which must hold entry <paramref name="entryId"/> (the GUID
    /// in its name). <paramref name="granted"/> says whether a read grant is held for a section key. <paramref name="stop"/> is
    /// asked once per buffer: a status ends the read with it. Throws only <see cref="OperationCanceledException"/>; the file is
    /// opened read-only and never changed.
    /// </summary>
    public static (JournalHeaderStatus Status, JournalEntryHeader? Header) Read(string path, Guid entryId, Func<string, bool> granted, CancellationToken ct, Func<JournalHeaderStatus?>? stop = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            return Read(gzip, entryId, granted, ct, stop: stop);
        }
        catch (StoppedException ex)
        {
            return (ex.Status, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (JournalHeaderStatus.Vanished, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return (JournalHeaderStatus.Unreadable, null);
        }
    }

    /// <summary>The header in <paramref name="json"/>, an entry's decompressed JSON. Throws <see cref="JsonException"/>, or what the stream throws.</summary>
    internal static (JournalHeaderStatus Status, JournalEntryHeader? Header) Read(Stream json, Guid entryId, Func<string, bool> granted, CancellationToken ct, long cap = DecompressedCap, Func<JournalHeaderStatus?>? stop = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(granted);
        return new Reader(json, entryId, granted, cap, stop, ct).Read();
    }

    /// <summary>The caller's <c>stop</c> ended the read.</summary>
    private sealed class StoppedException(JournalHeaderStatus status) : Exception
    {
        public JournalHeaderStatus Status => status;
    }

    /// <summary>One read: a small JSON tokenizer over a byte buffer, keeping only what it captures.</summary>
    private sealed class Reader(Stream json, Guid entryId, Func<string, bool> granted, long cap, Func<JournalHeaderStatus?>? stop, CancellationToken ct)
    {
        /// <summary>System.Text.Json's default, so an entry <see cref="JournalStore.ReadMetadata"/> refuses as too deep is refused here.</summary>
        private const int MaxDepth = 64;

        private readonly byte[] buffer = new byte[BufferSize];
        private readonly HashSet<string> seen = new(StringComparer.Ordinal);
        private int position;
        private int length;
        private long total;
        private MemoryStream? capture;

        private JournalEntryHeader header = new();
        private bool hasProtected;
        private int members;

        public (JournalHeaderStatus Status, JournalEntryHeader? Header) Read()
        {
            SkipWhiteSpace();
            Expect('{');
            SkipWhiteSpace();
            if (Peek() == '}')
            {
                position++;
            }
            else
            {
                while (true)
                {
                    if (++members > MemberCap)
                    {
                        throw Bad();
                    }

                    var name = Capture<string>(SkipString);
                    SkipWhiteSpace();
                    Expect(':');
                    SkipWhiteSpace();
                    if (name == "xml")
                    {
                        return Result();
                    }

                    if (Member(name) is { } early)
                    {
                        return (early, null);
                    }

                    SkipWhiteSpace();
                    if (Peek() != ',')
                    {
                        Expect('}');
                        break;
                    }

                    position++;
                    SkipWhiteSpace();
                }
            }

            SkipWhiteSpace();
            return Peek() < 0 ? Result() : throw Bad();
        }

        /// <summary>Reads or skips one member's value; a status when the read can stop there.</summary>
        private JournalHeaderStatus? Member(string name)
        {
            switch (name)
            {
                case "schemaVersion":
                    return Wanted<int>(name) > JournalEntry.CurrentSchemaVersion ? JournalHeaderStatus.Newer : null;
                case "entryId":
                    header = header with { EntryId = Wanted<Guid>(name) };
                    return null;
                case "operation":
                    header = header with { Operation = Text(name) };
                    return null;
                case "operationClass":
                    header = header with { OperationClass = Text(name) };
                    return null;
                case "snapshotKind":
                    header = header with { SnapshotKind = Text(name) };
                    return null;
                case "objectId":
                    header = header with { ObjectId = Text(name) };
                    return null;
                case "notebookPath":
                    header = header with { NotebookPath = Text(name) };
                    return null;
                case "notebookName":
                    header = header with { NotebookName = Text(name) };
                    return null;
                case "parentId":
                    header = header with { ParentId = Text(name) };
                    return null;
                case "parentNamePath":
                    header = header with { ParentNamePath = Text(name) };
                    return null;
                case "sectionKey":
                    header = header with { SectionKey = Wanted<string?>(name) };

                    // Before the blob, which may be tens of MB: no grant, so nothing more of the entry is needed, and whatever
                    // else is wrong with the file mustn't tell it from any other withheld entry.
                    return header.SectionKey is { } key && !granted(key) ? JournalHeaderStatus.Withheld : null;
                case "protected":
                    First(name);
                    if (Peek() == '"')
                    {
                        hasProtected = true;
                        SkipString();
                    }
                    else
                    {
                        Literal("null");
                    }

                    return null;
                case "recycleBinId":
                    header = header with { RecycleBinId = Wanted<string?>(name) };
                    return null;
                case "title":
                    header = header with { Title = Wanted<string?>(name) };
                    return null;
                case "takenAtUtc":
                    Wanted<DateTime>(name);
                    return null;
                case "binaryComplete":
                    header = header with { BinaryComplete = Wanted<bool>(name) };
                    return null;
                default:
                    SkipValue(1);
                    return null;
            }
        }

        private bool Required() =>
            header.EntryId != Guid.Empty && header.ObjectId.Length > 0 && header.Operation.Length > 0
            && seen.Contains("schemaVersion") && seen.Contains("takenAtUtc") && seen.Contains("binaryComplete");

        private JournalHeaderStatus Status()
        {
            // A file copied or renamed over another entry's name must not be listed under an ID restore_from_journal refuses;
            // a blob with no sectionKey is damaged, and must never pass for a plain entry.
            if (!Required() || header.EntryId != entryId || (hasProtected && header.SectionKey is null))
            {
                return JournalHeaderStatus.Unreadable;
            }

            return JournalHeaderStatus.Ok;
        }

        private (JournalHeaderStatus Status, JournalEntryHeader? Header) Result()
        {
            var status = Status();
            return status is JournalHeaderStatus.Ok
                ? (status, header.SectionKey is null ? header : header with { Title = null })
                : (status, null);
        }

        private string Text(string name) => Wanted<string?>(name) ?? string.Empty;

        private T Wanted<T>(string name)
        {
            First(name);
            return Capture<T>(() => SkipValue(1));
        }

        /// <summary>A wanted member given twice is ambiguous, and so refused.</summary>
        private void First(string name)
        {
            if (!seen.Add(name))
            {
                throw Bad();
            }
        }

        /// <summary>Runs <paramref name="skip"/>, keeping what it passes over (<see cref="ValueCap"/> at most), and parses it as <see cref="JournalStore"/> would.</summary>
        private T Capture<T>(Action skip)
        {
            capture = new MemoryStream();
            skip();
            var value = capture;
            capture = null;
            return JsonSerializer.Deserialize<T>(value.GetBuffer().AsSpan(0, (int)value.Length), JournalEntry.JsonOptions)!;
        }

        /// <summary>The next byte, not consumed; -1 at the end.</summary>
        private int Peek()
        {
            if (position == length)
            {
                ct.ThrowIfCancellationRequested();
                if (stop?.Invoke() is { } stopped)
                {
                    throw new StoppedException(stopped);
                }

                position = 0;
                length = json.Read(buffer, 0, buffer.Length);
                total += length;
                if (total > cap)
                {
                    throw Bad();
                }
            }

            return length == 0 ? -1 : buffer[position];
        }

        /// <summary>Consumes the next byte, keeping it while capturing. The end is bad JSON.</summary>
        private int Next()
        {
            var b = Peek();
            if (b < 0)
            {
                throw Bad();
            }

            position++;
            if (capture is not null)
            {
                if (capture.Length == ValueCap)
                {
                    throw Bad();
                }

                capture.WriteByte((byte)b);
            }

            return b;
        }

        private void Expect(char expected)
        {
            if (Next() != expected)
            {
                throw Bad();
            }
        }

        private void SkipWhiteSpace()
        {
            while (Peek() is ' ' or '\t' or '\r' or '\n')
            {
                Next();
            }
        }

        private void Literal(string literal)
        {
            foreach (var c in literal)
            {
                Expect(c);
            }
        }

        private void SkipValue(int depth)
        {
            if (depth > MaxDepth)
            {
                throw Bad();
            }

            switch (Peek())
            {
                case '"':
                    SkipString();
                    break;
                case '{':
                    SkipMany('}', () =>
                    {
                        SkipString();
                        SkipWhiteSpace();
                        Expect(':');
                        SkipWhiteSpace();
                        SkipValue(depth + 1);
                    });
                    break;
                case '[':
                    SkipMany(']', () => SkipValue(depth + 1));
                    break;
                case 't':
                    Literal("true");
                    break;
                case 'f':
                    Literal("false");
                    break;
                case 'n':
                    Literal("null");
                    break;
                default:
                    SkipNumber();
                    break;
            }
        }

        /// <summary>An object or array, its opening bracket included.</summary>
        private void SkipMany(char close, Action item)
        {
            Next();
            SkipWhiteSpace();
            if (Peek() == close)
            {
                Next();
                return;
            }

            while (true)
            {
                item();
                SkipWhiteSpace();
                var b = Next();
                if (b == close)
                {
                    return;
                }

                if (b != ',')
                {
                    throw Bad();
                }

                SkipWhiteSpace();
            }
        }

        private void SkipString()
        {
            Expect('"');
            while (true)
            {
                switch (Next())
                {
                    case '"':
                        return;
                    case '\\':
                        SkipEscape();
                        break;
                    case < ' ':
                        throw Bad();
                }
            }
        }

        private void SkipEscape()
        {
            switch (Next())
            {
                case '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't':
                    return;
                case 'u':
                    for (var i = 0; i < 4; i++)
                    {
                        if (!char.IsAsciiHexDigit((char)Next()))
                        {
                            throw Bad();
                        }
                    }

                    return;
                default:
                    throw Bad();
            }
        }

        private void SkipNumber()
        {
            if (Peek() == '-')
            {
                Next();
            }

            if (Peek() == '0')
            {
                Next();
            }
            else
            {
                SkipDigits();
            }

            if (Peek() == '.')
            {
                Next();
                SkipDigits();
            }

            if (Peek() is 'e' or 'E')
            {
                Next();
                if (Peek() is '+' or '-')
                {
                    Next();
                }

                SkipDigits();
            }
        }

        private void SkipDigits()
        {
            if (Peek() is not (>= '0' and <= '9'))
            {
                throw Bad();
            }

            while (Peek() is >= '0' and <= '9')
            {
                Next();
            }
        }

        /// <summary>Never says what was read (AD-13).</summary>
        private static JsonException Bad() => new("The journal entry isn't readable JSON.");
    }
}
