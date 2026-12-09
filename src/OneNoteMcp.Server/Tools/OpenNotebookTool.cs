using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>open_notebook</c> (story 4.5). Thin (AD-5): the policy is in <see cref="OpenNotebookUseCase"/>. User-visible (AD-11).</summary>
[McpServerToolType]
public sealed class OpenNotebookTool(ToolRunner runner, OpenNotebookUseCase useCase)
{
    public const string Name = OpenNotebookUseCase.OperationName;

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
        "User-visible: opens a notebook on this PC in OneNote by its folder, adding it to the notebook list. "
        + "Call only when the user asks to open a notebook, such as one close_notebook closed (pass its meta.path). path is the full local path of a folder holding a .onetoc2 file; it never creates anything (a package goes to open_package). "
        + "One already open returns its ID with the warning alreadyExisted. "
        + "IDs are new each time it opens: use meta.objectId. "
        + "Warning notebookListMayLag: its sections may take seconds to list. "
        + "It has a 120 s deadline; on outcomeUnknown, re-read the open notebooks first.")]
    public Task<CallToolResult> OpenNotebook(
        [Description("Full local path (C:\\…) of the notebook's folder, such as close_notebook's meta.path. Never a URL or a file.")] string path,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, path ?? string.Empty, ct),
            cancellationToken);
}
