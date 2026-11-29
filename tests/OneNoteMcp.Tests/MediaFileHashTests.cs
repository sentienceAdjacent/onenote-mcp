using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 34: OneNote gives a <c>one:MediaFile</c> a new <c>pathCache</c> on every read, so it is left out of the hash as
/// an InsertedFile's is (AD-17), and the read-back skips it too (AD-7). The page is shaped like the one measured on
/// 2026-11-28 (backlog 24, D184): a page-level media file 30 with its own <c>objectID</c>; a recording with none in OE 22 of
/// Outline 20, beside text OE 21; and an attachment in OE 41 of Outline 40.
/// </summary>
public sealed class MediaFileHashTests
{
    private const string PageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000009}";

    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    private static string G(int n) => PageWriteCheckTests.G(n);

    /// <summary>The page as read <paramref name="read"/> gives it: OneNote names every temp copy anew, and nothing else differs.</summary>
    private static string Page(int read) => $"""
        <one:Page xmlns:one="{OneNoteXml.Namespace2013}" ID="{PageId}" name="Recordings" lastModifiedTime="2026-11-28T00:00:00.000Z">
          <one:Title><one:OE objectID="{G(10)}"><one:T>Recordings</one:T></one:OE></one:Title>
          <one:Outline objectID="{G(20)}">
            <one:Position x="36.0" y="86.4" z="0" />
            <one:OEChildren>
              <one:OE objectID="{G(21)}"><one:T>Text beside a recording</one:T></one:OE>
              <one:OE objectID="{G(22)}"><one:MediaFile pathCache="C:\t\recording-{read}.bin" pathSource="C:\audio\talk.wma" preferredName="talk.wma" /></one:OE>
            </one:OEChildren>
          </one:Outline>
          <one:Outline objectID="{G(40)}">
            <one:Position x="36.0" y="200.0" z="1" />
            <one:OEChildren>
              <one:OE objectID="{G(41)}"><one:InsertedFile pathCache="C:\t\file-{read}.bin" pathSource="C:\files\notes.txt" preferredName="notes.txt" /></one:OE>
            </one:OEChildren>
          </one:Outline>
          <one:MediaFile objectID="{G(30)}" pathCache="C:\t\dropped-{read}.bin" pathSource="C:\audio\dropped.wav" preferredName="dropped.wav">
            <one:Position x="360.0" y="86.4" z="2" />
            <one:Size width="80.0" height="20.0" />
          </one:MediaFile>
        </one:Page>
        """;

    private static string Changed(Func<XDocument, XElement> mediaFile, string attribute)
    {
        var page = XDocument.Parse(Page(1));
        mediaFile(page).SetAttributeValue(attribute, "changed");
        return page.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Recording(XDocument page) => page.Descendants(One + "OE").Elements(One + "MediaFile").Single();

    private static XElement PageLevelMedia(XDocument page) => page.Root!.Elements(One + "MediaFile").Single();

    [Fact]
    public void TheMeasuredShape_FitsTheSchema() => Assert.Empty(SchemaValidation.Validate(Page(1)));

    [Fact]
    public void ThreeReadsThatDifferOnlyInPathCache_GiveTheSameHashes()
    {
        var first = PageBasis.From(Page(1));
        foreach (var later in new[] { PageBasis.From(Page(2)), PageBasis.From(Page(3)) })
        {
            Assert.Equal(first.ElementHashes[G(22)], later.ElementHashes[G(22)]); // the recording's OE
            Assert.Equal(first.ElementHashes[G(20)], later.ElementHashes[G(20)]); // its Outline
            Assert.Equal(first.ElementHashes[G(30)], later.ElementHashes[G(30)]); // the page-level media file
            Assert.Equal(first.ElementHashes.OrderBy(h => h.Key, StringComparer.Ordinal), later.ElementHashes.OrderBy(h => h.Key, StringComparer.Ordinal));
            Assert.Equal(first.PageHash, later.PageHash);
        }
    }

    [Theory]
    [InlineData("pathSource")]
    [InlineData("preferredName")]
    public void ARecordingsOtherAttributes_StillChangeItsOesOutlinesAndPagesHashes(string attribute)
    {
        var before = PageBasis.From(Page(1));
        var after = PageBasis.From(Changed(Recording, attribute));

        Assert.NotEqual(before.ElementHashes[G(22)], after.ElementHashes[G(22)]);
        Assert.NotEqual(before.ElementHashes[G(20)], after.ElementHashes[G(20)]);
        Assert.NotEqual(before.PageHash, after.PageHash);
        Assert.Equal(before.ElementHashes[G(21)], after.ElementHashes[G(21)]);
        Assert.Equal(before.ElementHashes[G(40)], after.ElementHashes[G(40)]);
    }

    [Theory]
    [InlineData("pathSource")]
    [InlineData("preferredName")]
    public void APageLevelMediaFilesOtherAttributes_ChangeItsOwnHash_AndThePageHash(string attribute)
    {
        var before = PageBasis.From(Page(1));
        var after = PageBasis.From(Changed(PageLevelMedia, attribute));

        Assert.NotEqual(before.ElementHashes[G(30)], after.ElementHashes[G(30)]);
        Assert.NotEqual(before.PageHash, after.PageHash);
        Assert.Equal(before.ElementHashes[G(22)], after.ElementHashes[G(22)]);
    }

    /// <summary>A recording inside an OE is covered by its OE, whether or not it has an <c>objectID</c>; a page-level one without an <c>objectID</c> gets no hash.</summary>
    [Fact]
    public void OnlyAPageLevelMediaFileWithAnObjectId_GetsItsOwnHash()
    {
        var page = XDocument.Parse(Page(1));
        Recording(page).SetAttributeValue("objectID", G(23));
        PageLevelMedia(page).Attribute("objectID")!.Remove();

        Assert.Equal(
            new[] { G(10), G(20), G(21), G(22), G(40), G(41) }.Order(StringComparer.Ordinal),
            PageBasis.From(page.ToString(SaveOptions.DisableFormatting)).ElementHashes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ASentPageLevelMediaFile_IsAHashTarget()
    {
        var sent = $"<one:Page xmlns:one=\"{OneNoteXml.Namespace2013}\" ID=\"{PageId}\">{PageLevelMedia(XDocument.Parse(Page(1))).ToString(SaveOptions.DisableFormatting)}</one:Page>";

        var result = PageWriteCheck.Validate(sent, PageId, Page(2), []);

        Assert.Null(result.Problem);
        Assert.Equal([G(30)], result.HashTargets);
    }

    [Fact]
    public void OnlyTheAttributeOnAFileElement_IsExcluded()
    {
        Assert.True(ElementHash.IsExcluded(Recording(XDocument.Parse(Page(1))).Attribute("pathCache")!));
        Assert.False(ElementHash.IsExcluded(new XElement(One + "Image", new XAttribute("pathCache", "x")).Attribute("pathCache")!));
        Assert.False(ElementHash.IsExcluded(new XElement("MediaFile", new XAttribute("pathCache", "x")).Attribute("pathCache")!)); // not OneNote's namespace
    }

    /// <summary>Only an element with an <c>objectID</c> has its own attributes compared, so the page-level one shows the rule.</summary>
    [Fact]
    public void TheReadBack_SkipsAMediaFilesPathCache_AndStillReportsItsOtherAttributes()
    {
        var sent = $"<one:Page xmlns:one=\"{OneNoteXml.Namespace2013}\" ID=\"{PageId}\">{PageLevelMedia(XDocument.Parse(Page(1))).ToString(SaveOptions.DisableFormatting)}</one:Page>";

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, Page(2)));
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(30), "preferredName")],
            PageWriteCheck.CompareReadBack(sent, Changed(PageLevelMedia, "preferredName")));
    }
}
