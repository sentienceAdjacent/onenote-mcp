using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>GetPageContent</c>. Always reads piBasic first and computes <c>meta.basis</c> from it (AD-17). With
/// <c>includeBinary</c> it then reads piBinaryData and returns that XML instead. Images in the piBasic read that the
/// piBinaryData read lacks have no local binary, so their count goes in <c>meta.binaryUnavailable</c>, with one
/// <c>binaryUnavailable</c> warning (AD-4). The XML is returned unchanged unless <c>compact</c> is set (below). Throws only <see cref="OneNoteException"/>.
/// Before any page read, the AD-21 check resolves the page's section, and a page in a password-protected section needs
/// a read grant, asked for through the dialog when the client supports it; without one it is <c>ReadNotGranted</c>. A page
/// read under one that holds an attachment or a recording carries <c>fileCopyMayRemain</c> (backlog 42).
/// With <c>compact</c>, the returned XML (piBasic or piBinaryData) has <see cref="CompactPage"/>'s attributes cut below
/// the root by text span (AD-4 compact read); <c>meta.basis</c> and an oversized result's part hashes still come from
/// the full piBasic read (AD-17, AD-20).
/// With <see cref="PageFormat.Markdown"/> (#296, AD-4 Markdown read) it renders the piBasic read as Markdown instead
/// (<see cref="MarkdownPage"/>), carried in <c>markdown</c>; <c>meta.basis</c> is that read's, with
/// <c>elementHashes</c> only when <c>includeHashes</c> asks. Markdown with <c>includeBinary</c> or <c>compact</c>
/// is <c>InvalidArgument</c> before any read (plan M4).
/// </summary>
/// <remarks>
/// Basic is read first so that, if the page changes between the two reads, the basis is the older one and a write
/// made with it fails safe as <c>StaleWrite</c>. The basis never comes from piBinaryData, whose hashes differ for a
/// cloud page (see <see cref="PageBasis"/>), so it is the same whatever <c>includeBinary</c> is.
/// <para>Every <c>pathCache</c> in the XML it returns goes into <paramref name="issued"/>, so a write that sends it back
/// unchanged isn't asked about OneNote's own temp copy again (Phill, 2026-11-12, after the live sitting's B3).</para>
/// </remarks>
public sealed class GetPageContentUseCase(IOneNoteGateway gateway, ReadAccess access, IssuedPathCaches? issued = null) : IUseCase
{
    public GetPageContentUseCase(IOneNoteGateway gateway)
        : this(gateway, ReadAccess.WithoutStoredGrants(gateway))
    {
    }

