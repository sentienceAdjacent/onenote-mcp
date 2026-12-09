using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>CloseNotebook</c> (story 4.4). Thin (AD-5): the policy is in <see cref="CloseNotebookUseCase"/>. User-visible (AD-11).</summary>
[McpServerToolType]
public sealed class CloseNotebookTool(ToolRunner runner, CloseNotebookUseCase useCase)
{
    public const string Name = "close_notebook";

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
        "User-visible: closes an open notebook in OneNote, removing it from the notebook list (the view may go blank). "
        + "Call only when the user asks to close a notebook. "
        + "It takes an open notebook's ID only, changes no content and needs no write grant; it asks OneNote to sync first and never forces the close. "
        + "Every ID in the notebook changes when it is reopened; its grants are kept. "
        + "It has a 120 s deadline; on outcomeUnknown, re-read the open notebooks (get_hierarchy scope notebooks). "
        + "Then tell the user it is closed, and relay the notebookClosed warning's userAction on reopening it.")]
    public Task<CallToolResult> CloseNotebook(
        [Description("OneNote ID of the open notebook to close, as get_hierarchy lists it now.")] string notebookId,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, notebookId ?? string.Empty, ct),
            cancellationToken);
}
