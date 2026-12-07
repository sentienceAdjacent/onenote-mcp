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
        "Read-only. Lists the stored grants plus this server process's live once grants, in meta.grants. No tool can create, change or remove a grant: only the user can, through a dialog, the in-chat permission form or the OneNoteMcp grant command. "
        + "Read grants for password-protected sections (kind readSection): {kind, key (the section's path), name, notebookKey, idAtGrant, grantedAt, grantedVia (elicitation or cli), lifetime (once, hours or untilRevoked), status (active, sectionNotOpen or expired), expiresAt?}. "
        + "A grant the user gave in the dialog with \"This section, for N minutes\" (lifetime once) is listed while its window lasts, with its expiresAt; one from the dialog lives only in this server's memory and can't be revoked; one from the permission form (prompt form) is shared by the desktop app's processes and ends when that section's read grant is removed through request_permission with kind revoke. "
        + "Write grants for notebooks (kind writeNotebook): {kind, key (the notebook's path), name, notebookKey (the same path), idAtGrant, grantedAt, grantedVia (elicitation, cli or created), lifetime (always untilRevoked), status (active or notebookNotOpen)}. "
        + "Permanent-delete grants for notebooks (kind permanentDeleteNotebook), listed only beside their notebook's write grant: the same fields as that write grant's row, with grantedVia always cli. "
        + "Where request_permission is listed (the desktop chat), remove a grant the user wants gone by calling request_permission with kind revoke, grantKind (a row's kind) and grantKey (its key): the user answers in the permission form in the chat. "
        + "Otherwise, or when no form appears, the user revokes a stored grant with `OneNoteMcp grant --revoke --read-section \"<section name>\"`, `OneNoteMcp grant --revoke --write \"<notebook name>\"` (which also revokes that notebook's permanent-delete grant) or `OneNoteMcp grant --revoke --permanent-delete \"<notebook name>\"`. "
        + "Success: {ok:true, meta:{correlationId, grants}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> ListGrants(CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, ct),
            cancellationToken);
}
