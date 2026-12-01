namespace OneNoteMcp.Xml;

/// <summary>Whether a page holds files that OneNote may leave copies of when the page is read (AD-21, Files on a protected page; backlog 42).</summary>
public static class PageFiles
{
    /// <summary>
    /// True when a <c>one:InsertedFile</c> (an attachment) or a <c>one:MediaFile</c> (a recording) is anywhere in
    /// <paramref name="pageXml"/>. Throws <see cref="OneNoteXmlException"/> when it isn't well-formed.
    /// </summary>
    public static bool Any(string pageXml) =>
        OneNoteXml.Parse(pageXml).Descendants().Any(e => e.Name == OneNoteXml.One + "InsertedFile" || e.Name == OneNoteXml.One + "MediaFile");
}
