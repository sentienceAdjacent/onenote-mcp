using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>list_grants</c>: the server-only tool that shows stored grants (AD-6, AD-14 <c>verb_noun</c>). Thin (AD-5).</summary>
[McpServerToolType]
public sealed class ListGrantsTool(ToolRunner runner, ListGrantsUseCase useCase)
{
    public const string Name = "list_grants";

    [McpServerTool(
        Name = Name,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Read-only. "
        + "Lists the user's stored grants and this process's live once grants in meta.grants: read grants for password-protected sections (kind readSection), write grants for notebooks (writeNotebook), permanent-delete grants (permanentDeleteNotebook) and export folders the user approved in the chat (exportFolder). "
        + "No tool can create or change a grant: only the user can. "
        + "To remove one the user wants gone, call request_permission with kind revoke, grantKind and grantKey (a row's kind and key) where it is listed; otherwise the user runs OneNoteMcp grant --revoke in a terminal.")]
    public Task<CallToolResult> ListGrants(CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, ct),
            cancellationToken);
}
