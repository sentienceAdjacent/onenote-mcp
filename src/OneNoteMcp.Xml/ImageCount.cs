using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>
/// One binary a page snapshot doesn't hold (AD-8 <c>missingBinary[]</c>). <see cref="Kind"/> is <c>image</c> for an image
/// the piBinaryData read lacks, <c>attachment</c> for a <c>one:InsertedFile</c>, or <c>media</c> for a <c>one:MediaFile</c>
/// (Phill, 2026-11-28, backlog 34; entries written before that don't list them), whose bytes aren't in the page XML. A
/// snapshot that copies files (a delete's, backlog 40) lists only those it didn't keep, each with its
/// <see cref="Reason"/>; any other snapshot lists every one (story 2.8 decision Q4). <see cref="ObjectId"/> is the element's own <c>objectID</c>, else its nearest ancestor's;
/// null when neither has one. <see cref="CallbackId"/> is its <c>one:CallbackID@callbackID</c> in the piBasic read, or
/// null.
/// </summary>
public sealed record MissingBinary(string Kind, string? ObjectId, string? CallbackId)
{
    /// <summary>
    /// Why a snapshot that copies files (a delete's, backlog 40) didn't keep this attachment or media file:
    /// <see cref="OverLimitReason"/>, <see cref="TotalFullReason"/> or <see cref="UnreadableReason"/>. Null for an image,
    /// and for a file of a snapshot that doesn't copy files (or one written before backlog 40).
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>Over 50 MB, or over what was left of the entry's 200 MB (backlog 40).</summary>
    public const string OverLimitReason = "overLimit";

    /// <summary>The journal's copies would have passed 500 MB in all, or left less than 1 GB free on its drive (backlog 40).</summary>
    public const string TotalFullReason = "totalFull";

    /// <summary>OneNote's copy wasn't in a known form, or couldn't be read, or the journal couldn't store it (backlog 40).</summary>
    public const string UnreadableReason = "unreadable";

    /// <summary>An image with no local binary.</summary>
    public const string ImageKind = "image";

    /// <summary>An inserted file, whose bytes aren't in the page XML.</summary>
    public const string AttachmentKind = "attachment";

    /// <summary>A recording or other media file, whose bytes aren't in the page XML.</summary>
    public const string MediaKind = "media";
}

/// <summary>
/// One <c>one:InsertedFile</c> or <c>one:MediaFile</c> of a page (backlog 40): its <paramref name="Index"/> among the
/// page's such elements in document order (from 0), its kind (<see cref="MissingBinary.AttachmentKind"/> or
/// <see cref="MissingBinary.MediaKind"/>), its own <c>objectID</c> else its nearest ancestor's, and its <c>pathCache</c>.
/// </summary>
public sealed record PageFile(int Index, string Kind, string? ObjectId, string? PathCache);

/// <summary>
/// Counts <c>one:Image</c> elements, for AD-4's degrade check. A cloud page's piBinaryData read drops each image whose
/// binary isn't cached locally (spike 1, findings row 6), so the difference against a piBasic read of the same page is
/// the number of images with no local binary (story 8's <c>meta.binaryUnavailable</c>).
/// </summary>
public static class ImageCount
{
    /// <summary>The number of <c>one:Image</c> elements anywhere in <paramref name="xml"/>.</summary>
    public static int Count(string xml) => OneNoteXml.Parse(xml).Descendants(OneNoteXml.One + "Image").Count();

    /// <summary>The number of <c>one:Image</c> elements under <paramref name="element"/>, such as one Outline (AD-7's <c>imageLost</c>).</summary>
    public static int Count(XElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Descendants(OneNoteXml.One + "Image").Count();
    }

    /// <summary>The number of <c>one:MediaFile</c> elements under <paramref name="element"/>, such as one Outline (AD-7's <c>mediaLost</c>).</summary>
    public static int CountMedia(XElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Descendants(OneNoteXml.One + "MediaFile").Count();
    }

    /// <summary>Images in the piBasic read that the piBinaryData read of the same page lacks; never negative.</summary>
    public static int Missing(string basicXml, string binaryXml) => Math.Max(0, Count(basicXml) - Count(binaryXml));