    /// <summary>What to do after <c>fileCopyMayRemain</c>: tell the user, who alone may delete OneNote's copies (Phill, 2026-12-01, backlog 42 Q2).</summary>
    public const string FileCopyUserAction =
        "Tell the user. Don't look for, open or delete the copies yourself. The user can delete OneNote's temporary copies; OneNoteMcp's README says where they were seen.";

    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string pageId, bool includeBinary, CancellationToken ct) =>
        ExecuteAsync(context, pageId, includeBinary, compact: false, ct);

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string pageId, bool includeBinary, bool compact, CancellationToken ct) =>
        ExecuteAsync(context, pageId, includeBinary, compact, PageFormat.Xml, includeHashes: false, ct);

    /// <summary>What a mixed Markdown call (with <c>includeBinary</c> or <c>compact</c>) is told to do (plan M4).</summary>
    public const string MarkdownMixUserAction =
        "Call get_page_content with format markdown and without includeBinary or compact, or read the page as XML (format xml) for binary content or a compact read.";

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string pageId, bool includeBinary, bool compact, PageFormat format, bool includeHashes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // M4: refused before the access check and before any read. The message names the arguments only (AD-9).
        if (format == PageFormat.Markdown && (includeBinary || compact))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                $"get_page_content's format markdown can't be combined with {(includeBinary ? "includeBinary" : "compact")}{(includeBinary && compact ? " or compact" : string.Empty)}.",
                userAction: MarkdownMixUserAction,
                retryable: false);
        }

        var id = pageId ?? string.Empty;
        var granted = await access.CheckObjectAsync(context, id, ct).ConfigureAwait(false);
        if (format == PageFormat.Markdown)
        {
            var (markdown, basicXml) = await MarkdownAsync(context, id, includeHashes, ct).ConfigureAwait(false);
            ToolWarning[] fileCopies = granted.Grant is not null && Readable(() => PageFiles.Any(basicXml), id) ? [FileCopyMayRemain(id)] : [];
            return markdown with { Warnings = [.. granted.Warnings, .. fileCopies], Grants = granted.ResultGrants };
        }

        var success = await ReadAsync(context, id, includeBinary, ct).ConfigureAwait(false);
        if (compact && success.Xml is { } full)
        {
            // Only the returned body: the basis and Source.PiBasicXml stay the full piBasic read (AD-17, AD-20).
            success = success with { Xml = Readable(() => CompactPage.Cut(full), id) };
        }

        // A grant is set only for a protected section (AD-21). On the piBasic read, whatever includeBinary is (backlog 42).
        ToolWarning[] copies = granted.Grant is not null && success.Source?.PiBasicXml is { } basic && Readable(() => PageFiles.Any(basic), id)
            ? [FileCopyMayRemain(id)]
            : [];
        return success with { Warnings = [.. granted.Warnings, .. copies, .. success.Warnings], Grants = granted.ResultGrants };
    }

    /// <summary>
    /// The Markdown read (#296): one piBasic read, the basis from it (AD-17), the body rendered from it. No
    /// <c>pathCache</c> is issued: the Markdown holds none.
    /// </summary>
    private async Task<(ToolSuccess Success, string Basic)> MarkdownAsync(ToolCallContext context, string id, bool includeHashes, CancellationToken ct)
    {
        var basic = await gateway.GetPageContentAsync(id, PageInfo.Basic, ct).ConfigureAwait(false);
        var basis = PageBasisResult.From(Readable(() => PageBasis.From(basic), id));
        if (!includeHashes)
        {
            basis = basis with { ElementHashes = null };
        }

        var page = Readable(() => MarkdownPage.Render(basic), id);
        var success = new ToolSuccess(null, new ToolMeta(context.CorrelationId, Basis: basis), [])
        {
            Markdown = page.Text,
            Source = new ResultSource(ResultKind.Markdown, Tree: page.Tree),
        };
        return (success, basic);
    }

    private async Task<ToolSuccess> ReadAsync(ToolCallContext context, string id, bool includeBinary, CancellationToken ct)
    {
        var basic = await gateway.GetPageContentAsync(id, PageInfo.Basic, ct).ConfigureAwait(false);
        var basis = PageBasisResult.From(Readable(() => PageBasis.From(basic), id));
        var meta = new ToolMeta(context.CorrelationId, Basis: basis);

        // Kept with an oversized result so part hashes always come from piBasic (AD-17, AD-20).
        var source = new ResultSource(ResultKind.PageXml, PiBasicXml: basic);
        if (!includeBinary)
        {
            issued?.Remember(id, basic);
            return ToolSuccess.WithXml(basic, meta) with { Source = source };
        }

        var binary = await gateway.GetPageContentAsync(id, PageInfo.BinaryData, ct).ConfigureAwait(false);
        issued?.Remember(id, binary);
        var missing = Readable(() => ImageCount.Missing(basic, binary), id);
        if (missing == 0)
        {
            return ToolSuccess.WithXml(binary, meta) with { Source = source };
        }

        // The page's ID and the count are the only details in the message, never content (AD-9).
        ToolWarning[] warnings =
        [
            new ToolWarning(
                ToolWarnings.BinaryUnavailable,
                $"{missing} image(s) on page {id} have no binary on this PC, so the returned XML leaves them out. They are in a notebook stored online and haven't been downloaded.",
                "The user can turn on File > Options > Sync > \"Download all files and images\" in OneNote so images are kept on this PC. "
                + "Or, only if the user asks for it, show the page in OneNote with navigate_to (user-visible: it changes what OneNote shows and may bring it forward), which makes OneNote download the page's images, then read the page again."),
        ];
        return new ToolSuccess(binary, meta with { BinaryUnavailable = missing }, warnings) { Source = source };
    }

    /// <summary>The page's ID only: never a path, a file name, a count or content (AD-9, AD-21).</summary>
    private static ToolWarning FileCopyMayRemain(string pageId) => new(
        ToolWarnings.FileCopyMayRemain,
        $"Page {pageId} is in a protected section and holds attached files or recordings. OneNote may have left an unencrypted copy of them on this PC. The copy may stay after the section is locked, and this server can't remove it.",
        FileCopyUserAction);

    private static T Readable<T>(Func<T> read, string pageId) => XmlReads.Readable(read, $"GetPageContent for page {pageId}");
}
