using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>request_permission</c> (AD-6 Form route): renders the permission form for a pending request, or, with
/// <c>kind: revoke</c> and a grant as <c>list_grants</c> shows it, makes a request to remove that grant (AD-6 Removing a
/// permission). It creates no grant and no approval; it records that the form was asked for (for the 30-second "no form
/// appeared" hint) and returns the request's state with no names (AD-9). On the asker only the process's own requests count.
/// </summary>
public sealed class RequestPermissionUseCase(PermissionRequests requests) : IUseCase
{
    /// <summary>The one <c>kind</c> the model passes: a request to remove a grant.</summary>
    public const string RevokeKind = PermissionKinds.Revoke;

    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId, ConnectionRole role) =>
        ExecuteAsync(context, permissionRequestId, null, null, null, role);

    /// <summary>Exactly one form: a <paramref name="permissionRequestId"/>, or <c>kind: revoke</c> with a grant's kind and key.</summary>
    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string? permissionRequestId, string? kind, string? grantKind, string? grantKey, ConnectionRole role)
    {
        ArgumentNullException.ThrowIfNull(context);
        var byId = !string.IsNullOrEmpty(permissionRequestId);
        var revoke = kind is not null || grantKind is not null || grantKey is not null;
        if (byId == revoke)
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                "Pass either permissionRequestId (from a failed call's error), or kind revoke with grantKind and grantKey (from list_grants), not both and not neither.",
                retryable: false);
        }

        if (revoke && (kind != RevokeKind || string.IsNullOrEmpty(grantKind) || string.IsNullOrEmpty(grantKey)))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                "To remove a permission, pass kind revoke, grantKind (writeNotebook, permanentDeleteNotebook or readSection) and grantKey, as a list_grants row shows them.",
                retryable: false);
        }

        // A revoke is made on the model's connection; on the form's own connection (the answerer) only found, since a request
        // made there could never be answered (it would be its own process's).
        var view = byId
            ? requests.Render(permissionRequestId!, role)
            : role == ConnectionRole.Answerer ? requests.FindRevoke(grantKind!, grantKey!) : requests.RequestRevoke(grantKind!, grantKey!);
        return Task.FromResult(new ToolSuccess(null, new ToolMeta(context.CorrelationId, PermissionRequest: view), []));
    }
}

/// <summary><c>get_permission_request</c> (app-only, answerer only): the request's words for the form.</summary>
public sealed class GetPermissionRequestUseCase(PermissionRequests requests) : IUseCase
{
    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId) =>
        ExecuteAsync(context, permissionRequestId, null, null);

    /// <summary>
    /// By ID, or, for a revoke form whose host passed no ID (decision 2), by the grant's kind and key: the newest pending
    /// revoke request for it made by another process.
    /// </summary>
    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string? permissionRequestId, string? grantKind, string? grantKey)
    {
        ArgumentNullException.ThrowIfNull(context);
        var view = !string.IsNullOrEmpty(permissionRequestId)
            ? requests.Get(permissionRequestId)
            : !string.IsNullOrEmpty(grantKind) && !string.IsNullOrEmpty(grantKey)
                ? requests.GetByGrant(grantKind, grantKey)
                : throw new OneNoteException(ErrorCode.InvalidArgument, "Pass permissionRequestId, or grantKind and grantKey of a revoke request.", retryable: false);
        return Task.FromResult(new ToolSuccess(null, new ToolMeta(context.CorrelationId, PermissionRequest: view), []));
    }
}

/// <summary>
/// <c>answer_permission</c> (app-only, answerer only): applies the user's Allow or Deny from the form (AD-6 Approval
/// lifecycle). Not a OneNote write: it re-reads the open notebooks, then writes <c>settings.json</c> or
/// <c>approvals.json</c>.
/// </summary>
public sealed class AnswerPermissionUseCase(PermissionRequests requests) : IUseCase
{
    public const string Allow = "allow";
    public const string Deny = "deny";

    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId, string answer, string? lifetime, CancellationToken ct) =>
        ExecuteAsync(context, permissionRequestId, answer, lifetime, null, null, false, ct);

    /// <summary>
    /// With a folder's place (<c>location</c>, <c>folder</c>) and, for a local folder that doesn't exist yet, the user's yes to
    /// creating it (<paramref name="createFolder"/>; Phill, 2026-12-06, story #255).
    /// </summary>
    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId, string answer, string? lifetime, string? location, string? folder, bool createFolder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var allow = answer switch
        {
            Allow => true,
            Deny => false,
            _ => throw new OneNoteException(ErrorCode.InvalidArgument, "answer must be allow or deny.", retryable: false),
        };
        var view = await requests.AnswerAsync(permissionRequestId ?? string.Empty, new PermissionAnswer(allow, lifetime, location, folder, createFolder), ct).ConfigureAwait(false);
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, PermissionRequest: view), []);
    }
}
