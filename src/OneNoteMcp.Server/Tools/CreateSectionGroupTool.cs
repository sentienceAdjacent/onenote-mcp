using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>create_section_group</c>; see <see cref="CreateSectionTool"/>.</summary>
[McpServerToolType]
public sealed class CreateSectionGroupTool(ToolRunner runner, CreateHierarchyUseCase useCase)
{
    public const string Name = "create_section_group";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: adds an empty section group to a notebook or section group and returns its ID in meta.objectId (and the parent's in meta.parentId). Call it only when the user asks for a new section group. "
        + "name is one name: no path separators, no '..', no < > : \" | ? *, no control, invisible or text-direction characters, no leading or trailing space or dot, at most 128 characters. "
        + "A name with a '.' works: OneNote can't create a section group with one, so the server creates it under the name without the '.' and then renames it to the name given, in this one call (a readBackDiffers warning means OneNote kept another name). In a notebook stored on OneDrive, where that rename never reaches OneDrive, such a name fails with NotSupported: ask the user to create it in OneNote, or use a name without the '.'. If the rename fails after the create, the error names the new group's ID, which keeps the name without the '.'. "
        + "If a section group of that name (ignoring case) is already there, nothing is created: its ID is returned with the warning alreadyExisted. A section of that name there fails with InvalidArgument. "
        + "The notebook needs the user's write grant. Without one, the user is shown a one-click dialog to grant it (in the desktop chat the call fails with error.permissionRequestId: call request_permission with it, which shows the permission form, then retry); if they don't, or the client can show neither, the call fails with WriteNotGranted, and only the user can grant it (never run the grant command yourself). "
        + "A parent that isn't a notebook or section group, or is in the recycle bin, fails with ObjectNotFound. "
        + "If the call fails with outcomeUnknown: true, the group may or may not exist: re-read the hierarchy before trying again. "
        + "Success: {ok:true, meta:{correlationId, parentId, objectId}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> CreateSectionGroup(
        [Description("OneNote ID of the notebook or section group to add the section group to.")] string parentId,
        [Description("The new section group's name, such as Archive.")] string name,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.CreateSectionGroupAsync(context, parentId ?? string.Empty, name ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
