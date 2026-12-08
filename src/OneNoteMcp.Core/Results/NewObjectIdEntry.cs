namespace OneNoteMcp.Core.Results;

/// <summary>
/// One inserting edit's new element as <c>update_page_elements</c> reports it in <c>meta.newObjectIds</c> (spine AD-7 Element
/// edits): its <c>objectID</c> in the read-back, and the IDs inside it (a row's cells and their OEs, an OE's nested OEs) in
/// document order, omitted when it has none.
/// </summary>
public sealed record NewObjectIdEntry(string ObjectId, IReadOnlyList<string>? DescendantIds = null);
