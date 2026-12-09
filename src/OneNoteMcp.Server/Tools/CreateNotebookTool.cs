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
        "Writes to OneNote: creates a new notebook in a new folder named name and opens it; returns meta.objectId and meta.path. "
        + "Call only when the user asks for a new notebook. "
        + "The user chooses the place in a dialog or, in the desktop chat, the permission form (the call fails with error.permissionRequestId: call request_permission with it, then retry). "
        + "A notebook on this PC gets the user's write grant; one in OneDrive doesn't (warning createdNotGranted: relay userAction). "
        + "COM can't delete a notebook. "
        + "On outcomeUnknown, re-read the notebooks before trying again.")]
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
