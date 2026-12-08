namespace OneNoteMcp.Core.Results;

/// <summary>
/// What a use case returns on success: the <c>ok: true</c> envelope without the <c>ok</c> flag (AD-9).
/// <see cref="Index"/> is an AD-20 index, set instead of a body. <see cref="Source"/> never goes on the wire: it tells
/// <see cref="LargeResults.ResultDelivery"/> how to store the body when it is over the inline threshold (AD-20). Nor does
/// <see cref="SearchCache"/>.
/// </summary>
public sealed record ToolSuccess(string? Xml, ToolMeta Meta, IReadOnlyList<ToolWarning> Warnings)
{
    public ResultIndex? Index { get; init; }

    public ResultSource? Source { get; init; }

    /// <summary>find_pages' use of the page-text cache (AD-12). Never on the wire: <c>ToolRunner</c> logs its counts and sizes.</summary>
    public UseCases.PageTextCacheUse? SearchCache { get; init; }

    /// <summary>
    /// The AD-21 read grants that allowed protected-section content into this result. Never on the wire:
    /// <see cref="LargeResults.ResultDelivery"/> stores them with an oversized result so <c>read_result</c> checks them again (AD-20).
    /// </summary>
    public LargeResults.ResultGrants? Grants { get; init; }

    /// <summary>A Markdown read's body (AD-4, AD-9; #296), carried in the field <c>markdown</c> instead of <c>xml</c>.</summary>
    public string? Markdown { get; init; }

    /// <summary>The body the text block carries after its header line (AD-9): <c>xml</c>, <c>markdown</c> or <c>meta.binary</c>; null when there is none.</summary>
    public string? Body => Xml ?? Markdown ?? Meta.Binary;

    public static ToolSuccess WithXml(string xml, ToolMeta meta) => new(xml, meta, []);
}

/// <summary>What kind of body a read returned, so an oversized one is indexed the right way (AD-20).</summary>
public enum ResultKind
{
    /// <summary>Page XML from <c>GetPageContent</c>: refs are <c>objectID</c>s, labels are the element's text, parts carry a basis.</summary>
    PageXml,

    /// <summary>Hierarchy XML (<c>GetHierarchy</c>, <c>FindPages</c>, <c>FindMeta</c>): refs are <c>ID</c>s, labels are <c>name</c>s.</summary>
    HierarchyXml,

    /// <summary>Not XML, such as <c>get_binary_page_content</c>'s base64: no children, read by offset.</summary>
    Text,

    /// <summary>
    /// A Markdown page read (AD-4, AD-20 Markdown bodies; #296): refs are lines (<c>/0</c>, <c>/1</c>, …), parts travel in
    /// <c>markdown</c> and carry a basis whose hashes are those of the lines they hold, when the read asked for them.
    /// </summary>
    Markdown,
}

/// <param name="Kind">How to index the body.</param>
/// <param name="PiBasicXml">For a page read, the piBasic XML the basis was computed from, kept so part hashes always come from piBasic (AD-17, AD-20), even when the body is the piBinaryData XML.</param>
/// <param name="Tree">A span tree already built for the body, used instead of indexing it again: a Markdown read's line tree (#296).</param>
public sealed record ResultSource(ResultKind Kind, string? PiBasicXml = null, Xml.SpanTree? Tree = null);