    /// <summary>
    /// What a snapshot of the page lacks (AD-8 <c>missingBinary[]</c>), in the piBasic read's document order: each image
    /// the piBinaryData read lacks, and every <c>one:InsertedFile</c> (story 2.8 decision Q4) and <c>one:MediaFile</c> (backlog 34). Images carry no
    /// <c>objectID</c> of their own in OE content, so an image is matched by its own <c>objectID</c>, else its nearest
    /// ancestor's, and counted per ID: when an ID has fewer images in <paramref name="binaryXml"/> than in
    /// <paramref name="basicXml"/>, the last ones under it are the missing ones. Throws <see cref="OneNoteXmlException"/>
    /// when either XML isn't well-formed.
    /// </summary>
    public static IReadOnlyList<MissingBinary> MissingBinaries(string basicXml, string binaryXml)
    {
        var basic = OneNoteXml.Parse(basicXml);
        var binary = OneNoteXml.Parse(binaryXml);

        var present = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var image in binary.Descendants(OneNoteXml.One + "Image"))
        {
            var key = MatchKey(image);
            present[key] = present.GetValueOrDefault(key) + 1;
        }

        var images = basic.Descendants(OneNoteXml.One + "Image").ToList();
        var missingImages = new HashSet<XElement>();
        foreach (var group in images.GroupBy(MatchKey, StringComparer.Ordinal))
        {
            var count = group.Count();
            var lacking = count - Math.Min(count, present.GetValueOrDefault(group.Key));
            foreach (var image in group.Skip(count - lacking))
            {
                missingImages.Add(image);
            }
        }

        var missing = new List<MissingBinary>();
        foreach (var element in basic.Descendants())
        {
            if (element.Name == OneNoteXml.One + "Image" && missingImages.Contains(element))
            {
                missing.Add(From(MissingBinary.ImageKind, element));
            }
            else if (element.Name == OneNoteXml.One + "InsertedFile")
            {
                missing.Add(From(MissingBinary.AttachmentKind, element));
            }
            else if (element.Name == OneNoteXml.One + "MediaFile")
            {
                missing.Add(From(MissingBinary.MediaKind, element));
            }
        }

        return missing;
    }

    /// <summary>
    /// Every <c>one:InsertedFile</c> and <c>one:MediaFile</c> in <paramref name="xml"/>, in document order, with its index
    /// (backlog 40: the order a journal entry's kept copies are numbered in, and restore matches them by). Throws
    /// <see cref="OneNoteXmlException"/> when the XML isn't well-formed.
    /// </summary>
    public static IReadOnlyList<PageFile> Files(string xml)
    {
        var files = new List<PageFile>();
        foreach (var element in OneNoteXml.Parse(xml).Descendants())
        {
            if (FileKind(element) is { } kind)
            {
                files.Add(new PageFile(files.Count, kind, ObjectId(element), (string?)element.Attribute("pathCache")));
            }
        }

        return files;
    }

    /// <summary><see cref="MissingBinary.AttachmentKind"/> for a <c>one:InsertedFile</c>, <see cref="MissingBinary.MediaKind"/> for a <c>one:MediaFile</c>, else null.</summary>
    public static string? FileKind(XElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Name == OneNoteXml.One + "InsertedFile" ? MissingBinary.AttachmentKind
            : element.Name == OneNoteXml.One + "MediaFile" ? MissingBinary.MediaKind
            : null;
    }

    private static MissingBinary From(string kind, XElement element) =>
        new(kind, ObjectId(element), (string?)element.Element(OneNoteXml.One + "CallbackID")?.Attribute("callbackID"));

    /// <summary>The element's own <c>objectID</c>, else its nearest ancestor's; null when none has one.</summary>
    private static string? ObjectId(XElement element) =>
        element.AncestorsAndSelf().Select(e => (string?)e.Attribute("objectID")).FirstOrDefault(id => !string.IsNullOrEmpty(id));

    private static string MatchKey(XElement image) => ObjectId(image) ?? string.Empty;
}
