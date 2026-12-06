using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>request_permission</c> (AD-6 Form route): renders the permission form for a pending request. It creates no grant and
/// no approval; it records that the form was asked for (for the 30-second "no form appeared" hint) and returns the
/// request's state with no names (AD-9). On the asker only the process's own requests count.
/// </summary>
public sealed class RequestPermissionUseCase(PermissionRequests requests) : IUseCase
{
    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId, ConnectionRole role)
    {
        ArgumentNullException.ThrowIfNull(context);
        var view = requests.Render(permissionRequestId ?? string.Empty, role);
        return Task.FromResult(new ToolSuccess(null, new ToolMeta(context.CorrelationId, PermissionRequest: view), []));
    }
}

/// <summary><c>get_permission_request</c> (app-only, answerer only): the request's words for the form.</summary>
public sealed class GetPermissionRequestUseCase(PermissionRequests requests) : IUseCase
{
    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId)
    {
        ArgumentNullException.ThrowIfNull(context);
        var view = requests.Get(permissionRequestId ?? string.Empty);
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

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string permissionRequestId, string answer, string? lifetime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var allow = answer switch
        {
            Allow => true,
            Deny => false,
            _ => throw new OneNoteException(ErrorCode.InvalidArgument, "answer must be allow or deny.", retryable: false),
        };
        var view = await requests.AnswerAsync(permissionRequestId ?? string.Empty, allow, lifetime, ct).ConfigureAwait(false);
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, PermissionRequest: view), []);
    }
}
