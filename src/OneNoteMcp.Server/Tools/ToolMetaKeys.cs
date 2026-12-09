namespace OneNoteMcp.Server.Tools;

/// <summary>The <c>_meta</c> every tool declares in <c>tools/list</c> (AD-20).</summary>
public static class ToolMetaKeys
{
    /// <summary>Claude Code's per-tool cap on a result's text before it saves the result to a file and shows a preview.</summary>
    public const string MaxResultSizeChars = "anthropic/maxResultSizeChars";

    /// <summary>
    /// Claude Code's documented ceiling (spike 1.15 addendum). <c>McpMeta</c> has no int overload in SDK 2.3.1; a whole
    /// double serializes as <c>500000</c>, which the contract test checks.
    /// </summary>
    public const double MaxResultSizeCharsValue = 500_000d;

    /// <summary>
    /// The cap on a tool's description (GitHub #320): what the tool does, when to use it and its key inputs. The shared
    /// envelope and large-result text is said once, in <see cref="ServerInstructions"/>.
    /// </summary>
    public const int DescriptionMaxLength = 600;
}
