namespace OneNoteMcp.Core;

/// <summary>
/// One page of a batch read (<see cref="IOneNoteGateway.GetPageContentsAsync"/>, #333): its XML, or null when the page no
/// longer exists (<see cref="ErrorCode.ObjectNotFound"/>).
/// </summary>
/// <param name="PageId">The page asked for.</param>
/// <param name="Xml">Its page XML, or null when it was not found.</param>
public sealed record PageContentRead(string PageId, string? Xml);
