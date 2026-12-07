using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>create_notebook</c>; see <see cref="CreateSectionTool"/>. It asks the user where the notebook goes.</summary>
[McpServerToolType]
public sealed class CreateNotebookTool(ToolRunner runner, CreateHierarchyUseCase useCase)
{
    public const string Name = "create_notebook";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: creates a new notebook, opens it in OneNote and returns its ID in meta.objectId and its path in meta.path. Call it only when the user asks for a new notebook. "
        + "The user is shown a dialog to choose where it goes: a folder on this PC, prefilled with folder (or OneNote's default notebook folder, when it isn't inside OneDrive), or one of the folders of their personal OneDrive that hold an open notebook; the notebook is made in a new folder named name inside the folder they choose. "
        + "In the desktop chat the call first fails with WriteNotGranted and error.permissionRequestId: call request_permission with it, the user chooses the place in the permission form, then retry with the same arguments. "
        + "A client that can show neither fails with NotSupported, and so does a URL in folder; a declined dialog or form fails with Cancelled. Nothing is created in those cases. "
        + "name is one name: no path separators, no '..', no < > : \" | ? *, no control, invisible or text-direction characters, no leading or trailing space or dot, at most 128 characters. "
        + "On this PC, the notebook's folder must not exist yet or be empty (FileExists otherwise), and must not be on a network share, inside a OneDrive-synced folder or inside another notebook, open or closed (InvalidArgument). "
        + "In OneDrive, name can't contain # or %, and a place that already has a saved write grant is refused (InvalidArgument; relay userAction, which says how the user can remove it), and the server first checks that nothing is there: FileExists means something is, and the message says when the check opened it in OneNote and left it open. "
        + "A new notebook on this PC gets the user's write grant automatically. If that can't be saved, or OneNote returns a notebook that already holds sections, the notebook is still created, with the warning createdNotGranted. A notebook in OneDrive never gets one, so that warning always comes, and it says when the notebook may be an existing one; a OneDrive create takes over 10 s. "
        + "COM can't delete a notebook: only the user can close it in OneNote and delete its folder, in File Explorer or OneDrive. "
        + "If the call fails with outcomeUnknown: true, the notebook may or may not exist: re-read the notebooks before trying again. "
        + "Success: {ok:true, meta:{correlationId, path, objectId}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> CreateNotebook(
        [Description("The new notebook's name, such as Trips. It is also the name of its folder.")] string name,
        [Description("Optional. A folder on this PC to propose to the user, such as C:\\Notebooks. The user can change it. Never a web address or a folder inside OneDrive.")] string? folder = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.CreateNotebookAsync(context, name ?? string.Empty, folder, GrantPrompts.LocationFor(server, Name), ct),
            // No write-grant dialog: a new notebook needs no grant (AD-6); it asks for its location instead.
            cancellationToken);
}
