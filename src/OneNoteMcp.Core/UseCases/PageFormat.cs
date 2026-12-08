namespace OneNoteMcp.Core.UseCases;

/// <summary>What <c>get_page_content</c> returns (AD-4): the page's 2013-schema XML, or Markdown for reading only (#296).</summary>
public enum PageFormat
{
    /// <summary>The page XML, unchanged unless compact (the default).</summary>
    Xml,

    /// <summary>The page as Markdown, one line per element, each ending with a marker naming its objectID (AD-4 Markdown read).</summary>
    Markdown,
}
