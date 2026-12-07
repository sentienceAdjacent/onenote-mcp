using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.Access;

namespace OneNoteMcp.Server.Grants;

/// <summary>
/// Picks a tool call's <see cref="IGrantPrompt"/> by the connection's role (AD-6 Form route): an asker gets the in-chat
/// form's prompt, which makes a permission request; every other connection gets the elicitation dialog, which answers
/// "unsupported" (today's CLI outcome) when the client declares no elicitation. The role is decided once, from the
/// client's <c>initialize</c>, the first time it is needed after it.
/// </summary>
public static class GrantPrompts
{
    /// <summary>The prompt for a call of <paramref name="tool"/>: null when the SDK bound no server (a tool built by hand), so the call can't ask.</summary>
    public static IGrantPrompt? For(McpServer? server, string tool)
    {
        if (server is null)
        {
            return null;
        }

        return RoleOf(server) == ConnectionRole.Asker && server.Services?.GetService<PermissionRequests>() is { } requests
            ? new FormGrantPrompt(requests, tool)
            : new ElicitationGrantPrompt(server);
    }

    /// <summary>
    /// The location prompt of a <c>create_notebook</c> call (AD-7 <c>Create</c>): on an asker the in-chat form's (AD-6 Form
    /// route), elsewhere the elicitation dialog. Null when the SDK bound no server.
    /// </summary>
    public static INotebookLocationPrompt? LocationFor(McpServer? server, string tool)
    {
        if (server is null)
        {
            return null;
        }

        return RoleOf(server) == ConnectionRole.Asker && server.Services?.GetService<PermissionRequests>() is { } requests
            ? new FormNotebookLocationPrompt(requests, tool)
            : new ElicitationNotebookLocationPrompt(server);
    }

    /// <summary>
    /// The connection's role, decided once (<see cref="FormConnection"/>) from <c>clientInfo.name</c>, the ui extension's
    /// MIME types and elicitation. Before <c>initialize</c> has named the client it is <see cref="ConnectionRole.None"/>,
    /// and nothing is decided.
    /// </summary>
    public static ConnectionRole RoleOf(McpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var connection = server.Services?.GetService<FormConnection>();
        if (connection is { Decided: true })
        {
            return connection.Role;
        }

        if (server.ClientInfo is null)
        {
            return ConnectionRole.None;
        }

        var ui = McpApps.GetUiCapability(server.ClientCapabilities);
        var role = FormRoute.RoleOf(
            server.ClientInfo.Name,
            ui is null ? null : (IReadOnlyList<string>?)[.. ui.MimeTypes ?? []],
            server.ClientCapabilities?.Elicitation is not null);
        return connection?.Decide(role) ?? role;
    }
}
