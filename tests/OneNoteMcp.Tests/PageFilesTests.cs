using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>Backlog 42: <see cref="PageFiles"/>, which pages hold an attachment or a recording.</summary>
public sealed class PageFilesTests
{
    private static string Page(string body, string ns = OneNoteXml.Namespace2013) => $"<one:Page xmlns:one=\"{ns}\" ID=\"P\">{body}</one:Page>";

    [Theory]
    [InlineData("<one:InsertedFile />", true)]
    [InlineData("<one:MediaFile />", true)]
    [InlineData("<one:Outline><one:OEChildren><one:OE><one:Table><one:Row><one:Cell><one:OEChildren><one:OE><one:InsertedFile /></one:OE></one:OEChildren></one:Cell></one:Row></one:Table></one:OE></one:OEChildren></one:Outline>", true)]
    [InlineData("<one:Outline><one:OEChildren><one:OE><one:MediaFile /></one:OE></one:OEChildren></one:Outline>", true)]
    [InlineData("", false)]
    [InlineData("<one:Image /><one:InkDrawing /><one:XPSFile /><one:MediaPlaylist><one:MediaReference /></one:MediaPlaylist>", false)]
    [InlineData("<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[<one:InsertedFile />]]></one:T></one:OE></one:OEChildren></one:Outline>", false)]
    [InlineData("<InsertedFile />", false)]
    public void Any_IsTrueForAnAttachmentOrARecording_Anywhere(string body, bool expected) =>
        Assert.Equal(expected, PageFiles.Any(Page(body)));

    [Fact]
    public void Any_OfBrokenXml_Throws() => Assert.Throws<OneNoteXmlException>(() => PageFiles.Any("<one:Page"));
}
