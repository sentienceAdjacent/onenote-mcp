namespace OneNoteMcp.Core.Access;

/// <summary>A connection's part in the in-chat permission form route (AD-6 Form route), decided once from <c>initialize</c>.</summary>
public enum ConnectionRole
{
    /// <summary>Neither: none of the form's tools is listed, and the outcomes are today's (a dialog, or the CLI).</summary>
    None,

    /// <summary>The model's connection in an app that renders the form but has no elicitation (the Claude desktop chat).</summary>
    Asker,

    /// <summary>The form's own connection, which fetches a request's words and applies the user's answer.</summary>
    Answerer,
}

/// <summary>
/// This process's connection role (AD-6 Form route), decided once, from the client's <c>initialize</c>, by the Server; one
/// stdio connection per process. Until then it is <see cref="ConnectionRole.None"/>, so nothing of the form is offered.
/// </summary>
public sealed class FormConnection
{
    private int role = -1;

    /// <summary>The decided role, or <see cref="ConnectionRole.None"/> before the decision.</summary>
    public ConnectionRole Role => role < 0 ? ConnectionRole.None : (ConnectionRole)role;

    /// <summary>True once the role is decided.</summary>
    public bool Decided => role >= 0;

    /// <summary>Records the role the first time; later calls keep the first decision and return it.</summary>
    public ConnectionRole Decide(ConnectionRole decided)
    {
        Interlocked.CompareExchange(ref role, (int)decided, -1);
        return Role;
    }
}

/// <summary>
/// AD-6 Form route as a pure rule: which role a connection has, and which of the form's three tools that role lists and
/// accepts. <c>clientInfo.name</c> is self-declared, so the name lists are a compatibility gate, not proof; each grows
/// only after a live check (spike #253).
/// </summary>
public static class FormRoute
{
    public const string RequestPermission = "request_permission";
    public const string GetPermissionRequest = "get_permission_request";
    public const string AnswerPermission = "answer_permission";

    /// <summary>The MIME type a client's ui extension must declare (MCP Apps).</summary>
    public const string McpAppMimeType = "text/html;profile=mcp-app";

    /// <summary>Asker names, by prefix: the Claude desktop app's chat connection (seen, spike #239).</summary>
    public static IReadOnlyList<string> AskerNamePrefixes { get; } = ["local-agent-mode-"];

    /// <summary>Answerer names, exact: the desktop app's form connection (seen, spike #253).</summary>
    public static IReadOnlyList<string> AnswererNames { get; } = ["claude-ai"];

    /// <summary>The form's tools, in the order the contract lists them.</summary>
    public static IReadOnlyList<string> Tools { get; } = [AnswerPermission, GetPermissionRequest, RequestPermission];

    /// <summary>
    /// The role of a connection whose client is named <paramref name="clientName"/>, declares the ui extension with
    /// <paramref name="uiMimeTypes"/> (null when it declares no ui extension) and declares elicitation or not.
    /// Asker: the ui extension with <see cref="McpAppMimeType"/>, no elicitation, and a name on the asker list.
    /// Answerer: the ui extension and a name on the answerer list. Everything else: <see cref="ConnectionRole.None"/>.
    /// </summary>
    public static ConnectionRole RoleOf(string? clientName, IReadOnlyList<string>? uiMimeTypes, bool declaresElicitation)
    {
        if (uiMimeTypes is null || clientName is null)
        {
            return ConnectionRole.None;
        }

        if (AnswererNames.Contains(clientName, StringComparer.Ordinal))
        {
            return ConnectionRole.Answerer;
        }

        var mcpApp = uiMimeTypes.Any(m => string.Equals(m?.Replace(" ", string.Empty, StringComparison.Ordinal), McpAppMimeType, StringComparison.OrdinalIgnoreCase));
        return mcpApp && !declaresElicitation && AskerNamePrefixes.Any(p => clientName.StartsWith(p, StringComparison.Ordinal))
            ? ConnectionRole.Asker
            : ConnectionRole.None;
    }

    /// <summary>True when the form's tool <paramref name="tool"/> is listed and accepted on <paramref name="role"/>; every other tool is always.</summary>
    public static bool Lists(string tool, ConnectionRole role) => tool switch
    {
        RequestPermission => role is ConnectionRole.Asker or ConnectionRole.Answerer,
        GetPermissionRequest or AnswerPermission => role == ConnectionRole.Answerer,
        _ => true,
    };
}
