namespace OneNoteMcp.Core;

/// <summary>
/// The OneNote HRESULTs that Core use cases branch on, declared once. <c>OneNoteMcp.Com</c>'s <c>HResultMap</c> keeps the
/// full name table and the mapping to <see cref="ErrorCode"/> (AD-9).
/// </summary>
public static class OneNoteHResults
{
    /// <summary>hrFileDoesNotExist: from <c>OpenHierarchy</c> with <c>cftNone</c>, nothing was found at the path (backlog 26; offline it also comes for a notebook that exists).</summary>
    public const int FileDoesNotExist = unchecked((int)0x80042006);

    /// <summary>hrBinaryObjectDoesNotExist.</summary>
    public const int BinaryObjectDoesNotExist = unchecked((int)0x8004200F);

    /// <summary>hrObjectDoesNotExist.</summary>
    public const int ObjectDoesNotExist = unchecked((int)0x80042014);
}
