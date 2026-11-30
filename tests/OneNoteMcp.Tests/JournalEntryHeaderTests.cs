using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OneNoteMcp.Core.Journal;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>Backlog 27: the streaming header reader <c>list_journal</c> uses in place of <see cref="JournalStore.ReadMetadata"/>.</summary>
public sealed class JournalEntryHeaderTests : IDisposable
{
    private static readonly Guid Id = new("11111111-2222-3333-4444-555555555555");

    private readonly TempDirectory temp = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => temp.Dispose();

    [Fact]
    public void TheMemberOrderTheReaderReliesOn_IsTheOneWritten()
    {
        // JournalEntry's declaration order: reordering it would make the reader miss what comes after xml, or meet a
        // protected entry's blob before its sectionKey.
        var full = new JournalEntry
        {
            SectionKey = "k", Protected = "p", RecycleBinId = "r", RestoredFrom = Id, Title = "t", Xml = "x", BackupFile = "b",
        };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(full, JournalEntry.JsonOptions));

        Assert.Equal(
            [
                "schemaVersion", "entryId", "correlationId", "operation", "operationClass", "snapshotKind", "objectId", "notebookId", "notebookPath",
                "notebookName", "parentId", "parentNamePath", "sectionKey", "protected", "recycleBinId", "restoredFrom", "title", "takenAtUtc",
                "binaryComplete", "missingBinary", "xml", "backupFile",
            ],
            json.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void TheHeader_AgreesWithReadMetadata_OverVariedEntries()
    {
        var random = new Random(27);
        var store = new JournalStore(() => throw new InvalidOperationException("settings aren't read by WriteTo"));
        for (var i = 0; i < 300; i++)
        {
            var entry = Varied(random);
            var path = store.WriteTo(temp.Path, entry).Path;
            if (entry.RecycleBinId is null && random.Next(2) == 0)
            {
                Assert.Null(JournalStore.TryAddRecycleBinId(path, entry.EntryId, "{R}" + i));
            }

            var (status, header) = JournalEntryHeader.Read(path, entry.EntryId, _ => true, Ct);

            Assert.Equal(JournalHeaderStatus.Ok, status);
            var read = JournalStore.ReadMetadata(path);
            Assert.Equal(
                (read.EntryId, read.Operation, read.OperationClass, read.SnapshotKind, read.ObjectId, read.NotebookPath, read.NotebookName),
                (header!.EntryId, header.Operation, header.OperationClass, header.SnapshotKind, header.ObjectId, header.NotebookPath, header.NotebookName));
            Assert.Equal(
                (read.ParentId, read.ParentNamePath, read.SectionKey, read.RecycleBinId, read.Title, read.BinaryComplete),
                (header.ParentId, header.ParentNamePath, header.SectionKey, header.RecycleBinId, header.Title, header.BinaryComplete));
        }
    }

    [Fact]
    public void TheReader_StopsAtXml_WithinOneBuffer()
    {
        using var json = new CountingStream(Encoding.UTF8.GetBytes(Json(("title", "\"T\""), ("xml", "\"" + new string('x', 5_000_000) + "\""))));

        var (status, header) = JournalEntryHeader.Read(json, Id, _ => false, Ct);

        Assert.Equal(JournalHeaderStatus.Ok, status);
        Assert.Equal("T", header!.Title);
        Assert.True(json.Served <= JournalEntryHeader.BufferSize, $"{json.Served} bytes read");
    }

    [Fact]
    public void AHugeBlob_IsNotReached_WithoutAGrant_AndIsPassedOver_WithOne()
    {
        var bytes = Encoding.UTF8.GetBytes(Json(("sectionKey", "\"K\""), ("protected", "\"" + new string('A', 5_000_000) + "\""), ("recycleBinId", "\"{R}\""), ("binaryComplete", "true")));
        using var withheld = new CountingStream(bytes);
        using var granted = new CountingStream(bytes);

        Assert.Equal((JournalHeaderStatus.Withheld, null), JournalEntryHeader.Read(withheld, Id, _ => false, Ct));
        Assert.True(withheld.Served <= JournalEntryHeader.BufferSize, $"{withheld.Served} bytes read");
        var (status, header) = JournalEntryHeader.Read(granted, Id, key => key == "K", Ct);
        Assert.Equal((JournalHeaderStatus.Ok, "{R}", true), (status, header!.RecycleBinId, header.BinaryComplete));
        Assert.Equal(bytes.Length, granted.Served);
    }

    [Theory]
    [InlineData("\"protected\":\"AAAA\"", JournalHeaderStatus.Unreadable)] // a blob and no sectionKey
    [InlineData("\"protected\":5", JournalHeaderStatus.Unreadable)]
    [InlineData("\"protected\":null,\"sectionKey\":null", JournalHeaderStatus.Ok)]
    [InlineData("\"schemaVersion\":2,\"sectionKey\":\"K\"", JournalHeaderStatus.Newer)]
    [InlineData("\"sectionKey\":\"K\",\"schemaVersion\":2", JournalHeaderStatus.Withheld)] // a sectionKey without a grant decides, whatever follows
    [InlineData("\"sectionKey\":\"K\",garbage", JournalHeaderStatus.Withheld)] // damage never tells a protected entry apart
    [InlineData("\"schemaVersion\":1,\"sectionKey\":\"K\"", JournalHeaderStatus.Withheld)]
    [InlineData("\"sectionKey\":\"K\"", JournalHeaderStatus.Withheld)]
    [InlineData("\"schemaVersion\":1,\"sectionKey\":\"\"", JournalHeaderStatus.Withheld)]
    [InlineData("\"protected\":\"AAAA\",\"sectionKey\":\"K\"", JournalHeaderStatus.Withheld)]
    [InlineData("\"sectionKey\":\"K\",\"sectionKey\":null", JournalHeaderStatus.Withheld)]
    [InlineData("\"sectionKey\":null,\"sectionKey\":\"K\"", JournalHeaderStatus.Unreadable)] // given twice: ambiguous
    [InlineData("\"section\\u004bey\":\"K\"", JournalHeaderStatus.Withheld)] // an escaped name is the same name
    [InlineData("\"unknown\":{\"a\":[1,-2.5e+3,0,true,null,{\"xml\":\"}\\\"\"}],\"b\":{}},\"z\":[]", JournalHeaderStatus.Ok)]
    [InlineData("\"unknown\":[1,]", JournalHeaderStatus.Unreadable)]
    [InlineData("\"unknown\":01", JournalHeaderStatus.Unreadable)]
    [InlineData("\"unknown\":tru", JournalHeaderStatus.Unreadable)]
    [InlineData("\"unknown\":\"\\x\"", JournalHeaderStatus.Unreadable)]
    [InlineData("\"unknown\":\"\\u12g4\"", JournalHeaderStatus.Unreadable)]
    [InlineData("\"unknown\":\"a\nb\"", JournalHeaderStatus.Unreadable)]
    [InlineData("\"title\":5", JournalHeaderStatus.Unreadable)]
    [InlineData("\"title\":\"\\ud800\"", JournalHeaderStatus.Unreadable)]
    [InlineData("\"xml\":garbage", JournalHeaderStatus.Ok)] // never read past xml
    public void OddEntries_AreReadOrRefused(string members, JournalHeaderStatus expected)
    {
        var without = members.Contains("\"schemaVersion\"", StringComparison.Ordinal);
        Assert.Equal(expected, Status((without ? Json(("schemaVersion", string.Empty)) : Json())[..^1] + "," + members + "}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"entryId\":\"not a guid\",\"objectId\":\"o\",\"operation\":\"p\"}")]
    [InlineData("{\"entryId\":\"00000000-0000-0000-0000-000000000000\",\"objectId\":\"o\",\"operation\":\"p\"}")]
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555556\",\"objectId\":\"o\",\"operation\":\"p\"}")] // another entry's
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":\"\",\"operation\":\"p\"}")]
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":null,\"operation\":\"p\"}")]
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":\"o\"}")]
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":\"o\",\"operation\":\"p\"")] // truncated
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":\"o\",\"operation\":\"p\"} x")]
    [InlineData("{\"entryId\":\"11111111-2222-3333-4444-555555555555\",\"objectId\":\"o\",\"operation\":\"p\",}")]
    public void DamagedEntries_AreUnreadable(string json) => Assert.Equal(JournalHeaderStatus.Unreadable, Status(json));

    [Theory]
    [InlineData("schemaVersion")]
    [InlineData("takenAtUtc")]
    [InlineData("binaryComplete")]
    [InlineData("entryId")]
    [InlineData("objectId")]
    [InlineData("operation")]
    public void AnEntry_MustHaveItsRequiredMembersBeforeXml(string missing)
    {
        var members = new List<(string Name, string Value)>
        {
            ("schemaVersion", "1"), ("entryId", $"\"{Id:D}\""), ("operation", "\"o\""), ("objectId", "\"{P}\""), ("title", "\"T\""),
            ("takenAtUtc", "\"2026-11-06T11:00:00.000Z\""), ("binaryComplete", "true"), ("xml", "\"x\""),
        };
        string Text() => "{" + string.Join(",", members.Select(m => $"\"{m.Name}\":{m.Value}")) + "}";
        Assert.Equal(JournalHeaderStatus.Ok, Status(Text()));

        var moved = members.Single(m => m.Name == missing);
        members.Remove(moved);
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Text()));
        members.Add(moved); // after xml
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Text()));
    }

    [Theory]
    [InlineData("\"not a date\"")]
    [InlineData("null")]
    [InlineData("5")]
    public void ATakenAtUtcThatIsntADate_IsUnreadable(string value) =>
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Json(("takenAtUtc", value))));

    [Fact]
    public void AnAlteredFile_WithXmlAheadOfSectionKey_IsNeverAPlainEntry()
    {
        // The entry as written, with xml moved to just before sectionKey.
        var json = $"{{\"schemaVersion\":1,\"entryId\":\"{Id:D}\",\"operation\":\"o\",\"objectId\":\"{{P}}\",\"title\":\"T\",\"xml\":\"x\",\"sectionKey\":\"K\",\"takenAtUtc\":\"2026-11-06T11:00:00.000Z\",\"binaryComplete\":true}}";
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(json));
    }

    [Fact]
    public void AHostileMemberCount_IsUnreadable_AtTheCap()
    {
        static (string, string)[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => ("m" + i, "0"))];
        Assert.Equal(JournalHeaderStatus.Ok, Status(Json(Many(JournalEntryHeader.MemberCap - 6))));
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Json(Many(JournalEntryHeader.MemberCap - 5))));

        using var json = new CountingStream(Encoding.UTF8.GetBytes(Json(Many(1_000_000))));
        Assert.Throws<JsonException>(() => JournalEntryHeader.Read(json, Id, _ => false, Ct));
        Assert.True(json.Served <= JournalEntryHeader.BufferSize, $"{json.Served} bytes read");
    }

    [Theory]
    [InlineData(JournalHeaderStatus.OutOfTime)]
    [InlineData(JournalHeaderStatus.Unreadable)]
    public void TheStop_IsAskedForEveryBuffer_AndItsStatusReturned(JournalHeaderStatus status)
    {
        var path = temp.Combine("long.json.gz");
        using (var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(Json(("unknown", "\"" + new string('u', 1_000_000) + "\""))));
        }

        var asked = 0;
        Assert.Equal((status, null), JournalEntryHeader.Read(path, Id, _ => false, Ct, () => ++asked == 3 ? status : null));
        Assert.Equal(3, asked);
    }

    [Fact]
    public void EveryTruncation_OfAnEntryWithNoXml_IsUnreadable()
    {
        var json = Json(("sectionKey", "\"K\""), ("protected", "\"AAAA\""), ("binaryComplete", "true"));
        for (var length = 0; length < json.Length; length++)
        {
            Assert.Equal(JournalHeaderStatus.Unreadable, Status(json[..length], granted: true));
        }

        Assert.Equal(JournalHeaderStatus.Ok, Status(json, granted: true));
    }

    [Fact]
    public void ATooLongValue_ATooDeepOne_AndATooLargeEntry_AreUnreadable()
    {
        Assert.Equal(JournalHeaderStatus.Ok, Status(Json(("title", "\"" + new string('t', JournalEntryHeader.ValueCap - 2) + "\""))));
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Json(("title", "\"" + new string('t', JournalEntryHeader.ValueCap - 1) + "\""))));
        Assert.Equal(JournalHeaderStatus.Unreadable, Status(Json(("unknown", new string('[', 100) + new string(']', 100)))));

        // The 1 GiB cap, at a size a test can afford.
        using var large = new MemoryStream(Encoding.UTF8.GetBytes(Json(("unknown", "\"" + new string('u', 100_000) + "\""))));
        Assert.Throws<JsonException>(() => JournalEntryHeader.Read(large, Id, _ => false, Ct, cap: 50_000));
    }

    [Fact]
    public void TheToken_IsCheckedForEveryBuffer()
    {
        using var source = new CancellationTokenSource();
        using var json = new CountingStream(Encoding.UTF8.GetBytes(Json(("unknown", "\"" + new string('u', 5_000_000) + "\""))))
        {
            OnRead = served =>
            {
                if (served > 100_000)
                {
                    source.Cancel();
                }
            },
        };

        Assert.Throws<OperationCanceledException>(() => JournalEntryHeader.Read(json, Id, _ => false, source.Token));
        Assert.True(json.Served < 200_000);
    }

    [Fact]
    public void AMissingFile_IsVanished_AFileInUse_OrNotGzip_IsUnreadable()
    {
        var path = temp.Combine("entry.json.gz");
        Assert.Equal(JournalHeaderStatus.Vanished, JournalEntryHeader.Read(path, Id, _ => false, Ct).Status);
        File.WriteAllText(path, "not gzip");
        Assert.Equal(JournalHeaderStatus.Unreadable, JournalEntryHeader.Read(path, Id, _ => false, Ct).Status);
        using (new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(JournalHeaderStatus.Unreadable, JournalEntryHeader.Read(path, Id, _ => false, Ct).Status);
        }
    }

    [Fact]
    public void AHeaderOpenForReading_LetsThePrunerDeleteTheFile()
    {
        var path = temp.Combine("entry.json.gz");
        using (var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(Json(("sectionKey", "\"K\""))));
        }

        Assert.Equal(
            JournalHeaderStatus.Withheld,
            JournalEntryHeader.Read(
                path,
                Id,
                _ =>
                {
                    File.Delete(path);
                    return false;
                },
                Ct).Status);
        Assert.False(File.Exists(path));
    }

    /// <summary>A minimal entry's JSON, schemaVersion first, with <paramref name="members"/> appended; a first one named schemaVersion leaves it out.</summary>
    private static string Json(params (string Name, string Value)[] members)
    {
        var all = new List<(string Name, string Value)> { ("schemaVersion", "1"), ("entryId", $"\"{Id:D}\""), ("operation", "\"update_page_content\""), ("objectId", "\"{P}\"") };
        if (members.Length > 0 && members[0].Name == "schemaVersion")
        {
            all.RemoveAt(0);
            members = members[1..];
        }

        all.AddRange(members);
        all.InsertRange(all.FindIndex(m => m.Name == "objectId") + 1, new[] { ("takenAtUtc", "\"2026-11-06T11:00:00.000Z\""), ("binaryComplete", "true") }.Where(m => !members.Any(x => x.Name == m.Item1)));
        return "{" + string.Join(",", all.Select(m => $"\"{m.Name}\":{m.Value}")) + "}";
    }

    private static JournalHeaderStatus Status(string json, bool granted = false)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        try
        {
            return JournalEntryHeader.Read(stream, Id, _ => granted, Ct).Status;
        }
        catch (JsonException)
        {
            return JournalHeaderStatus.Unreadable; // as the file overload answers it
        }
    }

    private static JournalEntry Varied(Random random)
    {
        const string Alphabet = "abc \"\\/{}[],:\n\tés世</>&+'\u0001";
        string Text(int max) => new([.. Enumerable.Range(0, random.Next(max)).Select(_ => Alphabet[random.Next(Alphabet.Length)])]);
        var isProtected = random.Next(3) == 0;
        return new JournalEntry
        {
            EntryId = Guid.NewGuid(),
            CorrelationId = Text(10),
            Operation = "op" + Text(10),
            OperationClass = Text(10),
            SnapshotKind = random.Next(2) == 0 ? JournalEntry.PageKind : JournalEntry.HierarchyKind,
            ObjectId = "{O}" + Text(10),
            NotebookId = Text(10),
            NotebookPath = Text(30),
            NotebookName = Text(30) + "😀",
            ParentId = Text(10),
            ParentNamePath = Text(30),
            SectionKey = isProtected ? Text(20) : null,
            RecycleBinId = random.Next(2) == 0 ? Text(10) : null,
            RestoredFrom = random.Next(2) == 0 ? Guid.NewGuid() : null,
            Title = random.Next(4) == 0 && !isProtected ? null : Text(200),
            TakenAtUtc = DateTime.UtcNow,
            BinaryComplete = random.Next(2) == 0,
            MissingBinary = [],
            Xml = random.Next(4) == 0 && !isProtected ? null : Text(40_000),
        };
    }

    /// <summary>A stream that counts the bytes it served.</summary>
    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public long Served { get; private set; }

        public Action<long>? OnRead { get; init; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            Served += read;
            OnRead?.Invoke(Served);
            return read;
        }
    }
}
