using System.ComponentModel;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// The in-chat permission form's three tools (AD-6 Form route), listed per connection role by <see cref="ServerSetup"/>:
/// <c>request_permission</c> on the asker and the answerer, the app-only <c>get_permission_request</c> and
/// <c>answer_permission</c> on the answerer only. None creates a grant the model can call for: only the form's answer,
/// on the form's own connection, does. Thin (AD-5).
/// </summary>
[McpServerToolType]
public sealed class PermissionTools(
    ToolRunner runner,
    RequestPermissionUseCase request,
    GetPermissionRequestUseCase get,
    AnswerPermissionUseCase answerUseCase)
{
    [McpServerTool(
        Name = FormRoute.RequestPermission,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [McpAppUi(ResourceUri = PermissionForm.AttributeUri)]
    [Description(
        "Asks the user about a pending permission request in a permission form, which should appear in the chat. Call it when a OneNote tool fails with error.permissionRequestId, "
        + "passing that ID; then wait for the user's answer in the form and retry the same call with the same arguments. "
        + "If the user doesn't see the form, wait about 30 seconds and retry the same call: once the form hasn't appeared for 30 seconds, its error's userAction says what the user can do instead (for a write or read grant, the grant command to run in a terminal). "
        + "To remove a permission the user wants gone, call it instead with kind revoke, grantKind and grantKey from a list_grants row (kind and key): the form, which should appear in the chat, asks the user, and nothing needs retrying; call list_grants afterwards to see the result. "
        + "If the user doesn't see that form, they can remove the grant with the OneNoteMcp grant --revoke command in a terminal instead (--write, --permanent-delete or --read-section with the notebook's or section's name). "
        + "It grants nothing itself: only the user's answer in the form does, and you can't answer the form. "
        + "Success: {ok:true, meta:{correlationId, permissionRequest:{permissionRequestId, kind, status (pending, allowed or denied), expiresAt}}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> RequestPermission(
        [Description("The permissionRequestId from the failed call's error. Leave it out with kind revoke.")] string? permissionRequestId = null,
        [Description("Only to remove a permission: revoke. Then pass grantKind and grantKey, and no permissionRequestId.")] string? kind = null,
        [Description("With kind revoke: the list_grants row's kind (writeNotebook, permanentDeleteNotebook or readSection).")] string? grantKind = null,
        [Description("With kind revoke: the list_grants row's key.")] string? grantKey = null,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            FormRoute.RequestPermission,
            request,
            (context, ct) => request.ExecuteAsync(context, permissionRequestId, kind, grantKind, grantKey, server is null ? ConnectionRole.None : GrantPrompts.RoleOf(server)),
            cancellationToken);

    [McpServerTool(
        Name = FormRoute.GetPermissionRequest,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [McpAppUi(ResourceUri = PermissionForm.AttributeUri, Visibility = [McpUiToolVisibility.App])]
    [Description(
        "For the permission form only: returns a pending permission request's words. "
        + "Success: {ok:true, meta:{correlationId, permissionRequest}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> GetPermissionRequest(
        [Description("The request's ID.")] string? permissionRequestId = null,
        [Description("For a revoke request whose ID the form didn't get: the grant's kind.")] string? grantKind = null,
        [Description("For a revoke request whose ID the form didn't get: the grant's key.")] string? grantKey = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            FormRoute.GetPermissionRequest,
            get,
            (context, ct) => get.ExecuteAsync(context, permissionRequestId, grantKind, grantKey),
            cancellationToken);

    [McpServerTool(
        Name = FormRoute.AnswerPermission,
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [McpAppUi(ResourceUri = PermissionForm.AttributeUri, Visibility = [McpUiToolVisibility.App])]
    [Description(
        "For the permission form only: applies the user's Allow or Deny to a pending permission request. "
        + "Success: {ok:true, meta:{correlationId, permissionRequest}, warnings:[]}. "
        + "Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}.")]
    public Task<CallToolResult> AnswerPermission(
        [Description("The request's ID.")] string permissionRequestId,
        [Description("allow or deny.")] string answer,
        [Description("For a read request with answer allow: one of the lifetimes the request offers.")] string? lifetime = null,
        [Description("For a new-notebook request with answer allow: local, or the index of a OneDrive folder the request offers.")] string? location = null,
        [Description("For a new-notebook request with location local: the folder the user entered.")] string? folder = null,
        [Description("For a new-notebook request whose local folder doesn't exist yet: true when the user chose to create it.")] bool? createFolder = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            FormRoute.AnswerPermission,
            answerUseCase,
            (context, ct) => answerUseCase.ExecuteAsync(context, permissionRequestId ?? string.Empty, answer ?? string.Empty, lifetime, location, folder, createFolder == true, ct),
            cancellationToken);
}
